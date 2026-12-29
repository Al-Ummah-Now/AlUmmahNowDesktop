using System.Diagnostics;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio settings (Lantern Glass cards): Light or Dark (no "System"), language, the signed-in
/// accounts, the watched folder, and the version. Only what Studio already stores or does.
/// Light/Dark applies at once; a new language needs a restart, offered in a banner.
/// </summary>
public sealed class SettingsPage
{
    private readonly Localizer _l;
    private readonly StudioShellViewModel _shell;
    private readonly UploadsViewModel _uploads;
    private readonly Gtk.Box _accounts = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Label _watch = Ui.Label("");
    private readonly Gtk.Button _stopWatching;
    private readonly Adw.Banner _restart;

    public SettingsPage(Localizer l, AppSettings settings, SettingsStore store, StudioShellViewModel shell, UploadsViewModel uploads,
        Func<Task<string?>> chooseFolder, Func<StudioAccount, Task> signOut, string version, UpdateViews updates, ITelemetryService telemetry)
    {
        _l = l;
        _shell = shell;
        _uploads = uploads;

        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(18);
        page.SetMarginBottom(24);
        _restart = Adw.Banner.New(l["studio.settings.restart"]);
        _restart.SetButtonLabel(l["studio.settings.restartNow"]);
        _restart.OnButtonClicked += (_, _) => Restart();
        page.Append(_restart);

        var columns = Gtk.Box.New(Gtk.Orientation.Horizontal, 20);
        columns.SetHomogeneous(true);
        var left = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        var right = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        columns.Append(left);
        columns.Append(right);
        page.Append(columns);

        // Theme: Light or Dark, applied at once.
        var dark = settings.Theme != ThemePreference.Light;
        left.Append(Choice(l["settings.theme"], new[] { (l["settings.theme.light"], !dark), (l["settings.theme.dark"], dark) }, i =>
        {
            settings.Theme = i == 0 ? ThemePreference.Light : ThemePreference.Dark;
            store.Save(settings);
            Adw.StyleManager.GetDefault().SetColorScheme(i == 0 ? Adw.ColorScheme.ForceLight : Adw.ColorScheme.ForceDark);
        }));

        // Language: follow the device or use a fixed language, after a restart.
        left.Append(Choice(l["settings.language"], l.LanguageLabels().Select((label, i) => (label, i == AppLanguage.Index(settings.Language))).ToArray(), i =>
        {
            settings.Language = AppLanguage.Choices[i];
            store.Save(settings);
            _restart.SetRevealed(l.ResolveLanguage(settings.Language) != l.Language);
        }));

        // Only while the server's switch is on
        var updatesCard = Ui.Card(updates.SectionBody, updates.SectionActions);
        left.Append(updatesCard);
        updates.UseSection(updatesCard);
        // Upload speed, after Updates: the cards above keep their place (the update shots see them unscrolled).
        left.Append(SpeedCard(settings, store));

        var about = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        about.Append(Ui.CardTitle(l["studio.settings.about"]));
        about.Append(Ui.Label(l["studio.name"]));
        about.Append(Ui.Label(l.Format("studio.settings.version", l.Version(version)), dim: true));
        left.Append(Ui.Card(about));

        // Accounts: each person, Sign out; Add another account in the footer.
        var accountsBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        accountsBody.Append(Ui.CardTitle(l[IdentityMenu.AccountsHeadingKey]));
        _accounts.AddCssClass("boxed-list-rows");
        accountsBody.Append(_accounts);
        right.Append(Ui.Card(accountsBody, Ui.Button(l["studio.shell.addAccount"], () => _ = _shell.SignInAsync(SignInMode.AddAccount))));

        var crashBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        crashBody.Append(Ui.CardTitle(l["settings.crashReports.title"]));
        var reports = Gtk.Switch.New();
        reports.SetActive(settings.SendCrashReports);
        reports.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "active") return;
            settings.SendCrashReports = reports.GetActive();
            store.Save(settings);
            if (!settings.SendCrashReports) DesktopCrashReports.DiscardPending();
        };
        crashBody.Append(UpdateViews.SwitchRow(reports, l["settings.crashReports"]));
        crashBody.Append(Ui.Label(l["settings.crashReports.note"], dim: true));
        right.Append(Ui.Card(crashBody));

        // Diagnostics: off until turned on; turning it off deletes what was kept.
        right.Append(Choice(l["settings.telemetry"], new[] { (l["settings.telemetry.off"], !settings.TelemetryEnabled), (l["settings.telemetry.on"], settings.TelemetryEnabled) }, i =>
        {
            settings.TelemetryEnabled = i == 1;
            store.Save(settings);
            telemetry.SetEnabled(settings.TelemetryEnabled);
        }, l["settings.telemetry.note"]));

        // The watched folder: Stop watching and Choose folder in the footer.
        var watchBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        watchBody.Append(Ui.CardTitle(l["studio.upload.watch"]));
        watchBody.Append(_watch);
        var watchActions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _stopWatching = Ui.Button(l["studio.upload.stopWatching"], () =>
        {
            _uploads.Watch(null);
            settings.WatchFolder = null;
            store.Save(settings);
        }, "flat");
        watchActions.Append(_stopWatching);
        watchActions.Append(Ui.Button(l["studio.settings.chooseFolder"], async () =>
        {
            if (await chooseFolder() is not { } path) return;
            _uploads.Watch(path);
            settings.WatchFolder = path;
            store.Save(settings);
        }));
        right.Append(Ui.Card(watchBody, watchActions));

        Root = Gtk.ScrolledWindow.New();
        Root.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        Root.SetChild(page);

        _shell.PropertyChanged += (_, _) => RenderAccounts(signOut);
        _uploads.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UploadsViewModel.WatchFolder)) RenderWatch();
        };
        RenderAccounts(signOut);
        RenderWatch();
    }

    public Gtk.ScrolledWindow Root { get; }

    private Gtk.Widget SpeedCard(AppSettings settings, SettingsStore store)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(_l["studio.settings.speed.title"]));
        body.Append(Ui.Label(_l["studio.settings.speed.note"], dim: true));
        var speeds = _uploads.Speeds;
        var syncing = false;
        void Save(UploadSpeeds next)
        {
            if (syncing) return;
            settings.UploadSpeeds = next.ToSettings();
            store.Save(settings);
            _uploads.Speeds = next;
        }

        var hash = Spin(UploadSpeeds.MaxHash, speeds.Hash, v => Save(_uploads.Speeds with { Hash = v }));
        var encode = Spin(UploadSpeeds.MaxEncode, speeds.Encode, v => Save(_uploads.Speeds with { Encode = v }));
        var upload = Spin(UploadSpeeds.MaxUpload, speeds.Upload, v => Save(_uploads.Speeds with { Upload = v }));
        body.Append(SpeedRow(_l["studio.settings.speed.hash"], hash, UploadSpeeds.MaxHash));
        // Pre-encode only where this computer can encode
        if (_uploads.PreEncodeAvailable) body.Append(SpeedRow(_l["studio.settings.speed.encode"], encode, UploadSpeeds.MaxEncode));
        body.Append(SpeedRow(_l["studio.settings.speed.upload"], upload, UploadSpeeds.MaxUpload));
        body.Append(Ui.Label(_l["studio.settings.speed.transcribe"], dim: true));

        var reset = Ui.Button(_l["studio.settings.speed.reset"], () =>
        {
            syncing = true;
            hash.SetValue(UploadSpeeds.DefaultHash);
            encode.SetValue(UploadSpeeds.DefaultEncode);
            upload.SetValue(UploadSpeeds.DefaultUpload);
            syncing = false;
            Save(UploadSpeeds.Default);
        });
        return Ui.Card(body, reset);
    }

    private Gtk.Widget SpeedRow(string label, Gtk.SpinButton spin, int max)
    {
        var row = Ui.Labelled(label, spin);
        var range = Ui.Label(_l.Format("studio.settings.speed.range", _l.Number(1), _l.Number(max)), dim: true);
        row.Append(range);
        return row;
    }

    /// <summary>A 1–max spinner in the UI's digits; typed ٠–٩ are read back (GTK's own parser only knows 0–9).</summary>
    private Gtk.SpinButton Spin(int max, int value, Action<int> changed)
    {
        var spin = Gtk.SpinButton.NewWithRange(1, max, 1);
        spin.SetUpdatePolicy(Gtk.SpinButtonUpdatePolicy.IfValid);
        spin.OnOutput += (s, _) =>
        {
            s.SetText(_l.Number((long)Math.Round(s.GetValue())));
            return true;
        };
        spin.OnInput += (s, _) =>
        {
            if (int.TryParse(Localizer.NormalizeDigits(s.GetText()), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var typed))
            {
                s.SetValue(typed);
            }

            return -1; // GTK_INPUT_ERROR: the value is set above, then shown again through OnOutput.
        };
        // Numeric mode drops ٠–٩; OnInput parses both kinds of digits instead.
        spin.SetNumeric(false);
        spin.SetValue(value);
        spin.OnValueChanged += (s, _) => changed((int)Math.Round(s.GetValue()));
        return spin;
    }

    /// <summary>A card with a heading and one choice among options (radio buttons).</summary>
    private static Gtk.Widget Choice(string title, (string Label, bool On)[] options, Action<int> picked, string? note = null)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(title));
        Gtk.CheckButton? first = null;
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            var option = Gtk.CheckButton.NewWithLabel(options[i].Label);
            if (first == null) first = option;
            else option.SetGroup(first);
            option.SetActive(options[i].On);
            option.OnToggled += (_, _) =>
            {
                if (option.GetActive()) picked(index);
            };
            body.Append(option);
        }
        if (note != null) body.Append(Ui.Label(note, dim: true));

        return Ui.Card(body);
    }

    private void RenderAccounts(Func<StudioAccount, Task> signOut)
    {
        Ui.Clear(_accounts);
        var people = IdentityMenu.Accounts(_shell.AccountList, _shell.ActiveAccount, a => _shell.NameOf(a), k => _l[k], _l.Separator);
        foreach (var r in people)
        {
            var account = _shell.AccountList.First(a => a.UserId == r.Id);
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.Append(Ui.Avatar(r.Initials, null, 32, person: true));
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            text.SetHexpand(true);
            text.SetValign(Gtk.Align.Center);
            var name = Ui.Label(r.Name);
            name.AddCssClass("heading");
            text.Append(name);
            var tag = Ui.Label(r.Tag, dim: true);
            tag.AddCssClass("caption");
            text.Append(tag);
            row.Append(text);
            var button = Ui.QuietButton(_l["auth.signOut"], () => _ = signOut(account));
            button.AddCssClass("danger");
            Ui.Named(button, _l.Format("studio.shell.signOutOf", r.Name));
            button.SetValign(Gtk.Align.Center);
            row.Append(button);
            _accounts.Append(row);
        }
    }

    private void RenderWatch()
    {
        _watch.SetText(_uploads.WatchFolder is { } f ? _l.Format("studio.upload.watchingFolder", Localizer.IsolatePath(f)) : _l["studio.settings.noWatch"]);
        _stopWatching.SetVisible(_uploads.WatchFolder != null);
    }

    /// <summary>Starts a new Studio and quits this one (the language is read at start-up).</summary>
    /// <summary>Ends this Studio and starts it again, for what is read at the start.</summary>
    internal static void Restart()
    {
        var path = Environment.ProcessPath;
        if (path == null) return;
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        // Run through the dotnet host: pass the app's own assembly again.
        if (Path.GetFileNameWithoutExtension(path) == "dotnet" && typeof(SettingsPage).Assembly.Location is { Length: > 0 } dll) start.ArgumentList.Add(dll);
        Process.Start(start);
        Gio.Application.GetDefault()?.Quit();
    }
}
