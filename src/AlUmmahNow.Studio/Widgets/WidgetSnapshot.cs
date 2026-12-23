using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>A channel the account works in, and what it may see of it, as the app's own pages have it.</summary>
/// <param name="SeesAnalytics">The Analytics page is there for this channel</param>
/// <param name="SeesLive">The Live page is there for this channel</param>
public sealed record WidgetChannel(string Id, string Name, bool SeesAnalytics, bool SeesLive);

public enum WidgetSignIn
{
    /// <summary>The app is still reading the account.</summary>
    Starting,
    SignedOut,

    /// <summary>The session ended: the account has to sign in again.</summary>
    Expired,
    NoChannel,

    /// <summary>The channels could not be read.</summary>
    Unreachable,
    Ready,
}

/// <summary>Who is signed in, as the app's shell has it. The widgets never sign in, refresh a token or read one.</summary>
/// <param name="OpenChannel">The channel open in Studio</param>
public sealed record WidgetIdentity(WidgetSignIn State, string? UserId, IReadOnlyList<WidgetChannel> Channels, string? OpenChannel)
{
    public static readonly WidgetIdentity Starting = new(WidgetSignIn.Starting, null, Array.Empty<WidgetChannel>(), null);
}

/// <summary>What the widgets on the desktop need.</summary>
/// <param name="ChannelId">The channel chosen for them; null follows Studio</param>
public sealed record WidgetAsk(IReadOnlyCollection<WidgetKind> Kinds, string? ChannelId, AnalyticsRangePreset Period, WidgetPace Pace);

/// <summary>What stands between a widget and fresh figures.</summary>
public enum WidgetProblem
{
    None,
    SignedOut,
    NoChannel,

    /// <summary>The chosen channel is not among the account's any more.</summary>
    ChannelGone,
    NoAccess,
    Offline,
    Failed,
}

/// <summary>One part's last good answer and when it came, and what went wrong since, if anything.</summary>
public sealed record WidgetPiece<T>(T? Value, DateTimeOffset? At, WidgetProblem Problem) where T : class
{
    public static readonly WidgetPiece<T> Waiting = new(null, null, WidgetProblem.None);

    /// <summary>There are figures, and the last request for newer ones failed.</summary>
    public bool IsOld => Value != null && Problem != WidgetProblem.None;
}

/// <summary>A channel's analytics with the days they are for.</summary>
public sealed record WidgetPeriod(AnalyticsDateWindow Window, StudioChannelAnalyticsData Data);

/// <summary>The newest public video; <see cref="Video"/> is null for a channel without one.</summary>
public sealed record WidgetNewest(DashboardVideo? Video);

public sealed record WidgetVideo(string VideoId, StudioVideoAnalyticsData Data);

public sealed record WidgetTop(IReadOnlyList<TopContentItem> Items);

/// <summary>The stream on air, else the next one scheduled; both null when there is none.</summary>
public sealed record WidgetStreams(StudioLiveStream? OnAir, StudioLiveStream? Next);

/// <summary>What every widget draws from. It never changes, so any thread may read it.</summary>
public sealed record WidgetSnapshot
{
    /// <summary>What is the matter with all of them: signed out, no channel, the channel gone.</summary>
    public WidgetProblem Problem { get; init; }

    /// <summary>The session ended, rather than the person signing out.</summary>
    public bool Expired { get; init; }
    public WidgetChannel? Channel { get; init; }
    public AnalyticsRangePreset Range { get; init; } = AnalyticsRangePreset.Days28;
    public bool Refreshing { get; init; }

    public WidgetPiece<WidgetPeriod> Period { get; init; } = WidgetPiece<WidgetPeriod>.Waiting;
    public WidgetPiece<WidgetPeriod> Before { get; init; } = WidgetPiece<WidgetPeriod>.Waiting;
    public WidgetPiece<WidgetTop> Top { get; init; } = WidgetPiece<WidgetTop>.Waiting;
    public WidgetPiece<WidgetNewest> Newest { get; init; } = WidgetPiece<WidgetNewest>.Waiting;
    public WidgetPiece<WidgetVideo> Video { get; init; } = WidgetPiece<WidgetVideo>.Waiting;
    public WidgetPiece<WidgetStreams> Streams { get; init; } = WidgetPiece<WidgetStreams>.Waiting;
    public WidgetPiece<StudioLiveState> Air { get; init; } = WidgetPiece<StudioLiveState>.Waiting;

    /// <summary>The period before, when it is the one right before <see cref="Period"/>: figures of other days are not compared.</summary>
    public StudioChannelAnalyticsData? Compared =>
        Period.Value is { } now && Before.Value is { } before && before.Window.ToUtc.AddDays(1) == now.Window.FromUtc ? before.Data : null;
}
