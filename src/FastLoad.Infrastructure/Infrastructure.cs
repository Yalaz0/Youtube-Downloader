using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FastLoad.Core;

namespace FastLoad.Infrastructure;

public sealed record ProcessResult(
    int ExitCode,
    IReadOnlyList<string> StandardOutput,
    IReadOnlyList<string> StandardError);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<string>? stdout,
        CancellationToken ct);

    Task<ProcessResult> RunObservedAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<ProcessOutputSource, string>? output,
        CancellationToken ct) =>
        RunAsync(fileName, arguments,
            output is null ? null : line => output(ProcessOutputSource.StandardOutput, line), ct);
}

/// <summary>Runs one directly-owned process without a shell and retains only bounded diagnostic tails.</summary>
public sealed class ProcessRunner(int retainedLineLimit = 512) : IProcessRunner
{
    private readonly int _retainedLineLimit = retainedLineLimit > 0
        ? retainedLineLimit
        : throw new ArgumentOutOfRangeException(nameof(retainedLineLimit));

    public async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<string>? stdout,
        CancellationToken ct) =>
        await RunCoreAsync(fileName, arguments,
            stdout is null ? null : (source, line) =>
            {
                if (source == ProcessOutputSource.StandardOutput) stdout(line);
            }, ct).ConfigureAwait(false);

    public Task<ProcessResult> RunObservedAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<ProcessOutputSource, string>? output,
        CancellationToken ct) => RunCoreAsync(fileName, arguments, output, ct);

    private async Task<ProcessResult> RunCoreAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<ProcessOutputSource, string>? observer,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ct.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument ?? throw new ArgumentException("A process argument was null.", nameof(arguments)));
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Could not start {Path.GetFileName(fileName)}.");
        }

        var standardOutput = new BoundedLineBuffer(_retainedLineLimit);
        var errors = new BoundedLineBuffer(_retainedLineLimit);
        var stdoutTask = PumpAsync(process.StandardOutput, standardOutput, observer, ProcessOutputSource.StandardOutput);
        var stderrTask = PumpAsync(process.StandardError, errors, observer, ProcessOutputSource.StandardError);

        using var cancellationRegistration = ct.Register(static state =>
        {
            var ownedProcess = (Process)state!;
            try
            {
                if (!ownedProcess.HasExited)
                {
                    ownedProcess.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // The process exited between the check and Kill.
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Exit/kill races are resolved by the awaited process completion below.
            }
        }, process);

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new ProcessResult(process.ExitCode, standardOutput.Snapshot(), errors.Snapshot());
    }

    private static async Task PumpAsync(
        StreamReader reader,
        BoundedLineBuffer destination,
        Action<ProcessOutputSource, string>? observer,
        ProcessOutputSource source)
    {
        while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
        {
            destination.Add(line);
            if (observer is not null)
            {
                try
                {
                    observer(source, line);
                }
                catch (Exception exception) when (exception is not StackOverflowException and not OutOfMemoryException)
                {
                    // Consumer failures must not strand the child process or its redirected pipes.
                }
            }
        }
    }

    private sealed class BoundedLineBuffer(int capacity)
    {
        private readonly Queue<string> _lines = new(capacity);

        public void Add(string line)
        {
            if (_lines.Count == capacity)
            {
                _lines.Dequeue();
            }

            _lines.Enqueue(line);
        }

        public IReadOnlyList<string> Snapshot() => [.. _lines];
    }
}

public sealed class ToolLocator
{
    private readonly string[] _searchDirectories;

    public ToolLocator(string? applicationDirectory = null)
    {
        var baseDirectory = Path.GetFullPath(applicationDirectory ?? AppContext.BaseDirectory);
        var candidates = new List<string>
        {
            Path.Combine(baseDirectory, "tools"),
            baseDirectory
        };

        var current = new DirectoryInfo(baseDirectory);
        for (var depth = 0; depth < 7 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "vendor", "tools"));
            candidates.Add(Path.Combine(current.FullName, "vendor"));
        }

        _searchDirectories = candidates
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string YtDlpPath => ResolveRequired("yt-dlp.exe");
    public string FfmpegPath => ResolveRequired("ffmpeg.exe");
    public string FfprobePath => ResolveRequired("ffprobe.exe");

    public string ResolveRequired(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
        {
            throw new ArgumentException("A tool name, not a path, is required.", nameof(fileName));
        }

        foreach (var directory in _searchDirectories)
        {
            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        throw new FileNotFoundException(
            $"FastLoad could not find {fileName}. Re-extract the complete portable ZIP.",
            fileName);
    }
}

public static class SafeOutputPath
{
    public const string YtDlpTemplate = "%(title).160B [%(id)s].%(ext)s";

    public static string PrepareDirectory(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (!Path.IsPathFullyQualified(outputDirectory) || IsDevicePath(outputDirectory))
        {
            throw new ArgumentException("The output directory must be a normal absolute path.", nameof(outputDirectory));
        }

        var fullPath = Path.GetFullPath(outputDirectory);
        EnsureNoReparsePoints(fullPath);
        Directory.CreateDirectory(fullPath);
        EnsureNoReparsePoints(fullPath);
        return fullPath;
    }

    public static string EnsureContained(string outputDirectory, string candidatePath)
    {
        if (!Path.IsPathFullyQualified(outputDirectory) || IsDevicePath(outputDirectory)
            || !Path.IsPathFullyQualified(candidatePath) || IsDevicePath(candidatePath))
        {
            throw new InvalidDataException("The downloader returned an invalid final path.");
        }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var candidate = Path.GetFullPath(candidatePath);
        var relative = Path.GetRelativePath(root, candidate);
        if (Path.IsPathFullyQualified(relative)
            || relative.Equals("..", StringComparison.Ordinal)
            || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The downloader returned a path outside the selected output directory.");
        }

        EnsureNoReparsePoints(root);
        EnsureNoReparsePoints(candidate);
        return candidate;
    }

    private static bool IsDevicePath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal);

    private static void EnsureNoReparsePoints(string path)
    {
        var fullPath = Path.GetFullPath(path);
        DirectoryInfo? current;
        if (File.Exists(fullPath))
        {
            var file = new FileInfo(fullPath);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The output path cannot pass through a symbolic link or junction.");
            current = file.Directory;
        }
        else
        {
            var directory = new DirectoryInfo(fullPath);
            current = directory.Exists ? directory : directory.Parent;
        }

        for (; current is not null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The output directory cannot pass through a symbolic link or junction.");
        }
    }
}

public static class YtDlpArguments
{
    private const string DownloadProgress = "download:__FASTLOAD_PROGRESS__%(progress)j";
    private const string PostProcessProgress = "postprocess:__FASTLOAD_POSTPROCESS__%(progress)j";
    private const string FinalPath = "after_move:__FASTLOAD_FINAL__{\"filepath\":%(filepath)j}";

    public static IReadOnlyList<string> Metadata(string url) =>
    [
        "--no-config", "--no-playlist", "--skip-download", "--dump-single-json",
        "--no-warnings", "--", url
    ];

    public static IReadOnlyList<string> Playlist(string url) =>
    [
        "--no-config", "--flat-playlist", "--skip-download", "--dump-single-json",
        "--no-warnings", "--", url
    ];

    // Kept for callers/tests that supply their own safe output template.
    public static IReadOnlyList<string> Download(QueueItem item, string template)
    {
        var directory = Path.GetDirectoryName(template);
        return BuildDownload(item, string.IsNullOrWhiteSpace(directory) ? item.OutputDirectory : directory,
            Path.GetFileName(template), ffmpegDirectory: null);
    }

    public static IReadOnlyList<string> BuildDownload(
        QueueItem item,
        string outputDirectory,
        string template,
        string? ffmpegDirectory,
        string? resolvedFormatSelector = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        if (Path.GetFileName(template) != template)
        {
            throw new ArgumentException("The output template must not contain a directory.", nameof(template));
        }

        var arguments = new List<string>
        {
            "--no-config", "--no-playlist", "--continue", "--part", "--no-overwrites",
            "--windows-filenames", "--trim-filenames", "190", "--progress", "--newline",
            "--progress-delta", "0.15", "--progress-template", DownloadProgress,
            "--progress-template", PostProcessProgress, "--print", FinalPath,
            "--retries", "3", "--fragment-retries", "3", "--file-access-retries", "3",
            "--retry-sleep", "exp=1:8", "--concurrent-fragments", "6",
            "--paths", outputDirectory, "-o", template,
            "-f", resolvedFormatSelector ?? FormatSelector.Build(item.EffectiveOutputMode, item.EffectiveVideoHeight)
        };

        if (!string.IsNullOrWhiteSpace(ffmpegDirectory))
        {
            arguments.Add("--ffmpeg-location");
            arguments.Add(ffmpegDirectory);
        }

        if (item.EffectiveOutputMode == OutputMode.AudioMp3)
        {
            arguments.AddRange(["--extract-audio", "--audio-format", "mp3", "--audio-quality", AudioQuality(item.AudioBitrate), "--embed-metadata"]);
        }
        else
        {
            // This remuxes without re-encoding and also covers a pre-merged WebM fallback.
            arguments.AddRange(["--merge-output-format", "mp4", "--remux-video", "mp4"]);
        }

        // Ends option parsing, so even a malicious URL remains one inert argv element.
        arguments.Add("--");
        arguments.Add(item.Url);
        return arguments;
    }

    private static string AudioQuality(AudioBitrate bitrate) => bitrate switch
    {
        AudioBitrate.K320 => "320K",
        AudioBitrate.K256 => "256K",
        AudioBitrate.K192 => "192K",
        AudioBitrate.K128 => "128K",
        _ => "0"
    };
}

public sealed record MediaFormatMetadata(
    string Id, string? Extension, string? VideoCodec, string? AudioCodec,
    int? Width, int? Height, double? FramesPerSecond, long? SizeBytes,
    long? ApproximateSizeBytes, string? Protocol = null)
{
    public bool HasVideo => !string.IsNullOrWhiteSpace(VideoCodec) && !VideoCodec.Equals("none", StringComparison.OrdinalIgnoreCase);
    public bool HasAudio => !string.IsNullOrWhiteSpace(AudioCodec) && !AudioCodec.Equals("none", StringComparison.OrdinalIgnoreCase);
    public long? EffectiveSizeBytes => SizeBytes ?? ApproximateSizeBytes;
}

public sealed record MediaThumbnail(string Url, int? Width, int? Height);

public sealed record MediaMetadata(
    string Id,
    string Title,
    int? Width,
    int? Height,
    long? SizeBytes,
    string? Extension,
    string? Uploader = null,
    double? DurationSeconds = null,
    string? ThumbnailUrl = null,
    IReadOnlyList<MediaThumbnail>? Thumbnails = null,
    IReadOnlyList<MediaFormatMetadata>? Formats = null,
    IReadOnlyList<int>? AvailableVideoHeights = null);

public sealed record DownloadResult(string FinalPath, IReadOnlyList<string> DiagnosticTail);

public interface IMediaDownloadEngine
{
    Task<MediaMetadata> GetMetadataAsync(string url, CancellationToken ct);
    Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken ct);
    Task<DownloadResult> DownloadAsync(QueueItem item, Action<ProgressUpdate>? progress, CancellationToken ct);
}

public sealed class YtDlpMediaDownloadEngine(IProcessRunner runner, ToolLocator tools) : IMediaDownloadEngine
{
    public async Task<IReadOnlyList<PlaylistEntry>> GetPlaylistEntriesAsync(string url, CancellationToken ct)
    {
        url = NormalizeYouTubeUrl(url);
        var result = await runner.RunAsync(tools.YtDlpPath, YtDlpArguments.Playlist(url), null, ct).ConfigureAwait(false);
        EnsureSuccess(result, "read the playlist");
        var json = result.StandardOutput.LastOrDefault(static line => line.StartsWith('{'))
            ?? throw new InvalidDataException("yt-dlp did not return playlist information.");
        var playlist = JsonSerializer.Deserialize<YtDlpPlaylist>(json)
            ?? throw new InvalidDataException("yt-dlp returned empty playlist information.");
        var entries = new List<PlaylistEntry>();
        foreach (var entry in playlist.Entries ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.Id)) continue;
            var candidate = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(entry.Id)}";
            if (!YouTubeUrl.TryNormalize(candidate, out var normalized, out var mediaId, out _) || mediaId is null) continue;
            entries.Add(new PlaylistEntry(normalized!.AbsoluteUri, mediaId, string.IsNullOrWhiteSpace(entry.Title) ? mediaId : entry.Title));
            if (entries.Count >= 5000) break;
        }
        return entries;
    }

    public async Task<MediaMetadata> GetMetadataAsync(string url, CancellationToken ct)
    {
        url = NormalizeYouTubeUrl(url);
        var result = await runner.RunAsync(tools.YtDlpPath, YtDlpArguments.Metadata(url), null, ct)
            .ConfigureAwait(false);
        EnsureSuccess(result, "read video information");

        var json = result.StandardOutput.LastOrDefault(static line => line.StartsWith('{'))
            ?? throw new InvalidDataException("yt-dlp did not return video information.");
        var metadata = JsonSerializer.Deserialize<YtDlpMetadata>(json)
            ?? throw new InvalidDataException("yt-dlp returned empty video information.");
        if (string.IsNullOrWhiteSpace(metadata.Id) || string.IsNullOrWhiteSpace(metadata.Title))
        {
            throw new InvalidDataException("yt-dlp returned incomplete video information.");
        }

        var formats = (metadata.Formats ?? [])
            .Where(static format => !string.IsNullOrWhiteSpace(format.Id))
            .Select(static format => new MediaFormatMetadata(
                format.Id!, format.Extension, format.VideoCodec, format.AudioCodec,
                format.Width, format.Height, format.FramesPerSecond, format.FileSize,
                format.FileSizeApprox, format.Protocol))
            .ToArray();
        var thumbnails = (metadata.Thumbnails ?? [])
            .Where(static thumbnail => Uri.TryCreate(thumbnail.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            .Select(static thumbnail => new MediaThumbnail(thumbnail.Url!, thumbnail.Width, thumbnail.Height))
            .ToArray();
        var thumbnailUrl = Uri.TryCreate(metadata.Thumbnail, UriKind.Absolute, out var primaryThumbnail) &&
            primaryThumbnail.Scheme == Uri.UriSchemeHttps ? metadata.Thumbnail : thumbnails.LastOrDefault()?.Url;
        var hasCompatibleAudioOnly = formats.Any(static format => format.HasAudio && !format.HasVideo &&
            (format.AudioCodec?.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase) == true ||
             format.Extension?.Equals("m4a", StringComparison.OrdinalIgnoreCase) == true));
        var heights = formats.Where(format => format.HasVideo && format.Height is > 0 && IsMp4CompatibleVideo(format) &&
                (format.HasAudio || hasCompatibleAudioOnly))
            .Select(static format => format.Height!.Value).Distinct().OrderDescending().ToArray();

        return new MediaMetadata(
            metadata.Id,
            metadata.Title,
            metadata.Width,
            metadata.Height,
            metadata.FileSize ?? metadata.FileSizeApprox,
            metadata.Extension,
            metadata.Uploader ?? metadata.Channel,
            metadata.Duration,
            thumbnailUrl,
            thumbnails,
            formats,
            heights);
    }

    public async Task<DownloadResult> DownloadAsync(
        QueueItem item,
        Action<ProgressUpdate>? progress,
        CancellationToken ct)
    {
        item = item with { Url = NormalizeYouTubeUrl(item.Url) };
        var outputDirectory = SafeOutputPath.PrepareDirectory(item.OutputDirectory);
        var ffmpegDirectory = Path.GetDirectoryName(tools.FfmpegPath)
            ?? throw new InvalidOperationException("FFmpeg has no parent directory.");
        string? finalPath = null;
        var metadata = await GetMetadataAsync(item.Url, ct).ConfigureAwait(false);
        var streamPlan = BuildStreamPlan(metadata, item);
        var aggregator = new WholeJobProgressAggregator(streamPlan.Streams);
        AggregatedProgress? aggregate = null;
        var observerGate = new object();
        var finalizationStarted = false;
        using var executionCancellation = new CancellationTokenSource();
        using var cancellationRegistration = ct.Register(() =>
        {
            lock (observerGate)
            {
                if (!finalizationStarted) executionCancellation.Cancel();
            }
        });

        void Observe(ProcessOutputSource source, string line)
        {
            _ = source; // Protocol frames are accepted from either redirected stream.
            lock (observerGate)
            {
                if (StructuredProgressParser.TryParse(line, out var update) && update is not null)
                {
                    if (string.IsNullOrWhiteSpace(update.FormatId))
                        update = update with { FormatId = InferFormatId(update.Filename, streamPlan.Streams) };
                    aggregate = aggregator.Update(update);
                    progress?.Invoke(update with
                    {
                        DownloadedBytes = aggregate.DownloadedBytes,
                        TotalBytes = aggregate.TotalBytes,
                        SpeedBytesPerSecond = aggregate.SpeedBytesPerSecond,
                        EtaSeconds = aggregate.EtaSeconds,
                        Filename = "job",
                        FormatId = "job",
                        Certainty = aggregate.Certainty
                    });
                    return;
                }

                if (StructuredPostProcessParser.TryParse(line, out var postProcess) && postProcess is not null)
                {
                    finalizationStarted = true;
                    var phase = postProcess.PostProcessor?.Contains("ExtractAudio", StringComparison.OrdinalIgnoreCase) == true
                        ? "converting"
                        : "postprocessing";
                    progress?.Invoke(new ProgressUpdate(
                        phase, aggregate?.DownloadedBytes ?? 0, aggregate?.TotalBytes,
                        null, null, "job", FormatId: "job", Certainty: aggregate?.Certainty ?? ProgressCertainty.Unknown));
                    return;
                }

                if (StructuredFinalPathParser.TryParse(line, out var reported) && reported is not null)
                {
                    finalPath = SafeOutputPath.EnsureContained(outputDirectory, reported);
                }
            }
        }

        var arguments = YtDlpArguments.BuildDownload(
            item,
            outputDirectory,
            SafeOutputPath.YtDlpTemplate,
            ffmpegDirectory,
            streamPlan.Selector);
        var result = await runner.RunObservedAsync(tools.YtDlpPath, arguments,
            (Action<ProcessOutputSource, string>)Observe, executionCancellation.Token).ConfigureAwait(false);
        EnsureSuccess(result, "download the video");

        if (string.IsNullOrWhiteSpace(finalPath) || !File.Exists(finalPath))
        {
            throw new InvalidDataException("The download finished but its final file could not be verified.");
        }
        var expectedExtension = item.EffectiveOutputMode == OutputMode.AudioMp3 ? ".mp3" : ".mp4";
        if (!Path.GetExtension(finalPath).Equals(expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The downloader returned an unexpected final file type; expected {expectedExtension}.");
        }

        return new DownloadResult(finalPath, result.StandardError);
    }

    private static StreamPlan BuildStreamPlan(MediaMetadata metadata, QueueItem item)
    {
        var formats = (metadata.Formats ?? []).Where(static format => IsSafeFormatId(format.Id)).ToArray();
        if (item.EffectiveOutputMode == OutputMode.AudioMp3)
        {
            var audioOnly = formats.Where(static format => format.HasAudio && !format.HasVideo)
                .OrderByDescending(static format => format.EffectiveSizeBytes ?? 0).FirstOrDefault();
            if (audioOnly is null) throw new InvalidOperationException("No audio-only source is available for this video.");
            return new StreamPlan(audioOnly.Id, [Expected(audioOnly)]);
        }

        var videos = formats.Where(static format => format.HasVideo && IsMp4CompatibleVideo(format));
        if (item.EffectiveVideoHeight is { } height) videos = videos.Where(format => format.Height == height);
        var video = videos.OrderByDescending(static format => format.Height ?? 0)
            .ThenByDescending(static format => format.FramesPerSecond ?? 0)
            .ThenByDescending(static format => format.EffectiveSizeBytes ?? 0).FirstOrDefault();
        if (video is null)
        {
            var requested = item.EffectiveVideoHeight is { } exact ? $" {exact}p" : string.Empty;
            _ = requested;
            throw new InvalidOperationException(DownloadErrorCodes.SelectedQualityUnavailable);
        }
        if (video.HasAudio) return new StreamPlan(video.Id, [Expected(video)]);
        var audio = formats.Where(static format => format.HasAudio && !format.HasVideo &&
                (format.AudioCodec?.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase) == true ||
                  format.Extension?.Equals("m4a", StringComparison.OrdinalIgnoreCase) == true))
            .OrderByDescending(static format => format.EffectiveSizeBytes ?? 0).FirstOrDefault();
        if (audio is null) throw new InvalidOperationException("No MP4-compatible audio source is available for this video.");
        return new StreamPlan($"{video.Id}+{audio.Id}",
            [Expected(video), Expected(audio)]);
    }

    private static ExpectedStream Expected(MediaFormatMetadata format) => new(
        format.Id,
        format.EffectiveSizeBytes,
        format.SizeBytes is > 0
            ? ProgressCertainty.Exact
            : format.ApproximateSizeBytes is > 0 ? ProgressCertainty.Estimated : ProgressCertainty.Unknown);

    private static bool IsMp4CompatibleVideo(MediaFormatMetadata format)
    {
        var codec = format.VideoCodec ?? string.Empty;
        // YouTube serves most 2160p/4320p video only as VP9 in WebM. FFmpeg can stream-copy VP9
        // into MP4 without re-encoding, so it is accepted here to unlock 4K/8K at source quality.
        if (format.Extension?.Equals("webm", StringComparison.OrdinalIgnoreCase) == true)
        {
            return codec.StartsWith("vp9", StringComparison.OrdinalIgnoreCase) ||
                   codec.StartsWith("vp09", StringComparison.OrdinalIgnoreCase);
        }
        if (format.Extension?.Equals("mp4", StringComparison.OrdinalIgnoreCase) != true) return false;
        return codec.StartsWith("avc1", StringComparison.OrdinalIgnoreCase) ||
               codec.StartsWith("h264", StringComparison.OrdinalIgnoreCase) ||
               codec.StartsWith("hev1", StringComparison.OrdinalIgnoreCase) ||
               codec.StartsWith("hvc1", StringComparison.OrdinalIgnoreCase) ||
               codec.StartsWith("av01", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeFormatId(string id) => id.Length is > 0 and <= 80 && id.All(static c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-');

    private static string? InferFormatId(string? filename, IReadOnlyList<ExpectedStream> streams)
    {
        if (streams.Count == 1) return streams[0].Id;
        if (string.IsNullOrWhiteSpace(filename)) return null;
        foreach (var stream in streams)
        {
            if (filename.Contains($".f{stream.Id}.", StringComparison.OrdinalIgnoreCase) ||
                filename.EndsWith($".f{stream.Id}", StringComparison.OrdinalIgnoreCase)) return stream.Id;
        }
        return null;
    }

    private static string NormalizeYouTubeUrl(string url)
    {
        if (!YouTubeUrl.TryNormalize(url, out var normalized, out _, out var error) || normalized is null)
            throw new ArgumentException(error ?? "Only supported YouTube URLs are accepted.", nameof(url));
        return normalized.AbsoluteUri;
    }

    private sealed record StreamPlan(string Selector, IReadOnlyList<ExpectedStream> Streams);

    private static void EnsureSuccess(ProcessResult result, string operation)
    {
        if (result.ExitCode == 0)
        {
            return;
        }

        var detail = result.StandardError.LastOrDefault(static line => !string.IsNullOrWhiteSpace(line));
        throw new MediaProcessException(
            $"FastLoad could not {operation}. {FriendlyDetail(detail)}",
            result.ExitCode,
            result.StandardError);
    }

    private static string FriendlyDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return "The download engine did not provide details.";
        if (detail.Contains("Private video", StringComparison.OrdinalIgnoreCase)) return "This video is private.";
        if (detail.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase)) return "This video is unavailable.";
        if (detail.Contains("HTTP Error 429", StringComparison.OrdinalIgnoreCase)) return "YouTube temporarily limited requests. Try again later.";
        if (detail.Contains("timed out", StringComparison.OrdinalIgnoreCase)) return "The network request timed out.";
        return detail.Length <= 300 ? detail : detail[..300];
    }

    private sealed record YtDlpMetadata(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("width")] int? Width,
        [property: JsonPropertyName("height")] int? Height,
        [property: JsonPropertyName("filesize")] long? FileSize,
        [property: JsonPropertyName("filesize_approx")] long? FileSizeApprox,
        [property: JsonPropertyName("ext")] string? Extension,
        [property: JsonPropertyName("uploader")] string? Uploader,
        [property: JsonPropertyName("channel")] string? Channel,
        [property: JsonPropertyName("duration")] double? Duration,
        [property: JsonPropertyName("thumbnail")] string? Thumbnail,
        [property: JsonPropertyName("thumbnails")] IReadOnlyList<YtDlpThumbnail>? Thumbnails,
        [property: JsonPropertyName("formats")] IReadOnlyList<YtDlpFormat>? Formats);

    private sealed record YtDlpThumbnail(
        [property: JsonPropertyName("url")] string? Url,
        [property: JsonPropertyName("width")] int? Width,
        [property: JsonPropertyName("height")] int? Height);

    private sealed record YtDlpFormat(
        [property: JsonPropertyName("format_id")] string? Id,
        [property: JsonPropertyName("ext")] string? Extension,
        [property: JsonPropertyName("vcodec")] string? VideoCodec,
        [property: JsonPropertyName("acodec")] string? AudioCodec,
        [property: JsonPropertyName("width")] int? Width,
        [property: JsonPropertyName("height")] int? Height,
        [property: JsonPropertyName("fps")] double? FramesPerSecond,
        [property: JsonPropertyName("filesize")] long? FileSize,
        [property: JsonPropertyName("filesize_approx")] long? FileSizeApprox,
        [property: JsonPropertyName("protocol")] string? Protocol);

    private sealed record YtDlpPlaylist([property: JsonPropertyName("entries")] IReadOnlyList<YtDlpPlaylistEntry>? Entries);
    private sealed record YtDlpPlaylistEntry(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("title")] string? Title);
}

public sealed class MediaProcessException(
    string message,
    int exitCode,
    IReadOnlyList<string> diagnosticTail) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
    public IReadOnlyList<string> DiagnosticTail { get; } = diagnosticTail;
}

public sealed record UserPreferences(
    string OutputDirectory,
    int ConcurrentDownloads = 0,
    string Theme = "System");

public sealed class JsonQueueStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true
    };

    private readonly AtomicJsonFile _file;

    public JsonQueueStore(string path) => _file = new AtomicJsonFile(path, JsonOptions);

    public Task SaveAsync(IEnumerable<QueueItem> items, CancellationToken ct = default) =>
        _file.SaveAsync(items.ToArray(), ct);

    public async Task<IReadOnlyList<QueueItem>> LoadAsync(CancellationToken ct = default)
    {
        var data = await _file.LoadAsync<List<QueueItem>>(ct).ConfigureAwait(false) ?? [];
        return data.Select(static item =>
        {
            var recovered = QueueStateMachine.NormalizeAfterRestart(item.Status);
            return recovered != item.Status
                ? item with { Status = recovered, SpeedBytesPerSecond = null, EtaSeconds = null }
                : item;
        }).ToArray();
    }
}

public sealed class JsonPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true
    };

    private readonly AtomicJsonFile _file;

    public JsonPreferencesStore(string path) => _file = new AtomicJsonFile(path, JsonOptions);

    public Task SaveAsync(UserPreferences preferences, CancellationToken ct = default) =>
        _file.SaveAsync(preferences, ct);

    public Task<UserPreferences?> LoadAsync(CancellationToken ct = default) =>
        _file.LoadAsync<UserPreferences>(ct);
}

internal sealed class AtomicJsonFile(string path, JsonSerializerOptions options)
{
    private readonly string _path = Path.GetFullPath(path);
    private readonly JsonSerializerOptions _options = options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task SaveAsync<T>(T value, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(_path)
                ?? throw new InvalidOperationException("The state path has no parent directory.");
            Directory.CreateDirectory(directory);
            var temporaryPath = _path + ".tmp";
            var backupPath = _path + ".bak";

            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, value, _options, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (File.Exists(_path))
            {
                File.Replace(temporaryPath, _path, backupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, _path);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<T?> LoadAsync<T>(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
            {
                return default;
            }

            try
            {
                return await DeserializeAsync<T>(_path, ct).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
                var quarantinePath = _path + ".corrupt-" + stamp;
                File.Move(_path, quarantinePath, overwrite: false);
                var backupPath = _path + ".bak";
                if (!File.Exists(backupPath))
                {
                    return default;
                }

                try
                {
                    return await DeserializeAsync<T>(backupPath, ct).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    File.Move(backupPath, backupPath + ".corrupt-" + stamp, overwrite: false);
                    return default;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T?> DeserializeAsync<T>(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await JsonSerializer.DeserializeAsync<T>(stream, _options, ct).ConfigureAwait(false);
    }
}
