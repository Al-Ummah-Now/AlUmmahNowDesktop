using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.Studio.Duplicates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio › Content › Duplicates (AUN-DUPLICATES): scan status, confidence &amp; channel filters, group list,
/// responsive side-by-side / stacked comparison, keeper pin, dismissal, removal to trash, bulk exact confirmation
/// with server-generated counts, and Trash with Restore.
/// </summary>
internal sealed class DuplicatesPage
{
    private static readonly DuplicateConfidence?[] Confidences = { null, DuplicateConfidence.Exact, DuplicateConfidence.Likely, DuplicateConfidence.Possible };

    private readonly Localizer _l;
    private readonly DuplicatesViewModel _vm;
    private readonly StackPanel _page = new() { Spacing = 14, Padding = new Thickness(20) };
    private readonly SelectorBar _tabs = new();
    private readonly TextBlock _lastScanned = Ui.Text("", dim: true);
    private readonly Button _scanBtn;
    private readonly Button _bulkBtn;
    private readonly StackPanel _jobs = new() { Spacing = 8 };
    private readonly InfoBar _error = Ui.Bar(InfoBarSeverity.Error);
    private readonly Button _retryList;
    private readonly StackPanel _bulkHost = new() { Spacing = 8 };
    private readonly WrapRow _filters = new();
    private readonly ComboBox _confidenceDrop = new() { MinWidth = 170 };
    private readonly ComboBox _channelDrop = new() { MinWidth = 210 };
    private readonly List<string?> _channelFilterIds = new();
    private readonly TextBlock _status = Ui.Text("", dim: true);
    private readonly StackPanel _contentHost = new() { Spacing = 12 };
    private readonly Button _loadMore;
    private bool _syncing;
    private bool _isNarrow;

    public DuplicatesPage(Localizer l, DuplicatesViewModel vm, Func<XamlRoot?> root)
    {
        _l = l;
        _vm = vm;
        _vm.Confirm = ConfirmKeys.For(root, l);
        Root = _page;

        _page.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width > 0 && e.NewSize.Width < 920;
            if (narrow != _isNarrow)
            {
                _isNarrow = narrow;
                if (_vm.SelectedGroup != null) Render();
            }
        };

        // Top action bar
        var topBar = new WrapRow();
        _tabs.Items.Add(new SelectorBarItem { Text = l["duplicates.title"], Tag = DuplicatesTab.Groups });
        _tabs.Items.Add(new SelectorBarItem { Text = l["duplicates.trash"], Tag = DuplicatesTab.Trash });
        AutomationProperties.SetName(_tabs, l["duplicates.title"]);
        AutomationProperties.SetAutomationId(_tabs, "DuplicatesTabs");
        _tabs.SelectedItem = _tabs.Items[0];
        _tabs.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _tabs.SelectedItem?.Tag is DuplicatesTab tab && tab != _vm.Tab)
                Ui.Observe(_vm.SetTabAsync(tab), "SetTabAsync");
        };
        topBar.Children.Add(_tabs);

        _lastScanned.VerticalAlignment = VerticalAlignment.Center;
        topBar.Children.Add(_lastScanned);

        _scanBtn = Ui.Button(l["duplicates.scanNow"], () => _vm.StartScanAsync(), id: "DuplicatesScanNow");
        topBar.Children.Add(_scanBtn);

        _bulkBtn = Ui.Button(l["duplicates.removeAllExact"], () => _vm.OpenBulkPreviewAsync(), accent: true, id: "DuplicatesBulkExact");
        topBar.Children.Add(_bulkBtn);
        _page.Children.Add(topBar);

        _page.Children.Add(_jobs);
        _page.Children.Add(_error);
        _retryList = Ui.Button(l["duplicates.retry"], () => _vm.Tab == DuplicatesTab.Trash ? _vm.LoadTrashAsync() : _vm.LoadGroupsAsync(), id: "DuplicatesRetry");
        _page.Children.Add(_retryList);
        _page.Children.Add(_bulkHost);

        // Filters
        _confidenceDrop.Header = l["duplicates.filter.confidence"];
        _confidenceDrop.Items.Add(l["duplicates.confidence.all"]);
        _confidenceDrop.Items.Add(l["duplicates.confidence.exact"]);
        _confidenceDrop.Items.Add(l["duplicates.confidence.likely"]);
        _confidenceDrop.Items.Add(l["duplicates.confidence.possible"]);
        _confidenceDrop.SelectedIndex = 0;
        AutomationProperties.SetName(_confidenceDrop, l["duplicates.filter.confidence"]);
        AutomationProperties.SetAutomationId(_confidenceDrop, "DuplicatesConfidenceFilter");
        _confidenceDrop.SelectionChanged += (_, _) =>
        {
            if (_syncing || _confidenceDrop.SelectedIndex < 0 || _confidenceDrop.SelectedIndex >= Confidences.Length) return;
            Ui.Observe(_vm.SetConfidenceFilterAsync(Confidences[_confidenceDrop.SelectedIndex]), "SetConfidenceFilterAsync");
        };
        _filters.Children.Add(_confidenceDrop);

        _channelDrop.Header = l["duplicates.filter.channel"];
        AutomationProperties.SetName(_channelDrop, l["duplicates.filter.channel"]);
        AutomationProperties.SetAutomationId(_channelDrop, "DuplicatesChannelFilter");
        _channelDrop.SelectionChanged += (_, _) =>
        {
            if (_syncing || _channelDrop.SelectedIndex < 0 || _channelDrop.SelectedIndex >= _channelFilterIds.Count) return;
            Ui.Observe(_vm.SetChannelFilterAsync(_channelFilterIds[_channelDrop.SelectedIndex]), "SetChannelFilterAsync");
        };
        _filters.Children.Add(_channelDrop);
        _page.Children.Add(_filters);

        _page.Children.Add(_status);
        _page.Children.Add(_contentHost);

        _loadMore = Ui.Button(l["duplicates.loadMore"], () => _vm.Tab == DuplicatesTab.Trash ? _vm.LoadTrashAsync(more: true) : _vm.LoadGroupsAsync(more: true), id: "DuplicatesLoadMore");
        _loadMore.HorizontalAlignment = HorizontalAlignment.Center;
        _page.Children.Add(_loadMore);

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public FrameworkElement Root { get; }

    public bool IsSettled => !_vm.IsLoadingGroups && !_vm.IsLoadingTrash && !_vm.IsLoadingGroup && !_vm.IsLoadingBulkPreview;

    private void RebuildChannelFilter()
    {
        var channels = _vm.AccessibleChannels;
        var ids = new List<string?> { null };
        var labels = new List<string> { _l["duplicates.filter.allChannels"] };
        foreach (var ch in channels)
        {
            ids.Add(ch.Id);
            labels.Add(ch.Name);
        }

        if (!_channelFilterIds.SequenceEqual(ids))
        {
            _channelFilterIds.Clear();
            _channelFilterIds.AddRange(ids);
            _channelDrop.Items.Clear();
            foreach (var label in labels) _channelDrop.Items.Add(label);
        }

        _channelDrop.SelectedIndex = Math.Max(0, _channelFilterIds.IndexOf(_vm.ChannelFilterId));
        _channelDrop.Visibility = channels.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            _tabs.SelectedItem = _tabs.Items[_vm.Tab == DuplicatesTab.Trash ? 1 : 0];
            var confIdx = Array.IndexOf(Confidences, _vm.ConfidenceFilter);
            _confidenceDrop.SelectedIndex = confIdx < 0 ? 0 : confIdx;
            RebuildChannelFilter();
        }
        finally
        {
            _syncing = false;
        }

        var inCompare = _vm.Tab == DuplicatesTab.Groups && _vm.SelectedGroup != null;
        _lastScanned.Text = _vm.LastScannedAt is DateTimeOffset scanned
            ? _l.Format("duplicates.lastScannedAt", _l.DateTime(scanned))
            : _l["duplicates.neverScanned"];
        _lastScanned.Visibility = _vm.Tab == DuplicatesTab.Groups && !inCompare ? Visibility.Visible : Visibility.Collapsed;

        _scanBtn.Content = _vm.ScanInProgress ? _l["duplicates.scanInProgress"] : _l["duplicates.scanNow"];
        _scanBtn.IsEnabled = _vm.CanScan;
        _scanBtn.Visibility = _vm.Tab == DuplicatesTab.Groups && !inCompare ? Visibility.Visible : Visibility.Collapsed;

        _bulkBtn.Visibility = _vm.Tab == DuplicatesTab.Groups && !inCompare && _vm.CanBulkRemove ? Visibility.Visible : Visibility.Collapsed;
        _bulkBtn.IsEnabled = !_vm.IsLoadingBulkPreview && !_vm.IsMutating && !_vm.HasActiveJobs;

        RenderJobs();
        RenderBulkPanel();

        Ui.Show(_error, _vm.ErrorKey is { } errKey ? _l[errKey] : null);
        var failed = _vm.Tab == DuplicatesTab.Trash ? _vm.TrashLoadFailed : _vm.GroupsLoadFailed;
        _retryList.Visibility = failed && !inCompare ? Visibility.Visible : Visibility.Collapsed;

        _filters.Visibility = !inCompare ? Visibility.Visible : Visibility.Collapsed;
        _confidenceDrop.Visibility = _vm.Tab == DuplicatesTab.Groups ? Visibility.Visible : Visibility.Collapsed;

        _contentHost.Children.Clear();
        if (inCompare)
        {
            Ui.Status(_status, _vm.IsLoadingGroup ? _l["duplicates.loading"] : null);
            _loadMore.Visibility = Visibility.Collapsed;
            _contentHost.Children.Add(BuildCompareView(_vm.SelectedGroup!));
            return;
        }

        if (_vm.Tab == DuplicatesTab.Trash)
        {
            Ui.Status(_status, _vm.IsLoadingTrash ? _l["duplicates.loading"] : _vm.IsTrashEmpty ? _l["duplicates.emptyTrash"] : null);
            foreach (var item in _vm.TrashItems) _contentHost.Children.Add(BuildTrashCard(item));
            _loadMore.Visibility = !string.IsNullOrEmpty(_vm.NextTrashCursor) && !_vm.IsLoadingTrash ? Visibility.Visible : Visibility.Collapsed;
            _loadMore.IsEnabled = !_vm.IsLoadingMoreTrash;
        }
        else
        {
            Ui.Status(_status, _vm.IsLoadingGroups ? _l["duplicates.loading"] : _vm.IsGroupsEmpty ? _l["duplicates.emptyVideos"] : null);
            foreach (var group in _vm.Groups) _contentHost.Children.Add(BuildGroupCard(group));
            _loadMore.Visibility = !string.IsNullOrEmpty(_vm.NextGroupsCursor) && !_vm.IsLoadingGroups ? Visibility.Visible : Visibility.Collapsed;
            _loadMore.IsEnabled = !_vm.IsLoadingMoreGroups;
        }
    }

    private void RenderJobs()
    {
        _jobs.Children.Clear();
        foreach (var job in _vm.ActiveJobs)
        {
            var bar = Ui.Bar(InfoBarSeverity.Informational);
            Ui.Show(bar, _l.Join(DuplicateText.JobKind(_l, job.Kind), DuplicateText.JobStatus(_l, job)));
            _jobs.Children.Add(bar);
        }

        if (_vm.FailedJob is { } failed)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bar = Ui.Bar(InfoBarSeverity.Error);
            Ui.Show(bar, _l.Join(DuplicateText.JobKind(_l, failed.Kind, active: false), DuplicateText.JobStatus(_l, failed)));
            row.Children.Add(bar);
            if (_vm.CanRetryFailedJob)
            {
                var retry = Ui.Button(_l["duplicates.retry"], () => _vm.RetryFailedJobAsync(), id: "DuplicatesJobRetry");
                retry.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(retry, 1);
                row.Children.Add(retry);
            }
            _jobs.Children.Add(row);
        }

        _jobs.Visibility = _jobs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderBulkPanel()
    {
        _bulkHost.Children.Clear();
        if (!_vm.IsBulkPreviewOpen)
        {
            _bulkHost.Visibility = Visibility.Collapsed;
            return;
        }

        var body = new StackPanel { Spacing = 8 };
        var heading = Ui.Heading(_l["duplicates.bulk.heading"]);
        heading.Margin = new Thickness(0);
        body.Children.Add(heading);
        if (_vm.IsLoadingBulkPreview)
        {
            body.Children.Add(Ui.Text(_l["duplicates.bulk.loading"], dim: true));
        }
        else if (_vm.BulkPreview is { HasMatches: true } preview)
        {
            body.Children.Add(Ui.Text(DuplicateText.BulkSummary(_l, preview)));
            if (preview.ExpiresAt is DateTimeOffset exp)
                body.Children.Add(Ui.Text(_l.Format("duplicates.bulk.expires", _l.DateTime(exp)), dim: true));
        }
        else
        {
            body.Children.Add(Ui.Text(_l["duplicates.bulk.zeroMatch"], dim: true));
        }

        var footer = Ui.Row();
        footer.Children.Add(Ui.Button(_l["common.cancel"], () => _vm.CloseBulkPreview(), id: "DuplicatesBulkCancel"));
        var confirm = Ui.Button(_l["duplicates.moveToTrash"], () => _vm.ConfirmBulkRemoveAsync(), accent: true, id: "DuplicatesBulkConfirm");
        confirm.IsEnabled = _vm.CanConfirmBulkRemove;
        footer.Children.Add(confirm);

        _bulkHost.Children.Add(LanternGlass.Card(body, footer));
        _bulkHost.Visibility = Visibility.Visible;
    }

    private FrameworkElement BuildGroupCard(DuplicateGroupSummary group)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(PlaylistsPage.Thumb(group.Keeper.ThumbnailUrl, 128, 72));

        var info = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new WrapRow();
        var title = new TextBlock
        {
            Text = Localizer.Isolate(group.Keeper.TitleFor(_l.Language)),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.DetectFromContent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(title);
        titleRow.Children.Add(ConfidenceChip(group.Confidence));
        info.Children.Add(titleRow);

        info.Children.Add(Ui.Text(DuplicateText.GroupMeta(_l, group), dim: true));
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var actions = Ui.Row();
        actions.Children.Add(Ui.Button(
            _l["duplicates.compareVideos"],
            () => _vm.OpenGroupAsync(group.Id),
            accent: true,
            name: _l["duplicates.compareVideos"] + ": " + group.Keeper.TitleFor(_l.Language),
            id: "DuplicateCompare-" + group.Id));
        return LanternGlass.Card(grid, actions);
    }

    private FrameworkElement BuildCompareView(DuplicateGroup group)
    {
        var box = new StackPanel { Spacing = _isNarrow ? 8 : 12 };
        var bar = new WrapRow();
        bar.Children.Add(Ui.Button(_l["duplicates.backToList"], () => _vm.CloseGroup(), id: "DuplicatesBackToList"));
        bar.Children.Add(ConfidenceChip(group.Confidence));
        var signalText = Ui.Text(DuplicateText.SignalsSummary(_l, group.Signals), dim: true);
        signalText.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(signalText);

        var dismiss = Ui.Button(_l["duplicates.notDuplicates"], () => _vm.DismissAsync(), id: "DuplicatesNotDuplicates");
        dismiss.IsEnabled = _vm.CanDismiss;
        bar.Children.Add(dismiss);

        var removeLabel = _vm.SelectedRemoveCount > 0
            ? _l["duplicates.moveToTrash"] + " (" + _l.Number(_vm.SelectedRemoveCount) + ")"
            : _l["duplicates.moveToTrash"];
        var removeBtn = Ui.Button(removeLabel, () => _vm.RemoveSelectedAsync(), accent: true, name: _l["duplicates.moveToTrash"], id: "DuplicatesMoveToTrash");
        removeBtn.IsEnabled = _vm.CanRemoveSelected;
        bar.Children.Add(removeBtn);
        box.Children.Add(bar);

        // Side-by-side 2-column grid on wide screens; stacked cards with repeated field labels on narrow widths.
        if (_isNarrow || group.Members.Count <= 1)
        {
            var stack = new StackPanel { Spacing = 12 };
            foreach (var member in group.Members) stack.Children.Add(BuildMemberCard(group, member));
            box.Children.Add(stack);
        }
        else
        {
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var rows = (group.Members.Count + 1) / 2;
            for (var r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < group.Members.Count; i++)
            {
                var card = BuildMemberCard(group, group.Members[i]);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                grid.Children.Add(card);
            }

            box.Children.Add(grid);
        }

        return box;
    }

    private FrameworkElement BuildMemberCard(DuplicateGroup group, DuplicateVideoSummary member)
    {
        var body = new StackPanel { Spacing = _isNarrow ? 4 : 6 };
        var isKeeper = member.Id == group.ActiveKeeperId;
        var isPinned = member.Id == group.PinnedKeeperId;

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(PlaylistsPage.Thumb(member.ThumbnailUrl, _isNarrow ? 96 : 112, _isNarrow ? 54 : 63));

        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (isKeeper)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 3, 10, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight),
                Child = new TextBlock
                {
                    Text = _l[isPinned ? "duplicates.pinnedKeeper" : "duplicates.suggestedKeeper"],
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = LanternGlass.Brush(LanternGlass.Night, HighContrastRole.HighlightText),
                },
            };
            info.Children.Add(badge);
        }

        info.Children.Add(new TextBlock
        {
            Text = Localizer.Isolate(member.TitleFor(_l.Language)),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.DetectFromContent,
        });
        info.Children.Add(Ui.Text(member.ChannelNameFor(_l.Language), dim: true));
        Grid.SetColumn(info, 1);
        head.Children.Add(info);
        body.Children.Add(head);

        // Localized title blocks: non-Arabic titles in their own language-labeled isolated LTR block in Arabic UI.
        body.Children.Add(IsolatedTitleBlock(_l["duplicates.compare.titleAr"], member.TitleAr ?? member.Title, rtl: true));
        body.Children.Add(IsolatedTitleBlock(_l["duplicates.compare.titleEn"], member.TitleEn, rtl: false));

        var unavailable = _l["duplicates.compare.unavailable"];
        var fields = new StackPanel { Spacing = _isNarrow ? 2 : 4 };
        fields.Children.Add(FieldRow(_l["duplicates.compare.duration"], member.DurationSeconds is double d ? _l.Duration(d) : unavailable));
        fields.Children.Add(FieldRow(_l["duplicates.compare.sourceSize"], member.SizeBytes is long b ? _l.Bytes(b) : unavailable));
        fields.Children.Add(FieldRow(_l["duplicates.compare.views"], _l.Views(member.Views)));
        fields.Children.Add(FieldRow(_l["duplicates.compare.uploadedAt"], member.UploadedAt != DateTimeOffset.MinValue ? _l.Date(member.UploadedAt) : unavailable));
        fields.Children.Add(FieldRow(_l["duplicates.compare.visibility"], DuplicateText.Visibility(_l, member.Visibility)));
        fields.Children.Add(FieldRow(_l["duplicates.compare.captions"], DuplicateText.CaptionLanguages(_l, member.CaptionLanguages)));
        var playlistsText = member.Playlists.Count == 0
            ? _l["duplicates.compare.none"]
            : _l.Join(member.Playlists.Select(p => p.TitleFor(_l.Language)));
        fields.Children.Add(FieldRow(_l["duplicates.compare.playlists"], playlistsText));
        body.Children.Add(fields);

        var footer = new WrapRow();
        if (isKeeper)
        {
            var keptRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            keptRow.Children.Add(new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 12,
                Foreground = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.HighlightText),
                VerticalAlignment = VerticalAlignment.Center,
            });
            keptRow.Children.Add(new TextBlock
            {
                Text = _l["duplicates.playlist.keptEntry"],
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.HighlightText),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var keptBadge = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                BorderThickness = new Thickness(0),
                Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(44, 0xF4, 0xAE, 0x3A), HighContrastRole.Highlight),
                VerticalAlignment = VerticalAlignment.Center,
                Child = keptRow,
            };
            AutomationProperties.SetName(keptBadge, _l["duplicates.playlist.keptEntry"]);
            footer.Children.Add(keptBadge);

            if (isPinned && _vm.CanKeepOrDismiss)
            {
                footer.Children.Add(Ui.Button(_l["duplicates.clearPin"], () => _vm.ClearPinAsync(), id: "DuplicateClearPin-" + member.Id));
            }
        }
        else if (_vm.CanKeepOrDismiss)
        {
            footer.Children.Add(Ui.Button(_l["duplicates.keepThisOne"], () => _vm.KeepAsync(member.Id), name: _l["duplicates.keepThisOne"] + ": " + member.TitleFor(_l.Language), id: "DuplicateKeep-" + member.Id));
        }

        if (!isKeeper)
        {
            if (_vm.CanSelectForRemoval(member.Id))
            {
                var check = new CheckBox
                {
                    Content = _l["duplicates.compare.selectToRemove"],
                    IsChecked = _vm.IsSelectedForRemoval(member.Id),
                    MinWidth = 0,
                };
                AutomationProperties.SetName(check, _l["duplicates.compare.selectToRemove"] + ": " + member.TitleFor(_l.Language));
                AutomationProperties.SetAutomationId(check, "DuplicateSelect-" + member.Id);
                check.Click += (_, _) => _vm.ToggleRemoveSelection(member.Id);
                footer.Children.Add(check);
            }
            else
            {
                var reasonKey = !member.CanRemove || !group.CanRemove
                    ? "duplicates.compare.cannotRemove"
                    : "duplicates.compare.noDirectMatch";
                var note = Ui.Text(_l[reasonKey], dim: true);
                note.VerticalAlignment = VerticalAlignment.Center;
                footer.Children.Add(note);
            }
        }

        return LanternGlass.Card(body, footer);
    }

    private FrameworkElement IsolatedTitleBlock(string label, string? value, bool rtl)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
        var display = string.IsNullOrWhiteSpace(value)
            ? _l["duplicates.compare.unavailable"]
            : rtl ? Localizer.Isolate(value!) : Localizer.IsolateLtr(value!);
        var text = new TextBlock
        {
            Text = display,
            TextWrapping = TextWrapping.Wrap,
            FlowDirection = string.IsNullOrWhiteSpace(value)
                ? (_l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight)
                : (rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight),
            Padding = new Thickness(0, 1, 0, 1),
        };
        stack.Children.Add(text);
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            BorderThickness = new Thickness(1),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            Background = Ui.Brush("ControlFillColorSecondaryBrush"),
            Child = stack,
        };
    }

    private static FrameworkElement FieldRow(string label, string value)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var key = new TextBlock { Text = label, Foreground = Ui.Brush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap };
        var val = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(val, 1);
        row.Children.Add(key);
        row.Children.Add(val);
        return row;
    }

    private FrameworkElement BuildTrashCard(DuplicateTrashItem item)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(PlaylistsPage.Thumb(item.Video.ThumbnailUrl, 128, 72));

        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = Localizer.Isolate(item.Video.TitleFor(_l.Language)),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.DetectFromContent,
        });
        info.Children.Add(Ui.Text(_l.Join(
            _l.Format("duplicates.trash.removedAt", _l.Date(item.RemovedAt)),
            _l.Format("duplicates.trash.restorableUntil", _l.Date(item.RestorableUntil))), dim: true));

        if (item.KeeperDeleted)
            info.Children.Add(Ui.Text(_l["duplicates.trash.keeperDeleted"], dim: true));
        else if (item.KeeperTitleFor(_l.Language) is { Length: > 0 } kt)
            info.Children.Add(Ui.Text(_l.Format("duplicates.trash.keptAs", Localizer.Isolate(kt)), dim: true));

        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var actions = Ui.Row();
        var restore = Ui.Button(_l["duplicates.restore"], () => _vm.RestoreAsync(item), accent: true, name: _l["duplicates.restore"] + ": " + item.Video.TitleFor(_l.Language), id: "DuplicateRestore-" + item.Video.Id);
        restore.IsEnabled = item.CanRestore && _vm.RestoringVideoId == null;
        actions.Children.Add(restore);
        return LanternGlass.Card(grid, actions);
    }

    private FrameworkElement ConfidenceChip(DuplicateConfidence confidence)
    {
        var (bg, border, fg) = confidence switch
        {
            DuplicateConfidence.Exact => (Ui.Brush("ControlFillColorSecondaryBrush"), Ui.Brush("SystemFillColorCriticalBrush"), Ui.Brush("SystemFillColorCriticalBrush")),
            DuplicateConfidence.Likely => (LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight), LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight), LanternGlass.Brush(LanternGlass.Night, HighContrastRole.HighlightText)),
            _ => (Ui.Brush("ControlFillColorSecondaryBrush"), Ui.Brush("CardStrokeColorDefaultBrush"), Ui.Brush("TextFillColorSecondaryBrush")),
        };
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Background = bg,
            BorderThickness = new Thickness(1),
            BorderBrush = border,
            Child = new TextBlock
            {
                Text = DuplicateText.Confidence(_l, confidence),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = fg,
            },
        };
    }
}
