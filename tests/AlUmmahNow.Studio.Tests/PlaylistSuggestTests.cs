using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Suggested playlists and the picker's Suggested rows (wiki AUN-PLAYLIST-SUGGEST).</summary>
public sealed class PlaylistSuggestTests
{
    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;

    private sealed class FakeFeaturesApi : IFeaturesApi
    {
        public UserFeatures Current { get; set; } = new(new[] { UserFeatures.PlaylistSuggestions });
        public int Calls { get; private set; }
        public Task<UserFeatures> MyFeaturesAsync(string? channelId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Current);
        }
    }

    private sealed class StubSuggestApi : IPlaylistSuggestApi
    {
        public List<PlaylistSuggestionSummary> Open { get; } = new();
        public Dictionary<string, PlaylistSuggestion> Full { get; } = new();
        public List<string> Calls { get; } = new();
        public Exception? ListError { get; set; }
        public Exception? DismissError { get; set; }
        public Exception? AcceptError { get; set; }
        public Exception? SuggestedError { get; set; }
        public PlaylistSuggestJob? Settles { get; set; }
        public List<(string? PlaylistId, IReadOnlyList<string> Seed)> SuggestedAsks { get; } = new();
        public List<SuggestedVideo> Suggested { get; } = new();
        public List<(string Id, string PlaylistId)> Accepted { get; } = new();
        private int _keys;

        public Task<PlaylistSuggestionsPage> ListAsync(string channelId, PlaylistSuggestionStatus status, string? cursor, int limit, CancellationToken cancellationToken = default)
        {
            Calls.Add($"list:{status}:{limit}");
            if (ListError is { } e) { ListError = null; throw e; }
            var rows = Open.Where(s => s.Dismissed == (status == PlaylistSuggestionStatus.Dismissed)).Take(limit).ToList();
            return Task.FromResult(new PlaylistSuggestionsPage { Items = rows, LastScannedAt = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero) });
        }

        public Task<PlaylistSuggestion> GetAsync(string channelId, string id, CancellationToken cancellationToken = default)
        {
            Calls.Add("get:" + id);
            return Full.TryGetValue(id, out var s) ? Task.FromResult(s) : throw new PlaylistSuggestApiException("gone", 404, "not_found");
        }

        public Task DismissAsync(string channelId, string id, string revision, string actionKey, CancellationToken cancellationToken = default)
        {
            Calls.Add($"dismiss:{id}:{revision}");
            if (DismissError is { } e) { DismissError = null; throw e; }
            Open.Single(s => s.Id == id).Dismissed = true;
            return Task.CompletedTask;
        }

        public Task RestoreAsync(string channelId, string id, string actionKey, CancellationToken cancellationToken = default)
        {
            Calls.Add("restore:" + id);
            Open.Single(s => s.Id == id).Dismissed = false;
            return Task.CompletedTask;
        }

        public Task AcceptAsync(string channelId, string id, string playlistId, string actionKey, CancellationToken cancellationToken = default)
        {
            Calls.Add("accept:" + id);
            if (AcceptError is { } e) throw e;
            Accepted.Add((id, playlistId));
            return Task.CompletedTask;
        }

        public Task<PlaylistSuggestJob> ScanAsync(string channelId, string actionKey, CancellationToken cancellationToken = default)
        {
            Calls.Add("scan");
            return Task.FromResult(new PlaylistSuggestJob { Id = "job-1", Status = PlaylistSuggestJobStatus.Queued });
        }

        public Task<PlaylistSuggestJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Settles ?? new PlaylistSuggestJob { Id = jobId, Status = PlaylistSuggestJobStatus.Succeeded });

        public Task<PlaylistSuggestJob> PollJobAsync(string channelId, PlaylistSuggestJob job, CancellationToken cancellationToken = default)
        {
            Calls.Add("poll:" + job.Id);
            return Task.FromResult(Settles ?? new PlaylistSuggestJob { Id = job.Id, Status = PlaylistSuggestJobStatus.Succeeded });
        }

        public Task<IReadOnlyList<SuggestedVideo>> SuggestedVideosAsync(string channelId, string? playlistId, IReadOnlyList<string> seed, int limit, CancellationToken cancellationToken = default)
        {
            SuggestedAsks.Add((playlistId, seed));
            if (SuggestedError is { } e) throw e;
            return Task.FromResult<IReadOnlyList<SuggestedVideo>>(Suggested.Take(limit).ToList());
        }

        public string NewActionKey() => "key-" + ++_keys;
    }

    private static PlaylistSuggestionMember Member(string id, long n) =>
        new() { Id = id, Title = "Fiqh " + n, Number = n, DurationSeconds = 600 };

    private static StubSuggestApi Seeded()
    {
        var api = new StubSuggestApi();
        var members = new[] { Member("demo-v1", 1), Member("demo-v2", 2), Member("demo-v3", 3) };
        var fiqh = new PlaylistSuggestion
        {
            Id = "s1", Revision = "r1", Kind = PlaylistSuggestionKind.Series, Title = "Fiqh", TitleEn = "Fiqh", TitleAr = "الفقه",
            MemberCount = 3, Numbers = new PlaylistSuggestionNumbers { First = 1, Last = 3 }, Members = members,
        };
        var adhkar = new PlaylistSuggestion
        {
            Id = "s2", Revision = "r1", Kind = PlaylistSuggestionKind.Topic, Title = "أذكار الصباح", TitleAr = "أذكار الصباح",
            MemberCount = 2, Members = new[] { Member("demo-v4", 1), Member("demo-v5", 2) },
        };
        api.Open.Add(fiqh);
        api.Open.Add(adhkar);
        api.Full["s1"] = fiqh;
        api.Full["s2"] = adhkar;
        return api;
    }

    private static async Task<(StudioShellViewModel Shell, StudioApiClient Api, FakeFeaturesApi Features)> ShellAsync(bool on = true)
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        t.Responses["get_VideosList"] = _ => FakeTransport.Json(new { data = new object[] { new { id = "demo-v1", title = "One", channelId = "c1", isPublic = true }, new { id = "demo-v2", title = "Two", channelId = "c1", isPublic = true } } });
        t.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        var features = new FakeFeaturesApi { Current = on ? new UserFeatures(new[] { UserFeatures.PlaylistSuggestions }) : UserFeatures.None };
        var api = new StudioApiClient(t);
        var shell = new StudioShellViewModel(accounts, api, features);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => shell.Features.IsOn(UserFeatures.PlaylistSuggestions) == on);
        return (shell, api, features);
    }

    private static async Task<(SuggestedPlaylistsViewModel Vm, StubSuggestApi Api, DemoStudioPlaylists Playlists)> SuggestedAsync()
    {
        var (shell, _, _) = await ShellAsync();
        var api = Seeded();
        var playlists = new DemoStudioPlaylists();
        var vm = new SuggestedPlaylistsViewModel(shell, api, playlists, "c1");
        await vm.LoadAsync();
        return (vm, api, playlists);
    }

    [Fact]
    public void TextHelpersPickTitlesDraftNamesAndTheSeed()
    {
        Assert.Equal("الفقه", PlaylistSuggestText.Pick("Fiqh", "Fiqh", "الفقه", "ar"));
        Assert.Equal("Stored", PlaylistSuggestText.Pick("Stored", null, " ", "ar"));
        Assert.Equal("Fiqh", PlaylistSuggestText.Pick("Stored", "Fiqh", null, "en"));

        // D12: English from the English title; the stored title only when there is no Arabic one.
        Assert.Equal(("Fiqh", "الفقه"), PlaylistSuggestText.DraftNames(new PlaylistSuggestionSummary { Title = "x", TitleEn = "Fiqh", TitleAr = "الفقه" }));
        Assert.Equal(("", "أذكار"), PlaylistSuggestText.DraftNames(new PlaylistSuggestionSummary { Title = "أذكار", TitleAr = "أذكار" }));
        Assert.Equal(("Stored", ""), PlaylistSuggestText.DraftNames(new PlaylistSuggestionSummary { Title = "Stored" }));

        var picked = Enumerable.Range(1, 60).Select(i => "v" + i).ToList();
        var seed = PlaylistSuggestText.Seed(picked);
        Assert.Equal(PlaylistSuggestText.SeedMax, seed.Count);
        Assert.Equal("v11", seed[0]);
        Assert.Equal("v60", seed[^1]);
        Assert.Equal(new[] { "a" }, PlaylistSuggestText.Seed(new[] { "a" }));
    }

    [Fact]
    public void JobStatesAndErrorCodes()
    {
        Assert.True(new PlaylistSuggestJob { Status = PlaylistSuggestJobStatus.Retrying }.IsActive);
        Assert.False(new PlaylistSuggestJob { Status = PlaylistSuggestJobStatus.Succeeded }.IsActive);
        Assert.True(new PlaylistSuggestJob { Status = PlaylistSuggestJobStatus.Cancelled }.IsFailed);
        Assert.True(new PlaylistSuggestApiException("x", 403, "feature_off").IsFeatureOff);
        Assert.True(new PlaylistSuggestApiException("x", 409, "stale_revision").IsStaleRevision);
        Assert.False(new PlaylistSuggestApiException("x", 409, "conflict").IsStaleRevision);
        Assert.InRange(PlaylistSuggestPoller.NextDelay(0, 0.5), TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(2.4));
        Assert.Equal(PlaylistSuggestPoller.MaxDelay, PlaylistSuggestPoller.NextDelay(10, 1));
    }

    [Fact]
    public async Task ListsTheOpenSuggestionsAndLastChecked()
    {
        var (vm, api, _) = await SuggestedAsync();
        Assert.Equal(new[] { "s1", "s2" }, vm.Items.Select(i => i.Id));
        Assert.NotNull(vm.LastScannedAt);
        Assert.False(vm.IsEmpty);
        Assert.Contains($"list:Open:{PlaylistSuggestText.PageSize}", api.Calls);
    }

    [Fact]
    public async Task ReviewPrefillsNamesTicksEveryVideoAndHideCloses()
    {
        var (vm, _, _) = await SuggestedAsync();
        await vm.ReviewAsync("s2");
        Assert.Equal("", vm.NameEn);
        Assert.Equal("أذكار الصباح", vm.NameAr);
        Assert.Equal(2, vm.TickedCount);
        Assert.True(vm.AllTicked);
        Assert.Equal(PlaylistVisibility.Public, vm.Visibility);

        await vm.ReviewAsync("s2");
        Assert.Null(vm.Review);
        Assert.Null(vm.ReviewingId);
    }

    [Fact]
    public async Task CreateSendsTheTickedVideosInSeriesOrderThenAccepts()
    {
        var (vm, api, playlists) = await SuggestedAsync();
        StudioPlaylistInfo? raised = null;
        vm.PlaylistCreated += (_, p) => raised = p;
        await vm.ReviewAsync("s1");
        vm.ToggleMember("demo-v2");
        Assert.Equal(2, vm.TickedCount);
        Assert.False(vm.AllTicked);
        vm.NameEn = "  Fiqh for all ";
        vm.Visibility = PlaylistVisibility.Unlisted;

        Assert.True(await vm.CreateAsync());

        var page = await playlists.ListAsync("c1", null, null, 50);
        var created = page.Items.First();
        Assert.Equal("Fiqh for all", created.Title);
        Assert.Equal(PlaylistVisibility.Unlisted, created.Visibility);
        var videos = await playlists.ItemsAsync("c1", created.Id, 0, 50);
        Assert.Equal(new[] { "demo-v1", "demo-v3" }, videos.Items.Select(v => v.Video!.Id));
        Assert.Equal(("s1", created.Id), Assert.Single(api.Accepted));
        Assert.Equal(created.Id, vm.Created?.Id);
        Assert.Same(vm.Created, raised);
        Assert.DoesNotContain(vm.Items, i => i.Id == "s1");
        Assert.Null(vm.Review);
    }

    [Fact]
    public async Task CreateStillSucceedsWhenRecordingTheSuggestionFails()
    {
        var (vm, api, _) = await SuggestedAsync();
        api.AcceptError = new PlaylistSuggestApiException("busy", 500);
        await vm.ReviewAsync("s1");
        Assert.True(await vm.CreateAsync());
        Assert.NotNull(vm.Created);
        Assert.DoesNotContain(vm.Items, i => i.Id == "s1");
    }

    [Fact]
    public async Task CreateNeedsANameAndAtLeastOneVideo()
    {
        var (vm, api, _) = await SuggestedAsync();
        await vm.ReviewAsync("s1");
        vm.NameEn = " ";
        vm.NameAr = "";
        Assert.False(await vm.CreateAsync());
        Assert.Equal("playlistSuggest.nameRequired", vm.ReviewProblemKey);

        vm.NameAr = "الفقه";
        vm.ToggleAll();
        Assert.Equal(0, vm.TickedCount);
        Assert.Null(vm.ReviewProblemKey);
        Assert.False(await vm.CreateAsync());
        Assert.Equal("playlistSuggest.noneTicked", vm.ReviewProblemKey);
        Assert.Empty(api.Accepted);

        vm.ToggleAll();
        Assert.True(vm.AllTicked);
    }

    [Fact]
    public async Task NotNowMovesASuggestionToTheNotNowTabAndShowAgainBringsItBack()
    {
        var (vm, api, _) = await SuggestedAsync();
        await vm.DismissAsync(vm.Items[0]);
        Assert.Contains("dismiss:s1:r1", api.Calls);
        Assert.Equal(new[] { "s2" }, vm.Items.Select(i => i.Id));

        await vm.SetStatusAsync(PlaylistSuggestionStatus.Dismissed);
        Assert.Equal(new[] { "s1" }, vm.Items.Select(i => i.Id));
        await vm.RestoreAsync(vm.Items[0]);
        Assert.True(vm.IsEmpty);

        await vm.SetStatusAsync(PlaylistSuggestionStatus.Open);
        Assert.Equal(new[] { "s1", "s2" }, vm.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task AStaleRevisionListsAgainInsteadOfShowingAnError()
    {
        var (vm, api, _) = await SuggestedAsync();
        api.DismissError = new PlaylistSuggestApiException("changed", 409, "stale_revision");
        var lists = api.Calls.Count(c => c.StartsWith("list:", StringComparison.Ordinal));
        await vm.DismissAsync(vm.Items[0]);
        Assert.Null(vm.ErrorKey);
        Assert.Equal(lists + 1, api.Calls.Count(c => c.StartsWith("list:", StringComparison.Ordinal)));

        api.DismissError = new PlaylistSuggestApiException("busy", 500);
        await vm.DismissAsync(vm.Items[0]);
        Assert.Equal("playlistSuggest.actionFailed", vm.ErrorKey);
        Assert.Null(vm.BusyId);
    }

    [Fact]
    public async Task FindSuggestionsScansFollowsTheJobAndListsAgain()
    {
        var (vm, api, _) = await SuggestedAsync();
        await vm.FindAsync();
        Assert.Equal(new[] { "scan", "poll:job-1" }, api.Calls.Where(c => c is "scan" || c.StartsWith("poll:", StringComparison.Ordinal)));
        Assert.Equal("list:Open:25", api.Calls[^1]);
        Assert.False(vm.IsScanning);
        Assert.True(vm.CanFind);

        api.Settles = new PlaylistSuggestJob { Id = "job-1", Status = PlaylistSuggestJobStatus.Failed };
        await vm.FindAsync();
        Assert.True(vm.ScanFailed);
    }

    [Fact]
    public async Task AFailedListShowsTryAgainAndAReviewOfAGoneSuggestionDropsIt()
    {
        var (shell, _, _) = await ShellAsync();
        var api = Seeded();
        api.ListError = new PlaylistSuggestApiException("down", 503);
        var vm = new SuggestedPlaylistsViewModel(shell, api, new DemoStudioPlaylists(), "c1");
        await vm.LoadAsync();
        Assert.True(vm.LoadFailed);
        Assert.False(vm.IsEmpty);
        await vm.LoadAsync();
        Assert.False(vm.LoadFailed);

        api.Full.Remove("s2");
        await vm.ReviewAsync("s2");
        Assert.DoesNotContain(vm.Items, i => i.Id == "s2");
        Assert.Null(vm.ReviewingId);
    }

    [Fact]
    public async Task TheBannerCountsSuggestionsOnlyWhenTheSwitchIsOn()
    {
        var (shell, api, _) = await ShellAsync();
        var suggest = Seeded();
        var vm = new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, NoDelay, suggestApi: suggest);
        await vm.LoadAsync();
        await ScreensSetup.Until(() => vm.SuggestionCount == 2);
        Assert.True(vm.CanSuggest);
        Assert.True(vm.ShowSuggestionBanner);
        Assert.Contains($"list:Open:{PlaylistSuggestText.BannerLimit}", suggest.Calls);

        var suggested = vm.OpenSuggested();
        Assert.NotNull(suggested);
        Assert.False(vm.ShowSuggestionBanner);
        vm.CloseSuggested();
        Assert.Null(vm.Suggested);

        var (offShell, offApi, _) = await ShellAsync(on: false);
        var off = Seeded();
        var hidden = new PlaylistsViewModel(offShell, new DemoStudioPlaylists(), offApi, NoDelay, suggestApi: off);
        await hidden.LoadAsync();
        Assert.False(hidden.CanSuggest);
        Assert.False(hidden.ShowSuggestionBanner);
        Assert.Null(hidden.OpenSuggested());
        Assert.Empty(off.Calls);

        var noApi = new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, NoDelay);
        Assert.False(noApi.CanSuggest);
    }

    [Fact]
    public async Task ACreatedPlaylistJoinsTheListFirst()
    {
        var (shell, api, _) = await ShellAsync();
        var vm = new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, NoDelay, suggestApi: Seeded());
        await vm.LoadAsync();
        var suggested = vm.OpenSuggested()!;
        await suggested.LoadAsync();
        await suggested.ReviewAsync("s1");
        Assert.True(await suggested.CreateAsync());
        Assert.Equal(suggested.Created!.Id, vm.Items[0].Id);
    }

    [Fact]
    public async Task ThePickerSuggestsVideosFromThePlaylistAndThePickedOnes()
    {
        var (shell, api, _) = await ShellAsync();
        var suggest = Seeded();
        suggest.Suggested.Add(new SuggestedVideo { Video = Member("demo-v2", 4), Reason = SuggestedVideoReason.NextInSeries, Number = 4 });
        suggest.Suggested.Add(new SuggestedVideo { Video = Member("demo-v6", 0), Reason = SuggestedVideoReason.Related });
        var vm = new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, NoDelay, suggestApi: suggest);
        await vm.LoadAsync();

        // A new playlist with nothing picked has nothing to go on.
        var editor = vm.New()!;
        Assert.True(editor.CanSuggestVideos);
        editor.OpenPicker();
        await editor.LoadSuggestedVideosAsync();
        Assert.Empty(editor.SuggestedVideos);
        Assert.Empty(suggest.SuggestedAsks);

        // Ticking a Suggested row picks it, keeps the row in its place and asks again with it as the seed.
        editor.TogglePick("demo-v1");
        await ScreensSetup.Until(() => editor.SuggestedVideos.Count == 2);
        Assert.Equal(new[] { "demo-v1" }, suggest.SuggestedAsks[^1].Seed);
        Assert.Null(suggest.SuggestedAsks[^1].PlaylistId);

        suggest.Suggested.RemoveAt(1);
        editor.ToggleSuggested("demo-v6");
        Assert.Contains("demo-v6", editor.Picked);
        await ScreensSetup.Until(() => suggest.SuggestedAsks[^1].Seed.Count == 2);
        await ScreensSetup.Until(() => editor.SuggestedVideos.Count == 2);
        Assert.Equal("demo-v6", editor.SuggestedVideos[0].Video.Id);
        Assert.Equal("demo-v2", editor.SuggestedVideos[1].Video.Id);

        // A failure hides the rows; picking still works.
        suggest.SuggestedError = new PlaylistSuggestApiException("down", 503);
        editor.TogglePick("demo-v2");
        await ScreensSetup.Until(() => editor.SuggestedVideos.Count == 0);
        Assert.Contains("demo-v2", editor.Picked);
        editor.Dispose();
    }

    [Fact]
    public async Task ThePickerHasNoSuggestedRowsWhenTheSwitchIsOff()
    {
        var (shell, api, _) = await ShellAsync(on: false);
        var suggest = Seeded();
        var vm = new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, NoDelay, suggestApi: suggest);
        await vm.LoadAsync();
        var editor = vm.New()!;
        Assert.False(editor.CanSuggestVideos);
        editor.OpenPicker();
        editor.TogglePick("demo-v1");
        await editor.LoadSuggestedVideosAsync();
        Assert.Empty(editor.SuggestedVideos);
        Assert.Empty(suggest.SuggestedAsks);
    }

    [Fact]
    public async Task DemoSuggestionsCoverEveryScene()
    {
        foreach (var scene in PlaylistSuggestScenes.All)
        {
            var (shell, api, _) = await ShellAsync();
            var demo = new DemoPlaylistSuggestApi(null, "en", scene);
            var vm = new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, NoDelay, suggestApi: demo);
            await vm.LoadAsync();
            Assert.True(await PlaylistSuggestScenes.RunAsync(vm, scene), scene);
            await ScreensSetup.Until(() => PlaylistSuggestScenes.Ok(vm, scene));
        }
    }
}
