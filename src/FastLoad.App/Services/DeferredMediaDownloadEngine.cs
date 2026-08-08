using FastLoad.Core;
using FastLoad.Infrastructure;

namespace FastLoad.App.Services;

/// <summary>Keeps first paint independent from runtime verification/extraction.</summary>
public sealed class DeferredMediaDownloadEngine(Task<IMediaDownloadEngine> engine) : IMediaDownloadEngine
{
    private readonly Task<IMediaDownloadEngine> _engine = engine;

    public async Task<MediaMetadata> GetMetadataAsync(string url, CancellationToken ct) =>
        await (await _engine.WaitAsync(ct).ConfigureAwait(false)).GetMetadataAsync(url, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken ct) =>
        await (await _engine.WaitAsync(ct).ConfigureAwait(false)).GetPlaylistEntriesAsync(url, ct).ConfigureAwait(false);

    public async Task<FastLoad.Infrastructure.DownloadResult> DownloadAsync(QueueItem item, Action<ProgressUpdate>? progress, CancellationToken ct) =>
        await (await _engine.WaitAsync(ct).ConfigureAwait(false)).DownloadAsync(item, progress, ct).ConfigureAwait(false);
}
