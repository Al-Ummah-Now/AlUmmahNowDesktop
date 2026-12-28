using System.Runtime.InteropServices.WindowsRuntime;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using AlUmmahNow.Studio.WindowsApp.Widgets;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The desktop widgets: what is on the desktop by channel, sets and single ones to add with an example of each, and how they
/// update, look and behave. Every choice applies at once, so the page has no Save.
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
    private readonly Grid _setRow = new() { ColumnSpacing = 18, RowSpacing = 18 };
    private readonly List<SetCard> _sets = [];
    private readonly ScreenChoice _screen;
    /// <summary>One block for each channel, beside each other where there is room: with many widgets, the sets below stay near</summary>
    private readonly Grid _list = new() { ColumnSpacing = 36, RowSpacing = 14 };
    private readonly Slider _opacity;
    private readonly TextBlock _opacityValue;
    private readonly Button _arrange;
    private readonly List<(ToggleSwitch Switch, Func<WidgetBoard, bool> Value, Func<WidgetBoard, bool> Enabled)> _switches = [];
    private readonly WidgetSnapshot _sample;

    /// <summary>What the list was made of: figures come often, and change nothing in it</summary>
    private string? _listed;

    /// <summary>The first picture of this run is drawn: the ones after it take a few milliseconds each.</summary>
    private Task? _ready;

    /// <summary>What is set here is what is chosen already.</summary>
    private bool _showing = true;

    /// <param name="now">The app's clock, for the dates of the examples</param>
    public WidgetsPage(Localizer l, WidgetCenter center, bool dark, bool isDemo, Func<DateTimeOffset> now, TimeZoneInfo? zone, Action openSettings)
    {
        (_l, _center, _dark, _isDemo, _now, _zone) = (l, center, dark, isDemo, now, zone);
        Root = new StackPanel { Spacing = 18, Padding = new Thickness(16, 4, 16, 8) };
        Root.Children.Add(Muted(l["studio.widgets.page.intro"]));
        _sample = WidgetSample.Snapshot(l, AnalyticsRangePreset.Days28, now(), zone);
        Root.Children.Add(LanternGlass.Card(new StackPanel { Spacing = 12, Children = { Heading(l["studio.widgets.page.on"]), _list } }));

        _list.SizeChanged += (_, e) => Columns(_list, e.NewSize.Width, _list.Children.Count);
        _screen = new ScreenChoice(center, l, Heading(l["studio.widgets.screen.title"]), Muted);
        Root.Children.Add(_screen.Root);
        Root.Children.Add(new StackPanel { Spacing = 2, Children = { Heading(l["studio.widgets.page.sets"]), Muted(l["studio.widgets.page.sets.note"]) } });
        foreach (var set in Enum.GetValues<WidgetSet>())
        {
            var card = new SetCard(this, set);
            _sets.Add(card);
            _setRow.Children.Add(card.Root);
        }

        Root.Children.Add(_setRow);
        _setRow.SizeChanged += (_, e) => Columns(_setRow, e.NewSize.Width);

        foreach (var kind in Enum.GetValues<WidgetKind>())
        {
            var card = new Card(this, kind);
            _cards.Add(card);
            _gallery.Children.Add(card.Root);
        }

        // First, so nobody takes them for the channel's own
        Root.Children.Add(new StackPanel { Spacing = 2, Children = { Heading(l["studio.widgets.page.one"]), Muted(l["studio.widgets.sample.note"]) } });
        Root.Children.Add(_gallery);
        _gallery.SizeChanged += (_, e) => Columns(_gallery, e.NewSize.Width);
        Root.Children.Add(Pace(openSettings));

        (_opacity, _opacityValue, _arrange) = (new Slider { Minimum = WidgetBoard.LeastOpacity, Maximum = 100, StepFrequency = 5, IsThumbToolTipEnabled = false, Width = 220, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { MinWidth = 48, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right },
            Ui.Button(l["studio.widgets.page.arrange"], center.PlaceAgain, id: "WidgetsArrange"));
        Root.Children.Add(Look());
        Root.Children.Add(Tips());
        PaceChoice.WhileLoaded(Root, center, Show);
        _showing = false;
    }

    public StackPanel Root { get; }

    /// <summary>CI: the examples are on the page.</summary>
    public bool IsSettled => _sets.All(s => s.IsDrawn) && _cards.All(c => c.IsDrawn);

    /// <summary>
    /// The first drawing loads the drawing library. On a PC that had just started, that took up to 7 seconds in which the
    /// whole window stood still, so it happens away from the window's thread.
    /// </summary>
    private Task ReadyAsync()
    {
        if (_ready is not null) return _ready;
        var face = WidgetFaces.Of(Enum.GetValues<WidgetKind>()[0], WidgetSize.Medium, _sample, _l, _now(), _zone);
        return _ready = Task.Run(() =>
        {
            Preview.Wall(_dark);
            WidgetPainter.Render(face, new WidgetLook(_dark, 1), 1).Dispose();
        });
    }

    // ---- The parts ----

    private FrameworkElement Pace(Action openSettings)
    {
        var box = PaceChoice.Box(_center, _l);
        (box.HorizontalAlignment, box.MinWidth) = (HorizontalAlignment.Left, 280);
        var settings = new HyperlinkButton { Content = _l["studio.widgets.page.pace.settings"], Padding = new Thickness(0) };
        AutomationProperties.SetAutomationId(settings, "WidgetsOpenSettings");
        settings.Click += (_, _) => openSettings();
        return LanternGlass.Card(new StackPanel { Spacing = 12, Children = { Heading(_l["studio.widgets.pace.title"]), box, PaceChoice.Note(_center, _l), settings } });
    }

    // ---- What is on the desktop ----

    private void List(WidgetScene scene)
    {
        var now = string.Join('\n', scene.Channels.Select(c => $"{c.Id} {c.Name} {c.SeesAnalytics} {c.SeesLive} {c.Picture}").Concat(scene.Places.Select(p => $"{p.Id} {p.Kind} {p.Size} {p.Period} {p.ChannelId} {p.Waits}")));
        if (now == _listed) return;
        _listed = now;
        // The keyboard stays where it was: on the same widget, or where the one that left was
        var focused = Root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is Control { Tag: string tag } ? tag : null;
        _list.Children.Clear();
        if (scene.Places.Count == 0) _list.Children.Add(Muted(_l["studio.widgets.page.empty"]));
        foreach (var group in scene.Groups)
        {
            var body = new StackPanel { Spacing = 4 };
            if (scene.Several || group.Places.Any(p => p.ChannelId is not null)) body.Children.Add(GroupHead(group));
            foreach (var place in group.Places.OrderBy(p => p.Kind)) body.Children.Add(PlaceRow(scene, group, place));
            _list.Children.Add(body);
        }

        _list.ColumnDefinitions.Clear();
        Columns(_list, _list.ActualWidth, _list.Children.Count);

        if (focused is null) return;
        var controls = _list.Children.OfType<StackPanel>().SelectMany(g => g.Children.OfType<Grid>()).SelectMany(g => g.Children.OfType<Control>()).ToList();
        (controls.FirstOrDefault(c => (string?)c.Tag == focused) ?? controls.LastOrDefault())?.Focus(FocusState.Programmatic);
    }

    private Grid GroupHead(WidgetGroupOf group)
    {
        var name = group.Follows ? _l["studio.widgets.menu.channel.follow"] : group.Channel?.Name ?? _l["studio.widgets.gone.title"];
        var text = new TextBlock { Text = name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level3);
        var all = new Button { Content = _l["studio.widgets.page.removeAll"], Tag = "all " + (group.Channel?.Id ?? (group.Follows ? "follow" : "gone")), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(all, _l.Format("studio.widgets.page.removeAllName", name));
        AutomationProperties.SetAutomationId(all, "WidgetsRemoveAll");
        var ids = group.Places.Select(p => p.Id).ToList();
        var flyout = Menu(_l["studio.widgets.page.removeAll.ask"], out var body);
        body.Children.Add(Ui.Button(_l["studio.widgets.page.removeAll"], () =>
        {
            flyout.Hide();
            _center.Remove(ids);
        }, accent: true, id: "WidgetsRemoveAllYes"));
        all.Flyout = flyout;
        // One is removed by its own button
        all.Visibility = ids.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        return Across(Face(group.Channel), text, all);
    }

    private Grid PlaceRow(WidgetScene scene, WidgetGroupOf group, WidgetPlace place)
    {
        var name = WidgetFaces.NameOf(place.Kind, _l);
        var spoken = WidgetFaces.TitleOf(place, group.Places, _l);
        var about = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }, Muted(_l.Join(WidgetFaces.NameOf(place.Size, _l), WidgetBoard.HasPeriod(place.Kind) ? WidgetFaces.NameOf(place.Period, _l) : null)) } };
        if (place.Waits) about.Children.Add(new TextBlock { Text = _l["studio.widgets.page.waits"], TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") });

        var menu = new MenuFlyout { Placement = _l.IsRtl ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var size in WidgetBoard.SizesOf(place.Kind)) menu.Items.Add(Choice(WidgetFaces.NameOf(size, _l), size == place.Size, () => _center.Resize(place.Id, size)));
        if (scene.Several || place.ChannelId is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Choice(_l["studio.widgets.menu.channel.follow"], place.ChannelId is null, () => _center.ChooseChannel(place.Id, null)));
            foreach (var one in scene.Channels)
            {
                var item = Choice(one.Name, one.Id == place.ChannelId, () => _center.ChooseChannel(place.Id, one.Id));
                item.IsEnabled = one.Sees(place.Kind);
                menu.Items.Add(item);
            }
        }

        if (WidgetBoard.HasPeriod(place.Kind))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var period in WidgetBoard.Periods) menu.Items.Add(Choice(WidgetFaces.NameOf(period, _l), period == place.Period, () => _center.ChoosePeriod(place.Id, period)));
        }

        var change = new DropDownButton { Content = _l["studio.widgets.page.change"], Flyout = menu, Tag = "change " + place.Id, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(change, _l.Format("studio.widgets.page.changeName", spoken));
        AutomationProperties.SetAutomationId(change, "WidgetChange");
        var remove = Ui.Button(_l["studio.widgets.page.remove"], () => _center.Remove(place.Id), name: _l.Format("studio.widgets.page.removeName", spoken), id: "WidgetRemove");
        (remove.Tag, remove.VerticalAlignment) = ("remove " + place.Id, VerticalAlignment.Center);
        return Across(null, about, change, remove);

        static ToggleMenuFlyoutItem Choice(string text, bool on, Action pick)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = on };
            item.Click += (_, _) => pick();
            return item;
        }
    }

    /// <summary>A line of the list: a picture's width, the words, and the buttons at its end.</summary>
    private static Grid Across(FrameworkElement? picture, FrameworkElement words, params FrameworkElement[] end)
    {
        var row = new Grid { ColumnSpacing = 10, MinHeight = 44 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(picture is null ? 0 : 32) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (picture is not null) row.Children.Add(picture);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        foreach (var one in end)
        {
            Grid.SetColumn(one, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(one);
        }

        return row;
    }

    /// <summary>A channel's logo; the sign of Studio for the one that is open there, whichever it is.</summary>
    private static FrameworkElement Face(WidgetChannel? channel) => channel is { } c
        ? LanternGlass.Avatar(Initials.For(c.Name), c.Picture?.AbsoluteUri, 32, person: false)
        : new FontIcon { Glyph = "\uE8AB", FontSize = 18, Foreground = LanternGlass.Res("StudioMutedBrush"), VerticalAlignment = VerticalAlignment.Center };

    // ---- For which channel ----

    private Flyout Menu(string title, out StackPanel body)
    {
        body = new StackPanel { Spacing = 4, MinWidth = 260, FlowDirection = _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        body.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(8, 6, 8, 6) });
        return new Flyout { Content = body, FlyoutPresenterStyle = StudioWindow.MenuStyle(), Placement = FlyoutPlacementMode.Bottom };
    }

    /// <summary>Asks at the button that was pressed. Somebody with one channel is not asked.</summary>
    /// <param name="can">Whether there is something to add for it; null is the one open in Studio</param>
    /// <param name="pick">With null for the one open in Studio</param>
    private void Ask(FrameworkElement at, Func<WidgetChannel?, bool> can, Action<string?> pick)
    {
        var channels = _center.Scene.Channels;
        if (channels.Count < 2)
        {
            pick(null);
            return;
        }

        var flyout = Menu(_l["studio.widgets.page.which"], out var body);
        foreach (var channel in channels.Append(null))
        {
            var words = new TextBlock { Text = channel?.Name ?? _l["studio.widgets.menu.channel.follow"], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var choice = new Button
            {
                Content = Across(Face(channel), words), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(0), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), IsEnabled = can(channel),
            };
            AutomationProperties.SetName(choice, words.Text);
            AutomationProperties.SetAutomationId(choice, "WidgetFor_" + (channel?.Id ?? "open"));
            choice.Click += (_, _) =>
            {
                flyout.Hide();
                pick(channel?.Id);
            };
            body.Children.Add(choice);
        }

        flyout.ShowAt(at);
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
    private static void Columns(Grid grid, double width, int most = 3)
    {
        var columns = Math.Clamp((int)((width + grid.ColumnSpacing) / (430 + grid.ColumnSpacing)), 1, Math.Clamp(most, 1, 3));
        if (grid.ColumnDefinitions.Count == columns) return;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < grid.Children.Count; i++)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow((FrameworkElement)grid.Children[i], i / columns);
            Grid.SetColumn((FrameworkElement)grid.Children[i], i % columns);
        }
    }

    private void Show()
    {
        _showing = true;
        try
        {
            var scene = _center.Scene;
            List(scene);
            _screen.Show(scene);
            foreach (var card in _sets) card.Show(scene);
            foreach (var card in _cards) card.Show(scene);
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

    /// <summary>Examples over a piece of a desktop, drawn as they are drawn there.</summary>
    private sealed class Preview
    {
        private const double Height = 296;
        private static SKImage? _wall;

        private readonly WidgetsPage _page;
        private readonly Image _picture = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center };
        private (string Of, int Opacity, double Width, double Scale)? _drawn;
        private IReadOnlyList<(WidgetKind Kind, WidgetSize Size)> _what = [];
        private int _opacity = WidgetBoard.DefaultOpacity;
        private bool _waits;

        public Preview(WidgetsPage page)
        {
            _page = page;
            Root = new Border { CornerRadius = new CornerRadius(12), Height = Height, Child = _picture, HorizontalAlignment = HorizontalAlignment.Stretch };
            Root.SizeChanged += (_, _) => Draw();
        }

        public Border Root { get; }

        public bool IsDrawn => _drawn is not null;

        public static SKImage Wall(bool dark) => _wall ??= WidgetWallpaper.Draw(1280, 720, dark);

        public void Show(IReadOnlyList<(WidgetKind Kind, WidgetSize Size)> what, int opacity)
        {
            (_what, _opacity) = (what, opacity);
            Draw();
        }

        private async Task DrawAfterAsync(Task ready)
        {
            _waits = true;
            try { await ready; }
            finally { _waits = false; }
            Draw();
        }

        private void Draw()
        {
            if (_what.Count == 0 || Root.ActualWidth < 1) return;
            if (_page.ReadyAsync() is { IsCompletedSuccessfully: false } ready)
            {
                if (!_waits) Ui.Observe(DrawAfterAsync(ready), "draw the first widget");
                return;
            }

            var scale = Root.XamlRoot?.RasterizationScale ?? 1;
            var next = (string.Join(',', _what), _opacity, Root.ActualWidth, scale);
            // Many things change the board; only some of them change this picture
            if (_drawn == next) return;
            _drawn = next;
            var (width, height) = ((int)Math.Round(Root.ActualWidth * scale), (int)Math.Round(Height * scale));
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            var wall = Wall(_page._dark);
            // The part of the picture over the dunes; as much of it as the frame's shape takes
            surface.Canvas.DrawImage(wall, SKRect.Create(300, 250, 920, Math.Min(470, 920f * height / width)), info.Rect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

            // A set as it is laid out on a desktop, one by itself in the middle
            var boxes = WidgetPlacer.Together(_what.Select(w => w.Size).ToList(), new ScreenArea("", new PixelBox(0, 0, 2 * 480 + 32, 4 * 240 + 32), 1, Primary: false), [], iconsAtRight: true).OfType<PixelBox>().ToList();
            var (left, top) = (boxes.Min(b => b.X), boxes.Min(b => b.Y));
            var (w, h) = (boxes.Max(b => b.Right) - left + 2 * WidgetPainter.Halo, boxes.Max(b => b.Bottom) - top + 2 * WidgetPainter.Halo);
            // Small and medium at the same scale, so they can be compared; a large one has to be drawn smaller to fit
            var fit = (float)(scale * Math.Min(Math.Min(0.92, Height / h), Root.ActualWidth / w));
            var spoken = new List<string> { _page._l["studio.widgets.sample.note"] };
            foreach (var ((kind, size), box) in _what.Zip(boxes))
            {
                var face = WidgetFaces.Of(kind, size, _page._sample, _page._l, _page._now(), _page._zone);
                spoken.Add(_what.Count == 1 ? face.Spoken : face.Label);
                using var widget = WidgetPainter.Render(face, new WidgetLook(_page._dark, _opacity / 100f), fit);
                surface.Canvas.DrawImage(widget, (width - w * fit) / 2 + (box.X - left) * fit, (height - h * fit) / 2 + (box.Y - top) * fit);
            }

            using var picture = surface.Snapshot();
            using var pixels = picture.PeekPixels();
            var bitmap = new WriteableBitmap(width, height);
            pixels.GetPixelSpan().ToArray().CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();
            _picture.Source = bitmap;
            AutomationProperties.SetName(_picture, string.Join(" ", spoken));
        }
    }

    private static FrameworkElement CardOf(Preview preview, string name, string about, FrameworkElement? choices, FrameworkElement state, Button add)
    {
        var title = new TextBlock { Text = name, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
        var end = new Grid { ColumnSpacing = 12 };
        end.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        end.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        end.Children.Add(state);
        Grid.SetColumn(add, 1);
        end.Children.Add(add);
        var body = new StackPanel { Spacing = 10, Children = { preview.Root, new StackPanel { Spacing = 2, Children = { title, Muted(about) } } } };
        if (choices is not null) body.Children.Add(choices);
        body.Children.Add(end);
        return LanternGlass.Card(body);
    }

    /// <summary>A mark, and what is on the desktop of it.</summary>
    private static (StackPanel Root, TextBlock Text) There()
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var row = Ui.Row(6);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = LanternGlass.Res("StudioMutedBrush") });
        row.Children.Add(text);
        return (row, text);
    }

    /// <summary>A set: what it looks like on the desktop, and one button that adds all of it for a channel.</summary>
    private sealed class SetCard
    {
        private readonly WidgetsPage _page;
        private readonly WidgetSet _set;
        private readonly Preview _preview;
        private readonly Button _add;
        private readonly StackPanel _there;

        public SetCard(WidgetsPage page, WidgetSet set)
        {
            (_page, _set, _preview) = (page, set, new Preview(page));
            var l = page._l;
            var name = WidgetFaces.NameOf(set, l);
            _add = Ui.Button(l["studio.widgets.page.sets.add"], () => page.Ask(_add!, Can, channel => page._center.Add(set, channel)), accent: true, name: l.Format("studio.widgets.page.sets.addName", name), id: "WidgetSet_" + set);
            (_there, var text) = There();
            text.Text = l["studio.widgets.page.sets.there"];
            Root = CardOf(_preview, name, l["studio.widgets.set." + set.ToString().ToLowerInvariant() + ".about"], null, _there, _add);
        }

        public FrameworkElement Root { get; }

        public bool IsDrawn => _preview.IsDrawn;

        private bool Can(WidgetChannel? channel) => _page._center.Missing(_set, channel?.Id).Count > 0;

        public void Show(WidgetScene scene)
        {
            _preview.Show(WidgetBoard.PartsOf(_set), scene.Opacity);
            var can = Can(null) || (scene.Several && scene.Channels.Any(Can));
            _add.IsEnabled = can;
            _there.Visibility = can ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>One widget: an example of it over a desktop, its sizes, and how many of it are on the desktop.</summary>
    private sealed class Card
    {
        private readonly WidgetsPage _page;
        private readonly WidgetKind _kind;
        private readonly Preview _preview;
        private readonly Button _add;
        private readonly StackPanel _there;
        private readonly TextBlock _count;
        private WidgetSize _size = WidgetSize.Medium;

        public Card(WidgetsPage page, WidgetKind kind)
        {
            (_page, _kind, _preview) = (page, kind, new Preview(page));
            var l = page._l;
            var name = WidgetFaces.NameOf(kind, l);
            var sizes = Ui.Row(4);
            foreach (var size in WidgetBoard.SizesOf(kind))
            {
                var choice = new RadioButton { Content = WidgetFaces.NameOf(size, l), GroupName = "widget-size-" + kind, MinWidth = 0, Margin = new Thickness(0, 0, 14, 0), IsChecked = size == _size };
                AutomationProperties.SetName(choice, name + ", " + WidgetFaces.NameOf(size, l));
                choice.Checked += (_, _) =>
                {
                    _size = size;
                    Show(page._center.Scene);
                };
                sizes.Children.Add(choice);
            }

            _add = Ui.Button(l["studio.widgets.page.add"], () => page.Ask(_add!, c => c?.Sees(kind) != false, channel => page._center.Add(kind, _size, channel)), accent: true, name: l.Format("studio.widgets.page.addName", name), id: "WidgetAdd_" + kind);
            (_there, _count) = There();
            Root = CardOf(_preview, name, l["studio.widgets.about." + char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..]], sizes, _there, _add);
        }

        public FrameworkElement Root { get; }

        public bool IsDrawn => _preview.IsDrawn;

        public void Show(WidgetScene scene)
        {
            _preview.Show([(_kind, _size)], scene.Opacity);
            var count = scene.Places.Count(p => p.Kind == _kind);
            _count.Text = _page._l.Format("studio.widgets.page.count", _page._l.Number(count));
            _there.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
