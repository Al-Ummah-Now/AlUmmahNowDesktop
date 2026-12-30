using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Comments;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Analytics;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio → Comments: the CoreBridge client's routes and bodies, and the view-model's web behaviour.</summary>
public sealed class StudioCommentsTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioCommentsClient _api;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();

    private const string CommentJson = """
        {"id":"k1","kind":"video","targetId":"v1","targetTitle":"Kahf","targetTitleLocalized":{"ar":"الكهف"},"targetUrlPath":"/video/v1",
         "parentId":null,"text":"Thanks","createdAt":"2026-12-01T10:00:00Z","author":{"userId":"u7","channelId":null,"displayName":"Sara","displayNameLocalized":{"ar":"سارة"}},
         "status":"published","isPinned":true,"isHearted":false,"repliesCount":2,"hasChannelReply":false}
        """;

    public StudioCommentsTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioCommentsClient(_http);
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u9", name = "Masjid Media Team", isMain = false, role = "editor", capabilities = new[] { "video.upload" } },
                new { id = "c3", userId = "u9", name = "Moderators", isMain = false, role = "moderator", capabilities = new[] { "comment.moderate" } },
            },
        });
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        _accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task ListSendsTheWebQueryAndReadsThePage()
    {
        _server.Routes["GET /v1/api/channels/c1/comments"] = _ => FakeHttpServer.Answer.Json(200, "{\"success\":true,\"items\":[" + CommentJson + "],\"nextCursor\":\"20\",\"total\":31,\"indexing\":true}");
        var page = await _api.ListCommentsAsync("c1", new StudioCommentQuery { Tab = StudioCommentTab.Held, Search = " salam ", Target = "video:v1", NoReply = true, HasLink = true, Cursor = "20" });

        var seen = Assert.Single(_server.Requests);
        Assert.Equal("c1", seen.Headers["channelId"]);
        Assert.Contains("tab=held", seen.Query);
        Assert.Contains("q=salam", seen.Query);
        Assert.Contains("target=video%3Av1", seen.Query);
        Assert.Contains("noReply=1", seen.Query);
        Assert.Contains("hasLink=1", seen.Query);
        Assert.Contains("cursor=20", seen.Query);
        Assert.Contains("limit=20", seen.Query);

        var c = Assert.Single(page.Items);
        Assert.Equal("k1", c.Id);
        Assert.Equal(StudioCommentKind.Video, c.Kind);
        Assert.Equal("الكهف", c.TitleIn("ar"));
        Assert.Equal("Kahf", c.TitleIn("en"));
        Assert.Equal("سارة", c.AuthorIn("ar"));
        Assert.Equal("u7", c.AuthorUserId);
        Assert.True(c.IsPinned);
        Assert.Equal(2, c.RepliesCount);
        Assert.True(c.IsTopLevel);
        Assert.Equal("video:v1", c.TargetKey);
        Assert.Equal("20", page.NextCursor);
        Assert.Equal(31, page.Total);
        Assert.True(page.Indexing);
    }

    [Fact]
    public async Task BulkSendsKindTargetAndCommentAndReadsResults()
    {
        _server.Routes["POST /v1/api/channels/c1/comments/bulk"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true,"results":[{"commentId":"k1","ok":true},{"commentId":"k2","ok":false,"error":"held_by_moderation"}]}""");
        var comments = new[]
        {
            new StudioComment { Id = "k1", Kind = StudioCommentKind.Video, TargetId = "v1" },
            new StudioComment { Id = "k2", Kind = StudioCommentKind.Post, TargetId = "p1" },
        };
        var results = await _api.ActOnCommentsAsync("c1", StudioCommentAction.Approve, comments);

        var seen = Assert.Single(_server.Requests);
        using var body = JsonDocument.Parse(seen.Text);
        Assert.Equal("approve", body.RootElement.GetProperty("action").GetString());
        var items = body.RootElement.GetProperty("items");
        Assert.Equal("post", items[1].GetProperty("kind").GetString());
        Assert.Equal("p1", items[1].GetProperty("targetId").GetString());
        Assert.Equal("k2", items[1].GetProperty("commentId").GetString());
        Assert.True(results[0].Ok);
        Assert.Equal("held_by_moderation", results[1].Error);
    }

    [Fact]
    public async Task EveryDecisionNamesTheTextItWasMadeOn()
    {
        _server.Routes["GET /v1/api/channels/c1/comments"] = _ => FakeHttpServer.Answer.Json(200, """
            {"success":true,"total":1,"items":[{"id":"k1","kind":"post","targetId":"p1","text":"New","publicText":"Old","textVersion":"3f2a","status":"held","author":{"userId":"u7"}}]}
            """);
        _server.Routes["POST /v1/api/channels/c1/comments/bulk"] = _ => FakeHttpServer.Answer.Json(200, """
            {"success":true,"results":[{"commentId":"k1","ok":false,"error":"text_changed","current":{"text":"Newer","publicText":"Old","textVersion":"77c1"}}]}
            """);
        var comment = Assert.Single((await _api.ListCommentsAsync("c1", new StudioCommentQuery { Tab = StudioCommentTab.Held })).Items);
        Assert.Equal("Old", comment.PublicText);

        foreach (var (action, key) in new[] { (StudioCommentAction.Approve, "approve"), (StudioCommentAction.Remove, "remove"), (StudioCommentAction.DiscardEdit, "discard_edit") })
        {
            var result = Assert.Single(await _api.ActOnCommentsAsync("c1", action, new[] { comment }));
            Assert.Equal(("Newer", "Old", "77c1"), (result.Current!.Text, result.Current.PublicText, result.Current.TextVersion));
            using var body = JsonDocument.Parse(_server.Requests.Last().Text);
            Assert.Equal(key, body.RootElement.GetProperty("action").GetString());
            Assert.Equal("3f2a", body.RootElement.GetProperty("items")[0].GetProperty("textVersion").GetString());
        }
    }

    [Fact]
    public async Task ATextChangedMeanwhileIsShownToDecideOnAgain()
    {
        var (_, vm, _) = await CreateAsync();
        vm.Tab = StudioCommentTab.Held;
        await vm.LoadAsync();
        var read = vm.Items.Single(vm.CanKeepText);
        vm.Toggle(read);
        await vm.BulkApproveAsync();
        var now = vm.Items.Single(c => c.Id == read.Id);
        Assert.NotEqual(read.Text, now.Text);
        Assert.Equal(read.PublicText, now.PublicText);
        Assert.True(vm.HasChanged(now));
        Assert.Empty(vm.Selected);
        Assert.Equal("studio.comments.textChanged", vm.NoticeKey);

        await vm.ApproveAsync(now);
        Assert.Equal("studio.comments.done.approve", vm.NoticeKey);
        Assert.DoesNotContain(vm.Items, c => c.Id == read.Id);
    }

    [Fact]
    public async Task KeepingTheCurrentTextLeavesTheCommentUpWithIt()
    {
        var (_, vm, _) = await CreateAsync();
        vm.Tab = StudioCommentTab.Held;
        await vm.LoadAsync();
        var edited = vm.Items.Single(vm.CanKeepText);
        await vm.KeepTextAsync(edited);
        Assert.Equal("studio.comments.done.discard_edit", vm.NoticeKey);
        Assert.DoesNotContain(vm.Items, c => c.Id == edited.Id);

        vm.Tab = StudioCommentTab.Inbox;
        await vm.LoadAsync();
        Assert.Equal(edited.PublicText, vm.Items.Single(c => c.Id == edited.Id).Text);
    }

    [Fact]
    public async Task BulkRefusesMoreThanFifty()
    {
        var many = Enumerable.Range(0, 51).Select(i => new StudioComment { Id = "k" + i, TargetId = "v" }).ToList();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _api.ActOnCommentsAsync("c1", StudioCommentAction.Remove, many));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task RepliesGoUnderTheTopLevelCommentOnVideosAndPosts()
    {
        _server.Routes["POST /v1/api/videos/v1/comments"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"comment":{"id":"r1"}}}""");
        _server.Routes["POST /v1/api/community/channels/c1/posts/p1/comments"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true}""");

        await _api.ReplyAsync("c1", new StudioComment { Id = "k2", ParentId = "k1", Kind = StudioCommentKind.Video, TargetId = "v1" }, "  Wa iyyakum  ");
        await _api.ReplyAsync("c1", new StudioComment { Id = "k3", Kind = StudioCommentKind.Post, TargetId = "p1" }, "Thanks");

        var all = _server.Requests.ToArray();
        using var video = JsonDocument.Parse(all[0].Text);
        Assert.Equal("Wa iyyakum", video.RootElement.GetProperty("text").GetString());
        Assert.Equal("k1", video.RootElement.GetProperty("parentCommentId").GetString());
        Assert.Equal("c1", all[0].Headers["channelId"]);
        using var post = JsonDocument.Parse(all[1].Text);
        Assert.Equal("Thanks", post.RootElement.GetProperty("content").GetString());
        Assert.Equal("k3", post.RootElement.GetProperty("parentCommentId").GetString());
    }

    [Fact]
    public async Task BlocksListAddAndRemove()
    {
        _server.Routes["GET /v1/api/channels/c1/blocks"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true,"items":[{"userId":"u5","displayName":"Ads","blockedAt":"2026-12-01T00:00:00Z"}]}""");
        _server.Routes["POST /v1/api/channels/c1/blocks"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true}""");
        _server.Routes["DELETE /v1/api/channels/c1/blocks/u5"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true}""");

        var list = await _api.ListBlocksAsync("c1");
        Assert.Equal("Ads", Assert.Single(list).DisplayName);
        await _api.BlockAsync("c1", "u7");
        await _api.UnblockAsync("c1", "u5");
        var add = _server.Requests.ToArray()[1];
        using var body = JsonDocument.Parse(add.Text);
        Assert.Equal("u7", body.RootElement.GetProperty("userId").GetString());
    }

    [Fact]
    public async Task SummaryReadsCounts()
    {
        _server.Routes["GET /v1/api/channels/c1/comments/summary"] = _ => FakeHttpServer.Answer.Json(200, "{\"success\":true,\"inbox\":12,\"held\":3,\"removed\":1,\"recent\":[" + CommentJson + "]}");
        var s = await _api.CommentSummaryAsync("c1");
        Assert.Equal((12, 3, 1), (s.Inbox, s.Held, s.Removed));
        Assert.Single(s.Recent);
    }

    private async Task<(StudioShellViewModel Shell, CommentsViewModel Vm, DemoStudioComments Demo)> CreateAsync(Func<string, object[], Task<bool>>? confirm = null, SendPause? pause = null)
    {
        var api = new StudioApiClient(_transport);
        var shell = new StudioShellViewModel(_accounts, api);
        var demo = new DemoStudioComments("en", () => new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var vm = new CommentsViewModel(shell, demo, (_, _) => Task.CompletedTask, pause) { Confirm = confirm ?? ((_, _) => Task.FromResult(true)), Language = () => "en" };
        await shell.InitializeAsync();
        await vm.LoadAsync();
        return (shell, vm, demo);
    }

    [Fact]
    public async Task OwnCommentsOfferNoReportOrBlock()
    {
        var (_, vm, _) = await CreateAsync();
        StudioComment By(string userId, string? channelId) => new() { Id = "k-" + userId, AuthorUserId = userId, AuthorChannelId = channelId, AuthorName = "Someone" };
        // Written by Noor herself, as herself or as any channel
        Assert.False(vm.CanReport(By("u1", null)));
        Assert.False(vm.CanBlock(By("u1", null)));
        Assert.False(vm.CanReport(By("u1", "ch-elsewhere")));
        // Written by another manager as a channel Noor manages: still her own
        Assert.False(vm.CanReport(By("u9", "c2")));
        Assert.False(vm.CanBlock(By("u9", "c2")));
        // Someone else's
        Assert.True(vm.CanReport(By("u7", null)));
        Assert.True(vm.CanBlock(By("u7", null)));
        Assert.True(vm.CanReport(By("u7", "ch-elsewhere")));
    }

    [Fact]
    public void ReadsTheChannelACommentWasWrittenAs()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(CommentJson.Replace("\"channelId\":null", "\"channelId\":\"c2\""));
        Assert.Equal("c2", StudioComment.Read(doc.RootElement).AuthorChannelId);
        using var person = System.Text.Json.JsonDocument.Parse(CommentJson);
        Assert.Null(StudioComment.Read(person.RootElement).AuthorChannelId);
    }

    [Fact]
    public async Task OpensOnTheInboxNewestFirst()
    {
        var (_, vm, _) = await CreateAsync();
        Assert.True(vm.IsAvailable);
        Assert.Equal(StudioCommentTab.Inbox, vm.Tab);
        Assert.Equal(6, vm.Items.Count);
        Assert.Equal("cm-1", vm.Items[0].Id);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task HeldTabLeavesSiteModerationHoldsUnselectable()
    {
        var (_, vm, _) = await CreateAsync();
        vm.Tab = StudioCommentTab.Held;
        await vm.LoadAsync();
        Assert.Equal(4, vm.Items.Count);
        var mod = vm.Items.Single(c => c.HeldByModeration);
        Assert.False(vm.CanApprove(mod));
        Assert.False(vm.CanRemove(mod));
        Assert.False(vm.CanReply(mod));
        vm.ToggleAll();
        Assert.Equal(3, vm.Selected.Count);
        Assert.DoesNotContain(mod.Id, vm.Selected);
        Assert.True(vm.CanBulkApprove);
        Assert.True(vm.CanBulkRemove);
        Assert.False(vm.CanBulkRestore);
    }

    [Fact]
    public async Task ApproveMovesTheCommentOutAndSaysSo()
    {
        var (_, vm, _) = await CreateAsync();
        vm.Tab = StudioCommentTab.Held;
        await vm.LoadAsync();
        var held = vm.Items.Single(c => c.Id == "cm-h1");
        await vm.ApproveAsync(held);
        Assert.DoesNotContain(vm.Items, c => c.Id == held.Id);
        Assert.Equal("studio.comments.done.approve", vm.NoticeKey);

        vm.Tab = StudioCommentTab.Inbox;
        await vm.LoadAsync();
        Assert.Contains(vm.Items, c => c.Id == held.Id);
    }

    [Fact]
    public async Task RemoveAsksFirstAndRestoreBringsItBack()
    {
        var asked = new List<string>();
        var answer = false;
        var (_, vm, _) = await CreateAsync((key, _) => { asked.Add(key); return Task.FromResult(answer); });
        var first = vm.Items[0];
        await vm.RemoveAsync(first);
        Assert.Equal("studio.comments.removeConfirm", Assert.Single(asked));
        Assert.Contains(vm.Items, c => c.Id == first.Id);

        answer = true;
        await vm.RemoveAsync(first);
        Assert.DoesNotContain(vm.Items, c => c.Id == first.Id);

        vm.Tab = StudioCommentTab.Removed;
        await vm.LoadAsync();
        var removed = vm.Items.Single(c => c.Id == first.Id);
        Assert.True(vm.CanRestore(removed));
        Assert.False(vm.CanReply(removed));
        await vm.RestoreAsync(removed);
        Assert.Equal("studio.comments.done.restore", vm.NoticeKey);
    }

    [Fact]
    public async Task BulkRemoveReportsCounts()
    {
        var (_, vm, _) = await CreateAsync();
        vm.Toggle(vm.Items[1]);
        vm.Toggle(vm.Items[2]);
        await vm.BulkRemoveAsync();
        Assert.Equal("studio.comments.bulk.result", vm.NoticeKey);
        Assert.Equal(new object[] { 2, 0 }, vm.NoticeArgs);
        Assert.Empty(vm.Selected);
        Assert.Equal(4, vm.Items.Count);
    }

    [Fact]
    public async Task PinningReplacesTheOldPinOnTheSameVideo()
    {
        var (_, vm, _) = await CreateAsync();
        var other = vm.Items.Single(c => c.Id == "cm-5");
        Assert.True(vm.CanPin(other));
        await vm.TogglePinAsync(other);
        Assert.True(vm.Items.Single(c => c.Id == "cm-5").IsPinned);
        Assert.False(vm.Items.Single(c => c.Id == "cm-1").IsPinned);
        Assert.Equal("studio.comments.done.pin", vm.NoticeKey);
    }

    [Fact]
    public async Task HeartToggles()
    {
        var (_, vm, _) = await CreateAsync();
        var c = vm.Items.Single(x => x.Id == "cm-4");
        await vm.ToggleHeartAsync(c);
        Assert.True(vm.Items.Single(x => x.Id == "cm-4").IsHearted);
        await vm.ToggleHeartAsync(vm.Items.Single(x => x.Id == "cm-4"));
        Assert.False(vm.Items.Single(x => x.Id == "cm-4").IsHearted);
        Assert.Equal("studio.comments.done.unheart", vm.NoticeKey);
    }

    [Fact]
    public async Task FiltersAndOnlyThis()
    {
        var (_, vm, _) = await CreateAsync();
        vm.NoReply = true;
        await vm.LoadAsync();
        Assert.DoesNotContain(vm.Items, c => c.HasChannelReply);
        Assert.True(vm.IsFiltering);

        vm.NoReply = false;
        vm.ShowOnlyThis(vm.Items.Single(c => c.Id == "cm-5"), "en");
        await vm.LoadAsync();
        Assert.All(vm.Items, c => Assert.Equal("v-kahf", c.TargetId));
        Assert.Equal("Reflections on Surat al-Kahf", vm.TargetTitle);

        vm.ClearTarget();
        await vm.LoadAsync();
        Assert.Null(vm.TargetTitle);
        Assert.Equal(6, vm.Items.Count);
    }

    [Fact]
    public async Task SearchWaitsForAPause()
    {
        var (_, vm, _) = await CreateAsync();
        vm.Search = "Ramadan";
        await Task.Delay(50);
        Assert.Equal("cm-4", Assert.Single(vm.Items).Id);
        vm.Search = "nothing matches this";
        await Task.Delay(50);
        Assert.True(vm.IsEmpty);
        Assert.Equal("studio.comments.empty.filtered", vm.EmptyKey);
    }

    [Fact]
    public async Task ReplyAsTheChannelMarksTheComment()
    {
        var (_, vm, demo) = await CreateAsync();
        var c = vm.Items.Single(x => x.Id == "cm-4");
        Assert.True(vm.CanReply(c));
        vm.StartReply(c);
        Assert.False(vm.CanSendReply);
        vm.ReplyText = "  It comes out on Friday  ";
        Assert.True(vm.CanSendReply);
        await vm.SendReplyAsync();
        Assert.Null(vm.ReplyingTo);
        Assert.Equal("studio.comments.reply.sent", vm.NoticeKey);
        Assert.True(vm.Items.Single(x => x.Id == "cm-4").HasChannelReply);
        Assert.Equal(1, demo.Replies);
    }

    [Fact]
    public async Task AReplySentTooOftenKeepsItsTextAndSaysToWait()
    {
        var time = TimeSpan.Zero;
        var (_, vm, demo) = await CreateAsync(pause: new SendPause(() => time));
        demo.TooOften = true;
        vm.StartReply(vm.Items.Single(x => x.Id == "cm-4"));
        vm.ReplyText = "It comes out on Friday";
        await vm.SendReplyAsync();
        Assert.Equal("You are doing that too often. Please wait a minute and try again.", new Localizer("en")[vm.ReplyProblem!]);
        Assert.Equal("تكرّر هذا الإجراء كثيرًا. يُرجى الانتظار دقيقة ثم المحاولة مرة أخرى.", new Localizer("ar")[vm.ReplyProblem!]);
        Assert.Equal(("cm-4", "It comes out on Friday"), (vm.ReplyingTo, vm.ReplyText));
        Assert.True(vm.CanSendReply);

        // Before the minute is over nothing is asked
        demo.TooOften = false;
        time = TimeSpan.FromSeconds(59);
        await vm.SendReplyAsync();
        Assert.Equal((SendPause.TextKey, 0), (vm.ReplyProblem, demo.Replies));
        time = TimeSpan.FromSeconds(60);
        await vm.SendReplyAsync();
        Assert.Equal(("studio.comments.reply.sent", 1), (vm.NoticeKey, demo.Replies));
        Assert.Null(vm.ReplyingTo);
        Assert.Null(vm.ReplyProblem);

        // Another comment's form starts without it
        demo.TooOften = true;
        vm.StartReply(vm.Items.Single(x => x.Id == "cm-4"));
        vm.ReplyText = "Again";
        await vm.SendReplyAsync();
        Assert.NotNull(vm.ReplyProblem);
        vm.StartReply(vm.Items.Single(x => x.Id == "cm-2"));
        Assert.Null(vm.ReplyProblem);
    }

    [Fact]
    public async Task BlockAsksNamesAndShowsInBlockedPeople()
    {
        object[]? args = null;
        var (_, vm, _) = await CreateAsync((_, a) => { args = a; return Task.FromResult(true); });
        var c = vm.Items.Single(x => x.Id == "cm-2");
        await vm.BlockAsync(c, "en");
        Assert.Equal("Maryam Al-Ansari", Assert.Single(args!));
        Assert.Equal("studio.comments.done.block", vm.NoticeKey);
        await vm.LoadBlocksAsync();
        Assert.Equal(2, vm.Blocks!.Count);
        await vm.UnblockAsync(vm.Blocks[0]);
        Assert.Single(vm.Blocks!);
        Assert.Equal("studio.comments.done.unblock", vm.NoticeKey);
    }

    [Fact]
    public async Task SelectionStopsAtFifty()
    {
        var (_, vm, _) = await CreateAsync();
        Assert.Equal(50, StudioComment.BulkMax);
        vm.ToggleAll();
        Assert.Equal(6, vm.Selected.Count);
        Assert.True(vm.AllSelected);
        vm.ToggleAll();
        Assert.Empty(vm.Selected);
    }

    [Fact]
    public async Task HiddenForRolesWithoutCommentModerate()
    {
        var (shell, vm, _) = await CreateAsync();
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, new StudioApiClient(_transport)), StudioPages.Comments);
        Assert.True(pages.IsVisible(StudioPages.Comments));
        Assert.Equal(StudioPages.Comments, pages.Current);

        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.False(vm.IsAvailable);
        Assert.False(pages.IsVisible(StudioPages.Comments));
        Assert.NotEqual(StudioPages.Comments, pages.Current);
        Assert.Empty(vm.Items);

        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c3"));
        Assert.True(vm.IsAvailable);
        Assert.False(vm.CanSpeak);
        Assert.True(pages.IsVisible(StudioPages.Comments));
        Assert.Equal(StudioPages.Comments, pages.Current);
    }
}

public sealed class RelativeTimeTests
{
    [Theory]
    [InlineData("en", 0.5, "just now")]
    [InlineData("en", 1, "1 minute ago")]
    [InlineData("en", 180, "3 hours ago")]
    [InlineData("ar", 2, "قبل دقيقتين")]
    [InlineData("ar", 120, "قبل ساعتين")]
    [InlineData("ar", 60 * 24 * 5, "قبل ٥ أيام")]
    [InlineData("ar", 60 * 24 * 12, "قبل أسبوع واحد")]
    public void ReadsLikeTheWeb(string language, double minutesAgo, string expected)
    {
        var l = new AlUmmahNow.App.I18n.Localizer(language);
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, AlUmmahNow.Studio.Shell.RelativeTime.Ago(l, now.AddMinutes(-minutesAgo), now));
    }
}

public sealed class StudioCommentReportTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;

    public StudioCommentReportTests() => _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task SendsTheWebReportBody()
    {
        _server.Routes["POST /v1/api/moderation/reports"] = _ => FakeHttpServer.Answer.Json(201, """{"success":true}""");
        await new StudioCommentsClient(_http).ReportAsync("c1", new StudioComment { Id = "k9" }, "other", " ad links ", " seen twice ");
        var seen = Assert.Single(_server.Requests);
        using var body = System.Text.Json.JsonDocument.Parse(seen.Text);
        // api-videos ReportInput: anything else is refused
        Assert.Equal(new[] { "description", "entityId", "entityType", "reason" }, body.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal("comment", body.RootElement.GetProperty("entityType").GetString());
        Assert.Equal("k9", body.RootElement.GetProperty("entityId").GetString());
        Assert.Equal("other", body.RootElement.GetProperty("reason").GetString());
        Assert.Equal("ad links\nseen twice", body.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public async Task ASecondReportSaysAlreadyReported()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "Noor", null, null, false));
        accounts.ActiveId = "u1";
        var transport = new FakeTransport();
        transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new object[] { new { id = "c1", userId = "u1", name = "Noor", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        var shell = new AlUmmahNow.Studio.Shell.StudioShellViewModel(accounts, new StudioApiClient(transport));
        var vm = new AlUmmahNow.Studio.Comments.CommentsViewModel(shell, new AlUmmahNow.Studio.Demo.DemoStudioComments("en"), (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        var c = vm.Items[0];
        Assert.True(await vm.ReportAsync(c, "spam", null, null));
        Assert.Equal("studio.report.thankYou", vm.NoticeKey);
        Assert.False(await vm.ReportAsync(c, "spam", null, null));
        Assert.Equal("studio.report.alreadyReported", vm.NoticeKey);
        Assert.False(await vm.ReportAsync(c, "not-a-reason", null, null));
    }
}
