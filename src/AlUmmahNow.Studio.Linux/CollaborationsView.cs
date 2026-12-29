using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Videos → Collaborations, as web Studio's: the invitations waiting for this channel, each with its preview, and the
/// videos it joined.
/// </summary>
public sealed class CollaborationsView
{
    private const int PictureWidth = 240, PictureHeight = 135, CardWidth = 900, Side = 24;

    private readonly Localizer _l;
    private readonly CollaborationsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly string _webHost;
    private readonly Action<string> _open;
    private readonly Func<DateTimeOffset> _now;
    private readonly Gtk.ScrolledWindow _scroll = Gtk.ScrolledWindow.New();
    private readonly Gtk.ToggleButton _invitations = Gtk.ToggleButton.New();
    private readonly Gtk.ToggleButton _joined = Gtk.ToggleButton.New();
    private readonly Gtk.Label _waiting = Count();
    private readonly Gtk.Button _settings;
    private readonly Gtk.Label _notice = Ui.Label("");
    private readonly Gtk.Label _help;
    private readonly Gtk.Box _rows = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private bool _pending;
    private bool _syncing;
    private CollaborationNotice? _said;

    /// <summary>Opens the analytics of a joined video, whose channel shares them.</summary>
    public Action<Collaboration> OpenAnalytics { get; init; } = _ => { };

    /// <summary>The channel has an Analytics page to open them on.</summary>
    public Func<bool> AnalyticsExist { get; init; } = () => false;

    /// <param name="open">Opens a page of the website.</param>
    public CollaborationsView(Localizer l, CollaborationsViewModel vm, Gtk.Window window, string webHost, Action<string> open, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _webHost = webHost;
        _open = open;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        var page = Ui.Page(12);
        page.SetMarginStart(Side);
        page.SetMarginEnd(Side);
        _scroll.SetChild(page);
        _scroll.SetVexpand(true);
        // Every card as wide as the others, at the reading side: a clamp would put them in the middle
        _rows.AddTickCallback((_, _) =>
        {
            var room = Math.Max(0, _scroll.GetWidth() - 2 * Side - CardWidth);
            if (_rows.GetMarginEnd() != room) _rows.SetMarginEnd(room);
            return true;
        });

        var pills = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var words = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        words.Append(Gtk.Label.New(l["studio.collab.invitations"]));
        words.Append(_waiting);
        _invitations.SetChild(words);
        _joined.SetLabel(l["studio.collab.joined"]);
        _joined.SetGroup(_invitations);
        foreach (var (pill, joined) in new[] { (_invitations, false), (_joined, true) })
        {
            pill.AddCssClass("secondary");
            pill.AddCssClass("choice");
            pill.OnToggled += (_, _) =>
            {
                if (!_syncing && pill.GetActive()) _ = _vm.ShowAsync(joined);
            };
            pills.Append(pill);
        }

        _settings = Ui.QuietButton(l["studio.tab.settings"], () => _ = OpenSettingsAsync());
        Ui.Named(_settings, l["studio.collab.settings.settingsTitle"]);
        pills.Append(_settings);
        page.Append(pills);
        page.Append(_notice);
        _help = Ui.Label(l["studio.collab.invitationsHelp"], dim: true);
        page.Append(_help);
        page.Append(_rows);
        _vm.PropertyChanged += (_, _) => Redraw();
        Render();
    }

    public Gtk.Widget Root => _scroll;
    public CollaborationsViewModel Vm => _vm;

    /// <summary>The settings are open (CI frames).</summary>
    public CollaborationSettingsDialog? Settings { get; private set; }

    /// <summary>The preview is open (CI frames).</summary>
    public CollaborationPreviewDialog? Preview { get; private set; }

    /// <summary>A question is open (CI frames).</summary>
    public bool Asks { get; private set; }

    /// <summary>A number in the notifications' red.</summary>
    public static Gtk.Label Count()
    {
        var count = Gtk.Label.New("");
        count.AddCssClass("count-badge");
        count.SetValign(Gtk.Align.Center);
        count.SetVisible(false);
        return count;
    }

    public static void SetCount(Gtk.Label label, Localizer l, int count)
    {
        label.SetText(l.Number(count));
        label.SetVisible(count > 0);
    }

    private void Redraw()
    {
        if (_pending) return;
        _pending = true;
        GLib.Functions.IdleAdd(0, () =>
        {
            _pending = false;
            Render();
            return false;
        });
    }

    private void Render()
    {
        _syncing = true;
        (_vm.Joined ? _joined : _invitations).SetActive(true);
        _syncing = false;
        SetCount(_waiting, _l, _vm.Waiting);
        Ui.Say(_invitations, _vm.Waiting > 0 ? _l.Join(_l["studio.collab.invitations"], _l.Number(_vm.Waiting)) : _l["studio.collab.invitations"]);
        _settings.SetVisible(_vm.ShowsSettings);
        var notice = _vm.Notice is { } n ? CollaborationWords.Notice(_l, n) : null;
        Ui.Status(_notice, notice);
        _notice.RemoveCssClass("error");
        if (_vm.Notice?.IsError == true) _notice.AddCssClass("error");
        if (notice != null && _vm.Notice != _said) Announcer.Say(_window, notice);
        _said = _vm.Notice;
        _help.SetVisible(!_vm.Joined && _vm.Rows.Count > 0);

        Ui.Clear(_rows);
        if (_vm.Rows.Count == 0)
        {
            if (_vm.Phase == CollaboratorsPhase.Loading) _rows.Append(Ui.Label(_l["studio.edit.loading"], dim: true));
            else if (_vm.Phase == CollaboratorsPhase.Failed)
            {
                _rows.Append(Ui.Label(_l["studio.collab.loadFailed"]));
                var again = Ui.Button(_l["studio.shell.retry"], () => _ = _vm.LoadAsync());
                again.SetHalign(Gtk.Align.Start);
                _rows.Append(again);
            }
            else
            {
                _rows.Append(Ui.Heading(_l[_vm.Joined ? "studio.collab.noJoined" : "studio.collab.noInvitations"]));
                _rows.Append(Ui.Label(_l[_vm.Joined ? "studio.collab.noJoinedHelp" : "studio.collab.noInvitationsHelp"], dim: true));
            }

            return;
        }

        foreach (var row in _vm.Rows) _rows.Append(Card(row));
        if (!_vm.HasMore) return;
        var more = Ui.Button(_l["studio.collab.loadMore"], () => _ = _vm.LoadMoreAsync());
        more.SetSensitive(!_vm.LoadingMore);
        more.SetHalign(Gtk.Align.Start);
        _rows.Append(more);
    }

    private Gtk.Widget Card(Collaboration row)
    {
        var card = Ui.Card(0);
        card.AddCssClass("collab-card");
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 18);
        line.Append(Picture(row));
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        text.SetHexpand(true);
        var title = Ui.VideoTitle(CollaborationWords.Title(_l, row), lines: 3, dim: row.Item == null);
        title.AddCssClass("collab-title");
        text.Append(title);
        text.Append(From(_l, row));
        if (CollaborationWords.Premieres(_l, row, _now()) is { } premieres) text.Append(Ui.Label(premieres, dim: true));
        if (CollaborationWords.Expires(_l, row, _now()) is { } expires)
        {
            var until = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            until.AddCssClass("dim-label");
            until.Append(Gtk.Image.NewFromIconName("aun-alarm-symbolic"));
            until.Append(Ui.Label(expires));
            text.Append(until);
        }

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        actions.SetHalign(Gtk.Align.End);
        actions.SetValign(Gtk.Align.End);
        actions.SetVexpand(true);
        if (row.CanAnswer) foreach (var button in Actions(row)) actions.Append(button);
        else actions.Append(Ui.Label(_l["studio.collab.ownerDecides"], dim: true));
        text.Append(actions);
        line.Append(text);
        card.Append(line);
        card.SetSizeRequest(320, -1);
        // The buttons take the room under the text; the card itself is no taller than that
        card.SetVexpand(false);
        return card;
    }

    /// <summary>The channel that sent it, with its picture.</summary>
    public static Gtk.Widget From(Localizer l, Collaboration row)
    {
        var from = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var name = CollaborationWords.Name(l, row.OwnerChannel);
        if (name.Length > 0) from.Append(CollaboratorsField.Picture(name, row.OwnerChannel.AvatarUrl, 28));
        var words = Ui.Label(CollaborationWords.From(l, row));
        words.SetHexpand(true);
        words.SetValign(Gtk.Align.Center);
        from.Append(words);
        return from;
    }

    private IEnumerable<Gtk.Button> Actions(Collaboration row)
    {
        var free = _vm.BusyId == null;
        Gtk.Button Named(Gtk.Button button, bool can = true)
        {
            button.SetSensitive(free && can);
            Ui.Say(button, _l.Join(button.GetLabel() ?? "", Localizer.Isolate(CollaborationWords.Title(_l, row))));
            return button;
        }

        if (row.State == CollaborationState.Accepted)
        {
            if (row.OpensAnalytics && AnalyticsExist()) yield return Named(Ui.Button(_l["studio.collab.analytics"], () => OpenAnalytics(row)));
            yield return Named(Ui.Button(_l["studio.collab.leave"], () => _ = LeaveAsync(row)));
            yield break;
        }

        yield return Named(Ui.Button(_l["studio.collab.decline"], () => _ = DeclineAsync(row)));
        // A video that can't be shown can't be joined; the invitation may still be declined
        yield return Named(Ui.Button(_l["studio.collab.accept"], () => _ = _vm.AnswerAsync(row, CollaborationAnswer.Accept), "suggested-action"), row.Item != null);
    }

    // The picture: an invitation's opens the preview, a joined video's its page on the website

    private Gtk.Widget Picture(Collaboration row)
    {
        var overlay = Gtk.Overlay.New();
        overlay.SetSizeRequest(PictureWidth, PictureHeight);
        overlay.SetValign(Gtk.Align.Start);
        overlay.SetOverflow(Gtk.Overflow.Hidden);
        overlay.AddCssClass("collab-picture");
        overlay.SetChild(Ui.Thumbnail(row.Item?.ThumbnailUrl, PictureWidth, PictureHeight));
        if (row.Item is not { } item) return overlay;
        var duration = Gtk.Label.New("");
        duration.AddCssClass("duration");
        duration.SetHalign(Gtk.Align.End);
        duration.SetValign(Gtk.Align.End);
        duration.SetVisible(false);
        overlay.AddOverlay(duration);
        _ = ShowDurationAsync(row, item, duration);
        if (row.State != CollaborationState.Waiting)
        {
            if (CollaborationWords.Address(_webHost, _l.Language, row) is not { } address) return overlay;
            var open = Gtk.Button.New();
            open.AddCssClass("flat");
            open.AddCssClass("collab-open");
            open.SetChild(overlay);
            open.SetValign(Gtk.Align.Start);
            Ui.Named(open, _l.Join(_l["studio.collab.joined"], Localizer.Isolate(CollaborationWords.Title(_l, row))));
            Ui.Say(open, Localizer.Isolate(CollaborationWords.Title(_l, row)));
            open.OnClicked += (_, _) => _open(address);
            return open;
        }

        var words = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        words.Append(Gtk.Image.NewFromIconName("aun-media-playback-start-symbolic"));
        words.Append(Gtk.Label.New(_l["studio.collab.watchFirst"]));
        var watch = Gtk.Button.New();
        watch.SetChild(words);
        watch.AddCssClass("collab-watch");
        watch.SetHalign(Gtk.Align.Start);
        watch.SetValign(Gtk.Align.End);
        Ui.Say(watch, _l.Join(_l["studio.collab.preview"], Localizer.Isolate(CollaborationWords.Title(_l, row))));
        watch.OnClicked += (_, _) => OpenPreview(row);
        overlay.AddOverlay(watch);
        return overlay;
    }

    /// <summary>The server may leave the length out of the list; the preview has it.</summary>
    private async Task ShowDurationAsync(Collaboration row, CollaborationItem item, Gtk.Label label)
    {
        var seconds = item.Duration ?? (row.State == CollaborationState.Waiting ? (await _vm.PreviewAsync(row))?.Duration : null);
        if (seconds is not > 0) return;
        label.SetText(_l.Duration(seconds.Value));
        label.SetVisible(true);
    }

    private void OpenPreview(Collaboration row)
    {
        var dialog = Preview = new CollaborationPreviewDialog(_l, _vm, row, _now, DeclineAsync);
        dialog.Closed += (_, _) => Preview = null;
        dialog.Present(_window);
    }

    private async Task LeaveAsync(Collaboration row)
    {
        Asks = true;
        var leave = await Confirm.AskAsync(_window, _l["studio.collab.leaveTitle"],
            _l.Format("studio.collab.leaveBody", Localizer.Isolate(CollaborationWords.Title(_l, row)), Localizer.Isolate(CollaborationWords.Name(_l, row.OwnerChannel))),
            _l["studio.collab.leave"], _l["common.cancel"]);
        Asks = false;
        if (leave) await _vm.AnswerAsync(row, CollaborationAnswer.Withdraw);
    }

    /// <summary>Asks first, and may take no more invitations from the channel that sent it.</summary>
    private async Task DeclineAsync(Collaboration row)
    {
        var done = new TaskCompletionSource<bool>();
        var dialog = Adw.AlertDialog.New(_l["studio.collab.declineTitle"], _l.Format("studio.collab.declineBody", Localizer.Isolate(CollaborationWords.Name(_l, row.OwnerChannel))));
        var refuse = Gtk.CheckButton.New();
        var said = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        said.Append(Ui.Label(_l["studio.collab.refuseChannel"]));
        said.Append(Ui.Label(_l["studio.collab.refuseHelp"], dim: true));
        refuse.SetChild(said);
        Ui.Say(refuse, _l["studio.collab.refuseChannel"]);
        dialog.SetExtraChild(refuse);
        dialog.AddResponse("cancel", _l["common.cancel"]);
        dialog.AddResponse("decline", _l["studio.collab.decline"]);
        dialog.SetResponseAppearance("decline", Adw.ResponseAppearance.Destructive);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, args) => done.TrySetResult(args.Response == "decline");
        Asks = true;
        dialog.Present(_window);
        var decline = await done.Task;
        Asks = false;
        if (!decline) return;
        Preview?.Close();
        await _vm.AnswerAsync(row, refuse.GetActive() ? CollaborationAnswer.DeclineAndRefuse : CollaborationAnswer.Decline);
    }

    public async Task OpenSettingsAsync()
    {
        if (_vm.ChannelId is not { } channelId) return;
        var dialog = Settings = new CollaborationSettingsDialog(_l, new CollaborationSettingsViewModel(_vm.Api, channelId, _vm.ReportAuthRequired), _window);
        dialog.Closed += (_, _) => Settings = null;
        dialog.Present(_window);
        await dialog.LoadAsync();
    }

#if DEMO_HOOKS
    /// <summary>CI frames: the tab in one of <see cref="AlUmmahNow.Studio.Demo.CollaborationScenes"/>'s states.</summary>
    public async Task RunSceneAsync(string scene)
    {
        for (var i = 0; i < 100 && !_vm.IsVisible; i++) await Task.Delay(100);
        if (scene is AlUmmahNow.Studio.Demo.CollaborationScenes.Joined or AlUmmahNow.Studio.Demo.CollaborationScenes.Leave) await _vm.ShowAsync(joined: true);
        else await _vm.LoadAsync();
        await Task.Delay(300);
        switch (scene)
        {
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Decline: _ = DeclineAsync(_vm.Rows[0]); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Leave: _ = LeaveAsync(_vm.Rows[0]); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Preview: OpenPreview(_vm.Rows[0]); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.PreviewWaits: OpenPreview(_vm.Rows[1]); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Settings: await OpenSettingsAsync(); break;
        }
    }

    public bool SceneOk(string scene) => AlUmmahNow.Studio.Demo.CollaborationScenes.TabOk(_vm, scene) && scene switch
    {
        AlUmmahNow.Studio.Demo.CollaborationScenes.Decline or AlUmmahNow.Studio.Demo.CollaborationScenes.Leave => Asks,
        AlUmmahNow.Studio.Demo.CollaborationScenes.Preview => Preview?.IsReady == true,
        AlUmmahNow.Studio.Demo.CollaborationScenes.PreviewWaits => Preview?.IsWaiting == true,
        AlUmmahNow.Studio.Demo.CollaborationScenes.Settings => Settings?.IsReady == true,
        _ => true,
    };
#endif
}
