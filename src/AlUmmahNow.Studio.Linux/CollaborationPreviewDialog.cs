using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Watching the video of an invitation before answering it. It plays here for this channel's team only: nothing copies or
/// shares its address.
/// </summary>
public sealed class CollaborationPreviewDialog
{
    private readonly Localizer _l;
    private readonly CollaborationPreviewViewModel _vm;
    private readonly GstPreviewPlayer _player;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Gtk.Picture _picture = Gtk.Picture.New();
    private readonly Gtk.Label _said = Ui.Label("", start: false);
    private readonly Gtk.Label _state = Ui.Label("", start: false);
    private readonly Gtk.Button _again;
    private readonly Gtk.Button _toggle = Gtk.Button.NewFromIconName("aun-media-playback-pause-symbolic");
    private readonly Gtk.Scale _seek = Gtk.Scale.NewWithRange(Gtk.Orientation.Horizontal, 0, 1, 1);
    private readonly Gtk.Label _clock = Ui.Label("");
    private readonly Gtk.DropDown _captions = Gtk.DropDown.NewFromStrings(Array.Empty<string>());
    private readonly Gtk.Box _controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private bool _syncing;

    /// <param name="decline">Asks, then declines.</param>
    public CollaborationPreviewDialog(Localizer l, CollaborationsViewModel list, Collaboration row, Func<DateTimeOffset> now, Func<Collaboration, Task> decline)
    {
        _l = l;
        _player = new GstPreviewPlayer(_picture);
        _vm = new CollaborationPreviewViewModel(list, row, _player);
        _dialog.SetTitle(l["studio.collab.preview"]);
        _dialog.SetContentWidth(720);
        _dialog.SetContentHeight(690);

        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        body.SetMarginStart(20);
        body.SetMarginEnd(20);
        body.SetMarginTop(12);
        body.SetMarginBottom(16);

        var stage = Gtk.Overlay.New();
        stage.AddCssClass("collab-stage");
        stage.SetOverflow(Gtk.Overflow.Hidden);
        _picture.SetContentFit(Gtk.ContentFit.Contain);
        _picture.SetCanShrink(true);
        var frame = Gtk.AspectFrame.New(0.5f, 0.5f, 16f / 9f, false);
        frame.SetSizeRequest(-1, 382);
        frame.SetChild(_picture);
        stage.SetChild(frame);
        _said.AddCssClass("collab-said");
        _said.SetJustify(Gtk.Justification.Center);
        _said.SetHalign(Gtk.Align.Center);
        _said.SetValign(Gtk.Align.End);
        _said.SetMarginBottom(14);
        stage.AddOverlay(_said);
        var wait = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        wait.SetHalign(Gtk.Align.Center);
        wait.SetValign(Gtk.Align.Center);
        wait.SetMarginStart(24);
        wait.SetMarginEnd(24);
        _state.AddCssClass("collab-stage-text");
        _state.SetJustify(Gtk.Justification.Center);
        wait.Append(_state);
        _again = Ui.Button(l["studio.shell.retry"], () => _ = _vm.LoadAsync());
        _again.SetHalign(Gtk.Align.Center);
        wait.Append(_again);
        stage.AddOverlay(wait);
        body.Append(stage);

        _toggle.AddCssClass("flat");
        _toggle.OnClicked += (_, _) => _vm.Toggle();
        _controls.Append(_toggle);
        _seek.SetHexpand(true);
        _seek.SetDrawValue(false);
        // Media time never mirrors, as in the viewer's player
        _seek.SetDirection(Gtk.TextDirection.Ltr);
        Ui.Say(_seek, l["player.progress"]);
        _seek.OnValueChanged += (_, _) =>
        {
            if (!_syncing) _vm.Seek(_seek.GetValue());
        };
        _controls.Append(_seek);
        _clock.SetWrap(false);
        _clock.AddCssClass("numeric");
        _controls.Append(_clock);
        Ui.Named(_captions, l["player.subtitles"]);
        Ui.Say(_captions, l["player.subtitles"]);
        _captions.OnNotify += (sender, e) =>
        {
            if (_syncing || e.Pspec.GetName() != "selected") return;
            var at = (int)_captions.GetSelected() - 1;
            _ = _vm.ChooseAsync(at >= 0 && at < _vm.Captions.Count ? _vm.Captions[at] : null);
        };
        _controls.Append(_captions);
        body.Append(_controls);

        var title = Ui.VideoTitle(CollaborationWords.Title(l, row), lines: 3);
        title.AddCssClass("title-4");
        body.Append(title);
        body.Append(CollaborationsView.From(l, row));
        if (CollaborationWords.Premieres(l, row, now()) is { } premieres) body.Append(Ui.Label(premieres, dim: true));
        body.Append(Ui.Label(l["studio.collab.invitationsHelp"], dim: true));

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        scroll.SetChild(body);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(Adw.HeaderBar.New());
        view.SetContent(scroll);
        if (row.CanAnswer)
        {
            var answers = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            answers.SetHalign(Gtk.Align.End);
            answers.SetMarginStart(20);
            answers.SetMarginEnd(20);
            answers.SetMarginTop(8);
            answers.SetMarginBottom(12);
            answers.Append(Ui.Button(l["studio.collab.decline"], () => _ = decline(row)));
            answers.Append(Ui.Button(l["studio.collab.accept"], () =>
            {
                Close();
                _ = list.AnswerAsync(row, CollaborationAnswer.Accept);
            }, "suggested-action"));
            view.AddBottomBar(answers);
        }

        _dialog.SetChild(view);
        _dialog.OnClosed += (_, _) =>
        {
            _vm.Dispose();
            Closed?.Invoke(this, EventArgs.Empty);
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CollaborationPreviewViewModel.Captions)) FillCaptions();
            Render();
        };
        FillCaptions();
        Render();
    }

    public event EventHandler? Closed;

    /// <summary>The video is on screen (CI frames).</summary>
    public bool IsReady => _vm.Phase == PreviewPhase.Ready && _player.HasFrame;

    /// <summary>It says that the video is not ready to watch (CI frames).</summary>
    public bool IsWaiting => _vm.Phase == PreviewPhase.NotReady;

    public void Present(Gtk.Widget parent)
    {
        _dialog.Present(parent);
        _ = _vm.LoadAsync();
    }

    public void Close() => _dialog.ForceClose();

    private void FillCaptions()
    {
        _syncing = true;
        var names = _vm.Captions.Select(c => c.Label.For(_l.Language)).Prepend(_l.Join(_l["player.subtitles"], _l["player.subtitles.off"])).ToArray();
        _captions.SetModel(Gtk.StringList.New(names));
        _syncing = false;
    }

    private void Render()
    {
        _syncing = true;
        _picture.SetVisible(_vm.Phase == PreviewPhase.Ready);
        _controls.SetVisible(_vm.Phase == PreviewPhase.Ready);
        Ui.Status(_state, _vm.Phase switch
        {
            PreviewPhase.Loading => _l["player.starting"],
            PreviewPhase.NotReady => _l["studio.collab.notReady"],
            PreviewPhase.Failed => _l["player.error"],
            _ => null,
        });
        _again.SetVisible(_vm.Phase is PreviewPhase.Failed or PreviewPhase.NotReady);
        Ui.Status(_said, _vm.CaptionText);
        _toggle.SetIconName(_vm.IsPlaying ? "aun-media-playback-pause-symbolic" : "aun-media-playback-start-symbolic");
        var action = _l[_vm.IsPlaying ? "player.pause" : "player.play"];
        Ui.Named(_toggle, action);
        Ui.Say(_toggle, action);
        _seek.SetRange(0, Math.Max(1, _vm.Duration));
        _seek.SetValue(_vm.Position);
        Ui.Status(_clock, _l.PlayerClock(_vm.Position, _vm.Duration));
        _captions.SetVisible(_vm.Captions.Count > 0);
        var chosen = (uint)(_vm.Caption is { } caption ? _vm.Captions.ToList().IndexOf(caption) + 1 : 0);
        if (_captions.GetSelected() != chosen) _captions.SetSelected(chosen);
        _syncing = false;
    }
}
