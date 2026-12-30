#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Canned channel comments for CI frames (AUN_DEMO=1): viewers' comments on the demo channel's videos and posts in
/// the frame's language, some held, one held by site moderation, two removed, and one blocked person. Moderation
/// actions change the lists as the server would. Nothing is sent anywhere.
/// </summary>
public sealed class DemoStudioComments : IStudioCommentsApi
{
    private readonly object _gate = new();
    private readonly List<StudioComment> _all;
    private readonly List<StudioChannelBlock> _blocks;
    private readonly Func<DateTimeOffset> _now;
    private readonly bool _ar;
    private int _replies;

    public DemoStudioComments(string language = "en", Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => AlUmmahNow.App.Demo.DemoClock.Now);
        var ar = _ar = language == "ar";
        var at = _now();
        StudioComment C(string id, StudioCommentKind kind, string target, string title, string author, string text, double hoursAgo, string status = "published",
            string? heldBy = null, bool pinned = false, bool hearted = false, int replies = 0, bool channelReply = false, string? parent = null,
            string? userId = null, string? channelId = null) => new()
        {
            Id = id,
            Kind = kind,
            TargetId = target,
            TargetTitle = title,
            TargetUrlPath = (kind == StudioCommentKind.Post ? "/post/" : "/video/") + target,
            ParentId = parent,
            Text = text,
            CreatedAt = at.AddHours(-hoursAgo),
            AuthorUserId = userId ?? "u-" + id,
            AuthorChannelId = channelId,
            AuthorName = author,
            Status = status,
            HeldBy = heldBy,
            IsPinned = pinned,
            IsHearted = hearted,
            RepliesCount = replies,
            HasChannelReply = channelReply,
            RemovedAt = status == "removed" ? at.AddHours(-hoursAgo + 1) : null,
            RemovedByName = status == "removed" && id == "cm-r1" ? (ar ? "فاطمة الزهراء" : "Fatima Al-Zahra") : null,
        };
        var kahf = ar ? "تأملات في سورة الكهف" : "Reflections on Surat al-Kahf";
        var friday = ar ? "خطبة الجمعة: الرفق" : "Friday khutbah: gentleness";
        var ramadan = ar ? "الاستعداد لرمضان" : "Getting ready for Ramadan";
        var post = ar ? "سؤال الأسبوع" : "Question of the week";
        _all = new List<StudioComment>
        {
            C("cm-1", StudioCommentKind.Video, "v-kahf", kahf, ar ? "عبد الرحمن يوسف" : "Abdulrahman Yusuf",
                ar ? "جزاكم الله خيرًا، شرح واضح جدًا. هل هناك جزء ثانٍ عن قصة موسى والخضر؟" : "JazakAllahu khayran, a very clear explanation. Is there a second part about Musa and al-Khidr?",
                2, pinned: true, hearted: true, replies: 3, channelReply: true),
            C("cm-2", StudioCommentKind.Video, "v-friday", friday, ar ? "مريم الأنصاري" : "Maryam Al-Ansari",
                ar ? "ما أحوجنا إلى هذا التذكير في بيوتنا." : "We need this reminder in our homes so much.", 5, hearted: true),
            // The channel's own comment, written by the signed-in account: no Report or Block in its menu
            C("cm-own", StudioCommentKind.Post, "p-week", post, DemoAccounts.PrimaryName(language),
                ar ? "شاركونا اقتراحاتكم هنا، وسنختار موضوعًا يوم الخميس." : "Share your suggestions here; we will pick a topic on Thursday.", 6,
                userId: "demo-1", channelId: "demo-c1"),
            C("cm-3", StudioCommentKind.Post, "p-week", post, ar ? "خالد إبراهيم" : "Khalid Ibrahim",
                ar ? "أقترح موضوع بر الوالدين للأسبوع القادم." : "I suggest honouring parents as next week's topic.", 9, replies: 1),
            C("cm-4", StudioCommentKind.Video, "v-ramadan", ramadan, ar ? "سارة محمود" : "Sara Mahmoud",
                ar ? "متى ينزل مرئي الجدول اليومي لرمضان؟" : "When does the daily Ramadan schedule video come out?", 26),
            C("cm-5", StudioCommentKind.Video, "v-kahf", kahf, ar ? "يوسف الحسن" : "Yusuf Al-Hassan",
                ar ? "استفدت كثيرًا من الربط بين القصص الأربع." : "I learned a lot from how the four stories connect.", 30),
            // Public, with a new text that waits; its writer changes it once more when the creator approves it
            C("cm-h4", StudioCommentKind.Video, "v-ramadan", ramadan, ar ? "هدى العلي" : "Huda Al-Ali",
                ar ? "جزاكم الله خيرًا. هل يناسب هذا الجدول الأطفال؟" : "JazakAllahu khayran. Does this schedule suit children?", 0.5, status: "held")
                .With(x => { x.PublicText = ar ? "جزاكم الله خيرًا." : "JazakAllahu khayran."; x.TextVersion = "1"; }),
            C("cm-h1", StudioCommentKind.Video, "v-friday", friday, ar ? "أحمد سالم" : "Ahmad Salem",
                ar ? "شاهدوا المزيد على موقعي: example.com/offers" : "See more on my site: example.com/offers", 1, status: "held"),
            C("cm-h2", StudioCommentKind.Video, "v-kahf", kahf, ar ? "نور الهدى" : "Nour Al-Huda",
                ar ? "هل يمكن إضافة ترجمة إنجليزية لهذا المرئي؟" : "Could you add Arabic captions to this video?", 3, status: "held"),
            C("cm-h3", StudioCommentKind.Post, "p-week", post, ar ? "حساب جديد" : "New account",
                ar ? "تعليق أوقفه مشرفو الموقع للمراجعة." : "A comment the site's moderators are reviewing.", 4, status: "held", heldBy: "moderation"),
            C("cm-r1", StudioCommentKind.Video, "v-ramadan", ramadan, ar ? "زائر" : "Visitor",
                ar ? "تعليق خارج الموضوع." : "An off-topic comment.", 50, status: "removed"),
            C("cm-r2", StudioCommentKind.Video, "v-friday", friday, ar ? "زائر آخر" : "Another visitor",
                ar ? "رابط إعلاني مكرر." : "A repeated advertising link.", 72, status: "removed"),
        };
        _blocks = new List<StudioChannelBlock>
        {
            new() { UserId = "u-blocked", DisplayName = ar ? "حساب إعلانات" : "Ads account", BlockedAt = at.AddDays(-6) },
        };
    }

    private static string StatusFor(StudioCommentTab tab) => tab switch
    {
        StudioCommentTab.Held => "held",
        StudioCommentTab.Removed => "removed",
        _ => "published",
    };

    public Task<StudioCommentPage> ListCommentsAsync(string channelId, StudioCommentQuery query, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IEnumerable<StudioComment> items = _all.Where(c => c.Status == StatusFor(query.Tab));
            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                var q = query.Search!.Trim();
                items = items.Where(c => c.Text.Contains(q, StringComparison.OrdinalIgnoreCase) || c.AuthorName.Contains(q, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrEmpty(query.Target)) items = items.Where(c => c.TargetKey == query.Target);
            if (query.NoReply) items = items.Where(c => !c.HasChannelReply);
            if (query.HasLink) items = items.Where(c => c.Text.Contains("http", StringComparison.OrdinalIgnoreCase) || c.Text.Contains(".com", StringComparison.OrdinalIgnoreCase));
            var list = items.OrderByDescending(c => c.CreatedAt).ToList();
            var start = int.TryParse(query.Cursor, out var s) ? s : 0;
            var page = list.Skip(start).Take(query.Limit).ToList();
            var next = start + page.Count < list.Count ? (start + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            return Task.FromResult(new StudioCommentPage { Items = page, NextCursor = next, Total = list.Count });
        }
    }

    public Task<StudioCommentSummary> CommentSummaryAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(new StudioCommentSummary
            {
                Inbox = _all.Count(c => c.Status == "published"),
                Held = _all.Count(c => c.Status == "held"),
                Removed = _all.Count(c => c.Status == "removed"),
                Recent = _all.Where(c => c.Status == "published").OrderByDescending(c => c.CreatedAt).Take(5).ToList(),
            });
        }
    }

    public Task<IReadOnlyList<StudioCommentResult>> ActOnCommentsAsync(string channelId, StudioCommentAction action, IReadOnlyList<StudioComment> comments, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var results = new List<StudioCommentResult>();
            foreach (var asked in comments)
            {
                var i = _all.FindIndex(c => c.Id == asked.Id);
                if (i < 0)
                {
                    results.Add(new StudioCommentResult(asked.Id, false, "not_found"));
                    continue;
                }
                var c = _all[i];
                if (c.HeldByModeration && action is StudioCommentAction.Approve)
                {
                    results.Add(new StudioCommentResult(c.Id, false, "held_by_moderation"));
                    continue;
                }
                if (c.TextVersion == "1" && action is StudioCommentAction.Approve)
                {
                    c = _all[i] = c.With(x => { x.Text = _ar ? "جزاكم الله خيرًا. هل يناسب هذا الجدول الأطفال من سن السابعة؟" : "JazakAllahu khayran. Does this schedule suit children from the age of seven?"; x.TextVersion = "2"; });
                }
                if (c.TextVersion != asked.TextVersion)
                {
                    results.Add(new StudioCommentResult(c.Id, false, "text_changed", new StudioCommentText(c.Text, c.PublicText, c.TextVersion)));
                    continue;
                }
                _all[i] = action switch
                {
                    StudioCommentAction.DiscardEdit => c.With(x => { x.Status = "published"; x.Text = x.PublicText ?? x.Text; x.PublicText = x.TextVersion = null; }),
                    StudioCommentAction.Approve or StudioCommentAction.Restore => c.With(x => { x.Status = "published"; x.PublicText = x.TextVersion = null; x.RemovedAt = null; x.RemovedByName = null; }),
                    StudioCommentAction.Remove => c.With(x => { x.Status = "removed"; x.RemovedAt = _now(); x.RemovedByName = null; }),
                    StudioCommentAction.Hold => c.With(x => x.Status = "held"),
                    StudioCommentAction.Heart => c.With(x => x.IsHearted = true),
                    StudioCommentAction.Unheart => c.With(x => x.IsHearted = false),
                    StudioCommentAction.Unpin => c.With(x => x.IsPinned = false),
                    _ => c.With(x => x.IsPinned = true),
                };
                if (action == StudioCommentAction.Pin)
                {
                    for (var j = 0; j < _all.Count; j++)
                    {
                        if (j != i && _all[j].Kind == c.Kind && _all[j].TargetId == c.TargetId && _all[j].IsPinned) _all[j] = _all[j].With(x => x.IsPinned = false);
                    }
                }
                results.Add(new StudioCommentResult(c.Id, true, null));
            }
            return Task.FromResult<IReadOnlyList<StudioCommentResult>>(results);
        }
    }

    public Task<IReadOnlyList<StudioChannelBlock>> ListBlocksAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<StudioChannelBlock>>(_blocks.ToList());
    }

    public Task BlockAsync(string channelId, string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_blocks.All(b => b.UserId != userId))
            {
                var name = _all.FirstOrDefault(c => c.AuthorUserId == userId)?.AuthorName ?? userId;
                _blocks.Insert(0, new StudioChannelBlock { UserId = userId, DisplayName = name, BlockedAt = _now() });
            }
        }
        return Task.CompletedTask;
    }

    public Task UnblockAsync(string channelId, string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _blocks.RemoveAll(b => b.UserId == userId);
        return Task.CompletedTask;
    }

    public Task ReplyAsync(string channelId, StudioComment comment, string text, CancellationToken cancellationToken = default)
    {
        if (TooOften) throw new RateLimitedException(TimeSpan.FromMinutes(1), "rate_limited");
        lock (_gate)
        {
            _replies++;
            var i = _all.FindIndex(c => c.Id == comment.Id);
            if (i >= 0) _all[i] = _all[i].With(x => { x.HasChannelReply = true; x.RepliesCount += 1; });
        }
        return Task.CompletedTask;
    }

    private readonly HashSet<string> _reported = new();

    public Task ReportAsync(string channelId, StudioComment comment, string reason, string? customReason, string? description, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_reported.Add(comment.Id)) throw new StudioApiException("already reported", 409);
        }
        return Task.CompletedTask;
    }

    /// <summary>The server says that replies come too often.</summary>
    public bool TooOften { get; set; }

    /// <summary>Replies the demo channel posted (tests).</summary>
    public int Replies
    {
        get { lock (_gate) return _replies; }
    }
}
#endif
