using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Dashboard (web <c>StudioDashboard.tsx</c> and <c>RecentComments.tsx</c>):
/// invite welcome banner, empty-channel welcome state, Needs attention, Recent uploads, Latest video,
/// Comments awaiting review, Drafts and scheduled, Channel totals, Recent comments, and Quick links.
/// </summary>
public sealed class DashboardPage
{
    private readonly Localizer _l;
    private readonly DashboardViewModel _vm;
    private readonly Action<string> _openPage;
    private readonly Action<string?> _openVideos;
    private readonly Action<string?> _openComments;
    private readonly Action<DashboardQuickLinkKind> _openQuickLink;
    private readonly Gtk.Box _page;

    public DashboardPage(
        Localizer l,
        DashboardViewModel vm,
        Action<string> openPage,
        Action<string?> openVideos,
        Action<string?> openComments,
        Action<DashboardQuickLinkKind> openQuickLink)
    {
        _l = l;
        _vm = vm;
        _openPage = openPage;
        _openVideos = openVideos;
        _openComments = openComments;
        _openQuickLink = openQuickLink;

        Root = Gtk.ScrolledWindow.New();
        Root.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        _page = Ui.Page(16);
        _page.SetMarginStart(24);
        _page.SetMarginEnd(24);
        Root.SetChild(_page);

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public Gtk.ScrolledWindow Root { get; }

    private void Render()
    {
        Ui.Clear(_page);

        if (_vm.ShowInviteWelcome)
            _page.Append(BuildInviteWelcome());

        if (_vm.IsLoading && !_vm.HasLoaded)
        {
            _page.Append(Ui.Label(_l["studio.shell.loading"], dim: true));
            return;
        }

        if (!_vm.CanSeeVideos)
        {
            var modCards = new List<Gtk.Widget>();
            if (_vm.CanModerate)
            {
                modCards.Add(BuildHeldCard());
                modCards.Add(BuildRecentCommentsCard());
            }

            if (modCards.Count > 0) _page.Append(BuildGrid(modCards));
            return;
        }

        if (_vm.IsWelcomeState)
        {
            _page.Append(BuildWelcomeCard());
            return;
        }

        var cards = new List<Gtk.Widget> { BuildTasksCard() };
        if (_vm.ShowRecentUploadsCard) cards.Add(BuildRecentUploadsCard());
        if (_vm.Latest != null) cards.Add(BuildLatestVideoCard(_vm.Latest));
        if (_vm.CanModerate) cards.Add(BuildHeldCard());
        cards.Add(BuildDraftsCard());
        if (_vm.CanSeeStats) cards.Add(BuildTotalsCard());
        if (_vm.CanModerate) cards.Add(BuildRecentCommentsCard());
        if (_vm.QuickLinks.Count > 0) cards.Add(BuildQuickLinksCard());

        _page.Append(BuildGrid(cards));
    }

    private static Gtk.Grid BuildGrid(IReadOnlyList<Gtk.Widget> cards)
    {
        var grid = Gtk.Grid.New();
        grid.SetColumnSpacing(16);
        grid.SetRowSpacing(16);
        grid.SetColumnHomogeneous(true);
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            card.SetHexpand(true);
            card.SetValign(Gtk.Align.Start);
            grid.Attach(card, i % 2, i / 2, 1, 1);
        }

        return grid;
    }

    private Gtk.Widget BuildInviteWelcome()
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var copy = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        copy.SetHexpand(true);
        copy.Append(Ui.CardTitle(_l["studio.dashboard.inviteWelcome.title"]));
        copy.Append(Ui.Label(_l["studio.dashboard.inviteWelcome.studio"], dim: true));
        row.Append(copy);

        var dismiss = Ui.Button(_l["studio.dashboard.inviteWelcome.dismiss"], _vm.DismissInviteWelcome, "flat");
        dismiss.SetValign(Gtk.Align.Start);
        row.Append(dismiss);
        return Ui.Card(row);
    }

    private Gtk.Widget BuildWelcomeCard()
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        box.Append(Ui.CardTitle(_l["studio.dashboard.welcome.title"]));
        box.Append(Ui.Label(_l["studio.dashboard.welcome.body"], dim: true));
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        actions.SetMarginTop(6);
        actions.Append(Ui.Button(_l["studio.dashboard.welcome.upload"], () => _openPage(StudioPages.Uploads), "suggested-action"));
        box.Append(actions);
        return Ui.Card(box);
    }

    private Gtk.Widget BuildTasksCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(_l["studio.dashboard.tasks.title"]));
        if (_vm.TasksFailed || _vm.Counts == null)
        {
            body.Append(FailedBlock(() => _ = _vm.RetryTasksAsync()));
        }
        else if (_vm.Counts.AttentionCount == 0)
        {
            body.Append(Ui.Label(_l["studio.dashboard.tasks.none"], dim: true));
        }
        else
        {
            body.Append(TaskRow(_l["studio.dashboard.tasks.failed"], _vm.Counts.Failed, "failed"));
            body.Append(TaskRow(_l["studio.dashboard.tasks.processing"], _vm.Counts.Processing, "processing"));
        }

        return Ui.Card(body);
    }

    private Gtk.Button TaskRow(string label, int count, string status)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var name = Ui.Label(label);
        name.SetHexpand(true);
        row.Append(name);
        var n = Ui.Label(_l.Number(count));
        n.AddCssClass("heading");
        n.SetHalign(Gtk.Align.End);
        row.Append(n);
        var btn = Gtk.Button.New();
        btn.SetChild(row);
        btn.AddCssClass("flat");
        btn.OnClicked += (_, _) => _openVideos(status);
        Ui.Named(btn, label + ": " + _l.Number(count));
        return btn;
    }

    private Gtk.Widget BuildRecentUploadsCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(_l["studio.dashboard.recent.title"]));
        if (_vm.RecentFailed || _vm.Recent == null)
        {
            body.Append(FailedBlock(() => _ = _vm.RetryRecentAsync()));
        }
        else if (_vm.Recent.Count == 0)
        {
            body.Append(Ui.Label(_l["studio.dashboard.recent.none"], dim: true));
        }
        else
        {
            foreach (var video in _vm.Recent)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                var titleLabel = Ui.Label(Localizer.Isolate(video.TitleFor(_l.Language)));
                titleLabel.SetWrap(false);
                titleLabel.SetEllipsize(Pango.EllipsizeMode.End);
                titleLabel.SetHexpand(true);
                var link = Gtk.Button.New();
                link.SetChild(titleLabel);
                link.AddCssClass("flat");
                link.SetHexpand(true);
                var v = video;
                link.OnClicked += (_, _) => _openVideos(v.StudioStatus);
                row.Append(link);

                var chip = Ui.Label(StatusLabel(video.StudioStatus), dim: true);
                chip.AddCssClass("caption");
                chip.SetWrap(false);
                chip.SetValign(Gtk.Align.Center);
                row.Append(chip);
                body.Append(row);
            }
        }

        return Ui.Card(body);
    }

    private Gtk.Widget BuildLatestVideoCard(DashboardVideo latest)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        body.Append(Ui.CardTitle(_l["studio.dashboard.latest"]));

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.Append(Ui.Thumbnail(latest.ThumbnailUrl, 112, 64));

        var info = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        info.SetHexpand(true);
        var title = Ui.Label(Localizer.Isolate(latest.TitleFor(_l.Language)));
        title.AddCssClass("heading");
        title.SetWrap(false);
        title.SetEllipsize(Pango.EllipsizeMode.End);
        var titleBtn = Gtk.Button.New();
        titleBtn.SetChild(title);
        titleBtn.AddCssClass("flat");
        titleBtn.SetHalign(Gtk.Align.Start);
        titleBtn.OnClicked += (_, _) => _openVideos("published");
        info.Append(titleBtn);

        var countsLine = _l.Format(
            "studio.dashboard.counts",
            _l.CountNoun(latest.Views, "views"),
            _l.CountNoun(latest.LikesCount, "likes"),
            _l.CountNoun(latest.CommentsCount, "comments"));
        var countsLabel = Ui.Label(countsLine, dim: true);
        countsLabel.AddCssClass("caption");
        info.Append(countsLabel);

        if (_vm.LatestWatchTimeSeconds is { } watchSeconds)
        {
            var watchTitle = Ui.Label(_l.Format("studio.dashboard.watchTime", DashboardViewModel.RecentDays), dim: true);
            watchTitle.AddCssClass("caption");
            watchTitle.SetMarginTop(4);
            info.Append(watchTitle);
            var watchVal = Ui.Label(_l.WatchTime(watchSeconds));
            watchVal.AddCssClass("heading");
            info.Append(watchVal);
        }

        row.Append(info);
        body.Append(row);
        return Ui.Card(body);
    }

    private Gtk.Widget BuildHeldCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(_l["studio.dashboard.held.title"]));
        if (_vm.HeldFailed || _vm.Held == null)
        {
            body.Append(FailedBlock(() => _ = _vm.RetryHeldAsync()));
        }
        else if (_vm.Held.Items.Count == 0)
        {
            body.Append(Ui.Label(_l["studio.dashboard.held.none"], dim: true));
        }
        else
        {
            foreach (var c in _vm.Held.Items)
            {
                var item = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                item.SetMarginBottom(4);
                var text = Ui.Label(Localizer.Isolate(c.Text));
                text.SetLines(2);
                text.SetEllipsize(Pango.EllipsizeMode.End);
                item.Append(text);
                var author = Ui.Label(Localizer.Isolate(c.AuthorFor(_l.Language)), dim: true);
                author.AddCssClass("caption");
                item.Append(author);
                var on = Ui.Label(_l.Format("studio.dashboard.held.on", Localizer.Isolate(c.TargetTitleFor(_l.Language))), dim: true);
                on.AddCssClass("caption");
                on.SetEllipsize(Pango.EllipsizeMode.End);
                item.Append(on);
                body.Append(item);
            }

            if (_vm.Held.Total > _vm.Held.Items.Count)
            {
                var all = Ui.Label(_l.Format("studio.dashboard.held.all", _vm.Held.Total), dim: true);
                all.AddCssClass("caption");
                body.Append(all);
            }

            var reviewBtn = Ui.Button(_l.Format("studio.dashboard.recentComments.held", _vm.Held.Total), () => _openComments("held"));
            reviewBtn.SetHalign(Gtk.Align.Start);
            reviewBtn.SetMarginTop(4);
            body.Append(reviewBtn);
        }

        return Ui.Card(body);
    }

    private Gtk.Widget BuildDraftsCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(_l["studio.dashboard.drafts.title"]));
        if (_vm.DraftsFailed || _vm.Drafts == null || _vm.Scheduled == null)
        {
            body.Append(FailedBlock(() => _ = _vm.RetryDraftsAsync()));
        }
        else if (_vm.Drafts.Count == 0 && _vm.Scheduled.Count == 0)
        {
            body.Append(Ui.Label(_l["studio.dashboard.drafts.none"], dim: true));
        }
        else
        {
            if (_vm.Drafts.Count > 0)
            {
                var draftsHeader = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var draftsTitle = Ui.Label(_l["studio.dashboard.drafts.drafts"]);
                draftsTitle.AddCssClass("heading");
                draftsTitle.SetHexpand(true);
                var draftsBtn = Gtk.Button.New();
                draftsBtn.SetChild(draftsTitle);
                draftsBtn.AddCssClass("flat");
                draftsBtn.SetHexpand(true);
                draftsBtn.OnClicked += (_, _) => _openVideos("drafts");
                draftsHeader.Append(draftsBtn);
                if (_vm.Counts != null)
                {
                    var count = Ui.Label(_l.Number(_vm.Counts.Drafts));
                    count.AddCssClass("heading");
                    count.SetValign(Gtk.Align.Center);
                    draftsHeader.Append(count);
                }

                body.Append(draftsHeader);
                foreach (var d in _vm.Drafts)
                {
                    var lbl = Ui.Label(Localizer.Isolate(d.TitleFor(_l.Language)), dim: true);
                    lbl.SetWrap(false);
                    lbl.SetEllipsize(Pango.EllipsizeMode.End);
                    var btn = Gtk.Button.New();
                    btn.SetChild(lbl);
                    btn.AddCssClass("flat");
                    btn.SetHalign(Gtk.Align.Fill);
                    btn.OnClicked += (_, _) => _openVideos("drafts");
                    body.Append(btn);
                }
            }

            if (_vm.Scheduled.Count > 0)
            {
                var nextHead = Ui.Label(_l["studio.dashboard.next"]);
                nextHead.AddCssClass("heading");
                if (_vm.Drafts.Count > 0) nextHead.SetMarginTop(6);
                body.Append(nextHead);
                foreach (var s in _vm.Scheduled)
                {
                    var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                    var lbl = Ui.Label(Localizer.Isolate(s.TitleFor(_l.Language)), dim: true);
                    lbl.SetWrap(false);
                    lbl.SetEllipsize(Pango.EllipsizeMode.End);
                    lbl.SetHexpand(true);
                    var btn = Gtk.Button.New();
                    btn.SetChild(lbl);
                    btn.AddCssClass("flat");
                    btn.SetHexpand(true);
                    btn.OnClicked += (_, _) => _openVideos("scheduled");
                    row.Append(btn);

                    var when = Ui.Label(s.ScheduledPublishDate is { } at ? _l.DateTime(at) : "", dim: true);
                    when.AddCssClass("caption");
                    when.SetWrap(false);
                    when.SetValign(Gtk.Align.Center);
                    row.Append(when);
                    body.Append(row);
                }
            }
        }

        return Ui.Card(body);
    }

    private Gtk.Widget BuildTotalsCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        body.Append(Ui.CardTitle(_l["studio.dashboard.totals.title"]));
        if (_vm.TotalsFailed || _vm.Overview == null)
        {
            body.Append(FailedBlock(() => _ = _vm.RetryTotalsAsync()));
        }
        else
        {
            var grid = Gtk.Grid.New();
            grid.SetColumnSpacing(16);
            grid.SetRowSpacing(12);
            grid.SetColumnHomogeneous(true);

            AddTotalCell(grid, 0, 0, _l["studio.dashboard.totals.views"], _l.Stat(_vm.Overview.TotalViews));
            AddTotalCell(grid, 0, 1, _l["studio.dashboard.totals.subscribers"], _l.Stat(_vm.Overview.TotalSubscribers));
            AddTotalCell(grid, 1, 0, _l["studio.dashboard.totals.videos"], _vm.TotalVideos is { } v ? _l.Stat(v) : "–");

            var changeText = _vm.ViewsChangePercent is { } pct
                ? _l.Format("studio.analytics.change", _l.SignedPercent(pct / 100.0))
                : null;
            AddTotalCell(grid, 1, 1, _l.Format("studio.dashboard.totals.last28", DashboardViewModel.RecentDays), _l.Stat(_vm.Overview.RangeViews), changeText);

            body.Append(grid);
        }

        return Ui.Card(body);
    }

    private static void AddTotalCell(Gtk.Grid grid, int row, int col, string label, string value, string? note = null)
    {
        var cell = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var name = Ui.Label(label, dim: true);
        name.AddCssClass("caption");
        cell.Append(name);
        var val = Ui.Label(value);
        val.AddCssClass("title-2");
        cell.Append(val);
        if (!string.IsNullOrEmpty(note))
        {
            var n = Ui.Label(note!, dim: true);
            n.AddCssClass("caption");
            cell.Append(n);
        }

        grid.Attach(cell, col, row, 1, 1);
    }

    private Gtk.Widget BuildRecentCommentsCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        body.Append(Ui.CardTitle(_l["studio.dashboard.recentComments.title"]));
        if (_vm.RecentCommentsLoading && _vm.CommentSummary == null)
        {
            body.Append(Ui.Label(_l["studio.shell.loading"], dim: true));
        }
        else if (_vm.RecentCommentsFailed || _vm.CommentSummary == null)
        {
            body.Append(FailedBlock(() => _ = _vm.RetryRecentCommentsAsync()));
        }
        else
        {
            var summary = _vm.CommentSummary;
            if (summary.Held > 0)
            {
                var heldBtn = Ui.Button(_l.Format("studio.dashboard.recentComments.held", summary.Held), () => _openComments("held"), "flat");
                heldBtn.SetHalign(Gtk.Align.Start);
                body.Append(heldBtn);
            }

            if (summary.Recent.Count == 0)
            {
                body.Append(Ui.Label(summary.Indexing ? _l["studio.dashboard.recentComments.indexing"] : _l["studio.dashboard.recentComments.none"], dim: true));
            }
            else
            {
                foreach (var c in summary.Recent)
                {
                    var item = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                    item.SetMarginBottom(4);
                    var meta = c.CreatedAt is { } at
                        ? _l.Join(c.AuthorFor(_l.Language), _l.RelativeTime(at, _vm.Now))
                        : Localizer.Isolate(c.AuthorFor(_l.Language));
                    var metaLabel = Ui.Label(meta, dim: true);
                    metaLabel.AddCssClass("caption");
                    item.Append(metaLabel);
                    var text = Ui.Label(Localizer.Isolate(c.Text));
                    text.SetLines(2);
                    text.SetEllipsize(Pango.EllipsizeMode.End);
                    item.Append(text);
                    var on = Ui.Label(_l.Format("studio.dashboard.held.on", Localizer.Isolate(c.TargetTitleFor(_l.Language))), dim: true);
                    on.AddCssClass("caption");
                    on.SetEllipsize(Pango.EllipsizeMode.End);
                    item.Append(on);
                    body.Append(item);
                }
            }

            var seeAll = Ui.Button(_l["studio.dashboard.recentComments.all"], () => _openComments(null));
            seeAll.SetHalign(Gtk.Align.Start);
            seeAll.SetMarginTop(4);
            body.Append(seeAll);
        }

        return Ui.Card(body);
    }

    private Gtk.Widget BuildQuickLinksCard()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        body.Append(Ui.CardTitle(_l["studio.dashboard.quick.title"]));
        var wrap = Gtk.FlowBox.New();
        wrap.SetSelectionMode(Gtk.SelectionMode.None);
        wrap.SetColumnSpacing(8);
        wrap.SetRowSpacing(8);
        wrap.SetMaxChildrenPerLine(4);
        foreach (var link in _vm.QuickLinks)
        {
            var kind = link.Kind;
            wrap.Append(Ui.Button(_l[link.LabelKey], () => _openQuickLink(kind)));
        }

        body.Append(wrap);
        return Ui.Card(body);
    }

    private Gtk.Box FailedBlock(Action retry)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        box.Append(Ui.Label(_l["studio.dashboard.cardFailed"], dim: true));
        var btn = Ui.Button(_l["studio.dashboard.retry"], retry);
        btn.SetHalign(Gtk.Align.Start);
        box.Append(btn);
        return box;
    }

    private string StatusLabel(string status)
    {
        var key = "studio.dashboard.status." + status;
        var text = _l[key];
        return text == key ? status : text;
    }
}
