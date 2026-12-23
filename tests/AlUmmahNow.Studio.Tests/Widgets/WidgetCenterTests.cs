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
    private bool _down;

    public WidgetCenterTests()
    {
        _store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        _transport.Responses["get_ChannelAccessList"] = _ => _down ? throw new StudioApiException("down") : FakeTransport.Json(new
        {
            data = _accounts.ActiveId == "u2"
                ? new object[] { Row("c9", "Second", "owner") }
                : new object[] { Row("c1", "Noor", "owner"), Row("c2", "Team", "editor", "video.edit") },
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

    private WidgetCenter Make() => new(_shell, new AnalyticsViewModel(_shell, new StudioApiClient(_transport)), _rig.Feed, _settings, _store, Board, "en", act => act(), _rig.Clock);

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
        _center.Remove(WidgetKind.Views);
        _center.Remove(WidgetKind.Live);
        Assert.False(_rig.Feed.Running);
    }

    [Fact]
    public async Task The_channel_is_the_one_open_in_Studio_until_another_is_chosen_and_the_choice_is_the_accounts_own()
    {
        _center.Add(WidgetKind.Views);
        await StartAsync();
        Assert.Equal("c1", _center.Scene.Snapshot.Channel?.Id);
        _shell.SelectChannel(_shell.Channels[1]);
        Assert.Equal("c2", _center.Scene.Snapshot.Channel?.Id);
        Assert.False(_center.Scene.Snapshot.Channel!.SeesAnalytics);
        _center.ChooseChannel("c1");
        Assert.Equal("c1", _center.Scene.Snapshot.Channel?.Id);

        await _shell.SwitchAccountAsync("u2");
        Assert.Equal("c9", _center.Scene.Snapshot.Channel?.Id);
        Assert.Null(_center.Scene.ChannelId);
        await _shell.SwitchAccountAsync("u1");
        Assert.Equal("c1", _center.Scene.ChannelId);
    }

    [Fact]
    public async Task During_a_switch_the_last_accounts_channel_is_neither_shown_nor_asked_for()
    {
        _center.Add(WidgetKind.Views);
        await StartAsync();
        await Until(() => _rig.Feed.Current is { Refreshing: false, Period.Value: not null });
        _rig.Asked.Clear();
        var hold = new TaskCompletionSource();
        _transport.Waits = hold.Task;
        var switching = _shell.SwitchAccountAsync("u2");
        await _rig.Feed.TickAsync();
        Assert.Null(_center.Scene.Snapshot.Channel);
        Assert.Null(_center.Scene.Snapshot.Period.Value);
        Assert.Empty(_center.Scene.Channels);
        Assert.Empty(_rig.Asked);
        hold.SetResult();
        await switching;
        Assert.Equal("c9", _center.Scene.Snapshot.Channel?.Id);
    }

    [Fact]
    public async Task Signing_out_clears_the_figures_and_the_accounts_choice_at_once()
    {
        _accounts.Saved.RemoveAll(a => a.UserId == "u2");
        _center.Add(WidgetKind.Views);
        await StartAsync();
        _center.ChooseChannel("c1");
        await Until(() => _rig.Feed.Current.Period.Value != null);
        Assert.Contains("c1", File.ReadAllText(Board));
        await _shell.SignOutAsync("u1");
        var now = _center.Scene.Snapshot;
        Assert.Equal(WidgetProblem.SignedOut, now.Problem);
        Assert.False(now.Expired);
        Assert.Null(now.Period.Value);
        Assert.Null(now.Channel);
        Assert.DoesNotContain("u1", File.ReadAllText(Board));
        Assert.DoesNotContain("c1", File.ReadAllText(Board));
    }

    [Fact]
    public async Task Before_the_accounts_are_read_nobody_is_said_to_be_signed_out()
    {
        _center.Add(WidgetKind.Views);
        Assert.Equal(WidgetProblem.None, _center.Scene.Snapshot.Problem);
        _accounts.Saved.Clear();
        _accounts.ActiveId = null;
        await StartAsync();
        Assert.Equal(WidgetProblem.SignedOut, _center.Scene.Snapshot.Problem);
    }

    [Fact]
    public async Task A_refused_sign_in_asks_the_app_to_sign_in_again_and_says_so_on_the_desktop()
    {
        _center.Add(WidgetKind.Views);
        _rig.Answer = (_, _) => new AlUmmahNow.CoreBridge.AuthRequiredException("no");
        await StartAsync();
        await Until(() => _shell.State == ShellState.NeedsReauth);
        Assert.Equal(ShellState.NeedsReauth, _shell.State);
        Assert.True(_center.Scene.Snapshot is { Problem: WidgetProblem.SignedOut, Expired: true });
    }

    [Fact]
    public async Task A_computer_that_starts_without_a_network_reads_the_channels_when_it_has_one()
    {
        _down = true;
        _center.Add(WidgetKind.Views);
        await StartAsync();
        Assert.Equal(WidgetProblem.Offline, _center.Scene.Snapshot.Problem);
        _center.Wake();
        Assert.Equal(WidgetProblem.Offline, _center.Scene.Snapshot.Problem);
        _down = false;
        _center.Wake();
        Assert.Equal(ShellState.Ready, _shell.State);
        Assert.Equal("c1", _center.Scene.Snapshot.Channel?.Id);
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
        _center.Resize(WidgetKind.Live, WidgetSize.Small);
        _center.ChoosePeriod(AnalyticsRangePreset.Days365);
        Assert.Equal(AnalyticsRangePreset.Days28, _center.Scene.Period);
        _center.ChoosePeriod(AnalyticsRangePreset.Days90);
        _center.SetOpacity(10);
        _center.Move(WidgetKind.Live, new WidgetSpot { Screen = "one", X = 5 });
        var saved = WidgetBoard.Load(Board);
        Assert.Equal((WidgetSize.Small, AnalyticsRangePreset.Days90, WidgetBoard.LeastOpacity, "one"), (saved.Widgets[0].Size, saved.Period, saved.Opacity, saved.Widgets[0].Spot!.Screen));
        _center.PlaceAgain();
        Assert.Null(_center.Scene.Places.Single().Spot);
    }
}
