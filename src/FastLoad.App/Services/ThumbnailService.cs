using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FastLoad.App.Services;

public interface IThumbnailService
{
    Task<ImageSource?> GetAsync(Uri uri, CancellationToken cancellationToken = default);
}

public sealed class ThumbnailService : IThumbnailService, IDisposable, IAsyncDisposable
{
    private const int MaxDownloadBytes = 4 * 1024 * 1024;
    private const int MaxMemoryEntries = 96;
    private const long MaxDiskBytes = 64L * 1024 * 1024;
    private readonly HttpClient _client;
    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> _inflight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImageSource> _memory = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = [];
    private readonly object _gate = new();
    private readonly SemaphoreSlim _networkSlots = new(4, 4);
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private int _disposed;

    public ThumbnailService(string cacheDirectory)
    {
        _cacheDirectory = cacheDirectory;
        _client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("FastLoad/1.1 thumbnail-preview");
    }

    public async Task<ImageSource?> GetAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || Volatile.Read(ref _disposed) != 0) return null;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        if (TryGetMemory(key, out var cached)) return cached;
        var lazy = _inflight.GetOrAdd(key, _ => new(() => LoadOwnedAsync(uri, key)));
        return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ImageSource?> LoadOwnedAsync(Uri uri, string key)
    {
        try { return await LoadCoreAsync(uri, key, _lifetimeCancellation.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { return null; }
        finally { _inflight.TryRemove(key, out _); }
    }

    private async Task<ImageSource?> LoadCoreAsync(Uri uri, string key, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_cacheDirectory);
        var path = Path.Combine(_cacheDirectory, key + ".img");
        byte[] bytes;
        if (File.Exists(path) && new FileInfo(path).Length is > 0 and <= MaxDownloadBytes)
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var cachedImage = Decode(bytes);
            if (cachedImage is not null) { AddMemory(key, cachedImage); return cachedImage; }
            try { File.Delete(path); } catch (IOException) { }
        }
        {
            await _networkSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) return null;
            if (response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return null;
            if (response.Content.Headers.ContentLength is > MaxDownloadBytes) return null;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var destination = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (destination.Length + read > MaxDownloadBytes) return null;
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            bytes = destination.ToArray();
            var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
            }
            TrimDiskCache();
            }
            finally { _networkSlots.Release(); }
        }

        var image = Decode(bytes);
        if (image is not null) AddMemory(key, image);
        return image;
    }

    private static ImageSource? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 20_000_000) return null;
            var image = new BitmapImage();
            using var imageStream = new MemoryStream(bytes, false);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 320;
            image.StreamSource = imageStream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException) { return null; }
    }

    private bool TryGetMemory(string key, out ImageSource? image)
    {
        lock (_gate)
        {
            if (!_memory.TryGetValue(key, out image)) return false;
            _lru.Remove(key); _lru.AddFirst(key); return true;
        }
    }

    private void AddMemory(string key, ImageSource image)
    {
        lock (_gate)
        {
            _memory[key] = image; _lru.Remove(key); _lru.AddFirst(key);
            while (_lru.Count > MaxMemoryEntries)
            {
                var oldest = _lru.Last!.Value; _lru.RemoveLast(); _memory.Remove(oldest);
            }
        }
    }

    private void TrimDiskCache()
    {
        try
        {
            var files = new DirectoryInfo(_cacheDirectory).EnumerateFiles("*.img").OrderByDescending(x => x.LastWriteTimeUtc).ToArray();
            long total = 0;
            foreach (var file in files)
            {
                total += file.Length;
                if (total > MaxDiskBytes) file.Delete();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetimeCancellation.Cancel();
        var loads = _inflight.Values.Where(static lazy => lazy.IsValueCreated).Select(static lazy => lazy.Value).ToArray();
        if (loads.Length > 0)
        {
            try { await Task.WhenAll(loads).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException) { }
        }
        _client.Dispose();
        _networkSlots.Dispose();
        _lifetimeCancellation.Dispose();
    }
}
