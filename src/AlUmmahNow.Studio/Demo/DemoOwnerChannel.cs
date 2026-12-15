#if DEMO_HOOKS
using System.Globalization;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI (<c>AUN_DEMO_CHANNEL=owner</c>): a channel shaped like the owner's on production. The account is a super admin on
/// the Unlimited creator tier (every feature on), and its main channel has 73 videos, more than one page (30):
/// public and private published videos, two scheduled, a draft, three processing, one in review and two failed uploads
/// (one to process again, one to upload again).
/// </summary>
public static class DemoOwnerChannel
{
    public const int VideoCount = 73;

    /// <summary>What GET /api/profile answers for the owner (the fields Studio reads, and the role and tier as the API names them).</summary>
    public static object Profile(string language) => new
    {
        success = true,
        data = new
        {
            name = language == "ar" ? "قناة النور" : "Noor Channel",
            role = "super_admin",
            creatorTier = "unlimited",
        },
    };

    private static readonly (string En, string Ar, string Category, string Language)[] Series =
    {
        ("Reflections on Surah Al-Kahf, part {0}", "تأملات في سورة الكهف، الجزء {0}", "quran_tafsir", "ar"),
        ("Seerah: the Makkan years, episode {0}", "السيرة: المرحلة المكية، الحلقة {0}", "islamic_history", "en"),
        ("Friday khutbah: patience, part {0}", "خطبة الجمعة: الصبر، الجزء {0}", "khutbah", "ar"),
        ("Hadith of the week, number {0}", "حديث الأسبوع، رقم {0}", "hadith_studies", "en"),
        ("Q&A evening {0}", "أمسية سؤال وجواب {0}", "fiqh", "ar"),
        ("Arabic grammar, part {0}", "النحو العربي، الجزء {0}", "islamic_lectures", "en"),
    };

    /// <summary>The Studio status of video number <paramref name="i"/> (0 is the newest), as the API derives it.</summary>
    public static string StatusOf(int i) => i switch
    {
        0 or 1 or 2 => "processing",
        3 or 4 => "scheduled",
        5 => "drafts",
        6 => "in_review",
        40 or 61 => "failed",
        _ => "published",
    };

    /// <summary>The 73 videos, newest first, in the shape api-videos lists them.</summary>
    /// <param name="ago">"yyyy-MM-ddTHH:mm:00Z" that many days before the demo's today.</param>
    /// <param name="thumbnail">The title card for a series (0-7), or null.</param>
    public static List<Dictionary<string, object?>> Videos(Func<int, string, string> ago, Func<int, string?> thumbnail, DateTime today)
    {
        var list = new List<Dictionary<string, object?>>();
        var parts = new int[Series.Length];
        for (var i = 0; i < VideoCount; i++)
        {
            var s = i % Series.Length;
            var part = ++parts[s];
            var en = string.Format(CultureInfo.InvariantCulture, Series[s].En, part);
            var ar = string.Format(CultureInfo.InvariantCulture, Series[s].Ar, EasternDigits(part));
            var status = StatusOf(i);
            var ready = status is "published" or "scheduled" or "drafts" or "in_review";
            // Every sixth published video is private; the newest ones have no views yet.
            var isPublic = status == "published" && i % 6 != 1;
            var views = ready && status == "published" ? 120 + (i * 7919 % 6400) : 0;
            var video = new Dictionary<string, object?>
            {
                ["id"] = "owner-v" + (i + 1).ToString("00", CultureInfo.InvariantCulture),
                ["title"] = Series[s].Language == "ar" ? ar : en,
                ["titleLocalized"] = new Dictionary<string, string> { ["en"] = en, ["ar"] = ar },
                ["description"] = "",
                ["channelId"] = "demo-c1",
                ["isPublic"] = isPublic,
                ["uploadStatus"] = status switch { "processing" => "processing", "failed" => "failed", _ => "ready" },
                ["category"] = Series[s].Category,
                ["language"] = Series[s].Language,
                ["tags"] = Array.Empty<string>(),
                ["views"] = (long)views,
                ["likesCount"] = (long)(views / 23),
                ["commentsCount"] = (long)(views / 140),
                ["duration"] = 300 + (i * 541 % 3300),
                ["thumbnailUrl"] = thumbnail(s),
                ["dateCreated"] = ago(2 + i * 9, (8 + i % 12).ToString("00", CultureInfo.InvariantCulture) + ":15"),
                ["studioStatus"] = status,
                ["isDraft"] = status == "drafts",
            };
            if (status == "scheduled")
            {
                video["scheduledPublishStatus"] = "scheduled";
                video["scheduledPublishDate"] = today.AddDays(2 + i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T17:00:00Z";
            }

            if (status == "in_review") video["review"] = new Dictionary<string, object?> { ["status"] = "checking" };
            if (status == "failed")
            {
                video["failureKind"] = "upload";
                video["processingFailure"] = new Dictionary<string, object?> { ["recovery"] = i == 40 ? "process_again" : "upload_again" };
                // The name it was first uploaded with: "Find file" starts its search there (the file has since been renamed)
                if (i != 40) video["originalFilename"] = "seerah-makkan-ep11.mp4";
            }

            list.Add(video);
        }

        return list;
    }

    private static string EasternDigits(int n) =>
        new string(n.ToString(CultureInfo.InvariantCulture).Select(c => (char)('٠' + (c - '0'))).ToArray());
}
#endif
