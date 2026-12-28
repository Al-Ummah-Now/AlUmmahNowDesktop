using AlUmmahNow.App.Theme;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Path = System.IO.Path;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The editor (E19 19.5): add videos, cut them on one video track, export an MP4 with MediaComposition and queue it
/// for upload. The timeline is drawn with time running left to right in both languages (only the toolbars, labels and
/// clip list follow Arabic's direction); the clip list under it gives the same clips to the keyboard
/// and to screen readers. Titles and lower thirds sit on their own lane under the clips, are previewed over the
/// picture at the playhead, and are drawn into the export with the same painter. Lantern Glass: the project, tools, preview and
/// lanes in one card with a gold playhead; the clips and titles in a card under it.
/// </summary>
internal sealed class TimelinePage
{
    private const double PreviewWidth = 384;
    private const double PreviewHeight = 216;
    private static readonly IReadOnlyList<Lane> Lanes = TrackLanes.Layout(titles: true);
    private static readonly global::Windows.UI.Color VideoTop = global::Windows.UI.Color.FromArgb(0xFF, 0x1F, 0x4C, 0x60);
    private static readonly global::Windows.UI.Color VideoFoot = global::Windows.UI.Color.FromArgb(0xFF, 0x11, 0x33, 0x44);

    // A title block's plum, from its top to its foot: apart from the video's teal and the sound's amber.
    private static readonly global::Windows.UI.Color TitleTop = global::Windows.UI.Color.FromArgb(0xFF, 0x66, 0x41, 0x5D);
    private static readonly global::Windows.UI.Color TitleFoot = global::Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x2D, 0x44);
    private readonly WaveformCache _waves = new(new TranscoderAudioPeaks());
    private readonly Localizer _l;
    private readonly EditorViewModel _vm;
    private readonly ServerProjectViewModel? _server;
    private readonly UploadsViewModel _uploads;
    private readonly Func<Task<IReadOnlyList<string>>> _pickVideos;
    private readonly Func<Task<string?>> _pickProject;
    private readonly Func<string, string, string, Task<string?>> _pickSave;
    private readonly Canvas _canvas;
    private readonly ListView _clips = ScrollRoom.List(new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 });
    private readonly ListView _titles = ScrollRoom.List(new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 });
    private readonly TextBlock _titlesEmpty;
    private readonly Image _frame = new() { Stretch = Stretch.Uniform };
    private readonly Image _overlay = new() { Stretch = Stretch.Uniform };
    private readonly TextBox _arabic;
    private readonly TextBox _english;
    private readonly TextBox _cutStart;
    private readonly TextBox _cutEnd;
    private readonly ComboBox _kind;
    private readonly GdiTitlePainter _painter;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _frameTimer;
    private (string Project, long Ms)? _frameKey;
    private (string Project, long Ms)? _frameWanted;
    private bool _frameBusy;
    private string? _overlayKey;
    private string? _shownTitleId;
    private string? _draggedTitle;
    private TitleGrip _grip;
    private bool _onTitleLane;
    private readonly TextBlock _empty;
    private readonly TextBlock _position;
    private readonly InfoBar _error = Ui.Bar(InfoBarSeverity.Error);
    private readonly LiveLine _fileSaid;
    private readonly StackPanel _exportRow = Ui.Row();
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Width = 360, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _progressText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _doneRow = Ui.Row();
    private readonly TextBlock _done = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, Button> _buttons = new();
    private double _dragStart;
    private string? _dragged;
    private bool _rendering;

    // Server Studio Projects (§4b) controls — created once so inputs and focus are never rebuilt on updates.
    private readonly StackPanel _serverCard = new() { Spacing = 10 };
    private FrameworkElement? _serverCardFrame;
    private readonly ComboBox _serverVideoCombo = new() { MinWidth = 280 };
    private readonly TextBlock _serverActiveLabel = Ui.Text("", dim: true);
    private readonly StackPanel _captionReviewBanner = new() { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly StackPanel _conflictRow = new() { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly InfoBar _serverErrorNotice = Ui.Bar(InfoBarSeverity.Error);
    private readonly InfoBar _serverInfoNotice = Ui.Bar(InfoBarSeverity.Success);
    private readonly StackPanel _appendRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly ComboBox _appendVideoCombo = new() { MinWidth = 280 };
    private readonly InfoBar _appendError = Ui.Bar(InfoBarSeverity.Error);
    private readonly StackPanel _serverExportBox = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel _serverExportStatusRow = Ui.Row();
    private readonly StackPanel _serverExportActions = Ui.Row();
    private readonly StackPanel _serverPublishActions = Ui.Row();
    private readonly StackPanel _serverPublishRow = Ui.Row();
    private string _videoIdsKey = "";
    private string _appendIdsKey = "";

    public TimelinePage(
        Localizer l,
        EditorViewModel vm,
        UploadsViewModel uploads,
        Func<Task<IReadOnlyList<string>>> pickVideos,
        Func<Task<string?>> pickProject,
        Func<string, string, string, Task<string?>> pickSave,
        GdiTitlePainter painter,
        ServerProjectViewModel? server = null,
        Func<XamlRoot?>? root = null)
    {
        _l = l;
        _vm = vm;
        _server = server;
        _uploads = uploads;
        _painter = painter;
        if (_server != null && root != null) _server.Confirm = ConfirmKeys.For(root, _l);
        _frameTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _frameTimer.Interval = TimeSpan.FromMilliseconds(150);
        _frameTimer.IsRepeating = false;
        _frameTimer.Tick += (_, _) => Ui.Observe(GrabFrameAsync(), "read timeline preview frame");
        _pickVideos = pickVideos;
        _pickProject = pickProject;
        _pickSave = pickSave;
        _fileSaid = new(() => Root?.IsLoaded == true) { Text = { HorizontalAlignment = HorizontalAlignment.Right } };

        var project = new Grid { ColumnSpacing = 8 };
        project.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        project.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = l["studio.editor.timeline"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        title.VerticalAlignment = VerticalAlignment.Center;
        project.Children.Add(title);
        var projectButtons = Ui.Row();
        projectButtons.Children.Add(Icon("undo", Symbol.Undo, l["studio.editor.undo"], _vm.Undo));
        projectButtons.Children.Add(Icon("redo", Symbol.Redo, l["studio.editor.redo"], _vm.Redo));
        projectButtons.Children.Add(Add("new", Ui.Button(l["studio.editor.new"], _vm.New)));
        projectButtons.Children.Add(Add("open", Ui.Button(l["studio.editor.open"], () => OpenAsync())));
        projectButtons.Children.Add(Add("save", Ui.Button(l["studio.editor.save"], () => SaveAsync())));
        projectButtons.Children.Add(Add("export", Ui.Button(l["studio.editor.export"], () => ExportAsync())));
        projectButtons.Children.Add(Add("add", Ui.Button(l["studio.editor.addVideos"], () => AddVideosAsync(), accent: true, id: "EditorAddVideos")));
        Grid.SetColumn(projectButtons, 1);
        project.Children.Add(projectButtons);

        var tools = new WrapRow();
        tools.Children.Add(Add("split", Ui.Button(l["studio.editor.split"], () => _vm.Split())));
        tools.Children.Add(Add("trimStart", Ui.Button(l["studio.editor.trimStart"], () => _vm.TrimStartToPlayhead())));
        tools.Children.Add(Add("trimEnd", Ui.Button(l["studio.editor.trimEnd"], () => _vm.TrimEndToPlayhead())));
        tools.Children.Add(Add("join", Ui.Button(l["studio.editor.join"], () => _vm.JoinWithNext())));
        tools.Children.Add(Add("earlier", Ui.Button(l["studio.editor.moveEarlier"], () => _vm.MoveBy(-1))));
        tools.Children.Add(Add("later", Ui.Button(l["studio.editor.moveLater"], () => _vm.MoveBy(1))));
        tools.Children.Add(Add("delete", Ui.Button(l["studio.editor.delete"], () => _vm.Delete())));

        // Cut range row (matches web StudioTimeline.tsx — works on both local and server timelines).
        _cutStart = Ui.PageLabel(new TextBox { Header = l["studio.editor.cutStart"], PlaceholderText = l.InDigits("0.0"), Width = 140, FlowDirection = FlowDirection.LeftToRight }, l.IsRtl);
        _cutEnd = Ui.PageLabel(new TextBox { Header = l["studio.editor.cutEnd"], PlaceholderText = l.InDigits("5.0"), Width = 140, FlowDirection = FlowDirection.LeftToRight }, l.IsRtl);
        _cutStart.KeyDown += OnCutKey;
        _cutEnd.KeyDown += OnCutKey;
        var cutButton = Add("cutRange", Ui.Button(l["studio.editor.cutRange"], SubmitCutRange, id: "EditorCutRange"));
        cutButton.VerticalAlignment = VerticalAlignment.Bottom;
        var cutRow = Ui.Row();
        cutRow.Children.Add(_cutStart);
        cutRow.Children.Add(_cutEnd);
        cutRow.Children.Add(cutButton);

        if (_server != null)
        {
            _appendVideoCombo.Header = l["studio.editor.server.appendSource"];
            var appendBtn = Add("appendChannel", Ui.Button(l["studio.editor.server.appendClip"], () => AppendChannelVideoAsync(), id: "EditorAppendChannel"));
            appendBtn.VerticalAlignment = VerticalAlignment.Bottom;
            _appendRow.Children.Add(_appendVideoCombo);
            _appendRow.Children.Add(appendBtn);
        }

        _position = Ui.Text("", dim: true);

        _exportRow.Children.Add(_progress);
        _exportRow.Children.Add(_progressText);
        _exportRow.Children.Add(Ui.Button(l["studio.editor.cancelExport"], _vm.CancelExport));
        _exportRow.Visibility = Visibility.Collapsed;
        _doneRow.Children.Add(_done);
        _doneRow.Children.Add(Ui.Button(l["studio.editor.upload"], QueueUpload, accent: true));
        _doneRow.Visibility = Visibility.Collapsed;

        // Time runs left to right in both languages, so the canvas is never mirrored by the page's RTL flow.
        // The picture at the playhead with its titles, and the title editor beside it.
        var preview = new Grid
        {
            Width = PreviewWidth,
            Height = PreviewHeight,
            Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(255, 0, 0, 0), HighContrastRole.Window),
            FlowDirection = FlowDirection.LeftToRight,
        };
        preview.Children.Add(_frame);
        preview.Children.Add(_overlay);
        AutomationProperties.SetName(preview, l["studio.editor.previewName"]);
        var previewBox = new StackPanel { Spacing = 6 };
        previewBox.Children.Add(Ui.Text(l["studio.editor.preview"], dim: true));
        previewBox.Children.Add(preview);

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Ui.Heading(l["studio.editor.titles"]));
        _kind = new ComboBox { Header = l["studio.editor.titleKind"], ItemsSource = new[] { l["studio.editor.titleKind.title"], l["studio.editor.titleKind.lowerThird"] }, SelectedIndex = 1, MinWidth = 200 };
        _kind.SelectionChanged += (_, _) =>
        {
            if (_rendering || _vm.SelectedTitle == null) return;
            _vm.SetTitleKind(Kind());
        };
        panel.Children.Add(_kind);
        // The boxes sit in the page's flow; their text runs and aligns in its own language's direction (as on the Brand page).
        _arabic = new TextBox { Header = l["studio.editor.titleArabic"], TextReadingOrder = TextReadingOrder.DetectFromContent, TextAlignment = TextAlignment.DetectFromContent };
        _english = new TextBox { Header = l["studio.editor.titleEnglish"], TextReadingOrder = TextReadingOrder.DetectFromContent, TextAlignment = TextAlignment.DetectFromContent };
        _arabic.KeyDown += OnTitleKey;
        _english.KeyDown += OnTitleKey;
        panel.Children.Add(UpTo(520, _arabic));
        panel.Children.Add(UpTo(520, _english));
        var titleRow1 = new WrapRow();
        titleRow1.Children.Add(Add("addTitle", Ui.Button(l["studio.editor.addTitle"], SubmitTitle, accent: true, id: "EditorAddTitle")));
        titleRow1.Children.Add(Add("saveTitle", Ui.Button(l["studio.editor.saveTitle"], SubmitTitle, accent: true, id: "EditorSaveTitle")));
        titleRow1.Children.Add(Add("newTitle", Ui.Button(l["studio.editor.newTitle"], () => _vm.SelectTitle(null))));
        titleRow1.Children.Add(Add("removeTitle", Ui.Button(l["studio.editor.removeTitle"], () => _vm.RemoveTitle())));
        var titleRow2 = new WrapRow();
        titleRow2.Children.Add(Add("titleStart", Ui.Button(l["studio.editor.titleStart"], () => _vm.TitleStartToPlayhead())));
        titleRow2.Children.Add(Add("titleEnd", Ui.Button(l["studio.editor.titleEnd"], () => _vm.TitleEndToPlayhead())));
        titleRow2.Children.Add(Add("titleMove", Ui.Button(l["studio.editor.titleMove"], () => _vm.MoveTitleToPlayhead())));
        panel.Children.Add(titleRow1);
        panel.Children.Add(titleRow2);
        panel.Children.Add(Ui.Text(l["studio.editor.titleBrand"], dim: true));

        var stage = new Grid { ColumnSpacing = 16 };
        stage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stage.Children.Add(previewBox);
        Grid.SetColumn(panel, 1);
        stage.Children.Add(panel);

        _canvas = new Canvas
        {
            Height = Math.Ceiling(TrackLanes.Height(Lanes)),
            FlowDirection = FlowDirection.LeftToRight,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        AutomationProperties.SetName(_canvas, l["studio.editor.timeline"]);
        // The label column at the page's start side, the lanes beside it.
        var frame = new Grid { ColumnSpacing = 8 };
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TrackLanes.LabelWidth) });
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frame.Children.Add(LaneNames());
        Grid.SetColumn(_canvas, 1);
        frame.Children.Add(_canvas);
        // A clip's waveform arrives once its file is read.
        _waves.Ready += _ => _canvas.DispatcherQueue.TryEnqueue(Draw);
        _canvas.SizeChanged += (_, _) => Draw();
        _canvas.PointerPressed += OnPressed;
        _canvas.PointerReleased += OnReleased;
        _canvas.KeyDown += OnKey;
        _canvas.ActualThemeChanged += (_, _) => Draw();

        _empty = Ui.Text(l["studio.editor.empty"], dim: true);
        _clips.SelectionChanged += (_, _) =>
        {
            if (_rendering || _clips.SelectedIndex < 0) return;
            if (_vm.Clips.ElementAtOrDefault(_clips.SelectedIndex) is not { } clip) return;
            _vm.Seek(clip.TimelineStartMs);
            _vm.Select(clip.ClipId);
        };
        AutomationProperties.SetName(_clips, l["studio.editor.clips"]);
        _titlesEmpty = Ui.Text(l["studio.editor.titlesEmpty"], dim: true);
        _titles.SelectionChanged += (_, _) =>
        {
            if (_rendering || _titles.SelectedIndex < 0) return;
            if (_vm.Titles.ElementAtOrDefault(_titles.SelectedIndex) is not { } title) return;
            _vm.Seek(title.StartMs);
            _vm.SelectTitle(title.Id);
        };
        AutomationProperties.SetName(_titles, l["studio.editor.titles"]);

        // Clips and titles side by side, each a list the keyboard and screen readers can use.
        var lists = new Grid { ColumnSpacing = 16 };
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var clipsColumn = new StackPanel { Spacing = 8 };
        clipsColumn.Children.Add(CardTitle(l["studio.editor.clips"]));
        clipsColumn.Children.Add(_clips);
        lists.Children.Add(clipsColumn);
        var titlesColumn = new StackPanel { Spacing = 8 };
        titlesColumn.Children.Add(CardTitle(l["studio.editor.titles"]));
        titlesColumn.Children.Add(_titlesEmpty);
        titlesColumn.Children.Add(_titles);
        Grid.SetColumn(titlesColumn, 1);
        lists.Children.Add(titlesColumn);

        _position.Foreground = LanternGlass.Res("StudioLinkBrush");
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(project);
        body.Children.Add(_fileSaid.Text);
        body.Children.Add(tools);
        body.Children.Add(cutRow);
        if (_server != null)
        {
            body.Children.Add(_appendRow);
            body.Children.Add(_appendError);
        }

        body.Children.Add(_position);
        body.Children.Add(_error);
        body.Children.Add(_exportRow);
        body.Children.Add(_doneRow);
        body.Children.Add(stage);
        body.Children.Add(frame);
        body.Children.Add(_empty);
        body.Children.Add(Ui.Text(l["studio.editor.hint"], dim: true));
        var page = new StackPanel { Spacing = 18, Padding = new Thickness(24, 16, 24, 24) };
        if (_server != null)
        {
            BuildServerPanel();
            _serverCardFrame = LanternGlass.Card(_serverCard);
            page.Children.Add(_serverCardFrame);
        }

        page.Children.Add(LanternGlass.Card(body));
        page.Children.Add(LanternGlass.Card(lists));
        Root = new ScrollViewer { Content = page };

        var undo = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Z, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        undo.Invoked += (_, e) => { _vm.Undo(); e.Handled = true; };
        var redo = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Y, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        redo.Invoked += (_, e) => { _vm.Redo(); e.Handled = true; };
        page.KeyboardAccelerators.Add(undo);
        page.KeyboardAccelerators.Add(redo);

        _vm.PropertyChanged += (_, _) => Render();
        if (_server != null) _server.PropertyChanged += (_, _) => Render();
        Render();
    }

    public ScrollViewer Root { get; }

    /// <summary>CI: whether preview frame decoding, clip waveforms, server project loading, and title overlay rendering have settled.</summary>
    public bool IsSceneSettled =>
        !_vm.IsBusy
        && !_vm.IsExporting
        && !(_server?.IsLoadingProject ?? false)
        && !(_server?.IsLoadingVideos ?? false)
        && (_vm.Clips.Count == 0
            || _vm.IsServerProject
            || (!_frameBusy && _frameKey == _frameWanted && _vm.Clips.All(c => !EdlProject.IsLocalMediaPath(c.Path) || _waves.TryGet(c.Path, out _))))
        && (_vm.TitlesOnScreen.Count == 0 || _overlay.Source != null);

    private void BuildServerPanel()
    {
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = CardTitle(_l["studio.editor.server.heading"]);
        heading.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(heading);
        var headButtons = Ui.Row();
        headButtons.Children.Add(Add("serverLocal", Ui.Button(_l["studio.editor.server.localProject"], () => _server?.CloseServerProject(), id: "EditorServerLocal")));
        headButtons.Children.Add(Add("serverSave", Ui.Button(_l["studio.editor.server.save"], () => _server!.SaveProjectAsync(), id: "EditorServerSave")));
        headButtons.Children.Add(Add("serverExport", Ui.Button(_l["studio.editor.server.export"], () => _server!.StartExportAsync(), accent: true, id: "EditorServerExport")));
        Grid.SetColumn(headButtons, 1);
        head.Children.Add(headButtons);
        _serverCard.Children.Add(head);

        _serverVideoCombo.Header = _l["studio.editor.server.pickVideo"];
        var openBtn = Add("serverOpen", Ui.Button(_l["studio.editor.server.openVideo"], () => OpenSelectedServerVideoAsync(), id: "EditorServerOpen"));
        openBtn.VerticalAlignment = VerticalAlignment.Bottom;
        var picker = Ui.Row();
        picker.Children.Add(_serverVideoCombo);
        picker.Children.Add(openBtn);
        _serverCard.Children.Add(picker);

        Ui.Status(_serverActiveLabel, null);
        _serverCard.Children.Add(_serverActiveLabel);

        // Caption timing review banner + Dismiss button.
        var reviewText = Ui.Text(_l["studio.editor.server.reviewCaptions"]);
        reviewText.VerticalAlignment = VerticalAlignment.Center;
        _captionReviewBanner.Children.Add(reviewText);
        _captionReviewBanner.Children.Add(Add("dismissCaptionReview", Ui.Button(_l["studio.editor.server.dismissCaptionReview"], () => _server!.DismissCaptionReviewAsync(), id: "EditorDismissCaptionReview")));
        _serverCard.Children.Add(_captionReviewBanner);

        // Revision conflict notice + Reload latest button.
        var conflictText = Ui.Text(_l["studio.editor.server.conflict"]);
        conflictText.Foreground = LanternGlass.Res("StudioDangerBrush");
        conflictText.VerticalAlignment = VerticalAlignment.Center;
        _conflictRow.Children.Add(conflictText);
        _conflictRow.Children.Add(Add("serverReload", Ui.Button(_l["studio.editor.server.reload"], () => _server!.ReloadProjectAsync(), id: "EditorServerReload")));
        _serverCard.Children.Add(_conflictRow);

        _serverCard.Children.Add(_serverErrorNotice);
        _serverCard.Children.Add(_serverInfoNotice);

        // Server MP4 export & publish status + actions (two compact rows so nothing clips at 1024px).
        _serverExportBox.Children.Add(_serverExportStatusRow);
        _serverExportActions.Children.Add(Add("serverRetryExport", Ui.Button(_l["studio.editor.server.retry"], () => _server!.RetryExportAsync(), id: "EditorServerRetry")));
        _serverExportActions.Children.Add(Add("serverDownload", Ui.Button(_l["studio.editor.server.download"], () => DownloadServerExportAsync(), id: "EditorServerDownload")));
        _serverPublishActions.Children.Add(Add("serverReplace", Ui.Button(_l["studio.editor.server.replace"], () => _server!.PublishAsync(StudioPublishMode.Replace), id: "EditorServerReplace")));
        _serverPublishActions.Children.Add(Add("serverSaveDraft", Ui.Button(_l["studio.editor.server.saveDraft"], () => _server!.PublishAsync(StudioPublishMode.Draft), id: "EditorServerSaveDraft")));
        _serverPublishActions.Children.Add(Add("serverRestore", Ui.Button(_l["studio.editor.server.restore"], () => _server!.PublishAsync(StudioPublishMode.Revert), id: "EditorServerRestore")));
        _serverExportBox.Children.Add(_serverExportActions);
        _serverExportBox.Children.Add(_serverPublishActions);
        _serverExportBox.Children.Add(_serverPublishRow);
        _serverCard.Children.Add(_serverExportBox);
    }

    /// <summary>An icon and a name for each lane, level with it, as in the first Timeline picture.</summary>
    private StackPanel LaneNames()
    {
        var names = new StackPanel();
        var y = 0.0;
        foreach (var lane in Lanes)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Height = lane.Height, Margin = new Thickness(0, lane.Top - y, 0, 0) };
            var icon = new SymbolIcon(lane.Kind switch { LaneKind.Video => Symbol.Video, LaneKind.Audio => Symbol.Audio, _ => Symbol.Font }) { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = _l[lane.Kind switch { LaneKind.Video => "studio.timeline.video", LaneKind.Audio => "studio.timeline.audio", _ => "studio.editor.titles" }], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            names.Children.Add(row);
            y = lane.Bottom;
        }

        return names;
    }

    /// <summary>CI scene: two videos, the first split in the middle and its second half selected.</summary>
    public async Task RunSceneAsync(IReadOnlyList<string> files)
    {
        await _vm.AddVideosAsync(files);
        if (_vm.Clips.FirstOrDefault() is { } first)
        {
            _vm.ClickAt(first.TimelineStartMs + (first.TimelineDurationMs / 2));
            _vm.Split();
            _vm.ClickAt(_vm.PlayheadMs + 400);
        }
    }

    /// <summary>CI scene: the cut, then a bilingual lower third and a centred title; the playhead on the lower third.</summary>
    public async Task RunTitlesSceneAsync(IReadOnlyList<string> files)
    {
        await RunSceneAsync(files);
        foreach (var (ms, kind, ar, en) in EditorScenes.Titles)
        {
            _vm.Seek(ms);
            _vm.AddTitle(kind, ar, en);
        }

        _vm.Seek(EditorScenes.PreviewMs);
        _vm.SelectTitle(_vm.TitlesOnScreen.FirstOrDefault()?.Id);
    }

    private TitleKind Kind() => _kind.SelectedIndex == 0 ? TitleKind.Title : TitleKind.LowerThird;

    private void SubmitTitle()
    {
        if (_vm.SelectedTitle != null) _vm.SetTitleText(_arabic.Text, _english.Text);
        else if (_vm.AddTitle(Kind(), _arabic.Text, _english.Text)) _shownTitleId = _vm.SelectedTitleId;
    }

    private void OnTitleKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Enter) return;
        SubmitTitle();
        e.Handled = true;
    }

    /// <summary>As wide as its place, up to a limit, from the start of it (a stretched box with a MaxWidth stands in the middle).</summary>
    private static Grid UpTo(double width, FrameworkElement content)
    {
        var place = new Grid();
        place.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = width });
        place.Children.Add(content);
        return place;
    }

    private static TextBlock CardTitle(string text)
    {
        var title = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        return title;
    }

    private Button Add(string name, Button button)
    {
        _buttons[name] = button;
        return button;
    }

    private Button Icon(string name, Symbol symbol, string label, Action click)
    {
        var b = new Button { Content = new SymbolIcon(symbol) };
        AutomationProperties.SetName(b, label);
        ToolTipService.SetToolTip(b, label);
        b.Click += (_, _) => click();
        return Add(name, b);
    }

    private void Render()
    {
        _rendering = true;
        try
        {
            var clips = _vm.Clips;
            var serverBusy = _server?.IsBusy == true;
            var busy = _vm.IsBusy || _vm.IsExporting || serverBusy;
            var serverMode = _server?.IsServerMode == true;
            _buttons["split"].IsEnabled = !busy && _vm.CanSplit;
            _buttons["trimStart"].IsEnabled = !busy && _vm.CanTrimStart;
            _buttons["trimEnd"].IsEnabled = !busy && _vm.CanTrimEnd;
            _buttons["join"].IsEnabled = !busy && _vm.CanJoin;
            var index = _vm.Target is { } t ? clips.ToList().FindIndex(c => c.ClipId == t.ClipId) : -1;
            _buttons["earlier"].IsEnabled = !busy && index > 0;
            _buttons["later"].IsEnabled = !busy && index >= 0 && index < clips.Count - 1;
            _buttons["delete"].IsEnabled = !busy && _vm.CanDelete;
            _buttons["undo"].IsEnabled = !busy && _vm.CanUndo;
            _buttons["redo"].IsEnabled = !busy && _vm.CanRedo;
            _buttons["cutRange"].IsEnabled = !busy && clips.Count > 0;
            _buttons["export"].IsEnabled = _vm.CanExport;
            _buttons["save"].IsEnabled = !busy && !serverMode && clips.Count > 0;
            _buttons["add"].IsEnabled = !busy && !serverMode;
            _buttons["open"].IsEnabled = !busy;
            _buttons["new"].IsEnabled = !busy && (clips.Count > 0 || _vm.CanUndo || serverMode);
            RenderServer();
            var title = _vm.SelectedTitle;
            _buttons["addTitle"].Visibility = title == null ? Visibility.Visible : Visibility.Collapsed;
            _buttons["addTitle"].IsEnabled = !busy && _vm.CanAddTitle;
            _buttons["saveTitle"].Visibility = title != null ? Visibility.Visible : Visibility.Collapsed;
            _buttons["saveTitle"].IsEnabled = !busy;
            foreach (var name in new[] { "newTitle", "titleStart", "titleEnd", "titleMove", "removeTitle" }) _buttons[name].IsEnabled = !busy && title != null;
            if (title?.Id != _shownTitleId)
            {
                // Selecting a title shows its text; leaving it clears the boxes for the next one.
                _shownTitleId = title?.Id;
                _arabic.Text = title?.In("ar") ?? "";
                _english.Text = title?.In("en") ?? "";
            }

            if (title != null) _kind.SelectedIndex = TitleTemplates.KindOf(title) == TitleKind.Title ? 0 : 1;

            var titles = _vm.Titles;
            _titlesEmpty.Visibility = titles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _titles.Items.Clear();
            foreach (var item in titles)
            {
                var kind = _l[TitleTemplates.KindOf(item) == TitleKind.Title ? "studio.editor.titleKind.title" : "studio.editor.titleKind.lowerThird"];
                _titles.Items.Add(new TextBlock { Text = _l.Format("studio.editor.titleItem", Localizer.Isolate(TitleTemplates.Label(item, _l.Language)), kind, Localizer.IsolateLtr(EditorTime.Format(item.StartMs)), Localizer.IsolateLtr(EditorTime.Format(item.EndMs))) });
            }

            _titles.SelectedIndex = title != null ? titles.ToList().FindIndex(t => t.Id == title.Id) : -1;

            _empty.Visibility = clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _position.Text = _l.Join(
                _l.Format("studio.editor.playhead", Localizer.IsolateLtr(Time(_vm.PlayheadMs))),
                _l.Format("studio.editor.length", Localizer.IsolateLtr(Time(_vm.Timeline.DurationMs))));
            Ui.Show(_error, _vm.ErrorText(_l));
            _fileSaid.Show(_vm.FileMessage?.Text(_l), _vm.FileMessage?.IsError == true, _vm.FileMessage);
            _exportRow.Visibility = _vm.IsExporting ? Visibility.Visible : Visibility.Collapsed;
            _progress.Value = _vm.ExportProgress;
            _progressText.Text = _l.Format("studio.editor.exporting", _l.Number((long)Math.Round(_vm.ExportProgress * 100)));
            _doneRow.Visibility = _vm.ExportedPath != null && !_vm.IsExporting ? Visibility.Visible : Visibility.Collapsed;
            if (_vm.ExportedPath is { } exported) _done.Text = _l.Format("studio.editor.exported", Localizer.IsolateFileName(Path.GetFileName(exported)));

            _clips.Items.Clear();
            foreach (var c in clips)
            {
                var text = _l.Format("studio.editor.clip", Localizer.Isolate(Name(c)), Localizer.IsolateLtr(Time(c.TimelineStartMs)), Localizer.IsolateLtr(Time(EditorViewModel.End(c))));
                _clips.Items.Add(new TextBlock { Text = text });
            }

            _clips.SelectedIndex = _vm.Selected is { } s ? clips.ToList().FindIndex(c => c.ClipId == s.ClipId) : -1;
        }
        finally
        {
            _rendering = false;
        }

        Draw();
        Ui.Observe(DrawOverlayAsync(), "draw timeline titles");
        RequestFrame();
    }

    private void RenderServer()
    {
        if (_server == null || _serverCardFrame == null) return;
        var canEdit = _server.CanEdit;
        _serverCardFrame.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        if (!canEdit)
        {
            _appendRow.Visibility = Visibility.Collapsed;
            Ui.Show(_appendError, null);
            return;
        }

        var videos = _server.ChannelVideos;
        var videoKey = string.Join("|", videos.Select(v => v.Id + ":" + _server.VideoTitle(v)));
        if (videoKey != _videoIdsKey)
        {
            _videoIdsKey = videoKey;
            _serverVideoCombo.ItemsSource = videos.Select(_server.VideoTitle).ToList();
            if (videos.Count > 0 && _serverVideoCombo.SelectedIndex < 0) _serverVideoCombo.SelectedIndex = 0;
        }

        if (_server.ActiveVideo is { } active)
        {
            var idx = videos.ToList().FindIndex(v => v.Id == active.Id);
            if (idx >= 0 && _serverVideoCombo.SelectedIndex != idx) _serverVideoCombo.SelectedIndex = idx;
        }

        var mode = _server.IsServerMode;
        _buttons["serverOpen"].IsEnabled = !_server.IsBusy && videos.Count > 0;
        _buttons["serverLocal"].Visibility = mode ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverLocal"].IsEnabled = !_server.IsBusy;
        _buttons["serverSave"].Visibility = mode ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverSave"].IsEnabled = _server.CanSave;
        _buttons["serverExport"].Visibility = mode ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverExport"].IsEnabled = _server.CanStartExport;

        Ui.Status(_serverActiveLabel, mode && _server.ActiveVideo != null
            ? _l.Format("studio.editor.server.editing", Localizer.Isolate(_server.VideoTitle(_server.ActiveVideo)))
            : null);

        _captionReviewBanner.Visibility = _server.CaptionTimingReview && mode ? Visibility.Visible : Visibility.Collapsed;
        _buttons["dismissCaptionReview"].IsEnabled = _server.CanDismissCaptionReview;

        _conflictRow.Visibility = _server.HasConflict && mode ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverReload"].IsEnabled = !_server.IsBusy;

        if (_server.Notice is { } notice && !(_server.HasConflict && notice.Key == "studio.editor.server.conflict"))
        {
            Ui.Show(_serverErrorNotice, notice.IsError ? notice.Text(_l) : null);
            Ui.Show(_serverInfoNotice, notice.IsError ? null : notice.Text(_l));
        }
        else
        {
            Ui.Show(_serverErrorNotice, null);
            Ui.Show(_serverInfoNotice, null);
        }

        // Append channel video controls
        var appendable = _server.AppendableVideos;
        var appendKey = string.Join("|", appendable.Select(v => v.Id + ":" + _server.VideoTitle(v)));
        if (appendKey != _appendIdsKey)
        {
            _appendIdsKey = appendKey;
            _appendVideoCombo.ItemsSource = appendable.Select(_server.VideoTitle).ToList();
            if (appendable.Count > 0 && _appendVideoCombo.SelectedIndex < 0) _appendVideoCombo.SelectedIndex = 0;
        }

        _appendRow.Visibility = mode && appendable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _buttons["appendChannel"].IsEnabled = mode && !_server.IsBusy && appendable.Count > 0;
        Ui.Show(_appendError, _server.AppendErrorKey is { } aKey ? _l[aKey] : null);

        // Server export & publication section
        var showExportSection = mode && (_server.Export != null || _server.Publication != null || !string.IsNullOrEmpty(_server.ActiveExportId));
        _serverExportBox.Visibility = showExportSection ? Visibility.Visible : Visibility.Collapsed;
        _serverExportStatusRow.Children.Clear();
        if (_server.Export is { } export)
        {
            if (export.Status == StudioExportStatus.Queued)
            {
                if (!AlUmmahNow.App.Demo.DemoHooks.Demo) _serverExportStatusRow.Children.Add(new ProgressRing { Width = 18, Height = 18, IsActive = true });
                _serverExportStatusRow.Children.Add(Ui.Text(_l["studio.editor.server.exporting"]));
            }
            else if (export.Status == StudioExportStatus.Failed)
            {
                var failedText = string.IsNullOrEmpty(export.FailureReason)
                    ? _l["studio.editor.server.exportFailed"]
                    : _l.Format("studio.editor.server.exportFailedReason", export.FailureReason!);
                var lbl = Ui.Text(failedText);
                lbl.Foreground = LanternGlass.Res("StudioDangerBrush");
                _serverExportStatusRow.Children.Add(lbl);
            }
            else
            {
                _serverExportStatusRow.Children.Add(Ui.Text(_l["studio.editor.server.exportReady"]));
            }
        }

        var isFailed = _server.Export?.Status == StudioExportStatus.Failed;
        var isReady = _server.Export?.Status == StudioExportStatus.Ready;
        _buttons["serverRetryExport"].Visibility = isFailed ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverRetryExport"].IsEnabled = _server.CanStartExport;
        _buttons["serverDownload"].Visibility = isReady ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverDownload"].IsEnabled = _server.CanDownloadExport;
        _buttons["serverReplace"].Visibility = isReady && _server.CanPublish ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverReplace"].IsEnabled = _server.CanReplaceMedia;
        _buttons["serverSaveDraft"].Visibility = isReady && _server.CanPublish ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverSaveDraft"].IsEnabled = _server.CanSaveAsNew;
        _buttons["serverRestore"].Visibility = _server.CanPublish && !string.IsNullOrEmpty(_server.ActiveExportId) ? Visibility.Visible : Visibility.Collapsed;
        _buttons["serverRestore"].IsEnabled = _server.CanRestoreOriginal;
        _serverExportActions.Visibility = isFailed || isReady ? Visibility.Visible : Visibility.Collapsed;
        _serverPublishActions.Visibility = _server.CanPublish && (isReady || !string.IsNullOrEmpty(_server.ActiveExportId)) ? Visibility.Visible : Visibility.Collapsed;

        _serverPublishRow.Children.Clear();
        if (_server.Publication is { } pub)
        {
            if (pub.Status == StudioPublicationStatus.Processing)
            {
                if (!AlUmmahNow.App.Demo.DemoHooks.Demo) _serverPublishRow.Children.Add(new ProgressRing { Width = 18, Height = 18, IsActive = true });
                _serverPublishRow.Children.Add(Ui.Text(_l["studio.editor.server.processing"]));
            }
            else if (pub.Status == StudioPublicationStatus.Failed)
            {
                var lbl = Ui.Text(_l["studio.editor.server.failed"]);
                lbl.Foreground = LanternGlass.Res("StudioDangerBrush");
                _serverPublishRow.Children.Add(lbl);
            }
            else
            {
                _serverPublishRow.Children.Add(Ui.Text(_l["studio.editor.server.published"]));
                if (_server.PublishedDraftVideoId != null && _server.OpenDraftVideo != null)
                {
                    _serverPublishRow.Children.Add(Ui.Button(_l["studio.editor.server.draftLink"], _server.OpenPublishedDraft));
                }
            }
        }
    }

    private void OnCutKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Enter) return;
        SubmitCutRange();
        e.Handled = true;
    }

    private void SubmitCutRange()
    {
        if (!Localizer.TryParseSeconds(_cutStart.Text, out var startMs) || !Localizer.TryParseSeconds(_cutEnd.Text, out var endMs))
        {
            _vm.CutRange(-1, -1);
            return;
        }

        if (_vm.CutRange(startMs, endMs))
        {
            _cutStart.Text = "";
            _cutEnd.Text = "";
        }
    }

    private async Task OpenSelectedServerVideoAsync()
    {
        if (_server == null) return;
        var index = _serverVideoCombo.SelectedIndex;
        if (index < 0 || index >= _server.ChannelVideos.Count) return;
        await _server.OpenVideoAsync(_server.ChannelVideos[index]);
    }

    private async Task AppendChannelVideoAsync()
    {
        if (_server == null) return;
        var list = _server.AppendableVideos;
        var index = _appendVideoCombo.SelectedIndex;
        if (index < 0 || index >= list.Count) return;
        await _server.AppendChannelVideoAsync(list[index]);
    }

    private async Task DownloadServerExportAsync()
    {
        if (_server?.ActiveVideo is not { } video || !_server.CanDownloadExport) return;
        await _server.DownloadExportAsync(() => _pickSave(StudioProjectsRules.SuggestedDownloadName(video.Id), "MP4", ".mp4"));
    }

    /// <summary>The titles at the playhead, drawn by the export's painter onto a transparent picture over the frame.</summary>
    private async Task DrawOverlayAsync()
    {
        var settings = _vm.Settings;
        var titles = _vm.TitlesOnScreen;
        var decor = _vm.Decor;
        var key = string.Join("|", titles.Select(t => t.Id + "@" + t.StartMs + "+" + t.DurationMs + ":" + string.Join(",", t.Text.Values) + t.Style.GetHashCode()))
            + $"#{settings.Width}x{settings.Height}#{decor.Style}{decor.Side}{decor.Accent}{decor.Logo?.Length}";
        if (key == _overlayKey) return;
        _overlayKey = key;
        if (titles.Count == 0)
        {
            _overlay.Source = null;
            return;
        }

        using var bitmap = _painter.Render(titles, decor, settings.Width, settings.Height);
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        png.Position = 0;
        var image = new BitmapImage();
        using var stream = png.AsRandomAccessStream();
        await image.SetSourceAsync(stream);
        if (key == _overlayKey) _overlay.Source = image;
    }

    /// <summary>Asks MediaComposition for the picture at the playhead, at most one at a time; the newest request wins.</summary>
    private void RequestFrame()
    {
        if (_vm.Clips.Count == 0 || _vm.IsServerProject || _vm.Clips.Any(c => !EdlProject.IsLocalMediaPath(c.Path)))
        {
            _frame.Source = null;
            _frameKey = null;
            return;
        }

        var key = (_vm.Project, _vm.PlayheadMs);
        if (_frameKey == key || _frameWanted == key) return;
        _frameWanted = key;
        _frameTimer.Stop();
        _frameTimer.Start();
    }

    private async Task GrabFrameAsync()
    {
        if (_frameBusy || _frameWanted is not { } key) return;
        _frameBusy = true;
        try
        {
            var settings = _vm.Settings;
            var height = (int)PreviewHeight * 2;
            var width = Math.Max(2, (int)Math.Round(height * (double)settings.Width / Math.Max(1, settings.Height)));
            using var stream = await MediaCompositionRenderer.FrameAsync(_vm.Timeline, key.Ms, width, height, CancellationToken.None);
            var image = new BitmapImage();
            await image.SetSourceAsync(stream);
            _frame.Source = image;
            _frameKey = key;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is NotSupportedException || ex is System.Runtime.InteropServices.COMException || ex is UnauthorizedAccessException)
        {
            // The preview still shows the titles, over black.
            AlUmmahNow.CoreBridge.Logging.Log.For("editor").Warn("no preview frame", ex);
            _frame.Source = null;
            _frameKey = key;
        }
        finally
        {
            _frameBusy = false;
        }

        if (_frameWanted is { } wanted && wanted != _frameKey) Ui.Observe(GrabFrameAsync(), "read timeline preview frame");
    }

    private TimelineViewport Viewport() => TimelineViewport.Fit(_vm.Timeline.DurationMs, Math.Max(1, _canvas.ActualWidth), EditorTime.TimeIsRtl);

    private void Draw()
    {
        _canvas.Children.Clear();
        if (_canvas.ActualWidth <= 0) return;
        var v = Viewport();
        var dim = Ui.Brush("TextFillColorSecondaryBrush");
        var duration = Math.Max(1000, _vm.Timeline.DurationMs);
        var step = duration > 120_000 ? 10_000 : duration > 30_000 ? 5_000 : 1_000;
        for (long ms = 0; ms <= duration; ms += step)
        {
            var x = v.ToX(ms);
            var major = ms % (step * 5) == 0;
            var length = major ? TimelineRuler.Tick + 4 : TimelineRuler.Tick;
            var tick = new Rectangle { Width = 1, Height = length, Fill = dim };
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, TimelineRuler.Height - length);
            _canvas.Children.Add(tick);
            if (major)
            {
                var label = new TextBlock { Text = Time(ms), FontSize = 11, Foreground = dim };
                label.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                Place(label, TimelineRuler.LabelLeft(x, label.DesiredSize.Width, v.Width), 2, alignEnd: false);
            }
        }

        // Lantern Glass clips: a deep teal gradient with a gold edge, the clip's sound an amber block under it with its
        // own waveform; the selected clip glows.
        var video = TrackLanes.Of(Lanes, LaneKind.Video);
        var audio = TrackLanes.Of(Lanes, LaneKind.Audio);
        var fill = LanternGlass.Down(global::Windows.UI.Color.FromArgb(0xFF, 0x1F, 0x4C, 0x60), global::Windows.UI.Color.FromArgb(0xFF, 0x11, 0x33, 0x44));
        var sound = LanternGlass.Down(global::Windows.UI.Color.FromArgb(0xFF, 0x8E, 0x6C, 0x53), global::Windows.UI.Color.FromArgb(0xFF, 0x6B, 0x4F, 0x3C));
        var bars = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xD9, 0xF5, 0xCF, 0x92), HighContrastRole.Text);
        var onFill = LanternGlass.Brush(LanternGlass.OnNight, HighContrastRole.Text);
        var edge = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0x73, LanternGlass.GoldEdge.R, LanternGlass.GoldEdge.G, LanternGlass.GoldEdge.B), HighContrastRole.Text);
        var glowEdge = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.Highlight);
        var gold = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight);
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            var selected = c.ClipId == _vm.SelectedClipId;
            Block(left, video, w, fill, selected ? glowEdge : edge, selected);
            Block(left, audio, w, sound, selected ? glowEdge : edge, selected);
            Wave(c, left, w, audio, bars);
        }

        // The Titles lane: time still runs left to right; each block a muted plum with the gold edge, the selected one
        // glowing.
        var titles = TrackLanes.Of(Lanes, LaneKind.Titles);
        var titleFill = LanternGlass.Down(TitleTop, TitleFoot);
        foreach (var t in _vm.Titles)
        {
            var (left, w) = Span(v, t.StartMs, t.EndMs);
            var selected = t.Id == _vm.SelectedTitleId;
            Block(left, titles, w, titleFill, selected ? glowEdge : edge, selected);
        }

        // The line runs through every lane; it begins under the labels, so a time label is never covered.
        var px = v.ToX(_vm.PlayheadMs);
        const double under = TimelineRuler.LabelRoom;
        var below = Math.Max(0, Lanes[^1].Bottom + 2 - under);
        var glow = new Rectangle { Width = 8, Height = below, Fill = LanternGlass.Brush(LanternGlass.GoldAt(0x40), HighContrastRole.None) };
        Canvas.SetLeft(glow, px - 4);
        Canvas.SetTop(glow, under);
        _canvas.Children.Add(glow);
        var head = new Rectangle { Width = 2, Height = below, Fill = gold };
        Canvas.SetLeft(head, px - 1);
        Canvas.SetTop(head, under);
        _canvas.Children.Add(head);
        var cap = new Polygon { Fill = gold, Points = { new global::Windows.Foundation.Point(px - 7, under), new global::Windows.Foundation.Point(px + 7, under), new global::Windows.Foundation.Point(px + 7, under + 6), new global::Windows.Foundation.Point(px, under + TimelineRuler.HandleHeight), new global::Windows.Foundation.Point(px - 7, under + 6) } };
        _canvas.Children.Add(cap);

        // The names and lengths last, each on a chip of its clip's colour: the playhead passes under them.
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            var room = Math.Max(0, w - (2 * TrackLanes.TextInset));
            Chip(Name(c), left + TrackLanes.TextInset, video, TrackLanes.NameTop, room, 14, onFill);
            Chip(Time(c.TimelineDurationMs), left + TrackLanes.TextInset, video, TrackLanes.LengthTop, room, 11, onFill);
        }

        // Each title's text, on a chip of its block's plum; it shapes in its own direction inside.
        foreach (var t in _vm.Titles)
        {
            var (left, w) = Span(v, t.StartMs, t.EndMs);
            Chip(TitleTemplates.Label(t, _l.Language), left + TrackLanes.TextInset, titles, 11, Math.Max(0, w - (2 * TrackLanes.TextInset)), 12, onFill, TitleTop, TitleFoot);
        }
    }

    /// <summary>A block's colour at <paramref name="y"/> below its top (its gradient runs from top to foot).</summary>
    private static global::Windows.UI.Color Tint(Lane lane, double y, global::Windows.UI.Color top, global::Windows.UI.Color foot)
    {
        var t = Math.Clamp(y / lane.Height, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + ((b - a) * t));
        return global::Windows.UI.Color.FromArgb(0xFF, Mix(top.R, foot.R), Mix(top.G, foot.G), Mix(top.B, foot.B));
    }

    private static (double Left, double Width) Span(TimelineViewport v, FlatClip c) => Span(v, c.TimelineStartMs, EditorViewModel.End(c));

    private static (double Left, double Width) Span(TimelineViewport v, long startMs, long endMs)
    {
        var a = v.ToX(startMs);
        var b = v.ToX(endMs);
        return (Math.Min(a, b) + 1, Math.Max(2, Math.Abs(b - a) - 2));
    }

    private void Block(double left, Lane lane, double w, Brush fill, Brush edge, bool selected)
    {
        var block = new Border { Width = w, Height = lane.Height, CornerRadius = new CornerRadius(8), Background = fill, BorderBrush = edge, BorderThickness = new Thickness(selected ? 2.5 : 1) };
        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, lane.Top);
        _canvas.Children.Add(block);
    }

    /// <summary>The clip's part of its file's waveform: a bar every 4 px, as tall as the loudest sound under it.</summary>
    private void Wave(FlatClip c, double left, double w, Lane lane, Brush brush)
    {
        if (!EdlProject.IsLocalMediaPath(c.Path)) return;
        if (!_waves.TryGet(c.Path, out var peaks) || peaks == null) return;
        const double inset = 6;
        var heights = Waveform.Columns(peaks, c.InMs, c.OutMs, (int)Math.Max(0, (w - (2 * inset)) / 4));
        var room = lane.Height - 14;
        var middle = lane.Top + (lane.Height / 2);
        var shapes = new GeometryGroup();
        for (var i = 0; i < heights.Length; i++)
        {
            var amp = Math.Max(1, heights[i] * room);
            // Bars follow time, which runs left to right.
            var x = EditorTime.TimeIsRtl ? left + w - inset - (i * 4) - 2 : left + inset + (i * 4);
            shapes.Children.Add(new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(x, middle - (amp / 2), 2, amp) });
        }

        _canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = shapes, Fill = brush });
    }

    /// <summary>
    /// Text on a rounded chip of the block's own teal, so the playhead line never runs through it: the chip's gradient
    /// is the block's between the chip's edges, so it shows only where it hides the line.
    /// </summary>
    private void Chip(string text, double x, Lane lane, double y, double room, double size, Brush foreground) =>
        Chip(text, x, lane, y, room, size, foreground, VideoTop, VideoFoot);

    private void Chip(string text, double x, Lane lane, double y, double room, double size, Brush foreground, global::Windows.UI.Color top, global::Windows.UI.Color foot)
    {
        if (room < 12) return;
        var chip = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0, 4, 1),
            MaxWidth = room + 8,
            // Names start at the clip's start (its left edge); Arabic names still shape right to left inside.
            FlowDirection = FlowDirection.LeftToRight,
            Child = new TextBlock { Text = text, FontSize = size, Foreground = foreground, TextTrimming = TextTrimming.CharacterEllipsis, TextReadingOrder = TextReadingOrder.DetectFromContent },
        };
        chip.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var from = y - 1;
        chip.Background = LanternGlass.Down(Tint(lane, from, top, foot), Tint(lane, from + chip.DesiredSize.Height, top, foot));
        Canvas.SetLeft(chip, x - 4);
        Canvas.SetTop(chip, lane.Top + from);
        _canvas.Children.Add(chip);
    }

    private void Place(TextBlock text, double x, double y, bool alignEnd)
    {
        text.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(text, alignEnd ? x - text.DesiredSize.Width : x);
        Canvas.SetTop(text, y);
        _canvas.Children.Add(text);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        _canvas.Focus(FocusState.Pointer);
        _canvas.CapturePointer(e.Pointer);
        var point = e.GetCurrentPoint(_canvas).Position;
        _dragStart = point.X;
        var v = Viewport();
        var ms = v.ToMs(_dragStart);
        _dragged = null;
        _draggedTitle = null;
        _grip = TitleGrip.None;
        _onTitleLane = TrackLanes.At(Lanes, point.Y)?.Kind == LaneKind.Titles;
        if (_onTitleLane)
        {
            // The selected title's edges win, so a short title can still be retimed.
            var title = _vm.SelectedTitle is { } s && TitleHit.At(v, s, _dragStart) != TitleGrip.None ? s : _vm.Titles.FirstOrDefault(t => TitleHit.At(v, t, _dragStart) != TitleGrip.None);
            if (title != null)
            {
                _draggedTitle = title.Id;
                _grip = TitleHit.At(v, title, _dragStart);
            }

            _vm.ClickTitleAt(ms);
            if (title != null) _vm.SelectTitle(title.Id);
            return;
        }

        _dragged = _vm.ClipAt(ms)?.ClipId;
        _vm.ClickAt(ms);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _canvas.ReleasePointerCapture(e.Pointer);
        var x = e.GetCurrentPoint(_canvas).Position.X;
        // A drag of a few pixels is a click; a longer one moves the clip or title by that much time.
        if (Math.Abs(x - _dragStart) < 6) return;
        var v = Viewport();
        var delta = v.ToMs(x) - v.ToMs(_dragStart);
        if (_onTitleLane)
        {
            if (_draggedTitle == null || _vm.Titles.FirstOrDefault(t => t.Id == _draggedTitle) is not { } t) return;
            _vm.SelectTitle(t.Id);
            if (_grip == TitleGrip.Start) _vm.RetimeTitle(t.StartMs + delta, t.EndMs);
            else if (_grip == TitleGrip.End) _vm.RetimeTitle(t.StartMs, t.EndMs + delta);
            else _vm.MoveTitleTo(t.StartMs + delta);
            _draggedTitle = null;
            return;
        }

        if (_dragged == null || _vm.Selected is not { } c || c.ClipId != _dragged) return;
        _vm.MoveTo(c.TimelineStartMs + delta);
        _dragged = null;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
        var step = shift ? 1000 : 100;
        // Time runs left to right in both languages, so Right always moves forward.
        var forward = global::Windows.System.VirtualKey.Right;
        var back = global::Windows.System.VirtualKey.Left;
        if (e.Key == forward) _vm.Seek(_vm.PlayheadMs + step);
        else if (e.Key == back) _vm.Seek(_vm.PlayheadMs - step);
        else if (e.Key == global::Windows.System.VirtualKey.Delete)
        {
            if (_vm.SelectedTitle != null) _vm.RemoveTitle();
            else _vm.Delete();
        }
        else if (e.Key == global::Windows.System.VirtualKey.S) _vm.Split();
        else return;
        e.Handled = true;
    }

    private string Name(FlatClip c) => _vm.SourceNames.TryGetValue(c.SourceId, out var n) ? n : c.SourceId;

    private async Task AddVideosAsync()
    {
        var files = await _pickVideos();
        if (files.Count > 0) await _vm.AddVideosAsync(files);
    }

    private async Task OpenAsync()
    {
        if (await _pickProject() is { } path) await _vm.OpenAsync(path);
    }

    private Task SaveAsync() =>
        _vm.SaveAsync(() => _pickSave(_l["studio.editor.projectFile"], _l["studio.editor.projectFile"], EditorTime.ProjectExtension));

    private Task ExportAsync() => _vm.ExportAsync(() => _pickSave(_l["studio.editor.exportName"], "MP4", ".mp4"));

    private void QueueUpload()
    {
        if (_vm.ExportedPath is not { } path) return;
        _uploads.AddFiles(new[] { path });
        _done.Text = _l["studio.editor.uploadAdded"];
    }

    /// <summary>An editor time in the interface's digits.</summary>
    private string Time(long ms) => _l.CueTime(EditorTime.Format(ms));
}
