using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>
/// The videos' pictures: public files, fetched without the account and kept in memory only, small. <see cref="Clear"/> at sign-out.
/// </summary>
public sealed class WidgetPictures : IDisposable
{
    /// <summary>As large as one is drawn at 200%.</summary>
    private const int MostWidth = 420;
    private const long MostBytes = 8 * 1024 * 1024;
    private const int Most = 24;

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Dictionary<Uri, SKImage?> _known = [];
    private readonly List<Uri> _order = [];
    private int _generation;

    /// <summary>One more arrived. On any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The picture, or null until it is there: asking for it fetches it once.</summary>
    public SKImage? Get(Uri uri)
    {
        int generation;
        lock (_known)
        {
            if (_known.TryGetValue(uri, out var image)) return image;
            _known[uri] = null;
            _order.Add(uri);
            // Not disposed: another thread may be drawing it
            while (_order.Count > Most)
            {
                _known.Remove(_order[0]);
                _order.RemoveAt(0);
            }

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
            foreach (var uri in _order.Where(u => _known[u] is null).ToList())
            {
                _known.Remove(uri);
                _order.Remove(uri);
            }
        }
    }

    public void Clear()
    {
        lock (_known)
        {
            _generation++;
            _known.Clear();
            _order.Clear();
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
