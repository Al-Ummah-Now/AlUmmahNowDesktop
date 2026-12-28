#if DEMO_HOOKS
using System.Text.Json;
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge.Passkeys;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI and screenshot mode (<c>AUN_DEMO=1</c>): two signed-in accounts and canned channel data, no
/// network. Never used in a normal launch.
/// </summary>
public sealed class DemoAccounts : IStudioAccounts
{
    private readonly List<StudioAccount> _accounts;

    /// <param name="avatarUrl">Review frames: the accounts' picture; none, and so their initials, without it.</param>
    public DemoAccounts(string language, string? avatarUrl = null) => _accounts = new()
    {
        new StudioAccount("demo-1", "noor@example.org", PrimaryName(language), avatarUrl, null, false),
        new StudioAccount("demo-2", "omar@example.org", language == "ar" ? "عمر حسن" : "Omar Hassan", avatarUrl, null, false),
    };

    internal static string PrimaryName(string language) => language == "ar" ? "قناة النور" : "Noor Channel";

    private string? _active = "demo-1";

    public event EventHandler? Changed;

    public IReadOnlyList<StudioAccount> Accounts => _accounts.ToList();
    public StudioAccount? Active => _accounts.FirstOrDefault(a => a.UserId == _active);

    public void Reload() { }

    public Task<StudioAccount> SignInAsync(SignInMode mode, CancellationToken cancellationToken = default)
    {
        _active = _accounts[0].UserId;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(_accounts[0]);
    }

    public bool PasskeysAvailable => true;

    public Task<StudioAccount> SignInWithPasskeyAsync(CancellationToken cancellationToken = default) => SignInAsync(SignInMode.Default, cancellationToken);

    public Task<SavedPasskey> AddPasskeyAsync(Func<CancellationToken, Task<bool>>? confirmSignInAgain = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SavedPasskey("demo-passkey", "Windows Hello", DateTimeOffset.UtcNow));

    public Task<bool> SignInAgainAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public void Switch(string userId)
    {
        _active = userId;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task SignOutAsync(string userId)
    {
        _accounts.RemoveAll(a => a.UserId == userId);
        if (_active == userId) _active = _accounts.FirstOrDefault()?.UserId;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public void SetActiveChannel(string? channelId) { }
}

/// <summary>Canned api-videos answers for <see cref="DemoAccounts"/>, with edits kept in memory.</summary>
public sealed class DemoTransport : IApiTransport
{
    private readonly object _gate = new();
    private readonly List<Dictionary<string, object?>> _videos;
    private readonly List<(Dictionary<string, object?> Video, DateTimeOffset At, string Status)> _deleted = new();
    private readonly HashSet<string> _off;
    private readonly string? _thumbs;
    private readonly string _language;
    private readonly DateTime _today;
    private readonly bool _owner;

    /// <summary>The demo channel's video titles as uploaded (demo-v1, demo-v2, …), shared with the demo captions and reports.</summary>
    public static readonly IReadOnlyList<string> VideoTitles = new[]
    {
        "تأملات في سورة الكهف — الجزء الأول", "Seerah: the early years in Makkah", "أحكام الصيام للمبتدئين", "Arabic grammar, part 3",
        "خطبة الجمعة: الصبر", "Hadith of the week: intentions", "قصص الأنبياء: يونس عليه السلام", "Q&A: prayer while traveling",
    };

    /// <summary>The same videos' titles in one language (the API's titleLocalized), for the demo reports.</summary>
    public static IReadOnlyList<string> VideoTitlesIn(string language) => language == "ar"
        ? new[]
        {
            "تأملات في سورة الكهف — الجزء الأول", "السيرة: السنوات الأولى في مكة", "أحكام الصيام للمبتدئين", "النحو العربي، الجزء الثالث",
            "خطبة الجمعة: الصبر", "حديث الأسبوع: النيات", "قصص الأنبياء: يونس عليه السلام", "سؤال وجواب: الصلاة في السفر",
        }
        : new[]
        {
            "Reflections on Surah Al-Kahf, part one", "Seerah: the early years in Makkah", "Fasting rulings for beginners", "Arabic grammar, part 3",
            "Friday khutbah: patience", "Hadith of the week: intentions", "Stories of the prophets: Yunus", "Q&A: prayer while traveling",
        };

    private readonly bool _noChannels;
    private readonly bool _moreChannels;

    /// <param name="featuresOff">
    /// Features answered as off (CI and screenshots: <c>AUN_DEMO_FEATURES_OFF=upload,analytics</c>): a
    /// <see cref="UserFeatures"/> key is false in GET /api/me/features; <c>analytics</c> answers 404 <c>feature_off</c>.
    /// </param>
    /// <param name="thumbnailFolder">
    /// Title-card thumbnails (<c>AUN_DEMO_THUMBS</c>, tests/fixtures/studio-thumbs): <c>thumb-N.jpg</c> in English and
    /// <c>thumb-N.ar.jpg</c> in Arabic, one per video. Without it the cards show their night tile.
    /// </param>
    /// <param name="language">The UI language, which picks the title card's language.</param>
    /// <param name="today">
    /// The day every demo date counts from: upload days, the analytics window and the processing video's day. Defaults to
    /// <see cref="DemoClock.Today"/> (<c>AUN_DEMO_TODAY</c> when CI pins it, else the real day).
    /// </param>
    /// <param name="withDeleted">Review frames: the channel has deleted videos, two to restore and one queued for good.</param>
    /// <param name="moreChannels">Review frames of the desktop widgets: three channels whose figures the account sees (DemoWidgets).</param>
    /// <param name="withAvatars">Review frames: the channels and accounts have a picture, the first title card.</param>
    /// <param name="owner">CI: the owner's production shape (<see cref="DemoOwnerChannel"/>): a super admin on Unlimited, 73 videos.</param>
    public DemoTransport(IEnumerable<string>? featuresOff = null, string? thumbnailFolder = null, string language = "ar", DateTime? today = null, bool withDeleted = false, bool withAvatars = false, bool owner = false, bool noChannels = false, bool moreChannels = false)
    {
        _noChannels = noChannels;
        _moreChannels = moreChannels;
        _today = (today ?? DemoClock.Today).Date;
        _off = new HashSet<string>(featuresOff ?? Array.Empty<string>(), StringComparer.Ordinal);
        _thumbs = thumbnailFolder;
        _language = language;
        Avatar = withAvatars ? Thumbnail(0, _language) : null;
        // A hand-made library, like a real channel's: original title plus the creator's per-language titles (the API's
        // titleLocalized), the category the subject belongs to, and uneven views, lengths and upload days. The second
        // video was just uploaded and is still processing, so it has no views yet.
        var videos = new[]
        {
            new DemoVideo("تأملات في سورة الكهف — الجزء الأول", "Reflections on Surah Al-Kahf, part one", "تأملات في سورة الكهف — الجزء الأول",
                "quran_tafsir", "ar", true, 3412, 186, 27, 2675, Ago(31, "18:40"), new[] { "تفسير", "سورة الكهف" }),
            new DemoVideo("Seerah: the early years in Makkah", "Seerah: the early years in Makkah", "السيرة: السنوات الأولى في مكة",
                "islamic_history", "en", true, 0, 0, 0, 3390, Ago(1, "21:05"), new[] { "seerah", "makkah" }),
            new DemoVideo("أحكام الصيام للمبتدئين", "Fasting rulings for beginners", "أحكام الصيام للمبتدئين",
                "fiqh", "ar", false, 1046, 58, 9, 1291, Ago(36, "06:15"), new[] { "صيام", "فقه" }),
            new DemoVideo("Arabic grammar, part 3", "Arabic grammar, part 3", "النحو العربي، الجزء الثالث",
                "islamic_lectures", "en", true, 587, 31, 4, 2214, Ago(37, "16:30"), new[] { "arabic", "nahw" }),
            new DemoVideo("خطبة الجمعة: الصبر", "Friday khutbah: patience", "خطبة الجمعة: الصبر",
                "khutbah", "ar", true, 7935, 402, 61, 1688, Ago(43, "13:10"), new[] { "خطبة", "الصبر" }),
            new DemoVideo("Hadith of the week: intentions", "Hadith of the week: intentions", "حديث الأسبوع: النيات",
                "hadith_studies", "en", false, 248, 12, 2, 486, Ago(47, "09:20"), new[] { "hadith", "niyyah" }),
            new DemoVideo("قصص الأنبياء: يونس عليه السلام", "Stories of the prophets: Yunus", "قصص الأنبياء: يونس عليه السلام",
                "islamic_history", "ar", true, 2193, 97, 14, 1462, Ago(53, "19:45"), new[] { "قصص الأنبياء", "يونس" }),
            new DemoVideo("Q&A: prayer while traveling", "Q&A: prayer while traveling", "سؤال وجواب: الصلاة في السفر",
                "fiqh", "en", true, 1608, 73, 22, 903, Ago(61, "11:00"), new[] { "salah", "travel" }),
        };
        _videos = videos.Select((v, i) => new Dictionary<string, object?>
        {
            ["id"] = "demo-v" + (i + 1),
            ["title"] = v.Title,
            ["titleLocalized"] = new Dictionary<string, string> { ["en"] = v.En, ["ar"] = v.Ar },
            ["description"] = "",
            ["channelId"] = "demo-c1",
            ["isPublic"] = v.IsPublic,
            ["uploadStatus"] = v.Views == 0 ? "processing" : "ready",
            ["category"] = v.Category,
            ["language"] = v.Language,
            // Real-looking tags (never "demo": the frames show them in the edit dialog).
            ["tags"] = v.Tags,
            ["views"] = v.Views,
            ["likesCount"] = v.Likes,
            ["commentsCount"] = v.Comments,
            ["duration"] = v.Seconds,
            ["thumbnailUrl"] = Thumbnail(i, _language),
            ["dateCreated"] = v.Created,
        }).ToList();
        _owner = owner;
        if (owner) _videos = DemoOwnerChannel.Videos(Ago, s => Thumbnail(s % videos.Length, _language), _today);
        if (TitleScenes.Is(AlUmmahNow.App.Demo.DemoHooks.Scene))
        {
            _videos[0]["title"] = TitleScenes.Long(_language);
            _videos[0]["titleLocalized"] = new Dictionary<string, string> { ["en"] = TitleScenes.Long("en"), ["ar"] = TitleScenes.Long("ar") };
        }

        if (TagScenes.Is(AlUmmahNow.App.Demo.DemoHooks.Scene)) TagScenes.Prepare(_videos[0], _language);

        if (!withDeleted) return;
        var deleted = new[]
        {
            (En: "Ramadan Q&A, first evening", Ar: "أسئلة رمضان، الليلة الأولى", Days: 4, Status: "deleted"),
            (En: "Arabic grammar, part 2 (old sound)", Ar: "النحو العربي، الجزء الثاني (صوت قديم)", Days: 19, Status: "deleted"),
            (En: "Test of the new camera", Ar: "تجربة الكاميرا الجديدة", Days: 29, Status: "queued"),
        };
        foreach (var (d, i) in deleted.Select((d, i) => (d, i)))
        {
            var video = new Dictionary<string, object?>(_videos[0]) { ["id"] = "demo-d" + (i + 1), ["title"] = language == "ar" ? d.Ar : d.En };
            _deleted.Add((video, new DateTimeOffset(DateTime.SpecifyKind(_today, DateTimeKind.Utc)).AddDays(-d.Days).AddHours(12), d.Status));
        }
    }

    public Task<string> SendAsync(ApiRequest request, CancellationToken cancellationToken = default)
    {
        // CI: the features arrive after the window is up, as on production, so the sidebar is rebuilt with the window shown
        if (request.OperationId == "GET " + FeaturesClient.Route && DemoHooks.FeaturesDelay > 0) return LaterAsync(request, DemoHooks.FeaturesDelay);
        lock (_gate)
        {
            return Task.FromResult(Answer(request));
        }
    }

    private async Task<string> LaterAsync(ApiRequest request, int delay)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        lock (_gate) return Answer(request);
    }

    /// <summary>The demo video editor reads and changes the same videos the list shows.</summary>
    internal T WithVideo<T>(string id, Func<Dictionary<string, object?>?, T> read)
    {
        lock (_gate)
        {
            return read(_videos.FirstOrDefault(v => (string)v["id"]! == id));
        }
    }

    internal string Language => _language;

    public Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, int limit, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<Suggestion> found = _videos
                .Where(v => Matches(v, text.Trim()))
                .Take(limit)
                .Select(v => new Suggestion((string)v["title"]!, SuggestionKind.Video, (string)v["id"]!, null))
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <summary>Every video's tags, for the demo's own suggestions.</summary>
    public IReadOnlyList<string> VideoTags()
    {
        lock (_gate) return _videos.SelectMany(v => v["tags"] as IEnumerable<string> ?? Array.Empty<string>()).ToList();
    }

    /// <summary>As the API's search: the title, the per-language titles and the tags.</summary>
    private static bool Matches(Dictionary<string, object?> video, string text)
    {
        if (text.Length == 0) return true;
        var fields = new List<string> { (string)video["title"]! };
        if (video["titleLocalized"] is Dictionary<string, string> localized) fields.AddRange(localized.Values);
        if (video["tags"] is IEnumerable<string> tags) fields.AddRange(tags);
        return fields.Any(f => f.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>
    /// A video's Studio status as api-videos derives it: the owner fixture names it; the demo channel's videos are
    /// processing while their upload is, scheduled while a publish date is ahead, and published otherwise.
    /// </summary>
    private string StudioStatusOf(Dictionary<string, object?> video)
    {
        if (video.TryGetValue("studioStatus", out var named) && named is string status) return status;
        if (Equals(video["uploadStatus"], "processing")) return "processing";
        if (Equals(video["uploadStatus"], "failed")) return "failed";
        if (video.TryGetValue("scheduledPublishDate", out var at) && at is string day && DateTime.TryParse(day, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var when) && when > _today) return "scheduled";
        return "published";
    }

    /// <summary>The demo's open duplicate group (DemoDuplicatesApi): its rows' "Possible duplicate" opens it.</summary>
    public const string DemoDuplicateGroup = "dup-g1";

    /// <summary>
    /// Why a demo video needs attention, as api-videos derives it (studio-attention.ts), in its order: failed and not
    /// approved from the status, stuck while processing over 2 hours, and a few seeded ones (a failed caption job, an
    /// open duplicate pair, a flagged thumbnail) so the reasons and the Has duplicates filter have rows.
    /// </summary>
    private List<string> AttentionOf(Dictionary<string, object?> video)
    {
        var reasons = new List<string>();
        var status = StudioStatusOf(video);
        var id = (string)video["id"]!;
        if (status == "failed") reasons.Add("failed");
        if (status == "not_approved") reasons.Add("not_approved");
        if (status == "processing" && video["dateCreated"] is string created
            && DateTime.TryParse(created, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var since)
            && since < _today.AddHours(-2)) reasons.Add("stuck");
        if (id is "demo-v4" or "owner-v03") reasons.Add("caption_failed");
        if (id is "demo-v6" or "owner-v08") reasons.Add("thumbnail_mismatch");
        if (id is "demo-v1" or "demo-v3" or "owner-v05" or "owner-v06") reasons.Add("duplicate");
        return reasons;
    }

    /// <summary>The API's uploaded filter: created within the last 7, 30, 90 or 365 days.</summary>
    private bool UploadedWithin(Dictionary<string, object?> video, string uploaded)
    {
        var days = uploaded switch { "7d" => 7, "30d" => 30, "90d" => 90, "365d" => 365, _ => 0 };
        if (days == 0) return true;
        return video["dateCreated"] is string created
            && DateTime.TryParse(created, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var at)
            && at >= _today.AddDays(-days);
    }

    /// <summary>The API's duration filter: short under 4 minutes, medium 4 to 20, long over 20.</summary>
    private static bool DurationIs(Dictionary<string, object?> video, string duration)
    {
        var minutes = Convert.ToDouble(video["duration"] ?? 0, System.Globalization.CultureInfo.InvariantCulture) / 60;
        return duration switch
        {
            "short" => minutes < StudioContent.MediumMinutes,
            "medium" => minutes >= StudioContent.MediumMinutes && minutes <= StudioContent.LongMinutes,
            "long" => minutes > StudioContent.LongMinutes,
            _ => true,
        };
    }

    /// <summary>Parses <c>AUN_DEMO_FEATURES_OFF</c> ("upload,analytics").</summary>
    public static IReadOnlyList<string> FeaturesOff(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private string Answer(ApiRequest r)
    {
        switch (r.OperationId)
        {
            case "GET " + FeaturesClient.Route:
            {
                var keys = new[]
                {
                    UserFeatures.Upload, UserFeatures.CreateChannel, UserFeatures.Live, UserFeatures.LiveChat, UserFeatures.LivePremieres, UserFeatures.LiveEvents, UserFeatures.LiveReminders, UserFeatures.CaptionsTranscribe, UserFeatures.CaptionsTranslate,
                    UserFeatures.InlineTranslate, UserFeatures.ViewerTranslatedTitles, UserFeatures.QuranEditions, UserFeatures.QuranText, UserFeatures.AudioTracks,
                    UserFeatures.SiteDomains, UserFeatures.SocialAutopost, UserFeatures.YoutubeImport, UserFeatures.AiCategorySuggest, UserFeatures.BulkSchedule, UserFeatures.OfflineDownloads,
                    UserFeatures.ChannelMove, UserFeatures.Duplicates, UserFeatures.StudioDuplicates, UserFeatures.PlaylistSuggestions, UserFeatures.Collaborations,
                };
                return Json(new { version = 1, features = keys.ToDictionary(k => k, k => !_off.Contains(k) && (k != UserFeatures.Collaborations || DemoStudioCollaborations.On)) });
            }

            // "No channel yet" (scene nochannel): an account that owns and helps run no channel.
            case "get_ChannelAccessList" when _noChannels:
                return Json(new { success = true, data = Array.Empty<object>() });
            case "get_ChannelAccessList" when _moreChannels:
                return Json(new
                {
                    success = true,
                    data = new object[]
                    {
                        new { id = "demo-c1", userId = "demo-1", name = DemoAccounts.PrimaryName(_language), handle = "alnoor", avatarUrl = DemoWidgets.LogoOf("demo-c1", _thumbs), isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                        new { id = DemoWidgets.Second, userId = "demo-1", name = DemoWidgets.NameOf(DemoWidgets.Second, _language), handle = "familyweekly", avatarUrl = (string?)null, isMain = false, role = "owner", capabilities = Array.Empty<string>() },
                        new { id = DemoWidgets.Third, userId = "demo-9", name = DemoWidgets.NameOf(DemoWidgets.Third, _language), handle = "communityvoices", avatarUrl = DemoWidgets.LogoOf(DemoWidgets.Third, _thumbs), isMain = false, role = "editor", capabilities = new[] { "analytics.view", "live.manage", "video.edit" } },
                    },
                });
            case "get_ChannelAccessList":
                return Json(new
                {
                    success = true,
                    data = new object[]
                    {
                        new { id = "demo-c1", userId = "demo-1", name = DemoAccounts.PrimaryName(_language), nameLocalized = new { en = DemoAccounts.PrimaryName("en"), ar = DemoAccounts.PrimaryName("ar") }, handle = "alnoor", avatarUrl = Avatar, isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                        new { id = "demo-c2", userId = "demo-9", name = _language == "ar" ? "فريق إعلام المسجد" : "Masjid Media Team", handle = "masjidmedia", avatarUrl = Avatar, isMain = false, role = "editor", capabilities = new[] { "channel.speak", "video.upload", "video.view_private", "video.edit", "video.delete", "video.schedule", "post.manage", "playlist.manage" } },
                        // A moderator's channel: Live (to moderate) and Comments, no Videos or Upload (web nav).
                        new { id = "demo-c3", userId = "demo-8", name = _language == "ar" ? "مشرفو حلقة الأسبوع" : "Weekly halaqa moderators", handle = "weeklyhalaqa", avatarUrl = Avatar, isMain = false, role = "moderator", capabilities = new[] { "channel.speak", "comment.moderate", "live.moderate" } },
                    },
                });
            case "get_VideosList":
            {
                var q = r.Query.TryGetValue("q", out var text) ? text : null;
                var filter = r.Query.TryGetValue("filter", out var f) ? f : "all";
                var channel = r.Query.TryGetValue("channelId", out var c) ? c : "";
                var format = r.Query.TryGetValue("format", out var fm) ? fm : null;
                var rows = _videos.Where(v => (string)v["channelId"]! == channel)
                    .Where(v => format == null || (format == "short") == (v.TryGetValue("isShort", out var s) && s is true))
                    .Where(v => string.IsNullOrWhiteSpace(q) || Matches(v, q.Trim()))
                    .Where(v => filter == "all" || (filter == "public") == (bool)v["isPublic"]!)
                    .ToList();
                // Pages as the API sends them: `limit` rows and the cursor of the next page ("" after the last).
                var limit = r.Query.TryGetValue("limit", out var l) && int.TryParse(l, out var n) && n > 0 ? n : 9;
                var from = r.Query.TryGetValue("cursor", out var cur) && int.TryParse(cur, out var o) && o > 0 ? o : 0;
                var page = rows.Skip(from).Take(limit).ToList();
                return Json(new { data = page, cursor = from + limit < rows.Count ? (from + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : "", limit });
            }

            case "GET /api/channels/{id}/content":
            {
                // As api-videos: one status (default published), its filters, `limit` rows and an offset cursor (null after the last page).
                string Q(string key) => r.Query.TryGetValue(key, out var value) ? value : "";
                var status = Q("status") is { Length: > 0 } s ? s : "published";
                // all: every video; needs_attention: every video with a reason, whatever its status
                var rows = _videos.Where(v => (string)v["channelId"]! == r.PathParams["id"]
                        && (status == StudioContent.AllWire || (status == StudioContent.NeedsAttentionWire ? AttentionOf(v).Count > 0 : StudioStatusOf(v) == status)))
                    .Where(v => Q("duplicates") != "true" || AttentionOf(v).Contains("duplicate"))
                    .Where(v => Q("uploaded") is not { Length: > 0 } up || UploadedWithin(v, up))
                    .Where(v => Q("q").Trim() is var q && Matches(v, q))
                    .Where(v => Q("visibility") is not ("public" or "private") || (Q("visibility") == "public") == (bool)v["isPublic"]!)
                    .Where(v => Q("type") is not ("videos" or "shorts") || (Q("type") == "shorts") == (v.TryGetValue("isShort", out var sh) && sh is true))
                    .Where(v => Q("duration") is not { Length: > 0 } d || d == "all" || DurationIs(v, d))
                    .Where(v => Q("category") is not { Length: > 0 } cat || Equals(v["category"], cat))
                    .Where(v => Q("language") is not { Length: > 0 } lang || Equals(v["language"], lang));
                rows = Q("sort") switch
                {
                    "oldest" => rows.OrderBy(v => (string)v["dateCreated"]!, StringComparer.Ordinal),
                    "views" => rows.OrderByDescending(v => Convert.ToInt64(v["views"], System.Globalization.CultureInfo.InvariantCulture)),
                    "title" => rows.OrderBy(v => (string)v["title"]!, StringComparer.CurrentCulture),
                    _ => rows.OrderByDescending(v => (string)v["dateCreated"]!, StringComparer.Ordinal),
                };
                var list = rows.ToList();
                var limit = int.TryParse(Q("limit"), out var n) && n > 0 ? Math.Min(n, 100) : 30;
                var from = int.TryParse(Q("cursor"), out var o) && o > 0 ? o : 0;
                var items = list.Skip(from).Take(limit).Select(v =>
                {
                    var row = new Dictionary<string, object?>(v) { ["studioStatus"] = StudioStatusOf(v), ["attention"] = AttentionOf(v) };
                    if (AttentionOf(v).Contains("duplicate")) row["duplicateGroupId"] = DemoDuplicateGroup;
                    return row;
                }).ToList();
                var next = from + limit < list.Count ? (from + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
                return Json(new { success = true, result = new { items, cursor = next, indexComplete = true, reviewQueueMinutes = (int?)null } });
            }

            case "GET /api/channels/{id}/content/summary":
            {
                var channelVideos = _videos.Where(v => (string)v["channelId"]! == r.PathParams["id"]).ToList();
                var counts = StudioContent.Statuses.ToDictionary(StudioContent.Wire, w => channelVideos.Count(v => StudioStatusOf(v) == StudioContent.Wire(w)));
                counts[StudioContent.AllWire] = channelVideos.Count;
                counts[StudioContent.NeedsAttentionWire] = channelVideos.Count(v => AttentionOf(v).Count > 0);
                counts[StudioContent.DuplicatesWire] = channelVideos.Count(v => AttentionOf(v).Contains("duplicate"));
                return Json(new { success = true, result = new { counts, indexComplete = true } });
            }

            case "put_VideoUpdate":
            {
                var v = _videos.FirstOrDefault(x => (string)x["id"]! == r.PathParams["id"]);
                if (v != null && r.BodyJson != null)
                {
                    using var doc = JsonDocument.Parse(r.BodyJson);
                    foreach (var p in doc.RootElement.EnumerateObject()) v[p.Name] = Plain(p.Value);
                }

                return "{\"success\":true}";
            }

            case "post_VideoBulkUpdate":
            {
                using var doc = JsonDocument.Parse(r.BodyJson ?? "{}");
                var ids = doc.RootElement.GetProperty("videoIds").EnumerateArray().Select(x => x.GetString()).ToHashSet();
                var changes = doc.RootElement.GetProperty("changes");
                foreach (var v in _videos.Where(x => ids.Contains((string)x["id"]!)))
                {
                    if (changes.TryGetProperty("isPublic", out var p)) v["isPublic"] = p.GetBoolean();
                    if (changes.TryGetProperty("category", out var cat)) v["category"] = cat.ValueKind == JsonValueKind.Null ? null : cat.GetString();
                }

                return "{\"success\":true}";
            }

            case "PATCH /api/videos/bulk":
            case "POST /api/videos/bulk/undo":
            {
                // As api-videos: each video's result; the demo applies visibility and category
                using var doc = JsonDocument.Parse(r.BodyJson ?? "{}");
                var ids = doc.RootElement.GetProperty("ids").EnumerateArray().Select(x => x.GetString()!).ToList();
                if (doc.RootElement.TryGetProperty("changes", out var changes))
                {
                    foreach (var v in _videos.Where(x => ids.Contains((string)x["id"]!)))
                    {
                        if (changes.TryGetProperty("visibility", out var vis)) v["isPublic"] = vis.GetString() == "public";
                        if (changes.TryGetProperty("category", out var cat)) v["category"] = cat.ValueKind == JsonValueKind.Null ? null : cat.GetString();
                    }
                }

                return Json(new { success = true, results = ids.Select(id => new { videoId = id, success = true, changed = true }), summary = new { total = ids.Count, succeeded = ids.Count, failed = 0 } });
            }

            case "POST /api/videos/bulk-schedule":
            {
                using var doc = JsonDocument.Parse(r.BodyJson ?? "{}");
                var count = doc.RootElement.GetProperty("videoIds").GetArrayLength();
                return Json(new { success = true, summary = new { total = count, succeeded = count, failed = 0 } });
            }

            case "POST /api/videos/bulk/caption-titles":
            {
                using var doc = JsonDocument.Parse(r.BodyJson ?? "{}");
                var action = doc.RootElement.GetProperty("action").GetString();
                if (action == "preview")
                {
                    var ids = doc.RootElement.GetProperty("ids").EnumerateArray().Select(x => x.GetString()!).ToList();
                    return Json(new { success = true, result = new { preview = ids.Select(id => new { videoId = id, status = "no_suggestion" }) } });
                }

                return Json(new { success = true, result = new { job = new { id = new string('a', 64), replacementId = new string('b', 64), status = "succeeded", total = 0, items = Array.Empty<object>() } } });
            }

            case "post_VideoBulkDelete":
            case "POST /api/videos/bulk-restore":
            case "POST /api/videos/bulk-purge":
            {
                using var doc = JsonDocument.Parse(r.BodyJson ?? "{}");
                var ids = doc.RootElement.GetProperty("videoIds").EnumerateArray().Select(x => x.GetString()!).ToList();
                foreach (var id in ids)
                {
                    if (r.OperationId == "post_VideoBulkDelete" && _videos.FirstOrDefault(v => (string)v["id"]! == id) is { } v)
                    {
                        _videos.Remove(v);
                        _deleted.Add((v, DemoClock.Now, "deleted"));
                    }
                    else if (_deleted.FindIndex(d => (string)d.Video["id"]! == id) is var i and >= 0)
                    {
                        if (r.OperationId.EndsWith("restore", StringComparison.Ordinal))
                        {
                            _videos.Add(_deleted[i].Video);
                            _deleted.RemoveAt(i);
                        }
                        else
                        {
                            _deleted[i] = (_deleted[i].Video, _deleted[i].At, "queued");
                        }
                    }
                }

                return Json(new { success = true, results = ids.Select(id => new { videoId = id, success = true }) });
            }

            case "GET /api/channels/{id}/content/deleted":
                return Json(new
                {
                    success = true,
                    result = new
                    {
                        items = _deleted.Select(d => new { id = d.Video["id"], title = d.Video["title"], deletedAt = d.At.ToString("O"), purgeAfter = d.At.AddDays(30).ToString("O"), status = d.Status }),
                        cursor = (string?)null,
                    },
                });
            case "get_PlaylistsList":
            {
                // Names as the creator gave them in the frame's language, like the channel names.
                var ar = _language == "ar";
                return Json(new
                {
                    data = new[]
                    {
                        new { id = "demo-p1", title = ar ? "تفسير القرآن" : "Quran tafsir", videos = new[] { "demo-v1" }, isPublic = true },
                        new { id = "demo-p2", title = ar ? "خطب الجمعة" : "Friday khutbahs", videos = new[] { "demo-v5" }, isPublic = true },
                    },
                });
            }
            case "get_AnalyticsChannelGet":
            {
                if (_off.Contains("analytics")) throw StudioApiException.FromServer("get_AnalyticsChannelGet not found", 404, "feature_off");
                var start = _today.AddDays(-27);
                long Sum(string key) => _videos.Sum(v => Convert.ToInt64(v[key], System.Globalization.CultureInfo.InvariantCulture));
                return Json(new
                {
                    // Lifetime totals are the library's own numbers, so nothing on screen contradicts the video list.
                    totalViews = Sum("views"),
                    totalLikes = Sum("likesCount"),
                    totalComments = Sum("commentsCount"),
                    totalSubscribers = 212,
                    topPerformingVideos = _videos.OrderByDescending(v => Convert.ToInt64(v["views"], System.Globalization.CultureInfo.InvariantCulture)).Take(5)
                        .Select(v => new { videoId = v["id"], title = v["title"], titleLocalized = v["titleLocalized"], views = PeriodViews(v), thumbnailUrl = v["thumbnailUrl"] }),
                    recentMetrics = DemoSeries.Days(start, 28, Sum("views"), Sum("likesCount"), Sum("commentsCount"), subscribers: 46)
                        .Select(d => new { date = d.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), views = d.Views, likes = d.Likes, comments = d.Comments, subscribers = d.Subscribers, watchTime = d.WatchSeconds }),
                });
            }

            case "GET " + ProfileClient.Route:
                return _owner ? Json(DemoOwnerChannel.Profile(_language)) : "{\"success\":true}";

            case "get_AnalyticsVideoGet":
                return Json(new { views = 1200, likes = 40, comments = 8, watchTime = 54000, avgViewDuration = 312 });
            default:
                return "{\"success\":true}";
        }
    }

    /// <summary>
    /// Upload days relative to the demo's today: every ready video went up before the 28-day chart window, so the
    /// analytics never credit a video with views from before its upload. Only the processing video (no views yet) is
    /// from yesterday.
    /// </summary>
    private string Ago(int days, string time) =>
        _today.AddDays(-days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "T" + time + ":00Z";

    /// <summary>
    /// A top video's views in the 28-day period: the same share of its lifetime views as the period's Views card takes of
    /// the library's (<see cref="DemoSeries.PeriodShare"/>), so the top five never add up to more than the card.
    /// </summary>
    private static long PeriodViews(Dictionary<string, object?> video) =>
        (long)Math.Floor(Convert.ToInt64(video["views"], System.Globalization.CultureInfo.InvariantCulture) * DemoSeries.PeriodShare);

    /// <summary>The picture of the channels and accounts, if they have one.</summary>
    public string? Avatar { get; }

    /// <summary>The demo video's thumbnail (0-based), shared with the demo playlists.</summary>
    public string? ThumbnailFor(int index) => Thumbnail(index, _language);

    /// <summary>The demo video's thumbnail in a given language, whatever language Studio is in (Social's preview columns).</summary>
    public string? ThumbnailFor(int index, string language) => Thumbnail(index, language);

    private string? Thumbnail(int index, string language)
    {
        if (string.IsNullOrEmpty(_thumbs)) return null;
        var localized = Path.Combine(_thumbs, $"thumb-{index + 1}.{language}.jpg");
        var english = Path.Combine(_thumbs, $"thumb-{index + 1}.jpg");
        var path = language != "en" && File.Exists(localized) ? localized : english;
        return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
    }

    private sealed record DemoVideo(string Title, string En, string Ar, string Category, string Language, bool IsPublic, long Views, long Likes,
        long Comments, int Seconds, string Created, string[] Tags);

    private static object? Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.Array => e.EnumerateArray().Select(x => x.GetString()).ToArray(),
        _ => null,
    };

    private static string Json(object value) => JsonSerializer.Serialize(value);
}

/// <summary>
/// The demo channel's last <c>n</c> days: a weekly rhythm (Friday highest, Tuesday lowest), seeded day-to-day noise and two
/// spikes, the way a real channel moves. The period totals are fixed shares of the library's lifetime numbers, so the
/// Views card never exceeds what the videos add up to.
/// </summary>
public static class DemoSeries
{
    /// <summary>The share of the library's lifetime views that falls in the 28-day period.</summary>
    public const double PeriodShare = 0.82;

    public sealed record DemoDay(DateTime Date, long Views, long Likes, long Comments, long Subscribers, long WatchSeconds);

    public static IReadOnlyList<DemoDay> Days(DateTime start, int n, long libraryViews, long libraryLikes, long libraryComments, long subscribers)
    {
        var random = new Random(1447);
        double Weekday(DayOfWeek d) => d switch
        {
            DayOfWeek.Friday => 1.45, DayOfWeek.Saturday => 1.2, DayOfWeek.Thursday => 1.1, DayOfWeek.Sunday => 1.0,
            DayOfWeek.Wednesday => 0.9, DayOfWeek.Monday => 0.85, _ => 0.78,
        };
        var dates = Enumerable.Range(0, n).Select(i => start.AddDays(i)).ToList();
        // A slow climb across the period, plus a new-upload spike on day 6 and a shared-link spike on day 19.
        var weights = dates.Select((d, i) => Weekday(d.DayOfWeek) * (0.85 + 0.3 * i / Math.Max(1, n - 1)) * (0.82 + 0.36 * random.NextDouble())
            * (i == 6 ? 2.1 : i == 19 ? 1.7 : i == 7 ? 1.35 : 1.0)).ToList();
        var views = Split((long)Math.Round(libraryViews * PeriodShare), weights);
        var likes = Split((long)Math.Round(libraryLikes * 0.85), weights.Select(w => w * (0.7 + 0.6 * random.NextDouble())).ToList());
        var comments = Split((long)Math.Round(libraryComments * 0.85), weights.Select(w => w * (0.5 + random.NextDouble())).ToList());
        var subs = Split(subscribers, weights.Select(w => w * (0.6 + 0.8 * random.NextDouble())).ToList());
        return dates.Select((d, i) => new DemoDay(d, views[i], likes[i], comments[i], subs[i], (long)Math.Round(views[i] * (255 + 70 * random.NextDouble())))).ToList();
    }

    /// <summary>Splits <paramref name="total"/> in proportion to <paramref name="weights"/> (largest remainder), so the parts add up exactly.</summary>
    public static long[] Split(long total, IReadOnlyList<double> weights)
    {
        var sum = weights.Sum();
        var exact = weights.Select(w => total * w / sum).ToArray();
        var parts = exact.Select(x => (long)Math.Floor(x)).ToArray();
        var left = total - parts.Sum();
        foreach (var i in Enumerable.Range(0, parts.Length).OrderByDescending(i => exact[i] - parts[i]).Take((int)left)) parts[i]++;
        return parts;
    }
}
#endif
