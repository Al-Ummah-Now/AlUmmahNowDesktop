using System.Text.Json;
using System.Text.Json.Serialization;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>The widgets a creator can put on the desktop, in the order the gallery and the free places have them.</summary>
public enum WidgetKind
{
    Channel,
    Views,
    Subscribers,
    WatchTime,
    Latest,
    Top,
    Live,
    Audience,
}

public enum WidgetSize
{
    Small,
    Medium,
    Large,
}

/// <summary>
/// Where a widget is: the distance of its nearest corner from that corner of the screen's work area, in effective pixels, so
/// one placed at the right edge stays there when the resolution or the scaling changes.
/// </summary>
public sealed class WidgetSpot
{
    public string Screen { get; set; } = "";
    public bool FromRight { get; set; }
    public bool FromBottom { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class WidgetEntry
{
    public WidgetKind Kind { get; set; }
    public WidgetSize Size { get; set; } = WidgetSize.Medium;

    /// <summary>Null until it was first placed: it takes the next free place.</summary>
    public WidgetSpot? Spot { get; set; }
}

/// <summary>
/// What a creator chose for the desktop widgets: a small JSON file beside the settings, per computer. It has no figures, no
/// titles and no token; how often the figures are asked for is in the app's own settings.
/// </summary>
public sealed class WidgetBoard
{
    /// <summary>Below this a bright photo behind the panel makes text hard to read (WidgetPaletteTests).</summary>
    public const int LeastOpacity = 75;
    public const int DefaultOpacity = 85;

    /// <summary>The periods to choose from, of those the Analytics page has: a year of days says nothing at this size.</summary>
    public static readonly IReadOnlyList<AnalyticsRangePreset> Periods = new[]
    {
        AnalyticsRangePreset.Days7, AnalyticsRangePreset.Days28, AnalyticsRangePreset.Days90,
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public List<WidgetEntry> Widgets { get; set; } = [];

    /// <summary>The channel each account chose (user id → channel id). None: the one open in Studio.</summary>
    public Dictionary<string, string> Channels { get; set; } = [];

    public AnalyticsRangePreset Period { get; set; } = AnalyticsRangePreset.Days28;

    /// <summary>Put away for now, from the tray: they stay chosen.</summary>
    public bool Hidden { get; set; }

    /// <summary>They cannot be dragged.</summary>
    public bool Locked { get; set; }

    /// <summary>While locked, clicks go to the desktop behind them; the tray icon and the app still reach them.</summary>
    public bool ClickThrough { get; set; }

    /// <summary>In front of the other windows instead of on the desktop.</summary>
    public bool OnTop { get; set; }

    /// <summary>How solid the panels are, in percent. Text and charts are always solid.</summary>
    public int Opacity { get; set; } = DefaultOpacity;

    /// <summary>It was said that they stay when Studio's window is closed.</summary>
    public bool Told { get; set; }

    [JsonIgnore] public bool PassesClicks => Locked && ClickThrough;

    public WidgetEntry? Find(WidgetKind kind) => Widgets.Find(w => w.Kind == kind);

    /// <summary>The sizes a widget has something to say in.</summary>
    public static IReadOnlyList<WidgetSize> SizesOf(WidgetKind kind) => kind switch
    {
        WidgetKind.Channel or WidgetKind.Views => [WidgetSize.Small, WidgetSize.Medium, WidgetSize.Large],
        WidgetKind.Subscribers or WidgetKind.WatchTime or WidgetKind.Live => [WidgetSize.Small, WidgetSize.Medium],
        _ => [WidgetSize.Medium, WidgetSize.Large],
    };

    /// <summary>Reads the file; anything missing, unreadable or unknown falls back to the defaults.</summary>
    public static WidgetBoard Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new WidgetBoard();
            var board = JsonSerializer.Deserialize<WidgetBoard>(File.ReadAllText(path), Json) ?? new WidgetBoard();
            board.Widgets = (board.Widgets ?? []).Where(w => w is not null && Enum.IsDefined(w.Kind)).DistinctBy(w => w.Kind).ToList();
            foreach (var widget in board.Widgets)
            {
                if (!SizesOf(widget.Kind).Contains(widget.Size)) widget.Size = WidgetSize.Medium;
                if (widget.Spot is { } spot && !(double.IsFinite(spot.X) && double.IsFinite(spot.Y))) widget.Spot = null;
            }

            board.Channels ??= [];
            if (!Periods.Contains(board.Period)) board.Period = AnalyticsRangePreset.Days28;
            board.Opacity = Math.Clamp(board.Opacity, LeastOpacity, 100);
            return board;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new WidgetBoard();
        }
    }

    /// <summary>Whole or not at all: a crash half way leaves the file as it was.</summary>
    public void Save(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
