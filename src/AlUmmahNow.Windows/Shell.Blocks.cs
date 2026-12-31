using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

/// <summary>The channels the viewer blocked (wiki AUN-VIEWER-BLOCKS), and the report of a video.</summary>
public sealed partial class Shell
{
    private Border? _blocksBar;

    /// <summary>The question before a block or the form of a report is there (CI's scenarios ask).</summary>
    public bool IsBlocksDialogOpen { get; private set; }

    public ViewerBlocksViewModel? Blocks { get; private set; }

    public void UseBlocks(ViewerBlocksViewModel blocks)
    {
        Blocks = Home.Blocks = blocks;
        if (_search != null) _search.Blocks = blocks;
        blocks.NoticeChanged += ShowBlocksNotice;
        blocks.Blocked += video =>
        {
            Home.LeaveOut();
            _kept.Clear();
            // The players under the open page too: Back leads to them
            var isPlayer = _navigator.Current is Route.PlaybackQueue { IsTall: true };
            if (_search != null) CrashLog.Observe(_search.LeaveBlockedAsync(video), "leave a blocked channel's Short");
            if (!isPlayer) Render();
        };
        blocks.Replaced += () =>
        {
            _kept.Clear();
            CrashLog.Observe(ReloadLocalizedHomeAsync(), "reload Home without the blocked channels");
            // Also after signing in with a player open, or under the open page: the account has a list of its own
            if (_search != null) CrashLog.Observe(_search.LeaveBlockedAsync(), "take blocked channels out of the player");
            // A video goes on, and the list in Settings is drawn by itself
            if (_navigator.Current is not (Route.Watch or Route.Live or Route.Settings or Route.Home)) Render();
        };
    }

    /// <summary>What came of the last block, under the header of every page until it is closed.</summary>
    private Border BuildBlocksBar()
    {
        _blocksBar = new Border { Padding = new Thickness(24, 10, 24, 10), Background = ViewerTheme.Brush("Surface", IsDark, HighContrastRole.Window) };
        AutomationProperties.SetLiveSetting(_blocksBar, AutomationLiveSetting.Polite);
        ShowBlocksNotice();
        return _blocksBar;
    }

    private void ShowBlocksNotice()
    {
        if (_blocksBar is not { } bar) return;
        bar.Child = null;
        bar.Visibility = Shown(Blocks is { Notice.Length: > 0 });
        if (Blocks is not { Notice.Length: > 0 } blocks) return;
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = blocks.Notice, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        if (blocks.CanUndo)
        {
            var undo = SearchButton(_localizer["viewer.blocks.undo"], () => CrashLog.Observe(blocks.UndoAsync(), "take a block back"));
            undo.Style = ViewerTheme.AccentButton;
            Grid.SetColumn(undo, 1);
            row.Children.Add(undo);
        }

        var close = Icon("\uE711", "viewer.blocks.dismiss", blocks.Dismiss);
        Grid.SetColumn(close, 2);
        row.Children.Add(close);
        bar.Child = row;
        AutomationName(bar, blocks.Notice);
        FrameworkElementAutomationPeer.FromElement(bar)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private Action? _askReport, _askBlock;

    /// <summary>Report and Block channel, for guests too; neither on the viewer's own channel.</summary>
    private void AddReportAndBlock(MenuFlyout menu, Video video)
    {
        (_askReport, _askBlock) = (null, null);
        if (_search == null || Blocks is not { } blocks || video.ChannelId is { } own && _identity?.Owns(own) == true) return;
        _askReport = () => CrashLog.Observe(ReportVideoAsync(video, blocks), "report a video");
        menu.Items.Add(Item("viewer.report", _askReport));
        if (video.ChannelId is not { Length: > 0 } channel || blocks.IsBlocked(channel)) return;
        _askBlock = () => CrashLog.Observe(AskBlockAsync(blocks, channel, video), "block a channel");
        menu.Items.Add(Item("viewer.blocks.block", _askBlock));

        MenuFlyoutItem Item(string key, Action action)
        {
            var item = new MenuFlyoutItem { Text = _localizer[key] };
            item.Click += (_, _) => action();
            return item;
        }
    }

    private async Task AskBlockAsync(ViewerBlocksViewModel blocks, string channelId, Video video)
    {
        var dialog = BlocksDialog(_localizer.Format("viewer.blocks.askTitle", Localizer.Isolate(video.ChannelName.For(_localizer.Language))),
            new TextBlock { Text = blocks.Question, TextWrapping = TextWrapping.Wrap }, "viewer.blocks.confirm", "common.cancel");
        if (await IsConfirmedAsync(dialog)) await blocks.BlockAsync(channelId, video.ChannelName, video.Id);
    }

    private ContentDialog BlocksDialog(string title, FrameworkElement content, string primary, string close) => new()
    {
        FlowDirection = _localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        RequestedTheme = IsDark ? ElementTheme.Dark : ElementTheme.Light,
        Title = title,
        Content = content,
        PrimaryButtonText = _localizer[primary],
        CloseButtonText = _localizer[close],
        DefaultButton = ContentDialogButton.Close,
    };

    private async Task<bool> IsConfirmedAsync(ContentDialog dialog)
    {
        if (IsBlocksDialogOpen || _root.XamlRoot is not { } root) return false;
        IsBlocksDialogOpen = true;
        try { return await DialogAvailability.ShowAsync(dialog, root) == ContentDialogResult.Primary; }
        finally { IsBlocksDialogOpen = false; }
    }

    private async Task ReportVideoAsync(Video video, ViewerBlocksViewModel blocks)
    {
        if (!_auth.IsSignedIn)
        {
            _search?.ReportOnSite(video.Id);
            return;
        }

        var form = new StackPanel { Spacing = 10, MinWidth = 360 };
        form.Children.Add(new TextBlock { Text = _localizer["studio.report.reporting"] + " " + Localizer.Isolate(video.Title.For(_localizer.Language)), TextWrapping = TextWrapping.Wrap }.Dim(0.75));
        var reasons = new ComboBox
        {
            Header = _localizer["studio.report.whyReporting"], PlaceholderText = _localizer["studio.report.selectReason"], HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = ViewerBlocksViewModel.Reasons.Select(reason => _localizer["studio.report.reason." + reason]).ToList(),
        };
        form.Children.Add(reasons);
        var details = new TextBox
        {
            Header = _localizer["studio.report.additionalDetails"], PlaceholderText = _localizer["studio.report.additionalDetailsPlaceholder"],
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxLength = ViewerBlocksViewModel.MostDetails,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
        };
        form.Children.Add(details);
        var count = new TextBlock { Text = _localizer.Format("studio.report.charactersCount", 0) }.Dim(0.75);
        details.TextChanged += (_, _) => count.Text = _localizer.Format("studio.report.charactersCount", details.Text.Length);
        form.Children.Add(count);
        form.Children.Add(new TextBlock { Text = _localizer["studio.report.reviewNotice"], TextWrapping = TextWrapping.Wrap }.Dim(0.75));
        var dialog = BlocksDialog(_localizer["studio.report.title"],
            new ScrollViewer { Content = form, Padding = new Thickness(0, 0, 14, 0), Margin = new Thickness(0, 0, -14, 0) }, "studio.report.submit", "studio.report.cancel");
        dialog.IsPrimaryButtonEnabled = false;
        reasons.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = reasons.SelectedIndex >= 0;
        if (!await IsConfirmedAsync(dialog) || reasons.SelectedIndex < 0) return;
        await blocks.ReportAsync(video.Id, ViewerBlocksViewModel.Reasons[reasons.SelectedIndex], details.Text);
    }

    /// <summary>In Settings: who is blocked, each with Unblock.</summary>
    private FrameworkElement BuildBlockedChannels(ViewerBlocksViewModel blocks)
    {
        var body = new StackPanel { Spacing = 10 };
        var heading = new TextBlock { Text = _localizer["viewer.blocks.title"], FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        body.Children.Add(heading);
        body.Children.Add(Note("viewer.blocks.note"));
        var rows = new StackPanel { Spacing = 8 };
        body.Children.Add(rows);
        var there = true;
        var load = 0;
        void Reload() => CrashLog.Observe(LoadAsync(), "read the blocked channels");
        blocks.Replaced += Reload;
        _unbind += () =>
        {
            there = false;
            blocks.Replaced -= Reload;
        };
        rows.Children.Add(new TextBlock { Text = _localizer["viewer.explore.loading"] }.Dim(0.75));
        Reload();
        return Updates.Card(body);

        TextBlock Note(string key) => new()
        {
            Text = _localizer[key], TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection,
            Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
        };

        async Task LoadAsync()
        {
            var mine = ++load;
            IReadOnlyList<BlockedEntry>? entries = null;
            try { entries = await blocks.DetailsAsync(CancellationToken.None); }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                // Said below, with a way to try again
            }

            if (!there || mine != load) return;
            rows.Children.Clear();
            if (entries == null)
            {
                rows.Children.Add(new TextBlock { Text = _localizer["viewer.blocks.loadFailed"], TextWrapping = TextWrapping.Wrap });
                rows.Children.Add(SearchButton(_localizer["action.retry"], Reload));
                return;
            }

            if (entries.Count == 0) rows.Children.Add(new TextBlock { Text = _localizer["viewer.blocks.empty"], TextWrapping = TextWrapping.Wrap });
            foreach (var entry in entries) rows.Children.Add(BlockedRow(blocks, entry));
            if (entries.Count > 0 && !_auth.IsSignedIn) rows.Children.Add(Note("viewer.blocks.deviceNote"));
        }
    }

    private FrameworkElement BlockedRow(ViewerBlocksViewModel blocks, BlockedEntry entry)
    {
        var name = blocks.NameOf(entry);
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(ViewerAvatar(name, entry.AvatarUrl, 40));
        var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var unblock = UnblockButton(blocks, entry);
        AutomationName(unblock, _localizer.Format("viewer.blocks.unblockName", Localizer.Isolate(name)));
        Grid.SetColumn(unblock, 2);
        row.Children.Add(unblock);
        return row;
    }

    private Button UnblockButton(ViewerBlocksViewModel blocks, BlockedEntry entry)
    {
        var button = new Button { Content = _localizer["viewer.blocks.unblock"], VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => CrashLog.Observe(Unblock(), "unblock a channel");
        return button;

        async Task Unblock()
        {
            button.IsEnabled = false;
            if (!await blocks.UnblockAsync(entry)) button.IsEnabled = true;
        }
    }

    /// <summary>The page of a channel the viewer blocked: that it is, and the way back.</summary>
    private FrameworkElement BuildBlockedChannel(ViewerBlocksViewModel blocks, string channelId)
    {
        var page = new StackPanel { Spacing = 12, Padding = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var title = ExploreHeading(_localizer["viewer.blocks.channelTitle"], 24);
        title.TextAlignment = TextAlignment.Center;
        page.Children.Add(title);
        page.Children.Add(new TextBlock { Text = _localizer["viewer.blocks.channelBody"], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }.Dim(0.75));
        var unblock = UnblockButton(blocks, new BlockedEntry("channel", channelId));
        unblock.HorizontalAlignment = HorizontalAlignment.Center;
        page.Children.Add(unblock);
        return page;
    }
}
