using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private Gtk.Window? _compactWindow;
    internal Gtk.Window? CompactWindow => _compactWindow;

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
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        var handle = Gtk.WindowHandle.New();
        handle.SetChild(surface);
        handle.SetVexpand(true);
        box.Append(handle);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        row.SetMarginTop(4);
        row.SetMarginBottom(4);
        row.SetHalign(Gtk.Align.Center);
        var play = PlayerButton("aun-media-playback-start-symbolic", "player.play", vm.TogglePlay);
        row.Append(play);
        row.Append(PlayerButton("aun-go-previous-symbolic", "player.pipReturn", vm.Pip.Return));
        row.Append(PlayerButton("aun-window-close-symbolic", "common.close", window.Close));
        box.Append(row);
        window.SetChild(box);

        double lastAspect = -1;
        void Sync(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName is null or nameof(vm.IsPlaying))
            {
                var label = _localizer[vm.IsPlaying ? "player.pause" : "player.play"];
                play.SetIconName(vm.IsPlaying ? "aun-media-playback-pause-symbolic" : "aun-media-playback-start-symbolic");
                play.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
                play.SetTooltipText(label);
                AccessibleName.Set(play, label);
            }
            var aspect = _player.Paintable.GetIntrinsicAspectRatio();
            if (aspect == lastAspect) return;
            lastAspect = aspect;
            var size = PictureInPicture.Size(aspect, vm.Video?.IsUpright == true || _navigator.Current is Route.PlaybackQueue { IsShorts: true });
            window.SetDefaultSize(size.Width, size.Height + 44);
        }
        vm.PropertyChanged += Sync;
        _unbindWatch += () => vm.PropertyChanged -= Sync;
        Sync(null, new(null));
        if (!window.GetVisible()) window.Present();
        if (LiveWatch != null) LiveWatch.IsHidden = false;

        var back = Gtk.Button.NewWithLabel(_localizer["player.pipReturn"]);
        back.SetHalign(Gtk.Align.Center);
        back.SetValign(Gtk.Align.Center);
        back.SetVexpand(true);
        back.OnClicked += (_, _) => vm.Pip.Return();
        return back;
    }

    private Gtk.Window CreateCompactWindow()
    {
        var window = Gtk.Window.New();
        window.SetDecorated(false);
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
