using System.Reflection;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Widgets;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

/// <summary>A clock that moves when told; its timers never fire by themselves.</summary>
public sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    private sealed class Silent : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public DateTimeOffset Now = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new Silent();
}

/// <summary>An API of which a test answers only what it needs.</summary>
public class Stub<T> : DispatchProxy where T : class
{
    private Func<string, object?[], object?> _answer = (_, _) => throw new NotSupportedException();

    public static T Of(Func<string, object?[], object?> answer)
    {
        var proxy = Create<T, Stub<T>>();
        ((Stub<T>)(object)proxy)._answer = answer;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!.Name, args ?? []);
}

/// <summary>A feed with its server and its clock.</summary>
public sealed class WidgetRig : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    public static readonly WidgetChannel One = new("c1", "Channel one", true, true);
    public static readonly WidgetChannel Two = new("c2", "Channel two", true, true);

    public readonly ManualTime Clock = new(Start);
    public readonly List<string> Asked = [];

    /// <summary>The same with the channel, and the days for what has a period</summary>
    public readonly List<string> AskedOf = [];
    public readonly WidgetFeed Feed;
    public Func<string, string, object> Answer;
    public long Videos = 12;
    public IReadOnlyList<DashboardVideo> Content = [new() { Id = "v1", Title = "Newest", IsPublic = true, DateCreated = Start.AddDays(-3) }];
    public List<StudioLiveStream> Streams = [];
    public StudioLiveStatus Air = StudioLiveStatus.Live;

    public WidgetRig()
    {
        Answer = Good;
        object? Reply(string part, string channel, AnalyticsDateWindow? days = null)
        {
            lock (Asked)
            {
                Asked.Add(part);
                AskedOf.Add($"{channel} {part}{(days is null ? "" : " " + ((int)(days.ToUtc - days.FromUtc).TotalDays + 1))}");
            }

            return Answer(part, channel);
        }

        var analytics = Stub<IStudioAnalyticsApi>.Of((method, args) => method switch
        {
            nameof(IStudioAnalyticsApi.GetChannelAnalyticsAsync) => As<StudioChannelAnalyticsData>(Reply(((AnalyticsDateWindow)args[1]!).DateTo == Today ? "period" : "before", (string)args[0]!, (AnalyticsDateWindow)args[1]!)),
            nameof(IStudioAnalyticsApi.GetTopContentAsync) => As<TopContentPage>(Reply("top", (string)args[0]!, (AnalyticsDateWindow)args[1]!)),
            nameof(IStudioAnalyticsApi.GetVideoAnalyticsAsync) => As<StudioVideoAnalyticsData>(Reply("video", (string)args[0]!)),
            _ => throw new NotSupportedException(method),
        });
        var content = Stub<IStudioDashboardApi>.Of((method, args) => method == nameof(IStudioDashboardApi.ListContentAsync)
            ? As<IReadOnlyList<DashboardVideo>>(Reply("newest", (string)args[0]!))
            : throw new NotSupportedException(method));
        var live = Stub<IStudioLiveApi>.Of((method, args) => method switch
        {
            nameof(IStudioLiveApi.ListLiveStreamsAsync) => As<StudioLivePage>(Reply("streams", (string)args[0]!)),
            nameof(IStudioLiveApi.GetLiveStateAsync) => As<StudioLiveState>(Reply("air", (string)args[1]!)),
            _ => throw new NotSupportedException(method),
        });
        Feed = new WidgetFeed(analytics, content, live, zone: TimeZoneInfo.Utc, clock: Clock, jitter: () => 0);
    }

    /// <summary>What a widget that follows Studio draws from.</summary>
    public WidgetSnapshot Current => Feed.Of(null, AnalyticsRangePreset.Days28);

    private string Today => Clock.Now.ToString("yyyy-MM-dd");

    private static Task<T> As<T>(object? answer) => answer switch
    {
        Task<T> later => later,
        Exception ex => Task.FromException<T>(ex),
        _ => Task.FromResult((T)answer!),
    };

    public object Good(string part, string channel) => part switch
    {
        "period" => new StudioChannelAnalyticsData { TotalViews = channel == "c1" ? 100 : 200, TotalVideos = Videos },
        "before" => new StudioChannelAnalyticsData { TotalViews = 50 },
        "top" => new TopContentPage([new TopContentItem { VideoId = "v1", Title = "Newest", Views = 9 }], null),
        "newest" => Content,
        "video" => new StudioVideoAnalyticsData { VideoId = "v1", Views = 7 },
        "streams" => new StudioLivePage(Streams.ToList(), null),
        _ => new StudioLiveState { Status = Air, Viewers = 3 },
    };

    public WidgetIdentity Me(string user = "u1", string open = "c1", params WidgetChannel[] channels) => new(WidgetSignIn.Ready, user, channels.Length == 0 ? [One, Two] : channels, open);

    public async Task<WidgetRig> With(WidgetPace pace, params WidgetKind[] kinds)
    {
        Want(pace, kinds);
        Feed.Use(Me());
        await Feed.TickAsync();
        return this;
    }

    public void Want(WidgetPace pace, params WidgetKind[] kinds) => Want(pace, kinds.Select(k => new WidgetWant(k, null, AnalyticsRangePreset.Days28)).ToArray());

    public void Want(WidgetPace pace, params WidgetWant[] wants) => Feed.Want(new WidgetAsk(wants, pace));

    public async Task<WidgetRig> With(WidgetPace pace, params WidgetWant[] wants)
    {
        Want(pace, wants);
        Feed.Use(Me());
        await Feed.TickAsync();
        return this;
    }

    /// <summary>What is asked for when this much time has passed.</summary>
    public async Task<string> Later(TimeSpan by)
    {
        Clock.Now += by;
        return await Now(() => Feed.TickAsync());
    }

    public async Task<string> Now(Func<Task> act)
    {
        Asked.Clear();
        AskedOf.Clear();
        await act();
        return string.Join(' ', Asked.Order());
    }

    public void Dispose() => Feed.Dispose();
}

public class WidgetFeedTests
{
    private static readonly WidgetKind[] Everything = Enum.GetValues<WidgetKind>();

    [Fact]
    public async Task One_answer_serves_all_the_widgets_that_share_it()
    {
        using var rig = await new WidgetRig().With(WidgetPaces.Default, WidgetKind.Channel, WidgetKind.Views, WidgetKind.Subscribers, WidgetKind.WatchTime, WidgetKind.Audience);
        Assert.Equal("before period", string.Join(' ', rig.Asked.Order()));
        Assert.Equal(100, rig.Current.Period.Value!.Data.TotalViews);
        Assert.Equal(50, rig.Current.Compared!.TotalViews);
        Assert.Equal(WidgetRig.Start, rig.Current.Period.At);
        Assert.False(rig.Current.Refreshing);
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(14)));
        Assert.Equal("period", await rig.Later(TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(WidgetPace.Minutes5, 5)]
    [InlineData(WidgetPace.Minutes15, 15)]
    [InlineData(WidgetPace.Minutes30, 30)]
    [InlineData(WidgetPace.Hour, 60)]
    public async Task Each_choice_is_the_time_between_two_requests(WidgetPace pace, int minutes)
    {
        using var rig = await new WidgetRig().With(pace, WidgetKind.Views);
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1)));
        Assert.Equal("period", await rig.Later(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Near_real_time_asks_every_minute_for_what_changes_fast_and_less_for_the_rest()
    {
        using var rig = new WidgetRig { Streams = [new() { Id = "s1", Status = StudioLiveStatus.Live }] };
        await rig.With(WidgetPace.NearRealTime, Everything);
        var hour = new List<string>();
        for (var at = TimeSpan.Zero; at < TimeSpan.FromHours(1); at += WidgetFeed.Pulse)
        {
            await rig.Later(WidgetFeed.Pulse);
            hour.AddRange(rig.Asked);
        }

        Assert.Equal(
            [("air", 60), ("newest", 12), ("period", 60), ("streams", 12), ("top", 4), ("video", 60)],
            hour.GroupBy(p => p).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Count())));
    }

    [Fact]
    public async Task Near_real_time_is_gentler_with_a_channel_of_many_videos()
    {
        using var rig = new WidgetRig { Videos = WidgetPaces.ManyVideos + 1 };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Views);
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(4)));
        Assert.Equal("period", await rig.Later(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Another_pace_applies_at_once()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Hour, WidgetKind.Views);
        rig.Clock.Now += TimeSpan.FromMinutes(6);
        rig.Want(WidgetPace.Minutes5, WidgetKind.Views);
        Assert.Equal("period", await rig.Now(() => rig.Feed.TickAsync()));
    }

    [Fact]
    public async Task Only_when_I_refresh_asks_once_and_then_never_by_itself()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Manual, WidgetKind.Views);
        Assert.Equal("", await rig.Later(TimeSpan.FromDays(2)));
        Assert.Equal("before period", await rig.Now(() => rig.Feed.RefreshAsync()));
        rig.Answer = (_, _) => new StudioApiException("no");
        rig.Clock.Now += TimeSpan.FromMinutes(1);
        await rig.Feed.RefreshAsync();
        Assert.True(rig.Current.Period.IsOld);
        Assert.Equal("", await rig.Later(TimeSpan.FromHours(3)));
        await rig.Feed.PauseAsync(WidgetPauses.Locked, true);
        await rig.Feed.PauseAsync(WidgetPauses.Locked, false);
        Assert.Equal("", await rig.Later(TimeSpan.Zero));
        rig.Want(WidgetPace.Hour, WidgetKind.Views);
        Assert.Equal("before period", await rig.Later(TimeSpan.Zero));
    }

    [Fact]
    public async Task Only_when_I_refresh_still_tries_again_while_there_is_nothing_to_show()
    {
        using var rig = new WidgetRig { Answer = (_, _) => new StudioApiException("no") };
        await rig.With(WidgetPace.Manual, WidgetKind.Audience);
        rig.Answer = rig.Good;
        Assert.Equal("period", await rig.Later(TimeSpan.FromSeconds(31)));
    }

    [Fact]
    public async Task Refresh_asks_now_but_not_twice_in_a_breath()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Hour, WidgetKind.Audience);
        rig.Clock.Now += TimeSpan.FromSeconds(5);
        Assert.Equal("", await rig.Now(() => rig.Feed.RefreshAsync()));
        rig.Clock.Now += TimeSpan.FromSeconds(6);
        Assert.Equal("period", await rig.Now(() => rig.Feed.RefreshAsync()));
    }

    [Fact]
    public async Task A_server_that_fails_is_asked_less_and_less_and_the_figures_stay_with_their_time()
    {
        using var rig = await new WidgetRig().With(WidgetPace.NearRealTime, WidgetKind.Audience);
        rig.Answer = (_, _) => new StudioApiException("no");
        await rig.Later(TimeSpan.FromMinutes(1));
        var waits = new List<double>();
        for (var i = 0; i < 7; i++)
        {
            waits.Add((rig.Feed.DueOf("c1", WidgetPart.Period)!.Value - rig.Clock.Now).TotalSeconds);
            Assert.Equal("period", await rig.Later(rig.Feed.DueOf("c1", WidgetPart.Period)!.Value - rig.Clock.Now));
        }

        Assert.Equal([30, 60, 120, 240, 480, 900, 900], waits);
        Assert.True(rig.Current.Period.IsOld);
        Assert.Equal(WidgetProblem.Failed, rig.Current.Period.Problem);
        Assert.Equal(WidgetRig.Start, rig.Current.Period.At);
        Assert.Equal(100, rig.Current.Period.Value!.Data.TotalViews);
    }

    [Fact]
    public async Task It_waits_as_long_as_the_server_says_even_when_a_person_asks()
    {
        using var rig = new WidgetRig { Answer = (_, _) => new RateLimitedException(TimeSpan.FromMinutes(5)) };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Audience);
        rig.Clock.Now += TimeSpan.FromMinutes(4);
        Assert.Equal("", await rig.Now(() => rig.Feed.RefreshAsync()));
        Assert.Equal("period", await rig.Later(TimeSpan.FromMinutes(1)));
        rig.Answer = (_, _) => new RateLimitedException(TimeSpan.FromDays(5));
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal(TimeSpan.FromHours(1), rig.Feed.DueOf("c1", WidgetPart.Period)!.Value - rig.Clock.Now);
    }

    [Theory]
    [InlineData(403, WidgetProblem.NoAccess)]
    [InlineData(404, WidgetProblem.ChannelGone)]
    [InlineData(500, WidgetProblem.Failed)]
    public async Task A_refusal_has_its_own_word_and_only_a_lapse_keeps_the_figures(int status, WidgetProblem expected)
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, WidgetKind.Audience);
        rig.Answer = (_, _) => new StudioApiException("no", status);
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal(expected, rig.Current.Period.Problem);
        Assert.Equal(expected == WidgetProblem.Failed, rig.Current.Period.Value != null);
    }

    [Fact]
    public async Task A_refused_sign_in_is_told_to_the_app_which_alone_signs_in()
    {
        using var rig = new WidgetRig { Answer = (_, _) => new AuthRequiredException("no") };
        var told = 0;
        rig.Feed.AuthRequired += (_, _) => told++;
        await rig.With(WidgetPace.Minutes5, WidgetKind.Audience);
        Assert.Equal(1, told);
        Assert.Equal(WidgetProblem.SignedOut, rig.Current.Period.Problem);
    }

    [Theory]
    [InlineData(WidgetSignIn.SignedOut)]
    [InlineData(WidgetSignIn.Expired)]
    [InlineData(WidgetSignIn.NoChannel)]
    public async Task Signing_out_clears_every_figure_at_once_and_asks_nothing_more(WidgetSignIn state)
    {
        using var rig = new WidgetRig { Streams = [new() { Id = "s1", Status = StudioLiveStatus.Live }] };
        await rig.With(WidgetPace.NearRealTime, Everything);
        rig.Feed.Use(new WidgetIdentity(state, state == WidgetSignIn.NoChannel ? "u1" : null, [], null));
        var empty = new WidgetSnapshot
        {
            Problem = state == WidgetSignIn.NoChannel ? WidgetProblem.NoChannel : WidgetProblem.SignedOut, Expired = state == WidgetSignIn.Expired,
        };
        Assert.Equal(empty, rig.Current);
        Assert.Equal("", await rig.Later(TimeSpan.FromHours(1)));
        Assert.Equal("", await rig.Now(() => rig.Feed.RefreshAsync()));
    }

    [Fact]
    public async Task An_answer_for_the_account_before_is_never_shown_to_the_next_one()
    {
        using var rig = new WidgetRig();
        var late = new TaskCompletionSource<StudioChannelAnalyticsData>();
        rig.Answer = (part, channel) => part == "period" && channel == "c1" ? late.Task : rig.Good(part, channel);
        rig.Want(WidgetPace.Minutes5, WidgetKind.Audience);
        rig.Feed.Use(rig.Me());
        var first = rig.Feed.TickAsync();
        rig.Feed.Use(rig.Me("u2", "c2", WidgetRig.Two));
        Assert.Null(rig.Current.Period.Value);
        await rig.Feed.TickAsync();
        late.SetResult(new StudioChannelAnalyticsData { TotalViews = 100 });
        await first;
        Assert.Equal(200, rig.Current.Period.Value!.Data.TotalViews);
        Assert.Equal("c2", rig.Current.Channel!.Id);
    }

    [Fact]
    public async Task The_chosen_channel_wins_over_the_open_one_and_says_when_it_is_gone()
    {
        using var rig = new WidgetRig();
        await rig.With(WidgetPace.Minutes5, new WidgetWant(WidgetKind.Audience, "c2", AnalyticsRangePreset.Days28));
        WidgetSnapshot Chosen() => rig.Feed.Of("c2", AnalyticsRangePreset.Days28);
        Assert.Equal(200, Chosen().Period.Value!.Data.TotalViews);
        rig.Feed.Use(rig.Me("u1", "c1", WidgetRig.One));
        Assert.Equal(WidgetProblem.ChannelGone, Chosen().Problem);
        Assert.Null(Chosen().Period.Value);
        Assert.Equal("", await rig.Later(TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task What_the_account_may_not_see_is_neither_asked_for_nor_kept()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, Everything);
        rig.Feed.Use(rig.Me("u1", "c1", WidgetRig.One with { SeesAnalytics = false }));
        Assert.Null(rig.Current.Period.Value);
        Assert.Null(rig.Current.Top.Value);
        Assert.Null(rig.Current.Video.Value);
        Assert.Equal("streams", await rig.Later(TimeSpan.FromHours(7)));
        rig.Feed.Use(rig.Me("u1", "c1", WidgetRig.One with { SeesLive = false }));
        Assert.Null(rig.Current.Streams.Value);
        Assert.DoesNotContain("streams", await rig.Later(TimeSpan.FromHours(7)));
    }

    [Fact]
    public async Task Another_period_of_a_widget_is_asked_for_and_the_one_before_dropped()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Hour, WidgetKind.Views, WidgetKind.Latest);
        rig.Want(WidgetPace.Hour, new WidgetWant(WidgetKind.Views, null, AnalyticsRangePreset.Days7), new WidgetWant(WidgetKind.Latest, null, AnalyticsRangePreset.Days28));
        Assert.Null(rig.Current.Period.Value);
        Assert.NotNull(rig.Current.Video.Value);
        Assert.Equal("before period", await rig.Later(TimeSpan.FromSeconds(1)));
        Assert.Equal("2026-12-17", rig.Feed.Of(null, AnalyticsRangePreset.Days7).Period.Value!.Window.DateFrom);
    }

    // ---- Several channels ----

    private static WidgetWant Of(WidgetKind kind, string channel, AnalyticsRangePreset period = AnalyticsRangePreset.Days28) => new(kind, channel, period);

    [Fact]
    public async Task Two_channels_side_by_side_are_never_mixed()
    {
        using var rig = new WidgetRig();
        // The first channel's answer comes after the second's
        var late = new TaskCompletionSource<StudioChannelAnalyticsData>();
        rig.Answer = (part, channel) => part == "period" && channel == "c1" ? late.Task : rig.Good(part, channel);
        rig.Want(WidgetPace.Minutes15, Of(WidgetKind.Views, "c1"), Of(WidgetKind.Views, "c2"));
        rig.Feed.Use(rig.Me());
        var asking = rig.Feed.TickAsync();
        for (var i = 0; i < 200 && rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value is null; i++) await Task.Delay(10);
        Assert.Equal(200, rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value!.Data.TotalViews);
        Assert.Null(rig.Feed.Of("c1", AnalyticsRangePreset.Days28).Period.Value);
        Assert.True(rig.Feed.Of("c1", AnalyticsRangePreset.Days28).Refreshing);
        late.SetResult(new StudioChannelAnalyticsData { TotalViews = 100 });
        await asking;
        Assert.Equal((100, 200), (rig.Feed.Of("c1", AnalyticsRangePreset.Days28).Period.Value!.Data.TotalViews, rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value!.Data.TotalViews));
        Assert.Equal(("Channel one", "Channel two"), (rig.Feed.Of("c1", AnalyticsRangePreset.Days28).Channel!.Name, rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Channel!.Name));
    }

    [Fact]
    public async Task One_request_per_channel_and_period_serves_every_widget_that_shows_it()
    {
        using var rig = new WidgetRig();
        // The last follows Studio, where the first channel is open: the same figures again
        await rig.With(WidgetPace.Minutes15, Of(WidgetKind.Views, "c1"), Of(WidgetKind.Channel, "c1"), Of(WidgetKind.WatchTime, "c1"), Of(WidgetKind.Views, "c1", AnalyticsRangePreset.Days7), Of(WidgetKind.Latest, "c1"),
            Of(WidgetKind.Latest, "c1", AnalyticsRangePreset.Days90), Of(WidgetKind.Audience, "c2"), new WidgetWant(WidgetKind.Subscribers, null, AnalyticsRangePreset.Days28));
        Assert.Equal(["c1 before 28", "c1 before 7", "c1 newest", "c1 period 28", "c1 period 7", "c1 video", "c2 period 28"], rig.AskedOf.Order());
    }

    [Fact]
    public async Task One_channel_that_fails_waits_alone()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, Of(WidgetKind.Audience, "c1"), Of(WidgetKind.Audience, "c2"));
        rig.Answer = (part, channel) => channel == "c1" ? new StudioApiException("no", 500) : rig.Good(part, channel);
        await rig.Later(TimeSpan.FromMinutes(5));
        var (one, two) = (rig.Feed.Of("c1", AnalyticsRangePreset.Days28), rig.Feed.Of("c2", AnalyticsRangePreset.Days28));
        Assert.True(one.Period.IsOld);
        Assert.Equal((WidgetProblem.None, rig.Clock.Now), (two.Period.Problem, two.Period.At));
        Assert.Equal(WidgetRig.Start, one.Period.At);
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal(["c1 period 28", "c2 period 28"], rig.AskedOf.Order());
    }

    [Fact]
    public async Task A_channel_that_does_not_answer_holds_nobody_up()
    {
        using var rig = new WidgetRig();
        var never = new TaskCompletionSource<StudioChannelAnalyticsData>();
        rig.Answer = (part, channel) => channel == "c1" && part is "period" or "before" ? never.Task : rig.Good(part, channel);
        rig.Want(WidgetPace.Minutes5, Enumerable.Range(0, 3).Select(i => Of(WidgetKind.Views, "c1", WidgetBoard.Periods[i])).Append(Of(WidgetKind.Audience, "c2")).ToArray());
        rig.Feed.Use(rig.Me());
        var asking = rig.Feed.TickAsync();
        for (var i = 0; i < 200 && rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value is null; i++) await Task.Delay(10);
        Assert.NotNull(rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value);
        Assert.Equal("period", await rig.Later(TimeSpan.FromMinutes(5)));
        Assert.Equal(["c2 period 28"], rig.AskedOf);
        never.SetResult(new StudioChannelAnalyticsData());
        await asking;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_channel_that_is_gone_or_not_allowed_any_more_takes_only_its_own_figures(bool gone)
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, Of(WidgetKind.Audience, "c1"), Of(WidgetKind.Audience, "c2"));
        rig.Feed.Use(gone ? rig.Me("u1", "c2", WidgetRig.Two) : rig.Me("u1", "c1", WidgetRig.One with { SeesAnalytics = false }, WidgetRig.Two));
        var one = rig.Feed.Of("c1", AnalyticsRangePreset.Days28);
        Assert.Equal((gone ? WidgetProblem.ChannelGone : WidgetProblem.None, null), (one.Problem, one.Period.Value));
        Assert.Equal(200, rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value!.Data.TotalViews);
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal(["c2 period 28"], rig.AskedOf);
    }

    [Fact]
    public async Task Another_account_or_none_clears_every_channel()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, Of(WidgetKind.Audience, "c1"), Of(WidgetKind.Audience, "c2"));
        // The next account has one of the same channels
        rig.Feed.Use(new WidgetIdentity(WidgetSignIn.Starting, "u2", [], null));
        rig.Feed.Use(rig.Me("u2", "c2", WidgetRig.Two));
        Assert.Null(rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Period.Value);
        Assert.Equal(WidgetProblem.ChannelGone, rig.Feed.Of("c1", AnalyticsRangePreset.Days28).Problem);
        await rig.Feed.TickAsync();
        rig.Feed.Use(new WidgetIdentity(WidgetSignIn.SignedOut, null, [], null));
        foreach (var channel in new[] { "c1", "c2", null }) Assert.Equal(new WidgetSnapshot { Problem = WidgetProblem.SignedOut }, rig.Feed.Of(channel, AnalyticsRangePreset.Days28));
    }

    [Fact]
    public async Task A_server_that_asks_for_quiet_is_left_alone_by_every_channel()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, Of(WidgetKind.Audience, "c1"), Of(WidgetKind.Top, "c2"));
        rig.Answer = (part, channel) => channel == "c1" ? new RateLimitedException(TimeSpan.FromMinutes(12)) : rig.Good(part, channel);
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(11)));
        Assert.Equal("", await rig.Now(() => rig.Feed.RefreshAsync()));
        // Both are asked at once now. Another plea for quiet could come before the second one is sent, and hold it back
        rig.Answer = rig.Good;
        Assert.Equal("period top", await rig.Later(TimeSpan.FromMinutes(1)));
        Assert.Equal(WidgetProblem.None, rig.Feed.Of("c2", AnalyticsRangePreset.Days28).Top.Problem);
    }

    [Fact]
    public async Task A_request_that_waits_for_its_turn_is_not_sent_once_the_server_asks_for_quiet()
    {
        using var rig = new WidgetRig();
        var sent = 0;
        TaskCompletionSource both = new();
        async Task<StudioChannelAnalyticsData> Quiet()
        {
            if (Interlocked.Increment(ref sent) == WidgetFeed.AtATimeOfOne) both.SetResult();
            await both.Task;
            throw new RateLimitedException(TimeSpan.FromMinutes(12));
        }

        rig.Answer = (_, _) => Quiet();
        rig.Want(WidgetPace.Minutes5, Enumerable.Range(0, WidgetFeed.AtATimeOfOne + 1).Select(i => Of(WidgetKind.Audience, "c1", WidgetBoard.Periods[i])).ToArray());
        rig.Feed.Use(rig.Me());
        await rig.Feed.TickAsync();
        Assert.Equal(WidgetFeed.AtATimeOfOne, rig.Asked.Count);
        rig.Answer = rig.Good;
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(11)));
        Assert.Equal("period period period", await rig.Later(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Refresh_on_one_widget_asks_for_its_own_figures_only()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Hour, Of(WidgetKind.Views, "c1"), Of(WidgetKind.Views, "c2"), Of(WidgetKind.Top, "c2"));
        rig.Clock.Now += TimeSpan.FromMinutes(1);
        await rig.Now(() => rig.Feed.RefreshAsync(Of(WidgetKind.Views, "c2")));
        Assert.Equal(["c2 before 28", "c2 period 28"], rig.AskedOf.Order());
    }

    [Fact]
    public async Task Many_channels_are_not_asked_for_at_once()
    {
        var channels = Enumerable.Range(1, 8).Select(i => new WidgetChannel("c" + i, "Channel " + i, true, true)).ToArray();
        using var rig = new WidgetRig();
        var (now, most, gate) = (0, 0, new object());
        rig.Answer = (part, channel) => part switch
        {
            "top" => Slowly<TopContentPage>(),
            "period" or "before" => Slowly<StudioChannelAnalyticsData>(),
            _ => rig.Good(part, channel),
        };
        rig.Want(WidgetPace.Minutes15, channels.SelectMany(c => new[] { Of(WidgetKind.Views, c.Id), Of(WidgetKind.Top, c.Id) }).ToArray());
        rig.Feed.Use(rig.Me("u1", "c1", channels));
        await rig.Feed.TickAsync();
        Assert.Equal(24, rig.Asked.Count);
        Assert.InRange(most, 2, WidgetFeed.AtATime);

        // Fifteen minutes on all of them are due together: a few each time
        rig.Answer = rig.Good;
        rig.Clock.Now += TimeSpan.FromMinutes(15);
        var each = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            await rig.Later(WidgetFeed.Pulse);
            each.Add(rig.Asked.Count);
        }

        Assert.Equal([WidgetFeed.Spread, WidgetFeed.Spread, 16 - 2 * WidgetFeed.Spread, 0], each);
        // From then on they come apart by themselves
        rig.Clock.Now += TimeSpan.FromMinutes(15) - 4 * WidgetFeed.Pulse;
        await rig.Later(WidgetFeed.Pulse);
        Assert.Equal(WidgetFeed.Spread, rig.Asked.Count);

        async Task<T> Slowly<T>() where T : class
        {
            lock (gate) most = Math.Max(most, ++now);
            await Task.Delay(20);
            lock (gate) now--;
            return typeof(T) == typeof(TopContentPage) ? (T)(object)new TopContentPage([], null) : (T)(object)new StudioChannelAnalyticsData { TotalVideos = 3 };
        }
    }

    /// <summary>What docs/STUDIO_WIDGETS.md says of an hour with every widget of each channel on the desktop, a stream on air on each.</summary>
    [Theory]
    [InlineData(WidgetPace.NearRealTime, 1, 208)]
    [InlineData(WidgetPace.NearRealTime, 3, 624)]
    [InlineData(WidgetPace.NearRealTime, 8, 1664)]
    [InlineData(WidgetPace.Minutes15, 1, 24)]
    [InlineData(WidgetPace.Minutes15, 3, 72)]
    [InlineData(WidgetPace.Minutes15, 8, 192)]
    public async Task An_hour_of_requests_grows_with_the_channels_not_with_the_widgets(WidgetPace pace, int count, int expected)
    {
        var channels = Enumerable.Range(1, count).Select(i => new WidgetChannel("c" + i, "Channel " + i, true, true)).ToArray();
        using var rig = new WidgetRig { Streams = [new() { Id = "s1", Status = StudioLiveStatus.Live }] };
        // Each twice, as two sizes of it would be
        rig.Want(pace, channels.SelectMany(c => Everything.Concat(Everything).Select(k => Of(k, c.Id))).ToArray());
        rig.Feed.Use(rig.Me("u1", "c1", channels));
        await rig.Feed.TickAsync();
        // The first requests all came together; an hour once they are spread
        for (var at = TimeSpan.Zero; at < TimeSpan.FromHours(1); at += WidgetFeed.Pulse) await rig.Later(WidgetFeed.Pulse);
        var asked = 0;
        var most = 0;
        for (var at = TimeSpan.Zero; at < TimeSpan.FromHours(1); at += WidgetFeed.Pulse)
        {
            await rig.Later(WidgetFeed.Pulse);
            asked += rig.Asked.Count;
            most = Math.Max(most, rig.Asked.Count);
        }

        Assert.True(asked <= expected && asked >= expected * 0.9, $"{asked} requests, not about {expected}");
        Assert.True(most <= WidgetFeed.Spread, $"{most} at once");
    }

    [Fact]
    public async Task Nobody_looking_means_nothing_asked_and_the_first_look_brings_it_up_to_date()
    {
        using var rig = await new WidgetRig().With(WidgetPace.NearRealTime, WidgetKind.Audience);
        rig.Feed.Run(true);
        await rig.Feed.PauseAsync(WidgetPauses.Locked, true);
        await rig.Feed.PauseAsync(WidgetPauses.ScreenOff, true);
        Assert.Equal("", await rig.Later(TimeSpan.FromHours(2)));
        Assert.Equal("", await rig.Now(() => rig.Feed.PauseAsync(WidgetPauses.ScreenOff, false)));
        Assert.Equal("period", await rig.Now(() => rig.Feed.PauseAsync(WidgetPauses.Locked, false)));
    }

    [Fact]
    public async Task After_midnight_the_period_is_a_new_one()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Hour, WidgetKind.Views);
        await rig.Later(TimeSpan.FromMinutes(11 * 60 + 50));
        Assert.Equal("before period", await rig.Later(TimeSpan.FromMinutes(11)));
        Assert.Equal("2026-12-24", rig.Current.Period.Value!.Window.DateTo);
        Assert.NotNull(rig.Current.Compared);
    }

    [Fact]
    public async Task The_newest_public_video_is_the_latest_and_a_private_one_is_not_named()
    {
        using var rig = new WidgetRig { Content = [new() { Id = "p1", Title = "Private", IsPublic = false }, new() { Id = "v1", Title = "Newest", IsPublic = true }] };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Latest);
        Assert.Equal("v1", rig.Current.Newest.Value!.Video!.Id);
        rig.Content = [new() { Id = "v2", Title = "Newer", IsPublic = true }];
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal("v2", rig.Current.Newest.Value!.Video!.Id);
        Assert.Equal("v2", rig.Current.Video.Value!.VideoId);
    }

    [Fact]
    public async Task A_channel_without_videos_is_not_asked_again_and_again()
    {
        using var rig = new WidgetRig { Content = [] };
        await rig.With(WidgetPace.Minutes15, WidgetKind.Latest);
        Assert.Null(rig.Current.Newest.Value!.Video);
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(10)));
        Assert.Equal("newest", await rig.Later(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task What_is_on_air_is_watched_closely_and_its_end_reads_the_list_again()
    {
        var on = new StudioLiveStream { Id = "s1", Status = StudioLiveStatus.Live };
        var next = new StudioLiveStream { Id = "s2", Status = StudioLiveStatus.Scheduled, ScheduledStartTime = WidgetRig.Start.AddDays(1) };
        using var rig = new WidgetRig { Streams = [on, next] };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Live);
        Assert.Equal(3, rig.Current.Air.Value!.Viewers);
        rig.Air = StudioLiveStatus.Ended;
        rig.Streams = [next];
        await rig.Later(TimeSpan.FromMinutes(1));
        Assert.Equal("streams", await rig.Later(TimeSpan.FromSeconds(5)));
        Assert.Null(rig.Current.Streams.Value!.OnAir);
        Assert.Equal("s2", rig.Current.Streams.Value.Next!.Id);
        Assert.Null(rig.Current.Air.Value);
    }

    [Fact]
    public async Task A_scheduled_stream_is_watched_from_ten_minutes_before_it_begins()
    {
        using var rig = new WidgetRig { Streams = [new() { Id = "s2", Status = StudioLiveStatus.Scheduled, ScheduledStartTime = WidgetRig.Start.AddMinutes(20) }], Air = StudioLiveStatus.Scheduled };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Live);
        Assert.Equal("", await rig.Later(TimeSpan.FromMinutes(4)));
        Assert.Contains("air", await rig.Later(TimeSpan.FromMinutes(7)));
    }

    [Fact]
    public async Task Started_without_a_network_it_says_so_until_the_account_is_known()
    {
        using var rig = new WidgetRig();
        rig.Want(WidgetPace.Minutes5, WidgetKind.Audience);
        rig.Feed.Use(new WidgetIdentity(WidgetSignIn.Unreachable, "u1", [], null));
        Assert.Equal(WidgetProblem.Offline, rig.Current.Problem);
        rig.Feed.Use(rig.Me());
        Assert.Equal(WidgetProblem.None, rig.Current.Problem);
        Assert.Equal("period", await rig.Now(() => rig.Feed.TickAsync()));
    }

    [Theory]
    [InlineData(null, WidgetPace.Minutes15)]
    [InlineData("", WidgetPace.Minutes15)]
    [InlineData("Weekly", WidgetPace.Minutes15)]
    [InlineData("99", WidgetPace.Minutes15)]
    [InlineData("NearRealTime", WidgetPace.NearRealTime)]
    [InlineData("Manual", WidgetPace.Manual)]
    public void An_unknown_choice_is_the_default_which_is_never_near_real_time(string? saved, WidgetPace expected) => Assert.Equal(expected, WidgetPaces.Parse(saved));
}
