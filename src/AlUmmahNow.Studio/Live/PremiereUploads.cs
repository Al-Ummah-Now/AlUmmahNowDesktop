using System.Text.Json;
using System.Text.Json.Serialization;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Live;

public enum PremiereFileStage
{
    /// <summary>Behind other uploads, or being read.</summary>
    Waiting,
    Uploading,
    Paused,
    /// <summary>Uploaded; the server prepares it.</summary>
    Processing,
    Ready,
    UploadFailed,
    /// <summary>The server could not process the video.</summary>
    VideoFailed,
    /// <summary>The server refused the premiere. The video stays private.</summary>
    NotScheduled,
}

/// <summary>A premiere of a file of this computer, from the button to a ready video. Kept on disk.</summary>
public sealed class PremiereUpload
{
    public string UploadId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public string? EventType { get; set; }
    public StudioLiveChatSettings? Chat { get; set; }

    /// <summary>Known once the server made the video, when its upload begins.</summary>
    public string? VideoId { get; set; }

    /// <summary>Known once the premiere is scheduled: from then on it is the server's, also when Studio is closed.</summary>
    public string? StreamId { get; set; }

    public bool IsUploaded { get; set; }
    public PremiereFileStage Stage { get; set; }
    public string? ErrorKey { get; set; }

    [JsonIgnore] public double Fraction { get; set; }
    [JsonIgnore] internal bool IsBusy { get; set; }
    [JsonIgnore] internal DateTimeOffset NotBefore { get; set; }
    [JsonIgnore] internal int Attempts { get; set; }
#if DEMO_HOOKS
    /// <summary>A review scene: it stays as it is.</summary>
    [JsonIgnore] internal bool IsHeld { get; init; }
#endif

    public bool HasFailed => Stage is PremiereFileStage.UploadFailed or PremiereFileStage.VideoFailed or PremiereFileStage.NotScheduled;
}

/// <summary>
/// Premieres of files of this computer. The file goes through the upload queue as any other, always private. The moment the
/// server knows the video, the premiere is scheduled there and waits for it; closing Studio then loses nothing.
/// </summary>
public sealed class PremiereUploads
{
    /// <summary>The server takes a start from five minutes to a year ahead.</summary>
    public static readonly TimeSpan Earliest = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Latest = TimeSpan.FromDays(365);

    /// <summary>How late a premiere may start when its video is not ready, as on the server.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromHours(1);

    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(15);
    private static readonly Logger Logger = Log.For("premiere");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioLiveApi _live;
    private readonly IStudioApi _api;
    private readonly string _stateDir;
    private readonly Func<DateTimeOffset> _now;
    private Store _store = new(null);
    private string? _account;

    public PremiereUploads(StudioShellViewModel shell, UploadsViewModel uploads, IStudioLiveApi live, IStudioApi api, string stateDir, Func<DateTimeOffset>? now = null)
    {
        _shell = shell;
        Uploads = uploads;
        _live = live;
        _api = api;
        _stateDir = stateDir;
        _now = now ?? (() => DateTimeOffset.Now);
        SwitchAccount();
    }

    public UploadsViewModel Uploads { get; }

    public event Action? Changed;

    /// <summary>An upload went on by a percent: only the lines that say so change, so nobody loses their place in the list.</summary>
    public event Action? Progressed;

    /// <summary>The server has the premiere now.</summary>
    public event Action<StudioLiveStream, string>? Scheduled;

    /// <summary>What waits for the server's answers; for tests.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public IReadOnlyList<PremiereUpload> All => _store.Entries;

    /// <summary>The channel's premieres that are not in its list of streams.</summary>
    public IReadOnlyList<PremiereUpload> Unscheduled(string channelId) =>
        _store.Entries.Where(e => e.ChannelId == channelId && e.StreamId == null).ToList();

    public PremiereUpload? Of(string? streamId) => streamId == null ? null : _store.Entries.FirstOrDefault(e => e.StreamId == streamId);

    public static bool IsTimeAllowed(DateTimeOffset start, DateTimeOffset now) => start >= now + Earliest && start <= now + Latest;

    public Task<StudioVideo> VideoAsync(string channelId, string videoId) => _api.GetVideoAsync(channelId, videoId);

    /// <summary>Uploads the file and schedules its premiere. False when the file was not queued.</summary>
    public bool Add(PlannedUpload plan, string channelId, DateTimeOffset start, string? eventType, StudioLiveChatSettings? chat)
    {
        // Private until the premiere, and never a Short, whatever its length and shape
        plan.Visibility = UploadVisibility.Private;
        plan.Format = UploadFormat.Video;
        plan.PublishAt = null;
        if (Uploads.QueueOne(plan) is not { } id) return false;
        _store.Entries.Add(new PremiereUpload { UploadId = id, ChannelId = channelId, Title = plan.PrimaryTitle, Start = start, EventType = eventType, Chat = chat });
        _store.Save();
        Tick();
        Changed?.Invoke();
        return true;
    }

#if DEMO_HOOKS
    internal void Show(PremiereUpload entry)
    {
        _store.Entries.Add(entry);
        Changed?.Invoke();
    }
#endif

    /// <summary>Sends a failed upload again.</summary>
    public void Retry(PremiereUpload entry)
    {
        if (entry.Stage != PremiereFileStage.UploadFailed) return;
        Uploads.Retry(entry.UploadId);
        entry.Stage = PremiereFileStage.Waiting;
        Save();
    }

    /// <summary>Stops the upload if it runs, and calls the premiere off.</summary>
    public async Task CancelAsync(PremiereUpload entry)
    {
        Remove(entry);
        if (!entry.IsUploaded) await Uploads.CancelAsync(entry.UploadId);
        if (entry.StreamId != null) await CancelStreamAsync(entry.StreamId, entry.ChannelId);
    }

    /// <summary>Takes the line away; an uploaded video stays, private.</summary>
    public void Dismiss(PremiereUpload entry) => Remove(entry);

    /// <summary>The channel's streams as the server has them: a new start, or a premiere that is over or was called off.</summary>
    public void Sync(IEnumerable<StudioLiveStream> streams)
    {
        var changed = false;
        foreach (var stream in streams)
        {
            if (Of(stream.Id) is not { } entry) continue;
            if (stream.Status != StudioLiveStatus.Scheduled)
            {
                changed |= _store.Entries.Remove(entry);
            }
            else if (stream.ScheduledStartTime is { } at && at != entry.Start)
            {
                entry.Start = at;
                changed = true;
            }
        }

        if (changed) Save();
    }

    /// <summary>On the UI timer.</summary>
    public void Tick()
    {
        if (_shell.ActiveAccount?.UserId != _account) SwitchAccount();
        if (_store.Entries.Count == 0) return;
        var now = _now();
        var changed = false;
        var progressed = false;
        foreach (var entry in _store.Entries.ToList())
        {
#if DEMO_HOOKS
            if (entry.IsHeld) continue;
#endif
            var before = (entry.Stage, entry.VideoId, entry.IsUploaded);
            var percent = (int)(entry.Fraction * 100);
            if (!Follow(entry)) continue;
            changed |= before != (entry.Stage, entry.VideoId, entry.IsUploaded);
            progressed |= percent != (int)(entry.Fraction * 100);
            if (entry.Stage == PremiereFileStage.Ready && entry.StreamId != null && now > entry.Start + Grace)
            {
                changed |= _store.Entries.Remove(entry);
                continue;
            }

            if (entry.IsBusy || now < entry.NotBefore) continue;
            if (entry is { VideoId: not null, StreamId: null, HasFailed: false }) Run(entry, ScheduleAsync(_store, entry));
            else if (entry is { VideoId: not null, Stage: PremiereFileStage.Processing }) Run(entry, LookAsync(_store, entry));
        }

        if (changed) Save();
        else if (progressed) Progressed?.Invoke();
    }

    /// <summary>What the queue says of the upload. False: it is gone, and the entry with it.</summary>
    private bool Follow(PremiereUpload entry)
    {
        if (entry.IsUploaded) return true;
        if (Uploads.Items.FirstOrDefault(i => i.Id == entry.UploadId) is not { } item)
        {
            if (!Uploads.HasListed) return true;
            return Gone();
        }

        entry.VideoId ??= item.VideoId;
        entry.Fraction = item.Fraction;
        if (item.Phase == UploadPhase.Cancelled) return Gone();
        entry.IsUploaded = item.Phase == UploadPhase.Done;
        // A refused premiere stays refused; its video goes on uploading
        if (entry.Stage == PremiereFileStage.NotScheduled) return true;
        entry.Stage = item.Phase switch
        {
            UploadPhase.Done => PremiereFileStage.Processing,
            UploadPhase.Failed => PremiereFileStage.UploadFailed,
            UploadPhase.Paused => PremiereFileStage.Paused,
            UploadPhase.Uploading or UploadPhase.Finishing => PremiereFileStage.Uploading,
            _ => PremiereFileStage.Waiting,
        };
        return true;

        bool Gone()
        {
            // The person stopped the upload: nothing is left to premiere
            Remove(entry);
            if (entry.StreamId != null) Pending = Task.WhenAll(Pending, CancelStreamAsync(entry.StreamId, entry.ChannelId));
            return false;
        }
    }

    private void Run(PremiereUpload entry, Task task) => Pending = Pending.IsCompleted ? task : Task.WhenAll(Pending, task);

    private async Task ScheduleAsync(Store store, PremiereUpload entry)
    {
        var now = _now();
        if (now > entry.Start + Grace)
        {
            Refuse(store, entry, "studio.live.file.missed");
            return;
        }

        entry.IsBusy = true;
        try
        {
            // The server takes no start this near; the video is not ready yet, so it would start late all the same
            var start = entry.Start < now + Earliest ? now + Earliest + TimeSpan.FromMinutes(1) : entry.Start;
            var stream = await _live.SchedulePremiereAsync(entry.VideoId!, new StudioPremiereRequest
            {
                Title = entry.Title,
                ScheduledStartTime = start,
                EventType = entry.EventType,
                Chat = entry.Chat,
                WaitForVideo = true,
            }, entry.ChannelId);
            entry.StreamId = stream.Id;
            entry.Start = start;
            entry.Attempts = 0;
            if (!store.Entries.Contains(entry))
            {
                // Called off while the server was asked
                await CancelStreamAsync(stream.Id, entry.ChannelId);
                return;
            }

            Save(store);
            Logger.Info("a premiere of an uploading video was scheduled");
            if (store == _store) Scheduled?.Invoke(stream, entry.ChannelId);
        }
        catch (StudioApiException ex) when (ex.Code is "premiere_video_not_ready" or "premiere_video_unsuitable" && entry.Stage != PremiereFileStage.Ready)
        {
            // A server that does not wait for videos yet: asked again until this one is ready
            entry.NotBefore = _now() + LookEvery;
            if (entry.IsUploaded) await LookAsync(store, entry);
        }
        catch (StudioApiException ex) when (ex.Status is >= 400 and < 500 and not 408 and not 429)
        {
            Logger.Warn("the premiere of an uploaded video was refused", ex);
            Refuse(store, entry, ex.Code == "terms_required" ? "studio.live.error.terms_required" : "studio.live.file.refused");
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Later(entry, ex);
        }
        finally
        {
            entry.IsBusy = false;
        }
    }

    private async Task LookAsync(Store store, PremiereUpload entry)
    {
        entry.IsBusy = true;
        entry.NotBefore = _now() + LookEvery;
        try
        {
            var video = await _api.GetVideoAsync(entry.ChannelId, entry.VideoId!);
            entry.Attempts = 0;
            if (video.Status == StudioVideoStatus.Failed)
            {
                entry.Stage = PremiereFileStage.VideoFailed;
                entry.ErrorKey = "studio.live.file.videoFailed";
            }
            else if (video.Status == StudioVideoStatus.Ready)
            {
                entry.Stage = PremiereFileStage.Ready;
            }
            else
            {
                return;
            }

            // The refusal of a moment ago was for a video that was not ready
            entry.NotBefore = default;
            Save(store);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Later(entry, ex);
        }
        finally
        {
            entry.IsBusy = false;
        }
    }

    private async Task CancelStreamAsync(string streamId, string channelId)
    {
        try
        {
            await _live.UpdateLiveStreamAsync(streamId, new StudioLiveUpdate { Cancel = true }, channelId);
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            // Without its video the server calls it off by itself
            Logger.Warn("a premiere without its video was not called off", ex);
        }
    }

    private void Later(PremiereUpload entry, Exception ex)
    {
        entry.Attempts++;
        entry.NotBefore = _now() + TimeSpan.FromSeconds(Math.Min(300, 10 * Math.Pow(2, Math.Min(entry.Attempts, 6))));
        Logger.Warn($"a premiere's video: asked again later (attempt {entry.Attempts})", ex);
    }

    private void Refuse(Store store, PremiereUpload entry, string key)
    {
        entry.Stage = PremiereFileStage.NotScheduled;
        entry.ErrorKey = key;
        Save(store);
    }

    private void Remove(PremiereUpload entry)
    {
        if (_store.Entries.Remove(entry)) Save();
    }

    private void Save(Store? store = null)
    {
        (store ?? _store).Save();
        if (store == null || store == _store) Changed?.Invoke();
    }

    private void SwitchAccount()
    {
        _account = _shell.ActiveAccount?.UserId;
        _store = new Store(_account == null ? null : Path.Combine(_stateDir, "premieres-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(_account)) + ".json"));
        Changed?.Invoke();
    }

    private sealed class Store
    {
        private readonly string? _path;

        public Store(string? path)
        {
            _path = path;
            try
            {
                if (path != null && File.Exists(path)) Entries = JsonSerializer.Deserialize<List<PremiereUpload>>(File.ReadAllText(path)) ?? [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Logger.Warn("saved premieres unreadable", ex);
            }
        }

        public List<PremiereUpload> Entries { get; } = [];

        public void Save()
        {
            if (_path == null) return;
            var temp = _path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(temp, JsonSerializer.Serialize(Entries));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("premieres not saved", ex);
            }
        }
    }
}
