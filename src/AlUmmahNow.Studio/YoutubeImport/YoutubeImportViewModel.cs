using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.YoutubeImport;

public enum ImportLoad { Loading, Failed, Ready }

/// <summary>
/// Studio → Move from YouTube (web YoutubeImportTab, wiki AUN-YT-IMPORT). Five steps: connect the YouTube channel
/// (Google's consent in the browser, read only), choose videos and playlists, add the Google Takeout files, check
/// which file goes with which video, then import: the files upload from this computer, two at a time, through the
/// normal resumable upload, and the server brings titles, thumbnails, captions, dates and playlists.
/// Google sends the browser back to the web wizard, which finishes the connection there; this page follows the
/// import's status until the channel is read.
/// </summary>
public sealed partial class YoutubeImportViewModel : ObservableObject
{
    /// <summary>Videos shown at first, and added by Show more.</summary>
    public const int Page = 100;

    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ListingPollEvery = TimeSpan.FromSeconds(3);

    /// <summary>How long the page waits for the browser to finish the connection (Google's consent and the web's finish).</summary>
    public static readonly TimeSpan BrowserWaitFor = TimeSpan.FromMinutes(10);

    private static readonly Logger Logger = Log.For("yt-import");

    private readonly StudioShellViewModel _shell;
    private readonly IYoutubeImportApi _api;
    private readonly IImportUploadApi _uploads;
    private readonly Action<Uri> _openBrowser;
    private readonly Func<string> _language;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Dictionary<string, YtFileMatch?> _kept = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LiveState> _live = new(StringComparer.Ordinal);
    private readonly HashSet<string> _retrying = new(StringComparer.Ordinal);
    private ImportUploader? _uploader;
    private PipelineHold? _hold;
    private CancellationTokenSource? _poll;
    private int _generation;
    private string? _channelId;
    private YtImport? _beforeConnect;
    private DateTimeOffset _waitingSince;
    private bool _termsPrompted;

    [ObservableProperty] private ImportLoad _load = ImportLoad.Loading;
    [ObservableProperty] private string? _loadErrorKey;
    [ObservableProperty] private bool _isHidden;
    [ObservableProperty] private bool _captionsAvailable;
    [ObservableProperty] private YtImport? _current;
    [ObservableProperty] private IReadOnlyList<YtImportItem> _items = Array.Empty<YtImportItem>();
    [ObservableProperty] private IReadOnlyList<YtImportPlaylist> _playlists = Array.Empty<YtImportPlaylist>();
    [ObservableProperty] private ImportStep _step = ImportStep.Connect;

    [ObservableProperty] private bool _captions;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private bool _isWaitingForBrowser;
    [ObservableProperty] private string? _connectErrorKey;

    [ObservableProperty] private string _visibilityMode = "keep";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private int _limit = Page;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string? _stepErrorKey;

    [ObservableProperty] private TakeoutSet _takeout = TakeoutSet.Empty;
    [ObservableProperty] private string? _reading;
    [ObservableProperty] private IReadOnlyDictionary<string, YtFileMatch?> _matches = new Dictionary<string, YtFileMatch?>();

    [ObservableProperty] private bool _termsPaused;
    [ObservableProperty] private string? _noticeKey;

    public YoutubeImportViewModel(StudioShellViewModel shell, IYoutubeImportApi api, IImportUploadApi uploads, Action<Uri> openBrowser,
        Func<string>? language = null, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _uploads = uploads;
        _openBrowser = openBrowser;
        _language = language ?? (() => "en");
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
        _shell.ChannelChanged += (_, _) =>
        {
            if (_channelId == _shell.ActiveChannel?.Id) return;
            if (_active)
            {
                _ = LoadAsync();
                return;
            }

            // Another channel's import: this one's uploads stop; the page reads the new one when it opens
            _ = StopUploaderAsync();
            StopPolling();
            _channelId = null;
        };
    }

    private bool _active;

    /// <summary>
    /// The page is on screen. It reads the import the first time (and after a channel switch); nothing is asked while
    /// the page was never opened. Uploads and progress go on while another page is shown.
    /// </summary>
    public void SetActive(bool active)
    {
        _active = active;
        if (active && (_channelId == null || _channelId != _shell.ActiveChannel?.Id) && _shell.ActiveChannel != null) _ = LoadAsync();
    }

    /// <summary>Raised on the page's thread after anything the page shows changed (the live upload states included).</summary>
    public event EventHandler? Changed;

    /// <summary>The upload sends this many bytes per request (smaller in the demo, so a progress bar shows).</summary>
    public long? ChunkSize { get; set; }

    public HashSet<string> Selected { get; } = new(StringComparer.Ordinal);

    public HashSet<string> SelectedPlaylists { get; } = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, LiveState> Live => _live;

    public bool IsRetrying(string itemId) => _retrying.Contains(itemId);

    /// <summary>The page shows the Pick hint "Choose at least one video".</summary>
    public bool NothingSelectedHint { get; private set; }

    // ------------------------------------------------------------------ derived

    /// <summary>Pickable videos matching the search (all of them, before <see cref="Limit"/>).</summary>
    public IReadOnlyList<YtImportItem> Shown => ImportWizard.Filter(Items, Query);

    public int PickableTotal => Items.Count(ImportWizard.Pickable);

    public bool AllShownSelected
    {
        get
        {
            var pickable = Shown.Where(ImportWizard.Pickable).ToList();
            return pickable.Count > 0 && pickable.All(i => Selected.Contains(i.Id));
        }
    }

    public IReadOnlyList<YtImportItem> SelectedItems => Items.Where(i => ImportWizard.Pickable(i) && Selected.Contains(i.Id)).ToList();

    public int MatchedCount => SelectedItems.Count(i => Matches.GetValueOrDefault(i.Id) != null);

    /// <summary>The items the Import step follows.</summary>
    public IReadOnlyList<YtImportItem> Followed => ImportWizard.ImportItems(Items);

    public ProgressCounts Counts => ImportWizard.Counts(Followed, _live);

    public bool IsDone
    {
        get
        {
            if (Current == null) return false;
            if (Current.Status == "finished") return true;
            var followed = Followed;
            return Current.Status == "importing" && followed.Count > 0 && ImportWizard.IsSettled(followed, _live);
        }
    }

    /// <summary>Items wait for their files (Studio restarted): the page asks for the same files again.</summary>
    public bool WaitingForFiles =>
        Step == ImportStep.Import && Current?.Status == "importing" && Followed.Any(i => ImportWizard.NeedsUpload(i) && !Takeout.Sources.ContainsKey(i.Match!.Key));

    /// <summary>Captions or thumbnails wait for YouTube's daily limit.</summary>
    public bool QuotaWaiting => Followed.Any(i => i.Captions == "waiting_quota" || i.Thumbnail == "waiting_quota");

    /// <summary>Imported videos for the link-back lines (the first 50; the CSV has all).</summary>
    public IReadOnlyList<YtImportItem> LinkBackItems => Followed.Where(i => i.State == "ready" && i.VideoId != null).Take(50).ToList();

    public LivePhase PhaseOf(YtImportItem item) => ImportWizard.RowPhase(item, _live.GetValueOrDefault(item.Id));

    /// <summary>A failed row's message: this computer's failure first, else the server's reason (keys of studio.youtube.progress.errors).</summary>
    public string ErrorKeyOf(YtImportItem item) => _live.GetValueOrDefault(item.Id)?.ErrorCode ?? ImportWizard.ItemErrorKey(item.Error);

    // ------------------------------------------------------------------ load

    public async Task LoadAsync()
    {
        var generation = ++_generation;
        await StopUploaderAsync();
        StopPolling();
        Reset();
        Load = ImportLoad.Loading;
        LoadErrorKey = null;
        ConnectErrorKey = null;
        NoticeKey = null;
        IsWaitingForBrowser = false;
        IsConnecting = false;
        Raise();
        _channelId = _shell.ActiveChannel?.Id;
        if (_channelId == null) return;
        try
        {
            var status = await _api.StatusAsync(_channelId);
            if (generation != _generation) return;
            if (!status.Ready)
            {
                await HideAsync();
                return;
            }

            CaptionsAvailable = status.CaptionsAvailable;
            var imp = status.Import;
            if (imp != null && imp.Status != "cancelled")
            {
                var detail = await _api.ImportAsync(_channelId, imp.Id);
                if (generation != _generation) return;
                Apply(detail);
                SelectFromServer(detail);
                imp = detail.Import;
            }

            if (imp?.Status == "failed") ConnectErrorKey = ImportWizard.ImportErrorKey(imp.Error);
            Step = ImportWizard.InitialStep(imp != null && imp.Status != "cancelled" ? imp : null);
            Load = ImportLoad.Ready;
            EnsurePolling();
            Raise();
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (generation != _generation) return;
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            if (e is StudioApiException { HidesFeature: true })
            {
                await HideAsync();
                return;
            }

            var code = (e as StudioApiException)?.Code;
            LoadErrorKey = code is "uploads_by_invitation" or "youtube_import_not_found" ? "studio.youtube.errors." + code : "studio.youtube.errors.load";
            if (LoadErrorKey == "studio.youtube.errors.load") Logger.Warn("could not load the import", e);
            Load = ImportLoad.Failed;
            Raise();
        }
    }

    /// <summary>Switched off: the navigation drops the page (features are read again).</summary>
    private async Task HideAsync()
    {
        IsHidden = true;
        Load = ImportLoad.Failed;
        Raise();
        await _shell.RefreshFeaturesAsync(force: true);
    }

    private void Reset()
    {
        Current = null;
        Items = Array.Empty<YtImportItem>();
        Playlists = Array.Empty<YtImportPlaylist>();
        Selected.Clear();
        SelectedPlaylists.Clear();
        VisibilityMode = "keep";
        Query = "";
        Limit = Page;
        Takeout = TakeoutSet.Empty;
        Matches = new Dictionary<string, YtFileMatch?>();
        _kept.Clear();
        _live.Clear();
        _retrying.Clear();
        TermsPaused = false;
        _termsPrompted = false;
        StepErrorKey = null;
        CsvMessage = null;
        NothingSelectedHint = false;
        Step = ImportStep.Connect;
    }

    private void Apply(YtImportDetail detail)
    {
        Current = detail.Import;
        Items = detail.Items;
        Playlists = detail.Playlists;
    }

    private void SelectFromServer(YtImportDetail detail)
    {
        Selected.Clear();
        foreach (var i in detail.Items.Where(i => i.Selected && ImportWizard.Pickable(i))) Selected.Add(i.Id);
        SelectedPlaylists.Clear();
        foreach (var p in detail.Playlists.Where(p => p.Selected)) SelectedPlaylists.Add(p.YtPlaylistId);
        VisibilityMode = detail.Import.VisibilityMode;
    }

    private async Task<YtImportDetail?> RefreshAsync(CancellationToken token = default)
    {
        if (Current == null || _channelId == null) return null;
        var detail = await _api.ImportAsync(_channelId, Current.Id, token);
        Apply(detail);
        return detail;
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    // ------------------------------------------------------------------ polling

    /// <summary>One loop follows what the page waits for: the browser (3 s), the channel being read (3 s), the import (5 s).</summary>
    private void EnsurePolling()
    {
        if (_poll != null || NextPoll() == null) return;
        var cts = _poll = new CancellationTokenSource();
        _ = PollAsync(cts);
    }

    private void StopPolling()
    {
        _poll?.Cancel();
        _poll = null;
    }

    private TimeSpan? NextPoll()
    {
        if (Load != ImportLoad.Ready) return null;
        if (IsWaitingForBrowser || Current?.Status == "listing") return ListingPollEvery;
        if (Step == ImportStep.Import && Current?.Status == "importing") return PollEvery;
        return null;
    }

    private async Task PollAsync(CancellationTokenSource cts)
    {
        try
        {
            while (!cts.IsCancellationRequested && NextPoll() is { } every)
            {
                await _delay(every, cts.Token);
                if (cts.IsCancellationRequested) return;
                try
                {
                    await TickAsync(cts.Token);
                }
                catch (Exception e) when (e is StudioApiException or RateLimitedException)
                {
                    if (e is StudioApiException { HidesFeature: true })
                    {
                        await HideAsync();
                        return;
                    }

                    Logger.Warn("poll failed: " + e.Message);
                }
                catch (AuthRequiredException)
                {
                    _shell.ReportAuthRequired();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped
        }
        finally
        {
            if (_poll == cts) _poll = null;
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        if (_channelId == null) return;
        if (IsWaitingForBrowser)
        {
            var status = await _api.StatusAsync(_channelId, token);
            var imp = status.Import;
            var fresh = imp != null && imp.Status is "listing" or "ready" && (_beforeConnect == null || imp.Id != _beforeConnect.Id || imp.Status != _beforeConnect.Status);
            if (fresh)
            {
                IsWaitingForBrowser = false;
                IsConnecting = false;
                var detail = await _api.ImportAsync(_channelId, imp!.Id, token);
                Apply(detail);
                Selected.Clear();
                SelectedPlaylists.Clear();
                VisibilityMode = detail.Import.VisibilityMode;
                if (detail.Import.Status == "ready") Step = ImportStep.Pick;
                Raise();
            }
            else if (_now() - _waitingSince >= BrowserWaitFor)
            {
                IsWaitingForBrowser = false;
                IsConnecting = false;
                ConnectErrorKey = "connect_expired";
                Raise();
            }

            return;
        }

        if (Current?.Status == "listing")
        {
            var detail = await RefreshAsync(token);
            if (detail?.Import.Status == "ready")
            {
                Selected.Clear();
                Step = ImportStep.Pick;
            }
            else if (detail?.Import.Status == "failed")
            {
                ConnectErrorKey = ImportWizard.ImportErrorKey(detail.Import.Error);
            }

            Raise();
            return;
        }

        if (Step == ImportStep.Import && Current?.Status == "importing")
        {
            await RefreshAsync(token);
            QueueUploads();
            Raise();
        }
    }

    // ------------------------------------------------------------------ connect

    /// <summary>Opens Google's consent in the browser; the page then waits for the channel to be connected.</summary>
    public async Task ConnectAsync()
    {
        if (_channelId == null || IsConnecting) return;
        IsConnecting = true;
        ConnectErrorKey = null;
        NoticeKey = null;
        Raise();
        try
        {
            var url = await _api.StartOAuthAsync(_channelId, Captions && CaptionsAvailable, _language() == "ar" ? "ar" : "en");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new StudioApiException("Invalid OAuth redirect URL");
            _beforeConnect = Current;
            _waitingSince = _now();
            _openBrowser(uri);
            IsWaitingForBrowser = true;
            EnsurePolling();
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (e is StudioApiException { HidesFeature: true })
            {
                await HideAsync();
                return;
            }

            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            var code = (e as StudioApiException)?.Code;
            ConnectErrorKey = code == "uploads_by_invitation" ? code : "failed";
            Logger.Warn("could not start the connection", e);
            IsConnecting = false;
        }

        Raise();
    }

    /// <summary>Stops waiting for the browser (the connection can be started again).</summary>
    public void StopWaiting()
    {
        IsWaitingForBrowser = false;
        IsConnecting = false;
        Raise();
    }

    // ------------------------------------------------------------------ pick

    public void SetQuery(string query)
    {
        Query = query;
        Limit = Page;
        Raise();
    }

    public void ShowMore()
    {
        Limit += Page;
        Raise();
    }

    public void Toggle(string itemId)
    {
        var item = Items.FirstOrDefault(i => i.Id == itemId);
        if (item == null || !ImportWizard.Pickable(item)) return;
        if (!Selected.Remove(itemId)) Selected.Add(itemId);
        NothingSelectedHint = false;
        Raise();
    }

    public void ToggleAllShown()
    {
        var all = AllShownSelected;
        foreach (var i in Shown.Where(ImportWizard.Pickable))
        {
            if (all) Selected.Remove(i.Id);
            else Selected.Add(i.Id);
        }

        NothingSelectedHint = false;
        Raise();
    }

    public void TogglePlaylist(string playlistId)
    {
        if (!SelectedPlaylists.Remove(playlistId)) SelectedPlaylists.Add(playlistId);
        Raise();
    }

    /// <summary>A playlist's videos are all chosen already (or it has none here).</summary>
    public bool PlaylistVideosChosen(YtImportPlaylist playlist)
    {
        var own = ImportWizard.PlaylistItemIds(playlist, Items);
        return own.Count == 0 || own.All(Selected.Contains);
    }

    public void SelectPlaylistVideos(string playlistId)
    {
        if (Playlists.FirstOrDefault(p => p.YtPlaylistId == playlistId) is not { } playlist) return;
        foreach (var id in ImportWizard.PlaylistItemIds(playlist, Items)) Selected.Add(id);
        NothingSelectedHint = false;
        Raise();
    }

    public void SetVisibilityMode(string mode)
    {
        if (mode is not ("keep" or "private")) return;
        VisibilityMode = mode;
        Raise();
    }

    /// <summary>Continue: saves the choice, then Add Takeout files.</summary>
    public async Task ToFilesAsync()
    {
        if (Current == null || _channelId == null || IsSaving) return;
        if (SelectedItems.Count == 0)
        {
            NothingSelectedHint = true;
            Raise();
            return;
        }

        IsSaving = true;
        StepErrorKey = null;
        Raise();
        try
        {
            var imp = await _api.SaveSelectionAsync(_channelId, Current.Id, ImportWizard.SelectedIds(Items, Selected), ImportWizard.SelectedPlaylistIds(Playlists, SelectedPlaylists), VisibilityMode);
            Current = imp;
            Items = Items.Select(i =>
            {
                var copy = i.Copy();
                copy.Selected = Selected.Contains(i.Id) && ImportWizard.Pickable(i);
                return copy;
            }).ToList();
            Rematch();
            Step = ImportStep.Files;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (!await HandleHiddenAsync(e)) StepErrorKey = "studio.youtube.errors.save";
            Logger.Warn("could not save the selection", e);
        }
        finally
        {
            IsSaving = false;
            Raise();
        }
    }

    private async Task<bool> HandleHiddenAsync(Exception e)
    {
        if (e is AuthRequiredException) _shell.ReportAuthRequired();
        if (e is not StudioApiException { HidesFeature: true }) return false;
        await HideAsync();
        return true;
    }

    // ------------------------------------------------------------------ files

    /// <summary>Adds picked Takeout files: zip parts (only their index is read), videos.csv, or loose videos.</summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        if (Reading != null) return;
        var list = paths.ToList();
        if (list.Count == 0) return;
        try
        {
            var next = await YoutubeImport.Takeout.AddAsync(Takeout, list, name =>
            {
                Reading = name;
                Raise();
            });
            Takeout = next;
        }
        finally
        {
            Reading = null;
        }

        if (Step != ImportStep.Import) Rematch();
        _uploader?.SetTakeout(Takeout);
        QueueUploads();
        Raise();
    }

    public void RemoveFile(string name)
    {
        Takeout = YoutubeImport.Takeout.Remove(Takeout, name);
        if (Step != ImportStep.Import) Rematch();
        _uploader?.SetTakeout(Takeout);
        Raise();
    }

    private void Rematch() => Matches = ImportWizard.ComputeMatches(SelectedItems, Takeout, _kept);

    public void Back()
    {
        StepErrorKey = null;
        if (Step == ImportStep.Files) Step = ImportStep.Pick;
        else if (Step == ImportStep.Review) Step = ImportStep.Files;
        Raise();
    }

    public void ToReview()
    {
        if (Reading != null || Takeout.Files.Count == 0) return;
        StepErrorKey = null;
        Step = ImportStep.Review;
        Raise();
    }

    // ------------------------------------------------------------------ review

    /// <summary>The creator chose a file for a video (null: leave it out); kept over later automatic matches.</summary>
    public void SetMatch(string itemId, TakeoutFile? file)
    {
        var match = file?.ToMatch("manual");
        _kept[itemId] = match;
        Matches = new Dictionary<string, YtFileMatch?>(Matches, StringComparer.Ordinal) { [itemId] = match };
        Raise();
    }

    public IReadOnlyList<YtImportItem> InGroup(string group) => SelectedItems.Where(i => ImportWizard.ReviewGroup(Matches.GetValueOrDefault(i.Id)) == group).ToList();

    public IReadOnlyList<TakeoutFile> FilesFor(string itemId) => ImportWizard.FreeFiles(Takeout.Files, Matches, itemId);

    public TakeoutFile? ChosenFile(string itemId) => Matches.GetValueOrDefault(itemId) is { } m ? Takeout.Files.FirstOrDefault(f => f.Key == m.Key) : null;

    public int LeftOut => InGroup("noFile").Count;

    public bool CanStart => !IsSaving && SelectedItems.Count - LeftOut > 0;

    /// <summary>Start import: saves the matches, starts the import, then uploads.</summary>
    public async Task StartAsync()
    {
        if (Current == null || _channelId == null || !CanStart) return;
        IsSaving = true;
        StepErrorKey = null;
        Raise();
        try
        {
            await _api.SaveMatchesAsync(_channelId, Current.Id, ImportWizard.MatchesPayload(SelectedItems, Matches));
            Current = await _api.StartAsync(_channelId, Current.Id);
            await RefreshAsync();
            Step = ImportStep.Import;
            QueueUploads();
            EnsurePolling();
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (!await HandleHiddenAsync(e))
                StepErrorKey = (e as StudioApiException)?.Code == "terms_required" ? "studio.youtube.progress.errors.terms_required" : "studio.youtube.errors.save";
            Logger.Warn("could not start the import", e);
        }
        finally
        {
            IsSaving = false;
            Raise();
        }
    }

    // ------------------------------------------------------------------ import

    /// <summary>
    /// The Upload page's pause: while it is on, no file of the import begins, and "Pause everything now" stops the ones
    /// that are sending (they go on from the server's offset when uploads are resumed).
    /// </summary>
    public PipelineHold? Hold
    {
        get => _hold;
        set
        {
            if (_hold != null) _hold.Changed -= OnHoldChanged;
            _hold = value;
            if (value != null) value.Changed += OnHoldChanged;
        }
    }

    private void OnHoldChanged(object? sender, bool stopRunning)
    {
        if (_uploader is not { } u) return;
        if (_hold?.IsOn == true) u.Hold(stopRunning);
        else u.Release();
    }

    private ImportUploader? Uploader()
    {
        if (Current == null || _channelId == null) return null;
        if (_uploader == null)
        {
            _uploader = new ImportUploader(_uploads, _channelId, Current.Id, Takeout, SetLive, OnTermsRequired, () => _ = RefreshQuietlyAsync(), _delay);
            if (ChunkSize is { } size) _uploader.ChunkSize = size;
            _uploader.IsHeld = () => _hold?.IsOn == true;
        }

        return _uploader;
    }

    private async Task RefreshQuietlyAsync()
    {
        try
        {
            await RefreshAsync();
            Raise();
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("refresh after a refusal failed: " + e.Message);
        }
    }

    private void SetLive(string itemId, LiveState? state)
    {
        if (state == null) _live.Remove(itemId);
        else _live[itemId] = state;
        Raise();
    }

    /// <summary>The creator Terms aren't accepted: the queue waits; the banner opens them and continues.</summary>
    private void OnTermsRequired()
    {
        _termsPrompted = true;
        TermsPaused = true;
        Raise();
    }

    public bool TermsPrompted => _termsPrompted;

    /// <summary>Continue after the Terms were accepted (on the web).</summary>
    public void ResumeAfterTerms()
    {
        TermsPaused = false;
        _uploader?.Resume();
        Raise();
    }

    /// <summary>On the Import step, every item whose file is here and whose bytes still have to go up is queued.</summary>
    private void QueueUploads()
    {
        if (Step != ImportStep.Import || Current?.Status != "importing") return;
        var pending = Items.Where(i => ImportWizard.NeedsUpload(i) && Takeout.Sources.ContainsKey(i.Match!.Key)).ToList();
        if (pending.Count == 0) return;
        var u = Uploader();
        if (u == null) return;
        var fresh = pending.Where(i => !u.Has(i.Id) && (!_live.TryGetValue(i.Id, out var l) || l.Phase == LivePhase.NeedsFile)).ToList();
        if (fresh.Count > 0) u.Enqueue(fresh);
    }

    public async Task RetryAsync(string itemId)
    {
        if (Current == null || _channelId == null || _retrying.Contains(itemId)) return;
        if (_uploader?.IsPausedForTerms == true)
        {
            TermsPaused = true;
            Raise();
            return;
        }

        _retrying.Add(itemId);
        Raise();
        try
        {
            var updated = await _api.RetryItemAsync(_channelId, Current.Id, itemId);
            Items = Items.Select(i => i.Id == itemId ? updated : i).ToList();
            _live.Remove(itemId);
            if (updated.Match != null && Takeout.Sources.ContainsKey(updated.Match.Key)) Uploader()?.Enqueue(new[] { updated });
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (!await HandleHiddenAsync(e)) _live[itemId] = new LiveState(LivePhase.Failed, ErrorCode: "generic");
            Logger.Warn("retry failed", e);
        }
        finally
        {
            _retrying.Remove(itemId);
            Raise();
        }
    }

    /// <summary>Cancel import (after the page's confirmation): uploads stop, imported videos stay.</summary>
    public async Task CancelImportAsync()
    {
        if (Current == null || _channelId == null) return;
        try
        {
            await StopUploaderAsync();
            await _api.CancelAsync(_channelId, Current.Id);
            StopPolling();
            Reset();
            NoticeKey = "studio.youtube.progress.cancelled";
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (!await HandleHiddenAsync(e)) NoticeKey = "studio.youtube.errors.save";
            Logger.Warn("cancel failed", e);
        }

        Raise();
    }

    /// <summary>Import more videos: back to Connect (the connection is asked for again).</summary>
    public async Task NewImportAsync()
    {
        await StopUploaderAsync();
        StopPolling();
        Reset();
        NoticeKey = null;
        Raise();
    }

    /// <summary>How saving the link file went, for the line beside its button.</summary>
    public LiveMessage? CsvMessage { get; private set; }

    /// <summary>Saves all link-back lines as a CSV file where <paramref name="pick"/> says.</summary>
    public async Task SaveLinkBackCsvAsync(Func<Task<string?>> pick)
    {
        var import = Current?.Id;
        if (await LinkBackCsvAsync() is not { } bytes) return;
        var said = await FileSave.RunAsync(pick, bytes, _ => new("studio.youtube.done.csvSaved", false, []));
        // Another channel's or a new import's page is there by now
        if (said == null || Current?.Id != import) return;
        CsvMessage = said;
        Raise();
    }

    /// <summary>All link-back lines as CSV (youtube_video_id,youtube_url,al_ummah_now_url,title), or null when it failed.</summary>
    private async Task<byte[]?> LinkBackCsvAsync()
    {
        if (Current == null || _channelId == null) return null;
        try
        {
            return await _api.LinkBackCsvAsync(_channelId, Current.Id);
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (!await HandleHiddenAsync(e)) CsvMessage = new("studio.insights.saveFailed", true, []);
            Logger.Warn("link-back CSV failed", e);
            Raise();
            return null;
        }
    }

    /// <summary>Leaving Studio: uploads stop; the server keeps what arrived, and picking the same files continues.</summary>
    public Task StopUploaderAsync()
    {
        var u = _uploader;
        _uploader = null;
        return u?.StopAsync() ?? Task.CompletedTask;
    }
}
