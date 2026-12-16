using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using global::Windows.UI.Core;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Adjust photo / Adjust cover (web ImageCropDialog): drag, the wheel, the zoom slider and the keys place the picture
/// in the frame; Apply draws that part onto white at the saved size and encodes a JPEG at quality 0.9.
/// </summary>
internal sealed class CropDialog
{
    /// <summary>The frame on screen: a 320 px circle for the picture, a 640 × 160 strip for the banner.</summary>
    public static (int Width, int Height) FrameFor(ChannelImageKind kind) => kind == ChannelImageKind.Avatar ? (320, 320) : (640, 160);

    private const uint PreviewMax = 2048;

    private readonly Localizer _l;
    private readonly byte[] _file;
    private readonly ContentDialog _dialog;
    private readonly Canvas _frame;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Slider _zoom;
    private readonly TextBlock _error = Ui.Text("");
    private bool _syncing;
    private byte[]? _result;

    private CropDialog(Localizer l, ChannelImageKind kind, string fileName, byte[] file, uint width, uint height, ImageSource preview, XamlRoot root)
    {
        _l = l;
        _file = file;
        var (fw, fh) = FrameFor(kind);
        Vm = new ImageCropViewModel(kind, fileName, width, height, fw, fh);
        _image.Source = preview;

        var body = new StackPanel { Spacing = 12, MinWidth = fw };
        body.Children.Add(Ui.Text(l["studio.crop.hint"], dim: true));

        // Frame coordinates run left to right in both languages (Canvas.Left is from the left)
        _frame = new Canvas
        {
            Width = fw, Height = fh, FlowDirection = FlowDirection.LeftToRight, IsTabStop = true, UseSystemFocusVisuals = true,
            Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xFF, 0x12, 0x17, 0x1F), HighContrastRole.Window),
            Clip = new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(0, 0, fw, fh) },
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(_frame, l["studio.crop.previewLabel"]);
        AutomationProperties.SetAutomationId(_frame, "CropFrame");
        _frame.Children.Add(_image);
        if (Vm.Spec.Round)
        {
            var mask = new GeometryGroup { FillRule = FillRule.EvenOdd };
            mask.Children.Add(new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(0, 0, fw, fh) });
            mask.Children.Add(new EllipseGeometry { Center = new global::Windows.Foundation.Point(fw / 2.0, fh / 2.0), RadiusX = fw / 2.0, RadiusY = fh / 2.0 });
            _frame.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = mask, Fill = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0x80, 0, 0, 0), HighContrastRole.None), IsHitTestVisible = false });
            _frame.Children.Add(new Ellipse { Width = fw - 2, Height = fh - 2, Stroke = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), HighContrastRole.Text), StrokeThickness = 2, Margin = new Thickness(1), IsHitTestVisible = false });
        }

        global::Windows.Foundation.Point start = default;
        double fromX = 0, fromY = 0;
        uint? dragging = null;
        _frame.PointerPressed += (_, e) =>
        {
            _frame.Focus(FocusState.Pointer);
            dragging = e.Pointer.PointerId;
            start = e.GetCurrentPoint(_frame).Position;
            fromX = Vm.OffsetX;
            fromY = Vm.OffsetY;
            _frame.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        _frame.PointerMoved += (_, e) =>
        {
            if (dragging != e.Pointer.PointerId) return;
            var p = e.GetCurrentPoint(_frame).Position;
            Vm.DragTo(fromX, fromY, p.X - start.X, p.Y - start.Y);
        };
        void End(PointerRoutedEventArgs e)
        {
            if (dragging != e.Pointer.PointerId) return;
            dragging = null;
            _frame.ReleasePointerCapture(e.Pointer);
        }
        _frame.PointerReleased += (_, e) => End(e);
        _frame.PointerCanceled += (_, e) => End(e);
        _frame.PointerWheelChanged += (_, e) =>
        {
            // Up (a positive delta) zooms in, as the web's negative deltaY
            Vm.Wheel(-e.GetCurrentPoint(_frame).Properties.MouseWheelDelta);
            e.Handled = true;
        };
        _frame.KeyDown += (_, e) =>
        {
            var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
            e.Handled = Vm.Key(KeyName(e.Key, shift), shift);
        };
        body.Children.Add(_frame);

        var zoomRow = new Grid { ColumnSpacing = 8 };
        zoomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        zoomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        zoomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        zoomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var zoomOut = Ui.Button("−", () => Vm.ZoomTo(Vm.Zoom - CropGeometry.ZoomStep), name: l["studio.crop.zoomOut"]);
        ToolTipService.SetToolTip(zoomOut, l["studio.crop.zoomOut"]);
        _zoom = new Slider { Minimum = CropGeometry.MinZoom, Maximum = CropGeometry.MaxZoom, StepFrequency = 0.01, Value = 1, VerticalAlignment = VerticalAlignment.Center, IsThumbToolTipEnabled = false };
        AutomationProperties.SetName(_zoom, l["studio.crop.zoom"]);
        _zoom.ValueChanged += (_, e) =>
        {
            if (!_syncing) Vm.ZoomTo(e.NewValue);
        };
        var zoomIn = Ui.Button("+", () => Vm.ZoomTo(Vm.Zoom + CropGeometry.ZoomStep), name: l["studio.crop.zoomIn"]);
        ToolTipService.SetToolTip(zoomIn, l["studio.crop.zoomIn"]);
        var reset = Ui.Button(l["studio.crop.reset"], Vm.Reset);
        Grid.SetColumn(_zoom, 1);
        Grid.SetColumn(zoomIn, 2);
        Grid.SetColumn(reset, 3);
        zoomRow.Children.Add(zoomOut);
        zoomRow.Children.Add(_zoom);
        zoomRow.Children.Add(zoomIn);
        zoomRow.Children.Add(reset);
        body.Children.Add(zoomRow);
        _error.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        Ui.Status(_error, null);
        body.Children.Add(_error);

        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            XamlRoot = root,
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = l[Vm.TitleKey],
            Content = body,
            PrimaryButtonText = l["studio.crop.apply"],
            CloseButtonText = l["studio.crop.cancel"],
            DefaultButton = ContentDialogButton.Primary,
        }, destructive: false);
        _dialog.Resources["ContentDialogMaxWidth"] = (double)Math.Max(fw + 96, 548);
        _dialog.PrimaryButtonClick += (_, args) => Ui.Observe(async () =>
        {
            var deferral = args.GetDeferral();
            try
            {
                _result = await EncodeAsync(_file, Vm);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Ui.Status(_error, _l["studio.crop.loadFailed"]);
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        }, "encode cropped image");
        _dialog.Opened += (_, _) => _frame.Focus(FocusState.Programmatic);
        Vm.PropertyChanged += (_, _) => Place();
        Place();
    }

    public ImageCropViewModel Vm { get; }

    /// <summary>Reads <paramref name="path"/>; null when it is not an image this computer can open.</summary>
    public static async Task<CropDialog?> OpenAsync(Localizer l, ChannelImageKind kind, string path, XamlRoot root)
    {
        try
        {
            var file = await File.ReadAllBytesAsync(path);
            using var stream = await Stream(file);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var (w, h) = (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            if (w == 0 || h == 0) return null;
            var ratio = Math.Min(1.0, (double)PreviewMax / Math.Max(w, h));
            // ScaledWidth/ScaledHeight are in the file's own pixels, before its EXIF rotation
            var transform = new BitmapTransform
            {
                ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * ratio)),
                ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * ratio)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var preview = new SoftwareBitmapSource();
            await preview.SetBitmapAsync(bitmap);
            return new CropDialog(l, kind, System.IO.Path.GetFileName(path), file, w, h, preview, root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>The JPEG once applied, or null when cancelled (or when another dialog is open).</summary>
    public async Task<byte[]?> ShowAsync()
    {
        try
        {
            return await _dialog.ShowAsync() == ContentDialogResult.Primary ? _result : null;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Only one ContentDialog can be open at a time.
            return null;
        }
    }

    private static string KeyName(VirtualKey key, bool shift) => key switch
    {
        VirtualKey.Left => "Left",
        VirtualKey.Right => "Right",
        VirtualKey.Up => "Up",
        VirtualKey.Down => "Down",
        VirtualKey.Add => "+",
        VirtualKey.Subtract => "-",
        // The "=" key: "+" with Shift
        (VirtualKey)187 => shift ? "+" : "=",
        (VirtualKey)189 => shift ? "_" : "-",
        VirtualKey.Number0 or VirtualKey.NumberPad0 => "0",
        _ => "",
    };

    private void Place()
    {
        _image.Width = Vm.ImageWidth * Vm.Scale;
        _image.Height = Vm.ImageHeight * Vm.Scale;
        Canvas.SetLeft(_image, Vm.Left);
        Canvas.SetTop(_image, Vm.Top);
        _syncing = true;
        _zoom.Value = Vm.Zoom;
        _syncing = false;
    }

    private static async Task<InMemoryRandomAccessStream> Stream(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(data);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        stream.Seek(0);
        return stream;
    }

    /// <summary>The frame's part of the file on white, at the output size, as JPEG quality 0.9.</summary>
    public static async Task<byte[]> EncodeAsync(byte[] file, ImageCropViewModel vm)
    {
        var rect = vm.Source();
        var (w, h) = ((uint)vm.Spec.OutputWidth, (uint)vm.Spec.OutputHeight);
        var k = w / rect.Width;
        using var input = await Stream(file);
        var decoder = await BitmapDecoder.CreateAsync(input);
        var scaledW = Math.Max(w, (uint)Math.Round(vm.ImageWidth * k));
        var scaledH = Math.Max(h, (uint)Math.Round(vm.ImageHeight * k));
        var x = (uint)Math.Clamp(Math.Round(rect.X * k), 0, scaledW - w);
        var y = (uint)Math.Clamp(Math.Round(rect.Y * k), 0, scaledH - h);
        // ScaledWidth/ScaledHeight are in the file's own pixels (before its EXIF rotation); Bounds are in the rotated picture's
        var turned = decoder.PixelWidth != decoder.OrientedPixelWidth;
        var transform = new BitmapTransform
        {
            ScaledWidth = turned ? scaledH : scaledW,
            ScaledHeight = turned ? scaledW : scaledH,
            Bounds = new BitmapBounds { X = x, Y = y, Width = w, Height = h },
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var data = pixels.DetachPixelData();
        // JPEG has no transparency: premultiplied colour over white
        for (var i = 0; i + 3 < data.Length; i += 4)
        {
            var under = 255 - data[i + 3];
            data[i] = (byte)Math.Min(255, data[i] + under);
            data[i + 1] = (byte)Math.Min(255, data[i + 1] + under);
            data[i + 2] = (byte)Math.Min(255, data[i + 2] + under);
            data[i + 3] = 255;
        }

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue((float)ImageCropViewModel.JpegQuality, global::Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, data);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
