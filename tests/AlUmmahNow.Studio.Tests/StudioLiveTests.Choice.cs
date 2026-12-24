using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>This device or an encoder: which is chosen, what is kept, and what a camera may still do.</summary>
public sealed partial class StudioLiveTests
{
    private const string OneStream = """{"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Planned","status":"scheduled","kind":"live"}]}}""";
    private const string OneIngest = """{"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://live.example.net/app","streamKey":"k1","ffmpegExample":"ffmpeg k1"}}}""";

    [Fact]
    public async Task ThisDeviceIsChosenFromTheStartWithItsCameraOff()
    {
        var camera = new Camera();
        var vm = await DevicePage(camera, "");
        Assert.True(vm.ShowsSourceChoice);
        Assert.True(vm.DeviceShown);
        Assert.True(vm.CameraOff);
        Assert.True(vm.CanTurnCameraOn);
        Assert.False(vm.ShowsPicture);
        Assert.Equal("studio.device.thisHelp", vm.SourceHelpKey);
        await ScreensSetup.Until(() => camera.Enumerations == 2);
        Assert.Equal(0, camera.Opens);

        await vm.PreviewDeviceAsync();
        Assert.Equal(1, camera.Opens);
        Assert.False(vm.CameraOff);
        Assert.True(vm.ShowsPicture);
        Assert.True(vm.ShowsSourceChoice);
        Assert.True(vm.DeviceShown);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task TheEncoderIsChosenWhenTheAccountOrTheComputerCannot(bool terms, bool bare)
    {
        var vm = await DevicePage(new Camera { Bare = bare }, "", terms);
        await ScreensSetup.Until(() => !vm.DeviceShown);
        Assert.True(vm.ShowsSourceChoice);
        Assert.Equal("studio.device.encoderHelp", vm.SourceHelpKey);

        // It can be chosen all the same, and then says what is missing
        await vm.ChooseSourceAsync(true);
        Assert.True(vm.DeviceShown);
        await vm.PreviewDeviceAsync();
        Assert.NotNull(vm.DeviceNotice(new Localizer("en")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchingEitherWayKeepsWhatWasTyped(bool on)
    {
        var camera = new Camera();
        var vm = await DevicePage(camera, "");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        vm.DraftTitle = "Evening";
        vm.DraftDescription = "About";
        vm.DraftIsPrivate = true;
        vm.DraftStart = start;
        vm.SetDraftChat(c => c.SlowModeSeconds = 10);
        for (var i = 0; i < 2; i++)
        {
            if (on) await vm.PreviewDeviceAsync();
            await vm.ChooseSourceAsync(false);
            Assert.False(vm.DeviceShown);
            Assert.False(vm.DeviceOpen);
            Assert.True(vm.ShowsStreamForm);
            Kept();
            await vm.ChooseSourceAsync(true);
            Assert.True(vm.DeviceShown);
            Assert.True(vm.CameraOff);
            Kept();
        }
        await ScreensSetup.Until(() => !camera.Capturing);

        // A premiere needs no camera, and the way back is the same
        if (on) await vm.PreviewDeviceAsync();
        vm.DraftIsPremiere = true;
        Assert.False(vm.DeviceOpen);
        vm.DraftIsPremiere = false;
        Assert.True(vm.DeviceShown);
        Kept();

        void Kept() => Assert.Equal(("Evening", "About", true, start, 10),
            (vm.DraftTitle, vm.DraftDescription, vm.DraftIsPrivate, vm.DraftStart, vm.DraftChat.SlowModeSeconds));
    }

    [Fact]
    public async Task OpeningAgainWaitsForTheCameraThatIsStillClosing()
    {
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var camera = new Camera { Stopping = () => over.Task };
        var vm = await DevicePage(camera, "");
        await vm.PreviewDeviceAsync();
        Assert.True(await vm.LeaveDeviceAsync());
        var again = vm.PreviewDeviceAsync();
        await Task.Delay(50);
        Assert.Equal(1, camera.Opens);
        Assert.False(again.IsCompleted);
        over.SetResult();
        await again.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, camera.Opens);
        Assert.Equal(BroadcastPhase.Preview, vm.DevicePhase);
        Assert.True(camera.Capturing);
    }

    [Fact]
    public async Task ACameraThatNeverClosesSaysItIsBusyAndCanBeTriedAgain()
    {
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var camera = new Camera { Stopping = () => over.Task };
        var vm = await DevicePage(camera, "", limit: .1);
        await vm.PreviewDeviceAsync();
        Assert.True(await vm.LeaveDeviceAsync());
        await vm.PreviewDeviceAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(LiveFailure.DeviceBusy, vm.DeviceFailure?.Reason);
        Assert.Equal(1, camera.Opens);
        over.SetResult();
        await ScreensSetup.Until(() => !camera.Capturing);
        await vm.PreviewDeviceAsync();
        Assert.Equal(BroadcastPhase.Preview, vm.DevicePhase);
    }

    /// <summary>A start that is answered after the person left is closed again: the camera light does not stay on.</summary>
    [Fact]
    public async Task ACameraThatOpensTooLateIsClosed()
    {
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var camera = new Camera { Starting = () => over.Task };
        var vm = await DevicePage(camera, "", limit: .1);
        var preview = vm.PreviewDeviceAsync();
        await ScreensSetup.Until(() => camera.Capturing);
        Assert.True(await vm.LeaveDeviceAsync());
        await preview;
        await ScreensSetup.Until(() => !camera.Capturing);
        camera.Capturing = true;
        over.SetResult();
        await ScreensSetup.Until(() => !camera.Capturing);
        Assert.False(vm.ShowsPicture);
        Assert.False(vm.DeviceOpen);
    }

    [Fact]
    public async Task AStreamOnAirEndsAlsoWhenItsCameraHangs()
    {
        var checkpoint = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var camera = new Camera();
            var vm = await DevicePage(camera, checkpoint, limit: .2);
            _server.On("POST /v1/api/live-streams/test/end", 200, """{"success":true,"result":{"state":{"status":"ended"}}}""");
            await vm.PreviewDeviceAsync();
            vm.DraftTitle = "Evening";
            await vm.StartDeviceAsync();
            await ScreensSetup.Until(() => vm.DevicePhase == BroadcastPhase.Live);
            Assert.False(vm.ShowsSourceChoice);
            Assert.False(vm.CanChangeKind);
            camera.Stopping = () => new TaskCompletionSource().Task;

            // Neither choice takes a stream off the air without asking
            await vm.ChooseSourceAsync(false);
            Assert.True(vm.DeviceOnAir);
            await vm.SelectStreamAsync(vm.SelectedStream);
            Assert.True(vm.DeviceOnAir);

            vm.ConfirmDeviceEnd = () => Task.FromResult(true);
            Assert.True(await vm.LeaveDeviceAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Single(_server.Calls("POST /v1/api/live-streams/test/end"));
            Assert.False(vm.DeviceOpen);
        }
        finally { File.Delete(checkpoint); }
    }

    [Fact]
    public async Task APlannedStreamHasAWayBack()
    {
        var camera = new Camera();
        var vm = await DevicePage(camera, "");
        _server.On("GET /v1/api/live-streams", 200, OneStream);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, OneIngest);
        await vm.LoadAsync();
        await vm.SelectStreamAsync(vm.Streams[0]);
        Assert.False(vm.DeviceShown);
        vm.DraftTitle = "Another one";

        vm.OpenSelectedOnDevice();
        Assert.True(vm.CanGoBackToStream);
        Assert.True(vm.CameraOff);
        Assert.Equal("Planned", vm.DeviceTitle);
        await vm.PreviewDeviceAsync();
        Assert.True(vm.CanGoBackToStream);
        Assert.True(vm.DeviceReady);

        await vm.ChooseSourceAsync(false);
        await ScreensSetup.Until(() => vm.Ingest != null);
        Assert.Equal(("s1", "Another one", false), (vm.SelectedStream?.Id, vm.DraftTitle, vm.DeviceShown));
        Assert.Empty(_server.Calls("POST /v1/api/live-streams"));
    }

    [Fact]
    public async Task EachActionsProblemIsSaidWhereItHappened()
    {
        _liveRemindersFeatureOn = true; // A start time can be set
        var vm = await DevicePage(new Camera(), "");
        await vm.ChooseSourceAsync(false);
        _server.On("GET /v1/api/live-streams", 500, "{}");
        await vm.LoadAsync();
        Only(LiveSpot.List);
        _server.On("GET /v1/api/live-streams", 200, OneStream);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, OneIngest);
        await vm.LoadAsync();
        Only();

        await vm.CreateStreamAsync();
        Only(LiveSpot.Title);
        vm.DraftTitle = "Evening";
        Only();
        vm.DraftStart = DateTimeOffset.UtcNow.AddDays(-1);
        await vm.CreateStreamAsync();
        Only(LiveSpot.Start);
        vm.DraftStart = null;
        Only();
        _server.On("POST /v1/api/live-streams", 500, "{}");
        await vm.CreateStreamAsync();
        Only(LiveSpot.Create);

        // It does not stay above another form
        await vm.ChooseSourceAsync(true);
        Only();
        vm.DraftIsPremiere = true;
        await vm.SchedulePremiereAsync();
        Only(LiveSpot.PremiereVideo);
        vm.DraftIsPremiere = false;
        Only();

        _server.On("POST /v1/api/live-streams/s1/start", 500, "{}");
        await vm.GoLiveAsync();
        Only(LiveSpot.Control);
        vm.Confirm = (_, _) => Task.FromResult(true);
        _server.On("DELETE /v1/api/live-streams/s1", 500, "{}");
        await vm.DeleteStreamAsync(vm.Streams[0]);
        Only(LiveSpot.Control, LiveSpot.Row);
        Assert.Equal(("s1", 0), (vm.Message(LiveSpot.Row)!.StreamId, vm.Message(LiveSpot.Row)!.Index));

        // Another stream: what was said about this one is gone
        await vm.SelectStreamAsync(null);
        Only();

        void Only(params LiveSpot[] spots) => Assert.Equal(spots, Enum.GetValues<LiveSpot>().Where(s => vm.Message(s) != null).OrderByDescending(s => s));
    }

    [Fact]
    public async Task ACopyThatTheClipboardRefusesIsNotCalledCopied()
    {
        var vm = await DevicePage(new Camera(), "");
        _server.On("GET /v1/api/live-streams", 200, OneStream);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, OneIngest);
        await vm.LoadAsync();
        await vm.SelectStreamAsync(vm.Streams[0]);
        string? held = null;
        var busy = false;
        bool Put(string text)
        {
            if (busy) return false;
            held = text;
            return true;
        }
        vm.CopyToClipboard = vm.CopySecretToClipboard = Put;
        vm.ClearOwnedSecretFromClipboard = s =>
        {
            if (held != s) return ClipboardClear.NotOurs;
            held = null;
            return ClipboardClear.Cleared;
        };
        Assert.True(vm.CopyStreamKey());
        busy = true;
        Assert.False(vm.CopyServerUrl());
        Assert.False(vm.CopyFfmpegCommand());
        Assert.False(vm.CopyStreamKey());

        // The key that is still on the clipboard is still cleared later
        Assert.True(vm.TryClearCopiedSecret());
        Assert.Null(held);
        busy = false;
        Assert.True(vm.CopyServerUrl());
        Assert.True(vm.CopyFfmpegCommand());
    }
}
