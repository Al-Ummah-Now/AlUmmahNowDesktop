using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>
/// Blocking a channel and reporting a Short, asked of QA as the viewer app asks, with the seeded accounts (wiki
/// AUN-VIEWER-BLOCKS). Before a release (qa-reads.yml, with QA_SEED_PASSWORD set) only what nobody else can notice: a
/// guest's block, which is on the device, and the server's own list of reasons.
///
/// The account's block and the report are only for a run by hand, with AUN_QA_WRITES set: the release checks of the other
/// apps read QA with the same accounts, and would find the Shorts gone or a report that waits. It puts back the block and
/// the subscriptions, and closes its reports before it deletes the Short made for them. What the server keeps: the closed
/// reports. Every run also closes what a stopped one left.
///
/// No report is made for child safety, which alerts people: the server's own list of reasons is compared instead.
/// The repository is public: the report names steps, never a value from an answer.
/// </summary>
public sealed class QaBlockAndReportTests
{
    private const string Seeded = "QA Nasheed Short"; // The seed's one Short, on a channel of qa-creator
    private const string Mark = "[qa-check] Blocks and reports of the desktop viewer";
    private static readonly Uri Api = AppBrand.Current.Qa.VideosApi;

    private readonly List<string> _done = new();
    private readonly List<string> _mistakes = new();

    [Fact]
    public async Task A_block_and_a_report_reach_QA()
    {
        var password = Environment.GetEnvironmentVariable("QA_SEED_PASSWORD");
        var report = Environment.GetEnvironmentVariable("AUN_QA_WRITES_REPORT");
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(report)) return; // qa-reads.yml fails when there is no report
        Assert.All(new[] { AppBrand.Current.Qa.Auth, Api, AppBrand.Current.Qa.AdminApi }, site => Assert.Contains(".qa.", site.Host));

        var folder = Directory.CreateTempSubdirectory("qa-blocks").FullName;
        try
        {
            using var owner = await QaAccount.SignInAsync(AppBrand.Current.Qa.ViewerClient, "qa-creator", password);
            using var account = await QaAccount.SignInAsync(AppBrand.Current.Qa.ViewerClient, "qa-viewer", password);
            using var creator = new App(owner.Session, Path.Combine(folder, "creator.json"));
            using var viewer = new App(account.Session, Path.Combine(folder, "viewer.json"));
            using var guest = new App(new NoSession(), Path.Combine(folder, "guest.json"));

            var item = (await creator.Site.ShortsAsync(null, default)).Items.FirstOrDefault(i => i.Title.For("en").StartsWith(Seeded, StringComparison.Ordinal));
            Assert.True(item is { Id: not null, ChannelId: not null }, "The seeded Short is not among QA's Shorts");
            var (channel, name) = (item!.ChannelId!, item.Attribution ?? item.Title);

            await Step("a guest's block", () => GuestAsync(guest, channel, name));
            await Step("the reasons and fields of a report", () => FieldsAsync(viewer));
            var admin = await QaAccount.AdminTokenAsync(password);
            if (Environment.GetEnvironmentVariable("AUN_QA_WRITES") == "true")
            {
                await Step("the creator's own channel", () => OwnChannelAsync(creator, channel, name));
                await Step("a block of the account", () => AccountAsync(viewer, channel, name));
                await Step("a report", () => ReportsAsync(viewer, owner, channel, admin));
            }

            await Step("nothing left open", () => NothingLeftAsync(viewer.Http, admin));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
            await File.WriteAllLinesAsync(report, new[] { $"QA blocks and reports: {_done.Count} checks passed, {_mistakes.Count} mistakes" }
                .Concat(_done.Select(d => "passed: " + d)).Concat(_mistakes.Select(m => "MISTAKE " + m)));
        }

        Assert.True(_mistakes.Count == 0, _mistakes.Count + " mistakes, named in the report");
    }

    // ---- Blocks ----

    /// <summary>The app offers neither Report nor Block there; the server refuses the block too.</summary>
    private async Task OwnChannelAsync(App creator, string channel, LocalizedText name)
    {
        var identity = new ViewerIdentityViewModel(creator.Auth, creator.Settings, creator.Store, creator.Words) { Client = creator.Site };
        await identity.RefreshAsync();
        Check(identity.Owns(channel), "the app knows the creator's own channel, so its Shorts have no Report and no Block channel");
        var blocked = await creator.Blocks.BlockAsync(channel, name);
        if (blocked) await creator.Blocks.UndoAsync();
        Check(!blocked && creator.Says("viewer.blocks.failed"), "the server refuses to block one's own channel, and the app says that it could not");
    }

    private async Task GuestAsync(App guest, string channel, LocalizedText name)
    {
        Check(await SeesAsync(guest, channel), "a guest sees the channel's Short");
        Check(await guest.Blocks.BlockAsync(channel, name) && guest.Says("viewer.blocks.done"), "a guest blocks on the device");
        await GoneAsync(guest, channel, "a guest");
        var listed = await guest.Blocks.DetailsAsync(default);
        Check(listed.Count == 1 && listed[0].Id == channel && listed[0].Name != null, "a guest's list has the channel's name from the server");
        Check(await guest.Blocks.UnblockAsync(listed[0]) && await SeesAsync(guest, channel), "a guest unblocks, and the Short is back");
        await Refused<AuthRequiredException>(() => guest.Client.ReportVideoAsync("none", "other", null, default), "a guest's report is not sent from the app");
        // Where the app sends a guest to report
        using var page = await guest.Http.GetAsync(new Uri(AppBrand.Current.Qa.Web, "en/report?type=video&id=none"));
        Check(page.IsSuccessStatusCode, "the website's report page, which the app opens for a guest, is there");
    }

    private async Task AccountAsync(App viewer, string channel, LocalizedText name)
    {
        await viewer.Blocks.RefreshAsync();
        // Left by a run that was stopped
        if (viewer.Blocks.Entries.FirstOrDefault(e => e.Id == channel) is { } left) await viewer.Blocks.UnblockAsync(left);
        var others = viewer.Blocks.Entries.Count;
        Check(await SeesAsync(viewer, channel), "signed in, the channel's Short is seen");
        var subscribed = await SubscribedAsync(viewer);

        try
        {
            Check(await viewer.Blocks.BlockAsync(channel, name) && (viewer.Says("viewer.blocks.done") || viewer.Says("viewer.blocks.doneUnsubscribed")), "the account blocks the channel");
            var kept = await viewer.Client.ListAsync(false, default);
            Check(kept.Count == others + 1 && kept[0].Id == channel && kept[0].Kind == "channel", "the server's list has it, the newest first");
            Check((await viewer.Client.ListAsync(true, default)).Any(e => e.Id == channel && e.Name != null), "the list in Settings has its name");
            Check((await viewer.Client.MergeAsync(new[] { new BlockedEntry("channel", channel) }, default)).Count(e => e.Id == channel) == 1, "a device's list joins the account's without a second one");
            await GoneAsync(viewer, channel, "signed in,");
        }
        finally
        {
            // Also when a check above failed. Undo subscribes again as whom the block ended it
            await viewer.Blocks.UndoAsync();
        }

        Check((await viewer.Client.ListAsync(false, default)).All(e => e.Id != channel), "after Undo the server's list is without it");
        Check(await SeesAsync(viewer, channel), "after Undo the Short is back");
        Check(subscribed.SetEquals(await SubscribedAsync(viewer)), "after Undo the subscriptions are as before");
    }

    private static async Task<HashSet<string?>> SubscribedAsync(App app) =>
        (await app.Site.SubscribedChannelsAsync(new SubscribedChannelsQuery(), 1, default)).Channels.Select(c => c.Id).ToHashSet<string?>();

    /// <summary>The lists of the app that show the seeded Short.</summary>
    private static (string Name, Func<Task<IEnumerable<string?>>> Channels)[] Lists(App app, string channel) => new (string, Func<Task<IEnumerable<string?>>>)[]
    {
        ("Shorts", async () => (await app.Site.ShortsAsync(null, default)).Items.Select(i => i.ChannelId)),
        ("the channel's Shorts", async () => (await app.Site.ChannelItemsAsync(channel, "shorts", null, default)).Items.Select(_ => (string?)channel)),
        ("search", async () => (await app.Site.SearchAsync(new ViewerSearchQuery(Seeded, "video"), default)).Items.Select(i => i.ChannelId)),
    };

    private static async Task<bool> SeesAsync(App app, string channel)
    {
        foreach (var (_, channels) in Lists(app, channel))
            if (!await SoonAsync(async () => (await channels()).Contains(channel))) return false;
        return true;
    }

    private async Task GoneAsync(App app, string channel, string who)
    {
        foreach (var (list, channels) in Lists(app, channel))
            Check(await SoonAsync(async () => !(await channels()).Contains(channel)), $"{who} {list}: nothing of the blocked channel");
    }

    // ---- Reports ----

    private async Task FieldsAsync(App viewer)
    {
        using var contract = JsonDocument.Parse(await viewer.Http.GetStringAsync(new Uri(Api, "/openapi.json")));
        var fields = contract.RootElement.GetProperty("paths").GetProperty("/api/moderation/reports").GetProperty("post").GetProperty("requestBody")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("properties");
        string?[] Values(string field) => fields.GetProperty(field).GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ToArray();
        Check(Values("reason").ToHashSet().SetEquals(ViewerBlocksViewModel.Reasons), "every reason in the menu is one of the server's, and none of its is missing");
        Check(Values("entityType").Contains("video"), "a video can be reported");
        Check(fields.GetProperty("description").GetProperty("maxLength").GetInt32() >= ViewerBlocksViewModel.MostDetails, "the server takes details as long as the app does");
    }

    private async Task ReportsAsync(App viewer, QaAccount owner, string channel, string admin)
    {
        // An account reports a video once, for ever: only a new one shows that a report is taken
        var made = await MakeShortAsync(viewer.Http, await owner.TokenAsync(default), channel);
        var mayBeOpen = false;
        try
        {
            await viewer.Blocks.ReportAsync(made, "no_such_reason", "");
            Check(viewer.Says("studio.report.failed"), "the server refuses a reason it does not know, and the app says that it failed");
            mayBeOpen = true;
            await viewer.Blocks.ReportAsync(made, "other", Mark.PadRight(ViewerBlocksViewModel.MostDetails, '.'));
            Check(viewer.Says("studio.report.thankYou"), "a report with the longest details is taken, and the app thanks for it");
            await viewer.Blocks.ReportAsync(made, "spam", "");
            Check(viewer.Says("studio.report.alreadyReported"), "of a second report the app says that it was reported already");
        }
        finally
        {
            // The report first, also when something above broke: one whose Short is gone has no title, and stops the release
            // check of the Android app. While it is open the Short stays
            var left = mayBeOpen ? await CloseAsync(viewer.Http, admin, made) : null;
            Check(left == null, "the report came to the moderators, and is closed" + (left == null ? "" : ": " + left + "; its Short is kept"));
            if (left == null)
            {
                using var removed = await SendAsync(viewer.Http, HttpMethod.Delete, new Uri(Api, "/api/videos/" + Uri.EscapeDataString(made)), await owner.TokenAsync(default), null, channel);
                using var purged = await SendAsync(viewer.Http, HttpMethod.Delete, new Uri(Api, "/api/videos/" + Uri.EscapeDataString(made) + "/permanent"), await owner.TokenAsync(default), null, channel);
                Check(removed.IsSuccessStatusCode && purged.IsSuccessStatusCode, "the Short made for it is deleted");
            }
        }
    }

    /// <summary>Closes what a stopped run left, then reads the queue the moderators see, as the other apps do.</summary>
    private async Task NothingLeftAsync(HttpClient http, string admin)
    {
        var left = await CloseAsync(http, admin, null);
        Check(left == null, "no report of this check is open" + (left == null ? "" : ": " + left));
        using var answer = await SendAsync(http, HttpMethod.Get, new Uri(AppBrand.Current.Qa.AdminApi, "/api/moderation/queue?pageSize=100&sort=newest"), admin, null);
        if (!answer.IsSuccessStatusCode) throw new CatalogException("HTTP " + (int)answer.StatusCode + " for the queue");
        using var queue = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        var items = queue.RootElement.GetProperty("result").GetProperty("items").EnumerateArray().ToArray();
        var mine = items.Count(i => i.GetProperty("latest").EnumerateArray().Any(l =>
            l.GetProperty("description") is { ValueKind: JsonValueKind.String } text && text.GetString()!.StartsWith(Mark, StringComparison.Ordinal)));
        var nameless = items.Count(i => i.GetProperty("item").GetProperty("title").ValueKind != JsonValueKind.String);
        Check(mine == 0, $"the moderators' queue has {mine} of this check's (it has {items.Length} items, {nameless} without a title)");
    }

    /// <summary>A private Short of the creator's that has no file. The cleanup of QA deletes one with this title that a stopped run left.</summary>
    private static async Task<string> MakeShortAsync(HttpClient http, string token, string channel)
    {
        var body = JsonSerializer.Serialize(new
        {
            title = "E2E Temp desktop report " + Guid.NewGuid().ToString("N"),
            description = Mark,
            visibility = "private",
            format = "short",
            fileSize = Random.Shared.Next(1_000, 1_000_000),
            mimeType = "video/mp4",
        });
        using var answer = await SendAsync(http, HttpMethod.Post, new Uri(Api, "/api/videos/upload/initiate"), token, body, channel);
        if (!answer.IsSuccessStatusCode) throw new CatalogException("HTTP " + (int)answer.StatusCode + " for a Short to report");
        using var made = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        return made.RootElement.GetProperty("result").GetProperty("videoId").GetString()!;
    }

    /// <summary>
    /// Dismisses this check's own open reports, known by their words, also those a stopped run left, and nobody else's.
    /// Null when that went well, else what went wrong.
    /// </summary>
    /// <param name="awaited">A video whose report must be among them: it comes to the moderators a little later.</param>
    private static async Task<string?> CloseAsync(HttpClient http, string token, string? awaited)
    {
        var reports = new Uri(AppBrand.Current.Qa.AdminApi, "/api/moderation/reports");
        var isClosed = awaited == null;
        string? wrong = null;
        await SoonAsync(async () =>
        {
            wrong = null;
            try
            {
                using var answer = await SendAsync(http, HttpMethod.Get, new Uri(reports, "?status=pending&entity_type=video&limit=100"), token, null);
                if (!answer.IsSuccessStatusCode)
                {
                    wrong = "the list answered HTTP " + (int)answer.StatusCode;
                    return false;
                }

                using var found = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
                foreach (var row in found.RootElement.GetProperty("result").GetProperty("reports").EnumerateArray())
                {
                    string? Text(string field) => row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    if (Text("description")?.StartsWith(Mark, StringComparison.Ordinal) != true) continue;
                    using var done = await SendAsync(http, HttpMethod.Post, new Uri(reports, "reports/" + Uri.EscapeDataString(Text("id")!) + "/action"), token, JsonSerializer.Serialize(new { action = "dismissed", notes = Mark }));
                    if (!done.IsSuccessStatusCode) wrong = "closing one answered HTTP " + (int)done.StatusCode;
                    else if (Text("entity_id") == awaited) isClosed = true;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                wrong = ex.GetType().Name; // Asked again
            }

            if (!isClosed) wrong ??= "it did not come within the time";
            return wrong == null;
        }, seconds: awaited == null ? 30 : 180);
        return wrong;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, Uri uri, string token, string? body, string? channel = null)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (channel != null) request.Headers.Add("channelId", channel);
        if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await http.SendAsync(request);
    }

    // ---- The check itself ----

    private void Check(bool isRight, string what) => (isRight ? _done : _mistakes).Add(what);

    private async Task Refused<T>(Func<Task> call, string what) where T : Exception
    {
        try
        {
            await call();
            _mistakes.Add(what);
        }
        catch (T)
        {
            _done.Add(what);
        }
    }

    /// <summary>A step that breaks is one mistake, and the next are still tried.</summary>
    private async Task Step(string name, Func<Task> step)
    {
        try { await step(); }
#pragma warning disable CA1031 // Every failure becomes a line of the report
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // The app's own words for an answer hold its path, which can hold an id
            _mistakes.Add($"{name}: {ex.GetType().Name} {(ex is CatalogException && ex.Message.StartsWith("HTTP ", StringComparison.Ordinal) ? ex.Message[..8] : "")}".TrimEnd());
        }
    }

    private static async Task<bool> SoonAsync(Func<Task<bool>> isSo, int seconds = 15)
    {
        for (var until = DateTimeOffset.UtcNow.AddSeconds(seconds); ; await Task.Delay(1_000))
        {
            if (await isSo()) return true;
            if (DateTimeOffset.UtcNow >= until) return false;
        }
    }

    /// <summary>What the viewer app puts together at its start (Program.cs), for one person.</summary>
    private sealed class App : IDisposable
    {
        public App(IAuthSession session, string settings)
        {
            Words = new Localizer { Language = "en" };
            var handler = new ViewerBlocksHandler(Api, new ViewerLanguageHandler(Words));
            Http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(AppBrand.Token + "Linux/0.1");
            Auth = new AuthViewModel(session);
            Store = new SettingsStore(settings);
            Settings = Store.Load();
            Client = new HttpViewerBlocksClient(Http, Api, session);
            Blocks = new ViewerBlocksViewModel(Client, Auth, Settings, Store, Words);
            handler.Blocks = () => Blocks.Entries;
            Site = new HttpViewerSearchClient(new HttpCatalogClient(Http, Api, HttpLiveClient.TokenOf(session)), Api, Http, session);
        }

        public Localizer Words { get; }
        public HttpClient Http { get; }
        public AuthViewModel Auth { get; }
        public AppSettings Settings { get; }
        public SettingsStore Store { get; }
        public HttpViewerBlocksClient Client { get; }
        public ViewerBlocksViewModel Blocks { get; }
        public HttpViewerSearchClient Site { get; }

        public bool Says(string key) => Blocks.Notice == Words[key];

        public void Dispose() => Http.Dispose();
    }

    private sealed class NoSession : IAuthSession
    {
        public event EventHandler? AccountChanged { add { } remove { } }
        public AuthAccount? Account => null;
        public void Restore() { }
        public Task SignInAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) => throw new AuthRequiredException("Sign in required");
        public void SignOut() { }
    }
}
