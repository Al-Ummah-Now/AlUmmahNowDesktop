using System.Collections.ObjectModel;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Customization;

public enum LayoutLoad { Loading, Ready, Error }

/// <summary>Customization → Layout (web LayoutTab, spec §4.9): the channel page's sections, or its tabs, and a link to preview it.</summary>
public sealed partial class LayoutViewModel : ObservableObject
{
    private readonly StudioShellViewModel _shell;
    private readonly string _shortLinkHost;
    private readonly Func<string> _language;

    public LayoutViewModel(StudioShellViewModel shell, IStudioLayoutApi api, string shortLinkHost, Func<string> language,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _shortLinkHost = shortLinkHost;
        _language = language;
        Sections = new SectionsViewModel(shell, api, language, delay);
        Tabs = new TabsViewModel(shell, api, delay);
        shell.ChannelChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(PreviewUrl));
            if (IsShown) _ = LoadAsync();
        };
    }

    /// <summary>Layout is the section on screen: it loads now, and again for another channel.</summary>
    [ObservableProperty]
    private bool _isShown;

    partial void OnIsShownChanged(bool value)
    {
        if (value) _ = LoadAsync();
    }

    public SectionsViewModel Sections { get; }
    public TabsViewModel Tabs { get; }

    /// <summary>sections or tabs (the web's ?view=).</summary>
    [ObservableProperty]
    private string _view = "sections";

    public bool ShowsTabs => View == "tabs";

    partial void OnViewChanged(string value)
    {
        OnPropertyChanged(nameof(ShowsTabs));
        if (IsShown) _ = LoadAsync();
    }

    /// <summary>The channel page, by its @handle when it has one.</summary>
    public string? PreviewUrl => _shell.ActiveChannel is not { } channel ? null
        : ShortLinks.Channel(channel.Id, channel.Handle, _shortLinkHost, _language());

    /// <summary>The view on screen, once per channel.</summary>
    public Task LoadAsync(bool force = false) => ShowsTabs ? Tabs.LoadAsync(force) : Sections.LoadAsync(force);
}

/// <summary>
/// Layout → Sections (web SectionsView): add, edit, delete and reorder the channel page's sections. Changes to the
/// order are published together; the spotlight always stays first.
/// </summary>
public sealed partial class SectionsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("layout");

    /// <summary>A success note shows this long.</summary>
    public static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(3);

    private readonly StudioShellViewModel _shell;
    private readonly IStudioLayoutApi _api;
    private readonly Func<string> _language;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<TimeSpan, CancellationToken, Task>? _pickerDelay;
    private string? _loadedFor;
    private CancellationTokenSource? _note;

    public SectionsViewModel(StudioShellViewModel shell, IStudioLayoutApi api, Func<string> language, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _language = language;
        _delay = delay ?? Task.Delay;
        _pickerDelay = delay;
        Sections.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanAdd));
            OnPropertyChanged(nameof(MaxReached));
        };
    }

    public ObservableCollection<ChannelSection> Sections { get; } = new();

    [ObservableProperty]
    private LayoutLoad _load = LayoutLoad.Loading;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private bool _isPublishing;

    /// <summary>created, updated, deleted or published: a short note.</summary>
    [ObservableProperty]
    private string? _noteKey;

    /// <summary>A delete or publish that failed.</summary>
    [ObservableProperty]
    private string? _errorKey;

    /// <summary>Asks before a section is deleted (key, args).</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    public bool CanAdd => Sections.Count < SectionRules.MaxSections;
    public bool MaxReached => !CanAdd;

    /// <summary>Only the channel's owner may show their subscriptions or likes.</summary>
    public bool CanGrantConsent => _shell.ActiveChannel?.Role == ChannelRole.Owner;

    public async Task LoadAsync(bool force = false)
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("channel.edit")) return;
        if (!force && _loadedFor == channel.Id && Load != LayoutLoad.Error) return;
        _loadedFor = channel.Id;
        Load = LayoutLoad.Loading;
        ErrorKey = null;
        HasChanges = false;
        try
        {
            var list = await _api.SectionsAsync(channel.Id, _language());
            if (_shell.ActiveChannel?.Id != channel.Id) return;
            Sections.Clear();
            // In the published order, the spotlight first
            foreach (var s in list.OrderBy(s => SectionRules.IsPinned(s) ? 0 : 1).ThenBy(s => s.Position)) Sections.Add(s);
            Load = LayoutLoad.Ready;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("sections not loaded", e);
            if (_shell.ActiveChannel?.Id == channel.Id) Load = LayoutLoad.Error;
        }
    }

    public Task RetryAsync() => LoadAsync(force: true);

    /// <summary>Whether the section at <paramref name="index"/> can move by <paramref name="delta"/> (never above or as the spotlight).</summary>
    public bool CanMove(int index, int delta)
    {
        var to = index + delta;
        if (index < 0 || index >= Sections.Count || to < 0 || to >= Sections.Count) return false;
        return !SectionRules.IsPinned(Sections[index]) && !SectionRules.IsPinned(Sections[to]);
    }

    /// <summary>Moves a section up or down; the new order is published with Publish.</summary>
    public void Move(int index, int delta)
    {
        if (!CanMove(index, delta)) return;
        Sections.Move(index, index + delta);
        HasChanges = true;
    }

    public async Task PublishAsync()
    {
        if (!HasChanges || IsPublishing || _shell.ActiveChannel is not { } channel) return;
        IsPublishing = true;
        ErrorKey = null;
        try
        {
            await _api.ReorderSectionsAsync(channel.Id, Sections.Select(s => s.Id).ToList());
            HasChanges = false;
            Note("studio.sections.published");
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("sections not published", e);
            ErrorKey = "studio.sections.publishFailed";
        }
        finally
        {
            IsPublishing = false;
        }
    }

    public async Task DeleteAsync(ChannelSection section)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        if (!await Confirm("studio.sections.confirmDelete", Array.Empty<object>())) return;
        ErrorKey = null;
        try
        {
            await _api.DeleteSectionAsync(channel.Id, section.Id);
            Sections.Remove(section);
            Note("studio.sections.deleted");
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("section not deleted", e);
            ErrorKey = "studio.sections.deleteFailed";
        }
    }

    /// <summary>Add section's cards by group, each open or already on the channel.</summary>
    public IReadOnlyList<(string Group, IReadOnlyList<SectionChoice> Choices)> Choices() => SectionRules.Groups
        .Select(g => (g.Id, (IReadOnlyList<SectionChoice>)SectionRules.Cards(g.Types.Where(IsOffered).ToList()).Select(c => SectionRules.Availability(c, Sections)).ToList()))
        .ToList();

    /// <summary>A section of joined videos cannot be added while collaborations are off.</summary>
    private bool IsOffered(string type) => type != ChannelSectionTypes.Collaborations || _shell.Features.IsOn(UserFeatures.Collaborations);

    public SectionFormViewModel? NewForm(SectionChoice choice) => _shell.ActiveChannel is { } channel && choice.Available
        ? new SectionFormViewModel(_api, channel.Id, _language, choice.Preset, null, CanGrantConsent, _pickerDelay)
        : null;

    public SectionFormViewModel? EditForm(ChannelSection section) => _shell.ActiveChannel is { } channel
        ? new SectionFormViewModel(_api, channel.Id, _language, new SectionCard(section.Type, section.Sort, section.LiveFilter), section, CanGrantConsent, _pickerDelay)
        : null;

    /// <summary>Creates or saves the form's section; false (with the form's error set) when it wasn't.</summary>
    public async Task<bool> SubmitAsync(SectionFormViewModel form)
    {
        if (form.IsSaving || !form.Validate() || _shell.ActiveChannel is not { } channel) return false;
        form.IsSaving = true;
        form.ServerErrorKey = null;
        try
        {
            var input = form.Build();
            if (form.IsEdit) await _api.UpdateSectionAsync(channel.Id, form.SectionId!, input, _language());
            else await _api.CreateSectionAsync(channel.Id, input, _language());
            // The populated list again, so content, hints and badges match the server
            await RefreshAsync(channel.Id);
            Note(form.IsEdit ? "studio.sections.updated" : "studio.sections.created");
            return true;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("section not saved", e);
            form.ServerErrorKey = e is StudioApiException api ? SectionRules.ErrorKey(api) : "studio.sections.error.generic";
            return false;
        }
        finally
        {
            form.IsSaving = false;
        }
    }

    private async Task RefreshAsync(string channelId)
    {
        try
        {
            var list = await _api.SectionsAsync(channelId, _language());
            if (_shell.ActiveChannel?.Id != channelId) return;
            // An order not yet published stays as it was moved; new sections join at the end
            var order = Sections.Select(s => s.Id).ToList();
            Sections.Clear();
            foreach (var s in list.OrderBy(s => SectionRules.IsPinned(s) ? 0 : 1)
                         .ThenBy(s => order.IndexOf(s.Id) is var i && i >= 0 ? i : int.MaxValue)
                         .ThenBy(s => s.Position))
            {
                Sections.Add(s);
            }
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("sections not refreshed", e);
        }
    }

    private void Note(string key)
    {
        _note?.Cancel();
        var cts = _note = new CancellationTokenSource();
        NoteKey = key;
        _ = ClearAsync(cts);
    }

    private async Task ClearAsync(CancellationTokenSource cts)
    {
        try
        {
            await _delay(NoteTime, cts.Token);
            if (!cts.IsCancellationRequested) NoteKey = null;
        }
        catch (OperationCanceledException)
        {
            // a newer note
        }
    }
}

/// <summary>Layout → Tabs (web TabManagement): show, hide and order the channel page's tabs, and choose the one it opens on.</summary>
public sealed partial class TabsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("layout");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioLayoutApi _api;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private string? _loadedFor;
    private CancellationTokenSource? _note;

    public TabsViewModel(StudioShellViewModel shell, IStudioLayoutApi api, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _delay = delay ?? Task.Delay;
    }

    public ObservableCollection<ChannelTab> Tabs { get; } = new();

    [ObservableProperty]
    private LayoutLoad _load = LayoutLoad.Loading;

    [ObservableProperty]
    private string _defaultTab = "home";

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private bool _isSaving;

    /// <summary>A note: saved, or why a tab can't be hidden or saving failed.</summary>
    [ObservableProperty]
    private string? _noteKey;

    [ObservableProperty]
    private bool _noteIsError;

    public async Task LoadAsync(bool force = false)
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("channel.edit")) return;
        if (!force && _loadedFor == channel.Id && Load != LayoutLoad.Error) return;
        _loadedFor = channel.Id;
        Load = LayoutLoad.Loading;
        try
        {
            var config = await _api.TabsAsync(channel.Id);
            if (_shell.ActiveChannel?.Id != channel.Id) return;
            Apply(config);
            Load = LayoutLoad.Ready;
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("tabs not loaded", e);
            if (_shell.ActiveChannel?.Id == channel.Id) Load = LayoutLoad.Error;
        }
    }

    public Task RetryAsync() => LoadAsync(force: true);

    private void Apply(ChannelTabConfig config)
    {
        Tabs.Clear();
        foreach (var tab in config.Tabs) Tabs.Add(tab);
        DefaultTab = config.DefaultTab;
        HasChanges = false;
    }

    private ChannelTab? Find(string id) => Tabs.FirstOrDefault(t => t.Id == id);

    /// <summary>The default tab, the last one shown, and any while the default is hidden, stay shown.</summary>
    public bool CanHide(string id)
    {
        if (id == DefaultTab) return false;
        if (Find(DefaultTab) is { Visible: false }) return false;
        return !(Find(id) is { Visible: true } && Tabs.Count(t => t.Visible) <= 1);
    }

    public bool CanMove(int index, int delta) => index >= 0 && index < Tabs.Count && index + delta >= 0 && index + delta < Tabs.Count;

    public void Move(int index, int delta)
    {
        if (!CanMove(index, delta)) return;
        Tabs.Move(index, index + delta);
        HasChanges = true;
    }

    public void ToggleVisibility(string id)
    {
        if (Find(id) is not { } tab) return;
        if (tab.Visible && id == DefaultTab)
        {
            Note("studio.tabs.cannotHideDefault", error: true);
            return;
        }

        if (tab.Visible && Find(DefaultTab) is { Visible: false })
        {
            Note("studio.tabs.defaultMustBeVisible", error: true);
            return;
        }

        if (tab.Visible && !CanHide(id))
        {
            Note("studio.tabs.cannotHideLast", error: true);
            return;
        }

        Tabs[Tabs.IndexOf(tab)] = tab.With(visible: !tab.Visible);
        HasChanges = true;
    }

    public void SetDefault(string id)
    {
        if (Find(id) is not { Visible: true } || id == DefaultTab) return;
        DefaultTab = id;
        HasChanges = true;
    }

    public async Task SaveAsync()
    {
        if (!HasChanges || IsSaving || _shell.ActiveChannel is not { } channel) return;
        IsSaving = true;
        NoteKey = null;
        try
        {
            var saved = await _api.SaveTabsAsync(channel.Id, DefaultTab, Tabs.ToList());
            if (saved.Tabs.Count > 0) Apply(saved);
            HasChanges = false;
            Note("studio.tabs.saved", error: false);
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (e is AuthRequiredException) _shell.ReportAuthRequired();
            Logger.Warn("tabs not saved", e);
            Note("studio.tabs.saveFailed", error: true, stays: true);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void Note(string key, bool error, bool stays = false)
    {
        _note?.Cancel();
        NoteKey = key;
        NoteIsError = error;
        if (stays) return;
        var cts = _note = new CancellationTokenSource();
        _ = ClearAsync(cts);
    }

    private async Task ClearAsync(CancellationTokenSource cts)
    {
        try
        {
            await _delay(SectionsViewModel.NoteTime, cts.Token);
            if (!cts.IsCancellationRequested) NoteKey = null;
        }
        catch (OperationCanceledException)
        {
            // a newer note
        }
    }
}
