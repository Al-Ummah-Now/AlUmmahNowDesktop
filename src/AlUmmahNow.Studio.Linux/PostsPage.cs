using System.Collections.Specialized;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Posts;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Content → Posts, as the web's PostsTab and PostForm: Published / Scheduled, search, the type filter and the posts
/// (Publish now, View, Edit, Delete with Undo); New post and Edit with every type's fields and the settings (schedule,
/// language, visibility, allow comments).
/// </summary>
public sealed class PostsPage
{
    private readonly Localizer _l;
    private readonly PostsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly string _shortLinkHost;
    private readonly Action<string> _open;
    private readonly Gtk.Stack _stack = Gtk.Stack.New();
    private readonly Gtk.ToggleButton _published;
    private readonly Gtk.ToggleButton _scheduled;
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.DropDown _filter;
    private readonly Gtk.Box _notice = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _noticeText = Ui.Label("");
    private readonly Gtk.Button _undo;
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Box _failed = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _empty = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _emptyText = Ui.Label("", dim: true, start: false);
    private readonly Gtk.Button _createFirst;
    private readonly Gtk.Box _list = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Button _more;
    private readonly Gtk.Box _composerHost = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private ComposerView? _composerView;
    private bool _syncing;

    private static readonly PostKind?[] Filters = new PostKind?[] { null }.Concat(StudioPosts.FilterKinds.Select(k => (PostKind?)k)).ToArray();

    public PostsPage(Localizer l, PostsViewModel vm, Gtk.Window window, string shortLinkHost, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _shortLinkHost = shortLinkHost;
        _open = open;
        Root = _stack;

        var scroll = Gtk.ScrolledWindow.New();
        var page = Ui.Page(12);
        scroll.SetChild(page);
        scroll.SetVexpand(true);

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var title = Ui.Label(l["studio.posts.managePosts"]);
        title.AddCssClass("title-2");
        title.SetHexpand(true);
        Ui.Say(title, l["studio.posts.managePosts"]);
        head.Append(title);
        var add = Ui.Button(l["studio.posts.newPost"], () => _vm.New(), "suggested-action");
        add.SetValign(Gtk.Align.Center);
        head.Append(add);
        page.Append(head);

        // Published | Scheduled, the search and the type filter on one row
        var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        tabs.AddCssClass("linked");
        Ui.Say(tabs, l["studio.posts.statusLabel"]);
        _published = Gtk.ToggleButton.NewWithLabel(l["studio.posts.published"]);
        _scheduled = Gtk.ToggleButton.NewWithLabel(l["studio.posts.scheduled"]);
        _scheduled.SetGroup(_published);
        _published.SetActive(true);
        _published.OnToggled += (_, _) => { if (!_syncing && _published.GetActive()) _vm.Tab = PostState.Published; };
        _scheduled.OnToggled += (_, _) => { if (!_syncing && _scheduled.GetActive()) _vm.Tab = PostState.Scheduled; };
        tabs.Append(_published);
        tabs.Append(_scheduled);
        bar.Append(tabs);
        _search.SetPlaceholderText(l["studio.posts.searchPosts"]);
        Ui.Say(_search, l["studio.posts.searchPosts"]);
        _search.SetHexpand(true);
        _search.OnSearchChanged += (_, _) => _vm.Search = _search.GetText();
        bar.Append(_search);
        _filter = Gtk.DropDown.NewFromStrings(Filters.Select(k => k == null ? l["studio.posts.allTypes"] : l["studio.posts.type." + StudioPosts.Key(k.Value)]).ToArray());
        Ui.Named(_filter, l["studio.posts.filterByType"]);
        _filter.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected" && !_syncing) _vm.KindFilter = Filters[(int)_filter.GetSelected()];
        };
        bar.Append(_filter);
        page.Append(bar);

        // A deleted post's Undo, Publish now's result, or why something failed
        _noticeText.SetHexpand(true);
        _notice.Append(_noticeText);
        _undo = Ui.Button(l["studio.posts.undo"], () => _ = _vm.UndoAsync());
        _notice.Append(_undo);
        _notice.Append(Ui.Button(l["studio.posts.dismiss"], () => _vm.DismissNotice(), "flat"));
        _notice.AddCssClass("card");
        _notice.SetVisible(false);
        page.Append(_notice);

        page.Append(_status);
        var failedText = Ui.Label(l["studio.posts.loadFailed"]);
        failedText.AddCssClass("error");
        _failed.Append(failedText);
        var retry = Ui.Button(l["action.retry"], () => _ = _vm.LoadAsync());
        retry.SetHalign(Gtk.Align.Start);
        _failed.Append(retry);
        page.Append(_failed);
        _empty.Append(_emptyText);
        _createFirst = Ui.Button(l["studio.posts.createFirstPost"], () => _vm.New(), "suggested-action");
        _createFirst.SetHalign(Gtk.Align.Center);
        _empty.Append(_createFirst);
        _empty.SetValign(Gtk.Align.Center);
        _empty.SetMarginTop(32);
        page.Append(_empty);
        page.Append(_list);
        _more = Ui.Button(l["studio.posts.loadMore"], () => _ = _vm.LoadAsync(more: true));
        _more.SetHalign(Gtk.Align.Center);
        page.Append(_more);

        _stack.AddNamed(scroll, "list");
        _stack.AddNamed(_composerHost, "composer");

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PostsViewModel.Composer)) ShowComposer();
            else Render(e.PropertyName);
        };
        // The posts load when the page first shows (and again for each channel)
        _stack.OnMap += (_, _) =>
        {
            if (_vm.Items.Count == 0 && !_vm.IsLoading && !_vm.LoadFailed) _ = _vm.LoadAsync();
        };
        Render();
    }

    public Gtk.Widget Root { get; }

    /// <summary>The composer on screen (review scenes).</summary>
    internal ComposerView? Composer => _composerView;

    private void ShowComposer()
    {
        _composerView?.Detach();
        _composerView = null;
        Ui.Clear(_composerHost);
        if (_vm.Composer is { } composer)
        {
            _composerView = new ComposerView(_l, composer, () => _vm.CloseComposer(), _window, _open);
            _composerHost.Append(_composerView.Root);
            _stack.SetVisibleChildName("composer");
        }
        else
        {
            _stack.SetVisibleChildName("list");
            Render();
        }
    }

    private void Render(string? changed = null)
    {
        _syncing = true;
        try
        {
            _published.SetActive(_vm.Tab == PostState.Published);
            _scheduled.SetActive(_vm.Tab == PostState.Scheduled);
            _filter.SetSelected((uint)Array.IndexOf(Filters, _vm.KindFilter));
        }
        finally
        {
            _syncing = false;
        }
        _notice.SetVisible(_vm.NoticeKey != null);
        _noticeText.SetText(_vm.NoticeKey is { } key ? _l[key] : "");
        if (_vm.NoticeIsError) _noticeText.AddCssClass("error");
        else _noticeText.RemoveCssClass("error");
        _undo.SetVisible(_vm.CanUndo);
        _undo.SetSensitive(!_vm.IsUndoing);
        _undo.SetLabel(_vm.IsUndoing ? _l["studio.posts.undoing"] : _l["studio.posts.undo"]);
        Ui.Status(_status, _vm.IsLoading ? _l["state.loading"] : null);
        _failed.SetVisible(_vm.LoadFailed && !_vm.IsLoading);
        _empty.SetVisible(_vm.IsEmpty);
        _emptyText.SetText(_l[_vm.EmptyKey == "studio.posts.noResults" ? "studio.posts.noResultsFound" : "studio.posts.noPostsYet"]);
        _createFirst.SetVisible(!_vm.IsFiltering);
        _more.SetVisible(_vm.HasMore && !_vm.IsLoading);
        _more.SetSensitive(!_vm.IsLoadingMore);
        if (changed is null or nameof(PostsViewModel.Items) or nameof(PostsViewModel.BusyId) or nameof(PostsViewModel.IsLoading))
        {
            Ui.Clear(_list);
            if (!_vm.IsLoading) foreach (var post in _vm.Items) _list.Append(Card(post));
        }
    }

    private Gtk.Widget Card(StudioPost post)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var top = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        var badges = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        badges.SetHexpand(true);
        badges.Append(Badge(_l["studio.posts.type." + StudioPosts.Key(post.Kind)], "post-badge"));
        badges.Append(Badge(_l[post.State == PostState.Scheduled ? "studio.posts.scheduled" : "studio.posts.published"],
            post.State == PostState.Scheduled ? "post-badge-scheduled" : "post-badge-published"));
        if (post.Pinned) badges.Append(Badge(_l["studio.posts.pinned"], "post-badge"));
        top.Append(badges);
        var busy = _vm.BusyId == post.Id;
        if (post.State == PostState.Scheduled && post.ScheduledAt != null)
        {
            var now = Ui.Button(_l["studio.posts.publishNow"], () => _ = _vm.PublishNowAsync(post));
            now.SetSensitive(!busy);
            now.SetValign(Gtk.Align.Center);
            top.Append(now);
        }
        top.Append(Actions(post, busy));
        body.Append(top);

        var text = post.Summary.Trim().Length > 0 ? post.Summary : _l["studio.posts.noContent"];
        var line = Ui.Label(text);
        line.SetLines(2);
        line.SetEllipsize(Pango.EllipsizeMode.End);
        line.SetWrap(true);
        line.SetWrapMode(Pango.WrapMode.WordChar);
        body.Append(line);

        var meta = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        var when = post.State == PostState.Scheduled && post.ScheduledAt is { } at
            ? _l.Format("studio.posts.scheduledFor", _l.DateTime(at))
            : RelativeTime.Ago(_l, post.CreatedAt, _vm.Now());
        meta.Append(Meta("aun-x-office-calendar-symbolic", when, null));
        meta.Append(Meta("aun-view-reveal-symbolic", _l.Compact(post.Views), _l["studio.posts.views"]));
        meta.Append(Meta("aun-emblem-favorite-symbolic", _l.Compact(post.Likes), _l["studio.posts.likes"]));
        meta.Append(Meta("aun-user-available-symbolic", _l.Compact(post.Comments), _l["studio.posts.comments"]));
        body.Append(meta);
        return Ui.Card(body);
    }

    private static Gtk.Label Badge(string text, string css)
    {
        var badge = Ui.Label(text, start: false);
        badge.AddCssClass("post-badge");
        badge.AddCssClass(css);
        badge.SetValign(Gtk.Align.Center);
        return badge;
    }

    private static Gtk.Widget Meta(string icon, string text, string? name)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        box.Append(Gtk.Image.NewFromIconName(icon));
        box.Append(Ui.Label(text, dim: true));
        if (name != null) Ui.Named(box, name + ": " + text);
        return box;
    }

    /// <summary>The post's menu: View, Share (published posts), Edit and Delete (no confirm: Undo follows).</summary>
#if DEMO_HOOKS
    private readonly Dictionary<string, Gtk.MenuButton> _menus = new();
#endif

    private Gtk.Widget Actions(StudioPost post, bool busy)
    {
        var button = Gtk.MenuButton.New();
#if DEMO_HOOKS
        _menus[post.Id] = button;
#endif
        button.SetIconName("aun-view-more-symbolic");
        button.AddCssClass("flat");
        button.SetValign(Gtk.Align.Center);
        button.SetTooltipText(_l["studio.posts.postActions"]);
        Ui.Say(button, _l["studio.posts.postActions"]);
        var menu = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var popover = Gtk.Popover.New();
        popover.SetChild(menu);
        button.SetPopover(popover);
        void Item(string label, Action click, bool enabled = true, string? css = null)
        {
            var b = Gtk.Button.NewWithLabel(label);
            b.AddCssClass("flat");
            if (css != null) b.AddCssClass(css);
            b.SetSensitive(enabled);
            b.OnClicked += (_, _) =>
            {
                popover.Popdown();
                click();
            };
            menu.Append(b);
        }
        if (ShortLinks.Post(post.Id, _shortLinkHost, _l.Language) is { } link) Item(_l["studio.posts.viewPost"], () => _open(link));
        if (StudioShareLinks.Post(post, _shortLinkHost, _l.Language) is { } share)
        {
            Item(_l["studio.share"], () =>
            {
                Ui.Copy(share);
                _vm.LinkCopied();
            });
        }
        Item(_l["studio.posts.editPost"], () => _vm.Edit(post));
        Item(busy ? _l["studio.posts.deleting"] : _l["studio.posts.deletePost"], () => _ = _vm.DeleteAsync(post), !busy, "destructive-action");
        return button;
    }

#if DEMO_HOOKS
    /// <summary>Review scenes: posts, posts-scheduled, posts-new, posts-poll, posts-image, posts-edit, posts-locked, posts-deleted, posts-share.</summary>
    public async Task<bool> RunSceneAsync(string scene)
    {
        await _vm.LoadAsync();
        switch (scene)
        {
            case "posts-scheduled":
                _vm.Tab = PostState.Scheduled;
                await Until(() => !_vm.IsLoading && _vm.Items.Count > 0);
                return _vm.Items.All(p => p.State == PostState.Scheduled) && _vm.Items.Count > 0;
            case "posts-share":
            {
                // The first published post's menu, open on Share (View, Share, Edit, Delete).
                if (_vm.Items.FirstOrDefault(p => p.State == PostState.Published) is not { } first) return false;
                await Until(() => _menus.ContainsKey(first.Id));
                if (!_menus.TryGetValue(first.Id, out var menu)) return false;
                menu.Popup();
                return true;
            }
            case "posts-deleted":
                if (_vm.Items.ElementAtOrDefault(1) is not { } second) return false;
                await _vm.DeleteAsync(second);
                return _vm.CanUndo;
            case "posts-sources":
            {
                // Find a source on a text draft: the passages found, the first with its context.
                if (_vm.New() is not { } c) return false;
                c.Kind = PostKind.Text;
                c.Text = _l.Language == "ar" ? "الصبر عند المصيبة" : "Patience in hardship";
                _composerView?.Refresh();
                return _composerView != null && await _composerView.OpenSourcesAsync();
            }
            case "posts-new":
                return _vm.New() is { Kind: null };
            case "posts-poll":
            {
                if (_vm.New() is not { } c) return false;
                c.Kind = PostKind.Poll;
                c.PollQuestion = _l.Language == "ar" ? "ما موضوع الحلقة القادمة؟" : "Which topic should the next halaqa cover?";
                c.PollOptions[0].Text = _l.Language == "ar" ? "آداب طلب العلم" : "Etiquette of seeking knowledge";
                c.PollOptions[1].Text = _l.Language == "ar" ? "سيرة الصحابة" : "Lives of the Companions";
                c.AddPollOption();
                _composerView?.Refresh();
                return c.PollOptions.Count == 3;
            }
            case "posts-image":
            {
                if (_vm.New() is not { } c) return false;
                c.Kind = PostKind.Image;
                var logo = AlUmmahNow.Studio.Demo.DemoStudioServices.LogoBytes();
                c.AddImages(new[] { new PostFile("masjid-1.png", "image/png", logo), new PostFile("masjid-2.png", "image/png", logo) });
                c.Images[0].Caption = _l.Language == "ar" ? "ليلة الأمس في المسجد" : "Last night at the masjid";
                _composerView?.Refresh();
                return c.Images.Count == 2;
            }
            case "posts-edit":
            {
                if (_vm.Items.FirstOrDefault(p => p.Kind == PostKind.Article) is not { } article) return false;
                return _vm.Edit(article) is { IsContentLocked: false };
            }
            case "posts-locked":
            {
                if (_vm.Items.FirstOrDefault(p => p.Kind == PostKind.Poll) is not { } poll) return false;
                return _vm.Edit(poll) is { IsContentLocked: true };
            }
            default:
                return _vm.Items.Count > 0;
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
    }
#endif

    /// <summary>New post or a post's Edit page (web PostForm).</summary>
    internal sealed class ComposerView
    {
        private readonly Localizer _l;
        private readonly PostComposerViewModel _vm;
        private readonly Gtk.Window _window;
        private readonly Action<string> _open;
        private readonly Gtk.Box _typeSection = Ui.Card(12);
        private readonly Gtk.FlowBox _types = Gtk.FlowBox.New();
        private readonly Gtk.Label _typeError = Ui.Label("");
        private readonly Gtk.Box _content = Ui.Card(12);
        private readonly Gtk.Box _settings = Ui.Card(12);
        private readonly Gtk.Label _error = Ui.Label("");
        private readonly Gtk.Button _primary;
        private readonly Gtk.Button _publishNow;
        private readonly Gtk.Box _scheduleBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        private readonly Gtk.Label _scheduleProblem = Ui.Label("");
        private readonly Dictionary<PostKind, Gtk.ToggleButton> _typeButtons = new();
        private readonly Dictionary<string, Gdk.Texture> _textures = new();
        private bool _syncing;

        // Per-kind status lines, updated without rebuilding the form
        private Gtk.Label? _imagesProblem;
        private Gtk.Label? _gifProblem;
        private Gtk.Label? _remaining;
        private Gtk.Label? _linkState;
        private Gtk.Button? _linkFetch;
        private Gtk.Label? _slotProblem;

        public ComposerView(Localizer l, PostComposerViewModel vm, Action back, Gtk.Window window, Action<string> open)
        {
            _l = l;
            _vm = vm;
            _window = window;
            _open = open;
            var scroll = Gtk.ScrolledWindow.New();
            scroll.SetVexpand(true);
            var page = Ui.Page(14);
            scroll.SetChild(page);
            Root = scroll;

            var backButton = Ui.Button(l["studio.posts.back"], back, "flat");
            backButton.SetHalign(Gtk.Align.Start);
            page.Append(backButton);

            var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var heading = Ui.Label(l[vm.IsEditing ? "studio.posts.editHeading" : "studio.posts.newPost"]);
            heading.AddCssClass("title-2");
            heading.SetHexpand(true);
            head.Append(heading);
            _publishNow = Ui.Button(l["studio.posts.publishNow"], () => _ = _vm.SaveAsync(publishNow: true));
            _publishNow.SetVisible(vm.IsScheduledPost);
            head.Append(_publishNow);
            _primary = Ui.Button("", () => _ = _vm.IsEditing ? _vm.SaveAsync() : _vm.PublishAsync(), "suggested-action");
            head.Append(_primary);
            page.Append(head);
            _error.AddCssClass("error");
            page.Append(_error);

            var columns = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
            var main = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
            main.SetHexpand(true);
            columns.Append(main);
            _settings.SetSizeRequest(300, -1);
            _settings.SetValign(Gtk.Align.Start);
            columns.Append(_settings);
            page.Append(columns);

            if (!vm.IsEditing)
            {
                _typeSection.Append(Ui.Heading(l["studio.postForm.typeHeading"]));
                _types.SetSelectionMode(Gtk.SelectionMode.None);
                _types.SetMaxChildrenPerLine(3);
                _types.SetMinChildrenPerLine(2);
                _types.SetColumnSpacing(8);
                _types.SetRowSpacing(8);
                _types.SetHomogeneous(true);
                Ui.Say(_types, l["studio.posts.postType"]);
                Gtk.ToggleButton? group = null;
                foreach (var kind in PostComposerViewModel.NewKinds)
                {
                    var tile = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                    var name = Ui.Label(l["studio.posts.kind." + StudioPosts.Key(kind)]);
                    name.AddCssClass("heading");
                    tile.Append(name);
                    var help = Ui.Label(l["studio.posts.kindHelp." + StudioPosts.Key(kind)], dim: true);
                    help.SetWrap(true);
                    tile.Append(help);
                    var button = Gtk.ToggleButton.New();
                    button.SetChild(tile);
                    button.AddCssClass("post-type");
                    if (group != null) button.SetGroup(group);
                    group ??= button;
                    var k = kind;
                    button.OnToggled += (_, _) => { if (!_syncing && button.GetActive()) _vm.Kind = k; };
                    _typeButtons[kind] = button;
                    _types.Append(button);
                }
                _typeSection.Append(_types);
                _typeError.AddCssClass("error");
                _typeSection.Append(_typeError);
                main.Append(_typeSection);
            }
            main.Append(_content);
            BuildSettings();

            _vm.PropertyChanged += OnChanged;
            _vm.Images.CollectionChanged += OnCollection;
            _vm.PollOptions.CollectionChanged += OnCollection;
            _vm.QuizOptions.CollectionChanged += OnCollection;
            _vm.Cards.CollectionChanged += OnCollection;
            Refresh();
        }

        public Gtk.Widget Root { get; }

        public void Detach()
        {
            _vm.PropertyChanged -= OnChanged;
            _vm.Images.CollectionChanged -= OnCollection;
            _vm.PollOptions.CollectionChanged -= OnCollection;
            _vm.QuizOptions.CollectionChanged -= OnCollection;
            _vm.Cards.CollectionChanged -= OnCollection;
        }

        private void OnCollection(object? sender, NotifyCollectionChangedEventArgs e) => BuildContent();

        // Fields whose change redraws the content's form (the rest only update their status lines)
        private static readonly HashSet<string> Rebuild = new()
        {
            nameof(PostComposerViewModel.Kind), nameof(PostComposerViewModel.Gif), nameof(PostComposerViewModel.ArticleCover),
            nameof(PostComposerViewModel.LinkImage), nameof(PostComposerViewModel.UploadingSlot), nameof(PostComposerViewModel.CorrectOptionId),
        };

        private void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is { } name && Rebuild.Contains(name)) BuildContent();
            // A preview filled the empty fields: show what it wrote in place, so typing never loses its field.
            else if (e.PropertyName == nameof(PostComposerViewModel.LinkPreview) && _vm.LinkPreview == LinkPreviewState.Done) ShowLinkFields();
            Status();
        }

        /// <summary>Draws everything again from the view model (scenes set it directly).</summary>
        public void Refresh()
        {
            BuildContent();
            Status();
        }

        private void Status()
        {
            _syncing = true;
            try
            {
                foreach (var (kind, button) in _typeButtons) button.SetActive(_vm.Kind == kind);
            }
            finally
            {
                _syncing = false;
            }
            // Source search answering later only shows the button: the fields being typed in stay
            _findSource?.SetVisible(_vm.SourcesEnabled);
            _primary.SetLabel(_vm.IsBusy && !_vm.IsEditing ? _l["studio.posts.uploading"] : _l[_vm.PrimaryKey]);
            _primary.SetSensitive(!_vm.IsBusy);
            _publishNow.SetSensitive(!_vm.IsBusy);
            var problem = _vm.Problem?.Text(_l);
            Ui.Status(_typeError, _vm.Kind == null ? problem : null);
            Ui.Status(_error, _vm.Kind != null || _vm.IsEditing ? problem : null);
            _scheduleBox.SetVisible(_vm.Later);
            Ui.Status(_scheduleProblem, _vm.ScheduleProblem?.Text(_l));
            if (_imagesProblem != null) Ui.Status(_imagesProblem, _vm.ImagesProblem?.Text(_l));
            if (_gifProblem != null) Ui.Status(_gifProblem, _vm.GifProblem?.Text(_l));
            if (_remaining != null) _remaining.SetText(_l.Plural("studio.posts.remaining", StudioPosts.MaxText - _vm.Text.Length));
            if (_linkState != null)
            {
                Ui.Status(_linkState, _vm.LinkPreview switch
                {
                    LinkPreviewState.Loading => _l["studio.posts.linkFetching"],
                    LinkPreviewState.Done => _l["studio.posts.linkFetched"],
                    LinkPreviewState.Failed => _l["studio.posts.linkFetchFailed"],
                    _ => null,
                });
            }
            _linkFetch?.SetSensitive(_vm.CanFetchPreview);
            if (_slotProblem != null) Ui.Status(_slotProblem, _vm.SlotProblem?.Text(_l));
        }

        private void BuildSettings()
        {
            _settings.Append(Ui.Heading(_l["studio.postForm.settings"]));
            if (_vm.ShowsSchedule)
            {
                var timing = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
                timing.Append(Ui.Label(_l["studio.posts.publishTiming"]));
                if (!_vm.IsEditing)
                {
                    var now = Gtk.CheckButton.NewWithLabel(_l["studio.posts.publishNowOption"]);
                    var later = Gtk.CheckButton.NewWithLabel(_l["studio.posts.scheduleOption"]);
                    later.SetGroup(now);
                    now.SetActive(!_vm.Later);
                    later.SetActive(_vm.Later);
                    now.OnToggled += (_, _) => { if (now.GetActive()) _vm.Later = false; };
                    later.OnToggled += (_, _) => { if (later.GetActive()) _vm.Later = true; };
                    timing.Append(now);
                    timing.Append(Ui.Label(_l["studio.posts.publishNowHelp"], dim: true));
                    timing.Append(later);
                    timing.Append(Ui.Label(_l["studio.posts.scheduleHelp"], dim: true));
                }
                var pick = new SchedulePick(_l, _vm.ScheduleAt, _vm.Now, lead: StudioPosts.ScheduleLead, tooSoonKey: "studio.posts.scheduleTooSoon");
                var picker = new SchedulePicker(_l, pick, () => _vm.ScheduleAt = pick.Value);
                _scheduleBox.Append(picker.Root);
                _scheduleProblem.AddCssClass("error");
                _scheduleBox.Append(_scheduleProblem);
                timing.Append(_scheduleBox);
                _settings.Append(timing);
            }

            if (!_vm.IsCmsArticle)
            {
                var language = Gtk.DropDown.NewFromStrings(new[] { _l["studio.posts.english"], _l["studio.posts.arabic"] });
                language.SetSelected(_vm.Locale == "ar" ? 1u : 0u);
                language.OnNotify += (_, e) =>
                {
                    if (e.Pspec.GetName() == "selected") _vm.Locale = language.GetSelected() == 1 ? "ar" : "en";
                };
                _settings.Append(Ui.LabelledAbove(_l["studio.posts.postLanguage"], language));
                _settings.Append(Ui.Label(_l["studio.posts.postLanguageHint"], dim: true));
            }

            var audiences = new[] { PostAudience.Public, PostAudience.Subscribers, PostAudience.Members };
            var visibility = Gtk.DropDown.NewFromStrings(audiences.Select(a => _l["studio.postForm." + StudioPosts.Key(a)]).ToArray());
            visibility.SetSelected((uint)Array.IndexOf(audiences, _vm.Audience));
            visibility.OnNotify += (_, e) =>
            {
                if (e.Pspec.GetName() == "selected") _vm.Audience = audiences[(int)visibility.GetSelected()];
            };
            _settings.Append(Ui.LabelledAbove(_l["studio.postForm.visibility"], visibility));

            var comments = Gtk.Switch.New();
            comments.SetActive(_vm.CommentsEnabled);
            comments.OnNotify += (_, e) =>
            {
                if (e.Pspec.GetName() == "active") _vm.CommentsEnabled = comments.GetActive();
            };
            _settings.Append(UpdateViews.SwitchRow(comments, _l["studio.postForm.allowComments"]));
        }

        private bool Rtl => _vm.Locale == "ar";

        private void BuildContent()
        {
            Ui.Clear(_content);
            _imagesProblem = _gifProblem = _remaining = _linkState = _slotProblem = null;
            _linkFetch = null;
            _findSource = null;
            _linkFields.Clear();
            if (_vm.IsContentLocked)
            {
                if (_vm.IsCmsArticle)
                {
                    _content.Append(Ui.Label(_l["studio.posts.articleManagedInCms"], dim: true));
                    return;
                }
                _content.Append(Ui.Label(_l["studio.posts.lockedFields"], dim: true));
                _content.Append(Ui.LabelledAbove(_l["studio.posts.text"], Area(_vm.Caption, v => _vm.Caption = v, StudioPosts.MaxText, 96)));
                return;
            }
            if (_vm.Kind is not { } kind)
            {
                _content.SetVisible(false);
                return;
            }
            _content.SetVisible(true);
            _content.Append(Ui.Heading(_l["studio.postForm.contentHeading"]));
            switch (kind)
            {
                case PostKind.Text:
                    var textArea = Area(_vm.Text, v => _vm.Text = v, StudioPosts.MaxText, 240, _l["studio.postForm.contentPlaceholder"]);
                    FindSources(PostSourceField.Text, textArea);
                    _content.Append(Ui.LabelledAbove(_l["studio.postForm.content"], textArea));
                    _remaining = Ui.Label("", dim: true);
                    _content.Append(_remaining);
                    break;
                case PostKind.Image:
                    ImageForm();
                    break;
                case PostKind.Poll:
                    ChoicesForm(poll: true);
                    break;
                case PostKind.Quiz:
                    ChoicesForm(poll: false);
                    break;
                case PostKind.Video:
                    var id = Field(_vm.VideoId, v => _vm.VideoId = v, 64, _l["studio.postForm.videoIdPlaceholder"]);
                    _content.Append(Ui.LabelledAbove(_l["studio.postForm.videoId"], id));
                    _content.Append(Ui.Label(_l["studio.postForm.videoIdHelp"], dim: true));
                    _content.Append(Ui.LabelledAbove(_l["studio.postForm.comment"], Area(_vm.VideoComment, v => _vm.VideoComment = v, StudioPosts.MaxText, 96, _l["studio.postForm.commentPlaceholder"])));
                    break;
                case PostKind.Gif:
                    GifForm();
                    break;
                case PostKind.Article:
                    _content.Append(Ui.LabelledAbove(_l["studio.posts.title"] + " *", Field(_vm.ArticleTitle, v => _vm.ArticleTitle = v, PostComposerViewModel.MaxTitle)));
                    _content.Append(Ui.LabelledAbove(_l["studio.posts.excerpt"], Area(_vm.ArticleExcerpt, v => _vm.ArticleExcerpt = v, PostComposerViewModel.MaxExcerpt, 64)));
                    SlotField(PostImageSlot.ArticleCover, _l["studio.posts.cover"], _vm.ArticleCover);
                    _content.Append(Ui.Label(_l["studio.posts.articleBody"] + " *"));
                    _content.Append(Ui.Label(_l["studio.posts.articleBodyHint"], dim: true));
                    var bodyArea = Area(_vm.ArticleBody, v => _vm.ArticleBody = v, PostComposerViewModel.MaxArticleBody, 320);
                    bodyArea.AddCssClass("monospace");
                    FindSources(PostSourceField.ArticleBody, bodyArea);
                    _content.Append(bodyArea);
                    break;
                case PostKind.Link:
                    LinkForm();
                    break;
                case PostKind.Cards:
                    CardsForm();
                    break;
            }
        }

        // The link form's fields, brought up to the view model's text once a preview filled them
        private readonly List<Action> _linkFields = new();

        private void ShowLinkFields()
        {
            foreach (var show in _linkFields) show();
        }

        private Gtk.Entry Field(string value, Action<string> set, int max, string? placeholder = null, bool? rtl = null)
        {
            var entry = Gtk.Entry.New();
            entry.SetText(value);
            entry.SetMaxLength(max);
            if (placeholder != null) entry.SetPlaceholderText(placeholder);
            if (rtl ?? Rtl) Ui.SetTextDirection(entry, rtl: true);
            entry.OnChanged += (_, _) => set(entry.GetText());
            return entry;
        }

        private Gtk.Button? _findSource;

        /// <summary>Find a source (shown while source search is on): the selected text, else the draft, is the topic.</summary>
        private void FindSources(PostSourceField field, Gtk.TextView area)
        {
            var button = Ui.Button(_l["studio.sources.find"], () =>
            {
                var buffer = area.GetBuffer();
                var selected = buffer.GetSelectionBounds(out var start, out var end) ? buffer.GetText(start, end, false) : "";
                if (_vm.FindSources(field, selected) is not { } picker) return;
                picker.Inserted += (_, _) => BuildContent();
                new SourcesDialog(_l, picker, _open).Present(_window);
            });
            button.SetHalign(Gtk.Align.Start);
            button.SetName("PostFindSource");
            button.SetVisible(_vm.SourcesEnabled);
            _findSource = button;
            _content.Append(button);
        }

#if DEMO_HOOKS
        /// <summary>Review scene posts-sources: Find a source opened on the draft and searched.</summary>
        internal async Task<bool> OpenSourcesAsync()
        {
            for (var i = 0; i < 200 && !_vm.SourcesEnabled; i++) await Task.Delay(25);
            if (_vm.FindSources(PostSourceField.Text) is not { } picker) return false;
            picker.Inserted += (_, _) => BuildContent();
            new SourcesDialog(_l, picker, _open).Present(_window);
            await picker.SearchAsync();
            if (picker.Results.FirstOrDefault() is { } first) await picker.ToggleContextAsync(first);
            return picker.Results.Count > 0;
        }
#endif

        private Gtk.TextView Area(string value, Action<string> set, int max, int height, string? placeholder = null)
        {
            var view = Gtk.TextView.New();
            view.SetWrapMode(Gtk.WrapMode.WordChar);
            view.SetAcceptsTab(false);
            view.SetSizeRequest(-1, height);
            view.AddCssClass("card");
            view.SetLeftMargin(8);
            view.SetRightMargin(8);
            view.SetTopMargin(6);
            view.SetBottomMargin(6);
            if (Rtl) Ui.SetTextDirection(view, rtl: true);
            if (placeholder != null) view.SetTooltipText(placeholder);
            var buffer = view.GetBuffer();
            buffer.SetText(value, -1);
            buffer.OnChanged += (b, _) =>
            {
                b.GetBounds(out var start, out var end);
                var text = b.GetText(start, end, false);
                if (text.Length > max)
                {
                    b.SetText(text.Substring(0, max), -1);
                    return;
                }
                set(text);
            };
            return view;
        }

        private Gtk.Widget Picture(byte[]? data, string? url, int width, int height)
        {
            if (data == null) return Ui.Thumbnail(url, width, height);
            var key = data.Length + ":" + data.GetHashCode();
            if (!_textures.TryGetValue(key, out var texture))
            {
                try
                {
                    texture = _textures[key] = Gdk.Texture.NewFromBytes(GLib.Bytes.New(data));
                }
                catch (GLib.GException)
                {
                    return Ui.Thumbnail(null, width, height);
                }
            }
            var picture = Gtk.Picture.NewForPaintable(texture);
            picture.SetContentFit(Gtk.ContentFit.Cover);
            picture.SetSizeRequest(width, height);
            picture.SetCanShrink(true);
            return picture;
        }

        private void ImageForm()
        {
            var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var label = Ui.Label(_l["studio.postForm.images"] + " " + _l.Format("studio.posts.count", _vm.Images.Count, StudioPosts.MaxImages));
            label.SetHexpand(true);
            head.Append(label);
            if (_vm.Images.Count < StudioPosts.MaxImages) head.Append(Ui.Button(_l["studio.postForm.uploadImages"], () => _ = PickAsync(multiple: true, files => _vm.AddImages(files))));
            _content.Append(head);
            _imagesProblem = Ui.Label("");
            _imagesProblem.AddCssClass("error");
            _content.Append(_imagesProblem);
            if (_vm.Images.Count == 0)
            {
                var empty = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
                empty.AddCssClass("card");
                empty.SetMarginTop(4);
                var none = Ui.Label(_l["studio.postForm.noImages"], dim: true, start: false);
                none.SetMarginTop(24);
                empty.Append(none);
                var hint = Ui.Label(_l.Format("studio.posts.imageUploadHint", _l.Bytes(StudioPosts.MaxImageBytes)), dim: true, start: false);
                hint.SetMarginBottom(24);
                empty.Append(hint);
                _content.Append(empty);
                return;
            }
            var grid = Gtk.FlowBox.New();
            grid.SetSelectionMode(Gtk.SelectionMode.None);
            grid.SetMaxChildrenPerLine(2);
            grid.SetMinChildrenPerLine(1);
            grid.SetColumnSpacing(10);
            grid.SetRowSpacing(10);
            foreach (var (image, i) in _vm.Images.Select((x, i) => (x, i)))
            {
                var card = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
                var frame = Gtk.Overlay.New();
                frame.SetChild(Picture(image.File.Data, null, 260, 160));
                var remove = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
                remove.AddCssClass("osd");
                remove.AddCssClass("circular");
                remove.SetHalign(Gtk.Align.End);
                remove.SetValign(Gtk.Align.Start);
                remove.SetMarginTop(6);
                remove.SetMarginEnd(6);
                Ui.Named(remove, _l["studio.posts.removeImage"] + ": " + image.File.Name);
                remove.OnClicked += (_, _) => _vm.RemoveImage(image);
                frame.AddOverlay(remove);
                card.Append(frame);
                var caption = Field(image.Caption, v => image.Caption = v, ImageDraft.MaxCaption, _l["studio.postForm.captionPlaceholder"], _l.IsRtl);
                card.Append(Ui.LabelledAbove(_l["studio.postForm.caption"], caption));
                var count = Ui.Label(_l.Format("studio.posts.count", image.Caption.Length, ImageDraft.MaxCaption), dim: true);
                caption.OnChanged += (_, _) => count.SetText(_l.Format("studio.posts.count", caption.GetText().Length, ImageDraft.MaxCaption));
                card.Append(count);
                grid.Append(Ui.Card(card));
            }
            _content.Append(grid);
        }

        private void GifForm()
        {
            _content.Append(Ui.Label(_l["studio.postForm.gif"]));
            if (_vm.Gif is { } gif)
            {
                var frame = Gtk.Overlay.New();
                frame.SetChild(Picture(gif.Data, null, 320, 200));
                var remove = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
                remove.AddCssClass("osd");
                remove.AddCssClass("circular");
                remove.SetHalign(Gtk.Align.End);
                remove.SetValign(Gtk.Align.Start);
                remove.SetMarginTop(6);
                remove.SetMarginEnd(6);
                Ui.Named(remove, _l["studio.posts.removeImage"]);
                remove.OnClicked += (_, _) => _vm.RemoveGif();
                frame.AddOverlay(remove);
                frame.SetHalign(Gtk.Align.Start);
                _content.Append(frame);
            }
            else
            {
                var upload = Ui.Button(_l["studio.postForm.uploadGif"], () => _ = PickAsync(multiple: false, files => { if (files.FirstOrDefault() is { } f) _vm.SetGif(f); }, gif: true));
                upload.SetHalign(Gtk.Align.Start);
                _content.Append(upload);
            }
            _gifProblem = Ui.Label("");
            _gifProblem.AddCssClass("error");
            _content.Append(_gifProblem);
        }

        private void ChoicesForm(bool poll)
        {
            var question = poll ? _vm.PollQuestion : _vm.QuizQuestion;
            _content.Append(Ui.LabelledAbove(_l["studio.postForm.question"], Field(question, v => { if (poll) _vm.PollQuestion = v; else _vm.QuizQuestion = v; }, 500,
                _l[poll ? "studio.postForm.pollPlaceholder" : "studio.postForm.quizPlaceholder"], _l.IsRtl)));
            var options = poll ? _vm.PollOptions : _vm.QuizOptions;
            var max = poll ? StudioPosts.MaxPollOptions : StudioPosts.MaxQuizOptions;
            var chars = poll ? StudioPosts.MaxPollOptionChars : StudioPosts.MaxQuizOptionChars;
            _content.Append(Ui.Label(_l["studio.postForm.options"] + " " + _l.Format("studio.posts.count", options.Count, max)));
            Gtk.CheckButton? group = null;
            foreach (var (option, i) in options.Select((o, i) => (o, i)))
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                if (!poll)
                {
                    var correct = Gtk.CheckButton.New();
                    if (group != null) correct.SetGroup(group);
                    group ??= correct;
                    correct.SetActive(_vm.CorrectOptionId == option.Id);
                    correct.SetValign(Gtk.Align.Center);
                    Ui.Named(correct, _l["studio.postForm.correct"] + " " + _l.Format("studio.postForm.option", i + 1));
                    var id = option.Id;
                    correct.OnToggled += (_, _) => { if (correct.GetActive() && _vm.CorrectOptionId != id) _vm.CorrectOptionId = id; };
                    row.Append(correct);
                }
                var column = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                column.SetHexpand(true);
                var entry = Field(option.Text, v => option.Text = v, chars, _l.Format("studio.postForm.option", i + 1), _l.IsRtl);
                column.Append(entry);
                var count = Ui.Label(_l.Format("studio.posts.count", option.Text.Length, chars), dim: true);
                entry.OnChanged += (_, _) => count.SetText(_l.Format("studio.posts.count", entry.GetText().Length, chars));
                column.Append(count);
                row.Append(column);
                if (options.Count > 2)
                {
                    var remove = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
                    remove.AddCssClass("flat");
                    remove.SetValign(Gtk.Align.Start);
                    Ui.Named(remove, _l["studio.postForm.removeOption"] + ": " + _l.Format("studio.postForm.option", i + 1));
                    remove.OnClicked += (_, _) => { if (poll) _vm.RemovePollOption(option); else _vm.RemoveQuizOption(option); };
                    row.Append(remove);
                }
                _content.Append(Ui.Card(row));
            }
            if (options.Count < max)
            {
                var add = Ui.Button(_l["studio.postForm.addOption"], () => { if (poll) _vm.AddPollOption(); else _vm.AddQuizOption(); });
                add.SetHalign(Gtk.Align.Start);
                _content.Append(add);
            }
            if (poll)
            {
                var days = PostComposerViewModel.PollDurations;
                var duration = Gtk.DropDown.NewFromStrings(PostComposerViewModel.PollDurationKeys.Select(k => _l[k]).ToArray());
                duration.SetSelected((uint)Math.Max(0, days.ToList().IndexOf(_vm.PollDays)));
                duration.OnNotify += (_, e) => { if (e.Pspec.GetName() == "selected") _vm.PollDays = days[(int)duration.GetSelected()]; };
                duration.SetHalign(Gtk.Align.Start);
                _content.Append(Ui.LabelledAbove(_l["studio.postForm.pollDuration"], duration));
            }
            else
            {
                _content.Append(Ui.LabelledAbove(_l["studio.postForm.explanation"], Area(_vm.Explanation, v => _vm.Explanation = v, StudioPosts.MaxExplanation, 80, _l["studio.postForm.explanationPlaceholder"])));
            }
        }

        private void LinkForm()
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var url = Field(_vm.LinkUrl, v => _vm.LinkUrl = v, PostComposerViewModel.MaxUrl, "https://", rtl: false);
            url.SetHexpand(true);
            url.SetInputPurpose(Gtk.InputPurpose.Url);
            Ui.SetTextDirection(url, rtl: false);
            // Leaving the address field reads the page once
            var focus = Gtk.EventControllerFocus.New();
            focus.OnLeave += (_, _) => _ = _vm.FetchPreviewAsync(force: false);
            url.AddController(focus);
            row.Append(url);
            _linkFetch = Ui.Button(_l["studio.posts.linkFetch"], () => _ = _vm.FetchPreviewAsync(force: true));
            row.Append(_linkFetch);
            _content.Append(Ui.LabelledAbove(_l["studio.posts.linkUrl"] + " *", row));
            _linkState = Ui.Label("", dim: true);
            _content.Append(_linkState);
            _content.Append(Ui.LabelledAbove(_l["studio.posts.linkComment"], Area(_vm.LinkComment, v => _vm.LinkComment = v, StudioPosts.MaxText, 80)));
            var title = Field(_vm.LinkTitle, v => _vm.LinkTitle = v, PostComposerViewModel.MaxLinkTitle);
            var site = Field(_vm.LinkSiteName, v => _vm.LinkSiteName = v, PostComposerViewModel.MaxLinkSiteName);
            var description = Area(_vm.LinkDescription, v => _vm.LinkDescription = v, PostComposerViewModel.MaxLinkDescription, 64);
            _linkFields.Add(() => { if (title.GetText() != _vm.LinkTitle) title.SetText(_vm.LinkTitle); });
            _linkFields.Add(() => { if (site.GetText() != _vm.LinkSiteName) site.SetText(_vm.LinkSiteName); });
            _linkFields.Add(() =>
            {
                var buffer = description.GetBuffer();
                buffer.GetBounds(out var start, out var end);
                if (buffer.GetText(start, end, false) != _vm.LinkDescription) buffer.SetText(_vm.LinkDescription, -1);
            });
            _content.Append(Ui.LabelledAbove(_l["studio.posts.linkTitle"], title));
            _content.Append(Ui.LabelledAbove(_l["studio.posts.linkSiteName"], site));
            _content.Append(Ui.LabelledAbove(_l["studio.posts.linkDescription"], description));
            SlotField(PostImageSlot.LinkImage, _l["studio.posts.cover"], _vm.LinkImage);
        }

        /// <summary>One image of the post (an article's cover, a link's image): upload, preview, alt text and remove.</summary>
        private void SlotField(PostImageSlot slot, string label, PostMedia? value)
        {
            var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            box.Append(Ui.Label(label));
            if (value != null)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                row.Append(Ui.Thumbnail(value.Url, 160, 90));
                var remove = Ui.Button(_l["studio.posts.removeImage"], () => _vm.RemoveSlotImage(slot));
                remove.SetValign(Gtk.Align.Center);
                row.Append(remove);
                box.Append(row);
            }
            var uploading = _vm.UploadingSlot == slot;
            var upload = Ui.Button(uploading ? _l["studio.posts.uploading"] : _l["studio.posts.uploadImage"],
                () => _ = PickAsync(multiple: false, files => { if (files.FirstOrDefault() is { } f) _ = _vm.SetSlotImageAsync(slot, f); }));
            upload.SetSensitive(!uploading);
            upload.SetHalign(Gtk.Align.Start);
            box.Append(upload);
            if (value != null)
            {
                box.Append(Ui.LabelledAbove(_l["studio.posts.cardAlt"], Field(value.Alt ?? "", v => _vm.SetSlotAlt(slot, v), PostComposerViewModel.MaxAlt, rtl: _l.IsRtl)));
            }
            if (_vm.SlotProblemOf == slot)
            {
                _slotProblem = Ui.Label("");
                _slotProblem.AddCssClass("error");
                box.Append(_slotProblem);
            }
            _content.Append(box);
        }

        private void CardsForm()
        {
            _content.Append(Ui.LabelledAbove(_l["studio.posts.title"] + " *", Field(_vm.CardsTitle, v => _vm.CardsTitle = v, PostComposerViewModel.MaxTitle)));
            _content.Append(Ui.Label(_l.Format("studio.posts.cardsLimit", PostComposerViewModel.MaxSlides), dim: true));
            var positions = CardDraft.Positions;
            foreach (var (card, i) in _vm.Cards.Select((c, i) => (c, i)))
            {
                var name = _l.Format("studio.posts.cardNumber", i + 1);
                var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
                var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
                var title = Ui.Label(name);
                title.AddCssClass("heading");
                title.SetHexpand(true);
                head.Append(title);
                head.Append(Icon("aun-go-up-symbolic", _l["studio.posts.moveCardUp"] + ": " + name, () => _vm.MoveCard(card, -1), i > 0));
                head.Append(Icon("aun-go-down-symbolic", _l["studio.posts.moveCardDown"] + ": " + name, () => _vm.MoveCard(card, 1), i < _vm.Cards.Count - 1));
                head.Append(Icon("aun-user-trash-symbolic", _l["studio.posts.removeCard"] + ": " + name, () => _vm.RemoveCard(card), _vm.Cards.Count > 1));
                box.Append(head);
                box.Append(Ui.Label(_l["studio.posts.cardImage"] + " *"));
                if (card.Image is { } image)
                {
                    box.Append(Ui.Thumbnail(image.Url, 160, 160));
                    box.Append(Ui.LabelledAbove(_l["studio.posts.cardAlt"] + " *", Field(image.Alt ?? "", v => image.Alt = v.Length == 0 ? null : v, PostComposerViewModel.MaxAlt, rtl: _l.IsRtl)));
                }
                var upload = Ui.Button(card.IsUploading ? _l["studio.posts.uploading"] : _l["studio.posts.uploadImage"],
                    () => _ = PickAsync(multiple: false, async files => { if (files.FirstOrDefault() is { } f) { await _vm.SetCardImageAsync(card, f); BuildContent(); } }));
                upload.SetHalign(Gtk.Align.Start);
                upload.SetSensitive(!card.IsUploading);
                box.Append(upload);
                if (card.Problem is { } problem)
                {
                    var error = Ui.Label(problem.Text(_l));
                    error.AddCssClass("error");
                    box.Append(error);
                }
                box.Append(Ui.LabelledAbove(_l["studio.posts.cardHeading"], Field(card.Heading, v => card.Heading = v, PostComposerViewModel.MaxSlideHeading)));
                box.Append(Ui.LabelledAbove(_l["studio.posts.cardText"], Area(card.Body, v => card.Body = v, PostComposerViewModel.MaxSlideBody, 64)));
                var where = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                Gtk.CheckButton? group = null;
                foreach (var position in positions)
                {
                    var radio = Gtk.CheckButton.NewWithLabel(_l["studio.posts.position" + char.ToUpperInvariant(position[0]) + position.Substring(1)]);
                    if (group != null) radio.SetGroup(group);
                    group ??= radio;
                    radio.SetActive(card.Position == position);
                    var p = position;
                    radio.OnToggled += (_, _) => { if (radio.GetActive()) card.Position = p; };
                    where.Append(radio);
                }
                box.Append(Ui.LabelledAbove(_l["studio.posts.cardPosition"], where));
                _content.Append(Ui.Card(box));
            }
            var add = Ui.Button(_l["studio.posts.addCard"], () => _vm.AddCard());
            add.SetSensitive(_vm.CanAddCard);
            add.SetHalign(Gtk.Align.Start);
            _content.Append(add);
        }

        private static Gtk.Button Icon(string icon, string name, Action click, bool enabled)
        {
            var b = Gtk.Button.NewFromIconName(icon);
            b.AddCssClass("flat");
            b.SetTooltipText(name);
            Ui.Say(b, name);
            b.SetSensitive(enabled);
            b.OnClicked += (_, _) => click();
            return b;
        }

        private async Task PickAsync(bool multiple, Action<IReadOnlyList<PostFile>> picked, bool gif = false) =>
            await PickAsync(multiple, files =>
            {
                picked(files);
                return Task.CompletedTask;
            }, gif);

        /// <summary>The system's file dialog for images (one, or several for an image post).</summary>
        private async Task PickAsync(bool multiple, Func<IReadOnlyList<PostFile>, Task> picked, bool gif = false)
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l[gif ? "studio.postForm.uploadGif" : multiple ? "studio.postForm.uploadImages" : "studio.posts.uploadImage"]);
            // Images only (a GIF post: GIFs only)
            var filter = Gtk.FileFilter.New();
            filter.SetName(_l[gif ? "studio.postForm.gif" : "studio.postForm.images"]);
            foreach (var ext in gif ? new[] { ".gif" } : PostComposerViewModel.ImageExtensions) filter.AddSuffix(ext.TrimStart('.'));
            dialog.SetDefaultFilter(filter);
            var paths = new List<string>();
            try
            {
                if (multiple)
                {
                    var list = await dialog.OpenMultipleAsync(_window);
                    for (uint i = 0; list != null && i < list.GetNItems(); i++)
                    {
                        if (list.GetObject(i) is Gio.File file && file.GetPath() is { } path) paths.Add(path);
                    }
                }
                else if ((await dialog.OpenAsync(_window))?.GetPath() is { } path)
                {
                    paths.Add(path);
                }
            }
            catch (GLib.GException)
            {
                return; // dismissed
            }
            var files = new List<PostFile>();
            foreach (var path in paths)
            {
                try
                {
                    files.Add(PostComposerViewModel.FileAt(path));
                }
                catch (IOException)
                {
                    // unreadable: left out
                }
            }
            if (files.Count > 0) await picked(files);
        }
    }
}
