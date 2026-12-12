using System.Text.RegularExpressions;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.App.Tests;

public sealed class PlaylistDuplicatesViewModelTests
{
    private sealed class StubApi : IDuplicatesApi, IViewerLibraryApi
    {
        public UserFeatures Features { get; set; } = new(new[] { UserFeatures.Duplicates });
        public int FeaturesCalls { get; private set; }
        public Func<Task<DuplicatePlaylistEntriesPage>>? OnList;
        public Func<string, IReadOnlyList<DuplicatePlaylistRemoveGroup>, Task<DuplicateJob>>? OnRemove;

        public Task<UserFeatures> GetFeaturesAsync(CancellationToken cancellationToken = default)
        {
            FeaturesCalls++;
            return Task.FromResult(Features);
        }

        public Task<IReadOnlyList<ViewerLibraryCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ViewerLibraryCollection>>(new[]
            {
                new ViewerLibraryCollection { Id = "me", CollectionType = DuplicatePlaylistCollectionType.WatchLater, Title = "Watch later", VideoCount = 3 },
            });

        public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
            OnList != null ? OnList() : Task.FromResult(new DuplicatePlaylistEntriesPage());

        public Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnRemove != null ? OnRemove(revision, groups) : Task.FromResult(new DuplicateJob { Id = "j1", Kind = DuplicateJobKind.PlaylistRemove, Status = DuplicateJobStatus.Succeeded });

        public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DuplicateJob { Id = jobId, Status = DuplicateJobStatus.Succeeded });

        public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static DuplicatePlaylistEntriesPage SamplePage(string revision = "pl-rev-1") => new()
    {
        Revision = revision,
        Items = new[]
        {
            new DuplicatePlaylistGroup
            {
                VideoId = "v1",
                Available = true,
                Video = new DuplicateVideoPreview { Id = "v1", Title = "Video 1" },
                SuggestedKeeperEntryId = "e1",
                Entries = new[]
                {
                    new DuplicatePlaylistEntry { Id = "e1", Position = 1 },
                    new DuplicatePlaylistEntry { Id = "e2", Position = 4 },
                    new DuplicatePlaylistEntry { Id = "e3", Position = 7 },
                },
            },
            new DuplicatePlaylistGroup
            {
                VideoId = "v2",
                Available = false,
                Video = null,
                SuggestedKeeperEntryId = "e4",
                Entries = new[]
                {
                    new DuplicatePlaylistEntry { Id = "e4", Position = 2 },
                    new DuplicatePlaylistEntry { Id = "e5", Position = 5 },
                },
            },
        },
    };

    [Fact]
    public async Task Default_keeps_earliest_entry_and_allows_switching_keeper()
    {
        var api = new StubApi { OnList = () => Task.FromResult(SamplePage()) };
        using var vm = new PlaylistDuplicatesViewModel(api, DuplicatePlaylistCollectionType.WatchLater, "me", "Watch later");
        await vm.LoadAsync();

        Assert.Equal("e1", vm.KeeperOf("v1"));
        Assert.False(vm.IsSelectedForRemoval("v1", "e1"));
        Assert.True(vm.IsSelectedForRemoval("v1", "e2"));
        Assert.True(vm.IsSelectedForRemoval("v1", "e3"));
        Assert.Equal(3, vm.SelectedRemovalCount);

        // Switching keeper to e2 moves removal off e2 and onto e1.
        vm.SetKeeper("v1", "e2");
        Assert.Equal("e2", vm.KeeperOf("v1"));
        Assert.False(vm.IsSelectedForRemoval("v1", "e2"));
        Assert.True(vm.IsSelectedForRemoval("v1", "e1"));
    }

    [Fact]
    public async Task Stale_revision_shows_friendly_error_and_refreshes()
    {
        var loads = 0;
        var api = new StubApi
        {
            OnList = () => Task.FromResult(SamplePage(++loads == 1 ? "rev-1" : "rev-2")),
            OnRemove = (_, _) => throw new DuplicateApiException("Stale", 409, "stale_revision"),
        };
        using var vm = new PlaylistDuplicatesViewModel(api, DuplicatePlaylistCollectionType.Channel, "p1", "Playlist");
        await vm.LoadAsync();

        var ok = await vm.RemoveSelectedAsync();
        Assert.False(ok);
        Assert.Equal("duplicates.error.stale_revision", vm.ErrorKey);
        Assert.Equal("rev-2", vm.Revision);
        Assert.Equal(2, loads);
    }

    [Fact]
    public async Task Feature_off_hides_viewer_library_remove_duplicates_and_rereads_on_feature_off_error()
    {
        var authSession = new DemoAuthSession(waits: false);
        var auth = new AuthViewModel(authSession);
        await auth.SignInAsync();

        var api = new StubApi
        {
            Features = UserFeatures.None,
        };
        using var lib = new ViewerLibraryViewModel(api, api, auth);
        await lib.LoadAsync();
        Assert.False(lib.CanRemoveDuplicates);
        Assert.Null(await lib.OpenCleanupAsync(lib.Collections[0], "Watch later"));

        // Enable feature, open cleanup, then receive 404 feature_off -> rereads entitlements and closes cleanup.
        api.Features = new UserFeatures(new[] { UserFeatures.Duplicates });
        await lib.RefreshFeaturesAsync();
        Assert.True(lib.CanRemoveDuplicates);

        api.OnList = () =>
        {
            api.Features = UserFeatures.None;
            throw new DuplicateApiException("Feature off", 404, "feature_off");
        };
        var before = api.FeaturesCalls;
        await lib.OpenCleanupAsync(lib.Collections[0], "Watch later");
        for (var i = 0; i < 20 && api.FeaturesCalls == before; i++) await Task.Delay(10);
        Assert.True(api.FeaturesCalls > before);
        Assert.False(lib.CanRemoveDuplicates);
        Assert.Null(lib.ActiveCleanup);
    }

    [Fact]
    public async Task Failed_playlist_job_can_be_retried_and_raises_playlist_changed()
    {
        var attempts = 0;
        var changed = 0;
        var api = new StubApi
        {
            OnList = () => Task.FromResult(SamplePage()),
            OnRemove = (_, _) =>
            {
                attempts++;
                return Task.FromResult(new DuplicateJob
                {
                    Id = "pl-j-" + attempts,
                    Kind = DuplicateJobKind.PlaylistRemove,
                    Status = attempts == 1 ? DuplicateJobStatus.Failed : DuplicateJobStatus.Succeeded,
                    Error = attempts == 1 ? new DuplicateJobError { Code = "service_unavailable", Message = "Try later" } : null,
                });
            },
        };
        using var vm = new PlaylistDuplicatesViewModel(api, DuplicatePlaylistCollectionType.Personal, "pl-1", "My playlist");
        vm.PlaylistChanged += (_, _) => changed++;
        await vm.LoadAsync();

        await vm.RemoveSelectedAsync();
        Assert.NotNull(vm.FailedJob);
        Assert.True(vm.CanRetryFailedJob);
        Assert.Equal(0, changed);

        await vm.RetryFailedJobAsync();
        Assert.Equal(2, attempts);
        Assert.Null(vm.FailedJob);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Arabic_duplicate_strings_have_no_latin_letters_or_ascii_digits()
    {
        var ar = new Localizer("ar");
        var keys = ar.Bundle("ar").Where(kv => kv.Key.StartsWith("duplicates.", StringComparison.Ordinal) || kv.Key == "studio.tab.duplicates");
        Assert.NotEmpty(keys);
        foreach (var (key, value) in keys)
        {
            var stripped = Regex.Replace(value, @"\{\d+\}", "");
            Assert.False(Regex.IsMatch(stripped, "[A-Za-z]"), key + ": " + value);
            Assert.False(Regex.IsMatch(stripped, "[0-9]"), key + ": " + value);
            Assert.DoesNotContain("·", stripped);
        }

        // Caption language codes must render in Arabic without Latin words.
        var captions = DuplicateText.CaptionLanguages(ar, new[] { "ar", "en" });
        Assert.False(Regex.IsMatch(captions, "[A-Za-z]"), captions);
        Assert.Contains("العربية", captions);
        Assert.Contains("الإنجليزية", captions);
    }

    [Theory]
    [InlineData(1, "مرئي واحد")]
    [InlineData(2, "مرئيان")]
    [InlineData(3, "٣ مرئيات")]
    [InlineData(11, "١١ مرئيًا")]
    [InlineData(100, "١٠٠ مرئي")]
    public void Arabic_duplicate_video_counts_follow_plural_rules(int count, string expected)
    {
        var ar = new Localizer("ar");
        Assert.Equal(expected, DuplicateText.VideosCount(ar, count));
    }

    [Fact]
    public void Arabic_bulk_and_confirm_counts_follow_plural_and_agreement_rules()
    {
        var ar = new Localizer("ar");
        Assert.Equal(
            "سيُنقل مرئي مكرّر واحد ضمن مجموعة مطابقة واحدة إلى سلة المحذوفات، مع الاحتفاظ بالمرئي المقترح أو المثبّت.",
            DuplicateText.BulkSummary(ar, new DuplicateBulkPreview { GroupCount = 1, VideoCount = 1 }));
        Assert.Equal(
            "سيُنقل مرئيان مكرّران ضمن مجموعة مطابقة واحدة إلى سلة المحذوفات، مع الاحتفاظ بالمرئي المقترح أو المثبّت.",
            DuplicateText.BulkSummary(ar, new DuplicateBulkPreview { GroupCount = 1, VideoCount = 2 }));
        Assert.Equal(
            "ستُنقل ٣ مرئيات مكرّرة ضمن مجموعتين مطابقتين إلى سلة المحذوفات، مع الاحتفاظ بمرئي واحد مقترح أو مثبّت في كل مجموعة.",
            DuplicateText.BulkSummary(ar, new DuplicateBulkPreview { GroupCount = 2, VideoCount = 3 }));
        Assert.Equal(
            "سيُنقل ١١ مرئيًا مكرّرًا ضمن ٣ مجموعات مطابقة إلى سلة المحذوفات، مع الاحتفاظ بمرئي واحد مقترح أو مثبّت في كل مجموعة.",
            DuplicateText.BulkSummary(ar, new DuplicateBulkPreview { GroupCount = 3, VideoCount = 11 }));
        Assert.Equal(
            "سيُنقل ١٠٠ مرئي مكرّر ضمن ١٠٠ مجموعة مطابقة إلى سلة المحذوفات، مع الاحتفاظ بمرئي واحد مقترح أو مثبّت في كل مجموعة.",
            DuplicateText.BulkSummary(ar, new DuplicateBulkPreview { GroupCount = 100, VideoCount = 100 }));

        Assert.Equal("نقل مرئي واحد إلى سلة المحذوفات؟", DuplicateText.RemoveConfirmHeading(ar, 1));
        Assert.Equal("نقل مرئيين إلى سلة المحذوفات؟", DuplicateText.RemoveConfirmHeading(ar, 2));
        Assert.Equal("نقل ٣ مرئيات إلى سلة المحذوفات؟", DuplicateText.RemoveConfirmHeading(ar, 3));
        Assert.Equal("نقل ١١ مرئيًا إلى سلة المحذوفات؟", DuplicateText.RemoveConfirmHeading(ar, 11));
        Assert.Equal("نقل ١٠٠ مرئي إلى سلة المحذوفات؟", DuplicateText.RemoveConfirmHeading(ar, 100));

        Assert.Equal("إزالة تكرار واحد؟", DuplicateText.PlaylistRemoveConfirmHeading(ar, 1));
        Assert.Equal("إزالة تكرارين؟", DuplicateText.PlaylistRemoveConfirmHeading(ar, 2));
        Assert.Equal("إزالة ٣ تكرارات؟", DuplicateText.PlaylistRemoveConfirmHeading(ar, 3));
        Assert.Equal("إزالة ١١ تكرارًا؟", DuplicateText.PlaylistRemoveConfirmHeading(ar, 11));
        Assert.Equal("إزالة ١٠٠ تكرار؟", DuplicateText.PlaylistRemoveConfirmHeading(ar, 100));

        // Grammatical feminine agreement on confirmation expiry.
        Assert.StartsWith("تنتهي صلاحية هذا التأكيد", ar["duplicates.bulk.expires"]);
    }

    [Fact]
    public void Arabic_group_reason_line_joins_flat_with_arabic_comma_space_and_no_nested_isolates()
    {
        var ar = new Localizer("ar");
        var group = new DuplicateGroupSummary
        {
            Id = "g3",
            MemberCount = 2,
            Confidence = DuplicateConfidence.Possible,
            Channels = new[]
            {
                new DuplicateChannelRef { Id = "c2", Name = "Masjid Media Team", NameEn = "Masjid Media Team", NameAr = "فريق إعلام المسجد" },
            },
            Signals = new[] { DuplicateSignal.ThumbnailDuration, DuplicateSignal.KeyframeDuration },
        };

        var line = DuplicateText.GroupMeta(ar, group);
        var plain = line.Replace("\u2068", "").Replace("\u2069", "");

        Assert.Equal("مرئيان، فريق إعلام المسجد، تطابق الصورة المصغّرة والمدة، تطابق اللقطات والمدة", plain);
        Assert.DoesNotContain(" ،", line, StringComparison.Ordinal);
        Assert.DoesNotContain(" ،", plain, StringComparison.Ordinal);
        Assert.DoesNotContain(",", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2068\u2068", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2069\u2069", line, StringComparison.Ordinal);

        var reasons = DuplicateText.SignalsSummary(ar, group.Signals);
        var reasonsPlain = reasons.Replace("\u2068", "").Replace("\u2069", "");
        Assert.Equal("تطابق الصورة المصغّرة والمدة، تطابق اللقطات والمدة", reasonsPlain);
        Assert.DoesNotContain(" ،", reasons, StringComparison.Ordinal);
        Assert.DoesNotContain(",", reasons, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Job_poller_delegates_to_core_poller_and_action_key_source_when_implemented()
    {
        var coreApi = new CoreCapableStubApi();
        Assert.Equal("core-key-1", DuplicateActionKeys.NewKey(coreApi));

        var updates = new List<DuplicateJobStatus>();
        var initial = new DuplicateJob { Id = "j-core", Kind = DuplicateJobKind.Scan, Status = DuplicateJobStatus.Queued };
        var final = await DuplicateJobPoller.PollUntilTerminalAsync(coreApi, initial, j => updates.Add(j.Status));

        Assert.Equal(1, coreApi.CorePollerCalls);
        Assert.Equal(0, coreApi.GetJobCalls);
        Assert.Equal(DuplicateJobStatus.Succeeded, final.Status);
        Assert.Equal(new[] { DuplicateJobStatus.Succeeded }, updates);
    }

    private sealed class CoreCapableStubApi : IDuplicatesApi, ICoreDuplicateJobPoller, ICoreDuplicateActionKeySource
    {
        public int CorePollerCalls { get; private set; }
        public int GetJobCalls { get; private set; }

        public string NewActionKey() => "core-key-1";

        public Task<DuplicateJob> PollJobAsync(DuplicateJob initial, CancellationToken cancellationToken = default)
        {
            CorePollerCalls++;
            return Task.FromResult(new DuplicateJob
            {
                Id = initial.Id,
                Kind = initial.Kind,
                Status = DuplicateJobStatus.Succeeded,
                Processed = 2,
                Total = 2,
            });
        }

        public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
        {
            GetJobCalls++;
            throw new NotImplementedException();
        }

        public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
