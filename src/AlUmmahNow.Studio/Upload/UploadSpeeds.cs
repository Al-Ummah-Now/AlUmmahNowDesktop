namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// How many of each kind of upload job run at once (Settings → Upload speed), with the Tools importer's caps
/// (AlUmmahNowTools QueueSettings): fingerprinting files, pre-encoding, uploading and transcribing.
/// </summary>
public static class UploadSpeeds
{
    /// <summary>Files fingerprinted at once (the Tools importer's hash default).</summary>
    public const int DefaultHash = 2;

    public const int MaxHash = 8;
}
