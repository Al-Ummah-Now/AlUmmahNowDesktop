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
    private readonly bool _enabled = (scene.StartsWith("notifications-", StringComparison.Ordinal) || scene.StartsWith("header", StringComparison.Ordinal))
        && !(featuresOff ?? "").Split(',').Contains("notifications");
    private NotificationBadge _badge = new(12);
    private NotificationQuietHours _quiet = new(enabled: true, prayerWindows: [new PrayerQuietWindow(780, 800)]);

    public Task<UserFeatures> GetViewerFeaturesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UserFeatures([UserFeatures.QuietHours]));

    public Task<NotificationBadge> GetBadgeAsync(CancellationToken cancellationToken = default) =>
        _enabled ? Task.FromResult(_badge) : Task.FromException<NotificationBadge>(new CatalogException("Notifications unavailable"));

    public Task<NotificationsPage> ListAsync(int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult(new NotificationsPage(new NotificationEntry[] {
            Item("1", "reviewApproved", "videoTitle", "Kindness in one minute", "الرفق في دقيقة", "/studio/video/demo/edit"),
            Item("2", "newComment", "videoTitle", "Highlights from Friday’s khutbah", "مقتطفات من خطبة الجمعة", "/watch/demo"),
            Item("4", "videoCommentHeld", "videoTitle", "Reflections on Surat al-Kahf", "تأملات في سورة الكهف", "/studio/demo-c1/comments?tab=held"),
            Item("5", "commentEditHeld", "channelName", "Noor Channel", "قناة النور", "/studio/demo-c1/comments?tab=held"),
            Item("3", "newSubscriber", "channelName", "Noor Channel", "قناة النور", "/channel/demo"),
        }, _badge));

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
