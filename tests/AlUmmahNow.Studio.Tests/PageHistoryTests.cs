using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>The header's Back and Forward (owner 2026-12-07): the page history and how the Studio pages follow it.</summary>
public sealed class PageHistoryTests
{
    private static bool All(string _) => true;

    [Fact]
    public void StartsOnTheFirstPageWithNothingBehindOrAhead()
    {
        var h = new PageHistory("videos");
        Assert.Equal(new[] { "videos" }, h.Entries);
        Assert.Equal("videos", h.Here);
        Assert.Null(h.BackTarget(All, "videos"));
        Assert.Null(h.ForwardTarget(All, "videos"));
        Assert.Null(new PageHistory().Here);
    }

    [Fact]
    public void VisitsFollowOneAnotherAndTheSamePageTwiceIsOneEntry()
    {
        var h = new PageHistory("videos");
        Assert.True(h.Visit("live"));
        Assert.False(h.Visit("live"));
        Assert.True(h.Visit("videos"));
        Assert.False(h.Visit(""));
        Assert.Equal(new[] { "videos", "live", "videos" }, h.Entries);
        Assert.Equal(2, h.Index);
    }

    [Fact]
    public void BackAndForwardWalkTheHistoryWithoutAddingToIt()
    {
        var h = new PageHistory("a");
        h.Visit("b");
        h.Visit("c");
        Assert.Equal("b", h.Back(All, "c"));
        Assert.Equal("a", h.Back(All, "b"));
        Assert.Null(h.Back(All, "a"));
        Assert.Equal(0, h.Index);
        Assert.Equal("b", h.Forward(All, "a"));
        Assert.Equal("c", h.Forward(All, "b"));
        Assert.Null(h.Forward(All, "c"));
        Assert.Equal(new[] { "a", "b", "c" }, h.Entries);
    }

    [Fact]
    public void OpeningAPageAfterGoingBackDropsWhatWasAhead()
    {
        var h = new PageHistory("a");
        h.Visit("b");
        h.Visit("c");
        h.Back(All, "c");
        h.Back(All, "b");
        h.Visit("d");
        Assert.Equal(new[] { "a", "d" }, h.Entries);
        Assert.Null(h.ForwardTarget(All, "d"));
        Assert.Equal("a", h.BackTarget(All, "d"));
    }

    [Fact]
    public void OpeningThePageYouWentBackToKeepsWhatIsAhead()
    {
        var h = new PageHistory("a");
        h.Visit("b");
        h.Back(All, "b");
        Assert.False(h.Visit("a"));
        Assert.Equal("b", h.ForwardTarget(All, "a"));
    }

    [Fact]
    public void RemembersTheLastFiftyPages()
    {
        var h = new PageHistory("p0");
        for (var i = 1; i < 80; i++) h.Visit("p" + i);
        Assert.Equal(PageHistory.Capacity, h.Entries.Count);
        Assert.Equal("p30", h.Entries[0]);
        Assert.Equal("p79", h.Here);
        Assert.Equal(PageHistory.Capacity - 1, h.Index);
        var steps = 0;
        var at = "p79";
        while (h.Back(All, at) is { } page)
        {
            at = page;
            steps++;
        }

        Assert.Equal(PageHistory.Capacity - 1, steps);
        Assert.Equal("p30", at);
    }

    [Fact]
    public void HiddenPagesAreSkippedAndComeBackWhenShownAgain()
    {
        var hidden = new HashSet<string> { "b" };
        bool Shown(string p) => !hidden.Contains(p);
        var h = new PageHistory("a");
        h.Visit("b");
        h.Visit("c");
        Assert.Equal("a", h.BackTarget(Shown, "c"));
        Assert.Equal("a", h.Back(Shown, "c"));
        Assert.Equal("c", h.ForwardTarget(Shown, "a"));

        // Shown again: it is still in the history
        hidden.Clear();
        Assert.Equal("b", h.Forward(Shown, "a"));
        Assert.Equal(new[] { "a", "b", "c" }, h.Entries);
    }

    [Fact]
    public void NothingToGoToWhenEveryOtherPageIsHiddenOrTheOneOnScreen()
    {
        var h = new PageHistory("a");
        h.Visit("b");
        h.Visit("a");
        // "b" hidden, the other "a" is the one on screen
        Assert.Null(h.Back(p => p != "b", "a"));
        Assert.Equal(2, h.Index);
    }

    private sealed class Studio
    {
        public required StudioShellViewModel Shell { get; init; }
        public required StudioPages Pages { get; init; }
        public int Changes { get; set; }

        public void Channel(string id) => Shell.SelectChannel(Shell.Channels.Single(c => c.Id == id));
    }

    private static async Task<Studio> StudioAsync()
    {
        var transport = new FakeTransport();
        transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", handle = "noor", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c3", userId = "u8", name = "Moderators", isMain = false, role = "moderator", capabilities = new[] { "channel.speak", "comment.moderate", "live.moderate" } },
            },
        });
        transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        accounts.ActiveId = "u1";
        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(accounts, api);
        var analytics = new AnalyticsViewModel(shell, api);
        var pages = new StudioPages(shell, analytics, StudioPages.Videos);
        await shell.InitializeAsync();
        await analytics.LoadAsync();
        var studio = new Studio { Shell = shell, Pages = pages };
        pages.Changed += (_, _) => studio.Changes++;
        return studio;
    }

    [Fact]
    public async Task BackAndForwardMoveTheCurrentPageWithoutAddingToTheHistory()
    {
        var s = await StudioAsync();
        var p = s.Pages;
        Assert.False(p.CanGoBack);
        Assert.False(p.CanGoForward);

        p.Select(StudioPages.Comments);
        p.Select(StudioPages.Playlists);
        Assert.True(p.CanGoBack);
        Assert.False(p.CanGoForward);

        var before = s.Changes;
        Assert.True(p.GoBack());
        Assert.Equal(StudioPages.Comments, p.Current);
        Assert.Equal(StudioPages.Comments, p.Wanted);
        Assert.True(s.Changes > before);
        Assert.True(p.CanGoForward);

        // The window follows Changed and selects the page in the sidebar; that selection comes back as Select
        // of the page already there, which adds nothing.
        p.Select(StudioPages.Comments);
        Assert.Equal(new[] { StudioPages.Videos, StudioPages.Comments, StudioPages.Playlists }, p.History.Entries);

        Assert.True(p.GoBack());
        Assert.Equal(StudioPages.Videos, p.Current);
        Assert.False(p.CanGoBack);
        Assert.False(p.GoBack());

        Assert.True(p.GoForward());
        Assert.True(p.GoForward());
        Assert.Equal(StudioPages.Playlists, p.Current);
        Assert.False(p.GoForward());
        Assert.Equal(3, p.History.Entries.Count);
    }

    [Fact]
    public async Task OpeningANewPageAfterBackClearsForward()
    {
        var s = await StudioAsync();
        var p = s.Pages;
        p.Select(StudioPages.Comments);
        p.Select(StudioPages.Playlists);
        p.GoBack();
        p.Select(StudioPages.Settings);
        Assert.False(p.CanGoForward);
        Assert.Equal(new[] { StudioPages.Videos, StudioPages.Comments, StudioPages.Settings }, p.History.Entries);
    }

    [Fact]
    public async Task TheButtonsHearOfAMoveInTheHistoryEvenWhenThePagesStayTheSame()
    {
        var s = await StudioAsync();
        var before = s.Changes;
        s.Pages.Select(StudioPages.Comments);
        Assert.True(s.Changes > before);
        before = s.Changes;
        s.Pages.Select(StudioPages.Comments);
        Assert.Equal(before, s.Changes);
    }

    [Fact]
    public async Task AChannelSwitchSkipsThePagesItsRoleCannotOpen()
    {
        var s = await StudioAsync();
        var p = s.Pages;
        p.Select(StudioPages.Comments);
        p.Select(StudioPages.Playlists);
        p.Select(StudioPages.Settings);

        // Moderator: Comments, not Videos or Playlists
        s.Channel("c3");
        Assert.False(p.IsVisible(StudioPages.Playlists));
        Assert.Equal(StudioPages.Settings, p.Current);
        Assert.True(p.CanGoBack);
        Assert.True(p.GoBack());
        Assert.Equal(StudioPages.Comments, p.Current);
        // Videos, further back, is hidden too
        Assert.False(p.CanGoBack);
        Assert.True(p.CanGoForward);

        // Back on the owner's channel the hidden pages are there again
        s.Channel("c1");
        Assert.True(p.CanGoBack);
        Assert.True(p.GoForward());
        Assert.Equal(StudioPages.Playlists, p.Current);
    }

    [Fact]
    public async Task BackReturnsToThePageThatStoodInForAHiddenOne()
    {
        var s = await StudioAsync();
        var p = s.Pages;
        // Videos is asked for, but a moderator sees the first page they can open in its place
        s.Channel("c3");
        var shown = p.Current;
        Assert.NotEqual(StudioPages.Videos, shown);
        p.Select(StudioPages.Settings);
        Assert.True(p.GoBack());
        Assert.Equal(shown, p.Current);
    }

    [Fact]
    public void BackAndForwardAreNamedInBothLanguages()
    {
        foreach (var lang in new[] { "en", "ar" })
        {
            var l = new Localizer(lang);
            foreach (var key in new[] { "studio.nav.back", "studio.nav.back.tip", "studio.nav.forward", "studio.nav.forward.tip" })
            {
                Assert.False(string.IsNullOrWhiteSpace(l[key]));
                Assert.NotEqual(key, l[key]);
            }
        }
    }
}
