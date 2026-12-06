using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Replace titles with suggestions, the row actions, bulk schedule, "Select all matching" and processing again.</summary>
public sealed class BulkActionsTests
{
    private static CaptionTitlePreview Ready(string id, bool handSet = false) => new()
    {
        VideoId = id,
        Status = CaptionTitlePreviewStatus.Ready,
        Current = new Dictionary<string, string> { ["en"] = "Old " + id },
        Suggestion = new Dictionary<string, string> { ["en"] = "New " + id },
        HandSet = handSet,
        Review = "r-" + id,
    };

    private static CaptionTitleJob Job(string status, params (string Id, string Status)[] items) => new()
    {
        Id = "job1",
        Status = status,
        Total = 3,
        Items = items.Select(i => new CaptionTitleJobItem(i.Id, i.Status)).ToList(),
    };

    [Fact]
    public async Task HandSetTitlesStartUntickedAndSkippedOnesAreStillSent()
    {
        var api = new FakeBulk
        {
            Previews = new[] { Ready("a"), Ready("b", handSet: true), new CaptionTitlePreview { VideoId = "c", Status = CaptionTitlePreviewStatus.NoSuggestion } },
        };
        api.Jobs.Enqueue(Job("succeeded", ("a", "replaced"), ("c", "no_suggestion")));
        var vm = new CaptionTitlesViewModel(api, "c1", new[] { "a", "b", "c" });
        await vm.LoadAsync();
        Assert.Equal(2, vm.Shown.Count);
        Assert.Equal(1, vm.Skipped);
        Assert.True(vm.IsChecked("a"));
        Assert.False(vm.IsChecked("b"));
        var finished = 0;
        vm.Finished += (_, _) => finished++;
        await vm.ApplyAsync();
        var items = Assert.Single(api.Applied);
        Assert.Equal(new[] { "a", "c" }, items.Select(i => i.VideoId));
        Assert.Equal("r-a", items[0].Review);
        Assert.Null(items[1].Review);
        Assert.Equal(1, vm.Replaced);
        Assert.Equal(1, vm.Absent);
        Assert.Equal(1, finished);
    }

    [Fact]
    public async Task ARunningJobIsFollowedUntilItEnds()
    {
        var api = new FakeBulk { Previews = new[] { Ready("a") } };
        api.Jobs.Enqueue(Job("running"));
        api.Jobs.Enqueue(Job("running", ("a", "replaced")));
        api.Jobs.Enqueue(Job("failed", ("a", "replaced"), ("b", "failed")));
        api.Jobs.Enqueue(Job("succeeded", ("a", "replaced"), ("b", "replaced")));
        var delays = 0;
        var vm = new CaptionTitlesViewModel(api, "c1", new[] { "a" }, (_, _) =>
        {
            delays++;
            return Task.CompletedTask;
        }, () => "op-" + delays);
        await vm.LoadAsync();
        await vm.ApplyAsync();
        await vm.PollAsync();
        Assert.Equal(2, delays);
        Assert.False(vm.IsRunning);
        Assert.Equal(1, vm.Failures);
        Assert.True(vm.CanRetry);
        await vm.RetryAsync();
        Assert.Single(api.Retries);
        Assert.Equal(2, vm.Replaced);
        Assert.False(vm.CanRetry);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(0)]
    public async Task FollowingStopsWhenTheJobIsGoneOrSignInIsNeeded(int status)
    {
        var api = new FakeBulk { Previews = new[] { Ready("a") } };
        api.Jobs.Enqueue(Job("running"));
        var vm = new CaptionTitlesViewModel(api, "c1", new[] { "a" }, (_, _) => Task.CompletedTask);
        await vm.LoadAsync();
        api.JobError = status == 0 ? new AuthRequiredException("sign in") : StudioApiException.FromServer("gone", status, "not_found");
        // Applying starts following the running job; the first refusal ends it
        await vm.ApplyAsync();
        Assert.Equal(1, api.JobReads);
        Assert.Equal("failed", vm.Error);
    }

    [Fact]
    public async Task UndoOfATitleChangedSinceSaysSo()
    {
        var api = new FakeBulk { Previews = new[] { Ready("a") } };
        api.Jobs.Enqueue(Job("succeeded", ("a", "replaced")));
        var vm = new CaptionTitlesViewModel(api, "c1", new[] { "a" });
        await vm.LoadAsync();
        await vm.ApplyAsync();
        api.UndoTitleError = StudioApiException.FromServer("changed", 409, "title_changed");
        await vm.UndoAsync("a");
        Assert.Equal("title_changed", vm.Error);
        Assert.False(vm.IsUndone("a"));
        api.UndoTitleError = null;
        await vm.UndoAsync("a");
        Assert.True(vm.IsUndone("a"));
        Assert.Null(vm.Error);
    }

    [Fact]
    public async Task CaptionTitleRoutesCarryTheChannelAndAction()
    {
        var t = new FakeTransport();
        t.Responses["POST /api/videos/bulk/caption-titles"] = r => r.BodyJson!.Contains("\"preview\"")
            ? FakeTransport.Json(new { success = true, result = new { preview = new object[] { new { videoId = "a", status = "ready", current = new { en = "x" }, suggestion = new { en = "y", ar = "ص" }, handSet = true, review = "d" } } } })
            : FakeTransport.Json(new { success = true, result = new { job = new { id = "j1", status = "running", total = 2, items = new object[] { new { videoId = "a", status = "replaced" } } } } });
        var client = new StudioApiClient(t);
        var ids = Enumerable.Range(0, 30).Select(i => "v" + i).ToList();
        var preview = await client.PreviewCaptionTitlesAsync("c1", ids);
        // Two batches of up to 24
        Assert.Equal(2, t.Calls("POST /api/videos/bulk/caption-titles").Count);
        Assert.Equal("ص", preview[0].Suggestion["ar"]);
        Assert.True(preview[0].HandSet);
        var job = await client.ApplyCaptionTitlesAsync("c1", "op", new[] { new CaptionTitleChoice("a", "d", overwrite: true) });
        Assert.True(job.IsRunning);
        Assert.Equal("replaced", job.Items[0].Status);
        using var body = JsonDocument.Parse(t.Calls("POST /api/videos/bulk/caption-titles").Last().BodyJson!);
        Assert.Equal("apply", body.RootElement.GetProperty("action").GetString());
        Assert.Equal("c1", body.RootElement.GetProperty("channelId").GetString());
        Assert.True(body.RootElement.GetProperty("items")[0].GetProperty("overwrite").GetBoolean());
    }

    [Fact]
    public async Task RowAndScheduleRoutes()
    {
        var t = new FakeTransport();
        t.Responses["POST /api/videos/bulk-schedule"] = _ => FakeTransport.Json(new { success = true, summary = new { total = 2, succeeded = 1, failed = 1 } });
        t.Responses["POST /api/channels/{id}/content/reprocess"] = _ => FakeTransport.Json(new { success = true, results = new object[] { new { videoId = "v1", outcome = "queued" } }, nextCursor = "c2" });
        var client = new StudioApiClient(t);
        var summary = await client.BulkScheduleAsync("c1", new[] { "v1", "v2" }, new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), 30, "Asia/Riyadh");
        Assert.Equal(1, summary.Failed);
        using (var doc = JsonDocument.Parse(Assert.Single(t.Calls("POST /api/videos/bulk-schedule")).BodyJson!))
        {
            Assert.Equal(30, doc.RootElement.GetProperty("intervalMinutes").GetInt32());
            Assert.Equal("Asia/Riyadh", doc.RootElement.GetProperty("timezone").GetString());
            Assert.StartsWith("2026-12-07T09:00:00", doc.RootElement.GetProperty("startAt").GetString());
        }

        await client.PublishNowAsync("c1", "v1");
        Assert.Equal("v1", Assert.Single(t.Calls("POST /api/videos/{id}/publish-now")).PathParams["id"]);
        await client.CancelScheduleAsync("c1", "v1");
        Assert.Single(t.Calls("DELETE /api/videos/{id}/schedule"));
        await client.RescheduleAsync("c1", "v1", DateTimeOffset.UtcNow.AddDays(1), "UTC");
        Assert.Contains("scheduledPublishDate", Assert.Single(t.Calls("PATCH /api/videos/{id}/schedule")).BodyJson);
        await client.AppealReviewAsync("c1", "v1", "Please look again");
        Assert.Contains("Please look again", Assert.Single(t.Calls("POST /api/videos/{id}/review/appeal")).BodyJson);
        await client.ResubmitReviewAsync("c1", "v1");
        Assert.Single(t.Calls("POST /api/videos/{id}/review/resubmit"));
        var page = await client.ReprocessAsync("c1", null, null);
        Assert.Contains("\"all\":true", t.Calls("POST /api/channels/{id}/content/reprocess")[0].BodyJson);
        Assert.Equal("queued", page.Results[0].Value);
    }

    // ---- Row actions -------------------------------------------------------------------------------------------------

    private static StudioChannel Channel(params string[] caps) => new("c1", "C", null, null, true, ChannelRole.Editor, caps, false);

    private static readonly string[] All = { "video.edit", "video.schedule", "video.delete", "analytics.view", "video.upload" };

    [Fact]
    public void RowActionsFollowTheStatusAndRole()
    {
        var all = Channel(All);
        Assert.Equal(new[] { RowAction.Edit, RowAction.View, RowAction.Analytics, RowAction.CopyLink, RowAction.Schedule, RowAction.Delete },
            RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Published }, all));
        Assert.DoesNotContain(RowAction.Schedule, RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Published, IsPublic = true }, all));
        Assert.Equal(new[] { RowAction.Edit, RowAction.Reschedule, RowAction.PublishNow, RowAction.CancelSchedule, RowAction.Delete },
            RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Scheduled }, all));
        // Held for its premiere: nothing about its time
        Assert.Equal(new[] { RowAction.Edit, RowAction.Delete }, RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Scheduled, PremiereHeld = true }, all));
        Assert.Equal(new[] { RowAction.ProcessAgain, RowAction.Edit, RowAction.Delete },
            RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Failed, FailureKind = "upload", FailureRecovery = "process_again" }, all));
        Assert.Equal(new[] { RowAction.Edit, RowAction.Delete },
            RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Failed, FailureKind = "upload", FailureRecovery = "upload_again" }, all, uploadOn: false));
        Assert.Equal(new[] { RowAction.Edit, RowAction.Resubmit, RowAction.Delete },
            RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.NotApproved, AppealUsed = true }, all));
        Assert.Equal(new[] { RowAction.Delete }, RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Processing }, all));
        // A viewer of the channel's analytics only
        Assert.Equal(new[] { RowAction.View, RowAction.Analytics, RowAction.CopyLink }, RowActions.For(new StudioVideo { StudioStatus = StudioContentStatus.Published }, Channel("analytics.view")));
        Assert.Equal("studio.videos.actions.publishNow", RowActions.Key(RowAction.PublishNow));
    }

    [Fact]
    public void LinksOpenTheSiteOfTheEnvironment()
    {
        Assert.Equal("https://qa.alummahnow.net/ar/studio/c1/content/videos/v1/analytics", VideoLinks.Analytics("v1", "c1", ShortLinks.QaHost, "ar"));
        Assert.Equal("https://alummahnow.net/en/studio/c1/content/videos/v1/analytics", VideoLinks.Analytics("v1", "c1", ShortLinks.ProdHost, "en"));
        Assert.Null(VideoLinks.Analytics("../x", "c1", ShortLinks.ProdHost, "en"));
        Assert.NotNull(VideoLinks.Watch("v1", ShortLinks.ProdHost, "en"));
    }

    [Fact]
    public void ReprocessNoticeSaysHowManyThenEachOtherOutcome()
    {
        var parts = VideosViewModel.ReprocessNotice(new[] { "queued", "queued", "cooldown", "cooldown", "upload_again" }, bulk: true);
        Assert.Equal(new[] { "studio.videos.reprocess.bulkQueued", "studio.videos.reprocess.cooldown", "studio.videos.reprocess.upload_again" }, parts.Select(p => p.Key));
        Assert.Equal(2, parts[0].Args[0]);
        Assert.Equal("studio.videos.reprocess.queued", VideosViewModel.ReprocessNotice(new[] { "queued" }, bulk: false).Single().Key);
        Assert.Equal("studio.videos.reprocess.noEligible", VideosViewModel.ReprocessNotice(Array.Empty<string>(), bulk: true).Single().Key);
    }

    // ---- The list ----------------------------------------------------------------------------------------------------

    private static async Task<VideosViewModel> OwnerAsync()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var api = new StudioApiClient(new DemoTransport(language: "en", owner: true));
        var shell = new StudioShellViewModel(accounts, api);
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        return vm;
    }

    [Fact]
    public async Task SelectAllMatchingReadsEveryPage()
    {
        var vm = await OwnerAsync();
        vm.SelectAll(true);
        Assert.True(vm.AllShownSelected);
        if (vm.HasMore)
        {
            Assert.True(vm.CanSelectAllMatching);
            await vm.SelectAllMatchingAsync();
            Assert.Equal(vm.CountOf(vm.Status), vm.Selected.Count);
            Assert.False(vm.CanSelectAllMatching);
        }

        Assert.Equal(vm.Selected.Count, vm.SelectedVideos.Count);
        vm.SelectAll(false);
        Assert.Empty(vm.Selected);
    }

    [Fact]
    public async Task TheBulkPanelIsMadeForTheSelection()
    {
        var vm = await OwnerAsync();
        Assert.Null(vm.CreateBulkEdit("en"));
        vm.SetSelected(vm.Items[0].Id, true);
        var bulk = vm.CreateBulkEdit("en");
        Assert.NotNull(bulk);
        Assert.Equal(1, bulk!.Count);
        bulk.Tick(BulkField.Comments, true);
        await bulk.ApplyAsync();
        Assert.Equal(1, bulk.Succeeded);
    }

    [Fact]
    public async Task ANoticeOfSeveralSentences()
    {
        var vm = await OwnerAsync();
        vm.Notify(new NoticePart("a", 2), new NoticePart("b"));
        Assert.Equal("a:2 b:", vm.NoticeText((k, args) => k + ":" + string.Join(",", args)));
        // A later notice by its key alone replaces all of it
        vm.NoticeKey = "studio.videos.saved";
        Assert.Equal("studio.videos.saved:", vm.NoticeText((k, args) => k + ":" + string.Join(",", args)));
    }
}
