using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// The review of a scanned folder before anything is uploaded: the files found for videos that need uploading again
/// (checked), the pairings that are not sure (unchecked, one of them may be chosen per video and per file), and the
/// videos with no file there.
/// </summary>
public sealed class ReuploadReview
{
    private readonly List<ReuploadMatch> _checked = new();

    public ReuploadReview(ReuploadScanResult result)
    {
        Result = result;
        _checked.AddRange(result.Matched);
    }

    public ReuploadScanResult Result { get; }

    /// <summary>Every row the review lists: found first, then the unsure pairings.</summary>
    public IReadOnlyList<ReuploadMatch> Rows => Result.Matched.Concat(Result.Ambiguous).ToList();

    /// <summary>The videos with a file found or a pairing to choose: the "X" of "X of Y found".</summary>
    public int FoundCount => Result.VideoCount - Result.Unmatched.Count;

    public bool IsAmbiguous(ReuploadMatch match) => Result.Ambiguous.Contains(match);

    public bool IsChecked(ReuploadMatch match) => _checked.Contains(match);

    /// <summary>The checked rows, as they will be uploaded.</summary>
    public IReadOnlyList<ReuploadMatch> Checked => Rows.Where(_checked.Contains).ToList();

    public int CheckedCount => _checked.Count;

    /// <summary>
    /// Checks or unchecks a row. Checking one unchecks any other row of the same video or the same file: a video gets
    /// one file, and a file goes to one video.
    /// </summary>
    public void SetChecked(ReuploadMatch match, bool on)
    {
        if (!Rows.Contains(match)) return;
        if (!on)
        {
            _checked.Remove(match);
            return;
        }

        if (_checked.Contains(match)) return;
        _checked.RemoveAll(m => m.Video.Id == match.Video.Id || string.Equals(m.FilePath, match.FilePath, StringComparison.Ordinal));
        _checked.Add(match);
    }

    /// <summary>The i18n key of a row's reason ("studio.videos.reupload.reason.title").</summary>
    public static string ReasonKey(ReuploadMatchReason reason) =>
        "studio.videos.reupload.reason." + char.ToLowerInvariant(reason.ToString()[0]) + reason.ToString()[1..];

    /// <summary>A size in megabytes, with one decimal at most (shown with <c>unit.mb</c>).</summary>
    public static double Megabytes(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 1);
}
