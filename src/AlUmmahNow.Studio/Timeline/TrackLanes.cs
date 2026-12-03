namespace AlUmmahNow.Studio.Timeline;

/// <summary>What a lane of the editor's timeline holds.</summary>
public enum LaneKind
{
    Video,
    Audio,

    /// <summary>Titles and lower thirds (19.5): blocks of their own, under the sound.</summary>
    Titles,
}

/// <summary>One lane under the ruler: its clips' blocks fill <see cref="Top"/> to <see cref="Bottom"/>.</summary>
public readonly record struct Lane(LaneKind Kind, double Top, double Height)
{
    public double Bottom => Top + Height;
}

/// <summary>
/// The editor's lanes, in the look of the first Timeline picture: a label column (an icon and the lane's name) beside
/// the lanes, a Video lane of clip blocks and an Audio lane with each clip's waveform, under the ruler. Both platforms
/// draw from these numbers, so their timelines match.
/// </summary>
public static class TrackLanes
{
    /// <summary>The label column beside the lanes (at the page's start side).</summary>
    public const double LabelWidth = 96;

    public const double Gap = 10;

    /// <summary>A clip block's height, as in the first picture.</summary>
    public const double ClipHeight = 54;

    /// <summary>A title block's height: one line of its text.</summary>
    public const double TitleHeight = 40;

    /// <summary>Under the last lane: room for the selected block's edge, and no empty band.</summary>
    public const double Foot = 6;

    /// <summary>A block's name sits at its top start corner; its length under it.</summary>
    public const double TextInset = 8;

    public const double NameTop = 6;
    public const double LengthTop = 30;

    /// <summary>A video block's teal, from its top to its foot.</summary>
    public static readonly (double R, double G, double B) VideoTop = (0.122, 0.298, 0.376);

    public static readonly (double R, double G, double B) VideoFoot = (0.067, 0.200, 0.267);

    /// <summary>The Video lane, then the Audio lane, under the ruler; with <paramref name="titles"/>, the Titles lane last.</summary>
    public static IReadOnlyList<Lane> Layout(bool titles = false)
    {
        var lanes = new List<Lane>();
        var top = TimelineRuler.Height + Gap;
        foreach (var kind in titles ? new[] { LaneKind.Video, LaneKind.Audio, LaneKind.Titles } : new[] { LaneKind.Video, LaneKind.Audio })
        {
            var height = kind == LaneKind.Titles ? TitleHeight : ClipHeight;
            lanes.Add(new Lane(kind, top, height));
            top += height + Gap;
        }

        return lanes;
    }

    /// <summary>The timeline's whole height: the ruler, the lanes, and a small foot.</summary>
    public static double Height(IReadOnlyList<Lane> lanes) => lanes.Count == 0 ? TimelineRuler.Height : lanes[^1].Bottom + Foot;

    /// <summary>The lane at <paramref name="y"/>, counting half the gap on each side as its own; null on the ruler.</summary>
    public static Lane? At(IReadOnlyList<Lane> lanes, double y)
    {
        foreach (var lane in lanes)
        {
            if (y >= lane.Top - (Gap / 2) && y < lane.Bottom + (Gap / 2)) return lane;
        }

        return null;
    }

    public static Lane Of(IReadOnlyList<Lane> lanes, LaneKind kind) => lanes.First(l => l.Kind == kind);
}
