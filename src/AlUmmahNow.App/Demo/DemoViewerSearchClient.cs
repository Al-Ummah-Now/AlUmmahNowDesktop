#if DEMO_HOOKS
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    public sealed class DemoViewerSearchClient : IViewerSearchClient, IViewerSaves, IViewerExploreClient, IViewerBrowseClient, IViewerCollectionsClient, IViewerCardActions, IViewerIdentityClient, IViewerSubscriptionsClient
    {
        private static ViewerSearchItem Item(string type, string id, string en, string ar,
            bool shortVideo = false, long? views = null) => new(type, id,
                new LocalizedText(en, new Dictionary<string, string> { ["ar"] = ar }), null, shortVideo, views);

        private readonly ViewerSearchItem[] _videos;
        private readonly ViewerSearchItem[] _channels;
        private readonly ViewerSearchItem _playlist;
        private readonly ViewerSearchItem _short;
        private readonly IReadOnlyList<ViewerSearchItem> _shorts;
        private readonly string? _banner;
        private readonly string? _avatar;
        private readonly List<ViewerComment> _comments;

        private readonly IReadOnlyList<ViewerChannelSection> _live;
        private readonly IReadOnlyList<ViewerChannelSection> _collaborations;

        private readonly DemoSubscriptions _subscribed;

        /// <param name="liveSections">The channel's Home has live streams, past ones and posts of its own.</param>
        public DemoViewerSearchClient(string? folder, string? language, bool liveSections = false, string scene = "")
        {
            _subscribed = new DemoSubscriptions(folder, scene);
            var streams = new DemoLiveClient(null, language ?? "en", off: true, thumbnails: folder);
            ViewerSearchItem Live(string id)
            {
                var stream = streams.ChannelStream(id);
                return new ViewerSearchItem("live", id, new LocalizedText(stream.Title), stream.ChannelName.Fallback, ThumbnailUrl: stream.ThumbnailUrl, Attribution: stream.ChannelName, Live: stream);
            }

            ViewerChannelSection Section(string kind, params ViewerSearchItem[] items) => new(new LocalizedText(""), items, kind);
            _collaborations = !DemoCollaborations.On ? Array.Empty<ViewerChannelSection>() : new[]
            {
                Section("collaborations", new DemoCatalogClient(folder, language ?? "en").ReviewVideos.Where(video => video.Collaborators.Count > 0).Take(8)
                    .Select(video => new ViewerSearchItem("video", video.Id, video.Title, video.ChannelName.Fallback, false, video.Views, video.ThumbnailUrl,
                        Duration: video.DurationSeconds, PublishedAt: video.PublishedAt, Attribution: video.ChannelName, ChannelId: video.ChannelId, Collaborators: video.Collaborators)).ToArray()),
            };
            _live = !liveSections ? Array.Empty<ViewerChannelSection>() : new[]
            {
                Section("live_streams", Live(DemoLiveClient.LiveId), Live(DemoLiveClient.PremiereId), Live(DemoLiveClient.SoonId)),
                Section("community_posts",
                    Item("post", "demo-post", "Part two starts after Isha on Friday. Which surah should we read next?", "يبدأ الجزء الثاني بعد العشاء يوم الجمعة. أي سورة نقرأ بعدها؟") with
                        { ThumbnailUrl = new DemoCatalogClient(folder, language ?? "en").ReviewVideos[9].ThumbnailUrl, PublishedAt = DemoClock.Now.AddDays(-1) },
                    Item("post", "demo-post-2", "Thank you to everyone who joined us this week.", "شكرًا لكل من انضم إلينا هذا الأسبوع.") with { PublishedAt = DemoClock.Now.AddDays(-4) }),
                Section("live_streams_past", Live(DemoLiveClient.RecordingId), Live(DemoLiveClient.PremiereEndedId)),
            };
            _comments = DemoCollaborations.Comments(language == "ar").Concat((language == "ar"
                ? new[] { "جزاكم الله خيرًا على هذا التذكير.", "صوت جميل وتدبّر عميق.", "متى الجزء الثاني؟" }
                : new[] { "JazakAllahu khayran for this reminder.", "Beautiful voice and deep reflection.", "When is part two coming out?" }).Select(text => new ViewerComment(text))).ToList();
            string? Artwork(string name)
            {
                if (string.IsNullOrEmpty(folder)) return null;
                var file = Path.Combine(folder!, name);
                return File.Exists(file) ? new Uri(Path.GetFullPath(file)).AbsoluteUri : null;
            }

            _banner = Artwork("channel-banner.jpg");
            _avatar = Artwork("channel-avatar.jpg");
            _videos = new DemoCatalogClient(folder, language ?? "en").ReviewVideos.Select(video =>
                new ViewerSearchItem("video", video.Id, video.Title, video.ChannelName.Fallback, false,
                    video.Views, video.ThumbnailUrl, Duration: video.DurationSeconds, PublishedAt: video.PublishedAt,
                    AvatarUrl: Artwork("channel-avatar.jpg"), Attribution: video.ChannelName,
                    ChannelId: video.ChannelId, Collaborators: video.Collaborators.Count > 0 ? video.Collaborators : null)).ToArray();
            _channels = Enumerable.Range(0, 8).Select(i => Item("channel", i == 0 ? "demo-channel" : $"demo-channel-{i}",
                new[] { "Recitation and reflection", "Al-Huda Channel", "Masjid Live", "Seerah Stories", "The Arabic Reader", "Ramadan Journal", "Quran Circle", "Community Voices" }[i],
                new[] { "تلاوة وتدبر", "قناة الهدى", "المسجد مباشر", "حكايات السيرة", "القارئ العربي", "يوميات رمضان", "حلقة القرآن", "أصوات المجتمع" }[i]) with
                {
                    Subtitle = i == 0 ? "@recitation" : null,
                    ThumbnailUrl = Artwork("channel-avatar.jpg"),
                    Count = 2400 - i * 193,
                }).ToArray();
            _short = Item("video", FixtureMediaCatalog.ShortId,
                "Reflections on Surah Al-Kahf, part 1", "تأملات في سورة الكهف، الجزء الأول", shortVideo: true, views: 1245000) with
            {
                ThumbnailUrl = Artwork("live-al-kahf.jpg"),
                AvatarUrl = Artwork("channel-avatar.jpg"),
                Subtitle = DemoCatalogClient.ChannelName(2, language ?? "en"),
                Duration = 16,
                PublishedAt = DemoClock.Now.AddDays(-2),
            };
            _shorts = DemoShorts.Items(folder, language ?? "en");
            _playlist = Item("playlist", "demo-playlist", "Selected recitations", "تلاوات مختارة") with
            {
                ThumbnailUrl = _videos[1].ThumbnailUrl,
                Subtitle = _channels[0].Title.For(language ?? "en"),
                Count = 8,
            };
        }

        public Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken cancellationToken)
        {
            var categories = new[]
            {
                new ExploreCategory("quran_recitation", Item("category", "", "Quran recitation", "تلاوة القرآن").Title, 2400, _videos[0].ThumbnailUrl),
                new ExploreCategory("hadith_studies", Item("category", "", "Hadith", "الحديث").Title, 1800, _videos[4].ThumbnailUrl),
                new ExploreCategory("islamic_history", Item("category", "", "Islamic history", "التاريخ الإسلامي").Title, 910, _videos[8].ThumbnailUrl),
            };
            return Task.FromResult(new ViewerExplorePage(categories,
                new[] { new ExploreRail(Item("rail", "", "Seasonal recitations", "تلاوات الموسم").Title,
                    _videos.Skip(8).Take(8).ToArray()) }, _channels));
        }

        public Task<ExploreTrending> TrendingAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ExploreTrending("new_this_week", _videos.Take(8).ToArray()));

        public Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerChannel(_channels.FirstOrDefault(channel => channel.Id == id) ?? _channels[0],
                Item("description", "", "Quran recitation, reflections, and conversations with the community.",
                    "تلاوات قرآنية وتأملات وحوارات مع المجتمع.").Title,
                new[] { "home", "videos", "shorts", "live", "playlists", "about" }
                    .Select(key => new ViewerChannelTab(key, new LocalizedText(""))).ToArray(),
                "home", _banner));

        public Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(section switch { "shorts" => _shorts.Skip(DemoShorts.Playable).Take(5).ToArray(), "playlists" => new[] { _playlist }, _ => _videos.Take(8).ToArray() }, null));

        public Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(_subscribed.HasNoVideos ? Array.Empty<ViewerSearchItem>() : _videos.Take(8).ToArray(), null));

        public Task<SubscribedChannelsRowPage> SubscribedRowAsync(int page, CancellationToken cancellationToken) => _subscribed.SubscribedRowAsync(page, cancellationToken);

        public Task<SubscribedChannelsPage> SubscribedChannelsAsync(SubscribedChannelsQuery query, int page, CancellationToken cancellationToken) =>
            _subscribed.SubscribedChannelsAsync(query, page, cancellationToken);

        public Task MarkVisitedAsync(string? channelId, CancellationToken cancellationToken) => _subscribed.MarkVisitedAsync(channelId, cancellationToken);
        public Task<EndedSubscription> UnsubscribeAsync(string channelId, CancellationToken cancellationToken) => _subscribed.UnsubscribeAsync(channelId, cancellationToken);
        public Task ResubscribeAsync(EndedSubscription ended, CancellationToken cancellationToken) => _subscribed.ResubscribeAsync(ended, cancellationToken);

        public Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(_videos.Take(8).ToArray(), null));

        public Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerPlaylistPage(_playlist.Title, new ViewerSearchPage(_videos.Skip(1).Take(8).ToArray(), null)));

        public Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken) =>
            DemoHooks.Automation is "shorts-failed" or "shorts-menu-failed" ? Task.FromException<ViewerSearchPage>(new CatalogException("HTTP 503"))
            : DemoHooks.Automation == "shorts-loading" ? new TaskCompletionSource<ViewerSearchPage>().Task
            : Task.FromResult(ShortsAfter(DemoHooks.Automation == "shorts-few" ? _shorts.Take(3).ToArray() : _shorts, after));

        /// <summary>As the server: twelve after the one asked for, else from the newest.</summary>
        private static ViewerSearchPage ShortsAfter(IReadOnlyList<ViewerSearchItem> all, string? after)
        {
            var start = after == null ? 0 : all.TakeWhile(item => item.Id != after).Count() + 1;
            var items = all.Skip(start).Take(12).ToArray();
            return new ViewerSearchPage(items, start + items.Length < all.Count ? items[items.Length - 1].Id : null);
        }

        public Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerChannelAbout(_channels[0].Title, null, null, 1200, Array.Empty<(string, Uri)>()));

        public Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ViewerChannelSection>>(_collaborations.Concat(_live).Append(new ViewerChannelSection(_playlist.Title, _videos.Take(8).ToArray())).ToArray());

        /// <summary>The channel the review account is subscribed to from the start.</summary>
        public const string SubscribedChannelId = "demo-channel-1";

        private readonly HashSet<string> _subscriptions = new HashSet<string>(DemoCollaborations.Followed) { SubscribedChannelId };

        public Task<ChannelSubscription> SubscriptionAsync(string channelId, CancellationToken token) =>
            Task.FromResult(new ChannelSubscription(_subscriptions.Contains(channelId), DemoCollaborations.Subscribers(channelId) ?? _channels.FirstOrDefault(c => c.Id == channelId)?.Count));

        public Task<ChannelSubscription> SetSubscribedAsync(string channelId, bool subscribed, CancellationToken token)
        {
            _subscribed.Set(channelId, subscribed);
            if (subscribed) _subscriptions.Add(channelId);
            else _subscriptions.Remove(channelId);
            return SubscriptionAsync(channelId, token);
        }

        public Task<bool> ToggleSubscriptionAsync(string channelId, CancellationToken token)
        {
            if (_subscriptions.Remove(channelId)) return Task.FromResult(false);
            _subscriptions.Add(channelId);
            return Task.FromResult(true);
        }

        private readonly HashSet<string> _saved = new HashSet<string>();
        public Task<bool> IsSavedAsync(string videoId, CancellationToken token) => Task.FromResult(_saved.Contains(videoId));

        public Task SetSavedAsync(string videoId, bool saved, CancellationToken token)
        {
            if (saved) _saved.Add(videoId);
            else _saved.Remove(videoId);
            return Task.CompletedTask;
        }

        public Task SetLikedAsync(string videoId, bool liked, CancellationToken token) => Task.CompletedTask;

        public Task<IReadOnlyList<ViewerComment>> CommentsAsync(string videoId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ViewerComment>>(_comments.ToArray());

        public Task PostCommentAsync(string videoId, string text, CancellationToken token)
        {
            if (DemoHooks.Automation == "comment-too-often") throw new CatalogException("HTTP 429", retryAfter: TimeSpan.FromMinutes(1), isTooOften: true);
            _comments.Insert(0, new ViewerComment(text.Trim()));
            return Task.CompletedTask;
        }

        // Act as: the review account and two channels it can act as, names in both languages
        public Task<ViewerPerson> MeAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerPerson(language == "ar" ? "عبد الله الأمين" : "Abdullah Al-Amin", null));

        public Task<IReadOnlyList<CoreBridge.Studio.StudioChannel>> MyChannelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CoreBridge.Studio.StudioChannel>>(new[]
            {
                new CoreBridge.Studio.StudioChannel("demo-acting-channel", "Masjid An-Noor Media", "@annoor", _avatar, true,
                    CoreBridge.Studio.ChannelRole.Owner, Array.Empty<string>(), false, new Dictionary<string, string> { ["ar"] = "إعلام مسجد النور" }),
                new CoreBridge.Studio.StudioChannel("demo-acting-editor", "Quran Circle", "@qurancircle", null, false,
                    CoreBridge.Studio.ChannelRole.Editor, Array.Empty<string>(), false, new Dictionary<string, string> { ["ar"] = "حلقة القرآن" }),
            });

        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(query.Text == "Moonlght" ? Array.Empty<ViewerSearchItem>() : query.Type switch
            {
                "channel" => _channels,
                "playlist" => new[] { _playlist },
                "video" when query.Format == "short" => new[] { _short },
                "video" => _videos.Take(8).ToArray(),
                _ => new[] { _videos[0], _channels[0], _playlist, _short }.Concat(_videos.Skip(4).Take(5)).ToArray(),
            }, null));

        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ViewerSearchItem>>(new[] { _videos[0], _channels[0], _playlist });
    }
}
#endif
