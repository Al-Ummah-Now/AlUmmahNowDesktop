using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Videos;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// "Find file" for a video that needs uploading again: a folder's video files (its subfolders' too), searched by name,
/// the search starting as the video's own name, the likeliest file first and selected. (The system's file picker
/// cannot start at a name or filter by one, so the search is ours.)
/// </summary>
internal sealed class FindFileView
{
    private readonly Localizer _l;
    private readonly ReuploadFileSearch _search;
    private readonly Func<Task<string?>>? _pickFolder;
    private readonly Action<string> _remember;
    private readonly TextBlock _folder;
    private readonly Button _changeFolder;
    private readonly TextBox _entry;
    private readonly TextBlock _count;
    private readonly ListView _list;
    private readonly TextBlock _empty;
    private readonly List<ReuploadFileHit> _shown = new();
    private bool _rendering;

    public FindFileView(Localizer l, ReuploadFileSearch search, Func<Task<string?>>? pickFolder, Action<string> remember)
    {
        _l = l;
        _search = search;
        _pickFolder = pickFolder;
        _remember = remember;
        Root = new StackPanel { Spacing = 8, MinWidth = 480 };

        Root.Children.Add(new TextBlock
        {
            Text = l.Format("studio.videos.find.forVideo", Localizer.Isolate(search.Video.TitleFor(l.Language))),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });

        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _folder = Ui.Text("", dim: true);
        _folder.TextWrapping = TextWrapping.NoWrap;
        _folder.TextTrimming = TextTrimming.CharacterEllipsis;
        _folder.VerticalAlignment = VerticalAlignment.Center;
        folderRow.Children.Add(_folder);
        _changeFolder = Ui.Button(l["studio.videos.find.changeFolder"], () => ChooseFolderAsync(), id: "FindFileFolder");
        _changeFolder.Visibility = pickFolder == null ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_changeFolder, 1);
        folderRow.Children.Add(_changeFolder);
        Root.Children.Add(folderRow);

        _entry = new TextBox
        {
            Header = l["studio.videos.find.search"],
            Text = search.Query,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            TextAlignment = TextAlignment.DetectFromContent,
        };
        AutomationProperties.SetAutomationId(_entry, "FindFileSearch");
        _entry.TextChanged += (_, _) => _search.Query = _entry.Text;
        // Enter takes the selected file, as a double click does
        _entry.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter && Selected != null)
            {
                e.Handled = true;
                Activated?.Invoke(this, EventArgs.Empty);
            }
            else if (e.Key == global::Windows.System.VirtualKey.Down && _list.Items.Count > 0)
            {
                // Down from the search goes into the list
                e.Handled = true;
                _list.Focus(FocusState.Keyboard);
            }
        };
        Root.Children.Add(_entry);
        Root.Children.Add(Ui.Text(l["studio.videos.find.searchHint"], dim: true));
        _count = Ui.Text("", dim: true);
        Root.Children.Add(_count);

        _list = ScrollRoom.List(new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = false, MaxHeight = 300, MinHeight = 60 });
        AutomationProperties.SetName(_list, l["studio.videos.find.search"]);
        AutomationProperties.SetAutomationId(_list, "FindFileList");
        _list.SelectionChanged += (_, _) =>
        {
            if (!_rendering) SelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        _list.DoubleTapped += (_, _) =>
        {
            if (Selected != null) Activated?.Invoke(this, EventArgs.Empty);
        };
        Root.Children.Add(_list);
        _empty = Ui.Text("", dim: true);
        Root.Children.Add(_empty);

        _search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ReuploadFileSearch.Results) or nameof(ReuploadFileSearch.Loading) or nameof(ReuploadFileSearch.Folder)) Render();
        };
        Render();
    }

    public StackPanel Root { get; }

    /// <summary>The file selected in the list, if any.</summary>
    public ReuploadFileHit? Selected => _list.SelectedIndex is var i && i >= 0 && i < _shown.Count ? _shown[i] : null;

    public event EventHandler? SelectionChanged;

    /// <summary>A file was double-clicked, or Enter was pressed on it.</summary>
    public event EventHandler? Activated;

    /// <summary>Files are listed (CI waits for them).</summary>
    public bool HasResults => _shown.Count > 0;

    /// <summary>Starts in <paramref name="folder"/> (null: the person chooses one).</summary>
    public Task StartAsync(string? folder) => folder == null ? Task.CompletedTask : _search.LoadAsync(folder);

    public void FocusSearch()
    {
        _entry.Focus(FocusState.Programmatic);
        _entry.SelectAll();
    }

    private async Task ChooseFolderAsync()
    {
        if (_pickFolder == null || await _pickFolder() is not { Length: > 0 } folder) return;
        _remember(folder);
        await _search.LoadAsync(folder);
    }

    private void Render()
    {
        _rendering = true;
        var folder = _search.Folder;
        _folder.Text = folder == null ? _l["studio.videos.find.noFolder"] : _l.Format("studio.videos.find.folder", Localizer.IsolatePath(folder));
        _folder.TextWrapping = folder == null ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ToolTipService.SetToolTip(_folder, folder);
        _changeFolder.Content = folder == null ? _l["studio.videos.find.chooseFolder"] : _l["studio.videos.find.changeFolder"];
        _list.Items.Clear();
        _shown.Clear();
        _shown.AddRange(_search.Loading ? Array.Empty<ReuploadFileHit>() : _search.Results);
        foreach (var hit in _shown)
        {
            var text = new StackPanel { Spacing = 2, Padding = new Thickness(0, 6, 0, 6) };
            text.Children.Add(new TextBlock { Text = Localizer.IsolateFileName(Path.GetFileName(hit.Path)), TextWrapping = TextWrapping.Wrap });
            text.Children.Add(Ui.Text(Details(hit), dim: true));
            var item = new ListViewItem { Content = text };
            AutomationProperties.SetName(item, Path.GetFileName(hit.Path));
            ToolTipService.SetToolTip(item, hit.Path);
            _list.Items.Add(item);
        }

        _list.Visibility = _shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_shown.Count > 0) _list.SelectedIndex = 0;
        Ui.Status(_count, folder != null && !_search.Loading && _search.FileCount > 0
            ? _l.Format("studio.videos.find.count", _l.Number(_search.MatchCount), _l.Number(_search.FileCount))
            : null);
        var empty = _search.Loading ? _l["studio.videos.find.loading"]
            : folder == null ? null
            : _search.FileCount == 0 ? _l["studio.videos.find.empty"]
            : _shown.Count == 0 ? _l["studio.videos.find.none"]
            : _search.Cut ? _l.Format("studio.videos.find.cut", _l.Number(ReuploadFileSearch.MaxResults))
            : null;
        Ui.Status(_empty, empty);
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
