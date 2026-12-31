using System.Collections;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlUmmahNow.Admin.Review;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Native.Duplicates;
using AlUmmahNow.CoreBridge.Native.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.CoreBridge.Temporary;
using AlUmmahNow.Tests.Shared;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>
/// Every read of the viewer, Studio and Admin apps, asked of the QA sites through the apps' own clients and the real
/// core, as the seeded accounts. It fails when an answer or one row of it cannot be read, when an id, title or name
/// comes out blank (a field the server names differently), and when a list the seed fills is empty. Reads only.
///
/// It runs before a release (qa-reads.yml), with QA_SEED_PASSWORD set, never on a pull request; there
/// <see cref="QaReadsTests"/> checks that each read of the clients is named here.
///
/// The repository is public: the report names calls, types and fields, never a value from an answer.
/// </summary>
public sealed partial class QaReadCheckTests
{
    private const string Probe = "QA"; // In the titles of the seed's videos
    private const string Lesson = "Introduction to Tafsir"; // The seed's video with chapters, subtitles and comments
    private const int MinReads = 90;

    private static readonly BrandTenant Qa = new(AppBrand.Current, AppBrand.Current.Qa);
    private static readonly HashSet<string> Names = new() { "Id", "Title", "Name", "DisplayName" };

    private readonly HashSet<string> _done = new();
    private readonly List<string> _notes = new();
    private readonly List<string> _mistakes = new();

    [Fact]
    public async Task Every_answer_of_QA_can_be_read()
    {
        var password = Environment.GetEnvironmentVariable("QA_SEED_PASSWORD");
        if (string.IsNullOrEmpty(password)) return; // qa-reads.yml fails when there is no report
        Assert.All(new[] { Qa.AuthIssuer, Qa.VideosApi, AppBrand.Current.Qa.AdminApi }, site => Assert.Contains(".qa.", site.Host));

        using var creator = await QaAccount.SignInAsync(AppBrand.Current.Qa.StudioClient, "qa-creator", password);
        using var viewer = await QaAccount.SignInAsync(AppBrand.Current.Qa.ViewerClient, "qa-viewer", password);
        var studio = new StudioApiClient(creator.Transport);
        var channels = await List("StudioApiClient.ListMyChannelsAsync", () => studio.ListMyChannelsAsync(), seeded: true);
        string? channel = channels?.FirstOrDefault()?.Id, video = null;
        foreach (var own in channels ?? Array.Empty<StudioChannel>())
        {
            // One of the seed's channels has the video with chapters and subtitles
            var found = await List("StudioApiClient.ListContentAsync",
                async () => (await studio.ListContentAsync(new StudioContentQuery { ChannelId = own.Id, Text = Lesson })).Items);
            video = found?.FirstOrDefault(v => v.Title.Contains(Lesson, StringComparison.Ordinal))?.Id;
            if (video == null) continue;
            channel = own.Id;
            break;
        }

        if (video == null) _mistakes.Add("no channel of the seeded creator has the video " + Lesson);
        if (channel != null)
        {
            await StudioLibraryReads(studio, channel, video);
            using var http = new StudioHttpClient(Qa.VideosApi, creator.TokenAsync, QaAccount.UserAgent);
            await StudioNumberReads(http, channel, video);
            await StudioChannelReads(http, channel);
            await StudioPageReads(http, channel, video);
            await StudioLiveReads(new StudioServicesClient(http), channel);
            await StudioCollaborationReads(http, channel, video);
            if (video != null) await StudioVideoReads(http, channel, video);
            await CoreReads(creator, viewer, channel);
            await ViewerReads(viewer, creator, channel, video);
        }

        await AdminReads(await QaAccount.AdminTokenAsync(password));

        var report = new[] { $"QA read check: {_done.Count} reads answered, {_mistakes.Count} mistakes" }
            .Concat(_mistakes.Distinct().Select(m => "MISTAKE " + m)).Concat(_notes.Select(n => "note: " + n));
        if (Environment.GetEnvironmentVariable("AUN_QA_REPORT") is { Length: > 0 } path) await File.WriteAllLinesAsync(path, report);
        Assert.True(_mistakes.Count == 0, _mistakes.Count + " mistakes, named in the report");
        Assert.True(_done.Count > MinReads, $"Only {_done.Count} reads answered");
    }

    // ---- Studio ----

    private async Task StudioLibraryReads(StudioApiClient studio, string channel, string? video)
    {
        foreach (var status in Enum.GetValues<StudioContentStatus>())
        {
            await List("StudioApiClient.ListContentAsync",
                async () => (await studio.ListContentAsync(new StudioContentQuery { ChannelId = channel, Status = status })).Items,
                seeded: status is StudioContentStatus.All or StudioContentStatus.Published);
        }

        await List("StudioApiClient.ListVideosAsync", async () => (await studio.ListVideosAsync(new StudioVideoQuery { ChannelId = channel })).Items, seeded: true);
        await Read("StudioApiClient.ContentCountsAsync", () => studio.ContentCountsAsync(channel));
        await List("StudioApiClient.ListPlaylistsAsync", () => studio.ListPlaylistsAsync(channel), seeded: true);
        await List("StudioApiClient.SuggestAsync", () => studio.SuggestAsync(Probe, channel), seeded: true);
        var (from, to) = Period();
        await Read("StudioApiClient.ChannelAnalyticsAsync", () => studio.ChannelAnalyticsAsync(channel, from, to));
        await List("StudioApiClient.ListDeletedAsync", () => studio.ListDeletedAsync(channel));
        if (video == null) return;
        await Read("StudioApiClient.GetVideoAsync", () => studio.GetVideoAsync(channel, video));
        await Read("StudioApiClient.VideoAnalyticsAsync", () => studio.VideoAnalyticsAsync(video, from, to));
    }

    private async Task StudioNumberReads(StudioHttpClient http, string channel, string? video)
    {
        var (from, to) = Period();
        var (first, last) = (from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var window = new AnalyticsDateWindow(first, last, "Etc/UTC");
        var analytics = new StudioAnalyticsClient(http);
        var totals = await Read("StudioAnalyticsClient.GetChannelAnalyticsAsync", () => analytics.GetChannelAnalyticsAsync(channel, window));
        if (totals?.TotalVideos == 0) _mistakes.Add("StudioAnalyticsClient.GetChannelAnalyticsAsync: no videos, though the seed has some");
        await List("StudioAnalyticsClient.GetTopContentAsync", async () => (await analytics.GetTopContentAsync(channel, window)).Items);
        var services = new StudioServicesClient(http);
        await Read("StudioServicesClient.SummaryAsync", () => services.SummaryAsync(channel, from, to));
        await List("StudioServicesClient.DailyAsync", () => services.DailyAsync(channel, from, to));
        var dashboard = new StudioDashboardClient(http);
        var counts = await Read("StudioDashboardClient.GetContentCountsAsync", () => dashboard.GetContentCountsAsync(channel));
        if (counts?.Published == 0) _mistakes.Add("StudioDashboardClient.GetContentCountsAsync: nothing published, though the seed has some");
        await List("StudioDashboardClient.ListContentAsync", () => dashboard.ListContentAsync(channel, "published", 5), seeded: true);
        await List("StudioDashboardClient.ListHeldCommentsAsync", async () => (await dashboard.ListHeldCommentsAsync(channel, 5)).Items);
        await Read("StudioDashboardClient.GetCommentSummaryAsync", () => dashboard.GetCommentSummaryAsync(channel));
        await Read("StudioDashboardClient.GetChannelOverviewAsync", () => dashboard.GetChannelOverviewAsync(channel, first, last, "Etc/UTC"));
        if (video == null) return;
        await Read("StudioDashboardClient.GetVideoWatchTimeAsync", () => dashboard.GetVideoWatchTimeAsync(channel, video, first, last, "Etc/UTC"));
        await Read("StudioAnalyticsClient.GetVideoAnalyticsAsync", () => analytics.GetVideoAnalyticsAsync(channel, video, window));
        await Read("StudioAnalyticsClient.GetVideoRetentionAsync", () => analytics.GetVideoRetentionAsync(channel, video, window));
        await Read("StudioServicesClient.VideoAsync", () => services.VideoAsync(video, from, to));
        await Read("StudioServicesClient.RetentionAsync", () => services.RetentionAsync(video, from, to));
    }

    private async Task StudioChannelReads(StudioHttpClient http, string channel)
    {
        var profile = new StudioProfileClient(http);
        await Read("StudioProfileClient.GetAsync", () => profile.GetAsync(channel));
        await Read("StudioProfileClient.HandleAvailabilityAsync", () => profile.HandleAvailabilityAsync(channel, "qa-read-check"));
        await Read("StudioProfileClient.TranslationSettingsAsync", () => profile.TranslationSettingsAsync(channel));
        await List("StudioProfileClient.QuranEditionsAsync", () => profile.QuranEditionsAsync("en"));
        await List("StudioProfileClient.ChannelQuranEditionsAsync", () => profile.ChannelQuranEditionsAsync(channel));
        var settings = new StudioChannelSettingsClient(http);
        await List("StudioChannelSettingsClient.TeamAsync", async () => (await settings.TeamAsync(channel)).Members, seeded: true);
        await List("StudioChannelSettingsClient.PeopleAsync", () => settings.PeopleAsync(channel, Probe));
        await List("StudioChannelSettingsClient.ActivityAsync", async () => (await settings.ActivityAsync(channel, null)).Entries);
        await Read("StudioChannelSettingsClient.CreatorAsync", () => settings.CreatorAsync());
        await Read("StudioChannelSettingsClient.MoveStateAsync", () => settings.MoveStateAsync(channel));
        await List("StudioChannelSettingsClient.MoveReceiversAsync", () => settings.MoveReceiversAsync(channel, Probe));
        await List("StudioChannelSettingsClient.TemplatesAsync", async () => (await settings.TemplatesAsync()).Templates);
        var comments = new StudioCommentsClient(http);
        foreach (var tab in Enum.GetValues<StudioCommentTab>())
            await List("StudioCommentsClient.ListCommentsAsync", async () => (await comments.ListCommentsAsync(channel, new StudioCommentQuery { Tab = tab })).Items);
        await Read("StudioCommentsClient.CommentSummaryAsync", () => comments.CommentSummaryAsync(channel));
        await List("StudioCommentsClient.ListBlocksAsync", () => comments.ListBlocksAsync(channel));
        var services = new StudioServicesClient(http);
        await Read("StudioServicesClient.BrandKitAsync", () => services.BrandKitAsync(channel));
        var assets = await List("StudioServicesClient.AssetsAsync", async () => (await services.AssetsAsync(channel)).Assets);
        if (assets?.FirstOrDefault() is { } asset) await Read("StudioServicesClient.AssetDataAsync", () => services.AssetDataAsync(asset.Id, channel));
        else LeaveOut("StudioServicesClient.AssetDataAsync");
        await Read("StudioServicesClient.ChannelDefaultAllowDownloadsAsync", () => services.ChannelDefaultAllowDownloadsAsync(channel));
        await List("StudioServicesClient.TagSuggestionsAsync", async () =>
        {
            try
            {
                return await services.TagSuggestionsAsync(channel, "", 20);
            }
            catch (StudioApiException ex) when (ex.Status == 404)
            {
                // A server without them: the tag field has no suggestions
                return Array.Empty<TagSuggestion>();
            }
        });
        await Read("StudioServicesClient.QuranPassageAsync", () => services.QuranPassageAsync("1:1-7"));
        await Read("StudioSocialClient.OverviewAsync", () => new StudioSocialClient(http).OverviewAsync(channel));
        var import = await Read("YoutubeImportClient.StatusAsync", () => new YoutubeImportClient(http).StatusAsync(channel));
        if (import?.Import is { } started) await Read("YoutubeImportClient.ImportAsync", () => new YoutubeImportClient(http).ImportAsync(channel, started.Id));
        else LeaveOut("YoutubeImportClient.ImportAsync");
    }

    private async Task StudioPageReads(StudioHttpClient http, string channel, string? video)
    {
        var layout = new StudioLayoutClient(http);
        await List("StudioLayoutClient.SectionsAsync", () => layout.SectionsAsync(channel, "en"));
        await List("StudioLayoutClient.TabsAsync", async () => (await layout.TabsAsync(channel)).Tabs, seeded: true);
        await List("StudioLayoutClient.ChannelVideosAsync", async () => (await layout.ChannelVideosAsync(channel, null, "en")).Items, seeded: true);
        await List("StudioLayoutClient.ChannelPlaylistsAsync", async () => (await layout.ChannelPlaylistsAsync(channel, null, "en")).Items, seeded: true);
        await List("StudioLayoutClient.SuggestAsync", () => layout.SuggestAsync(Probe, "video", channel, 8, 0));
        if (video != null) await Read("StudioLayoutClient.VideoAsync", () => layout.VideoAsync(video, "en"));
        var playlists = new StudioPlaylistsClient(http);
        var playlist = (await List("StudioPlaylistsClient.ListAsync", async () => (await playlists.ListAsync(channel, null, null)).Items, seeded: true))?.FirstOrDefault();
        if (playlist != null)
            await List("StudioPlaylistsClient.ItemsAsync", async () => (await playlists.ItemsAsync(channel, playlist.Id, 0, 50)).Items, seeded: true);
        var posts = new StudioPostsClient(http);
        foreach (var state in Enum.GetValues<PostState>())
            await List("StudioPostsClient.ListAsync", async () => (await posts.ListAsync(channel, state, 1)).Items, seeded: state == PostState.Published);
        await Read("StudioDesignClient.DesignAsync", () => new StudioDesignClient(http, new HttpClient()).DesignAsync(channel));
        var site = new StudioSiteClient(http);
        if (await Read("StudioSiteClient.SiteAsync", () => site.SiteAsync(channel)) is null)
        {
            foreach (var name in new[] { "PagesAsync", "PageAsync", "DomainsAsync" }) LeaveOut("StudioSiteClient." + name);
        }
        else
        {
            var pages = await List("StudioSiteClient.PagesAsync", async () => (await site.PagesAsync(channel)).Pages);
            if (pages?.FirstOrDefault() is { } page) await Read("StudioSiteClient.PageAsync", () => site.PageAsync(channel, page.Id));
            else LeaveOut("StudioSiteClient.PageAsync");
            await Read("StudioSiteClient.DomainsAsync", () => site.DomainsAsync(channel));
        }

        var sources = new StudioSourcesClient(http);
        if (await Read("StudioSourcesClient.IsEnabledAsync", () => sources.IsEnabledAsync(channel)))
        {
            var found = await List("StudioSourcesClient.SearchAsync", () => sources.SearchAsync(channel, new QafSearch { Query = "الصلاة" }));
            await List("StudioSourcesClient.CatalogAsync", () => sources.CatalogAsync(channel, QafCatalogType.Book, "البخاري", "ar"));
            if (found?.FirstOrDefault() is { } passage) await Read("StudioSourcesClient.PassageAsync", () => sources.PassageAsync(channel, passage.Id, "ar"));
            else LeaveOut("StudioSourcesClient.PassageAsync");
        }
        else
        {
            foreach (var name in new[] { "SearchAsync", "CatalogAsync", "PassageAsync" }) LeaveOut("StudioSourcesClient." + name);
        }
    }

    private async Task StudioVideoReads(StudioHttpClient http, string channel, string video)
    {
        var services = new StudioServicesClient(http);
        await Read("StudioServicesClient.VideoForEditAsync", () => services.VideoForEditAsync(channel, video));
        await List("StudioServicesClient.ChaptersAsync", () => services.ChaptersAsync(channel, video), seeded: true);
        await List("StudioServicesClient.SubtitlesAsync", async () => (await services.SubtitlesAsync(channel, video)).Tracks, seeded: true);
        await Read("StudioServicesClient.AudioTracksAsync", () => services.AudioTracksAsync(video));
        await Read("StudioServicesClient.ScheduleAsync", () => services.ScheduleAsync(channel, video));
        await Read("StudioServicesClient.CategorySuggestionAsync", () => services.CategorySuggestionAsync(channel, video));
        await Read("StudioServicesClient.CaptionTitleAsync", () => services.CaptionTitleAsync(video));
        await Read("StudioServicesClient.ShareKitAsync", () => services.ShareKitAsync(channel, video));
        await List("StudioServicesClient.JobsAsync", () => services.JobsAsync(video, channel));
        await Read("StudioServicesClient.MinutesAsync", () => services.MinutesAsync(video, channel));
        var versions = await List("StudioServicesClient.VersionsAsync", async () => (await services.VersionsAsync(video, channel)).Versions);
        if (versions?.FirstOrDefault(v => v.State == CaptionVersionState.Ready) is { } version)
        {
            await Read("StudioServicesClient.VersionAsync", () => services.VersionAsync(video, version.Id, channel));
            await Read("StudioServicesClient.DownloadVersionAsync", () => services.DownloadVersionAsync(video, version.Id, CaptionFormat.Vtt, channel));
        }
        else
        {
            LeaveOut("StudioServicesClient.VersionAsync");
            LeaveOut("StudioServicesClient.DownloadVersionAsync");
        }

        var projects = new StudioProjectsClient(http);
        await Read("StudioProjectsClient.GetProjectAsync", () => projects.GetProjectAsync(channel, video));
        await Read("StudioProjectsClient.GetTimelineSourceAsync", () => projects.GetTimelineSourceAsync(channel, video, video));
        await Read("ImportUploadClient.ListDubsAsync", () => new ImportUploadClient(http).ListDubsAsync(video, default));
    }

    private async Task StudioLiveReads(StudioServicesClient services, string channel)
    {
        await Read("StudioServicesClient.LiveQuotaAsync", () => services.LiveQuotaAsync());
        var streams = await List("StudioServicesClient.ListLiveStreamsAsync", async () => (await services.ListLiveStreamsAsync(channel)).Items);
        if (streams?.FirstOrDefault()?.Id is { } stream)
        {
            await Read("StudioServicesClient.GetLiveStreamAsync", () => services.GetLiveStreamAsync(stream, channel));
            await Read("StudioServicesClient.GetLiveStateAsync", () => services.GetLiveStateAsync(stream, channel));
            await Read("StudioServicesClient.GetLiveChatAsync", () => services.GetLiveChatAsync(stream, channelId: channel));
            await List("StudioServicesClient.GetHeldLiveChatAsync", () => services.GetHeldLiveChatAsync(stream, channel));
        }
        else
        {
            foreach (var name in new[] { "GetLiveStreamAsync", "GetLiveStateAsync", "GetLiveChatAsync", "GetHeldLiveChatAsync" }) LeaveOut("StudioServicesClient." + name);
        }
    }

    private async Task StudioCollaborationReads(StudioHttpClient http, string channel, string? video)
    {
        var services = new StudioServicesClient(http);
        await Read("StudioServicesClient.CollaborationSettingsAsync", () => services.CollaborationSettingsAsync(channel));
        await List("StudioServicesClient.ChannelsToInviteAsync", () => services.ChannelsToInviteAsync(Probe));
        if (video != null) await Read("StudioServicesClient.CollaboratorsAsync", () => services.CollaboratorsAsync(channel, new CreditedItem(video)));
        string? invitation = null, shared = null;
        foreach (var joined in new[] { false, true })
        {
            // Through List, so collaborations switched off on QA are a note, not a failure
            var rows = await List("StudioServicesClient.CollaborationsAsync", async () => (await services.CollaborationsAsync(channel, joined)).Items);
            invitation ??= rows?.FirstOrDefault(c => c.Item != null)?.Id;
            if (joined) shared = rows?.FirstOrDefault(c => c.OpensAnalytics)?.Id;
        }

        var (from, to) = Period();
        var window = new AnalyticsDateWindow(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Etc/UTC");
        if (shared != null) await Read("StudioAnalyticsClient.GetSharedVideoAnalyticsAsync", () => new StudioAnalyticsClient(http).GetSharedVideoAnalyticsAsync(channel, shared, window));
        else LeaveOut("StudioAnalyticsClient.GetSharedVideoAnalyticsAsync");
        CollaborationPreview? preview = null;
        if (invitation != null)
        {
            await Read("StudioServicesClient.CollaborationAsync", () => services.CollaborationAsync(invitation));
            preview = await Read("StudioServicesClient.CollaborationPreviewAsync", () => services.CollaborationPreviewAsync(invitation));
        }
        else
        {
            foreach (var name in new[] { "CollaborationAsync", "CollaborationPreviewAsync" }) LeaveOut("StudioServicesClient." + name);
        }

        if (preview?.Captions.FirstOrDefault() is { } caption) await Read("StudioServicesClient.CollaborationCaptionAsync", () => services.CollaborationCaptionAsync(caption));
        else LeaveOut("StudioServicesClient.CollaborationCaptionAsync");
    }

    // ---- What the core reads (the Android and Apple apps use the same calls) ----

    private async Task CoreReads(QaAccount creator, QaAccount viewer, string channel)
    {
        await Read("ProfileClient.MyNameAsync", () => new ProfileClient(creator.Transport).MyNameAsync("en"));
        var profile = await Read("ProfileClient.CheckCurrentAsync", () => new ProfileClient(creator.Transport).CheckCurrentAsync());
        if (profile != null && profile.Status != VideosProfileStatus.Exists) _mistakes.Add("ProfileClient.CheckCurrentAsync: the seeded profile is not seen");
        var features = await Read("FeaturesClient.MyFeaturesAsync", () => new FeaturesClient(creator.Transport).MyFeaturesAsync(channel));
        if (features?.On.Count == 0) _mistakes.Add("FeaturesClient.MyFeaturesAsync: no feature is on");
        var duplicates = new CoreDuplicatesApi(creator.Transport);
        var groups = await List("CoreDuplicatesApi.ListGroupsAsync", async () => (await duplicates.ListGroupsAsync(channel)).Items);
        if (groups?.FirstOrDefault() is { } group) await Read("CoreDuplicatesApi.GetGroupAsync", () => duplicates.GetGroupAsync(group.Id));
        else LeaveOut("CoreDuplicatesApi.GetGroupAsync");
        await List("CoreDuplicatesApi.ListTrashAsync", async () => (await duplicates.ListTrashAsync(channel)).Items);
        await List("CoreViewerLibraryApi.ListCollectionsAsync", () => new CoreViewerLibraryApi(creator.Transport.Client, creator.Session).ListCollectionsAsync(), seeded: true);
        await Read("CoreViewerLibraryApi.GetFeaturesAsync", () => new CoreViewerLibraryApi(viewer.Transport.Client, viewer.Session).GetFeaturesAsync());
        if ((await new StudioApiClient(creator.Transport).ListPlaylistsAsync(channel)).FirstOrDefault() is { } playlist)
            await List("CoreDuplicatesApi.ListPlaylistEntriesAsync", async () => (await duplicates.ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType.Channel, playlist.Id)).Items);
        else LeaveOut("CoreDuplicatesApi.ListPlaylistEntriesAsync");
        var suggest = new CorePlaylistSuggestApi(creator.Transport);
        PlaylistSuggestionSummary? suggestion = null;
        foreach (var status in Enum.GetValues<PlaylistSuggestionStatus>())
            suggestion ??= (await List("CorePlaylistSuggestApi.ListAsync", async () => (await suggest.ListAsync(channel, status, null, 20)).Items))?.FirstOrDefault();
        if (suggestion != null) await Read("CorePlaylistSuggestApi.GetAsync", () => suggest.GetAsync(channel, suggestion.Id));
        else LeaveOut("CorePlaylistSuggestApi.GetAsync");
        await List("CorePlaylistSuggestApi.SuggestedVideosAsync", () => suggest.SuggestedVideosAsync(channel, null, Array.Empty<string>(), 10));
    }

    // ---- Viewer ----

    private async Task ViewerReads(QaAccount account, QaAccount creator, string channel, string? video)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd(QaAccount.UserAgent);
        async Task<string?> Token(CancellationToken token) => await account.TokenAsync(token);
        var catalog = new HttpCatalogClient(http, Qa.VideosApi, Token);
        await List("HttpCatalogClient.ListVideosAsync", async () => (await catalog.ListVideosAsync(new VideoQuery())).Items, seeded: true);
        await Read("HttpCatalogClient.AreCategoriesHiddenAsync", () => catalog.AreCategoriesHiddenAsync());
        var viewer = new HttpViewerSearchClient(catalog, Qa.VideosApi, http, account.Session);
        await Read("HttpViewerSearchClient.MeAsync", () => viewer.MeAsync("en", default));
        await List("HttpViewerSearchClient.MyChannelsAsync", () => viewer.MyChannelsAsync(default), seeded: true);
        await List("HttpViewerSearchClient.HomeRailsAsync", () => viewer.HomeRailsAsync("en", default));
        await List("HttpViewerSearchClient.ExploreAsync", async () => (await viewer.ExploreAsync(null, default)).Categories, seeded: true);
        await List("HttpViewerSearchClient.TrendingAsync", async () => (await viewer.TrendingAsync(null, default)).Videos, seeded: true);
        await List("HttpViewerSearchClient.SuggestAsync", () => viewer.SuggestAsync(Probe, default), seeded: true);
        foreach (var type in new[] { "video", "channel", "playlist" })
            await List("HttpViewerSearchClient.SearchAsync", async () => (await viewer.SearchAsync(new ViewerSearchQuery(Probe, type), default)).Items, seeded: type == "video");
        await List("HttpViewerSearchClient.SubscriptionsAsync", async () => (await viewer.SubscriptionsAsync(null, default)).Items, seeded: true);
        await List("HttpViewerSearchClient.SubscribedRowAsync", async () => (await viewer.SubscribedRowAsync(1, default)).Channels, seeded: true);
        await List("HttpViewerSearchClient.SubscribedChannelsAsync", async () => (await viewer.SubscribedChannelsAsync(new SubscribedChannelsQuery(), 1, default)).Channels, seeded: true);
        await List("HttpViewerSearchClient.ShortsAsync", async () => (await viewer.ShortsAsync(null, default)).Items);
        foreach (var collection in Enum.GetValues<ViewerCollection>())
            await List("HttpViewerSearchClient.CollectionAsync", async () => (await viewer.CollectionAsync(collection, null, default)).Items, seeded: collection == ViewerCollection.Liked);
        await Read("HttpViewerSearchClient.ChannelAsync", () => viewer.ChannelAsync(channel, default));
        await Read("HttpViewerSearchClient.ChannelAboutAsync", () => viewer.ChannelAboutAsync(channel, default));
        await List("HttpViewerSearchClient.ChannelHomeAsync", () => viewer.ChannelHomeAsync(channel, default));
        string? playlist = null;
        foreach (var section in new[] { "videos", "shorts", "community", "playlists" })
        {
            var items = await List("HttpViewerSearchClient.ChannelItemsAsync", async () => (await viewer.ChannelItemsAsync(channel, section, null, default)).Items, seeded: section is "videos" or "playlists");
            if (section == "playlists") playlist = items?.FirstOrDefault()?.Id;
        }

        var channelLive = new HttpLiveClient(http, Qa.VideosApi, Token);
        foreach (var status in new[] { LiveStatus.Live, LiveStatus.Scheduled, LiveStatus.Ended })
            await List("HttpLiveClient.ChannelStreamsAsync", async () => (await channelLive.ChannelStreamsAsync(channel, status)).Streams);

        if (playlist != null) await List("HttpViewerSearchClient.PlaylistAsync", async () => (await viewer.PlaylistAsync(playlist, null, default)).Page.Items, seeded: true);
        // The seed subscribes with the viewer's channel, and this asks for the person: only that it can be read
        await Read("HttpViewerSearchClient.SubscriptionAsync", () => viewer.SubscriptionAsync(channel, default));
        var blocks = new HttpViewerBlocksClient(http, Qa.VideosApi, account.Session);
        await List("HttpViewerBlocksClient.ListAsync", () => blocks.ListAsync(true, default));
        await List("HttpViewerBlocksClient.DetailsAsync", () => blocks.DetailsAsync(new[] { new BlockedEntry("channel", channel) }, default), seeded: true);
        var check = await Read("HttpVideosProfileClient.CheckCurrentAsync", () => new HttpVideosProfileClient(http, Qa.VideosApi, account.Session).CheckCurrentAsync());
        if (check != null && check.Status != VideosProfileStatus.Exists) _mistakes.Add("HttpVideosProfileClient.CheckCurrentAsync: the seeded profile is not seen");
        await NotificationAndLiveReads(http, Token, creator);
        if (video == null) return;
        await Read("HttpCatalogClient.GetVideoAsync", () => catalog.GetVideoAsync(video));
        await Read("HttpViewerSearchClient.IsSavedAsync", () => viewer.IsSavedAsync(video, default));
        await List("HttpViewerSearchClient.CommentsAsync", () => viewer.CommentsAsync(video, default), seeded: true);
        var tracks = await List("HttpCatalogClient.GetSubtitleTracksAsync", () => catalog.GetSubtitleTracksAsync(video), seeded: true);
        if (tracks?.FirstOrDefault() is { } track) await Read("HttpCatalogClient.GetTextAsync", () => catalog.GetTextAsync(track.Url));
        else LeaveOut("HttpCatalogClient.GetTextAsync");
    }

    private async Task NotificationAndLiveReads(HttpClient http, Func<CancellationToken, Task<string?>> token, QaAccount creator)
    {
        var inbox = new HttpNotificationsClient(http, Qa.VideosApi, token);
        await Read("HttpNotificationsClient.GetViewerFeaturesAsync", () => inbox.GetViewerFeaturesAsync());
        await Read("HttpNotificationsClient.GetBadgeAsync", () => inbox.GetBadgeAsync());
        await List("HttpNotificationsClient.ListAsync", async () => (await inbox.ListAsync()).Items);
        // The creator hears about comments and subscribers, the viewer about new videos: other kinds of rows
        var creators = new HttpNotificationsClient(http, Qa.VideosApi, async ct => await creator.TokenAsync(ct));
        await List("HttpNotificationsClient.ListAsync", async () => (await creators.ListAsync(50)).Items);
        await Read("HttpNotificationsClient.GetQuietHoursAsync", () => inbox.GetQuietHoursAsync());
        await Read("HttpNotificationsClient.GetCollaborationNoticesAsync", () => inbox.GetCollaborationNoticesAsync());
        var events = new HttpEventsClient(http, Qa.VideosApi, token);
        var on = await Read("HttpEventsClient.GetViewerFeaturesAsync", () => events.GetViewerFeaturesAsync());
        // The apps show the calendar only where it is on: a switched off one answers 404
        if (on?.IsOn(UserFeatures.EventCalendar) == true) await List("HttpEventsClient.ListUpcomingAsync", () => events.ListUpcomingAsync());
        else LeaveOut("HttpEventsClient.ListUpcomingAsync");
        var live = new HttpLiveClient(http, Qa.VideosApi, token);
        await Read("HttpLiveClient.GetFeaturesAsync", () => live.GetFeaturesAsync());
        string? stream = null;
        foreach (var status in new[] { LiveStatus.Scheduled, LiveStatus.Live, LiveStatus.Ended })
            stream ??= (await List("HttpLiveClient.ListAsync", () => live.ListAsync(status)))?.FirstOrDefault()?.Id;
        if (stream == null)
        {
            foreach (var name in new[] { "GetStreamAsync", "GetStateAsync", "GetChatAsync", "GetChatReplayAsync" }) LeaveOut("HttpLiveClient." + name);
            return;
        }

        await Read("HttpLiveClient.GetStreamAsync", () => live.GetStreamAsync(stream));
        await Read("HttpLiveClient.GetStateAsync", () => live.GetStateAsync(stream));
        await Read("HttpLiveClient.GetChatAsync", () => live.GetChatAsync(stream));
        await Read("HttpLiveClient.GetChatReplayAsync", () => live.GetChatReplayAsync(stream, 0, 60_000));
    }

    // ---- Admin ----

    private async Task AdminReads(string token)
    {
        var review = new AdminApiReviewService(AppBrand.Current.Qa.AdminApi, Qa.VideosApi, _ => Task.FromResult<string?>(token), QaAccount.AdminUserAgent);
        await List("AdminApiReviewService.ProfileAsync", async () => (await review.ProfileAsync()).Roles, seeded: true);
        ReviewItem? waiting = null;
        foreach (var tab in Enum.GetValues<ReviewTab>())
            waiting ??= (await List("AdminApiReviewService.QueueAsync", async () => (await review.QueueAsync(tab, null, null)).Items))?.FirstOrDefault();
        if (waiting != null) await Read("AdminApiReviewService.DetailAsync", () => review.DetailAsync(waiting.Id));
        else LeaveOut("AdminApiReviewService.DetailAsync");
    }

    // ---- The check itself ----

    private static (DateTimeOffset From, DateTimeOffset To) Period() => (DateTimeOffset.UtcNow.AddDays(-28), DateTimeOffset.UtcNow);

    private void LeaveOut(string name) => _notes.Add(name + ": nothing on QA to ask it about");

    /// <summary>One read of a list. <paramref name="seeded"/>: the QA seed always fills it.</summary>
    private async Task<IReadOnlyList<T>?> List<T>(string name, Func<Task<IReadOnlyList<T>>> call, bool seeded = false)
    {
        var rows = await Read(name, call);
        if (rows is { Count: 0 })
        {
            if (seeded) _mistakes.Add(name + ": empty, though the seed fills it");
            else _notes.Add(name + ": empty on QA");
        }

        return rows;
    }

    /// <summary>One read. Nothing when it failed, so what depends on it is left out. What the app only logs is a mistake here.</summary>
    private async Task<T?> Read<T>(string name, Func<Task<T>> call)
    {
        using var log = new TestLogSink();
        T? answer = default;
        try
        {
            answer = await call();
            _done.Add(name);
            _mistakes.AddRange(Blanks(answer, 0).Distinct().Select(b => name + ": " + b));
        }
        catch (Exception ex) when (IsOff(ex))
        {
            _notes.Add(name + ": switched off on QA");
            return default;
        }
        catch (StudioApiException ex) when (ex.Status == 409 && ex.Code == "title_changed")
        {
            // A title suggestion is only for a video whose title is still a placeholder; Studio hides it for the others
            _notes.Add(name + ": not for a video that has its own title");
            return default;
        }
#pragma warning disable CA1031 // Every failure becomes a line of the report
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _mistakes.Add(name + ": " + Words(ex));
        }

        // The app's own words up to the first colon: what follows can quote the answer
        _mistakes.AddRange(log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => $"{name}: the app logged \"{e.Message.Split(':')[0]}\""));
        return answer;
    }

    private static bool IsOff(Exception ex) => ex is StudioApiException { HidesFeature: true } or DuplicateApiException { IsFeatureOff: true };

    /// <summary>The kind of failure and where, without the server's own words.</summary>
    private static string Words(Exception ex)
    {
        var words = ex switch
        {
            StudioApiException { IsNetwork: true } => "network error",
            StudioApiException { Status: { } status } => "HTTP " + status,
            DuplicateApiException { Status: { } refused } duplicate => $"HTTP {refused} {duplicate.Code}",
            JsonException json => "could not be read at " + Regex.Replace(json.Path ?? "?", @"\['.*?'\]", "[…]"),
            _ => ex.GetType().Name,
        };
        var fields = string.Join(", ", Regex.Matches(ex.Message, @"missing field `\w+`").Select(m => m.Value).Distinct());
        if (fields.Length > 0) words += " " + fields;
        return ex.InnerException is { } inner ? words + " < " + Words(inner) : words;
    }

    /// <summary>Ids, titles and names that came out blank anywhere in what the app made of an answer.</summary>
    private static IEnumerable<string> Blanks(object? value, int depth)
    {
        if (value is null or string or LocalizedText || depth > 5) yield break;
        if (value is IEnumerable rows)
        {
            foreach (var row in rows)
                foreach (var blank in Blanks(row, depth + 1)) yield return blank;
            yield break;
        }

        var type = value.GetType();
        if (type.IsEnum || type.Namespace?.StartsWith("AlUmmahNow.", StringComparison.Ordinal) != true) yield break;
        foreach (var property in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod is { IsStatic: false }))
        {
            var inside = property.GetValue(value);
            var text = inside is LocalizedText words ? words.For("en") : inside as string;
            if (text != null && Names.Contains(property.Name) && string.IsNullOrWhiteSpace(text)) yield return $"a blank {property.Name} in {type.Name}";
            foreach (var blank in Blanks(inside, depth + 1)) yield return blank;
        }
    }
}
