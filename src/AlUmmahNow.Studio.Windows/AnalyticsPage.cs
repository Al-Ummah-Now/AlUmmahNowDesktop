using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Per-channel Studio Analytics and Per-Video Analytics (docs/studio-parity.md §8 &amp; §4):
/// 5 date ranges (7/28/90/365/All time), 6 tiles with % change, 5-metric daily chart + table,
/// Traffic sources &amp; top external sites, Where viewers watch, sortable paged Top content,
/// Updated timestamp note, per-section error retries, and in-page Per-Video Analytics with retention.
/// </summary>
internal sealed class AnalyticsPage
{
    private readonly Localizer _l;
    private readonly AnalyticsViewModel _vm;

    private readonly StackPanel _channelView = new() { Spacing = 18 };
    private readonly StackPanel _videoView = new() { Spacing = 18, Visibility = Visibility.Collapsed };

    private readonly ComboBox _range;
    private readonly TextBlock _channelBadge = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) }.Dim(0.8);
    private readonly TextBlock _updated = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) }.Dim(0.8);
    private readonly TextBlock _status = new TextBlock().Dim(0.8);
    private readonly StackPanel _overviewError = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly Grid _totals = new() { ColumnSpacing = 12 };
    private readonly Canvas _chart = new() { Height = 300, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _summary = new TextBlock { TextWrapping = TextWrapping.Wrap }.Dim(0.8);
    private readonly TextBlock _watchNote = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }.Dim(0.8);
    private readonly StackPanel _table = new();
    private readonly WrapRow _topSortBar = new();
    private readonly StackPanel _top = new() { Spacing = 4 };
    private readonly StackPanel _trafficHost = new() { Spacing = 18 };

    // Per-video view widgets (built once so BarChart canvases are never re-parented across re-renders)
    private readonly ComboBox _videoRange;
    private readonly TextBlock _videoTitle = new() { FontSize = 20, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _videoUpdated = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) }.Dim(0.8);
    private readonly TextBlock _videoLoading;
    private readonly StackPanel _videoError = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel _videoContent = new() { Spacing = 16, Visibility = Visibility.Collapsed };
    private readonly Grid _videoTiles = new() { ColumnSpacing = 12 };
    private readonly BarChart _videoDailyChart;
    private readonly StackPanel _videoDailyTable = new();
    private readonly FrameworkElement _videoDailyCard;
    private readonly BarChart _videoRetentionChart;
    private readonly StackPanel _videoRetentionTable = new();
    private readonly Expander _videoRetentionExpander;
    private readonly TextBlock _videoRetentionEmpty;
    private readonly FrameworkElement _videoRetentionCard;
    private readonly StackPanel _videoTrafficHost = new() { Spacing = 16 };

    private readonly Button _back;
    private bool _syncingRange;
    private Button? _picked;

    public AnalyticsPage(Localizer l, AnalyticsViewModel vm)
    {
        _l = l;
        _vm = vm;
        _videoDailyChart = new BarChart(l.IsRtl);
        _videoRetentionChart = new BarChart(l.IsRtl, 180);

        Root = new StackPanel { Spacing = 18, Padding = new Thickness(16, 4, 16, 16) };

        // Channel overview header row
        var rangeItems = AnalyticsViewModel.RangePresets.Select(RangeLabel).ToList();
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        _range = new ComboBox { Header = l["studio.analytics.range"], ItemsSource = rangeItems, SelectedIndex = 1, MinWidth = 180 };
        AutomationProperties.SetAutomationId(_range, "AnalyticsRange");
        _range.SelectionChanged += (_, _) =>
        {
            if (_syncingRange) return;
            var i = Math.Max(0, _range.SelectedIndex);
            if (i < AnalyticsViewModel.RangePresets.Count) _vm.RangePreset = AnalyticsViewModel.RangePresets[i];
        };
        topRow.Children.Add(_range);
        topRow.Children.Add(_channelBadge);
        topRow.Children.Add(_updated);
        _channelView.Children.Add(topRow);
        _channelView.Children.Add(_status);
        _channelView.Children.Add(_overviewError);
        _channelView.Children.Add(_totals);

        // Two-column row: daily chart card + sortable Top content card
        var columns = new Grid { ColumnSpacing = 20 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        columns.SizeChanged += (_, e) => columns.ColumnDefinitions[1].Width = new GridLength(e.NewSize.Width >= 1500 ? 440 : e.NewSize.Width < 900 ? 300 : 380);

        var chartBody = new StackPanel { Spacing = 10 };
        chartBody.Children.Add(Heading(l["studio.analytics.daily"]));
        AutomationProperties.SetAccessibilityView(_chart, AccessibilityView.Raw);
        _chart.SizeChanged += (_, _) => DrawChart();
        SystemBrushes.Painted += () => _chart.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, DrawChart);
        chartBody.Children.Add(_chart);
        chartBody.Children.Add(_summary);
        _watchNote.Text = l["studio.analytics.watchTimeNote"];
        chartBody.Children.Add(_watchNote);
        chartBody.Children.Add(new Expander { Header = l["studio.analytics.table"], Content = _table, HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) });
        var chartCard = LanternGlass.Card(chartBody);
        chartCard.VerticalAlignment = VerticalAlignment.Top;
        columns.Children.Add(chartCard);

        var topBody = new StackPanel { Spacing = 8 };
        topBody.Children.Add(Heading(l["studio.analytics.top"]));
        topBody.Children.Add(_topSortBar);
        topBody.Children.Add(_top);
        var topCard = LanternGlass.Card(topBody);
        topCard.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(topCard, 1);
        columns.Children.Add(topCard);

        _channelView.Children.Add(columns);
        _channelView.Children.Add(_trafficHost);

        // Per-video analytics view
        _back = Ui.Button(l["studio.analytics.backToAnalytics"], _vm.CloseVideo, id: "AnalyticsBackToChannel");
        _videoView.Children.Add(_back);
        var videoHeader = new Grid { ColumnSpacing = 12 };
        videoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        videoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _videoTitle.VerticalAlignment = VerticalAlignment.Center;
        _videoTitle.TextReadingOrder = TextReadingOrder.UseFlowDirection;
        videoHeader.Children.Add(_videoTitle);
        _videoRange = new ComboBox { Header = l["studio.analytics.range"], ItemsSource = rangeItems, SelectedIndex = 1, MinWidth = 180 };
        _videoRange.SelectionChanged += (_, _) =>
        {
            if (_syncingRange) return;
            var i = Math.Max(0, _videoRange.SelectedIndex);
            if (i < AnalyticsViewModel.RangePresets.Count) _vm.RangePreset = AnalyticsViewModel.RangePresets[i];
        };
        Grid.SetColumn(_videoRange, 1);
        videoHeader.Children.Add(_videoRange);
        _videoView.Children.Add(videoHeader);
        _videoView.Children.Add(_videoUpdated);

        _videoLoading = Ui.Text(l["studio.shell.loading"], dim: true);
        _videoLoading.Visibility = Visibility.Collapsed;
        _videoView.Children.Add(_videoLoading);

        _videoError.Children.Add(Ui.Text(l["studio.analytics.failed"]));
        _videoError.Children.Add(Ui.Button(l["studio.analytics.retry"], () => _vm.LoadSelectedVideoAsync()));
        _videoView.Children.Add(_videoError);

        _videoContent.Children.Add(_videoTiles);

        var videoDailyBody = new StackPanel { Spacing = 8 };
        videoDailyBody.Children.Add(Heading(l["studio.analytics.viewsChart"]));
        videoDailyBody.Children.Add(_videoDailyChart.View);
        videoDailyBody.Children.Add(new Expander { Header = l["studio.analytics.table"], Content = _videoDailyTable, HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) });
        _videoDailyCard = LanternGlass.Card(videoDailyBody);
        _videoContent.Children.Add(_videoDailyCard);

        var videoRetBody = new StackPanel { Spacing = 8 };
        videoRetBody.Children.Add(Heading(l["studio.analytics.retention.title"]));
        videoRetBody.Children.Add(Ui.Text(l["studio.analytics.retention.note"], dim: true));
        videoRetBody.Children.Add(_videoRetentionChart.View);
        _videoRetentionExpander = new Expander { Header = l["studio.analytics.table"], Content = _videoRetentionTable, HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        videoRetBody.Children.Add(_videoRetentionExpander);
        _videoRetentionEmpty = Ui.Text(l["studio.analytics.retention.notEnough"], dim: true);
        videoRetBody.Children.Add(_videoRetentionEmpty);
        _videoRetentionCard = LanternGlass.Card(videoRetBody);
        _videoContent.Children.Add(_videoRetentionCard);

        _videoContent.Children.Add(_videoTrafficHost);
        _videoView.Children.Add(_videoContent);

        Root.Children.Add(_channelView);
        Root.Children.Add(_videoView);

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public StackPanel Root { get; }

    /// <summary>The pointer is over the picked card (CI's scenario "cardhover" asks).</summary>
    public bool PickedIsHovered { get; private set; }

    /// <summary>The text of the picked card can be read on what is drawn behind it; null with no card on screen (CI's scenarios ask).</summary>
    public bool? PickedIsReadable => _picked is not { IsLoaded: true, ActualHeight: > 0 } card ? null
        : LanternGlass.Presenter(card) is { } drawn && ((StackPanel)card.Content).Children.OfType<TextBlock>().All(t => LanternGlass.IsReadable(t.Foreground, drawn.Background));

    /// <summary>The chart has bars, and each is seen on its card, by its fill or its edge (CI's scenarios ask).</summary>
    public bool ChartIsSeen
    {
        get
        {
            var card = LanternGlass.Res("StudioCardBrush");
            var bars = _chart.Children.OfType<Rectangle>().Where(r => r.RadiusX > 0).ToList();
            return bars.Count > 0 && bars.All(b => b.ActualHeight > 0 && (LanternGlass.IsReadable(b.Fill, card, 3) || LanternGlass.IsReadable(b.Stroke, card, 3)));
        }
    }

    private string RangeLabel(AnalyticsRangePreset preset) => preset switch
    {
        AnalyticsRangePreset.Days7 => _l.Format("studio.analytics.days7", 7),
        AnalyticsRangePreset.AllTime => _l["studio.analytics.allTime"],
        _ => _l.Plural("studio.analytics.days", AnalyticsDateWindow.DaysFor(preset)),
    };

    private static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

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
            if (_range.SelectedIndex != idx) _range.SelectedIndex = idx;
            if (_videoRange.SelectedIndex != idx) _videoRange.SelectedIndex = idx;
        }
        finally
        {
            _syncingRange = false;
        }
    }

    private void Render()
    {
        SyncRangeSelectors();
        _channelView.Visibility = _vm.IsViewingVideo ? Visibility.Collapsed : Visibility.Visible;
        _videoView.Visibility = _vm.IsViewingVideo ? Visibility.Visible : Visibility.Collapsed;

        if (_vm.IsViewingVideo)
        {
            RenderVideoView();
            return;
        }

        RenderChannelView();
    }

    private void RenderChannelView()
    {
        _channelBadge.Text = _vm.ActiveChannel is { } ch ? Localizer.Isolate(ch.Name) : "";
        _updated.Text = !_vm.IsLoading && _vm.TotalsUpdatedAt is { } at
            ? _l.Format("studio.analytics.totalsUpdated", _l.ShortDateTime(at))
            : "";

        _status.Text = _vm.IsLoading
            ? _l["studio.shell.loading"]
            : _vm.OverviewFailed ? ""
            : _vm.Series.Count == 0 && (_vm.Overview != null || _vm.Data != null) ? _l["studio.analytics.empty"]
            : "";

        _overviewError.Children.Clear();
        if (!_vm.IsLoading && _vm.OverviewFailed)
        {
            _overviewError.Visibility = Visibility.Visible;
            _overviewError.Children.Add(Ui.Text(_l[_vm.ErrorKey ?? "studio.analytics.failed"]));
            _overviewError.Children.Add(Ui.Button(_l["studio.analytics.retry"], () => _vm.LoadAsync()));
        }
        else
        {
            _overviewError.Visibility = Visibility.Collapsed;
        }

        _picked = null;
        _totals.Children.Clear();
        _totals.ColumnDefinitions.Clear();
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

        var s = _vm.Series;
        _table.Children.Clear();
        foreach (var p in s)
            _table.Children.Add(new TextBlock { Text = _l.ShortDate(p.Date) + "    " + ValueLabel(p.Value) });

        if (s.Count > 0)
        {
            var max = s.OrderByDescending(p => p.Value).First();
            _summary.Text = _l.Format("studio.analytics.chartSummary",
                MetricLabel(_vm.Metric),
                _l.ShortDate(s[0].Date), _l.ShortDate(s[^1].Date), ValueLabel(max.Value), _l.ShortDate(max.Date));
        }
        else
        {
            _summary.Text = "";
        }

        DrawChart();
        RenderTopContent();
        RenderTrafficAndOrigins(_trafficHost, _vm.OverviewFailed ? TrafficData.Empty : _vm.Traffic, showTrafficEmpty: !_vm.OverviewFailed && _vm.Overview != null);
    }

    private void RenderTopContent()
    {
        _topSortBar.Children.Clear();
        AddSortChip(TopContentSort.Views, _l["studio.analytics.views"]);
        AddSortChip(TopContentSort.WatchTime, _l["studio.analytics.watchTime"]);
        AddSortChip(TopContentSort.AvgViewDuration, _l["studio.analytics.avgViewDuration"]);

        _top.Children.Clear();
        if (_vm.TopFailed)
        {
            _top.Children.Add(Ui.Text(_l["studio.analytics.failed"], dim: true));
            _top.Children.Add(Ui.Button(_l["studio.analytics.retry"], () => _vm.LoadTopAsync()));
            return;
        }

        var items = _vm.TopContent;
        if (items.Count == 0)
        {
            if (!_vm.IsLoading) _top.Children.Add(Ui.Text(_l["studio.analytics.empty"], dim: true));
            return;
        }

        var watchHours = Localizer.WatchTimeUsesHours(items.Max(x => x.WatchTimeSeconds));
        var rank = 0;
        foreach (var v in items)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new TextBlock
            {
                Text = _l.Number(++rank),
                FontWeight = FontWeights.SemiBold,
                Foreground = LanternGlass.Res("StudioMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });

            var hasThumb = Uri.TryCreate(v.ThumbnailUrl, UriKind.Absolute, out var thumbUrl);
            var tile = hasThumb
                ? LanternGlass.Picture(new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(thumbUrl) { DecodePixelWidth = 144 }, new CornerRadius(6))
                : new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xFF, 0x18, 0x44, 0x56), HighContrastRole.Window),
                    Child = new FontIcon { Glyph = "\uE8B2", FontSize = 16, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
                };
            tile.Width = 72;
            tile.Height = 40;
            Grid.SetColumn(tile, 1);
            row.Children.Add(tile);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            var title = v.TitleFor(_l.Language);
            text.Children.Add(new TextBlock
            {
                Text = Localizer.Isolate(title),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextReadingOrder = TextReadingOrder.UseFlowDirection,
            });
            var meta = _l.Join(
                _l.Views(v.Views),
                v.WatchTimeSeconds > 0 ? _l.WatchTime(v.WatchTimeSeconds, watchHours) : null,
                v.AvgViewDurationSeconds > 0 ? _l.Duration(v.AvgViewDurationSeconds) : null);
            text.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 12,
                TextWrapping = TextWrapping.WrapWholeWords,
                Foreground = LanternGlass.Res("StudioMutedBrush"),
                TextReadingOrder = TextReadingOrder.UseFlowDirection,
            });
            Grid.SetColumn(text, 2);
            row.Children.Add(text);

            var item = v;
            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 2, 4, 2),
            };
            btn.Click += (_, _) => Ui.Observe(_vm.OpenVideoAsync(item.VideoId, item.TitleFor(_l.Language)), "OpenVideoAsync");
            AutomationProperties.SetName(btn, title);
            _top.Children.Add(btn);
        }

        if (!string.IsNullOrEmpty(_vm.TopCursor))
        {
            var more = Ui.Button(_l["studio.analytics.loadMore"], () => _vm.LoadMoreTopAsync(), id: "AnalyticsTopLoadMore");
            more.IsEnabled = !_vm.IsLoadingMoreTop;
            more.Margin = new Thickness(0, 8, 0, 0);
            _top.Children.Add(more);
        }
    }

    private void AddSortChip(TopContentSort sort, string label)
    {
        var active = _vm.TopSort == sort;
        var b = Ui.Button(label, () => _vm.ChangeTopSortAsync(sort), accent: active);
        b.FontSize = 12;
        b.Padding = new Thickness(8, 4, 8, 4);
        _topSortBar.Children.Add(b);
    }

    private void RenderVideoView()
    {
        _back.Content = _l[_vm.SelectedCollaborationId == null ? "studio.analytics.backToAnalytics" : "studio.collab.joined"];
        _videoTitle.Text = Localizer.Isolate(_vm.SelectedVideoTitle ?? "");
        _videoUpdated.Text = !_vm.IsVideoLoading && _vm.TotalsUpdatedAt is { } at
            ? _l.Format("studio.analytics.totalsUpdated", _l.ShortDateTime(at))
            : "";

        if (_vm.IsVideoLoading)
        {
            _videoLoading.Visibility = Visibility.Visible;
            _videoError.Visibility = Visibility.Collapsed;
            _videoContent.Visibility = Visibility.Collapsed;
            return;
        }

        if (_vm.VideoFailed || _vm.VideoAnalytics == null)
        {
            _videoLoading.Visibility = Visibility.Collapsed;
            _videoError.Visibility = Visibility.Visible;
            _videoContent.Visibility = Visibility.Collapsed;
            return;
        }

        _videoLoading.Visibility = Visibility.Collapsed;
        _videoError.Visibility = Visibility.Collapsed;
        _videoContent.Visibility = Visibility.Visible;

        var v = _vm.VideoAnalytics;
        // 5 tiles matching web VideoAnalytics.tsx
        _videoTiles.Children.Clear();
        _videoTiles.ColumnDefinitions.Clear();
        var lifetimeNote = v.RangeViews.HasValue ? _l.Format("studio.analytics.lifetimeViews", _l.Views(v.Views)) : null;
        AddStaticTile(_videoTiles, _l["studio.analytics.views"], _l.Stat(v.PeriodViews), lifetimeNote);
        AddStaticTile(_videoTiles, _l["studio.analytics.watchTime"], _l.WatchTime(v.WatchTimeSeconds));
        AddStaticTile(_videoTiles, _l["studio.analytics.avgViewDuration"], _l.Duration(v.AvgViewDurationSeconds));
        AddStaticTile(_videoTiles, _l["studio.analytics.likes"], _l.Stat(v.PeriodLikes));
        AddStaticTile(_videoTiles, _l["studio.analytics.comments"], _l.Stat(v.PeriodComments));

        // Views per day chart + table
        _videoDailyTable.Children.Clear();
        if (v.Daily.Count > 0)
        {
            var dates = v.Daily.Select(d => _l.ShortDate(d.Day)).ToList();
            var values = v.Daily.Select(d => (double)d.Views).ToList();
            _videoDailyChart.Set(values, dates, integer: true, x => _l.Compact(x),
                i => _l.Format("studio.analytics.readout", dates[i], _l.Number((long)values[i])),
                _l["studio.analytics.emptyViews"]);
            for (var i = 0; i < v.Daily.Count; i++)
                _videoDailyTable.Children.Add(new TextBlock { Text = dates[i] + "    " + _l.Number(v.Daily[i].Views) });
            _videoDailyCard.Visibility = Visibility.Visible;
        }
        else
        {
            _videoDailyCard.Visibility = Visibility.Collapsed;
        }

        // Audience retention
        _videoRetentionTable.Children.Clear();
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
                _videoRetentionTable.Children.Add(new TextBlock { Text = labels[i] + "    " + _l.Percent(points[i].Share) });
            _videoRetentionChart.View.Visibility = Visibility.Visible;
            _videoRetentionExpander.Visibility = Visibility.Visible;
            _videoRetentionEmpty.Visibility = Visibility.Collapsed;
        }
        else
        {
            _videoRetentionChart.View.Visibility = Visibility.Collapsed;
            _videoRetentionExpander.Visibility = Visibility.Collapsed;
            _videoRetentionEmpty.Visibility = Visibility.Visible;
        }

        RenderTrafficAndOrigins(_videoTrafficHost, v.Traffic, showTrafficEmpty: true);
    }

    private static void AddStaticTile(Grid grid, string label, string value, string? note = null)
    {
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = LanternGlass.Res("StudioTextBrush") });
        if (!string.IsNullOrEmpty(note))
            content.Children.Add(new TextBlock { Text = note, FontSize = 11.5, Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap });
        var inner = new Border
        {
            Child = content,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(14),
            Background = LanternGlass.Res("StudioCardBrush"),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(1),
        };
        var card = LanternGlass.GlowingGlass(inner, 14, 0.2f, 20f);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(card, grid.Children.Count);
        grid.Children.Add(card);
    }

    private void RenderTrafficAndOrigins(StackPanel host, TrafficData traffic, bool showTrafficEmpty)
    {
        host.Children.Clear();
        if (!showTrafficEmpty && traffic.TotalViews <= 0) return;

        // Traffic sources card
        var trafficBody = new StackPanel { Spacing = 8 };
        trafficBody.Children.Add(Heading(_l["studio.analytics.traffic.title"]));
        trafficBody.Children.Add(new TextBlock { Text = _l["studio.analytics.traffic.note"], FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush") });
        var sourceRows = traffic.TrafficRows();
        if (sourceRows.Count == 0)
        {
            trafficBody.Children.Add(Ui.Text(_l["studio.analytics.empty"], dim: true));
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
                trafficBody.Children.Add(ProgressBarRow(label, _l.Number(row.Views) + " (" + share + ")", row.Share, ltrLabel: false));
            }
        }

        if (traffic.ExternalHosts.Count > 0)
        {
            trafficBody.Children.Add(new TextBlock
            {
                Text = _l["studio.analytics.traffic.externalTitle"],
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 2),
            });
            foreach (var ext in traffic.ExternalHosts)
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = Localizer.IsolateLtr(ext.Host), TextTrimming = TextTrimming.CharacterEllipsis });
                var v = new TextBlock { Text = _l.Number(ext.Views), Foreground = LanternGlass.Res("StudioMutedBrush") };
                Grid.SetColumn(v, 1);
                row.Children.Add(v);
                trafficBody.Children.Add(row);
            }
        }

        host.Children.Add(LanternGlass.Card(trafficBody));

        // Viewer origins card (shown only when at least one list has rows)
        var originLists = new List<(string Title, IReadOnlyList<TrafficBreakdownRow> Rows, Func<string, string> Label, bool Ltr)>
        {
            (_l["studio.analytics.origin.surfacesTitle"], traffic.OriginRows(traffic.Surfaces), k => MapLabel("studio.analytics.origin.surface.", k), false),
            (_l["studio.analytics.origin.devicesTitle"], traffic.OriginRows(traffic.Devices), k => MapLabel("studio.analytics.origin.device.", k), false),
            (_l["studio.analytics.origin.countriesTitle"], traffic.OriginRows(traffic.Countries, limit: 10), k => k == TrafficData.OtherOrigin ? _l["studio.analytics.origin.otherCountries"] : _l.CountryName(k), false),
            (_l["studio.analytics.origin.campaignsTitle"], traffic.OriginRows(traffic.Campaigns), k => k == TrafficData.OtherOrigin ? _l["studio.analytics.origin.other"] : k, true),
        }.Where(x => x.Rows.Count > 0).ToList();

        if (originLists.Count == 0) return;

        var originBody = new StackPanel { Spacing = 10 };
        originBody.Children.Add(Heading(_l["studio.analytics.origin.title"]));
        originBody.Children.Add(new TextBlock { Text = _l["studio.analytics.origin.note"], FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush") });
        var grid = new Grid { ColumnSpacing = 20, RowSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < (originLists.Count + 1) / 2; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < originLists.Count; i++)
        {
            var list = originLists[i];
            var col = new StackPanel { Spacing = 6 };
            col.Children.Add(new TextBlock { Text = list.Title, FontWeight = FontWeights.SemiBold });
            foreach (var row in list.Rows)
            {
                var lbl = list.Label(row.Key);
                col.Children.Add(ProgressBarRow(lbl, _l.Number(row.Views) + " (" + _l.Percent(row.Share) + ")", row.Share, ltrLabel: list.Ltr && row.Key != TrafficData.OtherOrigin));
            }

            Grid.SetRow(col, i / 2);
            Grid.SetColumn(col, i % 2);
            grid.Children.Add(col);
        }

        originBody.Children.Add(grid);
        host.Children.Add(LanternGlass.Card(originBody));
    }

    private string MapLabel(string prefix, string key)
    {
        var full = prefix + key;
        var v = _l[full];
        return v == full ? key : v;
    }

    private static StackPanel ProgressBarRow(string label, string readout, double share, bool ltrLabel)
    {
        var item = new StackPanel { Spacing = 3 };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = ltrLabel ? Localizer.IsolateLtr(label) : Localizer.Isolate(label), TextTrimming = TextTrimming.CharacterEllipsis });
        var val = new TextBlock { Text = readout, Foreground = LanternGlass.Res("StudioMutedBrush") };
        Grid.SetColumn(val, 1);
        head.Children.Add(val);
        item.Children.Add(head);

        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = Math.Max(1, Math.Min(100, share * 100.0)), Height = 6 };
        item.Children.Add(bar);
        return item;
    }

    /// <summary>A metric tile; chartable metrics are buttons that pick the chart's metric (the picked one glows gold).</summary>
    private void Card(string label, string value, int? changePercent, string? metric = null)
    {
        var content = new StackPanel { Spacing = 1 };
        content.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LanternGlass.Res("StudioMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = LanternGlass.Res("StudioTextBrush") });
        if (changePercent is { } pct)
        {
            content.Children.Add(new TextBlock
            {
                Text = _l.Format("studio.analytics.change", _l.SignedPercent(pct / 100.0)),
                FontSize = 11,
                Foreground = LanternGlass.Res("StudioMutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var on = metric != null && (string.Equals(_vm.Metric, metric, StringComparison.Ordinal) || (metric == "watchTime" && _vm.Metric == "watch"));
        FrameworkElement inner;
        if (metric != null)
        {
            var b = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(14),
                Background = LanternGlass.Res(on ? "StudioPickedCardBrush" : "StudioCardBrush"),
                BorderBrush = LanternGlass.Res(on ? "StudioPickedEdgeBrush" : "StudioEdgeBrush"),
                BorderThickness = new Thickness(on ? 2 : 1),
            };
            foreach (var state in new[] { "PointerOver", "Pressed" })
            {
                b.Resources["ButtonBackground" + state] = b.Background;
                b.Resources["ButtonBorderBrush" + state] = LanternGlass.Res(on ? "StudioPickedEdgeBrush" : "StudioEdgeStrongBrush");
            }

            b.Click += (_, _) => _vm.Metric = metric;
            b.PointerEntered += (_, _) => PickedIsHovered = on;
            b.PointerExited += (_, _) => PickedIsHovered = false;
            if (on) _picked = b;
            AutomationProperties.SetName(b, _l.Format("studio.analytics.readout", _l["studio.analytics.metric"], label) + ", " + value);
            inner = b;
        }
        else
        {
            inner = new Border
            {
                Child = content,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(14),
                Background = LanternGlass.Res("StudioCardBrush"),
                BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
                BorderThickness = new Thickness(1),
            };
            AutomationProperties.SetName(inner, label + ": " + value);
        }

        var card = LanternGlass.GlowingGlass(inner, 14, on ? 0.5f : 0.2f, on ? 30f : 20f);
        _totals.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(card, _totals.Children.Count);
        _totals.Children.Add(card);
    }

    private void DrawChart()
    {
        _chart.Children.Clear();
        var s = _vm.Series;
        var w = _chart.ActualWidth > 0 ? _chart.ActualWidth : 900;
        if (s.Count == 0) return;
        var layout = ChartLayout.Compute(w, _chart.Height, s.Select(p => p.Value).ToList(), integer: !_vm.IsWatchTimeMetric, _l.IsRtl);
        var text = ChartBrush("TextFillColorSecondaryBrush");
        var grid = ChartBrush("DividerStrokeColorDefaultBrush");
        var baseline = ChartBrush("ControlStrongStrokeColorDefaultBrush");
        var accent = LanternGlass.Res("StudioChartBrush");
        var edge = LanternGlass.Res("StudioChartEdgeBrush");

        foreach (var tick in layout.Ticks)
        {
            var line = new Line { X1 = layout.PlotLeft, X2 = layout.PlotRight, Y1 = tick.Y, Y2 = tick.Y, Stroke = tick.Value == 0 ? baseline : grid, StrokeThickness = 1 };
            if (tick.Value != 0) line.StrokeDashArray = new DoubleCollection { 4, 4 };
            _chart.Children.Add(line);
            var label = Label(AxisLabel(tick.Value), text);
            label.Width = ChartLayout.AxisWidth - 8;
            label.TextAlignment = layout.Rtl ? TextAlignment.Left : TextAlignment.Right;
            Canvas.SetLeft(label, layout.Rtl ? layout.AxisLabelEdge : layout.AxisLabelEdge - label.Width);
            Canvas.SetTop(label, tick.Y - 9);
            _chart.Children.Add(label);
        }

        foreach (var bar in layout.Bars)
        {
            if (bar.Height > 0)
            {
                var (x, y) = (Math.Round(bar.X), Math.Round(bar.Y));
                var rect = new Rectangle { Width = Math.Max(1, Math.Round(bar.X + bar.Width) - x), Height = Math.Max(1, Math.Round(bar.Y + bar.Height) - y), Fill = accent, Stroke = edge, StrokeThickness = 1, RadiusX = 2, RadiusY = 2 };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, y);
                _chart.Children.Add(rect);
            }

            var hit = new Rectangle { Width = bar.SlotWidth, Height = layout.PlotBottom - layout.PlotTop, Fill = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0)) };
            ToolTipService.SetToolTip(hit, _l.Format("studio.analytics.readout", _l.ShortDate(s[bar.Index].Date), ValueLabel(s[bar.Index].Value)));
            Canvas.SetLeft(hit, bar.SlotX);
            Canvas.SetTop(hit, layout.PlotTop);
            _chart.Children.Add(hit);
        }

        foreach (var (index, x) in layout.Dates)
        {
            var label = Label(_l.ShortDate(s[index].Date), text);
            label.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var width = label.DesiredSize.Width;
            var first = index == 0;
            var last = index == s.Count - 1;
            var left = first ? (layout.Rtl ? x - width : x) : last ? (layout.Rtl ? x : x - width) : x - (width / 2);
            Canvas.SetLeft(label, Math.Clamp(left, 0, Math.Max(0, w - width)));
            Canvas.SetTop(label, layout.PlotBottom + 3);
            _chart.Children.Add(label);
        }

        if (layout.Empty)
        {
            var empty = Label(EmptyChartLabel(), text);
            empty.Width = layout.PlotRight - layout.PlotLeft;
            empty.TextAlignment = TextAlignment.Center;
            Canvas.SetLeft(empty, layout.PlotLeft);
            Canvas.SetTop(empty, ((layout.PlotTop + layout.PlotBottom) / 2) - 10);
            _chart.Children.Add(empty);
        }
    }

    private static Brush ChartBrush(string key) =>
        LanternGlass.IsHighContrast ? SystemBrushes.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text) : (Brush)Application.Current.Resources[key];

    private static TextBlock Label(string value, Brush brush) => new() { Text = value, FontSize = 12, Foreground = brush };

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
}
