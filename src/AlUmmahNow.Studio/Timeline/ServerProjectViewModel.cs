using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Timeline;

/// <summary>A status or error line in the server Studio project bar: an i18n key, whether it is an error, and format args.</summary>
public sealed record ServerProjectNotice(string Key, bool IsError, params object[] Args)
{
    /// <summary>The words in the app's language; an argument is a file's name.</summary>
    public string Text(Localizer l) => Args.Length == 0 ? l[Key] : l.Format(Key, Args.Select(a => a is string name ? Localizer.IsolateFileName(name) : a).ToArray());
}

/// <summary>
/// Server Studio Projects controller (§4b, matching web <c>StudioTitlesEditor.tsx</c> and <c>StudioTimeline.tsx</c>):
/// opens a channel video's Core EDL v1 project from api-videos into <see cref="EditorViewModel"/>, appends other
/// channel videos, saves with optimistic revision conflict checks (409 <c>project_changed</c>), runs &amp; polls server
/// MP4 exports with safe first-party download, publishes edits (replace media, save as new video, restore original),
/// and dismisses the caption timing review banner.
/// All async loads, saves, exports, publishes and polling loops carry generation guards and cancellation tokens so
/// switching channels or videos cancels active work and ignores stale responses.
/// </summary>
public sealed partial class ServerProjectViewModel : ObservableObject, IDisposable
{
    /// <summary>How often server export and publish jobs are polled (matches web 3000 ms).</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    /// <summary>Maximum poll rounds before stopping (~20 minutes at 3 s).</summary>
    public const int MaxPollRounds = 400;

    private static readonly Logger Logger = Log.For("studio-projects");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioApi _studio;
    private readonly IStudioProjectsApi _projects;
    private readonly EditorViewModel _editor;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<string> _language;

    private int _generation;
    private int _videosGeneration;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _exportPollCts;
    private CancellationTokenSource? _publishPollCts;
    private bool _disposed;

    [ObservableProperty] private IReadOnlyList<StudioVideo> _channelVideos = Array.Empty<StudioVideo>();
    [ObservableProperty] private bool _isLoadingVideos;
    [ObservableProperty] private StudioVideo? _activeVideo;
    [ObservableProperty] private string? _revision;
    [ObservableProperty] private string? _activeExportId;
    [ObservableProperty] private bool _captionTimingReview;
    [ObservableProperty] private bool _isLoadingProject;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private bool _isAppendingSource;
    [ObservableProperty] private StudioExportState? _export;
    [ObservableProperty] private bool _isDownloadingExport;
    [ObservableProperty] private StudioPublication? _publication;
    [ObservableProperty] private StudioPublishMode? _publicationMode;
    [ObservableProperty] private string? _publicationExportId;
    [ObservableProperty] private bool _isPublishing;
    [ObservableProperty] private ServerProjectNotice? _notice;
    [ObservableProperty] private string? _appendErrorKey;

    public ServerProjectViewModel(
        StudioShellViewModel shell,
        IStudioApi studio,
        IStudioProjectsApi projects,
        EditorViewModel editor,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<string>? language = null)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _studio = studio ?? throw new ArgumentNullException(nameof(studio));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _language = language ?? (() => "en");

        _shell.ChannelChanged += OnChannelChanged;
        _editor.PropertyChanged += OnEditorChanged;
        if (_shell.ActiveChannel != null) _ = LoadVideosAsync();
    }

    /// <summary>Asks before Replace and Restore original by i18n key prefix ("&lt;key&gt;.heading", "&lt;key&gt;", "&lt;key&gt;.ok").</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Opens a newly published draft video in Video Edit.</summary>
    public Action<string>? OpenDraftVideo { get; set; }

    public EditorViewModel Editor => _editor;

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    /// <summary>Channel roles with <c>video.edit</c> can load, edit, save, and export server projects.</summary>
    public bool CanEdit => _shell.ActiveChannel?.Can("video.edit") == true;

    /// <summary>Channel roles with <c>video.upload</c> can publish exports (replace, draft, restore).</summary>
    public bool CanPublish => _shell.ActiveChannel?.Can("video.upload") == true;

    public bool IsServerMode => ActiveVideo != null && _editor.IsServerProject;

    public bool IsBusy => IsLoadingProject || IsSaving || IsAppendingSource || IsDownloadingExport || IsPublishing;

    public bool IsExportRunning => Export?.Status == StudioExportStatus.Queued;

    public bool IsPublishRunning => Publication?.Status == StudioPublicationStatus.Processing;

    public bool CanSave => IsServerMode && CanEdit && !IsBusy && (_editor.IsDirty || Revision == null);

    public bool CanStartExport => IsServerMode && CanEdit && !IsBusy && !IsExportRunning && !IsPublishRunning && _editor.Clips.Count > 0;

    public bool CanDownloadExport => IsServerMode && Export?.Status == StudioExportStatus.Ready && !IsDownloadingExport;

    public bool CanReplaceMedia => IsServerMode && CanPublish && Export?.Status == StudioExportStatus.Ready && !IsBusy && !IsPublishRunning;

    public bool CanSaveAsNew => IsServerMode && CanPublish && Export?.Status == StudioExportStatus.Ready && !IsBusy && !IsPublishRunning;

    public bool CanRestoreOriginal => IsServerMode && CanPublish && !string.IsNullOrEmpty(ActiveExportId) && !IsBusy && !IsPublishRunning;

    public bool CanDismissCaptionReview => IsServerMode && CanEdit && CaptionTimingReview && !IsBusy;

    public string? PublishedDraftVideoId =>
        PublicationMode == StudioPublishMode.Draft && Publication?.Status == StudioPublicationStatus.Ready ? Publication.VideoId : null;

    /// <summary>Videos in the active channel eligible to append to the timeline (active video first, then others).</summary>
    public IReadOnlyList<StudioVideo> AppendableVideos
    {
        get
        {
            if (ActiveVideo == null) return ChannelVideos;
            var list = new List<StudioVideo> { ActiveVideo };
            foreach (var v in ChannelVideos)
            {
                if (v.Id != ActiveVideo.Id) list.Add(v);
            }

            return list;
        }
    }

    public string VideoTitle(StudioVideo video) => video.TitleFor(_language());

    /// <summary>Loads the active channel's ready, non-live videos for the video and append-source pickers.</summary>
    public async Task LoadVideosAsync(string? query = null)
    {
        if (_disposed) return;
        if (_shell.ActiveAccount == null || _shell.ActiveChannel is not { } channel || !CanEdit)
        {
            Interlocked.Increment(ref _videosGeneration);
            ChannelVideos = Array.Empty<StudioVideo>();
            IsLoadingVideos = false;
            return;
        }

        var gen = Interlocked.Increment(ref _videosGeneration);
        IsLoadingVideos = true;
        try
        {
            var page = await _studio.ListVideosAsync(new StudioVideoQuery
            {
                ChannelId = channel.Id,
                Text = string.IsNullOrWhiteSpace(query) ? null : query.Trim(),
                Limit = 50,
            }).ConfigureAwait(true);
            if (_disposed || gen != _videosGeneration || _shell.ActiveChannel?.Id != channel.Id) return;
            var eligible = page.Items.Where(StudioProjectsRules.CanEditVideoTimeline).ToList();
            ChannelVideos = eligible;
            if (IsServerMode)
            {
                foreach (var v in eligible) _editor.SetSourceTitle(v.Id, VideoTitle(v));
            }
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            if (gen != _videosGeneration) return;
            Logger.Warn("channel videos load failed", ex);
        }
        finally
        {
            if (gen == _videosGeneration) IsLoadingVideos = false;
        }
    }

    /// <summary>Opens a channel video's server Studio project into the timeline editor.</summary>
    public Task<bool> OpenVideoAsync(StudioVideo video)
    {
        if (video == null) throw new ArgumentNullException(nameof(video));
        return OpenVideoCoreAsync(video);
    }

    /// <summary>Opens a channel video by id (for deep links from Video Edit or CI scenes).</summary>
    public Task<bool> OpenVideoByIdAsync(string videoId, string? fallbackTitle = null)
    {
        var existing = ChannelVideos.FirstOrDefault(v => v.Id == videoId)
            ?? new StudioVideo { Id = videoId, Title = fallbackTitle ?? videoId, ChannelId = _shell.ActiveChannel?.Id ?? "", Status = StudioVideoStatus.Ready };
        return OpenVideoCoreAsync(existing);
    }

    /// <summary>Reloads the current server project from the server, clearing any revision conflict.</summary>
    public Task<bool> ReloadProjectAsync() =>
        ActiveVideo is { } video ? OpenVideoCoreAsync(video) : Task.FromResult(false);

    /// <summary>Closes the server project, cancels any polling, and returns the editor to a fresh local project.</summary>
    public void CloseServerProject()
    {
        ClearServerState(resetEditor: true);
    }

    private async Task<bool> OpenVideoCoreAsync(StudioVideo video)
    {
        if (_disposed || _shell.ActiveChannel is not { } channel || !CanEdit) return false;

        var gen = Interlocked.Increment(ref _generation);
        CancelAllPolls();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var loadCts = new CancellationTokenSource();
        _loadCts = loadCts;

        ActiveVideo = video;
        Revision = null;
        ActiveExportId = null;
        CaptionTimingReview = false;
        HasConflict = false;
        Export = null;
        Publication = null;
        PublicationMode = null;
        PublicationExportId = null;
        Notice = null;
        AppendErrorKey = null;
        IsLoadingProject = true;
        RaiseState();

        try
        {
            var state = await _projects.GetProjectAsync(channel.Id, video.Id, loadCts.Token).ConfigureAwait(true);
            if (_disposed || gen != _generation || loadCts.IsCancellationRequested) return false;

            var titles = BuildSourceTitles(video, state.ProjectJson);
            if (!_editor.LoadServerProject(state.ProjectJson, titles))
            {
                ActiveVideo = null;
                Notice = new ServerProjectNotice("studio.editor.server.failed", true);
                return false;
            }

            Revision = state.Revision;
            ActiveExportId = state.ActiveExportId;
            CaptionTimingReview = state.CaptionTimingReview;

            // Check existing server export & publication state (matching web StudioTitlesEditor.tsx lines 110-122).
            if (!string.IsNullOrEmpty(state.Revision))
            {
                try
                {
                    var render = await _projects.GetExportAsync(channel.Id, video.Id, state.Revision!, loadCts.Token).ConfigureAwait(true);
                    if (_disposed || gen != _generation || loadCts.IsCancellationRequested) return false;
                    Export = render;
                    if (render.Status == StudioExportStatus.Queued)
                    {
                        StartExportPolling(channel.Id, video.Id, render.ExportId, gen);
                    }
                }
                catch (StudioApiException ex) when (ex.Status == 404)
                {
                    // No export has been created for this revision yet.
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch (Exception ex)
                {
                    Logger.Info("initial export check skipped: " + ex.Message);
                }

                var candidates = new List<(StudioPublishMode Mode, string ExportId)>();
                if (!string.IsNullOrEmpty(state.ActiveExportId))
                {
                    candidates.Add((StudioPublishMode.Revert, state.ActiveExportId!));
                }

                candidates.Add((StudioPublishMode.Replace, state.Revision!));
                candidates.Add((StudioPublishMode.Draft, state.Revision!));

                foreach (var (mode, id) in candidates)
                {
                    if (_disposed || gen != _generation || loadCts.IsCancellationRequested) return false;
                    try
                    {
                        var pub = await _projects.GetPublicationAsync(channel.Id, video.Id, id, mode, loadCts.Token).ConfigureAwait(true);
                        if (_disposed || gen != _generation || loadCts.IsCancellationRequested) return false;
                        ApplyPublication(channel.Id, video.Id, id, mode, pub, gen);
                        break;
                    }
                    catch (StudioApiException ex) when (ex.Status == 404)
                    {
                        // Not published under this mode.
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                    catch (Exception ex)
                    {
                        Logger.Info("initial publication check skipped: " + ex.Message);
                    }
                }
            }

            RaiseState();
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (gen != _generation) return false;
            Logger.Warn("server project open failed", ex);
            ActiveVideo = null;
            Notice = new ServerProjectNotice("studio.editor.server.failed", true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsLoadingProject = false;
                RaiseState();
            }
        }
    }

    /// <summary>Saves the current timeline to the server against the last loaded revision.</summary>
    public async Task<bool> SaveProjectAsync()
    {
        if (_disposed || _shell.ActiveChannel is not { } channel || ActiveVideo is not { } video || !IsServerMode || !CanEdit || IsBusy)
        {
            return false;
        }

        var gen = _generation;
        IsSaving = true;
        Notice = null;
        HasConflict = false;
        RaiseState();
        try
        {
            var body = EdlProject.PruneUnusedSources(_editor.Project);
            var saved = await _projects.SaveProjectAsync(channel.Id, video.Id, Revision, body).ConfigureAwait(true);
            if (_disposed || gen != _generation) return false;

            Revision = saved.Revision;
            ActiveExportId = saved.ActiveExportId;
            CaptionTimingReview = saved.CaptionTimingReview;
            _editor.MarkServerSaved(saved.ProjectJson);
            Notice = new ServerProjectNotice("studio.editor.server.saved", false);
            return true;
        }
        catch (Exception ex) when (StudioProjectsRules.IsProjectConflict(ex))
        {
            if (gen != _generation) return false;
            HasConflict = true;
            Notice = new ServerProjectNotice("studio.editor.server.conflict", true);
            return false;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (gen != _generation) return false;
            Logger.Warn("server project save failed", ex);
            Notice = new ServerProjectNotice("studio.editor.server.failed", true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsSaving = false;
                RaiseState();
            }
        }
    }

    /// <summary>Appends another video (or the active video itself) from the active channel onto the timeline.</summary>
    public async Task<bool> AppendChannelVideoAsync(StudioVideo sourceVideo)
    {
        if (sourceVideo == null) throw new ArgumentNullException(nameof(sourceVideo));
        if (_disposed || _shell.ActiveChannel is not { } channel || ActiveVideo is not { } video || !IsServerMode || !CanEdit || IsBusy)
        {
            return false;
        }

        var gen = _generation;
        AppendErrorKey = null;
        Notice = null;

        // Appending the active video reuses sources[0] directly without a network call (matching web StudioTimeline.tsx).
        if (sourceVideo.Id == video.Id)
        {
            var primary = EdlProject.PrimarySource(_editor.Project);
            if (primary == null)
            {
                AppendErrorKey = "studio.editor.server.sourceFailed";
                return false;
            }

            var ok = _editor.AppendServerSource(primary.Value.Json, primary.Value.Id, primary.Value.DurationMs, VideoTitle(sourceVideo));
            if (!ok) AppendErrorKey = "studio.editor.server.sourceFailed";
            return ok;
        }

        IsAppendingSource = true;
        RaiseState();
        try
        {
            var resolved = await _projects.GetTimelineSourceAsync(channel.Id, video.Id, sourceVideo.Id).ConfigureAwait(true);
            if (_disposed || gen != _generation) return false;

            var title = !string.IsNullOrWhiteSpace(VideoTitle(sourceVideo)) ? VideoTitle(sourceVideo) : resolved.Title;
            var ok = _editor.AppendServerSource(resolved.SourceJson, resolved.SourceId, resolved.DurationMs, title);
            if (!ok) AppendErrorKey = "studio.editor.server.sourceFailed";
            return ok;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (gen != _generation) return false;
            Logger.Warn("append channel source failed", ex);
            AppendErrorKey = "studio.editor.server.sourceFailed";
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsAppendingSource = false;
                RaiseState();
            }
        }
    }

    /// <summary>Saves any unsaved changes, queues a server MP4 render, and polls until ready or failed.</summary>
    public async Task<bool> StartExportAsync()
    {
        if (_disposed || _shell.ActiveChannel is not { } channel || ActiveVideo is not { } video || !CanStartExport)
        {
            return false;
        }

        var gen = _generation;
        Notice = null;
        HasConflict = false;

        if (_editor.IsDirty || string.IsNullOrEmpty(Revision))
        {
            var saved = await SaveProjectAsync().ConfigureAwait(true);
            if (!saved || _disposed || gen != _generation || string.IsNullOrEmpty(Revision)) return false;
        }

        IsSaving = true;
        RaiseState();
        try
        {
            var priorId = Export?.ExportId;
            var exported = await _projects.CreateExportAsync(channel.Id, video.Id, Revision!).ConfigureAwait(true);
            if (_disposed || gen != _generation) return false;

            if (priorId != exported.ExportId)
            {
                CancelPublishPoll();
                Publication = null;
                PublicationMode = null;
                PublicationExportId = null;
            }

            Export = exported;
            Notice = null;
            if (exported.Status == StudioExportStatus.Queued)
            {
                StartExportPolling(channel.Id, video.Id, exported.ExportId, gen);
            }

            return true;
        }
        catch (Exception ex) when (StudioProjectsRules.IsProjectConflict(ex))
        {
            if (gen != _generation) return false;
            HasConflict = true;
            Notice = new ServerProjectNotice("studio.editor.server.conflict", true);
            return false;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (gen != _generation) return false;
            Logger.Warn("server export create failed", ex);
            Notice = new ServerProjectNotice("studio.editor.server.failed", true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsSaving = false;
                RaiseState();
            }
        }
    }

    /// <summary>Retries a failed server export.</summary>
    public Task<bool> RetryExportAsync() => StartExportAsync();

    /// <param name="pick">Asks where; null when the person closed the question.</param>
    public async Task DownloadExportAsync(Func<Task<string?>> pick)
    {
        var gen = _generation;
        if (await FileSave.PickAsync(pick, m => { if (gen == _generation) Notice = new ServerProjectNotice(m.Key, true); }) is { } path && gen == _generation)
            await DownloadExportAsync(path);
    }

    /// <summary>Downloads the completed server MP4 export to <paramref name="destinationPath"/> atomically.</summary>
    public async Task<bool> DownloadExportAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath)) return false;
        if (_disposed || _shell.ActiveChannel is not { } channel || ActiveVideo is not { } video || Export is not { Status: StudioExportStatus.Ready } export || IsDownloadingExport)
        {
            return false;
        }

        var gen = _generation;
        IsDownloadingExport = true;
        Notice = null;
        RaiseState();

        var tempPath = destinationPath + ".part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await _projects.DownloadExportAsync(channel.Id, video.Id, export.ExportId, file, cancellationToken).ConfigureAwait(true);
                await file.FlushAsync(cancellationToken).ConfigureAwait(true);
            }

            if (_disposed || gen != _generation)
            {
                TryDelete(tempPath);
                return false;
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            Notice = new ServerProjectNotice("studio.editor.server.downloaded", false, Path.GetFileName(destinationPath));
            return true;
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            return false;
        }
        catch (AuthRequiredException)
        {
            TryDelete(tempPath);
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or IOException or UnauthorizedAccessException)
        {
            TryDelete(tempPath);
            if (gen != _generation) return false;
            Logger.Warn("server export download failed", ex);
            Notice = new ServerProjectNotice("studio.editor.server.downloadFailed", true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsDownloadingExport = false;
                RaiseState();
            }
        }
    }

    /// <summary>
    /// Publishes a finished export: Replace this video's media (with confirmation), Save as a new video, or
    /// Restore original media (with confirmation). Polls processing status until ready or failed.
    /// </summary>
    public async Task<bool> PublishAsync(StudioPublishMode mode)
    {
        if (_disposed || _shell.ActiveChannel is not { } channel || ActiveVideo is not { } video || !IsServerMode || !CanPublish || IsBusy || IsPublishRunning)
        {
            return false;
        }

        var exportId = mode == StudioPublishMode.Revert
            ? ActiveExportId
            : Export?.Status == StudioExportStatus.Ready ? Export.ExportId : null;
        if (string.IsNullOrEmpty(exportId)) return false;

        var gen = _generation;
        if (mode == StudioPublishMode.Replace)
        {
            var yes = await Confirm("studio.editor.server.replaceConfirm", Array.Empty<object>()).ConfigureAwait(true);
            if (!yes || _disposed || gen != _generation) return false;
        }
        else if (mode == StudioPublishMode.Revert)
        {
            var yes = await Confirm("studio.editor.server.restoreConfirm", Array.Empty<object>()).ConfigureAwait(true);
            if (!yes || _disposed || gen != _generation) return false;
        }

        IsPublishing = true;
        Notice = null;
        RaiseState();
        try
        {
            var state = await _projects.PublishExportAsync(channel.Id, video.Id, exportId!, mode).ConfigureAwait(true);
            if (_disposed || gen != _generation) return false;
            ApplyPublication(channel.Id, video.Id, exportId!, mode, state, gen);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (gen != _generation) return false;
            Logger.Warn("server publish failed", ex);
            Notice = new ServerProjectNotice("studio.editor.server.failed", true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsPublishing = false;
                RaiseState();
            }
        }
    }

    /// <summary>Dismisses the caption timing review banner on the active video.</summary>
    public async Task<bool> DismissCaptionReviewAsync()
    {
        if (_disposed || _shell.ActiveChannel is not { } channel || ActiveVideo is not { } video || !CanDismissCaptionReview)
        {
            return false;
        }

        var gen = _generation;
        IsSaving = true;
        Notice = null;
        RaiseState();
        try
        {
            await _projects.DismissCaptionTimingReviewAsync(channel.Id, video.Id).ConfigureAwait(true);
            if (_disposed || gen != _generation) return false;
            CaptionTimingReview = false;
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (gen != _generation) return false;
            Logger.Warn("dismiss caption timing review failed", ex);
            Notice = new ServerProjectNotice("studio.editor.server.failed", true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsSaving = false;
                RaiseState();
            }
        }
    }

    /// <summary>Opens the published draft video in Video Edit when available.</summary>
    public void OpenPublishedDraft()
    {
        if (PublishedDraftVideoId is { Length: > 0 } id) OpenDraftVideo?.Invoke(id);
    }

    private void ApplyPublication(string channelId, string videoId, string exportId, StudioPublishMode mode, StudioPublication state, int gen)
    {
        PublicationExportId = exportId;
        PublicationMode = mode;
        Publication = state;

        if (state.Status == StudioPublicationStatus.Ready && mode != StudioPublishMode.Draft)
        {
            ActiveExportId = mode == StudioPublishMode.Replace ? exportId : null;
            CaptionTimingReview = state.CaptionTimingReview;
        }

        if (state.Status == StudioPublicationStatus.Processing)
        {
            StartPublishPolling(channelId, videoId, exportId, mode, gen);
        }
        else
        {
            CancelPublishPoll();
        }

        RaiseState();
    }

    private void StartExportPolling(string channelId, string videoId, string exportId, int gen)
    {
        CancelExportPoll();
        var cts = new CancellationTokenSource();
        _exportPollCts = cts;
        _ = PollExportAsync(channelId, videoId, exportId, gen, cts.Token);
    }

    private async Task PollExportAsync(string channelId, string videoId, string exportId, int gen, CancellationToken ct)
    {
        for (var round = 0; round < MaxPollRounds && !ct.IsCancellationRequested; round++)
        {
            try
            {
                await _delay(PollEvery, ct).ConfigureAwait(true);
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;

                var updated = await _projects.GetExportAsync(channelId, videoId, exportId, ct).ConfigureAwait(true);
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;

                Export = updated;
                RaiseState();
                if (updated.Status != StudioExportStatus.Queued) return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (StudioApiException ex) when (ex.Status is 403 or 404)
            {
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;
                Export = new StudioExportState(exportId, StudioExportStatus.Failed, ex.Code);
                RaiseState();
                return;
            }
            catch (Exception ex)
            {
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;
                Logger.Warn("server export status poll failed", ex);
            }
        }
    }

    private void StartPublishPolling(string channelId, string videoId, string exportId, StudioPublishMode mode, int gen)
    {
        CancelPublishPoll();
        var cts = new CancellationTokenSource();
        _publishPollCts = cts;
        _ = PollPublicationAsync(channelId, videoId, exportId, mode, gen, cts.Token);
    }

    private async Task PollPublicationAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, int gen, CancellationToken ct)
    {
        for (var round = 0; round < MaxPollRounds && !ct.IsCancellationRequested; round++)
        {
            try
            {
                await _delay(PollEvery, ct).ConfigureAwait(true);
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;

                var state = await _projects.GetPublicationAsync(channelId, videoId, exportId, mode, ct).ConfigureAwait(true);
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;

                PublicationExportId = exportId;
                PublicationMode = mode;
                Publication = state;
                if (state.Status == StudioPublicationStatus.Ready && mode != StudioPublishMode.Draft)
                {
                    ActiveExportId = mode == StudioPublishMode.Replace ? exportId : null;
                    CaptionTimingReview = state.CaptionTimingReview;
                }

                RaiseState();
                if (state.Status != StudioPublicationStatus.Processing) return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (StudioApiException ex) when (ex.Status is 403 or 404)
            {
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;
                Publication = new StudioPublication(videoId, StudioPublicationStatus.Failed);
                RaiseState();
                return;
            }
            catch (Exception ex)
            {
                if (_disposed || ct.IsCancellationRequested || gen != _generation) return;
                Logger.Warn("server publication status poll failed", ex);
            }
        }
    }

    private Dictionary<string, string> BuildSourceTitles(StudioVideo active, string projectJson)
    {
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in ChannelVideos) titles[v.Id] = VideoTitle(v);
        titles[active.Id] = VideoTitle(active);
        if (EdlProject.PrimarySource(projectJson) is { } primary)
        {
            titles[primary.Id] = VideoTitle(active);
        }

        return titles;
    }

    private void OnChannelChanged(object? sender, EventArgs e)
    {
        ClearServerState(resetEditor: _editor.IsServerProject);
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanPublish));
        RaiseState();
        _ = LoadVideosAsync();
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.IsServerProject) && !_editor.IsServerProject && ActiveVideo != null)
        {
            ClearServerState(resetEditor: false);
            return;
        }

        if (e.PropertyName is nameof(EditorViewModel.IsDirty) or nameof(EditorViewModel.Clips) or nameof(EditorViewModel.IsServerProject))
        {
            RaiseState();
        }
    }

    private void ClearServerState(bool resetEditor)
    {
        Interlocked.Increment(ref _generation);
        CancelAllPolls();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        ActiveVideo = null;
        Revision = null;
        ActiveExportId = null;
        CaptionTimingReview = false;
        IsLoadingProject = false;
        IsSaving = false;
        HasConflict = false;
        IsAppendingSource = false;
        Export = null;
        IsDownloadingExport = false;
        Publication = null;
        PublicationMode = null;
        PublicationExportId = null;
        IsPublishing = false;
        Notice = null;
        AppendErrorKey = null;

        if (resetEditor && _editor.IsServerProject) _editor.New();
        RaiseState();
    }

    private void CancelAllPolls()
    {
        CancelExportPoll();
        CancelPublishPoll();
    }

    private void CancelExportPoll()
    {
        _exportPollCts?.Cancel();
        _exportPollCts?.Dispose();
        _exportPollCts = null;
    }

    private void CancelPublishPoll()
    {
        _publishPollCts?.Cancel();
        _publishPollCts?.Dispose();
        _publishPollCts = null;
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(IsServerMode));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsExportRunning));
        OnPropertyChanged(nameof(IsPublishRunning));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanStartExport));
        OnPropertyChanged(nameof(CanDownloadExport));
        OnPropertyChanged(nameof(CanReplaceMedia));
        OnPropertyChanged(nameof(CanSaveAsNew));
        OnPropertyChanged(nameof(CanRestoreOriginal));
        OnPropertyChanged(nameof(CanDismissCaptionReview));
        OnPropertyChanged(nameof(PublishedDraftVideoId));
        OnPropertyChanged(nameof(AppendableVideos));
    }

    partial void OnChannelVideosChanged(IReadOnlyList<StudioVideo> value) => OnPropertyChanged(nameof(AppendableVideos));

    partial void OnActiveVideoChanged(StudioVideo? value) => RaiseState();

    partial void OnRevisionChanged(string? value) => RaiseState();

    partial void OnActiveExportIdChanged(string? value) => RaiseState();

    partial void OnCaptionTimingReviewChanged(bool value) => RaiseState();

    partial void OnExportChanged(StudioExportState? value) => RaiseState();

    partial void OnPublicationChanged(StudioPublication? value) => RaiseState();

    partial void OnPublicationModeChanged(StudioPublishMode? value) => RaiseState();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shell.ChannelChanged -= OnChannelChanged;
        _editor.PropertyChanged -= OnEditorChanged;
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _videosGeneration);
        CancelAllPolls();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
