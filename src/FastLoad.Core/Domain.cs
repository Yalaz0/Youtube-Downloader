using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastLoad.Core;

public enum QueueStatus { Queued, Waiting = Queued, Preparing, FetchingMetadata, Downloading, DownloadingVideo, DownloadingAudio, Merging, Converting, Paused, Retrying, Completed, Cancelled, Failed }
public enum MediaFormat { Mp4, Mp4Video = Mp4, Mp3Audio }
public enum Quality { BestAvailable, P1080, P720, AudioOnly }
public enum OutputMode { VideoMp4, AudioMp3 }
public enum AudioBitrate { Best = 0, K320 = 320, K256 = 256, K192 = 192, K128 = 128 }
public enum ProgressCertainty { Unknown, Estimated, Exact }
public enum ProcessOutputSource { StandardOutput, StandardError }

public sealed record QueueItem(
    Guid Id, int Order, string Url, string? MediaId, string Title, QueueStatus Status,
    MediaFormat Format, Quality Quality, string OutputDirectory, long DownloadedBytes = 0,
    long? TotalBytes = null, double? SpeedBytesPerSecond = null, int? EtaSeconds = null,
    int RetryCount = 0, string? Error = null, string? FinalPath = null,
    string? Resolution = null, DateTimeOffset? AddedAt = null,
    OutputMode? OutputMode = null, int? VideoHeight = null,
    AudioBitrate AudioBitrate = AudioBitrate.Best,
    ProgressCertainty TotalCertainty = ProgressCertainty.Unknown)
{
    [JsonIgnore]
    public OutputMode EffectiveOutputMode => OutputMode ??
        (Format == MediaFormat.Mp3Audio || Quality == Quality.AudioOnly
            ? FastLoad.Core.OutputMode.AudioMp3
            : FastLoad.Core.OutputMode.VideoMp4);

    [JsonIgnore]
    public int? EffectiveVideoHeight => VideoHeight ?? Quality switch
    {
        Quality.P1080 => 1080,
        Quality.P720 => 720,
        _ => null
    };
}

public sealed record ProgressUpdate(
    string Status, long DownloadedBytes, long? TotalBytes, double? SpeedBytesPerSecond,
    int? EtaSeconds, string? Filename, int? FragmentIndex = null, int? FragmentCount = null,
    string? FormatId = null, long? EstimatedTotalBytes = null, double? ElapsedSeconds = null,
    ProgressCertainty Certainty = ProgressCertainty.Unknown)
{
    public string Phase => Status;
    public ProgressUpdate(long downloadedBytes, long? totalBytes, double? speedBytesPerSecond, int? etaSeconds, string? filename, string? status)
        : this(status ?? string.Empty, downloadedBytes, totalBytes, speedBytesPerSecond, etaSeconds, filename) { }
}

public sealed record GlobalProgress(long DownloadedBytes, long TotalBytes, int UnknownItems, int EstimatedItems = 0)
{
    public double? Fraction => TotalBytes <= 0 ? null : Math.Clamp((double)DownloadedBytes / TotalBytes, 0, 1);
    public bool IsExact => UnknownItems == 0 && EstimatedItems == 0;
}

public sealed record UrlParseResult(IReadOnlyList<Uri> Valid, IReadOnlyList<string> Invalid, int DuplicateCount);

public static class YouTubeUrl
{
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
        { "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com", "youtu.be" };

    public static bool TryNormalize(string input, out Uri? uri, out string? mediaId, out string? error)
    {
        uri = null; mediaId = null; error = null;
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var candidate) ||
            candidate.Scheme is not ("https" or "http") || !Hosts.Contains(candidate.IdnHost))
        { error = "Enter a valid YouTube link."; return false; }

        var builder = new UriBuilder(candidate) { Scheme = Uri.UriSchemeHttps, Port = -1, Fragment = string.Empty };
        uri = builder.Uri;
        mediaId = ExtractMediaId(uri);
        if (mediaId is null && GetPlaylistId(uri) is null) { uri = null; error = "The link does not identify a YouTube video or playlist."; return false; }
        return true;
    }

    public static UrlParseResult ParseMany(string input, IEnumerable<string>? existingUrls = null)
    {
        var seen = new HashSet<string>((existingUrls ?? []).Select(CanonicalKey), StringComparer.OrdinalIgnoreCase);
        var valid = new List<Uri>(); var invalid = new List<string>(); var duplicates = 0;
        foreach (var raw in input.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryNormalize(raw, out var uri, out _, out _)) { invalid.Add(raw); continue; }
            if (!seen.Add(CanonicalKey(uri!.AbsoluteUri))) { duplicates++; continue; }
            valid.Add(uri);
        }
        return new(valid, invalid, duplicates);
    }

    public static string CanonicalKey(string url)
    {
        if (TryNormalize(url, out var uri, out var id, out _)) return id is not null ? "video:" + id : "playlist:" + GetPlaylistId(uri!);
        return url.Trim();
    }

    public static string? GetPlaylistId(Uri uri)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                var value = Uri.UnescapeDataString(kv[1]);
                return value.Length is >= 6 and <= 128 && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? value : null;
            }
        }
        return null;
    }

    public static string? ExtractMediaId(Uri uri)
    {
        if (uri.IdnHost.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)) return ValidId(uri.AbsolutePath.Trim('/'));
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0] is "shorts" or "live" or "embed") return ValidId(parts[1]);
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals("v", StringComparison.OrdinalIgnoreCase)) return ValidId(Uri.UnescapeDataString(kv[1]));
        }
        return null;
    }

    private static string? ValidId(string value) => value.Length is >= 6 and <= 32 && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? value : null;
}

public static class FormatSelector
{
    // Prefer the highest video with AAC audio, which FFmpeg can stream-copy into a real MP4.
    // Fall back to an already combined MP4, then an MP4-video/M4A pair. There is no resolution cap.
    public const string Best = "bv*+ba[acodec^=mp4a]/b[ext=mp4]/bv*[ext=mp4]+ba[ext=m4a]";
    public static string Build(MediaFormat format, Quality quality) =>
        Build(format == MediaFormat.Mp3Audio || quality == Quality.AudioOnly ? OutputMode.AudioMp3 : OutputMode.VideoMp4,
            quality switch { Quality.P1080 => 1080, Quality.P720 => 720, _ => null });

    public static string Build(OutputMode mode, int? exactVideoHeight = null)
    {
        if (mode == OutputMode.AudioMp3) return "ba";
        if (exactVideoHeight is null) return Best;
        if (exactVideoHeight is < 1 or > 4320) throw new ArgumentOutOfRangeException(nameof(exactVideoHeight));
        var height = exactVideoHeight.Value.ToString(CultureInfo.InvariantCulture);
        return $"bv*[height={height}]+ba[acodec^=mp4a]/b[ext=mp4][height={height}]/bv*[ext=mp4][height={height}]+ba[ext=m4a]";
    }
}

public static class FileNamePolicy
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "CLOCK$", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    public static string SafeStem(string title, string mediaId, int maxLength = 180)
    {
        var invalid = Path.GetInvalidFileNameChars(); var builder = new StringBuilder(title.Length);
        foreach (var c in title.Normalize()) builder.Append(invalid.Contains(c) || char.IsControl(c) ? ' ' : c);
        var text = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        var deviceStem = text.Split('.', 2)[0];
        if (string.IsNullOrWhiteSpace(text) || Reserved.Contains(deviceStem)) text = "video";
        var suffix = $" [{mediaId}]"; var allowed = Math.Max(1, maxLength - suffix.Length);
        if (text.Length > allowed) text = text[..allowed].TrimEnd('.', ' ');
        return text + suffix;
    }

    public static string NextAvailablePath(string directory, string stem, string extension, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists; var ext = extension.StartsWith('.') ? extension : "." + extension;
        var candidate = Path.Combine(directory, stem + ext); if (!exists(candidate)) return candidate;
        for (var i = 2; i < 10_000; i++) { candidate = Path.Combine(directory, $"{stem} ({i}){ext}"); if (!exists(candidate)) return candidate; }
        throw new IOException("Unable to find an available output filename.");
    }
}

public static class QueueStateMachine
{
    private static readonly IReadOnlyDictionary<QueueStatus, QueueStatus[]> Allowed = new Dictionary<QueueStatus, QueueStatus[]>
    {
        [QueueStatus.Queued] = [QueueStatus.Preparing, QueueStatus.Cancelled],
        [QueueStatus.Preparing] = [QueueStatus.Downloading, QueueStatus.Failed, QueueStatus.Cancelled, QueueStatus.Paused],
        [QueueStatus.FetchingMetadata] = [QueueStatus.Downloading, QueueStatus.DownloadingVideo, QueueStatus.Failed, QueueStatus.Cancelled, QueueStatus.Paused],
        [QueueStatus.Downloading] = [QueueStatus.Merging, QueueStatus.Completed, QueueStatus.Failed, QueueStatus.Cancelled, QueueStatus.Paused],
        [QueueStatus.DownloadingVideo] = [QueueStatus.DownloadingAudio, QueueStatus.Merging, QueueStatus.Completed, QueueStatus.Failed, QueueStatus.Cancelled, QueueStatus.Paused],
        [QueueStatus.DownloadingAudio] = [QueueStatus.Merging, QueueStatus.Completed, QueueStatus.Failed, QueueStatus.Cancelled, QueueStatus.Paused],
        [QueueStatus.Merging] = [QueueStatus.Completed, QueueStatus.Failed, QueueStatus.Cancelled],
        [QueueStatus.Converting] = [QueueStatus.Completed, QueueStatus.Failed, QueueStatus.Cancelled],
        [QueueStatus.Paused] = [QueueStatus.Queued, QueueStatus.Cancelled],
        [QueueStatus.Retrying] = [QueueStatus.Queued, QueueStatus.Failed, QueueStatus.Cancelled],
        [QueueStatus.Failed] = [QueueStatus.Queued, QueueStatus.Cancelled],
        [QueueStatus.Completed] = [], [QueueStatus.Cancelled] = [QueueStatus.Queued]
    };
    public static bool CanTransition(QueueStatus from, QueueStatus to) => from == to || Allowed[from].Contains(to);
    public static QueueItem Transition(QueueItem item, QueueStatus to, string? error = null) =>
        CanTransition(item.Status, to) ? item with { Status = to, Error = error } : throw new InvalidOperationException($"Illegal queue transition: {item.Status} -> {to}.");
    public static QueueStatus NormalizeAfterRestart(QueueStatus state) => state is QueueStatus.Preparing or QueueStatus.FetchingMetadata or QueueStatus.Downloading or QueueStatus.DownloadingVideo or QueueStatus.DownloadingAudio or QueueStatus.Merging or QueueStatus.Converting or QueueStatus.Retrying ? QueueStatus.Paused : state;
}

public static class StructuredProgressParser
{
    public const string Prefix = "__FASTLOAD_PROGRESS__";
    public static bool TryParse(string line, out ProgressUpdate? update)
    {
        update = null;
        if (!line.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(line[Prefix.Length..]);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var downloaded = ReadInt64(root, "downloaded_bytes");
            if (downloaded is null) return false;
            var exact = ReadInt64(root, "total_bytes");
            var estimated = ReadInt64(root, "total_bytes_estimate");
            var total = exact ?? estimated;
            update = new ProgressUpdate(
                ReadString(root, "status") ?? string.Empty,
                Math.Max(0, downloaded.Value),
                total is > 0 ? total : null,
                ReadDouble(root, "speed"),
                ToInt32(ReadInt64(root, "eta")),
                ReadString(root, "filename"),
                ToInt32(ReadInt64(root, "fragment_index")),
                ToInt32(ReadInt64(root, "fragment_count")),
                ReadString(root, "format_id"),
                estimated is > 0 ? estimated : null,
                ReadDouble(root, "elapsed"),
                exact is > 0 ? ProgressCertainty.Exact : estimated is > 0 ? ProgressCertainty.Estimated : ProgressCertainty.Unknown);
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static long? ReadInt64(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : null;
    }

    internal static double? ReadDouble(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static int? ToInt32(long? value) => value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
}

public sealed record PostProcessUpdate(string Status, string? PostProcessor);

public static class StructuredPostProcessParser
{
    public const string Prefix = "__FASTLOAD_POSTPROCESS__";
    public static bool TryParse(string line, out PostProcessUpdate? update)
    {
        update = null;
        if (!line.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(line[Prefix.Length..]);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var status = StructuredProgressParser.ReadString(document.RootElement, "status");
            if (string.IsNullOrWhiteSpace(status)) return false;
            update = new(status, StructuredProgressParser.ReadString(document.RootElement, "postprocessor"));
            return true;
        }
        catch (JsonException) { return false; }
    }
}

public static class StructuredFinalPathParser
{
    public const string Prefix = "__FASTLOAD_FINAL__";
    public static bool TryParse(string line, out string? path)
    {
        path = null;
        if (!line.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(line[Prefix.Length..]);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            path = StructuredProgressParser.ReadString(document.RootElement, "filepath");
            return !string.IsNullOrWhiteSpace(path);
        }
        catch (JsonException) { return false; }
    }
}

public static class ProgressMath
{
    public static GlobalProgress Calculate(IEnumerable<QueueItem> source)
    {
        var items = source.Where(x => x.Status != QueueStatus.Cancelled).ToArray(); var known = items.Where(x => x.TotalBytes is > 0).ToArray();
        var estimated = known.Count(x => x.Status != QueueStatus.Completed && x.TotalCertainty != ProgressCertainty.Exact);
        return new(known.Sum(x => Math.Min(x.DownloadedBytes, x.TotalBytes!.Value)), known.Sum(x => x.TotalBytes!.Value), items.Length - known.Length, estimated);
    }
}

public sealed class MultiStreamProgress
{
    private readonly Dictionary<string, (long Downloaded, long? Total)> _streams = new(StringComparer.OrdinalIgnoreCase);
    public int StreamCount => _streams.Count;

    public (long Downloaded, long? Total) Update(string streamKey, long downloaded, long? total)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamKey);
        _streams[streamKey] = (Math.Max(0, downloaded), total is > 0 ? total : null);
        var combinedDownloaded = _streams.Values.Sum(x => x.Downloaded);
        long? combinedTotal = _streams.Values.All(x => x.Total is > 0)
            ? _streams.Values.Sum(x => x.Total!.Value)
            : null;
        return (combinedDownloaded, combinedTotal);
    }
}

public sealed record ExpectedStream(string Id, long? TotalBytes = null, ProgressCertainty Certainty = ProgressCertainty.Unknown);
public sealed record AggregatedProgress(
    long DownloadedBytes, long? TotalBytes, double? SpeedBytesPerSecond, int? EtaSeconds,
    ProgressCertainty Certainty, int CompletedStreams, int ExpectedStreams)
{
    public double? Fraction => TotalBytes is > 0
        ? Math.Clamp((double)DownloadedBytes / TotalBytes.Value, 0, CompletedStreams < ExpectedStreams ? .999999 : 1)
        : null;
}

/// <summary>Combines independently reported video/audio transfers into one monotonic job snapshot.</summary>
public sealed class WholeJobProgressAggregator
{
    private readonly Dictionary<string, StreamState> _streams = new(StringComparer.Ordinal);
    private long _lastDownloaded;

    public WholeJobProgressAggregator(IEnumerable<ExpectedStream>? expectedStreams = null) => Reset(expectedStreams);

    public void Reset(IEnumerable<ExpectedStream>? expectedStreams = null)
    {
        _streams.Clear();
        _lastDownloaded = 0;
        foreach (var stream in expectedStreams ?? [])
        {
            if (!string.IsNullOrWhiteSpace(stream.Id))
                _streams.TryAdd(stream.Id, new StreamState(0, stream.TotalBytes is > 0 ? stream.TotalBytes : null, 0, false,
                    stream.TotalBytes is > 0 ? stream.Certainty : ProgressCertainty.Unknown));
        }
    }

    public AggregatedProgress Update(ProgressUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var key = !string.IsNullOrWhiteSpace(update.FormatId) ? update.FormatId! : update.Filename ?? "default";
        _streams.TryGetValue(key, out var previous);
        var total = update.TotalBytes is > 0 ? update.TotalBytes : previous?.Total;
        var certainty = update.Certainty != ProgressCertainty.Unknown ? update.Certainty : previous?.Certainty ?? ProgressCertainty.Unknown;
        var downloaded = Math.Max(previous?.Downloaded ?? 0, update.DownloadedBytes);
        var completed = update.Status.Equals("finished", StringComparison.OrdinalIgnoreCase) || total is > 0 && downloaded >= total;
        _streams[key] = new StreamState(downloaded, total, Math.Max(0, update.SpeedBytesPerSecond ?? 0), completed, certainty);
        var sum = _streams.Values.Sum(static x => x.Downloaded);
        _lastDownloaded = Math.Max(_lastDownloaded, sum);
        var allKnown = _streams.Count > 0 && _streams.Values.All(static x => x.Total is > 0);
        var sumTotal = allKnown ? _streams.Values.Sum(static x => x.Total!.Value) : (long?)null;
        var speed = _streams.Values.Sum(static x => x.Speed);
        var remaining = sumTotal is > 0 ? Math.Max(0, sumTotal.Value - _lastDownloaded) : 0;
        var finished = _streams.Values.Count(static x => x.Completed);
        var aggregateCertainty = !allKnown
            ? ProgressCertainty.Unknown
            : _streams.Values.All(static x => x.Certainty == ProgressCertainty.Exact)
                ? ProgressCertainty.Exact
                : ProgressCertainty.Estimated;
        return new AggregatedProgress(
            _lastDownloaded, sumTotal, speed > 0 ? speed : null,
            speed > 0 && sumTotal is > 0 ? (int?)Math.Ceiling(remaining / speed) : null,
            aggregateCertainty,
            finished, _streams.Count);
    }

    private sealed record StreamState(long Downloaded, long? Total, double Speed, bool Completed, ProgressCertainty Certainty);
}

public static class RetryPolicy
{
    public static bool IsTransient(string message) => new[] { "timeout", "network", "429", "500", "502", "503", "504", "fragment" }.Any(x => message.Contains(x, StringComparison.OrdinalIgnoreCase));
    public static TimeSpan Backoff(int attempt, double jitterSeconds = .5) => TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Clamp(attempt, 0, 6))) + Math.Clamp(jitterSeconds, 0, 1));
}
