using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Duplicates;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class DuplicatesViewModelTests
{
    private sealed class FakeFeaturesApi : IFeaturesApi
    {
        public UserFeatures Current { get; set; } = new(new[] { UserFeatures.StudioDuplicates, UserFeatures.Duplicates });
        public int Calls { get; private set; }
        public Task<UserFeatures> MyFeaturesAsync(string? channelId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Current);
        }
    }

    private sealed class StubDuplicatesApi : IDuplicatesApi
    {
        public Func<string?, DuplicateConfidence?, string?, int, Task<DuplicateGroupsPage>>? OnListGroups { get; set; }
        public Func<string, Task<DuplicateGroup>>? OnGetGroup { get; set; }
        public Func<string, string, string?, string, Task<DuplicateGroup>>? OnKeep { get; set; }
        public Func<string, string, string, Task>? OnDismiss { get; set; }
        public Func<string, string, string, IReadOnlyList<string>, string, Task<DuplicateJob>>? OnRemoveGroup { get; set; }
        public Func<string?, string, Task<DuplicateBulkPreview>>? OnPreviewBulk { get; set; }
        public Func<string, string, Task<DuplicateJob>>? OnStartBulk { get; set; }
        public Func<string?, string, Task<DuplicateJob>>? OnStartScan { get; set; }
        public Func<string, Task<DuplicateJob>>? OnGetJob { get; set; }
        public Func<string?, string?, int, Task<DuplicateTrashPage>>? OnListTrash { get; set; }
        public Func<string, string, Task<DuplicateJob>>? OnRestoreTrash { get; set; }
        public Func<DuplicatePlaylistCollectionType, string, string?, int, Task<DuplicatePlaylistEntriesPage>>? OnListPlaylistEntries { get; set; }
        public Func<DuplicatePlaylistCollectionType, string, string, IReadOnlyList<DuplicatePlaylistRemoveGroup>, string, Task<DuplicateJob>>? OnRemovePlaylistEntries { get; set; }

        public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
            OnListGroups != null ? OnListGroups(channelId, confidence, cursor, limit) : Task.FromResult(new DuplicateGroupsPage());
        public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default) =>
            OnGetGroup != null ? OnGetGroup(groupId) : Task.FromResult(new DuplicateGroup { Id = groupId });
        public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnKeep != null ? OnKeep(groupId, revision, keeperId, idempotencyKey) : Task.FromResult(new DuplicateGroup { Id = groupId });
        public Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnDismiss != null ? OnDismiss(groupId, revision, idempotencyKey) : Task.CompletedTask;
        public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnRemoveGroup != null ? OnRemoveGroup(groupId, revision, keeperId, removeIds, idempotencyKey) : Task.FromResult(new DuplicateJob { Id = "j1", Status = DuplicateJobStatus.Succeeded });
        public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnPreviewBulk != null ? OnPreviewBulk(channelId, idempotencyKey) : Task.FromResult(new DuplicateBulkPreview());
        public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnStartBulk != null ? OnStartBulk(previewId, idempotencyKey) : Task.FromResult(new DuplicateJob { Id = "j1", Status = DuplicateJobStatus.Succeeded });
        public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnStartScan != null ? OnStartScan(channelId, idempotencyKey) : Task.FromResult(new DuplicateJob { Id = "j1", Kind = DuplicateJobKind.Scan, Status = DuplicateJobStatus.Succeeded });
        public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            OnGetJob != null ? OnGetJob(jobId) : Task.FromResult(new DuplicateJob { Id = jobId, Status = DuplicateJobStatus.Succeeded });
        public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
            OnListTrash != null ? OnListTrash(channelId, cursor, limit) : Task.FromResult(new DuplicateTrashPage());
        public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnRestoreTrash != null ? OnRestoreTrash(videoId, idempotencyKey) : Task.FromResult(new DuplicateJob { Id = "j1", Kind = DuplicateJobKind.Restore, Status = DuplicateJobStatus.Succeeded });
        public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
            OnListPlaylistEntries != null ? OnListPlaylistEntries(collectionType, collectionId, cursor, limit) : Task.FromResult(new DuplicatePlaylistEntriesPage());
        public Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default) =>
            OnRemovePlaylistEntries != null ? OnRemovePlaylistEntries(collectionType, collectionId, revision, groups, idempotencyKey) : Task.FromResult(new DuplicateJob { Id = "j1", Kind = DuplicateJobKind.PlaylistRemove, Status = DuplicateJobStatus.Succeeded });
    }

    private static async Task<(StudioShellViewModel Shell, FakeFeaturesApi Features, StudioPages Pages)> CreateShellAsync(bool featureOn = true)
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        accounts.ActiveId = "u1";

        var transport = new FakeTransport();
        transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", handle = "noor", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u2", name = "Moderators", isMain = false, role = "moderator", capabilities = new[] { "comment.moderate", "live.moderate" } },
            },
        });
        transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });

        var features = new FakeFeaturesApi { Current = featureOn ? new UserFeatures(new[] { UserFeatures.StudioDuplicates }) : UserFeatures.None };
        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(accounts, api, features);
        var analytics = new AnalyticsViewModel(shell, api);
        var pages = new StudioPages(shell, analytics, StudioPages.Duplicates);
        await shell.InitializeAsync();
        return (shell, features, pages);
    }

    private static DuplicateGroup SampleGroup(string revision = "rev-1", string? pinned = null)
    {
        var m1 = new DuplicateVideoSummary { Id = "v1", Title = "Video 1", ChannelId = "c1", CanRemove = true };
        var m2 = new DuplicateVideoSummary { Id = "v2", Title = "Video 2", ChannelId = "c1", CanRemove = true };
        var m3 = new DuplicateVideoSummary { Id = "v3", Title = "Video 3 (no direct match to v1)", ChannelId = "c1", CanRemove = true };
        var m4 = new DuplicateVideoSummary { Id = "v4", Title = "Video 4 (cannot remove)", ChannelId = "c1", CanRemove = false };
        return new DuplicateGroup
        {
            Id = "g1",
            Revision = revision,
            Confidence = DuplicateConfidence.Exact,
            Signals = new[] { DuplicateSignal.ContentHash },
            SuggestedKeeperId = "v1",
            PinnedKeeperId = pinned,
            Keeper = new DuplicateVideoPreview { Id = pinned ?? "v1", Title = "Video 1" },
            Channels = new[] { new DuplicateChannelRef { Id = "c1", Name = "Noor Channel" } },
            MemberCount = 4,
            CrossChannel = false,
            CanRemove = true,
            Members = new[] { m1, m2, m3, m4 },
            Matches = new[]
            {
                new DuplicateMatch { LeftId = "v1", RightId = "v2", Confidence = DuplicateConfidence.Exact, Signals = new[] { DuplicateSignal.ContentHash } },
                new DuplicateMatch { LeftId = "v2", RightId = "v3", Confidence = DuplicateConfidence.Likely, Signals = new[] { DuplicateSignal.TitleDuration } },
                new DuplicateMatch { LeftId = "v1", RightId = "v4", Confidence = DuplicateConfidence.Exact, Signals = new[] { DuplicateSignal.ContentHash } },
            },
        };
    }

    [Fact]
    public async Task Feature_off_hides_studio_duplicates_page_and_playlist_find_duplicates()
    {
        var (shell, _, pages) = await CreateShellAsync(featureOn: false);
        Assert.False(pages.IsVisible(StudioPages.Duplicates));
        Assert.NotEqual(StudioPages.Duplicates, pages.Current);

        var playlistsApi = new DemoStudioPlaylists();
        var dupApi = new DemoDuplicatesApi();
        var editor = new PlaylistEditorViewModel(shell, playlistsApi, new StudioApiClient(new FakeTransport()), "c1",
            new StudioPlaylistInfo { Id = "demo-p1", Title = "Quran tafsir" }, duplicatesApi: dupApi);
        Assert.False(editor.CanFindDuplicates);
    }

    [Fact]
    public async Task Feature_on_shows_studio_duplicates_for_owner_and_hides_for_moderator()
    {
        var (shell, _, pages) = await CreateShellAsync(featureOn: true);
        Assert.True(pages.IsVisible(StudioPages.Duplicates));

        var playlistsApi = new DemoStudioPlaylists();
        var dupApi = new DemoDuplicatesApi();
        var editor = new PlaylistEditorViewModel(shell, playlistsApi, new StudioApiClient(new FakeTransport()), "c1",
            new StudioPlaylistInfo { Id = "demo-p1", Title = "Quran tafsir" }, duplicatesApi: dupApi);
        Assert.True(editor.CanFindDuplicates);

        // Switch to moderator channel: no video.view_private => hidden.
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.False(pages.IsVisible(StudioPages.Duplicates));
    }

    [Fact]
    public async Task Selection_enforces_keeper_direct_match_and_canRemove_rules()
    {
        var (shell, _, _) = await CreateShellAsync(featureOn: true);
        var group = SampleGroup();
        var api = new StubDuplicatesApi
        {
            OnListGroups = (_, _, _, _) => Task.FromResult(new DuplicateGroupsPage { Items = new[] { group } }),
            OnGetGroup = _ => Task.FromResult(group),
        };
        using var vm = new DuplicatesViewModel(shell, api);
        await vm.OpenGroupAsync("g1");

        // Keeper cannot be selected; v3 has no direct match to v1; v4 has CanRemove = false.
        Assert.False(vm.CanSelectForRemoval("v1"));
        Assert.True(vm.CanSelectForRemoval("v2"));
        Assert.False(vm.CanSelectForRemoval("v3"));
        Assert.False(vm.CanSelectForRemoval("v4"));

        vm.ToggleRemoveSelection("v1");
        vm.ToggleRemoveSelection("v3");
        vm.ToggleRemoveSelection("v4");
        Assert.Empty(vm.SelectedRemoveIds);
        Assert.False(vm.CanRemoveSelected);

        vm.ToggleRemoveSelection("v2");
        Assert.Single(vm.SelectedRemoveIds);
        Assert.True(vm.CanRemoveSelected);
    }

    [Fact]
    public async Task Keeper_pin_advances_revision_and_revalidates_selection()
    {
        var (shell, _, _) = await CreateShellAsync(featureOn: true);
        var initial = SampleGroup("rev-1", pinned: null);
        var pinned = SampleGroup("rev-2", pinned: "v2");
        var cleared = SampleGroup("rev-3", pinned: null);

        var api = new StubDuplicatesApi
        {
            OnGetGroup = _ => Task.FromResult(initial),
            OnKeep = (_, rev, keeper, _) =>
            {
                if (rev == "rev-1" && keeper == "v2") return Task.FromResult(pinned);
                if (rev == "rev-2" && keeper == null) return Task.FromResult(cleared);
                throw new DuplicateApiException("unexpected", 400, "invalid_request");
            },
        };
        using var vm = new DuplicatesViewModel(shell, api);
        await vm.OpenGroupAsync("g1");
        vm.ToggleRemoveSelection("v2");
        Assert.Contains("v2", vm.SelectedRemoveIds);

        // Pinning v2 removes it from SelectedRemoveIds and now v1 & v3 directly match v2.
        await vm.KeepAsync("v2");
        Assert.Equal("rev-2", vm.SelectedGroup!.Revision);
        Assert.Equal("v2", vm.SelectedGroup.PinnedKeeperId);
        Assert.DoesNotContain("v2", vm.SelectedRemoveIds);
        Assert.True(vm.CanSelectForRemoval("v1"));
        Assert.True(vm.CanSelectForRemoval("v3"));

        await vm.ClearPinAsync();
        Assert.Equal("rev-3", vm.SelectedGroup!.Revision);
        Assert.Null(vm.SelectedGroup.PinnedKeeperId);
    }

    [Fact]
    public async Task Stale_revision_shows_friendly_error_and_refreshes_group()
    {
        var (shell, _, _) = await CreateShellAsync(featureOn: true);
        var rev1 = SampleGroup("rev-1");
        var rev2 = SampleGroup("rev-2");
        var getCalls = 0;

        var api = new StubDuplicatesApi
        {
            OnGetGroup = _ => Task.FromResult(++getCalls == 1 ? rev1 : rev2),
            OnKeep = (_, _, _, _) => throw new DuplicateApiException("Stale revision", 409, "stale_revision"),
        };
        using var vm = new DuplicatesViewModel(shell, api);
        await vm.OpenGroupAsync("g1");
        await vm.KeepAsync("v2");

        Assert.Equal("duplicates.error.stale_revision", vm.ErrorKey);
        Assert.Equal("rev-2", vm.SelectedGroup!.Revision);
        Assert.Equal(2, getCalls);
    }

    [Fact]
    public async Task Bulk_preview_zero_match_disables_confirm()
    {
        var (shell, _, _) = await CreateShellAsync(featureOn: true);
        var api = new StubDuplicatesApi
        {
            OnListGroups = (_, _, _, _) => Task.FromResult(new DuplicateGroupsPage { CanBulkRemove = true }),
            OnPreviewBulk = (_, _) => Task.FromResult(new DuplicateBulkPreview
            {
                PreviewId = null,
                GroupCount = 0,
                VideoCount = 0,
                ExpiresAt = null,
            }),
        };
        using var vm = new DuplicatesViewModel(shell, api);
        await vm.LoadGroupsAsync();
        await vm.OpenBulkPreviewAsync();

        Assert.True(vm.IsBulkPreviewOpen);
        Assert.NotNull(vm.BulkPreview);
        Assert.False(vm.BulkPreview!.HasMatches);
        Assert.False(vm.CanConfirmBulkRemove);
        Assert.False(await vm.ConfirmBulkRemoveAsync());
    }

    [Fact]
    public async Task Bulk_confirm_handles_preview_expired_and_polls_job_until_terminal()
    {
        var (shell, _, _) = await CreateShellAsync(featureOn: true);
        var pollCount = 0;
        var delays = new List<TimeSpan>();
        var listCalls = 0;

        var api = new StubDuplicatesApi
        {
            OnListGroups = (_, _, _, _) =>
            {
                listCalls++;
                return Task.FromResult(new DuplicateGroupsPage { CanBulkRemove = true });
            },
            OnPreviewBulk = (_, _) => Task.FromResult(new DuplicateBulkPreview
            {
                PreviewId = "prev-1",
                GroupCount = 2,
                VideoCount = 3,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            }),
            OnStartBulk = (_, _) => Task.FromResult(new DuplicateJob { Id = "job-b1", Kind = DuplicateJobKind.BulkRemove, Status = DuplicateJobStatus.Queued }),
            OnGetJob = _ =>
            {
                pollCount++;
                var status = pollCount < 2 ? DuplicateJobStatus.Running : DuplicateJobStatus.Succeeded;
                return Task.FromResult(new DuplicateJob { Id = "job-b1", Kind = DuplicateJobKind.BulkRemove, Status = status, Processed = pollCount, Total = 3 });
            },
        };

        using var vm = new DuplicatesViewModel(shell, api, delay: (d, _) => { delays.Add(d); return Task.CompletedTask; }, jitter: () => 0.5);
        await vm.LoadGroupsAsync();
        await vm.OpenBulkPreviewAsync();
        Assert.True(vm.CanConfirmBulkRemove);

        var ok = await vm.ConfirmBulkRemoveAsync();
        Assert.True(ok);
        for (var i = 0; i < 20 && vm.HasActiveJobs; i++) await Task.Delay(10);

        Assert.Equal(2, pollCount);
        Assert.Equal(2, delays.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), delays[0]);
        Assert.Equal(TimeSpan.FromSeconds(4), delays[1]);
        Assert.True(listCalls >= 2);
    }

    [Fact]
    public async Task Failed_scan_job_supports_retry_and_feature_off_refreshes_entitlements()
    {
        var (shell, features, _) = await CreateShellAsync(featureOn: true);
        var scans = 0;
        var api = new StubDuplicatesApi
        {
            OnStartScan = (_, _) =>
            {
                scans++;
                if (scans == 1)
                {
                    return Task.FromResult(new DuplicateJob
                    {
                        Id = "scan-1",
                        Kind = DuplicateJobKind.Scan,
                        Status = DuplicateJobStatus.Failed,
                        Error = new DuplicateJobError { Code = "service_unavailable", Message = "Down" },
                    });
                }

                return Task.FromResult(new DuplicateJob { Id = "scan-2", Kind = DuplicateJobKind.Scan, Status = DuplicateJobStatus.Succeeded });
            },
            OnListTrash = (_, _, _) => throw new DuplicateApiException("Off", 404, "feature_off"),
        };

        using var vm = new DuplicatesViewModel(shell, api, delay: (_, _) => Task.CompletedTask);
        await vm.StartScanAsync();
        Assert.NotNull(vm.FailedJob);
        Assert.True(vm.CanRetryFailedJob);

        await vm.RetryFailedJobAsync();
        Assert.Equal(2, scans);
        Assert.Null(vm.FailedJob);

        var beforeCalls = features.Calls;
        features.Current = UserFeatures.None;
        await vm.LoadTrashAsync();
        for (var i = 0; i < 20 && features.Calls == beforeCalls; i++) await Task.Delay(10);
        Assert.True(features.Calls > beforeCalls);
        Assert.False(vm.IsFeatureEnabled);
    }

    [Fact]
    public void Job_poller_exponential_backoff_caps_at_30_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), DuplicateJobPoller.NextDelay(0, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(4), DuplicateJobPoller.NextDelay(1, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(8), DuplicateJobPoller.NextDelay(2, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(30), DuplicateJobPoller.NextDelay(10, 0.5));
        Assert.True(DuplicateJobPoller.NextDelay(10, 1.0) <= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Transport_client_omits_channelId_header_and_sends_locale_and_idempotency_key()
    {
        var transport = new FakeTransport();
        ApiRequest? capturedGet = null;
        ApiRequest? capturedPost = null;
        transport.Responses["GET /api/v1/duplicates/groups"] = r =>
        {
            capturedGet = r;
            return """{"success":true,"data":{"items":[],"nextCursor":null,"lastScannedAt":null,"activeJobs":[],"canBulkRemove":false}}""";
        };
        transport.Responses["POST /api/v1/duplicates/scans"] = r =>
        {
            capturedPost = r;
            return """{"success":true,"data":{"id":"j1","kind":"scan","status":"queued","channelId":null,"targetId":null,"createdAt":"2026-12-12T00:00:00Z","startedAt":null,"finishedAt":null,"processed":0,"total":null,"attempt":1,"error":null}}""";
        };

        var client = new DuplicatesTransportClient(transport, () => "ar");
        await client.ListGroupsAsync(channelId: "c1", confidence: DuplicateConfidence.Exact, limit: 25);
        await client.StartScanAsync("c1", "idem-123");

        Assert.NotNull(capturedGet);
        Assert.False(capturedGet!.Headers.ContainsKey("channelId"));
        Assert.Equal("ar", capturedGet.Headers["X-App-Locale"]);
        Assert.Equal("c1", capturedGet.Query["channelId"]);
        Assert.Equal("exact", capturedGet.Query["confidence"]);

        Assert.NotNull(capturedPost);
        Assert.False(capturedPost!.Headers.ContainsKey("channelId"));
        Assert.Equal("ar", capturedPost.Headers["X-App-Locale"]);
        Assert.Equal("idem-123", capturedPost.IdempotencyKey);
        Assert.Equal("idem-123", capturedPost.Headers["Idempotency-Key"]);
    }

    [Fact]
    public async Task Dismiss_and_remove_and_trash_restore_errors_work_as_specified()
    {
        var (shell, _, _) = await CreateShellAsync(featureOn: true);
        var group = SampleGroup();
        var dismissed = false;
        var removedIds = new List<string>();
        var trashItem = new DuplicateTrashItem
        {
            Video = new DuplicateVideoSummary { Id = "v-trash", Title = "Old copy" },
            KeeperId = "v1",
            RemovedAt = DateTimeOffset.UtcNow.AddDays(-2),
            RestorableUntil = DateTimeOffset.UtcNow.AddDays(28),
            CanRestore = true,
        };

        var api = new StubDuplicatesApi
        {
            OnListGroups = (_, _, _, _) => Task.FromResult(new DuplicateGroupsPage { Items = new[] { group } }),
            OnGetGroup = _ => Task.FromResult(group),
            OnDismiss = (_, _, _) => { dismissed = true; return Task.CompletedTask; },
            OnRemoveGroup = (_, _, _, ids, _) => { removedIds.AddRange(ids); return Task.FromResult(new DuplicateJob { Id = "jr1", Kind = DuplicateJobKind.Remove, Status = DuplicateJobStatus.Succeeded }); },
            OnListTrash = (_, _, _) => Task.FromResult(new DuplicateTrashPage { Items = new[] { trashItem } }),
            OnRestoreTrash = (_, _) => throw new DuplicateApiException("Deleted by admin", 403, "deleted_by_admin"),
        };

        using var vm = new DuplicatesViewModel(shell, api);
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.LoadGroupsAsync();
        await vm.OpenGroupAsync("g1");
        vm.ToggleRemoveSelection("v2");
        Assert.True(await vm.RemoveSelectedAsync());
        Assert.Equal(new[] { "v2" }, removedIds);

        await vm.OpenGroupAsync("g1");
        Assert.True(await vm.DismissAsync());
        Assert.True(dismissed);
        Assert.Null(vm.SelectedGroup);

        await vm.SetTabAsync(DuplicatesTab.Trash);
        Assert.Single(vm.TrashItems);
        Assert.False(await vm.RestoreAsync(trashItem));
        Assert.Equal("duplicates.error.deleted_by_admin", vm.ErrorKey);
    }
}
