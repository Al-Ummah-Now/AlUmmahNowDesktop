using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Contrast;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Windows;

/// <summary>
/// Act as: the account button shows the acting identity's avatar and opens the one menu where it is
/// chosen (the person with "Personal", then the channels with "Channel"). Action UIs only show the
/// acting avatar, never a picker (owner rule).
/// </summary>
public sealed partial class Shell
{
    private ViewerIdentityViewModel? _identity;

    /// <summary>Uses <paramref name="identity"/> for the account menu and the comment box.</summary>
    public void UseIdentity(ViewerIdentityViewModel identity)
    {
        _identity = identity;
        identity.Changed += (_, _) => Render();
    }

    internal ViewerIdentityViewModel? Identity => _identity;

    private FrameworkElement? BuildIdentityButton()
    {
        if (_identity?.Current is not { } current) return null;
        var flyout = new Flyout
        {
            Placement = _localizer.IsRtl ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        var menu = new StackPanel { Spacing = 2, MinWidth = 280, MaxWidth = 360 };
        var heading = new TextBlock { Text = _localizer[ActingAs.HeadingKey], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 6) };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        menu.Children.Add(heading.Dim(0.8));
        foreach (var row in _identity.Rows) menu.Children.Add(IdentityMenuRow(row, flyout));
        menu.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });
        var signOut = new Button
        {
            Content = _localizer["auth.signOut"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 8, 10, 8),
        };
        signOut.Click += (_, _) =>
        {
            flyout.Hide();
            _auth.SignOut();
        };
        menu.Children.Add(signOut);
        flyout.Content = menu;

        var button = new Button
        {
            Content = ActingAvatar(current, 30),
            Flyout = flyout,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(18),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationName(button, _identity.CurrentName);
        AutomationProperties.SetAutomationId(button, "IdentityMenu");
        ToolTipService.SetToolTip(button, current.AccessibleName);
        if (DemoHooks.Automation == "act-as-menu") button.Loaded += (_, _) => flyout.ShowAt(button);
        return button;
    }

    private Button IdentityMenuRow(IdentityRow row, Flyout flyout)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(ActingAvatar(row, 32));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = row.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = row.Tag, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }.Dim(0.75));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (row.IsActive)
        {
            var check = new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }

        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(row.IsActive ? 1 : 0),
            Background = row.IsActive
                ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        AutomationName(button, row.AccessibleName);
        AutomationProperties.SetAutomationId(button, "Identity_" + row.Id);
        button.Click += (_, _) =>
        {
            flyout.Hide();
            _identity?.Choose(row);
        };
        return button;
    }

    /// <summary>The identity's photo or logo, else its initials; the name is read by the control around it.</summary>
    private static FrameworkElement ActingAvatar(IdentityRow row, double size)
    {
        var picture = new PersonPicture { Width = size, Height = size, Initials = row.Initials ?? "", DisplayName = row.Name };
        if (Uri.TryCreate(row.AvatarUrl, UriKind.Absolute, out var url)) picture.ProfilePicture = new BitmapImage(url) { DecodePixelWidth = (int)(size * 2) };
        AutomationProperties.SetAccessibilityView(picture, AccessibilityView.Raw);
        return picture;
    }

    /// <summary>
    /// The comment box under a video's comments: the acting avatar (named "Acting as …" for screen
    /// readers), the text and Comment. Signed out, a Sign in button instead. No identity picker here.
    /// </summary>
    private FrameworkElement CommentComposer(string videoId, IViewerCardActions actions, Func<Task> reload)
    {
        if (!_auth.IsSignedIn || _identity?.Current is not { } current)
        {
            var signIn = new Button { Content = _localizer["viewer.comment.signIn"], HorizontalAlignment = HorizontalAlignment.Stretch };
            signIn.Click += (_, _) => CrashLog.Observe(_auth.SignInAsync(), "sign in to comment");
            return signIn;
        }

        var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var avatar = ActingAvatar(current, 32);
        // The avatar itself is named here: it is the only sign of who comments
        AutomationProperties.SetAccessibilityView(avatar, AccessibilityView.Content);
        AutomationName(avatar, _identity.CurrentName);
        ToolTipService.SetToolTip(avatar, current.AccessibleName);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(avatar);
        var text = new TextBox { PlaceholderText = _localizer["viewer.comment.placeholder"], MaxLength = 2000, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false };
        AutomationName(text, _localizer["viewer.comment.placeholder"]);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var post = new Button { Content = _localizer["viewer.comment.post"], Style = ViewerTheme.AccentButton, IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(post, 2);
        row.Children.Add(post);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        text.TextChanged += (_, _) => post.IsEnabled = text.Text.Trim().Length > 0;
        post.Click += (_, _) => CrashLog.Observe(PostAsync(), "post viewer comment");
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(row);
        box.Children.Add(status);
        return box;

        async Task PostAsync()
        {
            post.IsEnabled = false;
            status.Visibility = Visibility.Collapsed;
            try
            {
                await actions.PostCommentAsync(videoId, text.Text, CancellationToken.None);
                text.Text = "";
                await reload();
            }
            catch (AuthRequiredException) { await _auth.SignInAsync(); }
            catch (CatalogException)
            {
                status.Text = _localizer["viewer.comment.failed"];
                status.Visibility = Visibility.Visible;
                post.IsEnabled = text.Text.Trim().Length > 0;
            }
        }
    }
}
