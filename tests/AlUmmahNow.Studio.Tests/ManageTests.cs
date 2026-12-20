using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Search;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class SuggestViewModelTests
{
    private sealed class ManualDelay
    {
        public readonly List<TaskCompletionSource> Waiting = new();

        public Task Delay(TimeSpan _, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled());
            lock (Waiting) Waiting.Add(tcs);
            return tcs.Task;
        }

        public void ReleaseAll()
        {
            lock (Waiting)
            {
                foreach (var t in Waiting) t.TrySetResult();
                Waiting.Clear();
            }
        }
    }

    [Fact]
    public async Task DebouncesCancelsStaleRequestsAndMergesLocalMatches()
    {
        var delay = new ManualDelay();
        var calls = new List<string>();
        var saved = new List<IReadOnlyList<string>>();
        var vm = new SuggestViewModel(
            (text, ct) =>
            {
                calls.Add(text);
                return Task.FromResult<IReadOnlyList<Suggestion>>(new[] { new Suggestion("تفسير سورة الكهف", SuggestionKind.Video, "v1", null) });
            },
            _ => new[] { "تَفسير خاص", "Other" },
            new[] { "تفسير" },
            saved.Add,
            delay.Delay);

        var first = vm.TypedAsync("تف");
        var second = vm.TypedAsync("تفس");
        // Local matches (tashkeel ignored) and recents show at once, before the debounce.
        Assert.Equal(new[] { "تفسير", "تَفسير خاص" }, vm.Suggestions.Select(s => s.Text));
        delay.ReleaseAll();
        await Task.WhenAll(first, second);
        Assert.Equal(new[] { "تفس" }, calls);
        Assert.Equal(3, vm.Suggestions.Count);

        string? submitted = null;
        vm.Submitted += (_, q) => submitted = q;
        vm.Submit(" Seerah ");
        Assert.Equal("Seerah", submitted);
        Assert.Equal(new[] { "Seerah", "تفسير" }, vm.Recents);
        vm.Submit("seerah");
        Assert.Equal(new[] { "seerah", "تفسير" }, vm.Recents);
        vm.RemoveRecent("تفسير");
        vm.ClearRecents();
        Assert.Empty(vm.Recents);
        Assert.Empty(saved.Last());
    }

    [Fact]
    public async Task RateLimitPausesSuggestions()
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        var vm = new SuggestViewModel(
            (_, _) =>
            {
                calls++;
                throw new RateLimitedException(TimeSpan.FromSeconds(30));
            },
            _ => Array.Empty<string>(), Array.Empty<string>(), _ => { }, (_, _) => Task.CompletedTask, () => now);
        await vm.TypedAsync("a");
        await vm.TypedAsync("ab");
        Assert.Equal(1, calls);
        now = now.AddSeconds(31);
        await vm.TypedAsync("abc");
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("إِسْلَام", "اسلام")]
    [InlineData("مكتبةٌ", "مكتبه")]
    [InlineData("مُصطفى  ", "مصطفي")]
    [InlineData("Fiqh", "fiqh")]
    public void NormalizesLikeTheServer(string input, string expected) => Assert.Equal(expected, SuggestViewModel.Normalize(input));
}

public sealed class VideosViewModelTests : IDisposable
{
    private const string ContentRoute = "GET /api/channels/{id}/content";

    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private DateTimeOffset _now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    public VideosViewModelTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _t.Responses[ContentRoute] = r => FakeTransport.Json(new
        {
            success = true,
            result = new
            {
                cursor = r.Query.ContainsKey("cursor") ? null : "2",
                items = r.Query.ContainsKey("cursor")
                    ? new object[] { new { id = "v3", title = "Three", channelId = "c1", isPublic = true } }
                    : new object[] { new { id = "v1", title = "One", channelId = "c1", isPublic = true, tags = new[] { "a" } }, new { id = "v2", title = "Two", channelId = "c1", isPublic = false } },
            },
        });
        _t.Responses["get_VideoFetch"] = r => FakeTransport.Json(new { id = r.PathParams["id"], title = "Edited", channelId = "c1", isPublic = true });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private async Task<VideosViewModel> CreateAsync()
    {
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api);
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, () => _now, (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        return vm;
    }

    [Fact]
    public async Task ListsPagesAndSearches()
    {
        var vm = await CreateAsync();
        Assert.Equal(new[] { "v1", "v2" }, vm.Items.Select(v => v.Id));
        Assert.True(vm.HasMore);
        await vm.LoadMoreAsync();
        Assert.Equal(3, vm.Items.Count);
        Assert.False(vm.HasMore);
        vm.Search.Submit("One");
        for (var i = 0; i < 20 && _t.Calls(ContentRoute).All(c => !c.Query.ContainsKey("q")); i++) await Task.Delay(10);
        Assert.Equal("One", _t.Calls(ContentRoute).Last().Query["q"]);
    }

    [Fact]
    public async Task EditSendsOnlyChangesAndBulkEditUsesTheSelection()
    {
        var vm = await CreateAsync();
        var edit = new VideoEdit(vm.Items[0]) { Title = " Edited ", Tags = "a" };
        Assert.Null(edit.Problem);
        Assert.True(await vm.SaveAsync("v1", edit.ChangesFrom()));
        Assert.Equal("{\"title\":\"Edited\"}", Assert.Single(_t.Calls("put_VideoUpdate")).BodyJson);
        Assert.Equal("Edited", vm.Items[0].Title);
        Assert.Equal("studio.videos.titleRequired", new VideoEdit(vm.Items[0]) { Title = " " }.Problem);

        vm.SelectAll(true);
        Assert.Equal(2, vm.Selected.Count);
        vm.SetSelected("v2", false);
        Assert.True(await vm.BulkEditAsync(new BulkVideoChanges { Category = "fiqh" }));
        Assert.Contains("\"videoIds\":[\"v1\"]", Assert.Single(_t.Calls("post_VideoBulkUpdate")).BodyJson);
        Assert.Empty(vm.Selected);
    }

    [Fact]
    public async Task SoftDeleteListsRestoresAndPurgesOnTheServer()
    {
        var deleted = new List<string>();
        var queued = new HashSet<string>();
        _t.Responses["post_VideoBulkDelete"] = r =>
        {
            var ids = System.Text.Json.JsonDocument.Parse(r.BodyJson!).RootElement.GetProperty("videoIds").EnumerateArray().Select(x => x.GetString()!).ToList();
            deleted.AddRange(ids.Where(i => i != "v2"));
            return FakeTransport.Json(new { success = true, results = ids.Select(i => new { videoId = i, success = i != "v2", error = i == "v2" ? "forbidden" : null }) });
        };
        _t.Responses["GET /api/channels/{id}/content/deleted"] = r => FakeTransport.Json(new
        {
            success = true,
            result = new
            {
                items = deleted.Select(i => new { id = i, title = "T" + i, deletedAt = "2026-11-10T08:00:00Z", purgeAfter = "2026-12-10T08:00:00Z", status = queued.Contains(i) ? "queued" : "deleted" }),
                cursor = (string?)null,
            },
        });
        _t.Responses["POST /api/videos/bulk-restore"] = r =>
        {
            deleted.Remove("v1");
            return FakeTransport.Json(new { success = true, results = new[] { new { videoId = "v1", success = true } } });
        };
        _t.Responses["POST /api/videos/bulk-purge"] = r =>
        {
            queued.Add("v1");
            return FakeTransport.Json(new { success = true, results = new[] { new { videoId = "v1", success = true } } });
        };
        var vm = await CreateAsync();

        Assert.Equal(1, await vm.DeleteAsync(new[] { "v1", "v2" }));
        var call = Assert.Single(_t.Calls("post_VideoBulkDelete"));
        Assert.Equal("c1", call.Headers["channelId"]);
        Assert.Equal(new[] { "v2" }, vm.Items.Select(v => v.Id));
        Assert.Equal("studio.videos.deleteFailed", vm.ErrorKey);
        var d = Assert.Single(vm.Deleted);
        Assert.True(d.CanRestore);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero), d.PurgeAfter);
        Assert.Equal("c1", _t.Calls("GET /api/channels/{id}/content/deleted").Last().PathParams["id"]);

        Assert.True(await vm.RestoreAsync("v1"));
        Assert.Empty(vm.Deleted);

        deleted.Add("v1");
        await vm.LoadDeletedAsync();
        Assert.True(await vm.DeleteNowAsync("v1"));
        Assert.False(Assert.Single(vm.Deleted).CanRestore);
        Assert.Empty(_t.Calls("delete_VideoDelete"));
    }

    [Fact]
    public async Task ATitleTheServerFindsTooLongSaysSo()
    {
        _t.Responses["put_VideoUpdate"] = _ => throw StudioApiException.FromServer("no", 400, VideoTitle.TooLongCode);
        var vm = await CreateAsync();
        Assert.False(await vm.SaveAsync("v1", new VideoChanges { Title = "x" }));
        Assert.Equal(VideoTitleText.TooLongKey, vm.ErrorKey);
    }

    [Fact]
    public async Task ForbiddenEditsSayWhy()
    {
        _t.Responses["put_VideoUpdate"] = _ => throw new StudioApiException("no", 403);
        var vm = await CreateAsync();
        Assert.False(await vm.SaveAsync("v1", new VideoChanges { Title = "x" }));
        Assert.Equal("studio.videos.notAllowed", vm.ErrorKey);
    }

    [Fact]
    public async Task OpenStatusFiltersDirectlyAndClearsExtraFilters()
    {
        var vm = await CreateAsync();
        vm.ShowDeleted();
        vm.Visibility = StudioVisibilityFilter.Private;
        vm.Query = "old";
        var callsBefore = _t.Calls(ContentRoute).Count;

        vm.OpenStatus("failed");
        for (var i = 0; i < 20 && _t.Calls(ContentRoute).Count == callsBefore; i++) await Task.Delay(10);

        Assert.Equal(StudioContentStatus.Failed, vm.Status);
        Assert.False(vm.ShowingDeleted);
        Assert.False(vm.IsFiltered);
        Assert.Equal("", vm.Query);
        Assert.Equal(StudioVisibilityFilter.All, vm.Visibility);
        Assert.Equal("failed", _t.Calls(ContentRoute).Last().Query["status"]);
        // Batched into one reload instead of one per cleared filter
        Assert.Equal(callsBefore + 1, _t.Calls(ContentRoute).Count);

        // Unknown/null status leaves current filter intact
        vm.OpenStatus("not-a-status");
        Assert.Equal(StudioContentStatus.Failed, vm.Status);
    }
}

public sealed class AnalyticsViewModelTests
{
    [Fact]
    public async Task LoadsTheRangeAndSwitchesMetric()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        t.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { totalViews = 10, recentMetrics = new[] { new { date = "2026-11-01", views = 4, watchTime = 7200 } } });
        var api = new StudioApiClient(t);
        var shell = new StudioShellViewModel(accounts, api);
        var vm = new AnalyticsViewModel(shell, api, () => new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero));
        await shell.InitializeAsync();
        await vm.LoadAsync();
        Assert.Equal(4, vm.Data!.Totals.Views);
        Assert.Equal(4, vm.Series.Single().Value);
        vm.Metric = "watch";
        Assert.Equal(2, vm.Series.Single().Value);
        vm.Days = 7;
        for (var i = 0; i < 20 && t.Calls("get_AnalyticsChannelGet").Count < 3; i++) await Task.Delay(10);
        // Last 7 days = 4 to 10 November, both ends counted
        Assert.Equal("2026-11-04T00:00:00Z", t.Calls("get_AnalyticsChannelGet").Last().Query["dateFrom"]);
    }

    [Fact]
    public async Task TopVideosUseTheCreatorsTitleForEachLanguage()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        t.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new
        {
            topPerformingVideos = new[] { new { videoId = "v1", title = "Friday khutbah", views = 12 }, new { videoId = "v2", title = "Q&A", views = 5 } },
            recentMetrics = Array.Empty<object>(),
        });
        t.Responses["get_VideosList"] = _ => FakeTransport.Json(new
        {
            data = new object[] { new { id = "v1", title = "Friday khutbah", channelId = "c1", titleLocalized = new { en = "Friday khutbah", ar = "خطبة الجمعة" } } },
        });
        var api = new StudioApiClient(t);
        var shell = new StudioShellViewModel(accounts, api);
        var vm = new AnalyticsViewModel(shell, api);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        Assert.Equal(new[] { "خطبة الجمعة", "Q&A" }, vm.Data!.TopVideos.Select(v => v.TitleFor("ar")));
        Assert.Equal(new[] { "Friday khutbah", "Q&A" }, vm.Data!.TopVideos.Select(v => v.TitleFor("en")));
    }
}
