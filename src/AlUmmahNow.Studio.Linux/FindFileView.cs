using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// "Find file" for a video that needs uploading again: a folder's video files (its subfolders' too), searched by name,
/// the search starting as the video's own name, the likeliest file first and selected.
/// </summary>
internal sealed class FindFileView
{
    private readonly Localizer _l;
    private readonly ReuploadFileSearch _search;
    private readonly Gtk.Window _window;
    private readonly Action<string> _remember;
    private readonly Gtk.Label _folder;
    private readonly Gtk.Button _changeFolder;
    private readonly Gtk.SearchEntry _entry = Gtk.SearchEntry.New();
    private readonly Gtk.Label _count;
    private readonly Gtk.ListBox _list = Gtk.ListBox.New();
    private readonly Gtk.Label _empty;
    private readonly List<ReuploadFileHit> _shown = new();
    private bool _rendering;

    public FindFileView(Localizer l, ReuploadFileSearch search, Gtk.Window window, Action<string> remember)
    {
        _l = l;
        _search = search;
        _window = window;
        _remember = remember;
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        Root.SetSizeRequest(520, -1);

        var forVideo = Ui.VideoTitle(l.Format("studio.videos.find.forVideo", Localizer.Isolate(search.Video.TitleFor(l.Language))), 3);
        forVideo.AddCssClass("heading");
        Root.Append(forVideo);

        var folderRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _folder = Ui.Label("", dim: true);
        _folder.SetHexpand(true);
        _folder.SetEllipsize(Pango.EllipsizeMode.Middle);
        _folder.SetWrap(false);
        folderRow.Append(_folder);
        _changeFolder = Ui.Button(l["studio.videos.find.changeFolder"], () => _ = ChooseFolderAsync(), "flat");
        folderRow.Append(_changeFolder);
        Root.Append(folderRow);

        _entry.SetText(search.Query);
        _entry.SetHexpand(true);
        _entry.SetPlaceholderText(l["studio.videos.find.search"]);
        Ui.Named(_entry, l["studio.videos.find.search"]);
        _entry.OnSearchChanged += (_, _) => _search.Query = _entry.GetText();
        // Enter takes the selected file, as a double click does
        _entry.OnActivate += (_, _) =>
        {
            if (Selected != null) Activated?.Invoke(this, EventArgs.Empty);
        };
        Root.Append(_entry);
        var hint = Ui.Label(l["studio.videos.find.searchHint"], dim: true);
        hint.AddCssClass("caption");
        Root.Append(hint);
        _count = Ui.Label("", dim: true);
        Root.Append(_count);

        _list.SetSelectionMode(Gtk.SelectionMode.Single);
        _list.AddCssClass("boxed-list");
        Ui.Say(_list, l["studio.videos.find.search"]);
        _list.OnRowSelected += (_, _) =>
        {
            if (!_rendering) SelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        _list.OnRowActivated += (_, _) => Activated?.Invoke(this, EventArgs.Empty);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetMinContentHeight(120);
        scroll.SetMaxContentHeight(300);
        scroll.SetChild(ScrollRoom.List(_list));
        Root.Append(scroll);
        _empty = Ui.Label("", dim: true);
        Root.Append(_empty);

        _search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ReuploadFileSearch.Results) or nameof(ReuploadFileSearch.Loading) or nameof(ReuploadFileSearch.Folder)) Render();
        };
        Render();
    }

    public Gtk.Box Root { get; }

    /// <summary>The file selected in the list, if any.</summary>
    public ReuploadFileHit? Selected => _list.GetSelectedRow() is { } row && row.GetIndex() is var i && i >= 0 && i < _shown.Count ? _shown[i] : null;

    public event EventHandler? SelectionChanged;

    /// <summary>Files are listed (CI waits for them).</summary>
    public bool HasResults => _shown.Count > 0;

    /// <summary>A file was double-clicked, or Enter was pressed on it.</summary>
    public event EventHandler? Activated;

    /// <summary>Starts in <paramref name="folder"/> (null: the person chooses one).</summary>
    public Task StartAsync(string? folder) => folder == null ? Task.CompletedTask : _search.LoadAsync(folder);

    public void FocusSearch() => _entry.GrabFocus();

    private async Task ChooseFolderAsync()
    {
        string? folder;
        try
        {
            var picker = Gtk.FileDialog.New();
            picker.SetTitle(_l["studio.videos.reupload.pickFolder"]);
            folder = (await picker.SelectFolderAsync(_window))?.GetPath();
        }
        catch (GLib.GException)
        {
            return; // dismissed
        }

        if (string.IsNullOrEmpty(folder)) return;
        _remember(folder);
        await _search.LoadAsync(folder);
    }

    private void Render()
    {
        _rendering = true;
        var folder = _search.Folder;
        _folder.SetText(folder == null ? _l["studio.videos.find.noFolder"] : _l.Format("studio.videos.find.folder", Localizer.IsolatePath(folder)));
        _folder.SetTooltipText(folder);
        _changeFolder.SetLabel(folder == null ? _l["studio.videos.find.chooseFolder"] : _l["studio.videos.find.changeFolder"]);
        while (_list.GetRowAtIndex(0) is { } old) _list.Remove(old);
        _shown.Clear();
        _shown.AddRange(_search.Loading ? Array.Empty<ReuploadFileHit>() : _search.Results);
        foreach (var hit in _shown)
        {
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetMarginTop(6);
            text.SetMarginBottom(6);
            text.SetMarginStart(10);
            text.SetMarginEnd(10);
            var name = Ui.Label(Localizer.IsolateFileName(Path.GetFileName(hit.Path)));
            text.Append(name);
            text.Append(Ui.Label(Details(hit), dim: true));
            var row = Gtk.ListBoxRow.New();
            row.SetChild(text);
            row.SetTooltipText(hit.Path);
            Ui.Named(row, Path.GetFileName(hit.Path));
            _list.Append(row);
        }

        _list.SetVisible(_shown.Count > 0);
        if (_shown.Count > 0) _list.SelectRow(_list.GetRowAtIndex(0));
        _count.SetVisible(folder != null && !_search.Loading && _search.FileCount > 0);
        _count.SetText(_l.Format("studio.videos.find.count", _l.Number(_search.MatchCount), _l.Number(_search.FileCount)));
        var empty = _search.Loading ? _l["studio.videos.find.loading"]
            : folder == null ? ""
            : _search.FileCount == 0 ? _l["studio.videos.find.empty"]
            : _shown.Count == 0 ? _l["studio.videos.find.none"]
            : _search.Cut ? _l.Format("studio.videos.find.cut", _l.Number(ReuploadFileSearch.MaxResults))
            : "";
        _empty.SetText(empty);
        _empty.SetVisible(empty.Length > 0);
        _rendering = false;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The size, why it is likely the file, and its subfolder, joined in the language.</summary>
    private string Details(ReuploadFileHit hit)
    {
        var parts = new List<string> { _l.Format("unit.mb", ReuploadReview.Megabytes(hit.Size)) };
        if (hit.Reason is { } reason) parts.Add(_l[ReuploadReview.ReasonKey(reason)]);
        if (hit.Folder.Length > 0) parts.Add(_l.Format("studio.videos.find.inFolder", Localizer.IsolatePath(hit.Folder)));
        return _l.Join(parts);
    }
}
