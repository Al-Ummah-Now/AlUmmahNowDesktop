using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Leaving never waits for a camera: the page changes at once and the camera closes behind it.</summary>
public sealed partial class StudioLiveTests
{
    public enum Fault { StopHangs, StopThrows, StartPending }

    public static readonly TheoryData<Fault> Faults = new(Fault.StopHangs, Fault.StopThrows, Fault.StartPending);

    /// <summary>This device's page with a camera on that will not let go, and what ends its trouble.</summary>
    private async Task<(StudioLiveViewModel Vm, Camera Camera, TaskCompletionSource Over)> Stuck(Fault fault)
    {
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var camera = new Camera();
        if (fault == Fault.StopHangs) camera.Stopping = () => over.Task;
        if (fault == Fault.StopThrows) camera.Stopping = () => throw new InvalidOperationException("driver");
        if (fault == Fault.StartPending) camera.Starting = () => over.Task;
        var vm = await DevicePage(camera, "");
        var preview = vm.PreviewDeviceAsync();
        await ScreensSetup.Until(() => camera.Capturing);
        if (fault != Fault.StartPending) await preview;
        return (vm, camera, over);
    }

    private static Task<bool> Soon(Task<bool> task) => task.WaitAsync(TimeSpan.FromSeconds(2));

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task GoingBackWorksWhateverTheCameraDoes(Fault fault)
    {
        var (vm, _, over) = await Stuck(fault);
        Assert.True(await Soon(vm.LeaveDeviceAsync()));
        Assert.False(vm.DeviceOpen);
        Assert.Null(vm.DeviceFailure);

        // What the camera still does changes nothing on the page
        over.TrySetResult();
        await Task.Delay(50);
        Assert.False(vm.DeviceOpen);
        Assert.Null(vm.DeviceFailure);
        Assert.Equal(BroadcastPhase.Idle, vm.DevicePhase);
    }

    /// <summary>The window's close and the other pages ask the same question.</summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public async Task TheAppClosesWhateverTheCameraDoes(Fault fault)
    {
        var (vm, _, _) = await Stuck(fault);
        Assert.True(await Soon(vm.LeaveDeviceAsync()));
        Assert.True(await Soon(vm.LeaveDeviceAsync()));
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task TheAccountChangesWhateverTheCameraDoes(Fault fault)
    {
        var (vm, _, _) = await Stuck(fault);
        Assert.True(await Soon(shell!.BeforeIdentityChange!()));
        Assert.False(vm.DeviceOpen);
    }
}
