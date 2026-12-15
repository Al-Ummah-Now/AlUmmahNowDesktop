using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The Videos page's one filter bar (owner 2026-12-15, web docs/studio/VIDEO-FILTERS.md): All is the default status,
/// every filter (status included) is a removable chip once set, choosing the chosen value again deselects it, Clear all
/// resets status and filters but never the sort, Needs attention and Has duplicates come with their counts, and an older
/// server is offered none of what it cannot do.
/// </summary>
public sealed class VideoFilterBarTests
{
    private const string ContentRoute = "GET /api/channels/{id}/content";
    private const string SummaryRoute = "GET /api/channels/{id}/content/summary";

    private static async Task<VideosViewModel> DemoAsync(IApiTransport? transport = null, bool owner = false)
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var api = new StudioApiClient(transport ?? new DemoTransport(language: "en", owner: owner));
        var shell = new StudioShellViewModel(accounts, api);
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        return vm;
    }

    /// <summary>Waits for the reload a change started (the view model starts it without awaiting).</summary>
    private static async Task SettleAsync(VideosViewModel vm)
    {
        for (var i = 0; i < 200 && vm.IsLoading; i++) await Task.Delay(5);
    }

    [Fact]
    public async Task AllIsTheDefaultStatusWithItsCount()
    {
        var vm = await DemoAsync(owner: true);
        Assert.Equal(StudioContentStatus.All, vm.Status);
        Assert.Equal(StudioContentStatus.All, vm.DefaultStatus);
        Assert.False(vm.StatusIsSet);
        Assert.Equal(DemoOwnerChannel.VideoCount, vm.ListCount(StudioContentStatus.All));
        var first = vm.ListChoices[0];
        Assert.Equal(StudioContentStatus.All, first.Status);
        Assert.True(first.Selected);
        Assert.Equal(DemoOwnerChannel.VideoCount, first.Count);
        // Every status of the channel is in the All list
        for (var i = 0; i < 10 && vm.HasMore; i++) await vm.LoadMoreAsync();
        Assert.Equal(DemoOwnerChannel.VideoCount, vm.Items.Count);
        Assert.Contains(vm.Items, v => v.StudioStatus == StudioContentStatus.Failed);
        Assert.Contains(vm.Items, v => v.StudioStatus == StudioContentStatus.Published);
    }

    [Fact]
    public async Task TheStatusMenuHasAllTheStatusesNeedsAttentionThenRecentlyDeletedApart()
    {
        var vm = await DemoAsync(owner: true);
        var choices = vm.ListChoices;
        Assert.Equal(
            new StudioContentStatus?[]
            {
                StudioContentStatus.All, StudioContentStatus.Published, StudioContentStatus.Scheduled, StudioContentStatus.Drafts,
                StudioContentStatus.Processing, StudioContentStatus.InReview, StudioContentStatus.NotApproved, StudioContentStatus.Failed,
                StudioContentStatus.NeedsAttention, null,
            },
            choices.Select(c => c.Status));
        Assert.True(choices[^1].SeparatorBefore);
        Assert.Null(choices[^1].Count);
        Assert.Equal("studio.videos.statuses.deleted", choices[^1].LabelKey);
        Assert.Equal("studio.videos.statuses.needs_attention", choices[^2].LabelKey);
        Assert.True(choices[^2].Count > 0);
    }

    [Fact]
    public async Task ChoosingTheChosenStatusAgainGoesBackToAll()
    {
        var vm = await DemoAsync(owner: true);
        vm.ChooseList(vm.ListChoices.Single(c => c.Status == StudioContentStatus.Drafts));
        await SettleAsync(vm);
        Assert.Equal(StudioContentStatus.Drafts, vm.Status);
        Assert.True(vm.StatusIsSet);
        Assert.Equal(1, vm.ChipCount);
        Assert.Equal("studio.videos.filters.chip", vm.StatusChipText.Key);

        vm.ChooseList(vm.ListChoices.Single(c => c.Selected));
        await SettleAsync(vm);
        Assert.Equal(StudioContentStatus.All, vm.Status);
        Assert.False(vm.StatusIsSet);

        // Recently deleted too
        vm.ChooseList(vm.ListChoices.Single(c => c.Status == null));
        Assert.True(vm.ShowingDeleted);
        Assert.True(vm.StatusIsSet);
        vm.ChooseList(vm.ListChoices.Single(c => c.Selected));
        Assert.False(vm.ShowingDeleted);
        Assert.Equal(StudioContentStatus.All, vm.Status);
    }

    [Fact]
    public async Task ChoosingTheChosenValueAgainDeselectsIt()
    {
        var vm = await DemoAsync();
        vm.Choose(VideoFilterKey.Visibility, 1);
        Assert.Equal(StudioVisibilityFilter.Public, vm.Visibility);
        Assert.Equal(new[] { VideoFilterKey.Visibility }, vm.ActiveFilters);
        vm.Choose(VideoFilterKey.Visibility, 1);
        Assert.Equal(StudioVisibilityFilter.All, vm.Visibility);
        Assert.Empty(vm.ActiveFilters);

        vm.Choose(VideoFilterKey.Duplicates, 0);
        Assert.True(vm.DuplicatesFilter);
        vm.Choose(VideoFilterKey.Duplicates, 0);
        Assert.False(vm.DuplicatesFilter);
    }

    [Fact]
    public async Task ChipsShowOnlyWhatIsSetAndEachRemovesOnlyItself()
    {
        var vm = await DemoAsync();
        Assert.Equal(0, vm.ChipCount);
        Assert.False(vm.CanClearAll);

        vm.Choose(VideoFilterKey.Type, 2);
        vm.Choose(VideoFilterKey.Uploaded, 2);
        vm.Choose(VideoFilterKey.Duplicates, 0);
        Assert.Equal(new[] { VideoFilterKey.Type, VideoFilterKey.Uploaded, VideoFilterKey.Duplicates }, vm.ActiveFilters);
        Assert.Equal(3, vm.ChipCount);
        Assert.True(vm.CanClearAll);

        var type = vm.ChipText(VideoFilterKey.Type);
        Assert.Equal("studio.videos.filters.chip", type.Key);
        Assert.Equal(new UiText("studio.videos.filters.type"), type.Args[0]);
        Assert.Equal(new UiText("studio.videos.filters.shorts"), type.Args[1]);
        Assert.Equal(new UiText("studio.videos.filters.uploaded30d"), vm.ChipText(VideoFilterKey.Uploaded).Args[1]);
        // A yes/no filter's chip is its name
        Assert.Equal(new UiText("studio.videos.filters.duplicates"), vm.ChipText(VideoFilterKey.Duplicates));

        vm.ClearFilter(VideoFilterKey.Uploaded);
        Assert.Equal(new[] { VideoFilterKey.Type, VideoFilterKey.Duplicates }, vm.ActiveFilters);
        Assert.Equal(StudioTypeFilter.Shorts, vm.Type);
    }

    [Fact]
    public async Task ClearAllResetsStatusFiltersAndSearchButNotTheSort()
    {
        var vm = await DemoAsync();
        vm.ChooseSort(StudioSort.Views);
        vm.ShowStatus(StudioContentStatus.Published);
        vm.Choose(VideoFilterKey.Visibility, 2);
        vm.Choose(VideoFilterKey.Language, 1);
        vm.Query = "khutbah";
        vm.ClearFilters();
        await SettleAsync(vm);
        Assert.Equal(StudioContentStatus.All, vm.Status);
        Assert.Empty(vm.ActiveFilters);
        Assert.Equal("", vm.Query);
        Assert.False(vm.CanClearAll);
        Assert.Equal(StudioSort.Views, vm.Sort);
    }

    [Fact]
    public async Task EveryFilterReachesTheApiWithWebsNames()
    {
        var t = new FakeTransport();
        t.Responses[ContentRoute] = _ => FakeTransport.Json(new { success = true, result = new { items = Array.Empty<object>(), cursor = (string?)null } });
        await new StudioApiClient(t).ListContentAsync(new StudioContentQuery
        {
            ChannelId = "c1",
            Status = StudioContentStatus.NeedsAttention,
            Uploaded = StudioUploadedFilter.Last90Days,
            HasDuplicates = true,
            HasTitleSuggestion = true,
        });
        var call = Assert.Single(t.Calls(ContentRoute));
        Assert.Equal("needs_attention", call.Query["status"]);
        Assert.Equal("90d", call.Query["uploaded"]);
        Assert.Equal("true", call.Query["duplicates"]);
        Assert.Equal("true", call.Query["hasTitleSuggestion"]);

        await new StudioApiClient(t).ListContentAsync(new StudioContentQuery { ChannelId = "c1", Status = StudioContentStatus.All });
        var plain = t.Calls(ContentRoute).Last();
        Assert.Equal("all", plain.Query["status"]);
        // Defaults are left out, as web leaves them out
        Assert.False(plain.Query.ContainsKey("uploaded"));
        Assert.False(plain.Query.ContainsKey("duplicates"));
    }

    [Fact]
    public async Task TheSummaryCountsAllNeedsAttentionAndDuplicates()
    {
        var t = new FakeTransport();
        t.Responses[SummaryRoute] = _ => FakeTransport.Json(new
        {
            success = true,
            result = new { counts = new { published = 9, scheduled = 1, drafts = 1, processing = 1, in_review = 0, not_approved = 1, failed = 0, all = 13, needs_attention = 4, duplicates = 2 } },
        });
        var counts = await new StudioApiClient(t).ContentCountsAsync("c1");
        Assert.True(counts.KnowsAttention);
        Assert.True(counts.KnowsAll);
        Assert.Equal(13, counts[StudioContentStatus.All]);
        Assert.Equal(4, counts[StudioContentStatus.NeedsAttention]);
        Assert.Equal(2, counts.Duplicates);
    }

    [Fact]
    public async Task RowsCarryTheirReasonsInOrderAndTheirDuplicateGroup()
    {
        var t = new FakeTransport();
        t.Responses[ContentRoute] = _ => FakeTransport.Json(new
        {
            success = true,
            result = new
            {
                items = new object[]
                {
                    new { id = "v1", title = "One", channelId = "c1", studioStatus = "published", attention = new[] { "duplicate", "caption_failed", "from_a_newer_server" }, duplicateGroupId = "g1" },
                    new { id = "v2", title = "Two", channelId = "c1", studioStatus = "needs_attention" },
                },
                cursor = (string?)null,
            },
        });
        var page = await new StudioApiClient(t).ListContentAsync(new StudioContentQuery { ChannelId = "c1", Status = StudioContentStatus.NeedsAttention });
        Assert.Equal(new[] { StudioAttentionReason.CaptionFailed, StudioAttentionReason.Duplicate }, page.Items[0].Attention);
        Assert.Equal("g1", page.Items[0].DuplicateGroupId);
        Assert.Empty(page.Items[1].Attention);
        // A list is never a video's own status
        Assert.Null(page.Items[1].StudioStatus);
    }

    [Fact]
    public void EachReasonOpensWhereItIsFixed()
    {
        Assert.Equal(new AttentionFix(AttentionFixKind.ShowList, StudioContentStatus.Failed), AttentionFix.For(StudioAttentionReason.Failed));
        Assert.Equal(new AttentionFix(AttentionFixKind.ShowList, StudioContentStatus.NotApproved), AttentionFix.For(StudioAttentionReason.NotApproved));
        Assert.Equal(new AttentionFix(AttentionFixKind.ShowList, StudioContentStatus.Processing), AttentionFix.For(StudioAttentionReason.Stuck));
        Assert.Equal(new AttentionFix(AttentionFixKind.Edit, Section: EditSection.Captions), AttentionFix.For(StudioAttentionReason.CaptionFailed));
        Assert.Equal(new AttentionFix(AttentionFixKind.Edit, Section: EditSection.Thumbnail), AttentionFix.For(StudioAttentionReason.MissingThumbnail));
        Assert.Equal(new AttentionFix(AttentionFixKind.Edit, Section: EditSection.Thumbnail), AttentionFix.For(StudioAttentionReason.ThumbnailMismatch));
        Assert.Equal(new AttentionFix(AttentionFixKind.Edit), AttentionFix.For(StudioAttentionReason.PlaceholderTitle));
        Assert.Equal(new AttentionFix(AttentionFixKind.Edit), AttentionFix.For(StudioAttentionReason.Delivery));
        Assert.Equal(new AttentionFix(AttentionFixKind.Duplicates), AttentionFix.For(StudioAttentionReason.Duplicate));
        foreach (var r in StudioAttention.Reasons) Assert.Equal(r, StudioAttention.Parse(StudioAttention.Wire(r)));
    }

    [Fact]
    public async Task NeedsAttentionAndHasDuplicatesListTheirVideos()
    {
        var vm = await DemoAsync();
        Assert.True(vm.ServerKnowsAttention);
        Assert.Equal(2, vm.DuplicatesCount);
        Assert.Contains(VideoFilterKey.Duplicates, vm.OfferedFilters);
        Assert.Equal(new UiText("studio.videos.filters.duplicatesCount", 2), vm.MenuText(VideoFilterKey.Duplicates));

        vm.Choose(VideoFilterKey.Duplicates, 0);
        await SettleAsync(vm);
        Assert.Equal(2, vm.Items.Count);
        Assert.All(vm.Items, v => Assert.Contains(StudioAttentionReason.Duplicate, v.Attention));
        Assert.All(vm.Items, v => Assert.Equal(DemoTransport.DemoDuplicateGroup, v.DuplicateGroupId));

        vm.ClearFilters();
        vm.ShowStatus(StudioContentStatus.NeedsAttention);
        await SettleAsync(vm);
        Assert.Equal(vm.AttentionCount, vm.Items.Count);
        Assert.All(vm.Items, v => Assert.NotEmpty(v.Attention));
        // Its rows keep their own status, so their actions are that status's
        Assert.All(vm.Items, v => Assert.NotNull(v.StudioStatus));
    }

    /// <summary>Today's production server: no all, needs_attention or duplicates. The bar offers none of them.</summary>
    [Fact]
    public async Task AnOlderServerFallsBackToPublishedAndOffersOnlyWhatItCanDo()
    {
        var t = new OlderServer();
        var vm = await DemoAsync(t);
        await SettleAsync(vm);
        Assert.Equal(StudioContentStatus.Published, vm.DefaultStatus);
        Assert.Equal(StudioContentStatus.Published, vm.Status);
        Assert.False(vm.StatusIsSet);
        Assert.Single(vm.Items);
        Assert.Null(vm.ErrorKey);
        Assert.False(vm.ServerKnowsAttention);
        Assert.DoesNotContain(vm.ListChoices, c => c.Status is StudioContentStatus.All or StudioContentStatus.NeedsAttention);
        Assert.DoesNotContain(VideoFilterKey.Uploaded, vm.OfferedFilters);
        Assert.DoesNotContain(VideoFilterKey.Duplicates, vm.OfferedFilters);
        Assert.Contains(VideoFilterKey.Visibility, vm.OfferedFilters);
        Assert.Empty(vm.Items[0].Attention);
    }

    /// <summary>The demo channel from a server before Needs attention: no all, needs_attention or duplicates.</summary>
    private sealed class OlderServer : IApiTransport
    {
        private readonly DemoTransport _demo = new(language: "en");

        public Task<string> SendAsync(ApiRequest request, CancellationToken cancellationToken = default)
        {
            if (request.OperationId == SummaryRoute)
            {
                return Task.FromResult(FakeTransport.Json(new
                {
                    success = true,
                    result = new { counts = new { published = 6, scheduled = 0, drafts = 0, processing = 1, in_review = 0, not_approved = 0, failed = 0 } },
                }));
            }

            if (request.OperationId == ContentRoute)
            {
                // zod refuses a status it does not know
                if (request.Query["status"] is "all" or "needs_attention") throw new StudioApiException("validation", 400);
                return Task.FromResult(FakeTransport.Json(new { success = true, result = new { items = new object[] { new { id = "v1", title = "One", channelId = "demo-c1", studioStatus = "published" } }, cursor = (string?)null } }));
            }

            return _demo.SendAsync(request, cancellationToken);
        }

        public Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, int limit, CancellationToken cancellationToken = default) =>
            _demo.SuggestAsync(text, channelId, limit, cancellationToken);
    }
}
