using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

/// <summary>A video file of this computer chosen for a premiere.</summary>
public sealed record PremiereFile(string Path, long Size)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>"Choose a video from this computer" in the premiere form, and the premieres whose video is on its way.</summary>
public sealed partial class StudioLiveViewModel
{
    private const int FirstFrame = 25;

    private PremiereUploads? _files;
    private FileCheck? _fileCheck;
    private Task _fileChecking = Task.CompletedTask;
    private int _fileGeneration;
    private int _thumbnailAsk; // A frame can come long after it was asked for; only the last thing asked for counts

    [ObservableProperty] private PremiereFile? _premiereFile;
    [ObservableProperty] private UploadThumbnail? _premiereThumbnail;
    [ObservableProperty] private string? _premiereThumbnailProblem;

    /// <summary>Null: this build uploads nothing, and the form offers uploaded videos only.</summary>
    public PremiereUploads? Files
    {
        get => _files;
        set
        {
            if (_files != null || value == null) return;
            _files = value;
            value.Changed += () =>
            {
                TellRefusal();
                OnPropertyChanged(nameof(Files));
            };
            value.Scheduled += (stream, channelId) =>
            {
                if (_shell.ActiveChannel?.Id != channelId || Streams.Any(s => s.Id == stream.Id)) return;
                Streams = new[] { stream }.Concat(Streams).ToList();
            };
            OnPropertyChanged(nameof(Files));
        }
    }

    private PremiereUpload? _queued; // The one the form's last message is about

    /// <summary>"The upload has started" beside the button turns into the reason when that premiere is refused.</summary>
    private void TellRefusal()
    {
        if (_queued is not { Stage: PremiereFileStage.NotScheduled, ErrorKey: { } reason }) return;
        _queued = null;
        if (Message(LiveSpot.Premiere)?.Key == "studio.live.file.queued") Tell(LiveSpot.Premiere, reason);
    }

    /// <summary>The form has a video: an uploaded one, or a file of this computer.</summary>
    public bool HasPremiereVideo => PremiereVideo != null || PremiereFile != null;

    public string PremiereVideoName(Localizer l) =>
        PremiereFile is { } file ? l.JoinFileName(file.Name, l.Bytes(file.Size)) : PremiereVideo?.TitleFor(l.Language) ?? "";

    public string PremiereThumbnailLine(Localizer l) => PremiereThumbnail switch
    {
        { Kind: ThumbnailKind.Frame } f => l.Format("studio.upload.thumbnail.selectedFrame", l.Percent(f.Position / 100.0)),
        { } c => l.Format("studio.upload.thumbnail.selectedImage", Localizer.IsolateFileName(c.FileName)),
        _ => l["studio.upload.thumbnail.none"],
    };

    public string ScheduleKey => IsSchedulingPremiere ? "studio.live.scheduling" : PremiereFile != null ? "studio.live.file.schedule" : "studio.live.schedule";

    public bool OffersFile => Files != null && ShowsPremiereForm;

    /// <summary>The channel's premieres that wait for their upload to begin, or were refused.</summary>
    public IReadOnlyList<PremiereUpload> WaitingPremieres =>
        Files != null && CanManage && _shell.ActiveChannel is { } channel ? Files.Unscheduled(channel.Id) : [];

    /// <summary>The open premiere's video is not ready: it can't start now.</summary>
    public bool PremiereWaitsForVideo => Files?.Of(SelectedStream?.Id) is { Stage: not PremiereFileStage.Ready };

    partial void OnStreamsChanged(IReadOnlyList<StudioLiveStream> value) => Files?.Sync(value);

    /// <summary>How far a premiere's video is; null when nothing of it is this computer's.</summary>
    public static string? FileLine(Localizer l, PremiereUpload? entry) => entry switch
    {
        null => null,
        { ErrorKey: { } error } => l[error],
        { Stage: PremiereFileStage.UploadFailed } => l["studio.live.file.uploadFailed"],
        { Stage: PremiereFileStage.Uploading } => l.Format("studio.live.file.uploading", l.Percent(entry.Fraction)),
        { Stage: PremiereFileStage.Paused } => l.Format("studio.live.file.paused", l.Percent(entry.Fraction)),
        { Stage: PremiereFileStage.Processing } => l["studio.live.file.processing"],
        { Stage: PremiereFileStage.Ready } => l["studio.live.file.ready"],
        _ => l["studio.live.file.waiting"],
    };

    /// <summary>The first video among dropped files.</summary>
    public Task DropPremiereFilesAsync(IReadOnlyList<string> paths, string language) =>
        paths.Count == 0 ? Task.CompletedTask : ChoosePremiereFileAsync(paths.FirstOrDefault(UploadPlanner.IsVideo) ?? paths[0], language);

    public async Task ChoosePremiereFileAsync(string path, string language)
    {
        if (Files is not { } files || !OffersFile) return;
        Forget(LiveSpot.PremiereVideo, LiveSpot.PremiereTitle, LiveSpot.Premiere);
        if (!UploadPlanner.IsVideo(path))
        {
            Tell(LiveSpot.PremiereVideo, "studio.live.file.notVideo");
            return;
        }

        long size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a video for a premiere could not be read", ex);
            size = 0;
        }

        if (size == 0)
        {
            Tell(LiveSpot.PremiereVideo, "studio.live.file.unreadable");
            return;
        }

        PremiereVideo = null;
        ClearPremiereFile();
        var generation = _fileGeneration;
        PremiereFile = new PremiereFile(path, size);
        PremiereTitle = TitlePatterns.Apply(TitlePatterns.Default, path, 0, 1, _now());
        _fileChecking = CheckPremiereFileAsync(files, path, language, generation);
        await _fileChecking;
        if (generation == _fileGeneration && PremiereFile != null && PremiereThumbnail == null) await UsePremiereFrameAsync(FirstFrame, isAsked: false);
    }

    /// <summary>Uploaded before: that video premieres when it can, and nothing is uploaded twice.</summary>
    private async Task CheckPremiereFileAsync(PremiereUploads files, string path, string language, int generation)
    {
        var check = await files.Uploads.CheckFileAsync(path);
        if (generation != _fileGeneration) return;
        _fileCheck = check;
        if (check is not { State: FileCheckState.Uploaded, VideoId: { } id } || _shell.ActiveChannel is not { } channel) return;
        StudioVideo? earlier = null;
        try
        {
            earlier = await files.VideoAsync(channel.Id, id);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("the earlier video of a premiere's file was not read", ex);
        }

        if (generation != _fileGeneration) return;
        if (earlier != null && LivePlan.CanPremiere(earlier))
        {
            ClearPremiereFile();
            ChoosePremiereVideo(earlier, language);
            Tell(LiveSpot.PremiereVideo, "studio.live.file.uploadedBefore", error: false);
            return;
        }

        _fileCheck = check with { UploadAnyway = true };
        Tell(LiveSpot.PremiereVideo, "studio.upload.check.uploadingAgain", error: false);
    }

    public Task<byte[]?> PremiereFrameAsync(int position) =>
        PremiereFile is { } file && Files is { } files ? files.Uploads.FrameOf(file.Path, position) : Task.FromResult<byte[]?>(null);

    public Task UsePremiereFrameAsync(int position) => UsePremiereFrameAsync(position, isAsked: true);

    private async Task UsePremiereFrameAsync(int position, bool isAsked)
    {
        var generation = _fileGeneration;
        var ask = isAsked ? ++_thumbnailAsk : _thumbnailAsk;
        var bytes = await PremiereFrameAsync(position);
        if (generation != _fileGeneration || ask != _thumbnailAsk || PremiereFile == null) return;
        // The file's own first frame only fills an empty place: the person may have chosen a thumbnail before it was asked for
        if (!isAsked && PremiereThumbnail != null) return;
        if (bytes == null)
        {
            // Not asked for: the server makes one, as for any upload
            if (isAsked) PremiereThumbnailProblem = "studio.upload.thumbnail.frameFailed";
            return;
        }

        if (isAsked) PremiereThumbnailProblem = null;
        PremiereThumbnail = new UploadThumbnail { Kind = ThumbnailKind.Frame, Position = position, FileName = $"frame-{position}.jpg", ContentType = "image/jpeg", Bytes = bytes };
    }

    /// <summary>An image of the person's own, by the upload form's rules.</summary>
    public async Task UsePremiereImageAsync(string imagePath)
    {
        if (PremiereFile is not { } file || Files is not { } files) return;
        var generation = _fileGeneration;
        var ask = ++_thumbnailAsk;
        var middle = await files.Uploads.MiddleFrameOf(file.Path);
        byte[]? bytes = null;
        string? problem;
        var type = "";
        try
        {
            if (new FileInfo(imagePath).Length > ThumbnailRules.MaxBytes)
            {
                problem = "studio.upload.thumbnail.tooLarge";
            }
            else
            {
                bytes = await File.ReadAllBytesAsync(imagePath);
                problem = ThumbnailRules.Problem(bytes, middle == null ? null : ThumbnailRules.ImageSize(middle), out type);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a premiere's thumbnail could not be read", ex);
            problem = "studio.upload.thumbnail.invalidType";
        }

        if (generation != _fileGeneration || ask != _thumbnailAsk || PremiereFile == null) return;
        PremiereThumbnailProblem = problem;
        if (problem == null) PremiereThumbnail = new UploadThumbnail { Kind = ThumbnailKind.Custom, FileName = Path.GetFileName(imagePath), ContentType = type, Bytes = bytes! };
    }

    private void ClearPremiereFile()
    {
        _fileGeneration++;
        _fileCheck = null;
        PremiereFile = null;
        PremiereThumbnail = null;
        PremiereThumbnailProblem = null;
    }

    /// <summary>Queues the file; the premiere is scheduled as soon as the server knows the video.</summary>
    private async Task SchedulePremiereFileAsync(PremiereUploads files, PremiereFile file, StudioChannel channel)
    {
        if (VideoTitle.IsTooLong(PremiereTitle))
        {
            Tell(LiveSpot.PremiereTitle, VideoTitleText.TooLongKey);
            return;
        }

        if (string.IsNullOrWhiteSpace(PremiereTitle))
        {
            Tell(LiveSpot.PremiereTitle, "studio.live.titleRequired");
            return;
        }

        if (DraftStart is not { } start)
        {
            Tell(LiveSpot.PremiereStart, "studio.live.timeRequired");
            return;
        }

        if (!PremiereUploads.IsTimeAllowed(start, _now()))
        {
            Tell(LiveSpot.PremiereStart, "studio.live.file.time");
            return;
        }

        var generation = _fileGeneration;
        IsSchedulingPremiere = true;
        try
        {
            await _fileChecking;
            // Chosen again, or found to be uploaded already: the form shows it, and the person decides
            if (generation != _fileGeneration || _shell.ActiveChannel?.Id != channel.Id) return;
            var (eventType, chat) = DraftOptions();
            var plan = new PlannedUpload { FilePath = file.Path, Size = file.Size, Title = PremiereTitle.Trim(), Thumbnail = PremiereThumbnail, Check = _fileCheck };
            var before = files.Unscheduled(channel.Id);
            if (!files.Add(plan, channel.Id, start, eventType, chat))
            {
                Tell(LiveSpot.Premiere, "studio.live.file.notQueued");
                return;
            }

            ClearPlanDrafts();
            Tell(LiveSpot.Premiere, "studio.live.file.queued", error: false);
            _queued = files.Unscheduled(channel.Id).Except(before).FirstOrDefault();
            TellRefusal();
            Logger.Info("a premiere of a file was queued");
        }
        finally
        {
            IsSchedulingPremiere = false;
        }
    }

    public async Task CancelWaitingPremiereAsync(PremiereUpload entry)
    {
        if (Files is not { } files) return;
        if (entry.Stage == PremiereFileStage.NotScheduled)
        {
            files.Dismiss(entry);
            return;
        }

        if (await Confirm("studio.live.file.cancelConfirm", Array.Empty<object>())) await files.CancelAsync(entry);
    }
}
