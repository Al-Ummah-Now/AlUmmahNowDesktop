using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

/// <summary>
/// Act as: the account button shows the acting identity's avatar and opens the one menu where it is
/// chosen (the person with "Personal", then the channels with "Channel"), and where accounts are
/// switched, added and signed out. Action UIs only show the
/// acting avatar, never a picker (owner rule).
/// </summary>
public sealed partial class MainWindow
{
    private ViewerIdentityViewModel? _identity;

    /// <summary>Uses <paramref name="identity"/> for the account menu and the comment box.</summary>
    public void UseIdentity(ViewerIdentityViewModel identity)
    {
        _identity = identity;
        identity.Changed += (_, _) => Render();
    }

    private Gtk.Widget? BuildIdentityButton()
    {
        if (_identity?.Current is not { } current) return null;
        var menu = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        menu.SetSizeRequest(280, -1);
        menu.SetMarginTop(6);
        menu.SetMarginBottom(6);
        menu.SetMarginStart(6);
        menu.SetMarginEnd(6);
        menu.Append(MenuHeading(_localizer[ActingAs.HeadingKey]));
        var popover = Gtk.Popover.New();
        foreach (var row in _identity.Rows) menu.Append(IdentityMenuRow(row, popover, row.AccessibleName, () => _identity?.Choose(row)));
        var separator = Gtk.Separator.New(Gtk.Orientation.Horizontal);
        separator.SetMarginTop(6);
        separator.SetMarginBottom(6);
        menu.Append(separator);
        // Places to go, not who to act as: no check mark, and an arrow that says they open
        if (_search?.Browse != null)
        {
            foreach (var (heading, channels) in _identity.ChannelGroups)
            {
                menu.Append(MenuHeading(_localizer[heading]));
                foreach (var row in channels) menu.Append(IdentityMenuRow(row, popover, row.AccessibleName, () => _navigator.Push(new Route.Channel(row.Id)), opens: true));
                var line = Gtk.Separator.New(Gtk.Orientation.Horizontal);
                line.SetMarginTop(6);
                line.SetMarginBottom(6);
                menu.Append(line);
            }
        }

        if (_identity.OtherAccounts is { Count: > 0 } others)
        {
            menu.Append(MenuHeading(_localizer[IdentityMenu.AccountsHeadingKey]));
            foreach (var row in others) menu.Append(IdentityMenuRow(row, popover, _localizer.Format("studio.shell.switchTo", row.AccessibleName), () => _ = _auth.SwitchAsync(row.Id)));
        }

        if (_auth.CanAddAccount) menu.Append(MenuAction(_localizer["studio.shell.addAccount"], popover, () => _ = _auth.AddAccountAsync()));
        menu.Append(MenuAction(_identity.SignOutText, popover, _auth.SignOut));
        // Many channels scroll inside the menu rather than run off the window
        var list = Gtk.ScrolledWindow.New();
        list.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        list.SetPropagateNaturalHeight(true);
        list.SetMaxContentHeight(600);
        list.SetChild(menu);
        popover.SetChild(list);

        var button = Gtk.MenuButton.New();
        button.SetChild(ViewerAvatar(current.Initials ?? current.Name, current.AvatarUrl, 28));
        button.AddCssClass("flat");
        button.AddCssClass("circular");
        button.SetPopover(popover);
        button.SetTooltipText(current.AccessibleName);
        AccessibleName.Set(button, _identity.CurrentName);
        if (DemoHooks.Automation is "act-as-menu" or "accounts-menu" or "your-channels") button.OnMap += (_, _) => button.Popup();
        return button;
    }

    private static Gtk.Widget MenuHeading(string text)
    {
        var heading = Gtk.Label.New(text);
        heading.SetXalign(0);
        heading.AddCssClass("heading");
        heading.AddCssClass("dim-label");
        heading.SetMarginStart(8);
        heading.SetMarginEnd(8);
        heading.SetMarginBottom(4);
        heading.AccessibleRole = Gtk.AccessibleRole.Heading;
        return heading;
    }

    private static Gtk.Widget MenuAction(string text, Gtk.Popover popover, Action run)
    {
        var button = Gtk.Button.NewWithLabel(text);
        button.AddCssClass("flat");
        if (button.GetChild() is Gtk.Label label)
        {
            label.SetXalign(0);
            label.SetEllipsize(Pango.EllipsizeMode.End);
        }

        button.OnClicked += (_, _) =>
        {
            popover.Popdown();
            run();
        };
        return button;
    }

    private Gtk.Widget IdentityMenuRow(IdentityRow row, Gtk.Popover popover, string accessibleName, Action choose, bool opens = false)
    {
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        line.Append(ViewerAvatar(row.Initials ?? row.Name, row.AvatarUrl, 32));
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        text.SetHexpand(true);
        text.SetValign(Gtk.Align.Center);
        var name = Gtk.Label.New(row.Name);
        name.AddCssClass("heading");
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetXalign(0);
        text.Append(name);
        var tag = Gtk.Label.New(row.Tag);
        tag.AddCssClass("caption");
        tag.AddCssClass("dim-label");
        tag.SetEllipsize(Pango.EllipsizeMode.End);
        tag.SetXalign(0);
        if (row.Tag.Length > 0) text.Append(tag);
        line.Append(text);
        if (opens) line.Append(Gtk.Image.NewFromIconName("aun-pan-end-symbolic"));
        if (row.IsActive) line.Append(Gtk.Image.NewFromIconName("aun-object-select-symbolic"));

        var button = Gtk.Button.New();
        button.SetChild(line);
        button.AddCssClass("flat");
        AccessibleName.Set(button, accessibleName);
        button.OnClicked += (_, _) =>
        {
            popover.Popdown();
            choose();
        };
        return button;
    }

    /// <summary>Why the last comment was not posted (CI scenes).</summary>
    internal string? CommentProblem { get; private set; }

    /// <summary>
    /// The comment box under a video's comments: the acting avatar (named "Acting as …" for screen
    /// readers), the text and Comment. Signed out, a Sign in button instead. No identity picker here.
    /// </summary>
    private Gtk.Widget CommentComposer(string videoId, IViewerCardActions actions, Func<Task> reload)
    {
        if (!_auth.IsSignedIn || _identity?.Current is not { } current)
        {
            var signIn = Gtk.Button.NewWithLabel(_localizer["viewer.comment.signIn"]);
            signIn.OnClicked += async (_, _) => await _auth.SignInAsync();
            return signIn;
        }

        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        row.SetMarginTop(8);
        var avatar = ViewerAvatar(current.Initials ?? current.Name, current.AvatarUrl, 32);
        avatar.SetValign(Gtk.Align.Center);
        avatar.SetTooltipText(current.AccessibleName);
        avatar.AccessibleRole = Gtk.AccessibleRole.Img;
        AccessibleName.Set(avatar, _identity.CurrentName);
        row.Append(avatar);
        var text = Gtk.Entry.New();
        text.SetPlaceholderText(_localizer["viewer.comment.placeholder"]);
        text.SetMaxLength(2000);
        text.SetHexpand(true);
        AccessibleName.Set(text, _localizer["viewer.comment.placeholder"]);
        row.Append(text);
        var post = Gtk.Button.NewWithLabel(_localizer["viewer.comment.post"]);
        post.AddCssClass("suggested-action");
        post.SetSensitive(false);
        row.Append(post);
        var status = Gtk.Label.New("");
        status.SetWrap(true);
        status.SetVisible(false);
        text.OnChanged += (_, _) => post.SetSensitive(text.GetText().Trim().Length > 0);
        var sender = new CommentSender(actions);
        post.OnClicked += (_, _) => _ = PostAsync();
        if (AlUmmahNow.App.Demo.DemoHooks.Automation == "comment-too-often")
        {
            text.SetText(_localizer.Language == "ar" ? "جزاكم الله خيرًا على هذه التلاوة." : "Thank you for sharing this recitation.");
            _ = PostAsync();
        }
        box.Append(row);
        box.Append(status);
        return box;

        async Task PostAsync()
        {
            post.SetSensitive(false);
            status.SetVisible(false);
            try
            {
                var problem = CommentProblem = await sender.SendAsync(videoId, text.GetText());
                if (problem == null)
                {
                    text.SetText("");
                    await reload();
                    return;
                }
                status.SetText(_localizer[problem]);
                status.SetVisible(true);
                post.SetSensitive(text.GetText().Trim().Length > 0);
            }
            catch (AuthRequiredException) { await _auth.SignInAsync(); }
        }
    }
}
