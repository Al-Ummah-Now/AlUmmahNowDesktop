#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge.PlaylistSuggest;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Demo <see cref="IPlaylistSuggestApi"/> for Studio scenes and review frames (no network): two numbered series, two
/// topic groups (one with Arabic titles only), one set aside with Not now, badges for private, draft, scheduled,
/// Short and "In «playlist»" videos, a scan that settles (or keeps running), and the picker's Suggested rows over the
/// demo channel's own videos.
/// </summary>
public sealed class DemoPlaylistSuggestApi : IPlaylistSuggestApi
{
    private readonly object _gate = new();
    private readonly Func<int, string?> _thumb;
    private readonly string _language;
    private readonly List<PlaylistSuggestion> _suggestions = new();
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastScannedAt;
    private int _jobSeq = 1;
    private int _keySeq = 1;

    public DemoPlaylistSuggestApi(Func<int, string?>? thumbnail = null, string language = "en", string? scene = null)
    {
        _thumb = thumbnail ?? (_ => null);
        _language = language;
        var now = DemoClock.Now;
        _lastScannedAt = now.AddHours(-2);
        if (scene == "playlists-suggested-empty") return;
        if (scene == "playlists-suggested-error") FailNextList = true;
        if (scene == "playlists-suggested-scan") ScanStaysActive = true;
        Seed(now);
    }

    /// <summary>The next list of the Suggested view fails (the error state with Try again). The banner's count is not it.</summary>
    public bool FailNextList { get; set; }

    /// <summary>A scan never settles (the "Looking through your videos…" state).</summary>
    public bool ScanStaysActive { get; set; }

    /// <summary>Ids accepted with a playlist (tests).</summary>
    public IReadOnlyList<(string Id, string PlaylistId)> Accepted => _accepted;
    private readonly List<(string Id, string PlaylistId)> _accepted = new();

    public string NewActionKey() => "demo-key-" + _keySeq++;

    private bool Ar => _language == "ar";

    private void Seed(DateTimeOffset now)
    {
        // Fiqh of Purification: a series of 12 with every badge the review shows.
        var fiqh = Series("demo-s-fiqh", "rev-fiqh-1", "Fiqh of Purification", "فقه الطهارة", 12, 0, 937,
            n => ("Fiqh of Purification — Lesson " + n, "فقه الطهارة – الدرس " + ArabicDigits(n)));
        Badge(fiqh, 3, m => m.Visibility = PlaylistSuggestVisibility.Private);
        Badge(fiqh, 6, m => m.IsDraft = true);
        Badge(fiqh, 9, m => m.ScheduledPublishAt = now.AddDays(3));
        Badge(fiqh, 11, m => m.Playlists = new[] { new PlaylistSuggestMemberPlaylist { Id = "demo-p3", Title = Ar ? "الفقه للمبتدئين" : "Fiqh for beginners" } });
        _suggestions.Add(fiqh);

        _suggestions.Add(Series("demo-s-prophets", "rev-prophets-1", "Stories of the Prophets from Adam to Muhammad, peace be upon them",
            "قصص الأنبياء من آدم إلى محمد عليهم الصلاة والسلام", 24, 2, 1260,
            n => ("Stories of the Prophets, part " + n, "قصص الأنبياء، الحلقة " + ArabicDigits(n))));

        var ramadan = Topic("demo-t-ramadan", "rev-ramadan-1", "Ramadan reminder", "تذكرة رمضان", 4, 3480, new[]
        {
            ("Ramadan reminder: patience", "تذكرة رمضان: الصبر"),
            ("Ramadan reminder: charity", "تذكرة رمضان: الصدقة"),
            ("Ramadan reminder: the last ten nights", "تذكرة رمضان: العشر الأواخر"),
            ("Ramadan reminder: Quran", "تذكرة رمضان: القرآن"),
            ("Ramadan reminder: family", "تذكرة رمضان: الأسرة"),
            ("Ramadan reminder: fasting well", "تذكرة رمضان: صيام حسن"),
            ("Ramadan reminder: after Ramadan", "تذكرة رمضان: بعد رمضان"),
        });
        Badge(ramadan, 4, m => { m.IsShort = true; m.DurationSeconds = 58; });
        _suggestions.Add(ramadan);

        // An Arabic-only topic group: its English name starts empty.
        var adhkar = Topic("demo-t-adhkar", "rev-adhkar-1", "أذكار الصباح والمساء", null, 6, 3860, new (string, string)[]
        {
            ("", "أذكار الصباح والمساء: فضلها"),
            ("", "أذكار الصباح والمساء: آية الكرسي"),
            ("", "أذكار الصباح والمساء: المعوذات"),
            ("", "أذكار الصباح والمساء: سيد الاستغفار"),
            ("", "أذكار الصباح والمساء: خاتمة"),
        }, titleEn: null);
        _suggestions.Add(adhkar);

        var khutbah = Topic("demo-t-khutbah", "rev-khutbah-1", "Friday khutbah", "خطبة الجمعة", 1, 1800, new[]
        {
            ("Friday khutbah: patience", "خطبة الجمعة: الصبر"),
            ("Friday khutbah: gratitude", "خطبة الجمعة: الشكر"),
            ("Friday khutbah: mercy", "خطبة الجمعة: الرحمة"),
        });
        _suggestions.Add(khutbah);
        _dismissed.Add(khutbah.Id);
    }

    private static string ArabicDigits(long n) => new(Convert.ToString(n, System.Globalization.CultureInfo.InvariantCulture).Select(c => (char)('٠' + (c - '0'))).ToArray());

    private PlaylistSuggestion Series(string id, string revision, string en, string ar, int count, int thumbOffset, double baseSeconds, Func<long, (string En, string Ar)> title)
    {
        var members = new List<PlaylistSuggestionMember>();
        for (var n = 1; n <= count; n++)
        {
            var (ten, tar) = title(n);
            members.Add(new PlaylistSuggestionMember
            {
                Id = id + "-v" + n,
                Title = ten,
                TitleEn = ten,
                TitleAr = tar,
                ThumbnailUrl = _thumb((n - 1 + thumbOffset) % 8),
                DurationSeconds = baseSeconds + n * 37,
                Number = n,
            });
        }
        return Build(id, revision, PlaylistSuggestionKind.Series, en, en, ar, members, new PlaylistSuggestionNumbers { First = 1, Last = count });
    }

    private PlaylistSuggestion Topic(string id, string revision, string title, string? ar, int thumbOffset, double baseSeconds, (string En, string Ar)[] titles, string? titleEn = "")
    {
        var members = titles.Select((t, i) => new PlaylistSuggestionMember
        {
            Id = id + "-v" + (i + 1),
            Title = t.En.Length > 0 ? t.En : t.Ar,
            TitleEn = t.En.Length > 0 ? t.En : null,
            TitleAr = t.Ar,
            ThumbnailUrl = _thumb((i + thumbOffset) % 8),
            DurationSeconds = baseSeconds + i * 37,
        }).ToList();
        return Build(id, revision, PlaylistSuggestionKind.Topic, title, titleEn == "" ? title : titleEn, ar, members, null);
    }

    private static PlaylistSuggestion Build(string id, string revision, PlaylistSuggestionKind kind, string title, string? en, string? ar, List<PlaylistSuggestionMember> members, PlaylistSuggestionNumbers? numbers) => new()
    {
        Id = id,
        Revision = revision,
        Kind = kind,
        Title = title,
        TitleEn = en,
        TitleAr = ar,
        MemberCount = members.Count,
        Numbers = numbers,
        Previews = members.Take(4).Select(m => new PlaylistSuggestVideoPreview { Id = m.Id, Title = m.Title, TitleEn = m.TitleEn, TitleAr = m.TitleAr, ThumbnailUrl = m.ThumbnailUrl, DurationSeconds = m.DurationSeconds }).ToList(),
        Members = members,
    };

    private static void Badge(PlaylistSuggestion s, long number, Action<PlaylistSuggestionMember> set)
    {
        var index = (int)number - 1;
        if (index >= 0 && index < s.Members.Count) set(s.Members[index]);
    }

    public Task<PlaylistSuggestionsPage> ListAsync(string channelId, PlaylistSuggestionStatus status, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (FailNextList && limit != PlaylistSuggestText.BannerLimit)
            {
                FailNextList = false;
                throw new PlaylistSuggestApiException("demo: suggestions did not load", 503, "service_unavailable");
            }
            var wanted = _suggestions.Where(s => _dismissed.Contains(s.Id) == (status == PlaylistSuggestionStatus.Dismissed)).ToList();
            var start = int.TryParse(cursor, out var c) ? c : 0;
            var page = wanted.Skip(start).Take(limit).Select(s => Summary(s, _dismissed.Contains(s.Id))).ToList();
            return Task.FromResult(new PlaylistSuggestionsPage
            {
                Items = page,
                NextCursor = start + limit < wanted.Count ? Convert.ToString(start + limit, System.Globalization.CultureInfo.InvariantCulture) : null,
                LastScannedAt = _lastScannedAt,
            });
        }
    }

    private static PlaylistSuggestionSummary Summary(PlaylistSuggestion s, bool dismissed) => new()
    {
        Id = s.Id, Revision = s.Revision, Kind = s.Kind, Title = s.Title, TitleEn = s.TitleEn, TitleAr = s.TitleAr,
        MemberCount = s.MemberCount, Numbers = s.Numbers, Previews = s.Previews, Dismissed = dismissed,
    };

    public Task<PlaylistSuggestion> GetAsync(string channelId, string id, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var s = _suggestions.FirstOrDefault(x => x.Id == id) ?? throw new PlaylistSuggestApiException("demo: not found", 404, "not_found");
            s.Dismissed = _dismissed.Contains(id);
            return Task.FromResult(s);
        }
    }

    public Task DismissAsync(string channelId, string id, string revision, string actionKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var s = _suggestions.FirstOrDefault(x => x.Id == id) ?? throw new PlaylistSuggestApiException("demo: not found", 404, "not_found");
            if (s.Revision != revision) throw new PlaylistSuggestApiException("demo: stale", 409, "stale_revision");
            _dismissed.Add(id);
        }
        return Task.CompletedTask;
    }

    public Task RestoreAsync(string channelId, string id, string actionKey, CancellationToken cancellationToken = default)
    {
        lock (_gate) _dismissed.Remove(id);
        return Task.CompletedTask;
    }

    public Task AcceptAsync(string channelId, string id, string playlistId, string actionKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _accepted.Add((id, playlistId));
            _suggestions.RemoveAll(s => s.Id == id);
        }
        return Task.CompletedTask;
    }

    public Task<PlaylistSuggestJob> ScanAsync(string channelId, string actionKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PlaylistSuggestJob { Id = "demo-scan-" + _jobSeq++, Status = PlaylistSuggestJobStatus.Queued, CreatedAt = DemoClock.Now });

    public Task<PlaylistSuggestJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PlaylistSuggestJob { Id = jobId, Status = ScanStaysActive ? PlaylistSuggestJobStatus.Running : PlaylistSuggestJobStatus.Succeeded, CreatedAt = DemoClock.Now });

    public async Task<PlaylistSuggestJob> PollJobAsync(string channelId, PlaylistSuggestJob job, CancellationToken cancellationToken = default)
    {
        if (ScanStaysActive)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return job;
        }
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        lock (_gate) _lastScannedAt = DemoClock.Now;
        return new PlaylistSuggestJob { Id = job.Id, Status = PlaylistSuggestJobStatus.Succeeded, CreatedAt = job.CreatedAt, FinishedAt = DemoClock.Now, Processed = 54 };
    }

    /// <summary>The demo channel's own videos (demo-v1 … demo-v8), as the playlist editor's picker lists them.</summary>
    public Task<IReadOnlyList<SuggestedVideo>> SuggestedVideosAsync(string channelId, string? playlistId, IReadOnlyList<string> seed, int limit, CancellationToken cancellationToken = default)
    {
        if (playlistId == null && seed.Count == 0) return Task.FromResult<IReadOnlyList<SuggestedVideo>>(Array.Empty<SuggestedVideo>());
        var titlesEn = DemoTransport.VideoTitlesIn("en");
        var titlesAr = DemoTransport.VideoTitlesIn("ar");
        SuggestedVideo Row(int index, SuggestedVideoReason reason, long? number) => new()
        {
            Video = new PlaylistSuggestionMember
            {
                Id = "demo-v" + (index + 1),
                Title = DemoTransport.VideoTitles[index],
                TitleEn = titlesEn[index],
                TitleAr = titlesAr[index],
                ThumbnailUrl = _thumb(index),
                DurationSeconds = 900 + index * 211,
                Number = number,
            },
            Reason = reason,
            Number = number,
        };
        var rows = new List<SuggestedVideo>
        {
            Row(1, SuggestedVideoReason.NextInSeries, 4),
            Row(3, SuggestedVideoReason.MissingInSeries, 2),
            Row(5, SuggestedVideoReason.Related, null),
            Row(7, SuggestedVideoReason.Related, null),
        };
        return Task.FromResult<IReadOnlyList<SuggestedVideo>>(rows.Where(r => !seed.Contains(r.Video.Id)).Take(limit).ToList());
    }
}
#endif
