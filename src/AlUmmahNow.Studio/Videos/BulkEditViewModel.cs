using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Tags;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The fields web Studio's "Edit selected" offers (shared-types STUDIO_BULK_FIELDS, in its order).</summary>
public enum BulkField { Title, Description, Category, Language, Visibility, Playlists, Tags, Comments }

public enum BulkStep { Form, Confirm, Running, Result }

/// <summary>
/// Web Studio's "Edit selected" (components/bulkEdit/BulkEditPanel.tsx): tick the fields to change (titles by a rename
/// rule with a live preview, description per language, category, language, visibility, playlists, tags, comments),
/// review, then run in batches of PATCH /api/videos/bulk with progress and Stop, retry what failed, and undo the whole
/// edit for 24 hours. Only ticked fields leave the form.
/// </summary>
public sealed partial class BulkEditViewModel : ObservableObject
{
    public static readonly IReadOnlyList<BulkField> Fields = Enum.GetValues<BulkField>();
    public static readonly IReadOnlyList<string> Visibilities = new[] { "public", "unlisted", "private" };
    public static readonly IReadOnlyList<string> CommentModes = new[] { "on", "held", "off" };
    public static readonly IReadOnlyList<string> DescriptionModes = new[] { "append", "prepend", "replace" };
    public static readonly IReadOnlyList<string> TagModes = new[] { "add", "remove", "replace" };

    private static readonly Logger Logger = Log.For("bulk-edit");

    private readonly IStudioBulkApi _api;
    private readonly string _channelId;
    private readonly IReadOnlyList<StudioVideo> _videos;
    private readonly Func<string> _newOperationId;
    private readonly HashSet<BulkField> _ticked = new();
    private CancellationTokenSource? _stop;
    private string _operationId = "";
    private readonly Dictionary<string, BulkEditOutcome> _outcomes = new(StringComparer.Ordinal);
    private BulkEditChanges _changes = new();
    private Dictionary<string, IReadOnlyDictionary<string, string>> _titles = new(StringComparer.Ordinal);

    [ObservableProperty] private BulkStep _step = BulkStep.Form;
    [ObservableProperty] private int _done;
    [ObservableProperty] private int _total;
    [ObservableProperty] private int _succeeded;
    [ObservableProperty] private int _failed;
    [ObservableProperty] private bool _cancelled;
    [ObservableProperty] private bool _undoing;
    [ObservableProperty] private bool _termsRequired;

    /// <summary>After an undo: (restored, kept newer changes, failed).</summary>
    [ObservableProperty] private (int Restored, int Kept, int Failed)? _undone;

    /// <summary>An i18n key: "Choose at least one change." and the like.</summary>
    [ObservableProperty] private string? _errorKey;

    /// <param name="videos">The selection, in the order shown (numbering follows it).</param>
    /// <param name="uiLanguage">"en" or "ar": the title field and description ticked first, and the language preset.</param>
    public BulkEditViewModel(IStudioBulkApi api, string channelId, IReadOnlyList<StudioVideo> videos, string uiLanguage = "en", Func<string>? newOperationId = null,
        IReadOnlyDictionary<string, string>? channelName = null, ITagsApi? tags = null)
    {
        TagField = new TagFieldViewModel(tags, () => channelId);
        TagField.Edited += (_, _) => Changed();
        _api = api;
        _channelId = channelId;
        _videos = videos;
        _newOperationId = newOperationId ?? (() => ("be_" + Guid.NewGuid().ToString("N"))[..35]);
        var ui = uiLanguage == "ar" ? "ar" : "en";
        Rename.Languages = new List<string> { ui };
        Description[ui].Enabled = true;
        Language = ui;
        Order = videos.Select(v => v.Id).ToList();
        Subjects = videos.Select(v => new BulkRename.Subject(v.Id, TitlesOf(v), v.OriginalFilename, v.CreatedAt, channelName)).ToList();
    }

    /// <summary>English and Arabic titles: titleLocalized, else the title as entered (as English when nothing says).</summary>
    public static IReadOnlyDictionary<string, string> TitlesOf(StudioVideo v)
    {
        var t = new Dictionary<string, string>();
        foreach (var language in BulkRename.Languages)
        {
            if (v.TitleLocalized.TryGetValue(language, out var s) && s.Length > 0) t[language] = s;
        }

        if (!t.ContainsKey("en") && !t.ContainsKey("ar") && v.Title.Length > 0) t["en"] = v.Title;
        else if (!t.ContainsKey("en") && !ContainsArabic(v.Title) && v.Title.Length > 0) t["en"] = v.Title;
        return t;
    }

    private static bool ContainsArabic(string s) => s.Any(c => c is >= '؀' and <= 'ۿ');

    public IReadOnlyList<StudioVideo> Videos => _videos;

    public int Count => _videos.Count;

    // ---- The form ----------------------------------------------------------------------------------------------------

    public BulkRename.Settings Rename { get; } = new();

    /// <summary>The order {n} follows: the selection's order, moved by hand.</summary>
    public List<string> Order { get; }

    public IReadOnlyList<BulkRename.Subject> Subjects { get; }

    public sealed class DescriptionState
    {
        public bool Enabled { get; set; }
        public string Mode { get; set; } = "append";
        public string Text { get; set; } = "";
    }

    public Dictionary<string, DescriptionState> Description { get; } = new() { ["en"] = new(), ["ar"] = new() };

    public string Category { get; set; } = "";
    public string Language { get; set; }
    public string Visibility { get; set; } = "private";
    public HashSet<string> PlaylistsAdd { get; } = new();
    public HashSet<string> PlaylistsRemove { get; } = new();
    public string TagsMode { get; set; } = "add";

    /// <summary>The tags to add, remove or replace with. Many videos have no one text, so nothing comes "from this video".</summary>
    public TagFieldViewModel TagField { get; }

    public string Comments { get; set; } = "on";

    public bool IsTicked(BulkField f) => _ticked.Contains(f);

    public void Tick(BulkField f, bool on)
    {
        if (on) _ticked.Add(f);
        else _ticked.Remove(f);
        Changed();
    }

    /// <summary>Call after a form value changes: the preview and the ready fields follow.</summary>
    public void Changed()
    {
        ErrorKey = null;
        OnPropertyChanged(nameof(Ready));
        OnPropertyChanged(nameof(CanReview));
        OnPropertyChanged(nameof(Preview));
    }

    public IReadOnlyList<BulkRename.Subject> Ordered => Order.Select(id => Subjects.First(s => s.Id == id)).ToList();

    /// <summary>The rename preview (only while Titles is ticked).</summary>
    public IReadOnlyList<BulkRename.Row> Preview => IsTicked(BulkField.Title) ? BulkRename.Preview(Ordered, Rename) : Array.Empty<BulkRename.Row>();

    /// <summary>Moves a video up (-1) or down (+1) in the numbering order.</summary>
    public void Move(string id, int by)
    {
        var at = Order.IndexOf(id);
        var to = at + by;
        if (at < 0 || to < 0 || to >= Order.Count) return;
        Order.RemoveAt(at);
        Order.Insert(to, id);
        Changed();
    }

    /// <summary>Why a ticked field can't be applied yet (an i18n key), or null.</summary>
    public string? ProblemOf(BulkField f)
    {
        switch (f)
        {
            case BulkField.Title:
                if (Rename.IsEmpty) return "studio.bulk.fieldIncomplete";
                return BulkRename.Titles(Preview).Count == 0 ? "studio.bulk.fieldIncomplete" : null;
            case BulkField.Description:
            {
                var on = Description.Values.Where(d => d.Enabled).ToList();
                return on.Count > 0 && on.Any(d => d.Mode == "replace" || d.Text.Length > 0) ? null : "studio.bulk.fieldIncomplete";
            }

            case BulkField.Category: return Category.Length > 0 ? null : "studio.bulk.fieldIncomplete";
            case BulkField.Playlists: return PlaylistsAdd.Count + PlaylistsRemove.Count > 0 ? null : "studio.bulk.fieldIncomplete";
            case BulkField.Tags: return TagField.ProblemKey ?? (TagsMode == "replace" || TypedTags.Count > 0 ? null : "studio.bulk.fieldIncomplete");
            default: return null;
        }
    }

    /// <summary>The tags, with the one still being typed.</summary>
    private IReadOnlyList<string> TypedTags => TagRules.Add(TagField.Tags, TagField.Text).Tags;

    /// <summary>Ticked fields that can be applied, in the panel's order.</summary>
    public IReadOnlyList<BulkField> Ready => Fields.Where(f => _ticked.Contains(f) && ProblemOf(f) == null).ToList();

    public bool CanReview => Ready.Count > 0;

    /// <summary>The changes every video gets, from the ready fields only (web's buildBulkRequest).</summary>
    public BulkEditChanges BuildChanges()
    {
        var ready = Ready.ToHashSet();
        var c = new BulkEditChanges();
        if (ready.Contains(BulkField.Description))
        {
            c.Description = Description.Where(p => p.Value.Enabled && (p.Value.Mode == "replace" || p.Value.Text.Length > 0))
                .ToDictionary(p => p.Key, p => new DescriptionEdit(p.Value.Mode, p.Value.Text));
        }

        if (ready.Contains(BulkField.Category)) c.Category = Category;
        if (ready.Contains(BulkField.Language)) c.Language = Language;
        if (ready.Contains(BulkField.Visibility)) c.Visibility = Visibility;
        if (ready.Contains(BulkField.Comments)) c.CommentSettings = Comments;
        if (ready.Contains(BulkField.Playlists))
        {
            if (PlaylistsAdd.Count > 0) c.AddPlaylists = PlaylistsAdd.ToList();
            if (PlaylistsRemove.Count > 0) c.RemovePlaylists = PlaylistsRemove.ToList();
        }

        if (ready.Contains(BulkField.Tags))
        {
            var tags = TypedTags;
            if (TagsMode == "add") c.AddTags = tags;
            else if (TagsMode == "remove") c.RemoveTags = tags;
            else c.ReplaceTags = tags;
        }

        return c;
    }

    public Dictionary<string, IReadOnlyDictionary<string, string>> BuildTitles() =>
        Ready.Contains(BulkField.Title) ? BulkRename.Titles(Preview) : new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);

    /// <summary>The videos the edit is sent to, in the numbering order: with only titles changing, those with a new title.</summary>
    public IReadOnlyList<string> IdsToSend(BulkEditChanges changes, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> titles) =>
        changes.IsEmpty ? Order.Where(titles.ContainsKey).ToList() : Order.ToList();

    // ---- Review and run ------------------------------------------------------------------------------------------------

    public void ReviewChanges()
    {
        if (!CanReview) return;
        ErrorKey = null;
        if (IsTicked(BulkField.Tags) && !TagField.Commit())
        {
            ErrorKey = TagField.ProblemKey;
            return;
        }

        Step = BulkStep.Confirm;
    }

    public void Back() => Step = BulkStep.Form;

    /// <summary>"Apply to {count} videos?": how many the edit goes to.</summary>
    public int ConfirmCount
    {
        get
        {
            var changes = BuildChanges();
            return IdsToSend(changes, BuildTitles()).Count;
        }
    }

    public async Task ApplyAsync()
    {
        _changes = BuildChanges();
        _titles = BuildTitles();
        if (_changes.IsEmpty && _titles.Count == 0)
        {
            ErrorKey = "studio.bulk.nothingToApply";
            Step = BulkStep.Form;
            return;
        }

        _operationId = _newOperationId();
        _outcomes.Clear();
        Undone = null;
        await RunAsync(IdsToSend(_changes, _titles));
    }

    /// <summary>"Stop": the run ends after the batch in flight.</summary>
    public void Stop() => _stop?.Cancel();

    private async Task RunAsync(IReadOnlyList<string> ids)
    {
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        Step = BulkStep.Running;
        Cancelled = false;
        TermsRequired = false;
        Total = ids.Count;
        Done = 0;
        Recount();
        Logger.Info($"bulk edit {_operationId} started: {ids.Count} videos");
        for (var i = 0; i < ids.Count; i += StudioApiClient.BulkEditBatch)
        {
            if (token.IsCancellationRequested)
            {
                Cancelled = true;
                break;
            }

            var batch = ids.Skip(i).Take(StudioApiClient.BulkEditBatch).ToList();
            IReadOnlyList<BulkEditOutcome> results;
            try
            {
                // Not cancelled mid-request: the batch in flight finishes, so its outcome is known
                results = await _api.BulkEditAsync(_channelId, batch, _operationId, _changes, _titles.Count > 0 ? _titles : null, CancellationToken.None);
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
            {
                var code = ex is StudioApiException { Code: { } c } ? c : "failed";
                Logger.Warn($"bulk edit batch failed: {code}", ex);
                results = batch.Select(id => new BulkEditOutcome(id, false, code)).ToList();
            }

            foreach (var o in results) _outcomes[o.VideoId] = o;
            Done += batch.Count;
            Recount();
        }

        TermsRequired = _outcomes.Values.Any(o => !o.Success && o.Code == "terms_required");
        Logger.Info($"bulk edit {_operationId} finished: {Succeeded} updated, {Failed} failed, stopped {Cancelled}");
        Step = BulkStep.Result;
        _stop = null;
        if (ChangedIds.Count > 0) Applied?.Invoke(this, ChangedIds);
    }

    private void Recount()
    {
        Succeeded = _outcomes.Values.Count(o => o.Success);
        Failed = _outcomes.Values.Count(o => !o.Success);
        OnPropertyChanged(nameof(Reasons));
        OnPropertyChanged(nameof(FailedOutcomes));
        OnPropertyChanged(nameof(RetryCount));
        OnPropertyChanged(nameof(CanUndo));
    }

    /// <summary>After a run or an undo: the videos that changed (the list re-reads them).</summary>
    public event EventHandler<IReadOnlyList<string>>? Applied;

    public IReadOnlyList<string> ChangedIds => _outcomes.Values.Where(o => o.Success && o.Changed).Select(o => o.VideoId).ToList();

    /// <summary>Failure reasons with counts, most common first ("Too many tags (2)").</summary>
    public IReadOnlyList<(string Code, int Count)> Reasons => _outcomes.Values.Where(o => !o.Success)
        .GroupBy(o => o.Code ?? "failed").Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();

    public IReadOnlyList<BulkEditOutcome> FailedOutcomes => _outcomes.Values.Where(o => !o.Success).ToList();

    /// <summary>"Retry the {count} that failed": the failed ones and, after Stop, the ones not sent.</summary>
    public int RetryCount => FailedOutcomes.Count + (Cancelled ? Total - Done : 0);

    public Task RetryFailedAsync()
    {
        var sent = IdsToSend(_changes, _titles);
        var again = Order.Where(id => _outcomes.TryGetValue(id, out var o) && !o.Success).ToList();
        if (Cancelled) again.AddRange(sent.Where(id => !_outcomes.ContainsKey(id)));
        foreach (var id in again) _outcomes.Remove(id);
        return again.Count == 0 ? Task.CompletedTask : RunAsync(again);
    }

    public bool CanUndo => Succeeded > 0 && Undone == null;

    partial void OnUndoneChanged((int Restored, int Kept, int Failed)? value) => OnPropertyChanged(nameof(CanUndo));

    /// <summary>Undo for 24 hours: what this edit changed goes back, unless changed again since (kept).</summary>
    public async Task UndoAsync()
    {
        if (!CanUndo || Undoing) return;
        Undoing = true;
        TermsRequired = false;
        var ids = _videos.Select(v => v.Id).Where(id => _outcomes.TryGetValue(id, out var o) && o.Success && (o.Changed || o.Replayed)).ToList();
        var results = new List<BulkEditOutcome>();
        for (var i = 0; i < ids.Count; i += StudioApiClient.BulkEditBatch)
        {
            var batch = ids.Skip(i).Take(StudioApiClient.BulkEditBatch).ToList();
            try
            {
                results.AddRange(await _api.UndoBulkEditAsync(_channelId, _operationId, batch));
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
            {
                var code = ex is StudioApiException { Code: { } c } ? c : "failed";
                Logger.Warn("bulk undo batch failed", ex);
                results.AddRange(batch.Select(id => new BulkEditOutcome(id, false, code)));
            }
        }

        var refused = results.Any(o => !o.Success && o.Code == "terms_required");
        var restored = results.Count(o => o.Success && o.Code is not ("changed_since" or "nothing_to_undo"));
        var kept = results.Count(o => o.Code == "changed_since");
        var failed = results.Count(o => !o.Success);
        Logger.Info($"bulk edit {_operationId} undone: {restored} restored, {kept} kept, {failed} failed");
        // Refused for the Terms: nothing is said to be undone, and Undo stays
        if (refused) TermsRequired = true;
        else Undone = (restored, kept, failed);
        Undoing = false;
        var back = results.Where(o => o.Success).Select(o => o.VideoId).ToList();
        if (back.Count > 0) Applied?.Invoke(this, back);
    }

    /// <summary>The title of a video in the page's language, for the "Not updated" list.</summary>
    public string TitleOf(string id, string language) => _videos.FirstOrDefault(v => v.Id == id)?.TitleFor(language) ?? id;
}
