using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio › Playlists › Suggested (wiki AUN-PLAYLIST-SUGGEST), as the web's <c>SuggestedPlaylists</c>: header with
/// Last checked and Find suggestions, the Suggested / Not now filter, one card per suggestion (kind, count and number
/// range, title with the other language on its own line, four thumbnails, Review and Not now or Show again), and the
/// review in place: names in English and Arabic, visibility, the ordered videos with ticks and badges, Create playlist.
/// </summary>
public sealed class SuggestedPlaylistsView
{
    private static readonly PlaylistVisibility[] Visibilities = { PlaylistVisibility.Public, PlaylistVisibility.Unlisted, PlaylistVisibility.Private };

    /// <summary>Below this window width the cards stack their thumbnails over the text and the review uses one column.</summary>
    private const int NarrowWidth = 1120;

    private readonly Localizer _l;
    private readonly SuggestedPlaylistsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Action<StudioPlaylistInfo> _openPlaylist;
    private readonly Gtk.Box _page = Ui.Page(14);
    private readonly Gtk.Label _lastChecked = Ui.Label("", dim: true);
    private readonly Gtk.Button _find;
    private readonly Gtk.ToggleButton _openTab;
    private readonly Gtk.ToggleButton _dismissedTab;
    private readonly Gtk.Box _notices = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Button _retry;
    private readonly Gtk.Box _empty = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Label _emptyTitle = Ui.Heading("");
    private readonly Gtk.Label _emptyBody = Ui.Label("", dim: true);
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Box _cards = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Button _loadMore;
    private bool _syncing;
    private bool _renderScheduled;

    public SuggestedPlaylistsView(Localizer l, SuggestedPlaylistsViewModel vm, Gtk.Window window, Action back, Action<StudioPlaylistInfo> openPlaylist)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _openPlaylist = openPlaylist;

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        scroll.SetHexpand(true);
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(_page);
        Root = scroll;

        var backButton = Ui.Button(l["playlistSuggest.back"], back, "flat");
        backButton.SetHalign(Gtk.Align.Start);
        Ui.SayButton(backButton, l["playlistSuggest.back"]);
        _page.Append(backButton);

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        titles.SetHexpand(true);
        var title = Ui.Label(l["playlistSuggest.title"]);
        title.AddCssClass("title-2");
        titles.Append(title);
        titles.Append(Ui.Label(l["playlistSuggest.intro"], dim: true));
        titles.Append(_lastChecked);
        head.Append(titles);
        _find = Ui.Button(l["playlistSuggest.find"], () => _ = _vm.FindAsync());
        _find.SetValign(Gtk.Align.Start);
        Ui.SayButton(_find, l["playlistSuggest.find"]);
        head.Append(_find);
        _page.Append(head);

        var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        tabs.AddCssClass("linked");
        tabs.SetHalign(Gtk.Align.Start);
        Ui.Say(tabs, l["playlistSuggest.filterLabel"]);
        _openTab = Gtk.ToggleButton.NewWithLabel(l["playlistSuggest.open"]);
        _dismissedTab = Gtk.ToggleButton.NewWithLabel(l["playlistSuggest.dismissed"]);
        _dismissedTab.SetGroup(_openTab);
        _openTab.OnToggled += (_, _) => { if (!_syncing && _openTab.GetActive()) _ = _vm.SetStatusAsync(PlaylistSuggestionStatus.Open); };
        _dismissedTab.OnToggled += (_, _) => { if (!_syncing && _dismissedTab.GetActive()) _ = _vm.SetStatusAsync(PlaylistSuggestionStatus.Dismissed); };
        tabs.Append(_openTab);
        tabs.Append(_dismissedTab);
        _page.Append(tabs);

        _page.Append(_notices);
        _error.AddCssClass("error");
        _page.Append(_error);
        _retry = Ui.Button(l["playlistSuggest.tryAgain"], () => _ = _vm.LoadAsync());
        _retry.SetHalign(Gtk.Align.Start);
        _page.Append(_retry);
        _page.Append(_status);
        _empty.AddCssClass("card");
        _empty.AddCssClass("aun-pad");
        _empty.Append(_emptyTitle);
        _empty.Append(_emptyBody);
        _page.Append(_empty);
        _page.Append(_cards);
        _loadMore = Ui.Button(l["playlistSuggest.loadMore"], () => _ = _vm.LoadAsync(more: true));
        _loadMore.SetHalign(Gtk.Align.Center);
        _page.Append(_loadMore);

        _vm.PropertyChanged += (_, e) =>
        {
            // Typing a name changes NameEn / NameAr: the entries already show it, so nothing is rebuilt.
            if (e.PropertyName is nameof(SuggestedPlaylistsViewModel.NameEn) or nameof(SuggestedPlaylistsViewModel.NameAr)) return;
            ScheduleRender();
        };
        _window.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() is "default-width" or "maximized") ScheduleRender();
        };
        Render();
    }

    public Gtk.Widget Root { get; }

    /// <summary>"Next in series, No. 4" / «التالي في السلسلة، رقم ٤»: a Suggested row's reason in the picker.</summary>
    public static string Reason(Localizer l, SuggestedVideo s)
    {
        var reason = s.Reason switch
        {
            SuggestedVideoReason.NextInSeries => l["playlistSuggest.reasonNext"],
            SuggestedVideoReason.MissingInSeries => l["playlistSuggest.reasonMissing"],
            _ => l["playlistSuggest.reasonRelated"],
        };
        return l.Join(reason, s.Number is { } n ? l.Format("playlistSuggest.number", n) : null);
    }

    private bool Narrow
    {
        get
        {
            _window.GetDefaultSize(out var defW, out int _);
            var w = _window.GetWidth();
            var effective = w > 0 ? w : defW;
            return effective > 0 && effective < NarrowWidth;
        }
    }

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

    private void Render()
    {
        _syncing = true;
        try
        {
            _openTab.SetActive(_vm.Status == PlaylistSuggestionStatus.Open);
            _dismissedTab.SetActive(_vm.Status == PlaylistSuggestionStatus.Dismissed);
        }
        finally
        {
            _syncing = false;
        }

        _lastChecked.SetText(_vm.LastScannedAt is { } at
            ? _l.Format("playlistSuggest.lastChecked", RelativeTime.Ago(_l, at, _vm.Now()))
            : _l["playlistSuggest.neverChecked"]);
        _find.SetLabel(_vm.IsScanning ? _l["playlistSuggest.searching"] : _l["playlistSuggest.find"]);
        _find.SetSensitive(_vm.CanFind);

        RenderNotices();

        Ui.Status(_error, _vm.LoadFailed ? _l["playlistSuggest.loadFailed"] : _vm.ErrorKey is { } key ? _l[key] : null);
        _retry.SetVisible(_vm.LoadFailed && !_vm.IsLoading);
        Ui.Status(_status, _vm.IsLoading && _vm.Items.Count == 0 ? _l["playlistSuggest.loading"] : null);

        var dismissed = _vm.Status == PlaylistSuggestionStatus.Dismissed;
        _empty.SetVisible(_vm.IsEmpty);
        _emptyTitle.SetText(dismissed ? _l["playlistSuggest.emptyDismissed"] : _l["playlistSuggest.emptyTitle"]);
        Ui.Status(_emptyBody, dismissed ? null : _l["playlistSuggest.emptyBody"]);

        Ui.Clear(_cards);
        var narrow = Narrow;
        foreach (var s in _vm.Items) _cards.Append(Card(s, narrow));
        _loadMore.SetVisible(_vm.NextCursor != null && !_vm.IsLoading);
        _loadMore.SetSensitive(!_vm.IsLoadingMore);
    }

    private void RenderNotices()
    {
        Ui.Clear(_notices);
        if (_vm.IsScanning)
        {
            _notices.Append(Banner(_l["playlistSuggest.searching"], null, null, failed: false));
        }
        if (_vm.ScanFailed)
        {
            _notices.Append(Banner(_l["playlistSuggest.scanFailed"], _l["playlistSuggest.tryAgain"], () => _ = _vm.FindAsync(), failed: true));
        }
        if (_vm.Created is { } created)
        {
            var name = created.TitleIn(_l.Language);
            _notices.Append(Banner(_l.Format("playlistSuggest.created", Localizer.Isolate(name)), _l["playlistSuggest.openPlaylist"], () => _openPlaylist(created), failed: false));
        }
        _notices.SetVisible(_notices.GetFirstChild() != null);
    }

    private static Gtk.Widget Banner(string text, string? action, Action? click, bool failed)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        row.AddCssClass("dup-job-banner");
        if (failed) row.AddCssClass("failed");
        var label = Ui.Label(text);
        label.SetHexpand(true);
        label.SetValign(Gtk.Align.Center);
        row.Append(label);
        if (action != null && click != null)
        {
            var b = Ui.Button(action, click);
            b.SetValign(Gtk.Align.Center);
            Ui.SayButton(b, action);
            row.Append(b);
        }
        return row;
    }

    private Gtk.Widget Card(PlaylistSuggestionSummary s, bool narrow)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        var top = Gtk.Box.New(narrow ? Gtk.Orientation.Vertical : Gtk.Orientation.Horizontal, 14);
        top.Append(Previews(s));

        var info = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        info.SetHexpand(true);
        info.SetValign(Gtk.Align.Center);

        var metaRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var chip = Gtk.Label.New(_l[s.Kind == PlaylistSuggestionKind.Series ? "playlistSuggest.kindSeries" : "playlistSuggest.kindTopic"]);
        chip.AddCssClass("pls-chip");
        chip.AddCssClass(s.Kind == PlaylistSuggestionKind.Series ? "series" : "topic");
        chip.SetValign(Gtk.Align.Center);
        metaRow.Append(chip);
        var meta = Ui.Label(_l.Join(
            _l.CountNoun(s.MemberCount, "playlistSuggest.videos"),
            s.Numbers is { } n ? _l.Format("playlistSuggest.numberRange", n.First, n.Last) : null), dim: true);
        meta.SetValign(Gtk.Align.Center);
        meta.SetHexpand(true);
        metaRow.Append(meta);
        info.Append(metaRow);

        var title = Ui.Label(Localizer.Isolate(s.TitleFor(_l.Language)));
        title.AddCssClass("title-4");
        info.Append(title);
        if (s.OtherTitleFor(_l.Language) is { } other)
        {
            // The other language on its own line, isolated so it never reorders the page's own text (web <bdi>).
            info.Append(Ui.Label(Localizer.Isolate(other), dim: true));
        }

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var busy = _vm.BusyId != null;
        if (s.Dismissed)
        {
            var again = Ui.Button(_l["playlistSuggest.showAgain"], () => _ = _vm.RestoreAsync(s), "suggested-action");
            again.SetSensitive(!busy);
            Ui.SayButton(again, _l["playlistSuggest.showAgain"] + ": " + s.TitleFor(_l.Language));
            actions.Append(again);
        }
        else
        {
            var reviewing = _vm.ReviewingId == s.Id;
            var label = _l[reviewing ? "playlistSuggest.hide" : "playlistSuggest.review"];
            var review = Ui.Button(label, () => _ = _vm.ReviewAsync(s.Id), "suggested-action");
            Ui.SayButton(review, label + ": " + s.TitleFor(_l.Language));
            actions.Append(review);
            var notNow = Ui.Button(_l["playlistSuggest.notNow"], () => _ = _vm.DismissAsync(s), "flat");
            notNow.SetSensitive(!busy && !_vm.IsCreating);
            Ui.SayButton(notNow, _l["playlistSuggest.notNow"] + ": " + s.TitleFor(_l.Language));
            actions.Append(notNow);
        }
        info.Append(actions);
        top.Append(info);
        body.Append(top);

        if (_vm.ReviewingId == s.Id) body.Append(ReviewSection(narrow));
        var card = Ui.Card(body);
        if (_vm.ReviewingId == s.Id) card.AddCssClass("pls-reviewing");
        return card;
    }

    private Gtk.Widget Previews(PlaylistSuggestionSummary s)
    {
        var grid = Gtk.Grid.New();
        grid.SetRowSpacing(6);
        grid.SetColumnSpacing(6);
        grid.SetValign(Gtk.Align.Center);
        grid.SetHalign(Gtk.Align.Start);
        for (var i = 0; i < 4; i++)
        {
            var p = i < s.Previews.Count ? s.Previews[i] : null;
            grid.Attach(Ui.Thumbnail(p?.ThumbnailUrl, 96, 54), i % 2, i / 2, 1, 1);
        }
        return grid;
    }

    private Gtk.Widget ReviewSection(bool narrow)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 14);
        box.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        if (_vm.IsLoadingReview)
        {
            box.Append(Ui.Label(_l["playlistSuggest.loading"], dim: true));
            return box;
        }
        if (_vm.ReviewFailed || _vm.Review is not { } review)
        {
            var failed = Ui.Label(_l["playlistSuggest.loadFailed"]);
            failed.AddCssClass("error");
            box.Append(failed);
            var again = Ui.Button(_l["playlistSuggest.tryAgain"], () =>
            {
                var id = _vm.ReviewingId;
                _vm.CloseReview();
                if (id != null) _ = _vm.ReviewAsync(id);
            });
            again.SetHalign(Gtk.Align.Start);
            box.Append(again);
            return box;
        }

        // Names, English and Arabic, each in its own direction.
        var names = Gtk.Box.New(narrow ? Gtk.Orientation.Vertical : Gtk.Orientation.Horizontal, 12);
        names.SetHomogeneous(!narrow);
        names.Append(NameField(_l["playlistSuggest.titleEn"], _vm.NameEn, v => _vm.NameEn = v, rtl: false));
        names.Append(NameField(_l["playlistSuggest.titleAr"], _vm.NameAr, v => _vm.NameAr = v, rtl: true));
        box.Append(names);

        var visibility = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        visibility.Append(Ui.Heading(_l["playlistSuggest.visibility"]));
        var choices = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        choices.AddCssClass("linked");
        choices.SetHalign(Gtk.Align.Start);
        Gtk.ToggleButton? first = null;
        foreach (var v in Visibilities)
        {
            var label = _l["playlistSuggest." + StudioPlaylists.Key(v)];
            var toggle = Gtk.ToggleButton.NewWithLabel(label);
            if (first == null) first = toggle;
            else toggle.SetGroup(first);
            toggle.SetActive(_vm.Visibility == v);
            var value = v;
            toggle.OnToggled += (_, _) => { if (toggle.GetActive() && _vm.Visibility != value) _vm.Visibility = value; };
            choices.Append(toggle);
        }
        visibility.Append(choices);
        box.Append(visibility);

        var membersHead = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var heading = Ui.Heading(_l["playlistSuggest.videosHeading"]);
        heading.SetHexpand(true);
        membersHead.Append(heading);
        var all = Gtk.CheckButton.NewWithLabel(_l["playlistSuggest.selectAll"]);
        all.SetActive(_vm.AllTicked);
        all.OnToggled += (_, _) => { if (all.GetActive() != _vm.AllTicked) _vm.ToggleAll(); };
        membersHead.Append(all);
        box.Append(membersHead);

        var columns = narrow ? 1 : 2;
        var grid = Gtk.Grid.New();
        grid.SetColumnHomogeneous(true);
        grid.SetColumnSpacing(10);
        grid.SetRowSpacing(8);
        for (var i = 0; i < review.Members.Count; i++)
        {
            var row = MemberRow(review.Members[i]);
            row.SetHexpand(true);
            grid.Attach(row, i % columns, i / columns, 1, 1);
        }
        box.Append(grid);
        if (review.MoreCount > 0) box.Append(Ui.Label(_l.Format("playlistSuggest.more", review.MoreCount), dim: true));

        if (_vm.ReviewProblemKey is { } problem)
        {
            var p = Ui.Label(_l[problem]);
            p.AddCssClass("error");
            box.Append(p);
        }

        var create = Ui.Button(
            _vm.IsCreating ? _l["playlistSuggest.creating"] : _l.Format("playlistSuggest.createCount", _vm.TickedCount),
            () => _ = _vm.CreateAsync(),
            "suggested-action");
        create.SetHalign(Gtk.Align.Start);
        create.SetSensitive(_vm.CanCreate);
        Ui.SayButton(create, _l["playlistSuggest.create"]);
        box.Append(create);
        return box;
    }

    private static Gtk.Widget NameField(string label, string value, Action<string> set, bool rtl)
    {
        var entry = Gtk.Entry.New();
        entry.SetText(value);
        entry.SetHexpand(true);
        entry.SetMaxLength(150);
        Ui.SetTextDirection(entry, rtl);
        entry.OnChanged += (_, _) => set(entry.GetText());
        Ui.Say(entry, label);
        return Ui.LabelledAbove(label, entry);
    }

    private Gtk.Widget MemberRow(PlaylistSuggestionMember m)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        row.AddCssClass("pls-member");
        var on = _vm.IsTicked(m.Id);
        if (on) row.AddCssClass("selected");
        var title = m.TitleFor(_l.Language);
        var check = Gtk.CheckButton.New();
        check.SetActive(on);
        check.SetValign(Gtk.Align.Center);
        check.SetSensitive(!_vm.IsCreating);
        Ui.Say(check, title);
        check.OnToggled += (_, _) => { if (check.GetActive() != _vm.IsTicked(m.Id)) _vm.ToggleMember(m.Id); };
        row.Append(check);

        var thumb = Ui.Thumbnail(m.ThumbnailUrl, 96, 54);
        if (m.DurationSeconds is double d && thumb is Gtk.Overlay overlay)
        {
            var dur = Gtk.Label.New(_l.Duration(d));
            dur.AddCssClass("pls-dur");
            dur.SetHalign(Gtk.Align.End);
            dur.SetValign(Gtk.Align.End);
            overlay.AddOverlay(dur);
        }
        row.Append(thumb);

        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 3);
        text.SetHexpand(true);
        text.SetValign(Gtk.Align.Center);
        if (m.Number is { } n)
        {
            var number = Ui.Label(_l.Format("playlistSuggest.number", n), dim: true);
            number.AddCssClass("caption");
            text.Append(number);
        }
        var t = Ui.Label(Localizer.Isolate(title));
        t.SetLines(2);
        t.SetEllipsize(Pango.EllipsizeMode.End);
        text.Append(t);
        var badges = Badges(m);
        if (badges != null) text.Append(badges);
        row.Append(text);
        return row;
    }

    private Gtk.Widget? Badges(PlaylistSuggestionMember m)
    {
        var labels = new List<string>();
        if (m.Visibility == PlaylistSuggestVisibility.Private) labels.Add(_l["playlistSuggest.privateBadge"]);
        if (m.Visibility == PlaylistSuggestVisibility.Unlisted) labels.Add(_l["playlistSuggest.unlistedBadge"]);
        if (m.IsDraft) labels.Add(_l["playlistSuggest.draftBadge"]);
        if (m.ScheduledPublishAt != null) labels.Add(_l["playlistSuggest.scheduledBadge"]);
        if (m.IsShort) labels.Add(_l["playlistSuggest.shortBadge"]);
        foreach (var p in m.Playlists.Take(2)) labels.Add(_l.Format("playlistSuggest.inPlaylist", Localizer.Isolate(p.Title)));
        if (labels.Count == 0) return null;
        var flow = Gtk.FlowBox.New();
        flow.SetSelectionMode(Gtk.SelectionMode.None);
        flow.SetColumnSpacing(4);
        flow.SetRowSpacing(4);
        flow.SetMaxChildrenPerLine(4);
        flow.SetHalign(Gtk.Align.Start);
        foreach (var text in labels)
        {
            var b = Gtk.Label.New(text);
            b.AddCssClass("pls-badge");
            b.SetEllipsize(Pango.EllipsizeMode.End);
            b.SetMaxWidthChars(28);
            flow.Append(b);
        }
        return flow;
    }
}
