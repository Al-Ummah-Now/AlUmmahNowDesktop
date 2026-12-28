#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.Linq;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// The channels credited in the review frames of collaborations (the scenes named <c>collab-…</c>); no other scene
    /// credits anyone. One has a name too long for any row, and most have no picture, so their letters are stacked.
    /// </summary>
    public static class DemoCollaborations
    {
        public const string OwnerId = "demo-channel-2";

        /// <summary>The watch page of a video with one other channel.</summary>
        public const string PairScene = "collab-watch-pair";

        /// <summary>The Short of the scene <c>collab-short</c>, with its comments open.</summary>
        public const string CommentsScene = "collab-short-comments";

        private static readonly (string En, string Ar, long Subscribers)[] Channels =
        {
            ("Quran Study Circle", "حلقة تدارس القرآن", 12_400),
            ("Hadith for Families", "الحديث للأسرة", 8_310),
            ("The Centre for Classical Islamic Studies and Quranic Sciences", "مركز الدراسات الإسلامية الكلاسيكية وعلوم القرآن الكريم", 254_000),
            ("Seerah Studio", "استوديو السيرة", 1_120),
        };

        public static bool On => DemoHooks.Demo && DemoHooks.Automation.StartsWith("collab-", StringComparison.Ordinal);

        /// <summary>The page of a scene; null for the home page, and for a scene that is none of these.</summary>
        public static Route? RouteOf(string automation, string shorts, bool arabic) => !On ? null : automation switch
        {
            "collab-search" => new Route.Search(new ViewerSearchQuery(arabic ? "تلاوة" : "Recitation")),
            "collab-channel" => new Route.Channel("demo-channel", "home"),
            "collab-live" => new Route.Live(DemoLiveClient.RecordingId),
            "collab-short" or CommentsScene => new Route.PlaybackQueue(new LocalizedText(shorts),
                new[] { new ViewerSearchItem("video", FixtureMediaCatalog.ShortId, new LocalizedText(shorts), null, IsShort: true) }, 0, true),
            "collab-home" => null,
            _ => new Route.Watch(FixtureMediaCatalog.VideoId),
        };

        /// <summary>The scene has the list of channels open over the page.</summary>
        public static bool OpensList(string automation) => On && automation.StartsWith("collab-list", StringComparison.Ordinal);

        /// <summary>Whether a scene shows what it is for; null when it is none of these.</summary>
        /// <param name="credit">The credit of the page that plays, if any.</param>
        public static bool? Passed(string automation, CreditedChannelsViewModel? credit, bool isListOpen) => !On ? null
            : RouteOf(automation, "", false) is not (Route.Watch or Route.Live or Route.PlaybackQueue) ? credit == null
            : credit != null && isListOpen == OpensList(automation) && credit.Rows.Count == (automation == PairScene ? 2 : 4)
                && credit.FollowsAll == automation.EndsWith("-all", StringComparison.Ordinal)
                && credit.HasSubscribe == !automation.Contains("-kids") && (credit.NamesOnly || credit.Rows.All(row => row.IsSubscribed != null));

        /// <summary>The channels the review account follows from the start: one of them, or all.</summary>
        internal static IEnumerable<string> Followed => !On ? Array.Empty<string>()
            : DemoHooks.Automation.EndsWith("-all", StringComparison.Ordinal) ? First(Channels.Length).Select(c => c.Id).Append(OwnerId) : new[] { "demo-collab-0" };

        internal static LocalizedText Name(int index) =>
            new LocalizedText(Channels[index].En, new Dictionary<string, string> { ["en"] = Channels[index].En, ["ar"] = Channels[index].Ar });

        internal static IReadOnlyList<Collaborator> First(int count) => Channels.Take(count)
            .Select((c, i) => new Collaborator("demo-collab-" + i, Name(i), subscribers: c.Subscribers)).ToList();

        /// <summary>Who is credited on the catalog's video at <paramref name="index"/>: one, several or, on most, nobody.</summary>
        internal static IReadOnlyList<Collaborator> Of(int index) => !On ? Array.Empty<Collaborator>() : (index % 7) switch
        {
            0 => First(1),
            2 => First(3),
            5 => First(4).Skip(2).Take(1).ToList(),
            _ => Array.Empty<Collaborator>(),
        };

        /// <summary>Who is credited on the video whose page the scenes open.</summary>
        internal static IReadOnlyList<Collaborator> OnPage => On ? First(DemoHooks.Automation == PairScene ? 1 : 3) : Array.Empty<Collaborator>();

        /// <summary>Comments of the video's channel and of a credited one, above everyone else's.</summary>
        internal static IEnumerable<ViewerComment> Comments(bool arabic) => !On ? Array.Empty<ViewerComment>() : new[]
        {
            new ViewerComment(arabic ? "نقرأ السورة كاملة الأسبوع القادم. أحضروا أسئلتكم." : "We read the full surah next week. Bring your questions.",
                new LocalizedText("Noor Channel", new Dictionary<string, string> { ["ar"] = "قناة نور" }), "creator"),
            new ViewerComment(arabic ? "سعدنا بالمشاركة في هذا المرئي." : "Happy to be part of this one.", Name(0), "collaborator"),
        };

        internal static long? Subscribers(string channelId) => First(Channels.Length).FirstOrDefault(c => c.Id == channelId)?.Subscribers;
    }
}
#endif
