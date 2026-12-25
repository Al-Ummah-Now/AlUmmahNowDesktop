using System.Collections.Concurrent;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Widgets;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

/// <summary>The widgets with the app around them: its accounts, its settings, and the board's file.</summary>
public sealed class WidgetCenterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("widget-center").FullName;
    private readonly WidgetRig _rig = new();
    private readonly FakeTransport _transport = new();
    private readonly FakeAccounts _accounts = new();
    private readonly AppSettings _settings = new();
    private readonly SettingsStore _store;
    private readonly StudioShellViewModel _shell;
    private readonly WidgetCenter _center;
    private bool _down, _left;

    /// <summary>The app's window thread. What the feed's own threads send there must be run by the test, one after the other.</summary>
    private Action<Action> _onUi = act => act();

    public WidgetCenterTests()
    {
        _store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        _transport.Responses["get_ChannelAccessList"] = _ => _down ? throw new StudioApiException("down") : FakeTransport.Json(new
        {
            data = _accounts.ActiveId == "u2"
                ? new object[] { Row("c9", "Second", "owner") }
                : new object[] { Row("c1", "Noor", "owner"), Row("c2", "Team", "editor", "video.edit"), Row("c3", "Huda", "owner") }.Where(r => !_left || !r.ToString()!.Contains("c3")).ToArray(),
        });
        _accounts.Saved.Add(new StudioAccount("u1", null, "Noor", null, null, false));
        _accounts.Saved.Add(new StudioAccount("u2", null, "Second", null, null, false));
        _accounts.ActiveId = "u1";
        var api = new StudioApiClient(_transport);
        _shell = new StudioShellViewModel(_accounts, api);
        _center = Make();
    }

    private string Board => Path.Combine(_folder, "widgets.json");

    private static object Row(string id, string name, string role, params string[] can) => new { id, userId = "o", name, isMain = false, role, capabilities = can };

    /// <summary>The only widget there is.</summary>
    private WidgetPlace One => _center.Scene.Places.Single();
    private WidgetSnapshot Now => One.Snapshot;
    private WidgetPlace Of(string channel, WidgetKind kind = WidgetKind.Views) => _center.Scene.Places.Single(p => p.ChannelId == channel && p.Kind == kind);

    private WidgetCenter Make() => new(_shell, new AnalyticsViewModel(_shell, new StudioApiClient(_transport)), _rig.Feed, _settings, _store, Board, "en", act => _onUi(act), _rig.Clock)
    {
        Room = () => (_screens, false),
    };

    private IReadOnlyList<ScreenArea> _screens = [new("A", new PixelBox(0, 0, 2560, 1392), 1, true)];

    /// <summary>The feed asks on its own threads.</summary>
    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    private async Task StartAsync()
    {
        await _shell.InitializeAsync();
        _center.ShellStarted();
    }

    public void Dispose()
    {
        _center.Dispose();
        _rig.Dispose();
        TempFolder.Delete(_folder);
    }

    [Fact]
    public async Task Nothing_is_asked_for_until_a_widget_is_on_the_desktop()
    {
        await StartAsync();
        Assert.False(_center.Any);
        Assert.False(_rig.Feed.Running);
        _center.Add(WidgetKind.Views);
        Assert.True(_center.Any);
        Assert.True(_rig.Feed.Running);
        _center.Set(WidgetSwitch.Hidden, true);
        Assert.False(_rig.Feed.Running);
        // Adding one is asking to see it
        _center.Add(WidgetKind.Live);
        Assert.True(_rig.Feed.Running);
        _center.Remove(_center.Scene.Places[0].Id);
        _center.Remove(One.Id);
        Assert.False(_rig.Feed.Running);
    }

    [Fact]
    public async Task The_channel_is_the_one_open_in_Studio_until_another_is_chosen_and_the_choice_is_the_accounts_own()
    {
        _center.Add(WidgetKind.Views);
        await StartAsync();
        Assert.Equal("c1", Now.Channel?.Id);
        _shell.SelectChannel(_shell.Channels[1]);
        Assert.Equal("c2", Now.Channel?.Id);
        Assert.False(Now.Channel!.SeesAnalytics);
        _center.ChooseChannel(One.Id, "c1");
        Assert.Equal("c1", Now.Channel?.Id);

        await _shell.SwitchAccountAsync("u2");
        Assert.Equal("c9", Now.Channel?.Id);
        Assert.Null(One.ChannelId);
        await _shell.SwitchAccountAsync("u1");
        Assert.Equal("c1", One.ChannelId);
    }

    [Fact]
    public async Task During_a_switch_the_last_accounts_channel_is_neither_shown_nor_asked_for()
    {
        _center.Add(WidgetKind.Views);
        await StartAsync();
        await Until(() => Now is { Refreshing: false, Period.Value: not null });
        _rig.Asked.Clear();
        var hold = new TaskCompletionSource();
        _transport.Waits = hold.Task;
        var switching = _shell.SwitchAccountAsync("u2");
        await _rig.Feed.TickAsync();
        Assert.Null(Now.Channel);
        Assert.Null(Now.Period.Value);
        Assert.Empty(_center.Scene.Channels);
        Assert.Empty(_rig.Asked);
        hold.SetResult();
        await switching;
        Assert.Equal("c9", Now.Channel?.Id);
    }

    [Fact]
    public async Task Signing_out_clears_the_figures_and_the_accounts_choice_at_once()
    {
        _accounts.Saved.RemoveAll(a => a.UserId == "u2");
        _center.Add(WidgetKind.Views);
        await StartAsync();
        _center.ChooseChannel(One.Id, "c1");
        await Until(() => Now.Period.Value != null);
        Assert.Contains("\"c1\"", File.ReadAllText(Board));
        await _shell.SignOutAsync("u1");
        var now = Now;
        Assert.Equal(WidgetProblem.SignedOut, now.Problem);
        Assert.False(now.Expired);
        Assert.Null(now.Period.Value);
        Assert.Null(now.Channel);
        Assert.DoesNotContain("u1", File.ReadAllText(Board));
        Assert.DoesNotContain("\"c1\"", File.ReadAllText(Board));
    }

    [Fact]
    public async Task Before_the_accounts_are_read_nobody_is_said_to_be_signed_out()
    {
        _center.Add(WidgetKind.Views);
        Assert.Equal(WidgetProblem.None, Now.Problem);
        _accounts.Saved.Clear();
        _accounts.ActiveId = null;
        await StartAsync();
        Assert.Equal(WidgetProblem.SignedOut, Now.Problem);
    }

    [Fact]
    public async Task A_refused_sign_in_asks_the_app_to_sign_in_again_and_says_so_on_the_desktop()
    {
        _center.Add(WidgetKind.Views);
        _rig.Answer = (_, _) => new AlUmmahNow.CoreBridge.AuthRequiredException("no");
        // Both requests of the widget are refused, each on a thread of its own
        ConcurrentQueue<Action> posted = new();
        _onUi = posted.Enqueue;
        await StartAsync();
        await Until(() =>
        {
            while (posted.TryDequeue(out var act)) act();
            return _shell.State == ShellState.NeedsReauth;
        });
        Assert.Equal(ShellState.NeedsReauth, _shell.State);
        Assert.True(Now is { Problem: WidgetProblem.SignedOut, Expired: true });
    }

    [Fact]
    public async Task A_computer_that_starts_without_a_network_reads_the_channels_when_it_has_one()
    {
        _down = true;
        _center.Add(WidgetKind.Views);
        await StartAsync();
        Assert.Equal(WidgetProblem.Offline, Now.Problem);
        _center.Wake();
        Assert.Equal(WidgetProblem.Offline, Now.Problem);
        _down = false;
        _center.Wake();
        Assert.Equal(ShellState.Ready, _shell.State);
        Assert.Equal("c1", Now.Channel?.Id);
    }

    [Fact]
    public void The_pace_is_saved_in_the_settings_and_applies_at_once()
    {
        Assert.Equal(WidgetPace.Minutes15, _center.Pace);
        var told = 0;
        _center.Changed += (_, _) => told++;
        _center.Pace = WidgetPace.NearRealTime;
        Assert.True(told > 0);
        Assert.Equal(nameof(WidgetPace.NearRealTime), _store.Load().WidgetPace);
        // As after an update of the app: another run reads the same file
        Assert.Equal(WidgetPace.NearRealTime, WidgetPaces.Parse(_store.Load().WidgetPace));
        _settings.WidgetPace = "EverySecond";
        Assert.Equal(WidgetPaces.Default, _center.Pace);
    }

    [Fact]
    public async Task A_second_copy_of_the_app_leaves_the_widgets_to_the_first()
    {
        _center.Add(WidgetKind.Views);
        await StartAsync();
        _center.Activate(false);
        Assert.False(_center.Any);
        Assert.False(_rig.Feed.Running);
        // What the other copy chose
        var board = WidgetBoard.Load(Board);
        board.Widgets.Add(new WidgetEntry { Kind = WidgetKind.Top });
        board.Save(Board);
        _center.Activate(true);
        _center.Reload();
        Assert.Equal(new[] { WidgetKind.Views, WidgetKind.Top }, _center.Scene.Places.Select(p => p.Kind));
    }

    [Fact]
    public void The_board_keeps_only_what_makes_sense()
    {
        _center.Add(WidgetKind.Live, WidgetSize.Large);
        Assert.Equal(WidgetSize.Medium, _center.Scene.Places.Single().Size);
        _center.Resize(One.Id, WidgetSize.Small);
        _center.ChoosePeriod(One.Id, AnalyticsRangePreset.Days365);
        Assert.Equal(AnalyticsRangePreset.Days28, One.Period);
        _center.ChoosePeriod(One.Id, AnalyticsRangePreset.Days90);
        _center.SetOpacity(10);
        _center.Move(One.Id, new WidgetSpot { Screen = "one", X = 5 });
        var saved = WidgetBoard.Load(Board);
        Assert.Equal((WidgetSize.Small, AnalyticsRangePreset.Days90, WidgetBoard.LeastOpacity, "one"), (saved.Widgets[0].Size, saved.Widgets[0].Period, saved.Opacity, saved.Widgets[0].Spot!.Screen));
        _center.PlaceAgain();
        Assert.Equal((24d, 24d), (One.Spot!.X, One.Spot.Y));
    }

    // ---- Several channels ----

    [Fact]
    public async Task The_same_widget_for_two_channels_has_each_ones_own_figures()
    {
        await StartAsync();
        _rig.Answer = (part, channel) => part == "period" ? new StudioChannelAnalyticsData { TotalViews = channel == "c1" ? 100 : 300 } : _rig.Good(part, channel);
        _center.Add(WidgetKind.Views, WidgetSize.Medium, "c1");
        _center.Add(WidgetKind.Views, WidgetSize.Small, "c3");
        _center.ChoosePeriod(Of("c3").Id, AnalyticsRangePreset.Days7);
        await Until(() => _center.Scene.Places.All(p => p.Snapshot.Period.Value != null));
        var (one, three) = (Of("c1"), Of("c3"));
        Assert.Equal((100, "Noor", 28), (one.Snapshot.Period.Value!.Data.TotalViews, one.Snapshot.Channel!.Name, Days(one)));
        Assert.Equal((300, "Huda", 7), (three.Snapshot.Period.Value!.Data.TotalViews, three.Snapshot.Channel!.Name, Days(three)));
        // Which channel is open in Studio is nothing to them
        _shell.SelectChannel(_shell.Channels[1]);
        Assert.Equal(("c1", "c3"), (Of("c1").Snapshot.Channel!.Id, Of("c3").Snapshot.Channel!.Id));
        Assert.True(_center.Scene.Several);

        static int Days(WidgetPlace p) => (int)(p.Snapshot.Period.Value!.Window.ToUtc - p.Snapshot.Period.Value.Window.FromUtc).TotalDays + 1;
    }

    [Fact]
    public async Task A_channel_that_is_left_empties_its_own_widgets_and_no_others()
    {
        await StartAsync();
        _center.Add(WidgetKind.Views, WidgetSize.Medium, "c1");
        _center.Add(WidgetKind.Views, WidgetSize.Medium, "c3");
        await Until(() => _center.Scene.Places.All(p => p.Snapshot.Period.Value != null));
        _left = true;
        await _shell.RetryAsync();
        await Until(() => Of("c3").Snapshot.Problem == WidgetProblem.ChannelGone);
        Assert.Null(Of("c3").Snapshot.Period.Value);
        await Until(() => Of("c1").Snapshot is { Problem: WidgetProblem.None, Period.Value: not null });
        var groups = _center.Scene.Groups;
        Assert.Equal(["c1", null], groups.Select(g => g.Channel?.Id));
        Assert.All(groups, g => Assert.False(g.Follows));
    }

    [Fact]
    public async Task Another_account_and_signing_out_clear_the_figures_of_all_channels()
    {
        await StartAsync();
        _center.Add(WidgetSet.Analytics, "c1");
        _center.Add(WidgetSet.Analytics, "c3");
        await Until(() => _center.Scene.Places.All(p => p.Snapshot is { Refreshing: false } s && (s.Period.Value ?? (object?)s.Top.Value) != null));
        var hold = new TaskCompletionSource();
        _transport.Waits = hold.Task;
        var switching = _shell.SwitchAccountAsync("u2");
        Assert.All(_center.Scene.Places, p => Assert.Equal(new WidgetSnapshot(), p.Snapshot));
        hold.SetResult();
        await switching;
        // Its own channel, once each
        Assert.Equal(5, _center.Scene.Places.Count);
        Assert.All(_center.Scene.Places, p => Assert.Equal("c9", p.Snapshot.Channel!.Id));
        await _shell.SwitchAccountAsync("u1");
        Assert.Equal(10, _center.Scene.Places.Count);
    }

    [Fact]
    public async Task A_set_brings_what_is_missing_together_and_leaves_what_was_arranged_by_hand()
    {
        await StartAsync();
        _center.Add(WidgetKind.Views, WidgetSize.Large, "c1");
        var mine = new WidgetSpot { Screen = "A", X = 700, Y = 300 };
        _center.Move(One.Id, mine);
        _center.ChoosePeriod(One.Id, AnalyticsRangePreset.Days90);
        var before = One;
        _center.Add(WidgetSet.Everything, "c1");
        Assert.Equal(8, _center.Scene.Places.Count);
        var after = Of("c1");
        Assert.Equal((before.Id, before.Size, before.Period), (after.Id, after.Size, after.Period));
        Assert.Same(mine, after.Spot);
        Apart();

        // All of it is there: once more adds nothing
        Assert.Empty(_center.Missing(WidgetSet.Everything, "c1"));
        _center.Add(WidgetSet.Everything, "c1");
        _center.Add(WidgetSet.Essential, "c1");
        Assert.Equal(8, _center.Scene.Places.Count);
        _center.Add(WidgetSet.Everything, "c3");
        Assert.Equal(16, _center.Scene.Places.Count);
        Apart();
        Assert.Equal(16, WidgetBoard.Load(Board).Widgets.Count);
        // A channel of which this account may see nothing has nothing to add
        Assert.Empty(_center.Missing(WidgetSet.Everything, "c2"));
    }

    [Fact]
    public async Task On_a_smaller_screen_a_set_comes_smaller_rather_than_over_the_others()
    {
        _screens = [new("A", new PixelBox(0, 0, 1920, 1032), 1, true)];
        await StartAsync();
        _center.Add(WidgetSet.Everything, "c1");
        Assert.All(_center.Scene.Places.Zip(WidgetBoard.PartsOf(WidgetSet.Everything)), p => Assert.Equal(p.Second, (p.First.Kind, p.First.Size)));
        _center.Add(WidgetSet.Everything, "c3");
        Assert.Equal(16, _center.Scene.Places.Count);
        Assert.All(_center.Scene.Places, p => Assert.NotNull(p.Spot));
        Apart();
    }

    [Fact]
    public async Task Arranging_again_puts_each_channels_widgets_together()
    {
        await StartAsync();
        foreach (var kind in new[] { WidgetKind.Views, WidgetKind.Top, WidgetKind.Channel })
            foreach (var channel in new[] { "c3", "c1" }) _center.Add(kind, WidgetSize.Medium, channel);
        _center.PlaceAgain();
        Apart();
        foreach (var group in _center.Scene.Groups) Assert.Single(group.Places.Select(p => p.Spot!.X).Distinct());
        Assert.Equal(["c1", "c3"], _center.Scene.Groups.Select(g => g.Channel!.Id));
    }

    [Fact]
    public void One_without_a_free_place_says_that_it_waits()
    {
        _center.Add(WidgetKind.Views);
        var told = 0;
        _center.Changed += (_, _) => told++;
        _center.Wait(new HashSet<string> { One.Id });
        _center.Wait(new HashSet<string> { One.Id });
        Assert.Equal((true, 1), (One.Waits, told));
        _center.Wait(new HashSet<string>());
        Assert.False(One.Waits);
    }

    // ---- The screen ----

    private static readonly ScreenArea Desk = WidgetScreenTests.Monitor("desk", 0, 0, 2560, 1440, main: true), Side = WidgetScreenTests.Monitor("side", -1920, 200, 1920, 1080);

    private void Connect(params ScreenArea[] screens)
    {
        _screens = WidgetScreens.Numbered(screens);
        _center.LookAtScreens();
    }

    private IEnumerable<string> On() => _center.Scene.Places.Select(p => WidgetPlacer.ScreenOf(WidgetPlacer.Place(p.Spot!, p.Size, _screens), _screens).Id);

    private WidgetScene Asked(Action<WidgetCenter> ask)
    {
        ask(_center);
        return _center.Scene;
    }

    [Fact]
    public async Task A_set_and_arranging_again_use_the_chosen_screen()
    {
        Connect(Desk, Side);
        await StartAsync();
        _center.Add(WidgetSet.Essential, "c1");
        Assert.All(On(), id => Assert.Equal("desk", id));
        Assert.All(_center.Scene.Places, p => Assert.Equal("", p.Spot!.Screen));
        _center.ChooseScreen("side");
        Assert.All(On(), id => Assert.Equal("side", id));
        _center.Add(WidgetSet.Essential, "c3");
        Assert.All(On(), id => Assert.Equal("side", id));
        Apart();
        _center.PlaceAgain();
        Assert.All(On(), id => Assert.Equal("side", id));
        Apart();
        Assert.Equal(("side", "Name of side", 0, 0), (_center.Scene.Screen, _center.Scene.ScreenName, _center.Scene.Elsewhere, _center.Scene.NoRoom));
        Assert.Equal("side", WidgetBoard.Load(Board).Screen);
    }

    [Fact]
    public async Task A_set_without_room_on_the_chosen_screen_goes_to_another_and_the_page_says_so()
    {
        var tiny = WidgetScreenTests.Monitor("tiny", 2560, 0, 700, 400);
        Connect(Desk, tiny);
        await StartAsync();
        _center.ChooseScreen("tiny");
        _center.Add(WidgetSet.Essential, "c1");
        Assert.All(On(), id => Assert.Equal("desk", id));
        Assert.Equal(4, _center.Scene.Elsewhere);
        Assert.Equal("This screen is full. On another screen for now: 4.", WidgetScreenWords.Note(_center.Scene, new AlUmmahNow.App.I18n.Localizer("en")));
        // Where a person puts one is where it belongs
        _center.Move(_center.Scene.Places[0].Id, _center.Scene.Places[0].Spot!);
        Assert.Equal(3, _center.Scene.Elsewhere);
        _center.ChooseScreen(null);
        Assert.Null(WidgetScreenWords.Note(_center.Scene, new AlUmmahNow.App.I18n.Localizer("en")));
    }

    [Fact]
    public async Task While_the_chosen_screen_is_away_nothing_is_saved_for_the_main_one()
    {
        Connect(Desk, Side);
        await StartAsync();
        _center.Add(WidgetSet.Essential, "c1");
        _center.ChooseScreen("side");
        var before = _center.Scene.Places.Select(p => p.Spot).ToList();
        Connect(Desk with { Id = "desk" }, WidgetScreenTests.Monitor("third", 2560, 0, 1920, 1080));
        Assert.True(_center.Scene.ScreenAway);
        Assert.Equal("Name of side isn't connected. Your widgets are on the main screen until it is back.", WidgetScreenWords.Note(_center.Scene, new AlUmmahNow.App.I18n.Localizer("en")));
        Assert.Equal(before, _center.Scene.Places.Select(p => p.Spot));
        Assert.All(On(), id => Assert.Equal("desk", id));
        // New ones have no place of their own yet, so they go to the chosen screen when it is back
        _center.Add(WidgetSet.Essential, "c3");
        Assert.Equal(4, _center.Scene.Places.Count(p => p.Spot is null));
        Assert.Equal("side", _center.Scene.Screen);
        Connect(Desk, Side);
        Assert.Equal((false, 0, 0), (_center.Scene.ScreenAway, _center.Scene.Elsewhere, _center.Scene.NoRoom));
        Assert.All(_center.Read(b => b.Boxes(b.Widgets, _screens)), b => Assert.Equal("side", WidgetPlacer.ScreenOf(b!.Value, _screens).Id));
    }

    [Fact]
    public async Task The_widgets_of_one_channel_go_to_a_screen_and_the_others_stay()
    {
        Connect(Desk, Side);
        await StartAsync();
        _center.Add(WidgetSet.Essential, "c1");
        _center.Add(WidgetSet.Essential, "c3");
        var theirs = _center.Scene.Groups.Single(g => g.Channel!.Id == "c3").Places.Select(p => p.Id).ToList();
        // Lock is for dragging, not for what is asked for in words
        _center.Set(WidgetSwitch.Locked, true);
        Assert.Empty(_center.SendTo(theirs, "side"));
        Assert.All(_center.Scene.Places.Zip(On()), p => Assert.Equal(p.First.ChannelId == "c3" ? "side" : "desk", p.Second));
        Assert.Null(_center.Scene.Screen);
        Apart();
        Assert.Empty(_center.SendTo(theirs, "gone"));
    }

    [Fact]
    public async Task One_that_does_not_fit_stays_and_is_named()
    {
        Connect(Desk, WidgetScreenTests.Monitor("tiny", 2560, 0, 300, 300));
        await StartAsync();
        _center.Add(WidgetSet.Essential, "c1");
        Assert.Equal([WidgetKind.Latest], _center.SendTo([Of("c1", WidgetKind.Latest).Id], "tiny"));
        Assert.All(On(), id => Assert.Equal("desk", id));
        var tiny = _screens[1];
        Assert.Equal("Screen 2 is full. Latest video stays where it was.", WidgetScreenWords.Full(tiny, [WidgetKind.Latest], new("en")));
        Assert.Equal("Screen 2 is full. These stay where they were: Views, Audience.", WidgetScreenWords.Full(tiny, [WidgetKind.Views, WidgetKind.Audience], new("en")));
    }

    [Fact]
    public void It_is_told_once_when_the_screens_change()
    {
        Connect(Desk);
        var told = 0;
        _center.Changed += (_, _) => told++;
        Assert.False(_center.LookAtScreens());
        Connect(Desk, Side);
        // None for a moment, while Windows changes them
        Connect();
        Assert.Equal((1, 2), (told, _center.Scene.Screens.Count));
        Assert.Null(Asked(c => c.ChooseScreen("nowhere")).Screen);
    }

    [Fact]
    public void Places_from_before_get_the_monitors_lasting_id_in_the_file()
    {
        var side = Side with { Device = @"\\.\DISPLAY2" };
        _center.Add(WidgetKind.Views);
        _center.Move(One.Id, new WidgetSpot { Screen = side.Device, X = 24, Y = 24 });
        Connect(Desk, side);
        Assert.Equal("side", WidgetBoard.Load(Board).Widgets.Single().Spot!.Screen);
    }

    private void Apart()
    {
        var boxes = _center.Scene.Places.Select(p => WidgetPlacer.Place(p.Spot!, p.Size, _screens)).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var k = 0; k < i; k++) Assert.False(boxes[i].Overlaps(boxes[k]), $"{_center.Scene.Places[i].Kind} and {_center.Scene.Places[k].Kind}");
    }
}
