namespace AlUmmahNow.Studio.Widgets;

/// <summary>What a press on a part of a widget does.</summary>
public enum WidgetAction
{
    None,
    Refresh,

    /// <summary>The page its figures come from.</summary>
    Open,
    Menu,

    /// <summary>One video's analytics: the pressed one.</summary>
    OpenVideo,
    OpenStudio,
    OpenUploads,
    OpenLive,
}

/// <summary>A small drawn sign. Shapes, not glyphs: the font has no icons.</summary>
public enum WidgetSign
{
    None,
    Channel,
    Eye,
    People,
    Watch,
    Film,
    Rank,
    Air,
    Globe,
    Up,
    Down,
    Level,
    Clock,
    Warning,
    Offline,
    Lock,
    Key,
    Calendar,
}

public enum WidgetTone
{
    Quiet,
    Good,
    Bad,
}

/// <summary>The one number of a widget, large, with what follows it smaller: "K", «ألف مشاهدة», "hr".</summary>
public sealed record WidgetHeadline(string Number, string After = "");

/// <summary>The second thing a widget says: a short figure with its sign, and a line that explains it.</summary>
public sealed record WidgetAside(WidgetSign Sign, string Figure, WidgetTone Tone, string Caption);

/// <summary>The days, as bars or as a line. The last one is today, which is not over.</summary>
public sealed record WidgetChart(IReadOnlyList<double> Values, bool Bars, string From, string To)
{
    /// <summary>The busiest day's figure, the period before included: the end of the scale</summary>
    public string? Top { get; init; }

    /// <summary>The same days of the period before, on the same scale</summary>
    public IReadOnlyList<double>? Before { get; init; }

    /// <summary>A line across at the average day</summary>
    public double? Average { get; init; }

    /// <summary>Between the first day and the last under the chart, when there is room; names the dotted line when there is one</summary>
    public string? Middle { get; init; }
}

public sealed record WidgetStat(string Label, string Value, string? Note = null, WidgetSign Sign = WidgetSign.None, WidgetTone Tone = WidgetTone.Quiet);

/// <summary>A line of a list. <see cref="Share"/> is 0 to 1 of all of them.</summary>
public sealed record WidgetRow(string Name, string Value, double Share, string? Note = null);

public sealed record WidgetGroup(string Title, IReadOnlyList<WidgetRow> Rows);

/// <summary>A video with its picture.</summary>
/// <param name="VideoId">Null when it is not to be opened</param>
/// <param name="Value">Its views, for a screen reader</param>
/// <param name="Note">The line under the title</param>
/// <param name="Hidden">A private one: neither its title nor its picture is on the desktop</param>
public sealed record WidgetClip(string? VideoId, Uri? Picture, string Title, string Value, string? Note = null, bool Hidden = false);

/// <summary>In place of figures: what is the matter, and what to do about it.</summary>
public sealed record WidgetMessage(WidgetSign Sign, string Title, string Body, string? Button = null, WidgetAction Action = WidgetAction.None);

/// <summary>When the figures are from. <see cref="Long"/> is said where there is room.</summary>
public sealed record WidgetStamp(WidgetSign Sign, string Text, string Long);

/// <summary>Whose numbers these are, when the account has several channels.</summary>
/// <param name="Line">Under the label: the channel's name, or the period where the label is the name</param>
/// <param name="Initials">In place of its logo until that is there</param>
public sealed record WidgetOwnerLine(string Line, Uri? Logo, string Initials);

/// <summary>
/// One widget's content, worded and formatted, ready to be drawn anywhere: on the desktop, in the app's preview, in a picture.
/// Without a <see cref="Message"/> and not <see cref="Loading"/>, what is set is drawn.
/// </summary>
public sealed record WidgetFace(WidgetKind Kind, WidgetSize Size, bool RightToLeft, string Label, string Context)
{
    /// <summary>The context with the channel's name, where there is room for it</summary>
    public string? LongContext { get; init; }
    public WidgetOwnerLine? Owner { get; init; }
    public WidgetStamp? Stamp { get; init; }

    /// <summary>On air: the red word at the top</summary>
    public string? OnAir { get; init; }
    public WidgetHeadline? Headline { get; init; }

    /// <summary>What the headline counts, under it, where the label does not say it</summary>
    public string? HeadlineNote { get; init; }
    public WidgetAside? Aside { get; init; }
    public WidgetChart? Chart { get; init; }
    public IReadOnlyList<WidgetStat> Stats { get; init; } = [];

    /// <summary>What the chart shows and of which days, where the label does not say it</summary>
    public string? ChartTitle { get; init; }
    public string? ChartSpan { get; init; }
    public IReadOnlyList<WidgetGroup> Groups { get; init; } = [];
    public IReadOnlyList<WidgetClip> Clips { get; init; } = [];

    /// <summary>A line of its own under the headline: a stream's title</summary>
    public string? Line { get; init; }

    /// <summary>Under it, quieter</summary>
    public string? Note { get; init; }
    public WidgetMessage? Message { get; init; }
    public bool Loading { get; init; }

    /// <summary>All of it in words, for screen readers and as the window's name</summary>
    public string Spoken { get; init; } = "";
}
