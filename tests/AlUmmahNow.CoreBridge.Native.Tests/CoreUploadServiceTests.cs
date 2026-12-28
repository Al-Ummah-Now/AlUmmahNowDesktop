using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>Stopping the real upload engine: its store is free afterwards.</summary>
public sealed class CoreUploadServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private UploadEngine Engine()
    {
        // No server is there: a file that is queued waits
        var client = new ApiClient(new ApiClientConfig("http://127.0.0.1:9", "test", null, 1_000, 0, AunClient.FromUserAgent("AlUmmahNowStudioWindows/1.0.0")), null);
        return new UploadEngine(client, _dir, "u1", AunCoreMethods.UploadConfigDefault(), new SystemConnectivity());
    }

    [Fact]
    public async Task A_stopped_queue_has_let_go_of_its_store()
    {
        var path = CoreUploadService.LockPath(_dir, "u1");
        Assert.True(CoreUploadService.IsFree(path));
        var service = new CoreUploadService(Engine(), _dir, "u1");
        // The engine's own name of the file, and its own lock on it
        Assert.True(File.Exists(path));
        Assert.False(CoreUploadService.IsFree(path));
        Assert.ThrowsAny<AunException>(Engine);

        await service.StopAsync();
        Assert.True(CoreUploadService.IsFree(path));
        using (var again = Engine())
        {
            Assert.False(CoreUploadService.IsFree(path));
            again.Shutdown();
        }

        // Again, and closing it, are nothing
        await service.StopAsync();
        service.Dispose();
    }

    [Fact]
    public async Task A_store_that_is_not_let_go_of_fails_the_stop_in_time()
    {
        var service = new CoreUploadService(Engine(), _dir, "u2");
        // Somebody else's engine holds the store that this one is to wait for
        var other = CoreUploadService.LockPath(_dir, "u2");
        using var held = File.Open(other, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var late = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.StopAsync(late.Token));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static UploadSnapshot Snapshot(UploadState state, UploadWait? waitingFor = null, TimeSpan? retryIn = null, string? error = null,
        string? kind = null, string? code = null, string? finishBy = null) =>
        CoreUploadService.ToSnapshot(new UploadInfo("u", "/v.mp4", "t", state, 42, 100, "v", null, error, kind, code, 0, 0, 0,
            waitingFor, (Now + retryIn)?.ToUnixTimeMilliseconds(), false, null, finishBy), Now);

    [Fact]
    public void A_break_of_the_line_is_no_error()
    {
        var u = Snapshot(UploadState.Waiting, UploadWait.Internet, error: "network error: timeout", kind: "network");
        Assert.Equal((UploadPhase.Waiting, UploadWaiting.Internet, null, null), (u.Phase, u.Waiting, u.Error, u.Stop));
    }

    [Fact]
    public void A_short_pause_of_the_server_is_not_told_and_a_long_one_is()
    {
        Assert.Equal(UploadPhase.Uploading, Snapshot(UploadState.Waiting, UploadWait.Server, TimeSpan.FromSeconds(30)).Phase);
        var u = Snapshot(UploadState.Waiting, UploadWait.Server, TimeSpan.FromHours(5));
        Assert.Equal((UploadPhase.Waiting, UploadWaiting.Later, Now.AddHours(5)), (u.Phase, u.Waiting, u.RetryAt));
    }

    [Fact]
    public void The_last_day_is_a_plain_date()
    {
        Assert.Equal(new DateTime(2027, 1, 11), Snapshot(UploadState.Paused, finishBy: "2027-01-11").FinishBy);
        Assert.Null(Snapshot(UploadState.Paused).FinishBy);
    }

    [Theory]
    [InlineData("invalid_input", "source_changed", UploadStop.FileGone)]
    [InlineData("forbidden", "terms_required", UploadStop.Terms)]
    [InlineData("http", "upload_too_large", UploadStop.TooLarge)]
    [InlineData("http", "upgrade_required", UploadStop.Plan)]
    [InlineData("not_found", null, UploadStop.Deleted)]
    [InlineData("forbidden", null, UploadStop.Account)]
    [InlineData("http", null, null)]
    public void A_failure_has_its_reason(string kind, string? code, UploadStop? stop) =>
        Assert.Equal(stop, Snapshot(UploadState.Failed, error: "e", kind: kind, code: code).Stop);
}
