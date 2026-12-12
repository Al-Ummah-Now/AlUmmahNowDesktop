using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// Fail-closed viewer library stub used until AlUmmahNowCore #95 releases its native viewer library &amp; duplicates client.
    /// Never makes raw HTTP calls bypassing Core.
    /// </summary>
    public sealed class FailClosedViewerLibraryApi : IViewerLibraryApi, IDuplicatesApi
    {
        public static readonly FailClosedViewerLibraryApi Instance = new FailClosedViewerLibraryApi();

        public Task<UserFeatures> GetFeaturesAsync(CancellationToken cancellationToken = default) => Task.FromResult(UserFeatures.None);
        public Task<IReadOnlyList<ViewerLibraryCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ViewerLibraryCollection>>(Array.Empty<ViewerLibraryCollection>());

        private static Task<T> Off<T>() =>
            Task.FromException<T>(new DuplicateApiException("Duplicates feature is off", 404, "feature_off"));

        public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => Off<DuplicateGroupsPage>();
        public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default) => Off<DuplicateGroup>();
        public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateGroup>();
        public Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default) => Off<bool>();
        public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateJob>();
        public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateBulkPreview>();
        public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateJob>();
        public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateJob>();
        public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default) => Off<DuplicateJob>();
        public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => Off<DuplicateTrashPage>();
        public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateJob>();
        public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => Off<DuplicatePlaylistEntriesPage>();
        public Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default) => Off<DuplicateJob>();
    }

#if DEMO_HOOKS
    /// <summary>
    /// Demo/fixture Viewer library (Watch later + personal playlists) with repeated entries for review frames and tests.
    /// </summary>
    public sealed class DemoViewerLibraryApi : IViewerLibraryApi, IDuplicatesApi
    {
        private readonly object _gate = new();
        private readonly bool _featureOn;
        private readonly string? _thumbs;
        private readonly string _language;
        private readonly Dictionary<string, (string Revision, List<DuplicatePlaylistGroup> Groups)> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DuplicateJob> _jobs = new(StringComparer.Ordinal);
        private int _rev = 1;
        private int _jobSeq = 1;

        public DemoViewerLibraryApi(string? thumbs, string language, bool featureOn = true)
        {
            _thumbs = thumbs;
            _language = language;
            _featureOn = featureOn;

            var now = DemoClock.Now;
            _entries["watch_later:me"] = ("wl-rev-1", new List<DuplicatePlaylistGroup>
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
                        ThumbnailUrl = Thumb(0),
                        DurationSeconds = 2675,
                    },
                    SuggestedKeeperEntryId = "wl-e1",
                    Entries = new[]
                    {
                        new DuplicatePlaylistEntry { Id = "wl-e1", Position = 1, AddedAt = now.AddDays(-12) },
                        new DuplicatePlaylistEntry { Id = "wl-e2", Position = 4, AddedAt = now.AddDays(-3) },
                        new DuplicatePlaylistEntry { Id = "wl-e3", Position = 7, AddedAt = now.AddDays(-1) },
                    },
                },
                new DuplicatePlaylistGroup
                {
                    VideoId = "demo-v5",
                    Available = false,
                    Video = null,
                    SuggestedKeeperEntryId = "wl-e4",
                    Entries = new[]
                    {
                        new DuplicatePlaylistEntry { Id = "wl-e4", Position = 2, AddedAt = now.AddDays(-9) },
                        new DuplicatePlaylistEntry { Id = "wl-e5", Position = 6, AddedAt = null },
                    },
                },
            });

            _entries["personal:pl-ramadan"] = ("pl-rev-1", new List<DuplicatePlaylistGroup>
            {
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
                        ThumbnailUrl = Thumb(2),
                        DurationSeconds = 1291,
                    },
                    SuggestedKeeperEntryId = "pl-e1",
                    Entries = new[]
                    {
                        new DuplicatePlaylistEntry { Id = "pl-e1", Position = 2, AddedAt = now.AddDays(-20) },
                        new DuplicatePlaylistEntry { Id = "pl-e2", Position = 5, AddedAt = now.AddDays(-5) },
                    },
                },
            });

            _entries["personal:pl-seerah"] = ("pl-seerah-rev-1", new List<DuplicatePlaylistGroup>());
        }

        private string? Thumb(int index)
        {
            if (string.IsNullOrEmpty(_thumbs)) return null;
            var localized = Path.Combine(_thumbs!, "thumb-" + (index + 1) + "." + _language + ".jpg");
            var english = Path.Combine(_thumbs!, "thumb-" + (index + 1) + ".jpg");
            var path = _language != "en" && File.Exists(localized) ? localized : english;
            return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
        }

        public Task<UserFeatures> GetFeaturesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_featureOn ? new UserFeatures(new[] { UserFeatures.Duplicates }) : UserFeatures.None);

        public Task<IReadOnlyList<ViewerLibraryCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                var wlCount = 7 - (3 - CountEntries("watch_later:me", "demo-v1")) - (2 - CountEntries("watch_later:me", "demo-v5"));
                var ramadanCount = 5 - (2 - CountEntries("personal:pl-ramadan", "demo-v3"));
                IReadOnlyList<ViewerLibraryCollection> list = new[]
                {
                    new ViewerLibraryCollection
                    {
                        Id = "me",
                        CollectionType = DuplicatePlaylistCollectionType.WatchLater,
                        Title = "Watch later",
                        TitleEn = "Watch later",
                        TitleAr = "المشاهدة لاحقًا",
                        VideoCount = Math.Max(0, wlCount),
                        ThumbnailUrl = Thumb(0),
                    },
                    new ViewerLibraryCollection
                    {
                        Id = "pl-ramadan",
                        CollectionType = DuplicatePlaylistCollectionType.Personal,
                        Title = "Ramadan reflections",
                        TitleEn = "Ramadan reflections",
                        TitleAr = "تأملات رمضانية",
                        VideoCount = Math.Max(0, ramadanCount),
                        ThumbnailUrl = Thumb(2),
                    },
                    new ViewerLibraryCollection
                    {
                        Id = "pl-seerah",
                        CollectionType = DuplicatePlaylistCollectionType.Personal,
                        Title = "Seerah series",
                        TitleEn = "Seerah series",
                        TitleAr = "سلسلة السيرة",
                        VideoCount = 4,
                        ThumbnailUrl = Thumb(1),
                    },
                };
                return Task.FromResult(list);
            }
        }

        private int CountEntries(string key, string videoId) =>
            _entries.TryGetValue(key, out var state)
                ? state.Groups.FirstOrDefault(g => g.VideoId == videoId)?.Entries.Count ?? 1
                : 1;

        public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
        {
            if (!_featureOn) throw new DuplicateApiException("Duplicates feature is off", 404, "feature_off");
            lock (_gate)
            {
                var key = DuplicateWire.Wire(collectionType) + ":" + (collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : collectionId);
                var (rev, groups) = _entries.TryGetValue(key, out var found) ? found : ("rev-empty", new List<DuplicatePlaylistGroup>());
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
            if (!_featureOn) throw new DuplicateApiException("Duplicates feature is off", 404, "feature_off");
            lock (_gate)
            {
                var key = DuplicateWire.Wire(collectionType) + ":" + (collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : collectionId);
                if (!_entries.TryGetValue(key, out var state) || state.Revision != revision)
                    throw new DuplicateApiException("Revision changed", 409, "stale_revision");

                var updated = new List<DuplicatePlaylistGroup>();
                foreach (var g in state.Groups)
                {
                    var req = groups.FirstOrDefault(x => x.VideoId == g.VideoId);
                    if (req == null)
                    {
                        updated.Add(g);
                        continue;
                    }

                    var remaining = g.Entries.Where(e => !req.RemoveEntryIds.Contains(e.Id)).ToList();
                    if (remaining.Count > 1)
                    {
                        updated.Add(new DuplicatePlaylistGroup
                        {
                            VideoId = g.VideoId,
                            Available = g.Available,
                            Video = g.Video,
                            SuggestedKeeperEntryId = remaining[0].Id,
                            Entries = remaining,
                        });
                    }
                }

                _entries[key] = ("rev-" + (++_rev), updated);
                var jobId = "vl-job-" + (++_jobSeq);
                var job = new DuplicateJob
                {
                    Id = jobId,
                    Kind = DuplicateJobKind.PlaylistRemove,
                    Status = DuplicateJobStatus.Succeeded,
                    TargetId = collectionId,
                    CreatedAt = DemoClock.Now,
                    StartedAt = DemoClock.Now,
                    FinishedAt = DemoClock.Now,
                    Processed = groups.Sum(g => g.RemoveEntryIds.Count),
                    Total = groups.Sum(g => g.RemoveEntryIds.Count),
                    Attempt = 1,
                };
                _jobs[jobId] = job;
                return Task.FromResult(job);
            }
        }

        public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_jobs.TryGetValue(jobId, out var j)) return Task.FromResult(j);
                throw new DuplicateApiException("Job not found", 404, "not_found");
            }
        }

        private static Task<T> Unsupported<T>() => Task.FromException<T>(new DuplicateApiException("Studio route not available in viewer demo", 403, "forbidden"));
        public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => Unsupported<DuplicateGroupsPage>();
        public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default) => Unsupported<DuplicateGroup>();
        public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<DuplicateGroup>();
        public Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<bool>();
        public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<DuplicateJob>();
        public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<DuplicateBulkPreview>();
        public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<DuplicateJob>();
        public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<DuplicateJob>();
        public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => Unsupported<DuplicateTrashPage>();
        public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default) => Unsupported<DuplicateJob>();
    }
#endif
}
