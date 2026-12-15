using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>"Scan folder to upload again": find the files of the failed videos that need uploading again.</summary>
public sealed partial class VideosViewModel
{
    /// <summary>The Failed list is read in pages this big (the API's most).</summary>
    public const int ReuploadPageSize = 100;

    /// <summary>At most this many pages are read (10,000 failed videos).</summary>
    public const int ReuploadMaxPages = 100;

    [ObservableProperty] private bool _scanningFolder;

    /// <summary>The folder last searched for files to upload again, kept across launches (set by the app from its settings).</summary>
    public string? ReuploadFolder { get; set; }

    /// <summary>Keeps <see cref="ReuploadFolder"/> (the app saves it to its settings).</summary>
    public Action<string>? SaveReuploadFolder { get; set; }

    /// <summary>Where "Find file" starts: the folder last searched, else the person's Videos folder, else none (they choose).</summary>
    public string? FindFileFolder(Func<string, bool>? exists = null)
    {
        exists ??= Directory.Exists;
        if (!string.IsNullOrWhiteSpace(ReuploadFolder) && exists(ReuploadFolder!)) return ReuploadFolder;
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return !string.IsNullOrEmpty(videos) && exists(videos) ? videos : null;
    }

    public void RememberReuploadFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder == ReuploadFolder) return;
        ReuploadFolder = folder;
        SaveReuploadFolder?.Invoke(folder);
    }

    /// <summary>"Find file" for one video: its files searched by its name, starting in <see cref="FindFileFolder"/>.</summary>
    public ReuploadFileSearch FindFile(StudioVideo video) => new(video, _language());

    /// <summary>
    /// The button shows on the Failed list for someone who may upload while uploads are on for them (the same rule as
    /// the row's "Upload again").
    /// </summary>
    public bool CanScanForReupload => !ShowingDeleted && Status == StudioContentStatus.Failed && Can("video.upload") && UploadOn;

    partial void OnShowingDeletedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanScanForReupload));
        OnPropertyChanged(nameof(StatusIsSet));
    }

    /// <summary>Every failed video of the active channel that needs uploading again, read page by page.</summary>
    public async Task<IReadOnlyList<StudioVideo>> LoadUploadAgainAsync(CancellationToken cancellationToken = default)
    {
        if (_shell.ActiveChannel is not { } channel) return Array.Empty<StudioVideo>();
        var found = new List<StudioVideo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < ReuploadMaxPages; page++)
        {
            var result = await _api.ListContentAsync(new StudioContentQuery
            {
                ChannelId = channel.Id,
                Status = StudioContentStatus.Failed,
                Sort = StudioSort.Newest,
                Limit = ReuploadPageSize,
                Cursor = cursor,
            }, cancellationToken).ConfigureAwait(true);
            foreach (var v in result.Items)
            {
                if (!ReuploadFolderScanner.NeedsUploadAgain(v) || !seen.Add(v.Id)) continue;
                // Whose it is goes with it: a channel switch meanwhile must not queue it on another channel
                if (v.ChannelId.Length == 0) v.ChannelId = channel.Id;
                found.Add(v);
            }

            cursor = result.Cursor;
            // The last page, or a cursor already read (a server that pages wrong must not keep us here)
            if (cursor == null || !cursors.Add(cursor)) break;
        }

        return found;
    }

    /// <summary>
    /// Reads the videos that need uploading again and looks for their files in <paramref name="folder"/>. Null when they
    /// could not be read (<see cref="ErrorKey"/> says why).
    /// </summary>
    public async Task<ReuploadReview?> ScanFolderAsync(string folder, CancellationToken cancellationToken = default)
    {
        if (!CanScanForReupload || string.IsNullOrWhiteSpace(folder)) return null;
        ScanningFolder = true;
        ErrorKey = null;
        RememberReuploadFolder(folder);
        try
        {
            var channelId = _shell.ActiveChannel?.Id ?? "";
            var videos = await LoadUploadAgainAsync(cancellationToken).ConfigureAwait(true);
            // Reading a large folder tree takes time: off the UI thread
            var result = await Task.Run(() => ReuploadFolderScanner.Scan(folder, videos, channelId), cancellationToken).ConfigureAwait(true);
            Logger.Info($"reupload scan: {result.Matched.Count} found, {result.Ambiguous.Count} unsure, {result.Unmatched.Count} missing in {result.ScannedFileCount} files");
            return new ReuploadReview(result);
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.reupload.loadFailed"))
        {
            return null;
        }
        finally
        {
            ScanningFolder = false;
        }
    }
}
