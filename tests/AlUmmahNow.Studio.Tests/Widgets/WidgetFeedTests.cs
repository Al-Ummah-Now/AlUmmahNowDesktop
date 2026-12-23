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
    public readonly WidgetFeed Feed;
    public Func<string, string, object> Answer;
    public long Videos = 12;
    public IReadOnlyList<DashboardVideo> Content = [new() { Id = "v1", Title = "Newest", IsPublic = true, DateCreated = Start.AddDays(-3) }];
    public List<StudioLiveStream> Streams = [];
    public StudioLiveStatus Air = StudioLiveStatus.Live;

    public WidgetRig()
    {
        Answer = Good;
        object? Reply(string part, string channel)
        {
            lock (Asked) Asked.Add(part);
            return Answer(part, channel);
        }

        var analytics = Stub<IStudioAnalyticsApi>.Of((method, args) => method switch
        {
            nameof(IStudioAnalyticsApi.GetChannelAnalyticsAsync) => As<StudioChannelAnalyticsData>(Reply(((AnalyticsDateWindow)args[1]!).DateTo == Today ? "period" : "before", (string)args[0]!)),
            nameof(IStudioAnalyticsApi.GetTopContentAsync) => As<TopContentPage>(Reply("top", (string)args[0]!)),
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

    public void Want(WidgetPace pace, params WidgetKind[] kinds) => Feed.Want(new WidgetAsk(kinds, null, AnalyticsRangePreset.Days28, pace));

    /// <summary>What is asked for when this much time has passed.</summary>
    public async Task<string> Later(TimeSpan by)
    {
        Clock.Now += by;
        return await Now(() => Feed.TickAsync());
    }

    public async Task<string> Now(Func<Task> act)
    {
        Asked.Clear();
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
        Assert.Equal(100, rig.Feed.Current.Period.Value!.Data.TotalViews);
        Assert.Equal(50, rig.Feed.Current.Compared!.TotalViews);
        Assert.Equal(WidgetRig.Start, rig.Feed.Current.Period.At);
        Assert.False(rig.Feed.Current.Refreshing);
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
        for (var minute = 0; minute < 60; minute++)
        {
            await rig.Later(TimeSpan.FromMinutes(1));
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
        Assert.Equal("before period", await rig.Now(rig.Feed.RefreshAsync));
        rig.Answer = (_, _) => new StudioApiException("no");
        rig.Clock.Now += TimeSpan.FromMinutes(1);
        await rig.Feed.RefreshAsync();
        Assert.True(rig.Feed.Current.Period.IsOld);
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
        Assert.Equal("", await rig.Now(rig.Feed.RefreshAsync));
        rig.Clock.Now += TimeSpan.FromSeconds(6);
        Assert.Equal("period", await rig.Now(rig.Feed.RefreshAsync));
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
            waits.Add((rig.Feed.DueOf(WidgetPart.Period) - rig.Clock.Now).TotalSeconds);
            Assert.Equal("period", await rig.Later(rig.Feed.DueOf(WidgetPart.Period) - rig.Clock.Now));
        }

        Assert.Equal([30, 60, 120, 240, 480, 900, 900], waits);
        Assert.True(rig.Feed.Current.Period.IsOld);
        Assert.Equal(WidgetProblem.Failed, rig.Feed.Current.Period.Problem);
        Assert.Equal(WidgetRig.Start, rig.Feed.Current.Period.At);
        Assert.Equal(100, rig.Feed.Current.Period.Value!.Data.TotalViews);
    }

    [Fact]
    public async Task It_waits_as_long_as_the_server_says_even_when_a_person_asks()
    {
        using var rig = new WidgetRig { Answer = (_, _) => new RateLimitedException(TimeSpan.FromMinutes(5)) };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Audience);
        rig.Clock.Now += TimeSpan.FromMinutes(4);
        Assert.Equal("", await rig.Now(rig.Feed.RefreshAsync));
        Assert.Equal("period", await rig.Later(TimeSpan.FromMinutes(1)));
        rig.Answer = (_, _) => new RateLimitedException(TimeSpan.FromDays(5));
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal(TimeSpan.FromHours(1), rig.Feed.DueOf(WidgetPart.Period) - rig.Clock.Now);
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
        Assert.Equal(expected, rig.Feed.Current.Period.Problem);
        Assert.Equal(expected == WidgetProblem.Failed, rig.Feed.Current.Period.Value != null);
    }

    [Fact]
    public async Task A_refused_sign_in_is_told_to_the_app_which_alone_signs_in()
    {
        using var rig = new WidgetRig { Answer = (_, _) => new AuthRequiredException("no") };
        var told = 0;
        rig.Feed.AuthRequired += (_, _) => told++;
        await rig.With(WidgetPace.Minutes5, WidgetKind.Audience);
        Assert.Equal(1, told);
        Assert.Equal(WidgetProblem.SignedOut, rig.Feed.Current.Period.Problem);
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
        Assert.Equal(empty, rig.Feed.Current);
        Assert.Equal("", await rig.Later(TimeSpan.FromHours(1)));
        Assert.Equal("", await rig.Now(rig.Feed.RefreshAsync));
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
        Assert.Null(rig.Feed.Current.Period.Value);
        late.SetResult(new StudioChannelAnalyticsData { TotalViews = 100 });
        await first;
        Assert.Equal(200, rig.Feed.Current.Period.Value!.Data.TotalViews);
        Assert.Equal("c2", rig.Feed.Current.Channel!.Id);
    }

    [Fact]
    public async Task The_chosen_channel_wins_over_the_open_one_and_says_when_it_is_gone()
    {
        using var rig = new WidgetRig();
        rig.Feed.Want(new WidgetAsk([WidgetKind.Audience], "c2", AnalyticsRangePreset.Days28, WidgetPace.Minutes5));
        rig.Feed.Use(rig.Me());
        await rig.Feed.TickAsync();
        Assert.Equal(200, rig.Feed.Current.Period.Value!.Data.TotalViews);
        rig.Feed.Use(rig.Me("u1", "c1", WidgetRig.One));
        Assert.Equal(WidgetProblem.ChannelGone, rig.Feed.Current.Problem);
        Assert.Null(rig.Feed.Current.Period.Value);
        Assert.Equal("", await rig.Later(TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task What_the_account_may_not_see_is_neither_asked_for_nor_kept()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Minutes5, Everything);
        rig.Feed.Use(rig.Me("u1", "c1", WidgetRig.One with { SeesAnalytics = false }));
        Assert.Null(rig.Feed.Current.Period.Value);
        Assert.Null(rig.Feed.Current.Top.Value);
        Assert.Null(rig.Feed.Current.Video.Value);
        Assert.Equal("streams", await rig.Later(TimeSpan.FromHours(7)));
        rig.Feed.Use(rig.Me("u1", "c1", WidgetRig.One with { SeesLive = false }));
        Assert.Null(rig.Feed.Current.Streams.Value);
        Assert.DoesNotContain("streams", await rig.Later(TimeSpan.FromHours(7)));
    }

    [Fact]
    public async Task Another_period_drops_the_figures_of_the_one_before()
    {
        using var rig = await new WidgetRig().With(WidgetPace.Hour, WidgetKind.Views, WidgetKind.Latest);
        rig.Feed.Want(new WidgetAsk([WidgetKind.Views, WidgetKind.Latest], null, AnalyticsRangePreset.Days7, WidgetPace.Hour));
        Assert.Null(rig.Feed.Current.Period.Value);
        Assert.NotNull(rig.Feed.Current.Video.Value);
        Assert.Equal("before period", await rig.Later(TimeSpan.FromSeconds(1)));
        Assert.Equal("2026-12-17", rig.Feed.Current.Period.Value!.Window.DateFrom);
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
        Assert.Equal("2026-12-24", rig.Feed.Current.Period.Value!.Window.DateTo);
        Assert.NotNull(rig.Feed.Current.Compared);
    }

    [Fact]
    public async Task The_newest_public_video_is_the_latest_and_a_private_one_is_not_named()
    {
        using var rig = new WidgetRig { Content = [new() { Id = "p1", Title = "Private", IsPublic = false }, new() { Id = "v1", Title = "Newest", IsPublic = true }] };
        await rig.With(WidgetPace.NearRealTime, WidgetKind.Latest);
        Assert.Equal("v1", rig.Feed.Current.Newest.Value!.Video!.Id);
        rig.Content = [new() { Id = "v2", Title = "Newer", IsPublic = true }];
        await rig.Later(TimeSpan.FromMinutes(5));
        Assert.Equal("v2", rig.Feed.Current.Newest.Value!.Video!.Id);
        Assert.Equal("v2", rig.Feed.Current.Video.Value!.VideoId);
    }

    [Fact]
    public async Task A_channel_without_videos_is_not_asked_again_and_again()
    {
        using var rig = new WidgetRig { Content = [] };
        await rig.With(WidgetPace.Minutes15, WidgetKind.Latest);
        Assert.Null(rig.Feed.Current.Newest.Value!.Video);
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
        Assert.Equal(3, rig.Feed.Current.Air.Value!.Viewers);
        rig.Air = StudioLiveStatus.Ended;
        rig.Streams = [next];
        await rig.Later(TimeSpan.FromMinutes(1));
        Assert.Equal("streams", await rig.Later(TimeSpan.FromSeconds(5)));
        Assert.Null(rig.Feed.Current.Streams.Value!.OnAir);
        Assert.Equal("s2", rig.Feed.Current.Streams.Value.Next!.Id);
        Assert.Null(rig.Feed.Current.Air.Value);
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
        Assert.Equal(WidgetProblem.Offline, rig.Feed.Current.Problem);
        rig.Feed.Use(rig.Me());
        Assert.Equal(WidgetProblem.None, rig.Feed.Current.Problem);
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
