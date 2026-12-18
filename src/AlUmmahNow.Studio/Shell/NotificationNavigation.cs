using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Studio.Shell;

public static class NotificationNavigation
{
    public static async Task OpenAsync(NotificationEntry item, string webHost, string language, StudioShellViewModel shell,
        Action<string> showPage, Action<string> editVideo, Func<string, Task> selectLive, Action<Uri> openBrowser)
    {
        var uri = NotificationLinks.Link(item.ActionUrl, new Uri(webHost), language);
        if (uri == null) return;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (parts is [_, "studio", "video", var video, "edit"] && shell.ActiveChannel != null)
        {
            editVideo(video);
            return;
        }
        if (parts is [_, "studio"])
        {
            showPage(StudioPages.Dashboard);
            return;
        }
        if (parts is [_, "studio", var channelId, "content", var section, ..] &&
            shell.Channels.FirstOrDefault(c => c.Id == channelId) is { } channel)
        {
            switch (section)
            {
                case "youtube":
                    shell.SelectChannel(channel);
                    showPage(StudioPages.YoutubeImport);
                    return;
                case "live":
                    shell.SelectChannel(channel);
                    showPage(StudioPages.Live);
                    if (parts.Length == 6) await selectLive(parts[5]);
                    return;
            }
        }
        openBrowser(uri);
    }
}
