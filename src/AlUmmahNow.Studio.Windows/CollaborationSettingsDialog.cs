using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The channel's collaboration settings: who may invite it, whether joined videos show in its Videos, Shorts and Live, and
/// the channels it takes no invitations from. One Save, last.
/// </summary>
internal sealed class CollaborationSettingsDialog
{
    private readonly Localizer _l;
    private readonly CollaborationSettingsViewModel _vm;
    private readonly ContentDialog _dialog;
    private readonly StackPanel _state = new() { Spacing = 8 };
    private readonly StackPanel _form = new() { Spacing = 12 };
    private readonly StackPanel _refused = new() { Spacing = 8 };
    private readonly Dictionary<CollaborationAudience, RadioButton> _audience = new();
    private readonly ToggleSwitch _tabs;
    private readonly TextBlock _notice = Ui.Text("");
    private readonly Button _save;
    private bool _syncing;

    public CollaborationSettingsDialog(Localizer l, CollaborationSettingsViewModel vm)
    {
        _l = l;
        _vm = vm;
        var body = new StackPanel { Spacing = 12, Width = 500 };
        body.Children.Add(_state);
        body.Children.Add(_form);

        _form.Children.Add(Ui.Heading(l["studio.collab.settings.whoCanInvite"]));
        foreach (var (who, key) in new[]
                 {
                     (CollaborationAudience.Anyone, "anyone"), (CollaborationAudience.Subscribed, "subscribed"), (CollaborationAudience.Nobody, "nobody"),
                 })
        {
            var words = new StackPanel();
            words.Children.Add(Ui.Text(l["studio.collab.settings." + key]));
            words.Children.Add(Ui.Text(l[$"studio.collab.settings.{key}Help"], dim: true));
            var radio = new RadioButton { Content = words, GroupName = "CollaborationAudience" };
            AutomationProperties.SetName(radio, l["studio.collab.settings." + key]);
            AutomationProperties.SetHelpText(radio, l[$"studio.collab.settings.{key}Help"]);
            AutomationProperties.SetAutomationId(radio, "CollaborationAudience-" + key);
            radio.Checked += (_, _) =>
            {
                if (!_syncing) _vm.WhoCanInvite = who;
            };
            _audience[who] = radio;
            _form.Children.Add(radio);
        }

        _form.Children.Add(Line());
        var tabs = CollaboratorsField.Columns(12, 1, 0);
        var said = new StackPanel { Spacing = 2 };
        said.Children.Add(Ui.Text(l["studio.collab.settings.showInTabs"]));
        said.Children.Add(Ui.Text(l["studio.collab.settings.showInTabsHelp"], dim: true));
        tabs.Children.Add(said);
        _tabs = new ToggleSwitch { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }.Labelled(k => l[k]);
        AutomationProperties.SetName(_tabs, l["studio.collab.settings.showInTabs"]);
        AutomationProperties.SetAutomationId(_tabs, "CollaborationShowInTabs");
        _tabs.Toggled += (_, _) =>
        {
            if (!_syncing) _vm.ShowInTabs = _tabs.IsOn;
        };
        CollaboratorsField.Put(tabs, _tabs, 1);
        _form.Children.Add(tabs);
        _form.Children.Add(Line());
        _form.Children.Add(Ui.Heading(l["studio.collab.settings.refusedChannels"]));
        _form.Children.Add(_refused);

        _save = Ui.Button(l["studio.edit.save"], () => _vm.SaveAsync(), accent: true, id: "CollaborationSettingsSave");
        var close = Ui.Button(l["common.close"], Close, id: "CollaborationSettingsClose");
        _form.Children.Add(Ui.PageSave(_save, _notice, close));
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_notice, "CollaborationSettingsNotice");

        // No buttons of the dialog's own: Save ends what is on screen, with Close beside it
        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = l["studio.collab.settings.settingsTitle"],
            Content = ScrollRoom.Dialog(body, 640),
        }, destructive: false);
        _dialog.Resources["ContentDialogMaxWidth"] = 600.0;
        _dialog.Resources["ContentDialogMaxHeight"] = 860.0;
        _vm.PropertyChanged += (_, e) => Render(e.PropertyName);
        Render(null);
    }

    private static Border Line() => new() { Height = 1, Background = LanternGlass.Res("StudioEdgeBrush") };

    /// <summary>The settings are on screen (CI frames).</summary>
    public bool IsReady => _vm.Phase == CollaboratorsPhase.Ready;

    public Task ShowAsync(XamlRoot root) => DialogAvailability.ShowAsync(_dialog, root);

    public Task LoadAsync() => _vm.LoadAsync();

    private void Close() => _dialog.Hide();

    /// <summary>What Settings → General says about these settings, and the button that opens them.</summary>
    public static StackPanel Card(Localizer l, Func<Task> open)
    {
        var card = new StackPanel { Spacing = 12 };
        card.Children.Add(Ui.Text(l["studio.collab.settings.whoCanInvite"], dim: true));
        card.Children.Add(Ui.Button(l["studio.tab.settings"], open, name: l["studio.collab.settings.settingsTitle"], id: "GeneralCollaborationsOpen"));
        return card;
    }

    private void Render(string? changed)
    {
        _syncing = true;
        _save.IsEnabled = _vm.CanSave;
        Ui.Status(_notice, _vm.Notice is { } notice ? CollaborationWords.Notice(_l, notice) : null);
        _notice.Foreground = LanternGlass.Res(_vm.Notice?.IsError == true ? "StudioDangerBrush" : "StudioTextBrush");
        _audience[_vm.WhoCanInvite].IsChecked = true;
        if (_tabs.IsOn != _vm.ShowInTabs) _tabs.IsOn = _vm.ShowInTabs;
        if (changed is null or nameof(CollaborationSettingsViewModel.Phase)) RenderState();
        if (changed is null or nameof(CollaborationSettingsViewModel.Refused) or nameof(CollaborationSettingsViewModel.HasMore)) RenderRefused();
        _syncing = false;
    }

    private void RenderState()
    {
        _form.Visibility = _vm.Phase == CollaboratorsPhase.Ready ? Visibility.Visible : Visibility.Collapsed;
        _state.Children.Clear();
        _state.Visibility = _vm.Phase == CollaboratorsPhase.Ready ? Visibility.Collapsed : Visibility.Visible;
        if (_vm.Phase == CollaboratorsPhase.Loading) _state.Children.Add(Ui.Text(_l["studio.edit.loading"], dim: true));
        if (_vm.Phase != CollaboratorsPhase.Failed) return;
        _state.Children.Add(Ui.Text(_l["studio.collab.loadFailed"]));
        var row = Ui.Row();
        row.Children.Add(Ui.Button(_l["studio.shell.retry"], () => _vm.LoadAsync(), id: "CollaborationSettingsRetry"));
        row.Children.Add(Ui.Button(_l["common.close"], Close));
        _state.Children.Add(row);
    }

    private void RenderRefused()
    {
        _refused.Children.Clear();
        if (_vm.Refused.Count == 0) _refused.Children.Add(Ui.Text(_l["studio.collab.settings.noRefused"], dim: true));
        foreach (var channel in _vm.Refused)
        {
            var row = CollaboratorsField.Columns(12, 1, 0);
            row.Children.Add(CollaboratorsField.Identity(_l, channel));
            FrameworkElement end;
            if (_vm.IsAllowed(channel.Id)) end = Ui.Text(_l["studio.collab.settings.allowed"], dim: true);
            else
            {
                var allow = Ui.Button(_l["studio.collab.settings.allowAgain"], () => _vm.Allow(channel.Id),
                    name: _l.Join(_l["studio.collab.settings.allowAgain"], Localizer.Isolate(CollaborationWords.Name(_l, channel))), id: "CollaborationAllow-" + channel.Id);
                allow.IsEnabled = _vm.CanAllow;
                end = allow;
            }

            end.VerticalAlignment = VerticalAlignment.Center;
            CollaboratorsField.Put(row, end, 1);
            _refused.Children.Add(row);
        }

        if (_vm.HasMore) _refused.Children.Add(Ui.Button(_l["studio.collab.loadMore"], () => _vm.LoadMoreAsync(), id: "CollaborationSettingsMore"));
    }
}
