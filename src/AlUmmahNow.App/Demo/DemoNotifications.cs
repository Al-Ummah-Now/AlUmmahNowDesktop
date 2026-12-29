#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.App.Demo;

public sealed class DemoNotifications(string language, string scene, string? featuresOff) : INotificationsClient
{
    /// <summary>The inbox with what a channel hears about collaborations.</summary>
    public const string CollaborationsScene = "notifications-collab";

    private readonly bool _enabled = (scene.StartsWith("notifications-", StringComparison.Ordinal) || scene.StartsWith("header", StringComparison.Ordinal))
        && !(featuresOff ?? "").Split(',').Contains("notifications");
    private bool Collaborations => scene == CollaborationsScene;
    private bool _collaborationNotices = true;
    private NotificationBadge _badge = new(12);
    private NotificationQuietHours _quiet = new(enabled: true, prayerWindows: [new PrayerQuietWindow(780, 800)]);

    public Task<UserFeatures> GetViewerFeaturesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UserFeatures(Collaborations ? [UserFeatures.QuietHours, UserFeatures.Collaborations] : [UserFeatures.QuietHours]));

    public Task<NotificationBadge> GetBadgeAsync(CancellationToken cancellationToken = default) =>
        _enabled ? Task.FromResult(_badge) : Task.FromException<NotificationBadge>(new CatalogException("Notifications unavailable"));

    public Task<NotificationsPage> ListAsync(int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult(new NotificationsPage(Collaborations ? CollaborationNotices : new NotificationEntry[] {
            Item("1", "reviewApproved", "videoTitle", "Kindness in one minute", "الرفق في دقيقة", "/studio/video/demo/edit"),
            Item("2", "newComment", "videoTitle", "Highlights from Friday’s khutbah", "مقتطفات من خطبة الجمعة", "/watch/demo"),
            Item("4", "videoCommentHeld", "videoTitle", "Reflections on Surat al-Kahf", "تأملات في سورة الكهف", "/studio/demo-c1/comments?tab=held"),
            Item("5", "commentEditHeld", "channelName", "Noor Channel", "قناة النور", "/studio/demo-c1/comments?tab=held"),
            Item("3", "newSubscriber", "channelName", "Noor Channel", "قناة النور", "/channel/demo"),
        }, _badge));

    private NotificationEntry[] CollaborationNotices => [
        Collaboration("1", "collaborationInvited", 1, "Reflections on Surah Al-Kahf, part 1", "تأملات في سورة الكهف، الجزء الأول", "/studio/collaborations/demo-invitation"),
        Collaboration("2", "collaborationAccepted", 2, "Preparing for Ramadan", "الاستعداد لرمضان", "/studio/video/demo/edit"),
        Collaboration("4", "collaborationDeclined", 0, "The meaning of Al-Fatiha", "معاني سورة الفاتحة", "/studio/video/demo/edit"),
        Collaboration("3", "collaborationCancelledByTeam", 3, "Seerah: the Hijrah to Madinah", "السيرة: الهجرة إلى المدينة", "/studio/collaborations"),
    ];

    // The names as the server sends them: the plain one with the Arabic beside it
    private static NotificationEntry Collaboration(string id, string key, int channel, string en, string ar, string url)
    {
        var name = DemoCollaborations.Name(channel);
        return new NotificationEntry(id, "", "", key, "", id != "3", 0, new Dictionary<string, string>
        {
            ["ownerChannel"] = "Noor Channel", ["ownerChannel_ar"] = "قناة النور",
            ["channel"] = name.For("en"), ["channel_ar"] = name.For("ar"),
            ["videoTitle"] = en, ["videoTitle_ar"] = ar,
        }, url);
    }

    public Task<bool?> GetCollaborationNoticesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Collaborations ? _collaborationNotices : (bool?)null);

    public Task<bool?> SetCollaborationNoticesAsync(bool on, CancellationToken cancellationToken = default) =>
        Task.FromResult<bool?>(_collaborationNotices = on);

    private NotificationEntry Item(string id, string key, string parameter, string en, string ar, string url) =>
        new(id, "", "", key, "", id != "3", 0, new Dictionary<string, string> { [parameter] = language == "ar" ? ar : en }, url);

    public Task<NotificationBadge> MarkSeenAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult(_badge = new NotificationBadge(_badge.UnreadCount, 0));

    public Task<NotificationBadge> MarkReadAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_badge = new NotificationBadge(_badge.UnreadCount - 1, _badge.UnseenCount));

    public Task<NotificationBadge> MarkAllReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_badge = new NotificationBadge());

    public Task<NotificationQuietHours> GetQuietHoursAsync(CancellationToken cancellationToken = default) => Task.FromResult(_quiet);

    public Task<NotificationQuietHours> UpdateQuietHoursAsync(NotificationQuietHours quietHours, CancellationToken cancellationToken = default) =>
        Task.FromResult(_quiet = quietHours);
}
#endif
