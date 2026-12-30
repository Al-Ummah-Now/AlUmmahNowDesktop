using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Shell;

/// <summary>What the windows do for <see cref="NotificationNavigation"/>.</summary>
public sealed class NotificationScreens
{
    public required Action<string> ShowPage { get; init; }

    /// <summary>Opens the editor of a video of the active channel.</summary>
    public required Action<string> EditVideo { get; init; }

    /// <summary>Opens one stream on the Live page, which is shown already.</summary>
    public required Func<StudioLiveStream, Task> OpenStream { get; init; }

    /// <summary>Turns the Comments page, which is shown already, to the comments held for review.</summary>
    public required Action ShowHeldComments { get; init; }

    /// <summary>One invitation by id. Null when this account cannot read it.</summary>
    public required Func<string, Task<Collaboration?>> FindCollaboration { get; init; }

    /// <summary>Turns the Videos page, which is shown already, to one invitation or joined video.</summary>
    public required Func<Collaboration, Task> OpenCollaboration { get; init; }
    public required Action<Uri> OpenBrowser { get; init; }
}

/// <summary>
/// Opens what a notification is about: the screen Studio has for it, in the channel it is about, else its page on the
/// website (no such screen, a channel this account does not have, a role or a feature that hides the page).
/// </summary>
public static class NotificationNavigation
{
    public static async Task OpenAsync(NotificationEntry item, string webHost, string language, StudioShellViewModel shell,
        StudioPages pages, IStudioApi api, IStudioLiveApi live, NotificationScreens screens)
    {
        var uri = NotificationLinks.Link(item.ActionUrl, new Uri(webHost), language);
        if (uri == null) return;
        if (!await OpenInStudioAsync(item, uri, shell, pages, api, live, screens)) screens.OpenBrowser(uri);
    }

    /// <summary>False when only the website can show it. A person who stays on the stream they send stays there: that is true.</summary>
    private static async Task<bool> OpenInStudioAsync(NotificationEntry item, Uri uri, StudioShellViewModel shell, StudioPages pages, IStudioApi api,
        IStudioLiveApi live, NotificationScreens screens)
    {
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(Uri.UnescapeDataString).ToArray();
        switch (parts)
        {
            // An upload's own notifications lead to its watch page: here, to its editor.
            case ["video", var id] when IsUpload(item):
                return await EditAsync(id);
            case ["video", var id, "edit"] when IsUpload(item):
                return await EditAsync(id);
            case ["studio", "video", var id, "edit"]:
                return await EditAsync(id);
            case ["studio", _, "content", "videos", var id, "edit"]:
                return await EditAsync(id);
            case ["studio", "collaborations", var id]:
                return await OpenCollaborationAsync(id);
            case ["studio"]:
                return Show(StudioPages.Dashboard);
            case ["studio", var channel]:
                return await ShowInAsync(channel, StudioPages.Dashboard);
            case ["studio", var channel, "content", "youtube"]:
                return await ShowInAsync(channel, StudioPages.YoutubeImport);
            case ["studio", var channel, "content", "posts"]:
                return await ShowInAsync(channel, StudioPages.Posts);
            case ["studio", var channel, "content", "live"]:
                return await ShowInAsync(channel, StudioPages.Live);
            case ["studio", var channel, "content", "live", var stream]:
                return await OpenStreamAsync(channel, stream);
            case ["studio", var channel, "customisation", ..]:
                return await ShowInAsync(channel, StudioPages.Customization);
            // Comments that wait for a decision
            case ["studio", var channel, "comments"]:
                if (!await ShowInAsync(channel, StudioPages.Comments)) return false;
                if (shell.ActiveChannel?.Id == channel && uri.Query.Contains("tab=held", StringComparison.Ordinal)) screens.ShowHeldComments();
                return true;
            case ["settings", "channel", var channel, "team"]:
                return await ShowInAsync(channel, StudioPages.Permissions);
            case ["studio", var channel, "settings", "permissions"]:
                return await ShowInAsync(channel, StudioPages.Permissions);
            default:
                return false;
        }

        bool Show(string page)
        {
            if (!pages.IsVisible(page)) return false;
            screens.ShowPage(page);
            return true;
        }

        async Task<bool> ShowInAsync(string channelId, string page) =>
            await EnterAsync(channelId) switch
            {
                Entered.Yes => Show(page),
                Entered.Stayed => true,
                _ => false,
            };

        Task<Entered> EnterAsync(string channelId) => NotificationNavigation.EnterAsync(shell, channelId);

        Task<bool> EditAsync(string videoId) => EditVideoAsync(videoId, shell, pages, api, screens.EditVideo);

        // The invited channel's team answers; for anyone else the website says why it does not open.
        async Task<bool> OpenCollaborationAsync(string id)
        {
            if (await screens.FindCollaboration(id) is not { } row) return false;
            switch (await EnterAsync(row.Channel.Id))
            {
                case Entered.No: return false;
                case Entered.Stayed: return true;
            }

            if (!shell.Features.IsOn(UserFeatures.Collaborations) || !Show(StudioPages.Videos)) return false;
            await screens.OpenCollaboration(row);
            return true;
        }

        async Task<bool> OpenStreamAsync(string channelId, string streamId)
        {
            switch (await EnterAsync(channelId))
            {
                case Entered.No: return false;
                case Entered.Stayed: return true;
            }

            if (!pages.IsVisible(StudioPages.Live)) return false;
            var stream = (await ReadAsync(() => live.ListLiveStreamsAsync(channelId)))?.Items.FirstOrDefault(s => s.Id == streamId);
            if (stream == null) return false;
            if (shell.ActiveChannel?.Id != channelId) return true;
            screens.ShowPage(StudioPages.Live);
            await screens.OpenStream(stream);
            return true;
        }
    }

    /// <summary>Opens a video's editor, in the channel the video is of: an account can have several.</summary>
    /// <returns>False when only the website can show it.</returns>
    public static async Task<bool> EditVideoAsync(string videoId, StudioShellViewModel shell, StudioPages pages, IStudioApi api, Action<string> open)
    {
        if (shell.ActiveChannel is not { } active) return false;
        var video = await ReadAsync(() => api.GetVideoAsync(active.Id, videoId));
        if (video == null) return false;
        switch (await EnterAsync(shell, video.ChannelId.Length > 0 ? video.ChannelId : active.Id))
        {
            case Entered.No: return false;
            case Entered.Stayed: return true;
        }

        if (!pages.IsVisible(StudioPages.Videos) || shell.ActiveChannel?.Can("video.edit") != true) return false;
        open(videoId);
        return true;
    }

    // The page's own features are read before it is said to be hidden.
    private static async Task<Entered> EnterAsync(StudioShellViewModel shell, string channelId)
    {
        if (shell.Channels.FirstOrDefault(c => c.Id == channelId) is not { } channel) return Entered.No;
        var changes = shell.ActiveChannel?.Id != channelId;
        if (!await shell.SelectChannelAsync(channel)) return Entered.Stayed;
        await shell.RefreshFeaturesAsync(force: changes);
        return shell.ActiveChannel?.Id == channelId ? Entered.Yes : Entered.Stayed;
    }

    /// <summary>Yes, no such channel here, or the person stayed with the stream they are sending.</summary>
    private enum Entered { Yes, No, Stayed }

    private static bool IsUpload(NotificationEntry item) => item.NotificationKey is "uploadReady" or "uploadFailed";

    private static async Task<T?> ReadAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            return null;
        }
    }
}
