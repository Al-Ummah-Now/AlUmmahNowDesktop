#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// The channels the review account is subscribed to, in the server's order, and the scenes of CI that show them:
    /// <c>subscriptions…</c> is the page with the row and the videos, <c>all-subscriptions-…</c> the page of all of them.
    /// </summary>
    public sealed class DemoSubscriptions : IViewerSubscriptionsClient
    {
        public const string RowScene = "subscriptions";
        public const string AllScene = "all-subscriptions";

        private const int RowPage = 8;
        private const int ListPage = 24;

        private readonly string _scene;
        private readonly List<SubscribedChannel> _channels;
        private readonly Dictionary<string, (SubscribedChannel Channel, int Index)> _gone = new();

        public DemoSubscriptions(string? folder, string scene)
        {
            _scene = scene;
            var count = scene is "subscriptions-none" or "all-subscriptions-empty" ? 0
                : scene.EndsWith("-1", StringComparison.Ordinal) ? 1
                : scene.EndsWith("-7", StringComparison.Ordinal) ? 7
                : scene.StartsWith(AllScene, StringComparison.Ordinal) ? 40 : 14;
            _channels = All(folder).Take(count).ToList();
        }

        private static IEnumerable<SubscribedChannel> All(string? folder)
        {
            SubscribedChannel Channel(string id, string en, string ar, double? hours, long? subscribers, string? picture = null, bool live = false, bool fresh = false)
            {
                var file = picture == null || string.IsNullOrEmpty(folder) ? null : Path.GetFullPath(Path.Combine(folder!, picture));
                return new SubscribedChannel(id, new LocalizedText(en, new Dictionary<string, string> { ["ar"] = ar }), id,
                    file != null && File.Exists(file) ? new Uri(file).AbsoluteUri : null, live, fresh, subscribers,
                    hours is { } ago ? DemoClock.Now.AddHours(-ago) : null);
            }

            return new[]
            {
                Channel("demo-channel", "Recitation and reflection", "تلاوة وتدبر", 2, 2400, picture: "channel-avatar.jpg", live: true, fresh: true),
                Channel("demo-channel-1", "Evening Circle", "حلقة المساء", 30, 1240, live: true),
                Channel("patience-daily", "Patience Every Day", "الصبر كل يوم", 3, 8300, picture: "thumb-3.jpg", fresh: true),
                Channel("ramadan-kitchen", "Ramadan Kitchen", "مطبخ رمضان", 9, 212000, picture: "thumb-7.jpg", fresh: true),
                Channel("garden-notes", "Garden Notes", "يوميات الحديقة", 26, 87, fresh: true),
                Channel("young-builders", "Young Builders Workshop", "ورشة البنّائين الصغار", 50, 3410, picture: "thumb-12.jpg"),
                Channel("straightforwardness", "Straightforwardness", "الاستقامة", 74, 640),
                Channel("travel-journal", "Travel Journal", "دفتر السفر", 99, 15900, picture: "thumb-9.jpg"),
                Channel("family-table", "The Family Table", "مائدة العائلة", 170, 1),
                Channel("arabic-letters", "Arabic Letters for Everyone at Home and on the Way", "الحروف العربية للجميع في البيت وعلى الطريق وفي كل مكان", 260, 1350000, picture: "thumb-15.jpg"),
                Channel("night-sky", "Night Sky", "سماء الليل", 400, 2760, picture: "thumb-18.jpg"),
                Channel("book-corner", "Book Corner", "ركن الكتاب", 720, 410),
                Channel("neighbourhood", "Neighbourhood News", "أخبار الحي", 1500, 11),
                Channel("new-page", "New Page", "صفحة جديدة", null, null),
            }.Concat(Topics.Select((topic, i) => Channel("topic-" + (i + 1), topic.En, topic.Ar, 1600 + i * 90, 5200 - i * 190)));
        }

        private static readonly (string En, string Ar)[] Topics =
        {
            ("Woodwork at Home", "النجارة في البيت"),
            ("Morning Walks", "مشي الصباح"),
            ("Calligraphy Desk", "طاولة الخط"),
            ("Beekeeping Basics", "أساسيات تربية النحل"),
            ("Simple Maths", "رياضيات مبسّطة"),
            ("Old Maps", "خرائط قديمة"),
            ("Bread and Olive Oil", "خبز وزيت"),
            ("Mountain Villages", "قرى الجبال"),
            ("Paper Crafts", "أشغال الورق"),
            ("Bicycle Repair", "إصلاح الدراجات"),
            ("Sea and Fishermen", "البحر والصيادون"),
            ("Desert Plants", "نباتات الصحراء"),
            ("Letters to My Children", "رسائل إلى أولادي"),
            ("Knitting Circle", "حلقة الحياكة"),
            ("Bridges and Towers", "جسور وأبراج"),
            ("Coffee Stories", "حكايات القهوة"),
            ("First Aid", "الإسعافات الأولية"),
            ("The Reading Room", "غرفة القراءة"),
            ("Weather Watch", "راصد الطقس"),
            ("Home Repairs", "إصلاحات المنزل"),
            ("Pottery Wheel", "دولاب الفخار"),
            ("Birds of the City", "طيور المدينة"),
            ("Family Budget", "ميزانية الأسرة"),
            ("Rivers and Lakes", "أنهار وبحيرات"),
            ("Photo Walk", "جولة بالكاميرا"),
            ("Weekend Projects", "مشاريع نهاية الأسبوع"),
        };

        /// <summary>The page has no videos.</summary>
        public bool HasNoVideos => _scene is "subscriptions-none" or "subscriptions-no-videos" or "subscriptions-failed-empty";

        public bool Contains(string id) => _channels.Any(c => c.Id == id);

        public void Set(string id, bool subscribed)
        {
            var index = _channels.FindIndex(c => c.Id == id);
            if (!subscribed && index >= 0)
            {
                _gone[id] = (_channels[index], index);
                _channels.RemoveAt(index);
            }
            else if (subscribed && index < 0 && _gone.TryGetValue(id, out var gone)) _channels.Insert(Math.Min(gone.Index, _channels.Count), gone.Channel);
        }

        public async Task<SubscribedChannelsRowPage> SubscribedRowAsync(int page, CancellationToken cancellationToken)
        {
            if (_scene is "subscriptions-failed" or "subscriptions-failed-empty") throw new CatalogException("503");
            if (_scene == "subscriptions-loading") await Task.Delay(Timeout.Infinite, cancellationToken);
            // Eight at a time, so the row reads its later pages here too
            return new SubscribedChannelsRowPage(_channels.Skip((page - 1) * RowPage).Take(RowPage).ToArray(), _channels.Count, page * RowPage < _channels.Count);
        }

        public async Task<SubscribedChannelsPage> SubscribedChannelsAsync(SubscribedChannelsQuery query, int page, CancellationToken cancellationToken)
        {
            if (_scene == "all-subscriptions-failed" || (_scene == "all-subscriptions-more-failed" && page > 1)) throw new CatalogException("503");
            if (_scene.StartsWith("all-subscriptions-loading", StringComparison.Ordinal)) await Task.Delay(Timeout.Infinite, cancellationToken);
            var found = _channels.Where(c => (query.Filter != SubscriptionFilter.New || c.HasNew) && (query.Filter != SubscriptionFilter.Live || c.IsLive)
                && (query.Text.Length == 0 || new[] { "en", "ar" }.Any(l => c.Name.For(l).IndexOf(query.Text, StringComparison.OrdinalIgnoreCase) >= 0))).ToList();
            if (query.Sort == SubscriptionSort.Name) found = found.OrderBy(c => c.DisplayName(query.Language), StringComparer.CurrentCultureIgnoreCase).ToList();
            else if (query.Sort == SubscriptionSort.Recent) found.Reverse();
            return new SubscribedChannelsPage(found.Skip((page - 1) * ListPage).Take(ListPage).ToArray(), found.Count, page * ListPage < found.Count,
                new SubscriptionCounts(_channels.Count, _channels.Count(c => c.HasNew), _channels.Count(c => c.IsLive)));
        }

        public Task MarkVisitedAsync(string? channelId, CancellationToken cancellationToken)
        {
            for (var i = 0; i < _channels.Count; i++)
                if (channelId == null || _channels[i].Id == channelId) _channels[i] = _channels[i] with { HasNew = false };
            return Task.CompletedTask;
        }

        public Task<EndedSubscription> UnsubscribeAsync(string channelId, CancellationToken cancellationToken)
        {
            Set(channelId, false);
            return Task.FromResult(new EndedSubscription(channelId, new[] { "me" }, null));
        }

        public Task ResubscribeAsync(EndedSubscription ended, CancellationToken cancellationToken)
        {
            Set(ended.ChannelId, true);
            return Task.CompletedTask;
        }

        // ---- The scenes

        public static bool IsScene(string scene) => scene.StartsWith(RowScene, StringComparison.Ordinal) || scene.StartsWith(AllScene, StringComparison.Ordinal);

        /// <summary>Opens the scene's page, in the state it is for. The person is signed in.</summary>
        public static async Task OpenAsync(string scene, ViewerSubscriptionsViewModel subscriptions, Navigator navigator)
        {
            if (scene.StartsWith(RowScene, StringComparison.Ordinal))
            {
                navigator.Push(new Route.Subscriptions());
                return;
            }

            var route = new Route.AllSubscriptions();
            var page = subscriptions.PageOf(route);
            subscriptions.AsList = scene.Contains("-list");
            if (scene.Contains("-none-found")) await page.SearchAsync("Moonlght");
            else if (scene.Contains("-undo") || scene.Contains("-more-failed") || scene.Contains("-end") || scene.Contains("-ask")) await page.OpenAsync();
            if (scene.Contains("-undo")) await page.UnsubscribeAsync(page.Channels[2]);
            if (scene.Contains("-more-failed") || scene.Contains("-end"))
            {
                await page.LoadMoreAsync();
                page.Scroll = double.MaxValue;
            }

            navigator.Push(route);
        }

        /// <summary>Whether the page is what the scene asks for; null when it is none of these.</summary>
        public static bool? Passed(string scene, ViewerSubscriptionsViewModel? subscriptions, Navigator navigator)
        {
            if (!IsScene(scene)) return null;
            if (subscriptions == null) return false;
            if (scene.StartsWith(RowScene, StringComparison.Ordinal))
            {
                var row = subscriptions.Row;
                return navigator.Current is Route.Subscriptions && scene switch
                {
                    "subscriptions-none" => row.HasNone && subscriptions.EmptyFeedKey == "viewer.subscriptions.empty.notSubscribed",
                    "subscriptions-failed" or "subscriptions-failed-empty" => row.State == LoadState.Error,
                    "subscriptions-loading" => row.State == LoadState.Loading,
                    "subscriptions-1" => row.Channels.Count == 1 && !row.HasMore,
                    _ => row.Channels.Count >= RowPage && row.Count == 14 && row.Channels[0].IsLive,
                };
            }

            if (navigator.Current is not Route.AllSubscriptions route) return false;
            var page = subscriptions.PageOf(route);
            if (subscriptions.AsList != scene.Contains("-list")) return false;
            return scene.Contains("-none-found") ? page.IsEmpty && !page.HasNone && page.Query.Text.Length > 0
                : scene.Contains("-empty") ? page.HasNone
                : scene == "all-subscriptions-failed" ? page.State == LoadState.Error
                : scene.Contains("-loading") ? page.State == LoadState.Loading
                : scene.Contains("-undo") ? page.Undoable != null && page.Count == 39
                : scene.Contains("-more-failed") ? page.MoreFailed && page.Channels.Count == ListPage
                : page.Channels.Count == (scene.EndsWith("-1", StringComparison.Ordinal) ? 1 : scene.EndsWith("-7", StringComparison.Ordinal) ? 7 : scene.Contains("-end") ? 40 : page.Channels.Count)
                    && page.Channels.Count > 0;
        }
    }
}
#endif
