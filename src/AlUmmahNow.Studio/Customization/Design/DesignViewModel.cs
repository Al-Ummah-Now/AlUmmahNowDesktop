using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Customization.Design;

public enum DesignLoad { Loading, Ready, Error }

public enum DesignSave { Idle, Saving, Saved, Failed, Conflict }

/// <summary>One enabled mode in the preview: the theme's colours, the channel colour's tokens and their checks.</summary>
public sealed record ModePreview(string Mode, ResolvedMode Colors, AccentTokens Tokens, IReadOnlyList<ContrastCheck> Checks, bool Clamped, bool FellBack);

/// <summary>The preview: one card per enabled mode, and the theme the colours were checked against when it is the site's.</summary>
public sealed record DesignPreview(IReadOnlyList<ModePreview> Modes, string? DerivedFor);

/// <summary>
/// Studio → Customization → Design (web DesignTab, wiki AUN-CHANNEL-DESIGN §9): theme, light and dark, theme colour,
/// layout and fonts. Every change is saved as the draft after a pause, with the draft's ETag (a stale write says so),
/// and kept on an undo stack. Publish waits for the save, queues the job and follows it, then offers Undo publish for
/// ten seconds. History lists the published versions with Restore.
/// </summary>
public sealed partial class DesignViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("design");

    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>Typing in one field within this long is one undo step.</summary>
    public static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(1500);

    public static readonly TimeSpan JobPoll = TimeSpan.FromMilliseconds(1500);
    public const int JobPollLimit = 60;
    public const int UndoLimit = 50;

    /// <summary>The published note (with Undo publish) shows this long.</summary>
    public static readonly TimeSpan PublishedNoteTime = TimeSpan.FromSeconds(10);

    public const string HexExample = "#1F8A70";
    public const string PickerStart = "#888888";

    /// <summary>The site's theme when the channel uses it: the web's fallback (Studio can't read the live site theme).</summary>
    public const string SiteThemeId = "fawanees";

    private static readonly Regex Hex = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

    private readonly StudioShellViewModel _shell;
    private readonly IStudioDesignApi _api;
    private readonly IStudioLayoutApi _layout;
    private readonly IInstitutionApi _institution;
    private readonly Localizer _l;
    private readonly Uri _site;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTimeOffset> _now;
    private readonly List<ChannelDesign> _undo = new();
    private readonly Dictionary<string, ThemePackage?> _installed = new(StringComparer.Ordinal);
    private (string Key, DateTimeOffset At)? _lastEdit;
    private CancellationTokenSource? _saveTimer;
    private ChannelDesign? _timerDraft;
    private string? _timerChannel;
    private CancellationTokenSource? _noteTimer;
    private Task _saving = Task.CompletedTask;
    private string? _etag;
    private int _generation;
    private string? _loadedFor;
    private DesignPreview? _preview;
    private string? _previewKey;

    public DesignViewModel(StudioShellViewModel shell, IStudioDesignApi api, IStudioLayoutApi layout, IInstitutionApi institution, Localizer localizer, Uri site,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTimeOffset>? now = null)
    {
        _shell = shell;
        _api = api;
        _layout = layout;
        _institution = institution;
        _l = localizer;
        _site = site;
        _delay = delay ?? Task.Delay;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _shell.ChannelChanged += (_, _) =>
        {
            FlushTimer();
            OnPropertyChanged(nameof(IsAvailable));
            if (IsShown || _loadedFor != null) _ = LoadAsync();
        };
    }

    /// <summary>Asks by i18n key: "&lt;key&gt;.heading", "&lt;key&gt;" and "&lt;key&gt;.ok".</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Opens a link in the browser.</summary>
    public Action<string> Open { get; set; } = _ => { };

    /// <summary>Design is the section on screen: it loads now, and again for another channel.</summary>
    [ObservableProperty] private bool _isShown;

    partial void OnIsShownChanged(bool value)
    {
        if (value) _ = LoadAsync();
    }

    [ObservableProperty] private DesignLoad _load = DesignLoad.Loading;
    [ObservableProperty] private ChannelDesignView? _view;
    [ObservableProperty] private ChannelDesign? _draft;
    [ObservableProperty] private DesignSave _saveState;

    /// <summary>The field the server refused (400 invalid_channel_design).</summary>
    [ObservableProperty] private string? _invalid;

    [ObservableProperty] private bool _isPublishing;

    /// <summary>The i18n key of why the last publish or restore failed.</summary>
    [ObservableProperty] private string? _publishErrorKey;

    [ObservableProperty] private string? _brandPrimary;
    [ObservableProperty] private string? _brandSecondary;

    /// <summary>The colour code as typed (applied once it is a whole #rrggbb).</summary>
    [ObservableProperty] private string _hexInput = "";

    [ObservableProperty] private bool _pendingSave;

    /// <summary>The channel's sections (their names, and the order without a layout); null while loading.</summary>
    [ObservableProperty] private IReadOnlyList<ChannelSection>? _sections;

    /// <summary>What the last layout move, add or remove did, for screen readers.</summary>
    [ObservableProperty] private string _announcement = "";

    /// <summary>The block whose fields are open.</summary>
    [ObservableProperty] private string? _openEntry;

    [ObservableProperty] private string _addingType = "hero";

    /// <summary>"Your channel design is published", with Undo publish while <see cref="UndoVersion"/> is set.</summary>
    [ObservableProperty] private bool _showPublished;

    [ObservableProperty] private int? _undoVersion;
    [ObservableProperty] private bool _undoBusy;
    [ObservableProperty] private bool _undoFailed;

    /// <summary>The role may design the channel (channel.design).</summary>
    public bool IsAvailable => _shell.ActiveChannel?.Can("channel.design") == true;

    public bool CanUndo => _undo.Count > 0 && !IsPublishing;

    /// <summary>The channel's name, on the preview.</summary>
    public string ChannelName => _shell.ActiveChannel?.Name ?? "";

    public bool Entitled => View?.Entitled == true;

    public ChannelDesign? Published => View?.Published;

    /// <summary>The draft differs from what is published (or nothing is).</summary>
    public bool Dirty => Draft != null && (Published == null || !Published.Equals(Draft));

    public bool CanPublish => !IsPublishing && SaveState != DesignSave.Conflict && (Dirty || PendingSave);

    public bool HexValid => Hex.IsMatch(HexInput);

    public bool HexError => HexInput.Length > 0 && !HexValid;

    /// <summary>The colour picker's colour: the accent, or a neutral grey.</summary>
    public string PickerColor => Draft?.Accent is { } a && Hex.IsMatch(a) ? a : PickerStart;

    public IReadOnlyList<ChannelDesignTheme> Themes => View?.Themes ?? Array.Empty<ChannelDesignTheme>();

    /// <summary>The upgrade page (pay or request), or null when tiers can't be changed.</summary>
    public string? UpgradeUrl => View == null || View.Upgrade == "closed" ? null : new Uri(_site, "/" + (_l.Language == "ar" ? "ar" : "en") + "/upgrade").ToString();

    public string UpgradeKey => View?.Upgrade == "pay" ? "studio.design.upsellPay" : "studio.design.upsellRequest";

    /// <summary>The bar's status line.</summary>
    public string Status =>
        IsPublishing ? _l["studio.design.publishing"]
        : SaveState == DesignSave.Saving ? _l["studio.design.saving"]
        : SaveState == DesignSave.Failed ? (Invalid != null ? _l.Format("studio.design.invalid", Invalid) : _l["studio.design.saveFailed"])
        : Published == null ? _l["studio.design.neverPublished"]
        : Dirty ? _l["studio.design.unpublished"]
        : _l["studio.design.upToDate"];

    /// <summary>The brand kit's colours that are valid #rrggbb: (label key, colour).</summary>
    public IReadOnlyList<(string Key, string Color)> BrandColors =>
        new[] { ("studio.design.colourBrandPrimary", BrandPrimary), ("studio.design.colourBrandSecondary", BrandSecondary) }
            .Where(b => b.Item2 != null && Hex.IsMatch(b.Item2))
            .Select(b => (b.Item1, b.Item2!.ToLowerInvariant()))
            .ToList();

    partial void OnViewChanged(ChannelDesignView? value) => Raise();
    partial void OnDraftChanged(ChannelDesign? value) => Raise();
    partial void OnSaveStateChanged(DesignSave value) => Raise();
    partial void OnInvalidChanged(string? value) => Raise();
    partial void OnIsPublishingChanged(bool value) => Raise();
    partial void OnPendingSaveChanged(bool value) => Raise();
    partial void OnSectionsChanged(IReadOnlyList<ChannelSection>? value) => OnPropertyChanged(nameof(Entries));
    partial void OnBrandPrimaryChanged(string? value) => OnPropertyChanged(nameof(BrandColors));
    partial void OnBrandSecondaryChanged(string? value) => OnPropertyChanged(nameof(BrandColors));

    partial void OnHexInputChanged(string value)
    {
        OnPropertyChanged(nameof(HexValid));
        OnPropertyChanged(nameof(HexError));
    }

    private void Raise()
    {
        foreach (var name in new[] { nameof(CanUndo), nameof(Entitled), nameof(Published), nameof(Dirty), nameof(CanPublish), nameof(Status), nameof(PickerColor), nameof(Themes), nameof(UpgradeUrl), nameof(UpgradeKey), nameof(Entries), nameof(Preview) })
        {
            OnPropertyChanged(name);
        }
    }

    // ---------------------------------------------------------------- loading

    public async Task LoadAsync(bool force = false)
    {
        var channel = _shell.ActiveChannel;
        if (channel == null || !channel.Can("channel.design"))
        {
            _loadedFor = null;
            return;
        }

        if (!force && _loadedFor == channel.Id && Load != DesignLoad.Error) return;
        var generation = ++_generation;
        var switched = _loadedFor != channel.Id;
        _loadedFor = channel.Id;
        if (switched || View == null)
        {
            Load = DesignLoad.Loading;
            View = null;
            Draft = null;
            Sections = null;
            BrandPrimary = null;
            BrandSecondary = null;
            OpenEntry = null;
            Announcement = "";
            ShowPublished = false;
            PublishErrorKey = null;
        }

        try
        {
            var view = await _api.DesignAsync(channel.Id);
            if (generation != _generation) return;
            View = view;
            Draft = view.Draft;
            HexInput = view.Draft.Accent ?? "";
            _etag = view.DraftEtag;
            SaveState = DesignSave.Idle;
            Invalid = null;
            _undo.Clear();
            _lastEdit = null;
            Load = DesignLoad.Ready;
            Raise();
            if (view.Entitled && (switched || Sections == null)) _ = LoadExtrasAsync(channel.Id, generation);
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException)
        {
            if (generation != _generation) return;
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("design load failed: " + e.Message);
            Load = DesignLoad.Error;
        }
    }

    /// <summary>The brand kit's colours and the channel's sections; neither is needed to edit.</summary>
    private async Task LoadExtrasAsync(string channelId, int generation)
    {
        try
        {
            var kit = await _institution.BrandKitAsync(channelId);
            if (generation != _generation) return;
            BrandPrimary = kit.Kit.Primary;
            BrandSecondary = kit.Kit.Secondary;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException)
        {
            // No brand colours offered
        }

        try
        {
            var sections = await _layout.SectionsAsync(channelId, _l.Language);
            if (generation == _generation) Sections = sections;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException)
        {
            if (generation == _generation) Sections = Array.Empty<ChannelSection>();
        }
    }

    // ---------------------------------------------------------------- editing and saving

    /// <summary>A change to the draft: saved after <see cref="SaveDelay"/>; <paramref name="coalesce"/> names a text field.</summary>
    public void Change(Func<ChannelDesign, ChannelDesign> patch, bool undo = true, string? coalesce = null)
    {
        var now = _now();
        var same = coalesce != null && _lastEdit is { } last && last.Key == coalesce && now - last.At < Coalesce;
        _lastEdit = coalesce != null ? (coalesce, now) : null;
        var current = Draft;
        var channel = _loadedFor;
        if (current == null || channel == null) return;
        var next = patch(current);
        if (next.Equals(current)) return;
        if (undo && !same)
        {
            _undo.Add(current);
            if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
        }

        _saveTimer?.Cancel();
        var timer = _saveTimer = new CancellationTokenSource();
        _timerDraft = next;
        _timerChannel = channel;
        PendingSave = true;
        Draft = next;
        _ = SaveLaterAsync(timer);
    }

    private async Task SaveLaterAsync(CancellationTokenSource timer)
    {
        try
        {
            await _delay(SaveDelay, timer.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (timer != _saveTimer || timer.IsCancellationRequested) return;
        FlushTimer();
    }

    /// <summary>The waiting change, saved now.</summary>
    private void FlushTimer()
    {
        _saveTimer?.Cancel();
        _saveTimer = null;
        if (_timerDraft is { } draft && _timerChannel is { } channel)
        {
            _timerDraft = null;
            _timerChannel = null;
            Save(channel, draft);
        }
    }

    private void Save(string channelId, ChannelDesign next)
    {
        PendingSave = true;
        _saving = SaveAfterAsync(_saving, channelId, next, _generation);
    }

    private async Task SaveAfterAsync(Task previous, string channelId, ChannelDesign next, int generation)
    {
        try
        {
            await previous;
        }
        catch (Exception)
        {
            // Its own failure is already shown
        }

        bool Current() => generation == _generation;
        if (Current()) SaveState = DesignSave.Saving;
        try
        {
            var etag = await _api.SaveDraftAsync(channelId, next, Current() ? _etag : null);
            if (!Current()) return;
            _etag = etag;
            Invalid = null;
            SaveState = DesignSave.Saved;
        }
        catch (StudioApiException e) when (Current())
        {
            if (e.Status == 409) SaveState = DesignSave.Conflict;
            else if (e.Status == 400)
            {
                Invalid = e.Field ?? e.Code ?? "";
                SaveState = DesignSave.Failed;
            }
            else if (e.Code == "channel_design_not_in_tier") _ = LoadAsync(true);
            else SaveState = DesignSave.Failed;
        }
        catch (Exception e) when (Current() && e is RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            SaveState = DesignSave.Failed;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException)
        {
            Logger.Warn("design save for an earlier channel failed: " + e.Message);
        }
        finally
        {
            if (Current() && _timerDraft == null) PendingSave = false;
        }
    }

    /// <summary>Waits for the pending save (waiting or running), so Publish sends the draft on screen.</summary>
    public async Task FlushAsync()
    {
        FlushTimer();
        await _saving;
    }

    public void Undo()
    {
        if (_undo.Count == 0 || IsPublishing) return;
        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Change(_ => previous, undo: false);
        HexInput = previous.Accent ?? "";
        OnPropertyChanged(nameof(CanUndo));
    }

    public void SetTheme(string? themeRef) => Change(d => d.With(themeRef: themeRef, setTheme: true));

    public void SetModes(string modes) => Change(d => d.With(modes: modes));

    public void SetFont(string font) => Change(d => d.With(font: font));

    /// <summary>A brand colour or the picker's: applied, and shown in the code field; a drag of the picker is one undo step.</summary>
    public void SetAccent(string? accent, bool dragging = false)
    {
        var value = accent?.ToLowerInvariant();
        Change(d => d.With(accent: value, setAccent: true), coalesce: dragging ? "accent" : null);
        HexInput = value ?? "";
    }

    /// <summary>The code field as typed: applied once it is a whole #rrggbb.</summary>
    public void TypeHex(string text)
    {
        var value = text.Trim();
        HexInput = value;
        if (Hex.IsMatch(value)) Change(d => d.With(accent: value.ToLowerInvariant(), setAccent: true));
    }

    // ---------------------------------------------------------------- publish, restore, history

    private async Task<ChannelDesignJob> FollowJobAsync(string channelId, string jobId)
    {
        for (var i = 0; i < JobPollLimit; i++)
        {
            var job = await _api.JobAsync(channelId, jobId);
            if (job.Status == "succeeded") return job;
            if (job.Status is "failed" or "cancelled") throw new InvalidOperationException(job.Error ?? "failed");
            await _delay(JobPoll, CancellationToken.None);
        }

        throw new TimeoutException("the design job did not finish");
    }

    private async Task RunRestoreAsync(string channelId, int version)
    {
        var job = await _api.RestoreAsync(channelId, version, Guid.NewGuid().ToString());
        await FollowJobAsync(channelId, job.Id);
        await LoadAsync(true);
    }

    public async Task PublishAsync()
    {
        var channel = _loadedFor;
        if (channel == null || Draft == null || IsPublishing) return;
        IsPublishing = true;
        PublishErrorKey = null;
        var before = View?.PublishedVersion;
        try
        {
            await FlushAsync();
            // Nothing saved yet (the default, or the published design as it is): save it first, so the job has a draft
            if (_etag == null && Draft is { } draft)
            {
                Save(channel, draft);
                await _saving;
            }

            if (_etag == null) throw new InvalidOperationException("no_draft");
            var job = await _api.PublishAsync(channel, _etag, Guid.NewGuid().ToString());
            await FollowJobAsync(channel, job.Id);
            await LoadAsync(true);
            OfferUndo(before);
        }
        catch (StudioApiException e) when (e.Status == 409)
        {
            SaveState = DesignSave.Conflict;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException or InvalidOperationException or TimeoutException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("design publish failed: " + e.Message);
            PublishErrorKey = e is StudioApiException { Code: "channel_design_not_in_tier" } ? "studio.design.notInTier" : "studio.design.publishFailed";
        }
        finally
        {
            IsPublishing = false;
        }
    }

    private void OfferUndo(int? before)
    {
        _noteTimer?.Cancel();
        var timer = _noteTimer = new CancellationTokenSource();
        UndoVersion = before;
        UndoFailed = false;
        UndoBusy = false;
        ShowPublished = true;
        _ = HideNoteAsync(timer);
    }

    private async Task HideNoteAsync(CancellationTokenSource timer)
    {
        try
        {
            await _delay(PublishedNoteTime, timer.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (timer == _noteTimer && !UndoBusy) ShowPublished = false;
    }

    public void DismissPublished()
    {
        _noteTimer?.Cancel();
        ShowPublished = false;
    }

    /// <summary>Undo publish: the version that was live before is published again.</summary>
    public async Task UndoPublishAsync()
    {
        if (UndoVersion is not { } version || _loadedFor is not { } channel || UndoBusy) return;
        _noteTimer?.Cancel();
        UndoBusy = true;
        UndoFailed = false;
        try
        {
            await RunRestoreAsync(channel, version);
            ShowPublished = false;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException or InvalidOperationException or TimeoutException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            UndoFailed = true;
        }
        finally
        {
            UndoBusy = false;
        }
    }

    /// <summary>History's Restore, once confirmed: the version is published again as a new one.</summary>
    public async Task RestoreAsync(int version)
    {
        if (_loadedFor is not { } channel || IsPublishing) return;
        if (!await Confirm("studio.design.restoreConfirm", new object[] { version })) return;
        IsPublishing = true;
        PublishErrorKey = null;
        try
        {
            await RunRestoreAsync(channel, version);
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException or TaskCanceledException or InvalidOperationException or TimeoutException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            PublishErrorKey = "studio.design.publishFailed";
        }
        finally
        {
            IsPublishing = false;
        }
    }

    public void OpenUpgrade()
    {
        if (UpgradeUrl is { } url) Open(url);
    }

    // ---------------------------------------------------------------- layout

    /// <summary>The Home tab's entries, top to bottom (the layout, or the sections as they are).</summary>
    public IReadOnlyList<JsonObject> Entries => Draft == null ? Array.Empty<JsonObject>() : PageBlocks.Shown(Draft.Layout, Sections ?? Array.Empty<ChannelSection>());

    public bool LayoutFull => Entries.Count >= PageBlocks.MaxLayout;

    /// <summary>An entry's name: the block's type, or the section's own title.</summary>
    public string EntryName(JsonObject entry)
    {
        if (PageBlocks.BlockOf(entry) is { } block) return _l[PageBlocks.NameKey(PageBlocks.Str(block, "type"))];
        var section = Sections?.FirstOrDefault(s => s.Id == PageBlocks.Str(entry, "sectionId"));
        if (section == null) return _l["studio.design.layoutSection"];
        return SectionRules.ResolveTitle(section.TitleIn(_l.Language), _l["studio.sections.type." + SectionRules.LabelKey(section)]);
    }

    private void Commit(List<JsonObject> next, string? coalesce = null) => Change(d => d.With(layout: next, setLayout: true), coalesce: coalesce);

    public void Move(int from, int to)
    {
        var entries = Entries.ToList();
        if (to < 0 || to >= entries.Count || from < 0 || from >= entries.Count || from == to) return;
        var moved = entries[from];
        entries.RemoveAt(from);
        entries.Insert(to, moved);
        Commit(entries);
        Announcement = _l.Format("studio.design.layoutMoved", EntryName(moved), to + 1, entries.Count);
    }

    public void AddBlock()
    {
        var entries = Entries.ToList();
        if (entries.Count >= PageBlocks.MaxLayout || !PageBlocks.Types.Contains(AddingType)) return;
        var block = PageBlocks.Empty(AddingType, PageBlocks.NewBlockId());
        entries.Add(PageBlocks.BlockEntry(block));
        Commit(entries);
        OpenEntry = PageBlocks.Str(block, "id");
        Announcement = _l.Format("studio.design.layoutAdded", _l[PageBlocks.NameKey(AddingType)]);
    }

    public void Duplicate(int index)
    {
        var entries = Entries.ToList();
        if (index < 0 || index >= entries.Count || PageBlocks.BlockOf(entries[index]) is not { } block || entries.Count >= PageBlocks.MaxLayout) return;
        var copy = (JsonObject)block.DeepClone();
        copy["id"] = PageBlocks.NewBlockId();
        entries.Insert(index + 1, PageBlocks.BlockEntry(copy));
        Commit(entries);
        Announcement = _l.Format("studio.design.layoutAdded", EntryName(entries[index]));
    }

    public void Remove(int index)
    {
        var entries = Entries.ToList();
        if (index < 0 || index >= entries.Count || PageBlocks.BlockOf(entries[index]) == null) return;
        var removed = entries[index];
        entries.RemoveAt(index);
        Commit(entries);
        if (OpenEntry == PageBlocks.EntryId(removed)) OpenEntry = null;
        Announcement = _l.Format("studio.design.layoutRemoved", EntryName(removed));
    }

    /// <summary>A block's fields changed; <paramref name="field"/> names a text field, so typing is one undo step.</summary>
    public void UpdateBlock(int index, JsonObject block, string? field = null)
    {
        var entries = Entries.ToList();
        if (index < 0 || index >= entries.Count || PageBlocks.BlockOf(entries[index]) == null) return;
        entries[index] = PageBlocks.BlockEntry(block);
        Commit(entries, field == null ? null : PageBlocks.Str(block, "id") + ":" + field);
    }

    /// <summary>The block at <paramref name="index"/>, with one field set (a copy; the draft is never changed in place).</summary>
    public JsonObject? EditBlock(int index, Action<JsonObject> edit)
    {
        if (index < 0 || index >= Entries.Count || PageBlocks.BlockOf(Entries[index]) is not { } block) return null;
        var copy = (JsonObject)block.DeepClone();
        edit(copy);
        return copy;
    }

    public void ToggleOpen(string entryId) => OpenEntry = OpenEntry == entryId ? null : entryId;

    // ---------------------------------------------------------------- preview

    /// <summary>The theme the colours are derived against: the chosen one, or the site's.</summary>
    public ChannelDesignTheme? DerivedTheme
    {
        get
        {
            if (Draft == null) return null;
            if (Draft.ThemeRef != null) return Themes.FirstOrDefault(t => t.Ref == Draft.ThemeRef);
            return Themes.FirstOrDefault(t => t.Id == SiteThemeId) ?? Themes.FirstOrDefault(t => t.BuiltIn);
        }
    }

    /// <summary>The preview, or null while an installed theme's package loads (or when it can't be read).</summary>
    public DesignPreview? Preview
    {
        get
        {
            if (Draft == null || DerivedTheme is not { } theme) return null;
            var pkg = PackageOf(theme);
            if (pkg == null) return null;
            var key = theme.Ref + "|" + Draft.Accent + "|" + Draft.Modes;
            if (key == _previewKey && _preview != null) return _preview;
            var colors = ThemeEngine.ResolvedColors(pkg);
            var accent = ThemeEngine.DeriveChannelAccent(pkg, Draft.Accent, Draft.Modes);
            var modes = ThemeEngine.ModesOf(Draft.Modes).Select(mode => new ModePreview(
                mode,
                colors[mode],
                accent.Tokens[mode],
                accent.Checks[mode],
                accent.Clamped.Contains(mode),
                accent.FellBack.Contains(mode))).ToList();
            _preview = new DesignPreview(modes, Draft.ThemeRef == null ? theme.NameIn(_l.Language) : null);
            _previewKey = key;
            return _preview;
        }
    }

    private ThemePackage? PackageOf(ChannelDesignTheme theme)
    {
        if (ThemeEngine.BuiltIn(theme.Id) is { } builtIn) return builtIn;
        if (_installed.TryGetValue(theme.Ref, out var pkg)) return pkg;
        if (theme.Css == null) return null;
        _installed[theme.Ref] = null;
        _ = FetchPackageAsync(theme);
        return null;
    }

    private async Task FetchPackageAsync(ChannelDesignTheme theme)
    {
        try
        {
            var json = await _api.ThemePackageAsync(theme.Css!);
            _installed[theme.Ref] = json == null ? null : ThemePackage.FromThemeJson(json);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _installed[theme.Ref] = null;
        }

        _previewKey = null;
        OnPropertyChanged(nameof(Preview));
    }

    /// <summary>The preview's text font for a choice (null: the theme's own).</summary>
    public string? PreviewFont(string font) => font switch
    {
        "kufi" => _l.Language == "ar" ? "Noto Kufi Arabic, Inter, sans-serif" : "Inter, Noto Kufi Arabic, sans-serif",
        "naskh" => _l.Language == "ar" ? "Amiri, Source Serif 4, serif" : "Source Serif 4, Amiri, serif",
        _ => null,
    };

    /// <summary>A contrast ratio as the preview shows it: one decimal, rounded down.</summary>
    public string Ratio(double ratio) => _l.Decimal1(Math.Floor(ratio * 10) / 10);
}
