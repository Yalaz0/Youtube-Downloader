using System.Text.Json;
using Xunit;
using FastLoad.Core;
using FastLoad.Infrastructure;

namespace FastLoad.Core.Tests;

public sealed class YtDlpArgumentTests
{
    [Fact]
    public void UrlIsOneOpaqueFinalArgumentEvenWithShellMetacharacters()
    {
        const string hostileUrl = "https://youtube.com/watch?v=id&x=\"&calc.exe&";
        var args = YtDlpArguments.Download(Item(hostileUrl), "C:\\Output Folder\\%(title)s.%(ext)s");

        Assert.Equal(hostileUrl, args[^1]);
        Assert.Equal(1, args.Count(a => a == hostileUrl));
        Assert.DoesNotContain("cmd.exe", args);
        Assert.DoesNotContain("/c", args);
    }

    [Fact]
    public void UsesContinuationNoOverwriteStructuredProgressAndMp4Merge()
    {
        var args = YtDlpArguments.Download(Item("https://youtu.be/id"), "template");
        Assert.Contains("--continue", args);
        Assert.Contains("--no-overwrites", args);
        Assert.Contains("--progress-template", args);
        Assert.Contains("--progress", args);
        Assert.Contains(args, static argument => argument.Contains("__FASTLOAD_PROGRESS__", StringComparison.Ordinal));
        Assert.Contains("download:__FASTLOAD_PROGRESS__%(progress)j", args);
        Assert.Contains(args, static argument => argument.Contains("__FASTLOAD_FINAL__", StringComparison.Ordinal));
        Assert.Contains("--merge-output-format", args);
        Assert.Contains("mp4", args);
    }

    [Theory]
    [InlineData(AudioBitrate.Best, "0")]
    [InlineData(AudioBitrate.K320, "320K")]
    [InlineData(AudioBitrate.K256, "256K")]
    [InlineData(AudioBitrate.K192, "192K")]
    [InlineData(AudioBitrate.K128, "128K")]
    public void Mp3UsesAudioOnlyAndRequestedBitrate(AudioBitrate bitrate, string expected)
    {
        var item = Item("https://youtu.be/id") with { OutputMode = OutputMode.AudioMp3, AudioBitrate = bitrate };
        var args = YtDlpArguments.Download(item, "template");
        Assert.Equal("ba", args[Array.IndexOf(args.ToArray(), "-f") + 1]);
        Assert.Equal(expected, args[Array.IndexOf(args.ToArray(), "--audio-quality") + 1]);
        Assert.Contains("--extract-audio", args);
        Assert.Contains("--embed-metadata", args);
        Assert.DoesNotContain("--merge-output-format", args);
    }

    private static QueueItem Item(string url) => new(
        Guid.NewGuid(), 1, url, "id", "title", QueueStatus.Waiting,
        MediaFormat.Mp4Video, Quality.BestAvailable, "C:\\Downloads");
}

public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task CancellationTerminatesTheOwnedChildAndCompletesPromptly()
    {
        var ping = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ProcessRunner().RunAsync(ping, ["-n", "30", "127.0.0.1"], null, cancellation.Token));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Cancellation took {stopwatch.Elapsed}.");
    }
}

public sealed class PlaylistEngineTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FastLoad.PlaylistTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ExpandsFlatPlaylistIntoValidatedCanonicalVideoEntries()
    {
        var tools = Path.Combine(_directory, "tools");
        Directory.CreateDirectory(tools);
        await File.WriteAllBytesAsync(Path.Combine(tools, "yt-dlp.exe"), []);
        var runner = new RecordedRunner(new ProcessResult(0,
            ["{\"entries\":[{\"id\":\"dQw4w9WgXcQ\",\"title\":\"One\"},{\"id\":\"bad id\",\"title\":\"Bad\"}]}"], []));
        var engine = new YtDlpMediaDownloadEngine(runner, new ToolLocator(_directory));

        var entries = await engine.GetPlaylistEntriesAsync("https://youtube.com/playlist?list=PL123456", default);

        var entry = Assert.Single(entries);
        Assert.Equal("dQw4w9WgXcQ", entry.MediaId);
        Assert.Equal("One", entry.Title);
        Assert.Contains("--flat-playlist", runner.Arguments);
        Assert.Equal("https://youtube.com/playlist?list=PL123456", runner.Arguments[^1]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class RecordedRunner(ProcessResult result) : IProcessRunner
    {
        public IReadOnlyList<string> Arguments { get; private set; } = [];
        public Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> arguments, Action<string>? stdout, CancellationToken ct)
        {
            Arguments = arguments.ToArray();
            foreach (var line in result.StandardOutput) stdout?.Invoke(line);
            return Task.FromResult(result);
        }
    }
}

public sealed class DownloadEngineLifecycleTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FastLoad.EngineTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task MetadataProgressFinalizationAndFinalPathFlowThroughFakeProcess()
    {
        var toolsDirectory = Path.Combine(_directory, "tools");
        Directory.CreateDirectory(toolsDirectory);
        foreach (var tool in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" }) await File.WriteAllBytesAsync(Path.Combine(toolsDirectory, tool), []);
        var runner = new LifecycleRunner();
        var engine = new YtDlpMediaDownloadEngine(runner, new ToolLocator(_directory));
        var metadata = await engine.GetMetadataAsync("https://youtu.be/dQw4w9WgXcQ", default);
        var updates = new List<ProgressUpdate>();
        var item = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", metadata.Id, metadata.Title,
            QueueStatus.Preparing, MediaFormat.Mp4Video, Quality.BestAvailable, _directory);

        var result = await engine.DownloadAsync(item, updates.Add, default);

        Assert.Equal("dQw4w9WgXcQ", metadata.Id);
        Assert.Equal("Creator", metadata.Uploader);
        Assert.Equal(42.5, metadata.DurationSeconds);
        Assert.Equal("https://i.ytimg.com/example.jpg", metadata.ThumbnailUrl);
        Assert.Equal([2160, 1080, 720], metadata.AvailableVideoHeights);
        Assert.Equal(5, metadata.Formats!.Count);
        Assert.True(File.Exists(result.FinalPath));
        Assert.Contains(updates, x => x.DownloadedBytes == 50 && x.TotalBytes == 180);
        Assert.Contains(updates, x => x.Status == "postprocessing");
        Assert.Contains("--ffmpeg-location", runner.DownloadArguments);
        Assert.Contains("--merge-output-format", runner.DownloadArguments);
        Assert.Contains("313+140", runner.DownloadArguments);
    }

    [Fact]
    public async Task EngineBoundaryRejectsUnsupportedUrlBeforeProcessExecution()
    {
        var toolsDirectory = Path.Combine(_directory, "tools");
        Directory.CreateDirectory(toolsDirectory);
        foreach (var tool in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" }) await File.WriteAllBytesAsync(Path.Combine(toolsDirectory, tool), []);
        var runner = new LifecycleRunner();
        var engine = new YtDlpMediaDownloadEngine(runner, new ToolLocator(_directory));

        await Assert.ThrowsAsync<ArgumentException>(() => engine.GetMetadataAsync("https://example.test/watch?v=dQw4w9WgXcQ", default));

        Assert.Empty(runner.DownloadArguments);
    }

    [Fact]
    public async Task RejectsFinalFileWithUnexpectedExtension()
    {
        var runtimeRoot = Path.Combine(_directory, "extension-runtime");
        var toolsDirectory = Path.Combine(runtimeRoot, "tools");
        Directory.CreateDirectory(toolsDirectory);
        foreach (var tool in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" }) await File.WriteAllBytesAsync(Path.Combine(toolsDirectory, tool), []);
        var engine = new YtDlpMediaDownloadEngine(new LifecycleRunner(".webm"), new ToolLocator(runtimeRoot));
        var item = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "Title",
            QueueStatus.DownloadingVideo, MediaFormat.Mp4, Quality.BestAvailable, _directory);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => engine.DownloadAsync(item, null, default));

        Assert.Contains("expected .mp4", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellationAfterPostprocessingStartsWaitsForVerifiedFinalPath()
    {
        var runtimeRoot = Path.Combine(_directory, "finalization-runtime");
        var toolsDirectory = Path.Combine(runtimeRoot, "tools");
        Directory.CreateDirectory(toolsDirectory);
        foreach (var tool in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" }) await File.WriteAllBytesAsync(Path.Combine(toolsDirectory, tool), []);
        using var cancellation = new CancellationTokenSource();
        var runner = new FinalizationRunner(cancellation, _directory);
        var engine = new YtDlpMediaDownloadEngine(runner, new ToolLocator(runtimeRoot));
        var item = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "Title",
            QueueStatus.DownloadingVideo, MediaFormat.Mp4, Quality.BestAvailable, _directory);

        var result = await engine.DownloadAsync(item, null, cancellation.Token);

        Assert.False(runner.ExecutionTokenWasCancelled);
        Assert.True(File.Exists(result.FinalPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class LifecycleRunner(string finalExtension = ".mp4") : IProcessRunner
    {
        public IReadOnlyList<string> DownloadArguments { get; private set; } = [];

        public Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> arguments, Action<string>? stdout, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var args = arguments.ToArray();
            if (args.Contains("--dump-single-json"))
            {
                return Task.FromResult(new ProcessResult(0,
                    ["{\"id\":\"dQw4w9WgXcQ\",\"title\":\"Test video\",\"uploader\":\"Creator\",\"duration\":42.5,\"thumbnail\":\"https://i.ytimg.com/example.jpg\",\"width\":1920,\"height\":1080,\"filesize_approx\":100,\"formats\":[{\"format_id\":\"313\",\"ext\":\"webm\",\"vcodec\":\"vp9\",\"acodec\":\"none\",\"height\":2160,\"filesize\":160},{\"format_id\":\"137\",\"ext\":\"mp4\",\"vcodec\":\"avc1\",\"acodec\":\"none\",\"height\":1080,\"filesize\":80},{\"format_id\":\"140\",\"ext\":\"m4a\",\"vcodec\":\"none\",\"acodec\":\"mp4a\",\"filesize\":20},{\"format_id\":\"22\",\"ext\":\"mp4\",\"vcodec\":\"avc1\",\"acodec\":\"mp4a\",\"height\":720},{\"format_id\":\"18\",\"ext\":\"mp4\",\"vcodec\":\"avc1\",\"acodec\":\"mp4a\",\"height\":720}]}"], []));
            }

            DownloadArguments = args;
            var outputDirectory = args[Array.IndexOf(args, "--paths") + 1];
            var finalPath = Path.Combine(outputDirectory, $"Test video [dQw4w9WgXcQ]{finalExtension}");
            File.WriteAllBytes(finalPath, [0x00]);
            stdout?.Invoke("__FASTLOAD_PROGRESS__{\"status\":\"downloading\",\"downloaded_bytes\":50,\"total_bytes\":160,\"speed\":10,\"eta\":5,\"filename\":\"video.part\",\"format_id\":\"313\"}");
            stdout?.Invoke("__FASTLOAD_POSTPROCESS__{\"status\":\"started\",\"postprocessor\":\"Merger\"}");
            stdout?.Invoke("__FASTLOAD_FINAL__" + JsonSerializer.Serialize(new { filepath = finalPath }));
            return Task.FromResult(new ProcessResult(0, [], []));
        }
    }

    private sealed class FinalizationRunner(CancellationTokenSource externalCancellation, string outputDirectory) : IProcessRunner
    {
        public bool ExecutionTokenWasCancelled { get; private set; }

        public Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> arguments, Action<string>? stdout, CancellationToken ct)
        {
            var args = arguments.ToArray();
            if (args.Contains("--dump-single-json"))
            {
                return Task.FromResult(new ProcessResult(0,
                    ["{\"id\":\"dQw4w9WgXcQ\",\"title\":\"Title\",\"formats\":[{\"format_id\":\"18\",\"ext\":\"mp4\",\"vcodec\":\"avc1\",\"acodec\":\"mp4a\",\"height\":720,\"filesize\":100}]}"], []));
            }

            var finalPath = Path.Combine(outputDirectory, "Title [dQw4w9WgXcQ].mp4");
            File.WriteAllBytes(finalPath, [0]);
            stdout?.Invoke("__FASTLOAD_POSTPROCESS__{\"status\":\"started\",\"postprocessor\":\"Merger\"}");
            externalCancellation.Cancel();
            ExecutionTokenWasCancelled = ct.IsCancellationRequested;
            stdout?.Invoke("__FASTLOAD_FINAL__" + JsonSerializer.Serialize(new { filepath = finalPath }));
            return Task.FromResult(new ProcessResult(0, [], []));
        }
    }
}

public sealed class JsonQueueStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FastLoad.Tests", Guid.NewGuid().ToString("N"));
    private string QueuePath => Path.Combine(_directory, "queue.json");

    [Fact]
    public async Task RoundTripsQueueIncludingUnicodeAndSelection()
    {
        var expected = Item(QueueStatus.Waiting) with { Title = "Türkçe İçerik", DownloadedBytes = 42, TotalBytes = 100 };
        var store = new JsonQueueStore(QueuePath);
        await store.SaveAsync([expected]);
        var actual = await store.LoadAsync();
        Assert.Equal([expected], actual);
    }

    [Theory]
    [InlineData(QueueStatus.DownloadingVideo)]
    [InlineData(QueueStatus.DownloadingAudio)]
    [InlineData(QueueStatus.Preparing)]
    [InlineData(QueueStatus.Downloading)]
    [InlineData(QueueStatus.Merging)]
    public async Task InterruptedWorkRecoversPaused(QueueStatus status)
    {
        var store = new JsonQueueStore(QueuePath);
        await store.SaveAsync([Item(status)]);
        var restored = Assert.Single(await store.LoadAsync());
        Assert.Equal(QueueStatus.Paused, restored.Status);
    }

    [Fact]
    public async Task MeaningfulSecondSaveKeepsRecoverableBackup()
    {
        var store = new JsonQueueStore(QueuePath);
        await store.SaveAsync([Item(QueueStatus.Waiting)]);
        await store.SaveAsync([Item(QueueStatus.Completed)]);
        Assert.True(File.Exists(QueuePath + ".bak"));
        Assert.Single(JsonSerializer.Deserialize<List<QueueItem>>(await File.ReadAllTextAsync(QueuePath + ".bak"))!);
    }

    [Fact]
    public async Task CorruptJsonIsQuarantinedAndQueueStartsEmpty()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(QueuePath, "{ definitely not json");
        var restored = await new JsonQueueStore(QueuePath).LoadAsync();
        Assert.Empty(restored);
        Assert.False(File.Exists(QueuePath));
        Assert.Single(Directory.GetFiles(_directory, "queue.json.corrupt-*"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static QueueItem Item(QueueStatus status) => new(
        Guid.NewGuid(), 1, "https://youtu.be/id", "id", "title", status,
        MediaFormat.Mp4Video, Quality.BestAvailable, "C:\\Downloads");
}

public sealed class RuntimeBootstrapperTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FastLoad.RuntimeTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task VerifiedPayloadIsPromotedAndReusedFromPrivateRuntime()
    {
        var application = Path.Combine(_directory, "app");
        var data = Path.Combine(_directory, "data");
        var tools = Path.Combine(application, "tools");
        Directory.CreateDirectory(tools);
        var files = new List<RuntimePayloadFile>();
        foreach (var name in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" })
        {
            var path = Path.Combine(tools, name);
            await File.WriteAllBytesAsync(path, System.Text.Encoding.UTF8.GetBytes(name));
            files.Add(new RuntimePayloadFile("tools/" + name,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path)))));
        }
        await File.WriteAllTextAsync(Path.Combine(application, "runtime-manifest.json"),
            JsonSerializer.Serialize(new RuntimePayloadManifest("test-1", files), new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        var bootstrapper = new RuntimeBootstrapper(application, data);
        var first = await bootstrapper.PrepareAsync();
        var second = await bootstrapper.PrepareAsync();

        Assert.Equal(first, second);
        Assert.StartsWith(Path.Combine(data, "runtime"), first, StringComparison.OrdinalIgnoreCase);
        Assert.All(files, file => Assert.True(File.Exists(Path.Combine(first, file.Path.Replace('/', Path.DirectorySeparatorChar)))));
    }

    [Fact]
    public async Task HashMismatchIsRejectedBeforePromotion()
    {
        var application = Path.Combine(_directory, "bad-app");
        var data = Path.Combine(_directory, "bad-data");
        Directory.CreateDirectory(Path.Combine(application, "tools"));
        await File.WriteAllBytesAsync(Path.Combine(application, "tools", "yt-dlp.exe"), [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(application, "runtime-manifest.json"), JsonSerializer.Serialize(
            new RuntimePayloadManifest("test-bad", [new RuntimePayloadFile("tools/yt-dlp.exe", new string('0', 64))])));

        await Assert.ThrowsAsync<InvalidDataException>(() => new RuntimeBootstrapper(application, data).PrepareAsync());
        Assert.False(File.Exists(Path.Combine(data, "runtime", "current.json")));
    }

    [Fact]
    public async Task CorruptCurrentRuntimeRollsBackToVerifiedPreviousRuntime()
    {
        var application = Path.Combine(_directory, "rollback-app");
        var data = Path.Combine(_directory, "rollback-data");
        var runtime = Path.Combine(data, "runtime");
        var current = Path.Combine(runtime, "engine-current");
        var previous = Path.Combine(runtime, "engine-previous");
        Directory.CreateDirectory(application);
        Directory.CreateDirectory(Path.Combine(current, "tools"));
        Directory.CreateDirectory(Path.Combine(previous, "tools"));
        var files = new List<RuntimePayloadFile>();
        foreach (var name in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" })
        {
            var path = Path.Combine(previous, "tools", name);
            await File.WriteAllTextAsync(path, name);
            files.Add(new RuntimePayloadFile("tools/" + name,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path)))));
            await File.WriteAllTextAsync(Path.Combine(current, "tools", name), "tampered");
        }
        await File.WriteAllTextAsync(Path.Combine(previous, "runtime-manifest.json"),
            JsonSerializer.Serialize(new RuntimePayloadManifest("previous", files)));
        await File.WriteAllTextAsync(Path.Combine(current, "runtime-manifest.json"),
            JsonSerializer.Serialize(new RuntimePayloadManifest("current", files)));
        await File.WriteAllTextAsync(Path.Combine(runtime, "current.json"),
            JsonSerializer.Serialize(new RuntimePointer("engine-current", "current", "engine-previous")));

        var selected = await new RuntimeBootstrapper(application, data).PrepareAsync();

        Assert.Equal(previous, selected);
        var pointer = JsonSerializer.Deserialize<RuntimePointer>(await File.ReadAllTextAsync(Path.Combine(runtime, "current.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("engine-previous", pointer!.DirectoryName);
    }

    [Fact]
    public async Task ManifestPathTraversalIsRejected()
    {
        var application = Path.Combine(_directory, "traversal-app");
        var data = Path.Combine(_directory, "traversal-data");
        Directory.CreateDirectory(application);
        await File.WriteAllTextAsync(Path.Combine(application, "runtime-manifest.json"), JsonSerializer.Serialize(
            new RuntimePayloadManifest("test", [new RuntimePayloadFile("../escape.exe", new string('0', 64))])));

        await Assert.ThrowsAsync<InvalidDataException>(() => new RuntimeBootstrapper(application, data).PrepareAsync());

        Assert.False(File.Exists(Path.Combine(data, "escape.exe")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
