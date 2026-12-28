using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Captions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>Every language of the video: what viewers see now, then its versions and what can be done with each.</summary>
internal sealed class CaptionVersionsView
{
    private readonly Localizer _l;
    private readonly CaptionsViewModel _vm;
    private readonly Func<string, string, string, Task<string?>> _pickSave;
    private readonly Dictionary<string, (Button Button, MenuFlyout Menu)> _menus = new(StringComparer.Ordinal);

    /// <param name="pickSave">Asks where to save: the suggested name, the file type's label and its extension.</param>
    public CaptionVersionsView(Localizer l, CaptionsViewModel vm, Func<string, string, string, Task<string?>> pickSave)
    {
        _l = l;
        _vm = vm;
        _pickSave = pickSave;
    }

    public StackPanel Root { get; } = new() { Spacing = 12 };

    /// <summary>Opens a version's menu (CI frames); false while it is not on screen.</summary>
    public bool OpenMenu(CaptionVersion version)
    {
        if (!_menus.TryGetValue(version.Id, out var menu)) return false;
        menu.Menu.ShowAt(menu.Button);
        return true;
    }

    public void Render()
    {
        Root.Children.Clear();
        _menus.Clear();
        foreach (var claim in _vm.List?.Claims ?? Array.Empty<CaptionClaim>())
        {
            var name = CaptionsViewModel.LanguageName(_l, claim.Language);
            Root.Children.Add(claim.Status == CaptionClaimStatus.Failed
                ? CaptionTranslateView.Error(_l.Format("studio.captions.claimFailed", name))
                : Ui.Text(_l.Format("studio.captions.claimQueued", name), dim: true));
        }

        var groups = _vm.Groups;
        if (groups.Count == 0 && _vm.List != null) Root.Children.Add(Ui.Text(_l["studio.captions.noVersions"], dim: true));
        foreach (var group in groups) Root.Children.Add(Language(group));
    }

    private StackPanel Language(CaptionLanguageGroup group)
    {
        var card = Ui.Card(10);
        var name = CaptionsViewModel.LanguageName(_l, group.Language);
        var head = new StackPanel { Spacing = 2 };
        var title = CaptionTranslateView.Title(name);
        title.FontSize = 18;
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        head.Children.Add(title);
        head.Children.Add(Ui.Text(CaptionWords.ViewersSee(_l, group), dim: group.Published == null));
        card.Children.Add(head);
        var all = _vm.IsExpanded(group.Language);
        foreach (var version in all ? group.Versions : group.Shortlist)
        {
            card.Children.Add(new Border { Height = 1, Background = Ui.Brush("DividerStrokeColorDefaultBrush") });
            card.Children.Add(Row(version));
        }

        if (group.HasMore)
        {
            var count = _l.Number(group.Versions.Count);
            card.Children.Add(Ui.Button(all ? _l["studio.captions.showFewer"] : _l.Format("studio.captions.showAll", count), () => _vm.ToggleExpanded(group.Language),
                name: all ? _l.Format("studio.captions.showFewerOf", name) : _l.Format("studio.captions.showAllOf", name, count), id: "CaptionsShowAll-" + group.Language));
        }

        return card;
    }

    private Grid Row(CaptionVersion version)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var facts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Row();
        title.Children.Add(CaptionTranslateView.Title(CaptionWords.Title(_l, version)));
        if (CaptionWords.Badge(version) is { } badge) title.Children.Add(Ui.Pill(_l[badge.Key], badge.Tone));
        facts.Children.Add(title);
        foreach (var line in new[] { CaptionWords.Made(_l, version), CaptionWords.Source(_l, version), CaptionWords.Author(_l, version) })
        {
            if (!string.IsNullOrEmpty(line)) facts.Children.Add(Ui.Text(line, dim: true));
        }

        var job = _vm.JobOf(version);
        switch (version.State)
        {
            case CaptionVersionState.InProgress:
                facts.Children.Add(Ui.Text(CaptionWords.Step(_l, job)));
                if (job?.Fraction is { } done)
                {
                    var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = done, Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
                    AutomationProperties.SetName(bar, CaptionWords.TitleWithLanguage(_l, version));
                    facts.Children.Add(bar);
                }

                break;
            case CaptionVersionState.Failed:
                facts.Children.Add(CaptionTranslateView.Error(_l[CaptionWords.FailedKey(version, job)]));
                break;
            default:
                facts.Children.Add(Ui.Text(CaptionWords.Contents(_l, version), dim: true));
                break;
        }

        row.Children.Add(facts);
        var actions = Ui.Row();
        actions.VerticalAlignment = VerticalAlignment.Center;
        Actions(actions, version, job);
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);
        return row;
    }

    /// <summary>"ar-3": the same in every test run, whatever the id.</summary>
    private static string Tag(CaptionVersion version) => version.Language + "-" + version.Number;

    private void Actions(StackPanel actions, CaptionVersion version, CaptionJob? job)
    {
        void Add(string key, Func<Task> run, bool accent = false, bool can = true)
        {
            var button = Ui.Button(_l[key], run, accent, _l.Format(key + "Of", CaptionWords.TitleWithLanguage(_l, version)), "CaptionVersion" + key[(key.LastIndexOf('.') + 1)..] + "-" + Tag(version));
            button.IsEnabled = can && !_vm.Busy;
            actions.Children.Add(button);
        }

        switch (version.State)
        {
            case CaptionVersionState.InProgress:
                if (job != null && CaptionsViewModel.CanCancel(job)) Add("studio.captions.cancelRun", () => _vm.CancelJobAsync(job));
                return;
            case CaptionVersionState.Failed:
                if (_vm.CanRetry(version)) Add("studio.captions.retry", () => _vm.RetryAsync(version));
                break;
            default:
                Add("studio.captions.open", () => _vm.OpenAsync(version));
                if (!version.Published || version.EditedSincePublishing) Add("studio.captions.publish", () => _vm.PublishAsync(version), accent: true, can: version.CueCount > 0);
                else if (!version.IsDraft) Add("studio.captions.unpublish", () => _vm.UnpublishAsync(version));
                break;
        }

        actions.Children.Add(More(version));
    }

    private Button More(CaptionVersion version)
    {
        // Into the page from the button's outer edge: WinUI does not mirror the edge in Arabic
        var menu = new MenuFlyout { Placement = _l.IsRtl ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Add(string text, Action run, bool danger = false, bool can = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = can };
            if (danger) item.Foreground = LanternGlass.Res("StudioDangerBrush");
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        if (version.State == CaptionVersionState.Ready)
        {
            if (version.EditedSincePublishing && !version.IsDraft) Add(_l["studio.captions.unpublish"], () => Ui.Observe(_vm.UnpublishAsync(version), "UnpublishAsync"));
            if (_vm.CanTranslate && CaptionTranslateForm.CanBeSource(version)) Add(_l["studio.captions.translateFrom"], () => _vm.Translate.Open(version));
            foreach (var format in new[] { CaptionFormat.Vtt, CaptionFormat.Srt })
                Add(_l.Format("studio.captions.download", format.ToString().ToUpperInvariant()), () => Ui.Observe(SaveFileAsync(version, format), "SaveFileAsync"));
        }

        if (!version.IsDraft) Add(_l["studio.captions.copyId"], () => _vm.Copied(Ui.Copy(version.Id)));
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        // The one viewers see is unpublished or replaced first
        var canDelete = CaptionsViewModel.CanDelete(version);
        Add(_l[canDelete ? "studio.captions.delete" : "studio.captions.deleteBlocked"], () => Ui.Observe(_vm.DeleteAsync(version, _l), "DeleteAsync"), danger: canDelete, can: canDelete);

        var more = new Button { Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, Flyout = menu, IsEnabled = !_vm.Busy };
        var name = _l.Format("studio.captions.moreOf", CaptionWords.TitleWithLanguage(_l, version));
        AutomationProperties.SetName(more, name);
        AutomationProperties.SetAutomationId(more, "CaptionVersionmore-" + Tag(version));
        ToolTipService.SetToolTip(more, name);
        _menus[version.Id] = (more, menu);
        return more;
    }

    private Task SaveFileAsync(CaptionVersion version, CaptionFormat format) =>
        _vm.DownloadAsync(version, format, () => _pickSave(CaptionWords.FileName(version), format.ToString().ToUpperInvariant(), CaptionWords.Extension(format)));
}
