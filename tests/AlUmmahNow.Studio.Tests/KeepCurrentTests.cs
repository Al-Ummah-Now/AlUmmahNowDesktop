using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The Dashboard, Videos and the upload rows follow the server: read again when opened, when the window is in front
/// again, after an upload and while a video is processed; what is shown stays meanwhile, and when a read fails.
/// </summary>
public sealed class KeepCurrentTests : IDisposable
{
    private const string ContentRoute = "GET /api/channels/{id}/content";
    private const string SummaryRoute = "GET /api/channels/{id}/content/summary";
    private const string DeletedRoute = "GET /api/channels/{id}/content/deleted";
    private const string VideoRoute = "get_VideoFetch";

    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private readonly CountedDashboard _cards = new();
    private readonly Queue _queue = new();
    private List<(string Id, string Status)> _videos = new() { ("v1", "processing"), ("v2", "published") };
    private TimeSpan _clock;
    private bool _onScreen = true;

    private StudioShellViewModel _shell = null!;
    private VideosViewModel _list = null!;
    private DashboardViewModel _dashboard = null!;
    private UploadsViewModel _uploads = null!;
    private StudioPages _pages = null!;
    private KeepCurrent _keep = null!;

    public KeepCurrentTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _t.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { version = 1, features = new { upload = true, live = true } });
        // Two on a page
        _t.Responses[ContentRoute] = r =>
        {
            var from = r.Query.TryGetValue("cursor", out var c) && c != null ? int.Parse(c) : 0;
            return FakeTransport.Json(new
            {
                success = true,
                result = new
                {
                    cursor = from + 2 < _videos.Count ? (from + 2).ToString() : null,
                    items = _videos.Skip(from).Take(2).Select(v => new { id = v.Id, title = "T" + v.Id, channelId = "c1", isPublic = false, studioStatus = v.Status }),
                },
            });
        };
        _t.Responses[SummaryRoute] = _ => FakeTransport.Json(new
        {
            success = true,
            result = new { counts = new { all = _videos.Count, processing = _videos.Count(v => v.Status == "processing"), published = _videos.Count(v => v.Status == "published") } },
        });
        _t.Responses[DeletedRoute] = _ => FakeTransport.Json(new { success = true, result = new { items = Array.Empty<object>() } });
        _t.Responses[VideoRoute] = r => FakeTransport.Json(new { result = new { id = r.PathParams["id"], title = "T", channelId = "c1", uploadStatus = "processing" } });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.ActiveId = "u1";
        _cards.Read = () => _videos;
    }

    public void Dispose() => TempFolder.Delete(_dir);

    private async Task StartAsync(string page)
    {
        var api = new StudioApiClient(_t);
        _shell = new StudioShellViewModel(_accounts, api, new FeaturesClient(_t));
        _list = new VideosViewModel(_shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        _dashboard = new DashboardViewModel(_shell, _cards);
        _uploads = new UploadsViewModel(_shell, api, _ => _queue, _dir);
        _pages = new StudioPages(_shell, new AnalyticsViewModel(_shell, api), page);
        _keep = new KeepCurrent(_pages, _dashboard, _list, _uploads, () => _onScreen, () => _clock);
        await _shell.InitializeAsync();
        await SettledAsync();
        Assert.Equal(page, _pages.Current);
        _t.Sent.Clear();
        _cards.Reads = 0;
    }

    private async Task SettledAsync()
    {
        for (var i = 0; i < 200 && (_list.IsBusy || _dashboard.IsBusy || ((IRefreshable)_uploads).IsBusy); i++) await Task.Delay(5);
        await Task.Delay(5);
    }

    private async Task AfterAsync(double seconds)
    {
        _clock += TimeSpan.FromSeconds(seconds);
        _uploads.Tick();
        _keep.Tick();
        await SettledAsync();
        _uploads.Tick();
    }

    private int ListReads => _t.Calls(SummaryRoute).Count;

    private StudioContentStatus? StatusOf(string id) => _list.Items.Single(v => v.Id == id).StudioStatus;

    [Fact]
    public Task A_processed_video_shows_by_itself_and_then_the_reads_stop() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Videos);
        Assert.Equal(StudioContentStatus.Processing, StatusOf("v1"));
        await AfterAsync(20);
        Assert.Equal(1, ListReads);
        _videos[0] = ("v1", "published");
        await AfterAsync(14);
        Assert.Equal(1, ListReads);
        await AfterAsync(1);
        Assert.Equal(StudioContentStatus.Published, StatusOf("v1"));
        Assert.Equal(2, _list.CountOf(StudioContentStatus.Published));
        await AfterAsync(60);
        Assert.Equal(2, ListReads);
    });

    [Fact]
    public Task The_dashboard_follows_a_processing_video_too() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Dashboard);
        _videos[0] = ("v1", "published");
        await AfterAsync(20);
        Assert.Equal((1, 0, 2), (_cards.Reads, _dashboard.Counts!.Processing, _dashboard.Counts.Published));
        Assert.All(_dashboard.Recent!, v => Assert.Equal("published", v.StudioStatus));
        await AfterAsync(60);
        Assert.Equal(1, _cards.Reads);
    });

    [Fact]
    public Task Opening_a_page_and_coming_back_to_the_window_read_it_again() => UiThread.RunAsync(async () =>
    {
        _videos = new() { ("v2", "published") };
        await StartAsync(StudioPages.Dashboard);
        _videos.Insert(0, ("v3", "drafts"));
        _pages.Select(StudioPages.Videos);
        await SettledAsync();
        Assert.Equal(new[] { "v3", "v2" }, _list.Items.Select(v => v.Id));
        Assert.Equal((1, 0), (ListReads, _cards.Reads));

        // To the front many times in a row: one more read, a moment later
        _videos.Insert(0, ("v4", "drafts"));
        for (var i = 0; i < 5; i++) _keep.CameBack();
        await AfterAsync(1);
        Assert.Equal(1, ListReads);
        await AfterAsync(3);
        Assert.Equal((2, "v4"), (ListReads, _list.Items[0].Id));

        // Out of sight nothing is read; back in sight it is
        _onScreen = false;
        _videos[0] = ("v4", "processing");
        _keep.CameBack();
        await AfterAsync(60);
        Assert.Equal(2, ListReads);
        _onScreen = true;
        await AfterAsync(0);
        Assert.Equal(3, ListReads);
    });

    [Fact]
    public Task What_is_shown_stays_while_it_is_read_and_when_the_read_fails() => UiThread.RunAsync(async () =>
    {
        _videos = new() { ("v1", "processing"), ("v2", "published"), ("v3", "published"), ("v4", "published"), ("v5", "published") };
        await StartAsync(StudioPages.Videos);
        await _list.LoadMoreAsync();
        _list.SetSelected("v2", true);
        var seen = new List<int>();
        var raised = new List<string?>();
        _list.PropertyChanged += (_, e) =>
        {
            raised.Add(e.PropertyName);
            seen.Add(_list.Items.Count);
            Assert.False(_list.IsLoading);
        };

        // The same answer draws nothing
        await _list.RefreshAsync();
        Assert.Empty(raised);

        // Every page that was scrolled to, and the selection
        _videos[0] = ("v1", "published");
        await _list.RefreshAsync();
        Assert.Equal(new[] { "v1", "v2", "v3", "v4" }, _list.Items.Select(v => v.Id));
        Assert.True(_list.HasMore);
        Assert.Equal(new[] { "v2" }, _list.Selected);

        // The second page fails, then all of it
        var answers = _t.Responses[ContentRoute];
        _videos[1] = ("v2", "drafts");
        _t.Responses[ContentRoute] = r => r.Query.TryGetValue("cursor", out var c) && c != null ? throw StudioApiException.FromServer("busy", 503, null) : answers(r);
        await _list.RefreshAsync();
        foreach (var route in new[] { ContentRoute, SummaryRoute, DeletedRoute }) _t.Responses[route] = _ => throw StudioApiException.FromServer("busy", 503, null);
        await _list.RefreshAsync();
        Assert.Equal(new[] { "v1", "v2", "v3", "v4" }, _list.Items.Select(v => v.Id));
        Assert.Equal(StudioContentStatus.Published, StatusOf("v2"));
        Assert.Equal((4, null), (_list.CountOf(StudioContentStatus.Published), _list.ErrorKey));
        Assert.All(seen, count => Assert.Equal(4, count));
    });

    [Fact]
    public Task A_list_that_could_not_be_read_comes_back_by_itself() => UiThread.RunAsync(async () =>
    {
        var answers = _t.Responses[ContentRoute];
        _t.Responses[ContentRoute] = _ => throw StudioApiException.FromServer("busy", 503, null);
        await StartAsync(StudioPages.Videos);
        Assert.Equal("studio.videos.loadFailed", _list.ErrorKey);
        _t.Responses[ContentRoute] = answers;
        _keep.CameBack();
        await SettledAsync();
        Assert.Null(_list.ErrorKey);
        Assert.Equal(2, _list.Items.Count);
    });

    [Fact]
    public Task An_answer_from_before_a_delete_does_not_bring_the_video_back() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Videos);
        _t.Responses["post_VideoBulkDelete"] = _ => FakeTransport.Json(new { success = true, results = new[] { new { videoId = "v2", success = true } } });
        var answers = new TaskCompletionSource();
        _t.Waits = answers.Task;
        var refresh = _list.RefreshAsync();
        _t.Waits = null;
        await _list.DeleteAsync(new[] { "v2" });
        answers.SetResult();
        Assert.False(await refresh);
        Assert.Equal(new[] { "v1" }, _list.Items.Select(v => v.Id));
    });

    [Fact]
    public Task The_dashboard_keeps_its_cards_while_it_is_read_and_when_a_card_fails() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Dashboard);
        var raised = new List<string?>();
        _dashboard.PropertyChanged += (_, e) =>
        {
            raised.Add(e.PropertyName);
            Assert.True(_dashboard is { IsLoading: false, HasLoaded: true, Counts: not null, Recent.Count: 2, Held: not null, CommentSummary: not null, Overview: not null });
        };
        await _dashboard.RefreshAsync();
        Assert.Empty(raised);

        _cards.Fails = true;
        await _dashboard.RefreshAsync();
        Assert.Empty(raised);
        Assert.False(_dashboard.TasksFailed || _dashboard.RecentFailed || _dashboard.DraftsFailed || _dashboard.HeldFailed || _dashboard.TotalsFailed || _dashboard.RecentCommentsFailed);

        _cards.Fails = false;
        _videos[0] = ("v1", "published");
        await _dashboard.RefreshAsync();
        Assert.Equal(new[] { nameof(DashboardViewModel.Counts), nameof(DashboardViewModel.Latest), nameof(DashboardViewModel.Recent) }, raised.Distinct().Order());
    });

    [Fact]
    public Task A_new_upload_shows_in_the_lists_without_a_reload() => UiThread.RunAsync(async () =>
    {
        _videos = new() { ("v2", "published") };
        await StartAsync(StudioPages.Videos);
        _queue.Put("old", UploadPhase.Done, "v2");
        _queue.Put("up1", UploadPhase.Uploading, "v9");
        await AfterAsync(20);
        // One that was done before is no news
        Assert.Equal(0, ListReads);
        _videos.Insert(0, ("v9", "processing"));
        _queue.Put("up1", UploadPhase.Done, "v9");
        await AfterAsync(1);
        Assert.Equal((1, "v9"), (ListReads, _list.Items[0].Id));
    });

    [Fact]
    public Task An_upload_row_says_how_the_processing_ended_and_opens_the_editor() => UiThread.RunAsync(async () =>
    {
        var l = new Localizer("en");
        var states = new Dictionary<string, string?> { ["a"] = "processing", ["b"] = "processing", ["c"] = "processing" };
        _t.Responses[VideoRoute] = r => states[r.PathParams["id"]] is { } state
            ? FakeTransport.Json(new { result = new { id = r.PathParams["id"], title = "T", channelId = "c1", uploadStatus = state } })
            : throw StudioApiException.FromServer("not found", 404, null);
        await StartAsync(StudioPages.Uploads);
        foreach (var id in states.Keys) _queue.Put("up-" + id, UploadPhase.Done, id);
        var opened = new List<string>();
        _uploads.OpenEditor = id =>
        {
            opened.Add(id);
            return Task.CompletedTask;
        };
        UploadRowText Row(string id) => _uploads.RowText(l, _uploads.Items.Single(i => i.Id == "up-" + id));

        await AfterAsync(20);
        Assert.All(states.Keys, id => Assert.Equal("Uploaded. We’re getting the video ready.", Row(id).Main));
        (states["a"], states["b"], states["c"]) = ("ready", "failed", null);
        await AfterAsync(15);
        Assert.Equal(("Your video has finished processing.", UploadRowTone.Done), (Row("a").Main, Row("a").Tone));
        Assert.Equal(("Your video could not be processed.", UploadRowTone.Stopped), (Row("b").Main, Row("b").Tone));
        Assert.Equal("This video was deleted.", Row("c").Main);
        Assert.Equal(new[] { UploadRowButton.Edit, UploadRowButton.Remove }, Row("a").Buttons);
        Assert.Equal(new[] { UploadRowButton.Edit, UploadRowButton.Remove }, Row("b").Buttons);
        Assert.Equal(new[] { UploadRowButton.Remove }, Row("c").Buttons);

        // All of them ended: nothing more is asked
        _t.Sent.Clear();
        await AfterAsync(60);
        Assert.Empty(_t.Calls(VideoRoute));

        await _uploads.EditVideoAsync("up-a");
        Assert.Equal(new[] { "a" }, opened);
        states["a"] = null;
        await _uploads.EditVideoAsync("up-a");
        Assert.Equal(new[] { "a" }, opened);
        Assert.Equal("This video was deleted.", Row("a").Main);
    });

    [Fact]
    public Task Without_an_answer_an_upload_row_stays_as_it_is() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Uploads);
        _queue.Put("up1", UploadPhase.Done, "a");
        foreach (var refusal in new Exception[] { new RateLimitedException(TimeSpan.FromSeconds(9)), StudioApiException.FromServer("no", 403, null), StudioApiException.FromServer("off", 404, "feature_off") })
        {
            _t.Responses[VideoRoute] = _ => throw refusal;
            await AfterAsync(20);
            Assert.Equal("Uploaded. We’re getting the video ready.", _uploads.RowText(new Localizer("en"), _uploads.Items.Single()).Main);
        }
    });

    [Fact]
    public Task Many_uploaded_videos_are_asked_about_a_few_at_a_time_and_all_in_turn() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Uploads);
        for (var i = 0; i < 25; i++) _queue.Put("up" + i, UploadPhase.Done, "v" + i);
        await AfterAsync(20);
        Assert.Equal(UploadsViewModel.AskedAtOnce, _t.Calls(VideoRoute).Count);
        await AfterAsync(15);
        await AfterAsync(15);
        Assert.Equal(25, _t.Calls(VideoRoute).Select(c => c.PathParams["id"]).Distinct().Count());
    });

    /// <summary>Someone may be about to approve a comment: its text must not change under them.</summary>
    [Fact]
    public Task Comments_are_never_read_in_the_background() => UiThread.RunAsync(async () =>
    {
        await StartAsync(StudioPages.Comments);
        _queue.Put("up1", UploadPhase.Uploading, "v1");
        await AfterAsync(20);
        _queue.Put("up1", UploadPhase.Done, "v1");
        _keep.CameBack();
        await AfterAsync(60);
        Assert.Empty(_t.Sent);
        Assert.Equal(0, _cards.Reads);
    });

    [Fact]
    public void The_row_has_its_words_in_both_languages()
    {
        var now = DateTimeOffset.UnixEpoch;
        var item = new UploadSnapshot("u", "/v.mp4", "t", UploadPhase.Done, 100, 100, "v", null);
        string Main(string language, UploadOutcome outcome) => UploadRowText.Of(new Localizer(language), item, new UploadRowContext(now, Outcome: outcome)).Main;
        Assert.Equal("اكتملت معالجة مرئيك.", Main("ar", UploadOutcome.Ready));
        Assert.Equal("تعذرت معالجة مرئيك.", Main("ar", UploadOutcome.Failed));
        Assert.Equal("حُذف هذا المرئي.", Main("ar", UploadOutcome.Deleted));
        Assert.Equal(("Edit video", "تعديل المرئي"), (new Localizer("en")["studio.upload.edit"], new Localizer("ar")["studio.upload.edit"]));
        // Its passed publish time still comes first, and it can be edited
        var row = UploadRowText.Of(new Localizer("en"), item, new UploadRowContext(now, HasPublishPassed: true, Outcome: UploadOutcome.Ready, CanEdit: true));
        Assert.Equal(new[] { UploadRowButton.PublishTime, UploadRowButton.Edit, UploadRowButton.Remove }, row.Buttons);
        Assert.False(UploadRowText.Of(new Localizer("en"), item, new UploadRowContext(now, Outcome: UploadOutcome.Ready, CanEdit: true)).IsFirstMain);
    }

    private sealed class Queue : IUploadService
    {
        private readonly Dictionary<string, UploadSnapshot> _items = new();

        public event EventHandler<string>? Changed;
        public string AccountId => "u1";
        public IReadOnlyList<UploadSnapshot> List() => _items.Values.ToList();

        public void Put(string id, UploadPhase phase, string videoId)
        {
            _items[id] = new UploadSnapshot(id, "/" + id + ".mp4", id, phase, 50, 100, videoId, null);
            Changed?.Invoke(this, id);
        }

        public string Enqueue(UploadSpec spec) => throw new NotSupportedException();
        public void Pause(string id) { }
        public void Resume(string id) { }
        public void Retry(string id) { }
        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(true);
        public void GoOn() { }
        public Task CancelAsync(string id) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string id) => _items.Remove(id);
        public void Dispose() { }
    }

    private sealed class CountedDashboard : IStudioDashboardApi
    {
        public Func<List<(string Id, string Status)>> Read = () => new();
        public int Reads;
        public bool Fails;

        private Task<T> Answer<T>(T value) => Fails ? Task.FromException<T>(StudioApiException.FromServer("busy", 503, null)) : Task.FromResult(value);

        public Task<DashboardContentCounts> GetContentCountsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Answer(new DashboardContentCounts { Processing = Read().Count(v => v.Status == "processing"), Published = Read().Count(v => v.Status == "published") });
        }

        public Task<IReadOnlyList<DashboardVideo>> ListContentAsync(string channelId, string status, int limit, string? sort = null, CancellationToken cancellationToken = default) =>
            Answer<IReadOnlyList<DashboardVideo>>(Read().Where(v => v.Status == status).Select(v => new DashboardVideo { Id = v.Id, Title = v.Id, StudioStatus = v.Status }).ToList());

        public Task<DashboardHeldComments> ListHeldCommentsAsync(string channelId, int limit, CancellationToken cancellationToken = default) =>
            Answer(new DashboardHeldComments(new[] { new DashboardComment { Id = "k1", Text = "Text" } }, 1));

        public Task<DashboardCommentSummary> GetCommentSummaryAsync(string channelId, CancellationToken cancellationToken = default) => Answer(new DashboardCommentSummary { Inbox = 2 });

        public Task<DashboardChannelOverview> GetChannelOverviewAsync(string channelId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default) =>
            Answer(new DashboardChannelOverview());

        public Task<double> GetVideoWatchTimeAsync(string channelId, string videoId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default) =>
            Answer(60.0);
    }
}
