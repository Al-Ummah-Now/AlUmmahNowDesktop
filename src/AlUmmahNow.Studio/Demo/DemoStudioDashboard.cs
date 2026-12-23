#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>Canned Dashboard answers for CI screenshots and demo mode (<c>AUN_DEMO=1</c>).</summary>
public sealed class DemoStudioDashboard : IStudioDashboardApi
{
    private readonly string _language;
    private readonly bool _empty;
    private readonly DateTimeOffset _now;
    private readonly string? _thumbnails;

    public DemoStudioDashboard(string language = "en", bool empty = false, DateTimeOffset? now = null, string? thumbnailFolder = null)
    {
        _thumbnails = thumbnailFolder;
        _language = language;
        _empty = empty;
        _now = now ?? DemoClock.Now;
    }

    public Task<DashboardContentCounts> GetContentCountsAsync(string channelId, CancellationToken cancellationToken = default)
    {
        if (_empty || channelId == "demo-c2")
            return Task.FromResult(new DashboardContentCounts());
        return Task.FromResult(new DashboardContentCounts
        {
            Published = 7,
            Scheduled = 2,
            Drafts = 2,
            Processing = 1,
            InReview = 0,
            NotApproved = 0,
            Failed = 1,
        });
    }

    public Task<IReadOnlyList<DashboardVideo>> ListContentAsync(string channelId, string status, int limit, string? sort = null, CancellationToken cancellationToken = default)
    {
        if (_empty || channelId == "demo-c2")
            return Task.FromResult<IReadOnlyList<DashboardVideo>>(Array.Empty<DashboardVideo>());
        var ar = _language == "ar";
        if (DemoWidgets.VideosOf(channelId) is { } own)
            return Task.FromResult<IReadOnlyList<DashboardVideo>>(status != "published" ? [] : own.Take(limit).Select((i, at) => new DashboardVideo
            {
                Id = "demo-v" + (i + 1),
                Title = DemoTransport.VideoTitles[i],
                TitleLocalized = new Dictionary<string, string> { ["en"] = DemoTransport.VideoTitlesIn("en")[i], ["ar"] = DemoTransport.VideoTitlesIn("ar")[i] },
                StudioStatus = "published",
                ThumbnailUrl = DemoStudioAnalytics.Thumbnail(_thumbnails, i, _language),
                DateCreated = _now.AddDays(-4 - 5 * at),
                IsPublic = true,
            }).ToList());
        var items = status switch
        {
            "processing" => new List<DashboardVideo>
            {
                new()
                {
                    Id = "demo-v2",
                    Title = "Seerah: the early years in Makkah",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Seerah: the early years in Makkah", ["ar"] = "السيرة: السنوات الأولى في مكة" },
                    StudioStatus = "processing",
                    DateCreated = _now.AddHours(-3),
                },
            },
            "failed" => new List<DashboardVideo>
            {
                new()
                {
                    Id = "demo-v-fail",
                    Title = ar ? "مراجعة تسجيل الصوت" : "Audio recording check",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Audio recording check", ["ar"] = "مراجعة تسجيل الصوت" },
                    StudioStatus = "failed",
                    DateCreated = _now.AddDays(-1),
                },
            },
            "published" => new List<DashboardVideo>
            {
                new()
                {
                    Id = "demo-v1",
                    Title = "تأملات في سورة الكهف — الجزء الأول",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Reflections on Surah Al-Kahf, part one", ["ar"] = "تأملات في سورة الكهف — الجزء الأول" },
                    StudioStatus = "published",
                    Views = 3412,
                    LikesCount = 186,
                    CommentsCount = 27,
                    ThumbnailUrl = DemoStudioAnalytics.Thumbnail(_thumbnails, 0, _language),
                    DateCreated = _now.AddDays(-2),
                    IsPublic = true,
                },
                new()
                {
                    Id = "demo-v5",
                    Title = "خطبة الجمعة: الصبر",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Friday khutbah: patience", ["ar"] = "خطبة الجمعة: الصبر" },
                    StudioStatus = "published",
                    Views = 7935,
                    LikesCount = 402,
                    CommentsCount = 61,
                    ThumbnailUrl = DemoStudioAnalytics.Thumbnail(_thumbnails, 4, _language),
                    DateCreated = _now.AddDays(-6),
                    IsPublic = true,
                },
            },
            "drafts" => new List<DashboardVideo>
            {
                new()
                {
                    Id = "demo-draft-1",
                    Title = ar ? "إعدادات البث المباشر للقناة" : "Channel live stream setup",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Channel live stream setup", ["ar"] = "إعدادات البث المباشر للقناة" },
                    StudioStatus = "drafts",
                    IsDraft = true,
                    DateCreated = _now.AddDays(-1),
                },
                new()
                {
                    Id = "demo-draft-2",
                    Title = ar ? "أسئلة المشاهدين الأسبوعية" : "Weekly viewer Q&A",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Weekly viewer Q&A", ["ar"] = "أسئلة المشاهدين الأسبوعية" },
                    StudioStatus = "drafts",
                    IsDraft = true,
                    DateCreated = _now.AddDays(-3),
                },
            },
            "scheduled" => new List<DashboardVideo>
            {
                new()
                {
                    Id = "demo-sched-1",
                    Title = ar ? "تأملات في سورة الكهف — الجزء الثاني" : "Reflections on Surah Al-Kahf, part two",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Reflections on Surah Al-Kahf, part two", ["ar"] = "تأملات في سورة الكهف — الجزء الثاني" },
                    StudioStatus = "scheduled",
                    ScheduledPublishDate = _now.AddDays(2).AddHours(3),
                    DateCreated = _now.AddDays(-1),
                },
                new()
                {
                    Id = "demo-sched-2",
                    Title = ar ? "النحو العربي، الجزء الرابع" : "Arabic grammar, part 4",
                    TitleLocalized = new Dictionary<string, string> { ["en"] = "Arabic grammar, part 4", ["ar"] = "النحو العربي، الجزء الرابع" },
                    StudioStatus = "scheduled",
                    ScheduledPublishDate = _now.AddDays(5).AddHours(1),
                    DateCreated = _now.AddDays(-2),
                },
            },
            _ => new List<DashboardVideo>(),
        };
        return Task.FromResult<IReadOnlyList<DashboardVideo>>(items.Take(limit).ToList());
    }

    public Task<DashboardHeldComments> ListHeldCommentsAsync(string channelId, int limit, CancellationToken cancellationToken = default)
    {
        if (_empty || channelId == "demo-c2")
            return Task.FromResult(new DashboardHeldComments(Array.Empty<DashboardComment>(), 0));
        var ar = _language == "ar";
        var held = new List<DashboardComment>
        {
            new()
            {
                Id = "demo-held-c1",
                Kind = "video",
                TargetId = "demo-v1",
                TargetTitle = ar ? "تأملات في سورة الكهف — الجزء الأول" : "Reflections on Surah Al-Kahf, part one",
                TargetTitleLocalized = new Dictionary<string, string> { ["en"] = "Reflections on Surah Al-Kahf, part one", ["ar"] = "تأملات في سورة الكهف — الجزء الأول" },
                Text = ar ? "هل يمكن مشاركة رابط المصادر المذكورة في الحلقة؟" : "Could you share the link to the references mentioned in this video?",
                AuthorName = ar ? "يوسف كريم" : "Yusuf Kareem",
                CreatedAt = _now.AddMinutes(-35),
            },
            new()
            {
                Id = "demo-held-c2",
                Kind = "video",
                TargetId = "demo-v5",
                TargetTitle = ar ? "خطبة الجمعة: الصبر" : "Friday khutbah: patience",
                TargetTitleLocalized = new Dictionary<string, string> { ["en"] = "Friday khutbah: patience", ["ar"] = "خطبة الجمعة: الصبر" },
                Text = ar ? "شكرًا على التوضيح الوافي، ننتظر الجزء القادم." : "Thank you for the clear explanation, looking forward to the next part.",
                AuthorName = ar ? "مريم سالم" : "Maryam Salem",
                CreatedAt = _now.AddHours(-4),
            },
        };
        return Task.FromResult(new DashboardHeldComments(held.Take(limit).ToList(), held.Count));
    }

    public Task<DashboardCommentSummary> GetCommentSummaryAsync(string channelId, CancellationToken cancellationToken = default)
    {
        if (_empty || channelId == "demo-c2")
            return Task.FromResult(new DashboardCommentSummary());
        var ar = _language == "ar";
        return Task.FromResult(new DashboardCommentSummary
        {
            Inbox = 18,
            Held = 2,
            Removed = 1,
            Recent = new List<DashboardComment>
            {
                new()
                {
                    Id = "demo-rc-1",
                    Kind = "video",
                    TargetId = "demo-v1",
                    TargetTitle = ar ? "تأملات في سورة الكهف — الجزء الأول" : "Reflections on Surah Al-Kahf, part one",
                    TargetTitleLocalized = new Dictionary<string, string> { ["en"] = "Reflections on Surah Al-Kahf, part one", ["ar"] = "تأملات في سورة الكهف — الجزء الأول" },
                    Text = ar ? "جزاكم الله خيرًا على هذا العرض الواضح." : "Thank you for this clear and helpful video.",
                    AuthorName = ar ? "سارة المنصور" : "Sara Al-Mansour",
                    CreatedAt = _now.AddMinutes(-20),
                },
                new()
                {
                    Id = "demo-rc-2",
                    Kind = "video",
                    TargetId = "demo-v5",
                    TargetTitle = ar ? "خطبة الجمعة: الصبر" : "Friday khutbah: patience",
                    TargetTitleLocalized = new Dictionary<string, string> { ["en"] = "Friday khutbah: patience", ["ar"] = "خطبة الجمعة: الصبر" },
                    Text = ar ? "بارك الله فيكم، الصوت واضح جدًا هذه المرة." : "Audio quality is crystal clear on this one.",
                    AuthorName = ar ? "طارق زيد" : "Tariq Zaid",
                    CreatedAt = _now.AddHours(-5),
                },
            },
        });
    }

    public Task<DashboardChannelOverview> GetChannelOverviewAsync(string channelId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default)
    {
        if (_empty || channelId == "demo-c2")
            return Task.FromResult(new DashboardChannelOverview());
        // Distinguish current vs previous 28-day window by dateTo so 28-day % change renders cleanly in demo mode.
        var isCurrent = string.CompareOrdinal(dateTo, StudioDateWindow.Day(_now.UtcDateTime.Date.AddDays(-14))) >= 0;
        return Task.FromResult(new DashboardChannelOverview
        {
            TotalViews = 19029,
            TotalSubscribers = 212,
            RangeViews = isCurrent ? 15604 : 13810,
        });
    }

    public Task<double> GetVideoWatchTimeAsync(string channelId, string videoId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default) =>
        Task.FromResult(_empty || channelId == "demo-c2" ? 0 : 54000.0);
}
#endif
