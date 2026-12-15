#if DEMO_HOOKS
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI and screenshot mode: the demo channel's playlists in memory, over the demo videos (demo-v1 … demo-v8).
/// <see cref="QueueNextAdd"/> makes the next add continue as a server job, and <see cref="FailJobs"/> makes that job
/// fail, so the frames can show the job's progress, its failure and Retry.
/// </summary>
public sealed class DemoStudioPlaylists : IStudioPlaylistsApi
{
    private readonly object _gate = new();
    private readonly List<(StudioPlaylistInfo Info, List<string> Videos)> _playlists = new();
    private readonly Dictionary<string, PlaylistAddJob> _jobs = new();
    private int _next = 10;

    private static readonly (string En, string Ar)[] Titles =
    {
        ("Reflections on Surah Al-Kahf, part one", "تأملات في سورة الكهف — الجزء الأول"),
        ("Seerah: the early years in Makkah", "السيرة: السنوات الأولى في مكة"),
        ("Fasting rulings for beginners", "أحكام الصيام للمبتدئين"),
        ("Arabic grammar, part 3", "النحو العربي، الجزء الثالث"),
        ("Friday khutbah: patience", "خطبة الجمعة: الصبر"),
        ("Hadith of the week: intentions", "حديث الأسبوع: النيات"),
        ("Stories of the prophets: Yunus", "قصص الأنبياء: يونس عليه السلام"),
        ("Q&A: prayer while traveling", "سؤال وجواب: الصلاة في السفر"),
    };

    private readonly Func<int, string?> _thumbnail;

    public DemoStudioPlaylists(Func<int, string?>? thumbnail = null)
    {
        _thumbnail = thumbnail ?? (_ => null);
        Add("demo-p1", "Quran tafsir", "تفسير القرآن", "Weekly tafsir videos, in order.", "مرئيات التفسير الأسبوعية بالترتيب.", PlaylistVisibility.Public,
            new PlaylistSort(), "demo-v1", "demo-v7", "demo-v3");
        Add("demo-p2", "Friday khutbahs", "خطب الجمعة", "", "", PlaylistVisibility.Public,
            new PlaylistSort { Mode = PlaylistSortMode.Auto, Field = PlaylistSortField.Published, Direction = PlaylistSortDirection.Desc }, "demo-v5");
        Add("demo-p3", "Fiqh for beginners", "الفقه للمبتدئين", "", "", PlaylistVisibility.Unlisted, new PlaylistSort(), "demo-v3", "demo-v8");
        Add("demo-p4", "Drafts", "مسودات", "", "", PlaylistVisibility.Private, new PlaylistSort());
    }

    /// <summary>The next add queues its videos as a server job (as an add over 200 does).</summary>
    public bool QueueNextAdd { get; set; }

    /// <summary>Queued jobs fail (until Retry clears it), as a job the server gave up on.</summary>
    public bool FailJobs { get; set; }

    /// <summary>The last saved draft (tests).</summary>
    public PlaylistDraft? LastSave { get; private set; }

    public IReadOnlyList<string> Deleted => _deleted;
    private readonly List<string> _deleted = new();

    private void Add(string id, string en, string ar, string den, string dar, PlaylistVisibility visibility, PlaylistSort sort, params string[] videos)
    {
        var info = new StudioPlaylistInfo
        {
            Id = id,
            Title = en,
            TitleLocalized = new Dictionary<string, string> { ["en"] = en, ["ar"] = ar },
            Description = den,
            DescriptionLocalized = den.Length == 0 ? new Dictionary<string, string>() : new Dictionary<string, string> { ["en"] = den, ["ar"] = dar },
            Visibility = visibility,
            Sort = sort,
        };
        _playlists.Add((info, videos.ToList()));
        Refresh(info, videos.ToList());
    }

    private void Refresh(StudioPlaylistInfo info, List<string> videos)
    {
        info.VideosCount = videos.Count;
        var cover = info.CoverVideoId != null && videos.Contains(info.CoverVideoId) ? info.CoverVideoId : videos.FirstOrDefault();
        info.ThumbnailUrl = cover == null ? null : _thumbnail(Index(cover));
    }

    private static int Index(string videoId) => int.TryParse(videoId.Replace("demo-v", ""), out var n) ? Math.Max(0, n - 1) : 0;

    private (StudioPlaylistInfo Info, List<string> Videos) Find(string id) =>
        _playlists.FirstOrDefault(p => p.Info.Id == id) is { Info: not null } found ? found : throw StudioApiException.FromServer("Playlist not found", 404, "not_found");

    private static StudioPlaylistInfo Copy(StudioPlaylistInfo p) => new StudioPlaylistInfo
    {
        Id = p.Id, Title = p.Title, TitleLocalized = p.TitleLocalized.ToDictionary(k => k.Key, k => k.Value),
        Description = p.Description, DescriptionLocalized = p.DescriptionLocalized.ToDictionary(k => k.Key, k => k.Value),
        Visibility = p.Visibility, Sort = p.Sort.Clone(), VideosCount = p.VideosCount, ThumbnailUrl = p.ThumbnailUrl, CoverVideoId = p.CoverVideoId,
    };

    public Task<StudioPlaylistPage> ListAsync(string channelId, string? search, string? cursor, int limit = 20, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var q = search?.Trim() ?? "";
            var rows = _playlists
                .Where(p => q.Length == 0 || p.Info.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || p.Info.TitleLocalized.Values.Any(t => t.Contains(q)))
                .Select(p => Copy(p.Info)).ToList();
            var start = int.TryParse(cursor, out var c) ? c : 0;
            var page = rows.Skip(start).Take(limit).ToList();
            return Task.FromResult(new StudioPlaylistPage { Items = page, Cursor = start + limit < rows.Count ? (start + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null });
        }
    }

    public Task<(StudioPlaylistInfo Playlist, PlaylistAddResult? Add)> CreateAsync(string channelId, PlaylistDraft draft, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var id = "demo-p" + _next++;
            var info = new StudioPlaylistInfo { Id = id };
            Apply(info, draft);
            var entry = (info, new List<string>());
            _playlists.Insert(0, entry);
            PlaylistAddResult? add = draft.VideoIds.Count == 0 ? null : AddLocked(entry, draft.VideoIds.ToList());
            return Task.FromResult((Copy(info), add));
        }
    }

    private static void Apply(StudioPlaylistInfo info, PlaylistDraft draft)
    {
        var titles = draft.Titles.Where(t => !string.IsNullOrWhiteSpace(t.Value)).ToDictionary(t => t.Key, t => t.Value.Trim());
        var descriptions = draft.Descriptions.Where(t => !string.IsNullOrWhiteSpace(t.Value)).ToDictionary(t => t.Key, t => t.Value.Trim());
        info.TitleLocalized = titles;
        info.Title = titles.TryGetValue("en", out var en) ? en : titles.Values.FirstOrDefault() ?? info.Title;
        info.DescriptionLocalized = descriptions;
        info.Description = descriptions.TryGetValue("en", out var den) ? den : descriptions.Values.FirstOrDefault() ?? "";
        info.Visibility = draft.Visibility;
        info.Sort = draft.Sort.Clone();
        info.CoverVideoId = draft.CoverVideoId;
    }

    public Task<StudioPlaylistInfo> SaveAsync(string channelId, string playlistId, PlaylistDraft draft, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var (info, videos) = Find(playlistId);
            LastSave = draft;
            if (draft.SortOnly) info.Sort = draft.Sort;
            else Apply(info, draft);
            Refresh(info, videos);
            return Task.FromResult(Copy(info));
        }
    }

    public Task DeleteAsync(string channelId, string playlistId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _playlists.Remove(Find(playlistId));
            _deleted.Add(playlistId);
            return Task.CompletedTask;
        }
    }

    public Task<StudioPlaylistManagePage> ItemsAsync(string channelId, string playlistId, int offset, int limit, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var (info, videos) = Find(playlistId);
            IEnumerable<string> ordered = videos;
            if (info.Sort.Mode == PlaylistSortMode.Auto)
            {
                // Demo videos are numbered newest first; titles sort by the English title.
                ordered = info.Sort.Field == PlaylistSortField.Title ? videos.OrderBy(v => Titles[Index(v) % Titles.Length].En, StringComparer.Ordinal) : videos.OrderBy(Index);
                if (info.Sort.Direction == PlaylistSortDirection.Asc ^ info.Sort.Field == PlaylistSortField.Title) ordered = ordered.Reverse();
            }
            var items = ordered.Select((v, i) => new StudioPlaylistItem
            {
                Id = v,
                Position = i,
                Video = new StudioPlaylistVideo
                {
                    Id = v,
                    Title = Titles[Index(v) % Titles.Length].En,
                    TitleLocalized = new Dictionary<string, string> { ["en"] = Titles[Index(v) % Titles.Length].En, ["ar"] = Titles[Index(v) % Titles.Length].Ar },
                    ThumbnailUrl = _thumbnail(Index(v)),
                    Duration = 600 + Index(v) * 431,
                    IsPublic = v != "demo-v3" && v != "demo-v6",
                    UploadStatus = v == "demo-v2" ? "processing" : "ready",
                },
            }).ToList();
            var page = items.Skip(offset).Take(limit).ToList();
            return Task.FromResult(new StudioPlaylistManagePage { Playlist = Copy(info), Items = page, NextOffset = offset + limit < items.Count ? offset + limit : null });
        }
    }

    public Task<PlaylistAddResult> AddAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(AddLocked(Find(playlistId), videoIds.ToList()));
    }

    private PlaylistAddResult AddLocked((StudioPlaylistInfo Info, List<string> Videos) p, List<string> ids)
    {
        var fresh = ids.Distinct().Where(id => !p.Videos.Contains(id)).ToList();
        if (QueueNextAdd && fresh.Count > 0)
        {
            QueueNextAdd = false;
            var job = new PlaylistAddJob { Id = "demo-job-" + _next++, Status = "queued", Total = fresh.Count };
            _jobs[job.Id] = job;
            _pending[job.Id] = (p.Info.Id, fresh);
            return new PlaylistAddResult { Status = "queued", Pending = fresh.Count, JobId = job.Id, VideosCount = p.Videos.Count };
        }
        p.Videos.AddRange(fresh);
        Refresh(p.Info, p.Videos);
        return new PlaylistAddResult { Status = "done", Added = fresh.Count, AlreadyInPlaylist = ids.Count - fresh.Count, VideosCount = p.Videos.Count };
    }

    private readonly Dictionary<string, (string Playlist, List<string> Ids)> _pending = new();

    public Task RemoveAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var (info, videos) = Find(playlistId);
            videos.RemoveAll(videoIds.Contains);
            Refresh(info, videos);
            return Task.CompletedTask;
        }
    }

    public Task ReorderAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var (info, videos) = Find(playlistId);
            if (info.Sort.Mode == PlaylistSortMode.Auto) throw StudioApiException.FromServer("Playlist is sorted automatically", 409, "auto_sorted");
            var order = videoIds.Where(videos.Contains).Distinct().ToList();
            var rest = videos.Where(v => !order.Contains(v)).ToList();
            videos.Clear();
            videos.AddRange(order);
            videos.AddRange(rest);
            Refresh(info, videos);
            return Task.CompletedTask;
        }
    }

    /// <summary>Each read moves the job on: half the videos, then the rest (or a failure with <see cref="FailJobs"/>).</summary>
    public Task<PlaylistAddJob> JobAsync(string channelId, string playlistId, string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job)) throw StudioApiException.FromServer("Job not found", 404, "not_found");
            if (job.IsFinished) return Task.FromResult(Clone(job));
            if (job.Processed == 0)
            {
                job.Status = "running";
                job.Processed = job.Total / 2;
                job.Added = job.Processed;
            }
            else if (FailJobs)
            {
                job.Status = "failed";
            }
            else
            {
                var (pid, ids) = _pending[jobId];
                AddLocked(Find(pid), ids);
                job.Status = "succeeded";
                job.Processed = job.Total;
                job.Added = job.Total;
            }
            return Task.FromResult(Clone(job));
        }
    }

    public Task<PlaylistAddJob> RetryJobAsync(string channelId, string playlistId, string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job)) throw StudioApiException.FromServer("Job not found", 404, "not_found");
            FailJobs = false;
            job.Status = "retrying";
            return Task.FromResult(Clone(job));
        }
    }

    private static PlaylistAddJob Clone(PlaylistAddJob j) => new PlaylistAddJob { Id = j.Id, Status = j.Status, Total = j.Total, Processed = j.Processed, Added = j.Added, NotInChannel = j.NotInChannel };
}
#endif
