using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Upload;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using global::Windows.ApplicationModel.DataTransfer;
using global::Windows.Storage.Streams;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The premiere form's "Choose a video from this computer", a place to drop it and that video's thumbnail; and premieres
/// whose video is on its way from this computer, in the list of streams.
/// </summary>
internal sealed partial class LivePage
{
    private readonly Dictionary<int, ToggleButton> _fileFrames = [];
    private readonly Dictionary<PremiereUpload, TextBlock> _fileLines = [];
    private readonly StackPanel _filePick = new() { Spacing = 4 };
    private readonly StackPanel _fileThumbnail = new() { Spacing = 6 };
    private readonly StackPanel _waiting = new() { Spacing = 8 };
    private TextBlock _fileChosen = null!;
    private LiveLine _fileProblem = null!;
    private TextBlock _fileHelp = null!;
    private TextBlock _fileState = null!;
    private TextBlock _fileWaits = null!;
    private Button _fileRetry = null!;
    private string? _fileShown;

    /// <summary>Asks for a file; null when the person closed the window.</summary>
    public required Func<Task<string?>> PickVideo { get; init; }

    public required Func<Task<string?>> PickImage { get; init; }

    private void BuildFile(Localizer l)
    {
        _filePick.Children.Add(Ui.Button(l["studio.live.file.choose"], () => ChooseFileAsync(), id: "LivePremiereFile"));
        _filePick.Children.Add(MutedLine(l["studio.live.file.drop"]));
        _fileHelp = MutedLine(l["studio.live.file.help"]);
        _fileState = BodyLine();
        _fileWaits = MutedLine(l["studio.live.file.startNowWaits"]);
        _fileRetry = Ui.Button(l["studio.live.file.retry"], () => { if (_vm.Files?.Of(_vm.SelectedStream?.Id) is { } entry) _vm.Files.Retry(entry); }, id: "LivePremiereRetry");

        var heading = BoldLine(l["studio.edit.thumbnail.title"]);
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        _fileThumbnail.Children.Add(heading);
        var tiles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var position in ThumbnailRules.FramePositions)
        {
            var button = new ToggleButton { Width = 112, Height = 63, Padding = new Thickness(3) };
            AutomationProperties.SetName(button, l.Format("studio.upload.thumbnail.useFrame", l.Percent(position / 100.0)));
            AutomationProperties.SetAutomationId(button, "LivePremiereFrame" + position);
            ToolTipService.SetToolTip(button, l.Format("studio.upload.thumbnail.frameAt", l.Percent(position / 100.0)));
            button.Click += (_, _) => Ui.Observe(UseFrameAsync(position), "UseFrameAsync");
            _fileFrames[position] = button;
            tiles.Children.Add(button);
        }

        _fileThumbnail.Children.Add(ScrollRoom.Sideways(new ScrollViewer
        {
            Content = tiles,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        }));
        _fileThumbnail.Children.Add(Ui.Button(l["studio.upload.thumbnail.choose"], () => ChooseImageAsync(), id: "LivePremiereImage"));
        _fileChosen = MutedLine();
        _fileThumbnail.Children.Add(_fileChosen);
        _fileProblem = new(() => _vm.IsTabSelected);
        _fileThumbnail.Children.Add(_fileProblem.Text);
    }

    /// <summary>The whole form takes a dropped file.</summary>
    private void TakeDrops(FrameworkElement card)
    {
        card.AllowDrop = true;
        card.DragOver += (_, e) =>
        {
            if (!_vm.OffersFile || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = _l["studio.live.file.choose"];
        };
        card.Drop += (_, e) => Ui.Observe(TakeDropAsync(e), "take a dropped video");
    }

    private async Task TakeDropAsync(DragEventArgs e)
    {
        if (!_vm.OffersFile || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            await _vm.DropPremiereFilesAsync(items.Select(i => i.Path).Where(p => p.Length > 0).ToList(), _l.Language);
        }
        catch (Exception ex)
        {
            Log.For("premiere").Warn("a dropped file could not be taken", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void RenderFileForm()
    {
        _filePick.Visibility = Shown(_vm.OffersFile && !_vm.HasPremiereVideo);
        _fileThumbnail.Visibility = _fileHelp.Visibility = Shown(_vm.PremiereFile != null);
        if (_vm.PremiereFile is not { } file)
        {
            _fileShown = null;
            return;
        }

        if (_fileShown != file.Path)
        {
            _fileShown = file.Path;
            foreach (var (position, button) in _fileFrames)
            {
                button.Content = new FontIcon { Glyph = "\uE714", FontSize = 18 };
                Ui.Observe(ShowFileFrameAsync(file.Path, position, button), "ShowFileFrameAsync");
            }
        }

        foreach (var (position, button) in _fileFrames)
        {
            var on = _vm.PremiereThumbnail is { Kind: ThumbnailKind.Frame } f && f.Position == position;
            if (button.IsChecked != on) button.IsChecked = on;
        }

        _fileChosen.Text = _vm.PremiereThumbnailLine(_l);
        _fileProblem.Show(_vm.PremiereThumbnailProblem is { } key ? _l[key] : null, error: true);
    }

    private async Task UseFrameAsync(int position)
    {
        await _vm.UsePremiereFrameAsync(position);
        // Pressed again, a toggle turns itself off: it shows the choice
        RenderFileForm();
    }

    private async Task ShowFileFrameAsync(string path, int position, ToggleButton button)
    {
        var bytes = await _vm.PremiereFrameAsync(position);
        if (bytes == null || _fileShown != path) return;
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
            Log.For("premiere").Warn("a frame could not be shown", ex);
        }
    }

    private async Task ChooseFileAsync()
    {
        if (await PickVideo() is { } path) await _vm.ChoosePremiereFileAsync(path, _l.Language);
    }

    private async Task ChooseImageAsync()
    {
        if (await PickImage() is { } path) await _vm.UsePremiereImageAsync(path);
    }

    /// <summary>How far the open premiere's video is.</summary>
    private void RenderFileState()
    {
        var entry = _vm.Files?.Of(_vm.SelectedStream?.Id);
        Ui.Status(_fileState, StudioLiveViewModel.FileLine(_l, entry));
        _fileState.Foreground = FileBrush(entry);
        _fileRetry.Visibility = Shown(entry?.Stage == PremiereFileStage.UploadFailed);
    }

    private static Microsoft.UI.Xaml.Media.Brush FileBrush(PremiereUpload? entry) =>
        LanternGlass.Res(entry?.HasFailed == true ? "StudioDangerBrush" : "StudioLinkBrush");

    private TextBlock FileLine(PremiereUpload entry)
    {
        var line = MutedLine(StudioLiveViewModel.FileLine(_l, entry) ?? "");
        line.Foreground = FileBrush(entry);
        _fileLines[entry] = line;
        return line;
    }

    private void RenderFileLines()
    {
        foreach (var (entry, line) in _fileLines) line.Text = StudioLiveViewModel.FileLine(_l, entry) ?? "";
        RenderFileState();
    }

    /// <summary>What the server does not have yet, or refused, stands above its streams.</summary>
    private void RenderWaiting()
    {
        _fileLines.Clear();
        _waiting.Children.Clear();
        foreach (var entry in _vm.WaitingPremieres)
        {
            var row = StreamRow();
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Ui.Clamp(BoldLine(entry.Title)));
            text.Children.Add(MutedLine(_l.Format("studio.live.premiereOn", _l.DateTime(entry.Start))));
            text.Children.Add(FileLine(entry));
            row.Children.Add(text);
            var actions = Ui.Row(8);
            actions.VerticalAlignment = VerticalAlignment.Center;
            if (entry.Stage == PremiereFileStage.UploadFailed) actions.Children.Add(Ui.Button(_l["studio.live.file.retry"], () => _vm.Files?.Retry(entry), id: "LiveFileRetry_" + entry.UploadId));
            var refused = entry.Stage == PremiereFileStage.NotScheduled;
            actions.Children.Add(Ui.Button(_l[refused ? "common.close" : "studio.live.cancelPremiere"], () => _vm.CancelWaitingPremiereAsync(entry), id: "LiveFileCancel_" + entry.UploadId));
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            _waiting.Children.Add(row);
        }

        _waiting.Visibility = Shown(_waiting.Children.Count > 0);
    }

    private static Grid StreamRow()
    {
        var row = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(14, 10, 14, 10),
            Background = LanternGlass.Res("StudioCardBrush"),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return row;
    }
}
