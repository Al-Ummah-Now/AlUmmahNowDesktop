using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// The links Studio's Share buttons copy: the same short links the web's Share buttons copy (shared-types
/// shortLinkUrl, alummahnow.link). A channel by its @handle, else by id; a playlist by <c>/l/&lt;id&gt;</c> while it is
/// public or unlisted (web shows no Share on a private list); a post by <c>/p/&lt;id&gt;</c> once it is published.
/// Arabic adds <c>?lang=ar</c>, so the link opens the Arabic page; English adds nothing. Null: nothing to share.
/// </summary>
public static class StudioShareLinks
{
    public static string? Channel(StudioChannel channel, string shortLinkHost, string language) =>
        ShortLinks.Channel(channel.Id, channel.Handle, shortLinkHost, language);

    public static string? Playlist(StudioPlaylistInfo playlist, string shortLinkHost, string language) =>
        playlist.Visibility == PlaylistVisibility.Private ? null : ShortLinks.Playlist(playlist.Id, shortLinkHost, language);

    public static string? Post(StudioPost post, string shortLinkHost, string language) =>
        post.State == PostState.Published ? ShortLinks.Post(post.Id, shortLinkHost, language) : null;
}
