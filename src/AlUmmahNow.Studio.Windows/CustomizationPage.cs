using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Customization (web Customization): Profile — the banner and picture with crop, change and remove, the name
/// and description in the language being edited, the @handle with its live check, the About links, contact email and
/// location, the offline-downloads default, the translation settings, and the unsaved-changes bar.
/// </summary>
internal sealed class CustomizationPage
{
    private readonly Localizer _l;
    private readonly ProfileViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly Action<string> _open;
    private readonly Func<Task<string?>> _pick;
    private bool _syncing;

    private readonly TextBlock _loading;
    private readonly StackPanel _failed = new() { Spacing = 8 };
    private readonly StackPanel _profile = new() { Spacing = 16 };
    private readonly StackPanel _profileView = new() { Spacing = 16 };
    private readonly RadioButtons _sections;

    private readonly ToggleSwitch _editMode;
    private readonly RadioButtons _language;
    private readonly TextBlock _imageError = Ui.Text("");

    private readonly Border _cover = new() { Height = 180, CornerRadius = new CornerRadius(8, 8, 0, 0) };
    private readonly TextBlock _coverUploading;
    private readonly Button _coverChange;
    private readonly Button _coverRemove;
    private readonly Grid _avatar = new();
    private readonly TextBlock _avatarUploading;
    private readonly Button _avatarChange;
    private readonly Button _avatarRemove;
    private object? _coverShown;
    private object? _avatarShown;

    private readonly TextBox _name = new() { MaxLength = 100 };
    private readonly TextBox _handle;
    private readonly TextBlock _handleStatus = Ui.Text("");
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 110 };

    private readonly TextBlock _linksHeading;
    private readonly StackPanel _links = new() { Spacing = 8 };
    private readonly TextBlock _noLinks;
    private readonly Button _addLink;
    private readonly List<(TextBox Title, TextBox Url, TextBlock Problem, Button Remove)> _linkRows = new();
    private readonly TextBox _email;
    private readonly TextBlock _emailProblem = Ui.Text("");
    private readonly TextBox _location;
    private readonly StackPanel _downloadsCard;
    private readonly FrameworkElement _downloadsHost;
    private readonly CheckBox _downloads;
    private readonly TranslationCard _translation;

    private readonly Border _bar;
    private readonly TextBlock _barStatus = Ui.Text("");
    private readonly Button _save;
    private readonly Button _discard;
    private readonly Button _viewSaved;

    public CustomizationPage(Localizer l, ProfileViewModel vm, LayoutView layout, DesignView design, Func<XamlRoot?> root, Action<string> open, Func<Task<string?>> pick)
    {
        Layout = layout;
        Design = design;
        _l = l;
        _vm = vm;
        _root = root;
        _open = open;
        _pick = pick;
        vm.Confirm = ConfirmKeys.For(root, l);

        var page = new StackPanel { Spacing = 16, Padding = new Thickness(16, 4, 16, 8), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Stretch };
        // The sections of Customization, as the web's tab row (Layout and Design join Profile)
        _sections = new RadioButtons { MaxColumns = 3, SelectedIndex = 0 };
        AutomationProperties.SetName(_sections, l["studio.customization.sections"]);
        page.Children.Add(_sections);
        // Profile (with its unsaved-changes bar) or Layout, which publishes and saves on its own
        _profileView.Children.Add(Ui.Text(l["studio.profile.intro"], dim: true));
        _loading = Ui.Text(l["state.loading"], dim: true);
        _profileView.Children.Add(_loading);
        _failed.Children.Add(Ui.Text(l["studio.profile.loadFailed"]));
        _failed.Children.Add(Ui.Button(l["studio.shell.retry"], () => vm.RetryAsync()));
        _profileView.Children.Add(_failed);
        _profileView.Children.Add(_profile);
        page.Children.Add(_profileView);
        layout.Root.Visibility = Visibility.Collapsed;
        page.Children.Add(layout.Root);
        design.Root.Visibility = Visibility.Collapsed;
        page.Children.Add(design.Root);
        // Design: for roles with channel.design
        SectionNames();
        design.Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(design.Vm.IsAvailable)) SectionNames();
        };
        _sections.SelectionChanged += (_, _) =>
        {
            if (!_syncingSections && _sections.SelectedIndex >= 0 && _sections.SelectedIndex < _shownSections.Count) ShowSection(_shownSections[_sections.SelectedIndex]);
        };

        // Toolbar: edit mode, the language being edited, View channel
        var toolbar = new Grid { ColumnSpacing = 16 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _editMode = new ToggleSwitch { Header = l["studio.profile.editMode"], IsOn = true }.Labelled(k => l[k]);
        ToolTipService.SetToolTip(_editMode, l["studio.profile.editModeHelp"]);
        AutomationProperties.SetHelpText(_editMode, l["studio.profile.editModeHelp"]);
        _editMode.Toggled += (_, _) =>
        {
            if (!_syncing) vm.EditMode = _editMode.IsOn;
        };
        toolbar.Children.Add(_editMode);
        _language = new RadioButtons { Header = l["studio.profile.editingLanguage"], MaxColumns = 2, ItemsSource = new[] { "English", "العربية" } };
        _language.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _language.SelectedIndex >= 0) vm.EditLanguage = _language.SelectedIndex == 1 ? "ar" : "en";
        };
        Grid.SetColumn(_language, 1);
        toolbar.Children.Add(_language);
        var view = Ui.Button(l["studio.profile.viewChannel"], ViewChannel, id: "ProfileViewChannel");
        view.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(view, 3);
        toolbar.Children.Add(view);
        _profile.Children.Add(toolbar);
        _imageError.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        _profile.Children.Add(_imageError);

        // The unsaved-changes bar (count, Save, Discard; View channel once saved)
        var barRow = new Grid { ColumnSpacing = 8 };
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _barStatus.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_barStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        barRow.Children.Add(_barStatus);
        _viewSaved = Ui.Button(l["studio.profile.viewChannel"], ViewChannel);
        _discard = Ui.Button(l["studio.profile.discard"], vm.Discard, id: "ProfileDiscard");
        _save = Ui.Button(l["studio.profile.saveChanges"], () => vm.SaveAsync(), accent: true, id: "ProfileSave");
        Grid.SetColumn(_viewSaved, 1);
        Grid.SetColumn(_discard, 2);
        Grid.SetColumn(_save, 3);
        barRow.Children.Add(_viewSaved);
        barRow.Children.Add(_discard);
        barRow.Children.Add(_save);
        _bar = new Border
        {
            Child = barRow,
            Padding = new Thickness(16, 10, 16, 10),
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("AccentFillColorDefaultBrush"),
            BorderThickness = new Thickness(1),
        };
        _profile.Children.Add(_bar);

        // The header as visitors see it: banner, picture, name, handle, description
        var header = new StackPanel { Spacing = 12 };
        var coverHost = new Grid();
        _cover.Background = Ui.Brush("ControlFillColorSecondaryBrush");
        coverHost.Children.Add(_cover);
        var coverButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12) };
        _coverUploading = Ui.Text(l["studio.profile.uploading"]);
        _coverUploading.VerticalAlignment = VerticalAlignment.Center;
        _coverChange = Ui.Button(l["studio.profile.changeBanner"], () => PickAsync(ChannelImageKind.Cover), id: "ProfileChangeBanner");
        _coverRemove = Ui.Button(l["studio.profile.removeBanner"], () => vm.RemoveImageAsync(ChannelImageKind.Cover));
        coverButtons.Children.Add(_coverUploading);
        coverButtons.Children.Add(_coverChange);
        coverButtons.Children.Add(_coverRemove);
        coverHost.Children.Add(coverButtons);
        header.Children.Add(coverHost);

        var identity = new Grid { ColumnSpacing = 16, Margin = new Thickness(16, 0, 16, 16) };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var picture = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        picture.Children.Add(_avatar);
        _avatarUploading = Ui.Text(l["studio.profile.uploading"], dim: true);
        picture.Children.Add(_avatarUploading);
        _avatarChange = Ui.Button(l["studio.profile.changePicture"], () => PickAsync(ChannelImageKind.Avatar), name: l["studio.profile.changeChannelPicture"], id: "ProfileChangePicture");
        _avatarRemove = Ui.Button(l["studio.profile.removePicture"], () => vm.RemoveImageAsync(ChannelImageKind.Avatar));
        picture.Children.Add(_avatarChange);
        picture.Children.Add(_avatarRemove);
        identity.Children.Add(picture);

        var fields = new StackPanel { Spacing = 10 };
        _name.TextChanged += (_, _) =>
        {
            if (!_syncing) vm.SetName(_name.Text);
        };
        AutomationProperties.SetAutomationId(_name, "ProfileName");
        fields.Children.Add(_name);
        _handle = new TextBox
        {
            Header = l["studio.profile.handle"], PlaceholderText = l["studio.profile.handlePlaceholder"], MaxLength = ChannelHandles.MaxLength + 1,
            // Handles are Latin: left to right in both languages
            FlowDirection = FlowDirection.LeftToRight,
        };
        AutomationProperties.SetAutomationId(_handle, "ProfileHandle");
        _handle.TextChanged += (_, _) =>
        {
            if (!_syncing) vm.SetHandle(_handle.Text);
        };
        fields.Children.Add(_handle);
        AutomationProperties.SetLiveSetting(_handleStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        fields.Children.Add(_handleStatus);
        _description.TextChanged += (_, _) =>
        {
            if (!_syncing) vm.SetDescription(_description.Text);
        };
        fields.Children.Add(_description);
        Grid.SetColumn(fields, 1);
        identity.Children.Add(fields);
        header.Children.Add(identity);
        _profile.Children.Add(LanternGlass.Card(header));

        // About: links, contact email, location
        var about = new StackPanel { Spacing = 10 };
        about.Children.Add(Ui.Heading(l["studio.profile.aboutHeading"]));
        about.Children.Add(Ui.Text(l["studio.profile.aboutHelp"], dim: true));
        _linksHeading = Ui.Heading(l["studio.profile.links"]);
        about.Children.Add(_linksHeading);
        about.Children.Add(Ui.Text(l.Format("studio.profile.linksHelp", ProfileDraft.MaxLinks), dim: true));
        _noLinks = Ui.Text(l["studio.profile.noLinks"], dim: true);
        about.Children.Add(_noLinks);
        about.Children.Add(_links);
        _addLink = Ui.Button(l["studio.profile.addLink"], vm.AddLink, id: "ProfileAddLink");
        about.Children.Add(_addLink);
        about.Children.Add(Ui.Heading(l["studio.profile.aboutDetails"]));
        _email = new TextBox { Header = l["studio.profile.contactEmail"], MaxLength = 254, FlowDirection = FlowDirection.LeftToRight, InputScope = Scope(Microsoft.UI.Xaml.Input.InputScopeNameValue.EmailSmtpAddress) };
        _email.TextChanged += (_, _) =>
        {
            if (!_syncing) vm.SetContactEmail(_email.Text);
        };
        about.Children.Add(_email);
        about.Children.Add(Ui.Text(l["studio.profile.contactEmailHelp"], dim: true));
        _emailProblem.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        about.Children.Add(_emailProblem);
        _location = new TextBox { Header = l["studio.profile.location"], PlaceholderText = l["studio.profile.locationPlaceholder"], MaxLength = 100 };
        _location.TextChanged += (_, _) =>
        {
            if (!_syncing) vm.SetLocation(_location.Text);
        };
        about.Children.Add(_location);
        _profile.Children.Add(LanternGlass.Card(about));

        // The channel's default for offline downloads (offlineDownloads)
        _downloadsCard = new StackPanel { Spacing = 4 };
        _downloads = new CheckBox { Content = l["studio.profile.defaultAllowDownloads"] };
        _downloads.Click += (_, _) =>
        {
            if (!_syncing) vm.SetDefaultAllowDownloads(_downloads.IsChecked == true);
        };
        _downloadsCard.Children.Add(_downloads);
        var downloadsHelp = Ui.Text(l["studio.profile.defaultAllowDownloadsHelp"], dim: true);
        downloadsHelp.Margin = new Thickness(28, 0, 0, 0);
        _downloadsCard.Children.Add(downloadsHelp);
        _downloadsHost = LanternGlass.Card(_downloadsCard);
        _profile.Children.Add(_downloadsHost);

        _translation = new TranslationCard(l, vm.Translation);
        _profile.Children.Add(_translation.Root);

        Root = page;
        vm.PropertyChanged += OnChanged;
        Render();
    }

    public FrameworkElement Root { get; }

    public LayoutView Layout { get; }

    public DesignView Design { get; }

    private List<string> _shownSections = new();
    private string _section = "profile";
    private bool _syncingSections;

    /// <summary>The sections in the row: Profile, Layout, and Design for roles that may design the channel.</summary>
    private void SectionNames()
    {
        var names = new List<string> { "profile", "layout" };
        if (Design.Vm.IsAvailable) names.Add("design");
        if (names.SequenceEqual(_shownSections)) return;
        _shownSections = names;
        _syncingSections = true;
        _sections.ItemsSource = names.Select(n => n switch
        {
            "layout" => _l["studio.layout.heading"],
            "design" => _l["studio.customization.design"],
            _ => _l["studio.customization.profile"],
        }).ToList();
        _syncingSections = false;
        ShowSection(names.Contains(_section) ? _section : "profile");
    }

    /// <summary>The section on screen: profile, layout or design.</summary>
    public void ShowSection(string name)
    {
        if (!_shownSections.Contains(name)) name = "profile";
        _section = name;
        var index = _shownSections.IndexOf(name);
        if (_sections.SelectedIndex != index)
        {
            _syncingSections = true;
            _sections.SelectedIndex = index;
            _syncingSections = false;
        }

        Shown(_profileView, name == "profile");
        Shown(Layout.Root, name == "layout");
        Shown(Design.Root, name == "design");
        Layout.Vm.IsShown = name == "layout";
        Design.Vm.IsShown = name == "design";
    }

    private static Microsoft.UI.Xaml.Input.InputScope Scope(Microsoft.UI.Xaml.Input.InputScopeNameValue value)
    {
        var scope = new Microsoft.UI.Xaml.Input.InputScope();
        scope.Names.Add(new Microsoft.UI.Xaml.Input.InputScopeName(value));
        return scope;
    }

    private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private void ViewChannel()
    {
        if (_vm.ChannelUrl is { } url) _open(url);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    /// <summary>A field with a problem gets the critical edge; otherwise the theme's own.</summary>
    private static void Problem(Control box, bool problem)
    {
        if (problem) box.BorderBrush = Ui.Brush("SystemFillColorCriticalBrush");
        else box.ClearValue(Control.BorderBrushProperty);
    }

    private static void Sync(TextBox box, string value)
    {
        if (box.Text != value) box.Text = value;
    }

    /// <summary>A changed field's heading in the accent colour (the web's edge mark).</summary>
    private static void Mark(TextBlock heading, bool changed) =>
        heading.Foreground = changed ? Ui.Brush("AccentTextFillColorPrimaryBrush") : Ui.Brush("TextFillColorPrimaryBrush");

    private static object Header(string text, bool changed) => new TextBlock
    {
        Text = text,
        Foreground = changed ? Ui.Brush("AccentTextFillColorPrimaryBrush") : Ui.Brush("TextFillColorPrimaryBrush"),
    };

    private void Render()
    {
        _syncing = true;
        try
        {
            Shown(_loading, _vm.Load == ProfileLoad.Loading);
            Shown(_failed, _vm.Load == ProfileLoad.Error);
            Shown(_profile, _vm.Load == ProfileLoad.Ready && _vm.Draft != null);
            if (_vm.Draft is not { } draft) return;

            var edit = _vm.EditMode;
            _editMode.IsOn = edit;
            _language.SelectedIndex = _vm.IsArabic ? 1 : 0;
            Ui.Status(_imageError, _vm.ImageErrorKey is { } ik ? _l[ik] : null);

            // Labels name the language when it is not the app's
            var suffix = _vm.FieldSuffixKey is { } sk ? _l[sk] : null;
            var nameLabel = suffix == null ? _l["studio.profile.channelName"] : _l.Format("studio.profile.inLanguage", _l["studio.profile.channelName"], suffix);
            var descriptionLabel = suffix == null ? _l["studio.profile.channelDescription"] : _l.Format("studio.profile.inLanguage", _l["studio.profile.channelDescription"], suffix);
            _name.Header = Header(nameLabel, _vm.Changed.Contains(_vm.IsArabic ? "nameAr" : "nameEn"));
            AutomationProperties.SetName(_name, nameLabel);
            _description.Header = Header(descriptionLabel, _vm.Changed.Contains(_vm.IsArabic ? "descriptionAr" : "descriptionEn"));
            AutomationProperties.SetName(_description, descriptionLabel);
            var direction = _vm.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _name.FlowDirection = direction;
            _description.FlowDirection = direction;
            Sync(_name, _vm.Name);
            _name.PlaceholderText = _l["studio.profile.unnamed"];
            _name.IsReadOnly = !edit;
            Problem(_name, _vm.NameRequired && _vm.Name.Trim().Length == 0);
            Sync(_description, _vm.Description);
            _description.PlaceholderText = _l["studio.profile.addDescription"];
            _description.IsReadOnly = !edit;

            Sync(_handle, draft.Handle);
            _handle.IsReadOnly = !edit || _vm.HandleLocked;
            _handle.Header = Header(_l["studio.profile.handle"], _vm.Changed.Contains("handle"));
            AutomationProperties.SetName(_handle, _l["studio.profile.handle"]);
            var handleText = _vm.HandleLocked ? null : _vm.HandleStatusKey is { } hk
                ? (_vm.HandleState == HandleState.Available ? _l.Format(hk, ChannelHandles.Normalize(draft.Handle)) : _l[hk])
                : null;
            Ui.Status(_handleStatus, handleText);
            _handleStatus.Foreground = _vm.HandleState switch
            {
                HandleState.Unavailable => Ui.Brush("SystemFillColorCriticalBrush"),
                HandleState.Available => Ui.Brush("SystemFillColorSuccessBrush"),
                _ => Ui.Brush("TextFillColorSecondaryBrush"),
            };
            Problem(_handle, _vm.HandleState == HandleState.Unavailable);

            RenderImages(draft, edit);
            RenderLinks(draft, edit);

            Sync(_email, draft.ContactEmail);
            _email.IsReadOnly = !edit;
            _email.Header = Header(_l["studio.profile.contactEmail"], _vm.Changed.Contains("contactEmail"));
            AutomationProperties.SetName(_email, _l["studio.profile.contactEmail"]);
            Ui.Status(_emailProblem, _vm.EmailInvalid ? _l["studio.profile.invalidEmail"] : null);
            Sync(_location, draft.Location);
            _location.IsReadOnly = !edit;
            _location.Header = Header(_l["studio.profile.location"], _vm.Changed.Contains("location"));
            AutomationProperties.SetName(_location, _l["studio.profile.location"]);

            Shown(_downloadsHost, _vm.OfflineDownloadsOn);
            _downloads.IsChecked = draft.DefaultAllowDownloads;
            _downloads.IsEnabled = edit;

            RenderBar();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RenderBar()
    {
        var count = _vm.Changed.Count;
        Shown(_bar, count > 0 || _vm.JustSaved || _vm.SaveErrorKey != null);
        string text;
        if (_vm.SaveErrorKey is { } error) text = _l[error];
        else if (count == 0 && _vm.JustSaved) text = _l["studio.profile.saved"];
        else if (count > 0 && !_vm.CanSave && !_vm.IsSaving) text = _l["studio.profile.fixErrors"];
        else text = _l.Plural("studio.profile.unsaved", count);
        _barStatus.Text = text;
        _barStatus.Foreground = _vm.SaveErrorKey != null ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("TextFillColorPrimaryBrush");
        _save.Content = _vm.IsSaving ? _l["studio.profile.saving"] : _l["studio.profile.saveChanges"];
        _save.IsEnabled = count > 0 && _vm.CanSave;
        Shown(_save, count > 0 || _vm.IsSaving);
        Shown(_discard, count > 0);
        _discard.IsEnabled = !_vm.IsSaving;
        Shown(_viewSaved, count == 0 && _vm.JustSaved);
    }

    private void RenderImages(ProfileDraft draft, bool edit)
    {
        var hasCover = draft.CoverUrl.Length > 0 || _vm.CoverPreview != null;
        _coverChange.Content = hasCover ? _l["studio.profile.changeBanner"] : _l["studio.profile.addBanner"];
        Shown(_coverChange, edit && !_vm.UploadingCover);
        Shown(_coverRemove, edit && !_vm.UploadingCover && draft.CoverUrl.Length > 0);
        Shown(_coverUploading, _vm.UploadingCover);
        object? coverKey = (object?)_vm.CoverPreview ?? (draft.CoverUrl.Length > 0 ? draft.CoverUrl : null);
        if (!Equals(coverKey, _coverShown))
        {
            _coverShown = coverKey;
            _cover.Child = null;
            // LanternGlass.Picture: a picture never mirrors in a right-to-left layout
            if (coverKey != null) Ui.Observe(LoadAsync(coverKey, source =>
            {
                if (Equals(_coverShown, coverKey)) _cover.Child = LanternGlass.Picture(source, new CornerRadius(8, 8, 0, 0));
            }), "LoadAsync");
        }

        Shown(_avatarChange, edit && !_vm.UploadingAvatar);
        Shown(_avatarRemove, edit && !_vm.UploadingAvatar && draft.AvatarUrl.Length > 0);
        Shown(_avatarUploading, _vm.UploadingAvatar);
        object? avatarKey = (object?)_vm.AvatarPreview ?? (draft.AvatarUrl.Length > 0 ? draft.AvatarUrl : null);
        if (!Equals(avatarKey, _avatarShown) || _avatar.Children.Count == 0)
        {
            _avatarShown = avatarKey;
            _avatar.Children.Clear();
            var name = draft.NameAr.Trim().Length > 0 && _l.IsRtl ? draft.NameAr : draft.NameEn.Trim().Length > 0 ? draft.NameEn : draft.NameAr;
            _avatar.Children.Add(LanternGlass.Avatar(Initials.For(name), avatarKey as string, 96, person: false));
            if (avatarKey is byte[]) Ui.Observe(LoadAsync(avatarKey, source =>
            {
                if (!Equals(_avatarShown, avatarKey)) return;
                var crop = LanternGlass.Picture(source, new CornerRadius(48));
                crop.Width = crop.Height = 92;
                crop.Margin = new Thickness(2);
                _avatar.Children.Add(crop);
            }), "LoadAsync");
        }
    }

    /// <summary>A picture by its bytes (the crop being uploaded) or address.</summary>
    private static async Task LoadAsync(object source, Action<ImageSource> show)
    {
        try
        {
            if (source is string url)
            {
                show(new BitmapImage(new Uri(url)));
                return;
            }

            var image = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes((byte[])source);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            await image.SetSourceAsync(stream);
            show(image);
        }
        catch (Exception ex) when (ex is UriFormatException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // The tile stays.
        }
    }

    private void RenderLinks(ProfileDraft draft, bool edit)
    {
        var links = draft.Links;
        if (_linkRows.Count != links.Count)
        {
            _links.Children.Clear();
            _linkRows.Clear();
            for (var i = 0; i < links.Count; i++) _links.Children.Add(LinkRow(i));
        }

        for (var i = 0; i < links.Count; i++)
        {
            var (title, url, problem, remove) = _linkRows[i];
            Sync(title, links[i].Title);
            Sync(url, links[i].Url);
            title.IsReadOnly = !edit;
            url.IsReadOnly = !edit;
            Shown(remove, edit);
            Ui.Status(problem, ProfileDraft.IsIncompleteLink(links[i]) ? _l["studio.profile.invalidLinkUrl"] : null);
        }

        Shown(_noLinks, links.Count == 0);
        Shown(_addLink, edit);
        _addLink.IsEnabled = _vm.CanAddLink;
        Mark(_linksHeading, _vm.Changed.Contains("links"));
    }

    private UIElement LinkRow(int index)
    {
        var box = new StackPanel { Spacing = 4 };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBox { PlaceholderText = _l["studio.profile.linkTitle"], MaxLength = ProfileDraft.MaxLinkTitle };
        AutomationProperties.SetName(title, _l["studio.profile.linkTitle"]);
        var url = new TextBox { PlaceholderText = _l["studio.profile.linkUrl"], MaxLength = ProfileDraft.MaxLinkUrl, FlowDirection = FlowDirection.LeftToRight };
        AutomationProperties.SetName(url, _l["studio.profile.linkUrl"]);
        void Changed()
        {
            if (!_syncing) _vm.SetLink(index, title.Text, url.Text);
        }
        title.TextChanged += (_, _) => Changed();
        url.TextChanged += (_, _) => Changed();
        var removeName = _l.Format("studio.profile.removeLink", index + 1);
        var remove = new Button { Content = new SymbolIcon(Symbol.Delete) };
        AutomationProperties.SetName(remove, removeName);
        ToolTipService.SetToolTip(remove, removeName);
        remove.Click += (_, _) => _vm.RemoveLink(index);
        Grid.SetColumn(url, 1);
        Grid.SetColumn(remove, 2);
        row.Children.Add(title);
        row.Children.Add(url);
        row.Children.Add(remove);
        box.Children.Add(row);
        var problem = Ui.Text("");
        problem.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        Ui.Status(problem, null);
        box.Children.Add(problem);
        _linkRows.Add((title, url, problem, remove));
        return box;
    }

    /// <summary>Change picture / Change banner: an image file, then Adjust photo / Adjust cover, then the upload.</summary>
    private async Task PickAsync(ChannelImageKind kind)
    {
        if (await _pick() is { } path) await CropAsync(kind, path);
    }

    /// <summary>Opens the crop dialog on <paramref name="path"/> and uploads what is applied (also the review scene's way in).</summary>
    public async Task<CropDialog?> CropAsync(ChannelImageKind kind, string path, bool wait = true)
    {
        if (_root() is not { } root) return null;
        var dialog = await CropDialog.OpenAsync(_l, kind, path, root);
        if (dialog == null)
        {
            _vm.ImageUnreadable();
            return null;
        }

        var shown = dialog.ShowAsync();
        if (!wait)
        {
            Ui.Observe(shown, "show customization crop");
            return dialog;
        }
        var jpeg = await shown;
        if (jpeg != null) await _vm.UploadImageAsync(kind, jpeg, dialog.Vm.OutputName);
        return dialog;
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
            // The row may not offer Design until the channel's role is known
            for (var i = 0; i < 100 && !Design.Vm.IsAvailable; i++) await Task.Delay(50);
            ShowSection("design");
            return _section == "design" && await Design.RunSceneAsync(scene, demoDesign);
        }

        for (var i = 0; i < 100 && _vm.Load != ProfileLoad.Ready; i++) await Task.Delay(50);
        if (_vm.Load != ProfileLoad.Ready || _vm.Draft == null) return false;
        var image = thumbs is { Length: > 0 } ? System.IO.Path.Combine(thumbs, "thumb-3.jpg") : "";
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
                for (var i = 0; i < 100 && _root() == null; i++) await Task.Delay(25);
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
}

/// <summary>The translation settings card (web ChannelTranslationSettings).</summary>
internal sealed class TranslationCard
{
    private readonly Localizer _l;
    private readonly TranslationSettingsViewModel _vm;
    private readonly TextBlock _failed = Ui.Text("");
    private readonly StackPanel _titles = new() { Spacing = 4 };
    private readonly CheckBox _viewerTitles;
    private readonly TextBlock _titleNote = Ui.Text("");
    private readonly StackPanel _quran = new() { Spacing = 10 };
    private readonly StackPanel _rows = new() { Spacing = 10 };
    private readonly StackPanel _add = new() { Spacing = 4 };
    private bool _syncing;

    public TranslationCard(Localizer l, TranslationSettingsViewModel vm)
    {
        _l = l;
        _vm = vm;
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Ui.Heading(l["studio.translation.title"]));
        body.Children.Add(Ui.Text(l["studio.translation.hint"], dim: true));
        _failed.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        Ui.Status(_failed, null);
        body.Children.Add(_failed);

        _viewerTitles = new CheckBox { Content = l["studio.translation.viewerTitles"] };
        AutomationProperties.SetHelpText(_viewerTitles, l["studio.translation.viewerTitlesHint"]);
        _viewerTitles.Click += (_, _) =>
        {
            if (!_syncing) Ui.Observe(vm.SetViewerTitlesAsync(_viewerTitles.IsChecked == true), "SetViewerTitlesAsync");
        };
        _titles.Children.Add(_viewerTitles);
        var hint = Ui.Text(l["studio.translation.viewerTitlesHint"], dim: true);
        hint.Margin = new Thickness(28, 0, 0, 0);
        _titles.Children.Add(hint);
        _titleNote.Margin = new Thickness(28, 0, 0, 0);
        _titles.Children.Add(_titleNote);
        body.Children.Add(_titles);

        _quran.Children.Add(new Border { Height = 1, Background = Ui.Brush("DividerStrokeColorDefaultBrush") });
        _quran.Children.Add(Ui.Heading(l["studio.translation.quranTitle"]));
        _quran.Children.Add(Ui.Text(l["studio.translation.quranHint"], dim: true));
        _quran.Children.Add(_rows);
        _quran.Children.Add(_add);
        body.Children.Add(_quran);
        Root = LanternGlass.Card(body);

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TranslationSettingsViewModel.Rows)) Rows();
            Render();
        };
        Rows();
        Render();
    }

    public FrameworkElement Root { get; }

    private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private void Render()
    {
        _syncing = true;
        Shown(Root, _vm.IsVisible);
        Ui.Status(_failed, _vm.Failed ? _l["studio.translation.unavailable"] : null);
        Shown(_titles, _vm.TitlesOn && _vm.Settings != null);
        if (_vm.Settings is { } s) _viewerTitles.IsChecked = s.ViewerTitles;
        _viewerTitles.IsEnabled = !_vm.SavingTitles;
        Ui.Status(_titleNote, _vm.TitleNoteKey is { } k ? _l[k] : null);
        _titleNote.Foreground = _vm.TitleNoteIsError ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("TextFillColorSecondaryBrush");
        Shown(_quran, _vm.QuranOn && _vm.Rows != null);
        RenderAdd();
        _syncing = false;
    }

    private void RenderAdd()
    {
        _add.Children.Clear();
        var addable = _vm.Addable;
        if (addable.Count == 0) return;
        var choices = new ComboBox
        {
            Header = _l["studio.translation.addLanguage"],
            PlaceholderText = _l["studio.translation.language"],
            ItemsSource = addable.Select(c => _l["studio.language." + c]).ToList(),
            MinWidth = 220,
        };
        AutomationProperties.SetName(choices, _l["studio.translation.addLanguage"]);
        choices.SelectionChanged += (_, _) =>
        {
            var i = choices.SelectedIndex;
            if (i >= 0 && i < addable.Count) _vm.AddLanguage(addable[i]);
        };
        _add.Children.Add(choices);
    }

    private void Rows()
    {
        _rows.Children.Clear();
        if (_vm.Rows is not { } rows) return;
        foreach (var row in rows) _rows.Children.Add(Row(row));
        rows.CollectionChanged += (_, _) =>
        {
            if (!ReferenceEquals(rows, _vm.Rows)) return;
            _rows.Children.Clear();
            foreach (var r in rows) _rows.Children.Add(Row(r));
            Render();
        };
    }

    private UIElement Row(QuranEditionRow row)
    {
        var card = Ui.Card(6);
        Button? saveButton = null;
        void Fill()
        {
            card.Children.Clear();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var language = new TextBlock { Text = _l[row.LanguageKey], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var source = Ui.Text(_l[row.SourceKey], dim: true);
            Grid.SetColumn(source, 1);
            top.Children.Add(language);
            top.Children.Add(source);
            card.Children.Add(top);
            if (row.Unavailable)
            {
                card.Children.Add(Ui.Text(_l.Format("studio.translation.editionUnavailable", row.Name, _l["studio.translation.unavailable"]), dim: true));
            }
            else
            {
                var line = new Grid { ColumnSpacing = 8 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var editions = row.Editions;
                var choose = new ComboBox
                {
                    Header = _l["studio.translation.edition"],
                    ItemsSource = editions == null ? new List<string> { row.Name } : editions.Select(e => e.Label).ToList(),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = editions != null && !row.Busy,
                };
                AutomationProperties.SetName(choose, _l["studio.translation.edition"] + " — " + _l[row.LanguageKey]);
                choose.SelectedIndex = editions == null ? 0 : editions.ToList().FindIndex(e => e.Id == row.Picked);
                choose.SelectionChanged += (_, _) =>
                {
                    if (row.Editions is not { } list) return;
                    var i = choose.SelectedIndex;
                    if (i >= 0 && i < list.Count && list[i].Id != row.Picked) row.Picked = list[i].Id;
                };
                line.Children.Add(choose);
                var save = Ui.Button(_l["studio.translation.save"], () => row.SaveAsync(), accent: true);
                save.VerticalAlignment = VerticalAlignment.Bottom;
                save.IsEnabled = row.CanSave;
                saveButton = save;
                Grid.SetColumn(save, 1);
                line.Children.Add(save);
                if (row.Source == QuranEditionSource.Channel)
                {
                    var reset = Ui.Button(_l["studio.translation.reset"], () => row.ResetAsync());
                    reset.VerticalAlignment = VerticalAlignment.Bottom;
                    reset.IsEnabled = row.CanReset;
                    Grid.SetColumn(reset, 2);
                    line.Children.Add(reset);
                }

                card.Children.Add(line);
            }

            if (row.NoteKey is { } note)
            {
                var status = Ui.Text(_l[note], dim: !row.NoteIsError);
                if (row.NoteIsError) status.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
                card.Children.Add(status);
            }
        }

        Fill();
        row.PropertyChanged += (_, e) =>
        {
            // Picking an edition only enables Save: the list being picked from stays as it is
            if (e.PropertyName is nameof(QuranEditionRow.Picked) or nameof(QuranEditionRow.CanSave))
            {
                if (saveButton != null) saveButton.IsEnabled = row.CanSave;
                return;
            }

            Fill();
        };
        return card;
    }
}
