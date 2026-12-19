namespace AlUmmahNow.Studio.Upload;

/// <summary>How far the Studio's pipeline is paused.</summary>
public enum HoldLevel
{
    /// <summary>Everything runs.</summary>
    Off,

    /// <summary>"Pause new uploads": what runs finishes; no upload, encode or import file begins.</summary>
    NewWork,

    /// <summary>"Pause everything now": what runs stops as well (uploads where they are, encodes to begin again).</summary>
    Everything,
}

/// <summary>
/// The Upload page's pause, for every queue that feeds uploads: the upload queue and its pre-encodes, the Encode page's
/// queue and the YouTube import. The Upload page sets it; the others follow it.
/// </summary>
public sealed class PipelineHold
{
    public HoldLevel Level { get; private set; }

    public bool IsOn => Level != HoldLevel.Off;

    /// <summary>Raised when it changes; the argument is true when what runs stops now.</summary>
    public event EventHandler<bool>? Changed;

    public void Set(HoldLevel level, bool stopRunning = false)
    {
        if (level == Level && !stopRunning) return;
        Level = level;
        Changed?.Invoke(this, stopRunning && level == HoldLevel.Everything);
    }
}
