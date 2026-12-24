namespace AlUmmahNow.Studio.Live;

/// <summary>What the page says about the microphone while it is on: how loud it is, and when nothing is heard.</summary>
public sealed partial class StudioLiveViewModel
{
    /// <summary>How long a microphone may be silent before the page says so: a new one, and one that was heard before.</summary>
    private static readonly TimeSpan NothingYet = TimeSpan.FromSeconds(5), NothingMore = TimeSpan.FromSeconds(20);
    /// <summary>About -54 dB: a quiet room is louder than this, an unplugged or switched-off microphone is not.</summary>
    private const double Heard = .002;
    private DateTimeOffset quietSince;
    private string? listening; // The microphone that quietSince is about
    private bool heard;
    private string? sceneMicrophone = null; // Set by the demo scenes

    /// <summary>The camera and microphone the person chose the last time, kept in the app's settings.</summary>
    public Func<LiveInputs> RememberedInputs { get; set; } = () => new();
    public Action<LiveInputs> RememberInputs { get; set; } = _ => { };

    /// <summary>The microphone is on, before the stream or on air.</summary>
    public bool ShowsMicrophone => DeviceOpen && !DeviceEnded && (scenePhase != null || broadcaster?.Capturing == true) &&
        DevicePhase is BroadcastPhase.Preview or BroadcastPhase.Live or BroadcastPhase.Reconnecting;

    /// <summary>What there is to say about the microphone: muted, silent, or not measured.</summary>
    public string? MicrophoneKey { get; private set; }

    /// <summary>How loud the microphone was since the last time, 0 to 1. The page asks some ten times a second.</summary>
    public double ReadMicrophone()
    {
        if (scenePhase != null)
        {
            Tell(ShowsMicrophone ? sceneMicrophone : null);
            return ShowsMicrophone && sceneMicrophone == null ? .58 : 0;
        }

        if (!ShowsMicrophone || Muted)
        {
            listening = null;
            Tell(ShowsMicrophone ? "studio.device.muted" : null);
            return 0;
        }

        var now = _now();
        var level = broadcaster!.TakePeak();
        if (listening != (Inputs.Microphone ?? ""))
        {
            listening = Inputs.Microphone ?? "";
            quietSince = now;
            heard = false;
        }

        if (level > Heard)
        {
            quietSince = now;
            heard = true;
        }

        Tell(level == null ? "studio.device.levelUnavailable" : now - quietSince >= (heard ? NothingMore : NothingYet) ? "studio.device.silent" : null);
        return level ?? 0;
    }

    private void Tell(string? key)
    {
        if (key == MicrophoneKey) return;
        MicrophoneKey = key;
        DeviceChanged?.Invoke();
    }
}
