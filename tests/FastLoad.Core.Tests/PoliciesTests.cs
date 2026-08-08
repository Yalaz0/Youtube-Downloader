using Xunit;
using FastLoad.Core;

namespace FastLoad.Core.Tests;

public sealed class YouTubeUrlTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData(" https://youtu.be/dQw4w9WgXcQ ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    public void NormalizesSupportedUrls(string value, string expectedId)
    {
        Assert.True(YouTubeUrl.TryNormalize(value, out var uri, out var id, out var error));
        Assert.NotNull(uri);
        Assert.Equal(expectedId, id);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("file:///C:/video.mp4")]
    [InlineData("https://example.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ")]
    public void RejectsMalformedOrUnsupportedUrls(string value)
    {
        Assert.False(YouTubeUrl.TryNormalize(value, out _, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void AcceptsPlaylistOnlyUrlAndVideoFromPlaylist()
    {
        Assert.True(YouTubeUrl.TryNormalize("https://www.youtube.com/playlist?list=PL123456", out var playlist, out var playlistVideo, out _));
        Assert.Null(playlistVideo);
        Assert.Equal("PL123456", YouTubeUrl.GetPlaylistId(playlist!));
        Assert.True(YouTubeUrl.TryNormalize("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL123456", out _, out var id, out _));
        Assert.Equal("dQw4w9WgXcQ", id);
    }
}

public sealed class FileNamePolicyTests
{
    [Fact]
    public void RemovesInvalidCharactersAndAddsStableId()
    {
        var stem = FileNamePolicy.SafeStem("  a<b>:c\"d/e\\f|g?*  ", "abc123");
        Assert.EndsWith(" [abc123]", stem, StringComparison.Ordinal);
        Assert.DoesNotContain(stem, c => Path.GetInvalidFileNameChars().Contains(c));
        Assert.False(stem.EndsWith(' ') || stem.EndsWith('.'));
    }

    [Fact]
    public void BoundsLongUnicodeTitlesWithoutLosingId()
    {
        var stem = FileNamePolicy.SafeStem(new string('Ğ', 300), "video-id", 80);
        Assert.True(stem.Length <= 80);
        Assert.EndsWith(" [video-id]", stem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("LPT1")]
    public void AvoidsWindowsReservedDeviceNames(string title)
    {
        var stem = FileNamePolicy.SafeStem(title, "id");
        var firstComponent = stem.Split(' ', 2)[0].Split('.', 2)[0];
        Assert.DoesNotMatch("^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", firstComponent);
    }
}

public sealed class FormatSelectorTests
{
    [Fact]
    public void BestAvailableHasNoArtificialResolutionCap()
    {
        var selector = FormatSelector.Build(MediaFormat.Mp4Video, Quality.BestAvailable);
        Assert.DoesNotContain("height<=", selector, StringComparison.Ordinal);
        Assert.Contains("mp4", selector, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(Quality.P1080, 1080)]
    [InlineData(Quality.P720, 720)]
    public void FixedQualityRequiresExactHeightAndNeverUpscales(Quality quality, int ceiling)
    {
        var selector = FormatSelector.Build(MediaFormat.Mp4Video, quality);
        Assert.Contains($"height={ceiling}", selector, StringComparison.Ordinal);
        Assert.DoesNotContain($"height<={ceiling}", selector, StringComparison.Ordinal);
    }

    [Fact]
    public void AudioModeSelectsAudioOnly() =>
        Assert.StartsWith("ba", FormatSelector.Build(MediaFormat.Mp3Audio, Quality.AudioOnly), StringComparison.Ordinal);
}

public sealed class StructuredProgressParserTests
{
    [Fact]
    public void ParsesBytesSpeedEtaAndFilename()
    {
        Assert.True(StructuredProgressParser.TryParse("__FASTLOAD_PROGRESS__{\"status\":\"downloading\",\"downloaded_bytes\":125,\"total_bytes\":1000,\"speed\":34.5,\"eta\":7,\"filename\":\"name.mp4\",\"format_id\":\"137\"}", out var update));
        Assert.NotNull(update);
        Assert.Equal(125, update.DownloadedBytes);
        Assert.Equal(1000, update.TotalBytes);
        Assert.Equal(34.5, update.SpeedBytesPerSecond);
        Assert.Equal(7, update.EtaSeconds);
        Assert.Equal("name.mp4", update.Filename);
        Assert.Equal("downloading", update.Phase);
        Assert.Equal("137", update.FormatId);
        Assert.Equal(ProgressCertainty.Exact, update.Certainty);
    }

    [Fact]
    public void UsesEstimatedTotalWhenExactTotalIsUnknown()
    {
        Assert.True(StructuredProgressParser.TryParse("__FASTLOAD_PROGRESS__{\"status\":\"downloading\",\"downloaded_bytes\":125,\"total_bytes\":null,\"total_bytes_estimate\":\"2000\",\"speed\":null,\"eta\":null}", out var update));
        Assert.Equal(2000, update!.TotalBytes);
        Assert.Null(update.SpeedBytesPerSecond);
        Assert.Null(update.EtaSeconds);
        Assert.Equal(ProgressCertainty.Estimated, update.Certainty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("WARNING: unrelated output")]
    [InlineData("__FASTLOAD_PROGRESS__{\"downloaded_bytes\":\"bad\"}")]
    [InlineData("__FASTLOAD_PROGRESS__{")]
    public void IgnoresMalformedOrUnrelatedLines(string line)
    {
        Assert.False(StructuredProgressParser.TryParse(line, out var update));
        Assert.Null(update);
    }

    [Fact]
    public void ToleratesFutureExtraFields() =>
        Assert.True(StructuredProgressParser.TryParse("__FASTLOAD_PROGRESS__{\"status\":\"downloading\",\"downloaded_bytes\":12,\"future\":{\"nested\":true}}", out _));

    [Fact]
    public void ParsingIsInvariantUnderTurkishCulture()
    {
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("tr-TR");
            Assert.True(StructuredProgressParser.TryParse("__FASTLOAD_PROGRESS__{\"status\":\"downloading\",\"downloaded_bytes\":\"12\",\"speed\":\"34.5\"}", out var update));
            Assert.Equal(34.5, update!.SpeedBytesPerSecond);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void FinalPathJsonSupportsEscapedUnicodeAndBackslashes()
    {
        Assert.True(StructuredFinalPathParser.TryParse("__FASTLOAD_FINAL__{\"filepath\":\"C:\\\\İndirilenler\\\\video.mp4\"}", out var path));
        Assert.Equal("C:\\İndirilenler\\video.mp4", path);
    }
}

public sealed class ProgressAndRetryTests
{
    [Fact]
    public void SeparateVideoAndAudioProgressIsCombinedWithoutRegression()
    {
        var progress = new MultiStreamProgress();
        Assert.Equal((900L, (long?)1000), progress.Update("video.part", 900, 1000));
        Assert.Equal((1050L, (long?)1200), progress.Update("audio.part", 150, 200));
        Assert.Equal((1150L, (long?)1200), progress.Update("video.part", 1000, 1000));
    }

    [Fact]
    public void WholeJobAggregatorCombinesStreamsAndDoesNotFinishEarly()
    {
        var progress = new WholeJobProgressAggregator([
            new("137", 1000, ProgressCertainty.Exact),
            new("140", 200, ProgressCertainty.Exact)]);
        var video = progress.Update(new("downloading", 1000, 1000, 20, 0, "v", FormatId: "137", Certainty: ProgressCertainty.Exact));
        Assert.Equal(1200, video.TotalBytes);
        Assert.True(video.Fraction < 1);
        var audio = progress.Update(new("finished", 200, 200, 10, 0, "a", FormatId: "140", Certainty: ProgressCertainty.Exact));
        Assert.Equal(1, audio.Fraction);
        Assert.Equal(30, audio.SpeedBytesPerSecond);
        Assert.Equal(ProgressCertainty.Exact, audio.Certainty);
    }

    [Fact]
    public void WholeJobAggregatorNeverPromotesApproximateTotalsToExact()
    {
        var progress = new WholeJobProgressAggregator([
            new("137", 1000, ProgressCertainty.Estimated),
            new("140", 200, ProgressCertainty.Exact)]);

        var aggregate = progress.Update(new("downloading", 100, 1000, 20, 45, "v", FormatId: "137",
            EstimatedTotalBytes: 1000, Certainty: ProgressCertainty.Estimated));

        Assert.Equal(1200, aggregate.TotalBytes);
        Assert.Equal(ProgressCertainty.Estimated, aggregate.Certainty);
    }

    [Fact]
    public void OverallProgressIsByteWeighted()
    {
        var result = ProgressMath.Calculate([
            Item(downloaded: 50, total: 100),
            Item(downloaded: 100, total: 900)
        ]);
        Assert.Equal(0.15, result.Fraction);
        Assert.True(result.IsExact);
    }

    [Fact]
    public void UnknownSizesDoNotCorruptKnownByteCalculation()
    {
        var result = ProgressMath.Calculate([Item(50, 100), Item(999, null)]);
        Assert.Equal(50, result.DownloadedBytes);
        Assert.Equal(100, result.TotalBytes);
        Assert.Equal(0.5, result.Fraction);
        Assert.False(result.IsExact);
    }

    [Fact]
    public void EstimatedTotalsProduceEstimatedGlobalProgress()
    {
        var result = ProgressMath.Calculate([Item(50, 100, ProgressCertainty.Estimated)]);

        Assert.Equal(0.5, result.Fraction);
        Assert.Equal(1, result.EstimatedItems);
        Assert.False(result.IsExact);
    }

    [Fact]
    public void EmptyQueueHasNoFalsePercentage() => Assert.Null(ProgressMath.Calculate([]).Fraction);

    [Theory]
    [InlineData("network timeout", true)]
    [InlineData("HTTP Error 429", true)]
    [InlineData("HTTP Error 503", true)]
    [InlineData("private video", false)]
    [InlineData("deleted", false)]
    public void RetryClassificationIsBoundedToTransientFailures(string error, bool transient) =>
        Assert.Equal(transient, RetryPolicy.IsTransient(error));

    [Fact]
    public void BackoffIsCapped()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), RetryPolicy.Backoff(0, 0));
        Assert.Equal(TimeSpan.FromSeconds(60), RetryPolicy.Backoff(99, 0));
    }

    private static QueueItem Item(long downloaded, long? total, ProgressCertainty certainty = ProgressCertainty.Exact) => new(
        Guid.NewGuid(), 1, "https://youtu.be/id", "id", "title", QueueStatus.Waiting,
        MediaFormat.Mp4Video, Quality.BestAvailable, "C:\\Downloads", downloaded, total,
        TotalCertainty: total is > 0 ? certainty : ProgressCertainty.Unknown);
}

public sealed class QueueLifecycleTests
{
    [Fact]
    public void LegalCancellationAndRetryTransitionsWork()
    {
        var queued = Item(QueueStatus.Queued);
        var cancelled = QueueStateMachine.Transition(queued, QueueStatus.Cancelled);
        var retried = QueueStateMachine.Transition(cancelled, QueueStatus.Queued);
        Assert.Equal(QueueStatus.Queued, retried.Status);
    }

    [Fact]
    public void IllegalTransitionIsRejected() =>
        Assert.Throws<InvalidOperationException>(() => QueueStateMachine.Transition(Item(QueueStatus.Completed), QueueStatus.DownloadingVideo));

    [Theory]
    [InlineData(QueueStatus.Preparing)]
    [InlineData(QueueStatus.Downloading)]
    [InlineData(QueueStatus.Merging)]
    public void InterruptedActiveStateIsResumable(QueueStatus status) =>
        Assert.Equal(QueueStatus.Paused, QueueStateMachine.NormalizeAfterRestart(status));

    [Fact]
    public async Task SchedulerNeverExceedsConfiguredConcurrency()
    {
        var scheduler = new QueueScheduler(2);
        var active = 0;
        var maximum = 0;
        var tasks = Enumerable.Range(0, 8).Select(_ => scheduler.RunAsync(async ct =>
        {
            var current = Interlocked.Increment(ref active);
            int observed;
            do { observed = maximum; } while (current > observed && Interlocked.CompareExchange(ref maximum, current, observed) != observed);
            await Task.Delay(20, ct);
            Interlocked.Decrement(ref active);
            return true;
        }, default));

        await Task.WhenAll(tasks);
        Assert.InRange(maximum, 1, 2);
    }

    private static QueueItem Item(QueueStatus status) => new(
        Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "title", status,
        MediaFormat.Mp4Video, Quality.BestAvailable, "C:\\Downloads");
}
