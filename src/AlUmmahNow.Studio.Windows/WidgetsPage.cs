using System.Runtime.InteropServices.WindowsRuntime;
using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using AlUmmahNow.Studio.WindowsApp.Widgets;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The desktop widgets: what they all show, each one with an example of it, and how they look and behave. Every choice applies
/// at once, so the page has no Save.
/// </summary>
internal sealed class WidgetsPage
{
    private readonly Localizer _l;
    private readonly WidgetCenter _center;
    private readonly bool _dark;
    private readonly bool _isDemo;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo? _zone;
    private readonly List<Card> _cards = [];
    private readonly Grid _gallery = new() { ColumnSpacing = 18, RowSpacing = 18 };
    private readonly ComboBox _channel = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _period = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _opacity;
    private readonly TextBlock _opacityValue;
    private readonly Button _arrange;
    private readonly List<(ToggleSwitch Switch, Func<WidgetBoard, bool> Value, Func<WidgetBoard, bool> Enabled)> _switches = [];
    private IReadOnlyList<WidgetChannel> _channels = [];
    private WidgetSnapshot? _sample;

    /// <summary>What is set here is what is chosen already.</summary>
    private bool _showing = true;

    /// <param name="now">The app's clock, for the dates of the examples</param>
    public WidgetsPage(Localizer l, WidgetCenter center, bool dark, bool isDemo, Func<DateTimeOffset> now, TimeZoneInfo? zone, Action openSettings)
    {
        (_l, _center, _dark, _isDemo, _now, _zone) = (l, center, dark, isDemo, now, zone);
        Root = new StackPanel { Spacing = 18, Padding = new Thickness(16, 4, 16, 8), MaxWidth = 1560 };
        Root.Children.Add(Muted(l["studio.widgets.page.intro"]));
        Root.Children.Add(What(openSettings));

        foreach (var kind in Enum.GetValues<WidgetKind>())
        {
            var card = new Card(this, kind);
            _cards.Add(card);
            _gallery.Children.Add(card.Root);
        }

        // First, so nobody takes them for the channel's own
        Root.Children.Add(Muted(l["studio.widgets.sample.note"]));
        Root.Children.Add(_gallery);
        _gallery.SizeChanged += (_, e) => Columns(e.NewSize.Width);

        (_opacity, _opacityValue, _arrange) = (new Slider { Minimum = WidgetBoard.LeastOpacity, Maximum = 100, StepFrequency = 5, IsThumbToolTipEnabled = false, Width = 220, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { MinWidth = 48, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right },
            Ui.Button(l["studio.widgets.page.arrange"], center.PlaceAgain, id: "WidgetsArrange"));
        Root.Children.Add(Look());
        Root.Children.Add(Tips());
        PaceChoice.WhileLoaded(Root, center, Show);
        _showing = false;
    }

    public StackPanel Root { get; }

    // ---- The parts ----

    private FrameworkElement What(Action openSettings)
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Heading(_l["studio.widgets.page.shows"]));
        var fields = new Grid { ColumnSpacing = 18, RowSpacing = 12 };
        var pace = new StackPanel { Spacing = 6 };
        pace.Children.Add(Label(_l["studio.widgets.pace.title"]));
        pace.Children.Add(PaceChoice.Box(_center, _l));
        FrameworkElement[] each = [Field("studio.widgets.menu.channel", _channel, "WidgetChannel"), Field("studio.widgets.menu.period", _period, "WidgetPeriod"), pace];
        for (var i = 0; i < each.Length; i++)
        {
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(each[i], i);
            fields.Children.Add(each[i]);
        }

        body.Children.Add(fields);
        body.Children.Add(PaceChoice.Note(_center, _l));
        var settings = new HyperlinkButton { Content = _l["studio.widgets.page.pace.settings"], Padding = new Thickness(0) };
        AutomationProperties.SetAutomationId(settings, "WidgetsOpenSettings");
        settings.Click += (_, _) => openSettings();
        body.Children.Add(settings);

        foreach (var period in WidgetBoard.Periods) _period.Items.Add(WidgetFaces.NameOf(period, _l));
        _period.SelectionChanged += (_, _) =>
        {
            if (!_showing && _period.SelectedIndex >= 0) _center.ChoosePeriod(WidgetBoard.Periods[_period.SelectedIndex]);
        };
        _channel.SelectionChanged += (_, _) =>
        {
            if (_showing || _channel.SelectedIndex < 0) return;
            _center.ChooseChannel(_channel.SelectedIndex == 0 ? null : _channels.ElementAtOrDefault(_channel.SelectedIndex - 1)?.Id);
        };
        return LanternGlass.Card(body);
    }

    private StackPanel Field(string key, ComboBox box, string id)
    {
        AutomationProperties.SetName(box, _l[key]);
        AutomationProperties.SetAutomationId(box, id);
        return new StackPanel { Spacing = 6, Children = { Label(_l[key]), box } };
    }

    private FrameworkElement Look()
    {
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(Heading(_l["studio.widgets.page.look"]));
        var solid = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _opacity, _opacityValue } };
        body.Children.Add(Line(_l["studio.widgets.page.opacity"], _l["studio.widgets.page.opacity.note"], solid, _opacity).Row);
        _opacity.ValueChanged += (_, e) =>
        {
            if (!_showing) _center.SetOpacity((int)Math.Round(e.NewValue));
        };
        body.Children.Add(Switch("studio.widgets.page.shown", "studio.widgets.page.shown.note", b => !b.Hidden, on => _center.Set(WidgetSwitch.Hidden, !on), b => b.Widgets.Count > 0).Row);
        body.Children.Add(Switch("studio.widgets.menu.lock", "studio.widgets.page.lock.note", b => b.Locked, on => _center.Set(WidgetSwitch.Locked, on)).Row);
        body.Children.Add(Switch("studio.widgets.menu.clickThrough", "studio.widgets.page.clickThrough.note", b => b.ClickThrough, on => _center.Set(WidgetSwitch.ClickThrough, on), b => b.Locked).Row);
        body.Children.Add(Switch("studio.widgets.menu.onTop", "studio.widgets.page.onTop.note", b => b.OnTop, on => _center.Set(WidgetSwitch.OnTop, on)).Row);
        if (StartWithWindows.Available) body.Children.Add(Startup());
        return LanternGlass.Card(body, Footer(_arrange));
    }

    private FrameworkElement Startup()
    {
        // The registry is the only record of it: Windows' own Startup apps page changes the same entry
        var on = !_isDemo && StartWithWindows.On;
        TextBlock? note = null;
        (var row, note) = Switch("studio.widgets.page.startup", "studio.widgets.page.startup.note", _ => on, asked =>
        {
            if (!_isDemo && !StartWithWindows.Set(asked))
            {
                note!.Text = _l["studio.widgets.page.startup.refused"];
                Root.DispatcherQueue.TryEnqueue(Show);
                return;
            }

            on = asked;
        }, b => on || b.Widgets.Count > 0);
        return row;
    }

    private FrameworkElement Tips()
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Heading(_l["studio.widgets.page.tips"]));
        foreach (var tip in new[] { "studio.widgets.page.tip1", "studio.widgets.page.tip2", "studio.widgets.page.tip3" }) body.Children.Add(Muted(_l[tip]));
        return LanternGlass.Card(body);
    }

    private (FrameworkElement Row, TextBlock Note) Switch(string titleKey, string noteKey, Func<WidgetBoard, bool> value, Action<bool> set, Func<WidgetBoard, bool>? enabled = null)
    {
        var toggle = new ToggleSwitch { VerticalAlignment = VerticalAlignment.Center }.Labelled(k => _l[k]);
        toggle.Toggled += (_, _) =>
        {
            if (!_showing) set(toggle.IsOn);
        };
        AutomationProperties.SetAutomationId(toggle, titleKey[(titleKey.LastIndexOf('.') + 1)..] + "Widgets");
        _switches.Add((toggle, value, enabled ?? (_ => true)));
        return Line(_l[titleKey], _l[noteKey], toggle, toggle);
    }

    /// <summary>What it is and what it does, and its control at the end of the line.</summary>
    private static (FrameworkElement Row, TextBlock Note) Line(string title, string note, FrameworkElement end, DependencyObject control)
    {
        var name = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        var words = Muted(note);
        AutomationProperties.SetName(control, title + ". " + note);
        var row = new Grid { ColumnSpacing = 18 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, words } });
        Grid.SetColumn(end, 1);
        row.Children.Add(end);
        return (row, words);
    }

    private static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    private static TextBlock Muted(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection, Foreground = LanternGlass.Res("StudioMutedBrush") };

    private static StackPanel Footer(params Button[] buttons)
    {
        var row = Ui.Row();
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    // ---- What is chosen ----

    /// <summary>As many cards beside each other as fit: a picture is not made smaller than it can be read.</summary>
    private void Columns(double width)
    {
        var columns = Math.Clamp((int)((width + 18) / (430 + 18)), 1, 3);
        if (_gallery.ColumnDefinitions.Count == columns) return;
        _gallery.ColumnDefinitions.Clear();
        _gallery.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++) _gallery.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < _cards.Count; i++)
        {
            if (i % columns == 0) _gallery.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_cards[i].Root, i / columns);
            Grid.SetColumn(_cards[i].Root, i % columns);
        }
    }

    private void Show()
    {
        _showing = true;
        try
        {
            var scene = _center.Scene;
            Channels(scene);
            _period.SelectedIndex = WidgetBoard.Periods.ToList().IndexOf(scene.Period);
            if (_sample is null || _sample.Range != scene.Period) _sample = WidgetSample.Snapshot(_l, scene.Period, _now(), _zone);
            foreach (var card in _cards) card.Show(scene, _sample);
            _center.Read(board =>
            {
                _opacity.Value = board.Opacity;
                _opacityValue.Text = _l.Percent(board.Opacity / 100.0);
                foreach (var (toggle, value, enabled) in _switches) (toggle.IsOn, toggle.IsEnabled) = (value(board), enabled(board));
                _arrange.IsEnabled = board.Widgets.Count > 0;
                return 0;
            });
        }
        finally
        {
            _showing = false;
        }
    }

    private void Channels(WidgetScene scene)
    {
        if (!_channels.Select(c => (c.Id, c.Name)).SequenceEqual(scene.Channels.Select(c => (c.Id, c.Name))) || _channel.Items.Count == 0)
        {
            _channels = scene.Channels;
            _channel.Items.Clear();
            _channel.Items.Add(_l["studio.widgets.menu.channel.follow"]);
            foreach (var one in _channels) _channel.Items.Add(one.Name);
        }

        // One that is gone is nothing in the list: the widgets say so, and another can be picked
        _channel.SelectedIndex = scene.ChannelId is { } id ? _channels.ToList().FindIndex(c => c.Id == id) is >= 0 and var at ? at + 1 : -1 : 0;
    }

    /// <summary>One widget: an example of it over a desktop, its sizes, and whether it is on the desktop.</summary>
    private sealed class Card
    {
        private const double Height = 296;
        private static SKImage? _wall;

        private readonly WidgetsPage _page;
        private readonly WidgetKind _kind;
        private readonly Image _picture = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center };
        private readonly Border _frame;
        private readonly Dictionary<WidgetSize, RadioButton> _sizes = [];
        private readonly Button _add, _remove;
        private readonly StackPanel _on;
        private WidgetSize _size = WidgetSize.Medium;
        private (WidgetSnapshot Sample, WidgetSize Size, int Opacity, double Width, double Scale)? _drawn;
        private (WidgetScene Scene, WidgetSnapshot Sample)? _shown;
        private bool _showing;

        public Card(WidgetsPage page, WidgetKind kind)
        {
            (_page, _kind) = (page, kind);
            var l = page._l;
            var name = WidgetFaces.NameOf(kind, l);
            _frame = new Border { CornerRadius = new CornerRadius(12), Height = Height, Child = _picture, HorizontalAlignment = HorizontalAlignment.Stretch };
            _frame.SizeChanged += (_, _) => Draw();

            var sizes = Ui.Row(4);
            foreach (var size in WidgetBoard.SizesOf(kind))
            {
                var choice = new RadioButton { Content = WidgetFaces.NameOf(size, l), GroupName = "widget-size-" + kind, MinWidth = 0, Margin = new Thickness(0, 0, 14, 0) };
                AutomationProperties.SetName(choice, name + ", " + WidgetFaces.NameOf(size, l));
                choice.Checked += (_, _) =>
                {
                    if (_showing) return;
                    _size = size;
                    // Before it is on the desktop the choice is kept here, and goes with it
                    if (page._center.Read(b => b.Find(kind) is not null)) page._center.Resize(kind, size);
                    else Draw();
                };
                _sizes[size] = choice;
                sizes.Children.Add(choice);
            }

            _add = Ui.Button(l["studio.widgets.page.add"], () => page._center.Add(kind, _size), accent: true, name: l.Format("studio.widgets.page.addName", name), id: "WidgetAdd_" + kind);
            _remove = Ui.Button(l["studio.widgets.page.remove"], () => page._center.Remove(kind), name: l.Format("studio.widgets.page.removeName", name), id: "WidgetRemove_" + kind);
            _on = Ui.Row(6);
            _on.VerticalAlignment = VerticalAlignment.Center;
            _on.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = LanternGlass.Res("StudioMutedBrush") });
            _on.Children.Add(new TextBlock { Text = l["studio.widgets.page.on"], VerticalAlignment = VerticalAlignment.Center });

            var title = new TextBlock { Text = name, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
            var end = new Grid { ColumnSpacing = 12 };
            end.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            end.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            end.Children.Add(_on);
            var buttons = new Grid { Children = { _add, _remove } };
            Grid.SetColumn(buttons, 1);
            end.Children.Add(buttons);
            var about = Muted(l["studio.widgets.about." + char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..]]);
            Root = LanternGlass.Card(new StackPanel { Spacing = 10, Children = { _frame, new StackPanel { Spacing = 2, Children = { title, about } }, sizes, end } });
        }

        public FrameworkElement Root { get; }

        public void Show(WidgetScene scene, WidgetSnapshot sample)
        {
            _shown = (scene, sample);
            var place = scene.Places.FirstOrDefault(p => p.Kind == _kind);
            if (place is not null) _size = place.Size;
            _showing = true;
            _sizes[_size].IsChecked = true;
            _showing = false;
            // The button that was pressed goes: the one in its place has the keyboard then
            var hadFocus = _add.FocusState != FocusState.Unfocused || _remove.FocusState != FocusState.Unfocused;
            _add.Visibility = place is null ? Visibility.Visible : Visibility.Collapsed;
            _remove.Visibility = _on.Visibility = place is null ? Visibility.Collapsed : Visibility.Visible;
            if (hadFocus) (place is null ? _add : _remove).Focus(FocusState.Programmatic);
            Draw();
        }

        private void Draw()
        {
            if (_shown is not { } shown || _frame.ActualWidth < 1) return;
            var scale = _frame.XamlRoot?.RasterizationScale ?? 1;
            var next = (shown.Sample, _size, shown.Scene.Opacity, _frame.ActualWidth, scale);
            // Many things change the board; only some of them change this picture
            if (_drawn is { } last && ReferenceEquals(last.Sample, next.Sample) && last == next) return;
            _drawn = next;
            var (width, height) = ((int)Math.Round(_frame.ActualWidth * scale), (int)Math.Round(Height * scale));
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            var wall = _wall ??= WidgetWallpaper.Draw(1280, 720, _page._dark);
            // The part of the picture over the dunes; as much of it as the frame's shape takes
            surface.Canvas.DrawImage(wall, SKRect.Create(300, 250, 920, Math.Min(470, 920f * height / width)), info.Rect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            var face = WidgetFaces.Of(_kind, _size, shown.Sample, _page._l, _page._now(), _page._zone);
            var (w, h) = WidgetPainter.PictureOf(_size);
            // Small and medium at the same scale, so they can be compared; a large one has to be drawn smaller to fit
            var fit = (float)(scale * Math.Min(_size == WidgetSize.Large ? Height / h : 0.92, _frame.ActualWidth / w));
            using var widget = WidgetPainter.Render(face, new WidgetLook(_page._dark, shown.Scene.Opacity / 100f), fit);
            surface.Canvas.DrawImage(widget, (width - w * fit) / 2, (height - h * fit) / 2);
            using var picture = surface.Snapshot();
            using var pixels = picture.PeekPixels();
            var bitmap = new WriteableBitmap(width, height);
            pixels.GetPixelSpan().ToArray().CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();
            _picture.Source = bitmap;
            AutomationProperties.SetName(_picture, _page._l["studio.widgets.sample.note"] + " " + face.Spoken);
        }
    }
}
