using AlUmmahNow.App.Theme;
using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Encode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Path = System.IO.Path;

namespace AlUmmahNow.Studio.WindowsApp;

internal static class Rows
{
    public static FrameworkElement Progress(string name, double fraction, string status)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = fraction, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, name);
        Grid.SetColumn(bar, 1);
        grid.Children.Add(bar);
        var text = new TextBlock { Text = status };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        return grid;
    }
}

/// <summary>Encode queue (Lantern Glass card): jobs with a tile, progress and which encoder ran.</summary>
internal sealed class EncodePage
{
    private readonly Localizer _l;
    private readonly EncodeQueue _encode;
    private readonly StackPanel _rows = new() { Spacing = 10 };
    private readonly TextBlock _empty;
    private int _dirty = 1;

    public EncodePage(Localizer l, EncodeQueue encode)
    {
        _l = l;
        _encode = encode;
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock { Text = l["studio.tab.encode"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        // Never an empty page: say so while nothing is encoding.
        _empty = new TextBlock { Text = l["studio.encode.empty"], Foreground = LanternGlass.Res("StudioMutedBrush") };
        body.Children.Add(_empty);
        body.Children.Add(_rows);
        Root = new StackPanel { Padding = new Thickness(16, 4, 16, 8) };
        Root.Children.Add(LanternGlass.Card(body));
        encode.Changed += (_, _) => Interlocked.Exchange(ref _dirty, 1);
    }

    public StackPanel Root { get; }

    /// <summary>CI: whether the rendered job rows match the current encode queue and have completed layout.</summary>
    public bool IsSettled =>
        Volatile.Read(ref _dirty) == 0
        && _rows.Children.Count == _encode.Jobs.Count
        && _rows.Children.OfType<FrameworkElement>().All(r => r.ActualHeight > 0);

    public void Tick()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        _rows.Children.Clear();
        var jobs = _encode.Jobs.ToList();
        _empty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var job in jobs)
        {
            var status = job.Status switch
            {
                EncodeStatus.Running => _l["studio.encode.running"],
                EncodeStatus.Completed => _l["studio.status.completed"],
                EncodeStatus.Failed => _l["studio.status.failed"],
                EncodeStatus.Canceled => _l["studio.encode.canceled"],
                _ => _l["studio.status.queued"],
            };
            var name = _l.JoinFileName(Path.GetFileName(job.Request.Source), _l["studio.preset." + job.Request.Preset.Key]);
            var encoder = job.UsedEncoder is { } e ? _l[e.Kind == EncoderKind.Hardware ? "studio.encode.hardware" : "studio.encode.software"] : null;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(Tile.Film(80, 45));
            var text = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = name, TextReadingOrder = TextReadingOrder.UseFlowDirection, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = job.Progress };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, name);
            text.Children.Add(bar);
            var pace = job.Status != EncodeStatus.Running ? null
                : _l.Join(_l.Percent(job.Progress), job.Remaining is { } left ? _l.Format("studio.encode.remaining", _l.Duration(Math.Ceiling(left.TotalSeconds))) : null);
            text.Children.Add(new TextBlock { Text = _l.Join(status, pace, encoder), FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            _rows.Children.Add(row);
        }
    }
}

/// <summary>A video file's tile: night blue with a gold film glyph.</summary>
internal static class Tile
{
    public static Border Film(double width, double height) => new()
    {
        Width = width,
        Height = height,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Center,
        Background = LanternGlass.Film(),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text),
        BackgroundSizing = BackgroundSizing.OuterBorderEdge,
        Child = new FontIcon { Glyph = "\uE8B2", FontSize = height * 0.4, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
    };
}
