using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Per-channel Studio Analytics and Per-Video Analytics (docs/studio-parity.md §8 &amp; §4):
/// 5 date ranges (7/28/90/365/All time), 6 tiles with % change, 5-metric daily chart + table,
/// Traffic sources &amp; top external sites, Where viewers watch, sortable paged Top content,
/// Updated timestamp note, per-section error retries, and in-page Per-Video Analytics with retention.
/// </summary>
public sealed class AnalyticsPage
{
    private readonly Localizer _l;
    private readonly AnalyticsViewModel _vm;

    private readonly Gtk.Box _channelView = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
    private readonly Gtk.Box _videoView = Gtk.Box.New(Gtk.Orientation.Vertical, 16);

    private readonly Gtk.DropDown _range;
    private readonly Gtk.Label _channelBadge = Ui.Label("", dim: true);
    private readonly Gtk.Label _updated = Ui.Label("", dim: true);
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Box _overviewError = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _totals = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
    private readonly Gtk.DrawingArea _chart = Gtk.DrawingArea.New();
    private readonly Gtk.Label _summary = Ui.Label("", dim: true);
    private readonly Gtk.Grid _table = Gtk.Grid.New();
    private readonly Gtk.Box _topSortBar = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
    private readonly Gtk.Box _top = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Box _trafficHost = Gtk.Box.New(Gtk.Orientation.Vertical, 18);

    // Per-video view widgets (built once so BarChartView drawing areas are never re-parented across re-renders)
    private readonly Gtk.DropDown _videoRange;
    private readonly Gtk.Label _videoTitle = Ui.Label("");
    private readonly Gtk.Label _videoUpdated = Ui.Label("", dim: true);
    private readonly Gtk.Label _videoLoading;
    private readonly Gtk.Box _videoError = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _videoContent = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Box _videoTiles = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
    private readonly BarChartView _videoDailyChart;
    private readonly Gtk.Grid _videoDailyTable = Gtk.Grid.New();
    private readonly Gtk.Box _videoDailyCard;
    private readonly BarChartView _videoRetentionChart;
    private readonly Gtk.Grid _videoRetentionTable = Gtk.Grid.New();
    private readonly Gtk.Box _videoRetentionDisclosure;
    private readonly Gtk.Label _videoRetentionEmpty;
    private readonly Gtk.Box _videoRetentionCard;
    private readonly Gtk.Box _videoTrafficHost = Gtk.Box.New(Gtk.Orientation.Vertical, 16);

    private readonly Gtk.Button _back;
    private bool _syncingRange;
    private ChartLayout? _layout;

    /// <summary>A metric tile's height in pixels, keeping both scripts and the change line aligned without shifting the chart.</summary>
    private const int KpiHeight = 88;

    public AnalyticsPage(Localizer l, AnalyticsViewModel vm)
    {
        _l = l;
        _vm = vm;
        _videoDailyChart = new BarChartView(l.IsRtl);
        _videoRetentionChart = new BarChartView(l.IsRtl, 180);

        Root = Gtk.ScrolledWindow.New();
        Root.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        var page = Ui.Page(18);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        Root.SetChild(page);

        var rangeStrings = AnalyticsViewModel.RangePresets.Select(RangeLabel).ToArray();

        // Channel overview controls
        var controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        _range = Gtk.DropDown.NewFromStrings(rangeStrings);
        _range.SetSelected(1);
        _range.OnNotify += (_, e) =>
        {
            if (_syncingRange || e.Pspec.GetName() != "selected") return;
            var i = (int)_range.GetSelected();
            if (i >= 0 && i < AnalyticsViewModel.RangePresets.Count) _vm.RangePreset = AnalyticsViewModel.RangePresets[i];
        };
        controls.Append(Ui.Labelled(l["studio.analytics.range"], _range));
        _channelBadge.SetValign(Gtk.Align.Center);
        _channelBadge.AddCssClass("caption");
        controls.Append(_channelBadge);
        _updated.SetValign(Gtk.Align.Center);
        _updated.AddCssClass("caption");
        controls.Append(_updated);
        _channelView.Append(controls);
        _channelView.Append(_status);
        _overviewError.SetVisible(false);
        _channelView.Append(_overviewError);
        _totals.SetHomogeneous(true);
        _channelView.Append(_totals);

        // Two-column row: chart card + sortable Top content card
        var columns = Gtk.Box.New(Gtk.Orientation.Horizontal, 20);
        var chartBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        chartBody.Append(Ui.CardTitle(l["studio.analytics.daily"]));
        _chart.SetHexpand(true);
        _chart.SetContentHeight(300);
        _chart.SetDrawFunc((_, cr, w, h) => DrawChart(cr, w, h));
        var motion = Gtk.EventControllerMotion.New();
        motion.OnMotion += (_, e) => OnHover(e.X);
        _chart.AddController(motion);
        _chart.SetHasTooltip(true);
        chartBody.Append(_chart);
        chartBody.Append(_summary);
        var watchNote = Ui.Label(l["studio.analytics.watchTimeNote"], dim: true);
        watchNote.AddCssClass("caption");
        chartBody.Append(watchNote);
        _table.SetColumnSpacing(24);
        _table.SetRowSpacing(2);
        chartBody.Append(new Disclosure(l, l["studio.analytics.table"], _table).Root);
        var chartCard = Ui.Card(chartBody);
        chartCard.SetHexpand(true);
        chartCard.SetValign(Gtk.Align.Start);
        columns.Append(chartCard);

        var topBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        topBody.Append(Ui.CardTitle(l["studio.analytics.top"]));
        topBody.Append(_topSortBar);
        topBody.Append(_top);
        var topCard = Ui.Card(topBody);
        topCard.SetSizeRequest(380, -1);
        topCard.SetValign(Gtk.Align.Start);
        columns.Append(topCard);
        _channelView.Append(columns);
        _channelView.Append(_trafficHost);

        // Per-video analytics view
        _back = Ui.Button(l["studio.analytics.backToAnalytics"], _vm.CloseVideo);
        _back.SetHalign(Gtk.Align.Start);
        _videoView.Append(_back);

        var videoHead = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        _videoTitle.AddCssClass("title-2");
        _videoTitle.SetHexpand(true);
        _videoTitle.SetEllipsize(Pango.EllipsizeMode.End);
        _videoTitle.SetWrap(false);
        videoHead.Append(_videoTitle);
        _videoRange = Gtk.DropDown.NewFromStrings(rangeStrings);
        _videoRange.SetSelected(1);
        _videoRange.OnNotify += (_, e) =>
        {
            if (_syncingRange || e.Pspec.GetName() != "selected") return;
            var i = (int)_videoRange.GetSelected();
            if (i >= 0 && i < AnalyticsViewModel.RangePresets.Count) _vm.RangePreset = AnalyticsViewModel.RangePresets[i];
        };
        videoHead.Append(Ui.Labelled(l["studio.analytics.range"], _videoRange));
        _videoView.Append(videoHead);
        _videoUpdated.AddCssClass("caption");
        _videoView.Append(_videoUpdated);

        _videoLoading = Ui.Label(l["studio.shell.loading"], dim: true);
        _videoLoading.SetVisible(false);
        _videoView.Append(_videoLoading);

        _videoError.Append(Ui.Label(l["studio.analytics.failed"]));
        var videoRetry = Ui.Button(l["studio.analytics.retry"], () => _ = _vm.LoadSelectedVideoAsync());
        videoRetry.SetHalign(Gtk.Align.Start);
        _videoError.Append(videoRetry);
        _videoError.SetVisible(false);
        _videoView.Append(_videoError);

        _videoTiles.SetHomogeneous(true);
        _videoContent.Append(_videoTiles);

        var videoDailyBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        videoDailyBody.Append(Ui.CardTitle(l["studio.analytics.viewsChart"]));
        videoDailyBody.Append(_videoDailyChart.Area);
        _videoDailyTable.SetColumnSpacing(24);
        _videoDailyTable.SetRowSpacing(2);
        videoDailyBody.Append(new Disclosure(l, l["studio.analytics.table"], _videoDailyTable).Root);
        _videoDailyCard = Ui.Card(videoDailyBody);
        _videoContent.Append(_videoDailyCard);

        var videoRetBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        videoRetBody.Append(Ui.CardTitle(l["studio.analytics.retention.title"]));
        var retNote = Ui.Label(l["studio.analytics.retention.note"], dim: true);
        retNote.AddCssClass("caption");
        videoRetBody.Append(retNote);
        videoRetBody.Append(_videoRetentionChart.Area);
        _videoRetentionTable.SetColumnSpacing(24);
        _videoRetentionTable.SetRowSpacing(2);
        _videoRetentionDisclosure = new Disclosure(l, l["studio.analytics.table"], _videoRetentionTable).Root;
        videoRetBody.Append(_videoRetentionDisclosure);
        _videoRetentionEmpty = Ui.Label(l["studio.analytics.retention.notEnough"], dim: true);
        videoRetBody.Append(_videoRetentionEmpty);
        _videoRetentionCard = Ui.Card(videoRetBody);
        _videoContent.Append(_videoRetentionCard);

        _videoContent.Append(_videoTrafficHost);
        _videoContent.SetVisible(false);
        _videoView.Append(_videoContent);
        _videoView.SetVisible(false);

        page.Append(_channelView);
        page.Append(_videoView);

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public Gtk.ScrolledWindow Root { get; }

    private string RangeLabel(AnalyticsRangePreset preset) => preset switch
    {
        AnalyticsRangePreset.Days7 => _l.Format("studio.analytics.days7", 7),
        AnalyticsRangePreset.AllTime => _l["studio.analytics.allTime"],
        _ => _l.Plural("studio.analytics.days", AnalyticsDateWindow.DaysFor(preset)),
    };

    private void SyncRangeSelectors()
    {
        var idx = -1;
        for (var i = 0; i < AnalyticsViewModel.RangePresets.Count; i++)
        {
            if (AnalyticsViewModel.RangePresets[i] == _vm.RangePreset)
            {
                idx = i;
                break;
            }
        }

        if (idx < 0) return;
        _syncingRange = true;
        try
        {
            if (_range.GetSelected() != (uint)idx) _range.SetSelected((uint)idx);
            if (_videoRange.GetSelected() != (uint)idx) _videoRange.SetSelected((uint)idx);
        }
        finally
        {
            _syncingRange = false;
        }
    }

    private void Render()
    {
        SyncRangeSelectors();
        _channelView.SetVisible(!_vm.IsViewingVideo);
        _videoView.SetVisible(_vm.IsViewingVideo);

        if (_vm.IsViewingVideo)
        {
            RenderVideoView();
            return;
        }

        RenderChannelView();
    }

    private void RenderChannelView()
    {
        _channelBadge.SetText(_vm.ActiveChannel is { } ch ? Localizer.Isolate(ch.Name) : "");
        _updated.SetText(!_vm.IsLoading && _vm.TotalsUpdatedAt is { } at
            ? _l.Format("studio.analytics.totalsUpdated", _l.ShortDateTime(at))
            : "");

        _status.SetText(_vm.IsLoading
            ? _l["studio.shell.loading"]
            : _vm.OverviewFailed ? ""
            : _vm.Series.Count == 0 && (_vm.Overview != null || _vm.Data != null) ? _l["studio.analytics.empty"]
            : "");

        Ui.Clear(_overviewError);
        if (!_vm.IsLoading && _vm.OverviewFailed)
        {
            _overviewError.SetVisible(true);
            _overviewError.Append(Ui.Label(_l[_vm.ErrorKey ?? "studio.analytics.failed"]));
            var retry = Ui.Button(_l["studio.analytics.retry"], () => _ = _vm.LoadAsync());
            retry.SetHalign(Gtk.Align.Start);
            _overviewError.Append(retry);
        }
        else
        {
            _overviewError.SetVisible(false);
        }

        Ui.Clear(_totals);
        if (!_vm.OverviewFailed && (_vm.Overview != null || _vm.Data != null))
        {
            var t = _vm.PeriodTotals;
            Card(_l["studio.analytics.views"], _l.Stat(t.Views), _vm.ViewsChange, "views");
            Card(_l["studio.analytics.watchTime"], _l.WatchTime(t.WatchTimeSeconds), _vm.WatchTimeChange, "watchTime");
            Card(_l["studio.analytics.avgViewDuration"], _l.Duration(t.AvgViewDurationSeconds), _vm.AvgViewDurationChange);
            Card(_l["studio.analytics.likes"], _l.Stat(t.Likes), _vm.LikesChange, "likes");
            Card(_l["studio.analytics.comments"], _l.Stat(t.Comments), _vm.CommentsChange, "comments");
            Card(_l["studio.analytics.subscribers"], _l.Stat(t.Subscribers), _vm.SubscribersChange, "subscribers");
        }

        var series = _vm.Series;
        while (_table.GetFirstChild() is { } c) _table.Remove(c);
        for (var i = 0; i < series.Count; i++)
        {
            _table.Attach(Ui.Label(_l.ShortDate(series[i].Date)), 0, i, 1, 1);
            _table.Attach(Ui.Label(ValueLabel(series[i].Value)), 1, i, 1, 1);
        }

        _summary.SetText(Summary(series));
        _chart.QueueDraw();
        RenderTopContent();
        RenderTrafficAndOrigins(_trafficHost, _vm.OverviewFailed ? TrafficData.Empty : _vm.Traffic, showTrafficEmpty: !_vm.OverviewFailed && _vm.Overview != null);
    }

    private void RenderTopContent()
    {
        Ui.Clear(_topSortBar);
        AddSortChip(TopContentSort.Views, _l["studio.analytics.views"]);
        AddSortChip(TopContentSort.WatchTime, _l["studio.analytics.watchTime"]);
        AddSortChip(TopContentSort.AvgViewDuration, _l["studio.analytics.avgViewDuration"]);

        Ui.Clear(_top);
        if (_vm.TopFailed)
        {
            _top.Append(Ui.Label(_l["studio.analytics.failed"], dim: true));
            var retry = Ui.Button(_l["studio.analytics.retry"], () => _ = _vm.LoadTopAsync());
            retry.SetHalign(Gtk.Align.Start);
            _top.Append(retry);
            return;
        }

        var items = _vm.TopContent;
        if (items.Count == 0)
        {
            if (!_vm.IsLoading) _top.Append(Ui.Label(_l["studio.analytics.empty"], dim: true));
            return;
        }

        var watchHours = Localizer.WatchTimeUsesHours(items.Max(x => x.WatchTimeSeconds));
        var rank = 0;
        foreach (var v in items)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.SetMarginTop(2);
            row.SetMarginBottom(2);
            var n = Ui.Label(_l.Number(++rank), dim: true);
            n.AddCssClass("heading");
            n.SetSizeRequest(18, -1);
            n.SetValign(Gtk.Align.Center);
            row.Append(n);
            row.Append(Ui.Thumbnail(v.ThumbnailUrl, 72, 40));

            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            text.SetValign(Gtk.Align.Center);
            var title = v.TitleFor(_l.Language);
            var t = Ui.Label(Localizer.Isolate(title));
            t.SetWrap(true);
            t.SetLines(2);
            t.SetEllipsize(Pango.EllipsizeMode.End);
            t.AddCssClass("heading");
            text.Append(t);

            var meta = _l.Join(
                _l.Views(v.Views),
                v.WatchTimeSeconds > 0 ? _l.WatchTime(v.WatchTimeSeconds, watchHours) : null,
                v.AvgViewDurationSeconds > 0 ? _l.Duration(v.AvgViewDurationSeconds) : null);
            var views = Ui.Label(meta, dim: true);
            views.AddCssClass("caption");
            text.Append(views);
            row.Append(text);

            var item = v;
            var btn = Gtk.Button.New();
            btn.SetChild(row);
            btn.AddCssClass("flat");
            btn.OnClicked += (_, _) => _ = _vm.OpenVideoAsync(item.VideoId, item.TitleFor(_l.Language));
            Ui.Named(btn, title);
            _top.Append(btn);
        }

        if (!string.IsNullOrEmpty(_vm.TopCursor))
        {
            var more = Ui.Button(_l["studio.analytics.loadMore"], () => _ = _vm.LoadMoreTopAsync());
            more.SetSensitive(!_vm.IsLoadingMoreTop);
            more.SetHalign(Gtk.Align.Start);
            more.SetMarginTop(8);
            _top.Append(more);
        }
    }

    private void AddSortChip(TopContentSort sort, string label)
    {
        var active = _vm.TopSort == sort;
        var b = Ui.Button(label, () => _ = _vm.ChangeTopSortAsync(sort), active ? "suggested-action" : "flat");
        _topSortBar.Append(b);
    }

    private void RenderVideoView()
    {
        _back.SetLabel(_l[_vm.SelectedCollaborationId == null ? "studio.analytics.backToAnalytics" : "studio.collab.joined"]);
        _videoTitle.SetText(Localizer.Isolate(_vm.SelectedVideoTitle ?? ""));
        Ui.Status(_videoUpdated, !_vm.IsVideoLoading && _vm.TotalsUpdatedAt is { } at
            ? _l.Format("studio.analytics.totalsUpdated", _l.ShortDateTime(at))
            : null);

        if (_vm.IsVideoLoading)
        {
            _videoLoading.SetVisible(true);
            _videoError.SetVisible(false);
            _videoContent.SetVisible(false);
            return;
        }

        if (_vm.VideoFailed || _vm.VideoAnalytics == null)
        {
            _videoLoading.SetVisible(false);
            _videoError.SetVisible(true);
            _videoContent.SetVisible(false);
            return;
        }

        _videoLoading.SetVisible(false);
        _videoError.SetVisible(false);
        _videoContent.SetVisible(true);

        var v = _vm.VideoAnalytics;
        Ui.Clear(_videoTiles);
        var lifetimeNote = v.RangeViews.HasValue ? _l.Format("studio.analytics.lifetimeViews", _l.Views(v.Views)) : null;
        AddStaticTile(_videoTiles, _l["studio.analytics.views"], _l.Stat(v.PeriodViews), lifetimeNote);
        AddStaticTile(_videoTiles, _l["studio.analytics.watchTime"], _l.WatchTime(v.WatchTimeSeconds));
        AddStaticTile(_videoTiles, _l["studio.analytics.avgViewDuration"], _l.Duration(v.AvgViewDurationSeconds));
        AddStaticTile(_videoTiles, _l["studio.analytics.likes"], _l.Stat(v.PeriodLikes));
        AddStaticTile(_videoTiles, _l["studio.analytics.comments"], _l.Stat(v.PeriodComments));

        while (_videoDailyTable.GetFirstChild() is { } c) _videoDailyTable.Remove(c);
        if (v.Daily.Count > 0)
        {
            var dates = v.Daily.Select(d => _l.ShortDate(d.Day)).ToList();
            var values = v.Daily.Select(d => (double)d.Views).ToList();
            _videoDailyChart.Set(values, dates, integer: true, x => _l.Compact(x),
                i => _l.Format("studio.analytics.readout", dates[i], _l.Number((long)values[i])),
                _l["studio.analytics.emptyViews"]);
            for (var i = 0; i < v.Daily.Count; i++)
            {
                _videoDailyTable.Attach(Ui.Label(dates[i]), 0, i, 1, 1);
                _videoDailyTable.Attach(Ui.Label(_l.Number(v.Daily[i].Views)), 1, i, 1, 1);
            }

            _videoDailyCard.SetVisible(true);
        }
        else
        {
            _videoDailyCard.SetVisible(false);
        }

        while (_videoRetentionTable.GetFirstChild() is { } c) _videoRetentionTable.Remove(c);
        if (_vm.VideoRetention?.Points is { Count: > 0 } points)
        {
            var labels = points.Select(p => _vm.SelectedVideoDurationSeconds is { } dur && dur > 0
                ? _l.Duration((p.Bucket / (double)RetentionCurve.Buckets) * dur)
                : _l.Percent(p.Bucket / (double)RetentionCurve.Buckets)).ToList();
            var shares = points.Select(p => Math.Round(p.Share * 100.0, 1)).ToList();
            _videoRetentionChart.Set(shares, labels, integer: false, x => _l.Percent(x / 100.0),
                i => _l.Format("studio.analytics.readout", labels[i], _l.Percent(points[i].Share)),
                "");
            for (var i = 0; i < points.Count; i++)
            {
                _videoRetentionTable.Attach(Ui.Label(labels[i]), 0, i, 1, 1);
                _videoRetentionTable.Attach(Ui.Label(_l.Percent(points[i].Share)), 1, i, 1, 1);
            }

            _videoRetentionChart.Area.SetVisible(true);
            _videoRetentionDisclosure.SetVisible(true);
            _videoRetentionEmpty.SetVisible(false);
        }
        else
        {
            _videoRetentionChart.Area.SetVisible(false);
            _videoRetentionDisclosure.SetVisible(false);
            _videoRetentionEmpty.SetVisible(true);
        }

        RenderTrafficAndOrigins(_videoTrafficHost, v.Traffic, showTrafficEmpty: true);
    }

    private static void AddStaticTile(Gtk.Box container, string label, string value, string? note = null)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var name = Ui.Label(label, dim: true);
        name.AddCssClass("caption-heading");
        var v = Ui.Label(value);
        v.AddCssClass("title-2");
        box.Append(name);
        box.Append(v);
        if (!string.IsNullOrEmpty(note))
        {
            var n = Ui.Label(note!, dim: true);
            n.AddCssClass("caption");
            box.Append(n);
        }

        var tile = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        tile.Append(box);
        tile.AddCssClass("card");
        tile.AddCssClass("kpi");
        tile.SetSizeRequest(-1, KpiHeight);
        box.SetMarginStart(4);
        box.SetMarginEnd(4);
        container.Append(tile);
    }

    private void RenderTrafficAndOrigins(Gtk.Box host, TrafficData traffic, bool showTrafficEmpty)
    {
        Ui.Clear(host);
        if (!showTrafficEmpty && traffic.TotalViews <= 0) return;

        var trafficBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        trafficBody.Append(Ui.CardTitle(_l["studio.analytics.traffic.title"]));
        var trafficNote = Ui.Label(_l["studio.analytics.traffic.note"], dim: true);
        trafficNote.AddCssClass("caption");
        trafficBody.Append(trafficNote);
        var sourceRows = traffic.TrafficRows();
        if (sourceRows.Count == 0)
        {
            trafficBody.Append(Ui.Label(_l["studio.analytics.empty"], dim: true));
        }
        else
        {
            foreach (var row in sourceRows)
            {
                var labelKey = "studio.analytics.traffic.source." + row.Key;
                var label = _l[labelKey] == labelKey ? row.Key : _l[labelKey];
                var share = row.Views > 0 && row.Share < 0.005
                    ? _l.Format("studio.analytics.lessThanOnePercent", _l.Percent(0.01))
                    : _l.Percent(row.Share);
                trafficBody.Append(ProgressBarRow(label, _l.Number(row.Views) + " (" + share + ")", row.Share, ltrLabel: false));
            }
        }

        if (traffic.ExternalHosts.Count > 0)
        {
            var extHead = Ui.Label(_l["studio.analytics.traffic.externalTitle"]);
            extHead.AddCssClass("heading");
            extHead.SetMarginTop(8);
            trafficBody.Append(extHead);
            foreach (var ext in traffic.ExternalHosts)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                var h = Ui.Label(Localizer.IsolateLtr(ext.Host));
                h.SetHexpand(true);
                h.SetEllipsize(Pango.EllipsizeMode.End);
                row.Append(h);
                row.Append(Ui.Label(_l.Number(ext.Views), dim: true));
                trafficBody.Append(row);
            }
        }

        host.Append(Ui.Card(trafficBody));

        var originLists = new List<(string Title, IReadOnlyList<TrafficBreakdownRow> Rows, Func<string, string> Label, bool Ltr)>
        {
            (_l["studio.analytics.origin.surfacesTitle"], traffic.OriginRows(traffic.Surfaces), k => MapLabel("studio.analytics.origin.surface.", k), false),
            (_l["studio.analytics.origin.devicesTitle"], traffic.OriginRows(traffic.Devices), k => MapLabel("studio.analytics.origin.device.", k), false),
            (_l["studio.analytics.origin.countriesTitle"], traffic.OriginRows(traffic.Countries, limit: 10), k => k == TrafficData.OtherOrigin ? _l["studio.analytics.origin.otherCountries"] : _l.CountryName(k), false),
            (_l["studio.analytics.origin.campaignsTitle"], traffic.OriginRows(traffic.Campaigns), k => k == TrafficData.OtherOrigin ? _l["studio.analytics.origin.other"] : k, true),
        }.Where(x => x.Rows.Count > 0).ToList();

        if (originLists.Count == 0) return;

        var originBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        originBody.Append(Ui.CardTitle(_l["studio.analytics.origin.title"]));
        var originNote = Ui.Label(_l["studio.analytics.origin.note"], dim: true);
        originNote.AddCssClass("caption");
        originBody.Append(originNote);

        var grid = Gtk.Grid.New();
        grid.SetColumnSpacing(20);
        grid.SetRowSpacing(16);
        grid.SetColumnHomogeneous(true);
        for (var i = 0; i < originLists.Count; i++)
        {
            var list = originLists[i];
            var col = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            var h = Ui.Label(list.Title);
            h.AddCssClass("heading");
            col.Append(h);
            foreach (var row in list.Rows)
            {
                var lbl = list.Label(row.Key);
                col.Append(ProgressBarRow(lbl, _l.Number(row.Views) + " (" + _l.Percent(row.Share) + ")", row.Share, ltrLabel: list.Ltr && row.Key != TrafficData.OtherOrigin));
            }

            grid.Attach(col, i % 2, i / 2, 1, 1);
        }

        originBody.Append(grid);
        host.Append(Ui.Card(originBody));
    }

    private string MapLabel(string prefix, string key)
    {
        var full = prefix + key;
        var v = _l[full];
        return v == full ? key : v;
    }

    private static Gtk.Box ProgressBarRow(string label, string readout, double share, bool ltrLabel)
    {
        var item = Gtk.Box.New(Gtk.Orientation.Vertical, 3);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        var name = Ui.Label(ltrLabel ? Localizer.IsolateLtr(label) : Localizer.Isolate(label));
        name.SetHexpand(true);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetWrap(false);
        head.Append(name);
        var val = Ui.Label(readout, dim: true);
        val.SetWrap(false);
        head.Append(val);
        item.Append(head);

        var bar = Gtk.ProgressBar.New();
        bar.SetFraction(Math.Max(0.01, Math.Min(1.0, share)));
        item.Append(bar);
        return item;
    }

    private string Summary(IReadOnlyList<(DateTime Date, double Value)> s)
    {
        if (s.Count == 0) return "";
        var max = s.OrderByDescending(p => p.Value).First();
        return _l.Format("studio.analytics.chartSummary",
            MetricLabel(_vm.Metric),
            _l.ShortDate(s[0].Date),
            _l.ShortDate(s[^1].Date),
            ValueLabel(max.Value),
            _l.ShortDate(max.Date));
    }

    private void Card(string label, string value, int? changePercent, string? metric = null)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 1);
        var name = Ui.Label(label, dim: true);
        name.AddCssClass("caption-heading");
        name.SetWrap(false);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        var v = Ui.Label(value);
        v.AddCssClass("title-2");
        box.Append(name);
        box.Append(v);
        if (changePercent is { } pct)
        {
            var c = Ui.Label(_l.Format("studio.analytics.change", _l.SignedPercent(pct / 100.0)), dim: true);
            c.AddCssClass("caption");
            c.SetWrap(false);
            c.SetEllipsize(Pango.EllipsizeMode.End);
            box.Append(c);
        }

        Gtk.Widget tile;
        if (metric != null)
        {
            var on = string.Equals(_vm.Metric, metric, StringComparison.Ordinal) || (metric == "watchTime" && _vm.Metric == "watch");
            var button = Gtk.ToggleButton.New();
            button.SetChild(box);
            button.SetActive(on);
            button.OnToggled += (_, _) =>
            {
                if (button.GetActive() && _vm.Metric != metric) _vm.Metric = metric;
                else if (!button.GetActive() && (_vm.Metric == metric || (metric == "watchTime" && _vm.Metric == "watch"))) button.SetActive(true);
            };
            Ui.Named(button, _l.Format("studio.analytics.readout", _l["studio.analytics.metric"], label));
            tile = button;
        }
        else
        {
            var plain = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            plain.Append(box);
            tile = plain;
        }

        tile.AddCssClass("card");
        tile.AddCssClass("kpi");
        tile.SetSizeRequest(-1, KpiHeight);
        box.SetMarginStart(4);
        box.SetMarginEnd(4);
        _totals.Append(tile);
    }

    private void DrawChart(Cairo.Context cr, int w, int h)
    {
        var s = _vm.Series;
        if (s.Count == 0)
        {
            _layout = null;
            return;
        }

        var layout = ChartLayout.Compute(w, h, s.Select(p => p.Value).ToList(), integer: !_vm.IsWatchTimeMetric, _l.IsRtl);
        _layout = layout;
        _chart.GetColor(out var fg);

        cr.LineWidth = 1;
        foreach (var tick in layout.Ticks)
        {
            var y = Math.Round(tick.Y) + 0.5;
            cr.SetSourceRgba(fg.Red, fg.Green, fg.Blue, tick.Value == 0 ? 0.6 : 0.18);
            cr.SetDash(tick.Value == 0 ? System.Array.Empty<double>() : new double[] { 4, 4 }, 0);
            cr.MoveTo(layout.PlotLeft, y);
            cr.LineTo(layout.PlotRight, y);
            cr.Stroke();
            var label = AxisLabel(tick.Value);
            DrawText(cr, fg, label, layout.AxisLabelEdge, tick.Y, layout.Rtl ? 0 : 1, 0.5);
        }

        cr.SetDash(System.Array.Empty<double>(), 0);
        var edge = StudioTheme.BarEdge(Adw.StyleManager.GetDefault().GetDark());
        foreach (var bar in layout.Bars.Where(b => b.Height > 0))
        {
            cr.SetSourceRgba(0.957, 0.682, 0.227, 0.22);
            cr.Rectangle(bar.X - 2, bar.Y - 2, bar.Width + 4, bar.Height + 2);
            cr.Fill();
            using var gold = new Cairo.LinearGradient(0, bar.Y, 0, bar.Y + bar.Height);
            gold.AddColorStopRgb(0, 0.984, 0.776, 0.380);
            gold.AddColorStopRgb(1, 0.878, 0.588, 0.165);
            cr.SetSource(gold);
            var (x, y, right, bottom) = edge == null
                ? (bar.X, bar.Y, bar.X + bar.Width, bar.Y + bar.Height)
                : (Math.Round(bar.X), Math.Round(bar.Y), Math.Round(bar.X + bar.Width), Math.Round(bar.Y + bar.Height));
            cr.Rectangle(x, y, right - x, bottom - y);
            cr.Fill();
            if (edge is not { } c || right - x < 2 || bottom - y < 2) continue;
            cr.SetSourceRgb(((c >> 16) & 255) / 255.0, ((c >> 8) & 255) / 255.0, (c & 255) / 255.0);
            cr.Rectangle(x + 0.5, y + 0.5, right - x - 1, bottom - y - 1);
            cr.Stroke();
        }

        foreach (var (index, x) in layout.Dates)
        {
            var align = index == 0 ? (layout.Rtl ? 1 : 0) : index == s.Count - 1 ? (layout.Rtl ? 0 : 1) : 0.5;
            DrawText(cr, fg, _l.ShortDate(s[index].Date), x, layout.PlotBottom + 4, align, 0);
        }

        if (layout.Empty)
        {
            DrawText(cr, fg, EmptyChartLabel(), (layout.PlotLeft + layout.PlotRight) / 2, (layout.PlotTop + layout.PlotBottom) / 2, 0.5, 0.5);
        }
    }

    private string MetricLabel(string metric) => metric switch
    {
        "watchTime" or "watch" => _l["studio.analytics.watchTime"],
        "likes" => _l["studio.analytics.likes"],
        "comments" => _l["studio.analytics.comments"],
        "subscribers" => _l["studio.analytics.subscribers"],
        _ => _l["studio.analytics.views"],
    };

    private string EmptyChartLabel() => _vm.Metric switch
    {
        "watchTime" or "watch" => _l["studio.analytics.emptyWatch"],
        "likes" => _l["studio.analytics.emptyLikes"],
        "comments" => _l["studio.analytics.emptyComments"],
        "subscribers" => _l["studio.analytics.emptySubscribers"],
        _ => _l["studio.analytics.emptyViews"],
    };

    private string AxisLabel(double value) => _vm.IsWatchTimeMetric
        ? _l.WatchTimeInUnit(value, _vm.WatchTimeSeriesUsesHours)
        : _l.Compact(value);

    private string ValueLabel(double value) => _vm.IsWatchTimeMetric
        ? _l.WatchTimeInUnit(value, _vm.WatchTimeSeriesUsesHours)
        : _l.Number((long)value);

    private void DrawText(Cairo.Context cr, Gdk.RGBA fg, string text, double x, double y, double alignX, double alignY)
    {
        var layout = _chart.CreatePangoLayout(text);
        layout.GetPixelSize(out var tw, out var th);
        cr.SetSourceRgba(fg.Red, fg.Green, fg.Blue, 0.75);
        cr.MoveTo(x - (tw * alignX), y - (th * alignY));
        PangoCairo.Functions.ShowLayout(cr, layout);
    }

    private void OnHover(double x)
    {
        var s = _vm.Series;
        var index = _layout?.IndexAt(x);
        _chart.SetTooltipText(index is { } i && i < s.Count ? _l.Format("studio.analytics.readout", _l.ShortDate(s[i].Date), ValueLabel(s[i].Value)) : null);
    }
}
