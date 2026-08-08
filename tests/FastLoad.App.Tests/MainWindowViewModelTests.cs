using System.Diagnostics;
using FastLoad.App.Services;
using FastLoad.App.ViewModels;
using FastLoad.Core;
using FastLoad.Infrastructure;
using Xunit;

namespace FastLoad.App.Tests;

public sealed class MainWindowViewModelTests
{
    [Theory]
    [InlineData(0, false, false, "Stop all", false)]
    [InlineData(1, false, false, "Finalizing", false)]
    [InlineData(2, true, false, "Stop all", true)]
    [InlineData(0, false, true, "Resume all", true)]
    public void GlobalStopResumeStateIsTruthful(int running, bool pausable, bool paused, string label, bool enabled)
    {
        var state = MainWindowViewModel.CalculateGlobalControlState(running, pausable, paused);
        Assert.Equal(label, state.Label);
        Assert.Equal(enabled, state.CanExecute);
    }

    [Fact]
    public async Task AddCommandReturnsWhileDownloadRunsAndStopResumeRestarts()
    {
        var engine = new BlockingEngine();
        using var viewModel = Create(engine);
        viewModel.InputText = "https://youtu.be/dQw4w9WgXcQ";
        viewModel.AddAndDownloadCommand.Execute(null);
        await UntilAsync(() => viewModel.Items.Count == 1 && engine.CallCount == 1);

        viewModel.InputText = "https://youtu.be/aqz-KE-bpKQ";
        await UntilAsync(() => viewModel.AddAndDownloadCommand.CanExecute(null));
        var item = viewModel.Items[0];
        item.PauseResumeCommand.Execute(null);
        await UntilAsync(() => item.Status == QueueStatus.Paused);
        item.PauseResumeCommand.Execute(null);
        await UntilAsync(() => engine.CallCount == 2);
    }

    [Fact]
    public async Task SuccessfulAddConfirmationDoesNotUseErrorTone()
    {
        using var viewModel = Create(new BlockingEngine());
        viewModel.InputText = "https://youtu.be/dQw4w9WgXcQ";

        viewModel.AddAndDownloadCommand.Execute(null);
        await UntilAsync(() => viewModel.Items.Count == 1);

        Assert.False(viewModel.MessageIsError);
        Assert.Equal("Added 1 download(s).", viewModel.Message);
    }

    [Fact]
    public async Task EntirePlaylistAddsExpandedUniqueEntries()
    {
        var engine = new BlockingEngine
        {
            PlaylistEntries =
            [
                new("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "One"),
                new("https://youtu.be/aqz-KE-bpKQ", "aqz-KE-bpKQ", "Two")
            ]
        };
        using var viewModel = Create(engine);
        viewModel.SelectedPlaylistMode = "Entire playlist";
        viewModel.InputText = "https://youtube.com/playlist?list=PL123456";
        viewModel.AddAndDownloadCommand.Execute(null);

        await UntilAsync(() => viewModel.Items.Count == 2);
        Assert.Equal(["One", "Two"], viewModel.Items.Select(x => x.Title));
    }

    [Fact]
    public async Task ExactVideoHeightIsPersistedIntoQueuedJob()
    {
        var engine = new BlockingEngine();
        using var viewModel = Create(engine);
        viewModel.SelectedDisplayQuality = "2160p";
        viewModel.InputText = "https://youtu.be/dQw4w9WgXcQ";

        viewModel.AddAndDownloadCommand.Execute(null);
        await UntilAsync(() => engine.LastItem is not null);

        Assert.Equal(OutputMode.VideoMp4, engine.LastItem!.EffectiveOutputMode);
        Assert.Equal(2160, engine.LastItem.EffectiveVideoHeight);
    }

    [Fact]
    public async Task Mp3BitrateIsPersistedAndUsesAudioMode()
    {
        var engine = new BlockingEngine();
        using var viewModel = Create(engine);
        viewModel.SelectAudioCommand.Execute(null);
        viewModel.SelectedDisplayQuality = "320 kbps";
        viewModel.InputText = "https://youtu.be/dQw4w9WgXcQ";

        viewModel.AddAndDownloadCommand.Execute(null);
        await UntilAsync(() => engine.LastItem is not null);

        Assert.Equal(OutputMode.AudioMp3, engine.LastItem!.EffectiveOutputMode);
        Assert.Equal(AudioBitrate.K320, engine.LastItem.AudioBitrate);
    }

    [Fact]
    public async Task RestoresFiveHundredItemsWithoutRebuildingCollection()
    {
        var items = Enumerable.Range(1, 500).Select(i => new QueueItem(
            Guid.NewGuid(), i, $"https://youtu.be/id{i:000000}", $"id{i:000000}", $"Title {i}", QueueStatus.Paused,
            MediaFormat.Mp4, Quality.BestAvailable, "C:\\Downloads")).ToArray();
        using var viewModel = Create(new BlockingEngine(), items);
        var stopwatch = Stopwatch.StartNew();

        await viewModel.InitializeAsync();

        stopwatch.Stop();
        Assert.Equal(500, viewModel.Items.Count);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Restore took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task AdapterTerminalEventRetainsFinalAggregateBytes()
    {
        var adapter = new DownloadEngineAdapter(new CompletingMediaEngine());
        var events = new List<DownloadEvent>();
        var item = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "Title",
            QueueStatus.Queued, MediaFormat.Mp4, Quality.BestAvailable, "C:\\Downloads");

        var result = await adapter.DownloadAsync(item, new ImmediateProgress<DownloadEvent>(events.Add), default);

        Assert.True(result.Success);
        var terminal = Assert.IsType<DownloadEvent>(events.Last());
        Assert.Equal(QueueStatus.Completed, terminal.Status);
        Assert.Equal(100, terminal.DownloadedBytes);
        Assert.Equal(100, terminal.TotalBytes);
    }

    [Fact]
    public void AddOnlyPreferenceChangesThePrimaryActionCopy()
    {
        using var viewModel = Create(new BlockingEngine());
        Assert.Equal("Add & download", viewModel.AddDownloadText);

        viewModel.AutoStart = false;

        Assert.Equal("Add to queue", viewModel.AddDownloadText);
    }

    [Fact]
    public async Task AdapterPreservesEstimatedTotalAndCertainty()
    {
        var adapter = new DownloadEngineAdapter(new EstimatedMediaEngine());
        var events = new List<DownloadEvent>();
        var item = new QueueItem(Guid.NewGuid(), 1, "https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", "Title",
            QueueStatus.Queued, MediaFormat.Mp4, Quality.BestAvailable, "C:\\Downloads");

        await adapter.DownloadAsync(item, new ImmediateProgress<DownloadEvent>(events.Add), default);

        var transfer = Assert.Single(events, x => x.EstimatedTotalBytes == 400);
        Assert.Null(transfer.TotalBytes);
        Assert.Equal(ProgressCertainty.Estimated, transfer.Certainty);
    }

    private static MainWindowViewModel Create(IDownloadEngine engine, IReadOnlyList<QueueItem>? items = null) =>
        new(engine, new MemoryQueueStore(items ?? []), new MemoryPreferences(), new FakeDesktop());

    private static async Task UntilAsync(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Condition was not reached.");
            await Task.Delay(20);
        }
    }

    private sealed class BlockingEngine : IDownloadEngine
    {
        private int _callCount;
        public int CallCount => _callCount;
        public QueueItem? LastItem { get; private set; }
        public IReadOnlyList<PlaylistEntry> PlaylistEntries { get; init; } = [];
        public Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken cancellationToken) => Task.FromResult(PlaylistEntries);
        public async Task<FastLoad.Core.DownloadResult> DownloadAsync(QueueItem item, IProgress<DownloadEvent> progress, CancellationToken cancellationToken)
        {
            LastItem = item;
            Interlocked.Increment(ref _callCount);
            progress.Report(new DownloadEvent(QueueStatus.DownloadingVideo, 1, 100));
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) { return new(false, true, null, null); }
            return new(true, false, item.FinalPath, null);
        }
    }

    private sealed class CompletingMediaEngine : IMediaDownloadEngine
    {
        public Task<MediaMetadata> GetMetadataAsync(string url, CancellationToken ct) => Task.FromResult(
            new MediaMetadata("dQw4w9WgXcQ", "Title", 1920, 1080, null, "mp4"));
        public Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PlaylistEntry>>([]);
        public Task<FastLoad.Infrastructure.DownloadResult> DownloadAsync(QueueItem item, Action<ProgressUpdate>? progress, CancellationToken ct)
        {
            progress?.Invoke(new ProgressUpdate("downloading", 100, 100, 10, 0, "job"));
            return Task.FromResult(new FastLoad.Infrastructure.DownloadResult("C:\\Downloads\\Title.mp4", []));
        }
    }

    private sealed class EstimatedMediaEngine : IMediaDownloadEngine
    {
        public Task<MediaMetadata> GetMetadataAsync(string url, CancellationToken ct) => Task.FromResult(
            new MediaMetadata("dQw4w9WgXcQ", "Title", 1920, 1080, null, "mp4"));
        public Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PlaylistEntry>>([]);
        public Task<FastLoad.Infrastructure.DownloadResult> DownloadAsync(QueueItem item, Action<ProgressUpdate>? progress, CancellationToken ct)
        {
            progress?.Invoke(new ProgressUpdate("downloading", 100, null, 10, 30, "job",
                EstimatedTotalBytes: 400, Certainty: ProgressCertainty.Estimated));
            return Task.FromResult(new FastLoad.Infrastructure.DownloadResult("C:\\Downloads\\Title.mp4", []));
        }
    }

    private sealed class ImmediateProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class MemoryQueueStore(IReadOnlyList<QueueItem> items) : IQueueStore
    {
        public Task<IReadOnlyList<QueueItem>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(items);
        public Task SaveAsync(IEnumerable<QueueItem> value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MemoryPreferences : IPreferencesStore
    {
        public Task<AppPreferences> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AppPreferences("C:\\Downloads", 2));
        public Task SaveAsync(AppPreferences preferences, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeDesktop : IDesktopServices
    {
        public string? GetClipboardText() => null;
        public string? ChooseFolder(string initialDirectory) => null;
        public void RevealFile(string path) { }
    }
}
