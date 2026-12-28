using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.ViewModels
{
    public sealed partial class NotificationsViewModel : ObservableObject, IDisposable
    {
        private readonly INotificationsClient _client;
        private readonly Localizer _localizer;

        [ObservableProperty] private LoadState _state = LoadState.Loading;
        [ObservableProperty] private bool _isQuietHoursEnabled;
        [ObservableProperty] private bool _isAvailable;

        /// <summary>Whether notices about collaborations arrive; null hides the choice.</summary>
        [ObservableProperty] private bool? _collaborationNotices;
        [ObservableProperty] private NotificationBadge _badge = new NotificationBadge();
        [ObservableProperty] private NotificationQuietHours _quietHours = new NotificationQuietHours();

        public NotificationsViewModel(INotificationsClient client, Localizer localizer)
        {
            _client = client;
            _localizer = localizer;
            _localizer.LanguageChanged += LanguageChanged;
        }

        private void LanguageChanged(object? sender, EventArgs e)
        {
            OnPropertyChanged(nameof(BadgeText));
            OnPropertyChanged(nameof(BellLabel));
            OnPropertyChanged(nameof(QuietWindowLabel));
        }

        public void Dispose() => _localizer.LanguageChanged -= LanguageChanged;

        public ObservableCollection<NotificationEntry> Items { get; } = new ObservableCollection<NotificationEntry>();

        public string BadgeText => _localizer.BadgeCap9(Badge.VisibleCount);
        public bool HasBadge => Badge.VisibleCount > 0;
        public bool HasUnread => Items.Any(i => i.IsUnread);
        public bool IsPrayerQuietVisible => IsQuietHoursEnabled && QuietHours.PrayerWindows.Count > 0;

        public string AccessibleTitleFor(NotificationEntry entry)
        {
            var title = TitleFor(entry);
            return entry.IsUnread ? _localizer.Format("notifications.unread", title) : title;
        }

        public string TitleFor(NotificationEntry entry)
        {
            string Param(string name) =>
                entry.Parameters.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v : "";

            var isAr = _localizer.Language == "ar";
            var video = Param("videoTitle");
            var stream = Param("streamTitle");
            var channel = Param("channelName");
            if (string.IsNullOrEmpty(channel) && isAr) channel = Param("channel_ar");
            if (string.IsNullOrEmpty(channel)) channel = Param("channel");
            var tier = isAr ? Param("tier_ar") : Param("tier_en");
            if (string.IsNullOrEmpty(tier)) tier = Param("tier");

            switch (entry.NotificationKey)
            {
                case "newVideo" when !string.IsNullOrEmpty(channel) && !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.newVideo", channel, video);
                case "liveStarted" when !string.IsNullOrEmpty(channel) && !string.IsNullOrEmpty(stream.Length > 0 ? stream : video):
                    return _localizer.Format("notifications.msg.liveStarted", channel, stream.Length > 0 ? stream : video);
                case "liveSoon" when !string.IsNullOrEmpty(channel) && !string.IsNullOrEmpty(stream):
                    return _localizer.Format("notifications.msg.liveSoon", channel, stream);
                case "premiereCancelled" when !string.IsNullOrEmpty(stream):
                    return _localizer.Format("notifications.msg.premiereCancelled", stream);
                case "commentReply" when !string.IsNullOrEmpty(Param("actorName")):
                    return _localizer.Format("notifications.msg.commentReply", Param("actorName"));
                case "newComment" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.newComment", video);
                case "videoCommentHeld" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.videoCommentHeld", video);
                case "postCommentHeld" when !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.postCommentHeld", channel);
                case "commentEditHeld" when !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.commentEditHeld", channel);
                case "newSubscriber" when !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.newSubscriber", channel);
                case "uploadReady" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.uploadReady", video);
                case "uploadFailed" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.uploadFailed", video);
                case "reviewApproved" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.reviewApproved", video);
                case "reviewRejected" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.reviewRejected", video);
                case "reviewNeeded" when !string.IsNullOrEmpty(video):
                    return _localizer.Format("notifications.msg.reviewNeeded", video);
                case "channelInviteReceived" when !string.IsNullOrEmpty(Param("inviter")) && !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.channelInviteReceived", Param("inviter"), channel);
                case "channelInviteAccepted" when !string.IsNullOrEmpty(Param("member")) && !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.channelInviteAccepted", Param("member"), channel);
                case "channelRoleChanged" when !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.channelRoleChanged", channel);
                case "channelMemberRemoved" when !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.channelMemberRemoved", channel);
                case "channelMemberLeft" when !string.IsNullOrEmpty(Param("member")) && !string.IsNullOrEmpty(channel):
                    return _localizer.Format("notifications.msg.channelMemberLeft", Param("member"), channel);
                case "tierRequestApproved" when !string.IsNullOrEmpty(tier):
                    return _localizer.Format("notifications.msg.tierRequestApproved", tier);
                case "tierRequestDeclined" when !string.IsNullOrEmpty(tier):
                    return _localizer.Format("notifications.msg.tierRequestDeclined", tier);
                case "tierRequestReceived" when !string.IsNullOrEmpty(tier):
                    return _localizer.Format("notifications.msg.tierRequestReceived", tier);
            }

            if (CollaborationMessage(entry, isAr) is { } collaboration) return collaboration;
            var titleKey = "notifications.title." + entry.NotificationKey;
            var resolved = _localizer[titleKey];
            if (resolved != titleKey) return resolved;
            return !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title : _localizer["notifications.title.default"];
        }

        /// <summary>The sentence of a notice about a collaboration; null for any other, or when a name is missing.</summary>
        private string? CollaborationMessage(NotificationEntry entry, bool arabic)
        {
            string Param(string name)
            {
                string Of(string key) => entry.Parameters.TryGetValue(key, out var v) ? v.Trim() : "";
                var value = arabic && Of(name + "_ar") is { Length: > 0 } own ? own : Of(name);
                return value.Length > 0 ? Localizer.Isolate(value) : "";
            }

            var (owner, channel, video) = (Param("ownerChannel"), Param("channel"), Param("videoTitle"));
            if (channel.Length == 0 || video.Length == 0) return null;
            string Say(params object[] names) => _localizer.Format("notifications.msg." + entry.NotificationKey, names);
            return entry.NotificationKey switch
            {
                "collaborationInvited" or "collaborationRemoved" when owner.Length > 0 => Say(owner, channel, video),
                "collaborationFileReplaced" or "collaborationAudienceChanged" when owner.Length > 0 => Say(owner, video, channel),
                "collaborationAccepted" or "collaborationDeclined" or "collaborationWithdrawn" or "collaborationCancelledByTeam" => Say(channel, video),
                "collaborationRemovedByTeam" when Param("reason") is { Length: > 0 } reason => Say(channel, video, reason),
                "collaborationTakenDown" => Say(video, channel),
                _ => null,
            };
        }

        public string QuietWindowLabel => _localizer.Format(
            "notifications.quietWindow",
            _localizer.MinuteOfDay(QuietHours.StartMinute),
            _localizer.MinuteOfDay(QuietHours.EndMinute),
            Localizer.Isolate(QuietHours.Timezone));

        public string BellLabel => HasBadge ? _localizer.Format("notifications.bellCount", BadgeText) : _localizer["notifications.title"];

        partial void OnBadgeChanged(NotificationBadge value)
        {
            OnPropertyChanged(nameof(BadgeText));
            OnPropertyChanged(nameof(HasBadge));
            OnPropertyChanged(nameof(BellLabel));
        }

        public async Task RefreshBadgeAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var badge = await _client.GetBadgeAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Badge = badge;
                IsAvailable = true;
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IsAvailable = false;
            }
        }

        public async Task OpenInboxAsync(CancellationToken cancellationToken = default)
        {
            State = LoadState.Loading;
            try
            {
                try
                {
                    var features = await _client.GetViewerFeaturesAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    IsQuietHoursEnabled = features.IsOn(UserFeatures.QuietHours);
                    CollaborationNotices = await ReadCollaborationNoticesAsync(features, cancellationToken);
                }
                catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IsQuietHoursEnabled = false;
                }

                var page = await _client.ListAsync(20, cancellationToken);
                var badge = page.Items.Count > 0
                    ? await _client.MarkSeenAsync(page.Items.Select(i => i.Id).ToArray(), cancellationToken)
                    : page.Badge;
                cancellationToken.ThrowIfCancellationRequested();
                Badge = badge;
                Items.Clear();
                foreach (var item in page.Items)
                    Items.Add(badge.MenuOpen == NotificationMenuOpenMode.Read ? item.AsRead() : item);
                if (IsQuietHoursEnabled)
                {
                    try
                    {
                        var quiet = await _client.GetQuietHoursAsync(cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        QuietHours = quiet;
                    }
                    catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        IsQuietHoursEnabled = false;
                        QuietHours = new NotificationQuietHours();
                    }
                }
                else
                {
                    QuietHours = new NotificationQuietHours();
                }

                RaiseComputed();
                State = Items.Count == 0 ? LoadState.Empty : LoadState.Content;
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                State = LoadState.Error;
            }
        }

        private async Task<bool?> ReadCollaborationNoticesAsync(UserFeatures features, CancellationToken cancellationToken)
        {
            if (!features.IsOn(UserFeatures.Collaborations)) return null;
            try
            {
                return await _client.GetCollaborationNoticesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }

        public async Task SetCollaborationNoticesAsync(bool on, CancellationToken cancellationToken = default)
        {
            if (CollaborationNotices is not { } before) return;
            CollaborationNotices = on;
            try
            {
                var saved = await _client.SetCollaborationNoticesAsync(on, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                CollaborationNotices = saved;
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CollaborationNotices = before;
            }
        }

        public async Task MarkAllReadAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var badge = await _client.MarkAllReadAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Badge = new NotificationBadge(badge.UnreadCount, badge.UnseenCount, Badge.MenuOpen);
                for (var i = 0; i < Items.Count; ++i) Items[i] = Items[i].AsRead();
                RaiseComputed();
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        public async Task MarkReadAsync(NotificationEntry entry, CancellationToken cancellationToken = default)
        {
            if (!entry.IsUnread) return;
            try
            {
                var badge = await _client.MarkReadAsync(entry.Id, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Badge = new NotificationBadge(badge.UnreadCount, badge.UnseenCount, Badge.MenuOpen);
                var index = Items.IndexOf(entry);
                if (index >= 0) Items[index] = entry.AsRead();
                RaiseComputed();
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        public async Task SetDailyQuietAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            if (!IsQuietHoursEnabled) return;
            await SaveQuietAsync(QuietHours.With(enabled: enabled), cancellationToken);
        }

        public async Task SetPrayerQuietAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            if (!IsPrayerQuietVisible) return;
            await SaveQuietAsync(QuietHours.With(prayerQuietEnabled: enabled), cancellationToken);
        }

        /// <summary>
        /// Syncs locally computed prayer quiet windows (Epic 21.1) when non-empty and changed.
        /// </summary>
        public async Task SyncPrayerWindowsAsync(IReadOnlyList<PrayerQuietWindow> localWindows, string timezone, CancellationToken cancellationToken = default)
        {
            if (!IsQuietHoursEnabled || localWindows.Count == 0) return;
            var trimmed = localWindows.Take(5).ToArray();
            var sameZone = QuietHours.Timezone == timezone;
            var sameWindows = QuietHours.PrayerWindows.Count == trimmed.Length
                && QuietHours.PrayerWindows.Zip(trimmed, (a, b) => a.StartMinute == b.StartMinute && a.EndMinute == b.EndMinute).All(x => x);
            if (sameZone && sameWindows) return;
            await SaveQuietAsync(QuietHours.With(timezone: timezone, prayerWindows: trimmed), cancellationToken);
        }

        private async Task SaveQuietAsync(NotificationQuietHours next, CancellationToken cancellationToken)
        {
            var previous = QuietHours;
            QuietHours = next;
            OnPropertyChanged(nameof(QuietWindowLabel));
            OnPropertyChanged(nameof(IsPrayerQuietVisible));
            try
            {
                var saved = await _client.UpdateQuietHoursAsync(next, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                QuietHours = saved;
                OnPropertyChanged(nameof(QuietWindowLabel));
                OnPropertyChanged(nameof(IsPrayerQuietVisible));
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QuietHours = previous;
                OnPropertyChanged(nameof(QuietWindowLabel));
                OnPropertyChanged(nameof(IsPrayerQuietVisible));
            }
        }

        private void RaiseComputed()
        {
            OnPropertyChanged(nameof(HasUnread));
            OnPropertyChanged(nameof(QuietWindowLabel));
            OnPropertyChanged(nameof(IsPrayerQuietVisible));
        }
    }

    public sealed partial class EventsCalendarViewModel : ObservableObject
    {
        private readonly IEventsClient _client;
        private readonly Localizer _localizer;

        [ObservableProperty] private bool _isFeatureEnabled;
        [ObservableProperty] private LoadState _state = LoadState.Empty;
        [ObservableProperty] private string? _selectedFilter;

        public EventsCalendarViewModel(IEventsClient client, Localizer localizer)
        {
            _client = client;
            _localizer = localizer;
        }

        public ObservableCollection<CalendarEvent> Items { get; } = new ObservableCollection<CalendarEvent>();

        public string SubtitleFor(CalendarEvent ev) =>
            _localizer.Join(ev.LocalizedChannelName(_localizer.Language), DateTimeOffset.TryParse(ev.ScheduledStartAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? _localizer.DateTime(at) : null);

        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var features = await _client.GetViewerFeaturesAsync(cancellationToken);
                if (!features.IsOn(UserFeatures.EventCalendar))
                {
                    HideFeature();
                    return;
                }

                IsFeatureEnabled = true;
                await LoadEventsAsync(cancellationToken);
            }
            catch (CatalogException)
            {
                HideFeature();
            }
        }

        public async Task SelectFilterAsync(string? eventType, CancellationToken cancellationToken = default)
        {
            SelectedFilter = eventType;
            if (!IsFeatureEnabled) return;
            await LoadEventsAsync(cancellationToken);
        }

        private async Task LoadEventsAsync(CancellationToken cancellationToken)
        {
            State = LoadState.Loading;
            try
            {
                var list = await _client.ListUpcomingAsync(SelectedFilter, 24, cancellationToken);
                Items.Clear();
                foreach (var item in list) Items.Add(item);
                State = Items.Count == 0 ? LoadState.Empty : LoadState.Content;
            }
            catch (CatalogException)
            {
                State = LoadState.Error;
            }
        }

        private void HideFeature()
        {
            IsFeatureEnabled = false;
            Items.Clear();
            State = LoadState.Empty;
        }
    }
}
