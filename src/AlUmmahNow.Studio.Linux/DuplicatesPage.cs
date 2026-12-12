using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.Studio.Duplicates;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio › Content › Duplicates (AUN-DUPLICATES): scan status, confidence &amp; channel filters, group list,
/// responsive side-by-side / stacked comparison, keeper pin, dismissal, removal to trash, bulk exact confirmation
/// with server-generated counts, and Trash with Restore.
/// </summary>
public sealed class DuplicatesPage
{
    private static readonly DuplicateConfidence?[] Confidences = { null, DuplicateConfidence.Exact, DuplicateConfidence.Likely, DuplicateConfidence.Possible };

    private readonly Localizer _l;
    private readonly DuplicatesViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Gtk.Box _page = Ui.Page(14);
    private readonly Gtk.ToggleButton _groupsTab;
    private readonly Gtk.ToggleButton _trashTab;
    private readonly Gtk.Label _lastScanned = Ui.Label("", dim: true);
    private readonly Gtk.Button _scanBtn;
    private readonly Gtk.Button _bulkBtn;
    private readonly Gtk.Box _jobsBox = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Button _retryList;
    private readonly Gtk.Box _bulkHost = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _filtersBar = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
    private readonly Gtk.DropDown _confidenceDrop;
    private readonly Gtk.Box _channelFilterHost = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
    private Gtk.DropDown? _channelDrop;
    private readonly List<string?> _channelFilterIds = new();
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Box _contentHost = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Button _loadMore;
    private bool _syncing;
    private bool _renderScheduled;

    public DuplicatesPage(Localizer l, DuplicatesViewModel vm, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _vm.Confirm = ConfirmKeys.For(window, l);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        scroll.SetHexpand(true);
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(_page);
        Root = scroll;

        // Top action bar: tabs + scan status + Scan now + Remove all exact duplicates
        var topRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        tabs.AddCssClass("linked");
        _groupsTab = Gtk.ToggleButton.NewWithLabel(l["duplicates.title"]);
        _trashTab = Gtk.ToggleButton.NewWithLabel(l["duplicates.trash"]);
        _trashTab.SetGroup(_groupsTab);
        _groupsTab.SetActive(true);
        Ui.Say(_groupsTab, l["duplicates.title"]);
        Ui.Say(_trashTab, l["duplicates.trash"]);
        _groupsTab.OnToggled += (_, _) => { if (!_syncing && _groupsTab.GetActive()) _ = _vm.SetTabAsync(DuplicatesTab.Groups); };
        _trashTab.OnToggled += (_, _) => { if (!_syncing && _trashTab.GetActive()) _ = _vm.SetTabAsync(DuplicatesTab.Trash); };
        tabs.Append(_groupsTab);
        tabs.Append(_trashTab);
        topRow.Append(tabs);

        _lastScanned.SetHexpand(true);
        _lastScanned.SetValign(Gtk.Align.Center);
        topRow.Append(_lastScanned);

        _scanBtn = Ui.Button(l["duplicates.scanNow"], () => _ = _vm.StartScanAsync());
        Ui.SayButton(_scanBtn, l["duplicates.scanNow"]);
        topRow.Append(_scanBtn);

        _bulkBtn = Ui.Button(l["duplicates.removeAllExact"], () => _ = _vm.OpenBulkPreviewAsync(), "destructive-action");
        Ui.SayButton(_bulkBtn, l["duplicates.removeAllExact"]);
        topRow.Append(_bulkBtn);
        _page.Append(topRow);

        _page.Append(_jobsBox);

        _error.AddCssClass("error");
        _page.Append(_error);
        _retryList = Ui.Button(l["duplicates.retry"], () => _ = _vm.Tab == DuplicatesTab.Trash ? _vm.LoadTrashAsync() : _vm.LoadGroupsAsync());
        _retryList.SetHalign(Gtk.Align.Start);
        Ui.SayButton(_retryList, l["duplicates.retry"]);
        _page.Append(_retryList);

        _page.Append(_bulkHost);

        // Filters row
        _confidenceDrop = Gtk.DropDown.NewFromStrings(new[]
        {
            l["duplicates.confidence.all"],
            l["duplicates.confidence.exact"],
            l["duplicates.confidence.likely"],
            l["duplicates.confidence.possible"],
        });
        Ui.Say(_confidenceDrop, l["duplicates.filter.confidence"]);
        _confidenceDrop.OnNotify += (sender, e) =>
        {
            if (_syncing || e.Pspec.GetName() != "selected") return;
            var idx = (int)_confidenceDrop.GetSelected();
            if (idx >= 0 && idx < Confidences.Length) _ = _vm.SetConfidenceFilterAsync(Confidences[idx]);
        };
        _filtersBar.Append(Ui.Labelled(l["duplicates.filter.confidence"], _confidenceDrop));
        _filtersBar.Append(_channelFilterHost);
        _page.Append(_filtersBar);

        _page.Append(_status);
        _page.Append(_contentHost);

        _loadMore = Ui.Button(l["duplicates.loadMore"], () => _ = _vm.Tab == DuplicatesTab.Trash ? _vm.LoadTrashAsync(more: true) : _vm.LoadGroupsAsync(more: true));
        _loadMore.SetHalign(Gtk.Align.Center);
        Ui.SayButton(_loadMore, l["duplicates.loadMore"]);
        _page.Append(_loadMore);

        _vm.PropertyChanged += (_, _) => ScheduleRender();
        _window.OnNotify += (sender, e) =>
        {
            if (e.Pspec.GetName() is "default-width" or "maximized" && _vm.SelectedGroup != null) ScheduleRender();
        };
        Render();
    }

    public Gtk.Widget Root { get; }

    private void ScheduleRender()
    {
        if (_renderScheduled) return;
        _renderScheduled = true;
        GLib.Functions.IdleAdd(0, () =>
        {
            _renderScheduled = false;
            Render();
            return false;
        });
    }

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

        if (_channelDrop == null || !_channelFilterIds.SequenceEqual(ids))
        {
            _channelFilterIds.Clear();
            _channelFilterIds.AddRange(ids);
            Ui.Clear(_channelFilterHost);
            _channelDrop = Gtk.DropDown.NewFromStrings(labels.ToArray());
            Ui.Say(_channelDrop, _l["duplicates.filter.channel"]);
            _channelDrop.OnNotify += (sender, e) =>
            {
                if (_syncing || e.Pspec.GetName() != "selected") return;
                var idx = (int)_channelDrop.GetSelected();
                if (idx >= 0 && idx < _channelFilterIds.Count) _ = _vm.SetChannelFilterAsync(_channelFilterIds[idx]);
            };
            _channelFilterHost.Append(Ui.Labelled(_l["duplicates.filter.channel"], _channelDrop));
        }

        var selectedIdx = Math.Max(0, _channelFilterIds.IndexOf(_vm.ChannelFilterId));
        _channelDrop.SetSelected((uint)selectedIdx);
        _channelFilterHost.SetVisible(channels.Count > 1);
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            _groupsTab.SetActive(_vm.Tab == DuplicatesTab.Groups);
            _trashTab.SetActive(_vm.Tab == DuplicatesTab.Trash);
            var confIdx = Array.IndexOf(Confidences, _vm.ConfidenceFilter);
            _confidenceDrop.SetSelected((uint)(confIdx < 0 ? 0 : confIdx));
            RebuildChannelFilter();
        }
        finally
        {
            _syncing = false;
        }

        _lastScanned.SetText(_vm.LastScannedAt is DateTimeOffset scanned
            ? _l.Format("duplicates.lastScannedAt", _l.DateTime(scanned))
            : _l["duplicates.neverScanned"]);
        _lastScanned.SetVisible(_vm.Tab == DuplicatesTab.Groups && _vm.SelectedGroup == null);

        _scanBtn.SetLabel(_vm.ScanInProgress ? _l["duplicates.scanInProgress"] : _l["duplicates.scanNow"]);
        _scanBtn.SetSensitive(_vm.CanScan);
        _scanBtn.SetVisible(_vm.Tab == DuplicatesTab.Groups && _vm.SelectedGroup == null);

        _bulkBtn.SetVisible(_vm.Tab == DuplicatesTab.Groups && _vm.SelectedGroup == null && _vm.CanBulkRemove);
        _bulkBtn.SetSensitive(!_vm.IsLoadingBulkPreview && !_vm.IsMutating && !_vm.HasActiveJobs);

        RenderJobs();
        RenderBulkPanel();

        Ui.Status(_error, _vm.ErrorKey is { } errKey ? _l[errKey] : null);
        var failed = _vm.Tab == DuplicatesTab.Trash ? _vm.TrashLoadFailed : _vm.GroupsLoadFailed;
        _retryList.SetVisible(failed && _vm.SelectedGroup == null);

        var inCompare = _vm.Tab == DuplicatesTab.Groups && _vm.SelectedGroup != null;
        _filtersBar.SetVisible(!inCompare);
        _confidenceDrop.GetParent()?.SetVisible(_vm.Tab == DuplicatesTab.Groups);

        Ui.Clear(_contentHost);
        if (inCompare)
        {
            Ui.Status(_status, _vm.IsLoadingGroup ? _l["duplicates.loading"] : null);
            _loadMore.SetVisible(false);
            _contentHost.Append(BuildCompareView(_vm.SelectedGroup!));
            return;
        }

        if (_vm.Tab == DuplicatesTab.Trash)
        {
            Ui.Status(_status, _vm.IsLoadingTrash ? _l["duplicates.loading"] : _vm.IsTrashEmpty ? _l["duplicates.emptyTrash"] : null);
            foreach (var item in _vm.TrashItems) _contentHost.Append(BuildTrashCard(item));
            _loadMore.SetVisible(!string.IsNullOrEmpty(_vm.NextTrashCursor) && !_vm.IsLoadingTrash);
            _loadMore.SetSensitive(!_vm.IsLoadingMoreTrash);
        }
        else
        {
            Ui.Status(_status, _vm.IsLoadingGroups ? _l["duplicates.loading"] : _vm.IsGroupsEmpty ? _l["duplicates.emptyVideos"] : null);
            foreach (var group in _vm.Groups) _contentHost.Append(BuildGroupCard(group));
            _loadMore.SetVisible(!string.IsNullOrEmpty(_vm.NextGroupsCursor) && !_vm.IsLoadingGroups);
            _loadMore.SetSensitive(!_vm.IsLoadingMoreGroups);
        }
    }

    private void RenderJobs()
    {
        Ui.Clear(_jobsBox);
        foreach (var job in _vm.ActiveJobs)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.AddCssClass("dup-job-banner");
            var label = Ui.Label(_l.Join(DuplicateText.JobKind(_l, job.Kind), DuplicateText.JobStatus(_l, job)));
            label.SetHexpand(true);
            row.Append(label);
            _jobsBox.Append(row);
        }

        if (_vm.FailedJob is { } failed)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.AddCssClass("dup-job-banner");
            row.AddCssClass("failed");
            var label = Ui.Label(_l.Join(DuplicateText.JobKind(_l, failed.Kind, active: false), DuplicateText.JobStatus(_l, failed)));
            label.SetHexpand(true);
            row.Append(label);
            if (_vm.CanRetryFailedJob)
            {
                var retry = Ui.Button(_l["duplicates.retry"], () => _ = _vm.RetryFailedJobAsync());
                Ui.SayButton(retry, _l["duplicates.retry"]);
                row.Append(retry);
            }
            _jobsBox.Append(row);
        }

        _jobsBox.SetVisible(_vm.ActiveJobs.Count > 0 || _vm.FailedJob != null);
    }

    private void RenderBulkPanel()
    {
        Ui.Clear(_bulkHost);
        if (!_vm.IsBulkPreviewOpen)
        {
            _bulkHost.SetVisible(false);
            return;
        }

        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        body.Append(Ui.CardTitle(_l["duplicates.bulk.heading"]));
        if (_vm.IsLoadingBulkPreview)
        {
            body.Append(Ui.Label(_l["duplicates.bulk.loading"], dim: true));
        }
        else if (_vm.BulkPreview is { HasMatches: true } preview)
        {
            body.Append(Ui.Label(DuplicateText.BulkSummary(_l, preview)));
            if (preview.ExpiresAt is DateTimeOffset exp)
                body.Append(Ui.Label(_l.Format("duplicates.bulk.expires", _l.DateTime(exp)), dim: true));
        }
        else
        {
            body.Append(Ui.Label(_l["duplicates.bulk.zeroMatch"], dim: true));
        }

        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var cancel = Ui.Button(_l["common.cancel"], () => _vm.CloseBulkPreview());
        Ui.SayButton(cancel, _l["common.cancel"]);
        footer.Append(cancel);
        var confirm = Ui.Button(_l["duplicates.moveToTrash"], () => _ = _vm.ConfirmBulkRemoveAsync(), "destructive-action");
        confirm.SetSensitive(_vm.CanConfirmBulkRemove);
        Ui.SayButton(confirm, _l["duplicates.moveToTrash"]);
        footer.Append(confirm);

        _bulkHost.Append(Ui.Card(body, footer));
        _bulkHost.SetVisible(true);
    }

    private Gtk.Widget BuildGroupCard(DuplicateGroupSummary group)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        row.Append(Ui.Thumbnail(group.Keeper.ThumbnailUrl, 128, 72));

        var info = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        info.SetHexpand(true);
        info.SetValign(Gtk.Align.Center);

        var titleRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Ui.Label(Localizer.Isolate(group.Keeper.TitleFor(_l.Language)));
        title.AddCssClass("heading");
        title.SetHexpand(true);
        titleRow.Append(title);
        titleRow.Append(ConfidenceChip(group.Confidence));
        info.Append(titleRow);

        var channelNames = _l.Join(group.Channels.Select(c => c.NameFor(_l.Language)));
        var countLabel = DuplicateText.VideosCount(_l, group.MemberCount);
        var signalText = DuplicateText.SignalsSummary(_l, group.Signals);
        info.Append(Ui.Label(_l.Join(countLabel, channelNames, signalText), dim: true));
        row.Append(info);

        var compare = Ui.Button(_l["duplicates.compareVideos"], () => _ = _vm.OpenGroupAsync(group.Id), "suggested-action");
        compare.SetValign(Gtk.Align.Center);
        Ui.SayButton(compare, _l["duplicates.compareVideos"] + ": " + group.Keeper.TitleFor(_l.Language));
        row.Append(compare);

        return Ui.Card(row);
    }

    private Gtk.Widget BuildCompareView(DuplicateGroup group)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 12);

        var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        var back = Ui.Button(_l["duplicates.backToList"], () => _vm.CloseGroup(), "flat");
        Ui.SayButton(back, _l["duplicates.backToList"]);
        bar.Append(back);

        bar.Append(ConfidenceChip(group.Confidence));
        var signalLabel = Ui.Label(DuplicateText.SignalsSummary(_l, group.Signals), dim: true);
        signalLabel.SetHexpand(true);
        signalLabel.SetValign(Gtk.Align.Center);
        bar.Append(signalLabel);

        var dismiss = Ui.Button(_l["duplicates.notDuplicates"], () => _ = _vm.DismissAsync());
        dismiss.SetSensitive(_vm.CanDismiss);
        Ui.SayButton(dismiss, _l["duplicates.notDuplicates"]);
        bar.Append(dismiss);

        var removeLabel = _vm.SelectedRemoveCount > 0
            ? _l["duplicates.moveToTrash"] + " (" + _l.Number(_vm.SelectedRemoveCount) + ")"
            : _l["duplicates.moveToTrash"];
        var removeBtn = Ui.Button(removeLabel, () => _ = _vm.RemoveSelectedAsync(), "destructive-action");
        removeBtn.SetSensitive(_vm.CanRemoveSelected);
        Ui.SayButton(removeBtn, _l["duplicates.moveToTrash"]);
        bar.Append(removeBtn);
        box.Append(bar);

        // Responsive comparison: true side-by-side 2-column grid on wide screens, stacked cards with repeated field labels on narrow widths.
        _window.GetDefaultSize(out var defW, out int _);
        var winW = _window.GetWidth();
        var effectiveW = winW > 0 ? winW : defW;
        var narrow = effectiveW > 0 && effectiveW < 1120;
        if (narrow || group.Members.Count <= 1)
        {
            var stack = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
            foreach (var member in group.Members) stack.Append(BuildMemberCard(group, member));
            box.Append(stack);
        }
        else
        {
            var grid = Gtk.Grid.New();
            grid.SetColumnHomogeneous(true);
            grid.SetColumnSpacing(12);
            grid.SetRowSpacing(12);
            for (var i = 0; i < group.Members.Count; i++)
            {
                var card = BuildMemberCard(group, group.Members[i]);
                card.SetHexpand(true);
                grid.Attach(card, i % 2, i / 2, 1, 1);
            }
            box.Append(grid);
        }

        return box;
    }

    private Gtk.Widget BuildMemberCard(DuplicateGroup group, DuplicateVideoSummary member)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var isKeeper = member.Id == group.ActiveKeeperId;
        var isPinned = member.Id == group.PinnedKeeperId;

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        head.Append(Ui.Thumbnail(member.ThumbnailUrl, 112, 63));
        var headRight = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        headRight.SetHexpand(true);
        headRight.SetValign(Gtk.Align.Center);

        if (isKeeper)
        {
            var badge = Gtk.Label.New(_l[isPinned ? "duplicates.pinnedKeeper" : "duplicates.suggestedKeeper"]);
            badge.AddCssClass("dup-keeper-badge");
            badge.SetHalign(Gtk.Align.Start);
            headRight.Append(badge);
        }

        var primaryTitle = Ui.Label(Localizer.Isolate(member.TitleFor(_l.Language)));
        primaryTitle.AddCssClass("heading");
        headRight.Append(primaryTitle);
        headRight.Append(Ui.Label(member.ChannelNameFor(_l.Language), dim: true));
        head.Append(headRight);
        body.Append(head);

        // Localized title blocks: non-Arabic titles rendered in their own language-labeled isolated LTR block in Arabic UI.
        AppendIsolatedTitle(body, _l["duplicates.compare.titleAr"], member.TitleAr ?? (Localizer.Isolate(member.Title)), rtl: true);
        AppendIsolatedTitle(body, _l["duplicates.compare.titleEn"], member.TitleEn, rtl: false);

        // Repeated field labels so stacked comparison on narrow widths stays self-contained.
        var unavailable = _l["duplicates.compare.unavailable"];
        var fields = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        AppendField(fields, _l["duplicates.compare.duration"], member.DurationSeconds is double d ? _l.Duration(d) : unavailable);
        AppendField(fields, _l["duplicates.compare.sourceSize"], member.SizeBytes is long b ? _l.Bytes(b) : unavailable);
        AppendField(fields, _l["duplicates.compare.views"], _l.Views(member.Views));
        AppendField(fields, _l["duplicates.compare.uploadedAt"], member.UploadedAt != DateTimeOffset.MinValue ? _l.Date(member.UploadedAt) : unavailable);
        AppendField(fields, _l["duplicates.compare.visibility"], DuplicateText.Visibility(_l, member.Visibility));
        AppendField(fields, _l["duplicates.compare.captions"], DuplicateText.CaptionLanguages(_l, member.CaptionLanguages));
        var playlistsText = member.Playlists.Count == 0
            ? _l["duplicates.compare.none"]
            : _l.Join(member.Playlists.Select(p => p.TitleFor(_l.Language)));
        AppendField(fields, _l["duplicates.compare.playlists"], playlistsText);
        body.Append(fields);

        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        if (isKeeper)
        {
            var keptPill = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            keptPill.AddCssClass("dup-kept-status");
            keptPill.SetValign(Gtk.Align.Center);
            var icon = Gtk.Image.NewFromIconName("object-select-symbolic");
            icon.SetPixelSize(14);
            keptPill.Append(icon);
            var keptLabel = Gtk.Label.New(_l["duplicates.playlist.keptEntry"]);
            keptPill.Append(keptLabel);
            Ui.Say(keptPill, _l["duplicates.playlist.keptEntry"]);
            footer.Append(keptPill);

            if (isPinned && _vm.CanKeepOrDismiss)
            {
                var clear = Ui.Button(_l["duplicates.clearPin"], () => _ = _vm.ClearPinAsync());
                Ui.SayButton(clear, _l["duplicates.clearPin"]);
                footer.Append(clear);
            }
        }
        else if (_vm.CanKeepOrDismiss)
        {
            var keep = Ui.Button(_l["duplicates.keepThisOne"], () => _ = _vm.KeepAsync(member.Id));
            Ui.SayButton(keep, _l["duplicates.keepThisOne"] + ": " + member.TitleFor(_l.Language));
            footer.Append(keep);
        }

        if (!isKeeper)
        {
            if (_vm.CanSelectForRemoval(member.Id))
            {
                var check = Gtk.CheckButton.NewWithLabel(_l["duplicates.compare.selectToRemove"]);
                check.SetActive(_vm.IsSelectedForRemoval(member.Id));
                Ui.Say(check, _l["duplicates.compare.selectToRemove"] + ": " + member.TitleFor(_l.Language));
                check.OnToggled += (_, _) => _vm.ToggleRemoveSelection(member.Id);
                footer.Append(check);
            }
            else
            {
                var reasonKey = !member.CanRemove || !group.CanRemove
                    ? "duplicates.compare.cannotRemove"
                    : "duplicates.compare.noDirectMatch";
                var note = Ui.Label(_l[reasonKey], dim: true);
                note.SetValign(Gtk.Align.Center);
                footer.Append(note);
            }
        }

        return Ui.Card(body, footer);
    }

    private void AppendIsolatedTitle(Gtk.Box parent, string label, string? value, bool rtl)
    {
        var block = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        block.AddCssClass("dup-isolated");
        var head = Ui.Label(label, dim: true);
        head.AddCssClass("dup-field-label");
        block.Append(head);

        var display = string.IsNullOrWhiteSpace(value)
            ? _l["duplicates.compare.unavailable"]
            : rtl ? Localizer.Isolate(value!) : Localizer.IsolateLtr(value!);
        var text = Ui.Label(display, start: false);
        text.AddCssClass("dup-field-value");
        text.SetHalign(Gtk.Align.Fill);
        text.SetHexpand(true);
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.SetDirection(rtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr);
            text.SetXalign(rtl ? 1 : 0);
        }
        else
        {
            text.SetXalign(_l.IsRtl ? 1 : 0);
        }
        block.Append(text);
        parent.Append(block);
    }

    private static void AppendField(Gtk.Box parent, string label, string value)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        var key = Ui.Label(label, dim: true);
        key.AddCssClass("dup-field-label");
        key.SetHexpand(true);
        row.Append(key);
        var val = Ui.Label(value, start: false);
        val.AddCssClass("dup-field-value");
        val.SetHalign(Gtk.Align.End);
        row.Append(val);
        parent.Append(row);
    }

    private Gtk.Widget BuildTrashCard(DuplicateTrashItem item)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        row.Append(Ui.Thumbnail(item.Video.ThumbnailUrl, 128, 72));

        var info = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        info.SetHexpand(true);
        info.SetValign(Gtk.Align.Center);
        var title = Ui.Label(Localizer.Isolate(item.Video.TitleFor(_l.Language)));
        title.AddCssClass("heading");
        info.Append(title);

        info.Append(Ui.Label(_l.Join(
            _l.Format("duplicates.trash.removedAt", _l.Date(item.RemovedAt)),
            _l.Format("duplicates.trash.restorableUntil", _l.Date(item.RestorableUntil))), dim: true));

        if (item.KeeperDeleted)
        {
            info.Append(Ui.Label(_l["duplicates.trash.keeperDeleted"], dim: true));
        }
        else if (item.KeeperTitleFor(_l.Language) is { Length: > 0 } kt)
        {
            info.Append(Ui.Label(_l.Format("duplicates.trash.keptAs", Localizer.Isolate(kt)), dim: true));
        }

        row.Append(info);

        var restore = Ui.Button(_l["duplicates.restore"], () => _ = _vm.RestoreAsync(item), "suggested-action");
        restore.SetValign(Gtk.Align.Center);
        restore.SetSensitive(item.CanRestore && _vm.RestoringVideoId == null);
        Ui.SayButton(restore, _l["duplicates.restore"] + ": " + item.Video.TitleFor(_l.Language));
        row.Append(restore);

        return Ui.Card(row);
    }

    private Gtk.Widget ConfidenceChip(DuplicateConfidence confidence)
    {
        var chip = Gtk.Label.New(DuplicateText.Confidence(_l, confidence));
        chip.AddCssClass("dup-chip");
        chip.AddCssClass(DuplicateWire.Wire(confidence));
        chip.SetValign(Gtk.Align.Center);
        return chip;
    }
}
