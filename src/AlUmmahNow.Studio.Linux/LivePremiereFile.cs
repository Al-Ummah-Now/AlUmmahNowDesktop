using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Linux;

/// <summary>The premiere form's "Choose a video from this computer", a place to drop it, and that video's thumbnail.</summary>
internal sealed class LivePremiereFile
{
    private readonly Localizer _l;
    private readonly StudioLiveViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Dictionary<int, Gtk.ToggleButton> _frames = [];
    private readonly Gtk.Label _chosen = Ui.Label("", dim: true);
    private readonly LiveLine _problem;
    private string? _shown;

    public LivePremiereFile(Localizer l, StudioLiveViewModel vm, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _problem = new(window, () => vm.IsTabSelected);

        var choose = Ui.Button(l["studio.live.file.choose"], () => _ = ChooseAsync());
        choose.SetHalign(Gtk.Align.Start);
        Pick.Append(choose);
        Pick.Append(Ui.Label(l["studio.live.file.drop"], dim: true));

        Thumbnail.Append(Ui.Heading(l["studio.edit.thumbnail.title"]));
        var tiles = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        foreach (var position in ThumbnailRules.FramePositions)
        {
            var button = Gtk.ToggleButton.New();
            button.SetSizeRequest(112, 63);
            Ui.Say(button, l.Format("studio.upload.thumbnail.useFrame", l.Percent(position / 100.0)));
            button.SetTooltipText(l.Format("studio.upload.thumbnail.frameAt", l.Percent(position / 100.0)));
            button.OnClicked += (_, _) => _ = UseFrameAsync(position);
            _frames[position] = button;
            tiles.Append(button);
        }

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Automatic, Gtk.PolicyType.Never);
        scroll.SetChild(tiles);
        ScrollRoom.Sideways(scroll, tiles);
        Thumbnail.Append(scroll);
        var image = Ui.Button(l["studio.upload.thumbnail.choose"], () => _ = ChooseImageAsync());
        image.SetHalign(Gtk.Align.Start);
        Thumbnail.Append(image);
        Thumbnail.Append(_chosen);
        Thumbnail.Append(_problem.Text);
    }

    public Gtk.Box Pick { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 4);

    public Gtk.Box Thumbnail { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 6);

    /// <summary>The whole form takes a dropped file.</summary>
    public void TakeDrops(Gtk.Widget card)
    {
        var target = Gtk.DropTarget.New(Gio.FileHelper.GetGType(), Gdk.DragAction.Copy);
        target.OnDrop += (sender, e) =>
        {
            if (!_vm.OffersFile || (e.Value.GetObject() as Gio.File)?.GetPath() is not { } path) return false;
            _ = _vm.DropPremiereFilesAsync([path], _l.Language);
            return true;
        };
        card.AddController(target);
    }

    public void Render()
    {
        Pick.SetVisible(_vm.OffersFile && !_vm.HasPremiereVideo);
        Thumbnail.SetVisible(_vm.PremiereFile != null);
        if (_vm.PremiereFile is not { } file)
        {
            _shown = null;
            return;
        }

        if (_shown != file.Path)
        {
            _shown = file.Path;
            foreach (var (position, button) in _frames)
            {
                button.SetChild(Ui.FileTile(104, 58));
                _ = ShowFrameAsync(file.Path, position, button);
            }
        }

        foreach (var (position, button) in _frames)
        {
            var on = _vm.PremiereThumbnail is { Kind: ThumbnailKind.Frame } f && f.Position == position;
            if (button.GetActive() != on) button.SetActive(on);
        }

        _chosen.SetText(_vm.PremiereThumbnailLine(_l));
        _problem.Show(_vm.PremiereThumbnailProblem is { } key ? _l[key] : null, error: true);
    }

    private async Task UseFrameAsync(int position)
    {
        await _vm.UsePremiereFrameAsync(position);
        // Pressed again, a toggle turns itself off: it shows the choice
        Render();
    }

    private async Task ShowFrameAsync(string path, int position, Gtk.ToggleButton button)
    {
        var bytes = await _vm.PremiereFrameAsync(position);
        if (bytes == null || _shown != path) return;
        try
        {
            var picture = Gtk.Picture.NewForPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(bytes)));
            picture.SetContentFit(Gtk.ContentFit.Cover);
            picture.SetCanShrink(true);
            picture.SetSizeRequest(104, 58);
            button.SetChild(picture);
        }
        catch (GLib.GException ex)
        {
            Log.For("premiere").Warn("a frame could not be shown", ex);
        }
    }

    private async Task ChooseAsync()
    {
        var filter = Gtk.FileFilter.New();
        filter.SetName(_l["studio.live.video"]);
        foreach (var ext in UploadPlanner.VideoExtensions) filter.AddSuffix(ext[1..]);
        if (await OpenAsync(_l["studio.live.file.dialog"], filter) is { } path) await _vm.ChoosePremiereFileAsync(path, _l.Language);
    }

    private async Task ChooseImageAsync()
    {
        if (await OpenAsync(_l["studio.upload.thumbnail.pick"], null) is { } path) await _vm.UsePremiereImageAsync(path);
    }

    private async Task<string?> OpenAsync(string title, Gtk.FileFilter? filter)
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(title);
            if (filter != null) dialog.SetDefaultFilter(filter);
            return (await dialog.OpenAsync(_window))?.GetPath();
        }
        catch (GLib.GException)
        {
            // Closed without a choice
            return null;
        }
    }
}
