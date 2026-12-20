using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Web Studio's video editor as a page of Videos: a bar with Back and Save that stays at the top, then the titles and
/// descriptions in English and Arabic, thumbnail, tags, category, playlists, visibility, comments, offline downloads,
/// Short or video, schedule, captions, audio tracks, chapters and the share kit. Each section redraws from its view model;
/// the text fields are made once, so typing keeps its place.
/// </summary>
public sealed class VideoEditPage
{
    private readonly Localizer _l;
    private readonly VideoEditViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Gtk.Button _save;
    private readonly Gtk.Button _back;
    private readonly Gtk.Label _unsaved;
    private readonly Gtk.Label _feedback = Ui.Label("");
    private readonly Gtk.Box _body = Ui.Page(18);
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly List<(Gtk.Box Box, Action<Gtk.Box> Render)> _sections = new();
    private readonly Dictionary<string, Gtk.Widget> _texts = new();
    private readonly Dictionary<string, Gtk.Label> _notes = new();
    private readonly Dictionary<string, Gtk.Label> _titleProblems = new();
    private readonly Dictionary<string, Gtk.Button> _translateButtons = new();
    private readonly Gtk.ScrolledWindow _scroll = Gtk.ScrolledWindow.New();
    private Gtk.Box? _subtitles;
    private Gtk.Box? _chapters;
    private Gtk.Widget? _thumbnail;
    private bool _syncing;
    private bool _built;

    /// <summary>Back was pressed and nothing unsaved is in the way, or Save finished: the list comes back.</summary>
    public event EventHandler? Closed;

    /// <summary>"Edit video timeline": opens this video in the server timeline editor (web <c>StudioVideoEditor.tsx</c>).</summary>
    public Action<StudioVideo>? OpenTimeline { get; set; }

    public VideoEditPage(Localizer l, VideoEditViewModel vm, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _window = window;
        vm.Confirm = AskAsync;

        var back = _back = Gtk.Button.New();
        var backRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        backRow.Append(Gtk.Image.NewFromIconName("aun-go-previous-symbolic"));
        backRow.Append(Gtk.Label.New(l["studio.edit.back"]));
        back.SetChild(backRow);
        back.AddCssClass("flat");
        back.OnClicked += (_, _) => _ = BackAsync();
        _save = Ui.Button(l["studio.edit.save"], () => _ = SaveAsync(), "suggested-action");
        _unsaved = Ui.Label(l["studio.edit.unsaved"], dim: true);
        back.SetHalign(Gtk.Align.Start);
        var top = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        top.SetMarginStart(24);
        top.SetMarginEnd(24);
        top.SetMarginTop(8);
        top.SetMarginBottom(8);
        top.Append(back);

        // The page's one Save ends it, always on screen, with what is unsaved and how it went beside it
        var said = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        said.Append(_unsaved);
        said.Append(_feedback);
        var save = Ui.PageSave(_save, said);
        save.SetMarginStart(24);
        save.SetMarginEnd(24);
        save.SetMarginTop(8);
        save.SetMarginBottom(8);
        var end = Adw.Clamp.New();
        end.SetMaximumSize(980);
        end.SetChild(save);

        var scroll = _scroll;
        scroll.SetVexpand(true);
        _body.SetMarginStart(24);
        _body.SetMarginEnd(24);
        var clamp = Adw.Clamp.New();
        clamp.SetMaximumSize(980);
        clamp.SetChild(_body);
        scroll.SetChild(clamp);

        var view = Adw.ToolbarView.New();
        view.AddTopBar(top);
        view.SetContent(scroll);
        view.AddBottomBar(end);
        Root = view;

        _body.Append(_status);
        Ui.Status(_status, l["studio.edit.loading"]);
        vm.PropertyChanged += OnChanged;
        vm.ChaptersRefused += (_, _) => ShowChapters();
        RenderBar();
    }

    public Gtk.Widget Root { get; }

    private Task<bool> AskAsync(ConfirmRequest request) =>
        Confirm.AskAsync(_window, request.Title.Show(_l), request.Body.Show(_l), _l[request.ConfirmKey], _l[request.CancelKey], request.Destructive);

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

        if (_built && e.PropertyName != null && _redrawOn.Contains(e.PropertyName)) RedrawAll();
    }

    private void RenderBar()
    {
        _save.SetSensitive(_vm.CanSave);
        // Leaving mid-save would drop its answer (and the guard would ask about changes being saved)
        _back.SetSensitive(!_vm.IsSaving);
        _save.SetLabel(_vm.IsSaving ? _l["studio.edit.saving"] : _l["studio.edit.save"]);
        _unsaved.SetVisible(_vm.HasChanges);
        Ui.Status(_feedback, _vm.Feedback?.Text.Show(_l));
        if (_vm.Feedback is { Error: true }) _feedback.AddCssClass("error");
        else _feedback.RemoveCssClass("error");
    }

    private void Redraw(Gtk.Box box, Action<Gtk.Box> render)
    {
        Ui.Clear(box);
        render(box);
    }

    private readonly HashSet<string> _redrawOn = new()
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

    private string? _pending;

    private void RedrawAll()
    {
        // Several properties change together (a load, a save): one redraw on the next turn of the loop.
        if (_pending != null) return;
        _pending = "";
        GLib.Functions.IdleAdd(0, () =>
        {
            _pending = null;
            foreach (var (box, render) in _sections.ToList()) Redraw(box, render);
            return false;
        });
    }

    // ---- Building ------------------------------------------------------------------------------------------------------

    private void Build()
    {
        _built = true;
        Ui.Status(_status, null);
        _body.Append(Heading(_l["studio.edit.heading"]));
        if (OpenTimeline != null && _vm.Data is { } data && !data.IsLive && (string.IsNullOrEmpty(data.UploadStatus) || data.UploadStatus == "ready"))
        {
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.Append(Ui.Button(_l["studio.editor.server.openFromEdit"], () => _ = OpenTimelineAsync()));
            _body.Append(actions);
        }

        _body.Append(Main(Processing));
        _body.Append(Titles());
        _body.Append(_thumbnail = Main(Thumbnail));
        _body.Append(TagsSection());
        _body.Append(Main(Category));
        _body.Append(Main(Playlists));
        _body.Append(Main(Visibility));
        _body.Append(Main(Comments));
        _body.Append(Main(Downloads));
        _body.Append(Main(Format));
        _body.Append(Sub(Schedule, _vm.Schedule));
        _body.Append(_subtitles = Sub(Subtitles, _vm.Subtitles, _vm.Subtitles.Translate));
        _body.Append(Sub(Audio, _vm.Audio));
        _body.Append(_chapters = Sub(Chapters, _vm.Chapters));
        _body.Append(Sub(ShareKit, _vm.ShareKit));
        RenderBar();
    }

    /// <summary>Save stopped at the chapters: what is wrong with them, scrolled into view.</summary>
    private void ShowChapters() => GLib.Functions.TimeoutAdd(0, 100, () =>
    {
        // Once the section is drawn again with its errors
        if (_chapters != null && _scroll.GetVadjustment() is { } v && _chapters.TranslateCoordinates(_body, 0, 0, out _, out var y)) v.SetValue(Math.Min(y - 12, v.GetUpper() - v.GetPageSize()));
        return false;
    });

    /// <summary>A section drawn from the editor's own fields (redrawn with them).</summary>
    private Gtk.Box Main(Action<Gtk.Box> render)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        _sections.Add((box, render));
        render(box);
        return box;
    }

    /// <summary>A section drawn from its own view models (redrawn when they change).</summary>
    private Gtk.Box Sub(Action<Gtk.Box> render, params INotifyPropertyChanged[] sources)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        render(box);
        var pending = false;
        foreach (var source in sources)
        {
            source.PropertyChanged += (_, _) =>
            {
                if (pending) return;
                pending = true;
                GLib.Functions.IdleAdd(0, () =>
                {
                    pending = false;
                    Redraw(box, render);
                    return false;
                });
            };
        }

        return box;
    }

    private static Gtk.Label Heading(string text)
    {
        var label = Ui.Label(text);
        label.AddCssClass("title-2");
        return label;
    }

    private static Gtk.Label Title(string text)
    {
        var label = Ui.Heading(text);
        label.SetWrap(true);
        return label;
    }

    private Gtk.Label Note(EditNote? note)
    {
        var label = Ui.Label(note?.Text.Show(_l) ?? "");
        label.SetVisible(note != null);
        if (note is { Error: true }) label.AddCssClass("error");
        return label;
    }

    private Gtk.Label Text(EditText? text, bool dim = true)
    {
        var label = Ui.Label(text?.Show(_l) ?? "", dim);
        label.SetVisible(text != null);
        return label;
    }

    private static Gtk.FlowBox Flow()
    {
        var flow = Gtk.FlowBox.New();
        flow.SetSelectionMode(Gtk.SelectionMode.None);
        flow.SetColumnSpacing(6);
        flow.SetRowSpacing(6);
        flow.SetMaxChildrenPerLine(12);
        flow.SetHomogeneous(false);
        return flow;
    }

    /// <summary>Radio buttons: one choice of several, each with an optional line under it.</summary>
    private static Gtk.Box Radios(IReadOnlyList<(string Label, string? Help)> options, int selected, Action<int> chosen)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        Gtk.CheckButton? first = null;
        for (var i = 0; i < options.Count; i++)
        {
            var index = i;
            var radio = Gtk.CheckButton.NewWithLabel(options[i].Label);
            if (first == null) first = radio;
            else radio.SetGroup(first);
            radio.SetActive(i == selected);
            radio.OnToggled += (_, _) =>
            {
                if (radio.GetActive() && index != selected) chosen(index);
            };
            box.Append(radio);
            if (options[i].Help is { } help)
            {
                var line = Ui.Label(help, dim: true);
                line.SetMarginStart(28);
                box.Append(line);
            }
        }

        return box;
    }

    private static string TextOf(Gtk.TextView view)
    {
        var buffer = view.GetBuffer();
        buffer.GetBounds(out var s, out var e);
        return buffer.GetText(s, e, false);
    }

    private async Task<(string Name, byte[] Bytes)?> PickFileAsync(string title)
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(title);
            var file = await dialog.OpenAsync(_window);
            if (file?.GetPath() is not { } path) return null;
            return (Path.GetFileName(path), await File.ReadAllBytesAsync(path));
        }
        catch (Exception ex) when (ex is GLib.GException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Copy(string text) => Gdk.Display.GetDefault()?.GetClipboard().SetText(text);

    // ---- Processing ----------------------------------------------------------------------------------------------------

    private void Processing(Gtk.Box box)
    {
        if (!_vm.ShowProcessing && !_vm.ShowFailed && _vm.ProcessingNotice.Count == 0) return;
        var card = Ui.Card();
        if (_vm.ShowProcessing) card.Append(Ui.Label(_l[_vm.ProcessingKey]));
        if (_vm.ShowFailed)
        {
            card.Append(Title(_l["studio.videos.reprocess.heading"]));
            card.Append(Ui.Label(_l[_vm.FailureKey]));
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            if (_vm.CanProcessAgain)
            {
                var again = Ui.Button(_vm.Reprocessing ? _l["studio.videos.reprocess.queueing"] : _l["studio.videos.reprocess.processAgain"], () => _ = _vm.ProcessAgainAsync());
                again.SetSensitive(!_vm.Reprocessing);
                actions.Append(again);
            }

            if (_vm.CanUploadAgain) actions.Append(Ui.Button(_l["studio.videos.actions.retryUpload"], _vm.UploadAgain));
            card.Append(actions);
        }

        foreach (var line in _vm.ProcessingNotice) card.Append(Ui.Label(line.Show(_l)));
        box.Append(card);
    }

    // ---- Titles and descriptions ---------------------------------------------------------------------------------------

    private Gtk.Box Titles()
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        box.Append(Main(Suggestion));
        box.Append(Title(_l["studio.edit.titles"]));
        box.Append(Pair("title"));
        box.Append(Title(_l["studio.edit.descriptions"]));
        box.Append(Pair("description"));
        return box;
    }

    /// <summary>English and Arabic side by side, each with "Translate from …" when inline translation is on.</summary>
    private Gtk.Widget Pair(string field)
    {
        var grid = Gtk.Grid.New();
        grid.SetColumnSpacing(16);
        grid.SetRowSpacing(4);
        grid.SetColumnHomogeneous(true);
        var column = 0;
        foreach (var language in new[] { "en", "ar" })
        {
            var key = VideoEditViewModel.NoteKey(field, language);
            var cell = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            Gtk.Widget input;
            if (field == "title")
            {
                var entry = Gtk.Entry.New();
                entry.SetText(_vm.TextOf(field, language));
                entry.SetPlaceholderText(_l[language == "en" ? "studio.edit.enterTitleEnglish" : "studio.edit.enterTitleArabic"]);
                entry.OnChanged += (_, _) =>
                {
                    if (_syncing) return;
                    if (language == "en") _vm.TitleEn = entry.GetText();
                    else _vm.TitleAr = entry.GetText();
                };
                Ui.SetTextDirection(entry, language == "ar");
                input = entry;
            }
            else
            {
                var view = Gtk.TextView.New();
                view.SetWrapMode(Gtk.WrapMode.WordChar);
                view.SetSizeRequest(-1, 120);
                view.SetAcceptsTab(false);
                view.GetBuffer().SetText(_vm.TextOf(field, language), -1);
                view.GetBuffer().OnChanged += (_, _) =>
                {
                    if (_syncing) return;
                    if (language == "en") _vm.DescriptionEn = TextOf(view);
                    else _vm.DescriptionAr = TextOf(view);
                };
                Ui.SetTextDirection(view, language == "ar");
                var frame = Gtk.Frame.New(null);
                frame.SetChild(view);
                input = frame;
                _texts[key] = view;
            }

            if (field == "title") _texts[key] = input;
            cell.Append(Ui.LabelledAbove(_l[VideoEditViewModel.LabelKey(field, language)], input));
            if (field == "title")
            {
                var suggested = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                cell.Append(_titleProblems[language] = Ui.TitleProblem(_l, _vm.TextOf(field, language)));
                _sections.Add((suggested, b => SuggestedLine(b, language)));
                SuggestedLine(suggested, language);
                cell.Append(suggested);
            }

            if (_vm.InlineTranslateOn)
            {
                var translate = Ui.Button(_l[language == "ar" ? "studio.bulk.translateFromEnglish" : "studio.bulk.translateFromArabic"], () => _ = _vm.TranslateAsync(field, language), "flat");
                translate.SetHalign(Gtk.Align.Start);
                _translateButtons[key] = translate;
                cell.Append(translate);
            }

            var note = Ui.Label("");
            note.SetVisible(false);
            _notes[key] = note;
            cell.Append(note);
            grid.Attach(cell, column++, 0, 1, 1);
        }

        RenderTranslate();
        return grid;
    }

    private void SuggestedLine(Gtk.Box box, string language)
    {
        if (!_vm.ShowSuggestion || _vm.SuggestionPair is not { } pair) return;
        var text = language == "en" ? pair.En : pair.Ar;
        if (string.IsNullOrWhiteSpace(text)) return;
        box.Append(Ui.Label(_l["studio.edit.suggestion.suggested"], dim: true));
        var line = Ui.Label(text!);
        Ui.SetTextDirection(line, language == "ar");
        box.Append(line);
    }

    private void RenderTranslate()
    {
        foreach (var (key, button) in _translateButtons)
        {
            button.SetSensitive(_vm.Translating == null);
            button.SetLabel(_vm.Translating == key ? _l["studio.edit.translate.working"]
                : _l[key.EndsWith("-ar", StringComparison.Ordinal) ? "studio.bulk.translateFromEnglish" : "studio.bulk.translateFromArabic"]);
        }

        foreach (var (key, label) in _notes)
        {
            var note = _vm.TranslateNotes.TryGetValue(key, out var n) ? n : null;
            Ui.Status(label, note?.Text.Show(_l));
            if (note is { Error: true }) label.AddCssClass("error");
            else label.RemoveCssClass("error");
        }
    }

    /// <summary>A translation or an accepted suggestion changed a field: its text follows, without echoing back.</summary>
    private void SyncTexts()
    {
        foreach (var (language, label) in _titleProblems) Ui.Status(label, VideoTitleText.Problem(_l, _vm.TextOf("title", language)));
        _syncing = true;
        try
        {
            foreach (var (key, widget) in _texts)
            {
                var parts = key.Split('-');
                var value = _vm.TextOf(parts[0], parts[1]);
                if (widget is Gtk.Entry entry && entry.GetText() != value) entry.SetText(value);
                if (widget is Gtk.TextView view && TextOf(view) != value) view.GetBuffer().SetText(value, -1);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void Suggestion(Gtk.Box box)
    {
        if (!_vm.ShowSuggestion) return;
        var card = Ui.Card();
        if (_vm.SuggestionReady != true)
        {
            card.Append(Ui.Label(_l["studio.edit.suggestion.waiting"], dim: true));
        }
        else
        {
            card.Append(Title(_l[_vm.SuggestionPair is { IsEmpty: false } ? "studio.edit.suggestion.ready" : "studio.edit.suggestion.suggested"]));
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            if (_vm.SuggestionPair is not { IsEmpty: false })
            {
                var suggest = Ui.Button(_l[_vm.SuggestionBusy ? "studio.edit.suggestion.loading" : "studio.edit.suggestion.suggest"], () => _ = _vm.SuggestTitleAsync());
                suggest.SetSensitive(!_vm.SuggestionBusy);
                actions.Append(suggest);
            }
            else
            {
                var accept = Ui.Button(_l["studio.edit.suggestion.accept"], _vm.AcceptSuggestion, "suggested-action");
                accept.SetSensitive(!_vm.SuggestionBusy);
                actions.Append(accept);
            }

            var dismiss = Ui.Button(_l["studio.edit.suggestion.dismiss"], () => _ = _vm.DismissSuggestionAsync(), "flat");
            dismiss.SetSensitive(!_vm.SuggestionBusy);
            actions.Append(dismiss);
            card.Append(actions);
        }

        card.Append(Text(_vm.SuggestionNote, dim: false));
        box.Append(card);
    }

    // ---- Thumbnail -----------------------------------------------------------------------------------------------------

    private void Thumbnail(Gtk.Box box)
    {
        box.Append(Title(_l["studio.edit.thumbnail.title"]));
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        var current = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        current.Append(Ui.Thumbnail(_vm.ThumbnailUrl, 240, 135));
        current.Append(Ui.Label(_vm.ThumbnailSelection.Show(_l), dim: true));
        row.Append(current);
        var side = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var upload = Ui.Button(_vm.ThumbnailUploading ? _l["studio.edit.loading"] : _l["studio.edit.thumbnail.upload"], () => _ = UploadThumbnailAsync());
        upload.SetSensitive(!_vm.ThumbnailUploading);
        upload.SetHalign(Gtk.Align.Start);
        side.Append(upload);
        side.Append(Ui.Label(_l["studio.edit.thumbnail.requirements"], dim: true));
        side.Append(Ui.Label(_l["studio.edit.thumbnail.formatNames"], dim: true));
        if (_vm.ThumbnailErrorKey is { } error)
        {
            var line = Ui.Label(_l[error]);
            line.AddCssClass("error");
            side.Append(line);
        }

        row.Append(side);
        box.Append(row);

        box.Append(Ui.Label(_l["studio.edit.thumbnail.autoGenerated"]));
        if (_vm.ThumbnailChoices.Count == 0)
        {
            box.Append(Ui.Label(_l[_vm.ThumbnailChoicesPending ? "studio.edit.thumbnail.choicesProcessing" : "studio.edit.thumbnail.choicesUnavailable"], dim: true));
            return;
        }

        var flow = Flow();
        for (var i = 0; i < _vm.ThumbnailChoices.Count; i++)
        {
            var url = _vm.ThumbnailChoices[i];
            var choice = Gtk.ToggleButton.New();
            choice.SetChild(Ui.Thumbnail(url, 128, 72));
            choice.SetActive(_vm.IsChoiceSelected(url, i));
            Ui.Say(choice, _l.Format("studio.edit.thumbnail.choiceNumber", i + 1));
            choice.OnClicked += (_, _) => _vm.SelectThumbnail(url);
            flow.Append(choice);
        }

        box.Append(flow);
    }

    private async Task UploadThumbnailAsync()
    {
        if (await PickFileAsync(_l["studio.edit.thumbnail.upload"]) is { } file) await _vm.UploadThumbnailAsync(file.Name, file.Bytes);
    }

    /// <summary>A language's name, or its code when it is not one the editor names (a track from elsewhere).</summary>
    private string LanguageName(string code) => EditLanguages.Known(code) ? _l[EditLanguages.NameKey(code)] : code;

    // ---- Tags ----------------------------------------------------------------------------------------------------------

    private Gtk.Entry? _tagEntry;
    private Gtk.FlowBox? _tagSuggestions;

    /// <summary>
    /// The tag field and its suggestions are made once and kept: a redraw (a suggestion arriving, a save) only redraws
    /// the chips, so the field never loses its focus or what is being typed.
    /// </summary>
    private Gtk.Box TagsSection()
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        box.Append(Title(_l["studio.edit.tags.label"]));
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var entry = _tagEntry = Gtk.Entry.New();
        entry.SetPlaceholderText(_l["studio.edit.tags.enter"]);
        entry.SetHexpand(true);
        Ui.Say(entry, _l["studio.edit.tags.enter"]);
        _tagSuggestions = Flow();
        entry.OnChanged += (_, _) => RenderTagSuggestions();
        entry.OnActivate += (_, _) =>
        {
            _vm.AddTag(entry.GetText());
            entry.SetText("");
        };
        row.Append(entry);
        row.Append(Ui.Button(_l["studio.edit.tags.add"], () =>
        {
            _vm.AddTag(entry.GetText());
            entry.SetText("");
        }));
        box.Append(row);
        box.Append(_tagSuggestions);
        box.Append(Main(TagChips));
        return box;
    }

    private void TagChips(Gtk.Box box)
    {
        RenderTagSuggestions();
        if (_vm.Tags.Count == 0) return;
        var chips = Flow();
        foreach (var tag in _vm.Tags)
        {
            var chip = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
            chip.AddCssClass("card");
            var name = Gtk.Label.New(tag);
            name.SetMarginStart(8);
            chip.Append(name);
            var remove = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
            remove.AddCssClass("flat");
            remove.AddCssClass("circular");
            Ui.Say(remove, _l["studio.edit.tags.remove"] + " " + tag);
            remove.OnClicked += (_, _) => _vm.RemoveTag(tag);
            chip.Append(remove);
            chips.Append(chip);
        }

        box.Append(chips);
    }

    /// <summary>The channel's tags that match what is typed, as buttons under the field.</summary>
    private void RenderTagSuggestions()
    {
        if (_tagEntry == null || _tagSuggestions == null) return;
        while (_tagSuggestions.GetChildAtIndex(0) is { } c) _tagSuggestions.Remove(c);
        foreach (var tag in _vm.TagSuggestions(_tagEntry.GetText()))
        {
            var button = Ui.Button(tag, () =>
            {
                _vm.AddTag(tag);
                _tagEntry.SetText("");
            }, "flat");
            _tagSuggestions.Append(button);
        }
    }

    // ---- Category ------------------------------------------------------------------------------------------------------

    private void Category(Gtk.Box box)
    {
        box.Append(Title(_l["studio.edit.category.label"]));
        var choices = _vm.CategoryChoices.ToList();
        var names = choices.Select(c => _l["studio.category." + c]).Prepend(_l["studio.edit.category.select"]).ToArray();
        var drop = Gtk.DropDown.NewFromStrings(names);
        drop.SetSelected((uint)(choices.IndexOf(_vm.Category) + 1));
        drop.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            var i = (int)drop.GetSelected();
            var picked = i <= 0 ? "" : choices[i - 1];
            if (picked != _vm.Category) _vm.PickCategory(picked);
        };
        drop.SetHalign(Gtk.Align.Start);
        Ui.Say(drop, _l["studio.edit.category.label"]);
        box.Append(drop);
        box.Append(Ui.Label(_l["studio.edit.category.help"], dim: true));
        if (_vm.CategorySuggesting) box.Append(Ui.Label(_l["studio.edit.category.suggesting"], dim: true));
        if (_vm.CategoryAiApplied && _vm.Category.Length > 0)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var text = _l["studio.edit.category.suggestedByAi"];
            if (_vm.CategoryConfidence is int confidence) text += " " + _l.Format("studio.edit.category.confidence", confidence);
            row.Append(Ui.Label(text, dim: true));
            row.Append(Ui.Button(_l["studio.edit.category.keep"], _vm.KeepCategory, "flat"));
            box.Append(row);
        }

        if (_vm.CategoryOptions.Count > 0)
        {
            box.Append(Ui.Label(_l["studio.edit.category.notSure"], dim: true));
            var flow = Flow();
            foreach (var option in _vm.CategoryOptions) flow.Append(Ui.Button(_l["studio.category." + option.Category], () => _vm.PickCategory(option.Category)));
            box.Append(flow);
        }
    }

    // ---- Playlists -----------------------------------------------------------------------------------------------------

    private void Playlists(Gtk.Box box)
    {
        box.Append(Title(_l["studio.edit.playlists.title"]));
        foreach (var tick in _vm.Playlists)
        {
            var check = Gtk.CheckButton.NewWithLabel(tick.Playlist.TitleFor(_l.Language));
            check.SetActive(tick.Contains);
            check.SetSensitive(_vm.PlaylistBusy == null);
            check.OnToggled += (_, _) =>
            {
                if (check.GetActive() != tick.Contains) _ = _vm.TogglePlaylistAsync(tick.Playlist.Id);
            };
            box.Append(check);
        }

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var name = Gtk.Entry.New();
        name.SetPlaceholderText(_l["studio.edit.playlists.name"]);
        name.SetHexpand(true);
        Ui.Say(name, _l["studio.edit.playlists.new"]);
        var create = Ui.Button(_l["studio.edit.playlists.create"], () => _ = _vm.CreatePlaylistAsync(name.GetText()));
        create.SetSensitive(_vm.PlaylistBusy == null);
        row.Append(name);
        row.Append(create);
        box.Append(Ui.Label(_l["studio.edit.playlists.new"], dim: true));
        box.Append(row);
        box.Append(Note(_vm.PlaylistNote));
    }

    // ---- Visibility, comments, downloads, format -----------------------------------------------------------------------

    private void Visibility(Gtk.Box box)
    {
        box.Append(Title(_l["studio.edit.visibility.label"]));
        if (_vm.Held)
        {
            var card = Ui.Card();
            card.Append(Title(_l["studio.edit.premiere.title"]));
            if (_vm.PremiereAt is { } at) card.Append(Ui.Label(_l.Format("studio.edit.premiere.waiting", _l.DateTime(at))));
            card.Append(Ui.Label(_l["studio.edit.premiere.held"], dim: true));
            box.Append(card);
            return;
        }

        var values = new[] { EditVisibility.Public, EditVisibility.Unlisted, EditVisibility.Private };
        box.Append(Radios(new (string, string?)[]
        {
            (_l["studio.edit.visibility.public"], _l["studio.edit.visibility.publicHelp"]),
            (_l["studio.edit.visibility.unlisted"], _l["studio.edit.visibility.unlistedHelp"]),
            (_l["studio.edit.visibility.private"], _l["studio.edit.visibility.privateHelp"]),
        }, Array.IndexOf(values, _vm.Visibility), i => _vm.Visibility = values[i]));
    }

    private void Comments(Gtk.Box box)
    {
        box.Append(Title(_l["studio.edit.comments.label"]));
        box.Append(Ui.Label(_l["studio.edit.comments.help"], dim: true));
        var values = new[] { "on", "held", "off" };
        box.Append(Radios(values.Select(v => (_l["studio.edit.comments." + v], (string?)null)).ToList(), Array.IndexOf(values, _vm.CommentSettings), i => _vm.CommentSettings = values[i]));
    }

    private void Downloads(Gtk.Box box)
    {
        if (!_vm.OfflineDownloadsOn) return;
        box.Append(Title(_l["studio.edit.downloads.label"]));
        var check = Gtk.CheckButton.NewWithLabel(_l["studio.edit.downloads.toggle"]);
        check.SetActive(_vm.AllowDownloads);
        check.OnToggled += (_, _) =>
        {
            if (check.GetActive() != _vm.AllowDownloads) _vm.SetAllowDownloads(check.GetActive());
        };
        box.Append(check);
        box.Append(Ui.Label(_l["studio.edit.downloads.help"], dim: true));
    }

    private void Format(Gtk.Box box)
    {
        var minutes = EditText.Plural("studio.edit.format.minutes", EditMetadata.ShortMaxSeconds / 60);
        box.Append(Title(_l["studio.edit.format.label"]));
        box.Append(Ui.Label(EditText.Of("studio.edit.format.help", minutes).Show(_l), dim: true));
        var values = new[] { "auto", "short", "video" };
        box.Append(Radios(new (string, string?)[]
        {
            (_l["studio.edit.format.auto"], EditText.Of("studio.edit.format.autoHint", minutes).Show(_l)),
            (_l["studio.edit.format.short"], _l["studio.edit.format.shortHint"]),
            (_l["studio.edit.format.video"], _l["studio.edit.format.videoHint"]),
        }, Array.IndexOf(values, _vm.Format), i => _vm.Format = values[i]));
    }

    // ---- Schedule ------------------------------------------------------------------------------------------------------

    private void Schedule(Gtk.Box box)
    {
        if (_vm.Held) return;
        var s = _vm.Schedule;
        box.Append(Title(_l["studio.edit.schedule.title"]));
        if (s.ShowPublicNote)
        {
            var card = Ui.Card();
            card.Append(Ui.Label(_l["studio.edit.schedule.alreadyPublic"]));
            card.Append(Ui.Label(_l["studio.edit.schedule.alreadyPublicHelp"], dim: true));
            box.Append(card);
            box.Append(Note(s.Note));
            return;
        }

        if (s.StatusKey is { } status)
        {
            var line = _l[status];
            if (s.At is { } when) line += _l.Separator + _l.DateTime(when);
            box.Append(Ui.Label(line));
        }

        if (!s.Locked)
        {
            var pick = new SchedulePick(_l, s.At ?? SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
            var picker = new SchedulePicker(_l, pick, () => s.At = pick.Value);
            box.Append(Ui.LabelledAbove(_l["studio.edit.schedule.date"], picker.Root));
            box.Append(Ui.Label(_l["studio.edit.schedule.timezone"] + _l.Separator + s.TimeZone, dim: true));
            var notify = Gtk.CheckButton.NewWithLabel(_l["studio.edit.schedule.notify"]);
            notify.SetActive(s.NotifyOnPublish);
            notify.OnToggled += (_, _) => s.NotifyOnPublish = notify.GetActive();
            box.Append(notify);
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var submit = Ui.Button(_l[s.IsScheduled ? "studio.edit.schedule.update" : "studio.edit.schedule.schedule"], () =>
            {
                s.At ??= pick.Value;
                _ = s.ScheduleAsync();
            }, "suggested-action");
            submit.SetSensitive(!s.Busy);
            actions.Append(submit);
            if (s.CanPublishNow)
            {
                var now = Ui.Button(_l["studio.edit.schedule.publishNow"], () => _ = s.PublishNowAsync());
                now.SetSensitive(!s.Busy);
                actions.Append(now);
            }

            if (s.CanCancel)
            {
                var cancel = Ui.Button(_l["studio.edit.schedule.cancel"], () => _ = s.CancelAsync(), "destructive-action");
                cancel.SetSensitive(!s.Busy);
                actions.Append(cancel);
            }

            box.Append(actions);
        }

        box.Append(Note(s.Note));
    }

    // ---- Captions ------------------------------------------------------------------------------------------------------

    private void Subtitles(Gtk.Box box)
    {
        var s = _vm.Subtitles;
        box.Append(Title(_l["studio.edit.subtitles.title"]));
        box.Append(Ui.Label(_l["studio.edit.subtitles.description"], dim: true));
        if (s.Tracks.Count == 0 && !s.Loading)
        {
            box.Append(Ui.Label(_l["studio.edit.subtitles.none"]));
            box.Append(Ui.Label(_l["studio.edit.subtitles.noneHint"], dim: true));
        }

        foreach (var pending in s.Pending) box.Append(PendingImport(s, pending));

        foreach (var track in s.Tracks)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var name = TrackLanguage(track);
            var origin = _l[SubtitlesViewModel.OriginKey(track)];
            // A language can have two tracks: the buttons say which one they act on
            var which = _l.Join(name, origin);
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            // Level with the buttons, as the single line was before
            text.SetValign(Gtk.Align.Center);
            text.Append(Ui.Label(_l.Join(name, origin, _l[StatusKey(track.Status)], _l.Bytes(track.FileSize), track.IsDefault ? _l["studio.edit.subtitles.default"] : null)));
            if (s.BothHint(track) is { } hint) text.Append(Text(hint));
            row.Append(text);
            if (track.Status == SubtitleStatus.Active && !track.IsDefault)
            {
                var makeDefault = Ui.Button(_l["studio.edit.subtitles.setDefault"], () => _ = s.SetDefaultAsync(track), "flat");
                makeDefault.SetValign(Gtk.Align.Center);
                makeDefault.SetSensitive(s.Busy == null);
                Ui.SayButton(makeDefault, _l.Join(_l["studio.edit.subtitles.setDefault"], which));
                row.Append(makeDefault);
            }

            var delete = Ui.Button(_l["studio.edit.subtitles.delete"], () => _ = s.DeleteAsync(track), "flat");
            delete.SetValign(Gtk.Align.Center);
            delete.SetSensitive(s.Busy == null);
            Ui.SayButton(delete, _l.Join(_l["studio.edit.subtitles.delete"], which));
            row.Append(delete);
            // Translate once a language, on its first track
            if (s.Translate.On && track.Status == SubtitleStatus.Active && s.Translate.Sources.Any(d => d.Language == track.Language)
                && s.Tracks.First(t => t.Language == track.Language) == track)
            {
                var translate = Ui.Button(_l["studio.edit.translateCaptions.action"], () => s.Translate.Open(track.Language), "flat");
                translate.SetValign(Gtk.Align.Center);
                row.Append(translate);
            }

            box.Append(row);
        }

        if (s.Translate.On)
        {
            // Drafts without a file yet can be translated too (web's drafts panel).
            foreach (var draft in s.Translate.Sources.Where(d => s.Tracks.All(t => t.Language != d.Language)))
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var label = Ui.Label(LanguageName(draft.Language));
                label.SetHexpand(true);
                row.Append(label);
                row.Append(Ui.Button(_l["studio.edit.translateCaptions.action"], () => s.Translate.Open(draft.Language), "flat"));
                box.Append(row);
            }

            TranslateCaptions(box, s.Translate);
        }

        if (s.CanAdd)
        {
            var add = Ui.Button(_l["studio.edit.subtitles.add"], () => _ = UploadSubtitleAsync());
            add.SetHalign(Gtk.Align.Start);
            add.SetSensitive(s.Busy == null);
            box.Append(add);
            box.Append(Ui.Label(_l["studio.edit.subtitles.supportedFormats"], dim: true));
            box.Append(Ui.Label(_l["studio.edit.subtitles.formatNames"], dim: true));
        }

        box.Append(Note(s.Note));
    }

    /// <summary>The track's language in the page's language; a tag the editor does not know as the creator named it.</summary>
    private string TrackLanguage(SubtitleTrackInfo track) =>
        EditLanguages.Known(track.Language) ? LanguageName(track.Language)
        : track.Source == SubtitleSource.Creator && track.Label.Length > 0 ? track.Label : track.Language;

    /// <summary>An imported file that differs from the creator's own captions: use it instead, or keep theirs.</summary>
    private Gtk.Box PendingImport(SubtitlesViewModel s, PendingSubtitleInfo pending)
    {
        var language = EditLanguages.Known(pending.Language) ? LanguageName(pending.Language) : pending.Language;
        var card = Ui.Card(6);
        card.Append(Ui.Label(_l.Format("studio.edit.subtitles.pending.title", language)));
        card.Append(Ui.Label(_l["studio.edit.subtitles.pending.body"], dim: true));
        card.Append(Ui.Label(_l.Join(
            pending.AddedAt is { } at ? _l.Format("studio.edit.subtitles.pending.imported", _l.Date(at)) : null,
            SubtitlesViewModel.PendingLines(pending).Show(_l)), dim: true));
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var use = Ui.Button(_l["studio.edit.subtitles.pending.use"], () => _ = s.DecideAsync(pending, use: true));
        var keep = Ui.Button(_l["studio.edit.subtitles.pending.keep"], () => _ = s.DecideAsync(pending, use: false), "flat");
        use.SetSensitive(s.Busy == null);
        keep.SetSensitive(s.Busy == null);
        actions.Append(use);
        actions.Append(keep);
        card.Append(actions);
        return card;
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
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var language = Gtk.DropDown.NewFromStrings(languages.Select(c => LanguageName(c)).Prepend(_l["studio.edit.subtitles.chooseLanguage"]).ToArray());
        form.Append(Ui.LabelledAbove(_l["studio.edit.subtitles.language"], language));
        var custom = Gtk.Entry.New();
        custom.SetMaxLength(35);
        custom.SetPlaceholderText(_l["studio.edit.subtitles.languageTagExample"]);
        form.Append(Ui.LabelledAbove(_l["studio.edit.subtitles.languageTag"], custom));
        (string Name, byte[] Bytes)? file = null;
        var fileLabel = Ui.Label("", dim: true);
        var pick = Ui.Button(_l["studio.edit.subtitles.selectFile"], async () =>
        {
            file = await PickFileAsync(_l["studio.edit.subtitles.file"]);
            fileLabel.SetText(file?.Name ?? "");
        });
        pick.SetHalign(Gtk.Align.Start);
        form.Append(Ui.LabelledAbove(_l["studio.edit.subtitles.file"], pick));
        form.Append(fileLabel);
        form.Append(Ui.Label(_l["studio.edit.subtitles.supportedFormats"], dim: true));
        form.Append(Ui.Label(_l["studio.edit.subtitles.formatNames"], dim: true));
        var isDefault = Gtk.CheckButton.NewWithLabel(_l["studio.edit.subtitles.setAsDefault"]);
        form.Append(isDefault);
        if (!await FormAsync(_l["studio.edit.subtitles.upload"], form, _l["studio.edit.subtitles.upload"])) return;
        var i = (int)language.GetSelected();
        var problem = await s.UploadAsync(!string.IsNullOrWhiteSpace(custom.GetText()) ? custom.GetText() : i <= 0 ? null : languages[i - 1], isDefault.GetActive(), file?.Name, file?.Bytes);
        if (problem != null) s.Note = new EditNote(problem, true);
    }

    private void TranslateCaptions(Gtk.Box box, CaptionTranslateViewModel t)
    {
        foreach (var source in t.Sources.Select(d => d.Language).Distinct())
        {
            foreach (var job in t.VisibleJobs(source))
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var name = LanguageName(job.Language);
                if (job.Status == CaptionJobStatus.Failed)
                {
                    var failed = Ui.Label(_l.Format("studio.edit.translateCaptions.chip", name, _l[CaptionTranslateViewModel.FailedKey(job)]));
                    failed.AddCssClass("error");
                    row.Append(failed);
                    box.Append(row);
                    if (job.MinutesReserved > 0 && !job.Waived) box.Append(Ui.Label(_l.Format("studio.edit.translateCaptions.refunded", job.MinutesReserved), dim: true));
                    continue;
                }

                var chip = Ui.Label(_l.Format("studio.edit.translateCaptions.chip", name, CaptionTranslateViewModel.StepText(job).Show(_l)));
                chip.SetHexpand(true);
                row.Append(chip);
                var cancel = Ui.Button(_l["studio.edit.translateCaptions.cancelJob"], () => _ = t.CancelJobAsync(job), "flat");
                cancel.SetSensitive(!t.Busy && job.Status != CaptionJobStatus.Postprocessing);
                row.Append(cancel);
                box.Append(row);
            }
        }

        if (t.SourceLanguage is not { } from)
        {
            box.Append(Note(t.Note));
            return;
        }

        var card = Ui.Card();
        card.Append(Title(_l["studio.edit.translateCaptions.title"]));
        card.Append(Ui.Label(_l.Format("studio.edit.translateCaptions.body", LanguageName(from)), dim: true));
        card.Append(Ui.Label(_l["studio.edit.translateCaptions.quranNote"], dim: true));
        card.Append(Ui.Label(_l["studio.edit.translateCaptions.languagesLabel"]));
        card.Append(Ui.Label(_l.Format("studio.edit.translateCaptions.limit", t.Max), dim: true));
        var flow = Flow();
        foreach (var code in t.Targets)
        {
            var check = Gtk.CheckButton.NewWithLabel(LanguageName(code));
            check.SetActive(t.Chosen.Contains(code));
            check.SetSensitive(!t.Busy && t.CanChoose(code));
            check.OnToggled += (_, _) => t.Toggle(code, check.GetActive());
            flow.Append(check);
        }

        card.Append(flow);
        card.Append(Text(t.CostText));
        card.Append(Note(t.Note));
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var go = Ui.Button(_l["studio.edit.translateCaptions.confirm"], () => _ = t.StartAsync(), "suggested-action");
        go.SetSensitive(t.CanTranslate);
        actions.Append(go);
        actions.Append(Ui.Button(_l["studio.edit.translateCaptions.cancel"], t.Close, "flat"));
        card.Append(actions);
        if (!t.CanStart && t.Minutes != null)
        {
            var out_ = Ui.Label(_l["studio.edit.translateCaptions.noMinutes"]);
            out_.AddCssClass("error");
            card.Append(out_);
        }

        box.Append(card);
    }

    // ---- Audio tracks --------------------------------------------------------------------------------------------------

    private void Audio(Gtk.Box box)
    {
        var a = _vm.Audio;
        if (!a.Visible) return;
        box.Append(Title(_l["studio.edit.audio.title"]));
        if (a.Failed)
        {
            box.Append(Ui.Label(_l["studio.edit.audio.loadFailed"]));
            return;
        }

        if (!a.On && a.View is { Tracks.Count: > 0 })
        {
            // Off for the channel with tracks already there: they can still be managed.
        }
        else
        {
            box.Append(Ui.Label(_l["studio.edit.audio.hint"], dim: true));
        }

        box.Append(Text(a.Usage));
        if (a.Updating) box.Append(Ui.Label(_l["studio.edit.audio.updating"], dim: true));
        foreach (var track in a.View?.Tracks ?? Array.Empty<AudioTrackInfo>())
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var lines = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            lines.SetHexpand(true);
            lines.Append(Ui.Label(_l.Join(AudioTracksViewModel.RowName(track, LanguageName), _l["studio.edit.audio.kinds." + (track.Source == "original" ? "original" : track.Kind)],
                AudioTracksViewModel.StateText(track).Show(_l), track.IsDefault ? _l["studio.edit.audio.isDefault"] : null)));
            if (AudioTracksViewModel.OwnName(track, LanguageName) is { } own) lines.Append(Ui.Label(own, dim: true));
            if (AudioTracksViewModel.Detail(track) is { } detail) lines.Append(Ui.Label(detail.Show(_l), dim: true));
            row.Append(lines);
            if (track.State == "ready" && !track.IsDefault) row.Append(Ui.Button(_l["studio.edit.audio.makeDefault"], () => _ = a.MakeDefaultAsync(track), "flat"));
            if (track.State == "failed") row.Append(Ui.Button(_l["studio.edit.audio.retry"], () => _ = a.RetryAsync(track), "flat"));
            row.Append(Ui.Button(_l["studio.edit.audio.edit"], () => _ = EditTrackAsync(track), "flat"));
            if (track.Source != "original") row.Append(Ui.Button(_l["studio.edit.audio.delete"], () => _ = a.DeleteAsync(track), "flat"));
            foreach (var b in EnumerateButtons(row)) b.SetSensitive(a.Busy == null);
            box.Append(row);
        }

        if (a.Empty) box.Append(Ui.Label(_l["studio.edit.audio.empty"], dim: true));
        if (a.On)
        {
            var add = Ui.Button(_l["studio.edit.audio.add"], () => _ = AddTrackAsync());
            add.SetHalign(Gtk.Align.Start);
            add.SetSensitive(a.CanAdd);
            box.Append(add);
            box.Append(Text(a.WhyNot));
        }

        box.Append(Note(a.Note));
    }

    private static IEnumerable<Gtk.Button> EnumerateButtons(Gtk.Box row)
    {
        for (var child = row.GetFirstChild(); child != null; child = child.GetNextSibling())
        {
            if (child is Gtk.Button b) yield return b;
        }
    }

    private Gtk.DropDown LanguagePick(string selected, out List<string> codes)
    {
        codes = EditLanguages.Codes.ToList();
        var drop = Gtk.DropDown.NewFromStrings(codes.Select(c => LanguageName(c)).ToArray());
        drop.SetSelected((uint)Math.Max(0, codes.IndexOf(selected)));
        return drop;
    }

    private async Task AddTrackAsync()
    {
        var a = _vm.Audio;
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        form.Append(Ui.Label(_l["studio.edit.audio.form.sourceStream"]));
        var streams = a.Streams.ToList();
        Gtk.DropDown? streamPick = null;
        if (streams.Count == 0)
        {
            form.Append(Ui.Label(_l[a.Looking ? "studio.edit.audio.form.looking" : a.View?.Detected != null ? "studio.edit.audio.form.noneFound" : "studio.edit.audio.form.look"], dim: true));
            var look = Ui.Button(_l["studio.edit.audio.form.look"], () => _ = a.LookAsync());
            look.SetHalign(Gtk.Align.Start);
            form.Append(look);
            if (!await FormAsync(_l["studio.edit.audio.form.addTitle"], form, _l["studio.edit.cancel"])) return;
            return;
        }

        streamPick = Gtk.DropDown.NewFromStrings(streams.Select(s => AudioTracksViewModel.StreamText(s, c => LanguageName(c), _l.Separator).Show(_l)).ToArray());
        form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.pickStream"], streamPick));
        var first = EditLanguages.FromTag(streams[0].Language) ?? a.FirstFreeLanguage;
        var language = LanguagePick(first, out var codes);
        form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.language"], language));
        var label = Gtk.Entry.New();
        label.SetText(EditLanguages.NativeName(first));
        label.SetMaxLength(AudioTracksViewModel.MaxLabel);
        form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.label"], label));
        form.Append(Ui.Label(_l["studio.edit.audio.form.labelHint"], dim: true));
        language.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected") label.SetText(EditLanguages.NativeName(codes[(int)language.GetSelected()]));
        };
        var kinds = AudioTracksViewModel.ExtraKinds.ToList();
        var kind = Gtk.DropDown.NewFromStrings(kinds.Select(k => _l["studio.edit.audio.kinds." + k]).ToArray());
        form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.kind"], kind));
        var isDefault = Gtk.CheckButton.NewWithLabel(_l["studio.edit.audio.form.makeDefault"]);
        form.Append(isDefault);
        Gtk.DropDown? original = null;
        List<string>? originalCodes = null;
        if (!a.HasOriginalRow)
        {
            original = LanguagePick(_vm.Data?.Language ?? "ar", out var oc);
            originalCodes = oc;
            form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.originalLanguage"], original));
        }

        if (!await FormAsync(_l["studio.edit.audio.form.addTitle"], form, _l["studio.edit.audio.form.submit"])) return;
        var problem = await a.AddAsync(new AudioTrackDraft
        {
            StreamIndex = streams[(int)streamPick.GetSelected()].Index,
            Language = codes[(int)language.GetSelected()],
            Label = label.GetText(),
            Kind = kinds[(int)kind.GetSelected()],
            IsDefault = isDefault.GetActive(),
            OriginalLanguage = original != null ? originalCodes![(int)original.GetSelected()] : null,
        });
        if (problem != null) a.Note = new EditNote(problem, true);
    }

    private async Task EditTrackAsync(AudioTrackInfo track)
    {
        var a = _vm.Audio;
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var language = LanguagePick(track.Language, out var codes);
        form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.language"], language));
        var label = Gtk.Entry.New();
        label.SetText(track.Label);
        label.SetMaxLength(AudioTracksViewModel.MaxLabel);
        form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.label"], label));
        var kinds = AudioTracksViewModel.ExtraKinds.ToList();
        Gtk.DropDown? kind = null;
        if (track.Source != "original")
        {
            kind = Gtk.DropDown.NewFromStrings(kinds.Select(k => _l["studio.edit.audio.kinds." + k]).ToArray());
            kind.SetSelected((uint)Math.Max(0, kinds.IndexOf(track.Kind)));
            form.Append(Ui.LabelledAbove(_l["studio.edit.audio.form.kind"], kind));
        }

        if (!await FormAsync(_l["studio.edit.audio.form.editTitle"], form, _l["studio.edit.audio.save"])) return;
        var problem = await a.SaveAsync(track, codes[(int)language.GetSelected()], label.GetText(), kind != null ? kinds[(int)kind.GetSelected()] : track.Kind);
        if (problem != null) a.Note = new EditNote(problem, true);
    }

    private Task<bool> FormAsync(string heading, Gtk.Widget form, string action)
    {
        var done = new TaskCompletionSource<bool>();
        var dialog = Adw.AlertDialog.New(heading, null);
        dialog.SetExtraChild(form);
        dialog.AddResponse("cancel", _l["studio.edit.cancel"]);
        if (action != _l["studio.edit.cancel"])
        {
            dialog.AddResponse("ok", action);
            dialog.SetResponseAppearance("ok", Adw.ResponseAppearance.Suggested);
        }

        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, r) => done.TrySetResult(r.Response == "ok");
        dialog.Present(_window);
        return done.Task;
    }

    // ---- Chapters ------------------------------------------------------------------------------------------------------

    private void Chapters(Gtk.Box box)
    {
        var c = _vm.Chapters;
        box.Append(Title(_l["studio.edit.chapters.title"]));
        box.Append(Ui.Label(_l["studio.edit.chapters.help"], dim: true));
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
                var modes = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                modes.Append(ModeButton("studio.edit.chapters.manual", "studio.edit.chapters.manualHint", c.OpenManual));
                modes.Append(ModeButton("studio.edit.chapters.imported", "studio.edit.chapters.importedHint", c.OpenUpload));
                box.Append(modes);
                if (c.Chapters.Count > 0)
                {
                    var card = Ui.Card();
                    card.Append(Ui.Label(EditText.Plural("studio.edit.chapters.detected", c.Chapters.Count).Show(_l)));
                    card.Append(Ui.Label(_l["studio.edit.chapters.clickToEdit"], dim: true));
                    foreach (var chapter in c.Chapters) card.Append(Ui.Label(_l.InDigits(ChapterText.Clock(chapter.StartTime)) + "  " + chapter.Title, dim: true));
                    var edit = Ui.Button(_l["studio.edit.chapters.edit"], c.OpenManual);
                    edit.SetHalign(Gtk.Align.Start);
                    card.Append(edit);
                    box.Append(card);
                }

                box.Append(Note(c.Note));
                break;
            }
        }
    }

    private Gtk.Button ModeButton(string title, string hint, Action open)
    {
        var button = Gtk.Button.New();
        var inner = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        inner.Append(Ui.Label(_l[title]));
        inner.Append(Ui.Label(_l[hint], dim: true));
        button.SetChild(inner);
        button.OnClicked += (_, _) => open();
        return button;
    }

    private void ChapterEditor(Gtk.Box box, ChaptersViewModel c)
    {
        var card = Ui.Card();
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Title(_l["studio.edit.chapters.manual"]);
        title.SetHexpand(true);
        head.Append(title);
        head.Append(Ui.Button(_l["studio.edit.chapters.add"], c.Add));
        card.Append(head);
        if (c.GlobalError is { } global)
        {
            var line = Ui.Label(_l[global]);
            line.AddCssClass("error");
            card.Append(line);
        }

        for (var i = 0; i < c.Draft.Count; i++)
        {
            var index = i;
            var chapter = c.Draft[i];
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var time = Gtk.Entry.New();
            time.SetText(c.Times.TryGetValue(chapter.Id, out var typed) ? typed : ChapterText.Clock(chapter.StartTime));
            time.SetWidthChars(8);
            time.SetSensitive(i > 0);
            time.SetDirection(Gtk.TextDirection.Ltr);
            Ui.Say(time, _l["studio.edit.chapters.timestamp"]);
            time.OnChanged += (_, _) => c.TypeTime(chapter.Id, time.GetText());
            time.OnActivate += (_, _) => c.SetTime(chapter.Id, time.GetText());
            var focus = Gtk.EventControllerFocus.New();
            focus.OnLeave += (_, _) =>
            {
                if (time.GetText() != ChapterText.Clock(chapter.StartTime)) c.SetTime(chapter.Id, time.GetText());
            };
            time.AddController(focus);
            row.Append(time);
            var name = Gtk.Entry.New();
            name.SetText(chapter.Title);
            name.SetMaxLength(ChapterText.MaxTitle);
            name.SetPlaceholderText(_l["studio.edit.chapters.chapterTitle"]);
            name.SetHexpand(true);
            Ui.Say(name, _l["studio.edit.chapters.chapterTitle"]);
            name.OnChanged += (_, _) => c.SetTitle(chapter.Id, name.GetText());
            row.Append(name);
            var up = Gtk.Button.NewFromIconName("aun-go-up-symbolic");
            up.SetSensitive(i > 0);
            Ui.Say(up, _l["studio.edit.chapters.moveUp"]);
            up.OnClicked += (_, _) => c.Move(index, true);
            var down = Gtk.Button.NewFromIconName("aun-go-down-symbolic");
            down.SetSensitive(i < c.Draft.Count - 1);
            Ui.Say(down, _l["studio.edit.chapters.moveDown"]);
            down.OnClicked += (_, _) => c.Move(index, false);
            var delete = Gtk.Button.NewFromIconName("aun-user-trash-symbolic");
            Ui.Say(delete, _l["studio.edit.chapters.delete"]);
            delete.OnClicked += (_, _) => c.Remove(chapter.Id);
            row.Append(up);
            row.Append(down);
            row.Append(delete);
            card.Append(row);
            card.Append(Ui.Label(_l["studio.edit.chapters.duration"] + ": " + _l.Duration(chapter.EndTime - chapter.StartTime), dim: true));
            if (c.Errors.TryGetValue(chapter.Id, out var error))
            {
                var line = Ui.Label(_l[error]);
                line.AddCssClass("error");
                card.Append(line);
            }
        }

        // No Save of its own: the page's Save stores the chapters with the rest
        var cancel = Ui.Button(_l["studio.edit.cancel"], c.Close, "flat");
        cancel.SetHalign(Gtk.Align.Start);
        card.Append(cancel);
        card.SetSensitive(!c.Saving);
        box.Append(card);
    }

    private void ChapterImport(Gtk.Box box, ChaptersViewModel c)
    {
        var card = Ui.Card();
        card.Append(Title(_l["studio.edit.chapters.imported"]));
        card.Append(Ui.Label(_l["studio.edit.chapters.example"], dim: true));
        if (c.FileName is { } fileName)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var name = Ui.Label(fileName);
            name.SetHexpand(true);
            row.Append(name);
            row.Append(Ui.Button(_l["studio.edit.chapters.removeFile"], c.RemoveFile, "flat"));
            card.Append(row);
        }
        else
        {
            card.Append(Ui.Label(_l["studio.edit.chapters.fileHint"]));
            card.Append(Ui.Label(_l["studio.edit.chapters.fileSupported"], dim: true));
            card.Append(Ui.Label(_l["studio.edit.chapters.fileFormatNames"], dim: true));
            var pick = Ui.Button(_l["studio.edit.chapters.selectFile"], () => _ = PickChaptersAsync());
            pick.SetHalign(Gtk.Align.Start);
            card.Append(pick);
        }

        if (c.ParseErrors.Count > 0)
        {
            var count = Ui.Label(EditText.Plural("studio.edit.chapters.errorsFound", c.ParseErrors.Count).Show(_l));
            count.AddCssClass("error");
            card.Append(count);
            foreach (var e in c.ParseErrors) card.Append(Ui.Label(ChaptersViewModel.ErrorText(e).Show(_l)));
        }
        else if (c.Parsed.Count > 0)
        {
            card.Append(Ui.Label(EditText.Plural("studio.edit.chapters.detected", c.Parsed.Count).Show(_l)));
            card.Append(Title(_l["studio.edit.chapters.preview"]));
            foreach (var chapter in c.Parsed) card.Append(Ui.Label(_l.InDigits(ChapterText.Clock(chapter.StartTime)) + "  " + chapter.Title, dim: true));
        }

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var import = Ui.Button(_l["studio.edit.chapters.parse"], () => _ = c.ImportAsync(), "suggested-action");
        import.SetSensitive(c.CanImport);
        actions.Append(import);
        actions.Append(Ui.Button(_l["studio.edit.cancel"], c.Close, "flat"));
        card.Append(actions);
        card.Append(Note(c.Note));
        box.Append(card);
    }

    private async Task PickChaptersAsync()
    {
        if (await PickFileAsync(_l["studio.edit.chapters.fileInput"]) is { } file) _vm.Chapters.LoadFile(file.Name, file.Bytes);
    }

    // ---- Share kit -----------------------------------------------------------------------------------------------------

    private void ShareKit(Gtk.Box box)
    {
        var s = _vm.ShareKit;
        if (s.Kit == null && !s.Failed) return;
        box.Append(Title(_l["studio.edit.shareKit.heading"]));
        if (s.Failed)
        {
            box.Append(Ui.Label(_l["studio.edit.shareKit.loadFailed"]));
            return;
        }

        if (s.Kit is not { Available: true } kit)
        {
            box.Append(Ui.Label(_l["studio.edit.shareKit.notPublic"], dim: true));
            return;
        }

        box.Append(Ui.Label(_l["studio.edit.shareKit.intro"], dim: true));
        foreach (var language in new[] { "en", "ar" })
        {
            var card = Ui.Card();
            card.Append(Title(LanguageName(language)));
            card.Append(CopyRow(_l["studio.edit.shareKit.caption"], s.Caption(language), language == "ar"));
            card.Append(CopyRow(_l["studio.edit.shareKit.link"], s.Link(language), false));
            box.Append(card);
        }

        if (kit.ThumbnailUrl is { Length: > 0 } thumb)
        {
            box.Append(Ui.Label(_l["studio.edit.shareKit.thumbnail"]));
            box.Append(Ui.Thumbnail(thumb, 240, 135));
        }
    }

    private Gtk.Widget CopyRow(string label, string text, bool rtl)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        box.Append(Ui.Label(label, dim: true));
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var value = Ui.Label(text);
        value.SetSelectable(true);
        value.SetHexpand(true);
        Ui.SetTextDirection(value, rtl);
        row.Append(value);
        Gtk.Button? copy = null;
        copy = Ui.Button(_l["studio.edit.shareKit.copy"], () =>
        {
            Copy(text);
            copy!.SetLabel(_l["studio.edit.shareKit.copied"]);
        }, "flat");
        row.Append(copy);
        box.Append(row);
        return box;
    }

    // ---- Scenes --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// CI's "edit" scene: change a title, then Back asks whether to discard it. "subtitle-upload": the captions upload
    /// dialog. "subtitle-tracks": the captions, scrolled to the top of the window.
    /// </summary>
    public void RunEditScene(string scene)
    {
        var tries = 0;
        GLib.Functions.TimeoutAdd(0, 100, () =>
        {
            if (!_built) return true;
            if (scene == "subtitle-upload")
            {
                _ = UploadSubtitleAsync();
                return false;
            }

            if (scene == "subtitle-tracks")
            {
                if (_vm.Subtitles.Loading || _subtitles == null || _scroll.GetVadjustment() is not { } v) return ++tries < 150;
                // Laid out once the section has a place below the top of the page
                if (!_subtitles.TranslateCoordinates(_body, 0, 0, out _, out var y) || y <= 0 || v.GetUpper() <= v.GetPageSize()) return ++tries < 150;
                v.SetValue(Math.Min(y - 12, v.GetUpper() - v.GetPageSize()));
                SubtitleTracksShown = _vm.Subtitles.Tracks.Count > 0;
                return false;
            }

#if DEMO_HOOKS
            if (scene == AlUmmahNow.Studio.Demo.TitleScenes.EditorOver)
            {
                if (_l.Language == "ar") _vm.TitleAr = AlUmmahNow.Studio.Demo.TitleScenes.Over("ar");
                else _vm.TitleEn = AlUmmahNow.Studio.Demo.TitleScenes.Over("en");
                return false;
            }
#endif

            _vm.TitleEn += " ";
            _ = BackAsync();
            return false;
        });
    }

    /// <summary>
    /// Needs attention: the edit page opened at the section that fixes the reason (web's #video-edit-thumbnail and
    /// #video-edit-subtitles), once the page is built and laid out.
    /// </summary>
    public void ScrollToSection(AlUmmahNow.Studio.Videos.EditSection section)
    {
        if (section == AlUmmahNow.Studio.Videos.EditSection.Top) return;
        var tries = 0;
        GLib.Functions.TimeoutAdd(0, 100, () =>
        {
            Gtk.Widget? target = section == AlUmmahNow.Studio.Videos.EditSection.Captions ? _subtitles : _thumbnail;
            if (!_built || target == null || _scroll.GetVadjustment() is not { } v) return ++tries < 150;
            if (!target.TranslateCoordinates(_body, 0, 0, out _, out var y) || y <= 0 || v.GetUpper() <= v.GetPageSize()) return ++tries < 150;
            v.SetValue(Math.Min(y - 12, v.GetUpper() - v.GetPageSize()));
            target.ChildFocus(Gtk.DirectionType.TabForward);
            return false;
        });
    }

    /// <summary>CI: a title's field says that it is over the cap.</summary>
    public bool TitleProblemShown => _titleProblems.Values.Any(p => p.GetVisible());

    /// <summary>CI: the "subtitle-tracks" scene scrolled to the captions with their tracks.</summary>
    public bool SubtitleTracksShown { get; private set; }
}
