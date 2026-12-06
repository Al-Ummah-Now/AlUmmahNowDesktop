using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.YoutubeImport;

/// <summary>
/// Where the Move from YouTube page sends the creator, in the browser: an imported video's short link (the link-back
/// lines and Watch), the channel page (View your channel), and the web Upload page, where the creator Terms are read
/// and accepted. Nothing opens when there is no channel.
/// </summary>
public sealed class YoutubeImportLinks
{
    private readonly string _webOrigin;
    private readonly string _shortHost;
    private readonly Func<string> _language;
    private readonly Func<StudioChannel?> _channel;

    /// <param name="webOrigin">The web site for this environment ("https://alummahnow.com").</param>
    /// <param name="shortHost">The short-link host for this environment (<see cref="ShortLinks.ProdHost"/> or the QA one).</param>
    public YoutubeImportLinks(string webOrigin, string shortHost, Func<string> language, Func<StudioChannel?> channel, Action<Uri> open)
    {
        _webOrigin = webOrigin.TrimEnd('/');
        _shortHost = shortHost;
        _language = language;
        _channel = channel;
        Open = open;
    }

    public Action<Uri> Open { get; }

    private string Lang => _language() == "ar" ? "ar" : "en";

    /// <summary>The video's short link, in the page's language (<c>?lang=ar</c>).</summary>
    public string? Video(string videoId) => ShortLinks.Video(videoId, _shortHost, lang: Lang);

    /// <summary>The channel's page: its handle when it has one (web channelPath).</summary>
    public Uri? Channel() => _channel() is { } c
        ? new Uri(_webOrigin + "/" + Lang + (c.Handle is { Length: > 0 } h ? "/@" + Uri.EscapeDataString(h) : "/channels/" + Uri.EscapeDataString(c.Id)))
        : null;

    /// <summary>The web Upload page asks for the creator Terms when they aren't accepted yet.</summary>
    public Uri Terms() => new(_webOrigin + "/" + Lang + "/upload");

    public void OpenVideo(string videoId)
    {
        if (Video(videoId) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)) Open(uri);
    }

    public void OpenChannel()
    {
        if (Channel() is { } uri) Open(uri);
    }
}
