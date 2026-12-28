using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Engines;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Captions;

/// <summary>Edits one caption version and no other: cue text, start and end, split and merge, delete; undo, save, publish.</summary>
public sealed partial class CueEditorViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("captions");

    private readonly ICaptionsApi _captions;
    private readonly string _videoId;
    private readonly string? _channelId;
    private readonly SnapshotHistory<IReadOnlyList<CaptionCue>> _history;
    private IReadOnlyList<CaptionCue> _saved;
    private (int Cue, int Segment)? _typing;

    [ObservableProperty] private CaptionVersion _version;
    [ObservableProperty] private int _selected = -1;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _noticeKey;

    public CueEditorViewModel(ICaptionsApi captions, string videoId, string? channelId, CaptionVersionText text)
    {
        _captions = captions;
        _videoId = videoId;
        _channelId = channelId;
        _version = text.Version;
        _saved = text.Cues;
        _history = new SnapshotHistory<IReadOnlyList<CaptionCue>>(text.Cues, 200, new CueListComparer());
        _history.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(Cues));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        };
        if (text.Cues.Count > 0) _selected = 0;
    }

    public event EventHandler? Closed;

    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    public string Language => Version.Language;

    /// <summary>Arabic captions are edited right to left.</summary>
    public bool IsRtl => Language == "ar";

    /// <summary>
    /// The direction of one line's text, from its first strong letter: Arabic reads right to left and English left to
    /// right whatever the interface language. An empty line follows the version's language.
    /// </summary>
    public bool IsRtlText(string? text) => FirstStrongIsRtl(text) ?? IsRtl;

    /// <summary>True for a first strong letter in an RTL script, false for a Latin (or other LTR) one, null for none.</summary>
    public static bool? FirstStrongIsRtl(string? text)
    {
        if (text == null) return null;
        foreach (var c in text)
        {
            if ((c >= '\u0590' && c <= '\u08FF') || (c >= '\uFB1D' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF')) return true;
            if (char.IsLetter(c)) return false;
        }

        return null;
    }

    private readonly Dictionary<string, QuranPassage> _passages = new();

    /// <summary>The official text of each confirmed Quran line's range, once loaded (the server's Quran Foundation copy).</summary>
    public IReadOnlyDictionary<string, QuranPassage> Passages => _passages;

    /// <summary>
    /// Loads the official text of every confirmed Quran line (as the web editor does). A suggestion shows its
    /// reference only, and without the server's copy of the text a confirmed line does too.
    /// </summary>
    public async Task LoadPassagesAsync(CancellationToken cancellationToken = default)
    {
        var ranges = Cues.SelectMany(c => c.Segments)
            .Where(s => s.IsQuran && s.QuranStatus == "accepted" && s.QuranRange is { Length: > 0 })
            .Select(s => s.QuranRange!)
            .Distinct()
            .Where(r => !_passages.ContainsKey(r))
            .ToList();
        var added = false;
        foreach (var range in ranges)
        {
            try
            {
                if (await _captions.QuranPassageAsync(range, cancellationToken) is { } passage)
                {
                    _passages[range] = passage;
                    added = true;
                }
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
            {
                Logger.Warn("Quran text did not load", ex);
            }
        }

        if (added) OnPropertyChanged(nameof(Passages));
    }

    public IReadOnlyList<CaptionCue> Cues => _history.Current;

    public bool IsDirty => !new CueListComparer().Equals(_history.Current, _saved);

    public bool CanUndo => _history.CanUndo;

    public bool CanRedo => _history.CanRedo;

    /// <summary>Typing in the same segment keeps one undo step.</summary>
    public void SetText(int cue, int segment, string text)
    {
        var next = CueEditing.SetText(Cues, cue, segment, text);
        if (_typing == (cue, segment)) _history.Amend(next);
        else _history.Record(next);
        _typing = (cue, segment);
    }

    public bool Split(int cue, int segment, int offset) => Apply(CueEditing.Split(Cues, cue, segment, offset), cue);

    public bool MergeWithNext(int cue) => Apply(CueEditing.MergeWithNext(Cues, cue), cue);

    public bool Nudge(int cue, CueEditing.Edge edge, int deltaMs) => Apply(CueEditing.Nudge(Cues, cue, edge, deltaMs), cue);

    public bool SetTimes(int cue, int startMs, int endMs)
    {
        var ok = Apply(CueEditing.SetTimes(Cues, cue, startMs, endMs), cue);
        if (!ok) ErrorKey = "studio.captions.editor.badTimes";
        return ok;
    }

    public void Delete(int cue)
    {
        Apply(CueEditing.Delete(Cues, cue), Math.Min(cue, Cues.Count - 2));
    }

    public void Undo()
    {
        _typing = null;
        _history.Undo();
        Selected = Math.Min(Selected, Cues.Count - 1);
    }

    public void Redo()
    {
        _typing = null;
        _history.Redo();
        Selected = Math.Min(Selected, Cues.Count - 1);
    }

    private bool Apply(IReadOnlyList<CaptionCue>? next, int select)
    {
        _typing = null;
        if (next == null) return false;
        ErrorKey = null;
        _history.Record(next);
        Selected = Math.Max(-1, Math.Min(select, Cues.Count - 1));
        return true;
    }

    public Task<bool> SaveAsync() => InTurn(SendAsync);

    /// <summary>The save or publish on its way. Each names the revision it builds on, so they go one at a time.</summary>
    private Task _underWay = Task.CompletedTask;

    private Task<bool> InTurn(Func<Task<bool>> work)
    {
        var turn = After(_underWay);
        _underWay = turn;
        return turn;

        async Task<bool> After(Task before)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            return await work();
        }
    }

    /// <summary>Sends the cues as they are now. An edit made while they are on their way stays unsaved.</summary>
    private async Task<bool> SendAsync()
    {
        if (!IsDirty) return true;
        IsSaving = true;
        ErrorKey = null;
        try
        {
            var cues = Cues;
            Version = await _captions.SaveVersionAsync(_videoId, Version.Id, Version.Revision, cues, _channelId);
            _saved = cues;
            _typing = null;
            OnPropertyChanged(nameof(IsDirty));
            NoticeKey = "studio.captions.editor.saved";
            return true;
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("captions not saved", ex);
            ErrorKey = ex.Code == "draft_conflict" || ex.Status == 409 ? "studio.captions.editor.conflict"
                : ex.Status == 400 ? "studio.captions.editor.invalid"
                : "studio.captions.editor.saveFailed";
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Saves everything, edits made during the save included, then publishes this version as what viewers see in its language.</summary>
    public Task<bool> PublishAsync() => InTurn(PublishSavedAsync);

    private async Task<bool> PublishSavedAsync()
    {
        while (IsDirty)
        {
            if (!await SendAsync()) return false;
        }

        IsSaving = true;
        try
        {
            Version = await _captions.PublishVersionAsync(_videoId, Version.Id, Version.Revision, _channelId);
            NoticeKey = "studio.captions.editor.published";
            return true;
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("captions not published", ex);
            ErrorKey = ex.Code == "draft_conflict" ? "studio.captions.editor.conflict" : CaptionsViewModel.RefusalKey(ex, "studio.captions.editor.publishFailed");
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Closes the editor; asks first when there are unsaved changes.</summary>
    public async Task CloseAsync()
    {
        if (IsDirty && !await Confirm("studio.captions.editor.discard", Array.Empty<object>())) return;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"0:01.500" for a cue time (the invariant form; <see cref="AlUmmahNow.App.I18n.Localizer.CueTime"/> shows it).</summary>
    public static string Time(int ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        string Two(int v) => v.ToString(System.Globalization.NumberFormatInfo.InvariantInfo).PadLeft(2, '0');
        var rest = Two(t.Seconds) + "." + t.Milliseconds.ToString(System.Globalization.NumberFormatInfo.InvariantInfo).PadLeft(3, '0');
        return t.TotalHours >= 1
            ? ((int)t.TotalHours).ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ":" + Two(t.Minutes) + ":" + rest
            : t.Minutes.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ":" + rest;
    }

    /// <summary>Reads "m:ss.mmm", "h:mm:ss.mmm" or plain seconds; null when it isn't a time.</summary>
    public static int? ParseTime(string text)
    {
        // Times typed with Arabic-Indic digits and «٫» read the same as 0-9 and ".".
        var parts = AlUmmahNow.App.I18n.Localizer.NormalizeDigits(text ?? "").Trim().Split(':');
        if (parts.Length is < 1 or > 3) return null;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) || v < 0) return null;
            total = (total * 60) + v;
        }

        return (int)Math.Round(total * 1000);
    }

    private sealed class CueListComparer : IEqualityComparer<IReadOnlyList<CaptionCue>>
    {
        public bool Equals(IReadOnlyList<CaptionCue>? x, IReadOnlyList<CaptionCue>? y) => ReferenceEquals(x, y) || (x != null && y != null && x.SequenceEqual(y));

        public int GetHashCode(IReadOnlyList<CaptionCue> obj) => obj.Count;
    }
}
