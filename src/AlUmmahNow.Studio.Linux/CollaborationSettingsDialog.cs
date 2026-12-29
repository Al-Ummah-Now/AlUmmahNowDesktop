using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// The channel's collaboration settings: who may invite it, whether joined videos show in its Videos, Shorts and Live, and
/// the channels it takes no invitations from. One Save, last.
/// </summary>
public sealed class CollaborationSettingsDialog
{
    private const int Width = 560, MaxHeight = 680;

    private readonly Localizer _l;
    private readonly CollaborationSettingsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Adw.HeaderBar _header = Adw.HeaderBar.New();
    private readonly Gtk.Box _body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _state = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _form = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _refused = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Dictionary<CollaborationAudience, Gtk.CheckButton> _audience = new();
    private readonly Gtk.Switch _tabs = Gtk.Switch.New();
    private readonly Gtk.Label _notice = Ui.Label("");
    private readonly Gtk.Button _save;
    private bool _syncing;

    public CollaborationSettingsDialog(Localizer l, CollaborationSettingsViewModel vm, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _dialog.SetTitle(l["studio.collab.settings.settingsTitle"]);
        _dialog.SetContentWidth(Width);
        _dialog.SetContentHeight(MaxHeight);
        _body.OnMap += (_, _) => Fit();
        _body.SetMarginStart(20);
        _body.SetMarginEnd(20);
        _body.SetMarginTop(12);
        _body.SetMarginBottom(16);

        _form.Append(Ui.Heading(l["studio.collab.settings.whoCanInvite"]));
        Gtk.CheckButton? first = null;
        foreach (var (who, key) in new[]
                 {
                     (CollaborationAudience.Anyone, "anyone"), (CollaborationAudience.Subscribed, "subscribed"), (CollaborationAudience.Nobody, "nobody"),
                 })
        {
            var radio = Gtk.CheckButton.New();
            var words = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            words.Append(Ui.Label(l["studio.collab.settings." + key]));
            words.Append(Ui.Label(l[$"studio.collab.settings.{key}Help"], dim: true));
            radio.SetChild(words);
            Ui.Say(radio, l["studio.collab.settings." + key]);
            if (first == null) first = radio;
            else radio.SetGroup(first);
            radio.OnToggled += (_, _) =>
            {
                if (!_syncing && radio.GetActive()) _vm.WhoCanInvite = who;
            };
            _audience[who] = radio;
            _form.Append(radio);
        }

        _form.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var said = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        said.SetHexpand(true);
        said.Append(Ui.Label(l["studio.collab.settings.showInTabs"]));
        said.Append(Ui.Label(l["studio.collab.settings.showInTabsHelp"], dim: true));
        line.Append(said);
        _tabs.SetValign(Gtk.Align.Center);
        Ui.Say(_tabs, l["studio.collab.settings.showInTabs"]);
        _tabs.OnNotify += (_, e) =>
        {
            if (!_syncing && e.Pspec.GetName() == "active") _vm.ShowInTabs = _tabs.GetActive();
        };
        line.Append(_tabs);
        _form.Append(line);
        _form.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        _form.Append(Ui.Heading(l["studio.collab.settings.refusedChannels"]));
        _form.Append(_refused);

        _body.Append(_state);
        _body.Append(_form);
        _save = Ui.Button(l["studio.edit.save"], () => _ = _vm.SaveAsync(), "suggested-action");
        _form.Append(Ui.PageSave(_save, _notice));

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        scroll.SetChild(_body);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(_header);
        view.SetContent(scroll);
        _dialog.SetChild(view);
        _dialog.OnClosed += (_, _) => Closed?.Invoke(this, EventArgs.Empty);
        _vm.PropertyChanged += (_, e) => Render(e.PropertyName);
        Render(null);
    }

    public event EventHandler? Closed;

    /// <summary>The settings are on screen (CI frames).</summary>
    public bool IsReady => _vm.Phase == CollaboratorsPhase.Ready;

    public void Present(Gtk.Widget parent) => _dialog.Present(parent);

    public Task LoadAsync() => _vm.LoadAsync();

    /// <summary>The card of Settings → General that opens these settings.</summary>
    public static Gtk.Box Card(Localizer l, Action open)
    {
        var card = Ui.Card(12);
        card.Append(Ui.CardTitle(l["studio.collab.settings.settingsTitle"]));
        card.Append(Ui.Label(l["studio.collab.settings.whoCanInvite"], dim: true));
        var button = Ui.Button(l["studio.tab.settings"], open);
        Ui.Say(button, l["studio.collab.settings.settingsTitle"]);
        button.SetHalign(Gtk.Align.Start);
        card.Append(button);
        return card;
    }

    private void Render(string? changed)
    {
        _syncing = true;
        _save.SetSensitive(_vm.CanSave);
        Ui.Status(_notice, _vm.Notice is { } notice ? CollaborationWords.Notice(_l, notice) : null);
        _notice.RemoveCssClass("error");
        if (_vm.Notice?.IsError == true) _notice.AddCssClass("error");
        if (changed == nameof(CollaborationSettingsViewModel.Notice) && _vm.Notice is { } now) AlUmmahNow.Updates.Views.Announcer.Say(_window, CollaborationWords.Notice(_l, now));
        _audience[_vm.WhoCanInvite].SetActive(true);
        if (_tabs.GetActive() != _vm.ShowInTabs) _tabs.SetActive(_vm.ShowInTabs);
        if (changed is null or nameof(CollaborationSettingsViewModel.Phase)) RenderState();
        if (changed is null or nameof(CollaborationSettingsViewModel.Refused) or nameof(CollaborationSettingsViewModel.HasMore)) RenderRefused();
        _syncing = false;
        Fit();
    }

    /// <summary>As tall as the settings, so that Save ends the dialog; a long list of channels scrolls.</summary>
    private void Fit()
    {
        if (_vm.Phase != CollaboratorsPhase.Ready || !_body.GetMapped()) return;
        _body.Measure(Gtk.Orientation.Vertical, Width, out _, out var settings, out _, out _);
        _header.Measure(Gtk.Orientation.Vertical, -1, out _, out var top, out _, out _);
        _dialog.SetContentHeight(Math.Min(settings + top, MaxHeight));
    }

    private void RenderState()
    {
        _form.SetVisible(_vm.Phase == CollaboratorsPhase.Ready);
        Ui.Clear(_state);
        _state.SetVisible(_vm.Phase != CollaboratorsPhase.Ready);
        if (_vm.Phase == CollaboratorsPhase.Loading) _state.Append(Ui.Label(_l["studio.edit.loading"], dim: true));
        if (_vm.Phase != CollaboratorsPhase.Failed) return;
        _state.Append(Ui.Label(_l["studio.collab.loadFailed"]));
        var again = Ui.Button(_l["studio.shell.retry"], () => _ = _vm.LoadAsync());
        again.SetHalign(Gtk.Align.Start);
        _state.Append(again);
    }

    private void RenderRefused()
    {
        Ui.Clear(_refused);
        if (_vm.Refused.Count == 0) _refused.Append(Ui.Label(_l["studio.collab.settings.noRefused"], dim: true));
        foreach (var channel in _vm.Refused)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.Append(CollaboratorsField.Identity(_l, channel));
            if (_vm.IsAllowed(channel.Id))
            {
                var allowed = Ui.Label(_l["studio.collab.settings.allowed"], dim: true);
                allowed.SetWrap(false);
                row.Append(allowed);
            }
            else
            {
                var allow = Ui.Button(_l["studio.collab.settings.allowAgain"], () => _vm.Allow(channel.Id));
                allow.SetValign(Gtk.Align.Center);
                allow.SetSensitive(_vm.CanAllow);
                Ui.Say(allow, _l.Join(_l["studio.collab.settings.allowAgain"], Localizer.Isolate(CollaborationWords.Name(_l, channel))));
                row.Append(allow);
            }

            _refused.Append(row);
        }

        if (!_vm.HasMore) return;
        var more = Ui.Button(_l["studio.collab.loadMore"], () => _ = _vm.LoadMoreAsync());
        more.SetHalign(Gtk.Align.Start);
        _refused.Append(more);
    }
}
