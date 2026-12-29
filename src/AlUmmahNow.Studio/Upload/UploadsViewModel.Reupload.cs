using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Upload;

/// <summary>Files found by "Scan folder to upload again", queued with their videos' own details.</summary>
public sealed partial class UploadsViewModel
{
    /// <summary>
    /// Queues each file for the video it was found for, with that video's title, description, tags, category,
    /// visibility, language, comment setting and future schedule, so nothing is typed again. A file already in the
    /// queue (and not failed or cancelled) is not queued twice. Only videos of the active channel are queued, and only
    /// while it is <paramref name="channelId"/> (the scanned channel) when one is given. Returns how many were queued.
    /// </summary>
    public int QueueReuploads(IEnumerable<ReuploadMatch> matches, string? channelId = null)
    {
        var service = _service;
        var channel = _shell.ActiveChannel;
        if (_isStopping || service == null || channel == null) return 0;
        if (!string.IsNullOrEmpty(channelId) && channelId != channel.Id)
        {
            Logger.Warn("files to upload again were found for another channel than the active one: none queued");
            return 0;
        }

        ErrorKey = null;
        var inQueue = new HashSet<string>(Items.Where(i => i.Phase is not (UploadPhase.Failed or UploadPhase.Cancelled)).Select(i => i.FilePath), StringComparer.Ordinal);
        var videos = new HashSet<string>(StringComparer.Ordinal);
        var queued = 0;
        var asked = 0;
        foreach (var match in matches)
        {
            asked++;
            // One file per video, and each file once
            if (match.Video.ChannelId.Length > 0 && match.Video.ChannelId != channel.Id)
            {
                Logger.Warn("a file to upload again belongs to another channel's video: not queued");
                continue;
            }

            if (!videos.Add(match.Video.Id) || !inQueue.Add(match.FilePath)) continue;
            var spec = SpecForReupload(match.Video, match.FilePath, channel.Id, _now());
            if (VideoTitle.IsTooLong(spec.Title) || spec.TitleLocalized.Values.Any(VideoTitle.IsTooLong))
            {
                // The server would refuse it after the file was read: said now
                ErrorKey = VideoTitleText.TooLongKey;
                continue;
            }

            try
            {
                var id = service.Enqueue(spec);
                if (PreEncode && PreEncoder != null) PreEncoder.Want(id, match.FilePath, channel.Id);
                if (FinishForReupload(match.Video, channel.Id, _now()) is { } step) _steps.Add(id, step);
                queued++;
            }
            catch (StudioApiException ex)
            {
                Logger.Warn("a file to upload again was not queued", ex);
                ErrorKey = "studio.upload.notQueued";
            }
        }

        _steps.Save();
        Logger.Info($"queued {queued} of {asked} files to upload again");
        Interlocked.Exchange(ref _dirty, 1);
        Tick();
        return queued;
    }

    /// <summary>
    /// "Upload again" on one failed video: queues <paramref name="filePath"/> into that same video, with its details, as
    /// the folder scan does. False when it was not queued.
    /// </summary>
    public bool QueueReupload(StudioVideo video, string filePath)
    {
        long size = 0;
        try
        {
            size = new FileInfo(filePath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The engine reports a file it cannot read
        }

        return QueueReuploads(new[] { new ReuploadMatch(video, filePath, size, ReuploadMatchReason.Filename) }) == 1;
    }

    /// <summary>The upload of <paramref name="filePath"/> for the failed video <paramref name="video"/>, with its details.</summary>
    public static UploadSpec SpecForReupload(StudioVideo video, string filePath, string channelId, DateTimeOffset? now = null)
    {
        var title = video.Title.Trim();
        if (title.Length == 0) title = video.TitleLocalized.Values.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))?.Trim() ?? "";
        if (title.Length == 0) title = Path.GetFileNameWithoutExtension(filePath);
        // A scheduled video stays private until its time (FinishForReupload sets it again)
        var scheduled = video.ScheduledFor is { } at && (now == null || !SchedulePick.IsSoon(at, now.Value));
        var visibility = scheduled ? "private" : video.IsUnlisted ? "unlisted" : video.IsPublic ? "public" : "private";
        return new UploadSpec
        {
            FilePath = filePath,
            Title = title,
            Description = string.IsNullOrWhiteSpace(video.Description) ? null : video.Description.Trim(),
            TitleLocalized = NonEmpty(video.TitleLocalized),
            DescriptionLocalized = NonEmpty(video.DescriptionLocalized),
            ChannelId = channelId,
            IsPublic = visibility == "public",
            Visibility = visibility,
            Tags = TagRules.Clean(video.Tags).ToList(),
            Category = string.IsNullOrWhiteSpace(video.Category) ? null : video.Category,
            ReuploadVideoId = video.Id,
            ReuploadFileName = video.OriginalFilename,
        };
    }

    /// <summary>
    /// What initiate cannot carry: the language, the comment setting, and a publish time still ahead (the video then
    /// waits private until it, as a scheduled upload does). Null when there is nothing.
    /// </summary>
    public static FinishStep? FinishForReupload(StudioVideo video, string channelId, DateTimeOffset now)
    {
        var step = new FinishStep
        {
            ChannelId = channelId,
            Language = string.IsNullOrWhiteSpace(video.Language) ? null : video.Language,
            CommentSettings = video.CommentSettings is "on" or "held" or "off" ? video.CommentSettings : null,
            PublishAt = video.ScheduledFor is { } at && !SchedulePick.IsSoon(at, now) ? at : null,
        };
        return step.Language != null || step.CommentSettings != null || step.PublishAt != null ? step : null;
    }

    private static Dictionary<string, string> NonEmpty(IReadOnlyDictionary<string, string> values) =>
        values.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
}
