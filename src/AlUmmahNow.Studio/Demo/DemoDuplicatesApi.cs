#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge.Duplicates;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Demo/fixture <see cref="IDuplicatesApi"/> for Studio scenes and review frames (no network).
/// Matches the AUN-DUPLICATES contract: Exact, Likely and Possible groups, side-by-side comparison metadata
/// (including an unavailable field), keeper pinning, dismissal, bulk exact preview/removal, Trash with restore,
/// active/failed jobs, and channel playlist repeated entries.
/// </summary>
public sealed class DemoDuplicatesApi : IDuplicatesApi
{
    private readonly object _gate = new();
    private readonly Func<int, string?> _thumb;
    private readonly List<DuplicateGroup> _groups = new();
    private readonly List<DuplicateTrashItem> _trash = new();
    private readonly Dictionary<string, (string Revision, List<DuplicatePlaylistGroup> Groups)> _playlistEntries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DuplicateJob> _jobs = new(StringComparer.Ordinal);
    private readonly List<DuplicateJob> _activeJobs = new();
    private DateTimeOffset? _lastScannedAt;
    private int _revSeq = 10;
    private int _jobSeq = 1;
    private int _previewSeq = 1;
    private readonly Dictionary<string, (string? ChannelId, List<(DuplicateGroup Group, List<string> RemoveIds)> Plan)> _previews = new(StringComparer.Ordinal);

    public DemoDuplicatesApi(Func<int, string?>? thumbnail = null, string? scene = null)
    {
        _thumb = thumbnail ?? (_ => null);
        var now = DemoClock.Now;
        _lastScannedAt = now.AddHours(-3);

        if (scene == "duplicates-empty")
        {
            SeedPlaylistEntries(now);
            return;
        }

        if (scene == "duplicates-error")
        {
            FailNextList = true;
            SeedPlaylistEntries(now);
            return;
        }

        SeedGroups(now);
        SeedTrash(now);
        SeedPlaylistEntries(now);

        if (scene == "duplicates-job")
        {
            _activeJobs.Add(new DuplicateJob
            {
                Id = "demo-job-failed",
                Kind = DuplicateJobKind.Scan,
                Status = DuplicateJobStatus.Failed,
                ChannelId = "demo-c1",
                TargetId = "demo-c1",
                CreatedAt = now.AddMinutes(-4),
                StartedAt = now.AddMinutes(-4),
                FinishedAt = now.AddMinutes(-2),
                Processed = 4,
                Total = 8,
                Attempt = 3,
                Error = new DuplicateJobError { Code = "service_unavailable", Message = "Scan timed out." },
            });
            _activeJobs.Add(new DuplicateJob
            {
                Id = "demo-job-running",
                Kind = DuplicateJobKind.Remove,
                Status = DuplicateJobStatus.Running,
                ChannelId = "demo-c1",
                TargetId = "dup-g1",
                CreatedAt = now.AddMinutes(-1),
                StartedAt = now.AddMinutes(-1),
                Processed = 1,
                Total = 2,
                Attempt = 1,
            });
            _jobs["demo-job-running"] = _activeJobs[1];
        }
    }

    public bool FailNextList { get; set; }
    public bool FailJobs { get; set; }
    public bool ZeroBulkMatch { get; set; }
    public bool CanBulkRemove { get; set; } = true;

    private void SeedGroups(DateTimeOffset now)
    {
        var ch1 = new DuplicateChannelRef { Id = "demo-c1", Name = "Noor Channel", NameEn = "Noor Channel", NameAr = "قناة النور" };
        var ch2 = new DuplicateChannelRef { Id = "demo-c2", Name = "Masjid Media Team", NameEn = "Masjid Media Team", NameAr = "فريق إعلام المسجد" };
        var plTafsir = new DuplicatePlaylistRef { Id = "demo-p1", Title = "Quran tafsir", TitleEn = "Quran tafsir", TitleAr = "تفسير القرآن" };
        var plKhutbah = new DuplicatePlaylistRef { Id = "demo-p2", Title = "Friday khutbahs", TitleEn = "Friday khutbahs", TitleAr = "خطب الجمعة" };

        // Group 1: Exact duplicate (same original SHA-256)
        var g1Keep = new DuplicateVideoSummary
        {
            Id = "demo-v1",
            Title = "Reflections on Surah Al-Kahf, part one",
            TitleEn = "Reflections on Surah Al-Kahf, part one",
            TitleAr = "تأملات في سورة الكهف — الجزء الأول",
            ThumbnailUrl = _thumb(0),
            DurationSeconds = 2675,
            ChannelId = ch1.Id,
            ChannelName = ch1.Name,
            ChannelNameEn = ch1.NameEn,
            ChannelNameAr = ch1.NameAr,
            Format = "video",
            SizeBytes = 418_200_000,
            Views = 3412,
            UploadedAt = now.AddDays(-31),
            PublishedAt = now.AddDays(-31),
            Visibility = "public",
            HasChapters = true,
            CanRemove = true,
            CaptionLanguages = new[] { "ar", "en" },
            Playlists = new[] { plTafsir },
        };
        var g1Copy = new DuplicateVideoSummary
        {
            Id = "demo-v1-copy",
            Title = "Reflections on Surah Al-Kahf, part one (reupload)",
            TitleEn = "Reflections on Surah Al-Kahf, part one (reupload)",
            TitleAr = "تأملات في سورة الكهف — الجزء الأول (إعادة رفع)",
            ThumbnailUrl = _thumb(0),
            DurationSeconds = 2675,
            ChannelId = ch1.Id,
            ChannelName = ch1.Name,
            ChannelNameEn = ch1.NameEn,
            ChannelNameAr = ch1.NameAr,
            Format = "video",
            SizeBytes = 418_200_000,
            Views = 184,
            UploadedAt = now.AddDays(-12),
            PublishedAt = now.AddDays(-12),
            Visibility = "public",
            HasChapters = false,
            CanRemove = true,
            CaptionLanguages = Array.Empty<string>(),
            Playlists = Array.Empty<DuplicatePlaylistRef>(),
        };
        _groups.Add(new DuplicateGroup
        {
            Id = "dup-g1",
            Revision = "rev-g1-1",
            Confidence = DuplicateConfidence.Exact,
            Signals = new[] { DuplicateSignal.ContentHash },
            SuggestedKeeperId = g1Keep.Id,
            PinnedKeeperId = null,
            Keeper = PreviewOf(g1Keep),
            Channels = new[] { ch1 },
            MemberCount = 2,
            CrossChannel = false,
            CanRemove = true,
            Members = new[] { g1Keep, g1Copy },
            Matches = new[]
            {
                new DuplicateMatch { LeftId = g1Keep.Id, RightId = g1Copy.Id, Confidence = DuplicateConfidence.Exact, Signals = new[] { DuplicateSignal.ContentHash } },
            },
        });

        // Group 2: Likely duplicate (title + duration), includes an unknown SizeBytes (renders as Unavailable)
        var g2Keep = new DuplicateVideoSummary
        {
            Id = "demo-v5",
            Title = "Friday khutbah: patience",
            TitleEn = "Friday khutbah: patience",
            TitleAr = "خطبة الجمعة: الصبر",
            ThumbnailUrl = _thumb(4),
            DurationSeconds = 1688,
            ChannelId = ch1.Id,
            ChannelName = ch1.Name,
            ChannelNameEn = ch1.NameEn,
            ChannelNameAr = ch1.NameAr,
            Format = "video",
            SizeBytes = 296_500_000,
            Views = 7935,
            UploadedAt = now.AddDays(-43),
            PublishedAt = now.AddDays(-43),
            Visibility = "public",
            HasChapters = true,
            CanRemove = true,
            CaptionLanguages = new[] { "ar" },
            Playlists = new[] { plKhutbah },
        };
        var g2Near = new DuplicateVideoSummary
        {
            Id = "demo-v5-alt",
            Title = "Friday khutbah — patience",
            TitleEn = "Friday khutbah — patience",
            TitleAr = "خطبة الجمعة — الصبر",
            ThumbnailUrl = _thumb(4),
            DurationSeconds = 1689,
            ChannelId = ch1.Id,
            ChannelName = ch1.Name,
            ChannelNameEn = ch1.NameEn,
            ChannelNameAr = ch1.NameAr,
            Format = "video",
            SizeBytes = null, // Exercises "Unavailable" metadata rule
            Views = 92,
            UploadedAt = now.AddDays(-20),
            PublishedAt = null,
            Visibility = "unlisted",
            HasChapters = false,
            CanRemove = true,
            CaptionLanguages = Array.Empty<string>(),
            Playlists = Array.Empty<DuplicatePlaylistRef>(),
        };
        _groups.Add(new DuplicateGroup
        {
            Id = "dup-g2",
            Revision = "rev-g2-1",
            Confidence = DuplicateConfidence.Likely,
            Signals = new[] { DuplicateSignal.TitleDuration },
            SuggestedKeeperId = g2Keep.Id,
            PinnedKeeperId = null,
            Keeper = PreviewOf(g2Keep),
            Channels = new[] { ch1 },
            MemberCount = 2,
            CrossChannel = false,
            CanRemove = true,
            Members = new[] { g2Keep, g2Near },
            Matches = new[]
            {
                new DuplicateMatch { LeftId = g2Keep.Id, RightId = g2Near.Id, Confidence = DuplicateConfidence.Likely, Signals = new[] { DuplicateSignal.TitleDuration } },
            },
        });

        // Group 3: Possible duplicate on second managed channel (thumbnail + duration)
        var g3Keep = new DuplicateVideoSummary
        {
            Id = "demo-v7",
            Title = "Stories of the prophets: Yunus",
            TitleEn = "Stories of the prophets: Yunus",
            TitleAr = "قصص الأنبياء: يونس عليه السلام",
            ThumbnailUrl = _thumb(6),
            DurationSeconds = 1462,
            ChannelId = ch2.Id,
            ChannelName = ch2.Name,
            ChannelNameEn = ch2.NameEn,
            ChannelNameAr = ch2.NameAr,
            Format = "video",
            SizeBytes = 212_000_000,
            Views = 2193,
            UploadedAt = now.AddDays(-53),
            PublishedAt = now.AddDays(-53),
            Visibility = "public",
            HasChapters = false,
            CanRemove = true,
            CaptionLanguages = new[] { "ar", "en" },
            Playlists = Array.Empty<DuplicatePlaylistRef>(),
        };
        var g3Poss = new DuplicateVideoSummary
        {
            Id = "demo-v7-cut",
            Title = "Prophet Yunus story (edited audio)",
            TitleEn = "Prophet Yunus story (edited audio)",
            TitleAr = "قصة النبي يونس عليه السلام (صوت معدّل)",
            ThumbnailUrl = _thumb(6),
            DurationSeconds = 1462,
            ChannelId = ch2.Id,
            ChannelName = ch2.Name,
            ChannelNameEn = ch2.NameEn,
            ChannelNameAr = ch2.NameAr,
            Format = "video",
            SizeBytes = 208_400_000,
            Views = 410,
            UploadedAt = now.AddDays(-18),
            PublishedAt = now.AddDays(-18),
            Visibility = "private",
            HasChapters = false,
            CanRemove = true,
            CaptionLanguages = new[] { "ar" },
            Playlists = Array.Empty<DuplicatePlaylistRef>(),
        };
        _groups.Add(new DuplicateGroup
        {
            Id = "dup-g3",
            Revision = "rev-g3-1",
            Confidence = DuplicateConfidence.Possible,
            Signals = new[] { DuplicateSignal.ThumbnailDuration, DuplicateSignal.KeyframeDuration },
            SuggestedKeeperId = g3Keep.Id,
            PinnedKeeperId = null,
            Keeper = PreviewOf(g3Keep),
            Channels = new[] { ch2 },
            MemberCount = 2,
            CrossChannel = false,
            CanRemove = true,
            Members = new[] { g3Keep, g3Poss },
            Matches = new[]
            {
                new DuplicateMatch { LeftId = g3Keep.Id, RightId = g3Poss.Id, Confidence = DuplicateConfidence.Possible, Signals = new[] { DuplicateSignal.ThumbnailDuration, DuplicateSignal.KeyframeDuration } },
            },
        });
    }

    private void SeedTrash(DateTimeOffset now)
    {
        _trash.Add(new DuplicateTrashItem
        {
            Video = new DuplicateVideoSummary
            {
                Id = "demo-trash-1",
                Title = "Fasting rulings for beginners (duplicate)",
                TitleEn = "Fasting rulings for beginners (duplicate)",
                TitleAr = "أحكام الصيام للمبتدئين (نسخة مكرّرة)",
                ThumbnailUrl = _thumb(2),
                DurationSeconds = 1291,
                ChannelId = "demo-c1",
                ChannelName = "Noor Channel",
                ChannelNameEn = "Noor Channel",
                ChannelNameAr = "قناة النور",
                SizeBytes = 194_000_000,
                Views = 54,
                UploadedAt = now.AddDays(-40),
                PublishedAt = now.AddDays(-40),
                Visibility = "public",
                CanRemove = false,
            },
            KeeperId = "demo-v3",
            KeeperTitle = "Fasting rulings for beginners",
            KeeperTitleEn = "Fasting rulings for beginners",
            KeeperTitleAr = "أحكام الصيام للمبتدئين",
            KeeperDeleted = false,
            RemovedAt = now.AddDays(-4),
            RestorableUntil = now.AddDays(26),
            CanRestore = true,
        });
        _trash.Add(new DuplicateTrashItem
        {
            Video = new DuplicateVideoSummary
            {
                Id = "demo-trash-2",
                Title = "Arabic grammar, part 3 (old upload)",
                TitleEn = "Arabic grammar, part 3 (old upload)",
                TitleAr = "النحو العربي، الجزء الثالث (رفع قديم)",
                ThumbnailUrl = _thumb(3),
                DurationSeconds = 2214,
                ChannelId = "demo-c1",
                ChannelName = "Noor Channel",
                ChannelNameEn = "Noor Channel",
                ChannelNameAr = "قناة النور",
                SizeBytes = 310_000_000,
                Views = 18,
                UploadedAt = now.AddDays(-62),
                Visibility = "unlisted",
                CanRemove = false,
            },
            KeeperId = "demo-v4",
            KeeperTitle = null,
            KeeperDeleted = true,
            RemovedAt = now.AddDays(-11),
            RestorableUntil = now.AddDays(19),
            CanRestore = true,
        });
    }

    private void SeedPlaylistEntries(DateTimeOffset now)
    {
        _playlistEntries["channel:demo-p1"] = ("ch-pl-rev-1", new List<DuplicatePlaylistGroup>
        {
            new DuplicatePlaylistGroup
            {
                VideoId = "demo-v1",
                Available = true,
                Video = new DuplicateVideoPreview
                {
                    Id = "demo-v1",
                    Title = "Reflections on Surah Al-Kahf, part one",
                    TitleEn = "Reflections on Surah Al-Kahf, part one",
                    TitleAr = "تأملات في سورة الكهف — الجزء الأول",
                    ThumbnailUrl = _thumb(0),
                    DurationSeconds = 2675,
                },
                SuggestedKeeperEntryId = "ch-e1",
                Entries = new[]
                {
                    new DuplicatePlaylistEntry { Id = "ch-e1", Position = 1, AddedAt = now.AddDays(-25) },
                    new DuplicatePlaylistEntry { Id = "ch-e2", Position = 4, AddedAt = now.AddDays(-6) },
                },
            },
            new DuplicatePlaylistGroup
            {
                VideoId = "demo-v3",
                Available = true,
                Video = new DuplicateVideoPreview
                {
                    Id = "demo-v3",
                    Title = "Fasting rulings for beginners",
                    TitleEn = "Fasting rulings for beginners",
                    TitleAr = "أحكام الصيام للمبتدئين",
                    ThumbnailUrl = _thumb(2),
                    DurationSeconds = 1291,
                },
                SuggestedKeeperEntryId = "ch-e3",
                Entries = new[]
                {
                    new DuplicatePlaylistEntry { Id = "ch-e3", Position = 3, AddedAt = now.AddDays(-18) },
                    new DuplicatePlaylistEntry { Id = "ch-e4", Position = 5, AddedAt = now.AddDays(-2) },
                    new DuplicatePlaylistEntry { Id = "ch-e5", Position = 6, AddedAt = null },
                },
            },
        });
    }

    private static DuplicateVideoPreview PreviewOf(DuplicateVideoSummary v) => new()
    {
        Id = v.Id,
        Title = v.Title,
        TitleEn = v.TitleEn,
        TitleAr = v.TitleAr,
        ThumbnailUrl = v.ThumbnailUrl,
        DurationSeconds = v.DurationSeconds,
    };

    public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (FailNextList)
            {
                FailNextList = false;
                throw new DuplicateApiException("Service unavailable", 503, "service_unavailable");
            }

            IEnumerable<DuplicateGroup> q = _groups;
            if (!string.IsNullOrEmpty(channelId)) q = q.Where(g => g.Channels.Any(c => c.Id == channelId));
            if (confidence.HasValue) q = q.Where(g => g.Confidence == confidence.Value);
            var list = q.OrderBy(g => (int)g.Confidence).ThenBy(g => g.Id, StringComparer.Ordinal).Cast<DuplicateGroupSummary>().ToList();
            return Task.FromResult(new DuplicateGroupsPage
            {
                Items = list,
                NextCursor = null,
                LastScannedAt = _lastScannedAt,
                ActiveJobs = _activeJobs.ToList(),
                CanBulkRemove = CanBulkRemove,
            });
        }
    }

    public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var g = _groups.FirstOrDefault(x => x.Id == groupId)
                ?? throw new DuplicateApiException("Group not found", 404, "not_found");
            return Task.FromResult(g);
        }
    }

    public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var g = _groups.FirstOrDefault(x => x.Id == groupId)
                ?? throw new DuplicateApiException("Group not found", 404, "not_found");
            if (g.Revision != revision) throw new DuplicateApiException("Stale revision", 409, "stale_revision");
            if (g.PinnedKeeperId == keeperId) return Task.FromResult(g);

            g.PinnedKeeperId = keeperId;
            var active = g.Members.FirstOrDefault(m => m.Id == g.ActiveKeeperId) ?? g.Members.First();
            g.Keeper = PreviewOf(active);
            g.Revision = "rev-" + g.Id + "-" + (++_revSeq);
            return Task.FromResult(g);
        }
    }

    public Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var g = _groups.FirstOrDefault(x => x.Id == groupId)
                ?? throw new DuplicateApiException("Group not found", 404, "not_found");
            if (g.Revision != revision) throw new DuplicateApiException("Stale revision", 409, "stale_revision");
            _groups.Remove(g);
            return Task.CompletedTask;
        }
    }

    public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var g = _groups.FirstOrDefault(x => x.Id == groupId)
                ?? throw new DuplicateApiException("Group not found", 404, "not_found");
            if (g.Revision != revision) throw new DuplicateApiException("Stale revision", 409, "stale_revision");

            var now = DemoClock.Now;
            var keeper = g.Members.FirstOrDefault(m => m.Id == keeperId);
            foreach (var id in removeIds)
            {
                var removed = g.Members.FirstOrDefault(m => m.Id == id);
                if (removed == null) continue;
                _trash.Insert(0, new DuplicateTrashItem
                {
                    Video = removed,
                    KeeperId = keeperId,
                    KeeperTitle = keeper?.Title,
                    KeeperTitleEn = keeper?.TitleEn,
                    KeeperTitleAr = keeper?.TitleAr,
                    KeeperDeleted = false,
                    RemovedAt = now,
                    RestorableUntil = now.AddDays(30),
                    CanRestore = true,
                });
            }

            var remaining = g.Members.Where(m => !removeIds.Contains(m.Id)).ToList();
            if (remaining.Count <= 1) _groups.Remove(g);
            else
            {
                g.Members = remaining;
                g.MemberCount = remaining.Count;
                g.Revision = "rev-" + g.Id + "-" + (++_revSeq);
            }

            return Task.FromResult(MakeJob(DuplicateJobKind.Remove, g.Channels.FirstOrDefault()?.Id, g.Id, removeIds.Count));
        }
    }

    public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (ZeroBulkMatch)
            {
                return Task.FromResult(new DuplicateBulkPreview { PreviewId = null, GroupCount = 0, VideoCount = 0, ExpiresAt = null });
            }

            var plan = new List<(DuplicateGroup Group, List<string> RemoveIds)>();
            foreach (var g in _groups)
            {
                if (g.Confidence != DuplicateConfidence.Exact || g.CrossChannel || !g.CanRemove) continue;
                if (!string.IsNullOrEmpty(channelId) && g.Channels.All(c => c.Id != channelId)) continue;
                var rem = g.Members.Where(m => m.Id != g.ActiveKeeperId && m.CanRemove && g.HasDirectMatchToKeeper(m.Id)).Select(m => m.Id).ToList();
                if (rem.Count > 0) plan.Add((g, rem));
            }

            if (plan.Count == 0)
            {
                return Task.FromResult(new DuplicateBulkPreview { PreviewId = null, GroupCount = 0, VideoCount = 0, ExpiresAt = null });
            }

            var id = "demo-preview-" + (++_previewSeq);
            _previews[id] = (channelId, plan);
            return Task.FromResult(new DuplicateBulkPreview
            {
                PreviewId = id,
                GroupCount = plan.Count,
                VideoCount = plan.Sum(p => p.RemoveIds.Count),
                ExpiresAt = DemoClock.Now.AddMinutes(10),
            });
        }
    }

    public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_previews.TryGetValue(previewId, out var found))
                throw new DuplicateApiException("Preview expired", 410, "preview_expired");
            _previews.Remove(previewId);

            var now = DemoClock.Now;
            var total = 0;
            foreach (var (g, rem) in found.Plan)
            {
                var keeper = g.Members.FirstOrDefault(m => m.Id == g.ActiveKeeperId);
                foreach (var id in rem)
                {
                    var removed = g.Members.FirstOrDefault(m => m.Id == id);
                    if (removed == null) continue;
                    total++;
                    _trash.Insert(0, new DuplicateTrashItem
                    {
                        Video = removed,
                        KeeperId = g.ActiveKeeperId,
                        KeeperTitle = keeper?.Title,
                        KeeperTitleEn = keeper?.TitleEn,
                        KeeperTitleAr = keeper?.TitleAr,
                        RemovedAt = now,
                        RestorableUntil = now.AddDays(30),
                        CanRestore = true,
                    });
                }

                _groups.Remove(g);
            }

            return Task.FromResult(MakeJob(DuplicateJobKind.BulkRemove, found.ChannelId, previewId, total));
        }
    }

    public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _lastScannedAt = DemoClock.Now;
            return Task.FromResult(MakeJob(DuplicateJobKind.Scan, channelId, channelId, _groups.Count));
        }
    }

    public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(jobId, out var job)) return Task.FromResult(job);
            throw new DuplicateApiException("Job not found", 404, "not_found");
        }
    }

    public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IEnumerable<DuplicateTrashItem> q = _trash;
            if (!string.IsNullOrEmpty(channelId)) q = q.Where(t => t.Video.ChannelId == channelId);
            return Task.FromResult(new DuplicateTrashPage
            {
                Items = q.OrderByDescending(t => t.RemovedAt).ThenBy(t => t.Video.Id, StringComparer.Ordinal).ToList(),
                NextCursor = null,
                ActiveJobs = _activeJobs.ToList(),
            });
        }
    }

    public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var idx = _trash.FindIndex(t => t.Video.Id == videoId);
            if (idx < 0) throw new DuplicateApiException("Not deleted", 409, "not_deleted");
            var item = _trash[idx];
            _trash.RemoveAt(idx);
            return Task.FromResult(MakeJob(DuplicateJobKind.Restore, item.Video.ChannelId, videoId, 1));
        }
    }

    public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var key = DuplicateWire.Wire(collectionType) + ":" + (collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : collectionId);
            var (rev, groups) = _playlistEntries.TryGetValue(key, out var found) ? found : ("ch-pl-empty", new List<DuplicatePlaylistGroup>());
            return Task.FromResult(new DuplicatePlaylistEntriesPage
            {
                Items = groups.ToList(),
                Revision = rev,
                NextCursor = null,
                ActiveJobs = Array.Empty<DuplicateJob>(),
            });
        }
    }

    public Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var key = DuplicateWire.Wire(collectionType) + ":" + (collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : collectionId);
            if (!_playlistEntries.TryGetValue(key, out var found) || found.Revision != revision)
                throw new DuplicateApiException("Stale revision", 409, "stale_revision");

            var updated = new List<DuplicatePlaylistGroup>();
            foreach (var g in found.Groups)
            {
                var req = groups.FirstOrDefault(x => x.VideoId == g.VideoId);
                if (req == null) { updated.Add(g); continue; }
                var rem = g.Entries.Where(e => !req.RemoveEntryIds.Contains(e.Id)).ToList();
                if (rem.Count > 1)
                {
                    updated.Add(new DuplicatePlaylistGroup
                    {
                        VideoId = g.VideoId,
                        Available = g.Available,
                        Video = g.Video,
                        SuggestedKeeperEntryId = rem[0].Id,
                        Entries = rem,
                    });
                }
            }

            _playlistEntries[key] = ("ch-pl-rev-" + (++_revSeq), updated);
            return Task.FromResult(MakeJob(DuplicateJobKind.PlaylistRemove, null, collectionId, groups.Sum(g => g.RemoveEntryIds.Count)));
        }
    }

    private DuplicateJob MakeJob(DuplicateJobKind kind, string? channelId, string? targetId, int total)
    {
        var now = DemoClock.Now;
        var id = "demo-dup-job-" + (++_jobSeq);
        var job = new DuplicateJob
        {
            Id = id,
            Kind = kind,
            Status = FailJobs ? DuplicateJobStatus.Failed : DuplicateJobStatus.Succeeded,
            ChannelId = channelId,
            TargetId = targetId,
            CreatedAt = now,
            StartedAt = now,
            FinishedAt = now,
            Processed = FailJobs ? 0 : total,
            Total = total,
            Attempt = 1,
            Error = FailJobs ? new DuplicateJobError { Code = "service_unavailable", Message = "Simulated job failure." } : null,
        };
        _jobs[id] = job;
        return job;
    }
}
#endif
