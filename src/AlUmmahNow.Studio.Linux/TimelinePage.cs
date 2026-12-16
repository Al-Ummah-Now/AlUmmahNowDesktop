using System.ComponentModel;
using System.Globalization;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// The editor (E19 19.5): add videos, cut them on one video track, export an MP4 with GStreamer Editing Services and
/// queue it for upload. The timeline is drawn with time running left to right in both languages (only the toolbars,
/// labels and clip list follow Arabic's direction); the clip list under it gives the same clips to the
/// keyboard and to screen readers. Titles and lower thirds sit on their own lane under the clips, are previewed over
/// the picture at the playhead, and are drawn into the export with the same painter. Lantern Glass: the project, tools, preview
/// and lanes in one card with a gold playhead; the clips and titles in a card under it. The lanes keep the first
/// Timeline picture's look (TrackLanes): labelled Video, Audio and Titles lanes, the Audio lane with each clip's real
/// waveform.
/// </summary>
public sealed class TimelinePage : IDisposable
{
    private static readonly IReadOnlyList<Lane> Lanes = TrackLanes.Layout(titles: true);

    // A title block's plum, from its top to its foot: apart from the video's teal and the sound's amber.
    private static readonly (double R, double G, double B) TitleTop = (0.400, 0.255, 0.365);
    private static readonly (double R, double G, double B) TitleFoot = (0.290, 0.176, 0.267);
    private const int PreviewWidth = 384;
    private const int PreviewHeight = 216;

    private readonly WaveformCache _waves = new(new GstAudioPeaks());
    private readonly Localizer _l;
    private readonly EditorViewModel _vm;
    private readonly ServerProjectViewModel? _server;
    private readonly UploadsViewModel _uploads;
    private readonly Gtk.Window _window;
    private readonly Gtk.DrawingArea _area = Gtk.DrawingArea.New();
    private readonly Gtk.ListBox _clips = Gtk.ListBox.New();
    private readonly Gtk.ListBox _titles = Gtk.ListBox.New();
    private readonly Gtk.Label _titlesEmpty;
    private readonly Gtk.DrawingArea _preview = Gtk.DrawingArea.New();
    private readonly Gtk.Entry _arabic = Gtk.Entry.New();
    private readonly Gtk.Entry _english = Gtk.Entry.New();
    private readonly Gtk.Entry _cutStart = Gtk.Entry.New();
    private readonly Gtk.Entry _cutEnd = Gtk.Entry.New();
    private readonly Gtk.DropDown _kind;
    private readonly CairoTitlePainter _painter;
    private readonly string _frameFile = Path.Combine(Path.GetTempPath(), "aun-editor-frame-" + Environment.ProcessId + ".png");
    private readonly CancellationTokenSource _closing = new();
    private GdkPixbuf.Pixbuf? _frame;
    private (string Project, long Ms)? _frameKey;
    private (string Project, long Ms)? _frameWanted;
    private bool _frameBusy;
    private uint _frameTimer;
    private bool _disposed;
    private string? _shownTitleId;
    private readonly Gtk.Label _empty;
    private readonly Gtk.Label _position;
    private readonly Gtk.Label _error;
    private readonly Gtk.Label _done;
    private readonly Gtk.Box _exportRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.ProgressBar _progress = Gtk.ProgressBar.New();
    private readonly Gtk.Box _doneRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Dictionary<string, Gtk.Button> _buttons = new();
    private bool _rendering;

    // Server Studio Projects (§4b) controls — created once so inputs and focus are never torn down on updates.
    private readonly Gtk.Box _serverCard = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private Gtk.Box? _serverCardFrame;
    private readonly Gtk.DropDown _serverVideoDropDown = Gtk.DropDown.NewFromStrings(Array.Empty<string>());
    private readonly Gtk.Label _serverActiveLabel = Ui.Label("", dim: true);
    private readonly Gtk.Box _captionReviewBanner = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
    private readonly Gtk.Box _conflictRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
    private readonly Gtk.Label _conflictLabel = Ui.Label("");
    private readonly Gtk.Label _serverNotice = Ui.Label("");
    private readonly Gtk.Box _appendRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.DropDown _appendVideoDropDown = Gtk.DropDown.NewFromStrings(Array.Empty<string>());
    private readonly Gtk.Label _appendError = Ui.Label("");
    private readonly Gtk.Box _serverExportBox = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _serverExportStatusRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.FlowBox _serverExportActions = Gtk.FlowBox.New();
    private readonly Gtk.Box _serverPublishRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private string _videoIdsKey = "";
    private string _appendIdsKey = "";

    public TimelinePage(Localizer l, EditorViewModel vm, UploadsViewModel uploads, Gtk.Window window, CairoTitlePainter painter, ServerProjectViewModel? server = null)
    {
        _l = l;
        _vm = vm;
        _server = server;
        _uploads = uploads;
        _window = window;
        _painter = painter;
        if (_server != null) _server.Confirm = ConfirmKeys.For(_window, _l);
        _kind = Gtk.DropDown.NewFromStrings(new[] { l["studio.editor.titleKind.title"], l["studio.editor.titleKind.lowerThird"] });
        // The page scrolls itself, as the other Studio pages do.
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(18);
        page.SetMarginBottom(24);
        Root = Gtk.ScrolledWindow.New();
        Root.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        Root.SetChild(page);

        if (_server != null)
        {
            BuildServerPanel();
            _serverCardFrame = Ui.Card(_serverCard);
            page.Append(_serverCardFrame);
        }

        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);

        var project = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Ui.CardTitle(l["studio.editor.timeline"]);
        title.SetHexpand(true);
        project.Append(title);
        project.Append(Add("new", Ui.Button(l["studio.editor.new"], _vm.New)));
        project.Append(Add("open", Ui.Button(l["studio.editor.open"], () => _ = OpenAsync())));
        project.Append(Add("save", Ui.Button(l["studio.editor.save"], () => _ = SaveAsync())));
        project.Append(Add("export", Ui.Button(l["studio.editor.export"], () => _ = ExportAsync())));
        project.Append(Add("add", Ui.Button(l["studio.editor.addVideos"], () => _ = PickVideosAsync(), "suggested-action")));
        body.Append(project);

        // Edit tools wrap onto a second line rather than run off a narrow window.
        var tools = Gtk.FlowBox.New();
        tools.SetSelectionMode(Gtk.SelectionMode.None);
        tools.SetColumnSpacing(8);
        tools.SetRowSpacing(8);
        tools.SetMaxChildrenPerLine(12);
        tools.SetHomogeneous(false);
        tools.Append(Add("split", Ui.Button(l["studio.editor.split"], () => _vm.Split())));
        tools.Append(Add("trimStart", Ui.Button(l["studio.editor.trimStart"], () => _vm.TrimStartToPlayhead())));
        tools.Append(Add("trimEnd", Ui.Button(l["studio.editor.trimEnd"], () => _vm.TrimEndToPlayhead())));
        tools.Append(Add("join", Ui.Button(l["studio.editor.join"], () => _vm.JoinWithNext())));
        tools.Append(Add("earlier", Ui.Button(l["studio.editor.moveEarlier"], () => _vm.MoveBy(-1))));
        tools.Append(Add("later", Ui.Button(l["studio.editor.moveLater"], () => _vm.MoveBy(1))));
        tools.Append(Add("delete", Ui.Button(l["studio.editor.delete"], () => _vm.Delete(), "destructive-action")));
        tools.Append(Add("undo", Ui.Button(l["studio.editor.undo"], _vm.Undo)));
        tools.Append(Add("redo", Ui.Button(l["studio.editor.redo"], _vm.Redo)));
        body.Append(tools);

        // Cut range row (matches web StudioTimeline.tsx — works on both local and server timelines).
        var cutRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        cutRow.SetValign(Gtk.Align.Center);
        _cutStart.SetDirection(Gtk.TextDirection.Ltr);
        _cutStart.SetWidthChars(8);
        _cutStart.SetPlaceholderText("0.0");
        _cutEnd.SetDirection(Gtk.TextDirection.Ltr);
        _cutEnd.SetWidthChars(8);
        _cutEnd.SetPlaceholderText("5.0");
        _cutStart.OnActivate += (_, _) => SubmitCutRange();
        _cutEnd.OnActivate += (_, _) => SubmitCutRange();
        cutRow.Append(Ui.Labelled(l["studio.editor.cutStart"], _cutStart));
        cutRow.Append(Ui.Labelled(l["studio.editor.cutEnd"], _cutEnd));
        cutRow.Append(Add("cutRange", Ui.Button(l["studio.editor.cutRange"], SubmitCutRange)));
        body.Append(cutRow);

        // Append a channel video into a server project timeline.
        if (_server != null)
        {
            _appendVideoDropDown.SetHexpand(true);
            _appendRow.Append(Ui.Labelled(l["studio.editor.server.appendSource"], _appendVideoDropDown));
            _appendRow.Append(Add("appendChannel", Ui.Button(l["studio.editor.server.appendClip"], () => _ = AppendChannelVideoAsync())));
            _appendRow.SetVisible(false);
            body.Append(_appendRow);
            _appendError.AddCssClass("error");
            Ui.Status(_appendError, null);
            body.Append(_appendError);
        }

        _position = Ui.Label("", dim: true);
        _position.AddCssClass("timecode");
        body.Append(_position);
        _error = Ui.Label("");
        _error.AddCssClass("error");
        Ui.Status(_error, null);
        body.Append(_error);

        _progress.SetHexpand(true);
        _progress.SetValign(Gtk.Align.Center);
        _exportRow.Append(_progress);
        _exportRow.Append(Ui.Button(l["studio.editor.cancelExport"], _vm.CancelExport));
        _exportRow.SetVisible(false);
        body.Append(_exportRow);

        _done = Ui.Label("");
        _done.SetHexpand(true);
        _doneRow.Append(_done);
        _doneRow.Append(Ui.Button(l["studio.editor.upload"], QueueUpload, "suggested-action"));
        _doneRow.SetVisible(false);
        body.Append(_doneRow);

        // The picture at the playhead with its titles, and the title editor beside it.
        var stage = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        var previewBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        previewBox.Append(Ui.Label(l["studio.editor.preview"], dim: true));
        _preview.SetContentWidth(PreviewWidth);
        _preview.SetContentHeight(PreviewHeight);
        _preview.SetDrawFunc((_, cr, w, h) => DrawPreview(cr, w, h));
        _preview.SetTooltipText(l["studio.editor.previewName"]);
        previewBox.Append(_preview);
        stage.Append(previewBox);

        var panel = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        panel.SetHexpand(true);
        panel.Append(Ui.Heading(l["studio.editor.titles"]));
        _kind.SetSelected(1);
        _kind.OnNotify += (_, e) =>
        {
            if (_rendering || e.Pspec.GetName() != "selected" || _vm.SelectedTitle == null) return;
            _vm.SetTitleKind(Kind());
        };
        panel.Append(Ui.Labelled(l["studio.editor.titleKind"], _kind));
        // Each box keeps its language's direction whatever the interface language is.
        // The entry's text child follows the interface direction, so align each box's text to its language's start.
        _arabic.SetDirection(Gtk.TextDirection.Rtl);
        _arabic.SetAlignment(l.IsRtl ? 0f : 1f);
        _arabic.SetHexpand(true);
        _english.SetDirection(Gtk.TextDirection.Ltr);
        _english.SetAlignment(l.IsRtl ? 1f : 0f);
        _english.SetHexpand(true);
        _arabic.OnActivate += (_, _) => SubmitTitle();
        _english.OnActivate += (_, _) => SubmitTitle();
        panel.Append(Ui.Labelled(l["studio.editor.titleArabic"], _arabic));
        panel.Append(Ui.Labelled(l["studio.editor.titleEnglish"], _english));
        var titleTools = Gtk.FlowBox.New();
        titleTools.SetSelectionMode(Gtk.SelectionMode.None);
        titleTools.SetColumnSpacing(8);
        titleTools.SetRowSpacing(8);
        titleTools.SetMaxChildrenPerLine(8);
        titleTools.Append(Add("addTitle", Ui.Button(l["studio.editor.addTitle"], SubmitTitle, "suggested-action")));
        titleTools.Append(Add("saveTitle", Ui.Button(l["studio.editor.saveTitle"], SubmitTitle, "suggested-action")));
        titleTools.Append(Add("newTitle", Ui.Button(l["studio.editor.newTitle"], () => _vm.SelectTitle(null))));
        titleTools.Append(Add("titleStart", Ui.Button(l["studio.editor.titleStart"], () => _vm.TitleStartToPlayhead())));
        titleTools.Append(Add("titleEnd", Ui.Button(l["studio.editor.titleEnd"], () => _vm.TitleEndToPlayhead())));
        titleTools.Append(Add("titleMove", Ui.Button(l["studio.editor.titleMove"], () => _vm.MoveTitleToPlayhead())));
        titleTools.Append(Add("removeTitle", Ui.Button(l["studio.editor.removeTitle"], () => _vm.RemoveTitle(), "destructive-action")));
        panel.Append(titleTools);
        panel.Append(Ui.Label(l["studio.editor.titleBrand"], dim: true));
        stage.Append(panel);
        body.Append(stage);

        // The label column at the page's start side, the lanes beside it; time in the lanes runs left to right.
        var lanes = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        lanes.SetValign(Gtk.Align.Start);
        lanes.Append(LaneNames());
        _area.SetContentHeight((int)Math.Ceiling(TrackLanes.Height(Lanes)));
        _area.SetHexpand(true);
        _area.SetVexpand(false);
        _area.SetFocusable(true);
        _area.SetDrawFunc((_, cr, w, h) => Draw(cr, w, h));
        lanes.Append(_area);
        body.Append(lanes);
        // A clip's waveform arrives once its file is read.
        _waves.Ready += _ => GLib.Functions.TimeoutAdd(0, 0, () =>
        {
            _area.QueueDraw();
            return false;
        });


        var click = Gtk.GestureClick.New();
        click.OnPressed += (_, a) =>
        {
            _area.GrabFocus();
            var ms = Viewport().ToMs(a.X);
            if (TrackLanes.At(Lanes, a.Y)?.Kind == LaneKind.Titles) _vm.ClickTitleAt(ms);
            else _vm.ClickAt(ms);
        };
        _area.AddController(click);
        var drag = Gtk.GestureDrag.New();
        double startX = 0;
        string? dragged = null;
        string? draggedTitle = null;
        var grip = TitleGrip.None;
        drag.OnDragBegin += (_, a) =>
        {
            startX = a.StartX;
            var v = Viewport();
            var ms = v.ToMs(a.StartX);
            dragged = null;
            draggedTitle = null;
            grip = TitleGrip.None;
            if (TrackLanes.At(Lanes, a.StartY)?.Kind == LaneKind.Titles)
            {
                // The selected title's edges win, so a short title can still be retimed.
                var title = _vm.SelectedTitle is { } s && TitleHit.At(v, s, a.StartX) != TitleGrip.None ? s : _vm.Titles.FirstOrDefault(t => TitleHit.At(v, t, a.StartX) != TitleGrip.None);
                if (title != null)
                {
                    draggedTitle = title.Id;
                    grip = TitleHit.At(v, title, a.StartX);
                }
            }
            else
            {
                dragged = _vm.ClipAt(ms)?.ClipId;
            }
        };
        drag.OnDragEnd += (_, a) =>
        {
            // A drag of a few pixels is a click; a longer one moves the clip or title by that much time.
            if (Math.Abs(a.OffsetX) < 6) return;
            var v = Viewport();
            var delta = v.ToMs(startX + a.OffsetX) - v.ToMs(startX);
            if (draggedTitle != null)
            {
                if (_vm.Titles.FirstOrDefault(t => t.Id == draggedTitle) is not { } t) return;
                _vm.SelectTitle(t.Id);
                if (grip == TitleGrip.Start) _vm.RetimeTitle(t.StartMs + delta, t.EndMs);
                else if (grip == TitleGrip.End) _vm.RetimeTitle(t.StartMs, t.EndMs + delta);
                else _vm.MoveTitleTo(t.StartMs + delta);
                return;
            }

            if (dragged == null || _vm.Selected is not { } c || c.ClipId != dragged) return;
            _vm.MoveTo(c.TimelineStartMs + delta);
        };
        _area.AddController(drag);
        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, a) =>
        {
            var step = (a.State & Gdk.ModifierType.ShiftMask) != 0 ? 1000 : 100;
            // Time runs left to right in both languages, so Right always moves forward.
            var forward = Gdk.Constants.KEY_Right;
            var back = Gdk.Constants.KEY_Left;
            if (a.Keyval == forward) _vm.Seek(_vm.PlayheadMs + step);
            else if (a.Keyval == back) _vm.Seek(_vm.PlayheadMs - step);
            else if (a.Keyval == Gdk.Constants.KEY_Delete)
            {
                if (_vm.SelectedTitle != null) _vm.RemoveTitle();
                else _vm.Delete();
            }
            else if (a.Keyval == Gdk.Constants.KEY_s && (a.State & Gdk.ModifierType.ControlMask) == 0) _vm.Split();
            else return false;
            return true;
        };
        _area.AddController(keys);

        var shortcuts = Gtk.ShortcutController.New();
        shortcuts.SetScope(Gtk.ShortcutScope.Managed);
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Control>z"), Gtk.CallbackAction.New((_, _) => { _vm.Undo(); return true; })));
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Control><Shift>z"), Gtk.CallbackAction.New((_, _) => { _vm.Redo(); return true; })));
        Root.AddController(shortcuts);

        _empty = Ui.Label(l["studio.editor.empty"], dim: true);
        body.Append(_empty);
        body.Append(Ui.Label(l["studio.editor.hint"], dim: true));
        page.Append(Ui.Card(body));

        // Clips and titles side by side, each a list the keyboard and screen readers can use.
        var lists = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        lists.SetHomogeneous(true);
        lists.SetVexpand(true);
        var clipsColumn = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        clipsColumn.Append(Ui.CardTitle(l["studio.editor.clips"]));
        _clips.AddCssClass("boxed-list");
        _clips.SetSelectionMode(Gtk.SelectionMode.Single);
        _clips.OnRowSelected += (_, a) =>
        {
            if (_rendering || a.Row is not { } row) return;
            var clip = _vm.Clips.ElementAtOrDefault(row.GetIndex());
            if (clip == null) return;
            _vm.Seek(clip.TimelineStartMs);
            _vm.Select(clip.ClipId);
        };
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetChild(_clips);
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetMaxContentHeight(280);
        clipsColumn.Append(scroll);
        lists.Append(clipsColumn);

        var titlesColumn = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        titlesColumn.Append(Ui.CardTitle(l["studio.editor.titles"]));
        _titlesEmpty = Ui.Label(l["studio.editor.titlesEmpty"], dim: true);
        titlesColumn.Append(_titlesEmpty);
        _titles.AddCssClass("boxed-list");
        _titles.SetSelectionMode(Gtk.SelectionMode.Single);
        _titles.OnRowSelected += (_, a) =>
        {
            if (_rendering || a.Row is not { } row) return;
            var title = _vm.Titles.ElementAtOrDefault(row.GetIndex());
            if (title == null) return;
            _vm.Seek(title.StartMs);
            _vm.SelectTitle(title.Id);
        };
        var titlesScroll = Gtk.ScrolledWindow.New();
        titlesScroll.SetChild(_titles);
        titlesScroll.SetPropagateNaturalHeight(true);
        titlesScroll.SetMaxContentHeight(280);
        titlesScroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        titlesColumn.Append(titlesScroll);
        lists.Append(titlesColumn);
        var listsCard = Ui.Card(lists);
        listsCard.SetVexpand(true);
        page.Append(listsCard);

        _vm.PropertyChanged += OnChanged;
        if (_server != null) _server.PropertyChanged += OnChanged;
        Render();
    }

    public Gtk.ScrolledWindow Root { get; }

    private void BuildServerPanel()
    {
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var heading = Ui.CardTitle(_l["studio.editor.server.heading"]);
        heading.SetHexpand(true);
        head.Append(heading);
        head.Append(Add("serverLocal", Ui.Button(_l["studio.editor.server.localProject"], () => _server?.CloseServerProject())));
        head.Append(Add("serverSave", Ui.Button(_l["studio.editor.server.save"], () => _ = _server!.SaveProjectAsync())));
        head.Append(Add("serverExport", Ui.Button(_l["studio.editor.server.export"], () => _ = _server!.StartExportAsync(), "suggested-action")));
        _serverCard.Append(head);

        var picker = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _serverVideoDropDown.SetHexpand(true);
        picker.Append(Ui.Labelled(_l["studio.editor.server.pickVideo"], _serverVideoDropDown));
        picker.Append(Add("serverOpen", Ui.Button(_l["studio.editor.server.openVideo"], () => _ = OpenSelectedServerVideoAsync())));
        _serverCard.Append(picker);

        Ui.Status(_serverActiveLabel, null);
        _serverCard.Append(_serverActiveLabel);

        // Caption timing review notice + Dismiss button.
        var reviewText = Ui.Label(_l["studio.editor.server.reviewCaptions"]);
        reviewText.SetHexpand(true);
        _captionReviewBanner.Append(reviewText);
        _captionReviewBanner.Append(Add("dismissCaptionReview", Ui.Button(_l["studio.editor.server.dismissCaptionReview"], () => _ = _server!.DismissCaptionReviewAsync())));
        _captionReviewBanner.SetVisible(false);
        _serverCard.Append(_captionReviewBanner);

        // Revision conflict notice + Reload latest button.
        _conflictLabel.AddCssClass("error");
        _conflictLabel.SetHexpand(true);
        _conflictLabel.SetText(_l["studio.editor.server.conflict"]);
        _conflictRow.Append(_conflictLabel);
        _conflictRow.Append(Add("serverReload", Ui.Button(_l["studio.editor.server.reload"], () => _ = _server!.ReloadProjectAsync())));
        _conflictRow.SetVisible(false);
        _serverCard.Append(_conflictRow);

        Ui.Status(_serverNotice, null);
        _serverCard.Append(_serverNotice);

        // Server MP4 export & publish status + actions (FlowBox wraps cleanly at 1024px).
        _serverExportBox.Append(_serverExportStatusRow);
        _serverExportActions.SetSelectionMode(Gtk.SelectionMode.None);
        _serverExportActions.SetColumnSpacing(8);
        _serverExportActions.SetRowSpacing(8);
        _serverExportActions.SetMaxChildrenPerLine(8);
        _serverExportActions.SetHomogeneous(false);
        _serverExportActions.Append(Add("serverRetryExport", Ui.Button(_l["studio.editor.server.retry"], () => _ = _server!.RetryExportAsync())));
        _serverExportActions.Append(Add("serverDownload", Ui.Button(_l["studio.editor.server.download"], () => _ = DownloadServerExportAsync())));
        _serverExportActions.Append(Add("serverReplace", Ui.Button(_l["studio.editor.server.replace"], () => _ = _server!.PublishAsync(StudioPublishMode.Replace))));
        _serverExportActions.Append(Add("serverSaveDraft", Ui.Button(_l["studio.editor.server.saveDraft"], () => _ = _server!.PublishAsync(StudioPublishMode.Draft))));
        _serverExportActions.Append(Add("serverRestore", Ui.Button(_l["studio.editor.server.restore"], () => _ = _server!.PublishAsync(StudioPublishMode.Revert))));
        _serverExportBox.Append(_serverExportActions);
        _serverExportBox.Append(_serverPublishRow);
        _serverExportBox.SetVisible(false);
        _serverCard.Append(_serverExportBox);
    }

    private static Gtk.Widget WaitingIcon()
    {
        if (AlUmmahNow.App.Demo.DemoHooks.Demo)
        {
            var icon = Gtk.Image.NewFromIconName("aun-process-working-symbolic");
            icon.SetPixelSize(16);
            return icon;
        }

        var spin = Gtk.Spinner.New();
        spin.SetSpinning(true);
        return spin;
    }

    /// <summary>An icon and a name for each lane, level with it, as in the first Timeline picture.</summary>
    private Gtk.Box LaneNames()
    {
        var names = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        names.SetSizeRequest((int)TrackLanes.LabelWidth, -1);
        var y = 0.0;
        foreach (var lane in Lanes)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            row.SetMarginTop((int)Math.Round(lane.Top - y));
            row.SetSizeRequest(-1, (int)lane.Height);
            var icon = Gtk.Image.NewFromIconName(lane.Kind switch { LaneKind.Video => "aun-video-x-generic-symbolic", LaneKind.Audio => "aun-audio-x-generic-symbolic", _ => "aun-insert-text-symbolic" });
            icon.SetValign(Gtk.Align.Center);
            row.Append(icon);
            var name = Gtk.Label.New(_l[lane.Kind switch { LaneKind.Video => "studio.timeline.video", LaneKind.Audio => "studio.timeline.audio", _ => "studio.editor.titles" }]);
            name.AddCssClass("heading");
            name.SetValign(Gtk.Align.Center);
            row.Append(name);
            names.Append(row);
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

    /// <summary>The picture at <paramref name="ms"/> of a file (CI checks the export), as a PNG, and the frame's time.</summary>
    public static async Task<(string Png, long FrameMs)> FrameOfAsync(string video, long durationMs, long ms, int width, int height)
    {
        var timeline = new FlattenedTimeline(durationMs, new[] { new FlatTrack("v", "video", false, new[] { new FlatClip("c", "s", video, 0, durationMs, 0, 1, 1) }) });
        var png = Path.Combine(Path.GetTempPath(), "aun-export-frame-" + Environment.ProcessId + "-" + ms.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ".png");
        var frameMs = await GesTimelineRenderer.SaveFrameAsync(timeline, Array.Empty<TitleOverlay>(), ms, width, height, png, CancellationToken.None);
        return (png, frameMs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_frameTimer != 0)
        {
            GLib.Functions.SourceRemove(_frameTimer);
            _frameTimer = 0;
        }

        _closing.Cancel();
        _closing.Dispose();
    }

    private Gtk.Button Add(string name, Gtk.Button button)
    {
        _buttons[name] = button;
        return button;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private void Render()
    {
        _rendering = true;
        try
        {
            var clips = _vm.Clips;
            var serverBusy = _server?.IsBusy == true;
            var busy = _vm.IsBusy || _vm.IsExporting || serverBusy;
            var serverMode = _server?.IsServerMode == true;
            _buttons["split"].SetSensitive(!busy && _vm.CanSplit);
            _buttons["trimStart"].SetSensitive(!busy && _vm.CanTrimStart);
            _buttons["trimEnd"].SetSensitive(!busy && _vm.CanTrimEnd);
            _buttons["join"].SetSensitive(!busy && _vm.CanJoin);
            var index = _vm.Target is { } t ? clips.ToList().FindIndex(c => c.ClipId == t.ClipId) : -1;
            _buttons["earlier"].SetSensitive(!busy && index > 0);
            _buttons["later"].SetSensitive(!busy && index >= 0 && index < clips.Count - 1);
            _buttons["delete"].SetSensitive(!busy && _vm.CanDelete);
            _buttons["undo"].SetSensitive(!busy && _vm.CanUndo);
            _buttons["redo"].SetSensitive(!busy && _vm.CanRedo);
            _buttons["cutRange"].SetSensitive(!busy && clips.Count > 0);
            _buttons["export"].SetSensitive(_vm.CanExport);
            _buttons["save"].SetSensitive(!busy && !serverMode && clips.Count > 0);
            _buttons["add"].SetSensitive(!busy && !serverMode);
            _buttons["open"].SetSensitive(!busy);
            _buttons["new"].SetSensitive(!busy && (clips.Count > 0 || _vm.CanUndo || serverMode));
            RenderServer();
            var title = _vm.SelectedTitle;
            _buttons["addTitle"].SetVisible(title == null);
            _buttons["addTitle"].SetSensitive(!busy && _vm.CanAddTitle);
            _buttons["saveTitle"].SetVisible(title != null);
            _buttons["saveTitle"].SetSensitive(!busy);
            foreach (var name in new[] { "newTitle", "titleStart", "titleEnd", "titleMove", "removeTitle" }) _buttons[name].SetSensitive(!busy && title != null);
            if (title?.Id != _shownTitleId)
            {
                // Selecting a title shows its text; leaving it clears the boxes for the next one.
                _shownTitleId = title?.Id;
                _arabic.SetText(title?.In("ar") ?? "");
                _english.SetText(title?.In("en") ?? "");
            }

            if (title != null) _kind.SetSelected(TitleTemplates.KindOf(title) == TitleKind.Title ? 0u : 1u);

            _empty.SetVisible(clips.Count == 0);
            _position.SetText(_l.Join(
                _l.Format("studio.editor.playhead", Localizer.IsolateLtr(Time(_vm.PlayheadMs))),
                _l.Format("studio.editor.length", Localizer.IsolateLtr(Time(_vm.Timeline.DurationMs)))));
            Ui.Status(_error, _vm.ErrorKey is { } key ? (_vm.ErrorDetail is { } d ? _l.Format(key, Localizer.Isolate(d)) : _l[key]) : null);
            _exportRow.SetVisible(_vm.IsExporting);
            _progress.SetFraction(_vm.ExportProgress);
            _progress.SetText(_l.Format("studio.editor.exporting", _l.Number((long)Math.Round(_vm.ExportProgress * 100))));
            _progress.SetShowText(true);
            _doneRow.SetVisible(_vm.ExportedPath != null && !_vm.IsExporting);
            if (_vm.ExportedPath is { } exported) _done.SetText(_l.Format("studio.editor.exported", Localizer.Isolate(Path.GetFileName(exported))));

            _clips.RemoveAll();
            foreach (var c in clips)
            {
                var label = Ui.Label(_l.LineStart + _l.Format("studio.editor.clip", Localizer.Isolate(Name(c)), Localizer.IsolateLtr(Time(c.TimelineStartMs)), Localizer.IsolateLtr(Time(EditorViewModel.End(c)))));
                label.AddCssClass("aun-pad");
                _clips.Append(label);
            }

            var selected = _vm.Selected is { } s ? clips.ToList().FindIndex(c => c.ClipId == s.ClipId) : -1;
            if (selected >= 0) _clips.SelectRow(_clips.GetRowAtIndex(selected));
            else _clips.UnselectAll();

            var titles = _vm.Titles;
            _titlesEmpty.SetVisible(titles.Count == 0);
            _titles.RemoveAll();
            foreach (var item in titles)
            {
                var kind = _l[TitleTemplates.KindOf(item) == TitleKind.Title ? "studio.editor.titleKind.title" : "studio.editor.titleKind.lowerThird"];
                var label = Ui.Label(_l.LineStart + _l.Format("studio.editor.titleItem", Localizer.Isolate(TitleTemplates.Label(item, _l.Language)), kind, Localizer.IsolateLtr(Time(item.StartMs)), Localizer.IsolateLtr(Time(item.EndMs))));
                label.AddCssClass("aun-pad");
                _titles.Append(label);
            }

            var selectedTitle = title != null ? titles.ToList().FindIndex(t => t.Id == title.Id) : -1;
            if (selectedTitle >= 0) _titles.SelectRow(_titles.GetRowAtIndex(selectedTitle));
            else _titles.UnselectAll();
        }
        finally
        {
            _rendering = false;
        }

        _area.QueueDraw();
        _preview.QueueDraw();
        RequestFrame();
    }

    private void RenderServer()
    {
        if (_server == null || _serverCardFrame == null) return;
        var canEdit = _server.CanEdit;
        _serverCardFrame.SetVisible(canEdit);
        if (!canEdit)
        {
            _appendRow.SetVisible(false);
            Ui.Status(_appendError, null);
            return;
        }

        var videos = _server.ChannelVideos;
        var videoKey = string.Join("|", videos.Select(v => v.Id + ":" + _server.VideoTitle(v)));
        if (videoKey != _videoIdsKey)
        {
            _videoIdsKey = videoKey;
            _serverVideoDropDown.SetModel(Gtk.StringList.New(videos.Select(_server.VideoTitle).ToArray()));
        }

        if (_server.ActiveVideo is { } active)
        {
            var idx = videos.ToList().FindIndex(v => v.Id == active.Id);
            if (idx >= 0 && _serverVideoDropDown.GetSelected() != (uint)idx) _serverVideoDropDown.SetSelected((uint)idx);
        }

        var mode = _server.IsServerMode;
        _buttons["serverOpen"].SetSensitive(!_server.IsBusy && videos.Count > 0);
        _buttons["serverLocal"].SetVisible(mode);
        _buttons["serverLocal"].SetSensitive(!_server.IsBusy);
        _buttons["serverSave"].SetVisible(mode);
        _buttons["serverSave"].SetSensitive(_server.CanSave);
        _buttons["serverExport"].SetVisible(mode);
        _buttons["serverExport"].SetSensitive(_server.CanStartExport);

        Ui.Status(_serverActiveLabel, mode && _server.ActiveVideo != null
            ? _l.Format("studio.editor.server.editing", Localizer.Isolate(_server.VideoTitle(_server.ActiveVideo)))
            : null);

        _captionReviewBanner.SetVisible(_server.CaptionTimingReview && mode);
        _buttons["dismissCaptionReview"].SetSensitive(_server.CanDismissCaptionReview);

        _conflictRow.SetVisible(_server.HasConflict && mode);
        _buttons["serverReload"].SetSensitive(!_server.IsBusy);

        if (_server.Notice is { } notice && !(_server.HasConflict && notice.Key == "studio.editor.server.conflict"))
        {
            if (notice.IsError) _serverNotice.AddCssClass("error");
            else _serverNotice.RemoveCssClass("error");
            Ui.Status(_serverNotice, notice.Text(_l));
        }
        else
        {
            _serverNotice.RemoveCssClass("error");
            Ui.Status(_serverNotice, null);
        }

        // Append channel video controls
        var appendable = _server.AppendableVideos;
        var appendKey = string.Join("|", appendable.Select(v => v.Id + ":" + _server.VideoTitle(v)));
        if (appendKey != _appendIdsKey)
        {
            _appendIdsKey = appendKey;
            _appendVideoDropDown.SetModel(Gtk.StringList.New(appendable.Select(_server.VideoTitle).ToArray()));
        }

        _appendRow.SetVisible(mode && appendable.Count > 0);
        _buttons["appendChannel"].SetSensitive(mode && !_server.IsBusy && appendable.Count > 0);
        Ui.Status(_appendError, _server.AppendErrorKey is { } aKey ? _l[aKey] : null);

        // Server export & publication section
        var showExportSection = mode && (_server.Export != null || _server.Publication != null || !string.IsNullOrEmpty(_server.ActiveExportId));
        _serverExportBox.SetVisible(showExportSection);
        Ui.Clear(_serverExportStatusRow);
        if (_server.Export is { } export)
        {
            if (export.Status == StudioExportStatus.Queued)
            {
                _serverExportStatusRow.Append(WaitingIcon());
                _serverExportStatusRow.Append(Ui.Label(_l["studio.editor.server.exporting"]));
            }
            else if (export.Status == StudioExportStatus.Failed)
            {
                var failedText = string.IsNullOrEmpty(export.FailureReason)
                    ? _l["studio.editor.server.exportFailed"]
                    : _l.Format("studio.editor.server.exportFailedReason", export.FailureReason!);
                var lbl = Ui.Label(failedText);
                lbl.AddCssClass("error");
                _serverExportStatusRow.Append(lbl);
            }
            else
            {
                _serverExportStatusRow.Append(Ui.Label(_l["studio.editor.server.exportReady"]));
            }
        }

        var isFailed = _server.Export?.Status == StudioExportStatus.Failed;
        var isReady = _server.Export?.Status == StudioExportStatus.Ready;
        _buttons["serverRetryExport"].SetVisible(isFailed);
        _buttons["serverRetryExport"].SetSensitive(_server.CanStartExport);
        _buttons["serverDownload"].SetVisible(isReady);
        _buttons["serverDownload"].SetSensitive(_server.CanDownloadExport);
        _buttons["serverReplace"].SetVisible(isReady && _server.CanPublish);
        _buttons["serverReplace"].SetSensitive(_server.CanReplaceMedia);
        _buttons["serverSaveDraft"].SetVisible(isReady && _server.CanPublish);
        _buttons["serverSaveDraft"].SetSensitive(_server.CanSaveAsNew);
        _buttons["serverRestore"].SetVisible(_server.CanPublish && !string.IsNullOrEmpty(_server.ActiveExportId));
        _buttons["serverRestore"].SetSensitive(_server.CanRestoreOriginal);

        Ui.Clear(_serverPublishRow);
        if (_server.Publication is { } pub)
        {
            if (pub.Status == StudioPublicationStatus.Processing)
            {
                _serverPublishRow.Append(WaitingIcon());
                _serverPublishRow.Append(Ui.Label(_l["studio.editor.server.processing"]));
            }
            else if (pub.Status == StudioPublicationStatus.Failed)
            {
                var lbl = Ui.Label(_l["studio.editor.server.failed"]);
                lbl.AddCssClass("error");
                _serverPublishRow.Append(lbl);
            }
            else
            {
                _serverPublishRow.Append(Ui.Label(_l["studio.editor.server.published"]));
                if (_server.PublishedDraftVideoId != null && _server.OpenDraftVideo != null)
                {
                    _serverPublishRow.Append(Ui.Button(_l["studio.editor.server.draftLink"], _server.OpenPublishedDraft));
                }
            }
        }
    }

    private void SubmitCutRange()
    {
        if (!TryParseSeconds(_cutStart.GetText(), out var startMs) || !TryParseSeconds(_cutEnd.GetText(), out var endMs))
        {
            _vm.CutRange(-1, -1);
            return;
        }

        if (_vm.CutRange(startMs, endMs))
        {
            _cutStart.SetText("");
            _cutEnd.SetText("");
        }
    }

    private static bool TryParseSeconds(string? text, out long ms)
    {
        ms = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds))
        {
            return false;
        }

        ms = (long)Math.Round(seconds * 1000.0);
        return true;
    }

    private async Task OpenSelectedServerVideoAsync()
    {
        if (_server == null) return;
        var index = (int)_serverVideoDropDown.GetSelected();
        if (index < 0 || index >= _server.ChannelVideos.Count) return;
        await _server.OpenVideoAsync(_server.ChannelVideos[index]);
    }

    private async Task AppendChannelVideoAsync()
    {
        if (_server == null) return;
        var list = _server.AppendableVideos;
        var index = (int)_appendVideoDropDown.GetSelected();
        if (index < 0 || index >= list.Count) return;
        await _server.AppendChannelVideoAsync(list[index]);
    }

    private async Task DownloadServerExportAsync()
    {
        if (_server?.ActiveVideo is not { } video || !_server.CanDownloadExport) return;
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.server.download"]);
            dialog.SetInitialName(StudioProjectsRules.SuggestedDownloadName(video.Id) + ".mp4");
            var file = await dialog.SaveAsync(_window);
            if (file?.GetPath() is { } path) await _server.DownloadExportAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private TitleKind Kind() => _kind.GetSelected() == 0 ? TitleKind.Title : TitleKind.LowerThird;

    private void SubmitTitle()
    {
        if (_vm.SelectedTitle != null) _vm.SetTitleText(_arabic.GetText(), _english.GetText());
        else if (_vm.AddTitle(Kind(), _arabic.GetText(), _english.GetText())) _shownTitleId = _vm.SelectedTitleId;
    }

    /// <summary>Asks GES for the picture at the playhead, at most one at a time; the newest request wins.</summary>
    private void RequestFrame()
    {
        if (_disposed) return;
        if (_vm.Clips.Count == 0 || _vm.IsServerProject || _vm.Clips.Any(c => !EdlProject.IsLocalMediaPath(c.Path)))
        {
            _frame = null;
            _frameKey = null;
            return;
        }

        var key = (_vm.Project, _vm.PlayheadMs);
        if (_frameKey == key || _frameWanted == key) return;
        _frameWanted = key;
        if (_frameTimer != 0) GLib.Functions.SourceRemove(_frameTimer);
        _frameTimer = GLib.Functions.TimeoutAdd(0, 150, () =>
        {
            _frameTimer = 0;
            if (!_disposed) _ = GrabFrameAsync();
            return false;
        });
    }

    private async Task GrabFrameAsync()
    {
        if (_disposed || _frameBusy || _frameWanted is not { } key) return;
        _frameBusy = true;
        try
        {
            var settings = _vm.Settings;
            var height = PreviewHeight * 2;
            var width = Math.Max(2, (int)Math.Round(height * (double)settings.Width / Math.Max(1, settings.Height)));
            var timeline = _vm.Timeline;
            await GesTimelineRenderer.SaveFrameAsync(timeline, Array.Empty<TitleOverlay>(), key.Ms, width, height, _frameFile, _closing.Token);
            if (_disposed) return;
            _frame = GdkPixbuf.Pixbuf.NewFromFile(_frameFile);
            _frameKey = key;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is GLib.GException || ex is IOException || ex is DllNotFoundException || ex is NotSupportedException)
        {
            // The preview still shows the titles, over black.
            Log.For("editor").Warn("no preview frame", ex);
            _frame = null;
            _frameKey = key;
        }
        finally
        {
            _frameBusy = false;
        }

        if (_disposed) return;
        _preview.QueueDraw();
        if (_frameWanted is { } wanted && wanted != _frameKey) _ = GrabFrameAsync();
    }

    /// <summary>The picture at the playhead, letterboxed to the project's shape, with the titles shown there.</summary>
    private void DrawPreview(Cairo.Context cr, int w, int h)
    {
        cr.SetSourceRgb(0, 0, 0);
        cr.Rectangle(0, 0, w, h);
        cr.Fill();
        var settings = _vm.Settings;
        var scale = Math.Min(w / (double)Math.Max(1, settings.Width), h / (double)Math.Max(1, settings.Height));
        var fw = settings.Width * scale;
        var fh = settings.Height * scale;
        var x = (w - fw) / 2;
        var y = (h - fh) / 2;
        if (_frame != null && _vm.Clips.Count > 0)
        {
            cr.Save();
            cr.Translate(x, y);
            cr.Scale(fw / _frame.Width, fh / _frame.Height);
            Gdk.Functions.CairoSetSourcePixbuf(cr, _frame, 0, 0);
            cr.Paint();
            cr.Restore();
        }

        cr.Save();
        cr.Rectangle(x, y, fw, fh);
        cr.Clip();
        cr.Translate(x, y);
        cr.Scale(scale, scale);
        var decor = _vm.Decor;
        foreach (var title in _vm.TitlesOnScreen) _painter.Paint(cr, title, decor, settings.Width, settings.Height);
        cr.Restore();
    }

    private TimelineViewport Viewport() => TimelineViewport.Fit(_vm.Timeline.DurationMs, Math.Max(1, _area.GetWidth()), EditorTime.TimeIsRtl);

    private void Draw(Cairo.Context cr, int width, int height)
    {
        var dark = Adw.StyleManager.GetDefault().GetDark();
        var v = TimelineViewport.Fit(_vm.Timeline.DurationMs, width, EditorTime.TimeIsRtl);
        var fg = dark ? (0.92, 0.92, 0.92) : (0.12, 0.12, 0.12);

        // Ruler: a tick every second or every five, labelled every 5 or 10.
        var duration = Math.Max(1000, _vm.Timeline.DurationMs);
        var step = duration > 120_000 ? 10_000 : duration > 30_000 ? 5_000 : 1_000;
        cr.SetSourceRgba(fg.Item1, fg.Item2, fg.Item3, 0.45);
        for (long ms = 0; ms <= duration; ms += step)
        {
            var x = v.ToX(ms);
            var major = ms % (step * 5) == 0;
            var tick = major ? TimelineRuler.Tick + 4 : TimelineRuler.Tick;
            cr.Rectangle(x, TimelineRuler.Height - tick, 1, tick);
            cr.Fill();
            if (major) Text(cr, Time(ms), x, 2, fg, 0.7, alignEnd: false, small: true, rulerWidth: width);
        }

        var video = TrackLanes.Of(Lanes, LaneKind.Video);
        var audio = TrackLanes.Of(Lanes, LaneKind.Audio);
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            var selected = c.ClipId == _vm.SelectedClipId;
            // Lantern Glass clip: a deep teal gradient with a gold edge; the selected clip glows.
            Block(cr, left, video, w, selected, TrackLanes.VideoTop, TrackLanes.VideoFoot);
            // Its sound under it: an amber block with the clip's own waveform.
            Block(cr, left, audio, w, selected, (0.557, 0.424, 0.325), (0.420, 0.310, 0.235));
            Wave(cr, c, left, w, audio);
        }

        // The Titles lane: time still runs left to right; each block a muted plum with the gold edge, the selected one
        // glowing.
        var titles = TrackLanes.Of(Lanes, LaneKind.Titles);
        foreach (var t in _vm.Titles)
        {
            var (left, w) = Span(v, t.StartMs, t.EndMs);
            Block(cr, left, titles, w, t.Id == _vm.SelectedTitleId, TitleTop, TitleFoot);
        }

        // The playhead: a soft gold glow and the line through every lane, and a handle on the ruler. It begins under
        // the labels, so a time label is never covered.
        var px = v.ToX(_vm.PlayheadMs);
        var bottom = Lanes[^1].Bottom + 2;
        const double head = TimelineRuler.LabelRoom;
        cr.SetSourceRgba(0.957, 0.682, 0.227, 0.25);
        cr.Rectangle(px - 4, head, 8, bottom - head);
        cr.Fill();
        cr.SetSourceRgb(0.957, 0.682, 0.227);
        cr.Rectangle(px - 1, head, 2, bottom - head);
        cr.Fill();
        cr.MoveTo(px - 7, head);
        cr.LineTo(px + 7, head);
        cr.LineTo(px + 7, head + 6);
        cr.LineTo(px, head + TimelineRuler.HandleHeight);
        cr.LineTo(px - 7, head + 6);
        cr.ClosePath();
        cr.Fill();

        // The names and lengths last, each on a chip of its clip's colour: the playhead passes under them.
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            cr.Save();
            cr.Rectangle(left + 2, video.Top, Math.Max(0, w - 4), video.Height);
            cr.Clip();
            // Labels start at the clip's start (its left edge); Arabic names still shape right to left inside.
            var x = left + TrackLanes.TextInset;
            Chip(cr, Name(c), x, video.Top + TrackLanes.NameTop, small: false);
            Chip(cr, Time(c.TimelineDurationMs), x, video.Top + TrackLanes.LengthTop, small: true);
            cr.Restore();
        }

        // Each title's text, on a chip of its block's plum; it shapes in its own direction inside.
        foreach (var t in _vm.Titles)
        {
            var (left, w) = Span(v, t.StartMs, t.EndMs);
            cr.Save();
            cr.Rectangle(left + 2, titles.Top, Math.Max(0, w - 4), titles.Height);
            cr.Clip();
            Chip(cr, TitleTemplates.Label(t, _l.Language), left + TrackLanes.TextInset, titles.Top + 11, small: true, titles, TitleTop, TitleFoot);
            cr.Restore();
        }
    }

    private static (double Left, double Width) Span(TimelineViewport v, FlatClip c) => Span(v, c.TimelineStartMs, EditorViewModel.End(c));

    private static (double Left, double Width) Span(TimelineViewport v, long startMs, long endMs)
    {
        var a = v.ToX(startMs);
        var b = v.ToX(endMs);
        return (Math.Min(a, b) + 1, Math.Max(2, Math.Abs(b - a) - 2));
    }

    private static void Block(Cairo.Context cr, double left, Lane lane, double w, bool selected, (double R, double G, double B) top, (double R, double G, double B) foot)
    {
        RoundRect(cr, left, lane.Top, w, lane.Height, 8);
        using (var fill = new Cairo.LinearGradient(0, lane.Top, 0, lane.Bottom))
        {
            fill.AddColorStopRgb(0, top.R, top.G, top.B);
            fill.AddColorStopRgb(1, foot.R, foot.G, foot.B);
            cr.SetSource(fill);
            cr.FillPreserve();
        }

        cr.SetSourceRgba(1, 0.851, 0.541, selected ? 1 : 0.45);
        cr.LineWidth = selected ? 2.5 : 1;
        cr.Stroke();
    }

    /// <summary>The clip's part of its file's waveform: a bar every 4 px, as tall as the loudest sound under it.</summary>
    private void Wave(Cairo.Context cr, FlatClip c, double left, double w, Lane lane)
    {
        if (!EdlProject.IsLocalMediaPath(c.Path)) return;
        if (!_waves.TryGet(c.Path, out var peaks) || peaks == null) return;
        const double inset = 6;
        var bars = Waveform.Columns(peaks, c.InMs, c.OutMs, (int)Math.Max(0, (w - (2 * inset)) / 4));
        var room = lane.Height - 14;
        var middle = lane.Top + (lane.Height / 2);
        cr.SetSourceRgba(0.961, 0.812, 0.573, 0.85);
        for (var i = 0; i < bars.Length; i++)
        {
            var amp = Math.Max(1, bars[i] * room);
            // Bars follow time, which runs left to right.
            var x = EditorTime.TimeIsRtl ? left + w - inset - (i * 4) - 2 : left + inset + (i * 4);
            cr.Rectangle(x, middle - (amp / 2), 2, amp);
        }

        cr.Fill();
    }

    /// <summary>Text on a rounded chip of the block's own teal, so the playhead line never runs through it.</summary>
    private void Chip(Cairo.Context cr, string text, double x, double y, bool small) =>
        Chip(cr, text, x, y, small, TrackLanes.Of(Lanes, LaneKind.Video), TrackLanes.VideoTop, TrackLanes.VideoFoot);

    private void Chip(Cairo.Context cr, string text, double x, double y, bool small, Lane lane, (double R, double G, double B) top, (double R, double G, double B) foot)
    {
        var layout = _area.CreatePangoLayout(text);
        if (small) layout.SetFontDescription(Pango.FontDescription.FromString("Sans 9"));
        layout.GetPixelSize(out var tw, out var th);
        // The block's own gradient, in the same place: the chip shows only where it hides the line.
        RoundRect(cr, x - 4, y - 1, tw + 8, th + 2, 4);
        using (var fill = new Cairo.LinearGradient(0, lane.Top, 0, lane.Bottom))
        {
            fill.AddColorStopRgb(0, top.R, top.G, top.B);
            fill.AddColorStopRgb(1, foot.R, foot.G, foot.B);
            cr.SetSource(fill);
            cr.Fill();
        }

        cr.SetSourceRgba(0.969, 0.945, 0.910, small ? 0.85 : 1);
        cr.MoveTo(x, y);
        PangoCairo.Functions.ShowLayout(cr, layout);
    }

    private void Text(Cairo.Context cr, string text, double x, double y, (double R, double G, double B) color, double alpha, bool alignEnd, bool small = false, double? rulerWidth = null)
    {
        var layout = _area.CreatePangoLayout(text);
        if (small)
        {
            var font = Pango.FontDescription.FromString("Sans 9");
            layout.SetFontDescription(font);
        }

        layout.GetPixelSize(out var w, out _);
        cr.SetSourceRgba(color.R, color.G, color.B, alpha);
        cr.MoveTo(rulerWidth is { } rw ? TimelineRuler.LabelLeft(x, w, rw) : alignEnd ? x - w : x, y);
        PangoCairo.Functions.ShowLayout(cr, layout);
    }

    private static void RoundRect(Cairo.Context cr, double x, double y, double w, double h, double r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        cr.NewSubPath();
        cr.Arc(x + w - r, y + r, r, -Math.PI / 2, 0);
        cr.Arc(x + w - r, y + h - r, r, 0, Math.PI / 2);
        cr.Arc(x + r, y + h - r, r, Math.PI / 2, Math.PI);
        cr.Arc(x + r, y + r, r, Math.PI, 3 * Math.PI / 2);
        cr.ClosePath();
    }

    private string Name(FlatClip c) => _vm.SourceNames.TryGetValue(c.SourceId, out var n) ? n : c.SourceId;

    /// <summary>An editor time in the interface's digits.</summary>
    private string Time(long ms) => _l.CueTime(EditorTime.Format(ms));

    private async Task PickVideosAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.pickVideos"]);
            var files = await dialog.OpenMultipleAsync(_window);
            if (files == null) return;
            var paths = new List<string>();
            for (uint i = 0; i < files.GetNItems(); i++)
            {
                if (files.GetObject(i) is Gio.File f && f.GetPath() is { } p) paths.Add(p);
            }

            await _vm.AddVideosAsync(paths);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task OpenAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.open"]);
            var file = await dialog.OpenAsync(_window);
            if (file?.GetPath() is { } path) await _vm.OpenAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.save"]);
            dialog.SetInitialName(_l["studio.editor.projectFile"] + EditorTime.ProjectExtension);
            var file = await dialog.SaveAsync(_window);
            if (file?.GetPath() is { } path) await _vm.SaveAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task ExportAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.export"]);
            dialog.SetInitialName(_l["studio.editor.exportName"] + ".mp4");
            var file = await dialog.SaveAsync(_window);
            if (file?.GetPath() is { } path) await _vm.ExportAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private void QueueUpload()
    {
        if (_vm.ExportedPath is not { } path) return;
        _uploads.AddFiles(new[] { path });
        Ui.Status(_done, _l["studio.editor.uploadAdded"]);
    }
}
