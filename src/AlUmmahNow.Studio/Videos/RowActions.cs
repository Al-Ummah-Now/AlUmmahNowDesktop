using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

/// <summary>What a row on the Videos list can do (web's VideoRowAction, lib/studio/videos.ts).</summary>
public enum RowAction { Edit, View, Analytics, CopyLink, Schedule, Reschedule, PublishNow, CancelSchedule, RetryUpload, ProcessAgain, RetryPublish, Appeal, Resubmit, Delete }

public static class RowActions
{
    /// <summary>The i18n key of an action's name ("studio.videos.actions.publishNow").</summary>
    public static string Key(RowAction a) => "studio.videos.actions." + char.ToLowerInvariant(a.ToString()[0]) + a.ToString()[1..];

    /// <summary>
    /// The row's actions in web's display order, for this video's status and the person's role on the channel. The
    /// server still decides, per video. <paramref name="uploadOn"/> is features.upload: off, a failed upload offers no
    /// Upload again.
    /// </summary>
    public static IReadOnlyList<RowAction> For(StudioVideo v, StudioChannel channel, bool uploadOn = true)
    {
        var edit = channel.Can("video.edit") ? new[] { RowAction.Edit } : Array.Empty<RowAction>();
        var schedule = channel.Can("video.schedule");
        var remove = channel.Can("video.delete") ? new[] { RowAction.Delete } : Array.Empty<RowAction>();
        var list = new List<RowAction>();
        switch (v.StudioStatus ?? StudioContentStatus.Published)
        {
            case StudioContentStatus.Published:
                list.AddRange(edit);
                list.Add(RowAction.View);
                if (channel.Can("analytics.view")) list.Add(RowAction.Analytics);
                list.Add(RowAction.CopyLink);
                if (schedule && !v.IsPublic) list.Add(RowAction.Schedule);
                list.AddRange(remove);
                break;
            case StudioContentStatus.Scheduled:
                list.AddRange(edit);
                // Waiting for its premiere (wiki E17): everything about its time is the premiere's
                if (schedule && !v.PremiereHeld) list.AddRange(new[] { RowAction.Reschedule, RowAction.PublishNow, RowAction.CancelSchedule });
                list.AddRange(remove);
                break;
            case StudioContentStatus.Drafts:
                list.AddRange(edit);
                if (schedule) list.AddRange(new[] { RowAction.PublishNow, RowAction.Schedule });
                list.AddRange(remove);
                break;
            case StudioContentStatus.Failed:
                if (v.FailureKind == "publish" && schedule) list.Add(RowAction.RetryPublish);
                if (v.FailureKind == "upload" && channel.Can("video.upload"))
                {
                    if (v.FailureRecovery == "process_again") list.Add(RowAction.ProcessAgain);
                    if (v.FailureRecovery == "upload_again" && uploadOn) list.Add(RowAction.RetryUpload);
                }

                list.AddRange(edit);
                list.AddRange(remove);
                break;
            case StudioContentStatus.Processing:
                list.AddRange(remove);
                break;
            case StudioContentStatus.InReview:
                list.AddRange(edit);
                list.AddRange(remove);
                break;
            case StudioContentStatus.NotApproved:
                list.AddRange(edit);
                if (channel.Can("video.edit"))
                {
                    list.Add(RowAction.Resubmit);
                    if (!v.AppealUsed) list.Add(RowAction.Appeal);
                }

                list.AddRange(remove);
                break;
        }

        return list;
    }
}

/// <summary>Where a video's pages are: its watch page (the short link), and its analytics in web Studio.</summary>
public static class VideoLinks
{
    /// <summary>The site a short-link host opens (the brand's own).</summary>
    public static string SiteHost(string shortLinkHost) => (shortLinkHost == ShortLinks.QaHost ? AppBrand.Current.Qa : AppBrand.Current.Production).Site;

    public static string? Watch(string videoId, string shortLinkHost, string language) => ShortLinks.Video(videoId, shortLinkHost, lang: language);

    public static string? Analytics(string videoId, string channelId, string shortLinkHost, string language) =>
        ShortLinks.IsSafeId(videoId) && ShortLinks.IsSafeId(channelId)
            ? $"https://{SiteHost(shortLinkHost)}/{(language == "ar" ? "ar" : "en")}/studio/{channelId}/content/videos/{videoId}/analytics"
            : null;
}
