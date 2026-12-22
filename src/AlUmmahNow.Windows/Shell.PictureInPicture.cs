using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.Graphics;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    internal AppWindow ViewerWindow { private get; set; } = null!;
    private FrameworkElement? _compactView;

    internal void EndPresentation()
    {
        // Stopping the player on shutdown must not rebuild the normal page.
        if (Watch is { } watch) watch.Pip.Changed -= Render;
        _player.PositionChanged -= ResizeCompactOnSample;
    }

    private RectInt32? _normalBounds;
    private bool _wasMaximized;
    private double _compactAspect;

    private Button PipButton(WatchViewModel vm) => Icon("\uEE49", "player.pip", vm.TogglePictureInPicture);

    // Keep the viewer HWND, native close path and media session. The overlapped presenter
    // lets us size the client for portrait video as well as landscape, including the controls.
    private void SetCompact(bool compact)
    {
        if (compact == _normalBounds.HasValue || ViewerWindow.Presenter is not OverlappedPresenter presenter) return;
        if (compact)
        {
            _wasMaximized = presenter.State == OverlappedPresenterState.Maximized;
            if (_wasMaximized) presenter.Restore();
            var position = ViewerWindow.Position;
            var size = ViewerWindow.Size;
            _normalBounds = new RectInt32(position.X, position.Y, size.Width, size.Height);
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
            _compactAspect = -1;
            ResizeCompact();
            _player.PositionChanged += ResizeCompactOnSample;
        }
        else if (_normalBounds is { } bounds)
        {
            _player.PositionChanged -= ResizeCompactOnSample;
            _normalBounds = null;
            presenter.IsAlwaysOnTop = false;
            presenter.IsMaximizable = true;
            ViewerWindow.MoveAndResize(bounds);
            if (_wasMaximized) presenter.Maximize();
        }
    }

    private void ResizeCompactOnSample(object? sender, EventArgs args) => ResizeCompact();

    private void ResizeCompact()
    {
        var aspect = _player.VideoAspect;
        if (_compactAspect == aspect) return;
        _compactAspect = aspect;
        var size = PictureInPicture.Size(aspect, Watch?.Video?.IsUpright == true || _navigator.Current is Route.PlaybackQueue { IsShorts: true });
        var scale = _root.XamlRoot?.RasterizationScale ?? 1;
        ViewerWindow.ResizeClient(new SizeInt32((int)(size.Width * scale), (int)((size.Height + 44) * scale)));
    }

    private static readonly GridLength ControlHeight = new(44);

    // Let the system run its normal caption drag, including across monitors and in RTL.
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern uint GetMessagePos();
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);

    private FrameworkElement CompactView(WatchViewModel vm, Grid surface)
    {
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = ControlHeight });
        panel.Children.Add(surface);
        surface.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed) return;
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(ViewerWindow.Id);
            ReleaseCapture();
            e.Handled = PostMessageW(hwnd, 0x00A1, 2, (nint)GetMessagePos()); // WM_NCLBUTTONDOWN, HTCAPTION
        };
        var back = new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu };
        back.Invoked += (_, e) => e.Handled = _navigator.Back();
        panel.KeyboardAccelerators.Add(back);
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var play = Icon("\uE768", "player.play", vm.TogglePlay);
        controls.Children.Add(play);
        controls.Children.Add(Icon("\uE72B", "player.pipReturn", vm.Pip.Return));
        Grid.SetRow(controls, 1);
        panel.Children.Add(controls);
        void Sync(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is not (null or nameof(vm.IsPlaying))) return;
            var label = _localizer[vm.IsPlaying ? "player.pause" : "player.play"];
            ((FontIcon)play.Content).Glyph = vm.IsPlaying ? "\uE769" : "\uE768";
            AutomationName(play, label);
            ToolTipService.SetToolTip(play, label);
        }
        vm.PropertyChanged += Sync;
        _unbind += () => vm.PropertyChanged -= Sync;
        Sync(null, new(null));
        return panel;
    }
}
