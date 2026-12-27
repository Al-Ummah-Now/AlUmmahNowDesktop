using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Native.Duplicates;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

public sealed class CoreDuplicatesApiTests
{
    [Fact]
    public void NewActionKey_uses_core_ffi_and_produces_unique_keys()
    {
        var api = new CoreDuplicatesApi(() => throw new InvalidOperationException("Not used"));
        var a = api.NewActionKey();
        var b = api.NewActionKey();

        Assert.False(string.IsNullOrWhiteSpace(a));
        Assert.NotEqual(a, b);
        Assert.True(Guid.TryParse(a, out _), "Expected UUID from AunCoreMethods.NewDuplicateActionKey, got: " + a);
    }

    [Fact]
    public void MapException_preserves_api_error_code_job_id_and_retry_after()
    {
        var body = new ApiErrorBody(
            Success: false,
            Code: "job_in_progress",
            Message: "A scan is already running",
            Lang: ApiErrorLanguage.En,
            Action: ApiErrorAction.Retry,
            RetryAfter: 12,
            Feature: "studioDuplicates",
            Reference: null,
            ErrorJson: null,
            JobId: "job-42");

        var mapped = CoreDuplicatesApi.MapException(new AunException.Api(409, body), "scan");
        var ex = Assert.IsType<DuplicateApiException>(mapped);
        Assert.Equal(409, ex.Status);
        Assert.Equal("job_in_progress", ex.Code);
        Assert.Equal("A scan is already running", ex.ServerMessage);
        Assert.Equal("job-42", ex.JobId);
        Assert.Equal(TimeSpan.FromSeconds(12), ex.RetryAfter);
        Assert.True(ex.IsJobInProgress);
    }

    [Fact]
    public void MapException_maps_unauthorized_and_network_errors()
    {
        var unauth = CoreDuplicatesApi.MapException(new AunException.Unauthorized("expired", "Token expired"), "list");
        Assert.IsType<AuthRequiredException>(unauth);

        var offline = CoreDuplicatesApi.MapException(new AunException.Offline(), "list");
        var netEx = Assert.IsType<DuplicateApiException>(offline);
        Assert.True(netEx.IsNetwork);
    }

    [Fact]
    public void CoreApiTransport_maps_api_error_body_code()
    {
        var body = new ApiErrorBody(
            Success: false,
            Code: "feature_off",
            Message: "Not enabled",
            Lang: ApiErrorLanguage.En,
            Action: ApiErrorAction.None,
            RetryAfter: null,
            Feature: "studioDuplicates",
            Reference: null,
            ErrorJson: null,
            JobId: null);

        var mapped = CoreApiTransport.Map(new AunException.Api(404, body), "duplicates");
        var ex = Assert.IsType<StudioApiException>(mapped);
        Assert.Equal(404, ex.Status);
        Assert.Equal("feature_off", ex.Code);
    }

    [Fact]
    public void WatchLater_count_is_read_from_the_server_answer()
    {
        // api-videos watchLater.ts: the list is inside "result", and a limit above 50 is refused
        var limit = int.Parse(CoreViewerLibraryApi.WatchLaterCall().Query["limit"], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(limit, 1, 50);
        Assert.Equal(61, CoreViewerLibraryApi.WatchLaterCount(
            """{"success":true,"result":{"playlistId":"watch-later-u1","total":61,"videoIds":["v1"],"items":[{"id":"v1","title":"Tafsir"}],"nextCursor":"1"}}"""));
        Assert.Equal(0, CoreViewerLibraryApi.WatchLaterCount("""{"success":true,"result":{"total":0,"items":[],"nextCursor":null}}"""));
        Assert.Null(CoreViewerLibraryApi.WatchLaterCount("""{"success":true}"""));
    }
}
