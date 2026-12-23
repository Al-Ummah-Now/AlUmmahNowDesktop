using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>
/// The videos' pictures and the channels' logos: public files, fetched without the account and kept in memory only, small. <see cref="Clear"/> at sign-out.
/// </summary>
public sealed class WidgetPictures : IDisposable
{
    /// <summary>As large as one is drawn at 200%.</summary>
    private const int MostWidth = 420;
    private const long MostBytes = 8 * 1024 * 1024;
    private const int Most = 120;

    /// <summary>One looked at this lately is on the desktop: it does not make room for another, which would push out the next in turn.</summary>
    private static readonly TimeSpan InUse = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Dictionary<Uri, SKImage?> _known = [];
    private readonly Dictionary<Uri, long> _used = [];
    private int _generation;

    /// <summary>One more arrived. On any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Another number each time one arrived, for whoever drew without it.</summary>
    public int Version { get; private set; }

    /// <summary>The picture, or null until it is there: asking for it fetches it once.</summary>
    public SKImage? Get(Uri uri)
    {
        int generation;
        lock (_known)
        {
            var now = Environment.TickCount64;
            if (_known.TryGetValue(uri, out var image))
            {
                _used[uri] = now;
                return image;
            }

            if (_known.Count >= Most)
            {
                var (oldest, last) = _used.MinBy(u => u.Value);
                if (now - last < InUse.TotalMilliseconds) return null;
                // Not disposed: another thread may be drawing it
                Forget(oldest);
            }

            _known[uri] = null;
            _used[uri] = now;
            generation = _generation;
        }

        _ = Task.Run(() => FetchAsync(uri, generation));
        return null;
    }

    /// <summary>One that did not arrive is tried again when the figures are.</summary>
    public void ForgetFailed()
    {
        lock (_known)
        {
            foreach (var uri in _known.Where(k => k.Value is null).Select(k => k.Key).ToList()) Forget(uri);
        }
    }

    private void Forget(Uri uri)
    {
        _known.Remove(uri);
        _used.Remove(uri);
    }

    public void Clear()
    {
        lock (_known)
        {
            _generation++;
            _known.Clear();
            _used.Clear();
        }
    }

    private async Task FetchAsync(Uri uri, int generation)
    {
        SKImage? image;
        try
        {
            image = Small(uri.IsFile ? await File.ReadAllBytesAsync(uri.LocalPath).ConfigureAwait(false) : await DownloadAsync(uri).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException)
        {
            return;
        }

        if (image is null) return;
        lock (_known)
        {
            if (generation != _generation || !_known.ContainsKey(uri)) return;
            _known[uri] = image;
            Version++;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<byte[]> DownloadAsync(Uri uri)
    {
        using var answer = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        if (answer.Content.Headers.ContentLength > MostBytes) throw new IOException("too large");
        await using var body = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var bytes = new MemoryStream();
        var part = new byte[81920];
        for (int read; (read = await body.ReadAsync(part).ConfigureAwait(false)) > 0;)
        {
            bytes.Write(part, 0, read);
            if (bytes.Length > MostBytes) throw new IOException("too large");
        }

        return bytes.ToArray();
    }

    internal static SKImage? Small(byte[] bytes)
    {
        using var full = SKBitmap.Decode(bytes);
        if (full is null || full.Width < 1 || full.Height < 1) return null;
        if (full.Width <= MostWidth) return SKImage.FromBitmap(full);
        using var small = full.Resize(new SKImageInfo(MostWidth, Math.Max(1, full.Height * MostWidth / full.Width)), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return small is null ? null : SKImage.FromBitmap(small);
    }

    public void Dispose()
    {
        Clear();
        _http.Dispose();
    }
}
