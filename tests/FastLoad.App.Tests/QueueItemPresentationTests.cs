using FastLoad.App.Services;
using FastLoad.App.ViewModels;
using FastLoad.Core;
using Xunit;

namespace FastLoad.App.Tests;

public sealed class QueueItemPresentationTests
{
    [Fact]
    public void ExactProgressShowsPercentSpeedEtaAndTransferredTotal()
    {
        using var item = Create("en-US");

        item.QueueProgress(new DownloadEvent(QueueStatus.DownloadingVideo, 25, 100, 50, 75,
            Certainty: ProgressCertainty.Exact));
        Assert.True(item.FlushProgress());

        Assert.Equal("25%", item.PercentText);
        Assert.Equal("50 B/s", item.SpeedText);
        Assert.Equal("ETA 00:01:15", item.EtaText);
        Assert.Equal("25 B of 100 B", item.SizeText);
        Assert.False(item.IsEstimatedProgress);
    }

    [Fact]
    public void EstimatedProgressIsClearlyQualified()
    {
        using var item = Create("en-US");

        item.QueueProgress(new DownloadEvent(QueueStatus.DownloadingVideo, 256, SpeedBytesPerSecond: 128,
            EtaSeconds: 6, EstimatedTotalBytes: 1024, Certainty: ProgressCertainty.Estimated));
        item.FlushProgress();

        Assert.Equal("25%", item.PercentText);
        Assert.Equal("256 B of approx. 1 KB", item.SizeText);
        Assert.True(item.IsEstimatedProgress);
    }

    [Fact]
    public void MetadataEstimateSurvivesAttemptReset()
    {
        using var item = Create("en-US");
        item.ApplyPreview(new PreviewData(item.Url, "dQw4w9WgXcQ", "Title", "Channel", null, null, [1080], 2048));

        item.BeginAttempt();

        Assert.Equal("0 B of approx. 2 KB", item.SizeText);
    }

    [Fact]
    public void RetryAttemptClearsStaleTransferProgress()
    {
        using var item = Create("en-US");
        item.QueueProgress(new DownloadEvent(QueueStatus.DownloadingVideo, 900, 1000, 100, 1,
            Certainty: ProgressCertainty.Exact));
        item.FlushProgress();

        item.BeginAttempt();

        Assert.Equal(0, item.DownloadedBytes);
        Assert.Null(item.TotalBytes);
        Assert.Equal("--", item.PercentText);
    }

    [Fact]
    public void ChangingOutputModeClearsNonSpecificPreviewEstimate()
    {
        using var item = Create("en-US");
        item.ApplyPreview(new PreviewData(item.Url, "dQw4w9WgXcQ", "Title", "Channel", null, null, [1080], 2048));

        item.SelectedOutputMode = "MP3";

        Assert.Equal("Total size not available yet", item.SizeText);
    }

    [Theory]
    [InlineData("en-US", "Total size not available yet")]
    [InlineData("tr-TR", "Toplam boyut henüz kullanılamıyor")]
    public void UnknownTotalUsesClearLocalizedFallback(string culture, string expected)
    {
        using var item = Create(culture);
        Assert.Equal(expected, item.SizeText);
    }

    [Fact]
    public void RestoredCompletedTotalIsPresentedAsExact()
    {
        var model = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "Title",
            QueueStatus.Completed, MediaFormat.Mp4, Quality.BestAvailable, "C:\\Downloads", 1024, 1024);
        using var item = Create(model, "en-US");

        Assert.Equal("1 KB of 1 KB", item.SizeText);
        Assert.False(item.IsEstimatedProgress);
    }

    [Fact]
    public void OutputPathChangesFromDestinationFolderToVerifiedFinalFile()
    {
        using var item = Create("en-US");
        Assert.Equal("Saving to", item.OutputPathLabel);
        Assert.Equal("C:\\Downloads", item.OutputPathText);

        item.ApplyResult(new DownloadResult(true, false, "C:\\Downloads\\Title [dQw4w9WgXcQ].mp4", null));

        Assert.Equal("Saved file", item.OutputPathLabel);
        Assert.Equal("C:\\Downloads\\Title [dQw4w9WgXcQ].mp4", item.OutputPathText);
    }

    private static QueueItemViewModel Create(string language)
    {
        var model = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "Title",
            QueueStatus.Queued, MediaFormat.Mp4, Quality.BestAvailable, "C:\\Downloads");
        return Create(model, language);
    }

    private static QueueItemViewModel Create(QueueItem model, string language)
    {
        return new QueueItemViewModel(model, _ => Task.CompletedTask, _ => Task.CompletedTask, _ => { },
            _ => Task.CompletedTask, _ => { }, _ => { }, new LocalizationService(language));
    }
}
