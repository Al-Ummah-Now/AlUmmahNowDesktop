using AlUmmahNow.Updates.Views;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Web Studio's video editor in place of the Videos list: a bar with Back and Save that stays at the top of the page as it
/// scrolls, then the titles and descriptions in English and Arabic, thumbnail, tags, category, playlists, visibility,
/// comments, offline downloads, Short or video, schedule, captions, audio tracks, chapters and the share kit. Sections
/// redraw from their view models; the text fields are made once, so typing keeps its place.
/// </summary>
internal sealed class VideoEditPage
{
    private readonly Localizer _l;
    private readonly VideoEditViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly Func<IEnumerable<string>, Task<string?>> _pickFile;
    private readonly FlowDirection _direction;
    private readonly Button _save;
    private readonly Button _back;
    private readonly TextBlock _unsaved;
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly StackPanel _top = new() { Spacing = 4 };
    private readonly StackPanel _body = new() { Spacing = 20, MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _status = Ui.Text("", dim: true);
    private readonly List<(StackPanel Box, Action<StackPanel> Render)> _sections = new();
    private readonly Dictionary<string, TextBox> _texts = new();
    private readonly Dictionary<string, TextBlock> _notes = new();
    private readonly Dictionary<string, TextBlock> _titleProblems = new();
    private readonly Dictionary<string, Button> _translateButtons = new();
    private readonly TranslateTransform _stick = new();
    private ScrollViewer? _scroller;
    private bool _syncing;
    private bool _built;
    private FrameworkElement? _thumbnailSection;
    private FrameworkElement? _subtitlesSection;
    private FrameworkElement? _chaptersSection;
    private bool _redrawPending;

    /// <summary>Back was pressed with nothing unsaved in the way, or Save finished: the list comes back.</summary>
    public event EventHandler? Closed;

    /// <summary>"Edit video timeline": opens this video in the server timeline editor (web <c>StudioVideoEditor.tsx</c>).</summary>
    public Action<StudioVideo>? OpenTimeline { get; set; }

    public VideoEditPage(Localizer l, VideoEditViewModel vm, Func<XamlRoot?> root, Func<IEnumerable<string>, Task<string?>> pickFile)
    {
        _l = l;
        _vm = vm;
        _root = root;
        _pickFile = pickFile;
        _direction = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        vm.Confirm = AskAsync;

        var back = _back = new Button { Content = BackContent(), Background = LanternGlass.Res("StudioPageBrush") };
        AutomationProperties.SetName(back, l["studio.edit.back"]);
        AutomationProperties.SetAutomationId(back, "VideoEditBack");
        back.Click += (_, _) => Ui.Observe(BackAsync(), "BackAsync");
        _save = Ui.Button(l["studio.edit.save"], () => SaveAsync(), accent: true, id: "VideoEditSave");
        _unsaved = new TextBlock { Text = l["studio.edit.unsaved"], Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap };
        _top.Padding = new Thickness(0, 8, 0, 8);
        _top.Children.Add(back);
        _top.Background = LanternGlass.Res("StudioPageBrush");
        _top.BorderBrush = LanternGlass.Res("StudioEdgeBrush");
        _top.BorderThickness = new Thickness(0, 0, 0, 1);
        _top.RenderTransform = _stick;
        Canvas.SetZIndex(_top, 10);

        Root = new StackPanel { Spacing = 14 };
        Root.Children.Add(_top);
        Root.Children.Add(_body);
        // The page's one Save ends it, always on screen, with what is unsaved and how it went beside it
        var said = new StackPanel { Spacing = 4 };
        said.Children.Add(_unsaved);
        said.Children.Add(_feedback);
        Root.Children.Add(Ui.EndBar(Ui.PageSave(_save, said)));
        _body.Children.Add(_status);
        Ui.Status(_status, l["studio.edit.loading"]);
        AutomationProperties.SetLiveSetting(_feedback, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        vm.PropertyChanged += OnChanged;
        // Save stopped at the chapters: what is wrong with them, scrolled into view
        vm.ChaptersRefused += (_, _) => Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => _chaptersSection?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3 }));
        RenderBar();
        // Back stays at the top as the page scrolls, and Save at the bottom.
        Root.Loaded += (_, _) =>
        {
            DependencyObject? parent = Root;
            while (parent is not (null or ScrollViewer)) parent = VisualTreeHelper.GetParent(parent);
            if (parent is ScrollViewer scroller && _scroller == null)
            {
                _scroller = scroller;
                scroller.ViewChanged += (_, _) => Stick();
            }

            Stick();
        };
    }

    public StackPanel Root { get; }

    private UIElement BackContent()
    {
        var row = Ui.Row(8);
        row.Children.Add(new FontIcon { Glyph = "", FontSize = 14, MirroredWhenRightToLeft = true });
        row.Children.Add(new TextBlock { Text = _l["studio.edit.back"] });
        return row;
    }

    private void Stick()
    {
        if (_scroller == null || !Root.IsLoaded) return;
        var top = Root.TransformToVisual(_scroller).TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y;
        _stick.Y = Math.Max(0, -top);
    }

    private async Task<bool> AskAsync(ConfirmRequest request)
    {
        if (_root() is not { } root) return false;
        return await Confirm.AskAsync(root, _direction, request.Title.Show(_l), request.Body.Show(_l), _l[request.ConfirmKey], _l[request.CancelKey], request.Destructive);
    }

    public async Task BackAsync()
    {
        if (_vm.IsSaving || !await _vm.CanLeaveAsync()) return;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private async Task SaveAsync()
    {
        if (await _vm.SaveAsync()) Closed?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenTimelineAsync()
    {
        if (OpenTimeline == null || _vm.IsSaving || !await _vm.CanLeaveAsync()) return;
        OpenTimeline(_vm.Listed);
    }

    // ---- Redrawing -----------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> RedrawOn = new()
    {
        nameof(VideoEditViewModel.SuggestionReady), nameof(VideoEditViewModel.SuggestionPair), nameof(VideoEditViewModel.SuggestionHidden),
        nameof(VideoEditViewModel.SuggestionBusy), nameof(VideoEditViewModel.SuggestionNote), nameof(VideoEditViewModel.ShowSuggestion),
        nameof(VideoEditViewModel.ThumbnailUrl), nameof(VideoEditViewModel.CustomThumbnail), nameof(VideoEditViewModel.ThumbnailUploading),
        nameof(VideoEditViewModel.ThumbnailErrorKey), nameof(VideoEditViewModel.Tags), nameof(VideoEditViewModel.Category),
        nameof(VideoEditViewModel.CategoryAiApplied), nameof(VideoEditViewModel.CategorySuggestion), nameof(VideoEditViewModel.Playlists),
        nameof(VideoEditViewModel.PlaylistBusy), nameof(VideoEditViewModel.PlaylistNote), nameof(VideoEditViewModel.PlaylistsLoaded),
        nameof(VideoEditViewModel.Visibility), nameof(VideoEditViewModel.PremiereAt), nameof(VideoEditViewModel.CommentSettings),
        nameof(VideoEditViewModel.AllowDownloads), nameof(VideoEditViewModel.Format), nameof(VideoEditViewModel.ProcessingStatus),
        nameof(VideoEditViewModel.ProcessingNotice), nameof(VideoEditViewModel.Reprocessing), nameof(VideoEditViewModel.FailureReason),
    };

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(VideoEditViewModel.IsLoading):
            case nameof(VideoEditViewModel.LoadErrorKey):
                if (_vm.LoadErrorKey is { } error) Ui.Status(_status, _l[error]);
                else if (!_vm.IsLoading && !_built) Build();
                break;
            case nameof(VideoEditViewModel.HasChanges):
            case nameof(VideoEditViewModel.IsSaving):
            case nameof(VideoEditViewModel.CanSave):
            case nameof(VideoEditViewModel.Feedback):
                RenderBar();
                break;
            case nameof(VideoEditViewModel.TitleEn):
            case nameof(VideoEditViewModel.TitleAr):
            case nameof(VideoEditViewModel.DescriptionEn):
            case nameof(VideoEditViewModel.DescriptionAr):
                SyncTexts();
                break;
            case nameof(VideoEditViewModel.Translating):
            case nameof(VideoEditViewModel.TranslateNotes):
                RenderTranslate();
                break;
        }

        if (_built && e.PropertyName != null && RedrawOn.Contains(e.PropertyName)) RedrawAll();
    }

    private void RenderBar()
    {
        _save.IsEnabled = _vm.CanSave;
        // Leaving mid-save would drop its answer (and the guard would ask about changes being saved)
        _back.IsEnabled = !_vm.IsSaving;
        _save.Content = _vm.IsSaving ? _l["studio.edit.saving"] : _l["studio.edit.save"];
        _unsaved.Visibility = _vm.HasChanges ? Visibility.Visible : Visibility.Collapsed;
        Ui.Status(_feedback, _vm.Feedback?.Text.Show(_l));
        _feedback.Foreground = _vm.Feedback is { Error: true } ? LanternGlass.Res("StudioDangerBrush") : LanternGlass.Res("StudioTextBrush");
    }

    private void RedrawAll()
    {
        // Several properties change together (a load, a save): one redraw on the next turn.
        if (_redrawPending) return;
        _redrawPending = true;
        Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _redrawPending = false;
            foreach (var (box, render) in _sections.ToList()) Redraw(box, render);
        });
    }

    private static void Redraw(StackPanel box, Action<StackPanel> render)
    {
        box.Children.Clear();
        render(box);
    }

    // ---- Building ------------------------------------------------------------------------------------------------------

    private void Build()
    {
        _built = true;
        Ui.Status(_status, null);
        var heading = new TextBlock { Text = _l["studio.edit.heading"], Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        _body.Children.Add(heading);
        if (OpenTimeline != null && _vm.Data is { } data && !data.IsLive && (string.IsNullOrEmpty(data.UploadStatus) || data.UploadStatus == "ready"))
        {
            var actions = Ui.Row();
            actions.Children.Add(Ui.Button(_l["studio.editor.server.openFromEdit"], () => OpenTimelineAsync(), id: "VideoEditOpenTimeline"));
            _body.Children.Add(actions);
        }

        _body.Children.Add(Main(Processing));
        _body.Children.Add(Titles());
        _body.Children.Add(_thumbnailSection = Main(Thumbnail));
        _body.Children.Add(TagsSection());
        _body.Children.Add(Main(Category));
        _body.Children.Add(Main(Playlists));
        _body.Children.Add(Main(VisibilityChoice));
        _body.Children.Add(Main(Comments));
        _body.Children.Add(Main(Downloads));
        _body.Children.Add(Main(Format));
        _body.Children.Add(Sub(Schedule, _vm.Schedule));
        _body.Children.Add(_subtitlesSection = Sub(Subtitles, _vm.Subtitles, _vm.Subtitles.Translate));
        _body.Children.Add(Sub(Audio, _vm.Audio));
        _body.Children.Add(_chaptersSection = Sub(Chapters, _vm.Chapters));
        _body.Children.Add(Sub(ShareKit, _vm.ShareKit));
        RenderBar();
    }

    private StackPanel Main(Action<StackPanel> render)
    {
        var box = new StackPanel { Spacing = 8 };
        _sections.Add((box, render));
        render(box);
        return box;
    }

    private StackPanel Sub(Action<StackPanel> render, params INotifyPropertyChanged[] sources)
    {
        var box = new StackPanel { Spacing = 8 };
        render(box);
        var pending = false;
        foreach (var source in sources)
        {
            source.PropertyChanged += (_, _) =>
            {
                if (pending) return;
                pending = true;
                Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    pending = false;
                    Redraw(box, render);
                });
            };
        }

        return box;
    }

    private static TextBlock Title(string text) => Ui.Heading(text);

    private TextBlock Muted(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush") };

    private TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private TextBlock Danger(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") };

    private TextBlock Note(EditNote? note)
    {
        var text = note is { Error: true } ? Danger(note.Text.Show(_l)) : Line(note?.Text.Show(_l) ?? "");
        text.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        return text;
    }

    private TextBlock Text(EditText? text, bool dim = true)
    {
        var block = dim ? Muted(text?.Show(_l) ?? "") : Line(text?.Show(_l) ?? "");
        block.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        return block;
    }

    private static FrameworkElement Card(UIElement body) => LanternGlass.Card(body);

    private static StackPanel Stack(double spacing = 6) => new() { Spacing = spacing };

    private static WrapRow Wrap() => new();

    private static Button Flat(string text, Action click, string? name = null)
    {
        var b = Ui.Button(text, click, name: name);
        b.Background = LanternGlass.Res("StudioPageBrush");
        return b;
    }

    /// <summary>Radio buttons: one choice of several, each with an optional line under it.</summary>
    private StackPanel Radios(string group, IReadOnlyList<(string Label, string? Help)> options, int selected, Action<int> chosen)
    {
        var box = Stack(4);
        for (var i = 0; i < options.Count; i++)
        {
            var index = i;
            var radio = new RadioButton { Content = options[i].Label, GroupName = group + GetHashCode(), IsChecked = i == selected };
            radio.Checked += (_, _) =>
            {
                if (index != selected) chosen(index);
            };
            box.Children.Add(radio);
            if (options[i].Help is { } help)
            {
                var line = Muted(help);
                line.Margin = new Thickness(28, 0, 0, 4);
                box.Children.Add(line);
            }
        }

        return box;
    }

    private static FrameworkElement Still(string? url, double width, double height)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return new Border { Width = width, Height = height, CornerRadius = new CornerRadius(8), Background = LanternGlass.Res("StudioCardBrush") };
        var picture = LanternGlass.Picture(new BitmapImage(uri) { DecodePixelWidth = (int)width }, new CornerRadius(8));
        picture.Width = width;
        picture.Height = height;
        return picture;
    }

    private async Task<(string Name, byte[] Bytes)?> PickFileAsync(params string[] extensions)
    {
        try
        {
            if (await _pickFile(extensions) is not { } path) return null;
            return (Path.GetFileName(path), await File.ReadAllBytesAsync(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static void Copy(string text)
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // The clipboard is busy: nothing copied.
        }
    }

    private async Task<bool> FormAsync(string title, FrameworkElement form, string? action)
    {
        if (_root() is not { } root) return false;
        var dialog = new ContentDialog
        {
            FlowDirection = _direction,
            Title = title,
            Content = new ScrollViewer { Content = form },
            CloseButtonText = _l["studio.edit.cancel"],
            DefaultButton = ContentDialogButton.Close,
        };
        if (action != null) dialog.PrimaryButtonText = action;
        return await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root) == ContentDialogResult.Primary;
    }

    // ---- Processing ----------------------------------------------------------------------------------------------------

    private void Processing(StackPanel box)
    {
        if (!_vm.ShowProcessing && !_vm.ShowFailed && _vm.ProcessingNotice.Count == 0) return;
        var card = Stack();
        if (_vm.ShowProcessing) card.Children.Add(Line(_l[_vm.ProcessingKey]));
        if (_vm.ShowFailed)
        {
            card.Children.Add(Title(_l["studio.videos.reprocess.heading"]));
            card.Children.Add(Line(_l[_vm.FailureKey]));
            var actions = Ui.Row();
            if (_vm.CanProcessAgain)
            {
                var again = Ui.Button(_vm.Reprocessing ? _l["studio.videos.reprocess.queueing"] : _l["studio.videos.reprocess.processAgain"], () => _vm.ProcessAgainAsync());
                again.IsEnabled = !_vm.Reprocessing;
                actions.Children.Add(again);
            }

            if (_vm.CanUploadAgain) actions.Children.Add(Ui.Button(_l["studio.videos.actions.retryUpload"], _vm.UploadAgain));
            card.Children.Add(actions);
        }

        foreach (var line in _vm.ProcessingNotice) card.Children.Add(Line(line.Show(_l)));
        box.Children.Add(Card(card));
    }

    // ---- Titles and descriptions ---------------------------------------------------------------------------------------

    private StackPanel Titles()
    {
        var box = Stack(12);
        box.Children.Add(Main(Suggestion));
        box.Children.Add(Title(_l["studio.edit.titles"]));
        box.Children.Add(Pair("title"));
        box.Children.Add(Title(_l["studio.edit.descriptions"]));
        box.Children.Add(Pair("description"));
        return box;
    }

    /// <summary>English and Arabic side by side, each with "Translate from …" when inline translation is on.</summary>
    private Grid Pair(string field)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var column = 0;
        foreach (var language in new[] { "en", "ar" })
        {
            var key = VideoEditViewModel.NoteKey(field, language);
            var cell = Stack(4);
            var box = new TextBox
            {
                Header = _l[VideoEditViewModel.LabelKey(field, language)],
                Text = _vm.TextOf(field, language),
                FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Language = language,
                PlaceholderText = _l[field == "title"
                    ? language == "en" ? "studio.edit.enterTitleEnglish" : "studio.edit.enterTitleArabic"
                    : language == "en" ? "studio.edit.enterDescriptionEnglish" : "studio.edit.enterDescriptionArabic"],
            };
            if (field == "description")
            {
                box.AcceptsReturn = true;
                box.TextWrapping = TextWrapping.Wrap;
                box.MinHeight = 140;
            }

            AutomationProperties.SetAutomationId(box, "VideoEdit_" + key);
            box.TextChanged += (_, _) =>
            {
                if (_syncing) return;
                switch (field, language)
                {
                    case ("title", "en"): _vm.TitleEn = box.Text; break;
                    case ("title", _): _vm.TitleAr = box.Text; break;
                    case (_, "en"): _vm.DescriptionEn = box.Text; break;
                    default: _vm.DescriptionAr = box.Text; break;
                }
            };
            _texts[key] = box;
            cell.Children.Add(box);
            if (field == "title")
            {
                var suggested = Stack(2);
                cell.Children.Add(_titleProblems[language] = Ui.TitleProblem(_l, _vm.TextOf(field, language)));
                _sections.Add((suggested, b => SuggestedLine(b, language)));
                SuggestedLine(suggested, language);
                cell.Children.Add(suggested);
            }

            if (_vm.InlineTranslateOn)
            {
                var translate = Flat(_l[language == "ar" ? "studio.bulk.translateFromEnglish" : "studio.bulk.translateFromArabic"], () => Ui.Observe(_vm.TranslateAsync(field, language), "TranslateAsync"));
                _translateButtons[key] = translate;
                cell.Children.Add(translate);
            }

            var note = Line("");
            note.Visibility = Visibility.Collapsed;
            _notes[key] = note;
            cell.Children.Add(note);
            Grid.SetColumn(cell, column++);
            grid.Children.Add(cell);
        }

        RenderTranslate();
        return grid;
    }

    private void SuggestedLine(StackPanel box, string language)
    {
        if (!_vm.ShowSuggestion || _vm.SuggestionPair is not { } pair) return;
        var text = language == "en" ? pair.En : pair.Ar;
        if (string.IsNullOrWhiteSpace(text)) return;
        box.Children.Add(Muted(_l["studio.edit.suggestion.suggested"]));
        var line = Line(text!);
        line.FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        box.Children.Add(line);
    }

    private void RenderTranslate()
    {
        foreach (var (key, button) in _translateButtons)
        {
            button.IsEnabled = _vm.Translating == null;
            button.Content = _vm.Translating == key ? _l["studio.edit.translate.working"]
                : _l[key.EndsWith("-ar", StringComparison.Ordinal) ? "studio.bulk.translateFromEnglish" : "studio.bulk.translateFromArabic"];
        }

        foreach (var (key, label) in _notes)
        {
            var note = _vm.TranslateNotes.TryGetValue(key, out var n) ? n : null;
            Ui.Status(label, note?.Text.Show(_l));
            label.Foreground = note is { Error: true } ? LanternGlass.Res("StudioDangerBrush") : LanternGlass.Res("StudioTextBrush");
        }
    }

    /// <summary>A translation or an accepted suggestion changed a field: its text follows, without echoing back.</summary>
    private void SyncTexts()
    {
        foreach (var (language, label) in _titleProblems) Ui.Status(label, VideoTitleText.Problem(_l, _vm.TextOf("title", language)));
        _syncing = true;
        try
        {
            foreach (var (key, box) in _texts)
            {
                var parts = key.Split('-');
                var value = _vm.TextOf(parts[0], parts[1]);
                if (box.Text != value) box.Text = value;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void Suggestion(StackPanel box)
    {
        if (!_vm.ShowSuggestion) return;
        var card = Stack();
        if (_vm.SuggestionReady != true)
        {
            card.Children.Add(Muted(_l["studio.edit.suggestion.waiting"]));
        }
        else
        {
            card.Children.Add(Title(_l[_vm.SuggestionPair is { IsEmpty: false } ? "studio.edit.suggestion.ready" : "studio.edit.suggestion.suggested"]));
            var actions = Ui.Row();
            if (_vm.SuggestionPair is not { IsEmpty: false })
            {
                var suggest = Ui.Button(_l[_vm.SuggestionBusy ? "studio.edit.suggestion.loading" : "studio.edit.suggestion.suggest"], () => _vm.SuggestTitleAsync());
                suggest.IsEnabled = !_vm.SuggestionBusy;
                actions.Children.Add(suggest);
            }
            else
            {
                var accept = Ui.Button(_l["studio.edit.suggestion.accept"], _vm.AcceptSuggestion, accent: true);
                accept.IsEnabled = !_vm.SuggestionBusy;
                actions.Children.Add(accept);
            }

            var dismiss = Flat(_l["studio.edit.suggestion.dismiss"], () => Ui.Observe(_vm.DismissSuggestionAsync(), "DismissSuggestionAsync"));
            dismiss.IsEnabled = !_vm.SuggestionBusy;
            actions.Children.Add(dismiss);
            card.Children.Add(actions);
        }

        card.Children.Add(Text(_vm.SuggestionNote, dim: false));
        box.Children.Add(Card(card));
    }

    // ---- Thumbnail -----------------------------------------------------------------------------------------------------

    private void Thumbnail(StackPanel box)
    {
        box.Children.Add(Title(_l["studio.edit.thumbnail.title"]));
        var row = Ui.Row(16);
        var current = Stack(4);
        current.Children.Add(Still(_vm.ThumbnailUrl, 240, 135));
        current.Children.Add(Muted(_vm.ThumbnailSelection.Show(_l)));
        row.Children.Add(current);
        var side = Stack(6);
        var upload = Ui.Button(_vm.ThumbnailUploading ? _l["studio.edit.loading"] : _l["studio.edit.thumbnail.upload"], () => UploadThumbnailAsync());
        upload.IsEnabled = !_vm.ThumbnailUploading;
        side.Children.Add(upload);
        side.Children.Add(Muted(_l["studio.edit.thumbnail.requirements"]));
        side.Children.Add(Muted(_l["studio.edit.thumbnail.formatNames"]));
        if (_vm.ThumbnailErrorKey is { } error) side.Children.Add(Danger(_l[error]));
        row.Children.Add(side);
        box.Children.Add(row);
        box.Children.Add(Line(_l["studio.edit.thumbnail.autoGenerated"]));
        if (_vm.ThumbnailChoices.Count == 0)
        {
            box.Children.Add(Muted(_l[_vm.ThumbnailChoicesPending ? "studio.edit.thumbnail.choicesProcessing" : "studio.edit.thumbnail.choicesUnavailable"]));
            return;
        }

        var wrap = Wrap();
        for (var i = 0; i < _vm.ThumbnailChoices.Count; i++)
        {
            var url = _vm.ThumbnailChoices[i];
            var choice = new ToggleButton { Content = Still(url, 128, 72), IsChecked = _vm.IsChoiceSelected(url, i), Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(2) };
            AutomationProperties.SetName(choice, _l.Format("studio.edit.thumbnail.choiceNumber", i + 1));
            choice.Click += (_, _) => _vm.SelectThumbnail(url);
            wrap.Children.Add(choice);
        }

        box.Children.Add(wrap);
    }

    private async Task UploadThumbnailAsync()
    {
        if (await PickFileAsync(".jpg", ".jpeg", ".png", ".webp") is { } file) await _vm.UploadThumbnailAsync(file.Name, file.Bytes);
    }

    // ---- Tags ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The tag field is made once and kept: a redraw (a suggestion arriving, a save) only redraws the chips, so the field
    /// never loses its focus or what is being typed.
    /// </summary>
    private StackPanel TagsSection()
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Title(_l["studio.edit.tags.label"]));
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tagBox = new AutoSuggestBox { PlaceholderText = _l["studio.edit.tags.enter"] };
        AutomationProperties.SetName(tagBox, _l["studio.edit.tags.enter"]);
        tagBox.TextChanged += (s, e) =>
        {
            if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) s.ItemsSource = _vm.TagSuggestions(s.Text);
        };
        tagBox.SuggestionChosen += (s, e) =>
        {
            if (e.SelectedItem is string tag)
            {
                _vm.AddTag(tag);
                s.Text = "";
            }
        };
        tagBox.QuerySubmitted += (s, e) =>
        {
            if (e.ChosenSuggestion != null) return;
            _vm.AddTag(e.QueryText);
            s.Text = "";
        };
        var add = Ui.Button(_l["studio.edit.tags.add"], () =>
        {
            _vm.AddTag(tagBox.Text);
            tagBox.Text = "";
        });
        Grid.SetColumn(add, 1);
        row.Children.Add(tagBox);
        row.Children.Add(add);
        box.Children.Add(row);
        box.Children.Add(Main(TagChips));
        return box;
    }

    private void TagChips(StackPanel box)
    {
        if (_vm.Tags.Count == 0) return;
        var chips = Wrap();
        foreach (var tag in _vm.Tags)
        {
            var chip = Ui.Row(4);
            chip.Children.Add(new TextBlock { Text = tag, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
            var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(6), Background = LanternGlass.Res("StudioCardBrush") };
            AutomationProperties.SetName(remove, _l["studio.edit.tags.remove"] + " " + tag);
            remove.Click += (_, _) => _vm.RemoveTag(tag);
            chip.Children.Add(remove);
            chips.Children.Add(new Border
            {
                Child = chip,
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
                Background = LanternGlass.Res("StudioCardBrush"),
                Margin = new Thickness(0, 0, 6, 6),
            });
        }

        box.Children.Add(chips);
    }

    // ---- Category ------------------------------------------------------------------------------------------------------

    private void Category(StackPanel box)
    {
        box.Children.Add(Title(_l["studio.edit.category.label"]));
        var choices = _vm.CategoryChoices.ToList();
        var combo = new ComboBox
        {
            ItemsSource = choices.Select(c => _l["studio.category." + c]).Prepend(_l["studio.edit.category.select"]).ToList(),
            SelectedIndex = choices.IndexOf(_vm.Category) + 1,
            MinWidth = 280,
        };
        AutomationProperties.SetName(combo, _l["studio.edit.category.label"]);
        combo.SelectionChanged += (_, _) =>
        {
            var picked = combo.SelectedIndex <= 0 ? "" : choices[combo.SelectedIndex - 1];
            if (picked != _vm.Category) _vm.PickCategory(picked);
        };
        box.Children.Add(combo);
        box.Children.Add(Muted(_l["studio.edit.category.help"]));
        if (_vm.CategorySuggesting) box.Children.Add(Muted(_l["studio.edit.category.suggesting"]));
        if (_vm.CategoryAiApplied && _vm.Category.Length > 0)
        {
            var row = Ui.Row();
            var text = _l["studio.edit.category.suggestedByAi"];
            if (_vm.CategoryConfidence is int confidence) text += " " + _l.Format("studio.edit.category.confidence", confidence);
            var line = Muted(text);
            line.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(line);
            row.Children.Add(Flat(_l["studio.edit.category.keep"], _vm.KeepCategory));
            box.Children.Add(row);
        }

        if (_vm.CategoryOptions.Count > 0)
        {
            box.Children.Add(Muted(_l["studio.edit.category.notSure"]));
            var row = Ui.Row();
            foreach (var option in _vm.CategoryOptions) row.Children.Add(Ui.Button(_l["studio.category." + option.Category], () => _vm.PickCategory(option.Category)));
            box.Children.Add(row);
        }
    }

    // ---- Playlists -----------------------------------------------------------------------------------------------------

    private void Playlists(StackPanel box)
    {
        box.Children.Add(Title(_l["studio.edit.playlists.title"]));
        foreach (var tick in _vm.Playlists)
        {
            var check = new CheckBox { Content = tick.Playlist.TitleFor(_l.Language), IsChecked = tick.Contains, IsEnabled = _vm.PlaylistBusy == null };
            check.Click += (_, _) => Ui.Observe(_vm.TogglePlaylistAsync(tick.Playlist.Id), "TogglePlaylistAsync");
            box.Children.Add(check);
        }

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBox { Header = _l["studio.edit.playlists.new"], PlaceholderText = _l["studio.edit.playlists.name"] };
        var create = Ui.Button(_l["studio.edit.playlists.create"], () => _vm.CreatePlaylistAsync(name.Text));
        create.IsEnabled = _vm.PlaylistBusy == null;
        create.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(create, 1);
        row.Children.Add(name);
        row.Children.Add(create);
        box.Children.Add(row);
        box.Children.Add(Note(_vm.PlaylistNote));
    }

    // ---- Visibility, comments, downloads, format -----------------------------------------------------------------------

    private void VisibilityChoice(StackPanel box)
    {
        box.Children.Add(Title(_l["studio.edit.visibility.label"]));
        if (_vm.Held)
        {
            var card = Stack();
            card.Children.Add(Title(_l["studio.edit.premiere.title"]));
            if (_vm.PremiereAt is { } at) card.Children.Add(Line(_l.Format("studio.edit.premiere.waiting", _l.DateTime(at))));
            card.Children.Add(Muted(_l["studio.edit.premiere.held"]));
            box.Children.Add(Card(card));
            return;
        }

        var values = new[] { EditVisibility.Public, EditVisibility.Unlisted, EditVisibility.Private };
        box.Children.Add(Radios("visibility", new (string, string?)[]
        {
            (_l["studio.edit.visibility.public"], _l["studio.edit.visibility.publicHelp"]),
            (_l["studio.edit.visibility.unlisted"], _l["studio.edit.visibility.unlistedHelp"]),
            (_l["studio.edit.visibility.private"], _l["studio.edit.visibility.privateHelp"]),
        }, Array.IndexOf(values, _vm.Visibility), i => _vm.Visibility = values[i]));
    }

    private void Comments(StackPanel box)
    {
        box.Children.Add(Title(_l["studio.edit.comments.label"]));
        box.Children.Add(Muted(_l["studio.edit.comments.help"]));
        var values = new[] { "on", "held", "off" };
        box.Children.Add(Radios("comments", values.Select(v => (_l["studio.edit.comments." + v], (string?)null)).ToList(), Array.IndexOf(values, _vm.CommentSettings), i => _vm.CommentSettings = values[i]));
    }

    private void Downloads(StackPanel box)
    {
        if (!_vm.OfflineDownloadsOn) return;
        box.Children.Add(Title(_l["studio.edit.downloads.label"]));
        var check = new CheckBox { Content = _l["studio.edit.downloads.toggle"], IsChecked = _vm.AllowDownloads };
        check.Click += (_, _) => _vm.SetAllowDownloads(check.IsChecked == true);
        box.Children.Add(check);
        box.Children.Add(Muted(_l["studio.edit.downloads.help"]));
    }

    private void Format(StackPanel box)
    {
        var minutes = EditText.Plural("studio.edit.format.minutes", EditMetadata.ShortMaxSeconds / 60);
        box.Children.Add(Title(_l["studio.edit.format.label"]));
        box.Children.Add(Muted(EditText.Of("studio.edit.format.help", minutes).Show(_l)));
        var values = new[] { "auto", "short", "video" };
        box.Children.Add(Radios("format", new (string, string?)[]
        {
            (_l["studio.edit.format.auto"], EditText.Of("studio.edit.format.autoHint", minutes).Show(_l)),
            (_l["studio.edit.format.short"], _l["studio.edit.format.shortHint"]),
            (_l["studio.edit.format.video"], _l["studio.edit.format.videoHint"]),
        }, Array.IndexOf(values, _vm.Format), i => _vm.Format = values[i]));
    }

    // ---- Schedule ------------------------------------------------------------------------------------------------------

    private void Schedule(StackPanel box)
    {
        if (_vm.Held) return;
        var s = _vm.Schedule;
        box.Children.Add(Title(_l["studio.edit.schedule.title"]));
        if (s.ShowPublicNote)
        {
            var card = Stack();
            card.Children.Add(Line(_l["studio.edit.schedule.alreadyPublic"]));
            card.Children.Add(Muted(_l["studio.edit.schedule.alreadyPublicHelp"]));
            box.Children.Add(Card(card));
            box.Children.Add(Note(s.Note));
            return;
        }

        if (s.StatusKey is { } status) box.Children.Add(Line(_l.Join(_l[status], s.At is { } when ? _l.DateTime(when) : null)));
        if (!s.Locked)
        {
            var pick = new SchedulePick(_l, s.At ?? SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
            var picker = new SchedulePicker(_l, pick, () => s.At = pick.Value);
            box.Children.Add(Line(_l["studio.edit.schedule.date"]));
            box.Children.Add(picker.Root);
            box.Children.Add(Muted(_l.Join(_l["studio.edit.schedule.timezone"], s.TimeZone)));
            var notify = new CheckBox { Content = _l["studio.edit.schedule.notify"], IsChecked = s.NotifyOnPublish };
            notify.Click += (_, _) => s.NotifyOnPublish = notify.IsChecked == true;
            box.Children.Add(notify);
            var actions = Ui.Row();
            var submit = Ui.Button(_l[s.IsScheduled ? "studio.edit.schedule.update" : "studio.edit.schedule.schedule"], () =>
            {
                s.At ??= pick.Value;
                Ui.Observe(s.ScheduleAsync(), "ScheduleAsync");
            }, accent: true);
            submit.IsEnabled = !s.Busy;
            actions.Children.Add(submit);
            if (s.CanPublishNow)
            {
                var now = Ui.Button(_l["studio.edit.schedule.publishNow"], () => s.PublishNowAsync());
                now.IsEnabled = !s.Busy;
                actions.Children.Add(now);
            }

            if (s.CanCancel)
            {
                var cancel = Ui.Button(_l["studio.edit.schedule.cancel"], () => s.CancelAsync());
                cancel.IsEnabled = !s.Busy;
                actions.Children.Add(cancel);
            }

            box.Children.Add(actions);
        }

        box.Children.Add(Note(s.Note));
    }

    // ---- Captions ------------------------------------------------------------------------------------------------------

    private string LanguageName(string code) => EditLanguages.Known(code) ? _l[EditLanguages.NameKey(code)] : code;

    private void Subtitles(StackPanel box)
    {
        var s = _vm.Subtitles;
        box.Children.Add(Title(_l["studio.edit.subtitles.title"]));
        box.Children.Add(Muted(_l["studio.edit.subtitles.description"]));
        if (s.Tracks.Count == 0 && !s.Loading)
        {
            box.Children.Add(Line(_l["studio.edit.subtitles.none"]));
            box.Children.Add(Muted(_l["studio.edit.subtitles.noneHint"]));
        }

        foreach (var pending in s.Pending) box.Children.Add(PendingImport(s, pending));

        foreach (var track in s.Tracks)
        {
            var row = Ui.Row();
            var name = TrackLanguage(track);
            var origin = _l[SubtitlesViewModel.OriginKey(track)];
            // A language can have two tracks: the buttons say which one they act on
            var which = _l.Join(name, origin);
            var info = Line(_l.Join(name, origin, _l[StatusKey(track.Status)], _l.Bytes(track.FileSize), track.IsDefault ? _l["studio.edit.subtitles.default"] : null));
            info.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(info);
            if (track.Status == SubtitleStatus.Active && !track.IsDefault)
            {
                var makeDefault = Flat(_l["studio.edit.subtitles.setDefault"], () => Ui.Observe(s.SetDefaultAsync(track), "SetDefaultAsync"), _l.Join(_l["studio.edit.subtitles.setDefault"], which));
                makeDefault.IsEnabled = s.Busy == null;
                row.Children.Add(makeDefault);
            }

            var delete = Flat(_l["studio.edit.subtitles.delete"], () => Ui.Observe(s.DeleteAsync(track), "DeleteAsync"), _l.Join(_l["studio.edit.subtitles.delete"], which));
            delete.IsEnabled = s.Busy == null;
            row.Children.Add(delete);
            // Translate once a language, on its first track
            if (s.Translate.On && track.Status == SubtitleStatus.Active && s.Translate.Sources.Any(d => d.Language == track.Language)
                && s.Tracks.First(t => t.Language == track.Language) == track)
                row.Children.Add(Flat(_l["studio.edit.translateCaptions.action"], () => s.Translate.Open(track.Language)));
            box.Children.Add(row);
            if (s.BothHint(track) is { } hint) box.Children.Add(Text(hint));
        }

        if (s.Translate.On)
        {
            foreach (var draft in s.Translate.Sources.Where(d => s.Tracks.All(t => t.Language != d.Language)))
            {
                var row = Ui.Row();
                var label = Line(LanguageName(draft.Language));
                label.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(label);
                row.Children.Add(Flat(_l["studio.edit.translateCaptions.action"], () => s.Translate.Open(draft.Language)));
                box.Children.Add(row);
            }

            TranslateCaptions(box, s.Translate);
        }

        if (s.CanAdd)
        {
            var add = Ui.Button(_l["studio.edit.subtitles.add"], () => UploadSubtitleAsync());
            add.IsEnabled = s.Busy == null;
            box.Children.Add(add);
            box.Children.Add(Muted(_l["studio.edit.subtitles.supportedFormats"]));
            box.Children.Add(Muted(_l["studio.edit.subtitles.formatNames"]));
        }

        box.Children.Add(Note(s.Note));
    }

    /// <summary>The track's language in the page's language; a tag the editor does not know as the creator named it.</summary>
    private string TrackLanguage(SubtitleTrackInfo track) =>
        EditLanguages.Known(track.Language) ? LanguageName(track.Language)
        : track.Source == SubtitleSource.Creator && track.Label.Length > 0 ? track.Label : track.Language;

    /// <summary>An imported file that differs from the creator's own captions: use it instead, or keep theirs.</summary>
    private FrameworkElement PendingImport(SubtitlesViewModel s, PendingSubtitleInfo pending)
    {
        var language = LanguageName(pending.Language);
        var card = Stack();
        card.Children.Add(Line(_l.Format("studio.edit.subtitles.pending.title", language)));
        card.Children.Add(Muted(_l["studio.edit.subtitles.pending.body"]));
        card.Children.Add(Muted(_l.Join(
            pending.AddedAt is { } at ? _l.Format("studio.edit.subtitles.pending.imported", _l.Date(at)) : null,
            SubtitlesViewModel.PendingLines(pending).Show(_l))));
        var actions = Ui.Row();
        var use = Ui.Button(_l["studio.edit.subtitles.pending.use"], () => s.DecideAsync(pending, use: true));
        var keep = Flat(_l["studio.edit.subtitles.pending.keep"], () => Ui.Observe(s.DecideAsync(pending, use: false), "DecideAsync"));
        use.IsEnabled = s.Busy == null;
        keep.IsEnabled = s.Busy == null;
        actions.Children.Add(use);
        actions.Children.Add(keep);
        card.Children.Add(actions);
        return Card(card);
    }

    private static string StatusKey(SubtitleStatus status) => status switch
    {
        SubtitleStatus.Processing => "studio.edit.subtitles.statusProcessing",
        SubtitleStatus.Failed => "studio.edit.subtitles.statusFailed",
        _ => "studio.edit.subtitles.statusActive",
    };

    private async Task UploadSubtitleAsync()
    {
        var s = _vm.Subtitles;
        var languages = s.AvailableLanguages.ToList();
        var form = new StackPanel { Spacing = 10, MinWidth = 380 };
        var language = new ComboBox { Header = _l["studio.edit.subtitles.language"], ItemsSource = languages.Select(LanguageName).Prepend(_l["studio.edit.subtitles.chooseLanguage"]).ToList(), SelectedIndex = 0, MinWidth = 260 };
        form.Children.Add(language);
        var custom = new TextBox { Header = _l["studio.edit.subtitles.languageTag"], PlaceholderText = _l["studio.edit.subtitles.languageTagExample"], MaxLength = 35 };
        form.Children.Add(custom);
        (string Name, byte[] Bytes)? file = null;
        var fileLabel = Muted("");
        form.Children.Add(Line(_l["studio.edit.subtitles.file"]));
        form.Children.Add(Ui.Button(_l["studio.edit.subtitles.selectFile"], async () =>
        {
            file = await PickFileAsync(".srt", ".vtt", ".sbv");
            fileLabel.Text = file?.Name ?? "";
        }));
        form.Children.Add(fileLabel);
        form.Children.Add(Muted(_l["studio.edit.subtitles.supportedFormats"]));
        form.Children.Add(Muted(_l["studio.edit.subtitles.formatNames"]));
        var isDefault = new CheckBox { Content = _l["studio.edit.subtitles.setAsDefault"] };
        form.Children.Add(isDefault);
        if (!await FormAsync(_l["studio.edit.subtitles.upload"], form, _l["studio.edit.subtitles.upload"])) return;
        var problem = await s.UploadAsync(!string.IsNullOrWhiteSpace(custom.Text) ? custom.Text : language.SelectedIndex <= 0 ? null : languages[language.SelectedIndex - 1], isDefault.IsChecked == true, file?.Name, file?.Bytes);
        if (problem != null) s.Note = new EditNote(problem, true);
    }

    private void TranslateCaptions(StackPanel box, CaptionTranslateViewModel t)
    {
        foreach (var source in t.Sources.Select(d => d.Language).Distinct())
        {
            foreach (var job in t.VisibleJobs(source))
            {
                var name = LanguageName(job.Language);
                if (job.Status == CaptionJobStatus.Failed)
                {
                    box.Children.Add(Danger(_l.Format("studio.edit.translateCaptions.chip", name, _l[CaptionTranslateViewModel.FailedKey(job)])));
                    if (job.MinutesReserved > 0 && !job.Waived) box.Children.Add(Muted(_l.Plural("studio.edit.translateCaptions.refunded", (long)job.MinutesReserved)));
                    continue;
                }

                var row = Ui.Row();
                var chip = Line(_l.Format("studio.edit.translateCaptions.chip", name, CaptionTranslateViewModel.StepText(job).Show(_l)));
                chip.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(chip);
                var cancel = Flat(_l["studio.edit.translateCaptions.cancelJob"], () => Ui.Observe(t.CancelJobAsync(job), "CancelJobAsync"));
                cancel.IsEnabled = !t.Busy && job.Status != CaptionJobStatus.Postprocessing;
                row.Children.Add(cancel);
                box.Children.Add(row);
            }
        }

        if (t.SourceLanguage is not { } from)
        {
            box.Children.Add(Note(t.Note));
            return;
        }

        var card = Stack();
        card.Children.Add(Title(_l["studio.edit.translateCaptions.title"]));
        card.Children.Add(Muted(_l.Format("studio.edit.translateCaptions.body", LanguageName(from))));
        card.Children.Add(Muted(_l["studio.edit.translateCaptions.quranNote"]));
        card.Children.Add(Line(_l["studio.edit.translateCaptions.languagesLabel"]));
        card.Children.Add(Muted(_l.Format("studio.edit.translateCaptions.limit", t.Max)));
        var wrap = Wrap();
        foreach (var code in t.Targets)
        {
            var check = new CheckBox { Content = LanguageName(code), IsChecked = t.Chosen.Contains(code), IsEnabled = !t.Busy && t.CanChoose(code), Margin = new Thickness(0, 0, 12, 0) };
            check.Click += (_, _) => t.Toggle(code, check.IsChecked == true);
            wrap.Children.Add(check);
        }

        card.Children.Add(wrap);
        card.Children.Add(Text(t.CostText));
        card.Children.Add(Note(t.Note));
        var actions = Ui.Row();
        var go = Ui.Button(_l["studio.edit.translateCaptions.confirm"], () => t.StartAsync(), accent: true);
        go.IsEnabled = t.CanTranslate;
        actions.Children.Add(go);
        actions.Children.Add(Flat(_l["studio.edit.translateCaptions.cancel"], t.Close));
        card.Children.Add(actions);
        if (!t.CanStart && t.Minutes != null) card.Children.Add(Danger(_l["studio.edit.translateCaptions.noMinutes"]));
        box.Children.Add(Card(card));
    }

    // ---- Audio tracks --------------------------------------------------------------------------------------------------

    private void Audio(StackPanel box)
    {
        var a = _vm.Audio;
        if (!a.Visible) return;
        box.Children.Add(Title(_l["studio.edit.audio.title"]));
        if (a.Failed)
        {
            box.Children.Add(Line(_l["studio.edit.audio.loadFailed"]));
            return;
        }

        if (a.On) box.Children.Add(Muted(_l["studio.edit.audio.hint"]));
        box.Children.Add(Text(a.Usage));
        if (a.Updating) box.Children.Add(Muted(_l["studio.edit.audio.updating"]));
        foreach (var track in a.View?.Tracks ?? Array.Empty<AudioTrackInfo>())
        {
            var row = Ui.Row();
            var lines = Stack(2);
            lines.Children.Add(Line(_l.Join(AudioTracksViewModel.RowName(track, LanguageName), _l["studio.edit.audio.kinds." + (track.Source == "original" ? "original" : track.Kind)],
                AudioTracksViewModel.StateText(track).Show(_l), track.IsDefault ? _l["studio.edit.audio.isDefault"] : null)));
            if (AudioTracksViewModel.OwnName(track, LanguageName) is { } own) lines.Children.Add(Muted(own));
            if (AudioTracksViewModel.Detail(track) is { } detail) lines.Children.Add(Muted(detail.Show(_l)));
            row.Children.Add(lines);
            var buttons = new List<Button>();
            if (track.State == "ready" && !track.IsDefault) buttons.Add(Flat(_l["studio.edit.audio.makeDefault"], () => Ui.Observe(a.MakeDefaultAsync(track), "MakeDefaultAsync")));
            if (track.State == "failed") buttons.Add(Flat(_l["studio.edit.audio.retry"], () => Ui.Observe(a.RetryAsync(track), "RetryAsync")));
            buttons.Add(Flat(_l["studio.edit.audio.edit"], () => Ui.Observe(EditTrackAsync(track), "EditTrackAsync")));
            if (track.Source != "original") buttons.Add(Flat(_l["studio.edit.audio.delete"], () => Ui.Observe(a.DeleteAsync(track), "DeleteAsync")));
            foreach (var b in buttons)
            {
                b.IsEnabled = a.Busy == null;
                row.Children.Add(b);
            }

            box.Children.Add(row);
        }

        if (a.Empty) box.Children.Add(Muted(_l["studio.edit.audio.empty"]));
        if (a.On)
        {
            var add = Ui.Button(_l["studio.edit.audio.add"], () => AddTrackAsync());
            add.IsEnabled = a.CanAdd;
            box.Children.Add(add);
            box.Children.Add(Text(a.WhyNot));
        }

        box.Children.Add(Note(a.Note));
    }

    private ComboBox LanguagePick(string header, string selected, out List<string> codes)
    {
        var list = codes = EditLanguages.Codes.ToList();
        return new ComboBox { Header = header, ItemsSource = list.Select(LanguageName).ToList(), SelectedIndex = Math.Max(0, list.IndexOf(selected)), MinWidth = 260 };
    }

    private async Task AddTrackAsync()
    {
        var a = _vm.Audio;
        var form = new StackPanel { Spacing = 10, MinWidth = 400 };
        form.Children.Add(Line(_l["studio.edit.audio.form.sourceStream"]));
        var streams = a.Streams.ToList();
        if (streams.Count == 0)
        {
            form.Children.Add(Muted(_l[a.Looking ? "studio.edit.audio.form.looking" : a.View?.Detected != null ? "studio.edit.audio.form.noneFound" : "studio.edit.audio.form.look"]));
            form.Children.Add(Ui.Button(_l["studio.edit.audio.form.look"], () => a.LookAsync()));
            await FormAsync(_l["studio.edit.audio.form.addTitle"], form, null);
            return;
        }

        var stream = new ComboBox
        {
            Header = _l["studio.edit.audio.form.pickStream"],
            ItemsSource = streams.Select(s => AudioTracksViewModel.StreamText(s, LanguageName, _l.Separator).Show(_l)).ToList(),
            SelectedIndex = 0,
            MinWidth = 260,
        };
        form.Children.Add(stream);
        var first = EditLanguages.FromTag(streams[0].Language) ?? a.FirstFreeLanguage;
        var language = LanguagePick(_l["studio.edit.audio.form.language"], first, out var codes);
        form.Children.Add(language);
        var label = new TextBox { Header = _l["studio.edit.audio.form.label"], Text = EditLanguages.NativeName(first), MaxLength = AudioTracksViewModel.MaxLabel };
        form.Children.Add(label);
        form.Children.Add(Muted(_l["studio.edit.audio.form.labelHint"]));
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex >= 0) label.Text = EditLanguages.NativeName(codes[language.SelectedIndex]);
        };
        var kinds = AudioTracksViewModel.ExtraKinds.ToList();
        var kind = new ComboBox { Header = _l["studio.edit.audio.form.kind"], ItemsSource = kinds.Select(k => _l["studio.edit.audio.kinds." + k]).ToList(), SelectedIndex = 0, MinWidth = 260 };
        form.Children.Add(kind);
        var isDefault = new CheckBox { Content = _l["studio.edit.audio.form.makeDefault"] };
        form.Children.Add(isDefault);
        ComboBox? original = null;
        List<string>? originalCodes = null;
        if (!a.HasOriginalRow)
        {
            original = LanguagePick(_l["studio.edit.audio.form.originalLanguage"], _vm.Data?.Language ?? "ar", out var oc);
            originalCodes = oc;
            form.Children.Add(original);
        }

        if (!await FormAsync(_l["studio.edit.audio.form.addTitle"], form, _l["studio.edit.audio.form.submit"])) return;
        var problem = await a.AddAsync(new AudioTrackDraft
        {
            StreamIndex = streams[Math.Max(0, stream.SelectedIndex)].Index,
            Language = codes[Math.Max(0, language.SelectedIndex)],
            Label = label.Text,
            Kind = kinds[Math.Max(0, kind.SelectedIndex)],
            IsDefault = isDefault.IsChecked == true,
            OriginalLanguage = original != null ? originalCodes![Math.Max(0, original.SelectedIndex)] : null,
        });
        if (problem != null) a.Note = new EditNote(problem, true);
    }

    private async Task EditTrackAsync(AudioTrackInfo track)
    {
        var a = _vm.Audio;
        var form = new StackPanel { Spacing = 10, MinWidth = 400 };
        var language = LanguagePick(_l["studio.edit.audio.form.language"], track.Language, out var codes);
        form.Children.Add(language);
        var label = new TextBox { Header = _l["studio.edit.audio.form.label"], Text = track.Label, MaxLength = AudioTracksViewModel.MaxLabel };
        form.Children.Add(label);
        var kinds = AudioTracksViewModel.ExtraKinds.ToList();
        ComboBox? kind = null;
        if (track.Source != "original")
        {
            kind = new ComboBox { Header = _l["studio.edit.audio.form.kind"], ItemsSource = kinds.Select(k => _l["studio.edit.audio.kinds." + k]).ToList(), SelectedIndex = Math.Max(0, kinds.IndexOf(track.Kind)), MinWidth = 260 };
            form.Children.Add(kind);
        }

        if (!await FormAsync(_l["studio.edit.audio.form.editTitle"], form, _l["studio.edit.audio.save"])) return;
        var problem = await a.SaveAsync(track, codes[Math.Max(0, language.SelectedIndex)], label.Text, kind != null ? kinds[Math.Max(0, kind.SelectedIndex)] : track.Kind);
        if (problem != null) a.Note = new EditNote(problem, true);
    }

    // ---- Chapters ------------------------------------------------------------------------------------------------------

    private void Chapters(StackPanel box)
    {
        var c = _vm.Chapters;
        box.Children.Add(Title(_l["studio.edit.chapters.title"]));
        box.Children.Add(Muted(_l["studio.edit.chapters.help"]));
        switch (c.Mode)
        {
            case ChapterMode.Manual:
                ChapterEditor(box, c);
                break;
            case ChapterMode.Upload:
                ChapterImport(box, c);
                break;
            default:
            {
                var modes = Ui.Row(12);
                modes.Children.Add(ModeButton("studio.edit.chapters.manual", "studio.edit.chapters.manualHint", c.OpenManual));
                modes.Children.Add(ModeButton("studio.edit.chapters.imported", "studio.edit.chapters.importedHint", c.OpenUpload));
                box.Children.Add(modes);
                if (c.Chapters.Count > 0)
                {
                    var card = Stack();
                    card.Children.Add(Line(EditText.Plural("studio.edit.chapters.detected", c.Chapters.Count).Show(_l)));
                    card.Children.Add(Muted(_l["studio.edit.chapters.clickToEdit"]));
                    foreach (var chapter in c.Chapters) card.Children.Add(Muted(_l.InDigits(ChapterText.Clock(chapter.StartTime)) + "  " + chapter.Title));
                    card.Children.Add(Ui.Button(_l["studio.edit.chapters.edit"], c.OpenManual));
                    box.Children.Add(Card(card));
                }

                box.Children.Add(Note(c.Note));
                break;
            }
        }
    }

    private Button ModeButton(string title, string hint, Action open)
    {
        var inner = Stack(2);
        inner.Children.Add(Line(_l[title]));
        inner.Children.Add(Muted(_l[hint]));
        var button = new Button { Content = inner, HorizontalContentAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => open();
        return button;
    }

    private void ChapterEditor(StackPanel box, ChaptersViewModel c)
    {
        var card = Stack(8);
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Title(_l["studio.edit.chapters.manual"]));
        var add = Ui.Button(_l["studio.edit.chapters.add"], c.Add);
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        card.Children.Add(head);
        if (c.GlobalError is { } global) card.Children.Add(Danger(_l[global]));
        for (var i = 0; i < c.Draft.Count; i++)
        {
            var index = i;
            var chapter = c.Draft[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var time = new TextBox
            {
                Text = c.Times.TryGetValue(chapter.Id, out var typed) ? typed : ChapterText.Clock(chapter.StartTime),
                IsEnabled = i > 0,
                FlowDirection = FlowDirection.LeftToRight,
                PlaceholderText = _l.InDigits("0:00"),
            };
            AutomationProperties.SetName(time, _l["studio.edit.chapters.timestamp"]);
            time.TextChanged += (_, _) => c.TypeTime(chapter.Id, time.Text);
            time.LostFocus += (_, _) =>
            {
                if (time.Text != ChapterText.Clock(chapter.StartTime)) c.SetTime(chapter.Id, time.Text);
            };
            row.Children.Add(time);
            var name = new TextBox { Text = chapter.Title, MaxLength = ChapterText.MaxTitle, PlaceholderText = _l["studio.edit.chapters.chapterTitle"] };
            AutomationProperties.SetName(name, _l["studio.edit.chapters.chapterTitle"]);
            name.TextChanged += (_, _) => c.SetTitle(chapter.Id, name.Text);
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var tools = Ui.Row(4);
            tools.Children.Add(Icon("", _l["studio.edit.chapters.moveUp"], i > 0, () => c.Move(index, true)));
            tools.Children.Add(Icon("", _l["studio.edit.chapters.moveDown"], i < c.Draft.Count - 1, () => c.Move(index, false)));
            tools.Children.Add(Icon("", _l["studio.edit.chapters.delete"], true, () => c.Remove(chapter.Id)));
            Grid.SetColumn(tools, 2);
            row.Children.Add(tools);
            card.Children.Add(row);
            card.Children.Add(Muted(_l["studio.edit.chapters.duration"] + ": " + _l.Duration(chapter.EndTime - chapter.StartTime)));
            if (c.Errors.TryGetValue(chapter.Id, out var error)) card.Children.Add(Danger(_l[error]));
        }

        // No Save of its own: the page's Save stores the chapters with the rest
        card.Children.Add(Flat(_l["studio.edit.cancel"], c.Close));
        box.Children.Add(new ContentControl
        {
            Content = Card(card), IsEnabled = !c.Saving, IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
    }

    private static Button Icon(string glyph, string name, bool enabled, Action click)
    {
        var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, IsEnabled = enabled, Padding = new Thickness(8) };
        AutomationProperties.SetName(b, name);
        ToolTipService.SetToolTip(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    private void ChapterImport(StackPanel box, ChaptersViewModel c)
    {
        var card = Stack(8);
        card.Children.Add(Title(_l["studio.edit.chapters.imported"]));
        card.Children.Add(Muted(_l["studio.edit.chapters.example"]));
        if (c.FileName is { } fileName)
        {
            var row = Ui.Row();
            var name = Line(fileName);
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            row.Children.Add(Flat(_l["studio.edit.chapters.removeFile"], c.RemoveFile));
            card.Children.Add(row);
        }
        else
        {
            card.Children.Add(Line(_l["studio.edit.chapters.fileHint"]));
            card.Children.Add(Muted(_l["studio.edit.chapters.fileSupported"]));
            card.Children.Add(Muted(_l["studio.edit.chapters.fileFormatNames"]));
            card.Children.Add(Ui.Button(_l["studio.edit.chapters.selectFile"], () => PickChaptersAsync()));
        }

        if (c.ParseErrors.Count > 0)
        {
            card.Children.Add(Danger(EditText.Plural("studio.edit.chapters.errorsFound", c.ParseErrors.Count).Show(_l)));
            foreach (var e in c.ParseErrors) card.Children.Add(Line(ChaptersViewModel.ErrorText(e).Show(_l)));
        }
        else if (c.Parsed.Count > 0)
        {
            card.Children.Add(Line(EditText.Plural("studio.edit.chapters.detected", c.Parsed.Count).Show(_l)));
            card.Children.Add(Title(_l["studio.edit.chapters.preview"]));
            foreach (var chapter in c.Parsed) card.Children.Add(Muted(_l.InDigits(ChapterText.Clock(chapter.StartTime)) + "  " + chapter.Title));
        }

        var actions = Ui.Row();
        var import = Ui.Button(_l["studio.edit.chapters.parse"], () => c.ImportAsync(), accent: true);
        import.IsEnabled = c.CanImport;
        actions.Children.Add(import);
        actions.Children.Add(Flat(_l["studio.edit.cancel"], c.Close));
        card.Children.Add(actions);
        card.Children.Add(Note(c.Note));
        box.Children.Add(Card(card));
    }

    private async Task PickChaptersAsync()
    {
        if (await PickFileAsync(".txt", ".srt") is { } file) _vm.Chapters.LoadFile(file.Name, file.Bytes);
    }

    // ---- Share kit -----------------------------------------------------------------------------------------------------

    private void ShareKit(StackPanel box)
    {
        var s = _vm.ShareKit;
        if (s.Kit == null && !s.Failed) return;
        box.Children.Add(Title(_l["studio.edit.shareKit.heading"]));
        if (s.Failed)
        {
            box.Children.Add(Line(_l["studio.edit.shareKit.loadFailed"]));
            return;
        }

        if (s.Kit is not { Available: true } kit)
        {
            box.Children.Add(Muted(_l["studio.edit.shareKit.notPublic"]));
            return;
        }

        box.Children.Add(Muted(_l["studio.edit.shareKit.intro"]));
        foreach (var language in new[] { "en", "ar" })
        {
            var card = Stack();
            card.Children.Add(Title(LanguageName(language)));
            card.Children.Add(CopyRow(_l["studio.edit.shareKit.caption"], s.Caption(language), language == "ar"));
            card.Children.Add(CopyRow(_l["studio.edit.shareKit.link"], s.Link(language), false));
            box.Children.Add(Card(card));
        }

        if (kit.ThumbnailUrl is { Length: > 0 } thumb)
        {
            box.Children.Add(Line(_l["studio.edit.shareKit.thumbnail"]));
            box.Children.Add(Still(thumb, 240, 135));
        }
    }

    private FrameworkElement CopyRow(string label, string text, bool rtl)
    {
        var box = Stack(4);
        box.Children.Add(Muted(label));
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var value = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        row.Children.Add(value);
        Button? copy = null;
        copy = Flat(_l["studio.edit.shareKit.copy"], () =>
        {
            Copy(text);
            copy!.Content = _l["studio.edit.shareKit.copied"];
        }, name: _l["studio.edit.shareKit.copy"] + " " + label);
        Grid.SetColumn(copy, 1);
        row.Children.Add(copy);
        box.Children.Add(row);
        return box;
    }

    // ---- Scenes --------------------------------------------------------------------------------------------------------

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sceneTimer;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sectionTimer;

    /// <summary>
    /// Needs attention: the edit page opened at the section that fixes the reason (web's #video-edit-thumbnail and
    /// #video-edit-subtitles), once the page is built and laid out.
    /// </summary>
    public void ScrollToSection(AlUmmahNow.Studio.Videos.EditSection section)
    {
        if (section == AlUmmahNow.Studio.Videos.EditSection.Top) return;
        var tries = 0;
        _sectionTimer = Root.DispatcherQueue.CreateTimer();
        _sectionTimer.Interval = TimeSpan.FromMilliseconds(100);
        _sectionTimer.IsRepeating = true;
        _sectionTimer.Tick += (_, _) =>
        {
            var target = section == AlUmmahNow.Studio.Videos.EditSection.Captions ? _subtitlesSection : _thumbnailSection;
            if (++tries > 150) _sectionTimer.Stop();
            if (!_built || target is not { ActualHeight: > 0 }) return;
            _sectionTimer.Stop();
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
        };
        _sectionTimer.Start();
    }

    /// <summary>CI: a title's field says that it is over the cap.</summary>
    public bool TitleProblemShown => _titleProblems.Values.Any(p => p.Visibility == Visibility.Visible);

    /// <summary>CI's "edit" scene: change a title, then Back asks whether to discard it (a checked Lantern Glass dialog).</summary>
    public void RunEditScene(bool titleOver = false)
    {
        _sceneTimer = Root.DispatcherQueue.CreateTimer();
        _sceneTimer.Interval = TimeSpan.FromMilliseconds(150);
        _sceneTimer.IsRepeating = true;
        _sceneTimer.Tick += (_, _) =>
        {
            if (!_built || _root() == null) return;
            _sceneTimer.Stop();
#if DEMO_HOOKS
            if (titleOver)
            {
                if (_l.Language == "ar") _vm.TitleAr = AlUmmahNow.Studio.Demo.TitleScenes.Over("ar");
                else _vm.TitleEn = AlUmmahNow.Studio.Demo.TitleScenes.Over("en");
                return;
            }
#endif

            _vm.TitleEn += " ";
            Ui.Observe(BackAsync(), "BackAsync");
        };
        _sceneTimer.Start();
    }
}
