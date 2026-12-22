using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Updates;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private Adw.Window? _compactWindow;
    private PictureInPictureShape _compactShape = new();
    private Gdk.Texture? _mark;
    internal Gtk.Window? CompactWindow => _compactWindow;

    private static double Now => Environment.TickCount64 / 1000.0;

    private static bool IsPipKey(uint key, Gdk.ModifierType modifiers) =>
        key is 'p' or 'P' && (modifiers & (Gdk.ModifierType.ControlMask | Gdk.ModifierType.AltMask | Gdk.ModifierType.SuperMask)) == 0;

    private Gtk.Button PlayerButton(string icon, string key, Action action)
    {
        var button = Gtk.Button.NewFromIconName(icon);
        button.SetTooltipText(_localizer[key]);
        AccessibleName.Set(button, _localizer[key]);
        button.OnClicked += (_, _) => action();
        return button;
    }

    private Gtk.Button PipButton(WatchViewModel vm) =>
        PlayerButton("aun-picture-in-picture-symbolic", "player.pip", vm.TogglePictureInPicture);

    private Gtk.Widget CompactView(WatchViewModel vm, Gtk.Overlay surface)
    {
        var window = _compactWindow ??= CreateCompactWindow();
        window.SetTitle(_localizer["player.pip"]);
        window.SetDirection(_localizer.IsRtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr);

        var controls = new CompactControls(vm.IsPlaying, IsOpening(vm), Now);
        var title = Gtk.Label.New("");
        var (layer, play, progress) = CompactControlsView(vm);
        // Over the picture, under the captions: those are read, and their credit is a link.
        surface.AddOverlay(layer);
        layer.InsertAfter(surface, surface.GetChild());
        surface.AddCssClass("pip-video");
        surface.SetVexpand(true);

        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        box.Append(CompactBar(vm, title, window.Close));
        box.Append(surface);
        // The bar and the video both move the window. A double or a right click would maximize it or offer to.
        var handle = Gtk.WindowHandle.New();
        handle.SetChild(box);
        var press = Gtk.GestureClick.New();
        press.SetButton(0);
        press.OnPressed += (_, a) =>
        {
            if (press.GetCurrentButton() != 1 || a.NPress > 1) press.SetState(Gtk.EventSequenceState.Claimed);
            controls.Show(Now);
        };
        box.AddController(press);
        var motion = Gtk.EventControllerMotion.New();
        motion.OnEnter += (_, a) => controls.PointerAt(a.X, a.Y, Now);
        motion.OnMotion += (_, a) => controls.PointerAt(a.X, a.Y, Now);
        handle.AddController(motion);
        window.SetContent(handle);

        void ShowControls()
        {
            if (controls.IsVisible) layer.AddCssClass("shown");
            else layer.RemoveCssClass("shown");
            // Not seen, a tap shows them before it can press one. The keyboard still reaches them.
            layer.SetCanTarget(controls.IsVisible);
        }

        void SyncFocus(GObject.Object sender, GObject.Object.NotifySignalArgs args)
        {
            if (args.Pspec.GetName() is "focus-widget" or "focus-visible")
                controls.Keyboard(window.GetFocusVisible() && window.GetFocus()?.IsAncestor(layer) == true, Now);
        }

        void Sync(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName is null or nameof(vm.Title)) title.SetText(CompactTitle(vm));
            if (args.PropertyName is null or nameof(vm.IsPlaying) or nameof(vm.IsStarting))
            {
                var label = _localizer[vm.IsPlaying ? "player.pause" : "player.play"];
                play.SetIconName(vm.IsPlaying ? "aun-media-playback-pause-symbolic" : "aun-media-playback-start-symbolic");
                play.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
                play.SetTooltipText(label);
                AccessibleName.Set(play, label);
                controls.Playback(vm.IsPlaying, IsOpening(vm), Now);
            }

            progress?.SetFraction(vm.Duration > 0 ? Math.Clamp(vm.Position / vm.Duration, 0, 1) : 0);
            if (_compactShape.Update(_player.Paintable.GetIntrinsicAspectRatio(), IsUpright(vm)) is { } size)
                window.SetDefaultSize(size.Width, size.Height + PictureInPicture.BarHeight);
        }

        var shown = true;
        GLib.Functions.TimeoutAdd(0, 250, () =>
        {
            if (shown) controls.Tick(Now);
            return shown;
        });
        controls.Changed += ShowControls;
        window.OnNotify += SyncFocus;
        vm.PropertyChanged += Sync;
        _unbindWatch += () =>
        {
            shown = false;
            window.OnNotify -= SyncFocus;
            vm.PropertyChanged -= Sync;
        };
        Sync(null, new(null));
        ShowControls();
        if (!window.GetVisible()) window.Present();
        // Space plays and pauses at once. Nothing is outlined until the keyboard moves the focus.
        play.GrabFocus();
        window.SetFocusVisible(false);
        if (LiveWatch != null) LiveWatch.IsHidden = false;

        var back = Gtk.Button.NewWithLabel(_localizer["player.pipReturn"]);
        back.SetHalign(Gtk.Align.Center);
        back.SetValign(Gtk.Align.Center);
        back.SetVexpand(true);
        back.OnClicked += (_, _) => vm.Pip.Return();
        return back;
    }

    private static bool IsOpening(WatchViewModel vm) => vm.IsStarting || vm.State == LoadState.Loading;

    private bool IsUpright(WatchViewModel vm) =>
        vm.Video?.IsUpright == true || _navigator.Current is Route.PlaybackQueue { IsShorts: true };

    /// <summary>The video's title, and while the next one of a queue is on its way the queue's own.</summary>
    private string CompactTitle(WatchViewModel vm) =>
        vm.Title.Length == 0 && _navigator.Current is Route.PlaybackQueue queue ? queue.Items[queue.Index].Title.For(_localizer.Language) : vm.Title;

    /// <summary>The small window's title bar: the app's mark, the video's title, back to the app and close.</summary>
    private Gtk.Widget CompactBar(WatchViewModel vm, Gtk.Label title, Action close)
    {
        // A grid, not a box: in a horizontal box GTK's Tab goes left to right even when the box is mirrored.
        var bar = Gtk.Grid.New();
        bar.SetColumnSpacing(2);
        bar.AddCssClass("pip-bar");
        if (_mark == null)
        {
            using var bytes = new MemoryStream();
            using (var icon = UpdateText.Icon(UpdateApp.Viewer)) icon.CopyTo(bytes);
            _mark = Gdk.Texture.NewFromBytes(GLib.Bytes.New(bytes.ToArray()));
        }

        var mark = Gtk.Image.NewFromPaintable(_mark);
        mark.SetPixelSize(18);
        mark.SetMarginStart(10);
        mark.SetMarginEnd(6);
        bar.Attach(mark, 0, 0, 1, 1);
        title.AddCssClass("pip-title");
        title.SetEllipsize(Pango.EllipsizeMode.End);
        title.SetSingleLineMode(true);
        title.SetXalign(0);
        title.SetHexpand(true);
        title.SetSizeRequest(-1, PictureInPicture.BarHeight);
        bar.Attach(title, 1, 0, 1, 1);
        var back = PlayerButton("aun-go-previous-symbolic", "player.pipReturn", vm.Pip.Return);
        var end = PlayerButton("aun-window-close-symbolic", "common.close", close);
        end.SetMarginEnd(4);
        foreach (var button in new[] { back, end })
        {
            button.SetValign(Gtk.Align.Center);
            // A click leaves Space to the video
            button.SetFocusOnClick(false);
        }

        bar.Attach(back, 2, 0, 1, 1);
        bar.Attach(end, 3, 0, 1, 1);

        return bar;
    }

    /// <summary>What lies over the video while it is wanted: back 10 s, play or pause, forward 10 s, and how far it is.</summary>
    private (Gtk.Overlay Layer, Gtk.Button Play, Gtk.ProgressBar? Progress) CompactControlsView(WatchViewModel vm)
    {
        var layer = Gtk.Overlay.New();
        layer.AddCssClass("pip-controls");
        // The transport and the progress run left to right in every language, as in the player.
        var transport = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        transport.SetHalign(Gtk.Align.Center);
        transport.SetValign(Gtk.Align.Center);
        var play = PlayerButton("aun-media-playback-start-symbolic", "player.play", vm.TogglePlay);
        play.AddCssClass("pip-play");
        var back10 = PlayerButton("aun-media-seek-backward-symbolic", "player.seekBack", vm.SkipBack);
        var forward10 = PlayerButton("aun-media-seek-forward-symbolic", "player.seekForward", vm.SkipForward);
        foreach (var w in new Gtk.Widget[] { layer, transport, back10, play, forward10 }) w.SetDirection(Gtk.TextDirection.Ltr);
        foreach (var button in new[] { back10, play, forward10 })
        {
            button.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
            button.SetValign(Gtk.Align.Center);
            transport.Append(button);
        }

        foreach (var skip in new[] { back10, forward10 })
        {
            skip.SetFocusOnClick(false);
            skip.SetVisible(!vm.IsLive);
        }

        layer.SetChild(transport);
        if (vm.IsLive)
        {
            var live = Gtk.Label.New(_localizer["video.live"]);
            live.AddCssClass("aun-badge");
            live.AddCssClass("on-air");
            live.SetHalign(_localizer.IsRtl ? Gtk.Align.End : Gtk.Align.Start);
            live.SetValign(Gtk.Align.End);
            live.SetMarginStart(8);
            live.SetMarginEnd(8);
            live.SetMarginBottom(8);
            layer.AddOverlay(live);
            return (layer, play, null);
        }

        var progress = Gtk.ProgressBar.New();
        progress.AddCssClass("pip-progress");
        progress.SetDirection(Gtk.TextDirection.Ltr);
        progress.SetValign(Gtk.Align.End);
        progress.SetCanTarget(false);
        AccessibleName.Set(progress, _localizer["player.progress"]);
        layer.AddOverlay(progress);
        return (layer, play, progress);
    }

    private Adw.Window CreateCompactWindow()
    {
        // An Adwaita window has no title bar of its own, and keeps the corners, the shadow and the edges that resize it.
        var window = Adw.Window.New();
        window.AddCssClass("pip-window");
        window.SetSizeRequest(PictureInPicture.MinWidth, PictureInPicture.MinHeight + PictureInPicture.BarHeight);
        _compactShape = new PictureInPictureShape();
        // Independent of the main window so minimizing the viewer does not hide the video.
        // Only the main window keeps the application alive. Close() tears this one down.
        window.OnMap += (_, _) => X11Above.Request(window);
        window.OnCloseRequest += (_, _) =>
        {
            Watch?.ClosePictureInPicture();
            return true;
        };
        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, a) =>
        {
            if (a.Keyval == KeyLeft && a.State.HasFlag(Gdk.ModifierType.AltMask)) return _navigator.Back();
            if (IsPipKey(a.Keyval, a.State)) Watch?.Pip.Return();
            else if (a.Keyval == KeySpace) Watch?.TogglePlay();
            else return false;
            return true;
        };
        window.AddController(keys);
        return window;
    }

    private void DestroyCompactWindow()
    {
        if (_compactWindow == null) return;
        _compactWindow.Destroy();
        _compactWindow = null;
        if (LiveWatch != null) LiveWatch.IsHidden = _window.IsSuspended();
        _window.Present();
    }
}
