using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Which camera and microphone open, and what the page says about the microphone.</summary>
public sealed partial class StudioLiveTests
{
    private static Camera Two() => new()
    {
        Cameras = [new("one", "A"), new("two", "B", true)],
        Microphones = [new("line", "Line in"), new("headset", "Headset", true), new("desk", "Desk")]
    };

    [Theory]
    [InlineData(null, null, "two", "headset")] // The system's own choice, not the first one
    [InlineData("one", "desk", "one", "desk")] // The person's last choice
    [InlineData("gone", "gone", "two", "headset")] // Not connected now
    public async Task TheUsualCameraAndMicrophoneOpen(string? lastCamera, string? lastMicrophone, string camera, string microphone)
    {
        var source = Two();
        var vm = await DevicePage(source, "");
        vm.RememberedInputs = () => new(lastCamera, lastMicrophone);
        await vm.PreviewDeviceAsync();
        Assert.Equal(new(camera, microphone), source.Opened);
    }

    [Fact]
    public async Task TheFirstOneOpensWhenTheSystemNamesNone()
    {
        var source = new Camera();
        var vm = await DevicePage(source, "");
        await vm.PreviewDeviceAsync();
        Assert.Equal(new("one", "mic"), source.Opened);
    }

    [Fact]
    public async Task AChoiceIsRemembered()
    {
        var source = Two();
        var vm = await DevicePage(source, "");
        LiveInputs? kept = null;
        vm.RememberInputs = chosen => kept = chosen;
        await vm.PreviewDeviceAsync();
        Assert.Null(kept); // Only what the person chose: the system's choice may change
        vm.SelectInput(false, 2);
        Assert.Equal(new("two", "desk"), kept);
    }

    [Fact]
    public async Task ASilentMicrophoneIsSaidAndASoundTakesItBack()
    {
        var now = DateTimeOffset.UnixEpoch;
        var source = new Camera { Level = 0 };
        var vm = await DevicePage(source, "", now: () => now);
        Assert.Equal(0, vm.ReadMicrophone());
        Assert.False(vm.ShowsMicrophone);
        await vm.PreviewDeviceAsync();
        Assert.True(vm.ShowsMicrophone);

        vm.ReadMicrophone();
        now = now.AddSeconds(4);
        vm.ReadMicrophone();
        Assert.Null(vm.MicrophoneKey);
        now = now.AddSeconds(1);
        vm.ReadMicrophone();
        Assert.Equal("studio.device.silent", vm.MicrophoneKey);

        source.Level = .3;
        Assert.Equal(.3, vm.ReadMicrophone());
        Assert.Null(vm.MicrophoneKey);
        // One that was heard may rest between sentences
        source.Level = .0005;
        now = now.AddSeconds(15);
        vm.ReadMicrophone();
        Assert.Null(vm.MicrophoneKey);
        now = now.AddSeconds(5);
        vm.ReadMicrophone();
        Assert.Equal("studio.device.silent", vm.MicrophoneKey);
    }

    [Fact]
    public async Task MutedIsSaidAndNotTakenForSilence()
    {
        var now = DateTimeOffset.UnixEpoch;
        var source = new Camera { Level = 0 };
        var vm = await DevicePage(source, "", now: () => now);
        await vm.PreviewDeviceAsync();
        vm.ReadMicrophone();
        vm.ToggleMute();
        await ScreensSetup.Until(() => vm.Muted);
        now = now.AddSeconds(60);
        Assert.Equal(0, vm.ReadMicrophone());
        Assert.Equal("studio.device.muted", vm.MicrophoneKey);
        vm.ToggleMute();
        await ScreensSetup.Until(() => !vm.Muted);
        vm.ReadMicrophone();
        Assert.Null(vm.MicrophoneKey); // The silence counts from now
    }

    [Fact]
    public async Task ALevelThatCannotBeMeasuredStopsNothing()
    {
        var source = new Camera { Level = null };
        var vm = await DevicePage(source, "");
        await vm.PreviewDeviceAsync();
        Assert.Null(vm.DeviceFailure);
        Assert.Equal(0, vm.ReadMicrophone());
        Assert.Equal("studio.device.levelUnavailable", vm.MicrophoneKey);
        vm.DraftTitle = "Evening";
        Assert.True(vm.DeviceReady);
    }

    [Fact]
    public async Task TheLevelIsThereOnAirAndGoneAfterwards()
    {
        var checkpoint = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var source = new Camera();
            var vm = await DevicePage(source, checkpoint);
            await vm.PreviewDeviceAsync();
            vm.DraftTitle = "Evening";
            await vm.StartDeviceAsync();
            await ScreensSetup.Until(() => vm.DevicePhase == BroadcastPhase.Live);
            Assert.True(vm.ShowsMicrophone);
            Assert.Equal(.3, vm.ReadMicrophone());
            await vm.ChooseSourceAsync(false);
        }
        finally { File.Delete(checkpoint); }
    }

    [Fact]
    public void AFailureNamesTheDeviceWhereItIsKnown()
    {
        foreach (var language in new[] { "en", "ar" })
        {
            var l = new Localizer(language);
            foreach (var reason in new[] { LiveFailure.Capture, LiveFailure.DeviceBusy, LiveFailure.AccessDenied })
            {
                string Said(LivePart? part) => StudioLiveViewModel.FailureText(l, new(reason, part: part));
                Assert.Equal(3, new[] { Said(LivePart.Camera), Said(LivePart.Microphone), Said(null) }.Distinct().Count());
            }
        }
    }
}
