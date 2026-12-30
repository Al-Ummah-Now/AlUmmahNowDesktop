using AlUmmahNow.Updates.Views;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Comments;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Comments, as on the web and on Windows: Inbox / Held for review / Removed, live search, the No reply and Has
/// a link filters, "Only comments on this", one Lantern Glass card per comment with its actions in the footer (Approve,
/// Remove, Restore, Reply, and More: Pin, Heart, Hold for review, Only this, Open, Report, Block), bulk actions on up to
/// 50, and Blocked people.
/// </summary>
public sealed class CommentsPage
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
    private readonly Gtk.Window _window;
    private readonly Action<string> _open;
    private readonly string _shortLinkHost;
    private readonly Func<DateTimeOffset> _now;
    private readonly Gtk.ToggleButton[] _tabs;
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.ToggleButton _noReply;
    private readonly Gtk.ToggleButton _hasLink;
    private readonly Gtk.Box _target = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _targetText = Ui.Label("");
    private readonly Gtk.Label _indexing = Ui.Label("", dim: true);
    private readonly Gtk.Label _notice = Ui.Label("");
    private readonly Gtk.Box _bulk = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _bulkCount = Gtk.Label.New("");
    private readonly Gtk.Button _bulkApprove;
    private readonly Gtk.Button _bulkRemove;
    private readonly Gtk.Button _bulkRestore;
    private readonly Gtk.Label _bulkLimit;
    private readonly Gtk.CheckButton _selectAll;
    private readonly Gtk.Box _list = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Spinner _loading = Gtk.Spinner.New();
    private readonly Gtk.Box _error = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _empty = Ui.Label("", dim: true, start: false);
    private readonly Gtk.Button _more;
    private Gtk.Button? _sendReply;
    private bool _syncing;

    public CommentsPage(Localizer l, CommentsViewModel vm, Gtk.Window window, string shortLinkHost, Action<string> openOnSite, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _open = openOnSite;
        _shortLinkHost = shortLinkHost;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _vm.Confirm = ConfirmKeys.For(window, l);
        _vm.Language = () => l.Language;
        Root = Gtk.ScrolledWindow.New();
        var page = Ui.Page(12);
        Root.SetChild(page);

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var heading = Ui.Heading(l["studio.comments.heading"]);
        heading.SetHexpand(true);
        head.Append(heading);
        head.Append(Ui.Button(l["studio.comments.blocks.open"], () => _ = ShowBlocksAsync()));
        page.Append(head);

        // The three lists as one linked row of toggles, like the web's tabs.
        var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        tabs.AddCssClass("linked");
        tabs.SetHalign(Gtk.Align.Start);
        Ui.Say(tabs, l["studio.comments.tabsLabel"]);
        _tabs = StudioComments.Tabs.Select(tab =>
        {
            var b = Gtk.ToggleButton.NewWithLabel(l["studio.comments.tab." + StudioComments.TabKey(tab)]);
            b.OnToggled += (_, _) =>
            {
                if (_syncing) return;
                if (b.GetActive()) _vm.Tab = tab;
                else if (_vm.Tab == tab) b.SetActive(true);
            };
            tabs.Append(b);
            return b;
        }).ToArray();
        for (var i = 1; i < _tabs.Length; i++) _tabs[i].SetGroup(_tabs[0]);
        page.Append(tabs);

        var filters = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _search.SetPlaceholderText(l["studio.comments.searchPlaceholder"]);
        _search.SetSizeRequest(300, -1);
        _search.SetSearchDelay(0);
        Ui.Say(_search, l["studio.comments.searchPlaceholder"]);
        _search.OnSearchChanged += (_, _) =>
        {
            if (!_syncing) _vm.Search = _search.GetText();
        };
        filters.Append(_search);
        _noReply = Gtk.ToggleButton.NewWithLabel(l["studio.comments.filters.noReply"]);
        _noReply.OnToggled += (_, _) =>
        {
            if (!_syncing) _vm.NoReply = _noReply.GetActive();
        };
        filters.Append(_noReply);
        _hasLink = Gtk.ToggleButton.NewWithLabel(l["studio.comments.filters.hasLink"]);
        _hasLink.OnToggled += (_, _) =>
        {
            if (!_syncing) _vm.HasLink = _hasLink.GetActive();
        };
        filters.Append(_hasLink);
        page.Append(filters);

        _targetText.SetValign(Gtk.Align.Center);
        _target.Append(_targetText);
        var clearTarget = Gtk.LinkButton.NewWithLabel("", l["studio.comments.filters.clearTarget"]);
        clearTarget.OnActivateLink += (_, _) =>
        {
            _vm.ClearTarget();
            return true;
        };
        _target.Append(clearTarget);
        page.Append(_target);
        page.Append(_indexing);
        _notice.AddCssClass("heading");
        page.Append(_notice);

        // The selection bar is gold-edged, like the Videos selection bar.
        _bulk.AddCssClass("selection-bar");
        _bulkCount.AddCssClass("heading");
        _bulkCount.SetWrap(false);
        _bulk.Append(_bulkCount);
        _bulkApprove = Ui.Button(l["studio.comments.actions.approve"], () => _ = _vm.BulkApproveAsync(), "suggested-action");
        _bulkRemove = Ui.Button(l["studio.comments.actions.remove"], () => _ = _vm.BulkRemoveAsync());
        _bulkRestore = Ui.Button(l["studio.comments.actions.restore"], () => _ = _vm.BulkRestoreAsync());
        _bulk.Append(_bulkApprove);
        _bulk.Append(_bulkRemove);
        _bulk.Append(_bulkRestore);
        _bulk.Append(Ui.Button(l["studio.comments.bulk.clear"], _vm.ClearSelection));
        _bulkLimit = Ui.Label(l.Format("studio.comments.bulk.limit", StudioComment.BulkMax), dim: true);
        _bulkLimit.SetValign(Gtk.Align.Center);
        _bulk.Append(_bulkLimit);
        page.Append(_bulk);

        _selectAll = Gtk.CheckButton.NewWithLabel(l["studio.comments.bulk.selectAll"]);
        _selectAll.OnToggled += (_, _) =>
        {
            if (!_syncing) _vm.ToggleAll();
        };
        page.Append(_selectAll);

        _loading.SetSizeRequest(32, 32);
        _loading.SetHalign(Gtk.Align.Center);
        page.Append(_loading);
        _error.Append(Ui.Label(l["studio.comments.loadFailed"]));
        var retry = Ui.Button(l["studio.comments.retry"], () => _ = _vm.LoadAsync());
        retry.SetHalign(Gtk.Align.Start);
        _error.Append(retry);
        page.Append(_error);
        _empty.SetHalign(Gtk.Align.Center);
        _empty.SetJustify(Gtk.Justification.Center);
        _empty.SetMarginTop(32);
        _empty.SetMarginBottom(32);
        page.Append(_empty);
        page.Append(_list);
        _more = Ui.Button(l["studio.comments.loadMore"], () => _ = _vm.LoadAsync(more: true));
        _more.SetHalign(Gtk.Align.Center);
        page.Append(_more);

        _vm.PropertyChanged += OnChanged;
        Render(list: true);
    }

    public Gtk.ScrolledWindow Root { get; }

    /// <summary>Lists the page has finished loading, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && !_vm.IsBusy;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommentsViewModel.ReplyText))
        {
            _sendReply?.SetSensitive(_vm.CanSendReply);
            return;
        }
        Render(list: e.PropertyName == null || ListProperties.Contains(e.PropertyName));
        if (e.PropertyName == nameof(CommentsViewModel.ReplyProblem) && _vm.ReplyProblem is { } problem) AlUmmahNow.Updates.Views.Announcer.Say(_window, _l[problem]);
    }

    private void Render(bool list)
    {
        _syncing = true;
        var tabIndex = StudioComments.Tabs.ToList().IndexOf(_vm.Tab);
        if (!_tabs[tabIndex].GetActive()) _tabs[tabIndex].SetActive(true);
        if (_noReply.GetActive() != _vm.NoReply) _noReply.SetActive(_vm.NoReply);
        if (_hasLink.GetActive() != _vm.HasLink) _hasLink.SetActive(_vm.HasLink);
        if (_search.GetText() != _vm.Search) _search.SetText(_vm.Search);
        if (_selectAll.GetActive() != _vm.AllSelected) _selectAll.SetActive(_vm.AllSelected);
        _syncing = false;

        _target.SetVisible(_vm.Target != null);
        _targetText.SetText(_vm.TargetTitle != null ? _l.Format("studio.comments.filters.target", AlUmmahNow.CoreBridge.Studio.VideoTitle.Short(_vm.TargetTitle)) : "");
        Ui.Status(_indexing, _vm.Indexing ? _l[_vm.IndexingKey] : null);
        Ui.Status(_notice, _vm.Notice(_l));

        var count = _vm.Selected.Count;
        _bulk.SetVisible(count > 0);
        _bulkCount.SetText(_l.Format("studio.comments.bulk.selected", count));
        _bulkApprove.SetVisible(_vm.CanBulkApprove);
        _bulkRemove.SetVisible(_vm.CanBulkRemove);
        _bulkRestore.SetVisible(_vm.CanBulkRestore);
        _bulkApprove.SetSensitive(!_vm.IsBusy);
        _bulkRemove.SetSensitive(!_vm.IsBusy);
        _bulkRestore.SetSensitive(!_vm.IsBusy);
        _bulkLimit.SetVisible(_vm.AtSelectionLimit);

        _loading.SetSpinning(_vm.IsLoading);
        _loading.SetVisible(_vm.IsLoading);
        _error.SetVisible(_vm.LoadFailed && !_vm.IsLoading);
        _empty.SetVisible(_vm.IsEmpty);
        _empty.SetText(_l[_vm.EmptyKey]);
        _selectAll.SetVisible(!_vm.IsLoading && _vm.Selectable.Count > 0);
        _more.SetVisible(!_vm.IsLoading && _vm.NextCursor != null);
        _more.SetSensitive(!_vm.IsLoadingMore);

        if (!list) return;
        Ui.Clear(_list);
        _sendReply = null;
        if (_vm.IsLoading) return;
        foreach (var c in _vm.Items) _list.Append(Row(c));
    }

    private Gtk.Widget Row(StudioComment c)
    {
        var lang = _l.Language;
        var body = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        if (_vm.CanSelect(c))
        {
            var pick = Gtk.CheckButton.New();
            pick.SetActive(_vm.Selected.Contains(c.Id));
            pick.SetValign(Gtk.Align.Start);
            Ui.Say(pick, _l.Format("studio.comments.bulk.select", c.AuthorIn(lang)));
            pick.OnToggled += (_, _) => _vm.Toggle(c);
            body.Append(pick);
        }

        var avatar = Ui.Avatar(Initials.For(c.AuthorIn(lang)), null, 36, person: true);
        avatar.SetValign(Gtk.Align.Start);
        body.Append(avatar);

        var main = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        main.SetHexpand(true);
        body.Append(main);
        var meta = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var name = Gtk.Label.New(c.AuthorIn(lang));
        name.AddCssClass("heading");
        meta.Append(name);
        meta.Append(Muted(RelativeTime.Ago(_l, c.CreatedAt, _now())));
        if (c.IsPinned) meta.Append(Chip("aun-view-pin-symbolic", _l["studio.comments.pinned"]));
        if (c.IsHearted) meta.Append(Chip("aun-emblem-favorite-symbolic", _l["studio.comments.hearted"]));
        main.Append(meta);

        var on = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var kind = Ui.Pill(_l[c.Kind == StudioCommentKind.Post ? "studio.comments.kind.post" : "studio.comments.kind.video"], "quiet");
        on.Append(kind);
        var link = Gtk.LinkButton.NewWithLabel("", _l.Format("studio.comments.on", AlUmmahNow.CoreBridge.Studio.VideoTitle.Short(c.TitleIn(lang), 80)));
        link.AddCssClass("flush");
        link.OnActivateLink += (_, _) =>
        {
            OpenTarget(c);
            return true;
        };
        on.Append(link);
        main.Append(on);

        if (_vm.HasChanged(c))
        {
            var changed = Ui.Label(_l["studio.comments.textChangedRow"]);
            changed.AddCssClass("error");
            main.Append(changed);
        }
        if (c.PublicText != null) main.Append(Muted(_l["studio.comments.editWaiting"]));
        var text = Ui.Label(c.Text);
        text.SetSelectable(true);
        main.Append(text);
        if (c.PublicText != null)
        {
            main.Append(Muted(_l["studio.comments.publicText"]));
            main.Append(Ui.Label(c.PublicText, dim: true));
        }
        if (c.IsTopLevel && c.RepliesCount > 0)
        {
            main.Append(Muted(c.RepliesCount == 1 ? _l["studio.comments.oneReply"] : _l.Format("studio.comments.replies", c.RepliesCount)));
        }
        if (c.HeldByModeration) main.Append(Muted(_l["studio.comments.heldByModeration"]));
        if (_vm.Tab == StudioCommentTab.Removed && c.RemovedAt != null)
        {
            var when = RelativeTime.Ago(_l, c.RemovedAt, _now());
            main.Append(Muted(c.RemovedByName != null ? _l.Format("studio.comments.removedBy", c.RemovedByName, when) : _l.Format("studio.comments.removedByChannel", when)));
        }
        if (_vm.ReplyingTo == c.Id) main.Append(ReplyForm());

        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        if (_vm.CanApprove(c)) footer.Append(Action("studio.comments.actions.approve", () => _vm.ApproveAsync(c), "suggested-action"));
        if (_vm.CanKeepText(c)) footer.Append(Action("studio.comments.actions.keepText", () => _vm.KeepTextAsync(c)));
        if (_vm.CanRemove(c)) footer.Append(Action("studio.comments.actions.remove", () => _vm.RemoveAsync(c)));
        if (_vm.CanRestore(c)) footer.Append(Action("studio.comments.actions.restore", () => _vm.RestoreAsync(c)));
        if (_vm.CanReply(c)) footer.Append(Ui.Button(_l["studio.comments.actions.reply"], () => _vm.StartReply(c)));
        footer.Append(MoreMenu(c));

        return Ui.Card(body, footer);
    }

    private void OpenTarget(StudioComment c)
    {
        if (CommentsViewModel.SiteLink(c, _shortLinkHost, _l.Language) is { } url) _open(url);
    }

    private Gtk.Button Action(string key, Func<Task> run, string? css = null)
    {
        var b = Ui.Button(_l[key], () => _ = run(), css);
        b.SetSensitive(!_vm.IsBusy);
        return b;
    }

    private readonly Dictionary<string, Gtk.MenuButton> _menus = new(StringComparer.Ordinal);

    /// <summary>A comment's menu is open (CI scenes comments-menu-own and comments-menu-other).</summary>
    public bool MenuShown { get; private set; }

    private Gtk.MenuButton MoreMenu(StudioComment c)
    {
        var more = Gtk.MenuButton.New();
        more.SetIconName("aun-view-more-symbolic");
        Ui.Named(more, _l["studio.comments.actions.label"]);
        Ui.Say(more, _l["studio.comments.actions.label"]);
        var items = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var popover = Gtk.Popover.New();
        popover.SetChild(items);
        more.SetPopover(popover);
        _menus[c.Id] = more;
        void Add(string key, Action run, bool danger = false)
        {
            var b = Gtk.Button.NewWithLabel(_l[key]);
            b.AddCssClass("flat");
            if (danger) b.AddCssClass("destructive-action");
            if (b.GetChild() is Gtk.Label label) label.SetXalign(0);
            b.OnClicked += (_, _) =>
            {
                popover.Popdown();
                run();
            };
            items.Append(b);
        }
        if (_vm.CanPin(c)) Add(c.IsPinned ? "studio.comments.actions.unpin" : "studio.comments.actions.pin", () => _ = _vm.TogglePinAsync(c));
        if (_vm.CanHeart(c)) Add(c.IsHearted ? "studio.comments.actions.unheart" : "studio.comments.actions.heart", () => _ = _vm.ToggleHeartAsync(c));
        if (_vm.CanHold(c)) Add("studio.comments.actions.hide", () => _ = _vm.HoldAsync(c));
        Add("studio.comments.filters.onlyThis", () => _vm.ShowOnlyThis(c, _l.Language));
        Add("studio.comments.actions.open", () => OpenTarget(c));
        // Their own comment (or their channel's): no Report or Block, so no separator either
        if (_vm.CanReport(c)) items.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        if (_vm.CanReport(c)) Add("studio.comments.actions.report", () => _ = ShowReportAsync(c));
        if (_vm.CanBlock(c)) Add("studio.comments.actions.block", () => _ = _vm.BlockAsync(c, _l.Language), danger: true);
        return more;
    }

    private Gtk.Widget ReplyForm()
    {
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        form.SetMarginTop(8);
        var view = Ui.TextArea();
        view.SetWrapMode(Gtk.WrapMode.WordChar);
        view.SetSizeRequest(-1, 72);
        var buffer = view.GetBuffer();
        buffer.SetText(_vm.ReplyText, -1);
        buffer.OnChanged += (_, _) =>
        {
            buffer.GetBounds(out var s, out var e);
            var t = buffer.GetText(s, e, false);
            if (t.Length > StudioComments.MaxReplyChars) t = t[..StudioComments.MaxReplyChars];
            _vm.ReplyText = t;
        };
        var frame = Gtk.Frame.New(null);
        frame.SetChild(view);
        form.Append(Ui.LabelledAbove(_l.Format("studio.comments.reply.label", _vm.ActiveChannel?.Name ?? ""), frame));
        if (_vm.ReplyProblem is { } problem)
        {
            var why = Ui.Label(_l[problem]);
            why.AddCssClass("error");
            form.Append(why);
        }
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _sendReply = Ui.Button(_l["studio.comments.reply.send"], () => _ = _vm.SendReplyAsync(), "suggested-action");
        _sendReply.SetSensitive(_vm.CanSendReply);
        row.Append(_sendReply);
        row.Append(Ui.Button(_l["studio.comments.reply.cancel"], _vm.CancelReply));
        form.Append(row);
        GLib.Functions.IdleAdd(0, () =>
        {
            view.GrabFocus();
            return false;
        });
        return form;
    }

    private Task ShowBlocksAsync()
    {
        var done = new TaskCompletionSource<bool>();
        var list = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        list.SetSizeRequest(360, -1);
        list.Append(Ui.Label(_l["studio.comments.blocks.body"], dim: true));
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        list.Append(rows);
        void Fill()
        {
            Ui.Clear(rows);
            if (_vm.BlocksFailed) rows.Append(Ui.Label(_l["studio.comments.loadFailed"]));
            else if (_vm.Blocks == null)
            {
                var spin = Gtk.Spinner.New();
                spin.SetSpinning(true);
                rows.Append(spin);
            }
            else if (_vm.Blocks.Count == 0) rows.Append(Ui.Label(_l["studio.comments.blocks.empty"], dim: true));
            else
            {
                foreach (var person in _vm.Blocks)
                {
                    var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                    row.Append(Ui.Avatar(Initials.For(person.DisplayName), null, 32, person: true));
                    var who = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
                    who.SetHexpand(true);
                    who.Append(Ui.Label(person.DisplayName));
                    who.Append(Muted(_l.Format("studio.comments.blocks.since", RelativeTime.Ago(_l, person.BlockedAt, _now()))));
                    row.Append(who);
                    var unblock = Ui.Button(_l["studio.comments.blocks.unblock"], () => _ = _vm.UnblockAsync(person));
                    unblock.SetValign(Gtk.Align.Center);
                    unblock.SetSensitive(_vm.Unblocking != person.UserId);
                    row.Append(unblock);
                    rows.Append(row);
                }
            }
        }
        void Changed(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CommentsViewModel.Blocks) or nameof(CommentsViewModel.BlocksFailed) or nameof(CommentsViewModel.Unblocking)) Fill();
        }
        _vm.PropertyChanged += Changed;
        Fill();
        var scroll = Gtk.ScrolledWindow.New();
        // Scrolls down only: sideways it showed the end of each row and cut off the avatar and the start of the text
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetMaxContentHeight(420);
        scroll.SetChild(ScrollRoom.Dialog(list));
        _blocksScroll = scroll;
        var dialog = Adw.AlertDialog.New(_l["studio.comments.blocks.title"], null);
        dialog.SetExtraChild(scroll);
        dialog.AddResponse("close", _l["studio.comments.blocks.close"]);
        dialog.SetCloseResponse("close");
        dialog.OnResponse += (_, _) =>
        {
            _vm.PropertyChanged -= Changed;
            done.TrySetResult(true);
        };
        _ = _vm.LoadBlocksAsync();
        dialog.Present(_window);
        BlocksShown = true;
        return done.Task;
    }

    /// <summary>The Blocked people dialog was opened (CI frames).</summary>
    public bool BlocksShown { get; private set; }

    private Gtk.ScrolledWindow? _blocksScroll;

    /// <summary>The Blocked people list fits the dialog's width, with nothing cut off at either side (CI frames).</summary>
    public bool BlocksFit
    {
        get
        {
            if (_blocksScroll == null) return false;
            var across = _blocksScroll.GetHadjustment();
            return across.GetPageSize() > 0 && across.GetUpper() <= across.GetPageSize() + 0.5 && across.GetValue() <= 0.5;
        }
    }

    /// <summary>The web's report form: a reason (Other asks what), optional details up to 500 characters.</summary>
    private Task ShowReportAsync(StudioComment c)
    {
        var done = new TaskCompletionSource<bool>();
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        form.SetSizeRequest(360, -1);
        form.Append(Ui.Label(_l["studio.report.reporting"] + " " + c.Text, dim: true));
        var reasonNames = new[] { _l["studio.report.selectReason"] }.Concat(StudioComments.ReportReasons.Select(r => _l["studio.report.reason." + r])).ToArray();
        var reasons = Gtk.DropDown.NewFromStrings(reasonNames);
        form.Append(Ui.LabelledAbove(_l["studio.report.whyReporting"], reasons));
        var custom = Gtk.Entry.New();
        custom.SetPlaceholderText(_l["studio.report.briefDescription"]);
        var customBox = Ui.LabelledAbove(_l["studio.report.pleaseSpecify"], custom);
        customBox.SetVisible(false);
        form.Append(customBox);
        var details = Ui.TextArea();
        details.SetWrapMode(Gtk.WrapMode.WordChar);
        details.SetSizeRequest(-1, 72);
        var frame = Gtk.Frame.New(null);
        frame.SetChild(details);
        form.Append(Ui.LabelledAbove(_l["studio.report.additionalDetails"], frame));
        var count = Muted(_l.Format("studio.report.charactersCount", 0));
        var buffer = details.GetBuffer();
        string Details()
        {
            buffer.GetBounds(out var s, out var e);
            return buffer.GetText(s, e, false);
        }
        buffer.OnChanged += (_, _) =>
        {
            var t = Details();
            if (t.Length > StudioComments.MaxReportChars)
            {
                buffer.SetText(t[..StudioComments.MaxReportChars], -1);
                return;
            }
            count.SetText(_l.Format("studio.report.charactersCount", t.Length));
        };
        form.Append(count);
        form.Append(Ui.Label(_l["studio.report.reviewNotice"], dim: true));

        var dialog = Adw.AlertDialog.New(_l["studio.report.title"], null);
        dialog.SetExtraChild(form);
        dialog.AddResponse("cancel", _l["studio.report.cancel"]);
        dialog.AddResponse("submit", _l["studio.report.submit"]);
        dialog.SetResponseAppearance("submit", Adw.ResponseAppearance.Suggested);
        dialog.SetResponseEnabled("submit", false);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        reasons.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            var i = (int)reasons.GetSelected();
            dialog.SetResponseEnabled("submit", i > 0);
            customBox.SetVisible(i == StudioComments.ReportReasons.Count);
        };
        dialog.OnResponse += (sender, a) =>
        {
            var i = (int)reasons.GetSelected();
            if (a.Response == "submit" && i > 0) _ = _vm.ReportAsync(c, StudioComments.ReportReasons[i - 1], custom.GetText(), Details());
            done.TrySetResult(a.Response == "submit");
        };
        dialog.Present(_window);
        return done.Task;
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
                _ = ShowBlocksAsync();
                await Task.Delay(400);
                break;
            case "menu-own":
            case "menu-other":
                // Noor's own comment (Edit-free, no Report or Block) beside Maryam's (Report and Block)
                var id = scene.EndsWith("own", StringComparison.Ordinal) ? "cm-own" : "cm-2";
                await Task.Delay(200);
                if (_menus.TryGetValue(id, out var menu))
                {
                    menu.Popup();
                    MenuShown = true;
                }
                await Task.Delay(300);
                break;
        }
    }

    private static Gtk.Label Muted(string text)
    {
        var label = Ui.Label(text, dim: true);
        label.AddCssClass("caption");
        label.SetValign(Gtk.Align.Center);
        return label;
    }

    private static Gtk.Box Chip(string icon, string text)
    {
        var chip = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        chip.SetValign(Gtk.Align.Center);
        var image = Gtk.Image.NewFromIconName(icon);
        image.SetPixelSize(12);
        image.AddCssClass("dim-label");
        chip.Append(image);
        chip.Append(Muted(text));
        return chip;
    }
}
