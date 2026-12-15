using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class PlaylistsClientTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioPlaylistsClient _api;

    public PlaylistsClientTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioPlaylistsClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task ListsWithSearchAndCursorAndReadsVisibilityAndOrder()
    {
        _server.On("GET /v1/api/playlists", 200, """
            {"cursor":"next-1","limit":20,"data":[{"id":"p1","title":"Tafsir","titleLocalized":{"ar":"تفسير"},"videosCount":3,
             "visibility":"unlisted","sortMode":"auto","sortField":"views","sortDirection":"asc","thumbnailUrl":"https://t/1.jpg"}]}
            """);
        var page = await _api.ListAsync("c1", " taf ", "abc");
        var p = Assert.Single(page.Items);
        Assert.Equal("next-1", page.Cursor);
        Assert.Equal(PlaylistVisibility.Unlisted, p.Visibility);
        Assert.Equal(new PlaylistSort { Mode = PlaylistSortMode.Auto, Field = PlaylistSortField.Views, Direction = PlaylistSortDirection.Asc }, p.Sort);
        Assert.Equal(3, p.VideosCount);
        Assert.Equal("تفسير", p.TitleIn("ar"));
        Assert.Equal("Tafsir", p.TitleIn("en"));
        var seen = Assert.Single(_server.Requests);
        Assert.Equal("c1", seen.Headers["channelId"]);
        Assert.Contains("channelId=c1", seen.Query);
        Assert.Contains("q=taf", seen.Query);
        Assert.Contains("cursor=abc", seen.Query);
    }

    [Fact]
    public async Task AddIsOneRequestAndAQueuedRestIsAServerJob()
    {
        _server.On("POST /v1/api/playlists/p1/videos/bulk", 200, """
            {"success":true,"result":{"status":"queued","added":200,"alreadyInPlaylist":0,"notInChannel":0,"pending":300,"videosCount":200,"jobId":"j1"}}
            """);
        var ids = Enumerable.Range(0, 500).Select(i => "v" + i).ToList();
        var result = await _api.AddAsync("c1", "p1", ids);
        Assert.Equal("queued", result.Status);
        Assert.Equal("j1", result.JobId);
        Assert.Equal(300, result.Pending);
        var seen = Assert.Single(_server.Requests);
        using var body = JsonDocument.Parse(seen.Text);
        Assert.Equal(500, body.RootElement.GetProperty("videoIds").GetArrayLength());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _api.AddAsync("c1", "p1", Enumerable.Range(0, 1001).Select(i => "v" + i).ToList()));
    }

    [Fact]
    public async Task ReadsAndRetriesAJob()
    {
        _server.On("GET /v1/api/playlists/p1/jobs/j1", 200, """{"success":true,"result":{"id":"j1","status":"failed","total":300,"processed":120,"added":100,"notInChannel":20}}""");
        _server.On("POST /v1/api/playlists/p1/jobs/j1/retry", 200, """{"success":true,"result":{"id":"j1","status":"retrying","total":300,"processed":120,"added":100,"notInChannel":20}}""");
        var job = await _api.JobAsync("c1", "p1", "j1");
        Assert.True(job.IsFinished);
        Assert.Equal(120, job.Processed);
        var again = await _api.RetryJobAsync("c1", "p1", "j1");
        Assert.False(again.IsFinished);
    }

    [Fact]
    public async Task ReorderOfAnAutomaticPlaylistIsRefused()
    {
        _server.On("PUT /v1/api/playlists/p1/videos/order", 409, """{"success":false,"error":"Playlist is sorted automatically","code":"auto_sorted"}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _api.ReorderAsync("c1", "p1", new[] { "a", "b" }));
        Assert.Equal(409, ex.Status);
    }

    [Fact]
    public void CreateBodyHasBothLanguagesVisibilityOrderAndVideos()
    {
        var draft = new PlaylistDraft { Visibility = PlaylistVisibility.Private, Sort = new PlaylistSort { Mode = PlaylistSortMode.Auto, Field = PlaylistSortField.Title, Direction = PlaylistSortDirection.Asc } };
        draft.Titles["en"] = "Seerah";
        draft.Titles["ar"] = "السيرة";
        draft.VideoIds.Add("v2");
        draft.VideoIds.Add("v1");
        using var body = JsonDocument.Parse(StudioPlaylists.Body(draft, create: true));
        var root = body.RootElement;
        Assert.Equal("السيرة", root.GetProperty("titleLocalized").GetProperty("ar").GetString());
        Assert.Equal("auto", root.GetProperty("sortMode").GetString());
        Assert.Equal("title", root.GetProperty("sortField").GetString());
        Assert.Equal(new[] { "v2", "v1" }, root.GetProperty("videos").EnumerateArray().Select(e => e.GetString()).ToArray());
    }
}

public sealed class PlaylistsViewModelTests
{
    private static readonly Func<TimeSpan, CancellationToken, Task> Now = (_, _) => Task.CompletedTask;

    [Fact]
    public async Task ListsSearchesAndDeletesOnlyAfterAsking()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        Assert.Equal(4, vm.Items.Count);
        Assert.True(vm.IsAvailable);

        vm.Search = "Friday";
        await ScreensSetup.Until(() => vm.Items.Count == 1);
        Assert.Equal("demo-p2", vm.Items[0].Id);

        vm.Search = "nothing like this";
        await ScreensSetup.Until(() => vm.IsEmpty);
        Assert.Equal("studio.playlist.noMatchingPlaylists", vm.EmptyKey);

        vm.Search = "";
        await ScreensSetup.Until(() => vm.Items.Count == 4);
        var asked = new List<(string Key, object[] Args)>();
        vm.Confirm = (key, args) =>
        {
            asked.Add((key, args));
            return Task.FromResult(false);
        };
        await vm.DeleteAsync(vm.Items[0]);
        Assert.Equal(4, vm.Items.Count);
        Assert.Equal("studio.playlists.deleteConfirm", asked.Single().Key);
        Assert.Equal("Quran tafsir", asked.Single().Args[0]);
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.DeleteAsync(vm.Items[0]);
        Assert.Equal(3, vm.Items.Count);
        Assert.Equal("demo-p1", Assert.Single(demo.Deleted));
    }

    [Fact]
    public async Task ShowMoreAppendsTheNextPage()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        for (var i = 0; i < 25; i++) await demo.CreateAsync("c1", Draft("List " + i));
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        Assert.Equal(StudioPlaylists.PageSize, vm.Items.Count);
        Assert.NotNull(vm.Cursor);
        await vm.LoadAsync(more: true);
        Assert.Equal(29, vm.Items.Count);
        Assert.Null(vm.Cursor);
        Assert.Equal(vm.Items.Count, vm.Items.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public async Task NewPlaylistIsCreatedWithThePickedVideosInTheOrderChosen()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        var editor = vm.New()!;
        Assert.True(editor.IsNew);
        Assert.True(editor.IsPicking);
        Assert.False(editor.CanSave);
        Assert.False(await editor.SaveAsync());
        Assert.Equal("studio.playlist.nameRequired", editor.NoticeKey);

        editor.NameAr = "ليالي رمضان";
        await editor.LoadPickerAsync();
        editor.TogglePick("demo-v2");
        editor.TogglePick("demo-v1");
        Assert.True(await editor.SaveAsync());
        Assert.False(editor.IsNew);
        Assert.Equal("studio.playlists.addDoneOther", editor.NoticeKey);
        Assert.Equal(new[] { "demo-v2", "demo-v1" }, editor.Items.Select(i => i.Id).ToArray());
        Assert.Equal("ليالي رمضان", editor.Playlist!.TitleIn("en"));
        Assert.Equal(editor.Playlist.Id, vm.Items[0].Id);
    }

    [Fact]
    public async Task EditSavesDetailsAndMovesAndRemovesVideos()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var vm = new PlaylistsViewModel(shell, demo, api, Now) { Confirm = (_, _) => Task.FromResult(true) };
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p1"));
        var editor = vm.Editor!;
        Assert.Equal(new[] { "demo-v1", "demo-v7", "demo-v3" }, editor.Items.Select(i => i.Id).ToArray());
        Assert.Equal("تفسير القرآن", editor.NameAr);
        Assert.False(editor.CanMoveUp(editor.Items[0]));
        Assert.False(editor.CanMoveDown(editor.Items[2]));

        await editor.MoveDownAsync(editor.Items[0]);
        Assert.Equal("studio.playlists.orderSaved", editor.NoticeKey);
        var reread = await demo.ItemsAsync("c1", "demo-p1", 0, 100);
        Assert.Equal(new[] { "demo-v7", "demo-v1", "demo-v3" }, reread.Items.Select(i => i.Id).ToArray());

        await editor.RemoveAsync(editor.Items[2]);
        Assert.Equal(2, editor.Items.Count);
        Assert.Equal("studio.playlists.removedOne", editor.NoticeKey);

        editor.NameEn = "Tafsir of the Quran";
        editor.Visibility = PlaylistVisibility.Private;
        editor.CoverVideoId = "demo-v1";
        Assert.True(await editor.SaveAsync());
        Assert.Equal("studio.playlists.detailsSaved", editor.NoticeKey);
        vm.CloseEditor();
        var saved = vm.Items.First(p => p.Id == "demo-p1");
        Assert.Equal("Tafsir of the Quran", saved.Title);
        Assert.Equal(PlaylistVisibility.Private, saved.Visibility);
        Assert.Equal("demo-v1", saved.CoverVideoId);
    }

    [Fact]
    public async Task AnAutomaticOrderIsSavedAtOnceAndManualMovesAreRefused()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p1"));
        var editor = vm.Editor!;
        await editor.SetSortAsync(PlaylistSortMode.Auto, PlaylistSortField.Published, PlaylistSortDirection.Asc);
        Assert.Equal("studio.playlists.sortSaved", editor.NoticeKey);
        Assert.False(editor.IsManual);
        Assert.False(editor.CanMoveUp(editor.Items[1]));
        var before = editor.Items.Select(i => i.Id).ToArray();
        // A move that still reaches the server (another device made it automatic) is refused and undone.
        editor.SortMode = PlaylistSortMode.Manual;
        await editor.MoveUpAsync(editor.Items[1]);
        Assert.Equal(before, editor.Items.Select(i => i.Id).ToArray());
        Assert.Equal("studio.playlists.autoNoDrag", editor.NoticeKey);
        Assert.True(editor.NoticeIsError);
    }

    [Fact]
    public async Task AnOrderChangeSendsOnlyTheOrderAndKeepsTypedDetails()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p1"));
        var editor = vm.Editor!;
        editor.NameEn = "Typed, not saved";
        await editor.SetSortAsync(PlaylistSortMode.Auto, PlaylistSortField.Views, PlaylistSortDirection.Desc);
        Assert.True(demo.LastSave!.SortOnly);
        Assert.Equal("Typed, not saved", editor.NameEn);
        Assert.NotEqual("Typed, not saved", (await demo.ItemsAsync("c1", "demo-p1", 0, 10)).Playlist.Title);
        var body = StudioPlaylists.Body(demo.LastSave, create: false);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(new[] { "sortMode", "sortField", "sortDirection" }, doc.RootElement.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task RemovingAsksFirstAndTheNextPageSkipsNothing()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var asked = new List<string>();
        var answer = false;
        var vm = new PlaylistsViewModel(shell, demo, api, Now) { Confirm = (k, _) => { asked.Add(k); return Task.FromResult(answer); } };
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p1"));
        var editor = vm.Editor!;
        var count = editor.VideosCount;
        await editor.RemoveAsync(editor.Items[0]);
        Assert.Equal("studio.playlist.removeConfirm", Assert.Single(asked));
        Assert.Equal(count, editor.Items.Count);
        answer = true;
        editor.NextOffset = 3;
        await editor.RemoveAsync(editor.Items[0]);
        Assert.Equal(count - 1, editor.Items.Count);
        Assert.Equal(count - 1, editor.VideosCount);
        Assert.Equal(2, editor.NextOffset);
    }

    [Fact]
    public async Task ASecondFollowWaitsForTheSameReading()
    {
        var gate = new TaskCompletionSource();
        var reads = 0;
        var demo = new DemoStudioPlaylists { FailJobs = true };
        var job = new PlaylistJobTracker(demo, "c1", "demo-p1", "T", new PlaylistAddJob { Id = "job-x", Status = "queued", Total = 10 },
            async (_, _) => { reads++; await gate.Task; }, () => { }, CancellationToken.None);
        var first = job.FollowAsync();
        var second = job.FollowAsync();
        Assert.Same(first, second);
        Assert.False(second.IsCompleted);
        gate.SetResult();
        await second;
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task ThePickersFormatIsFilteredByTheServer()
    {
        var (shell, api, t) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p1"));
        var editor = vm.Editor!;
        editor.PickerFormat = "shorts";
        await editor.LoadPickerAsync();
        Assert.Contains(t.Calls("get_VideosList"), r => r.Query.TryGetValue("format", out var f) && f == "short");
    }

    [Fact]
    public async Task AQueuedAddIsFollowedAndAFailedJobCanBeRetried()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists { QueueNextAdd = true, FailJobs = true };
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p4"));
        var editor = vm.Editor!;
        editor.OpenPicker();
        await editor.LoadPickerAsync();
        editor.SelectAllOnPage();
        Assert.Equal(2, editor.Picked.Count);
        await editor.AddPickedAsync();
        var job = editor.Job!;
        Assert.NotNull(job);
        Assert.Empty(editor.Picked);
        await ScreensSetup.Until(() => job.IsFailed);
        Assert.Equal("studio.playlists.addJobFailed", job.StateKey);
        Assert.Empty(editor.Items);

        await job.RetryAsync();
        Assert.True(job.IsDone);
        Assert.Equal("studio.playlists.addFinished", job.StateKey);
        await ScreensSetup.Until(() => editor.Items.Count == 2);
    }

    [Fact]
    public async Task ThePickerSkipsVideosAlreadyInThePlaylist()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        await demo.AddAsync("c1", "demo-p4", new[] { "demo-v1" });
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p4"));
        var editor = vm.Editor!;
        editor.OpenPicker();
        await editor.LoadPickerAsync();
        Assert.True(editor.InPlaylist("demo-v1"));
        editor.TogglePick("demo-v1");
        Assert.Empty(editor.Picked);
        editor.SelectAllOnPage();
        Assert.Equal(new[] { "demo-v2" }, editor.Picked);
        editor.ClearPicked();
        Assert.Empty(editor.Picked);
    }

    [Fact]
    public async Task APickedRowSaysItsPlaceInTheOrderInBothLanguages()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var demo = new DemoStudioPlaylists();
        await demo.AddAsync("c1", "demo-p4", new[] { "demo-v1" });
        var vm = new PlaylistsViewModel(shell, demo, api, Now);
        await vm.LoadAsync();
        await vm.EditAsync(vm.Items.First(p => p.Id == "demo-p4"));
        var editor = vm.Editor!;
        editor.OpenPicker();
        await editor.LoadPickerAsync();
        var en = new AlUmmahNow.App.I18n.Localizer("en");
        var ar = new AlUmmahNow.App.I18n.Localizer("ar");
        Assert.Equal("", editor.PickerMeta("demo-v2", en));
        Assert.Contains("In playlist", editor.PickerMeta("demo-v1", en));

        editor.TogglePick("demo-v2");
        Assert.Contains("Order 1", editor.PickerMeta("demo-v2", en));
        Assert.Contains("الترتيب ١", editor.PickerMeta("demo-v2", ar));
        Assert.DoesNotMatch("[0-9]", editor.PickerMeta("demo-v2", ar));
        Assert.DoesNotContain("Order", editor.PickerMeta("demo-v1", en));
    }

    [Fact]
    public async Task DemoPlaylistsFollowTheCopyToneGuide()
    {
        var page = await new DemoStudioPlaylists().ListAsync("c1", null, null, 100);
        var text = string.Join("\n", page.Items.SelectMany(p =>
            new[] { p.Title, p.Description }.Concat(p.TitleLocalized.Values).Concat(p.DescriptionLocalized.Values)));
        foreach (var word in new[] { "lesson", "lecture", "course", "library", "دروس", "درس", "محاضر", "مكتبة" })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("owner", true)]
    [InlineData("moderator", false)]
    public async Task ThePageIsForThoseWhoManagePlaylists(string role, bool visible)
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync(role);
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, api));
        Assert.Equal(visible, pages.IsVisible(StudioPages.Playlists));
        Assert.Equal(visible, new PlaylistsViewModel(shell, new DemoStudioPlaylists(), api, Now).IsAvailable);
    }

    [Fact]
    public async Task VideosAddsInOneRequestAndFollowsAQueuedRest()
    {
        var (shell, api, t) = await ScreensSetup.ShellAsync();
        t.Responses["post_PlaylistVideosBulkAdd"] = _ => FakeTransport.Json(new { success = true, result = new { status = "queued", added = 0, pending = 2, jobId = "demo-job-1" } });
        var demo = new DemoStudioPlaylists();
        var videos = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }) { PlaylistJobs = demo, JobDelay = Now };
        await videos.LoadAsync();
        videos.SetSelected("demo-v1", true);
        videos.SetSelected("demo-v2", true);
        Assert.True(await videos.AddSelectedToPlaylistAsync("demo-p1", "Quran tafsir"));
        Assert.Single(t.Calls("post_PlaylistVideosBulkAdd"));
        var job = videos.PlaylistJob!;
        Assert.Equal("demo-p1", job.PlaylistId);
        Assert.Equal("Quran tafsir", job.Title);
        Assert.Equal(new object[] { 2, "Quran tafsir" }, job.StateArgs);
    }

    private static PlaylistDraft Draft(string title)
    {
        var d = new PlaylistDraft();
        d.Titles["en"] = title;
        return d;
    }
}
