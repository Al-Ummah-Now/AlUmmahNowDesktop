using AlUmmahNow.Updates.Views;
using System.Globalization;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Upload: stage videos or a folder, set values for all of them, upload, and follow the queue.
/// Queue rows are updated in place so keyboard focus stays where it was.
/// </summary>
public sealed class UploadPage
{
    private readonly Localizer _l;
    private readonly UploadsViewModel _vm;
    private readonly StudioShellViewModel _shell;
    private readonly Gtk.Window _window;
    private readonly Gtk.Box _staged = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Label _stagedTitle = Ui.Label("");
    private readonly Gtk.Label _alreadyUploaded = Ui.Label("", dim: true);
    // A control on a staged row that had the focus before the rows were drawn again (a caption language just chosen)
    private (string Path, string Control)? _refocus;
    private readonly Gtk.Button _start = Gtk.Button.NewWithLabel("");
    private readonly Gtk.Button _clear;
    private readonly Gtk.Label _dropText = Ui.Label("");
    private readonly Gtk.Box _stagedCard;
    private readonly Gtk.Box _queue = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    // Rows with nothing to show are hidden: an empty box or blank label still takes the page spacing.
    private readonly Gtk.Box _watchRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Box _stagedActions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _queueEmpty;
    private readonly Gtk.Label _heldNote = Ui.Label("", dim: true);
    private readonly Gtk.Button _holdToggle = Gtk.Button.NewWithLabel("");
    private readonly Gtk.Button _pauseAll = Gtk.Button.NewWithLabel("");
    private Gtk.Widget? _queueTitle;
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Label _watching = Ui.Label("", dim: true);
    private readonly Gtk.Button _stopWatching;
    private readonly Gtk.Box _playlists = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private SchedulePick? _pick;
    private SchedulePicker? _picker;
    private readonly Gtk.Grid _page;
    private readonly Gtk.SpinButton _scheduleEvery = Gtk.SpinButton.NewWithRange(0, 24 * 30, 1);
    private readonly Gtk.Box _scheduleRow = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.CheckButton _recursive;
    private readonly Dictionary<string, QueueRow> _rows = new();
    private readonly Dictionary<string, StagedRow> _stagedRows = new(StringComparer.Ordinal);
    private IReadOnlyList<PlannedUpload>? _renderedStaged;
    // The form shows values the view-model set (a template, the AI's category): its own handlers stay quiet meanwhile
    private bool _syncing;

    public UploadPage(Localizer l, UploadsViewModel vm, StudioShellViewModel shell, Gtk.Window window, Action<string?> rememberWatchFolder)
    {
        _l = l;
        _vm = vm;
        _shell = shell;
        _window = window;
        // Lantern Glass: files and the queue on the left, "Set for all" on the right; card actions in each footer.
        Root = Gtk.ScrolledWindow.New();
        Root.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        // Seven equal columns, four for the files and three for "Set for all": the split is the same in every language
        // (a box would size each side by its text).
        var page = _page = Gtk.Grid.New();
        page.SetColumnHomogeneous(true);
        page.SetColumnSpacing(20);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(18);
        page.SetMarginBottom(24);
        Root.SetChild(page);
        var left = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        left.SetHexpand(true);
        page.Attach(left, 0, 0, 4, 1);

        // Add: the lantern, where the files go, and the ways to add them.
        // Two rows, so the actions fit the card down to the 1024 window.
        var add = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var addMore = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        add.Append(Ui.Button(l["studio.upload.addFiles"], () => _ = PickFilesAsync(), "suggested-action"));
        add.Append(Ui.Button(l["studio.upload.addFolder"], () => _ = PickFolderAsync()));
        _recursive = Gtk.CheckButton.NewWithLabel(l["studio.upload.includeSubfolders"]);
        addMore.Append(_recursive);
        addMore.Append(Ui.Button(l["studio.upload.watch"], () => _ = PickWatchFolderAsync(rememberWatchFolder)));
        var drop = Gtk.Box.New(Gtk.Orientation.Horizontal, 20);
        drop.AddCssClass("drop-zone");
        var lantern = Gtk.Image.NewFromIconName("aun-go-up-symbolic");
        lantern.SetPixelSize(30);
        lantern.AddCssClass("lantern-ring");
        lantern.SetValign(Gtk.Align.Center);
        drop.Append(lantern);
        var dropText = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        dropText.SetValign(Gtk.Align.Center);
        dropText.SetHexpand(true);
        _dropText.AddCssClass("heading");
        dropText.Append(_dropText);
        dropText.Append(add);
        dropText.Append(addMore);
        drop.Append(dropText);
        var addBody = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        addBody.Append(drop);
        var watchRow = _watchRow;
        _watching.SetHexpand(true);
        _watching.BreakWithoutHyphen();
        watchRow.Append(_watching);
        _stopWatching = Ui.Button(l["studio.upload.stopWatching"], () =>
        {
            _vm.Watch(null);
            rememberWatchFolder(null);
        }, "flat");
        watchRow.Append(_stopWatching);
        addBody.Append(watchRow);
        _error.AddCssClass("error");
        _error.SetVisible(false);
        addBody.Append(_error);
        left.Append(Ui.Card(addBody));

        // Ready to upload: the staged files with their titles; Clear list and Upload in the footer.
        var stagedBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        _stagedTitle.AddCssClass("title-4");
        stagedBody.Append(_stagedTitle);
        _alreadyUploaded.AddCssClass("caption");
        _alreadyUploaded.SetVisible(false);
        stagedBody.Append(_alreadyUploaded);
        stagedBody.Append(_staged);
        if (_vm.PreEncodeAvailable)
        {
            // D11: opt-in, off by default. The server checks the files and encodes itself when they don't arrive in time.
            var preEncode = Gtk.CheckButton.NewWithLabel(l["studio.upload.preEncode"]);
            preEncode.SetActive(_vm.PreEncode);
            preEncode.OnToggled += (_, _) => _vm.PreEncode = preEncode.GetActive();
            var pre = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            pre.Append(preEncode);
            var hint = Ui.Label(l["studio.upload.preEncodeHint"], dim: true);
            hint.SetMarginStart(28);
            pre.Append(hint);
            stagedBody.Append(pre);
            if (AlUmmahNow.App.Demo.DemoHooks.Scene == "preencode") preEncode.SetActive(true);
        }

        if (_vm.TranscribeAvailable) stagedBody.Append(_transcribeBox = BuildTranscribe());

        var actions = _stagedActions;
        _clear = Ui.Button(l["studio.upload.clear"], () => _vm.ClearStaged(), "flat");
        actions.Append(_clear);
        _start.AddCssClass("suggested-action");
        _start.OnClicked += (_, _) => _vm.Start();
        actions.Append(_start);
        _stagedCard = Ui.Card(stagedBody, actions);
        left.Append(_stagedCard);

        // Uploads: the queue; the pause controls under the title, beside the note they change (under a long list they
        // were out of view); Clear finished in the footer.
        var queueBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        _queueTitle = Ui.CardTitle(l["studio.upload.queue"]);
        queueBody.Append(_queueTitle);
        // "Pause new uploads" ⇄ "Resume uploads": what runs finishes, nothing new starts (uploads, encodes, the import);
        // "Pause everything now": what runs stops too
        var holdRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _holdToggle.AddCssClass("secondary");
        _holdToggle.OnClicked += (_, _) => _vm.ToggleNewUploads();
        holdRow.Append(_holdToggle);
        _pauseAll.SetLabel(l["studio.upload.pauseAll"]);
        _pauseAll.SetTooltipText(l["studio.upload.pauseAllHint"]);
        _pauseAll.AddCssClass("secondary");
        _pauseAll.OnClicked += (_, _) => _vm.PauseEverythingNow();
        holdRow.Append(_pauseAll);
        queueBody.Append(holdRow);
        _queueEmpty = Ui.Label(l["studio.upload.queueEmpty"], dim: true);
        queueBody.Append(_heldNote);
        queueBody.Append(_queueEmpty);
        queueBody.Append(_queue);
        var queueFooter = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        queueFooter.Append(Ui.Button(l["studio.upload.clearFinished"], () => _vm.ClearFinished(), "flat"));
        left.Append(Ui.Card(queueBody, queueFooter));

        // Set for all.
        var forAll = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        forAll.Append(Ui.CardTitle(l["studio.upload.forAll"]));
        forAll.Append(BuildDefaults());
        var right = Ui.Card(forAll);
        right.SetValign(Gtk.Align.Start);
        // 340 (three of seven columns): the page fits the 1024 minimum window (with the rail) without growing the window;
        // the grid gives it about 375 there.
        right.SetSizeRequest(340, -1);
        right.SetHexpand(true);
        page.Attach(right, 4, 0, 3, 1);

        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(UploadsViewModel.Staged): RenderStaged(); break;
                case nameof(UploadsViewModel.CanStart):
                    RenderStaged();
                    _picker?.Render();
                    break;
                case nameof(UploadsViewModel.Items):
                    RenderQueue();
                    RenderHoldNote();
                    break;
                case nameof(UploadsViewModel.NewUploadsPaused):
                case nameof(UploadsViewModel.EverythingPaused):
                case nameof(UploadsViewModel.HeldCount):
                    RenderHold();
                    break;
                case nameof(UploadsViewModel.Playlists): RenderPlaylists(); break;
                case nameof(UploadsViewModel.ErrorKey):
                    _error.SetText(_vm.ErrorKey is { } k ? VideoTitleText.Show(_l, k) : "");
                    _error.SetVisible(_vm.ErrorKey != null);
                    break;
                case nameof(UploadsViewModel.WatchFolder): RenderWatching(); break;
                case nameof(UploadsViewModel.Collaborators): RenderCollaborators(); break;
                case nameof(UploadsViewModel.Templates):
                case nameof(UploadsViewModel.TemplateId):
                case nameof(UploadsViewModel.TemplateInputs):
                case nameof(UploadsViewModel.TemplatesFailed):
                    RenderTemplates();
                    break;
                case nameof(UploadsViewModel.DefaultsVersion): SyncDefaults(); break;
                case nameof(UploadsViewModel.CategorySuggestion):
                case nameof(UploadsViewModel.CategorySuggesting):
                case nameof(UploadsViewModel.CategoryAiApplied):
                    RenderCategoryNote();
                    break;
                case nameof(UploadsViewModel.SidecarsVersion):
                    RenderStaged();
                    break;
                case nameof(UploadsViewModel.TranscribeVersion):
                    RenderQueue();
                    break;
                case nameof(UploadsViewModel.ThumbnailsVersion):
                    foreach (var row in _stagedRows.Values) row.RenderThumbnail();
                    break;
            }
        };
        _shell.ChannelChanged += (_, _) => RenderStaged();
        RenderStaged();
        RenderQueue();
        RenderHold();
        RenderPlaylists();
        RenderWatching();
        RenderTemplates();
        RenderCategoryNote();
        _ = _vm.LoadTemplatesAsync();
    }

    public Gtk.ScrolledWindow Root { get; }

    private Gtk.DropDown? _visibility;

    /// <summary>GTK_INPUT_ERROR: the "input" handler took care of the value itself.</summary>
    private const int GtkInputError = -1;

    /// <summary>CI screenshots: "scheduled" picks Scheduled, showing the schedule fields.</summary>
    public void RunScene(string scene)
    {
        _visibility?.SetSelected(2);
        // "schedulesoon": today at 12 AM, which is past
        if (scene.StartsWith("schedulesoon", StringComparison.Ordinal) && _pick != null)
        {
            _pick.Pick(_vm.Now.ToLocalTime().Date);
            _pick.Hour = 0;
        }

        // Bring the schedule fields into view (the §15 fields above push them below a 700–900 px frame):
        // for *pick scenes, place the row near the bottom of the viewport so the ~470 px month popover
        // has clear room to open upward even in 1024x700 and with the schedulesoon error banner.
        var pick = scene.EndsWith("pick", StringComparison.Ordinal);
        GLib.Functions.TimeoutAdd(0, 200, () =>
        {
            if (Root.GetVadjustment() is { } v && _scheduleRow.ComputeBounds(_page, out var at))
            {
                var roomBelow = pick ? 120.0 : 240.0;
                var target = at.GetY() - Math.Max(0, v.GetPageSize() - roomBelow);
                v.SetValue(Math.Min(Math.Max(0, target), Math.Max(0, v.GetUpper() - v.GetPageSize())));
            }

            return false;
        });
        if (pick) GLib.Functions.TimeoutAdd(0, 500, () =>
        {
            _picker?.Open();
            return false;
        });
    }

#if DEMO_HOOKS
    /// <summary>CI screenshots of the form's parity (§15): a file's details, a template's inputs and its values, the options.</summary>
    public static bool IsUploadScene(string scene) => UploadScenes.Is(scene) || CollaborationScenes.IsUpload(scene);

    public async Task RunUploadSceneAsync(string scene)
    {
        if (CollaborationScenes.IsUpload(scene))
        {
            await CollaborationScenes.RunUploadAsync(_vm, scene);
            GLib.Functions.TimeoutAdd(0, 300, () =>
            {
                Gtk.Widget anchor = scene == CollaborationScenes.Upload ? _collaborators : _queue;
                if (Root.GetVadjustment() is { } v && anchor.ComputeBounds(_page, out var at))
                    v.SetValue(Math.Clamp(at.GetY() - (scene == CollaborationScenes.Upload ? 160 : 70), 0, Math.Max(0, v.GetUpper() - v.GetPageSize())));
                return false;
            });
            return;
        }

        await UploadScenes.RunAsync(_vm, scene, _l.Language);
        switch (scene)
        {
            case UploadScenes.Details when _stagedRows.Values.FirstOrDefault() is { } first:
                first.Details.Open();
                first.TitleAr.SetText(UploadScenes.ArabicTitle);
                first.DescriptionEn.GetBuffer().SetText(UploadScenes.EnglishDescription, -1);
                break;
            case UploadScenes.Template when _templateEntries != null:
                foreach (var (key, value) in UploadScenes.Inputs(_l.Language))
                {
                    if (_templateEntries.TryGetValue(key, out var entry)) entry.SetText(value);
                }

                break;
            case UploadScenes.Options:
                // The options are low in the form: bring them into view
                _comments?.GrabFocus();
                break;
            case UploadScenes.DubsProgress or UploadScenes.PausedNew or UploadScenes.PausedAll or UploadScenes.QueueRunning or UploadScenes.LineGood or UploadScenes.LineSlow or UploadScenes.LineOffline or UploadScenes.LineNeedsYou or UploadScenes.LineStopped or UploadScenes.LineEnds or UploadScenes.LineProcessed:
                GLib.Functions.TimeoutAdd(0, 200, () =>
                {
                    // The queue scenes start at the card's title: the pause controls and the note sit under it
                    Gtk.Widget anchor = UploadScenes.IsQueue(scene) && _queueTitle != null ? _queueTitle : _queue;
                    if (Root.GetVadjustment() is { } v && anchor.ComputeBounds(_page, out var at))
                        v.SetValue(Math.Clamp(at.GetY() - (UploadScenes.IsQueue(scene) ? 20 : 70), 0, Math.Max(0, v.GetUpper() - v.GetPageSize())));
                    return false;
                });
                break;
            case UploadScenes.Tags when _tagField is { } tags:
                GLib.Functions.TimeoutAdd(0, 200, () =>
                {
                    if (Root.GetVadjustment() is { } v && tags.Box.ComputeBounds(_page, out var at))
                        v.SetValue(Math.Clamp(at.GetY() - 200, 0, Math.Max(0, v.GetUpper() - v.GetPageSize())));
                    return false;
                });
                break;
            case UploadScenes.Transcribe when _transcribeBox is { } box:
                // The transcription choices sit under the files, below the frame: scroll until all of them show
                GLib.Functions.TimeoutAdd(0, 200, () =>
                {
                    if (Root.GetVadjustment() is { } v && box.ComputeBounds(_page, out var at))
                    {
                        var target = at.GetY() + at.GetHeight() + 24 - v.GetPageSize();
                        v.SetValue(Math.Min(Math.Max(0, target), Math.Max(0, v.GetUpper() - v.GetPageSize())));
                    }

                    return false;
                });
                break;
        }
    }

    public bool UploadSceneOk(string scene) => CollaborationScenes.IsUpload(scene) ? CollaborationScenes.UploadOk(_vm, scene) : UploadScenes.Ok(_vm, scene) && scene switch
    {
        UploadScenes.Template => _templateEntries is { Count: > 0 } e && e.Values.All(x => x.GetText().Length > 0),
        UploadScenes.Details => _stagedRows.Values.FirstOrDefault() is { } first && first.TitleAr.GetText().Length > 0,
        _ => true,
    };
#endif

    /// <summary>CI's scenarios: what the field shows is what the scene is of.</summary>
    public bool ScheduleIs(string scene) => scene switch
    {
        "schedulepick" => _picker is { IsOpen: true } && _vm.CanStart,
        "schedulesoon" or "schedulesoonpick" => _pick is { IsTooSoon: true } && !_vm.CanStart && !_start.GetSensitive() && (scene == "schedulesoon" || _picker is { IsOpen: true }),
        _ => true,
    };

    /// <summary>CI screenshots: what the hours stepper shows, so an empty field fails the log, not just the eye.</summary>
    public string ScheduleEveryText => _scheduleEvery.GetText();

    /// <summary>CI screenshots: scroll down to the queue once the uploads have started.</summary>
    private UploadDefaults D => _vm.Defaults;

    private Gtk.Widget BuildDefaults()
    {
        var grid = Gtk.Grid.New();
        grid.SetRowSpacing(8);
        grid.SetColumnSpacing(12);
        grid.SetMarginTop(8);
        var row = 0;

        void Add(string label, Gtk.Widget control, string? hint = null, Gtk.Widget? mnemonicTarget = null)
        {
            var name = Gtk.Label.NewWithMnemonic(label);
            name.SetMnemonicWidget(mnemonicTarget ?? control);
            name.SetXalign(0);
            name.SetValign(Gtk.Align.Start);
            // Fixed line boxes: an Arabic line is a few pixels shorter than a Latin one, so the panel ended 25 px higher
            // in Arabic. With these, both languages' panels have the same height.
            name.SetSizeRequest(-1, Ui.FieldLabelLine);
            // Labels above the fields: the form sits in a narrow card.
            grid.Attach(name, 0, row++, 1, 1);
            control.SetHexpand(true);
            if (hint == null)
            {
                grid.Attach(control, 0, row, 1, 1);
            }
            else
            {
                var box = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                box.Append(control);
                var h = Ui.Label(hint, dim: true);
                h.AddCssClass("caption");
                h.SetSizeRequest(-1, Ui.CaptionLine);
                box.Append(h);
                grid.Attach(box, 0, row, 1, 1);
            }

            row++;
        }

        // The account's upload defaults (web TemplateSelector): the default one fills the form when they load
        _template = Gtk.DropDown.NewFromStrings(new[] { _l["studio.upload.templateNone"] });
        _template.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || _syncing) return;
            var i = (int)_template.GetSelected();
            _vm.SelectTemplate(i <= 0 || i > _vm.Templates.Count ? null : _vm.Templates[i - 1].Id);
        };
        var templateBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        templateBox.Append(_template);
        _templateNote.AddCssClass("caption");
        templateBox.Append(_templateNote);
        templateBox.Append(_templateInputs);
        Add(_l["studio.upload.template"], templateBox, mnemonicTarget: _template);

        _title.SetText(D.TitlePattern);
        _title.OnChanged += (_, _) =>
        {
            if (_syncing) return;
            D.TitlePattern = _title.GetText();
            _vm.ApplyDefaults();
        };
        Add(_l["studio.upload.titlePattern"], _title, TitlePatternHint(_l));

        // The Arabic title, right to left whatever the interface's direction
        _titleAr.SetText(D.TitlePatternAr);
        Ui.SetTextDirection(_titleAr, rtl: true);
        _titleAr.OnChanged += (_, _) =>
        {
            if (_syncing) return;
            D.TitlePatternAr = _titleAr.GetText();
            _vm.ApplyDefaults();
        };
        Add(_l["studio.upload.titlePatternAr"], _titleAr, _l["studio.upload.titlePatternArHint"]);

        Add(_l["studio.upload.description"], TextField(_description, rtl: null, text => D.Description = text), mnemonicTarget: _description);
        Add(_l["studio.upload.descriptionAr"], TextField(_descriptionAr, rtl: true, text => D.DescriptionAr = text), mnemonicTarget: _descriptionAr);

        _category = Gtk.DropDown.NewFromStrings(_categories.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.category." + c]).ToArray());
        _category.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || _syncing) return;
            _vm.PickCategory(_categories[(int)_category.GetSelected()]);
        };
        var categoryBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        categoryBox.Append(_category);
        categoryBox.Append(_categoryNote);
        Add(_l["studio.upload.category"], categoryBox, mnemonicTarget: _category);

        _language = Gtk.DropDown.NewFromStrings(_languages.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.language." + c]).ToArray());
        _language.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || _syncing) return;
            D.Language = _languages[(int)_language.GetSelected()];
            _vm.ApplyDefaults();
        };
        Add(_l["studio.upload.language"], _language);

        // Short or video (web VideoFormatChoice): Auto lets the server decide from length and shape
        var format = Gtk.DropDown.NewFromStrings(Formats_.Select(f => _l["studio.edit.format." + UploadWire.Format(f)]).ToArray());
        format.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || _syncing) return;
            D.Format = Formats_[(int)format.GetSelected()];
            _vm.ApplyDefaults();
        };
        _format = format;
        Add(_l["studio.edit.format.label"], format);

        // Scheduled keeps its place (the CI scenes pick it third); Unlisted and Save as draft follow
        var visibility = _visibility = Gtk.DropDown.NewFromStrings(Visibilities.Select(v => _l["studio.upload.visibility." + v.ToString().ToLowerInvariant()]).ToArray());
        visibility.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            if (!_syncing)
            {
                D.Visibility = Visibilities[(int)visibility.GetSelected()];
                _vm.ApplyDefaults();
            }

            RenderVisibility();
        };
        var visibilityBox = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        visibilityBox.Append(visibility);
        _visibilityHint.AddCssClass("caption");
        _visibilityHint.SetWrap(true);
        visibilityBox.Append(_visibilityHint);
        Add(_l["studio.upload.visibility"], visibilityBox, mnemonicTarget: visibility);

        // Comments (web BatchSetValuesPanel): the channel's own setting unless one is chosen
        var comments = _comments = Gtk.DropDown.NewFromStrings(CommentChoices.Select(c => c == null ? _l["studio.upload.comments.default"] : _l["studio.edit.comments." + UploadWire.Comments(c.Value)]).ToArray());
        comments.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || _syncing) return;
            D.Comments = CommentChoices[(int)comments.GetSelected()];
            _vm.ApplyDefaults();
        };
        Add(_l["studio.edit.comments.label"], comments);

        D.TimeZone = Formats.LocalTimeZone();
        D.ScheduleStart ??= SchedulePick.TomorrowMorning(_vm.Now);
        _pick = new SchedulePick(_l, D.ScheduleStart.Value, () => _vm.Now);
        _picker = new SchedulePicker(_l, _pick, () =>
        {
            D.ScheduleStart = _pick.Value;
            _vm.ApplyDefaults();
        });
        // The hours show in the UI's digits; typed ٠–٩ are read back (GTK's own parser only knows 0–9).
        _scheduleEvery.SetUpdatePolicy(Gtk.SpinButtonUpdatePolicy.IfValid);
        _scheduleEvery.OnOutput += (spin, _) =>
        {
            spin.SetText(_l.Number((long)Math.Round(spin.GetValue())));
            return true;
        };
        _scheduleEvery.OnInput += (spin, _) =>
        {
            if (double.TryParse(Localizer.NormalizeDigits(spin.GetText()).Replace(",", ""), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var typed))
            {
                spin.SetValue(typed);
            }

            return GtkInputError; // The value is set above; GTK then re-shows it through OnOutput.
        };
        // NewWithRange turns on numeric mode, which drops every character but 0–9: the ٠–٩ text set by OnOutput
        // was filtered away, leaving the field blank in Arabic. OnInput parses both kinds of digits instead.
        _scheduleEvery.SetNumeric(false);

        _scheduleEvery.SetValue(D.ScheduleInterval.TotalHours);
        _scheduleEvery.OnValueChanged += (_, _) =>
        {
            D.ScheduleInterval = TimeSpan.FromHours(_scheduleEvery.GetValue());
            _vm.ApplyDefaults();
        };
        // Labels above the fields, as the rest of the form: the card keeps its width.
        _scheduleRow.Append(_picker.Root);
        // "Every … hours" across a batch is bulk scheduling: hidden when bulkSchedule is off.
        var every = Ui.LabelledAbove(_l["studio.upload.scheduleEvery"], _scheduleEvery);
        every.SetVisible(_vm.BulkScheduleOn);
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UploadsViewModel.BulkScheduleOn)) every.SetVisible(_vm.BulkScheduleOn);
        };
        _scheduleRow.Append(every);
        _scheduleRow.SetVisible(false);
        grid.Attach(_scheduleRow, 0, row++, 1, 1);

        var newPlaylist = Gtk.Entry.New();
        newPlaylist.SetPlaceholderText(_l["studio.upload.newPlaylist.en"]);
        var arabicPlaylist = Gtk.Entry.New();
        arabicPlaylist.SetPlaceholderText(_l["studio.upload.newPlaylist.ar"]);
        var create = Ui.Button(_l["studio.upload.createPlaylist"], async () =>
        {
            var p = await _vm.CreatePlaylistAsync(newPlaylist.GetText(), arabicPlaylist.GetText(), isPublic: true);
            if (p == null) return;
            D.PlaylistIds.Add(p.Id);
            newPlaylist.SetText("");
            arabicPlaylist.SetText("");
            _vm.ApplyDefaults();
            RenderPlaylists();
        });
        var playlistBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        playlistBox.Append(_playlists);
        var createRow = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        createRow.Append(newPlaylist);
        createRow.Append(arabicPlaylist);
        createRow.Append(create);
        playlistBox.Append(createRow);
        Add(_l["studio.upload.playlists"], playlistBox);

        Add(_l["studio.tags.label"], (_tagField = new TagField(_l, _vm.TagField)).Box);
        // A section of its own, with the space above that the video page gives one; the form's fields stand closer
        _collaborators.SetMarginTop(16);
        grid.Attach(_collaborators, 0, row, 1, 1);
        RenderCollaborators();
        return grid;
    }

    private readonly Gtk.Box _collaborators = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private CollaboratorsField? _collaboratorsField;

    /// <summary>The channels to invite on every file, last in the form; nothing while the feature is off.</summary>
    private void RenderCollaborators()
    {
        Ui.Clear(_collaborators);
        _collaborators.SetVisible(_vm.Collaborators != null);
        _collaboratorsField = _vm.Collaborators is { } channels ? new CollaboratorsField(_l, channels, _window, narrow: true) : null;
        if (_collaboratorsField != null) _collaborators.Append(_collaboratorsField.Root);
    }

    private static readonly UploadVisibility[] Visibilities =
        { UploadVisibility.Private, UploadVisibility.Public, UploadVisibility.Scheduled, UploadVisibility.Unlisted, UploadVisibility.Draft };

    private static readonly UploadFormat[] Formats_ = { UploadFormat.Auto, UploadFormat.Short, UploadFormat.Video };

    private static readonly UploadComments?[] CommentChoices = { null, UploadComments.On, UploadComments.Held, UploadComments.Off };

    private readonly List<string?> _categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
    private readonly List<string?> _languages = new[] { (string?)null }.Concat(StudioCatalog.Languages).ToList();
    private Gtk.DropDown _template = null!;
    private readonly Gtk.Label _templateNote = Ui.Label("", dim: true);
    private readonly Gtk.Box _templateInputs = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Entry _title = Gtk.Entry.New();
    private readonly Gtk.Entry _titleAr = Gtk.Entry.New();
    private readonly Gtk.TextView _description = Ui.TextArea();
    private readonly Gtk.TextView _descriptionAr = Ui.TextArea();
    private Gtk.DropDown _category = null!;
    private readonly Gtk.Box _categoryNote = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private Gtk.DropDown _language = null!;
    private Gtk.DropDown? _format;
    private Gtk.DropDown? _comments;
    private TagField? _tagField;
    private readonly Gtk.Label _visibilityHint = Ui.Label("", dim: true);

    /// <summary>A framed text box whose text goes to <paramref name="set"/>; <paramref name="rtl"/> fixes its direction.</summary>
    private Gtk.Frame TextField(Gtk.TextView view, bool? rtl, Action<string> set)
    {
        view.SetWrapMode(Gtk.WrapMode.WordChar);
        view.SetSizeRequest(-1, 72);
        if (rtl is bool r) Ui.SetTextDirection(view, r);
        view.GetBuffer().OnChanged += (b, _) =>
        {
            if (_syncing) return;
            b.GetBounds(out var start, out var end);
            set(b.GetText(start, end, false));
            _vm.ApplyDefaults();
        };
        var frame = Gtk.Frame.New(null);
        frame.SetChild(view);
        return frame;
    }

    private void RenderVisibility()
    {
        var v = D.Visibility;
        _scheduleRow.SetVisible(v == UploadVisibility.Scheduled);
        var hint = v switch
        {
            UploadVisibility.Unlisted => _l["studio.upload.visibilityHint.unlisted"],
            UploadVisibility.Draft => _l["studio.upload.visibilityHint.draft"],
            UploadVisibility.Scheduled => _l["studio.upload.visibilityHint.scheduled"],
            _ => "",
        };
        _visibilityHint.SetText(hint);
        _visibilityHint.SetVisible(hint.Length > 0);
    }

    /// <summary>The template picker: None, then the account's templates; a template with input variables asks for them.</summary>
    private void RenderTemplates()
    {
        _syncing = true;
        try
        {
            var names = new[] { _l["studio.upload.templateNone"] }
                .Concat(_vm.Templates.Select(t => t.IsDefault ? _l.Format("studio.upload.templateDefault", t.NameIn(_l.Language)) : t.NameIn(_l.Language))).ToArray();
            _template.SetModel(Gtk.StringList.New(names));
            var index = _vm.TemplateId is { } id ? _vm.Templates.ToList().FindIndex(t => t.Id == id) + 1 : 0;
            _template.SetSelected((uint)Math.Max(0, index));
        }
        finally
        {
            _syncing = false;
        }

        var note = _vm.TemplatesFailed ? _l["studio.upload.templatesFailed"]
            : _vm.TemplateId != null && _vm.TemplateInputs.Count == 0 ? _l["studio.upload.templateApplied"] : "";
        _templateNote.SetText(note);
        _templateNote.SetVisible(note.Length > 0);
        Ui.Clear(_templateInputs);
        _templateInputs.SetVisible(_vm.TemplateInputs.Count > 0);
        if (_vm.TemplateInputs.Count == 0) return;
        _templateInputs.Append(Ui.Label(_l["studio.upload.templateInputs"]));
        var entries = new Dictionary<string, Gtk.Entry>();
        foreach (var variable in _vm.TemplateInputs)
        {
            var entry = Gtk.Entry.New();
            entry.SetPlaceholderText(_l["studio.uploadDefaults.variable." + variable.Key + ".example"]);
            entries[variable.Key] = entry;
            _templateInputs.Append(Ui.LabelledAbove(_l["studio.uploadDefaults.variable." + variable.Key], entry));
        }

        var apply = Ui.Button(_l["studio.upload.templateApply"], () => _vm.ApplyTemplate(entries.ToDictionary(e => e.Key, e => e.Value.GetText())), "suggested-action");
        apply.SetHalign(Gtk.Align.Start);
        _templateInputs.Append(apply);
#if DEMO_HOOKS
        _templateEntries = entries;
#endif
    }

#if DEMO_HOOKS
    private Dictionary<string, Gtk.Entry>? _templateEntries;
#endif

    /// <summary>Shows the defaults again after the view-model changed them (a template, the AI's category).</summary>
    private void SyncDefaults()
    {
        _syncing = true;
        try
        {
            if (_title.GetText() != D.TitlePattern) _title.SetText(D.TitlePattern);
            if (_titleAr.GetText() != D.TitlePatternAr) _titleAr.SetText(D.TitlePatternAr);
            SetText(_description, D.Description);
            SetText(_descriptionAr, D.DescriptionAr);
            _category.SetSelected((uint)Math.Max(0, _categories.IndexOf(D.Category)));
            _language.SetSelected((uint)Math.Max(0, _languages.IndexOf(D.Language)));
            _visibility?.SetSelected((uint)Math.Max(0, Array.IndexOf(Visibilities, D.Visibility)));
            _format?.SetSelected((uint)Math.Max(0, Array.IndexOf(Formats_, D.Format)));
            _comments?.SetSelected((uint)Math.Max(0, Array.IndexOf(CommentChoices, D.Comments)));
        }
        finally
        {
            _syncing = false;
        }

        RenderVisibility();
        RenderCategoryNote();
    }

    private static void SetText(Gtk.TextView view, string text)
    {
        var buffer = view.GetBuffer();
        buffer.GetBounds(out var s, out var e);
        if (buffer.GetText(s, e, false) != text) buffer.SetText(text, -1);
    }

    /// <summary>
    /// Under the category (web CategorySelector): the AI is asking, its choice with how sure it is, or the options it
    /// offers when it is not sure.
    /// </summary>
    private void RenderCategoryNote()
    {
        Ui.Clear(_categoryNote);
        if (!_vm.AiCategoryOn)
        {
            _categoryNote.SetVisible(false);
            return;
        }

        if (_vm.CategorySuggesting && D.Category == null)
        {
            _categoryNote.Append(Ui.Label(_l["studio.edit.category.suggesting"], dim: true));
        }
        else if (_vm.SuggestionPercent is int percent)
        {
            _categoryNote.Append(Ui.Label(_l.Join(_l["studio.edit.category.suggestedByAi"], _l.Format("studio.edit.category.confidence", percent)), dim: true));
        }
        else if (D.Category == null && _vm.CategorySuggestion is { LowConfidence: true } && _vm.SuggestionOptions.Count > 0)
        {
            _categoryNote.Append(Ui.Label(_l["studio.edit.category.notSure"], dim: true));
            var options = Gtk.FlowBox.New();
            options.SetSelectionMode(Gtk.SelectionMode.None);
            options.SetColumnSpacing(6);
            options.SetRowSpacing(6);
            foreach (var option in _vm.SuggestionOptions)
            {
                var category = option.Category;
                var use = Ui.Button(_l["studio.category." + category], () => _vm.PickCategory(category));
                use.SetTooltipText(_l.Format("studio.upload.category.use", _l["studio.category." + category]));
                options.Append(use);
            }

            _categoryNote.Append(options);
        }

        _categoryNote.SetVisible(_categoryNote.GetFirstChild() != null);
        foreach (var label in Labels(_categoryNote))
        {
            label.AddCssClass("caption");
            label.SetWrap(true);
        }
    }

    private static IEnumerable<Gtk.Label> Labels(Gtk.Box box)
    {
        for (var child = box.GetFirstChild(); child != null; child = child.GetNextSibling())
        {
            if (child is Gtk.Label label) yield return label;
        }
    }

    private void RenderPlaylists()
    {
        Ui.Clear(_playlists);
        foreach (var p in _vm.Playlists)
        {
            var check = Gtk.CheckButton.NewWithLabel(p.TitleFor(_l.Language));
            check.SetActive(D.PlaylistIds.Contains(p.Id));
            check.OnToggled += (_, _) =>
            {
                if (check.GetActive()) { if (!D.PlaylistIds.Contains(p.Id)) D.PlaylistIds.Add(p.Id); }
                else D.PlaylistIds.Remove(p.Id);
                _vm.ApplyDefaults();
            };
            _playlists.Append(check);
        }
    }

    private void RenderWatching()
    {
        _watching.SetText(_vm.WatchFolder is { } f ? _l.Format("studio.upload.watchingFolder", Localizer.IsolatePath(f)) : "");
        _stopWatching.SetVisible(_vm.WatchFolder != null);
        _watchRow.SetVisible(_vm.WatchFolder != null);
    }

    /// <summary>
    /// The Tools importer's transcription step for the batch: on this computer after each upload, with its speech model
    /// and spoken language, and the server's translation of the captions (caption minutes).
    /// </summary>
    private Gtk.Widget? _transcribeBox;

    private Gtk.Widget BuildTranscribe()
    {
        var l = _l;
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var on = Gtk.CheckButton.NewWithLabel(l["studio.upload.transcribe.title"]);
        on.SetActive(_vm.TranscribeOnDevice);
        box.Append(on);
        var hint = Ui.Label(l["studio.upload.transcribe.hint"], dim: true);
        hint.SetWrap(true);
        hint.SetMarginStart(28);
        box.Append(hint);

        var options = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        options.SetMarginStart(28);
        var models = _vm.TranscribeModels();
        var model = Gtk.DropDown.NewFromStrings(models.Select(m => l.Format(m.Installed ? "studio.captions.device.installed" : "studio.captions.device.download",
            Localizer.Isolate(m.Id), Localizer.Isolate(l.Bytes(m.SizeBytes)))).ToArray());
        void SyncModel()
        {
            var at = models.ToList().FindIndex(m => m.Id == _vm.TranscribeModel);
            if (at >= 0) model.SetSelected((uint)at);
        }

        model.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            var i = (int)model.GetSelected();
            if (i >= 0 && i < models.Count) _vm.TranscribeModel = models[i].Id;
        };
        options.Append(Ui.Labelled(l["studio.captions.device.model"], model));
        var languages = UploadsViewModel.SiteLanguages;
        var language = Gtk.DropDown.NewFromStrings(languages.Select(c => StagedText.Language(l, c)).ToArray());
        language.SetSelected((uint)Math.Max(0, languages.ToList().IndexOf(_vm.TranscribeLanguage)));
        language.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected") _vm.TranscribeLanguage = languages[(int)language.GetSelected()];
        };
        options.Append(Ui.Labelled(l["studio.upload.transcribe.language"], language));
        var translate = Gtk.CheckButton.NewWithLabel(l["studio.upload.transcribe.translate"]);
        translate.SetActive(_vm.TranslateCaptions);
        translate.OnToggled += (_, _) => _vm.TranslateCaptions = translate.GetActive();
        options.Append(translate);
        var translateHint = Ui.Label(l["studio.upload.transcribe.translateHint"], dim: true);
        translateHint.SetWrap(true);
        translateHint.SetMarginStart(28);
        options.Append(translateHint);
        box.Append(options);

        void Sync()
        {
            options.SetSensitive(_vm.TranscribeOnDevice);
            SyncModel();
        }

        on.OnToggled += (_, _) =>
        {
            _vm.TranscribeOnDevice = on.GetActive();
            Sync();
        };
        Sync();
#if DEMO_HOOKS
        if (UploadScenes.TranscribesOnDevice(AlUmmahNow.App.Demo.DemoHooks.Scene))
        {
            on.SetActive(true);
            translate.SetActive(true);
        }
#endif
        return box;
    }

    private void RenderStaged()
    {
        var staged = _vm.Staged;
        // Files uploaded before stay out of the count
        _start.SetLabel(_vm.StagedDubCount > 0 && _vm.DubsOn ? _l["studio.upload.dub.start"] : StagedText.StartLabel(_l, _vm.ToUploadCount));
        var already = _vm.AlreadyUploadedCount;
        _alreadyUploaded.SetText(already > 0 ? _l.Plural("studio.upload.alreadyUploaded", already) : "");
        _alreadyUploaded.SetVisible(already > 0);
        _start.SetSensitive(_vm.CanStart);
        _stagedCard.SetVisible(staged.Count > 0);
        _stagedTitle.SetText(StagedText.DubSummary(_l, staged.Count, _vm.StagedDubCount));
        _dropText.SetText(_l.Format("studio.upload.stagedEmpty", Localizer.Isolate(_shell.ActiveChannel?.Name ?? "")));
        if (ReferenceEquals(staged, _renderedStaged)) return;
        _renderedStaged = staged;
        Ui.Clear(_staged);
        _stagedRows.Clear();
        foreach (var plan in staged)
        {
            var row = new StagedRow(this, plan);
            _stagedRows[plan.FilePath] = row;
            _staged.Append(row.Root);
        }

        if (_refocus is { } focus && _stagedRows.TryGetValue(focus.Path, out var again)) again.Focus(focus.Control);
        _refocus = null;
    }

    /// <summary>
    /// One staged file: its English title, its size and when it publishes, and under Details its Arabic title, both
    /// descriptions and its thumbnail (web batch row and ThumbnailUploadSection). What is typed here is the file's own.
    /// </summary>
    private sealed class StagedRow
    {
        private readonly UploadPage _page;
        private readonly string _path;
        private readonly string _file;
        private readonly Gtk.Box _frames = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        private readonly Gtk.Label _thumbnailState = Ui.Label("", dim: true);
        private readonly Gtk.Label _framesNote = Ui.Label("", dim: true);
        private readonly Gtk.Label _thumbnailProblem = Ui.Label("");
        private readonly Dictionary<int, Gtk.ToggleButton> _frameButtons = new();
        private bool _framesShown;
        private readonly Gtk.Label _titleProblem;

        public StagedRow(UploadPage page, PlannedUpload plan)
        {
            _page = page;
            _path = plan.FilePath;
            _file = Path.GetFileName(plan.FilePath);
            var l = page._l;
            var vm = page._vm;
            Root = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            var title = Gtk.Entry.New();
            title.SetText(plan.Title);
            title.SetHexpand(true);
            title.SetPlaceholderText(l["studio.upload.titleEn"]);
            Ui.Named(title, l.Format("studio.upload.titleFor", Localizer.IsolateFileName(_file)));
            _titleProblem = Ui.TitleProblem(l, plan.Title);
            title.OnChanged += (_, _) =>
            {
                vm.EditStaged(_path, StagedField.TitleEn, title.GetText());
                Ui.Status(_titleProblem, VideoTitleText.Problem(l, title.GetText()));
            };
            var meta = Ui.Label(l.JoinWrapped(Localizer.IsolateFileName(_file), l.BytesUpTo(plan.Size, 2),
                plan.PublishAt is { } at ? l.Format("studio.upload.publishesAt", l.DateTime(at)) : null), dim: true);
            meta.AddCssClass("caption");
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            text.SetHexpand(true);
            text.Append(title);
            text.Append(_titleProblem);
            text.Append(meta);
            // What was found beside the file, its metadata's values and whether it was uploaded before
            foreach (var line in StagedText.Lines(l, plan, vm.Playlists))
            {
                var label = Ui.Label(line.Text, dim: line.Kind == StagedLineKind.Found);
                label.AddCssClass("caption");
                label.SetWrap(true);
                label.BreakWithoutHyphen();
                if (line.Kind == StagedLineKind.Problem) label.AddCssClass("warning");
                text.Append(label);
            }

            if (plan.Sidecars is { Dubs.Count: > 0 } sidecars)
            {
                foreach (var dub in sidecars.Dubs)
                {
                    var chip = StagedText.DubChip(l, dub.Language, vm.DubsOn ? "staged" : "skipped");
                    text.Append(DubBadge(chip));
                }
                if (!vm.DubsOn) text.Append(Ui.Label(l["studio.upload.dub.problem.off"], dim: true));
            }

            AppendCaptionChoices(text, plan);
            if (plan.Check is { State: FileCheckState.Uploaded } check)
            {
                // Uploaded before: left out, unless the person asks for it again
                var again = Ui.Button(check.UploadAnyway ? l["studio.upload.check.skip"] : l["studio.upload.check.again"],
                    () =>
                    {
                        page._refocus = (_path, "again");
                        vm.UploadAnyway(_path, !check.UploadAnyway);
                    }, "flat");
                again.SetHalign(Gtk.Align.Start);
                if (!check.UploadAnyway) Ui.Say(again, l.Format("studio.upload.check.againFor", Localizer.IsolateFileName(_file)));
                _controls["again"] = again;
                text.Append(again);
                if (!check.UploadAnyway) title.SetSensitive(false);
            }
            var remove = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
            remove.SetValign(Gtk.Align.Center);
            remove.AddCssClass("flat");
            Ui.Named(remove, l.Format("studio.upload.removeStaged", Localizer.IsolateFileName(_file)));
            remove.OnClicked += (_, _) => vm.RemoveStaged(_path);
            // The file's own first frame, so each staged video is recognisable at a glance.
            row.Append(Ui.LocalPoster(plan.FilePath, 96, 54));
            row.Append(text);
            row.Append(remove);
            Root.Append(row);

            // Details: the Arabic title, both descriptions and the thumbnail
            var details = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
            var titleAr = Gtk.Entry.New();
            titleAr.SetText(plan.TitleAr);
            Ui.SetTextDirection(titleAr, rtl: true);
            Ui.Named(titleAr, l.Format("studio.upload.titleArFor", Localizer.IsolateFileName(_file)));
            var titleArProblem = Ui.TitleProblem(l, plan.TitleAr);
            titleAr.OnChanged += (_, _) =>
            {
                vm.EditStaged(_path, StagedField.TitleAr, titleAr.GetText());
                Ui.Status(titleArProblem, VideoTitleText.Problem(l, titleAr.GetText()));
            };
            details.Append(Ui.LabelledAbove(l["studio.upload.titlePatternAr"], titleAr));
            details.Append(titleArProblem);
            details.Append(Ui.LabelledAbove(l["studio.upload.descriptionEn"], Description(plan.Description, rtl: false, StagedField.DescriptionEn, out _descriptionEn)));
            details.Append(Ui.LabelledAbove(l["studio.upload.descriptionAr"], Description(plan.DescriptionAr, rtl: true, StagedField.DescriptionAr, out _)));
            TitleAr = titleAr;

            var thumbnail = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            thumbnail.Append(Ui.Heading(l["studio.edit.thumbnail.title"]));
            thumbnail.Append(Ui.Label(l["studio.upload.thumbnail.frames"], dim: true));
            _framesNote.AddCssClass("caption");
            _framesNote.SetVisible(false);
            thumbnail.Append(_framesNote);
            foreach (var position in ThumbnailRules.FramePositions)
            {
                var button = Gtk.ToggleButton.New();
                button.SetSizeRequest(112, 63);
                button.SetChild(Ui.FileTile(104, 58));
                var name = l.Format("studio.upload.thumbnail.useFrame", l.Percent(position / 100.0));
                // No label inside: the button is named by what it does
                Ui.Say(button, name);
                button.SetTooltipText(l.Format("studio.upload.thumbnail.frameAt", l.Percent(position / 100.0)));
                var percent = position;
                button.OnClicked += (_, _) => _ = vm.PickFrameAsync(_path, percent);
                _frameButtons[position] = button;
                _frames.Append(button);
            }

            var frames = Gtk.ScrolledWindow.New();
            frames.SetPolicy(Gtk.PolicyType.Automatic, Gtk.PolicyType.Never);
            frames.SetChild(_frames);
            ScrollRoom.Sideways(frames, _frames);
            thumbnail.Append(frames);
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.Append(Ui.Button(l["studio.upload.thumbnail.choose"], () => _ = PickImageAsync()));
            actions.Append(Ui.Button(l["studio.upload.thumbnail.clear"], () => vm.ClearThumbnail(_path), "flat"));
            thumbnail.Append(actions);
            thumbnail.Append(Ui.Label(l["studio.upload.thumbnail.requirements"], dim: true));
            _thumbnailState.SetWrap(true);
            thumbnail.Append(_thumbnailState);
            _thumbnailProblem.AddCssClass("error");
            _thumbnailProblem.SetWrap(true);
            thumbnail.Append(_thumbnailProblem);
            details.Append(thumbnail);

            Details = new Disclosure(l, l["studio.upload.details"], details);
            Details.Root.SetTooltipText(l.Format("studio.upload.detailsFor", Localizer.IsolateFileName(_file)));
            Details.Opened += ShowFrames;
            Details.Root.SetMarginStart(96);
            Root.Append(Details.Root);
            // What keeps the upload from starting is in sight
            if (VideoTitle.IsTooLong(plan.TitleAr)) Details.Open();
            RenderThumbnail();
        }

        private readonly Dictionary<string, Gtk.Widget> _controls = new(StringComparer.Ordinal);

        /// <summary>Puts the focus back on a control after the rows were drawn again.</summary>
        public void Focus(string control)
        {
            if (_controls.TryGetValue(control, out var widget)) widget.GrabFocus();
        }

        /// <summary>
        /// A caption file whose language the scan could not tell (Tools' per-file choice): Arabic, English, or leave it out,
        /// which is the default. A language the video already has leaves the file out, and says so.
        /// </summary>
        private void AppendCaptionChoices(Gtk.Box box, PlannedUpload plan)
        {
            var l = _page._l;
            var vm = _page._vm;
            var unknown = vm.UnknownCaptionsOf(_path);
            if (unknown.Count == 0) return;
            var hint = Ui.Label(l["studio.upload.sidecar.unknownHint"], dim: true);
            hint.AddCssClass("caption");
            hint.SetWrap(true);
            box.Append(hint);
            var choices = new string?[] { null }.Concat(CaptionChoices.Languages).ToArray();
            foreach (var caption in unknown)
            {
                var name = Path.GetFileName(caption);
                var dropDown = Gtk.DropDown.NewFromStrings(choices.Select(c => c == null ? l["studio.upload.sidecar.leaveOut"] : StagedText.Language(l, c)).ToArray());
                dropDown.SetSelected((uint)Math.Max(0, Array.IndexOf(choices, vm.CaptionLanguageOf(_path, caption))));
                var label = Gtk.Label.New(l.Format("studio.upload.sidecar.chooseLanguage", Localizer.IsolateFileName(name)));
                label.SetXalign(0);
                label.SetWrap(true);
                label.SetMnemonicWidget(dropDown);
                label.AddCssClass("caption");
                var key = "caption:" + caption;
                dropDown.OnNotify += (_, e) =>
                {
                    if (e.Pspec.GetName() != "selected") return;
                    _page._refocus = (_path, key);
                    vm.ChooseCaptionLanguage(_path, caption, choices[(int)dropDown.GetSelected()]);
                };
                _controls[key] = dropDown;
                // The label above its choice, as the form's fields: a long file name wraps across the row, never beside the list
                var line = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
                line.Append(label);
                dropDown.SetHalign(Gtk.Align.Start);
                line.Append(dropDown);
                box.Append(line);
                if (vm.CaptionChoiceIsTaken(_path, caption) && vm.CaptionLanguageOf(_path, caption) is { } taken)
                {
                    var note = Ui.Label(l.Format("studio.upload.sidecar.languageTaken", StagedText.Language(l, taken)));
                    note.AddCssClass("caption");
                    note.AddCssClass("accent");
                    note.SetWrap(true);
                    box.Append(note);
                }
            }
        }

        public Gtk.Box Root { get; }
        public Disclosure Details { get; }
        public Gtk.Entry TitleAr { get; }
        private readonly Gtk.TextView _descriptionEn;
        public Gtk.TextView DescriptionEn => _descriptionEn;

        private Gtk.Frame Description(string text, bool rtl, StagedField field, out Gtk.TextView view)
        {
            var v = view = Ui.TextArea();
            v.SetWrapMode(Gtk.WrapMode.WordChar);
            v.SetSizeRequest(-1, 56);
            v.GetBuffer().SetText(text, -1);
            Ui.SetTextDirection(v, rtl);
            v.GetBuffer().OnChanged += (b, _) =>
            {
                b.GetBounds(out var s, out var e);
                _page._vm.EditStaged(_path, field, b.GetText(s, e, false));
            };
            var frame = Gtk.Frame.New(null);
            frame.SetChild(v);
            return frame;
        }

        /// <summary>The frames are read when Details first opens (each one decodes the file).</summary>
        private void ShowFrames()
        {
            if (_framesShown) return;
            _framesShown = true;
            _ = ShowFramesAsync();
        }

        private async Task ShowFramesAsync()
        {
            _framesNote.SetText(_page._l["studio.upload.thumbnail.reading"]);
            _framesNote.SetVisible(true);
            await Task.WhenAll(_frameButtons.Select(b => ShowFrameAsync(b.Key, b.Value)));
            _framesNote.SetVisible(false);
        }

        private async Task ShowFrameAsync(int position, Gtk.ToggleButton button)
        {
            var bytes = await _page._vm.FrameOf(_path, position);
            if (bytes == null) return;
            try
            {
                var picture = Gtk.Picture.NewForPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(bytes)));
                picture.SetContentFit(Gtk.ContentFit.Cover);
                picture.SetCanShrink(true);
                picture.SetSizeRequest(104, 58);
                button.SetChild(picture);
            }
            catch (GLib.GException)
            {
                // The tile stays.
            }
        }

        public void RenderThumbnail()
        {
            var l = _page._l;
            var chosen = _page._vm.StagedFile(_path)?.Thumbnail;
            foreach (var (position, button) in _frameButtons)
            {
                var on = chosen is { Kind: ThumbnailKind.Frame } f && f.Position == position;
                if (button.GetActive() != on) button.SetActive(on);
            }

            _thumbnailState.SetText(chosen switch
            {
                { Kind: ThumbnailKind.Frame } f => l.Format("studio.upload.thumbnail.selectedFrame", l.Percent(f.Position / 100.0)),
                { } c => l.Format("studio.upload.thumbnail.selectedImage", Localizer.IsolateFileName(c.FileName)),
                _ => l["studio.upload.thumbnail.none"],
            });
            var problem = _page._vm.ThumbnailProblemOf(_path);
            _thumbnailProblem.SetText(problem is { } k ? l[k] : "");
            _thumbnailProblem.SetVisible(problem != null);
        }

        private async Task PickImageAsync()
        {
            try
            {
                var dialog = Gtk.FileDialog.New();
                dialog.SetTitle(_page._l["studio.upload.thumbnail.pick"]);
                var file = await dialog.OpenAsync(_page._window);
                if (file?.GetPath() is { } image) await _page._vm.PickImageFileAsync(_path, image);
            }
            catch (GLib.GException)
            {
                // dismissed
            }
        }
    }

    /// <summary>The queue's one control and its note: "Pause new uploads", or "Resume uploads" while files wait.</summary>
    private void RenderHold()
    {
        var paused = _vm.NewUploadsPaused;
        _holdToggle.SetLabel(_l[paused ? "studio.upload.resumeNew" : "studio.upload.pauseNew"]);
        _holdToggle.SetTooltipText(_l[paused ? "studio.upload.resumeNewHint" : "studio.upload.pauseNewHint"]);
        // On: an outlined toggle in gold (glass.css), not the filled primary action
        if (paused) _holdToggle.AddCssClass("on-toggle");
        else _holdToggle.RemoveCssClass("on-toggle");
        _pauseAll.SetVisible(!_vm.EverythingPaused);
        RenderHoldNote();
        // The rows' buttons and text say "waiting" for the held ones
        RenderQueue();
    }

    /// <summary>While paused: what waits, and what still runs and will finish.</summary>
    private void RenderHoldNote()
    {
        var paused = _vm.NewUploadsPaused;
        if (paused) _heldNote.SetText(_vm.HoldNote(_l));
        _heldNote.SetVisible(paused);
    }

    private void RenderQueue()
    {
        var items = _vm.Items;
        _queueEmpty.SetVisible(items.Count == 0);
        _queue.SetVisible(items.Count > 0);
        var seen = new HashSet<string>();
        foreach (var item in items)
        {
            seen.Add(item.Id);
            if (!_rows.TryGetValue(item.Id, out var row))
            {
                row = new QueueRow(this, item.Id);
                _rows[item.Id] = row;
                _queue.Append(row.Root);
            }

            row.Update(item);
        }

        foreach (var gone in _rows.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _queue.Remove(_rows[gone].Root);
            _rows.Remove(gone);
        }
    }

    private async Task PickFilesAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.upload.pickVideos"]);
            var files = await dialog.OpenMultipleAsync(_window);
            if (files == null) return;
            var paths = new List<string>();
            for (uint i = 0; i < files.GetNItems(); i++)
            {
                if (files.GetObject(i) is Gio.File f && f.GetPath() is { } p) paths.Add(p);
            }

            _vm.AddFiles(paths);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task<string?> ChooseFolderAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.upload.pickFolder"]);
            var folder = await dialog.SelectFolderAsync(_window);
            return folder?.GetPath();
        }
        catch (GLib.GException)
        {
            return null;
        }
    }

    private async Task PickFolderAsync()
    {
        if (await ChooseFolderAsync() is { } path) _vm.AddFolder(path, _recursive.GetActive());
    }

    private async Task PickWatchFolderAsync(Action<string?> remember)
    {
        if (await ChooseFolderAsync() is not { } path) return;
        _vm.Watch(path);
        remember(path);
    }

    /// <summary>The title-pattern hint; its {n} examples use the UI digits (the token itself writes 0–9).</summary>
    private static string TitlePatternHint(Localizer l) => l.Format("studio.upload.titlePatternHint", 1, 2, 3);

    private static Gtk.Widget DubBadge(string text)
    {
        var label = Ui.Label(text);
        label.AddCssClass("caption");
        label.SetWrap(true);
        label.BreakWithoutHyphen();
        label.SetNaturalWrapMode(Gtk.NaturalWrapMode.None);
        var badge = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        badge.AddCssClass("card");
        badge.SetHalign(Gtk.Align.Start);
        badge.SetHexpand(true);
        label.SetMarginStart(8);
        label.SetMarginEnd(8);
        label.SetMarginTop(4);
        label.SetMarginBottom(4);
        badge.Append(label);
        return badge;
    }

    private sealed class QueueRow
    {
        private readonly UploadPage _page;
        private readonly string _id;
        private readonly Gtk.Label _title = Ui.Label("");
        private readonly Gtk.ProgressBar _bar = Gtk.ProgressBar.New();
        private readonly Gtk.Label _status = Ui.Label("");
        private readonly Gtk.Label _second = Ui.Label("", dim: true);
        private readonly Gtk.Image _icon = Gtk.Image.New();
        private UploadRowTone _tone;
        private readonly Gtk.Box _dubs = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        private string? _dubSignature;
        private readonly Gtk.Box _invites = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        private string _inviteSignature = "";
        // A FlowBox: in a narrow window the actions go under each other instead of widening the window past the screen.
        private readonly Gtk.FlowBox _buttons = Gtk.FlowBox.New();
        private Gtk.Widget _tile = Ui.FileTile(80, 45);
        private bool _posted;
        private string? _shownButtons;

        public QueueRow(UploadPage page, string id)
        {
            _page = page;
            _id = id;
            Root = Gtk.Grid.New();
            Root.AddCssClass("upload-row");
            Root.SetColumnSpacing(12);
            Root.SetRowSpacing(4);
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            text.SetValign(Gtk.Align.Center);
            Ui.Clamp(_title);
            _title.AddCssClass("heading");
            text.Append(_title);
            text.Append(_bar);
            _icon.SetValign(Gtk.Align.Start);
            _icon.SetMarginTop(2);
            _status.SetHexpand(true);
            var says = Gtk.Grid.New();
            says.SetColumnSpacing(8);
            says.Attach(_icon, 0, 0, 1, 1);
            says.Attach(_status, 1, 0, 1, 1);
            says.Attach(_second, 1, 1, 1, 1);
            text.Append(says);
            _buttons.SetValign(Gtk.Align.Center);
            _buttons.SetSelectionMode(Gtk.SelectionMode.None);
            _buttons.SetColumnSpacing(4);
            _buttons.SetRowSpacing(4);
            _buttons.SetMaxChildrenPerLine(3);
            Root.Attach(_tile, 0, 0, 1, 1);
            Root.Attach(text, 1, 0, 1, 1);
            Root.Attach(_buttons, 2, 0, 1, 1);
            Root.Attach(_dubs, 1, 1, 2, 1);
            Root.Attach(_invites, 1, 2, 2, 1);
            _invites.SetVisible(false);
        }

        public Gtk.Grid Root { get; }

        public void Update(UploadSnapshot item)
        {
            if (!_posted && item.FilePath is { Length: > 0 } path)
            {
                // The file's own first frame once its path is known (the night tile until then, or when it can't be read).
                _posted = true;
                Root.Remove(_tile);
                _tile = Ui.LocalPoster(path, 80, 45);
                Root.Attach(_tile, 0, 0, 1, 1);
            }

            var l = _page._l;
            _title.SetText(item.Title);
            var dubs = _page._vm.DubsFor(_id);
            var signature = string.Join("|", dubs.Select(dub => $"{dub.Language}:{dub.State}:{dub.Problem}:{dub.Attempts}:{dub.UploadPercent}"));
            if (_dubSignature != signature)
            {
                _dubSignature = signature;
                Ui.Clear(_dubs);
                _dubs.SetVisible(dubs.Count > 0);
                foreach (var dub in dubs)
                {
                    var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
                    row.Append(DubBadge(StagedText.DubChip(l, dub)));
                    if (dub.CanRetry) row.Append(Ui.Button(l["studio.upload.retry"], () => _page._vm.RetryDub(_id, dub)));
                    _dubs.Append(row);
                    if (StagedText.DubProblem(l, dub) is { } problem)
                    {
                        var message = Ui.Label(problem, dim: true);
                        message.SetWrap(true);
                        _dubs.Append(message);
                    }
                }
            }
            UpdateInvitations();
            var existing = _page._vm.IsExistingDubRow(_id);
            var says = _page._vm.RowText(l, item);
            var main = existing ? l["studio.upload.dub.existingVideo"] : says.Main;
            var pre = _page._vm.PreEncoder?.StatusOf(_id);
            var preText = pre == null ? null : PreEncodeText(l, pre);
            var transcribe = _page._vm.TranscribeStatusOf(_id) is { } t ? l.Format(t.LabelKey, l.Number(t.Percent)) : null;
            var second = l.Join(existing ? null : says.Second, preText, transcribe);
            _bar.SetVisible(!existing && says.HasBar);
            _bar.SetFraction(item.Fraction);
            // Gold while it sends; quiet while it waits
            if (says.IsMoving) _bar.RemoveCssClass("quiet");
            else _bar.AddCssClass("quiet");
            _status.SetText(main);
            _second.SetText(second);
            _second.SetVisible(second.Length > 0);
            ShowIcon(existing ? UploadRowIcon.None : says.Icon);
            ShowTone(says.Tone);
            Ui.Named(_bar, l.Join(Localizer.Isolate(item.Title), main));
            var preRunning = pre is { IsRunning: true };
            // Drawn again only when they change, so the focus stays on them
            var buttons = string.Join(",", says.Buttons) + (preRunning ? ",stop" : "");
            if (_shownButtons == buttons) return;
            _shownButtons = buttons;
            while (_buttons.GetFirstChild() is { } old) _buttons.Remove(old);
            foreach (var button in says.Buttons)
            {
                var drawn = Draw(button, item, says.IsFirstMain && button == says.Buttons[0]);
                drawn.SetHalign(Gtk.Align.End); // under each other each keeps its own width
                _buttons.Append(drawn);
            }

            if (preRunning) _buttons.Append(Ui.Named(Ui.Button(l["studio.upload.preEncodeStop"], () => _page._vm.PreEncoder?.Cancel(_id), "flat"), l.Format("studio.upload.preEncodeStopFor", item.Title)));
            // Tab goes to the buttons, not to the FlowBox's own cell around each one.
            for (var cell = _buttons.GetFirstChild(); cell != null; cell = cell.GetNextSibling()) cell.SetFocusable(false);
            // The buttons change width: redraw the whole row so no part of the old ones is left on screen.
            Root.QueueDraw();
        }

        /// <summary>The video is there but some of its invitations are not: which channels, or that they can be sent again.</summary>
        private void UpdateInvitations()
        {
            var l = _page._l;
            var failed = _page._vm.InvitationsFailed(_id);
            var refused = _page._vm.NotInvited(_id);
            var signature = failed + "|" + string.Join("|", refused.Select(channel => channel.ChannelId));
            if (_inviteSignature == signature) return;
            _inviteSignature = signature;
            Ui.Clear(_invites);
            _invites.SetVisible(failed || refused.Count > 0);
            if (refused.Count > 0) _invites.Append(Ui.Label(CollaborationWords.NotInvited(l, refused)));
            if (!failed) return;
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            var says = Ui.Label(l.Join(l["studio.collab.field"], l["studio.collab.actionFailed"]));
            says.SetHexpand(true);
            row.Append(says);
            var again = Ui.Button(l["studio.upload.retry"], () => _page._vm.InviteAgain(_id));
            again.SetValign(Gtk.Align.Center);
            Ui.Say(again, l.Join(l["studio.upload.retry"], l["studio.collab.field"]));
            row.Append(again);
            _invites.Append(row);
        }

        private void ShowIcon(UploadRowIcon icon)
        {
            var name = icon switch
            {
                UploadRowIcon.Turn => "aun-hourglass-symbolic",
                UploadRowIcon.Offline => "aun-network-wireless-offline-symbolic",
                UploadRowIcon.Paused => "aun-media-playback-pause-symbolic",
                UploadRowIcon.Person => "aun-avatar-default-symbolic",
                UploadRowIcon.Clock => "aun-document-open-recent-symbolic",
                UploadRowIcon.FileGone => "aun-file-gone-symbolic",
                UploadRowIcon.Deleted => "aun-user-trash-symbolic",
                UploadRowIcon.Info => "aun-help-about-symbolic",
                UploadRowIcon.Problem => "aun-dialog-error-symbolic",
                UploadRowIcon.Done => "aun-emblem-ok-symbolic",
                _ => null,
            };
            _icon.SetVisible(name != null);
            if (name != null) _icon.SetFromIconName(name);
        }

        private void ShowTone(UploadRowTone tone)
        {
            if (_tone == tone) return;
            static string? Css(UploadRowTone of) => of switch
            {
                UploadRowTone.NeedsYou => "row-needs-you",
                UploadRowTone.Stopped => "row-stopped",
                UploadRowTone.Done => "row-done",
                _ => null,
            };
            foreach (var widget in new Gtk.Widget[] { _icon, _status })
            {
                if (Css(_tone) is { } old) widget.RemoveCssClass(old);
                if (Css(tone) is { } css) widget.AddCssClass(css);
            }

            _tone = tone;
        }

        private Gtk.Button Draw(UploadRowButton button, UploadSnapshot item, bool isMain)
        {
            var l = _page._l;
            var vm = _page._vm;
            var css = isMain ? "suggested-action" : null;
            return button switch
            {
                UploadRowButton.Pause => Ui.Button(l["studio.upload.pause"], () => vm.Pause(_id)),
                UploadRowButton.Resume => Ui.Button(l["studio.upload.resume"], () => vm.Resume(_id)),
                // Held by "Pause new uploads": it can still be started on its own
                UploadRowButton.StartNow => Ui.Button(l["studio.upload.startNow"], () => vm.Resume(_id)),
                UploadRowButton.SignIn => Ui.Button(l["studio.upload.signInButton"], () => _ = vm.SignInAsync(), css),
                UploadRowButton.Choose => Ui.Button(l["studio.upload.chooseVideo"], () => _ = ChooseAsync(), css),
                UploadRowButton.Again => Ui.Button(l["studio.upload.retry"], () => vm.TryAgain(_id), css),
                UploadRowButton.Terms => Ui.Button(l["studio.upload.readTerms"], vm.ReadTerms, css),
                UploadRowButton.PublishTime => Ui.Button(l["studio.upload.publishTime"], () => _ = ChooseTimeAsync(), css),
                UploadRowButton.Edit => EditButton(item),
                UploadRowButton.Remove => Ui.Button(l["studio.upload.remove"], () => _ = vm.RemoveFromListAsync(_id), "flat"),
                _ => Cancel(item),
            };
        }

        /// <summary>Its video's editor. Several rows have this button, so its name says which video.</summary>
        private Gtk.Button EditButton(UploadSnapshot item)
        {
            var l = _page._l;
            var edit = Ui.Button(l["studio.upload.edit"], () => _ = _page._vm.EditVideoAsync(_id));
            Ui.Say(edit, l.Format("studio.upload.editFor", Localizer.Isolate(item.Title)));
            return edit;
        }

        private async Task ChooseAsync()
        {
            try
            {
                var dialog = Gtk.FileDialog.New();
                dialog.SetTitle(_page._l["studio.upload.chooseVideo"]);
                var file = await dialog.OpenAsync(_page._window);
                if (file?.GetPath() is { } path) await _page._vm.ChooseFileAsync(_id, path);
            }
            catch (GLib.GException)
            {
                // dismissed
            }
        }

        /// <summary>Another publish time, in place of the one that passed.</summary>
        private async Task ChooseTimeAsync()
        {
            var l = _page._l;
            var zone = Formats.LocalTimeZone();
            var pick = new SchedulePick(l, SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
            var picker = new SchedulePicker(l, pick, () => { });
            var done = new TaskCompletionSource<bool>();
            var dialog = Adw.AlertDialog.New(l["studio.upload.publishTime"], null);
            dialog.SetExtraChild(picker.Root);
            dialog.AddResponse("cancel", l["common.cancel"]);
            dialog.AddResponse("ok", l["studio.videos.schedule.title"]);
            dialog.SetResponseAppearance("ok", Adw.ResponseAppearance.Suggested);
            dialog.SetCloseResponse("cancel");
            pick.Changed += (_, _) => dialog.SetResponseEnabled("ok", !pick.IsTooSoon);
            dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "ok");
            dialog.Present(_page._window);
            if (await done.Task) _page._vm.ChoosePublishTime(_id, pick.Value, zone);
        }

        internal static string PreEncodeText(Localizer l, PreEncodeStatus s) => l.Format(s.LabelKey, l.Number(s.Percent));

        private Gtk.Button Cancel(UploadSnapshot item) => Ui.Button(_page._l["studio.upload.cancel"], async () =>
        {
            var l = _page._l;
            if (await Confirm.AskAsync(_page._window, l.Format("studio.upload.cancelTitle", Localizer.Isolate(VideoTitle.Short(item.Title))), l["studio.upload.cancelBody"], l["studio.upload.cancelConfirm"], l["studio.upload.keepUploading"]))
            {
                await _page._vm.CancelAsync(_id);
            }
        }, "flat");
    }
}
