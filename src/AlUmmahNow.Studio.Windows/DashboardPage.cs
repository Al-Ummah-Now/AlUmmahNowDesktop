using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Shell;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Dashboard (web <c>StudioDashboard.tsx</c> and <c>RecentComments.tsx</c>):
/// invite welcome banner, empty-channel welcome state, Needs attention, Recent uploads, Latest video,
/// Comments awaiting review, Drafts and scheduled, Channel totals, Recent comments, and Quick links.
/// </summary>
internal sealed class DashboardPage
{
    private readonly Localizer _l;
    private readonly DashboardViewModel _vm;
    private readonly Action<string> _openPage;
    private readonly Action<string?> _openVideos;
    private readonly Action<string?> _openComments;
    private readonly Action<DashboardQuickLinkKind> _openQuickLink;
    private readonly StackPanel _body = new() { Spacing = 16 };
    private readonly Grid _cards = new() { ColumnSpacing = 16, RowSpacing = 16 };
    private bool _twoColumns = true;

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

        Root = new StackPanel { Spacing = 16, Padding = new Thickness(16, 4, 16, 16) };
        Root.Children.Add(_body);
        Root.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 760;
            if (wide == _twoColumns) return;
            _twoColumns = wide;
            Render();
        };

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public StackPanel Root { get; }

    private void Render()
    {
        _body.Children.Clear();
        _cards.Children.Clear();
        _cards.ColumnDefinitions.Clear();
        _cards.RowDefinitions.Clear();

        if (_vm.ShowInviteWelcome)
            _body.Children.Add(BuildInviteWelcome());

        if (_vm.IsLoading && !_vm.HasLoaded)
        {
            _body.Children.Add(Ui.Text(_l["studio.shell.loading"], dim: true));
            return;
        }

        if (!_vm.CanSeeVideos)
        {
            var modCards = new List<FrameworkElement>();
            if (_vm.CanModerate)
            {
                modCards.Add(BuildHeldCard());
                modCards.Add(BuildRecentCommentsCard());
            }

            if (modCards.Count > 0)
            {
                PopulateGrid(modCards);
                _body.Children.Add(_cards);
            }

            return;
        }

        if (_vm.IsWelcomeState)
        {
            _body.Children.Add(BuildWelcomeCard());
            return;
        }

        var cards = new List<FrameworkElement> { BuildTasksCard() };
        if (_vm.ShowRecentUploadsCard) cards.Add(BuildRecentUploadsCard());
        if (_vm.Latest != null) cards.Add(BuildLatestVideoCard(_vm.Latest));
        if (_vm.CanModerate) cards.Add(BuildHeldCard());
        cards.Add(BuildDraftsCard());
        if (_vm.CanSeeStats) cards.Add(BuildTotalsCard());
        if (_vm.CanModerate) cards.Add(BuildRecentCommentsCard());
        if (_vm.QuickLinks.Count > 0) cards.Add(BuildQuickLinksCard());

        PopulateGrid(cards);
        _body.Children.Add(_cards);
    }

    private void PopulateGrid(IReadOnlyList<FrameworkElement> cards)
    {
        var cols = _twoColumns ? 2 : 1;
        for (var c = 0; c < cols; c++)
            _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rows = (cards.Count + cols - 1) / cols;
        for (var r = 0; r < rows; r++)
            _cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            card.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(card, i / cols);
            Grid.SetColumn(card, i % cols);
            _cards.Children.Add(card);
        }
    }

    private FrameworkElement BuildInviteWelcome()
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var copy = new StackPanel { Spacing = 4 };
        copy.Children.Add(CardHeading(_l["studio.dashboard.inviteWelcome.title"]));
        copy.Children.Add(Ui.Text(_l["studio.dashboard.inviteWelcome.studio"], dim: true));
        row.Children.Add(copy);

        var dismiss = Ui.Button(_l["studio.dashboard.inviteWelcome.dismiss"], _vm.DismissInviteWelcome, id: "InviteWelcomeDismiss");
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(dismiss, 1);
        row.Children.Add(dismiss);

        var card = LanternGlass.Card(row);
        AutomationProperties.SetAutomationId(card, "InviteWelcomeBanner");
        return card;
    }

    private FrameworkElement BuildWelcomeCard()
    {
        var box = new StackPanel { Spacing = 10 };
        box.Children.Add(CardHeading(_l["studio.dashboard.welcome.title"]));
        box.Children.Add(Ui.Text(_l["studio.dashboard.welcome.body"], dim: true));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(Ui.Button(_l["studio.dashboard.welcome.upload"], () => _openPage(StudioPages.Uploads), accent: true, id: "DashboardWelcomeUpload"));
        box.Children.Add(actions);
        var card = LanternGlass.Card(box);
        AutomationProperties.SetAutomationId(card, "DashboardWelcomeCard");
        return card;
    }

    private FrameworkElement BuildTasksCard()
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(CardHeading(_l["studio.dashboard.tasks.title"]));
        if (_vm.TasksFailed || _vm.Counts == null)
        {
            body.Children.Add(FailedBlock(() => Ui.Observe(_vm.RetryTasksAsync(), "RetryTasksAsync")));
        }
        else if (_vm.Counts.AttentionCount == 0)
        {
            body.Children.Add(Ui.Text(_l["studio.dashboard.tasks.none"], dim: true));
        }
        else
        {
            body.Children.Add(TaskRow(_l["studio.dashboard.tasks.failed"], _vm.Counts.Failed, "failed"));
            body.Children.Add(TaskRow(_l["studio.dashboard.tasks.processing"], _vm.Counts.Processing, "processing"));
        }

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardTasksCard");
        return card;
    }

    private Button TaskRow(string label, int count, string status)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis });
        var n = new TextBlock { Text = _l.Number(count), FontWeight = FontWeights.SemiBold };
        Grid.SetColumn(n, 1);
        grid.Children.Add(n);
        var btn = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 8, 6, 8),
        };
        btn.Click += (_, _) => _openVideos(status);
        AutomationProperties.SetName(btn, label + ": " + _l.Number(count));
        return btn;
    }

    private FrameworkElement BuildRecentUploadsCard()
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(CardHeading(_l["studio.dashboard.recent.title"]));
        if (_vm.RecentFailed || _vm.Recent == null)
        {
            body.Children.Add(FailedBlock(() => Ui.Observe(_vm.RetryRecentAsync(), "RetryRecentAsync")));
        }
        else if (_vm.Recent.Count == 0)
        {
            body.Children.Add(Ui.Text(_l["studio.dashboard.recent.none"], dim: true));
        }
        else
        {
            foreach (var video in _vm.Recent)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var link = new HyperlinkButton
                {
                    Content = new TextBlock
                    {
                        Text = Localizer.Isolate(video.TitleFor(_l.Language)),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextReadingOrder = TextReadingOrder.UseFlowDirection,
                    },
                    Padding = new Thickness(0, 4, 0, 4),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                var v = video;
                link.Click += (_, _) => _openVideos(v.StudioStatus);
                row.Children.Add(link);

                var chip = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 2, 8, 2),
                    BorderThickness = new Thickness(1),
                    BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = StatusLabel(video.StudioStatus),
                        FontSize = 12,
                        Foreground = LanternGlass.Res("StudioMutedBrush"),
                    },
                };
                Grid.SetColumn(chip, 1);
                row.Children.Add(chip);
                body.Children.Add(row);
            }
        }

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardRecentCard");
        return card;
    }

    private FrameworkElement BuildLatestVideoCard(DashboardVideo latest)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CardHeading(_l["studio.dashboard.latest"]));

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var hasThumb = Uri.TryCreate(latest.ThumbnailUrl, UriKind.Absolute, out var thumbUri);
        var thumb = hasThumb
            ? LanternGlass.Picture(new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(thumbUri) { DecodePixelWidth = 224 }, new CornerRadius(6))
            : new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xFF, 0x18, 0x44, 0x56), HighContrastRole.Window),
                Child = new FontIcon { Glyph = "\uE8B2", FontSize = 20, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
            };
        thumb.Width = 112;
        thumb.Height = 64;
        thumb.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(thumb);

        var info = new StackPanel { Spacing = 4 };
        var titleLink = new HyperlinkButton
        {
            Content = new TextBlock
            {
                Text = Localizer.Isolate(latest.TitleFor(_l.Language)),
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextReadingOrder = TextReadingOrder.UseFlowDirection,
            },
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        titleLink.Click += (_, _) => _openVideos("published");
        info.Children.Add(titleLink);

        var countsLine = _l.Format(
            "studio.dashboard.counts",
            _l.CountNoun(latest.Views, "views"),
            _l.CountNoun(latest.LikesCount, "likes"),
            _l.CountNoun(latest.CommentsCount, "comments"));
        info.Children.Add(new TextBlock
        {
            Text = countsLine,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = LanternGlass.Res("StudioMutedBrush"),
            TextReadingOrder = TextReadingOrder.UseFlowDirection,
        });

        if (_vm.LatestWatchTimeSeconds is { } watchSeconds)
        {
            var watchBox = new StackPanel { Spacing = 1, Margin = new Thickness(0, 4, 0, 0) };
            watchBox.Children.Add(new TextBlock
            {
                Text = _l.Format("studio.dashboard.watchTime", DashboardViewModel.RecentDays),
                FontSize = 12,
                Foreground = LanternGlass.Res("StudioMutedBrush"),
            });
            watchBox.Children.Add(new TextBlock
            {
                Text = _l.WatchTime(watchSeconds),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
            });
            info.Children.Add(watchBox);
        }

        Grid.SetColumn(info, 1);
        row.Children.Add(info);
        body.Children.Add(row);

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardLatestCard");
        return card;
    }

    private FrameworkElement BuildHeldCard()
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(CardHeading(_l["studio.dashboard.held.title"]));
        if (_vm.HeldFailed || _vm.Held == null)
        {
            body.Children.Add(FailedBlock(() => Ui.Observe(_vm.RetryHeldAsync(), "RetryHeldAsync")));
        }
        else if (_vm.Held.Items.Count == 0)
        {
            body.Children.Add(Ui.Text(_l["studio.dashboard.held.none"], dim: true));
        }
        else
        {
            foreach (var c in _vm.Held.Items)
            {
                var item = new StackPanel { Spacing = 2, Padding = new Thickness(0, 2, 0, 4) };
                item.Children.Add(new TextBlock
                {
                    Text = Localizer.Isolate(c.Text),
                    MaxLines = 2,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextReadingOrder = TextReadingOrder.UseFlowDirection,
                });
                item.Children.Add(new TextBlock
                {
                    Text = Localizer.Isolate(c.AuthorFor(_l.Language)),
                    FontSize = 12,
                    Foreground = LanternGlass.Res("StudioMutedBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextReadingOrder = TextReadingOrder.UseFlowDirection,
                });
                item.Children.Add(new TextBlock
                {
                    Text = _l.Format("studio.dashboard.held.on", Localizer.Isolate(c.TargetTitleFor(_l.Language))),
                    FontSize = 12,
                    Foreground = LanternGlass.Res("StudioMutedBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextReadingOrder = TextReadingOrder.UseFlowDirection,
                });
                body.Children.Add(item);
            }

            if (_vm.Held.Total > _vm.Held.Items.Count)
            {
                body.Children.Add(new TextBlock
                {
                    Text = _l.Format("studio.dashboard.held.all", _vm.Held.Total),
                    FontSize = 12,
                    Foreground = LanternGlass.Res("StudioMutedBrush"),
                });
            }

            var reviewBtn = Ui.Button(_l.Format("studio.dashboard.recentComments.held", _vm.Held.Total), () => _openComments("held"));
            reviewBtn.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(reviewBtn);
        }

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardHeldCard");
        return card;
    }

    private FrameworkElement BuildDraftsCard()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CardHeading(_l["studio.dashboard.drafts.title"]));
        if (_vm.DraftsFailed || _vm.Drafts == null || _vm.Scheduled == null)
        {
            body.Children.Add(FailedBlock(() => Ui.Observe(_vm.RetryDraftsAsync(), "RetryDraftsAsync")));
        }
        else if (_vm.Drafts.Count == 0 && _vm.Scheduled.Count == 0)
        {
            body.Children.Add(Ui.Text(_l["studio.dashboard.drafts.none"], dim: true));
        }
        else
        {
            if (_vm.Drafts.Count > 0)
            {
                var draftsHeader = new Grid { ColumnSpacing = 8 };
                draftsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                draftsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var draftsLink = new HyperlinkButton
                {
                    Content = new TextBlock { Text = _l["studio.dashboard.drafts.drafts"], FontWeight = FontWeights.SemiBold },
                    Padding = new Thickness(0),
                };
                draftsLink.Click += (_, _) => _openVideos("drafts");
                draftsHeader.Children.Add(draftsLink);
                if (_vm.Counts != null)
                {
                    var count = new TextBlock { Text = _l.Number(_vm.Counts.Drafts), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(count, 1);
                    draftsHeader.Children.Add(count);
                }

                body.Children.Add(draftsHeader);
                foreach (var d in _vm.Drafts)
                {
                    var item = new HyperlinkButton
                    {
                        Content = new TextBlock
                        {
                            Text = Localizer.Isolate(d.TitleFor(_l.Language)),
                            Foreground = LanternGlass.Res("StudioMutedBrush"),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            TextReadingOrder = TextReadingOrder.UseFlowDirection,
                        },
                        Padding = new Thickness(0, 2, 0, 2),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                    };
                    item.Click += (_, _) => _openVideos("drafts");
                    body.Children.Add(item);
                }
            }

            if (_vm.Scheduled.Count > 0)
            {
                body.Children.Add(new TextBlock
                {
                    Text = _l["studio.dashboard.next"],
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, _vm.Drafts.Count > 0 ? 6 : 0, 0, 0),
                });
                foreach (var s in _vm.Scheduled)
                {
                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var item = new HyperlinkButton
                    {
                        Content = new TextBlock
                        {
                            Text = Localizer.Isolate(s.TitleFor(_l.Language)),
                            Foreground = LanternGlass.Res("StudioMutedBrush"),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            TextReadingOrder = TextReadingOrder.UseFlowDirection,
                        },
                        Padding = new Thickness(0, 2, 0, 2),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                    };
                    item.Click += (_, _) => _openVideos("scheduled");
                    row.Children.Add(item);

                    var when = new TextBlock
                    {
                        Text = s.ScheduledPublishDate is { } at ? _l.DateTime(at) : "",
                        FontSize = 12,
                        Foreground = LanternGlass.Res("StudioMutedBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(when, 1);
                    row.Children.Add(when);
                    body.Children.Add(row);
                }
            }
        }

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardDraftsCard");
        return card;
    }

    private FrameworkElement BuildTotalsCard()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CardHeading(_l["studio.dashboard.totals.title"]));
        if (_vm.TotalsFailed || _vm.Overview == null)
        {
            body.Children.Add(FailedBlock(() => Ui.Observe(_vm.RetryTotalsAsync(), "RetryTotalsAsync")));
        }
        else
        {
            var grid = new Grid { ColumnSpacing = 16, RowSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AddTotalCell(grid, 0, 0, _l["studio.dashboard.totals.views"], _l.Stat(_vm.Overview.TotalViews));
            AddTotalCell(grid, 0, 1, _l["studio.dashboard.totals.subscribers"], _l.Stat(_vm.Overview.TotalSubscribers));
            AddTotalCell(grid, 1, 0, _l["studio.dashboard.totals.videos"], _vm.TotalVideos is { } v ? _l.Stat(v) : "–");

            var changeText = _vm.ViewsChangePercent is { } pct
                ? _l.Format("studio.analytics.change", _l.SignedPercent(pct / 100.0))
                : null;
            AddTotalCell(grid, 1, 1, _l.Format("studio.dashboard.totals.last28", DashboardViewModel.RecentDays), _l.Stat(_vm.Overview.RangeViews), changeText);

            body.Children.Add(grid);
        }

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardTotalsCard");
        return card;
    }

    private static void AddTotalCell(Grid grid, int row, int col, string label, string value, string? note = null)
    {
        var cell = new StackPanel { Spacing = 2 };
        cell.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap });
        cell.Children.Add(new TextBlock { Text = value, FontSize = 20, FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrEmpty(note))
            cell.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap });
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, col);
        grid.Children.Add(cell);
    }

    private FrameworkElement BuildRecentCommentsCard()
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(CardHeading(_l["studio.dashboard.recentComments.title"]));
        if (_vm.RecentCommentsLoading && _vm.CommentSummary == null)
        {
            body.Children.Add(Ui.Text(_l["studio.shell.loading"], dim: true));
        }
        else if (_vm.RecentCommentsFailed || _vm.CommentSummary == null)
        {
            body.Children.Add(FailedBlock(() => Ui.Observe(_vm.RetryRecentCommentsAsync(), "RetryRecentCommentsAsync")));
        }
        else
        {
            var summary = _vm.CommentSummary;
            if (summary.Held > 0)
            {
                var heldLink = new HyperlinkButton
                {
                    Content = new TextBlock { Text = _l.Format("studio.dashboard.recentComments.held", summary.Held), FontWeight = FontWeights.SemiBold },
                    Padding = new Thickness(0),
                };
                heldLink.Click += (_, _) => _openComments("held");
                body.Children.Add(heldLink);
            }

            if (summary.Recent.Count == 0)
            {
                body.Children.Add(Ui.Text(summary.Indexing ? _l["studio.dashboard.recentComments.indexing"] : _l["studio.dashboard.recentComments.none"], dim: true));
            }
            else
            {
                foreach (var c in summary.Recent)
                {
                    var item = new StackPanel { Spacing = 2, Padding = new Thickness(0, 2, 0, 4) };
                    var meta = c.CreatedAt is { } at
                        ? _l.Join(c.AuthorFor(_l.Language), _l.RelativeTime(at, _vm.Now))
                        : Localizer.Isolate(c.AuthorFor(_l.Language));
                    item.Children.Add(new TextBlock
                    {
                        Text = meta,
                        FontSize = 12,
                        Foreground = LanternGlass.Res("StudioMutedBrush"),
                        TextReadingOrder = TextReadingOrder.UseFlowDirection,
                    });
                    item.Children.Add(new TextBlock
                    {
                        Text = Localizer.Isolate(c.Text),
                        MaxLines = 2,
                        TextWrapping = TextWrapping.WrapWholeWords,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextReadingOrder = TextReadingOrder.UseFlowDirection,
                    });
                    item.Children.Add(new TextBlock
                    {
                        Text = _l.Format("studio.dashboard.held.on", Localizer.Isolate(c.TargetTitleFor(_l.Language))),
                        FontSize = 12,
                        Foreground = LanternGlass.Res("StudioMutedBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextReadingOrder = TextReadingOrder.UseFlowDirection,
                    });
                    body.Children.Add(item);
                }
            }

            var seeAll = Ui.Button(_l["studio.dashboard.recentComments.all"], () => _openComments(null), id: "DashboardSeeAllComments");
            seeAll.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(seeAll);
        }

        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardRecentCommentsCard");
        return card;
    }

    private FrameworkElement BuildQuickLinksCard()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CardHeading(_l["studio.dashboard.quick.title"]));
        var row = new WrapRow();
        foreach (var link in _vm.QuickLinks)
        {
            var kind = link.Kind;
            row.Children.Add(Ui.Button(_l[link.LabelKey], () => _openQuickLink(kind)));
        }

        body.Children.Add(row);
        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "DashboardQuickLinksCard");
        return card;
    }

    private StackPanel FailedBlock(Action retry)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Ui.Text(_l["studio.dashboard.cardFailed"], dim: true));
        panel.Children.Add(Ui.Button(_l["studio.dashboard.retry"], retry));
        return panel;
    }

    private static TextBlock CardHeading(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    private string StatusLabel(string status)
    {
        var key = "studio.dashboard.status." + status;
        var text = _l[key];
        return text == key ? status : text;
    }
}
