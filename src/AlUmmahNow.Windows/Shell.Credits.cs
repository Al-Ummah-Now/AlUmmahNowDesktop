using System.ComponentModel;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Windows;

/// <summary>A video that credits other channels: their pictures and names, and "Channels in this video".</summary>
public sealed partial class Shell
{
    private const double CreditSheetWidth = 460, CreditNameWidth = 420, CreditGap = 5;

    /// <summary>The credit of the page that is there, and whether its list is open (CI's scenarios ask).</summary>
    internal CreditedChannelsViewModel? WatchCredit { get; private set; }
    internal bool CreditSheetOpen { get; private set; }
    private Action? _openCreditSheet;

    /// <summary>Opens the list of the page that is there (CI's scenarios).</summary>
    internal void OpenCreditSheet() => _openCreditSheet?.Invoke();

    /// <summary>Who wrote a comment as the video's channel or as one credited on it, with the badge that says which.</summary>
    private FrameworkElement CommentAuthor(ViewerComment comment)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 220 });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        if (comment.Author != null)
            row.Children.Add(new TextBlock { Text = comment.Author.For(_localizer.Language), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var isCreator = comment.Role == "creator";
        var badge = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Background = isCreator ? ViewerTheme.Brush("Primary", IsDark, HighContrastRole.Highlight) : ViewerTheme.Brush("SurfaceRaised", IsDark, HighContrastRole.Window),
            Child = new TextBlock
            {
                Text = _localizer["collab." + comment.Role], FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = isCreator ? ViewerTheme.Brush("OnPrimary", IsDark, HighContrastRole.HighlightText) : ViewerTheme.Brush("TextPrimary", IsDark, HighContrastRole.Text),
            },
        };
        Grid.SetColumn(badge, 1);
        row.Children.Add(badge);
        return row;
    }

    private CreditedChannelsViewModel CreditedChannels(ChannelCredit credit) => new(credit, _search?.CardActions, _identity, _localizer,
        _search?.Browse != null && _browseNavigation != null ? id => _navigator.Push(new Route.Channel(id)) : null, () => _auth.SignInAsync());

    /// <summary>
    /// The channels' pictures, each tucked behind the one before it. A picture that is only a letter has it in the part
    /// that shows.
    /// </summary>
    private FrameworkElement PictureStack(ChannelCredit credit, int size, bool onVideo = false)
    {
        const int line = 2;
        var covered = Math.Round(size * 0.3);
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var index = 0;
        foreach (var channel in credit.Stack)
        {
            var hidden = index == 0 ? 0 : covered;
            var art = new Grid { Width = size, Height = size };
            art.Children.Add(new TextBlock
            {
                Text = Initials.FirstLetter(channel.Name(_localizer.Language)), FontSize = size * 0.45, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(hidden, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = SystemBrushes.Brush(Colors.White, HighContrastRole.Text),
            });
            if (Uri.TryCreate(channel.AvatarUrl, UriKind.Absolute, out var uri))
                art.Children.Add(new Image { Source = new BitmapImage(uri), Stretch = Stretch.UniformToFill });
            var picture = new Border
            {
                Child = art, CornerRadius = new CornerRadius(size / 2d),
                Background = SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(255, 21, 86, 104), HighContrastRole.Window),
            };
            // A line of the page's colour parts one picture from the next
            var ring = new Border
            {
                Child = picture, Padding = new Thickness(line), CornerRadius = new CornerRadius(size / 2d + line),
                Margin = new Thickness(index == 0 ? -line : -hidden - 2 * line, -line, 0, -line),
                Background = onVideo ? SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(255, 12, 24, 32), HighContrastRole.Window)
                    : ViewerTheme.Brush("Background", IsDark, HighContrastRole.Window),
            };
            Canvas.SetZIndex(ring, ChannelCredit.Pictures - index);
            stack.Children.Add(ring);
            index++;
        }
        return stack;
    }

    private static double TextWidth(TextBlock like, string text)
    {
        var probe = new TextBlock { Text = text, FontSize = like.FontSize, FontWeight = like.FontWeight, FontFamily = like.FontFamily };
        probe.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(probe.DesiredSize.Width);
    }

    /// <summary>
    /// The names on one line: the first may be cut, "and 3 more" never is, and the second of two is there only while it is
    /// whole.
    /// </summary>
    private Grid CreditNames(ChannelCredit credit, Func<TextBlock> line)
    {
        var text = credit.Text(_localizer);
        var first = line();
        var rest = line();
        first.Text = text.First;
        first.TextTrimming = TextTrimming.CharacterEllipsis;
        rest.Text = text.More;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CreditGap, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(first);
        row.Children.Add(rest);
        // The room of one line of either script, as any card's channel line has
        var names = InRoom(new TextBlock { FontSize = first.FontSize }, 1);
        names.VerticalAlignment = VerticalAlignment.Center;
        names.HorizontalAlignment = HorizontalAlignment.Stretch;
        names.Children.Add(row);
        names.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            var whole = TextWidth(first, text.First) + CreditGap;
            rest.Text = text.Rest(both => whole + TextWidth(rest, both) <= width);
            first.MaxWidth = Math.Max(0, width - CreditGap - TextWidth(rest, rest.Text));
        };
        return names;
    }

    /// <summary>A card's channel line, with the pictures before the names.</summary>
    private FrameworkElement CreditLine(ChannelCredit credit) =>
        PicturesAndNames(PictureStack(credit, 22), CreditNames(credit, () => new TextBlock().Dim(0.75)), 7);

    private static Grid PicturesAndNames(FrameworkElement pictures, FrameworkElement names, double gap)
    {
        var row = new Grid { ColumnSpacing = gap };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(pictures);
        Grid.SetColumn(names, 1);
        row.Children.Add(names);
        return row;
    }

    /// <summary>
    /// The channel row of a credited video: the first name over the others, and one Subscribe. Both open the list, where
    /// each channel has its own.
    /// </summary>
    private FrameworkElement BuildCredit(ChannelCredit credit)
    {
        var model = WatchCredit = CreditedChannels(credit);
        var text = model.Text;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = text.First, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Left,
        });
        var rest = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Left }.Dim(0.75);
        rest.Text = text.Rest(both => TextWidth(rest, both) <= CreditNameWidth);
        words.Children.Add(rest);

        var open = _openCreditSheet = () => CrashLog.Observe(ShowCreditedChannelsAsync(model), "show a video's channels");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        content.Children.Add(PictureStack(credit, 40));
        content.Children.Add(words);
        row.Children.Add(CreditLink(content, text.Line, open));
        if (model.HasSubscribe) row.Children.Add(CreditSubscribe(model, open));
        LoadCredit(model);
        return row;
    }

    /// <summary>The same over a Short: one line, on the video.</summary>
    private FrameworkElement BuildShortCredit(ChannelCredit credit)
    {
        var model = WatchCredit = CreditedChannels(credit);
        var open = _openCreditSheet = () => CrashLog.Observe(ShowCreditedChannelsAsync(model), "show a video's channels");
        var names = CreditNames(credit, () => new TextBlock { Foreground = SystemBrushes.Brush(Colors.White, HighContrastRole.Text) });
        var link = CreditLink(PicturesAndNames(PictureStack(credit, 28, onVideo: true), names, 8), model.Text.Line, open);
        link.HorizontalAlignment = HorizontalAlignment.Stretch;
        link.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(link);
        if (model.HasSubscribe)
        {
            var subscribe = CreditSubscribe(model, open);
            Grid.SetColumn(subscribe, 1);
            row.Children.Add(subscribe);
        }
        LoadCredit(model);
        return row;
    }

    private void LoadCredit(CreditedChannelsViewModel model)
    {
        var left = new CancellationTokenSource();
        _unbind += () =>
        {
            left.Cancel();
            if (ReferenceEquals(WatchCredit, model)) (WatchCredit, _openCreditSheet) = (null, null);
        };
        CrashLog.Observe(model.LoadAsync(left.Token), "load channel subscriptions");
    }

    private Button CreditLink(FrameworkElement content, string label, Action open)
    {
        var link = new Button
        {
            Name = ChannelLinkName, Content = content, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(-8, 0, -8, 0),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        AutomationName(link, label);
        ToolTipService.SetToolTip(link, _localizer["collab.openChannels"]);
        link.Click += (_, _) => open();
        return link;
    }

    /// <summary>Subscribe with a chevron: it opens the list, and says Subscribed once the viewer follows them all.</summary>
    private Button CreditSubscribe(CreditedChannelsViewModel model, Action open)
    {
        var bell = new FontIcon { Glyph = "\uEA8F", FontSize = 14 };
        var label = new TextBlock();
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(bell);
        content.Children.Add(label);
        content.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 11 });
        var button = new Button { Name = SubscribeName, Content = content, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(button, _localizer["collab.openChannels"]);
        button.Click += (_, _) => open();

        void Sync(object? sender, PropertyChangedEventArgs e)
        {
            label.Text = model.SubscribeText;
            bell.Visibility = Shown(model.FollowsAll);
            if (model.FollowsAll) button.ClearValue(FrameworkElement.StyleProperty);
            else button.Style = ViewerTheme.AccentButton;
            AutomationName(button, model.SubscribeText);
        }

        model.PropertyChanged += Sync;
        _unbind += () => model.PropertyChanged -= Sync;
        Sync(null, new PropertyChangedEventArgs(null));
        return button;
    }

    /// <summary>"Channels in this video": each with its own Subscribe.</summary>
    private async Task ShowCreditedChannelsAsync(CreditedChannelsViewModel model)
    {
        if (CreditSheetOpen || _root.XamlRoot is not { } root) return;
        var list = new StackPanel { Width = CreditSheetWidth };
        var dialog = new ContentDialog
        {
            FlowDirection = _localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            RequestedTheme = IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Title = model.Title,
            Content = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 14, 0), Margin = new Thickness(0, 0, -14, 0) },
            CloseButtonText = _localizer["common.close"],
            DefaultButton = ContentDialogButton.Close,
        };
        Action? unbind = null;
        foreach (var row in model.Rows)
        {
            if (list.Children.Count > 0)
                list.Children.Add(new Border { Height = 1, Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });
            list.Children.Add(CreditedRow(row, dialog.Hide, ref unbind));
        }
        // The page may be left with the list open, by a channel's link or the sign-in it asks for
        _unbind += dialog.Hide;
        CreditSheetOpen = true;
        try
        {
            await DialogAvailability.ShowAsync(dialog, root);
        }
        finally
        {
            CreditSheetOpen = false;
            _unbind -= dialog.Hide;
            unbind?.Invoke();
        }
    }

    private FrameworkElement CreditedRow(CreditedChannelRow channel, Action close, ref Action? unbind)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = channel.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2, TextTrimming = TextTrimming.WordEllipsis };
        ToolTipService.SetToolTip(name, channel.Name);
        var count = new TextBlock { FontSize = 13 }.Dim(0.75);
        var error = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = ViewerTheme.Brush("ErrorText", IsDark, HighContrastRole.Text) };
        foreach (var line in new[] { name, count, error }) words.Children.Add(line);
        FrameworkElement identity = PicturesAndNames(ViewerAvatar(channel.Name, channel.Channel.AvatarUrl, 44), words, 12);
        if (channel.CanOpen)
        {
            var link = new Button
            {
                Content = identity, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(-8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            };
            AutomationName(link, channel.Name);
            link.Click += (_, _) =>
            {
                close();
                channel.Open();
            };
            identity = link;
        }

        var row = new Grid { ColumnSpacing = 16, MinHeight = 56, Margin = new Thickness(0, 6, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(identity);
        var subscribe = new Button { VerticalAlignment = VerticalAlignment.Center };
        subscribe.Click += (_, _) => CrashLog.Observe(channel.ToggleAsync(), "change channel subscription");
        FrameworkElement? end = channel.IsOwn ? new TextBlock { Text = _localizer["collab.yourChannel"], VerticalAlignment = VerticalAlignment.Center }.Dim(0.75)
            : channel.CanSubscribe ? subscribe : null;
        if (end != null)
        {
            Grid.SetColumn(end, 1);
            row.Children.Add(end);
        }

        void Sync(object? sender, PropertyChangedEventArgs e)
        {
            count.Text = channel.SubscribersText;
            count.Visibility = Shown(channel.SubscribersText.Length > 0);
            error.Text = channel.ErrorText;
            error.Visibility = Shown(channel.Failed);
            subscribe.Content = channel.SubscribeText;
            subscribe.IsEnabled = !channel.IsBusy;
            if (channel.IsSubscribed == true) subscribe.ClearValue(FrameworkElement.StyleProperty);
            else subscribe.Style = ViewerTheme.AccentButton;
            AutomationName(subscribe, channel.SubscribeLabel);
        }

        channel.PropertyChanged += Sync;
        unbind += () => channel.PropertyChanged -= Sync;
        Sync(null, new PropertyChangedEventArgs(null));
        return row;
    }
}
