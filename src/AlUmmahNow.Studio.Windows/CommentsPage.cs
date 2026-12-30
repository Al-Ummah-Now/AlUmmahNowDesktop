using AlUmmahNow.Updates.Views;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Comments;
using AlUmmahNow.Studio.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Comments, as on the web: Inbox / Held for review / Removed, live search, the No reply and Has a link filters,
/// "Only comments on this", one Lantern Glass card per comment with its actions in the footer (Approve, Remove, Restore,
/// Reply, and More: Pin, Heart, Hold for review, Only this, Report, Block), bulk actions on up to 50, and Blocked people.
/// </summary>
internal sealed class CommentsPage
{
    private static readonly HashSet<string> ListProperties = new(StringComparer.Ordinal)
    {
        nameof(CommentsViewModel.Items), nameof(CommentsViewModel.Selected), nameof(CommentsViewModel.ReplyingTo),
        nameof(CommentsViewModel.IsLoading), nameof(CommentsViewModel.LoadFailed), nameof(CommentsViewModel.IsBusy),
        nameof(CommentsViewModel.NextCursor), nameof(CommentsViewModel.IsLoadingMore), nameof(CommentsViewModel.Tab),
        nameof(CommentsViewModel.ActiveChannel), nameof(CommentsViewModel.IsSendingReply),
        nameof(CommentsViewModel.ReplyProblem),
    };

    private readonly Localizer _l;
    private readonly CommentsViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly Action<string> _open;
    private readonly string _shortLinkHost;
    private readonly Func<DateTimeOffset> _now;
    private readonly SelectorBar _tabs = new();
    private readonly TextBox _search;
    private readonly ToggleButton _noReply;
    private readonly ToggleButton _hasLink;
    private readonly StackPanel _target = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _targetText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly InfoBar _indexing = Ui.Bar(InfoBarSeverity.Informational);
    private readonly InfoBar _notice = Ui.Bar(InfoBarSeverity.Informational);
    private readonly Border _bulk;
    private readonly TextBlock _bulkCount = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly Button _bulkApprove;
    private readonly Button _bulkRemove;
    private readonly Button _bulkRestore;
    private readonly TextBlock _bulkLimit;
    private readonly CheckBox _selectAll;
    private readonly StackPanel _list = new() { Spacing = 12 };
    private readonly ProgressRing _loading = new() { IsActive = false, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _error = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 32, 0, 32) };
    private readonly Button _more;
    private Button? _sendReply;
    private bool _syncing;

    public CommentsPage(Localizer l, CommentsViewModel vm, Func<XamlRoot?> root, string shortLinkHost, Action<string> openOnSite, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _root = root;
        _open = openOnSite;
        _shortLinkHost = shortLinkHost;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _vm.Confirm = ConfirmKeys.For(root, l);
        _vm.Language = () => l.Language;
        Root = new StackPanel { Spacing = 12, Padding = new Thickness(20) };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = Ui.Heading(l["studio.comments.heading"]);
        heading.Margin = new Thickness(0);
        head.Children.Add(heading);
        var blocks = Ui.Button(l["studio.comments.blocks.open"], () => ShowBlocksAsync(), id: "CommentsBlocked");
        Grid.SetColumn(blocks, 1);
        head.Children.Add(blocks);
        Root.Children.Add(head);

        AutomationProperties.SetName(_tabs, l["studio.comments.tabsLabel"]);
        foreach (var tab in StudioComments.Tabs)
        {
            var item = new SelectorBarItem { Text = l["studio.comments.tab." + StudioComments.TabKey(tab)], Tag = tab };
            AutomationProperties.SetAutomationId(item, "CommentsTab-" + StudioComments.TabKey(tab));
            _tabs.Items.Add(item);
        }
        _tabs.SelectedItem = _tabs.Items[0];
        _tabs.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _tabs.SelectedItem?.Tag is StudioCommentTab t) _vm.Tab = t;
        };
        Root.Children.Add(_tabs);

        var filters = new WrapRow();
        _search = new TextBox
        {
            PlaceholderText = l["studio.comments.searchPlaceholder"], Width = 300,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
        };
        AutomationProperties.SetName(_search, l["studio.comments.searchPlaceholder"]);
        AutomationProperties.SetAutomationId(_search, "CommentsSearch");
        _search.TextChanged += (_, _) => _vm.Search = _search.Text;
        filters.Children.Add(_search);
        _noReply = new ToggleButton { Content = l["studio.comments.filters.noReply"] };
        AutomationProperties.SetAutomationId(_noReply, "CommentsNoReply");
        _noReply.Click += (_, _) => _vm.NoReply = _noReply.IsChecked == true;
        filters.Children.Add(_noReply);
        _hasLink = new ToggleButton { Content = l["studio.comments.filters.hasLink"] };
        AutomationProperties.SetAutomationId(_hasLink, "CommentsHasLink");
        _hasLink.Click += (_, _) => _vm.HasLink = _hasLink.IsChecked == true;
        filters.Children.Add(_hasLink);
        Root.Children.Add(filters);

        _target.Children.Add(_targetText);
        var clearTarget = new HyperlinkButton { Content = l["studio.comments.filters.clearTarget"] };
        clearTarget.Click += (_, _) => _vm.ClearTarget();
        _target.Children.Add(clearTarget);
        Root.Children.Add(_target);
        Root.Children.Add(_indexing);
        Root.Children.Add(_notice);

        var bulkRow = new WrapRow();
        bulkRow.Children.Add(_bulkCount);
        _bulkApprove = Ui.Button(l["studio.comments.actions.approve"], () => _vm.BulkApproveAsync(), id: "CommentsBulkApprove");
        _bulkRemove = Ui.Button(l["studio.comments.actions.remove"], () => _vm.BulkRemoveAsync(), id: "CommentsBulkRemove");
        _bulkRestore = Ui.Button(l["studio.comments.actions.restore"], () => _vm.BulkRestoreAsync(), id: "CommentsBulkRestore");
        bulkRow.Children.Add(_bulkApprove);
        bulkRow.Children.Add(_bulkRemove);
        bulkRow.Children.Add(_bulkRestore);
        bulkRow.Children.Add(Ui.Button(l["studio.comments.bulk.clear"], _vm.ClearSelection));
        _bulkLimit = new TextBlock { Text = l.Format("studio.comments.bulk.limit", StudioComment.BulkMax), VerticalAlignment = VerticalAlignment.Center, Foreground = LanternGlass.Res("StudioMutedBrush") };
        bulkRow.Children.Add(_bulkLimit);
        // The selection bar is gold-edged, like the Videos selection bar
        _bulk = new Border
        {
            Child = bulkRow, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10),
            Background = LanternGlass.Res("StudioSelectedBrush"), BorderBrush = LanternGlass.Res("StudioPickedEdgeBrush"), BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(_bulk, "CommentsBulkBar");
        Root.Children.Add(_bulk);

        _selectAll = new CheckBox { Content = l["studio.comments.bulk.selectAll"] };
        AutomationProperties.SetAutomationId(_selectAll, "CommentsSelectAll");
        _selectAll.Click += (_, _) => _vm.ToggleAll();
        Root.Children.Add(_selectAll);

        _error.Children.Add(Ui.Text(l["studio.comments.loadFailed"]));
        _error.Children.Add(Ui.Button(l["studio.comments.retry"], () => _vm.LoadAsync()));
        Root.Children.Add(_loading);
        Root.Children.Add(_error);
        Root.Children.Add(_empty);
        Root.Children.Add(_list);
        _more = Ui.Button(l["studio.comments.loadMore"], () => _vm.LoadAsync(more: true), id: "CommentsMore");
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        Root.Children.Add(_more);

        _vm.PropertyChanged += OnChanged;
        Render(list: true);
    }

    public StackPanel Root { get; }

    /// <summary>Lists the page has finished loading, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && !_vm.IsBusy;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommentsViewModel.ReplyText))
        {
            if (_sendReply != null) _sendReply.IsEnabled = _vm.CanSendReply;
            return;
        }
        Render(list: e.PropertyName == null || ListProperties.Contains(e.PropertyName));
    }

    private void Render(bool list)
    {
        _syncing = true;
        var tabIndex = StudioComments.Tabs.ToList().IndexOf(_vm.Tab);
        if (_tabs.SelectedItem != _tabs.Items[tabIndex]) _tabs.SelectedItem = _tabs.Items[tabIndex];
        _noReply.IsChecked = _vm.NoReply;
        _hasLink.IsChecked = _vm.HasLink;
        if (_search.Text != _vm.Search) _search.Text = _vm.Search;
        _syncing = false;

        _target.Visibility = _vm.Target != null ? Visibility.Visible : Visibility.Collapsed;
        _targetText.Text = _vm.TargetTitle != null ? _l.Format("studio.comments.filters.target", AlUmmahNow.CoreBridge.Studio.VideoTitle.Short(_vm.TargetTitle)) : "";
        Ui.Show(_indexing, _vm.Indexing ? _l[_vm.IndexingKey] : null);
        Ui.Show(_notice, _vm.Notice(_l));

        var count = _vm.Selected.Count;
        _bulk.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _bulkCount.Text = _l.Format("studio.comments.bulk.selected", count);
        _bulkApprove.Visibility = _vm.CanBulkApprove ? Visibility.Visible : Visibility.Collapsed;
        _bulkRemove.Visibility = _vm.CanBulkRemove ? Visibility.Visible : Visibility.Collapsed;
        _bulkRestore.Visibility = _vm.CanBulkRestore ? Visibility.Visible : Visibility.Collapsed;
        _bulkApprove.IsEnabled = _bulkRemove.IsEnabled = _bulkRestore.IsEnabled = !_vm.IsBusy;
        _bulkLimit.Visibility = _vm.AtSelectionLimit ? Visibility.Visible : Visibility.Collapsed;

        _loading.IsActive = _vm.IsLoading;
        _loading.Visibility = _vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _error.Visibility = _vm.LoadFailed && !_vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = _vm.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = _l[_vm.EmptyKey];
        _selectAll.Visibility = !_vm.IsLoading && _vm.Selectable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _selectAll.IsChecked = _vm.AllSelected;
        _more.Visibility = !_vm.IsLoading && _vm.NextCursor != null ? Visibility.Visible : Visibility.Collapsed;
        _more.IsEnabled = !_vm.IsLoadingMore;

        if (!list) return;
        _list.Children.Clear();
        _sendReply = null;
        if (_vm.IsLoading) return;
        foreach (var c in _vm.Items) _list.Children.Add(Row(c));
    }

    private FrameworkElement Row(StudioComment c)
    {
        var lang = _l.Language;
        var body = new Grid { ColumnSpacing = 12 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (_vm.CanSelect(c))
        {
            var pick = new CheckBox { IsChecked = _vm.Selected.Contains(c.Id), MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(pick, _l.Format("studio.comments.bulk.select", c.AuthorIn(lang)));
            pick.Click += (_, _) => _vm.Toggle(c);
            body.Children.Add(pick);
        }

        var avatar = LanternGlass.Avatar(Initials.For(c.AuthorIn(lang)), c.AuthorAvatarUrl, 36, person: true);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(avatar, 1);
        body.Children.Add(avatar);

        var main = new StackPanel { Spacing = 4 };
        Grid.SetColumn(main, 2);
        body.Children.Add(main);
        var meta = new WrapRow();
        meta.Children.Add(new TextBlock { Text = c.AuthorIn(lang), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextReadingOrder = TextReadingOrder.DetectFromContent });
        meta.Children.Add(Muted(RelativeTime.Ago(_l, c.CreatedAt, _now())));
        if (c.IsPinned) meta.Children.Add(Chip("", _l["studio.comments.pinned"]));
        if (c.IsHearted) meta.Children.Add(Chip("", _l["studio.comments.hearted"]));
        main.Children.Add(meta);

        var on = new WrapRow();
        on.Children.Add(new Border
        {
            Child = new TextBlock { Text = _l[c.Kind == StudioCommentKind.Post ? "studio.comments.kind.post" : "studio.comments.kind.video"], FontSize = 12 },
            Padding = new Thickness(6, 1, 6, 1), CornerRadius = new CornerRadius(4), Background = LanternGlass.Res("StudioSelectedBrush"),
        });
        var link = new HyperlinkButton { Content = _l.Format("studio.comments.on", AlUmmahNow.CoreBridge.Studio.VideoTitle.Short(c.TitleIn(lang), 80)), Padding = new Thickness(0) };
        link.Click += (_, _) => OpenTarget(c);
        on.Children.Add(link);
        main.Children.Add(on);

        if (_vm.HasChanged(c))
        {
            var changed = new TextBlock { Text = _l["studio.comments.textChangedRow"], TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") };
            AutomationProperties.SetAutomationId(changed, "CommentTextChanged");
            main.Children.Add(changed);
        }
        if (c.PublicText != null) main.Children.Add(Muted(_l["studio.comments.editWaiting"]));
        var text = new TextBlock { Text = c.Text, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(text, "CommentText");
        main.Children.Add(text);
        if (c.PublicText != null)
        {
            main.Children.Add(Muted(_l["studio.comments.publicText"]));
            var shown = new TextBlock { Text = c.PublicText, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent, Foreground = LanternGlass.Res("StudioMutedBrush") };
            AutomationProperties.SetAutomationId(shown, "CommentPublicText");
            main.Children.Add(shown);
        }
        if (c.IsTopLevel && c.RepliesCount > 0)
        {
            main.Children.Add(Muted(c.RepliesCount == 1 ? _l["studio.comments.oneReply"] : _l.Format("studio.comments.replies", c.RepliesCount)));
        }
        if (c.HeldByModeration) main.Children.Add(Muted(_l["studio.comments.heldByModeration"]));
        if (_vm.Tab == StudioCommentTab.Removed && c.RemovedAt != null)
        {
            var when = RelativeTime.Ago(_l, c.RemovedAt, _now());
            main.Children.Add(Muted(c.RemovedByName != null ? _l.Format("studio.comments.removedBy", c.RemovedByName, when) : _l.Format("studio.comments.removedByChannel", when)));
        }
        if (_vm.ReplyingTo == c.Id) main.Children.Add(ReplyForm());

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_vm.CanApprove(c)) footer.Children.Add(Action("studio.comments.actions.approve", () => _vm.ApproveAsync(c), accent: true, id: "CommentApprove"));
        if (_vm.CanKeepText(c)) footer.Children.Add(Action("studio.comments.actions.keepText", () => _vm.KeepTextAsync(c), id: "CommentKeepText"));
        if (_vm.CanRemove(c)) footer.Children.Add(Action("studio.comments.actions.remove", () => _vm.RemoveAsync(c), id: "CommentRemove"));
        if (_vm.CanRestore(c)) footer.Children.Add(Action("studio.comments.actions.restore", () => _vm.RestoreAsync(c), id: "CommentRestore"));
        if (_vm.CanReply(c)) footer.Children.Add(Ui.Button(_l["studio.comments.actions.reply"], () => _vm.StartReply(c), id: "CommentReply"));
        footer.Children.Add(MoreMenu(c));

        var card = LanternGlass.Card(body, footer);
        AutomationProperties.SetAutomationId(card, "Comment-" + c.Id);
        return card;
    }

    private void OpenTarget(StudioComment c)
    {
        if (CommentsViewModel.SiteLink(c, _shortLinkHost, _l.Language) is { } url) _open(url);
    }

    private Button Action(string key, Func<Task> run, bool accent = false, string? id = null)
    {
        var b = Ui.Button(_l[key], () => run(), accent, id: id);
        b.IsEnabled = !_vm.IsBusy;
        return b;
    }

    private readonly Dictionary<string, (DropDownButton Button, MenuFlyout Menu)> _menus = new(StringComparer.Ordinal);

    /// <summary>A comment's menu is open (CI scenes comments-menu-own and comments-menu-other).</summary>
    public bool MenuShown { get; private set; }

    private DropDownButton MoreMenu(StudioComment c)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Add(string key, Action run, bool danger = false)
        {
            var item = new MenuFlyoutItem { Text = _l[key] };
            if (danger) item.Foreground = LanternGlass.Res("StudioDangerBrush");
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        if (_vm.CanPin(c)) Add(c.IsPinned ? "studio.comments.actions.unpin" : "studio.comments.actions.pin", () => Ui.Observe(_vm.TogglePinAsync(c), "TogglePinAsync"));
        if (_vm.CanHeart(c)) Add(c.IsHearted ? "studio.comments.actions.unheart" : "studio.comments.actions.heart", () => Ui.Observe(_vm.ToggleHeartAsync(c), "ToggleHeartAsync"));
        if (_vm.CanHold(c)) Add("studio.comments.actions.hide", () => Ui.Observe(_vm.HoldAsync(c), "HoldAsync"));
        Add("studio.comments.filters.onlyThis", () => _vm.ShowOnlyThis(c, _l.Language));
        Add("studio.comments.actions.open", () => OpenTarget(c));
        // Their own comment (or their channel's): no Report or Block, so no separator either
        if (_vm.CanReport(c)) menu.Items.Add(new MenuFlyoutSeparator());
        if (_vm.CanReport(c)) Add("studio.comments.actions.report", () => Ui.Observe(ShowReportAsync(c), "ShowReportAsync"));
        if (_vm.CanBlock(c)) Add("studio.comments.actions.block", () => Ui.Observe(_vm.BlockAsync(c, _l.Language), "BlockAsync"), danger: true);
        var more = new DropDownButton { Content = new FontIcon { Glyph = "", FontSize = 14 }, Flyout = menu };
        _menus[c.Id] = (more, menu);
        AutomationProperties.SetName(more, _l["studio.comments.actions.label"]);
        AutomationProperties.SetAutomationId(more, "CommentMore");
        ToolTipService.SetToolTip(more, _l["studio.comments.actions.label"]);
        return more;
    }

    private FrameworkElement ReplyForm()
    {
        var form = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var box = new TextBox
        {
            Header = _l.Format("studio.comments.reply.label", _vm.ActiveChannel?.Name ?? ""),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxLength = StudioComments.MaxReplyChars,
            TextReadingOrder = TextReadingOrder.DetectFromContent, Text = _vm.ReplyText,
        };
        AutomationProperties.SetAutomationId(box, "CommentReplyText");
        box.TextChanged += (_, _) => _vm.ReplyText = box.Text;
        form.Children.Add(box);
        if (_vm.ReplyProblem is { } problem)
        {
            var why = Ui.Bar(InfoBarSeverity.Error);
            form.Children.Add(why);
            Ui.Show(why, _l[problem]);
        }
        var row = Ui.Row();
        _sendReply = Ui.Button(_l["studio.comments.reply.send"], () => _vm.SendReplyAsync(), accent: true, id: "CommentReplySend");
        _sendReply.IsEnabled = _vm.CanSendReply;
        row.Children.Add(_sendReply);
        row.Children.Add(Ui.Button(_l["studio.comments.reply.cancel"], _vm.CancelReply));
        form.Children.Add(row);
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return form;
    }

    private async Task ShowBlocksAsync()
    {
        if (_root() is not { } root) return;
        var list = new StackPanel { Spacing = 8, MinWidth = 360 };
        list.Children.Add(Ui.Text(_l["studio.comments.blocks.body"], dim: true));
        var rows = new StackPanel { Spacing = 6 };
        list.Children.Add(rows);
        void Fill()
        {
            rows.Children.Clear();
            if (_vm.BlocksFailed) rows.Children.Add(Ui.Text(_l["studio.comments.loadFailed"]));
            else if (_vm.Blocks == null) rows.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
            else if (_vm.Blocks.Count == 0) rows.Children.Add(Ui.Text(_l["studio.comments.blocks.empty"], dim: true));
            else
            {
                foreach (var person in _vm.Blocks)
                {
                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(LanternGlass.Avatar(Initials.For(person.DisplayName), person.AvatarUrl, 32, person: true));
                    var who = new StackPanel();
                    who.Children.Add(new TextBlock { Text = person.DisplayName, TextReadingOrder = TextReadingOrder.DetectFromContent });
                    who.Children.Add(Muted(_l.Format("studio.comments.blocks.since", RelativeTime.Ago(_l, person.BlockedAt, _now()))));
                    Grid.SetColumn(who, 1);
                    row.Children.Add(who);
                    var unblock = Ui.Button(_l["studio.comments.blocks.unblock"], () => _vm.UnblockAsync(person), id: "CommentsUnblock");
                    unblock.IsEnabled = _vm.Unblocking != person.UserId;
                    Grid.SetColumn(unblock, 2);
                    row.Children.Add(unblock);
                    rows.Children.Add(row);
                }
            }
        }
        void Changed(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CommentsViewModel.Blocks) or nameof(CommentsViewModel.BlocksFailed) or nameof(CommentsViewModel.Unblocking)) Fill();
        }
        _vm.PropertyChanged += Changed;
        Fill();
        var dialog = new ContentDialog
        {
            Title = _l["studio.comments.blocks.title"],
            Content = ScrollRoom.Dialog(list, 420),
            CloseButtonText = _l["studio.comments.blocks.close"],
            FlowDirection = _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        dialog.Opened += (_, _) => Ui.Observe(_vm.LoadBlocksAsync(), "load blocked commenters");
        try
        {
            await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root);
        }
        finally
        {
            _vm.PropertyChanged -= Changed;
        }
    }

    /// <summary>The web's report form: a reason (Other asks what), optional details up to 500 characters.</summary>
    private async Task ShowReportAsync(StudioComment c)
    {
        if (_root() is not { } root) return;
        var form = new StackPanel { Spacing = 10, MinWidth = 360 };
        form.Children.Add(Ui.Text(_l["studio.report.reporting"] + " " + c.Text, dim: true));
        var reasons = new ComboBox
        {
            Header = _l["studio.report.whyReporting"], PlaceholderText = _l["studio.report.selectReason"], HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = StudioComments.ReportReasons.Select(r => _l["studio.report.reason." + r]).ToList(),
        };
        var custom = new TextBox { Header = _l["studio.report.pleaseSpecify"], PlaceholderText = _l["studio.report.briefDescription"], Visibility = Visibility.Collapsed, TextReadingOrder = TextReadingOrder.DetectFromContent };
        var details = new TextBox
        {
            Header = _l["studio.report.additionalDetails"], PlaceholderText = _l["studio.report.additionalDetailsPlaceholder"],
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxLength = StudioComments.MaxReportChars, TextReadingOrder = TextReadingOrder.DetectFromContent,
        };
        var count = Muted(_l.Format("studio.report.charactersCount", 0));
        details.TextChanged += (_, _) => count.Text = _l.Format("studio.report.charactersCount", details.Text.Length);
        form.Children.Add(reasons);
        form.Children.Add(custom);
        form.Children.Add(details);
        form.Children.Add(count);
        form.Children.Add(Ui.Text(_l["studio.report.reviewNotice"], dim: true));
        var dialog = new ContentDialog
        {
            Title = _l["studio.report.title"],
            Content = ScrollRoom.Dialog(form, 480),
            PrimaryButtonText = _l["studio.report.submit"],
            CloseButtonText = _l["studio.report.cancel"],
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            FlowDirection = _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        reasons.SelectionChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = reasons.SelectedIndex >= 0;
            custom.Visibility = reasons.SelectedIndex == StudioComments.ReportReasons.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
        };
        if (await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root) != ContentDialogResult.Primary || reasons.SelectedIndex < 0) return;
        await _vm.ReportAsync(c, StudioComments.ReportReasons[reasons.SelectedIndex], custom.Text, details.Text);
    }

    /// <summary>CI scenes: comments-held, comments-changed, comments-removed, comments-reply, comments-too-often, comments-bulk, comments-filtered, comments-blocks, comments-menu-own, comments-menu-other.</summary>
    public async Task RunSceneAsync(string scene)
    {
        switch (scene.StartsWith("comments-", StringComparison.Ordinal) ? scene["comments-".Length..] : scene)
        {
            case "held":
                _vm.Tab = StudioCommentTab.Held;
                await _vm.LoadAsync();
                break;
            case "changed":
                // The writer changes this one while Noor is deciding: her approval publishes nothing
                _vm.Tab = StudioCommentTab.Held;
                await _vm.LoadAsync();
                if (_vm.Items.FirstOrDefault(_vm.CanKeepText) is { } edited) await _vm.ApproveAsync(edited);
                break;
            case "removed":
                _vm.Tab = StudioCommentTab.Removed;
                await _vm.LoadAsync();
                break;
            case "reply":
            case "too-often":
                if (_vm.Items.FirstOrDefault(c => _vm.CanReply(c) && !c.HasChannelReply) is { } r)
                {
                    _vm.StartReply(r);
                    _vm.ReplyText = _l.Language == "ar" ? "يصدر يوم الجمعة إن شاء الله." : "It comes out on Friday, in sha Allah.";
                    if (scene.EndsWith("too-often", StringComparison.Ordinal)) await _vm.SendReplyAsync();
                    Render(list: true);
                }
                break;
            case "bulk":
                foreach (var c in _vm.Items.Skip(1).Take(2)) _vm.Toggle(c);
                break;
            case "filtered":
                if (_vm.Items.FirstOrDefault() is { } t) _vm.ShowOnlyThis(t, _l.Language);
                await Task.Delay(100);
                break;
            case "blocks":
                Ui.Observe(ShowBlocksAsync(), "ShowBlocksAsync");
                await Task.Delay(400);
                break;
            case "menu-own":
            case "menu-other":
                // Noor's own comment (no Report or Block) beside Maryam's (Report and Block)
                var id = scene.EndsWith("own", StringComparison.Ordinal) ? "cm-own" : "cm-2";
                await Task.Delay(200);
                if (_menus.TryGetValue(id, out var m))
                {
                    // Near the top of the list, so the whole menu fits beneath the button in the frame
                    m.Button.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.15, AnimationDesired = false });
                    await Task.Delay(300);
                    m.Menu.ShowAt(m.Button);
                    MenuShown = true;
                }
                await Task.Delay(400);
                break;
        }
    }

    private TextBlock Muted(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush"), FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private StackPanel Chip(string glyph, string text)
    {
        var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        chip.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
        chip.Children.Add(Muted(text));
        return chip;
    }
}
