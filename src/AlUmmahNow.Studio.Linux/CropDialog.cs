using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Adjust photo / Adjust cover (web ImageCropDialog): drag, the wheel, the zoom slider and the keys place the picture
/// in the frame; Apply draws that part onto white at the saved size and encodes a JPEG at quality 90.
/// </summary>
public sealed class CropDialog
{
    /// <summary>The frame on screen: a 320 px circle for the picture, a 640 × 160 strip for the banner.</summary>
    public static (int Width, int Height) FrameFor(ChannelImageKind kind) => kind == ChannelImageKind.Avatar ? (320, 320) : (640, 160);

    /// <summary>The long side of the on-screen copy.</summary>
    private const int PreviewMax = 2048;

    private readonly Localizer _l;
    private readonly GdkPixbuf.Pixbuf _source;
    private readonly GdkPixbuf.Pixbuf _preview;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Gtk.DrawingArea _frame = Gtk.DrawingArea.New();
    private readonly Gtk.Scale _zoom;
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly TaskCompletionSource<byte[]?> _done = new();
    private bool _syncing;

    public CropDialog(Localizer l, ChannelImageKind kind, GdkPixbuf.Pixbuf source, string fileName)
    {
        _l = l;
        _source = source;
        var ratio = Math.Min(1.0, (double)PreviewMax / Math.Max(source.Width, source.Height));
        _preview = ratio < 1 ? source.ScaleSimple(Math.Max(1, (int)Math.Round(source.Width * ratio)), Math.Max(1, (int)Math.Round(source.Height * ratio)), GdkPixbuf.InterpType.Bilinear) ?? source : source;
        var (fw, fh) = FrameFor(kind);
        Vm = new ImageCropViewModel(kind, fileName, source.Width, source.Height, fw, fh);

        _dialog.SetTitle(l[Vm.TitleKey]);
        _dialog.SetContentWidth(fw + 64);
        var page = Ui.Page(12);
        page.Append(Ui.Label(l["studio.crop.hint"], dim: true));

        _frame.SetContentWidth(fw);
        _frame.SetContentHeight(fh);
        _frame.SetHalign(Gtk.Align.Center);
        _frame.SetFocusable(true);
        _frame.SetCanFocus(true);
        _frame.SetCursorFromName("grab");
        Ui.Say(_frame, l["studio.crop.previewLabel"]);
        _frame.SetDrawFunc((_, cr, w, h) => Draw(cr, w, h));
        _frame.OnResize += (_, a) => Vm.Resize(a.Width, a.Height);
        var drag = Gtk.GestureDrag.New();
        double fromX = 0, fromY = 0;
        drag.OnDragBegin += (_, _) =>
        {
            _frame.GrabFocus();
            fromX = Vm.OffsetX;
            fromY = Vm.OffsetY;
        };
        drag.OnDragUpdate += (_, a) => Vm.DragTo(fromX, fromY, a.OffsetX, a.OffsetY);
        _frame.AddController(drag);
        var scroll = Gtk.EventControllerScroll.New(Gtk.EventControllerScrollFlags.Vertical);
        scroll.OnScroll += (_, a) =>
        {
            Vm.Wheel(a.Dy);
            return true;
        };
        _frame.AddController(scroll);
        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, a) => Vm.Key(KeyName(a.Keyval), (a.State & Gdk.ModifierType.ShiftMask) != 0);
        _frame.AddController(keys);
        page.Append(_frame);

        var zoomRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        zoomRow.Append(Ui.Named(Ui.Button("−", () => Vm.ZoomTo(Vm.Zoom - CropGeometry.ZoomStep)), l["studio.crop.zoomOut"]));
        _zoom = Gtk.Scale.NewWithRange(Gtk.Orientation.Horizontal, CropGeometry.MinZoom, CropGeometry.MaxZoom, 0.01);
        _zoom.SetDrawValue(false);
        _zoom.SetHexpand(true);
        Ui.Say(_zoom, l["studio.crop.zoom"]);
        _zoom.OnValueChanged += (_, _) =>
        {
            if (!_syncing) Vm.ZoomTo(_zoom.GetValue());
        };
        zoomRow.Append(_zoom);
        zoomRow.Append(Ui.Named(Ui.Button("+", () => Vm.ZoomTo(Vm.Zoom + CropGeometry.ZoomStep)), l["studio.crop.zoomIn"]));
        zoomRow.Append(Ui.Button(l["studio.crop.reset"], Vm.Reset));
        page.Append(zoomRow);

        _error.AddCssClass("error");
        Ui.Status(_error, null);
        page.Append(_error);

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        actions.SetHalign(Gtk.Align.End);
        actions.Append(Ui.Button(l["studio.crop.cancel"], () => _dialog.Close()));
        actions.Append(Ui.Button(l["studio.crop.apply"], Apply, "suggested-action"));
        page.Append(actions);

        var toolbar = Adw.ToolbarView.New();
        toolbar.AddTopBar(Adw.HeaderBar.New());
        toolbar.SetContent(page);
        _dialog.SetChild(toolbar);
        _dialog.OnClosed += (_, _) =>
        {
            _done.TrySetResult(null);
            // The pictures are large: let them go with the dialog
            if (!ReferenceEquals(_preview, _source)) _preview.Dispose();
            _source.Dispose();
        };
        Vm.PropertyChanged += (_, _) =>
        {
            _syncing = true;
            _zoom.SetValue(Vm.Zoom);
            _syncing = false;
            _frame.QueueDraw();
        };
    }

    public ImageCropViewModel Vm { get; }

    /// <summary>The JPEG once applied, or null when cancelled.</summary>
    public Task<byte[]?> ShowAsync(Gtk.Widget parent)
    {
        _dialog.Present(parent);
        _frame.GrabFocus();
        return _done.Task;
    }

    /// <summary>The GDK key name as the view model reads it.</summary>
    private static string KeyName(uint keyval) => Gdk.Functions.KeyvalName(keyval) switch
    {
        "Left" or "KP_Left" => "Left",
        "Right" or "KP_Right" => "Right",
        "Up" or "KP_Up" => "Up",
        "Down" or "KP_Down" => "Down",
        "plus" or "KP_Add" => "+",
        "equal" => "=",
        "minus" or "KP_Subtract" => "-",
        "underscore" => "_",
        "0" or "KP_0" => "0",
        _ => "",
    };

    private void Draw(Cairo.Context cr, int w, int h)
    {
        cr.SetSourceRgb(0.07, 0.09, 0.12);
        cr.Rectangle(0, 0, w, h);
        cr.Fill();
        cr.Save();
        cr.Rectangle(0, 0, w, h);
        cr.Clip();
        cr.Translate(Vm.Left, Vm.Top);
        // The on-screen copy may be smaller than the file: scale it back to the file's pixels first
        var s = Vm.Scale * _source.Width / _preview.Width;
        cr.Scale(s, s);
        Gdk.Functions.CairoSetSourcePixbuf(cr, _preview, 0, 0);
        cr.Paint();
        cr.Restore();
        if (Vm.Spec.Round)
        {
            var r = Math.Min(w, h) / 2.0;
            cr.FillRule = Cairo.FillRule.EvenOdd;
            cr.Rectangle(0, 0, w, h);
            cr.Arc(w / 2.0, h / 2.0, r, 0, 2 * Math.PI);
            cr.SetSourceRgba(0, 0, 0, 0.5);
            cr.Fill();
            cr.FillRule = Cairo.FillRule.Winding;
            cr.Arc(w / 2.0, h / 2.0, r - 1, 0, 2 * Math.PI);
            cr.SetSourceRgba(1, 1, 1, 0.8);
            cr.LineWidth = 2;
            cr.Stroke();
        }
    }

    private void Apply()
    {
        try
        {
            _done.TrySetResult(Encode(_source, Vm));
            _dialog.Close();
        }
        catch (Exception ex) when (ex is GLib.GException or IOException or InvalidOperationException)
        {
            Ui.Status(_error, _l["studio.crop.loadFailed"]);
        }
    }

    /// <summary>The frame's part of <paramref name="source"/> on white, at the output size, as JPEG quality 90.</summary>
    public static byte[] Encode(GdkPixbuf.Pixbuf source, ImageCropViewModel vm)
    {
        var rect = vm.Source();
        var (w, h) = (vm.Spec.OutputWidth, vm.Spec.OutputHeight);
        var output = GdkPixbuf.Pixbuf.New(GdkPixbuf.Colorspace.Rgb, false, 8, w, h) ?? throw new InvalidOperationException("no output image");
        // JPEG has no transparency: a transparent PNG goes onto white
        output.Fill(0xffffffff);
        var kx = w / rect.Width;
        var ky = h / rect.Height;
        source.Composite(output, 0, 0, w, h, -rect.X * kx, -rect.Y * ky, kx, ky, GdkPixbuf.InterpType.Hyper, 255);
        var path = Path.Combine(Path.GetTempPath(), "aun-crop-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            if (!output.Savev(path, "jpeg", new[] { "quality" }, new[] { ImageCropViewModel.JpegQualityOption }))
            {
                throw new InvalidOperationException("JPEG not written");
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
