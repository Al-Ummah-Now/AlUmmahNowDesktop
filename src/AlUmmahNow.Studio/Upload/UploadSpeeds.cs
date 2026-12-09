using AlUmmahNow.App.Services;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// How many of each kind of upload job run at once (Settings → Upload speed), with the Tools importer's caps
/// (AlUmmahNowTools QueueSettings): fingerprinting files, pre-encoding, uploading and transcribing. The defaults are
/// what Studio did before the setting: three uploads (aun-upload's own), and pre-encodes as many as the cap allows.
/// </summary>
public sealed record UploadSpeeds(int Hash, int Encode, int Upload)
{
    /// <summary>Files fingerprinted at once (the Tools importer's hash default).</summary>
    public const int DefaultHash = 2;

    public const int MaxHash = 8;

    /// <summary>aun-upload's default; the server allows five sessions at a time.</summary>
    public const int DefaultUpload = 3;

    public const int MaxUpload = 5;

    /// <summary>An encode takes the whole processor (or its one hardware encoder).</summary>
    public const int MaxEncode = 4;

    /// <summary>Pre-encode had no limit before the setting: its cap keeps that as near as it can.</summary>
    public const int DefaultEncode = MaxEncode;

    /// <summary>Whisper takes the whole GPU (or every core): one transcription at a time, as in the Tools importer.</summary>
    public const int Transcribe = 1;

    public static readonly UploadSpeeds Default = new(DefaultHash, DefaultEncode, DefaultUpload);

    /// <summary>Each value within 1 and its cap.</summary>
    public UploadSpeeds Clamped() => new(Math.Clamp(Hash, 1, MaxHash), Math.Clamp(Encode, 1, MaxEncode), Math.Clamp(Upload, 1, MaxUpload));

    /// <summary>The saved choice, with the defaults for what was never set; out-of-range values are brought within the caps.</summary>
    public static UploadSpeeds From(UploadSpeedSettings? saved) =>
        new UploadSpeeds(saved?.Hash ?? DefaultHash, saved?.Encode ?? DefaultEncode, saved?.Upload ?? DefaultUpload).Clamped();

    /// <summary>What is saved: only the values that differ from the defaults, so a later default still reaches them.</summary>
    public UploadSpeedSettings? ToSettings()
    {
        var c = Clamped();
        if (c == Default) return null;
        return new UploadSpeedSettings
        {
            Hash = c.Hash == DefaultHash ? null : c.Hash,
            Encode = c.Encode == DefaultEncode ? null : c.Encode,
            Upload = c.Upload == DefaultUpload ? null : c.Upload,
        };
    }
}
