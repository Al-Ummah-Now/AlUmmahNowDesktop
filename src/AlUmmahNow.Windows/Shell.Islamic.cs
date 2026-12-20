using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Islamic;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.Contrast;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using FontWeights = Microsoft.UI.Text.FontWeights;

namespace AlUmmahNow.Windows;

/// <summary>
/// The Islamic features (E21 21.1 and 21.2) behind the viewer's own switch in Settings: the Home prayer strip, the
/// prayer card with the numeric Qibla (no compass on desktop), the Time for salah card on the paused player, the Hijri
/// date beside a full date, and the Ramadan rail in season. Nothing shows unless the master switch is on.
/// </summary>
public sealed partial class Shell
{
    private IslamicPreferences? _islamicPreferences;
    private readonly SalahPause _salah = new();

    /// <summary>CI's gate for the player scenes; "" when the player is as the scene asks.</summary>
    internal string IslamicWrong => DemoIslamic.Wrong(_salah, Watch);

    private IslamicPreferences IslamicPreferences => _islamicPreferences ??= DemoIslamic.Preferences(DemoIslamic.Scene);

    /// <summary>The Islamic view model, or null where there is none (a launch without the city proxy has nothing to show yet).</summary>
    private IslamicViewModel? Islamic => DemoIslamic.ViewModel(_localizer, IslamicPreferences);

    private SolidColorBrush Muted => ViewerTheme.Brush("TextSecondary", IsDark, HighContrastRole.Text);

    private TextBlock IslamicText(string text, double size = 14, bool strong = false, bool muted = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        TextReadingOrder = TextReadingOrder.UseFlowDirection,
        Foreground = muted ? Muted : ViewerTheme.Brush("TextPrimary", IsDark, HighContrastRole.Text),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A settings row: its words at the start, its control at the end, an optional note under the words.</summary>
    private FrameworkElement SettingRow(string title, string? note, FrameworkElement? control, FrameworkElement? below = null)
    {
        var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 10, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(IslamicText(title, 15, strong: true));
        if (note != null) words.Children.Add(IslamicText(note, 13, muted: true));
        if (below != null)
        {
            below.Margin = new Thickness(0, 8, 0, 0);
            words.Children.Add(below);
        }

        row.Children.Add(words);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
        }

        return row;
    }

    private ToggleSwitch IslamicSwitch(string name, bool on, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsOn = on, MinWidth = 0 }.Labelled(k => _localizer[k]);
        AutomationName(toggle, name);
        toggle.Toggled += (_, _) =>
        {
            set(toggle.IsOn);
            Render();
        };
        return toggle;
    }

    private Border Divider() => new()
    {
        Height = 1,
        Background = ViewerTheme.Brush("Divider", IsDark, HighContrastRole.Text),
    };

    /// <summary>Settings' one row for the Islamic features; it opens their own page.</summary>
    private FrameworkElement? BuildIslamicRow()
    {
        if (Islamic is not { ShowSettings: true }) return null;
        var words = new StackPanel { Spacing = 2 };
        words.Children.Add(IslamicText(_localizer["islamic.settings.title"], 18, strong: true));
        words.Children.Add(IslamicText(_localizer["islamic.settings.subtitle"], 13, muted: true));
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(words);
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 14, MirroredWhenRightToLeft = true, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chevron, 1);
        row.Children.Add(chevron);
        var open = new Button
        {
            Content = row,
            Padding = new Thickness(18),
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationName(open, _localizer["islamic.settings.title"]);
        open.Click += (_, _) => _navigator.Push(new Route.IslamicSettings());
        var card = (Border)Updates.Card(open);
        card.Padding = new Thickness(0);
        return card;
    }

    /// <summary>The Islamic features page: the master switch, and with it on the rows whose admin feature is on.</summary>
    private FrameworkElement BuildIslamicSettings()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowSettings) return Message("state.empty", false);
        var p = vm.Preferences;
        var body = new StackPanel { Spacing = 0 };

        var heading = IslamicText(_localizer["islamic.settings.title"], 18, strong: true);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var master = new Grid { ColumnSpacing = 16 };
        master.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        master.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { Spacing = 2 };
        words.Children.Add(heading);
        words.Children.Add(IslamicText(_localizer["islamic.settings.subtitle"], 13, muted: true));
        master.Children.Add(words);
        var masterSwitch = IslamicSwitch(_localizer["islamic.settings.title"], p.Enabled, on => p.Enabled = on);
        masterSwitch.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(masterSwitch, 1);
        master.Children.Add(masterSwitch);
        body.Children.Add(master);

        void Add(FrameworkElement row)
        {
            body.Children.Add(Divider());
            body.Children.Add(row);
        }

        if (vm.ShowPrayerRows)
        {
            body.Children.Add(new Border { Height = 8 });
            var cityActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            cityActions.Children.Add(new Button { Content = _localizer["islamic.settings.city.change"] });
            cityActions.Children.Add(new Button { Content = _localizer["islamic.settings.city.locate"] });
            var city = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            city.Children.Add(IslamicText(_localizer["islamic.settings.city"], 15, strong: true));
            city.Children.Add(IslamicText(vm.CityName, 15, muted: true));
            var cityRow = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 10, 0, 10) };
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var cityWords = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            cityWords.Children.Add(city);
            cityWords.Children.Add(IslamicText(_localizer["islamic.settings.city.note"], 13, muted: true));
            cityRow.Children.Add(cityWords);
            cityActions.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cityActions, 1);
            cityRow.Children.Add(cityActions);
            Add(cityRow);

            var methods = vm.MethodChoices;
            var method = Selector("islamic.settings.method", methods.Select(m => m.Label).ToList(),
                Math.Max(0, methods.ToList().FindIndex(m => m.Id == p.CalculationMethod)), i => p.CalculationMethod = methods[i].Id);
            method.MinWidth = 260;
            method.MaxWidth = 380;
            Add(SettingRow(_localizer["islamic.settings.method"], null, method));

            var asr = Segmented(_localizer["islamic.settings.asr"], new[] { _localizer["islamic.asr.standard"], _localizer["islamic.asr.hanafi"] },
                p.AsrMethod == "hanafi" ? 1 : 0, i => p.AsrMethod = i == 1 ? "hanafi" : "standard");
            Add(SettingRow(_localizer["islamic.settings.asr"], _localizer["islamic.asr.note"], asr));

            var reminders = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var prayer in IslamicPreferences.FivePrayers)
            {
                var box = new CheckBox { Content = vm.PrayerName(prayer), IsChecked = p.Reminders.Contains(prayer), MinWidth = 0, Padding = new Thickness(6, 5, 10, 0) };
                box.Checked += (_, _) => p.Reminders.Add(prayer);
                box.Unchecked += (_, _) => p.Reminders.Remove(prayer);
                reminders.Children.Add(box);
            }

            Add(SettingRow(_localizer["islamic.settings.reminders"], _localizer["islamic.settings.reminders.note"], null, reminders));
            Add(SettingRow(_localizer["islamic.settings.pause"], _localizer["islamic.settings.pause.note"],
                IslamicSwitch(_localizer["islamic.settings.pause"], p.PauseAtPrayer, on => p.PauseAtPrayer = on)));
        }

        if (vm.ShowQiblaRow)
            Add(SettingRow(_localizer["islamic.settings.qibla"], vm.City != null ? vm.QiblaBearing : null,
                IslamicSwitch(_localizer["islamic.settings.qibla"], p.Qibla, on => p.Qibla = on)));

        if (vm.ShowHijriRow)
        {
            Add(SettingRow(_localizer["islamic.settings.hijri"], vm.Hijri,
                IslamicSwitch(_localizer["islamic.settings.hijri"], p.HijriDate, on => p.HijriDate = on)));
            if (p.HijriDate)
            {
                var shifts = IslamicPreferences.HijriShifts;
                var shift = Selector("islamic.settings.hijri.shift", shifts.Select(vm.ShiftLabel).ToList(),
                    Array.IndexOf(shifts, p.HijriShiftDays), i =>
                    {
                        p.HijriShiftDays = shifts[i];
                        Render();
                    });
                shift.MinWidth = 160;
                Add(SettingRow(_localizer["islamic.settings.hijri.shift"], null, shift));
            }
        }

        if (vm.ShowRamadanRow)
            Add(SettingRow(_localizer["islamic.settings.ramadan"], _localizer["islamic.settings.ramadan.note"],
                IslamicSwitch(_localizer["islamic.settings.ramadan"], p.RamadanMode, on => p.RamadanMode = on)));

        var page = new StackPanel { Spacing = 18, Padding = new Thickness(24, 18, 24, 24) };
        var title = IslamicText(_localizer["islamic.settings.title"], 26, strong: true);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        page.Children.Add(title);
        page.Children.Add(Updates.Card(body));
        return new ScrollViewer { Content = page };
    }

    /// <summary>One of two choices, side by side.</summary>
    private FrameworkElement Segmented(string name, IReadOnlyList<string> labels, int selected, Action<int> choose)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationName(row, name);
        var parts = new List<ToggleButton>();
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var part = new ToggleButton
            {
                Content = labels[i],
                IsChecked = i == selected,
                MinWidth = 96,
                // The corners are in the page's direction: the grid that mirrors the row mirrors them too
                CornerRadius = new CornerRadius(i == 0 ? 6 : 0, i == labels.Count - 1 ? 6 : 0, i == labels.Count - 1 ? 6 : 0, i == 0 ? 6 : 0),
            };
            part.Click += (_, _) =>
            {
                foreach (var other in parts) other.IsChecked = other == part;
                choose(index);
            };
            parts.Add(part);
            row.Children.Add(part);
        }

        return row;
    }

    /// <summary>Home's strip: the next prayer, its time and how long until it, and the city. It opens the prayer card.</summary>
    private FrameworkElement? BuildPrayerStrip()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowStrip) return null;
        var strip = new Grid { ColumnSpacing = 14 };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = "", FontSize = 18, Foreground = ViewerTheme.Brush("Primary", IsDark, HighContrastRole.Text) };
        strip.Children.Add(icon);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        line.Children.Add(IslamicText(vm.StripText, 16, strong: true));
        Grid.SetColumn(line, 1);
        strip.Children.Add(line);
        var open = new HyperlinkButton { Content = _localizer["islamic.card.title"], Padding = new Thickness(8, 4, 8, 4) };
        open.Click += (_, _) => _navigator.Push(new Route.PrayerTimes());
        Grid.SetColumn(open, 2);
        strip.Children.Add(open);
        return new Border
        {
            Child = strip,
            Padding = new Thickness(16, 10, 12, 10),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = ViewerTheme.Brush("Outline", IsDark, HighContrastRole.Text),
            Background = ViewerTheme.Brush("SurfaceRaised", IsDark, HighContrastRole.Window),
        };
    }

    /// <summary>The Ramadan rail: only in season with Ramadan mode on. The ifṭar and suhoor line, then the season's videos.</summary>
    private FrameworkElement? BuildRamadanRail()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowRamadan) return null;
        if (Home.RamadanRail?.Items is not { Count: > 0 } items) return null;
        var column = new StackPanel { Spacing = 10 };
        column.Children.Add(new TextBlock { Text = _localizer["islamic.ramadan.title"], FontSize = 20, FontWeight = FontWeights.SemiBold });
        column.Children.Add(IslamicText(vm.RamadanLine, 15));
        var grid = new Grid { ColumnSpacing = 14 };
        for (var i = 0; i < RailColumns; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i >= items.Count) continue;
            var card = BuildCard(items[i]);
            Grid.SetColumn(card, i);
            grid.Children.Add(card);
        }

        column.Children.Add(grid);
        return column;
    }

    /// <summary>The prayer card: five prayers and sunrise with the next one marked, the Hijri date, the method and its
    /// credit, and the Qibla as a number (a desktop has no compass).</summary>
    private FrameworkElement BuildPrayerTimes()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowStrip) return Message("state.empty", false);
        var page = new StackPanel { Spacing = 18, Padding = new Thickness(24, 18, 24, 24) };
        var title = IslamicText(_localizer["islamic.card.title"], 26, strong: true);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        page.Children.Add(title);

        var times = new StackPanel { Spacing = 4 };
        var place = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 10) };
        place.Children.Add(IslamicText(vm.CityName, 18, strong: true));
        place.Children.Add(IslamicText(_localizer.Join(_localizer.FullDate(vm.Day!.Date), vm.ShowHijri ? vm.Hijri : null), 14, muted: true));
        times.Children.Add(place);
        foreach (var row in vm.Rows)
        {
            var line = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 10, 14, 10) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(IslamicText(row.Name, 16, strong: row.IsNext, muted: row.IsSunrise));
            if (row.IsNext)
            {
                var next = IslamicText(_localizer.Join(_localizer["islamic.card.next"], vm.Countdown), 13, strong: true);
                next.Foreground = ViewerTheme.Brush("Link", IsDark, HighContrastRole.Text);
                Grid.SetColumn(next, 1);
                line.Children.Add(next);
            }

            var time = IslamicText(row.Time, 16, strong: row.IsNext, muted: row.IsSunrise);
            time.MinWidth = 84;
            time.TextAlignment = TextAlignment.End;
            Grid.SetColumn(time, 2);
            line.Children.Add(time);
            times.Children.Add(row.IsNext
                ? new Border
                {
                    Child = line,
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    BorderBrush = ViewerTheme.Brush("PrimaryEdge", IsDark, HighContrastRole.Highlight),
                    Background = ViewerTheme.Brush("SurfaceRaised", IsDark, HighContrastRole.Window),
                }
                : line);
        }

        times.Children.Add(new Border { Height = 6 });
        times.Children.Add(IslamicText(vm.MethodName, 13, muted: true));
        var credit = new HyperlinkButton { Content = _localizer["islamic.card.credit"], Padding = new Thickness(0, 2, 0, 2) };
        credit.Click += (_, _) => new ShellBrowserLauncher().Open(new Uri("https://aladhan.com"));
        times.Children.Add(credit);
        times.Children.Add(IslamicText(_localizer["islamic.card.notice"], 13, muted: true));
        var timesCard = Updates.Card(times);

        var cards = new Grid { ColumnSpacing = 18, RowSpacing = 18 };
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cards.Children.Add(timesCard);
        FrameworkElement? qiblaCard = null;
        if (vm.ShowQibla)
        {
            var qibla = new StackPanel { Spacing = 6 };
            var qiblaTitle = IslamicText(_localizer["islamic.qibla.title"], 18, strong: true);
            AutomationProperties.SetHeadingLevel(qiblaTitle, AutomationHeadingLevel.Level2);
            qibla.Children.Add(qiblaTitle);
            qibla.Children.Add(IslamicText(vm.QiblaBearing, 28, strong: true));
            qibla.Children.Add(IslamicText(vm.CityName, 14, muted: true));
            qiblaCard = Updates.Card(qibla);
            qiblaCard.VerticalAlignment = VerticalAlignment.Top;
            cards.Children.Add(qiblaCard);
        }

        // Side by side in a wide window, one above the other in a narrow one.
        // The page's width decides (the grid's own would follow its cards): the cards share up to 1040 px.
        page.SizeChanged += (_, e) =>
        {
            var width = Math.Max(0, e.NewSize.Width - 48);
            cards.Width = Math.Min(1040, width);
            var wide = width >= 760;
            cards.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
            cards.ColumnSpacing = wide ? 18 : 0;
            if (qiblaCard != null)
            {
                Grid.SetColumn(qiblaCard, wide ? 1 : 0);
                Grid.SetRow(qiblaCard, wide ? 0 : 1);
            }
        };
        cards.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(cards);
        return new ScrollViewer { Content = page };
    }

    /// <summary>The video's own date, and that day's Hijri date after it while the viewer shows Hijri dates.</summary>
    private FrameworkElement? WatchDate(WatchViewModel watch)
    {
        var vm = Islamic;
        if (vm == null || !vm.Preferences.Enabled) return null;
        return vm.VideoDate(watch.Video?.PublishedAt) is { } date ? IslamicText(date, 14, muted: true) : null;
    }

    /// <summary>
    /// The Time for salah card over the paused player. "Resume later" closes it and leaves the video paused, its place
    /// saved, with Resume over the player; "Keep watching" closes it and plays on. It pauses once, never resumes by
    /// itself and never plays adhan audio. Returns what each change of the player runs.
    /// </summary>
    private Action IslamicPlayer(Grid surface, WatchViewModel watch)
    {
        var vm = Islamic;
        if (vm == null || !vm.Preferences.Enabled || !vm.Preferences.PauseAtPrayer || DemoIslamic.SalahAfterSeconds is not { } after) return () => { };
        var prayer = DemoIslamic.SalahPrayer;
        var card = new StackPanel { Spacing = 10 };
        card.Children.Add(new FontIcon { Glyph = "\uE823", FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = ViewerTheme.Brush("Primary", IsDark, HighContrastRole.Text) });
        var title = IslamicText(vm.SalahTitle(prayer), 26, strong: true);
        title.TextAlignment = TextAlignment.Center;
        card.Children.Add(title);
        var detail = IslamicText(_localizer.Join(vm.SalahDetail(prayer), _localizer["islamic.salah.body"]), 14, muted: true);
        detail.TextAlignment = TextAlignment.Center;
        card.Children.Add(detail);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        var later = new Button { Content = _localizer["islamic.salah.resume"], Style = ViewerTheme.AccentButton };
        var keep = new Button { Content = _localizer["islamic.salah.keep"] };
        actions.Children.Add(later);
        actions.Children.Add(keep);
        card.Children.Add(actions);
        var box = new Border
        {
            Child = card,
            Padding = new Thickness(32, 24, 32, 24),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            BorderBrush = ViewerTheme.Brush("PrimaryEdge", IsDark, HighContrastRole.Text),
            Background = ViewerTheme.Brush("Surface", IsDark, HighContrastRole.Window),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 460,
        };
        AutomationProperties.SetName(box, vm.SalahTitle(prayer));
        var resumeContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        resumeContent.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = 18 });
        resumeContent.Children.Add(new TextBlock { Text = _localizer["islamic.salah.resumeNow"], FontSize = 18, FontWeight = FontWeights.SemiBold });
        var resume = new Button
        {
            Content = resumeContent,
            Style = ViewerTheme.AccentButton,
            Padding = new Thickness(24, 12, 24, 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationName(resume, _localizer["islamic.salah.resumeNow"]);

        void Show()
        {
            box.Visibility = _salah.Step == SalahStep.Card ? Visibility.Visible : Visibility.Collapsed;
            resume.Visibility = _salah.Step == SalahStep.Resume ? Visibility.Visible : Visibility.Collapsed;
        }

        void ResumeLater()
        {
            SampleHistory(flush: true);
            _salah.ResumeLater();
            Show();
        }

        void Continue()
        {
            _salah.Continue();
            if (!watch.IsPlaying) watch.TogglePlay();
            Show();
        }

        later.Click += (_, _) => ResumeLater();
        keep.Click += (_, _) => Continue();
        resume.Click += (_, _) => Continue();
        surface.Children.Add(box);
        surface.Children.Add(resume);
        return () =>
        {
            if (watch.Position >= after && _salah.TryPause(watch.IsPlaying))
            {
                watch.TogglePlay();
                if (DemoIslamic.SalahAnswer is { } isLater) CrashLog.Observe(AnswerAsync(isLater), "answer the salah card");
            }

            _salah.PlayerChanged(watch.IsPlaying);
            Show();
        };

        async Task AnswerAsync(bool isLater)
        {
            await Task.Delay(1500);
            if (isLater) ResumeLater();
            else Continue();
        }
    }
}
