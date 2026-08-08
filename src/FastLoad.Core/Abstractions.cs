namespace FastLoad.Core;

public static class DownloadErrorCodes
{
    public const string SelectedQualityUnavailable = "FASTLOAD_SELECTED_QUALITY_UNAVAILABLE";
}

public sealed record DownloadEvent(
    QueueStatus Status, long DownloadedBytes = 0, long? TotalBytes = null,
    double? SpeedBytesPerSecond = null, int? EtaSeconds = null,
    string? Title = null, string? Resolution = null, string? FinalPath = null,
    string? Error = null, string? ProgressFile = null,
    long? EstimatedTotalBytes = null, ProgressCertainty Certainty = ProgressCertainty.Unknown);

public sealed record DownloadResult(bool Success, bool Cancelled, string? FinalPath, string? Error);

public interface IDownloadEngine
{
    Task<DownloadResult> DownloadAsync(QueueItem item, IProgress<DownloadEvent> progress, CancellationToken cancellationToken);
    Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken cancellationToken);
}

public sealed record PlaylistEntry(string Url, string MediaId, string Title);

public interface IQueueStore
{
    Task<IReadOnlyList<QueueItem>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IEnumerable<QueueItem> items, CancellationToken cancellationToken = default);
}

public sealed record AppPreferences(string OutputDirectory, int ConcurrentDownloads = 2);

public interface IPreferencesStore
{
    Task<AppPreferences> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppPreferences preferences, CancellationToken cancellationToken = default);
}

public sealed class QueueScheduler
{
    private readonly SemaphoreSlim _slots;
    public QueueScheduler(int concurrency) => _slots = new(Math.Clamp(concurrency, 1, 4));
    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await operation(cancellationToken).ConfigureAwait(false); }
        finally { _slots.Release(); }
    }
}
