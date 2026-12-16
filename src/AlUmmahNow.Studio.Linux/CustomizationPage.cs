using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Customization (web Customization): Profile — the banner and picture with crop, change and remove, the name
/// and description in the language being edited, the @handle with its live check, the About links, contact email and
/// location, the offline-downloads default, the translation settings, and the unsaved-changes bar.
/// </summary>
public sealed class CustomizationPage
{
    private readonly Localizer _l;
    private readonly ProfileViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Action<string> _open;
    private bool _syncing;

    private readonly Gtk.Label _loading;
    private readonly Gtk.Box _failed = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _profile = Gtk.Box.New(Gtk.Orientation.Vertical, 16);

    private readonly Gtk.Switch _editMode = Gtk.Switch.New();
    private readonly Gtk.ToggleButton _english;
    private readonly Gtk.ToggleButton _arabic;
    private readonly Gtk.Label _imageError = Ui.Label("");

    private readonly Gtk.Overlay _cover = Gtk.Overlay.New();
    private readonly Gtk.Picture _coverPicture = Gtk.Picture.New();
    private readonly Gtk.Label _coverUploading;
    private readonly Gtk.Button _coverChange;
    private readonly Gtk.Button _coverRemove;
    private readonly Gtk.Box _avatar = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.Label _avatarUploading;
    private readonly Gtk.Button _avatarChange;
    private readonly Gtk.Button _avatarRemove;
    private object? _coverShown;
    private object? _avatarShown;
    private Gdk.Texture? _avatarTexture;

    private readonly Gtk.Label _nameLabel = Ui.Label("");
    private readonly Gtk.Entry _name = Gtk.Entry.New();
    private readonly Gtk.Entry _handle = Gtk.Entry.New();
    private readonly Gtk.Label _handleStatus = Ui.Label("");
    private readonly Gtk.Label _descriptionLabel = Ui.Label("");
    private readonly Gtk.TextView _description = Gtk.TextView.New();

    private readonly Gtk.Label _linksHeading;
    private readonly Gtk.Box _links = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _noLinks;
    private readonly Gtk.Button _addLink;
    private readonly List<(Gtk.Entry Title, Gtk.Entry Url, Gtk.Label Problem, Gtk.Button Remove)> _linkRows = new();
    private readonly Gtk.Label _emailLabel;
    private readonly Gtk.Entry _email = Gtk.Entry.New();
    private readonly Gtk.Label _emailProblem = Ui.Label("");
    private readonly Gtk.Label _locationLabel;
    private readonly Gtk.Entry _location = Gtk.Entry.New();
    private readonly Gtk.Box _downloadsCard;
    private readonly Gtk.CheckButton _downloads;
    private readonly TranslationCard _translation;

    private readonly Gtk.ActionBar _bar = Gtk.ActionBar.New();
    private readonly Gtk.Label _barStatus = Ui.Label("");
    private readonly Gtk.Button _save;
    private readonly Gtk.Button _discard;
    private readonly Gtk.Button _viewSaved;

    public CustomizationPage(Localizer l, ProfileViewModel vm, LayoutView layout, DesignView design, Gtk.Window window, Action<string> open)
    {
        Layout = layout;
        Design = design;
        _l = l;
        _vm = vm;
        _window = window;
        _open = open;
        vm.Confirm = ConfirmKeys.For(window, l);

        // The sections of Customization, as the web's tab row (Layout and Design join Profile)
        var stack = Gtk.Stack.New();
        var switcher = Gtk.StackSwitcher.New();
        switcher.SetStack(stack);
        switcher.SetHalign(Gtk.Align.Start);
        Ui.Say(switcher, l["studio.customization.sections"]);

        var page = Ui.Page(16);
        page.Append(Ui.Label(l["studio.profile.intro"], dim: true));
        _loading = Ui.Label(l["state.loading"], dim: true);
        page.Append(_loading);
        _failed.Append(Ui.Label(l["studio.profile.loadFailed"]));
        var retry = Ui.Button(l["studio.shell.retry"], () => _ = vm.RetryAsync());
        retry.SetHalign(Gtk.Align.Start);
        _failed.Append(retry);
        page.Append(_failed);
        page.Append(_profile);

        // Toolbar: edit mode, the language being edited, View channel
        var toolbar = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var editLabel = Gtk.Label.NewWithMnemonic(l["studio.profile.editMode"]);
        editLabel.SetMnemonicWidget(_editMode);
        _editMode.SetValign(Gtk.Align.Center);
        _editMode.SetTooltipText(l["studio.profile.editModeHelp"]);
        _editMode.OnStateSet += (_, a) =>
        {
            if (!_syncing) vm.EditMode = a.State;
            return false;
        };
        toolbar.Append(editLabel);
        toolbar.Append(_editMode);
        var languages = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        languages.AddCssClass("linked");
        Ui.Say(languages, l["studio.profile.editingLanguage"]);
        _english = Gtk.ToggleButton.NewWithLabel("English");
        _arabic = Gtk.ToggleButton.NewWithLabel("العربية");
        _arabic.SetGroup(_english);
        _english.OnToggled += (_, _) =>
        {
            if (!_syncing && _english.GetActive()) vm.EditLanguage = "en";
        };
        _arabic.OnToggled += (_, _) =>
        {
            if (!_syncing && _arabic.GetActive()) vm.EditLanguage = "ar";
        };
        languages.Append(_english);
        languages.Append(_arabic);
        toolbar.Append(languages);
        var spacer = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        spacer.SetHexpand(true);
        toolbar.Append(spacer);
        toolbar.Append(Ui.Button(l["studio.profile.viewChannel"], ViewChannel));
        _profile.Append(toolbar);
        _imageError.AddCssClass("error");
        _profile.Append(_imageError);

        // The header as visitors see it: banner, picture, name, handle, description
        var header = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        header.AddCssClass("card");
        header.SetOverflow(Gtk.Overflow.Hidden);
        _cover.SetSizeRequest(-1, 180);
        _cover.SetOverflow(Gtk.Overflow.Hidden);
        var coverTile = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        coverTile.AddCssClass("file-tile");
        coverTile.SetSizeRequest(-1, 180);
        _cover.SetChild(coverTile);
        _coverPicture.SetContentFit(Gtk.ContentFit.Cover);
        _coverPicture.SetCanShrink(true);
        _cover.AddOverlay(_coverPicture);
        var coverButtons = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        coverButtons.SetHalign(Gtk.Align.End);
        coverButtons.SetValign(Gtk.Align.End);
        coverButtons.SetMarginEnd(12);
        coverButtons.SetMarginBottom(12);
        _coverChange = Ui.Button(l["studio.profile.changeBanner"], () => _ = PickAsync(ChannelImageKind.Cover), "osd");
        _coverRemove = Ui.Button(l["studio.profile.removeBanner"], () => _ = vm.RemoveImageAsync(ChannelImageKind.Cover), "osd");
        _coverUploading = Ui.Label(l["studio.profile.uploading"]);
        _coverUploading.AddCssClass("osd");
        coverButtons.Append(_coverUploading);
        coverButtons.Append(_coverChange);
        coverButtons.Append(_coverRemove);
        _cover.AddOverlay(coverButtons);
        header.Append(_cover);

        var identity = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        identity.SetMarginStart(16);
        identity.SetMarginEnd(16);
        identity.SetMarginBottom(16);
        var picture = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        picture.SetValign(Gtk.Align.Start);
        picture.Append(_avatar);
        _avatarUploading = Ui.Label(l["studio.profile.uploading"], dim: true, start: false);
        picture.Append(_avatarUploading);
        _avatarChange = Ui.Named(Ui.Button(l["studio.profile.changePicture"], () => _ = PickAsync(ChannelImageKind.Avatar)), l["studio.profile.changeChannelPicture"]);
        _avatarRemove = Ui.Button(l["studio.profile.removePicture"], () => _ = vm.RemoveImageAsync(ChannelImageKind.Avatar), "flat");
        picture.Append(_avatarChange);
        picture.Append(_avatarRemove);
        identity.Append(picture);

        var fields = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        fields.SetHexpand(true);
        fields.Append(Above(_nameLabel, _name));
        _name.SetMaxLength(100);
        _name.OnChanged += (_, _) =>
        {
            if (!_syncing) vm.SetName(_name.GetText());
        };
        _handle.SetPlaceholderText(l["studio.profile.handlePlaceholder"]);
        _handle.SetMaxLength(ChannelHandles.MaxLength + 1);
        _handle.SetInputPurpose(Gtk.InputPurpose.FreeForm);
        // Handles are Latin: left to right in both languages
        Ui.SetTextDirection(_handle, rtl: false);
        _handle.OnChanged += (_, _) =>
        {
            if (!_syncing) vm.SetHandle(_handle.GetText());
        };
        var handleLabel = Ui.Label(l["studio.profile.handle"]);
        fields.Append(Above(handleLabel, _handle));
        fields.Append(_handleStatus);
        _description.SetWrapMode(Gtk.WrapMode.WordChar);
        _description.SetAcceptsTab(false);
        _description.SetTopMargin(8);
        _description.SetBottomMargin(8);
        _description.SetLeftMargin(8);
        _description.SetRightMargin(8);
        _description.GetBuffer().OnChanged += (_, _) =>
        {
            if (!_syncing) vm.SetDescription(BufferText());
        };
        var descriptionFrame = Gtk.Frame.New(null);
        descriptionFrame.SetSizeRequest(-1, 110);
        descriptionFrame.SetChild(_description);
        fields.Append(Above(_descriptionLabel, descriptionFrame));
        identity.Append(fields);
        header.Append(identity);
        _profile.Append(header);

        // About: links, contact email, location
        var about = Ui.Card(10);
        about.Append(Ui.Heading(l["studio.profile.aboutHeading"]));
        about.Append(Ui.Label(l["studio.profile.aboutHelp"], dim: true));
        _linksHeading = Ui.Heading(l["studio.profile.links"]);
        about.Append(_linksHeading);
        about.Append(Ui.Label(l.Format("studio.profile.linksHelp", ProfileDraft.MaxLinks), dim: true));
        _noLinks = Ui.Label(l["studio.profile.noLinks"], dim: true);
        about.Append(_noLinks);
        about.Append(_links);
        _addLink = Ui.Button(l["studio.profile.addLink"], vm.AddLink);
        _addLink.SetHalign(Gtk.Align.Start);
        about.Append(_addLink);
        about.Append(Ui.Heading(l["studio.profile.aboutDetails"]));
        _emailLabel = Ui.Label(l["studio.profile.contactEmail"]);
        _email.SetInputPurpose(Gtk.InputPurpose.Email);
        _email.SetMaxLength(254);
        Ui.SetTextDirection(_email, rtl: false);
        _email.OnChanged += (_, _) =>
        {
            if (!_syncing) vm.SetContactEmail(_email.GetText());
        };
        about.Append(Above(_emailLabel, _email));
        about.Append(Ui.Label(l["studio.profile.contactEmailHelp"], dim: true));
        _emailProblem.AddCssClass("error");
        about.Append(_emailProblem);
        _locationLabel = Ui.Label(l["studio.profile.location"]);
        _location.SetPlaceholderText(l["studio.profile.locationPlaceholder"]);
        _location.SetMaxLength(100);
        _location.OnChanged += (_, _) =>
        {
            if (!_syncing) vm.SetLocation(_location.GetText());
        };
        about.Append(Above(_locationLabel, _location));
        _profile.Append(about);

        // The channel's default for offline downloads (offlineDownloads)
        _downloadsCard = Ui.Card(4);
        _downloads = Gtk.CheckButton.NewWithLabel(l["studio.profile.defaultAllowDownloads"]);
        _downloads.OnToggled += (_, _) =>
        {
            if (!_syncing) vm.SetDefaultAllowDownloads(_downloads.GetActive());
        };
        _downloadsCard.Append(_downloads);
        var downloadsHelp = Ui.Label(l["studio.profile.defaultAllowDownloadsHelp"], dim: true);
        downloadsHelp.SetMarginStart(28);
        _downloadsCard.Append(downloadsHelp);
        _profile.Append(_downloadsCard);

        _translation = new TranslationCard(l, vm.Translation);
        _profile.Append(_translation.Root);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(page);
        stack.AddTitled(scroll, "profile", l["studio.customization.profile"]);
        stack.AddTitled(layout.Root, "layout", l["studio.layout.heading"]);
        // Design: for roles with channel.design
        var designPage = stack.AddTitled(design.Root, "design", l["studio.customization.design"]);
        _stack = stack;
        stack.OnNotify += (_, a) =>
        {
            if (a.Pspec.GetName() != "visible-child-name") return;
            layout.Vm.IsShown = stack.GetVisibleChildName() == "layout";
            design.Vm.IsShown = stack.GetVisibleChildName() == "design";
            RenderBar();
        };
        void DesignAvailable()
        {
            designPage.SetVisible(design.Vm.IsAvailable);
            if (!design.Vm.IsAvailable && stack.GetVisibleChildName() == "design") stack.SetVisibleChildName("profile");
        }

        design.Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(design.Vm.IsAvailable)) DesignAvailable();
        };
        DesignAvailable();

        // The unsaved-changes bar
        _barStatus.SetHexpand(true);
        _bar.PackStart(_barStatus);
        _save = Ui.Button(l["studio.profile.saveChanges"], () => _ = vm.SaveAsync(), "suggested-action");
        _discard = Ui.Button(l["studio.profile.discard"], vm.Discard);
        _viewSaved = Ui.Button(l["studio.profile.viewChannel"], ViewChannel);
        _bar.PackEnd(_save);
        _bar.PackEnd(_discard);
        _bar.PackEnd(_viewSaved);

        var top = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        top.SetMarginStart(20);
        top.SetMarginEnd(20);
        top.SetMarginTop(12);
        top.Append(switcher);
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        Root.Append(top);
        Root.Append(stack);
        Root.Append(_bar);

        vm.PropertyChanged += OnChanged;
        Render();
    }

    public Gtk.Box Root { get; }

    public LayoutView Layout { get; }

    public DesignView Design { get; }

    private Gtk.Stack? _stack;

    /// <summary>The section on screen: profile, layout or design.</summary>
    public void ShowSection(string name) => _stack?.SetVisibleChildName(name);

    private static Gtk.Box Above(Gtk.Label label, Gtk.Widget control)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        label.SetMnemonicWidget(control);
        box.Append(label);
        box.Append(control);
        return box;
    }

    private string BufferText()
    {
        var buffer = _description.GetBuffer();
        buffer.GetBounds(out var start, out var end);
        return buffer.GetText(start, end, false);
    }

    private void ViewChannel()
    {
        if (_vm.ChannelUrl is { } url) _open(url);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private void Render()
    {
        _syncing = true;
        try
        {
            _loading.SetVisible(_vm.Load == ProfileLoad.Loading);
            _failed.SetVisible(_vm.Load == ProfileLoad.Error);
            _profile.SetVisible(_vm.Load == ProfileLoad.Ready && _vm.Draft != null);
            if (_vm.Draft is not { } draft)
            {
                _bar.SetRevealed(false);
                return;
            }

            var edit = _vm.EditMode;
            if (_editMode.GetActive() != edit) _editMode.SetActive(edit);
            _english.SetActive(!_vm.IsArabic);
            _arabic.SetActive(_vm.IsArabic);
            Ui.Status(_imageError, _vm.ImageErrorKey is { } ik ? _l[ik] : null);

            // Labels name the language when it is not the app's
            var suffix = _vm.FieldSuffixKey is { } sk ? _l[sk] : null;
            _nameLabel.SetText(suffix == null ? _l["studio.profile.channelName"] : _l.Format("studio.profile.inLanguage", _l["studio.profile.channelName"], suffix));
            _descriptionLabel.SetText(suffix == null ? _l["studio.profile.channelDescription"] : _l.Format("studio.profile.inLanguage", _l["studio.profile.channelDescription"], suffix));
            Mark(_nameLabel, _vm.Changed.Contains(_vm.IsArabic ? "nameAr" : "nameEn"));
            Mark(_descriptionLabel, _vm.Changed.Contains(_vm.IsArabic ? "descriptionAr" : "descriptionEn"));
            Ui.SetTextDirection(_name, _vm.IsArabic);
            Ui.SetTextDirection(_description, _vm.IsArabic);
            Sync(_name, _vm.Name);
            _name.SetPlaceholderText(_l["studio.profile.unnamed"]);
            _name.SetEditable(edit);
            if (_vm.NameRequired && _vm.Name.Trim().Length == 0) _name.AddCssClass("error");
            else _name.RemoveCssClass("error");
            if (BufferText() != _vm.Description) _description.GetBuffer().SetText(_vm.Description, -1);
            _description.SetEditable(edit);

            Sync(_handle, draft.Handle);
            _handle.SetEditable(edit && !_vm.HandleLocked);
            _handle.SetCanFocus(!_vm.HandleLocked);
            var handleText = _vm.HandleLocked ? null : _vm.HandleStatusKey is { } hk
                ? (_vm.HandleState == HandleState.Available ? _l.Format(hk, ChannelHandles.Normalize(draft.Handle)) : _l[hk])
                : null;
            Ui.Status(_handleStatus, handleText);
            _handleStatus.RemoveCssClass("error");
            _handleStatus.RemoveCssClass("success");
            _handleStatus.RemoveCssClass("dim-label");
            _handleStatus.AddCssClass(_vm.HandleState switch { HandleState.Unavailable => "error", HandleState.Available => "success", _ => "dim-label" });
            if (_vm.HandleState == HandleState.Unavailable) _handle.AddCssClass("error");
            else _handle.RemoveCssClass("error");

            RenderImages(draft, edit);
            RenderLinks(draft, edit);

            Sync(_email, draft.ContactEmail);
            _email.SetEditable(edit);
            Mark(_emailLabel, _vm.Changed.Contains("contactEmail"));
            Ui.Status(_emailProblem, _vm.EmailInvalid ? _l["studio.profile.invalidEmail"] : null);
            Sync(_location, draft.Location);
            _location.SetEditable(edit);
            Mark(_locationLabel, _vm.Changed.Contains("location"));

            _downloadsCard.SetVisible(_vm.OfflineDownloadsOn);
            _downloads.SetActive(draft.DefaultAllowDownloads);
            _downloads.SetSensitive(edit);

            RenderBar();
        }
        finally
        {
            _syncing = false;
        }
    }

    private static void Sync(Gtk.Entry entry, string value)
    {
        if (entry.GetText() != value) entry.SetText(value);
    }

    /// <summary>A changed field's label in the accent colour (the web's edge mark).</summary>
    private static void Mark(Gtk.Widget label, bool changed)
    {
        if (changed) label.AddCssClass("accent");
        else label.RemoveCssClass("accent");
    }

    private void RenderBar()
    {
        var count = _vm.Changed.Count;
        // The bar belongs to Profile: Layout and Design publish and save on their own
        _bar.SetRevealed((_stack?.GetVisibleChildName() ?? "profile") == "profile" && (count > 0 || _vm.JustSaved || _vm.SaveErrorKey != null));
        string text;
        if (_vm.SaveErrorKey is { } error) text = _l[error];
        else if (count == 0 && _vm.JustSaved) text = _l["studio.profile.saved"];
        else if (count > 0 && !_vm.CanSave && !_vm.IsSaving) text = _l["studio.profile.fixErrors"];
        else text = _l.Plural("studio.profile.unsaved", count);
        _barStatus.SetText(text);
        _barStatus.RemoveCssClass("error");
        if (_vm.SaveErrorKey != null) _barStatus.AddCssClass("error");
        _save.SetLabel(_vm.IsSaving ? _l["studio.profile.saving"] : _l["studio.profile.saveChanges"]);
        _save.SetSensitive(count > 0 && _vm.CanSave);
        _save.SetVisible(count > 0 || _vm.IsSaving);
        _discard.SetVisible(count > 0);
        _discard.SetSensitive(!_vm.IsSaving);
        _viewSaved.SetVisible(count == 0 && _vm.JustSaved);
    }

    private void RenderImages(ProfileDraft draft, bool edit)
    {
        var hasCover = draft.CoverUrl.Length > 0 || _vm.CoverPreview != null;
        _coverChange.SetLabel(hasCover ? _l["studio.profile.changeBanner"] : _l["studio.profile.addBanner"]);
        _coverChange.SetVisible(edit && !_vm.UploadingCover);
        _coverRemove.SetVisible(edit && !_vm.UploadingCover && draft.CoverUrl.Length > 0);
        _coverUploading.SetVisible(_vm.UploadingCover);
        object? coverKey = (object?)_vm.CoverPreview ?? (draft.CoverUrl.Length > 0 ? draft.CoverUrl : null);
        if (!Equals(coverKey, _coverShown))
        {
            _coverShown = coverKey;
            _coverPicture.SetPaintable(null);
            if (coverKey != null) _ = LoadAsync(coverKey, texture =>
            {
                if (Equals(_coverShown, coverKey)) _coverPicture.SetPaintable(texture);
            });
        }

        _avatarChange.SetVisible(edit && !_vm.UploadingAvatar);
        _avatarRemove.SetVisible(edit && !_vm.UploadingAvatar && draft.AvatarUrl.Length > 0);
        _avatarUploading.SetVisible(_vm.UploadingAvatar);
        object? avatarKey = (object?)_vm.AvatarPreview ?? (draft.AvatarUrl.Length > 0 ? draft.AvatarUrl : null);
        if (!Equals(avatarKey, _avatarShown) || _avatar.GetFirstChild() == null)
        {
            var changed = !Equals(avatarKey, _avatarShown);
            _avatarShown = avatarKey;
            if (changed) _avatarTexture = null;
            ShowAvatar(draft);
            if (changed && avatarKey != null) _ = LoadAsync(avatarKey, texture =>
            {
                if (!Equals(_avatarShown, avatarKey)) return;
                _avatarTexture = texture;
                if (_vm.Draft is { } d) ShowAvatar(d);
            });
        }
    }

    private void ShowAvatar(ProfileDraft draft)
    {
        Ui.Clear(_avatar);
        var name = draft.NameAr.Trim().Length > 0 && _l.IsRtl ? draft.NameAr : draft.NameEn.Trim().Length > 0 ? draft.NameEn : draft.NameAr;
        _avatar.Append(Ui.Avatar(Initials.For(name), _avatarTexture, 96, person: false));
    }

    /// <summary>A picture by its bytes (the crop being uploaded) or address; nothing when it can't be read.</summary>
    private static async Task LoadAsync(object source, Action<Gdk.Texture> show)
    {
        try
        {
            var data = source as byte[] ?? await Ui.ThumbnailBytesAsync((string)source);
            show(Gdk.Texture.NewFromBytes(GLib.Bytes.New(data)));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or GLib.GException or UriFormatException)
        {
            // The tile stays.
        }
    }

    private void RenderLinks(ProfileDraft draft, bool edit)
    {
        var links = draft.Links;
        if (_linkRows.Count != links.Count)
        {
            Ui.Clear(_links);
            _linkRows.Clear();
            for (var i = 0; i < links.Count; i++) _links.Append(LinkRow(i));
        }

        for (var i = 0; i < links.Count; i++)
        {
            var (title, url, problem, remove) = _linkRows[i];
            Sync(title, links[i].Title);
            Sync(url, links[i].Url);
            title.SetEditable(edit);
            url.SetEditable(edit);
            remove.SetVisible(edit);
            Ui.Status(problem, ProfileDraft.IsIncompleteLink(links[i]) ? _l["studio.profile.invalidLinkUrl"] : null);
        }

        _noLinks.SetVisible(links.Count == 0);
        _addLink.SetVisible(edit);
        _addLink.SetSensitive(_vm.CanAddLink);
        Mark(_linksHeading, _vm.Changed.Contains("links"));
    }

    private Gtk.Widget LinkRow(int index)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Gtk.Entry.New();
        title.SetPlaceholderText(_l["studio.profile.linkTitle"]);
        title.SetMaxLength(ProfileDraft.MaxLinkTitle);
        title.SetHexpand(true);
        Ui.Named(title, _l["studio.profile.linkTitle"]);
        var url = Gtk.Entry.New();
        url.SetPlaceholderText(_l["studio.profile.linkUrl"]);
        url.SetMaxLength(ProfileDraft.MaxLinkUrl);
        url.SetInputPurpose(Gtk.InputPurpose.Url);
        url.SetHexpand(true);
        Ui.SetTextDirection(url, rtl: false);
        Ui.Named(url, _l["studio.profile.linkUrl"]);
        void Changed()
        {
            if (!_syncing) _vm.SetLink(index, title.GetText(), url.GetText());
        }
        title.OnChanged += (_, _) => Changed();
        url.OnChanged += (_, _) => Changed();
        var remove = Gtk.Button.NewFromIconName("aun-user-trash-symbolic");
        remove.AddCssClass("flat");
        Ui.Named(remove, _l.Format("studio.profile.removeLink", index + 1));
        Ui.Say(remove, _l.Format("studio.profile.removeLink", index + 1));
        remove.OnClicked += (_, _) => _vm.RemoveLink(index);
        row.Append(title);
        row.Append(url);
        row.Append(remove);
        box.Append(row);
        var problem = Ui.Label("");
        problem.AddCssClass("error");
        Ui.Status(problem, null);
        box.Append(problem);
        _linkRows.Add((title, url, problem, remove));
        return box;
    }

#if DEMO_HOOKS
    /// <summary>Review frames: the profile edited, with problems, saved, or a picture being cropped.</summary>
    public async Task<bool> RunSceneAsync(string scene, string? thumbs, DemoStudioDesign? demoDesign = null)
    {
        if (scene.StartsWith("layout", StringComparison.Ordinal))
        {
            ShowSection("layout");
            return await Layout.RunSceneAsync(scene);
        }

        if (scene.StartsWith("design", StringComparison.Ordinal))
        {
            if (demoDesign == null) return false;
            ShowSection("design");
            return await Design.RunSceneAsync(scene, demoDesign);
        }

        for (var i = 0; i < 100 && _vm.Load != ProfileLoad.Ready; i++) await Task.Delay(50);
        if (_vm.Load != ProfileLoad.Ready || _vm.Draft == null) return false;
        var image = thumbs is { Length: > 0 } ? Path.Combine(thumbs, "thumb-3.jpg") : "";
        switch (scene)
        {
            case "profile-edit":
                _vm.SetHandle("noor.videos");
                _vm.AddLink();
                _vm.SetLink(_vm.Draft.Links.Count - 1, "Telegram", "https://t.me/noorchannel");
                return await UntilAsync(() => _vm.HandleState == HandleState.Available) && _vm.Changed.Count == 2 && _vm.CanSave;
            case "profile-errors":
                _vm.SetHandle("taken");
                _vm.SetContactEmail("noor@");
                _vm.AddLink();
                _vm.SetLink(_vm.Draft.Links.Count - 1, "Telegram", "t.me/noorchannel");
                return await UntilAsync(() => _vm.HandleState == HandleState.Unavailable) && _vm.EmailInvalid && _vm.LinksInvalid && !_vm.CanSave;
            case "profile-saved":
                // The other language's name: its label says which language it is
                _vm.EditLanguage = _l.IsRtl ? "en" : "ar";
                _vm.SetName(_l.IsRtl ? "Noor Channel — videos" : "قناة النور — مرئيات");
                await _vm.SaveAsync();
                return _vm.JustSaved && !_vm.IsDirty;
            case "profile-crop":
            case "profile-cover":
                var dialog = await CropAsync(scene == "profile-crop" ? ChannelImageKind.Avatar : ChannelImageKind.Cover, image, wait: false);
                if (dialog == null) return false;
                dialog.Vm.ZoomTo(1.6);
                dialog.Vm.Move(-40, 12);
                return dialog.Vm.Zoom > 1 && dialog.Vm.Source().Width > 0;
            default:
                return true;
        }
    }

    private static async Task<bool> UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 60 && !done(); i++) await Task.Delay(50);
        return done();
    }
#endif

    /// <summary>Change picture / Change banner: an image file, then Adjust photo / Adjust cover, then the upload.</summary>
    private async Task PickAsync(ChannelImageKind kind)
    {
        string? path;
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.profile.pickImage"]);
            var filter = Gtk.FileFilter.New();
            filter.SetName(_l["studio.profile.pickImage"]);
            foreach (var suffix in new[] { "jpg", "jpeg", "png", "webp" }) filter.AddSuffix(suffix);
            dialog.SetDefaultFilter(filter);
            var file = await dialog.OpenAsync(_window);
            path = file?.GetPath();
        }
        catch (GLib.GException)
        {
            return;
        }

        if (path != null) await CropAsync(kind, path);
    }

    /// <summary>Opens the crop dialog on <paramref name="path"/> and uploads what is applied (also the review scene's way in).</summary>
    public async Task<CropDialog?> CropAsync(ChannelImageKind kind, string path, bool wait = true)
    {
        GdkPixbuf.Pixbuf? source;
        try
        {
            var raw = GdkPixbuf.Pixbuf.NewFromFile(path);
            source = raw?.ApplyEmbeddedOrientation() ?? raw;
            // The unrotated copy is not needed once turned
            if (raw != null && !ReferenceEquals(raw, source)) raw.Dispose();
        }
        catch (GLib.GException)
        {
            source = null;
        }

        if (source == null || source.Width <= 0 || source.Height <= 0)
        {
            _vm.ImageUnreadable();
            return null;
        }

        var dialog = new CropDialog(_l, kind, source, Path.GetFileName(path));
        var shown = dialog.ShowAsync(_window);
        if (!wait) return dialog;
        var jpeg = await shown;
        if (jpeg != null) await _vm.UploadImageAsync(kind, jpeg, dialog.Vm.OutputName);
        return dialog;
    }
}

/// <summary>The translation settings card (web ChannelTranslationSettings).</summary>
internal sealed class TranslationCard
{
    private readonly Localizer _l;
    private readonly TranslationSettingsViewModel _vm;
    private readonly Gtk.Label _failed = Ui.Label("");
    private readonly Gtk.Box _titles = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.CheckButton _viewerTitles;
    private readonly Gtk.Label _titleNote = Ui.Label("");
    private readonly Gtk.Box _quran = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Box _rows = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Box _add = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private Gtk.DropDown? _addChoices;
    private bool _syncing;

    public TranslationCard(Localizer l, TranslationSettingsViewModel vm)
    {
        _l = l;
        _vm = vm;
        Root = Ui.Card(12);
        Root.Append(Ui.Heading(l["studio.translation.title"]));
        Root.Append(Ui.Label(l["studio.translation.hint"], dim: true));
        _failed.AddCssClass("error");
        Ui.Status(_failed, null);
        Root.Append(_failed);

        _viewerTitles = Gtk.CheckButton.NewWithLabel(l["studio.translation.viewerTitles"]);
        _viewerTitles.OnToggled += (_, _) =>
        {
            if (!_syncing) _ = vm.SetViewerTitlesAsync(_viewerTitles.GetActive());
        };
        _titles.Append(_viewerTitles);
        var hint = Ui.Label(l["studio.translation.viewerTitlesHint"], dim: true);
        hint.SetMarginStart(28);
        _titles.Append(hint);
        _titleNote.SetMarginStart(28);
        _titles.Append(_titleNote);
        Root.Append(_titles);

        _quran.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        _quran.Append(Ui.Heading(l["studio.translation.quranTitle"]));
        _quran.Append(Ui.Label(l["studio.translation.quranHint"], dim: true));
        _quran.Append(_rows);
        _quran.Append(_add);
        Root.Append(_quran);

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TranslationSettingsViewModel.Rows)) Rows();
            Render();
        };
        Rows();
        Render();
    }

    public Gtk.Box Root { get; }

    private void Render()
    {
        _syncing = true;
        Root.SetVisible(_vm.IsVisible);
        Ui.Status(_failed, _vm.Failed ? _l["studio.translation.unavailable"] : null);
        _titles.SetVisible(_vm.TitlesOn && _vm.Settings != null);
        if (_vm.Settings is { } s) _viewerTitles.SetActive(s.ViewerTitles);
        _viewerTitles.SetSensitive(!_vm.SavingTitles);
        Ui.Status(_titleNote, _vm.TitleNoteKey is { } k ? _l[k] : null);
        _titleNote.RemoveCssClass("error");
        _titleNote.RemoveCssClass("dim-label");
        _titleNote.AddCssClass(_vm.TitleNoteIsError ? "error" : "dim-label");
        _quran.SetVisible(_vm.QuranOn && _vm.Rows != null);
        RenderAdd();
        _syncing = false;
    }

    private void RenderAdd()
    {
        Ui.Clear(_add);
        var addable = _vm.Addable;
        if (addable.Count == 0) return;
        var names = new[] { _l["studio.translation.language"] }.Concat(addable.Select(c => _l["studio.language." + c])).ToArray();
        _addChoices = Gtk.DropDown.NewFromStrings(names);
        _addChoices.SetHalign(Gtk.Align.Start);
        _addChoices.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || _addChoices == null) return;
            var i = (int)_addChoices.GetSelected();
            if (i >= 1 && i <= addable.Count) _vm.AddLanguage(addable[i - 1]);
        };
        _add.Append(Ui.LabelledAbove(_l["studio.translation.addLanguage"], _addChoices));
    }

    private void Rows()
    {
        Ui.Clear(_rows);
        if (_vm.Rows is not { } rows) return;
        foreach (var row in rows) _rows.Append(Row(row));
        rows.CollectionChanged += (_, _) =>
        {
            if (!ReferenceEquals(rows, _vm.Rows)) return;
            Ui.Clear(_rows);
            foreach (var r in rows) _rows.Append(Row(r));
            Render();
        };
    }

    private Gtk.Widget Row(QuranEditionRow row)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        card.AddCssClass("card");
        card.AddCssClass("aun-pad");
        Gtk.Button? saveButton = null;
        void Fill()
        {
            Ui.Clear(card);
            var top = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var language = Ui.Heading(_l[row.LanguageKey]);
            language.SetHexpand(true);
            top.Append(language);
            top.Append(Ui.Label(_l[row.SourceKey], dim: true));
            card.Append(top);
            if (row.Unavailable)
            {
                card.Append(Ui.Label(_l.Format("studio.translation.editionUnavailable", row.Name, _l["studio.translation.unavailable"]), dim: true));
            }
            else
            {
                var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var editions = row.Editions;
                var labels = editions == null ? new[] { row.Name } : editions.Select(e => e.Label).ToArray();
                var choose = Gtk.DropDown.NewFromStrings(labels);
                choose.SetHexpand(true);
                choose.SetSensitive(editions != null && !row.Busy);
                if (editions != null)
                {
                    var at = editions.ToList().FindIndex(e => e.Id == row.Picked);
                    if (at >= 0) choose.SetSelected((uint)at);
                }

                choose.OnNotify += (_, e) =>
                {
                    if (e.Pspec.GetName() != "selected" || row.Editions is not { } list) return;
                    var i = (int)choose.GetSelected();
                    if (i >= 0 && i < list.Count && list[i].Id != row.Picked) row.Picked = list[i].Id;
                };
                line.Append(Ui.LabelledAbove(_l["studio.translation.edition"], choose));
                var save = Ui.Button(_l["studio.translation.save"], () => _ = row.SaveAsync(), "suggested-action");
                save.SetValign(Gtk.Align.End);
                save.SetSensitive(row.CanSave);
                saveButton = save;
                line.Append(save);
                if (row.Source == QuranEditionSource.Channel)
                {
                    var reset = Ui.Button(_l["studio.translation.reset"], () => _ = row.ResetAsync(), "flat");
                    reset.SetValign(Gtk.Align.End);
                    reset.SetSensitive(row.CanReset);
                    line.Append(reset);
                }

                card.Append(line);
            }

            if (row.NoteKey is { } note)
            {
                var status = Ui.Label(_l[note]);
                status.AddCssClass(row.NoteIsError ? "error" : "dim-label");
                card.Append(status);
            }
        }

        Fill();
        row.PropertyChanged += (_, e) =>
        {
            // Picking an edition only enables Save: the list being picked from stays as it is
            if (e.PropertyName is nameof(QuranEditionRow.Picked) or nameof(QuranEditionRow.CanSave))
            {
                saveButton?.SetSensitive(row.CanSave);
                return;
            }

            Fill();
        };
        return card;
    }
}
