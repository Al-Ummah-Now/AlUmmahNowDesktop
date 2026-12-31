using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

/// <summary>The channels the viewer blocked (wiki AUN-VIEWER-BLOCKS), and the report of a video.</summary>
public sealed partial class MainWindow
{
    private readonly Gtk.Box _blocksBar = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);

    /// <summary>The question before a block and the form of a report have the keys for themselves.</summary>
    public bool IsBlocksDialogOpen { get; private set; }

    public ViewerBlocksViewModel? Blocks { get; private set; }

    public void UseBlocks(ViewerBlocksViewModel blocks)
    {
        Blocks = _home.Blocks = blocks;
        if (_search != null) _search.Blocks = blocks;
        _blocksBar.AddCssClass("aun-pinned");
        _blocksBar.SetVisible(false);
        blocks.NoticeChanged += () => ShowBlocksNotice(blocks);
        blocks.Blocked += video =>
        {
            _home.LeaveOut();
            _kept.Clear();
            // The players under the open page too: Back leads to them
            var isPlayer = _navigator.Current is Route.PlaybackQueue { IsTall: true };
            _ = _search?.LeaveBlockedAsync(video);
            if (!isPlayer) Render();
        };
        blocks.Replaced += () =>
        {
            _kept.Clear();
            _ = ReloadLocalizedHomeAsync();
            // Also after signing in with a player open, or under the open page: the account has a list of its own
            _ = _search?.LeaveBlockedAsync();
            // A video goes on, and the list in Settings is drawn by itself
            if (_navigator.Current is not (Route.Watch or Route.Live or Route.Settings or Route.Home)) Render();
        };
    }

    /// <summary>What came of the last block, under the header of every page until it is closed.</summary>
    private void ShowBlocksNotice(ViewerBlocksViewModel blocks)
    {
        ClearSearchBox(_blocksBar);
        _blocksBar.SetVisible(blocks.Notice.Length > 0);
        if (blocks.Notice.Length == 0) return;
        var label = Gtk.Label.New(blocks.Notice);
        label.SetWrap(true);
        label.SetXalign(0);
        label.SetHexpand(true);
        _blocksBar.Append(label);
        if (blocks.CanUndo)
        {
            var undo = StartButton("viewer.blocks.undo", () => _ = blocks.UndoAsync());
            undo.AddCssClass("suggested-action");
            _blocksBar.Append(undo);
        }

        var close = StepButton("viewer.blocks.dismiss", "aun-window-close-symbolic");
        close.OnClicked += (_, _) => blocks.Dismiss();
        _blocksBar.Append(close);
        Announcer.Say(_window, blocks.Notice);
    }

    /// <summary>Report and Block channel, for guests too; neither on the viewer's own channel.</summary>
    private void AppendReportAndBlock(Gtk.Box rows, Gtk.Popover popover, Video video)
    {
        (_askReport, _askBlock) = (null, null);
        if (_search == null || Blocks is not { } blocks || video.ChannelId is { } own && _identity?.Owns(own) == true) return;
        _askReport = () => ReportVideo(video, blocks);
        rows.Append(Item("viewer.report", _askReport));
        if (video.ChannelId is not { Length: > 0 } channel || blocks.IsBlocked(channel)) return;
        _askBlock = () => _ = AskBlockAsync(blocks, channel, video);
        rows.Append(Item("viewer.blocks.block", _askBlock));

        Gtk.Button Item(string key, Action action) => SearchButton(_localizer[key], () =>
        {
            popover.Popdown();
            action();
        });
    }

    private Action? _askReport, _askBlock;

    private async Task AskBlockAsync(ViewerBlocksViewModel blocks, string channelId, Video video)
    {
        if (IsBlocksDialogOpen) return;
        var done = new TaskCompletionSource<bool>();
        var dialog = Adw.AlertDialog.New(_localizer.Format("viewer.blocks.askTitle", Localizer.Isolate(video.ChannelName.For(_localizer.Language))), blocks.Question);
        dialog.AddResponse("cancel", _localizer["common.cancel"]);
        dialog.AddResponse("confirm", _localizer["viewer.blocks.confirm"]);
        dialog.SetResponseAppearance("confirm", Adw.ResponseAppearance.Destructive);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "confirm");
        IsBlocksDialogOpen = true;
        dialog.Present(_window);
        var confirmed = await done.Task;
        IsBlocksDialogOpen = false;
        if (confirmed) await blocks.BlockAsync(channelId, video.ChannelName, video.Id);
    }

    private void ReportVideo(Video video, ViewerBlocksViewModel blocks)
    {
        if (IsBlocksDialogOpen) return;
        if (!_auth.IsSignedIn)
        {
            _search?.ReportOnSite(video.Id);
            return;
        }

        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        form.SetSizeRequest(360, -1);
        form.Append(Words(_localizer["studio.report.reporting"] + " " + Localizer.Isolate(video.Title.For(_localizer.Language)), "dim-label"));
        form.Append(Words(_localizer["studio.report.whyReporting"]));
        var reasons = Gtk.DropDown.NewFromStrings(new[] { _localizer["studio.report.selectReason"] }
            .Concat(ViewerBlocksViewModel.Reasons.Select(reason => _localizer["studio.report.reason." + reason])).ToArray());
        AccessibleName.Set(reasons, _localizer["studio.report.whyReporting"]);
        form.Append(reasons);
        form.Append(Words(_localizer["studio.report.additionalDetails"]));
        var details = Gtk.TextView.New();
        details.SetWrapMode(Gtk.WrapMode.WordChar);
        details.SetAcceptsTab(false);
        details.SetTopMargin(6);
        details.SetBottomMargin(6);
        details.SetLeftMargin(8);
        details.SetRightMargin(8);
        details.SetSizeRequest(-1, 72);
        AccessibleName.Set(details, _localizer["studio.report.additionalDetails"]);
        var frame = Gtk.Frame.New(null);
        frame.SetChild(details);
        form.Append(frame);
        var count = Words(_localizer.Format("studio.report.charactersCount", 0), "dim-label");
        form.Append(count);
        form.Append(Words(_localizer["studio.report.reviewNotice"], "dim-label"));
        var buffer = details.GetBuffer();
        string Details()
        {
            buffer.GetBounds(out var start, out var end);
            return buffer.GetText(start, end, false);
        }
        buffer.OnChanged += (_, _) =>
        {
            var text = Details();
            if (text.Length > ViewerBlocksViewModel.MostDetails) buffer.SetText(text[..ViewerBlocksViewModel.MostDetails], -1);
            else count.SetText(_localizer.Format("studio.report.charactersCount", text.Length));
        };

        var dialog = Adw.AlertDialog.New(_localizer["studio.report.title"], null);
        dialog.SetExtraChild(form);
        dialog.AddResponse("cancel", _localizer["studio.report.cancel"]);
        dialog.AddResponse("submit", _localizer["studio.report.submit"]);
        dialog.SetResponseAppearance("submit", Adw.ResponseAppearance.Suggested);
        dialog.SetResponseEnabled("submit", false);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        reasons.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected") dialog.SetResponseEnabled("submit", reasons.GetSelected() > 0);
        };
        dialog.OnResponse += (sender, a) =>
        {
            IsBlocksDialogOpen = false;
            var reason = (int)reasons.GetSelected();
            if (a.Response == "submit" && reason > 0) _ = blocks.ReportAsync(video.Id, ViewerBlocksViewModel.Reasons[reason - 1], Details());
        };
        IsBlocksDialogOpen = true;
        dialog.Present(_window);
    }

    private static Gtk.Label Words(string text, string? style = null)
    {
        var label = Gtk.Label.New(text);
        label.SetWrap(true);
        label.SetXalign(0);
        if (style != null) label.AddCssClass(style);
        return label;
    }

    /// <summary>In Settings: who is blocked, each with Unblock.</summary>
    private Gtk.Widget BuildBlockedChannels(ViewerBlocksViewModel blocks)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.AddCssClass("update-card");
        card.AddCssClass("update-settings");
        card.Append(Words(_localizer["viewer.blocks.title"], "title-4"));
        card.Append(Words(_localizer["viewer.blocks.note"], "diagnostics-note"));
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        card.Append(rows);
        var there = true;
        var load = 0;
        void Reload() => _ = LoadAsync();
        blocks.Replaced += Reload;
        _unbindWatch += () =>
        {
            there = false;
            blocks.Replaced -= Reload;
        };
        rows.Append(Words(_localizer["viewer.explore.loading"], "dim-label"));
        Reload();
        return card;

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
            ClearSearchBox(rows);
            if (entries == null)
            {
                rows.Append(Words(_localizer["viewer.blocks.loadFailed"]));
                rows.Append(StartButton("action.retry", Reload));
                return;
            }

            if (entries.Count == 0) rows.Append(Words(_localizer["viewer.blocks.empty"]));
            foreach (var entry in entries)
            {
                var name = blocks.NameOf(entry);
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                row.Append(ViewerAvatar(name, entry.AvatarUrl, 40));
                var label = Words(name);
                label.SetHexpand(true);
                row.Append(label);
                var unblock = SearchButton(_localizer["viewer.blocks.unblock"], () => { });
                unblock.SetValign(Gtk.Align.Center);
                AccessibleName.Set(unblock, _localizer.Format("viewer.blocks.unblockName", Localizer.Isolate(name)));
                unblock.OnClicked += (_, _) => _ = Unblock();
                row.Append(unblock);
                rows.Append(row);

                async Task Unblock()
                {
                    unblock.SetSensitive(false);
                    if (!await blocks.UnblockAsync(entry) && there) unblock.SetSensitive(true);
                }
            }

            if (entries.Count > 0 && !_auth.IsSignedIn) rows.Append(Words(_localizer["viewer.blocks.deviceNote"], "diagnostics-note"));
        }
    }

    /// <summary>The page of a channel the viewer blocked: that it is, and the way back.</summary>
    private Gtk.Widget BuildBlockedChannel(ViewerBlocksViewModel blocks, string channelId)
    {
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        page.SetHalign(Gtk.Align.Center);
        page.SetValign(Gtk.Align.Center);
        page.SetVexpand(true);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.Append(Centered(ExploreHeading(_localizer["viewer.blocks.channelTitle"], "title-2")));
        page.Append(Centered(Words(_localizer["viewer.blocks.channelBody"], "dim-label")));
        var unblock = SearchButton(_localizer["viewer.blocks.unblock"], () => { });
        unblock.SetHalign(Gtk.Align.Center);
        unblock.OnClicked += (_, _) => _ = Unblock();
        page.Append(unblock);
        return page;

        async Task Unblock()
        {
            if (blocks.Entries.FirstOrDefault(e => e.Kind == "channel" && e.Id == channelId) is not { } entry) return;
            unblock.SetSensitive(false);
            if (!await blocks.UnblockAsync(entry)) unblock.SetSensitive(true);
        }

        static Gtk.Label Centered(Gtk.Label label)
        {
            label.SetHalign(Gtk.Align.Center);
            label.SetJustify(Gtk.Justification.Center);
            label.SetWrap(true);
            return label;
        }
    }
}
