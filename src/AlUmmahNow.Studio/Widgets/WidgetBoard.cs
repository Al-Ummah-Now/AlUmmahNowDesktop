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
    /// <summary>The monitor's id; empty is the main one, whichever it is</summary>
    public string Screen { get; set; } = "";
    public bool FromRight { get; set; }
    public bool FromBottom { get; set; }
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>
    /// How large that monitor's work area was, in effective pixels. While it is not connected this tells how its widgets stood to
    /// each other, so they keep that on the main screen. Null for the main one, and in boards from before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Across { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Down { get; set; }
}

/// <summary>One widget. There may be several of a kind: each has its own channel, size, period and place.</summary>
public sealed class WidgetEntry
{
    /// <summary>Its own name, for as long as it is on the desktop</summary>
    public string Id { get; set; } = NewId();
    public WidgetKind Kind { get; set; }
    public WidgetSize Size { get; set; } = WidgetSize.Medium;
    public AnalyticsRangePreset Period { get; set; } = AnalyticsRangePreset.Days28;

    /// <summary>The channel each account chose for it (user id → channel id). None: the one open in Studio.</summary>
    public Dictionary<string, string> Channels { get; set; } = [];

    /// <summary>Null until it was first placed: it takes the next free place.</summary>
    public WidgetSpot? Spot { get; set; }

    public string? ChannelOf(string? user) => user is not null && Channels.TryGetValue(user, out var channel) ? channel : null;

    internal static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

/// <summary>A set to add for a channel in one action.</summary>
public enum WidgetSet
{
    Essential,
    Analytics,
    Everything,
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

    /// <summary>Before each widget had its own channel and period, all of them had these. Only read: <see cref="Load"/> hands them to the widgets.</summary>
    [JsonPropertyName("Channels"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? OldChannels { get; set; }
    [JsonPropertyName("Period"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AnalyticsRangePreset? OldPeriod { get; set; }

    /// <summary>
    /// The monitor that was chosen for the widgets; null is the main one, whichever it is. It stays while that monitor is not
    /// connected: they are on the main one until it is back (<see cref="WidgetScreens.Chosen"/>).
    /// </summary>
    [JsonConverter(typeof(TextOrNothing))] public string? Screen { get; set; }

    /// <summary>What it is called, to speak of it while it is not connected.</summary>
    [JsonConverter(typeof(TextOrNothing))] public string? ScreenName { get; set; }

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

    public WidgetEntry? Find(string id) => Widgets.Find(w => w.Id == id);

    /// <summary>
    /// The widgets an account sees. One placed for another account's channel shows the channel open in Studio here; when that
    /// would only repeat one that is there already, it stays away until its account is back.
    /// </summary>
    /// <param name="user">Null while nobody is signed in: all of them, to say so</param>
    public IReadOnlyList<WidgetEntry> SeenBy(string? user)
    {
        if (user is null) return Widgets;
        var follow = Widgets.Where(w => w.ChannelOf(user) is null).ToList();
        // One that was never tied to a channel is the one to keep
        var kept = follow.OrderBy(w => w.Channels.Count > 0).DistinctBy(w => (w.Kind, w.Period)).ToHashSet();
        return Widgets.Where(w => w.Channels.Count == 0 || w.ChannelOf(user) is not null || kept.Contains(w)).ToList();
    }

    /// <summary>
    /// An account left this computer, and its channels with it. A widget it had tied to one follows Studio from then on, unless
    /// that would only repeat another. True when there was anything of it.
    /// </summary>
    public bool Forget(string user)
    {
        var left = Widgets.Where(w => w.Channels.Remove(user) && w.Channels.Count == 0).ToHashSet();
        if (left.Count == 0) return false;
        var kept = Widgets.Where(w => w.Channels.Count == 0).OrderBy(left.Contains).DistinctBy(w => (w.Kind, w.Period)).ToHashSet();
        Widgets.RemoveAll(w => left.Contains(w) && !kept.Contains(w));
        return true;
    }

    // ---- The screen ----

    /// <summary>
    /// The screen for the widgets, by a person: all of them go there at once and keep their arrangement as far as it fits. One
    /// without room there keeps its wish, and stands on another screen or waits until there is room.
    /// </summary>
    /// <param name="id">Null for the main one, whichever it is</param>
    /// <param name="user">The account whose widgets are on the desktop: those of another go too, for when it is back</param>
    public void ChooseScreen(string? id, string? user, IReadOnlyList<ScreenArea> screens, bool iconsAtRight = false)
    {
        var chosen = WidgetScreens.Find(id, screens);
        if (id is not null && chosen is null) return;
        var seen = SeenBy(user);
        var groups = new[] { seen, Widgets.Except(seen).ToList() };
        // As they stand before the choice, which is where new ones would have gone
        var boxes = groups.Select(g => Boxes(g, screens, iconsAtRight)).ToList();
        (Screen, ScreenName) = (chosen?.Id, chosen?.Name);
        foreach (var (widgets, now) in groups.Zip(boxes))
        {
            // One that waits for room, or has had no place yet, takes a free one there
            foreach (var (widget, box) in widgets.Zip(now)) if (box is null) widget.Spot = null;
            var placed = widgets.Zip(now).Where(p => p.Second is not null).ToList();
            var spots = WidgetScreens.Move(placed.Select(p => (p.First.Size, p.Second!.Value)).ToList(), screens, chosen ?? WidgetPlacer.Main(screens), [], iconsAtRight, followsMain: Screen is null);
            foreach (var ((widget, _), (spot, _)) in placed.Zip(spots)) widget.Spot = spot;
        }
    }

    /// <summary>Some of the widgets to a screen, beside those that are there; where new ones go stays as it was.</summary>
    /// <returns>Those without room there: they stay where they are</returns>
    public IReadOnlyList<WidgetEntry> SendTo(IReadOnlyCollection<string> ids, ScreenArea to, string? user, IReadOnlyList<ScreenArea> screens, bool iconsAtRight = false)
    {
        var all = SeenBy(user).Zip(Boxes(SeenBy(user), screens, iconsAtRight), (w, box) => (Widget: w, Box: box)).ToList();
        var sent = all.Where(w => ids.Contains(w.Widget.Id)).ToList();
        var taken = all.Except(sent).Select(w => w.Box).OfType<PixelBox>().ToList();
        var placed = sent.Where(w => w.Box is not null).ToList();
        var spots = WidgetScreens.Move(placed.Select(w => (w.Widget.Size, w.Box!.Value)).ToList(), screens, to, taken, iconsAtRight, followsMain: Screen is null);
        var full = new List<WidgetEntry>();
        foreach (var ((widget, _), (spot, fits)) in placed.Zip(spots))
        {
            if (!fits)
            {
                full.Add(widget);
                continue;
            }

            widget.Spot = spot;
            taken.Add(WidgetPlacer.Place(spot, widget.Size, screens));
        }

        // One that has no place yet takes a free one
        foreach (var (widget, _) in sent.Where(w => w.Box is null))
        {
            if (WidgetPlacer.NextFree(widget.Size, to, taken, iconsAtRight) is { } free)
            {
                widget.Spot = WidgetPlacer.SpotOf(free, [to], followsMain: Screen is null);
                taken.Add(free);
            }
            else full.Add(widget);
        }

        return full;
    }

    /// <summary>Where these stand on the screens there are now; null for one without room.</summary>
    public IReadOnlyList<PixelBox?> Boxes(IReadOnlyList<WidgetEntry> widgets, IReadOnlyList<ScreenArea> screens, bool iconsAtRight = false) =>
        WidgetPlacer.Lay(widgets.Select(w => (w.Size, w.Spot, (PixelBox?)null)).ToList(), screens, iconsAtRight, WidgetScreens.Chosen(Screen, screens));

    /// <summary>
    /// Boards from before have the display's name in their places. Once its monitor is there they get its lasting id; those on the
    /// main one, when no other was chosen, belong to the main screen, whichever it is. True when anything changed.
    /// </summary>
    public bool Adopt(IReadOnlyList<ScreenArea> screens)
    {
        var changed = false;
        foreach (var widget in Widgets)
        {
            if (widget.Spot is not { Screen.Length: > 0 } spot || screens.Any(s => string.Equals(s.Id, spot.Screen, StringComparison.OrdinalIgnoreCase))) continue;
            if (WidgetScreens.Find(spot.Screen, screens) is not { } screen) continue;
            widget.Spot = WidgetPlacer.On(screen, followsMain: Screen is null, spot.FromRight, spot.FromBottom, spot.X, spot.Y);
            changed = true;
        }

        return changed;
    }

    /// <summary>What a set has, in the order it is laid out: small ones stand side by side.</summary>
    public static IReadOnlyList<(WidgetKind Kind, WidgetSize Size)> PartsOf(WidgetSet set) => set switch
    {
        WidgetSet.Essential => [(WidgetKind.Channel, WidgetSize.Medium), (WidgetKind.Latest, WidgetSize.Medium), (WidgetKind.Subscribers, WidgetSize.Small), (WidgetKind.Live, WidgetSize.Small)],
        WidgetSet.Analytics =>
        [
            (WidgetKind.Views, WidgetSize.Medium), (WidgetKind.Subscribers, WidgetSize.Small), (WidgetKind.WatchTime, WidgetSize.Small), (WidgetKind.Top, WidgetSize.Medium), (WidgetKind.Audience, WidgetSize.Medium),
        ],
        _ =>
        [
            (WidgetKind.Channel, WidgetSize.Medium), (WidgetKind.Views, WidgetSize.Medium), (WidgetKind.Subscribers, WidgetSize.Small), (WidgetKind.WatchTime, WidgetSize.Small),
            (WidgetKind.Latest, WidgetSize.Medium), (WidgetKind.Top, WidgetSize.Medium), (WidgetKind.Live, WidgetSize.Medium), (WidgetKind.Audience, WidgetSize.Medium),
        ],
    };

    /// <summary>What the period changes. The latest video and the live stream have their own times.</summary>
    public static bool HasPeriod(WidgetKind kind) => kind is not (WidgetKind.Latest or WidgetKind.Live);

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
            board.Widgets = (board.Widgets ?? []).Where(w => w is not null && Enum.IsDefined(w.Kind)).ToList();
            var ids = new HashSet<string>();
            foreach (var widget in board.Widgets)
            {
                widget.Channels = (widget.Channels ?? []).Where(c => !string.IsNullOrEmpty(c.Value)).ToDictionary();
                foreach (var (user, channel) in board.OldChannels ?? []) if (!string.IsNullOrEmpty(channel)) widget.Channels.TryAdd(user, channel);
                if (board.OldPeriod is { } period) widget.Period = period;
                if (!Periods.Contains(widget.Period)) widget.Period = AnalyticsRangePreset.Days28;
                if (string.IsNullOrEmpty(widget.Id) || !ids.Add(widget.Id)) ids.Add(widget.Id = WidgetEntry.NewId());
                if (!SizesOf(widget.Kind).Contains(widget.Size)) widget.Size = WidgetSize.Medium;
                if (widget.Spot is { } spot && !(double.IsFinite(spot.X) && double.IsFinite(spot.Y))) widget.Spot = null;
            }

            (board.OldChannels, board.OldPeriod) = (null, null);
            board.Opacity = Math.Clamp(board.Opacity, LeastOpacity, 100);
            return board;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new WidgetBoard();
        }
    }

    /// <summary>Anything else than a text there must not take the rest of the board with it.</summary>
    private sealed class TextOrNothing : JsonConverter<string?>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return reader.GetString() is { Length: > 0 } text ? text : null;
            reader.Skip();
            return null;
        }

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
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
