using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastLoad.Infrastructure;

public sealed record RuntimePayloadFile(string Path, string Sha256);
public sealed record RuntimePayloadManifest(string Version, IReadOnlyList<RuntimePayloadFile> Files);
public sealed record RuntimePointer(string DirectoryName, string Version, string? PreviousDirectoryName = null);

/// <summary>Verifies the packaged tool payload and promotes a private LocalAppData copy atomically.</summary>
public sealed class RuntimeBootstrapper(string applicationDirectory, string dataDirectory)
{
    private readonly string _applicationDirectory = Path.GetFullPath(applicationDirectory);
    private readonly string _runtimeRoot = Path.Combine(Path.GetFullPath(dataDirectory), "runtime");

    public async Task<string> PrepareAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_runtimeRoot);
        var pointerRoot = await TryReadPointerAsync(cancellationToken).ConfigureAwait(false);
        if (pointerRoot is not null) return pointerRoot;

        var manifestPath = Path.Combine(_applicationDirectory, "runtime-manifest.json");
        if (!File.Exists(manifestPath)) return _applicationDirectory; // Source-tree development fallback.
        var manifest = await ReadJsonAsync<RuntimePayloadManifest>(manifestPath, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The packaged runtime manifest is empty.");
        ValidateVersion(manifest.Version);
        if (manifest.Files.Count == 0) throw new InvalidDataException("The packaged runtime manifest contains no files.");

        var directoryName = "engine-" + SanitizeVersion(manifest.Version);
        var destination = ContainedDirectory(directoryName);
        if (await VerifyFilesAsync(destination, manifest.Files, cancellationToken).ConfigureAwait(false))
        {
            File.Copy(manifestPath, Path.Combine(destination, "runtime-manifest.json"), overwrite: true);
            await WritePointerAsync(new(directoryName, manifest.Version), cancellationToken).ConfigureAwait(false);
            return destination;
        }

        await Task.Run(() =>
        {
            using var mutex = new Mutex(false, @"Local\FastLoad.RuntimeBootstrap.v1");
            var acquired = false;
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException("Timed out waiting for another FastLoad instance to prepare the engine.");
            try
            {
                if (VerifyFilesAsync(destination, manifest.Files, cancellationToken).GetAwaiter().GetResult()) return;
                var staging = ContainedDirectory(directoryName + ".staging-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                try
                {
                    foreach (var entry in manifest.Files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var relative = ValidateRelativePath(entry.Path);
                        var source = EnsureContained(_applicationDirectory, Path.Combine(_applicationDirectory, relative));
                        var target = EnsureContained(staging, Path.Combine(staging, relative));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(source, target, overwrite: false);
                        VerifyHash(target, entry.Sha256);
                    }
                    File.Copy(manifestPath, Path.Combine(staging, "runtime-manifest.json"), overwrite: false);
                    if (Directory.Exists(destination)) Directory.Move(destination, destination + ".invalid-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    Directory.Move(staging, destination);
                }
                catch
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                    throw;
                }
            }
            finally { if (acquired) try { mutex.ReleaseMutex(); } catch (ApplicationException) { } }
        }, cancellationToken).ConfigureAwait(false);

        await WritePointerAsync(new(directoryName, manifest.Version), cancellationToken).ConfigureAwait(false);
        return destination;
    }

    private async Task<string?> TryReadPointerAsync(CancellationToken ct)
    {
        var pointer = await ReadJsonAsync<RuntimePointer>(Path.Combine(_runtimeRoot, "current.json"), ct).ConfigureAwait(false);
        if (pointer is null) return null;
        try
        {
            ValidateVersion(pointer.Version);
            var root = ContainedDirectory(pointer.DirectoryName);
            if (await VerifyRuntimeRootAsync(root, ct).ConfigureAwait(false)) return root;
            if (!string.IsNullOrWhiteSpace(pointer.PreviousDirectoryName))
            {
                var previous = ContainedDirectory(pointer.PreviousDirectoryName);
                if (await VerifyRuntimeRootAsync(previous, ct).ConfigureAwait(false))
                {
                    var previousManifest = await ReadJsonAsync<RuntimePayloadManifest>(Path.Combine(previous, "runtime-manifest.json"), ct).ConfigureAwait(false);
                    await WritePointerAsync(new(pointer.PreviousDirectoryName, previousManifest?.Version ?? "rollback"), ct).ConfigureAwait(false);
                    return previous;
                }
            }
            return null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static async Task<bool> VerifyRuntimeRootAsync(string root, CancellationToken ct)
    {
        var manifest = await ReadJsonAsync<RuntimePayloadManifest>(Path.Combine(root, "runtime-manifest.json"), ct).ConfigureAwait(false);
        return manifest is not null && manifest.Files.Count >= 3 && await VerifyFilesAsync(root, manifest.Files, ct).ConfigureAwait(false);
    }

    private async Task WritePointerAsync(RuntimePointer pointer, CancellationToken ct)
    {
        var file = new AtomicJsonFile(Path.Combine(_runtimeRoot, "current.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await file.SaveAsync(pointer, ct).ConfigureAwait(false);
    }

    private static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return default;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await JsonSerializer.DeserializeAsync<T>(stream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web), ct).ConfigureAwait(false);
        }
        catch (JsonException) { return default; }
    }

    private static async Task<bool> VerifyFilesAsync(string root, IEnumerable<RuntimePayloadFile> files, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return false;
        foreach (var entry in files)
        {
            ct.ThrowIfCancellationRequested();
            var path = EnsureContained(root, Path.Combine(root, ValidateRelativePath(entry.Path)));
            if (!File.Exists(path)) return false;
            try { await VerifyHashAsync(path, entry.Sha256, ct).ConfigureAwait(false); }
            catch (InvalidDataException) { return false; }
        }
        return true;
    }

    internal static async Task VerifyHashAsync(string path, string expected, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        if (!hash.Equals(NormalizeHash(expected), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Runtime hash mismatch for {Path.GetFileName(path)}.");
    }

    private static void VerifyHash(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        if (!hash.Equals(NormalizeHash(expected), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Runtime hash mismatch for {Path.GetFileName(path)}.");
    }

    private string ContainedDirectory(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
            throw new InvalidDataException("Invalid runtime directory name.");
        return EnsureContained(_runtimeRoot, Path.Combine(_runtimeRoot, name));
    }

    private static string ValidateRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathFullyQualified(path)) throw new InvalidDataException("Invalid runtime file path.");
        var normalized = path.Replace('/', Path.DirectorySeparatorChar);
        if (normalized.Split(Path.DirectorySeparatorChar).Any(static part => part is "" or "." or "..")) throw new InvalidDataException("Invalid runtime file path.");
        return normalized;
    }

    private static string EnsureContained(string root, string candidate)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullCandidate = Path.GetFullPath(candidate);
        var relative = Path.GetRelativePath(fullRoot, fullCandidate);
        if (Path.IsPathFullyQualified(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Runtime path escaped its owned directory.");
        return fullCandidate;
    }

    private static string NormalizeHash(string value) => value.Trim().Replace("-", string.Empty, StringComparison.Ordinal);
    private static void ValidateVersion(string value) { if (string.IsNullOrWhiteSpace(value) || value.Length > 80) throw new InvalidDataException("Invalid runtime version."); }
    private static string SanitizeVersion(string value) => string.Concat(value.Select(static c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
}

/// <summary>Checks official yt-dlp releases at most daily and stages a verified next-start engine.</summary>
public sealed class YtDlpUpdateService(HttpClient httpClient, IProcessRunner runner, string runtimeRoot, string currentToolRoot, string statePath)
{
    private readonly HttpClient _httpClient = httpClient;
    private readonly string _runtimeRoot = Path.GetFullPath(runtimeRoot);
    private readonly string _currentToolRoot = Path.GetFullPath(currentToolRoot);
    private readonly AtomicJsonFile _state = new(statePath, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public async Task<bool> CheckAsync(bool manual = false, CancellationToken cancellationToken = default)
    {
        var state = await _state.LoadAsync<UpdateState>(cancellationToken).ConfigureAwait(false);
        if (!manual && state?.CheckedAt is { } checkedAt && DateTimeOffset.UtcNow - checkedAt < TimeSpan.FromHours(24)) return false;
        await _state.SaveAsync(new UpdateState(DateTimeOffset.UtcNow, state?.InstalledVersion, null), cancellationToken).ConfigureAwait(false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest");
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FastLoad", "1.1"));
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var jsonStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var release = await JsonSerializer.DeserializeAsync<GitHubRelease>(jsonStream, cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("yt-dlp returned an empty release response.");
            var executable = release.Assets?.FirstOrDefault(static x => x.Name == "yt-dlp.exe");
            var sums = release.Assets?.FirstOrDefault(static x => x.Name.Contains("SHA2-256SUMS", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(release.TagName) || executable is null || sums is null) throw new InvalidDataException("yt-dlp release assets were incomplete.");
            if (release.TagName.Equals(state?.InstalledVersion, StringComparison.OrdinalIgnoreCase)) return false;

            var checksumText = await _httpClient.GetStringAsync(sums.Url, cancellationToken).ConfigureAwait(false);
            var expected = checksumText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(static line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .FirstOrDefault(static fields => fields.Length >= 2 && fields[^1].TrimStart('*').Equals("yt-dlp.exe", StringComparison.OrdinalIgnoreCase))?[0]
                ?? throw new InvalidDataException("yt-dlp.exe was absent from the published checksum list.");
            var bytes = await _httpClient.GetByteArrayAsync(executable.Url, cancellationToken).ConfigureAwait(false);
            if (bytes.Length is < 1_000_000 or > 60_000_000) throw new InvalidDataException("The yt-dlp update size was outside the accepted range.");
            var actual = Convert.ToHexString(SHA256.HashData(bytes));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The yt-dlp update checksum did not match the official checksum list.");

            var directoryName = "engine-ytdlp-" + string.Concat(release.TagName.Select(static c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));
            var finalRoot = Path.Combine(_runtimeRoot, directoryName);
            var staging = finalRoot + ".staging-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.Combine(staging, "tools"));
            foreach (var tool in new[] { "ffmpeg.exe", "ffprobe.exe", "deno.exe" }) File.Copy(Path.Combine(_currentToolRoot, "tools", tool), Path.Combine(staging, "tools", tool));
            var newYtDlp = Path.Combine(staging, "tools", "yt-dlp.exe");
            await File.WriteAllBytesAsync(newYtDlp, bytes, cancellationToken).ConfigureAwait(false);
            var version = await runner.RunAsync(newYtDlp, ["--version"], null, cancellationToken).ConfigureAwait(false);
            if (version.ExitCode != 0 || version.StandardOutput.Count == 0) throw new InvalidDataException("The staged yt-dlp failed its version smoke test.");
            var metadata = await runner.RunAsync(newYtDlp, ["--no-config", "--simulate", "--skip-download", "--dump-single-json", "test:youtube"], null, cancellationToken).ConfigureAwait(false);
            if (metadata.ExitCode != 0) throw new InvalidDataException("The staged yt-dlp failed its metadata simulation.");
            var runtimeManifest = new RuntimePayloadManifest(release.TagName,
            [
                new RuntimePayloadFile("tools/yt-dlp.exe", actual.ToLowerInvariant()),
                new RuntimePayloadFile("tools/ffmpeg.exe", await FileHashAsync(Path.Combine(staging, "tools", "ffmpeg.exe"), cancellationToken).ConfigureAwait(false)),
                new RuntimePayloadFile("tools/ffprobe.exe", await FileHashAsync(Path.Combine(staging, "tools", "ffprobe.exe"), cancellationToken).ConfigureAwait(false)),
                new RuntimePayloadFile("tools/deno.exe", await FileHashAsync(Path.Combine(staging, "tools", "deno.exe"), cancellationToken).ConfigureAwait(false))
            ]);
            await File.WriteAllTextAsync(Path.Combine(staging, "runtime-manifest.json"), JsonSerializer.Serialize(runtimeManifest), cancellationToken).ConfigureAwait(false);
            Directory.Move(staging, finalRoot);
            var pointer = new AtomicJsonFile(Path.Combine(_runtimeRoot, "current.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var previousName = Path.GetFileName(Path.TrimEndingDirectorySeparator(_currentToolRoot));
            await pointer.SaveAsync(new RuntimePointer(directoryName, release.TagName, previousName), cancellationToken).ConfigureAwait(false);
            await _state.SaveAsync(new UpdateState(DateTimeOffset.UtcNow, release.TagName, null), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidDataException or TaskCanceledException)
        {
            await _state.SaveAsync(new UpdateState(DateTimeOffset.UtcNow, state?.InstalledVersion, ex.Message), CancellationToken.None).ConfigureAwait(false);
            return false;
        }
    }

    private static async Task<string> FileHashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    private sealed record UpdateState(DateTimeOffset CheckedAt, string? InstalledVersion, string? LastError);
    private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? TagName, [property: JsonPropertyName("assets")] IReadOnlyList<GitHubAsset>? Assets);
    private sealed record GitHubAsset([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("browser_download_url")] string Url);
}
