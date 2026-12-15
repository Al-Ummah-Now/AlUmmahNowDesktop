using ApiErrorAction = AlUmmahNow.Core.ApiErrorAction;
using ApiErrorBody = AlUmmahNow.Core.ApiErrorBody;
using ApiErrorLanguage = AlUmmahNow.Core.ApiErrorLanguage;
using AunException = AlUmmahNow.Core.AunException;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Native.PlaylistSuggest;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using Xunit;
using CoreApi = AlUmmahNow.Core;

namespace AlUmmahNow.CoreBridge.Native.Tests;

public sealed class CorePlaylistSuggestApiTests
{
    [Fact]
    public void NewActionKey_uses_core_ffi_and_produces_unique_keys()
    {
        var api = new CorePlaylistSuggestApi(() => throw new InvalidOperationException("Not used"));
        var a = api.NewActionKey();
        var b = api.NewActionKey();

        Assert.False(string.IsNullOrWhiteSpace(a));
        Assert.NotEqual(a, b);
        Assert.True(Guid.TryParse(a, out _), "Expected UUID from AunCoreMethods.NewPlaylistSuggestActionKey, got: " + a);
    }

    [Fact]
    public void Map_keeps_the_api_error_code_so_feature_off_and_stale_revision_are_known()
    {
        static ApiErrorBody Body(string code) => new(
            Success: false, Code: code, Message: "no", Lang: ApiErrorLanguage.En, Action: ApiErrorAction.Retry,
            RetryAfter: null, Feature: "playlistSuggestions", Reference: null, ErrorJson: null, JobId: null);

        var off = Assert.IsType<PlaylistSuggestApiException>(CorePlaylistSuggestApi.Map(new AunException.Api(403, Body("feature_off")), "list"));
        Assert.Equal(403, off.Status);
        Assert.True(off.IsFeatureOff);

        var stale = Assert.IsType<PlaylistSuggestApiException>(CorePlaylistSuggestApi.Map(new AunException.Api(409, Body("stale_revision")), "dismiss"));
        Assert.True(stale.IsStaleRevision);

        Assert.IsType<AuthRequiredException>(CorePlaylistSuggestApi.Map(new AunException.Unauthorized("expired", "Token expired"), "list"));
        Assert.IsType<AuthRequiredException>(CorePlaylistSuggestApi.Map(new AunException.Api(401, Body("unauthorized")), "list"));

        var offline = Assert.IsType<PlaylistSuggestApiException>(CorePlaylistSuggestApi.Map(new AunException.Offline(), "list"));
        Assert.True(offline.IsNetwork);
    }

    [Fact]
    public void Jobs_round_trip_through_core_for_the_poller()
    {
        var job = new PlaylistSuggestJob
        {
            Id = "job-7",
            Status = PlaylistSuggestJobStatus.Retrying,
            CreatedAt = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero),
            Processed = 40,
            Error = new PlaylistSuggestJobError { Code = "busy", Message = "try later" },
        };
        var back = CorePlaylistSuggestApi.FromJob(CorePlaylistSuggestApi.ToJob(job));
        Assert.Equal("job-7", back.Id);
        Assert.Equal(PlaylistSuggestJobStatus.Retrying, back.Status);
        Assert.True(back.IsActive);
        Assert.Equal(job.CreatedAt, back.CreatedAt);
        Assert.Null(back.FinishedAt);
        Assert.Equal(40, back.Processed);
        Assert.Equal("busy", back.Error?.Code);

        var done = CorePlaylistSuggestApi.FromJob(new CoreApi.PlaylistSuggestJob(
            Id: "job-8", Status: CoreApi.PlaylistSuggestJobStatus.Succeeded, CreatedAt: "2026-12-15T09:00:00Z",
            FinishedAt: "2026-12-15T09:01:00Z", Processed: 12, Error: null));
        Assert.False(done.IsActive);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 9, 1, 0, TimeSpan.Zero), done.FinishedAt);
    }
}
