#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// The Shorts of the demo catalog, newest first, with their own tall title cards (scripts/title-cards.py). The third
    /// has a wide picture and plays CI's fixture, one has no views, and one has a title longer than two lines.
    /// </summary>
    internal static class DemoShorts
    {
        internal const int Playable = 2;

        private static readonly (string En, string Ar, long Views)[] All =
        {
            ("A dua for the morning, slowly", "دعاء الصباح على مهل", 820),
            ("How to study a verse together with your family after dinner", "كيف نتدارس آية معًا مع أفراد الأسرة بعد العشاء", 3600),
            ("Reflections on Surah Al-Kahf, part 1", "تأملات في سورة الكهف، الجزء الأول", 1245000),
            ("Kind words cost nothing", "الكلمة الطيبة صدقة", 0),
            ("One hadith, one minute", "حديث في دقيقة", 6000),
            ("Gratitude in daily life", "الشكر في الحياة اليومية", 7200),
            ("Three sunnahs before sleep", "ثلاث سنن قبل النوم", 15400),
            ("Dates and water at sunset", "تمر وماء عند الغروب", 2),
            ("The adhan in our street", "الأذان في شارعنا", 48200),
            ("Learn one name of Allah", "تعلّم اسمًا من أسماء الله", 9100),
            ("A walk to Fajr", "الطريق إلى صلاة الفجر", 1300),
            ("Calligraphy: the letter ha", "الخط العربي: حرف الهاء", 540),
            ("Tajweed in one minute", "التجويد في دقيقة", 2700),
            ("A letter to my parents", "رسالة إلى والديّ", 11800),
        };

        internal static IReadOnlyList<ViewerSearchItem> Items(string? folder, string language) => All.Select((s, i) =>
            new ViewerSearchItem("video", IdOf(i), TitleOf(i), DemoCatalogClient.ChannelName(i, language), true, s.Views, Picture(folder, i, language),
                Duration: 16 + i * 3, PublishedAt: DemoClock.Now.AddHours(-5 - i * 19), Attribution: DemoCatalogClient.ChannelNames(i),
                ChannelId: "demo-channel-" + ChannelOf(i))).ToArray();

        internal static string IdOf(int index) => index == Playable ? FixtureMediaCatalog.ShortId : "demo-short-" + (index + 1);

        /// <summary>The Short's title for its page, which plays CI's fixture; null for another video.</summary>
        internal static LocalizedText? TitleOf(string id)
        {
            for (var i = 0; i < All.Length; i++)
                if (IdOf(i) == id) return TitleOf(i);
            return null;
        }

        /// <summary>Which demo channel published it, the same on its page as in the lists; null for another video.</summary>
        internal static int? ChannelOf(string id)
        {
            for (var i = 0; i < All.Length; i++)
                if (IdOf(i) == id) return ChannelOf(i);
            return null;
        }

        private static int ChannelOf(int index) => index % 4;

        private static LocalizedText TitleOf(int index) =>
            new LocalizedText(All[index].En, new Dictionary<string, string> { ["en"] = All[index].En, ["ar"] = All[index].Ar });

        private static string? Picture(string? folder, int index, string language)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            var file = Path.Combine(folder, index == Playable ? "live-al-kahf.jpg" : $"short-{index + 1}{(language == "ar" ? ".ar" : "")}.jpg");
            return File.Exists(file) ? new Uri(Path.GetFullPath(file)).AbsoluteUri : null;
        }
    }
}
#endif
