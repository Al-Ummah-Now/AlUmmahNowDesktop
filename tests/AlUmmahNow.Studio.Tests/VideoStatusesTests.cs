using System.ComponentModel;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>The Videos list as web Studio's: a status at a time with its count, web's filters, and every page.</summary>
public sealed class VideoStatusesTests
{
    private const string ContentRoute = "GET /api/channels/{id}/content";

    [Fact]
    public async Task ListsOneStatusWithWebsFiltersAndLeavesOutAll()
    {
        var t = new FakeTransport();
        t.Responses[ContentRoute] = _ => FakeTransport.Json(new
        {
            success = true,
            result = new
            {
                items = new object[] { new { id = "v1", title = "One", channelId = "c1", isPublic = false, studioStatus = "not_approved" } },
                cursor = "30",
                indexComplete = true,
            },
        });
        var page = await new StudioApiClient(t).ListContentAsync(new StudioContentQuery
        {
            ChannelId = "c1",
            Status = StudioContentStatus.NotApproved,
            Text = "  khutbah ",
            Type = StudioTypeFilter.Shorts,
            Duration = StudioDurationFilter.Medium,
            Category = "fiqh",
            Sort = StudioSort.Views,
            Cursor = "30",
        });
        var call = Assert.Single(t.Calls(ContentRoute));
        Assert.Equal("c1", call.PathParams["id"]);
        Assert.Equal("not_approved", call.Query["status"]);
        Assert.Equal("khutbah", call.Query["q"]);
        Assert.Equal("shorts", call.Query["type"]);
        Assert.Equal("medium", call.Query["duration"]);
        Assert.Equal("fiqh", call.Query["category"]);
        Assert.Equal("views", call.Query["sort"]);
        Assert.Equal("30", call.Query["cursor"]);
        Assert.Equal("30", call.Query["limit"]);
        // "All" is left out, as web Studio sends it
        Assert.False(call.Query.ContainsKey("visibility"));
        Assert.False(call.Query.ContainsKey("language"));
        var video = Assert.Single(page.Items);
        Assert.Equal(StudioContentStatus.NotApproved, video.StudioStatus);
        Assert.Equal("30", page.Cursor);
    }

    [Fact]
    public async Task ReadsTheCountOfEveryStatus()
    {
        var t = new FakeTransport();
        t.Responses["GET /api/channels/{id}/content/summary"] = _ => FakeTransport.Json(new
        {
            success = true,
            result = new { counts = new { published = 64, scheduled = 2, drafts = 1, processing = 3, in_review = 1, not_approved = 0, failed = 2, unknown = 9 } },
        });
        var counts = await new StudioApiClient(t).ContentCountsAsync("c1");
        Assert.Equal(64, counts[StudioContentStatus.Published]);
        Assert.Equal(1, counts[StudioContentStatus.InReview]);
        Assert.Equal(0, counts[StudioContentStatus.NotApproved]);
        Assert.Equal(7, counts.Count);
    }

    [Fact]
    public void StatusNamesAreTheApis()
    {
        foreach (var status in StudioContent.Statuses) Assert.Equal(status, StudioContent.Parse(StudioContent.Wire(status)));
        Assert.Equal(new[] { "published", "scheduled", "drafts", "processing", "in_review", "not_approved", "failed" }, StudioContent.Statuses.Select(StudioContent.Wire));
        Assert.Null(StudioContent.Parse("deleted"));
    }

    private static async Task<VideosViewModel> OwnerAsync(IApiTransport? transport = null) => (await OwnerAndShellAsync(transport)).Videos;

    private static async Task<(VideosViewModel Videos, StudioShellViewModel Shell)> OwnerAndShellAsync(IApiTransport? transport = null)
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var api = new StudioApiClient(transport ?? new DemoTransport(language: "en", owner: true));
        var shell = new StudioShellViewModel(accounts, api);
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        return (vm, shell);
    }

    /// <summary>
    /// 0.1.7 showed 30 of the owner's 73 videos: the page drew "Load more" when Items changed, and the cursor (so HasMore)
    /// was set after Items, so the button was never shown.
    /// </summary>
    [Fact]
    public async Task TheNextPageIsKnownWhenTheListChanges()
    {
        var vm = await OwnerAsync();
        var hasMoreWhenItemsChanged = new List<bool>();
        var hasMoreRaised = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VideosViewModel.Items)) hasMoreWhenItemsChanged.Add(vm.HasMore);
            if (e.PropertyName == nameof(VideosViewModel.HasMore)) hasMoreRaised++;
        };
        await vm.LoadAsync();
        Assert.Equal(30, vm.Items.Count);
        Assert.True(vm.HasMore);
        Assert.True(hasMoreWhenItemsChanged.Last());
        Assert.True(hasMoreRaised > 0);
    }

    [Fact]
    public async Task EveryPublishedVideoLoadsPageByPageAndMatchesItsCount()
    {
        var vm = await OwnerAsync();
        vm.ShowStatus(StudioContentStatus.Published);
        await vm.LoadAsync();
        var published = vm.CountOf(StudioContentStatus.Published);
        Assert.Equal(64, published);
        for (var i = 0; i < 10 && vm.HasMore; i++) await vm.LoadMoreAsync();
        Assert.False(vm.HasMore);
        Assert.Equal(published, vm.Items.Count);
        Assert.Equal(published, vm.Items.Select(v => v.Id).Distinct().Count());
        Assert.Contains(vm.Items, v => !v.IsPublic);
        Assert.All(vm.Items, v => Assert.Equal(StudioContentStatus.Published, v.StudioStatus));
        // Every status adds up to the channel's 73
        Assert.Equal(DemoOwnerChannel.VideoCount, StudioContent.Statuses.Sum(s => vm.CountOf(s) ?? 0));
    }

    [Theory]
    [InlineData(StudioContentStatus.Processing, 3)]
    [InlineData(StudioContentStatus.Failed, 2)]
    [InlineData(StudioContentStatus.Scheduled, 2)]
    [InlineData(StudioContentStatus.Drafts, 1)]
    [InlineData(StudioContentStatus.InReview, 1)]
    [InlineData(StudioContentStatus.NotApproved, 0)]
    public async Task AStatusPillListsThatStatusOnly(StudioContentStatus status, int count)
    {
        var vm = await OwnerAsync();
        vm.ShowStatus(status);
        for (var i = 0; i < 50 && (vm.IsLoading || vm.Status != status || (count > 0 && vm.Items.Count == 0)); i++) await Task.Delay(10);
        Assert.Equal(count, vm.Items.Count);
        Assert.Equal(count, vm.CountOf(status));
        Assert.All(vm.Items, v => Assert.Equal(status, v.StudioStatus));
        Assert.Equal(count == 0, vm.ShowEmpty);
        Assert.Equal("studio.videos.empty." + StudioContent.Wire(status), vm.EmptyKey);
    }

    [Fact]
    public async Task FiltersNarrowTheListAndClearFiltersBringsItBack()
    {
        var vm = await OwnerAsync();
        Assert.False(vm.IsFiltered);
        vm.Visibility = StudioVisibilityFilter.Private;
        for (var i = 0; i < 50 && (vm.IsLoading || vm.Items.Any(v => v.IsPublic)); i++) await Task.Delay(10);
        Assert.True(vm.IsFiltered);
        Assert.NotEmpty(vm.Items);
        Assert.All(vm.Items, v => Assert.False(v.IsPublic));
        Assert.Equal("studio.videos.empty.filtered", vm.EmptyKey);

        vm.ClearFilters();
        for (var i = 0; i < 50 && (vm.IsLoading || vm.Items.All(v => !v.IsPublic)); i++) await Task.Delay(10);
        Assert.False(vm.IsFiltered);
        Assert.Contains(vm.Items, v => v.IsPublic);
    }

    [Fact]
    public async Task RecentlyDeletedIsAPillOfItsOwn()
    {
        var vm = await OwnerAsync();
        Assert.True(vm.CanSeeDeleted);
        vm.ShowDeleted();
        Assert.True(vm.ShowingDeleted);
        vm.ShowStatus(StudioContentStatus.Published);
        Assert.False(vm.ShowingDeleted);
    }

    [Fact]
    public void ACardsChipIsItsStatusThenItsVisibility()
    {
        Assert.Equal("studio.videos.status.draft", VideoBadge.Of(new StudioVideo { StudioStatus = StudioContentStatus.Drafts }).Key);
        Assert.Equal(VideoBadge.Tone.Bad, VideoBadge.Of(new StudioVideo { StudioStatus = StudioContentStatus.NotApproved }).Tone);
        Assert.Equal("studio.upload.visibility.private", VideoBadge.Of(new StudioVideo { StudioStatus = StudioContentStatus.Published, IsPublic = false }).Key);
        Assert.Equal("studio.videos.status.processing", VideoBadge.Of(new StudioVideo { Status = StudioVideoStatus.Processing }).Key);
    }

    private const string DeletedRoute = "GET /api/channels/{id}/content/deleted";

    /// <summary>The owner's demo answers, with a hook that can hold or fail a call first.</summary>
    private sealed class HookedTransport : IApiTransport
    {
        private readonly DemoTransport _demo = new(language: "en", owner: true);

        public Func<ApiRequest, Task>? Before;

        public async Task<string> SendAsync(ApiRequest request, CancellationToken cancellationToken = default)
        {
            if (Before is { } before) await before(request);
            return await _demo.SendAsync(request, cancellationToken);
        }

        public Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, int limit, CancellationToken cancellationToken = default) =>
            _demo.SuggestAsync(text, channelId, limit, cancellationToken);
    }

    [Fact]
    public async Task OnlyARefusalHidesRecentlyDeleted()
    {
        var t = new HookedTransport();
        var vm = await OwnerAsync(t);
        vm.ShowDeleted();

        // Busy, offline or a server error: the pill and the open list stay.
        foreach (var failure in new Exception[] { new RateLimitedException(TimeSpan.FromSeconds(5)), new StudioApiException("offline"), new StudioApiException("boom", 500) })
        {
            t.Before = r => r.OperationId == DeletedRoute ? Task.FromException(failure) : Task.CompletedTask;
            await vm.LoadDeletedAsync();
            Assert.True(vm.CanSeeDeleted);
            Assert.True(vm.ShowingDeleted);
        }

        // 403: Recently deleted is not this account's.
        t.Before = r => r.OperationId == DeletedRoute ? Task.FromException(new StudioApiException("forbidden", 403)) : Task.CompletedTask;
        await vm.LoadDeletedAsync();
        Assert.False(vm.CanSeeDeleted);
        Assert.False(vm.ShowingDeleted);
    }

    [Fact]
    public async Task AnOlderPagesFailureDoesNotShowOnTheNewerList()
    {
        var t = new HookedTransport();
        var vm = await OwnerAsync(t);
        Assert.True(vm.HasMore);
        var release = new TaskCompletionSource();
        t.Before = async r =>
        {
            if (r.OperationId != ContentRoute || !r.Query.ContainsKey("cursor")) return;
            await release.Task;
            throw new StudioApiException("boom", 500);
        };
        var more = vm.LoadMoreAsync();
        vm.Visibility = StudioVisibilityFilter.Private;
        for (var i = 0; i < 50 && (vm.IsLoading || vm.Items.Any(v => v.IsPublic)); i++) await Task.Delay(10);
        Assert.NotEmpty(vm.Items);

        release.SetResult();
        await more;
        Assert.Null(vm.ErrorKey);
        Assert.NotEmpty(vm.Items);
        Assert.All(vm.Items, v => Assert.False(v.IsPublic));
    }

    [Fact]
    public async Task ASearchLeavesRecentlyDeleted()
    {
        var vm = await OwnerAsync();
        vm.ShowDeleted();
        vm.Search.Submit("khutbah");
        Assert.False(vm.ShowingDeleted);
        Assert.Equal("khutbah", vm.Query);
    }

    [Fact]
    public async Task AnotherChannelsPillsWaitForItsOwnCounts()
    {
        var t = new HookedTransport();
        var (vm, shell) = await OwnerAndShellAsync(t);
        Assert.NotNull(vm.Counts);
        var release = new TaskCompletionSource();
        t.Before = r => r.OperationId == "GET /api/channels/{id}/content/summary" ? release.Task : Task.CompletedTask;
        shell.SelectChannel(shell.Channels.First(c => c.Id != shell.ActiveChannel!.Id));
        Assert.Null(vm.Counts);
        Assert.Null(vm.CountOf(StudioContentStatus.Published));
        release.SetResult();
        for (var i = 0; i < 50 && vm.Counts == null; i++) await Task.Delay(10);
        Assert.NotNull(vm.Counts);
    }
}
