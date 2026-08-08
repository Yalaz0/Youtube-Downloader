using FastLoad.Core;
using FastLoad.Infrastructure;
using CoreDownloadResult = FastLoad.Core.DownloadResult;

namespace FastLoad.App.Services;

public sealed class DownloadEngineAdapter(IMediaDownloadEngine inner) : IDownloadEngine, IPreviewProvider
{
    public Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken cancellationToken) =>
        inner.GetPlaylistEntriesAsync(url, cancellationToken);

    public async Task<PreviewData?> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        var metadata = await inner.GetMetadataAsync(url, cancellationToken).ConfigureAwait(false);
        var thumbnail = Uri.TryCreate(metadata.ThumbnailUrl, UriKind.Absolute, out var candidate) && candidate.Scheme == Uri.UriSchemeHttps
            ? candidate
            : null;
        return new PreviewData(
            url,
            metadata.Id,
            metadata.Title,
            metadata.Uploader,
            metadata.DurationSeconds is >= 0 ? TimeSpan.FromSeconds(metadata.DurationSeconds.Value) : null,
            thumbnail,
            metadata.AvailableVideoHeights ?? [],
            metadata.SizeBytes);
    }

    public async Task<CoreDownloadResult> DownloadAsync(
        QueueItem item, IProgress<DownloadEvent> progress, CancellationToken cancellationToken)
    {
        progress.Report(new DownloadEvent(QueueStatus.FetchingMetadata));
        var metadata = await inner.GetMetadataAsync(item.Url, cancellationToken).ConfigureAwait(false);
        var resolution = metadata.Width is > 0 && metadata.Height is > 0 ? $"{metadata.Width}×{metadata.Height}" : null;
        var enriched = item with
        {
            MediaId = metadata.Id,
            Title = metadata.Title,
            Resolution = resolution
        };
        var transferStatus = enriched.EffectiveOutputMode == OutputMode.AudioMp3 ? QueueStatus.DownloadingAudio : QueueStatus.DownloadingVideo;
        progress.Report(new DownloadEvent(transferStatus,
            Title: enriched.Title, Resolution: enriched.Resolution));

        try
        {
            DownloadEvent? lastProgress = null;
            var result = await inner.DownloadAsync(enriched, update =>
            {
                lastProgress = Map(update, enriched);
                progress.Report(lastProgress);
            }, cancellationToken)
                .ConfigureAwait(false);
            progress.Report(new DownloadEvent(QueueStatus.Completed,
                lastProgress?.DownloadedBytes ?? 0, lastProgress?.TotalBytes,
                Title: enriched.Title, Resolution: enriched.Resolution, FinalPath: result.FinalPath));
            return new CoreDownloadResult(true, false, result.FinalPath, null);
        }
        catch (OperationCanceledException)
        {
            return new CoreDownloadResult(false, true, null, null);
        }
        catch (Exception ex)
        {
            return new CoreDownloadResult(false, false, null, ex.Message);
        }
    }

    private static DownloadEvent Map(ProgressUpdate update, QueueItem item)
    {
        var status = update.Status.Contains("convert", StringComparison.OrdinalIgnoreCase)
            ? QueueStatus.Converting
            : update.Status.Contains("post", StringComparison.OrdinalIgnoreCase)
                ? QueueStatus.Merging
                : item.EffectiveOutputMode == OutputMode.AudioMp3 ? QueueStatus.DownloadingAudio : QueueStatus.DownloadingVideo;
        var certainty = update.Certainty != ProgressCertainty.Unknown
            ? update.Certainty
            : update.EstimatedTotalBytes is > 0 ? ProgressCertainty.Estimated
            : update.TotalBytes is > 0 ? ProgressCertainty.Exact : ProgressCertainty.Unknown;
        var exactTotal = certainty == ProgressCertainty.Exact ? update.TotalBytes : null;
        var estimatedTotal = certainty == ProgressCertainty.Estimated
            ? update.EstimatedTotalBytes ?? update.TotalBytes
            : update.EstimatedTotalBytes;
        return new DownloadEvent(status, update.DownloadedBytes, exactTotal,
            update.SpeedBytesPerSecond, update.EtaSeconds, item.Title, item.Resolution,
            ProgressFile: update.Filename, EstimatedTotalBytes: estimatedTotal,
            Certainty: certainty);
    }
}

public sealed class QueueStoreAdapter(JsonQueueStore inner) : IQueueStore
{
    public Task<IReadOnlyList<QueueItem>> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);
    public Task SaveAsync(IEnumerable<QueueItem> items, CancellationToken cancellationToken = default) => inner.SaveAsync(items, cancellationToken);
}

public sealed class PreferencesStoreAdapter(JsonPreferencesStore inner, string defaultOutputDirectory) : IPreferencesStore
{
    public async Task<AppPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        var value = await inner.LoadAsync(cancellationToken).ConfigureAwait(false);
        return value is null
            ? new AppPreferences(defaultOutputDirectory, 2)
            : new AppPreferences(value.OutputDirectory, value.ConcurrentDownloads is >= 1 and <= 4 ? value.ConcurrentDownloads : 2);
    }

    public Task SaveAsync(AppPreferences preferences, CancellationToken cancellationToken = default) =>
        inner.SaveAsync(new UserPreferences(preferences.OutputDirectory, preferences.ConcurrentDownloads), cancellationToken);
}
