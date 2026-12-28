using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Captions;

namespace AlUmmahNow.Studio.Linux;

/// <summary>Every language of the video: what viewers see now, then its versions and what can be done with each.</summary>
public sealed class CaptionVersionsView
{
    private readonly Localizer _l;
    private readonly CaptionsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Dictionary<string, Gtk.MenuButton> _menus = new(StringComparer.Ordinal);

    public CaptionVersionsView(Localizer l, CaptionsViewModel vm, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _window = window;
    }

    public Gtk.Box Root { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 12);

    /// <summary>Opens a version's menu (CI frames); false while it is not on screen.</summary>
    public bool OpenMenu(CaptionVersion version)
    {
        if (!_menus.TryGetValue(version.Id, out var menu)) return false;
        menu.Popup();
        return true;
    }

    public void Render()
    {
        Ui.Clear(Root);
        _menus.Clear();
        foreach (var claim in _vm.List?.Claims ?? Array.Empty<CaptionClaim>())
        {
            var failed = claim.Status == CaptionClaimStatus.Failed;
            var line = Ui.Label(_l.Format(failed ? "studio.captions.claimFailed" : "studio.captions.claimQueued", CaptionsViewModel.LanguageName(_l, claim.Language)), dim: !failed);
            if (failed) line.AddCssClass("error");
            Root.Append(line);
        }

        var groups = _vm.Groups;
        if (groups.Count == 0 && _vm.List != null) Root.Append(Ui.Label(_l["studio.captions.noVersions"], dim: true));
        foreach (var group in groups) Root.Append(Language(group));
    }

    private Gtk.Box Language(CaptionLanguageGroup group)
    {
        var card = Ui.Card(10);
        var name = CaptionsViewModel.LanguageName(_l, group.Language);
        var head = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        head.Append(Ui.CardTitle(name));
        head.Append(Ui.Label(CaptionWords.ViewersSee(_l, group), dim: group.Published == null));
        card.Append(head);
        var all = _vm.IsExpanded(group.Language);
        foreach (var version in all ? group.Versions : group.Shortlist)
        {
            card.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            card.Append(Row(version));
        }

        if (group.HasMore)
        {
            var count = _l.Number(group.Versions.Count);
            var more = Ui.Button(all ? _l["studio.captions.showFewer"] : _l.Format("studio.captions.showAll", count), () => _vm.ToggleExpanded(group.Language), "flat");
            Ui.Say(more, all ? _l.Format("studio.captions.showFewerOf", name) : _l.Format("studio.captions.showAllOf", name, count));
            more.SetHalign(Gtk.Align.Start);
            card.Append(more);
        }

        return card;
    }

    private Gtk.Box Row(CaptionVersion version)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var facts = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        facts.SetHexpand(true);
        var title = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        title.Append(Ui.Heading(CaptionWords.Title(_l, version)));
        if (CaptionWords.Badge(version) is { } badge) title.Append(Ui.Pill(_l[badge.Key], badge.Tone));
        facts.Append(title);
        foreach (var line in new[] { CaptionWords.Made(_l, version), CaptionWords.Source(_l, version), CaptionWords.Author(_l, version) })
        {
            if (!string.IsNullOrEmpty(line)) facts.Append(Ui.Label(line, dim: true));
        }

        var job = _vm.JobOf(version);
        switch (version.State)
        {
            case CaptionVersionState.InProgress:
                facts.Append(Ui.Label(CaptionWords.Step(_l, job)));
                if (job?.Fraction is { } done)
                {
                    var bar = Gtk.ProgressBar.New();
                    bar.SetFraction(done);
                    bar.SetHalign(Gtk.Align.Start);
                    bar.SetSizeRequest(240, -1);
                    bar.SetMarginTop(4);
                    Ui.Say(bar, CaptionWords.TitleWithLanguage(_l, version));
                    facts.Append(bar);
                }

                break;
            case CaptionVersionState.Failed:
                var failed = Ui.Label(_l[CaptionWords.FailedKey(version, job)]);
                failed.AddCssClass("error");
                facts.Append(failed);
                break;
            default:
                facts.Append(Ui.Label(CaptionWords.Contents(_l, version), dim: true));
                break;
        }

        row.Append(facts);
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        actions.SetValign(Gtk.Align.Center);
        Actions(actions, version, job);
        row.Append(actions);
        return row;
    }

    private void Actions(Gtk.Box actions, CaptionVersion version, CaptionJob? job)
    {
        void Add(string key, Action run, string? css = null, bool can = true)
        {
            var button = Ui.Button(_l[key], run, css);
            button.SetSensitive(can && !_vm.Busy);
            Ui.Say(button, _l.Format(key + "Of", CaptionWords.TitleWithLanguage(_l, version)));
            actions.Append(button);
        }

        switch (version.State)
        {
            case CaptionVersionState.InProgress:
                if (job != null && CaptionsViewModel.CanCancel(job)) Add("studio.captions.cancelRun", () => _ = _vm.CancelJobAsync(job));
                return;
            case CaptionVersionState.Failed:
                if (_vm.CanRetry(version)) Add("studio.captions.retry", () => _ = _vm.RetryAsync(version));
                break;
            default:
                Add("studio.captions.open", () => _ = _vm.OpenAsync(version));
                if (!version.Published || version.EditedSincePublishing) Add("studio.captions.publish", () => _ = _vm.PublishAsync(version), "suggested-action", version.CueCount > 0);
                else if (!version.IsDraft) Add("studio.captions.unpublish", () => _ = _vm.UnpublishAsync(version));
                break;
        }

        actions.Append(More(version));
    }

    private Gtk.MenuButton More(CaptionVersion version)
    {
        var more = Gtk.MenuButton.New();
        more.SetIconName("aun-view-more-symbolic");
        var name = _l.Format("studio.captions.moreOf", CaptionWords.TitleWithLanguage(_l, version));
        Ui.Named(more, name);
        Ui.Say(more, name);
        more.SetSensitive(!_vm.Busy);
        var items = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var popover = Gtk.Popover.New();
        popover.SetHalign(Gtk.Align.End);
        popover.SetChild(items);
        more.SetPopover(popover);
        _menus[version.Id] = more;
        void Add(string text, Action run, bool danger = false, bool can = true)
        {
            var item = Gtk.Button.NewWithLabel(text);
            item.AddCssClass("flat");
            if (danger) item.AddCssClass("destructive-action");
            item.SetSensitive(can);
            if (item.GetChild() is Gtk.Label label) label.SetXalign(0);
            item.OnClicked += (_, _) =>
            {
                popover.Popdown();
                run();
            };
            items.Append(item);
        }

        if (version.State == CaptionVersionState.Ready)
        {
            if (version.EditedSincePublishing && !version.IsDraft) Add(_l["studio.captions.unpublish"], () => _ = _vm.UnpublishAsync(version));
            if (_vm.CanTranslate && CaptionTranslateForm.CanBeSource(version)) Add(_l["studio.captions.translateFrom"], () => _vm.Translate.Open(version));
            foreach (var format in new[] { CaptionFormat.Vtt, CaptionFormat.Srt }) Add(_l.Format("studio.captions.download", format.ToString().ToUpperInvariant()), () => _ = SaveFileAsync(version, format));
        }

        if (!version.IsDraft) Add(_l["studio.captions.copyId"], () => _vm.Copied(Ui.Copy(version.Id)));
        if (items.GetFirstChild() != null) items.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        // The one viewers see is unpublished or replaced first
        var can = CaptionsViewModel.CanDelete(version);
        Add(_l[can ? "studio.captions.delete" : "studio.captions.deleteBlocked"], () => _ = _vm.DeleteAsync(version, _l), danger: can, can: can);
        return more;
    }

    private Task SaveFileAsync(CaptionVersion version, CaptionFormat format) => _vm.DownloadAsync(version, format, () =>
        Ui.PickSaveAsync(_window, _l.Format("studio.captions.download", format.ToString().ToUpperInvariant()), CaptionWords.FileName(version) + CaptionWords.Extension(format)));
}
