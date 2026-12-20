using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Islamic;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Native;

namespace AlUmmahNow.Linux;

/// <summary>
/// The Islamic features (E21 21.1 and 21.2) behind the viewer's own switch in Settings: the Home prayer strip, the
/// prayer card with the numeric Qibla (no compass on desktop), the Time for salah card on the paused player, the Hijri
/// date beside a full date, and the Ramadan rail in season. Nothing shows unless the master switch is on.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The views' own styles (the Fawanees tokens are loaded by Program).</summary>
    internal const string IslamicCss = """
        .islamic-strip { background-color: @fanous_surface_raised; border: 1px solid @fanous_outline; border-radius: 12px; padding: 8px 12px 8px 16px; }
        .islamic-next { background-color: @fanous_surface_raised; border: 1px solid @fanous_primary_edge; border-radius: 10px; }
        .islamic-row { padding: 10px 14px; }
        button.islamic-open { padding: 18px; font-weight: normal; }
        .islamic-segments > button:checked { background-color: @fanous_primary; color: @fanous_on_primary; }
        button.islamic-resume { padding: 12px 24px; border-radius: 999px; font-size: 18px; }
        .islamic-salah { background-color: @fanous_surface; border: 1px solid @fanous_primary_edge; border-radius: 16px; padding: 24px 32px; color: @fanous_text_primary; }
        .islamic-accent { color: @fanous_primary; }
        .islamic-link { color: @fanous_link; font-weight: 600; }
        .islamic-strong { font-weight: 600; }
        .islamic-big { font-size: 28px; font-weight: 700; }
        .islamic-title { font-size: 26px; font-weight: 700; }
        .islamic-small { font-size: 13px; }
        .islamic-credit { padding: 2px 0; min-height: 0; }
        .islamic-divider { background-color: @fanous_divider; min-height: 1px; }
        """;

    private IslamicPreferences? _islamicPreferences;
    private readonly SalahPause _salah = new();

    /// <summary>CI's gate for the player scenes; "" when the player is as the scene asks.</summary>
    internal string IslamicWrong => DemoIslamic.Wrong(_salah, Watch);

    private IslamicPreferences IslamicPreferences => _islamicPreferences ??= DemoIslamic.Preferences(DemoIslamic.Scene);

    /// <summary>The Islamic view model, or null where there is none (a launch without the city proxy has nothing to show yet).</summary>
    private IslamicViewModel? Islamic => DemoIslamic.ViewModel(_localizer, IslamicPreferences);

    private static Gtk.Label IslamicText(string text, params string[] classes)
    {
        var label = Gtk.Label.New(text);
        label.SetHalign(Gtk.Align.Start);
        label.SetXalign(0);
        label.SetWrap(true);
        label.SetWrapMode(Pango.WrapMode.WordChar);
        foreach (var c in classes) label.AddCssClass(c);
        return label;
    }

    private static Gtk.Widget IslamicDivider()
    {
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        line.AddCssClass("islamic-divider");
        return line;
    }

    /// <summary>A settings row: its words at the start, its control at the end, an optional note under the words.</summary>
    private static Gtk.Widget SettingRow(string title, string? note, Gtk.Widget? control, Gtk.Widget? below = null)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        row.SetMarginTop(10);
        row.SetMarginBottom(10);
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        words.SetHexpand(true);
        words.SetValign(Gtk.Align.Center);
        words.Append(IslamicText(title, "islamic-strong"));
        if (note != null) words.Append(IslamicText(note, "dim-label", "islamic-small"));
        if (below != null)
        {
            below.SetMarginTop(8);
            words.Append(below);
        }

        row.Append(words);
        if (control != null)
        {
            control.SetValign(Gtk.Align.Center);
            row.Append(control);
        }

        return row;
    }

    private Gtk.Switch IslamicSwitch(bool on, Action<bool> set)
    {
        var toggle = Gtk.Switch.New();
        toggle.SetActive(on);
        toggle.SetValign(Gtk.Align.Center);
        toggle.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "active" || toggle.GetActive() == on) return;
            set(toggle.GetActive());
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, () => { Render(); return false; });
        };
        return toggle;
    }

    private static Gtk.Box SettingsCard()
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        card.AddCssClass("update-card");
        card.AddCssClass("update-settings");
        return card;
    }

    /// <summary>Settings' one row for the Islamic features; it opens their own page.</summary>
    private Gtk.Widget? BuildIslamicRow()
    {
        if (Islamic is not { ShowSettings: true }) return null;
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        words.SetHexpand(true);
        words.Append(IslamicText(_localizer["islamic.settings.title"], "title-4"));
        words.Append(IslamicText(_localizer["islamic.settings.subtitle"], "dim-label", "islamic-small"));
        row.Append(words);
        var chevron = Gtk.Image.NewFromIconName("aun-pan-end-symbolic");
        chevron.SetValign(Gtk.Align.Center);
        row.Append(chevron);
        var open = Gtk.Button.New();
        open.SetChild(row);
        foreach (var c in new[] { "flat", "update-card", "update-settings", "islamic-open" }) open.AddCssClass(c);
        open.OnClicked += (_, _) => _navigator.Push(new Route.IslamicSettings());
        return open;
    }

    /// <summary>The Islamic features page: the master switch, and with it on the rows whose admin feature is on.</summary>
    private Gtk.Widget BuildIslamicSettings()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowSettings) return StateMessage("state.empty", false);
        var p = vm.Preferences;
        var card = SettingsCard();

        var master = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        words.SetHexpand(true);
        words.Append(IslamicText(_localizer["islamic.settings.title"], "title-4"));
        words.Append(IslamicText(_localizer["islamic.settings.subtitle"], "dim-label", "islamic-small"));
        master.Append(words);
        master.Append(IslamicSwitch(p.Enabled, on => p.Enabled = on));
        card.Append(master);

        void Add(Gtk.Widget row)
        {
            card.Append(IslamicDivider());
            card.Append(row);
        }

        if (vm.ShowPrayerRows)
        {
            card.Append(Spacer(Gtk.Box.New(Gtk.Orientation.Vertical, 0), 8));
            var city = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            city.Append(IslamicText(_localizer["islamic.settings.city"], "islamic-strong"));
            var cityName = IslamicText(vm.CityName, "dim-label");
            city.Append(cityName);
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.Append(Gtk.Button.NewWithLabel(_localizer["islamic.settings.city.change"]));
            actions.Append(Gtk.Button.NewWithLabel(_localizer["islamic.settings.city.locate"]));
            var cityRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
            cityRow.SetMarginTop(10);
            cityRow.SetMarginBottom(10);
            var cityWords = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            cityWords.SetHexpand(true);
            cityWords.SetValign(Gtk.Align.Center);
            cityWords.Append(city);
            cityWords.Append(IslamicText(_localizer["islamic.settings.city.note"], "dim-label", "islamic-small"));
            cityRow.Append(cityWords);
            actions.SetValign(Gtk.Align.Center);
            cityRow.Append(actions);
            Add(cityRow);

            var methods = vm.MethodChoices;
            var method = BuildSelector("islamic.settings.method", methods.Select(m => m.Label).ToArray(),
                Math.Max(0, methods.ToList().FindIndex(m => m.Id == p.CalculationMethod)), i => p.CalculationMethod = methods[i].Id);
            Add(SettingRow(_localizer["islamic.settings.method"], null, method));

            var standard = Gtk.ToggleButton.NewWithLabel(_localizer["islamic.asr.standard"]);
            var hanafi = Gtk.ToggleButton.NewWithLabel(_localizer["islamic.asr.hanafi"]);
            hanafi.SetGroup(standard);
            (p.AsrMethod == "hanafi" ? hanafi : standard).SetActive(true);
            hanafi.OnToggled += (_, _) => p.AsrMethod = hanafi.GetActive() ? "hanafi" : "standard";
            var asr = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            asr.AddCssClass("linked");
            asr.AddCssClass("islamic-segments");
            asr.Append(standard);
            asr.Append(hanafi);
            Add(SettingRow(_localizer["islamic.settings.asr"], _localizer["islamic.asr.note"], asr));

            var reminders = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
            foreach (var prayer in IslamicPreferences.FivePrayers)
            {
                var box = Gtk.CheckButton.NewWithLabel(vm.PrayerName(prayer));
                box.SetActive(p.Reminders.Contains(prayer));
                box.OnToggled += (_, _) =>
                {
                    if (box.GetActive()) p.Reminders.Add(prayer);
                    else p.Reminders.Remove(prayer);
                };
                reminders.Append(box);
            }

            Add(SettingRow(_localizer["islamic.settings.reminders"], _localizer["islamic.settings.reminders.note"], null, reminders));
            Add(SettingRow(_localizer["islamic.settings.pause"], _localizer["islamic.settings.pause.note"],
                IslamicSwitch(p.PauseAtPrayer, on => p.PauseAtPrayer = on)));
        }

        if (vm.ShowQiblaRow)
            Add(SettingRow(_localizer["islamic.settings.qibla"], vm.City != null ? vm.QiblaBearing : null,
                IslamicSwitch(p.Qibla, on => p.Qibla = on)));

        if (vm.ShowHijriRow)
        {
            Add(SettingRow(_localizer["islamic.settings.hijri"], vm.Hijri, IslamicSwitch(p.HijriDate, on => p.HijriDate = on)));
            if (p.HijriDate)
            {
                var shifts = IslamicPreferences.HijriShifts;
                var shift = BuildSelector("islamic.settings.hijri.shift", shifts.Select(vm.ShiftLabel).ToArray(),
                    Array.IndexOf(shifts, p.HijriShiftDays), i =>
                    {
                        p.HijriShiftDays = shifts[i];
                        GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, () => { Render(); return false; });
                    });
                Add(SettingRow(_localizer["islamic.settings.hijri.shift"], null, shift));
            }
        }

        if (vm.ShowRamadanRow)
            Add(SettingRow(_localizer["islamic.settings.ramadan"], _localizer["islamic.settings.ramadan.note"],
                IslamicSwitch(p.RamadanMode, on => p.RamadanMode = on)));
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(18);
        page.SetMarginBottom(24);
        page.Append(IslamicText(_localizer["islamic.settings.title"], "islamic-title"));
        page.Append(card);
        var scroller = Gtk.ScrolledWindow.New();
        scroller.SetVexpand(true);
        scroller.SetChild(page);
        return scroller;
    }

    private static Gtk.Widget Spacer(Gtk.Box box, int height)
    {
        box.SetSizeRequest(-1, height);
        return box;
    }

    /// <summary>Home's strip: the next prayer, its time and how long until it, and the city. It opens the prayer card.</summary>
    private Gtk.Widget? BuildPrayerStrip()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowStrip) return null;
        var strip = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        strip.AddCssClass("islamic-strip");
        var icon = Gtk.Image.NewFromIconName("aun-alarm-symbolic");
        icon.AddCssClass("islamic-accent");
        strip.Append(icon);
        var line = IslamicText(vm.StripText, "islamic-strong");
        line.SetWrap(false);
        line.SetHexpand(true);
        strip.Append(line);
        var open = Gtk.Button.NewWithLabel(_localizer["islamic.card.title"]);
        open.AddCssClass("flat");
        open.AddCssClass("islamic-link");
        open.OnClicked += (_, _) => _navigator.Push(new Route.PrayerTimes());
        strip.Append(open);
        return strip;
    }

    /// <summary>The Ramadan rail: only in season with Ramadan mode on. The ifṭar and suhoor line, then the season's videos.</summary>
    private Gtk.Widget? BuildRamadanRail()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowRamadan) return null;
        if (_home.RamadanRail?.Items is not { Count: > 0 } items) return null;
        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        column.Append(IslamicText(_localizer["islamic.ramadan.title"], "title-3"));
        column.Append(IslamicText(vm.RamadanLine));
        var grid = Gtk.Grid.New();
        grid.SetColumnHomogeneous(true);
        grid.SetColumnSpacing(14);
        for (var i = 0; i < RailColumns; i++)
            grid.Attach(i < items.Count ? BuildCard(items[i]) : Gtk.Box.New(Gtk.Orientation.Vertical, 0), i, 0, 1, 1);
        column.Append(grid);
        return column;
    }

    /// <summary>The prayer card: five prayers and sunrise with the next one marked, the Hijri date, the method and its
    /// credit, and the Qibla as a number (a desktop has no compass).</summary>
    private Gtk.Widget BuildPrayerTimes()
    {
        var vm = Islamic;
        if (vm == null || !vm.ShowStrip) return StateMessage("state.empty", false);
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(18);
        page.SetMarginBottom(24);
        page.Append(IslamicText(_localizer["islamic.card.title"], "islamic-title"));

        var times = SettingsCard();
        times.SetSpacing(4);
        times.SetValign(Gtk.Align.Start);
        times.Append(IslamicText(vm.CityName, "title-4"));
        var date = IslamicText(_localizer.Join(_localizer.FullDate(vm.Day!.Date), vm.ShowHijri ? vm.Hijri : null), "dim-label");
        date.SetMarginBottom(10);
        times.Append(date);
        foreach (var row in vm.Rows)
        {
            var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            line.AddCssClass("islamic-row");
            var name = IslamicText(row.Name, row.IsNext ? "islamic-strong" : row.IsSunrise ? "dim-label" : "body");
            name.SetHexpand(true);
            line.Append(name);
            if (row.IsNext)
            {
                var next = Gtk.Label.New(_localizer.Join(_localizer["islamic.card.next"], vm.Countdown));
                next.AddCssClass("islamic-link");
                next.AddCssClass("islamic-small");
                line.Append(next);
            }

            var time = Gtk.Label.New(row.Time);
            time.SetSizeRequest(84, -1);
            time.SetXalign(1);
            if (row.IsNext) time.AddCssClass("islamic-strong");
            if (row.IsSunrise) time.AddCssClass("dim-label");
            line.Append(time);
            if (row.IsNext) line.AddCssClass("islamic-next");
            times.Append(line);
        }

        var method = IslamicText(vm.MethodName, "dim-label", "islamic-small");
        method.SetMarginTop(8);
        times.Append(method);
        var credit = Gtk.LinkButton.NewWithLabel("https://aladhan.com", _localizer["islamic.card.credit"]);
        credit.SetHalign(Gtk.Align.Start);
        credit.AddCssClass("islamic-credit");
        credit.OnActivateLink += (_, _) =>
        {
            new ShellBrowserLauncher().Open(new Uri("https://aladhan.com"));
            return true;
        };
        times.Append(credit);
        times.Append(IslamicText(_localizer["islamic.card.notice"], "dim-label", "islamic-small"));

        // Side by side in a wide window, one above the other in a narrow one.
        var cards = Gtk.FlowBox.New();
        cards.SetSelectionMode(Gtk.SelectionMode.None);
        cards.SetHomogeneous(false);
        cards.SetMaxChildrenPerLine(2);
        cards.SetColumnSpacing(18);
        cards.SetRowSpacing(18);
        cards.SetValign(Gtk.Align.Start);
        times.SetSizeRequest(440, -1);
        cards.Append(times);
        if (vm.ShowQibla)
        {
            var qibla = SettingsCard();
            qibla.SetSpacing(6);
            qibla.SetValign(Gtk.Align.Start);
            qibla.SetSizeRequest(300, -1);
            qibla.Append(IslamicText(_localizer["islamic.qibla.title"], "title-4"));
            qibla.Append(IslamicText(vm.QiblaBearing, "islamic-big"));
            qibla.Append(IslamicText(vm.CityName, "dim-label"));
            cards.Append(qibla);
        }

        for (var child = cards.GetFirstChild(); child != null; child = child.GetNextSibling())
        {
            child.SetValign(Gtk.Align.Start);
            child.SetCanFocus(false);
        }

        page.Append(cards);
        var scroller = Gtk.ScrolledWindow.New();
        scroller.SetVexpand(true);
        scroller.SetChild(page);
        return scroller;
    }

    /// <summary>The video's own date, and that day's Hijri date after it while the viewer shows Hijri dates.</summary>
    private Gtk.Widget? WatchDate(WatchViewModel watch)
    {
        var vm = Islamic;
        if (vm == null || !vm.Preferences.Enabled) return null;
        return vm.VideoDate(watch.Video?.PublishedAt) is { } date ? IslamicText(date, "dim-label") : null;
    }

    /// <summary>
    /// The Time for salah card over the paused player. "Resume later" closes it and leaves the video paused, its place
    /// saved, with Resume over the player; "Keep watching" closes it and plays on. It pauses once, never resumes by
    /// itself and never plays adhan audio. Returns what each change of the player runs.
    /// </summary>
    private Action IslamicPlayer(Gtk.Overlay overlay, WatchViewModel watch)
    {
        var vm = Islamic;
        if (vm == null || !vm.Preferences.Enabled || !vm.Preferences.PauseAtPrayer || DemoIslamic.SalahAfterSeconds is not { } after) return () => { };
        var prayer = DemoIslamic.SalahPrayer;
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.AddCssClass("islamic-salah");
        card.SetHalign(Gtk.Align.Center);
        card.SetValign(Gtk.Align.Center);
        var icon = Gtk.Image.NewFromIconName("aun-alarm-symbolic");
        icon.SetPixelSize(28);
        icon.AddCssClass("islamic-accent");
        card.Append(icon);
        var title = Gtk.Label.New(vm.SalahTitle(prayer));
        title.AddCssClass("islamic-title");
        card.Append(title);
        var detail = Gtk.Label.New(_localizer.Join(vm.SalahDetail(prayer), _localizer["islamic.salah.body"]));
        detail.AddCssClass("dim-label");
        detail.SetWrap(true);
        detail.SetJustify(Gtk.Justification.Center);
        detail.SetMaxWidthChars(40);
        card.Append(detail);
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        actions.SetHalign(Gtk.Align.Center);
        actions.SetMarginTop(8);
        var later = Gtk.Button.NewWithLabel(_localizer["islamic.salah.resume"]);
        later.AddCssClass("suggested-action");
        var keep = Gtk.Button.NewWithLabel(_localizer["islamic.salah.keep"]);
        actions.Append(later);
        actions.Append(keep);
        card.Append(actions);

        var resumeContent = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        resumeContent.Append(Gtk.Image.NewFromIconName("aun-media-playback-start-symbolic"));
        resumeContent.Append(Gtk.Label.New(_localizer["islamic.salah.resumeNow"]));
        var resume = Gtk.Button.New();
        resume.SetChild(resumeContent);
        resume.AddCssClass("suggested-action");
        resume.AddCssClass("islamic-resume");
        resume.SetHalign(Gtk.Align.Center);
        resume.SetValign(Gtk.Align.Center);

        void Show()
        {
            card.SetVisible(_salah.Step == SalahStep.Card);
            resume.SetVisible(_salah.Step == SalahStep.Resume);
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

        later.OnClicked += (_, _) => ResumeLater();
        keep.OnClicked += (_, _) => Continue();
        resume.OnClicked += (_, _) => Continue();
        overlay.AddOverlay(card);
        overlay.AddOverlay(resume);
        return () =>
        {
            if (watch.Position >= after && _salah.TryPause(watch.IsPlaying))
            {
                watch.TogglePlay();
                if (DemoIslamic.SalahAnswer is { } isLater)
                    GLib.Functions.TimeoutAdd(0, 1500, () =>
                    {
                        if (isLater) ResumeLater();
                        else Continue();
                        return false;
                    });
            }

            _salah.PlayerChanged(watch.IsPlaying);
            Show();
        };
    }
}
