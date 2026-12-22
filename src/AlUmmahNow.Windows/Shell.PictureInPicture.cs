using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.Updates;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.Updates.Views;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;
using Windows.UI.ViewManagement;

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

    /// <summary>The window is asked to close, by its own button or by Windows: small, it stops the video and the app stays.</summary>
    internal bool CloseCompact() => Watch?.ClosePictureInPicture() == true;

    private RectInt32? _normalBounds;
    private bool _wasMaximized;
    private PictureInPictureShape _compactShape = new();
    private BitmapImage? _mark;

    private static double Now => Environment.TickCount64 / 1000.0;

    private Button PipButton(WatchViewModel vm) => Icon("\uEE49", "player.pip", vm.TogglePictureInPicture);

    private double WindowScale => _root.XamlRoot?.RasterizationScale ?? 1;

    // Keep the viewer HWND, native close path and media session. The overlapped presenter
    // lets us size the client for portrait video as well as landscape, including the bar.
    private void SetCompact(bool compact)
    {
        if (compact == _normalBounds.HasValue || ViewerWindow.Presenter is not OverlappedPresenter presenter) return;
        var titleBar = ViewerWindow.TitleBar;
        if (compact)
        {
            _wasMaximized = presenter.State == OverlappedPresenterState.Maximized;
            if (_wasMaximized) presenter.Restore();
            var position = ViewerWindow.Position;
            var size = ViewerWindow.Size;
            _normalBounds = new RectInt32(position.X, position.Y, size.Width, size.Height);
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
            // The page covers the system's title bar, and its buttons are gone. The frame stays, with its rounded
            // corners, its shadow and the edges that resize it.
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
            presenter.PreferredMinimumWidth = (int)(PictureInPicture.MinWidth * WindowScale);
            presenter.PreferredMinimumHeight = (int)((PictureInPicture.MinHeight + PictureInPicture.BarHeight) * WindowScale);
            _compactShape = new PictureInPictureShape();
            ResizeCompact();
            _player.PositionChanged += ResizeCompactOnSample;
        }
        else if (_normalBounds is { } bounds)
        {
            _player.PositionChanged -= ResizeCompactOnSample;
            _normalBounds = null;
            presenter.IsAlwaysOnTop = false;
            presenter.IsMaximizable = true;
            presenter.PreferredMinimumWidth = null;
            presenter.PreferredMinimumHeight = null;
            InputNonClientPointerSource.GetForWindowId(ViewerWindow.Id).ClearRegionRects(NonClientRegionKind.Passthrough);
            titleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
            titleBar.ExtendsContentIntoTitleBar = false;
            ViewerWindow.MoveAndResize(bounds);
            if (_wasMaximized) presenter.Maximize();
        }
    }

    private void ResizeCompactOnSample(object? sender, EventArgs args) => ResizeCompact();

    private void ResizeCompact()
    {
        var upright = Watch?.Video?.IsUpright == true || _navigator.Current is Route.PlaybackQueue { IsShorts: true };
        if (_compactShape.Update(_player.VideoAspect, upright) is not { } size) return;
        var wanted = new SizeInt32((int)Math.Round(size.Width * WindowScale), (int)Math.Round((size.Height + PictureInPicture.BarHeight) * WindowScale));
        ViewerWindow.ResizeClient(wanted);
        // The frame differs while the page covers the title bar: what is missing is the picture's.
        var client = ViewerWindow.ClientSize;
        if (client.Width == wanted.Width && client.Height == wanted.Height) return;
        var outer = ViewerWindow.Size;
        ViewerWindow.Resize(new SizeInt32(outer.Width + wanted.Width - client.Width, outer.Height + wanted.Height - client.Height));
    }

    /// <summary>The bar's place is still the title bar's to Windows: its clicks and drags are the page's, but for the edge that resizes.</summary>
    private void PassBarThrough(double width)
    {
        if (_normalBounds == null) return;
        const int edge = 4;
        var scale = WindowScale;
        InputNonClientPointerSource.GetForWindowId(ViewerWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, new[]
        {
            new RectInt32(0, (int)(edge * scale), (int)Math.Ceiling(width * scale), (int)Math.Ceiling((PictureInPicture.BarHeight - edge) * scale)),
        });
    }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointInt32 point);

    // A MediaPlayerElement can consume presses even with its controls hidden. Capture
    // on the grid behind it and use screen coordinates so moving the window cannot
    // change the grab point, even when the client area is mirrored.
    private void EnableDrag(Grid surface)
    {
        uint? dragging = null;
        PointInt32 offset = default;
        surface.PointerPressed += (_, e) =>
        {
            if (dragging != null || !e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed
                || !GetCursorPos(out var point) || !surface.CapturePointer(e.Pointer)) return;
            var origin = ViewerWindow.Position;
            offset = new PointInt32(point.X - origin.X, point.Y - origin.Y);
            dragging = e.Pointer.PointerId;
            e.Handled = true;
        };
        surface.PointerMoved += (_, e) =>
        {
            if (dragging != e.Pointer.PointerId || !GetCursorPos(out var point)) return;
            ViewerWindow.Move(new PointInt32(point.X - offset.X, point.Y - offset.Y));
            e.Handled = true;
        };
        surface.PointerReleased += (_, e) =>
        {
            if (dragging != e.Pointer.PointerId) return;
            dragging = null;
            surface.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        };
        surface.PointerCaptureLost += (_, e) =>
        {
            if (dragging == e.Pointer.PointerId) dragging = null;
        };
    }

    private FrameworkElement CompactView(WatchViewModel vm, Grid surface)
    {
        // The navigation shortcut belongs to the window. Do not show its tooltip over the video.
        var panel = new Grid { KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden };
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PictureInPicture.BarHeight) });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var title = new TextBlock
        {
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ViewerTheme.Brush("TextPrimary", IsDark, HighContrastRole.Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 4, 0),
        };
        var bar = CompactBar(vm, title);
        panel.Children.Add(bar);
        Grid.SetRow(surface, 1);
        panel.Children.Add(surface);
        EnableDrag(bar);
        EnableDrag(surface);
        panel.SizeChanged += (_, e) => PassBarThrough(e.NewSize.Width);
        var back = new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu };
        back.Invoked += (_, e) => e.Handled = _navigator.Back();
        panel.KeyboardAccelerators.Add(back);

        bool Opening() => vm.IsStarting || vm.State == LoadState.Loading;
        var controls = new CompactControls(vm.IsPlaying, Opening(), Now);
        var (layer, play, progress) = CompactControlsView(vm);
        // Over the picture, under the captions: those are read, and their credit is a link.
        surface.Children.Insert(surface.Children.FirstOrDefault() is MediaPlayerElement ? 1 : 0, layer);
        void ShowControls()
        {
            layer.Opacity = controls.IsVisible ? 1 : 0;
            // Not seen, a tap shows them before it can press one. The keyboard still reaches them.
            layer.IsHitTestVisible = controls.IsVisible;
        }

        controls.Changed += ShowControls;
        void PointerSeen(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(panel).Position;
            controls.PointerAt(point.X, point.Y, Now);
        }

        // Buttons and the drag handle these: seen all the same
        panel.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(PointerSeen), true);
        panel.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PointerSeen), true);
        panel.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => controls.Show(Now)), true);
        layer.GotFocus += (_, e) => controls.Keyboard(e.OriginalSource is Control { FocusState: FocusState.Keyboard }, Now);
        layer.LostFocus += (_, _) => controls.Keyboard(false, Now);
        // Space plays and pauses at once
        play.Loaded += (_, _) => play.Focus(FocusState.Programmatic);

        void Sync(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is null or nameof(vm.Title)) title.Text = CompactTitle(vm);
            if (args.PropertyName is null or nameof(vm.IsPlaying) or nameof(vm.IsStarting))
            {
                var label = _localizer[vm.IsPlaying ? "player.pause" : "player.play"];
                ((FontIcon)play.Content).Glyph = vm.IsPlaying ? "\uE769" : "\uE768";
                AutomationName(play, label);
                ToolTipService.SetToolTip(play, label);
                controls.Playback(vm.IsPlaying, Opening(), Now);
            }

            if (progress != null) progress.Value = vm.Duration > 0 ? Math.Clamp(vm.Position / vm.Duration, 0, 1) : 0;
        }

        var tick = _root.DispatcherQueue.CreateTimer();
        tick.Interval = TimeSpan.FromMilliseconds(250);
        tick.Tick += (_, _) => controls.Tick(Now);
        tick.Start();
        vm.PropertyChanged += Sync;
        _unbind += () =>
        {
            tick.Stop();
            vm.PropertyChanged -= Sync;
        };
        Sync(null, new(null));
        ShowControls();
        return panel;
    }

    /// <summary>The video's title, and while the next one of a queue is on its way the queue's own.</summary>
    private string CompactTitle(WatchViewModel vm) =>
        vm.Title.Length == 0 && _navigator.Current is Route.PlaybackQueue queue ? queue.Items[queue.Index].Title.For(_localizer.Language) : vm.Title;

    /// <summary>The small window's title bar: the app's mark, the video's title, back to the app and close.</summary>
    private Grid CompactBar(WatchViewModel vm, TextBlock title)
    {
        var bar = new Grid { Background = ViewerTheme.Brush("Surface", IsDark, HighContrastRole.Window), Padding = new Thickness(10, 0, 4, 0) };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        if (_mark == null)
        {
            _mark = new BitmapImage { DecodePixelWidth = 54 };
            CrashLog.Observe(LoadMarkAsync(_mark), "load the small window's mark");
        }

        // The app's own art is never mirrored
        var mark = new Image { Source = _mark, Width = 18, Height = 18, FlowDirection = FlowDirection.LeftToRight };
        bar.Children.Add(mark);
        Grid.SetColumn(title, 1);
        bar.Children.Add(title);
        var back = Quiet(Icon("\uE72B", "player.pipReturn", vm.Pip.Return));
        var close = Quiet(Icon("\uE8BB", "common.close", () =>
        {
            if (!CloseCompact()) _quit();
        }));
        ((FontIcon)close.Content).FontSize = 11;
        Grid.SetColumn(back, 2);
        Grid.SetColumn(close, 3);
        bar.Children.Add(back);
        bar.Children.Add(close);
        return bar;

        Button Quiet(Button button)
        {
            Paint(button, 32, 28, 6, 14, ViewerTheme.Brush("TextSecondary", IsDark, HighContrastRole.Text), ViewerTheme.Brush("TextPrimary", IsDark, HighContrastRole.HighlightText),
                ViewerTheme.Brush("TextPrimary", IsDark, 0, HighContrastRole.Window), ViewerTheme.Brush("TextPrimary", IsDark, 0.10, HighContrastRole.Highlight),
                ViewerTheme.Brush("TextPrimary", IsDark, 0.18, HighContrastRole.Highlight), IsDark);
            // A click leaves Space to the video
            button.AllowFocusOnInteraction = false;
            return button;
        }

        static async Task LoadMarkAsync(BitmapImage image)
        {
            using var icon = UpdateText.Icon(UpdateApp.Viewer);
            using var source = icon.AsRandomAccessStream();
            await image.SetSourceAsync(source);
        }
    }

    /// <summary>What lies over the video while it is wanted: back 10 s, play or pause, forward 10 s, and how far it is.</summary>
    private (Grid Layer, Button Play, ProgressBar? Progress) CompactControlsView(WatchViewModel vm)
    {
        // Over a video, so in the dark theme's colours in both. The transport and the progress run left to right in
        // every language, as in the player.
        var layer = new Grid
        {
            FlowDirection = FlowDirection.LeftToRight,
            RequestedTheme = ElementTheme.Dark,
            Background = SystemBrushes.Gradient(ViewerTheme.At("Background", true, 0.45), ViewerTheme.At("Background", true, 0.50),
                ViewerTheme.At("Background", true, 0.85), down: true, HighContrastRole.None),
        };
        if (new UISettings().AnimationsEnabled) layer.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };

        var back10 = Round(Icon("\uEB9E", "player.seekBack", vm.SkipBack), 36, 15);
        var play = Round(Icon("\uE768", "player.play", vm.TogglePlay), 54, 24);
        var forward10 = Round(Icon("\uEB9D", "player.seekForward", vm.SkipForward), 36, 15);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var button in new[] { back10, play, forward10 }) transport.Children.Add(button);
        foreach (var skip in new[] { back10, forward10 })
        {
            skip.AllowFocusOnInteraction = false;
            skip.Visibility = vm.IsLive ? Visibility.Collapsed : Visibility.Visible;
        }

        layer.Children.Add(transport);
        if (vm.IsLive)
        {
            var live = Badge(_localizer["video.live"], true);
            live.HorizontalAlignment = _localizer.IsRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            live.VerticalAlignment = VerticalAlignment.Bottom;
            live.Margin = new Thickness(8);
            layer.Children.Add(live);
            return (layer, play, null);
        }

        var progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            MinHeight = 3,
            Height = 3,
            CornerRadius = new CornerRadius(0),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Foreground = ViewerTheme.Brush("Accent", true, HighContrastRole.Highlight),
            Background = ViewerTheme.Brush("TextPrimary", true, 0.35, HighContrastRole.Text),
        };
        progress.Resources["ProgressBarTrackHeight"] = 3d;
        progress.Resources["ProgressBarMinHeight"] = 3d;
        AutomationName(progress, _localizer["player.progress"]);
        layer.Children.Add(progress);
        return (layer, play, progress);

        static Button Round(Button button, double size, double glyph)
        {
            var text = ViewerTheme.Brush("TextPrimary", true, HighContrastRole.Text);
            Paint(button, size, size, size / 2, glyph, text, ViewerTheme.Brush("TextPrimary", true, 1, HighContrastRole.HighlightText),
                ViewerTheme.Brush("Background", true, 0.55, HighContrastRole.Window), ViewerTheme.Brush("Background", true, 0.80, HighContrastRole.Highlight),
                ViewerTheme.Brush("Background", true, 1, HighContrastRole.Highlight), dark: true);
            button.BorderThickness = new Thickness(1);
            button.Resources["ButtonBorderBrushPointerOver"] = ViewerTheme.Brush("TextPrimary", true, 0.55, HighContrastRole.Text);
            button.Resources["ButtonBorderBrushPressed"] = text;
            return button;
        }
    }

    /// <summary>An icon button's size and its colours at rest, under the pointer and pressed, with the theme's focus ring.</summary>
    private static void Paint(Button button, double width, double height, double radius, double glyph, Brush icon, Brush active, Brush rest, Brush hover, Brush pressed, bool dark)
    {
        var clear = ViewerTheme.Brush("Background", dark, 0, HighContrastRole.None);
        button.Width = width;
        button.Height = height;
        button.MinWidth = button.MinHeight = 0;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(radius);
        button.BorderThickness = new Thickness(0);
        button.BorderBrush = clear;
        button.Background = rest;
        button.Foreground = icon;
        button.VerticalAlignment = VerticalAlignment.Center;
        ((FontIcon)button.Content).FontSize = glyph;
        button.Resources["ButtonBackgroundPointerOver"] = hover;
        button.Resources["ButtonBackgroundPressed"] = pressed;
        button.Resources["ButtonForegroundPointerOver"] = active;
        button.Resources["ButtonForegroundPressed"] = active;
        button.Resources["ButtonBorderBrushPointerOver"] = clear;
        button.Resources["ButtonBorderBrushPressed"] = clear;
        button.FocusVisualPrimaryBrush = ViewerTheme.Brush("FocusRing", dark, HighContrastRole.Text);
        button.FocusVisualSecondaryThickness = new Thickness(0);
        // Inside the bar: the window's edge would cut a ring around the button
        button.FocusVisualMargin = new Thickness(0);
    }
}
