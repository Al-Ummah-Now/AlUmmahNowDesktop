using AlUmmahNow.Updates.Views;
using AlUmmahNow.Contrast;
using AlUmmahNow.App.Theme;
using System.Globalization;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Globalization.NumberFormatting;
using Windows.Storage.Streams;
using Path = System.IO.Path;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Upload: stage videos or a folder, set values for all of them, upload, and follow the queue.
/// Queue rows are updated in place so keyboard and Narrator focus stay put.
/// </summary>
internal sealed class UploadPage
{
    private readonly Localizer _l;
    private readonly UploadsViewModel _vm;
    private readonly StudioShellViewModel _shell;
    private readonly Func<XamlRoot?> _root;
    private readonly FlowDirection _direction;
    private readonly StackPanel _staged = new() { Spacing = 6 };
    private readonly TextBlock _stagedTitle = new() { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
    private readonly TextBlock _alreadyUploaded = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed }.Dim(0.8);
    // A control on a staged row that had the focus before the rows were drawn again (a caption language just chosen)
    private (string Path, string Control)? _refocus;
    private readonly Button _start = new() { Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly Button _clear;
    private readonly TextBlock _dropText = new();
    private readonly FrameworkElement _stagedCard;
    private readonly StackPanel _queue = new() { Spacing = 8 };
    // Rows with nothing to show collapse: an empty row or blank text still takes the page spacing.
    // The watched folder (wraps: a long path never pushes the card wider) and Stop watching.
    private readonly Grid _watchRow = new() { ColumnSpacing = 8 };
    private readonly StackPanel _stagedActions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock _queueEmpty;
    private readonly TextBlock _heldNote = new TextBlock { TextWrapping = TextWrapping.Wrap }.Dim(0.8);
    private readonly Button _holdToggle = new();
    private readonly Button _pauseAll = new();
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = true };
    private readonly TextBlock _watching = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection }.Dim(0.8);
    private readonly Button _stopWatching;
    private readonly StackPanel _playlists = new() { Spacing = 2 };
    private readonly StackPanel _scheduleRow = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly CheckBox _recursive;
    private readonly Dictionary<string, QueueRow> _rows = new();
    private readonly Dictionary<string, StagedRow> _stagedRows = new(StringComparer.Ordinal);
    private readonly Func<Task<string?>> _pickImage;
    private readonly Func<Task<string?>> _pickVideo;
    private IReadOnlyList<PlannedUpload>? _renderedStaged;
    // The form shows values the view-model set (a template, the AI's category): its own handlers stay quiet meanwhile
    private bool _syncing;

    public UploadPage(Localizer l, UploadsViewModel vm, StudioShellViewModel shell, Func<XamlRoot?> root, Func<Task<IReadOnlyList<string>>> pickFiles, Func<Task<string?>> pickFolder, Func<Task<string?>> pickImage, Func<Task<string?>> pickVideo, Action<string?> rememberWatchFolder)
    {
        _l = l;
        _vm = vm;
        _shell = shell;
        _root = root;
        _pickImage = pickImage;
        _pickVideo = pickVideo;
        _direction = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // Lantern Glass: files and the queue on the left, "Set for all" on the right; card actions in each footer.
        Root = new Grid { ColumnSpacing = 20, Padding = new Thickness(16, 4, 16, 8) };
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
        // Wider windows give the form more room; the 1024 minimum gives the files more.
        Root.SizeChanged += (_, e) => Root.ColumnDefinitions[1].Width = new GridLength(e.NewSize.Width >= 1500 ? 460 : e.NewSize.Width < 900 ? 340 : 400);
        var left = new StackPanel { Spacing = 18 };
        Root.Children.Add(left);

        // Add: the lantern, where the files go, and the ways to add them.
        // Two rows, so the actions fit the card down to the 1024 window: Add videos and Add a folder, then
        // Include subfolders and Watch folder.
        // A row that does not fit wraps: it must not push the column out of the page.
        var add = new WrapRow();
        var addMore = new WrapRow();
        add.Children.Add(Button(l["studio.upload.addFiles"], async () => _vm.AddFiles(await pickFiles()), accent: true, id: "AddFiles", glyph: "\uE710"));
        add.Children.Add(Button(l["studio.upload.addFolder"], async () =>
        {
            if (await pickFolder() is { } f) _vm.AddFolder(f, _recursive!.IsChecked == true);
        }, id: "AddFolder", glyph: "\uE8B7"));
        _recursive = new CheckBox { Content = l["studio.upload.includeSubfolders"], Margin = new Thickness(4, 0, 0, 0) };
        addMore.Children.Add(_recursive);
        addMore.Children.Add(Button(l["studio.upload.watch"], async () =>
        {
            if (await pickFolder() is not { } f) return;
            _vm.Watch(f);
            rememberWatchFolder(f);
        }, glyph: "\uE7B3"));
        var drop = new Grid { ColumnSpacing = 20, Padding = new Thickness(6), BorderBrush = LanternGlass.Res("StudioEdgeStrongBrush"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12) };
        drop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        drop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        drop.Children.Add(Lantern());
        var dropText = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 14, 0, 14) };
        _dropText.TextWrapping = TextWrapping.Wrap;
        _dropText.FontSize = 15.5;
        _dropText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        dropText.Children.Add(_dropText);
        dropText.Children.Add(add);
        dropText.Children.Add(addMore);
        Grid.SetColumn(dropText, 1);
        drop.Children.Add(dropText);
        var addBody = new StackPanel { Spacing = 12 };
        addBody.Children.Add(drop);
        var watchRow = _watchRow;
        watchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        watchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        watchRow.Children.Add(_watching);
        _stopWatching = Button(l["studio.upload.stopWatching"], () =>
        {
            _vm.Watch(null);
            rememberWatchFolder(null);
            return Task.CompletedTask;
        });
        Grid.SetColumn(_stopWatching, 1);
        _stopWatching.VerticalAlignment = VerticalAlignment.Center;
        watchRow.Children.Add(_stopWatching);
        addBody.Children.Add(watchRow);
        addBody.Children.Add(_error);
        left.Children.Add(LanternGlass.Card(addBody));

        // Ready to upload: the staged files with their titles; Clear list and Upload in the footer.
        AutomationProperties.SetHeadingLevel(_stagedTitle, AutomationHeadingLevel.Level2);
        var stagedBody = new StackPanel { Spacing = 10 };
        stagedBody.Children.Add(_stagedTitle);
        stagedBody.Children.Add(_alreadyUploaded);
        stagedBody.Children.Add(_staged);
        var actions = _stagedActions;
        _clear = Button(l["studio.upload.clear"], () =>
        {
            _vm.ClearStaged();
            return Task.CompletedTask;
        });
        actions.Children.Add(_clear);
        if (_vm.PreEncodeAvailable)
        {
            // D11: opt-in, off by default. The server checks the files and encodes itself when they don't arrive in time.
            var preEncode = new CheckBox { Content = l["studio.upload.preEncode"], IsChecked = _vm.PreEncode };
            AutomationProperties.SetAutomationId(preEncode, "PreEncode");
            AutomationProperties.SetHelpText(preEncode, l["studio.upload.preEncodeHint"]);
            preEncode.Checked += (_, _) => _vm.PreEncode = true;
            preEncode.Unchecked += (_, _) => _vm.PreEncode = false;
            var pre = new StackPanel { Spacing = 2 };
            pre.Children.Add(preEncode);
            pre.Children.Add(new TextBlock { Text = l["studio.upload.preEncodeHint"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0) }.Dim(0.8));
            stagedBody.Children.Add(pre);
            if (AlUmmahNow.App.Demo.DemoHooks.Scene == "preencode") preEncode.IsChecked = true;
        }

        if (_vm.TranscribeAvailable) stagedBody.Children.Add(_transcribeBox = BuildTranscribe());

        AutomationProperties.SetAutomationId(_start, "StartUpload");
        _start.Click += (_, _) => _vm.Start();
        actions.Children.Add(_start);
        _stagedCard = LanternGlass.Card(stagedBody, actions);
        left.Children.Add(_stagedCard);

        // Uploads: the queue; the pause controls under the title; Clear finished in the footer.
        var queueTitle = _queueTitle = new TextBlock { Text = l["studio.upload.queue"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(queueTitle, AutomationHeadingLevel.Level2);
        var queueBody = new StackPanel { Spacing = 10 };
        queueBody.Children.Add(queueTitle);
        // The pause controls under the title, beside the note they change: under a long list they were out of view.
        var holdRow = new WrapRow();
        queueBody.Children.Add(holdRow);
        _queueEmpty = new TextBlock { Text = l["studio.upload.queueEmpty"], TextWrapping = TextWrapping.Wrap }.Dim(0.8);
        AutomationProperties.SetLiveSetting(_heldNote, AutomationLiveSetting.Polite);
        queueBody.Children.Add(_heldNote);
        queueBody.Children.Add(_queueEmpty);
        queueBody.Children.Add(_queue);
        var queueFooter = new WrapRow();
        // "Pause new uploads" ⇄ "Resume uploads": what is sending finishes, what has not started waits
        AutomationProperties.SetAutomationId(_holdToggle, "PauseNewUploads");
        _holdToggle.Click += (_, _) => _vm.ToggleNewUploads();
        holdRow.Children.Add(_holdToggle);
        // "Pause everything now": what runs stops too (uploads where they are, encodes to begin again)
        AutomationProperties.SetAutomationId(_pauseAll, "PauseEverythingNow");
        var pauseAllRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pauseAllRow.Children.Add(new FontIcon { Glyph = "\uE71A", FontSize = 14 });
        pauseAllRow.Children.Add(new TextBlock { Text = l["studio.upload.pauseAll"] });
        _pauseAll.Content = pauseAllRow;
        AutomationProperties.SetName(_pauseAll, l["studio.upload.pauseAll"]);
        AutomationProperties.SetHelpText(_pauseAll, l["studio.upload.pauseAllHint"]);
        ToolTipService.SetToolTip(_pauseAll, l["studio.upload.pauseAllHint"]);
        _pauseAll.Click += (_, _) => _vm.PauseEverythingNow();
        holdRow.Children.Add(_pauseAll);
        queueFooter.Children.Add(Button(l["studio.upload.clearFinished"], () =>
        {
            _vm.ClearFinished();
            return Task.CompletedTask;
        }));
        left.Children.Add(LanternGlass.Card(queueBody, queueFooter));

        // Set for all.
        var forAllTitle = new TextBlock { Text = l["studio.upload.forAll"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(forAllTitle, AutomationHeadingLevel.Level2);
        var forAll = new StackPanel { Spacing = 12 };
        forAll.Children.Add(forAllTitle);
        forAll.Children.Add(BuildDefaults());
        var right = LanternGlass.Card(forAll);
        right.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(right, 1);
        Root.Children.Add(right);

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
                case nameof(UploadsViewModel.ErrorKey): RenderError(); break;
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
                case nameof(UploadsViewModel.SidecarsVersion): RenderStaged(); break;
                case nameof(UploadsViewModel.TranscribeVersion): RenderQueue(); break;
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
        RenderError();
        RenderTemplates();
        RenderCategoryNote();
        Ui.Observe(_vm.LoadTemplatesAsync(), "LoadTemplatesAsync");
    }

    public Grid Root { get; }

    private ComboBox? _visibility;
    private SchedulePick? _pick;
    private SchedulePicker? _picker;

    /// <summary>CI screenshots: "scheduled" picks Scheduled, showing the schedule fields.</summary>
    public void RunScene(string scene)
    {
        if (_visibility != null) _visibility.SelectedIndex = 2;
        // "schedulesoon": today at 12 AM, which is past
        if (scene.StartsWith("schedulesoon", StringComparison.Ordinal) && _pick != null)
        {
            _pick.Pick(_vm.Now.ToLocalTime().Date);
            _pick.Hour = 0;
        }

        // Bring the schedule fields into view (the §15 fields above push them below a 700–900 px frame),
        // then open the month picker on the next tick once the scroll has settled.
        var pick = scene.EndsWith("pick", StringComparison.Ordinal);
        _scheduleRow.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _scheduleRow.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = pick ? 0.85 : 0.7, AnimationDesired = false });
            if (pick) _scheduleRow.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _picker?.Open());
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
            await Task.Delay(300);
            FrameworkElement anchor = scene == CollaborationScenes.Upload ? _collaborators : _queue;
            anchor.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.2, AnimationDesired = false });
            return;
        }

        await UploadScenes.RunAsync(_vm, scene, _l.Language);
        switch (scene)
        {
            case UploadScenes.Details when _stagedRows.Values.FirstOrDefault() is { } first:
                first.Details.IsExpanded = true;
                first.TitleAr.Text = UploadScenes.ArabicTitle;
                first.DescriptionEn.Text = UploadScenes.EnglishDescription;
                break;
            case UploadScenes.Template when _templateEntries != null:
                foreach (var (key, value) in UploadScenes.Inputs(_l.Language))
                {
                    if (_templateEntries.TryGetValue(key, out var entry)) entry.Text = value;
                }

                break;
            case UploadScenes.Options:
                // The options are low in the form: bring them into view
                _comments?.StartBringIntoView();
                break;
            case UploadScenes.Tags when _tagField is { } tags:
                tags.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => tags.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = false }));
                break;
            case UploadScenes.Transcribe when _transcribeBox is { } box:
                // The transcription choices sit under the files, below a 900 px frame: show all of them
                box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => box.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 1, AnimationDesired = false }));
                break;
            case UploadScenes.Transcribing or UploadScenes.PausedNew or UploadScenes.PausedAll or UploadScenes.QueueRunning or UploadScenes.LineGood or UploadScenes.LineSlow or UploadScenes.LineOffline or UploadScenes.LineNeedsYou or UploadScenes.LineStopped or UploadScenes.LineEnds or UploadScenes.LineProcessed:
                ShowQueue();
                break;
        }
    }

    public bool UploadSceneOk(string scene) => CollaborationScenes.IsUpload(scene) ? CollaborationScenes.UploadOk(_vm, scene) : UploadScenes.Ok(_vm, scene) && scene switch
    {
        UploadScenes.Template => _templateEntries is { Count: > 0 } e && e.Values.All(x => x.Text.Length > 0),
        UploadScenes.Details => _stagedRows.Values.FirstOrDefault() is { } first && first.Details.IsExpanded && first.TitleAr.Text.Length > 0,
        _ => true,
    };
#endif

    /// <summary>CI's scenarios: what the field shows is what the scene is of.</summary>
    public bool ScheduleIs(string scene) => scene switch
    {
        "schedulepick" => _picker is { IsReadable: true } && _vm.CanStart,
        "schedulesoon" or "schedulesoonpick" => _pick is { IsTooSoon: true } && !_vm.CanStart && !_start.IsEnabled && (scene == "schedulesoon" || _picker is { IsReadable: true }),
        _ => true,
    };

    /// <summary>CI screenshots: bring the queue into view once the uploads have started.</summary>
    // The card's heading at the top: the note under it says whether uploads are paused and what still runs.
    public void ShowQueue() => _queueTitle?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });

    private TextBlock? _queueTitle;

    private UploadDefaults D => _vm.Defaults;

    /// <summary>The upload lantern: a gold arrow in a glowing gold ring.</summary>
    private static FrameworkElement Lantern()
    {
        var ring = new Border
        {
            Width = 72,
            Height = 72,
            CornerRadius = new CornerRadius(36),
            BorderThickness = new Thickness(2),
            BorderBrush = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.Text),
            Background = LanternGlass.Brush(LanternGlass.GoldAt(0x33), HighContrastRole.Window),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            Child = new FontIcon { Glyph = "\uE898", FontSize = 30, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
        };
        return LanternGlass.WithGlow(ring, 36, 0.55f, 30f);
    }

    /// <summary>The title-pattern hint; its {n} examples use the UI digits (the token itself writes 0–9).</summary>
    private static string TitlePatternHint(Localizer l) => l.Format("studio.upload.titlePatternHint", 1, 2, 3);

    /// <summary>The line under a field, in more lines where the column is narrow: the field's own is one, and cut.</summary>
    private TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FlowDirection = _direction };

    private static Button Button(string text, Func<Task> click, bool accent = false, string? id = null, string? glyph = null)
    {
        var b = new Button { Content = text };
        if (glyph != null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
            row.Children.Add(new TextBlock { Text = text });
            b.Content = row;
            AutomationProperties.SetName(b, text);
        }

        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (id != null) AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => Ui.Observe(click(), id ?? "upload button action");
        return b;
    }

    private FrameworkElement BuildDefaults()
    {
        var panel = new StackPanel { Spacing = 12 };

        // The account's upload defaults (web TemplateSelector): the default one fills the form when they load
        _template = new ComboBox { Header = _l["studio.upload.template"], HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(_template, "UploadTemplate");
        _template.SelectionChanged += (_, _) =>
        {
            if (_syncing || _template.SelectedIndex < 0) return;
            var i = _template.SelectedIndex;
            var id = i <= 0 || i > _vm.Templates.Count ? null : _vm.Templates[i - 1].Id;
            if (id != _vm.TemplateId) _vm.SelectTemplate(id);
        };
        panel.Children.Add(_template);
        panel.Children.Add(_templateNote);
        panel.Children.Add(_templateInputs);

        _title.Header = _l["studio.upload.titlePattern"];
        _title.Text = D.TitlePattern;
        _title.Description = Hint(TitlePatternHint(_l));
        // A TextBox tells of its text later than it changes: a value the form was given is not taken again
        _title.TextChanged += (_, _) => Take(_title.Text != D.TitlePattern, () => D.TitlePattern = _title.Text);
        panel.Children.Add(_title);

        // The Arabic title, right to left whatever the interface's direction
        _titleAr.Header = _l["studio.upload.titlePatternAr"];
        Ui.PageLabel(_titleAr, _l.IsRtl);
        _titleAr.Text = D.TitlePatternAr;
        _titleAr.Description = Hint(_l["studio.upload.titlePatternArHint"]);
        AutomationProperties.SetAutomationId(_titleAr, "TitlePatternAr");
        _titleAr.TextChanged += (_, _) => Take(_titleAr.Text != D.TitlePatternAr, () => D.TitlePatternAr = _titleAr.Text);
        panel.Children.Add(_titleAr);

        _description.Header = _l["studio.upload.description"];
        _description.TextChanged += (_, _) => Take(_description.Text != D.Description, () => D.Description = _description.Text);
        panel.Children.Add(_description);
        _descriptionAr.Header = _l["studio.upload.descriptionAr"];
        Ui.PageLabel(_descriptionAr, _l.IsRtl);
        _descriptionAr.TextChanged += (_, _) => Take(_descriptionAr.Text != D.DescriptionAr, () => D.DescriptionAr = _descriptionAr.Text);
        panel.Children.Add(_descriptionAr);

        _category = new ComboBox { Header = _l["studio.upload.category"], ItemsSource = _categories.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.category." + c]).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(_category, "UploadCategory");
        _category.SelectionChanged += (_, _) =>
        {
            var picked = _categories[Math.Max(0, _category.SelectedIndex)];
            if (_syncing || picked == D.Category) return;
            _vm.PickCategory(picked);
        };
        panel.Children.Add(_category);
        panel.Children.Add(_categoryNote);

        var row = new Grid { ColumnSpacing = 10, RowSpacing = 12 };
        // Language takes what Short or video leaves: that list is as wide as its longest choice ("Decide automatically")
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _language = new ComboBox { Header = _l["studio.upload.language"], ItemsSource = _languages.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.language." + c]).ToList(), SelectedIndex = 0 };
        _language.SelectionChanged += (_, _) =>
        {
            var picked = _languages[Math.Max(0, _language.SelectedIndex)];
            if (_syncing || picked == D.Language) return;
            D.Language = picked;
            _vm.ApplyDefaults();
        };
        // Short or video (web VideoFormatChoice): Auto lets the server decide from length and shape
        var format = _format = new ComboBox { Header = _l["studio.edit.format.label"], ItemsSource = Formats_.Select(f => _l["studio.edit.format." + UploadWire.Format(f)]).ToList(), SelectedIndex = Array.IndexOf(Formats_, D.Format) };
        AutomationProperties.SetAutomationId(format, "UploadFormat");
        format.SelectionChanged += (_, _) =>
        {
            var picked = Formats_[Math.Max(0, format.SelectedIndex)];
            if (_syncing || picked == D.Format) return;
            D.Format = picked;
            _vm.ApplyDefaults();
        };
        // Scheduled keeps its place (the CI scenes pick it third); Unlisted and Save as draft follow
        var visibility = _visibility = new ComboBox { Header = _l["studio.upload.visibility"], ItemsSource = Visibilities.Select(v => _l["studio.upload.visibility." + v.ToString().ToLowerInvariant()]).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(Visibilities, D.Visibility)) };
        AutomationProperties.SetAutomationId(visibility, "UploadVisibility");
        visibility.SelectionChanged += (_, _) =>
        {
            var picked = Visibilities[Math.Max(0, visibility.SelectedIndex)];
            if (!_syncing && picked != D.Visibility)
            {
                D.Visibility = picked;
                _vm.ApplyDefaults();
            }

            RenderVisibility();
        };
        // Comments (web BatchSetValuesPanel): the channel's own setting unless one is chosen
        var comments = _comments = new ComboBox { Header = _l["studio.edit.comments.label"], ItemsSource = CommentChoices.Select(c => c == null ? _l["studio.upload.comments.default"] : _l["studio.edit.comments." + UploadWire.Comments(c.Value)]).ToList(), SelectedIndex = Array.IndexOf(CommentChoices, D.Comments) };
        AutomationProperties.SetAutomationId(comments, "UploadComments");
        comments.SelectionChanged += (_, _) =>
        {
            var picked = CommentChoices[Math.Max(0, comments.SelectedIndex)];
            if (_syncing || picked == D.Comments) return;
            D.Comments = picked;
            _vm.ApplyDefaults();
        };
        foreach (var box in new[] { _language, format, visibility, comments })
        {
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            box.MinWidth = 0;
        }

        format.MinWidth = WidestChoice(format);

        Grid.SetColumn(format, 1);
        Grid.SetRow(visibility, 1);
        Grid.SetColumnSpan(visibility, 2);
        Grid.SetRow(_visibilityHint, 2);
        Grid.SetColumnSpan(_visibilityHint, 2);
        row.Children.Add(_language);
        row.Children.Add(format);
        row.Children.Add(visibility);
        row.Children.Add(_visibilityHint);
        panel.Children.Add(row);
        panel.Children.Add(comments);

        D.TimeZone = Formats.LocalTimeZone();
        D.ScheduleStart ??= SchedulePick.TomorrowMorning(_vm.Now);
        _pick = new SchedulePick(_l, D.ScheduleStart.Value, () => _vm.Now);
        _picker = new SchedulePicker(_l, _pick, () =>
        {
            D.ScheduleStart = _pick.Value;
            _vm.ApplyDefaults();
        });
        var every = new NumberBox { Header = _l["studio.upload.scheduleEvery"], Value = D.ScheduleInterval.TotalHours, Minimum = 0, Maximum = 24 * 30, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, SmallChange = 1 };
        // The hours in the UI's digits: ٠–٩ in Arabic (the formatter also reads typed ٠–٩ back).
        if (_l.Language == "ar") every.NumberFormatter = new DecimalFormatter { NumeralSystem = "Arab", FractionDigits = 0, IntegerDigits = 1, IsGrouped = false };
        every.ValueChanged += (_, _) =>
        {
            if (double.IsNaN(every.Value)) return;
            D.ScheduleInterval = TimeSpan.FromHours(every.Value);
            _vm.ApplyDefaults();
        };
        // "Every … hours" across a batch is bulk scheduling: hidden when bulkSchedule is off.
        every.Visibility = _vm.BulkScheduleOn ? Visibility.Visible : Visibility.Collapsed;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UploadsViewModel.BulkScheduleOn)) every.Visibility = _vm.BulkScheduleOn ? Visibility.Visible : Visibility.Collapsed;
        };
        var scheduleFields = new StackPanel { Spacing = 12 };
        every.HorizontalAlignment = HorizontalAlignment.Stretch;
        scheduleFields.Children.Add(_picker.Root);
        scheduleFields.Children.Add(every);
        _scheduleRow.Children.Add(scheduleFields);
        panel.Children.Add(_scheduleRow);

        var playlistsHeader = new TextBlock { Text = _l["studio.upload.playlists"] };
        panel.Children.Add(playlistsHeader);
        panel.Children.Add(_playlists);
        var newPlaylist = new TextBox { PlaceholderText = _l["studio.upload.newPlaylist.en"] };
        AutomationProperties.SetName(newPlaylist, _l["studio.upload.newPlaylist.en"]);
        var arabicPlaylist = new TextBox { PlaceholderText = _l["studio.upload.newPlaylist.ar"], FlowDirection = FlowDirection.RightToLeft };
        AutomationProperties.SetName(arabicPlaylist, _l["studio.upload.newPlaylist.ar"]);
        var create = Button(_l["studio.upload.createPlaylist"], async () =>
        {
            var p = await _vm.CreatePlaylistAsync(newPlaylist.Text, arabicPlaylist.Text, isPublic: true);
            if (p == null) return;
            D.PlaylistIds.Add(p.Id);
            newPlaylist.Text = "";
            arabicPlaylist.Text = "";
            _vm.ApplyDefaults();
            RenderPlaylists();
        });
        panel.Children.Add(newPlaylist);
        panel.Children.Add(arabicPlaylist);
        panel.Children.Add(create);

        var tags = new StackPanel { Spacing = 6 };
        tags.Children.Add(new TextBlock { Text = _l["studio.tags.label"] });
        tags.Children.Add(_tagField = new TagField(_l, _vm.TagField));
        panel.Children.Add(tags);
        panel.Children.Add(_collaborators);
        RenderCollaborators();
        SyncDefaults();
        return panel;
    }

    // A section of its own, with the space above that the video page gives one; the form's fields stand closer
    private readonly StackPanel _collaborators = new() { Margin = new Thickness(0, 12, 0, 0) };

    /// <summary>The channels to invite on every file, last in the form; nothing while the feature is off.</summary>
    private void RenderCollaborators()
    {
        _collaborators.Children.Clear();
        _collaborators.Visibility = _vm.Collaborators != null ? Visibility.Visible : Visibility.Collapsed;
        if (_vm.Collaborators is { } channels) _collaborators.Children.Add(new CollaboratorsField(_l, channels, _root, narrow: true).Root);
    }

    private static readonly UploadVisibility[] Visibilities =
        { UploadVisibility.Private, UploadVisibility.Public, UploadVisibility.Scheduled, UploadVisibility.Unlisted, UploadVisibility.Draft };

    /// <summary>
    /// The width a closed list needs to show its longest choice and its header whole: the text, the list's padding
    /// (12 before, the chevron's 32 after) and its border.
    /// </summary>
    private static double WidestChoice(ComboBox box)
    {
        double Width(string text, double size)
        {
            var probe = new TextBlock { Text = text, FontSize = size };
            probe.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width);
        }

        var choices = (box.ItemsSource as IEnumerable<string> ?? Array.Empty<string>()).Select(c => Width(c, box.FontSize) + 12 + 32 + 2);
        var header = box.Header is string h ? Width(h, box.FontSize) : 0;
        return choices.Append(header).Max();
    }

    private static readonly UploadFormat[] Formats_ = { UploadFormat.Auto, UploadFormat.Short, UploadFormat.Video };

    private static readonly UploadComments?[] CommentChoices = { null, UploadComments.On, UploadComments.Held, UploadComments.Off };

    private readonly List<string?> _categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
    private readonly List<string?> _languages = new[] { (string?)null }.Concat(StudioCatalog.Languages).ToList();
    private ComboBox _template = null!;
    private readonly TextBlock _templateNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed }.Dim(0.8);
    private readonly StackPanel _templateInputs = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBox _title = new();
    private readonly TextBox _titleAr = new() { FlowDirection = FlowDirection.RightToLeft };
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72 };
    private readonly TextBox _descriptionAr = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, FlowDirection = FlowDirection.RightToLeft };
    private ComboBox _category = null!;
    private readonly StackPanel _categoryNote = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private ComboBox _language = null!;
    private ComboBox? _format;
    private ComboBox? _comments;
    private TagField? _tagField;
    private readonly TextBlock _visibilityHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed }.Dim(0.8);
#if DEMO_HOOKS
    private Dictionary<string, TextBox>? _templateEntries;
#endif

    /// <summary>A typed change the form does not have yet: kept, and the staged files planned again.</summary>
    private void Take(bool changed, Action set)
    {
        if (_syncing || !changed) return;
        set();
        _vm.ApplyDefaults();
    }

    private void RenderVisibility()
    {
        var v = D.Visibility;
        _scheduleRow.Visibility = v == UploadVisibility.Scheduled ? Visibility.Visible : Visibility.Collapsed;
        Ui.Status(_visibilityHint, v switch
        {
            UploadVisibility.Unlisted => _l["studio.upload.visibilityHint.unlisted"],
            UploadVisibility.Draft => _l["studio.upload.visibilityHint.draft"],
            UploadVisibility.Scheduled => _l["studio.upload.visibilityHint.scheduled"],
            _ => null,
        });
    }

    /// <summary>The template picker: None, then the account's templates; a template with input variables asks for them.</summary>
    private void RenderTemplates()
    {
        _syncing = true;
        try
        {
            _template.ItemsSource = new[] { _l["studio.upload.templateNone"] }
                .Concat(_vm.Templates.Select(t => t.IsDefault ? _l.Format("studio.upload.templateDefault", t.NameIn(_l.Language)) : t.NameIn(_l.Language))).ToList();
            var index = _vm.TemplateId is { } id ? _vm.Templates.ToList().FindIndex(t => t.Id == id) + 1 : 0;
            _template.SelectedIndex = Math.Max(0, index);
        }
        finally
        {
            _syncing = false;
        }

        Ui.Status(_templateNote, _vm.TemplatesFailed ? _l["studio.upload.templatesFailed"]
            : _vm.TemplateId != null && _vm.TemplateInputs.Count == 0 ? _l["studio.upload.templateApplied"] : null);
        _templateInputs.Children.Clear();
        _templateInputs.Visibility = _vm.TemplateInputs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_vm.TemplateInputs.Count == 0) return;
        _templateInputs.Children.Add(new TextBlock { Text = _l["studio.upload.templateInputs"], TextWrapping = TextWrapping.Wrap });
        var entries = new Dictionary<string, TextBox>();
        foreach (var variable in _vm.TemplateInputs)
        {
            var entry = new TextBox { Header = _l["studio.uploadDefaults.variable." + variable.Key], PlaceholderText = _l["studio.uploadDefaults.variable." + variable.Key + ".example"] };
            AutomationProperties.SetAutomationId(entry, "TemplateInput-" + variable.Key);
            entries[variable.Key] = entry;
            _templateInputs.Children.Add(entry);
        }

        _templateInputs.Children.Add(Ui.Button(_l["studio.upload.templateApply"], () => _vm.ApplyTemplate(entries.ToDictionary(e => e.Key, e => e.Value.Text)), accent: true, id: "ApplyTemplate"));
#if DEMO_HOOKS
        _templateEntries = entries;
#endif
    }

    /// <summary>Shows the defaults again after the view-model changed them (a template, the AI's category).</summary>
    private void SyncDefaults()
    {
        _syncing = true;
        try
        {
            if (_title.Text != D.TitlePattern) _title.Text = D.TitlePattern;
            if (_titleAr.Text != D.TitlePatternAr) _titleAr.Text = D.TitlePatternAr;
            if (_description.Text != D.Description) _description.Text = D.Description;
            if (_descriptionAr.Text != D.DescriptionAr) _descriptionAr.Text = D.DescriptionAr;
            _category.SelectedIndex = Math.Max(0, _categories.IndexOf(D.Category));
            _language.SelectedIndex = Math.Max(0, _languages.IndexOf(D.Language));
            if (_visibility != null) _visibility.SelectedIndex = Math.Max(0, Array.IndexOf(Visibilities, D.Visibility));
            if (_format != null) _format.SelectedIndex = Math.Max(0, Array.IndexOf(Formats_, D.Format));
            if (_comments != null) _comments.SelectedIndex = Math.Max(0, Array.IndexOf(CommentChoices, D.Comments));
        }
        finally
        {
            _syncing = false;
        }

        RenderVisibility();
        RenderCategoryNote();
    }

    /// <summary>
    /// Under the category (web CategorySelector): the AI is asking, its choice with how sure it is, or the options it
    /// offers when it is not sure.
    /// </summary>
    private void RenderCategoryNote()
    {
        _categoryNote.Children.Clear();
        if (_vm.AiCategoryOn)
        {
            if (_vm.CategorySuggesting && D.Category == null)
            {
                _categoryNote.Children.Add(Ui.Text(_l["studio.edit.category.suggesting"], dim: true));
            }
            else if (_vm.SuggestionPercent is int percent)
            {
                _categoryNote.Children.Add(Ui.Text(_l.Join(_l["studio.edit.category.suggestedByAi"], _l.Format("studio.edit.category.confidence", percent)), dim: true));
            }
            else if (D.Category == null && _vm.CategorySuggestion is { LowConfidence: true } && _vm.SuggestionOptions.Count > 0)
            {
                _categoryNote.Children.Add(Ui.Text(_l["studio.edit.category.notSure"], dim: true));
                var options = new WrapRow();
                foreach (var option in _vm.SuggestionOptions)
                {
                    var category = option.Category;
                    var name = _l["studio.category." + category];
                    options.Children.Add(Ui.Button(name, () => _vm.PickCategory(category), name: _l.Format("studio.upload.category.use", name)));
                }

                _categoryNote.Children.Add(options);
            }
        }

        _categoryNote.Visibility = _categoryNote.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderPlaylists()
    {
        _playlists.Children.Clear();
        foreach (var p in _vm.Playlists)
        {
            var check = new CheckBox { Content = p.TitleFor(_l.Language), IsChecked = D.PlaylistIds.Contains(p.Id) };
            check.Checked += (_, _) =>
            {
                if (!D.PlaylistIds.Contains(p.Id)) D.PlaylistIds.Add(p.Id);
                _vm.ApplyDefaults();
            };
            check.Unchecked += (_, _) =>
            {
                D.PlaylistIds.Remove(p.Id);
                _vm.ApplyDefaults();
            };
            _playlists.Children.Add(check);
        }
    }

    private void RenderError()
    {
        Ui.Show(_error, _vm.ErrorKey is { } k ? VideoTitleText.Show(_l, k) : null);
    }

    private void RenderWatching()
    {
        _watching.Text = _vm.WatchFolder is { } f ? _l.Format("studio.upload.watchingFolder", Localizer.IsolatePath(f)) : "";
        _stopWatching.Visibility = _vm.WatchFolder != null ? Visibility.Visible : Visibility.Collapsed;
        _watchRow.Visibility = _stopWatching.Visibility;
    }

    /// <summary>
    /// The Tools importer's transcription step for the batch: on this computer after each upload, with its speech model
    /// and spoken language, and the server's translation of the captions (caption minutes).
    /// </summary>
    private FrameworkElement? _transcribeBox;

    private FrameworkElement BuildTranscribe()
    {
        var l = _l;
        var box = new StackPanel { Spacing = 6 };
        var on = new CheckBox { Content = l["studio.upload.transcribe.title"], IsChecked = _vm.TranscribeOnDevice };
        AutomationProperties.SetAutomationId(on, "TranscribeOnDevice");
        AutomationProperties.SetHelpText(on, l["studio.upload.transcribe.hint"]);
        box.Children.Add(on);
        box.Children.Add(new TextBlock { Text = l["studio.upload.transcribe.hint"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0) }.Dim(0.8));

        var options = new StackPanel { Spacing = 8, Margin = new Thickness(28, 0, 0, 0) };
        var models = _vm.TranscribeModels();
        var model = new ComboBox
        {
            Header = l["studio.captions.device.model"].Replace("_", "", StringComparison.Ordinal),
            MinWidth = 280,
            ItemsSource = models.Select(m => l.Format(m.Installed ? "studio.captions.device.installed" : "studio.captions.device.download",
                Localizer.Isolate(m.Id), Localizer.Isolate(l.Bytes(m.SizeBytes)))).ToList(),
        };
        AutomationProperties.SetAutomationId(model, "TranscribeModel");
        model.SelectionChanged += (_, _) =>
        {
            if (model.SelectedIndex >= 0 && model.SelectedIndex < models.Count) _vm.TranscribeModel = models[model.SelectedIndex].Id;
        };
        options.Children.Add(model);
        var languages = UploadsViewModel.SiteLanguages;
        var language = new ComboBox
        {
            Header = l["studio.upload.transcribe.language"].Replace("_", "", StringComparison.Ordinal),
            MinWidth = 200,
            ItemsSource = languages.Select(c => StagedText.Language(l, c)).ToList(),
            SelectedIndex = Math.Max(0, languages.ToList().IndexOf(_vm.TranscribeLanguage)),
        };
        AutomationProperties.SetAutomationId(language, "TranscribeLanguage");
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex >= 0) _vm.TranscribeLanguage = languages[language.SelectedIndex];
        };
        options.Children.Add(language);
        var translate = new CheckBox { Content = l["studio.upload.transcribe.translate"], IsChecked = _vm.TranslateCaptions };
        AutomationProperties.SetAutomationId(translate, "TranslateCaptions");
        AutomationProperties.SetHelpText(translate, l["studio.upload.transcribe.translateHint"]);
        translate.Checked += (_, _) => _vm.TranslateCaptions = true;
        translate.Unchecked += (_, _) => _vm.TranslateCaptions = false;
        options.Children.Add(translate);
        options.Children.Add(new TextBlock { Text = l["studio.upload.transcribe.translateHint"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0) }.Dim(0.8));
        box.Children.Add(options);

        void Sync()
        {
            options.Visibility = _vm.TranscribeOnDevice ? Visibility.Visible : Visibility.Collapsed;
            var at = models.ToList().FindIndex(m => m.Id == _vm.TranscribeModel);
            if (at >= 0 && model.SelectedIndex != at) model.SelectedIndex = at;
        }

        on.Checked += (_, _) =>
        {
            _vm.TranscribeOnDevice = true;
            Sync();
        };
        on.Unchecked += (_, _) =>
        {
            _vm.TranscribeOnDevice = false;
            Sync();
        };
        Sync();
#if DEMO_HOOKS
        if (UploadScenes.TranscribesOnDevice(AlUmmahNow.App.Demo.DemoHooks.Scene))
        {
            on.IsChecked = true;
            translate.IsChecked = true;
        }
#endif
        return box;
    }

    private void RenderStaged()
    {
        var staged = _vm.Staged;
        // Files uploaded before stay out of the count
        _start.Content = _vm.StagedDubCount > 0 && _vm.DubsOn ? _l["studio.upload.dub.start"] : StagedText.StartLabel(_l, _vm.ToUploadCount);
        var already = _vm.AlreadyUploadedCount;
        _alreadyUploaded.Text = already > 0 ? _l.Plural("studio.upload.alreadyUploaded", already) : "";
        _alreadyUploaded.Visibility = already > 0 ? Visibility.Visible : Visibility.Collapsed;
        _start.IsEnabled = _vm.CanStart;
        _stagedCard.Visibility = staged.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _stagedTitle.Text = StagedText.DubSummary(_l, staged.Count, _vm.StagedDubCount);
        _dropText.Text = _l.Format("studio.upload.stagedEmpty", Localizer.Isolate(_shell.ActiveChannel?.Name ?? ""));
        if (ReferenceEquals(staged, _renderedStaged)) return;
        _renderedStaged = staged;
        _staged.Children.Clear();
        _stagedRows.Clear();
        foreach (var plan in staged)
        {
            var row = new StagedRow(this, plan);
            _stagedRows[plan.FilePath] = row;
            _staged.Children.Add(row.Root);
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
        private readonly Dictionary<int, ToggleButton> _frameButtons = new();
        private readonly TextBlock _framesNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed }.Dim(0.8);
        private readonly TextBlock _thumbnailState = new TextBlock { TextWrapping = TextWrapping.Wrap }.Dim(0.8);
        private readonly TextBlock _thumbnailProblem = new() { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("SystemFillColorCriticalBrush") };
        private bool _framesShown;

        public StagedRow(UploadPage page, PlannedUpload plan)
        {
            _page = page;
            _path = plan.FilePath;
            var l = page._l;
            var vm = page._vm;
            var file = Path.GetFileName(plan.FilePath);
            Root = new StackPanel { Spacing = 2 };
            var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBox { Text = plan.Title, PlaceholderText = l["studio.upload.titleEn"] };
            AutomationProperties.SetName(title, l.Format("studio.upload.titleFor", Localizer.IsolateFileName(file)));
            // A TextBox tells of its text later: the planned title it was given is not taken as the file's own
            var titleProblem = Ui.TitleProblem(l, plan.Title);
            title.TextChanged += (_, _) =>
            {
                Edit(StagedField.TitleEn, title.Text);
                Ui.Status(titleProblem, VideoTitleText.Problem(l, title.Text));
            };
            var meta = new TextBlock
            {
                TextReadingOrder = TextReadingOrder.UseFlowDirection,
                Text = l.JoinWrapped(Localizer.IsolateFileName(file), l.BytesUpTo(plan.Size, 2), plan.PublishAt is { } at ? l.Format("studio.upload.publishesAt", l.DateTime(at)) : null),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            }.Dim(0.8);
            var text = new StackPanel { Spacing = 4 };
            text.Children.Add(title);
            text.Children.Add(titleProblem);
            text.Children.Add(meta);
            // What was found beside the file, its metadata's values and whether it was uploaded before
            foreach (var line in StagedText.Lines(l, plan, vm.Playlists))
            {
                var block = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12, TextReadingOrder = TextReadingOrder.UseFlowDirection };
                if (line.Kind == StagedLineKind.Problem) block.Foreground = Ui.Brush("SystemFillColorCautionBrush");
                else if (line.Kind == StagedLineKind.Found) block.Dim(0.8);
                text.Children.Add(block);
            }

            if (plan.Sidecars is { Dubs.Count: > 0 } sidecars)
            {
                foreach (var dub in sidecars.Dubs)
                {
                    var chip = StagedText.DubChip(l, dub.Language, vm.DubsOn ? "staged" : "skipped");
                    text.Children.Add(DubBadge(chip));
                }
                if (!vm.DubsOn) text.Children.Add(new TextBlock { Text = l["studio.upload.dub.problem.off"], TextWrapping = TextWrapping.Wrap }.Dim(0.8));
            }

            AppendCaptionChoices(text);
            if (plan.Check is { State: FileCheckState.Uploaded } check)
            {
                // Uploaded before: left out, unless the person asks for it again
                var again = Ui.Button(check.UploadAnyway ? l["studio.upload.check.skip"] : l["studio.upload.check.again"], () =>
                {
                    page._refocus = (_path, "again");
                    vm.UploadAnyway(_path, !check.UploadAnyway);
                }, id: "StagedUploadAgain");
                if (!check.UploadAnyway) AutomationProperties.SetName(again, l.Format("studio.upload.check.againFor", Localizer.IsolateFileName(file)));
                _controls["again"] = again;
                text.Children.Add(again);
                if (!check.UploadAnyway) title.IsEnabled = false;
            }
            Grid.SetColumn(text, 1);
            var remove = new Button { Content = new SymbolIcon(Symbol.Cancel), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(remove, l.Format("studio.upload.removeStaged", Localizer.IsolateFileName(file)));
            ToolTipService.SetToolTip(remove, l.Format("studio.upload.removeStaged", Localizer.IsolateFileName(file)));
            remove.Click += (_, _) => vm.RemoveStaged(_path);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(FileTile(96, 54));
            grid.Children.Add(text);
            grid.Children.Add(remove);
            Root.Children.Add(grid);

            // Details: the Arabic title, both descriptions and the thumbnail
            var details = new StackPanel { Spacing = 10 };
            TitleAr = Ui.PageLabel(new TextBox { Header = l["studio.upload.titlePatternAr"], Text = plan.TitleAr, FlowDirection = FlowDirection.RightToLeft }, l.IsRtl);
            AutomationProperties.SetName(TitleAr, l.Format("studio.upload.titleArFor", Localizer.IsolateFileName(file)));
            AutomationProperties.SetAutomationId(TitleAr, "StagedTitleAr");
            var titleArProblem = Ui.TitleProblem(l, plan.TitleAr);
            TitleAr.TextChanged += (_, _) =>
            {
                Edit(StagedField.TitleAr, TitleAr.Text);
                Ui.Status(titleArProblem, VideoTitleText.Problem(l, TitleAr.Text));
            };
            details.Children.Add(TitleAr);
            details.Children.Add(titleArProblem);
            DescriptionEn = Description(l["studio.upload.descriptionEn"], plan.Description, FlowDirection.LeftToRight, StagedField.DescriptionEn);
            details.Children.Add(DescriptionEn);
            details.Children.Add(Description(l["studio.upload.descriptionAr"], plan.DescriptionAr, FlowDirection.RightToLeft, StagedField.DescriptionAr));

            var heading = new TextBlock { Text = l["studio.edit.thumbnail.title"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
            details.Children.Add(heading);
            details.Children.Add(Ui.Text(l["studio.upload.thumbnail.frames"], dim: true));
            details.Children.Add(_framesNote);
            var frames = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var position in ThumbnailRules.FramePositions)
            {
                var percent = position;
                var button = new ToggleButton { Width = 112, Height = 63, Padding = new Thickness(3), Content = FileTile(104, 57) };
                AutomationProperties.SetName(button, l.Format("studio.upload.thumbnail.useFrame", l.Percent(position / 100.0)));
                AutomationProperties.SetAutomationId(button, "ThumbnailFrame" + position);
                ToolTipService.SetToolTip(button, l.Format("studio.upload.thumbnail.frameAt", l.Percent(position / 100.0)));
                button.Click += (_, _) => Ui.Observe(vm.PickFrameAsync(_path, percent), "PickFrameAsync");
                _frameButtons[position] = button;
                frames.Children.Add(button);
            }

            details.Children.Add(ScrollRoom.Sideways(new ScrollViewer
            {
                Content = frames,
                HorizontalScrollMode = ScrollMode.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled,
            }));
            var actions = new WrapRow();
            actions.Children.Add(Ui.Button(l["studio.upload.thumbnail.choose"], () => PickImageAsync(), id: "ThumbnailImage"));
            actions.Children.Add(Ui.Button(l["studio.upload.thumbnail.clear"], () => vm.ClearThumbnail(_path), id: "ThumbnailClear"));
            details.Children.Add(actions);
            details.Children.Add(Ui.Text(l["studio.upload.thumbnail.requirements"], dim: true));
            details.Children.Add(_thumbnailState);
            details.Children.Add(_thumbnailProblem);

            Details = new Expander
            {
                Header = l["studio.upload.details"],
                Content = details,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(108, 0, 0, 6),
            };
            AutomationProperties.SetName(Details, l.Format("studio.upload.detailsFor", Localizer.IsolateFileName(file)));
            AutomationProperties.SetAutomationId(Details, "StagedDetails");
            Details.Expanding += (_, _) => ShowFrames();
            Root.Children.Add(Details);
            // What keeps the upload from starting is in sight
            if (VideoTitle.IsTooLong(plan.TitleAr)) Details.IsExpanded = true;
            RenderThumbnail();
        }

        private readonly Dictionary<string, Control> _controls = new(StringComparer.Ordinal);

        /// <summary>Puts the focus back on a control after the rows were drawn again.</summary>
        public void Focus(string control)
        {
            if (_controls.TryGetValue(control, out var part)) part.Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// A caption file whose language the scan could not tell (Tools' per-file choice): Arabic, English, or leave it out,
        /// which is the default. A language the video already has leaves the file out, and says so.
        /// </summary>
        private void AppendCaptionChoices(StackPanel box)
        {
            var l = _page._l;
            var vm = _page._vm;
            var unknown = vm.UnknownCaptionsOf(_path);
            if (unknown.Count == 0) return;
            box.Children.Add(new TextBlock { Text = l["studio.upload.sidecar.unknownHint"], TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Dim(0.8));
            var choices = new string?[] { null }.Concat(CaptionChoices.Languages).ToArray();
            foreach (var caption in unknown)
            {
                var name = Path.GetFileName(caption);
                var key = "caption:" + caption;
                var combo = new ComboBox
                {
                    Header = l.Format("studio.upload.sidecar.chooseLanguage", Localizer.IsolateFileName(name)),
                    ItemsSource = choices.Select(c => c == null ? l["studio.upload.sidecar.leaveOut"] : StagedText.Language(l, c)).ToList(),
                    SelectedIndex = Math.Max(0, Array.IndexOf(choices, vm.CaptionLanguageOf(_path, caption))),
                };
                AutomationProperties.SetAutomationId(combo, "CaptionLanguage");
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex < 0) return;
                    _page._refocus = (_path, key);
                    vm.ChooseCaptionLanguage(_path, caption, choices[combo.SelectedIndex]);
                };
                _controls[key] = combo;
                box.Children.Add(combo);
                if (vm.CaptionChoiceIsTaken(_path, caption) && vm.CaptionLanguageOf(_path, caption) is { } taken)
                    box.Children.Add(new TextBlock
                    {
                        Text = l.Format("studio.upload.sidecar.languageTaken", StagedText.Language(l, taken)),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Foreground = LanternGlass.Res("StudioLinkBrush"),
                    });
            }
        }

        public StackPanel Root { get; }
        public Expander Details { get; }
        public TextBox TitleAr { get; }
        public TextBox DescriptionEn { get; }

        private TextBox Description(string header, string text, FlowDirection direction, StagedField field)
        {
            var box = new TextBox { Header = header, Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 56, FlowDirection = direction };
            Ui.PageLabel(box, _page._l.IsRtl);
            box.TextChanged += (_, _) => Edit(field, box.Text);
            return box;
        }

        private void Edit(StagedField field, string text)
        {
            var plan = _page._vm.StagedFile(_path);
            var now = field switch
            {
                StagedField.TitleEn => plan?.Title,
                StagedField.TitleAr => plan?.TitleAr,
                StagedField.DescriptionEn => plan?.Description,
                _ => plan?.DescriptionAr,
            };
            if (plan != null && text != now) _page._vm.EditStaged(_path, field, text);
        }

        /// <summary>The frames are read when Details first opens (each one decodes the file).</summary>
        private void ShowFrames()
        {
            if (_framesShown) return;
            _framesShown = true;
            Ui.Observe(ShowFramesAsync(), "load upload preview frames");
        }

        private async Task ShowFramesAsync()
        {
            Ui.Status(_framesNote, _page._l["studio.upload.thumbnail.reading"]);
            try
            {
                await Task.WhenAll(_frameButtons.Select(b => ShowFrameAsync(b.Key, b.Value)));
            }
            finally
            {
                Ui.Status(_framesNote, null);
            }
        }

        private async Task ShowFrameAsync(int position, ToggleButton button)
        {
            var bytes = await _page._vm.FrameOf(_path, position);
            if (bytes == null) return;
            try
            {
                var image = new BitmapImage { DecodePixelWidth = 208 };
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                    writer.DetachStream();
                }

                stream.Seek(0);
                await image.SetSourceAsync(stream);
                var picture = LanternGlass.Picture(image, new CornerRadius(6));
                picture.Width = 104;
                picture.Height = 57;
                button.Content = picture;
            }
            catch (Exception ex)
            {
                AlUmmahNow.CoreBridge.Logging.Log.For("upload").Warn("could not display a preview frame", ex);
            }
        }

        public void RenderThumbnail()
        {
            var l = _page._l;
            var chosen = _page._vm.StagedFile(_path)?.Thumbnail;
            foreach (var (position, button) in _frameButtons)
            {
                var on = chosen is { Kind: ThumbnailKind.Frame } f && f.Position == position;
                if (button.IsChecked != on) button.IsChecked = on;
            }

            _thumbnailState.Text = chosen switch
            {
                { Kind: ThumbnailKind.Frame } f => l.Format("studio.upload.thumbnail.selectedFrame", l.Percent(f.Position / 100.0)),
                { } c => l.Format("studio.upload.thumbnail.selectedImage", Localizer.IsolateFileName(c.FileName)),
                _ => l["studio.upload.thumbnail.none"],
            };
            Ui.Status(_thumbnailProblem, _page._vm.ThumbnailProblemOf(_path) is { } k ? l[k] : null);
        }

        private async Task PickImageAsync()
        {
            if (await _page._pickImage() is { } image) await _page._vm.PickImageFileAsync(_path, image);
        }
    }

    /// <summary>A video file's tile: night blue with a gold film glyph (the server makes the real thumbnail).</summary>
    private static Border FileTile(double width, double height) => new()
    {
        Width = width,
        Height = height,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Center,
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
        Background = LanternGlass.Film(),
        Child = new FontIcon { Glyph = "\uE8B2", FontSize = height * 0.4, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
    };

    /// <summary>The queue's one control and its note: "Pause new uploads", or "Resume uploads" while files wait.</summary>
    private void RenderHold()
    {
        var paused = _vm.NewUploadsPaused;
        var text = _l[paused ? "studio.upload.resumeNew" : "studio.upload.pauseNew"];
        var hint = _l[paused ? "studio.upload.resumeNewHint" : "studio.upload.pauseNewHint"];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new FontIcon { Glyph = paused ? "\uE768" : "\uE769", FontSize = 14 });
        row.Children.Add(new TextBlock { Text = text });
        _holdToggle.Content = row;
        // On: an outlined toggle in gold, not the filled primary action
        if (paused)
        {
            _holdToggle.BorderBrush = LanternGlass.Res("StudioPickedEdgeBrush");
            _holdToggle.BorderThickness = new Thickness(2);
        }
        else
        {
            _holdToggle.ClearValue(Control.BorderBrushProperty);
            _holdToggle.ClearValue(Control.BorderThicknessProperty);
        }
        AutomationProperties.SetName(_holdToggle, text);
        AutomationProperties.SetHelpText(_holdToggle, hint);
        ToolTipService.SetToolTip(_holdToggle, hint);
        _pauseAll.Visibility = _vm.EverythingPaused ? Visibility.Collapsed : Visibility.Visible;
        RenderHoldNote();
        // The rows' buttons and text say "waiting" for the held ones
        RenderQueue();
    }

    /// <summary>While paused: what waits, and what still runs and will finish.</summary>
    private void RenderHoldNote()
    {
        var paused = _vm.NewUploadsPaused;
        if (paused) _heldNote.Text = _vm.HoldNote(_l);
        _heldNote.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderQueue()
    {
        var items = _vm.Items;
        _queueEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _queue.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var seen = new HashSet<string>();
        foreach (var item in items)
        {
            seen.Add(item.Id);
            if (!_rows.TryGetValue(item.Id, out var row))
            {
                row = new QueueRow(this, item.Id);
                _rows[item.Id] = row;
                row.Root.BorderBrush = LanternGlass.Res("StudioEdgeBrush");
                _queue.Children.Add(row.Root);
            }

            row.Update(item);
        }

        foreach (var gone in _rows.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _queue.Children.Remove(_rows[gone].Root);
            _rows.Remove(gone);
        }

        // A line between the rows
        for (var i = 0; i < _queue.Children.Count; i++) ((Grid)_queue.Children[i]).BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0);
    }

    private static Border DubBadge(string text) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
        Padding = new Thickness(8, 4, 8, 4),
        Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
    };

    private sealed class QueueRow
    {
        private readonly UploadPage _page;
        private readonly string _id;
        private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _second = new TextBlock { TextWrapping = TextWrapping.Wrap }.Dim(0.8);
        // The symbol font has no hourglass and no crossed-out file: the drawings of Shared/Gtk/Icons
        private const string Hourglass = "M 3 1 h 10 v 2 h -1 v 1.5 c 0 1.5 -1.2 2.6 -2.6 3.5 c 1.4 0.9 2.6 2 2.6 3.5 v 1.5 h 1 v 2 h -10 v -2 h 1 v -1.5 c 0 -1.5 1.2 -2.6 2.6 -3.5 c -1.4 -0.9 -2.6 -2 -2.6 -3.5 v -1.5 h -1 z M 6 3 v 1.5 c 0 0.8 1 1.7 2 2.3 c 1 -0.6 2 -1.5 2 -2.3 v -1.5 z M 8 9.2 c -1 0.6 -2 1.5 -2 2.3 v 1.5 h 4 v -1.5 c 0 -0.8 -1 -1.7 -2 -2.3 z";
        private const string FileGone = "M 4 1 h 5 l 5 5 v 7 c 0 1.1 -0.9 2 -2 2 h -8 c -1.1 0 -2 -0.9 -2 -2 v -10 c 0 -1.1 0.9 -2 2 -2 z M 4 3 v 10 h 8 v -6.2 l -3.8 -3.8 z M 6.35 6.94 l 1.65 1.65 l 1.65 -1.65 l 1.06 1.06 l -1.65 1.65 l 1.65 1.65 l -1.06 1.06 l -1.65 -1.65 l -1.65 1.65 l -1.06 -1.06 l 1.65 -1.65 l -1.65 -1.65 z";

        private readonly Border _icon = new() { Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        private UploadRowIcon _shownIcon = UploadRowIcon.None;
        private readonly StackPanel _dubs = new() { Spacing = 4 };
        private string? _dubSignature;
        private readonly StackPanel _invites = new() { Spacing = 4, Visibility = Visibility.Collapsed };
        private string _inviteSignature = "";
        private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
        private string? _shownButtons;

        public QueueRow(UploadPage page, string id)
        {
            _page = page;
            _id = id;
            Root = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var text = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(_title);
            text.Children.Add(_bar);
            text.Children.Add(BuildSays());
            text.Children.Add(_dubs);
            text.Children.Add(_invites);
            Grid.SetColumn(text, 1);
            _buttons.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_buttons, 2);
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowSpacing = 6;
            Root.Children.Add(FileTile(80, 45));
            Root.Children.Add(text);
            Root.Children.Add(_buttons);
            Root.SizeChanged += (_, e) => PlaceButtons(e.NewSize.Width);
        }

        /// <summary>The row's icon, its sentence and the quieter one under it.</summary>
        private Grid BuildSays()
        {
            var says = new Grid { RowSpacing = 2 };
            says.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            says.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            says.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            says.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(_status, 1);
            Grid.SetColumn(_second, 1);
            Grid.SetRow(_second, 1);
            says.Children.Add(_icon);
            says.Children.Add(_status);
            says.Children.Add(_second);
            return says;
        }

        // Title and status keep at least this much room; with less, the actions go under them instead of beside.
        private const double TextRoom = 220;

        private void PlaceButtons(double width)
        {
            if (width <= 0) return;
            _buttons.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var under = width - 80 - 12 - 12 - _buttons.DesiredSize.Width < TextRoom;
            Grid.SetRow(_buttons, under ? 1 : 0);
            Grid.SetColumn(_buttons, under ? 1 : 2);
            Grid.SetColumnSpan(_buttons, under ? 2 : 1);
            _buttons.HorizontalAlignment = under ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        }

        public Grid Root { get; }

        public void Update(UploadSnapshot item)
        {
            var l = _page._l;
            _title.Text = item.Title;
            var dubs = _page._vm.DubsFor(_id);
            var signature = string.Join("|", dubs.Select(dub => $"{dub.Language}:{dub.State}:{dub.Problem}:{dub.Attempts}:{dub.UploadPercent}"));
            if (_dubSignature != signature)
            {
                _dubSignature = signature;
                _dubs.Children.Clear();
                foreach (var dub in dubs)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    row.Children.Add(DubBadge(StagedText.DubChip(l, dub)));
                    if (dub.CanRetry) row.Children.Add(Act(l["studio.upload.retry"], () => _page._vm.RetryDub(_id, dub)));
                    _dubs.Children.Add(row);
                    if (StagedText.DubProblem(l, dub) is { } problem)
                        _dubs.Children.Add(new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap }.Dim(0.8));
                }
            }
            UpdateInvitations();
            var existing = _page._vm.IsExistingDubRow(_id);
            var says = _page._vm.RowText(l, item);
            var main = existing ? l["studio.upload.dub.existingVideo"] : says.Main;
            var pre = _page._vm.PreEncoder?.StatusOf(_id);
            var preText = pre == null ? null : l.Format(pre.LabelKey, l.Number(pre.Percent));
            var transcribe = _page._vm.TranscribeStatusOf(_id) is { } t ? l.Format(t.LabelKey, l.Number(t.Percent)) : null;
            var second = l.Join(existing ? null : says.Second, preText, transcribe);
            _bar.Visibility = existing || !says.HasBar ? Visibility.Collapsed : Visibility.Visible;
            _bar.Value = item.Fraction;
            // Gold while it sends; quiet while it waits
            if (says.IsMoving) _bar.ClearValue(Control.ForegroundProperty);
            else _bar.Foreground = LanternGlass.Res("StudioRestingBarBrush");
            _status.Text = main;
            _second.Text = second;
            _second.Visibility = second.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var icon = existing ? UploadRowIcon.None : says.Icon;
            if (_shownIcon != icon) _icon.Child = IconOf(icon);
            _shownIcon = icon;
            _icon.Visibility = _icon.Child != null ? Visibility.Visible : Visibility.Collapsed;
            var tone = says.Tone switch
            {
                UploadRowTone.NeedsYou => LanternGlass.Res("StudioSelectedTextBrush"),
                UploadRowTone.Stopped => LanternGlass.Res("StudioDangerBrush"),
                UploadRowTone.Done => Ui.Brush("SystemFillColorSuccessBrush"),
                _ => LanternGlass.Res("StudioTextBrush"),
            };
            _status.Foreground = tone;
            if (_icon.Child is IconElement shown) shown.Foreground = tone;
            AutomationProperties.SetName(_bar, l.Join(Localizer.Isolate(item.Title), main));
            var preRunning = pre is { IsRunning: true };
            // Drawn again only when they change, so the focus stays on them
            var buttons = string.Join(",", says.Buttons) + (preRunning ? ",stop" : "");
            if (_shownButtons == buttons) return;
            _shownButtons = buttons;
            _buttons.Children.Clear();
            foreach (var button in says.Buttons) _buttons.Children.Add(Draw(button, item, says.IsFirstMain && button == says.Buttons[0]));
            if (preRunning)
            {
                var stop = new Button { Content = l["studio.upload.preEncodeStop"] };
                AutomationProperties.SetName(stop, l.Format("studio.upload.preEncodeStopFor", item.Title));
                stop.Click += (_, _) => _page._vm.PreEncoder?.Cancel(_id);
                _buttons.Children.Add(stop);
            }

            PlaceButtons(Root.ActualWidth);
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
            _invites.Children.Clear();
            _invites.Visibility = failed || refused.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (refused.Count > 0) _invites.Children.Add(Ui.Text(CollaborationWords.NotInvited(l, refused)));
            if (!failed) return;
            var row = CollaboratorsField.Columns(6, 1, 0);
            var says = Ui.Text(l.Join(l["studio.collab.field"], l["studio.collab.actionFailed"]));
            says.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(says);
            var again = Ui.Button(l["studio.upload.retry"], () => _page._vm.InviteAgain(_id), name: l.Join(l["studio.upload.retry"], l["studio.collab.field"]), id: "UploadInviteAgain");
            CollaboratorsField.Put(row, again, 1);
            _invites.Children.Add(row);
        }

        private static IconElement? IconOf(UploadRowIcon icon)
        {
            var drawing = icon switch { UploadRowIcon.Turn => Hourglass, UploadRowIcon.FileGone => FileGone, _ => null };
            if (drawing != null) return new PathIcon { Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), drawing) };
            var glyph = Glyph(icon);
            return glyph.Length > 0 ? new FontIcon { Glyph = glyph, FontSize = 16 } : null;
        }

        private static string Glyph(UploadRowIcon icon) => icon switch
        {
            UploadRowIcon.Offline => "\uF384",
            UploadRowIcon.Paused => "\uE769",
            UploadRowIcon.Person => "\uE77B",
            UploadRowIcon.Clock => "\uE823",
            UploadRowIcon.Deleted => "\uE74D",
            UploadRowIcon.Info => "\uE946",
            UploadRowIcon.Problem => "\uE783",
            UploadRowIcon.Done => "\uE930",
            _ => "",
        };

        private Button Draw(UploadRowButton button, UploadSnapshot item, bool isMain)
        {
            var l = _page._l;
            var vm = _page._vm;
            var b = button switch
            {
                UploadRowButton.Pause => Act(l["studio.upload.pause"], () => vm.Pause(_id), "\uE769"),
                UploadRowButton.Resume => Act(l["studio.upload.resume"], () => vm.Resume(_id), "\uE768"),
                // Held by "Pause new uploads": it can still be started on its own
                UploadRowButton.StartNow => Act(l["studio.upload.startNow"], () => vm.Resume(_id), "\uE768"),
                UploadRowButton.SignIn => Act(l["studio.upload.signInButton"], () => Ui.Observe(vm.SignInAsync(), "sign in for an upload")),
                UploadRowButton.Choose => Act(l["studio.upload.chooseVideo"], () => Ui.Observe(ChooseAsync, "choose an upload's file")),
                UploadRowButton.Again => Act(l["studio.upload.retry"], () => vm.TryAgain(_id)),
                UploadRowButton.Terms => Act(l["studio.upload.readTerms"], vm.ReadTerms),
                UploadRowButton.PublishTime => Act(l["studio.upload.publishTime"], () => Ui.Observe(ChooseTimeAsync, "choose an upload's publish time")),
                UploadRowButton.Edit => EditButton(item),
                UploadRowButton.Remove => Act(l["studio.upload.remove"], () => Ui.Observe(vm.RemoveFromListAsync(_id), "remove an upload")),
                _ => Cancel(item),
            };
            if (isMain) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            return b;
        }

        /// <summary>Its video's editor. Several rows have this button, so its name says which video.</summary>
        private Button EditButton(UploadSnapshot item)
        {
            var l = _page._l;
            var edit = Act(l["studio.upload.edit"], () => Ui.Observe(_page._vm.EditVideoAsync(_id), "edit an uploaded video"));
            AutomationProperties.SetName(edit, l.Format("studio.upload.editFor", Localizer.Isolate(item.Title)));
            return edit;
        }

        private async Task ChooseAsync()
        {
            if (await _page._pickVideo() is { } path) await _page._vm.ChooseFileAsync(_id, path);
        }

        /// <summary>Another publish time, in place of the one that passed.</summary>
        private async Task ChooseTimeAsync()
        {
            if (_page._root() is not { } root) return;
            var l = _page._l;
            var zone = Formats.LocalTimeZone();
            var pick = new SchedulePick(l, SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
            var picker = new SchedulePicker(l, pick, () => { });
            picker.Root.MinWidth = 360;
            var dialog = new ContentDialog
            {
                FlowDirection = _page._direction,
                Title = l["studio.upload.publishTime"],
                Content = ScrollRoom.Dialog(picker.Root),
                PrimaryButtonText = l["studio.videos.schedule.title"],
                CloseButtonText = l["common.cancel"],
                DefaultButton = ContentDialogButton.Close,
            };
            pick.Changed += (_, _) => dialog.IsPrimaryButtonEnabled = !pick.IsTooSoon;
            if (await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root) == ContentDialogResult.Primary)
                _page._vm.ChoosePublishTime(_id, pick.Value, zone);
        }

        private Button Act(string text, Action a, string? glyph = null)
        {
            var b = new Button { Content = text };
            if (glyph != null)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
                row.Children.Add(new TextBlock { Text = text });
                b.Content = row;
            }

            AutomationProperties.SetName(b, text + ": " + _title.Text);
            b.Click += (_, _) => a();
            return b;
        }

        private Button Cancel(UploadSnapshot item)
        {
            var l = _page._l;
            var b = new Button { Content = l["studio.upload.cancel"] };
            AutomationProperties.SetName(b, l["studio.upload.cancel"] + ": " + item.Title);
            b.Click += (_, _) => Ui.Observe(async () =>
            {
                if (_page._root() is not { } root) return;
                if (await Confirm.AskAsync(root, _page._direction, l.Format("studio.upload.cancelTitle", Localizer.Isolate(VideoTitle.Short(item.Title))), l["studio.upload.cancelBody"], l["studio.upload.cancelConfirm"], l["studio.upload.keepUploading"]))
                {
                    await _page._vm.CancelAsync(_id);
                }
            }, "confirm upload cancellation");
            return b;
        }
    }

    /// <summary>The user can close the error; it then leaves no gap.</summary>
    private static InfoBar Closable(InfoBar bar)
    {
        bar.IsClosable = true;
        bar.Closed += (b, _) => b.Visibility = Visibility.Collapsed;
        return bar;
    }
}
