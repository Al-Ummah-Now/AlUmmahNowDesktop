using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AlUmmahNow.Admin.Review;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>
/// Fails when a client gets a new call that is neither in <see cref="QaReadCheckTests"/> nor listed here with the
/// reason it is not, so the check before a release keeps covering every read.
/// </summary>
public sealed class QaReadsTests
{
    private const string Writes = "it changes something";
    private const string WritesAsked = "it changes something; QaBlockAndReportTests asks it, by hand";
    private const string Asks = "it asks a paid service to write something";
    private const string Started = "it reads what only a write starts: a job, an upload, an export";
    private const string Keys = "its answer is a stream key";
    private const string Bytes = "it answers with a file, not with fields";
    private const string Elsewhere = "it makes the server fetch another site";
    private const string Carriers = "it carries or arranges the calls of the clients the check asks";
    private const string SignIn = "it signs a person in; the check signs in through the core";
    private const string Here = "it asks no server of ours";
    private const string Update = "it reports use, or asks the update service and GitHub";

    /// <summary>Reason, type, calls ("*" is every call of the type).</summary>
    private static readonly (string Reason, string Type, string Calls)[] NotChecked =
    {
        (Writes, "AdminApiReviewService", "ClaimAsync DecideAsync RecordCaptureAsync RegisterAsync RevealAsync UnregisterAsync"),
        (Writes, "CoreDuplicatesApi",
            "DismissAsync KeepAsync PreviewBulkRemoveAsync RemoveGroupAsync RemovePlaylistEntriesAsync RestoreTrashAsync "
            + "StartBulkRemoveAsync StartScanAsync"),
        (Writes, "CorePlaylistSuggestApi", "AcceptAsync DismissAsync RestoreAsync ScanAsync"),
        (Writes, "HttpAppPushRegistrar", "*"),
        (Writes, "HttpLiveClient", "BeatAsync SetReminderAsync"),
        (Writes, "HttpNotificationsClient", "MarkAllReadAsync MarkReadAsync MarkSeenAsync SetCollaborationNoticesAsync UpdateQuietHoursAsync"),
        (Writes, "HttpVideosProfileClient", "CreateAsync"),
        (WritesAsked, "HttpViewerBlocksClient", "BlockAsync MergeAsync ReportVideoAsync UnblockAsync"),
        (Writes, "HttpViewerSearchClient",
            "MarkVisitedAsync PostCommentAsync RecordProgressAsync ResubscribeAsync SetLikedAsync SetSavedAsync SetSubscribedAsync "
            + "ToggleSubscriptionAsync UnsubscribeAsync"),
        (Writes, "ImportUploadClient",
            "CompleteAsync CompleteDubAsync CreateAsync CreateDubAsync InitiateAsync PatchAsync ReportFailedAsync ResumeAsync "
            + "RetryDubAsync WriteDubAsync"),
        (Writes, "ProfileClient", "CreateAsync"),
        (Writes, "StudioApiClient",
            "AddToPlaylistAsync AppealReviewAsync ApplyCaptionTitlesAsync BulkEditAsync BulkScheduleAsync BulkUpdateAsync "
            + "CancelScheduleAsync CreatePlaylistAsync DeleteVideosAsync PreviewCaptionTitlesAsync PublishNowAsync PurgeVideosAsync "
            + "ReprocessAsync RescheduleAsync RestoreVideosAsync ResubmitReviewAsync RetryCaptionTitlesAsync ScheduleAsync UndoBulkEditAsync "
            + "UndoCaptionTitleAsync UpdatePlaylistAsync UpdateVideoAsync"),
        (Writes, "StudioChannelSettingsClient",
            "CancelInviteAsync ChangeRoleAsync DeleteChannelAsync DeleteTemplateAsync InviteAsync OfferMoveAsync RemoveMemberAsync "
            + "SaveTemplateAsync SetDefaultTemplateAsync WithdrawMoveAsync"),
        (Writes, "StudioChannelsClient", "CreateChannelAsync LeaveChannelAsync"),
        (Writes, "StudioCommentsClient", "ActOnCommentsAsync BlockAsync ReplyAsync ReportAsync UnblockAsync"),
        (Writes, "StudioDesignClient", "PublishAsync RestoreAsync SaveDraftAsync"),
        (Writes, "StudioLayoutClient", "CreateSectionAsync DeleteSectionAsync ReorderSectionsAsync SaveTabsAsync UpdateSectionAsync"),
        (Writes, "StudioPlaylistsClient", "AddAsync CreateAsync DeleteAsync RemoveAsync ReorderAsync RetryJobAsync SaveAsync"),
        (Writes, "StudioPostsClient", "CreateAsync DeleteAsync RestoreAsync UpdateAsync UploadGifAsync UploadImagesAsync"),
        (Writes, "StudioProfileClient", "ResetQuranEditionAsync SetQuranEditionAsync SetViewerTitlesAsync UpdateAsync UploadImageAsync"),
        (Writes, "StudioProjectsClient", "CreateExportAsync DismissCaptionTimingReviewAsync PublishExportAsync SaveProjectAsync"),
        (Writes, "StudioServicesClient",
            "AddAssetAsync AddAudioTrackFromStreamAsync AnswerCollaborationAsync CancelAsync CancelJobAsync CancelScheduleAsync CompleteAsync CreateAsync "
            + "CreateLiveStreamAsync DecidePendingSubtitleAsync DeleteAssetAsync DeleteAudioTrackAsync "
            + "DeleteLiveStreamAsync DeleteSubtitleAsync DeleteVersionAsync DetectAudioStreamsAsync DismissCaptionTitleAsync EndLiveStreamAsync "
            + "ModerateLiveChatAsync PostLiveChatAsync PublishNowAsync PublishVersionAsync PutFileAsync PutPartAsync RemoveFromPlaylistAsync "
            + "RetryAudioTrackAsync SaveBrandKitAsync SaveChaptersAsync SaveCollaborationSettingsAsync SaveCollaboratorsAsync SaveVersionAsync SaveVideoAsync SchedulePremiereAsync "
            + "ScheduleVideoAsync SetDefaultAudioTrackAsync SetDefaultSubtitleAsync StartJobAsync StartLiveStreamAsync SubmitTranscriptAsync "
            + "SwapPremiereAsync TranslateCaptionsAsync UnpublishVersionAsync UpdateAudioTrackAsync UpdateLiveChatSettingsAsync UpdateLiveStreamAsync "
            + "UploadSubtitleAsync UploadThumbnailAsync"),
        (Writes, "StudioSiteClient",
            "AddDomainAsync CreatePageAsync DeletePageAsync MakePrimaryAsync PreviewAsync RefreshDomainAsync RemoveDomainAsync "
            + "RestorePageAsync SaveAsync SavePageAsync UploadImageAsync"),
        (Writes, "StudioSocialClient",
            "ConnectAsync CreateWebhookAsync DeleteWebhookAsync DisconnectAsync RetryAsync RotateSecretAsync SaveTemplatesAsync "
            + "TestWebhookAsync UpdateAccountAsync UpdateWebhookAsync"),
        (Writes, "YoutubeImportClient", "CancelAsync RetryItemAsync SaveMatchesAsync SaveSelectionAsync StartAsync StartOAuthAsync"),
        (Asks, "StudioServicesClient", "SuggestCaptionTitleAsync SuggestCategoryAsync TagCounterpartsAsync TranslateAsync VideoTagsAsync"),
        (Started, "CoreDuplicatesApi", "GetJobAsync PollJobAsync"),
        (Started, "CorePlaylistSuggestApi", "JobAsync PollJobAsync"),
        (Started, "DuplicateJobPoller", "*"),
        (Started, "PlaylistSuggestPoller", "*"),
        (Started, "ImportUploadClient", "OffsetAsync"),
        (Started, "StudioApiClient", "CaptionTitleJobAsync"),
        (Started, "StudioDesignClient", "JobAsync"),
        (Started, "StudioPlaylistsClient", "JobAsync"),
        (Started, "StudioProjectsClient", "DownloadExportAsync GetExportAsync GetPublicationAsync"),
        (Started, "StudioServicesClient", "DraftCategoryAsync"),
        (Started, "StudioSocialClient", "TelegramPendingAsync"),
        (Started, "YoutubeImportClient", "LinkBackCsvAsync"),
        (Keys, "StudioServicesClient", "GetDeviceIngestAsync GetLiveIngestAsync"),
        (Bytes, "AdminApiReviewService", "MediaAsync"),
        (Bytes, "StudioDesignClient", "ThemePackageAsync"),
        (Elsewhere, "StudioPostsClient", "LinkPreviewAsync"),
        (Carriers, "CoreApiTransport", "*"),
        (Carriers, "StudioHttpClient", "*"),
        (Carriers, "DuplicatesTransportClient", "*"),
        (Carriers, "ReviewQueue", "*"),
        (Carriers, "ReviewSession", "*"),
        (SignIn, "AccountsAuthSession", "*"),
        (SignIn, "CoreStudioAccounts", "*"),
        (SignIn, "LoopbackRedirect", "*"),
        (SignIn, "NativePasskeyClient", "*"),
        (SignIn, "PasskeyFlows", "*"),
        (SignIn, "UnavailableWebAuthn", "*"),
        (Here, "CoreMediaProbe", "*"),
        (Here, "CoreOnDeviceTranscriber", "*"),
        (Here, "CoreRenditionPackaging", "*"),
        (Here, "CoreUploadService", "*"),
        (Here, "AlwaysExistsVideosProfileApi", "*"),
        (Here, "DemoReviewService", "*"),
        (Here, "NullTelemetryService", "*"),
        (Update, "CoreTelemetryService", "*"),
        (Update, "CoreUpdateChecker", "*"),
        (Update, "SelfUpdater", "*"),
    };

    [Fact]
    public void Every_read_of_the_clients_is_in_the_QA_check_or_excused()
    {
        var problems = Problems(Calls(), Checked(File.ReadAllText(CheckFile())), NotChecked);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void A_name_counts_only_when_its_call_follows()
    {
        var found = Checked("await Read(\"A.OneAsync\", () => a.OneAsync());\nawait List(\"A.TwoAsync\", () => a.OtherAsync());");
        Assert.Equal(new[] { "A.OneAsync" }, found);
    }

    [Fact]
    public void A_new_call_and_a_name_that_is_gone_are_told()
    {
        var offered = new Dictionary<string, HashSet<string>> { ["A"] = new() { "OneAsync", "TwoAsync" } };
        Assert.Empty(Problems(offered, new HashSet<string> { "A.OneAsync" }, new[] { ("writes", "A", "TwoAsync") }));
        Assert.Single(Problems(offered, new HashSet<string> { "A.OneAsync" }, Array.Empty<(string, string, string)>()));
        Assert.Single(Problems(offered, new HashSet<string> { "A.OneAsync", "A.GoneAsync" }, new[] { ("writes", "A", "TwoAsync") }));
    }

    private static string CheckFile([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "QaReadCheckTests.cs");

    /// <summary>The public calls that return a task, of every class of the bridge, the core's bridge and Admin.</summary>
    private static Dictionary<string, HashSet<string>> Calls()
    {
        var calls = new Dictionary<string, HashSet<string>>();
        var assemblies = new[] { typeof(IAuthSession).Assembly, typeof(BrandTenant).Assembly, typeof(AdminApiReviewService).Assembly };
        foreach (var type in assemblies.SelectMany(a => a.GetExportedTypes()).Where(t => t.IsClass && !typeof(Delegate).IsAssignableFrom(t)))
        {
            var names = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => typeof(Task).IsAssignableFrom(m.ReturnType) && !m.IsAbstract).Select(m => m.Name).ToHashSet();
            if (names.Count > 0) calls[type.Name] = names;
        }

        return calls;
    }

    private static HashSet<string> Checked(string source)
    {
        var found = new HashSet<string>();
        foreach (Match name in Regex.Matches(source, @"(?:Read|List)\(\s*""(\w+)\.(\w+)"""))
        {
            var following = Regex.Split(source[(name.Index + name.Length)..], @"(?:Read|List|LeaveOut)\(\s*""")[0];
            if (following.Contains("." + name.Groups[2].Value + "(", StringComparison.Ordinal)) found.Add(name.Groups[1].Value + "." + name.Groups[2].Value);
        }

        return found;
    }

    private static List<string> Problems(Dictionary<string, HashSet<string>> offered, HashSet<string> asked, IEnumerable<(string Reason, string Type, string Calls)> notChecked)
    {
        var problems = new List<string>();
        var all = offered.SelectMany(t => t.Value.Select(call => t.Key + "." + call)).ToHashSet();
        var excused = new HashSet<string>();
        foreach (var (_, type, calls) in notChecked)
        {
            if (!offered.TryGetValue(type, out var names)) problems.Add(type + " is listed in NotChecked, but there is no such client");
            else excused.UnionWith((calls == "*" ? names : (IEnumerable<string>)calls.Split(' ')).Select(call => type + "." + call));
        }

        problems.AddRange(all.Except(asked).Except(excused).Order(StringComparer.Ordinal).Select(call =>
            call + " is not in QaReadCheckTests.cs. Add it there if it reads, or to NotChecked in QaReadsTests.cs with the reason if it does not"));
        problems.AddRange(asked.Union(excused).Except(all).Select(call => call + " is named, but there is no such call"));
        problems.AddRange(asked.Intersect(excused).Select(call => call + " is in the check and in NotChecked"));
        return problems;
    }
}
