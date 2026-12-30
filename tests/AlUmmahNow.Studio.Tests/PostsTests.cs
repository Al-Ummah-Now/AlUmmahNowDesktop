using System.Text;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Posts;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class PostsClientTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioPostsClient _api;

    public PostsClientTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioPostsClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task ListsATabsPostsOnlyAndReadsEveryType()
    {
        _server.On("GET /v1/api/community/channels/c1/posts", 200, """
            {"posts":[
              {"id":"p1","type":"poll","status":"published","visibility":"members","commentsEnabled":false,"locale":"ar","content":"Q","pinned":true,
               "poll":{"question":"Q","options":[{"id":"a","text":"A","votes":3}],"totalVotes":3}},
              {"id":"p2","type":"text","status":"scheduled","scheduledAt":"2026-12-10T09:00:00.000Z","content":"later"},
              {"id":"p3","type":"article","status":"published","article":{"title":"CMS","excerpt":null,"body":null}}
            ],"pagination":{"page":1,"limit":50,"total":3,"hasNext":true}}
            """);
        var page = await _api.ListAsync("c1", PostState.Published, 1);
        Assert.True(page.HasMore);
        Assert.Equal(new[] { "p1", "p3" }, page.Items.Select(p => p.Id));
        var poll = page.Items[0];
        Assert.Equal(PostKind.Poll, poll.Kind);
        Assert.Equal(PostAudience.Members, poll.Audience);
        Assert.False(poll.CommentsEnabled);
        Assert.True(poll.Pinned);
        Assert.Equal("ar", poll.Locale);
        Assert.True(poll.IsContentLocked);
        Assert.True(page.Items[1].IsCmsArticle);
        Assert.True(page.Items[1].IsContentLocked);
        var seen = Assert.Single(_server.Requests);
        Assert.Equal("c1", seen.Headers["channelId"]);
        Assert.Contains("status=published", seen.Query);
        Assert.Contains("limit=50", seen.Query);
    }

    [Fact]
    public async Task APostSentTooOftenKeepsItsTextAndSaysToWait()
    {
        _server.On("POST /v1/api/community/channels/c1/posts", 429, """{"success":false,"code":"rate_limited","retryAfter":60}""");
        var (shell, _, _) = await ScreensSetup.ShellAsync("owner");
        var time = TimeSpan.Zero;
        var c = new PostComposerViewModel(shell, _api, "c1", null, () => new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero), pause: new SendPause(() => time)) { Kind = PostKind.Text, Text = "Salam" };
        Assert.False(await c.PublishAsync());
        var problem = c.Problem!;
        Assert.Equal("You are doing that too often. Please wait a minute and try again.", problem.Text(new Localizer("en")));
        Assert.Equal("تكرّر هذا الإجراء كثيرًا. يُرجى الانتظار دقيقة ثم المحاولة مرة أخرى.", problem.Text(new Localizer("ar")));
        Assert.Equal(("Salam", false), (c.Text, c.IsBusy));

        // Before the minute is over nothing is asked
        time = TimeSpan.FromSeconds(59);
        Assert.False(await c.PublishAsync());
        Assert.Equal(SendPause.TextKey, c.Problem!.Key);
        Assert.Single(_server.Requests);
        _server.On("POST /v1/api/community/channels/c1/posts", 201, """{"success":true,"post":{"id":"p9","type":"text","status":"published"}}""");
        time = TimeSpan.FromSeconds(60);
        Assert.True(await c.PublishAsync());
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task CreatesAPollWithItsOptionsAndTime()
    {
        _server.On("POST /v1/api/community/channels/c1/posts", 201, """{"success":true,"post":{"id":"p9","type":"poll","status":"published"}}""");
        var draft = new PostDraft
        {
            Kind = PostKind.Poll, Audience = PostAudience.Subscribers, CommentsEnabled = false, Locale = "ar", Content = "Q?",
            Poll = new PostPoll { Question = " Q? ", Options = new[] { new PostChoice { Text = " A " }, new PostChoice { Text = "B" } }, VotingEndsAt = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero) },
        };
        var post = await _api.CreateAsync("c1", draft);
        Assert.Equal("p9", post.Id);
        using var body = JsonDocument.Parse(Assert.Single(_server.Requests).Text);
        var root = body.RootElement;
        Assert.Equal("poll", root.GetProperty("type").GetString());
        Assert.Equal("subscribers", root.GetProperty("visibility").GetString());
        Assert.False(root.GetProperty("commentsEnabled").GetBoolean());
        Assert.Equal("ar", root.GetProperty("locale").GetString());
        Assert.Equal("Q?", root.GetProperty("poll").GetProperty("question").GetString());
        Assert.Equal(new[] { "A", "B" }, root.GetProperty("poll").GetProperty("options").EnumerateArray().Select(o => o.GetProperty("text").GetString()));
        Assert.Equal("2026-12-09T00:00:00.000Z", root.GetProperty("poll").GetProperty("votingEndsAt").GetString());
    }

    [Fact]
    public async Task AnUpdateSendsNoTypeOrMediaAndPublishNowAlone()
    {
        _server.On("PUT /v1/api/community/channels/c1/posts/p1", 200, """{"success":true}""");
        await _api.UpdateAsync("c1", "p1", new PostDraft { Kind = PostKind.Image, Content = "caption", PublishNow = true, Images = { new PostImage { Url = "x" } } });
        using var body = JsonDocument.Parse(Assert.Single(_server.Requests).Text);
        Assert.False(body.RootElement.TryGetProperty("type", out _));
        Assert.False(body.RootElement.TryGetProperty("images", out _));
        Assert.True(body.RootElement.GetProperty("publishNow").GetBoolean());
        Assert.Equal("caption", body.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public async Task AnOlderMembersPostKeepsItsAudienceUntilTheCreatorPicksOne()
    {
        var post = new StudioPost { Id = "p1", Audience = PostAudience.Members };
        Assert.Equal(new[] { PostAudience.Members, PostAudience.Public, PostAudience.Subscribers }, StudioPosts.Audiences(post));
        Assert.Equal(new[] { PostAudience.Public, PostAudience.Subscribers }, StudioPosts.Audiences(null));
        Assert.Equal("studio.postForm.teamOnly", StudioPosts.LabelKey(PostAudience.Members));

        _server.On("PUT /v1/api/community/channels/c1/posts/p1", 200, """{"success":true}""");
        await _api.UpdateAsync("c1", "p1", new PostDraft { Audience = PostAudience.Members, Content = "Changed" });
        await _api.UpdateAsync("c1", "p1", new PostDraft { Audience = PostAudience.Subscribers });
        using var kept = JsonDocument.Parse(_server.Requests.First().Text);
        using var chosen = JsonDocument.Parse(_server.Requests.Last().Text);
        Assert.False(kept.RootElement.TryGetProperty("visibility", out _));
        Assert.Equal("subscribers", chosen.RootElement.GetProperty("visibility").GetString());
    }

    [Fact]
    public async Task DeleteAndRestore()
    {
        _server.On("DELETE /v1/api/community/channels/c1/posts/p1", 200, """{"success":true}""");
        _server.On("POST /v1/api/community/channels/c1/posts/p1/restore", 200, """{"success":true}""");
        await _api.DeleteAsync("c1", "p1");
        await _api.RestoreAsync("c1", "p1");
        Assert.Equal(new[] { "DELETE", "POST" }, _server.Requests.Select(r => r.Method));
    }

    [Fact]
    public async Task UploadsImagesAsAFormAndReadsTheirSizes()
    {
        _server.On("POST /v1/api/community/media/upload/images", 200, """
            {"success":true,"images":[{"url":"https://cdn/i.jpg","width":800,"height":600,"size":1234,"mimeType":"image/jpeg"}]}
            """);
        var images = await _api.UploadImagesAsync("c1", new[] { new PostFile("a \"b\".jpg", "image/jpeg", new byte[] { 1, 2, 3 }) });
        var image = Assert.Single(images);
        Assert.Equal("https://cdn/i.jpg", image.Url);
        Assert.Equal(800, image.Width);
        var seen = Assert.Single(_server.Requests);
        Assert.StartsWith("multipart/form-data; boundary=", seen.Headers["Content-Type"]);
        var text = Encoding.Latin1.GetString(seen.Body);
        Assert.Contains("name=\"images\"", text);
        Assert.Contains("Content-Type: image/jpeg", text);
        Assert.DoesNotContain("a \"b\".jpg", text);
    }

    [Fact]
    public async Task AFileTooLargeIsA413()
    {
        _server.On("POST /v1/api/community/media/upload/gif", 413, """{"code":"file_too_large","fileName":"a.gif","size":20000000,"maxBytes":10485760}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _api.UploadGifAsync("c1", new PostFile("a.gif", "image/gif", new byte[] { 1 })));
        Assert.Equal(413, ex.Status);
        Assert.Equal("file_too_large", ex.Code);
    }

    [Fact]
    public async Task ALinkPreviewOrNull()
    {
        _server.On("POST /v1/api/community/media/link-preview", 200, """{"success":true,"preview":{"url":"https://e.org","title":"T","siteName":"e.org","image":{"url":"https://e.org/i.png"}}}""");
        var preview = await _api.LinkPreviewAsync("c1", "https://e.org");
        Assert.Equal("T", preview!.Title);
        Assert.Equal("https://e.org/i.png", preview.Image!.Url);
        _server.On("POST /v1/api/community/media/link-preview", 422, """{"error":"unreachable"}""");
        Assert.Null(await _api.LinkPreviewAsync("c1", "https://e.org"));
    }

    [Theory]
    [InlineData("https://example.org/a", true)]
    [InlineData("http://example.org", true)]
    [InlineData("example.org", false)]
    [InlineData("ftp://example.org", false)]
    [InlineData("https://exa mple.org", false)]
    public void AWebAddressIsHttpWithoutSpaces(string url, bool ok) => Assert.Equal(ok, StudioPosts.IsWebAddress(url));
}

public sealed class PostsViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Now() => T0;

    private static async Task<(PostsViewModel Vm, DemoStudioPosts Demo)> ListAsync(string role = "owner")
    {
        var (shell, _, _) = await ScreensSetup.ShellAsync(role);
        var demo = new DemoStudioPosts("en", Now);
        var vm = new PostsViewModel(shell, demo, Now, () => "en");
        await vm.LoadAsync();
        return (vm, demo);
    }

    [Fact]
    public async Task ShowsATabsPostsAndFiltersBySearchAndType()
    {
        var (vm, _) = await ListAsync();
        Assert.True(vm.IsAvailable);
        Assert.Equal(8, vm.Items.Count);
        Assert.All(vm.Items, p => Assert.Equal(PostState.Published, p.State));

        vm.Search = "reminder";
        Assert.Equal("post-1", Assert.Single(vm.Items).Id);
        vm.Search = "halaqa";
        Assert.Equal("post-2", Assert.Single(vm.Items).Id);
        vm.Search = "";
        vm.KindFilter = PostKind.Quiz;
        Assert.Equal("post-4", Assert.Single(vm.Items).Id);
        vm.KindFilter = PostKind.Gif;
        Assert.True(vm.IsEmpty);
        Assert.Equal("studio.posts.noResults", vm.EmptyKey);

        vm.KindFilter = null;
        vm.Tab = PostState.Scheduled;
        await ScreensSetup.Until(() => vm.Items.Count == 2);
        Assert.All(vm.Items, p => Assert.Equal(PostState.Scheduled, p.State));
    }

    [Fact]
    public async Task OnlyThoseWhoManagePostsSeeThem()
    {
        var (vm, _) = await ListAsync("moderator");
        Assert.False(vm.IsAvailable);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public async Task DeleteHasNoConfirmAndUndoPutsThePostBackInItsPlace()
    {
        var (vm, demo) = await ListAsync();
        var third = vm.Items[2];
        await vm.DeleteAsync(third);
        Assert.DoesNotContain(vm.Items, p => p.Id == third.Id);
        Assert.Equal("studio.posts.postDeleted", vm.NoticeKey);
        Assert.True(vm.CanUndo);
        Assert.Contains(third.Id, demo.Deleted);

        await vm.UndoAsync();
        Assert.Equal(third.Id, vm.Items[2].Id);
        Assert.False(vm.CanUndo);
        Assert.Null(vm.NoticeKey);
        Assert.Empty(demo.Deleted);
    }

    [Fact]
    public async Task PublishNowMovesAScheduledPostOut()
    {
        var (vm, demo) = await ListAsync();
        vm.Tab = PostState.Scheduled;
        await ScreensSetup.Until(() => vm.Items.Count == 2);
        await vm.PublishNowAsync(vm.Items[0]);
        Assert.Single(vm.Items);
        Assert.Equal("studio.posts.publishedNow", vm.NoticeKey);
        Assert.True(demo.LastUpdate!.PublishNow);
        Assert.Equal(PostState.Published, demo.Posts.Single(p => p.Id == "post-9").State);
    }

    [Fact]
    public async Task ANewTextPostIsCheckedThenPublished()
    {
        var (vm, demo) = await ListAsync();
        var c = vm.New()!;
        Assert.Same(c, vm.Composer);
        Assert.Equal("studio.postForm.selectType", (await Fails(c)).Key);
        c.Kind = PostKind.Text;
        Assert.Equal("studio.postForm.contentRequired", (await Fails(c)).Key);
        c.Text = new string('x', StudioPosts.MaxText + 1);
        Assert.Equal("studio.postForm.contentTooLong", (await Fails(c)).Key);
        c.Text = "Salam";
        Assert.Equal(new[] { PostAudience.Public, PostAudience.Subscribers }, c.Audiences);
        c.Audience = PostAudience.Subscribers;
        c.CommentsEnabled = false;
        c.Locale = "ar";
        Assert.True(await c.PublishAsync());
        Assert.Null(vm.Composer);
        var created = demo.Posts.First();
        Assert.Equal("Salam", created.Content);
        Assert.Equal(PostAudience.Subscribers, created.Audience);
        Assert.False(created.CommentsEnabled);
        Assert.Equal("ar", created.Locale);
        Assert.Equal(PostState.Published, created.State);
    }

    private static async Task<PostProblem> Fails(PostComposerViewModel c)
    {
        Assert.False(await c.PublishAsync());
        return c.Problem!;
    }

    [Fact]
    public async Task AScheduleIsFiveMinutesToAYearAhead()
    {
        var (vm, demo) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Text;
        c.Text = "Later";
        c.Later = true;
        Assert.Equal("studio.posts.schedule", c.PrimaryKey);
        c.ScheduleAt = T0.AddMinutes(4);
        Assert.False(await c.PublishAsync());
        Assert.Equal("studio.posts.scheduleTooSoon", c.ScheduleProblem!.Key);
        c.ScheduleAt = T0.AddDays(366);
        Assert.False(await c.PublishAsync());
        Assert.Equal("studio.posts.scheduleTooFar", c.ScheduleProblem!.Key);
        c.ScheduleAt = T0.AddDays(1);
        Assert.True(await c.PublishAsync());
        Assert.Equal(PostState.Scheduled, demo.Posts.First().State);
        Assert.Equal(T0.AddDays(1), demo.Posts.First().ScheduledAt);
    }

    [Fact]
    public async Task PollAndQuizAnswersHaveTheirLimits()
    {
        var (vm, demo) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Poll;
        Assert.False(c.CanRemovePollOption);
        for (var i = 0; i < 5; i++) c.AddPollOption();
        Assert.Equal(StudioPosts.MaxPollOptions, c.PollOptions.Count);
        Assert.False(c.CanAddPollOption);
        c.PollQuestion = "Which?";
        Assert.Equal("studio.postForm.optionsFilled", (await Fails(c)).Key);
        foreach (var (o, i) in c.PollOptions.Select((o, i) => (o, i))) o.Text = "Answer " + i;
        c.PollDays = 3;
        Assert.True(await c.PublishAsync());
        Assert.Equal(T0.AddDays(3), demo.Posts.First().Poll!.VotingEndsAt);

        var q = vm.New()!;
        q.Kind = PostKind.Quiz;
        q.AddQuizOption();
        q.AddQuizOption();
        q.AddQuizOption();
        Assert.Equal(StudioPosts.MaxQuizOptions, q.QuizOptions.Count);
        q.CorrectOptionId = q.QuizOptions[1].Id;
        q.RemoveQuizOption(q.QuizOptions[1]);
        Assert.Equal(q.QuizOptions[0].Id, q.CorrectOptionId);
        Assert.Equal(q.QuizOptions.Count, q.QuizOptions.Select(o => o.Id).Distinct().Count());
    }

    [Fact]
    public async Task ImagesAreCheckedBeforeUploadAndUploadedWhenPublished()
    {
        var (vm, demo) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Image;
        Assert.Equal("studio.postForm.imageRequired", (await Fails(c)).Key);
        c.AddImages(new[]
        {
            new PostFile("a.jpg", "image/jpeg", new byte[] { 1 }),
            new PostFile("b.bmp", "image/bmp", new byte[] { 1 }),
            new PostFile("big.png", "image/png", new byte[StudioPosts.MaxImageBytes + 1]),
        });
        Assert.Single(c.Images);
        Assert.Equal("studio.postForm.unsupportedType", c.ImagesProblem!.Key);
        c.AddImages(Enumerable.Range(0, 10).Select(i => new PostFile(i + ".png", "image/png", new byte[] { 1 })));
        Assert.Equal("studio.postForm.imagesMaxCount", c.ImagesProblem!.Key);
        Assert.Single(c.Images);
        c.Images[0].Caption = "At the masjid";
        Assert.True(await c.PublishAsync());
        var image = Assert.Single(demo.Posts.First().Images);
        Assert.StartsWith("file:", image.Url);
        Assert.Equal("At the masjid", image.Caption);
    }

    [Fact]
    public async Task TooLargeSaysTheFileItsSizeAndTheLimit()
    {
        var (vm, _) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Gif;
        c.SetGif(new PostFile("a.png", "image/png", new byte[] { 1 }));
        Assert.Equal("studio.postForm.mustBeGif", c.GifProblem!.Key);
        c.SetGif(new PostFile("eid.gif", "image/gif", new byte[StudioPosts.MaxGifBytes + 1]));
        var text = c.GifProblem!.Text(new Localizer("en"));
        Assert.Contains("eid.gif", text);
        Assert.Contains("10", text);
        Assert.Null(c.Gif);
        var ar = c.GifProblem.Text(new Localizer("ar"));
        Assert.False(ar.Contains("10", StringComparison.Ordinal));
        Assert.Contains("١٠", ar, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AServerRefusedUploadIsShownAsTooLarge()
    {
        var (vm, demo) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Gif;
        c.SetGif(new PostFile("eid.gif", "image/gif", new byte[] { 1 }));
        demo.FailUploads = 413;
        Assert.Equal("studio.posts.gifTooLarge", (await Fails(c)).Key);
    }

    [Fact]
    public async Task ALinksPreviewFillsOnlyEmptyFields()
    {
        var (vm, _) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Link;
        c.LinkUrl = "example.org";
        Assert.False(c.CanFetchPreview);
        Assert.Equal("studio.posts.errorLink", (await Fails(c)).Key);
        c.LinkUrl = "https://example.org/r";
        c.LinkTitle = "Mine";
        await c.FetchPreviewAsync(force: false);
        Assert.Equal(LinkPreviewState.Done, c.LinkPreview);
        Assert.Equal("Mine", c.LinkTitle);
        Assert.Equal("example.org", c.LinkSiteName);
        c.LinkUrl = "https://example.org/fail";
        await c.FetchPreviewAsync(force: true);
        Assert.Equal(LinkPreviewState.Failed, c.LinkPreview);
    }

    [Fact]
    public async Task APreviewWithoutAPictureFillsTheFieldsAndTypingAfterwardsIsOnlyTyping()
    {
        var (vm, _) = await ListAsync();
        var c = vm.New()!;
        c.Kind = PostKind.Link;
        c.LinkUrl = "https://example.org/r";
        var changes = new List<string?>();
        c.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await c.FetchPreviewAsync(force: true);
        Assert.Null(c.LinkImage);
        Assert.Equal("Ramadan live streams", c.LinkTitle);
        Assert.Equal("Times for this year's live streams.", c.LinkDescription);
        // The pages show the filled fields when Done arrives: it comes after every field was written.
        Assert.True(changes.LastIndexOf(nameof(PostComposerViewModel.LinkPreview)) > changes.LastIndexOf(nameof(PostComposerViewModel.LinkTitle)));
        changes.Clear();
        c.LinkTitle = "Ramadan live streams 1448";
        c.LinkDescription = "";
        Assert.Equal(LinkPreviewState.Done, c.LinkPreview);
        Assert.DoesNotContain(nameof(PostComposerViewModel.LinkPreview), changes);
    }

    /// <summary>A link preview that answers when told to.</summary>
    private sealed class SlowPreview : IStudioPostsApi
    {
        private readonly DemoStudioPosts _demo = new("en", Now);
        public readonly TaskCompletionSource<LinkPreview?> Answer = new();
        public int Asked;
        public Task<StudioPostPage> ListAsync(string channelId, PostState status, int page, int limit = 50, CancellationToken cancellationToken = default) => _demo.ListAsync(channelId, status, page, limit, cancellationToken);
        public Task<StudioPost> CreateAsync(string channelId, PostDraft draft, CancellationToken cancellationToken = default) => _demo.CreateAsync(channelId, draft, cancellationToken);
        public Task UpdateAsync(string channelId, string postId, PostDraft changes, CancellationToken cancellationToken = default) => _demo.UpdateAsync(channelId, postId, changes, cancellationToken);
        public Task DeleteAsync(string channelId, string postId, CancellationToken cancellationToken = default) => _demo.DeleteAsync(channelId, postId, cancellationToken);
        public Task RestoreAsync(string channelId, string postId, CancellationToken cancellationToken = default) => _demo.RestoreAsync(channelId, postId, cancellationToken);
        public Task<IReadOnlyList<PostImage>> UploadImagesAsync(string channelId, IReadOnlyList<PostFile> files, CancellationToken cancellationToken = default) => _demo.UploadImagesAsync(channelId, files, cancellationToken);
        public Task<PostGif> UploadGifAsync(string channelId, PostFile file, CancellationToken cancellationToken = default) => _demo.UploadGifAsync(channelId, file, cancellationToken);
        public Task<LinkPreview?> LinkPreviewAsync(string channelId, string url, CancellationToken cancellationToken = default)
        {
            Asked++;
            return Answer.Task;
        }
    }

    [Fact]
    public async Task OneReadingAtATimeAndAChangedAddressDropsTheAnswer()
    {
        var (shell, _, _) = await ScreensSetup.ShellAsync("owner");
        var api = new SlowPreview();
        var c = new PostsViewModel(shell, api, Now, () => "en").New()!;
        c.Kind = PostKind.Link;
        c.LinkUrl = "https://example.org/r";
        var first = c.FetchPreviewAsync(force: false);
        var second = c.FetchPreviewAsync(force: true);
        Assert.Equal(1, api.Asked);
        Assert.False(c.CanFetchPreview);
        c.LinkUrl = "https://example.org/other";
        api.Answer.SetResult(new LinkPreview { Url = "https://example.org/r", Title = "Old page" });
        await Task.WhenAll(first, second);
        Assert.Equal(LinkPreviewState.Idle, c.LinkPreview);
        Assert.Equal("", c.LinkTitle);
        Assert.True(c.CanFetchPreview);
    }

    [Fact]
    public async Task SearchFoldsTashkeelAndLetterForms()
    {
        var (shell, _, _) = await ScreensSetup.ShellAsync("owner");
        var vm = new PostsViewModel(shell, new DemoStudioPosts("ar", Now), Now, () => "ar");
        await vm.LoadAsync();
        vm.Search = "سورة الكهف";
        var plain = vm.Items.Select(p => p.Id).ToList();
        Assert.Contains("post-1", plain);
        vm.Search = "سُورَه الكَهْف";
        Assert.Equal(plain, vm.Items.Select(p => p.Id));
        vm.Search = "إقرؤوا";
        Assert.Equal("post-1", Assert.Single(vm.Items).Id);
        vm.Search = "JUMU'AH";
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void AFileOverEveryLimitIsMeasuredNotRead()
    {
        var path = Path.Combine(Path.GetTempPath(), "aun-big-" + Guid.NewGuid().ToString("N") + ".png");
        using (var f = File.Create(path)) f.SetLength(StudioPosts.MaxGifBytes + 1);
        try
        {
            var file = PostComposerViewModel.FileAt(path);
            Assert.Empty(file.Data);
            Assert.Equal(StudioPosts.MaxGifBytes + 1, file.Size);
            Assert.Equal("image/png", file.MimeType);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ALockedPostChangesOnlyItsCaptionAndSettings()
    {
        var (vm, demo) = await ListAsync();
        var poll = vm.Items.Single(p => p.Id == "post-2");
        var c = vm.Edit(poll)!;
        Assert.True(c.IsEditing);
        Assert.True(c.IsContentLocked);
        Assert.False(c.ShowsSchedule);
        Assert.Equal("studio.posts.save", c.PrimaryKey);
        c.Caption = "New caption";
        c.Audience = PostAudience.Subscribers;
        Assert.True(await c.SaveAsync());
        Assert.Equal("New caption", demo.LastUpdate!.Content);
        Assert.Null(demo.LastUpdate.Poll);
        Assert.Equal(PostAudience.Subscribers, demo.LastUpdate.Audience);
    }

    [Fact]
    public async Task EditingAnArticleOrCardsSendsTheirFields()
    {
        var (vm, demo) = await ListAsync();
        var article = vm.Edit(vm.Items.Single(p => p.Id == "post-5"))!;
        Assert.False(article.IsContentLocked);
        article.ArticleTitle = "New title";
        article.ArticleBody = "";
        Assert.False(await article.SaveAsync());
        Assert.Equal("studio.posts.errorBody", article.Problem!.Key);
        article.ArticleBody = "## Body";
        Assert.True(await article.SaveAsync());
        Assert.Equal("New title", demo.LastUpdate!.Article!.Title);

        var cards = vm.Edit(vm.Items.Single(p => p.Id == "post-8"))!;
        Assert.Equal(2, cards.Cards.Count);
        cards.MoveCard(cards.Cards[1], -1);
        cards.Cards[0].Heading = "First";
        cards.AddCard();
        Assert.True(await cards.SaveAsync());
        var slides = demo.LastUpdate!.Slides!;
        Assert.Equal(2, slides.Count(s => s.Image != null));
        Assert.Equal("card-2", slides[0].Id);
        Assert.Equal("First", slides[0].Heading);
    }

    [Fact]
    public async Task AScheduledPostsUnchangedTimeIsNotSentAndPublishNowWorksFromEdit()
    {
        var (vm, demo) = await ListAsync();
        vm.Tab = PostState.Scheduled;
        await ScreensSetup.Until(() => vm.Items.Count == 2);
        var c = vm.Edit(vm.Items.Single(p => p.Id == "post-9"))!;
        Assert.True(c.ShowsSchedule);
        Assert.True(await c.SaveAsync());
        Assert.Null(demo.LastUpdate!.ScheduledAt);

        c = vm.Edit(vm.Items.Single(p => p.Id == "post-9"))!;
        c.ScheduleAt = T0.AddMinutes(1);
        Assert.False(await c.SaveAsync());
        Assert.Equal("studio.posts.scheduleTooSoon", c.ScheduleProblem!.Key);
        Assert.True(await c.SaveAsync(publishNow: true));
        Assert.True(demo.LastUpdate!.PublishNow);
    }

    [Fact]
    public void TheTypesAreTheWebsInOrder()
    {
        Assert.Equal(
            new[] { PostKind.Text, PostKind.Image, PostKind.Poll, PostKind.Quiz, PostKind.Video, PostKind.Gif, PostKind.Article, PostKind.Link },
            PostComposerViewModel.NewKinds);
        Assert.Equal(new[] { PostKind.Text, PostKind.Image, PostKind.Poll, PostKind.Quiz, PostKind.Video, PostKind.Gif }, StudioPosts.FilterKinds);
    }
}
