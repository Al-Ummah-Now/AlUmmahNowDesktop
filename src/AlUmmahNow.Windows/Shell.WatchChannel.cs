using System.ComponentModel;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.Updates.Views;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Windows;

/// <summary>The channel row under the video's title: logo, name over its subscriber count, Subscribe.</summary>
public sealed partial class Shell
{
    // The player's keys (Space, arrows) leave these two alone while they have the focus
    private const string ChannelLinkName = "WatchChannelLink", SubscribeName = "WatchSubscribe";

    /// <summary>The row of the page that is there (CI's scenarios ask).</summary>
    internal WatchChannelViewModel? WatchChannel { get; private set; }

    private WatchChannelViewModel WatchChannelOf(WatchViewModel vm) => new(vm.Video!, _search?.CardActions, _identity, _localizer,
        _search?.Browse != null && _browseNavigation != null ? id => _navigator.Push(new Route.Channel(id)) : null, () => _auth.SignInAsync());

    /// <param name="isNarrow">Under a Short: without the logo, and the name is cut before Subscribe leaves the video's width.</param>
    private FrameworkElement BuildWatchChannel(WatchViewModel vm, bool isNarrow = false)
    {
        var channel = WatchChannel = WatchChannelOf(vm);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = channel.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480,
        };
        words.Children.Add(name);
        var count = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }.Dim(0.75);
        if (channel.HasChannel) words.Children.Add(count);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(ChannelLink(channel, isNarrow ? 0 : 40, words));
        var subscribe = new Button { Name = SubscribeName, VerticalAlignment = VerticalAlignment.Center };
        subscribe.Click += (_, _) => CrashLog.Observe(channel.ToggleAsync(), "change channel subscription");
        if (channel.CanSubscribe) row.Children.Add(subscribe);
        var error = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 280,
            Foreground = ViewerTheme.Brush("ErrorText", IsDark, HighContrastRole.Text),
        };
        if (!isNarrow) row.Children.Add(error);

        void Sync(object? sender, PropertyChangedEventArgs e)
        {
            // A blank line until the count comes, so the row does not move
            count.Text = channel.SubscribersText.Length > 0 ? channel.SubscribersText : " ";
            subscribe.Content = channel.SubscribeText;
            subscribe.IsEnabled = !channel.IsBusy;
            if (channel.IsSubscribed) subscribe.ClearValue(FrameworkElement.StyleProperty);
            else subscribe.Style = ViewerTheme.AccentButton;
            error.Text = channel.ErrorText;
            error.Visibility = channel.Failed ? Visibility.Visible : Visibility.Collapsed;
        }

        var left = new CancellationTokenSource();
        channel.PropertyChanged += Sync;
        _unbind += () =>
        {
            channel.PropertyChanged -= Sync;
            left.Cancel();
        };
        Sync(null, new PropertyChangedEventArgs(null));
        CrashLog.Observe(channel.LoadAsync(left.Token), "load channel subscription");
        if (!isNarrow) return row;
        var all = new StackPanel { Spacing = 4 };
        all.Children.Add(row);
        all.Children.Add(error);
        // The gap and the link's own edges
        void Fit() => name.MaxWidth = count.MaxWidth = Math.Max(48, all.ActualWidth - 12 - 4 - subscribe.ActualWidth);
        all.SizeChanged += (_, _) => Fit();
        subscribe.SizeChanged += (_, _) => Fit();
        return all;
    }

    /// <summary>The logo and what stands beside it, as one button to the channel's page where there is one.</summary>
    /// <param name="size">The logo's; 0 for none.</param>
    private static FrameworkElement ChannelLink(WatchChannelViewModel channel, int size, FrameworkElement beside)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = size > 30 ? 12 : 6 };
        if (size > 0) content.Children.Add(ViewerAvatar(channel.Name, channel.AvatarUrl, size));
        content.Children.Add(beside);
        if (!channel.CanOpen) return content;
        // The padding is for the highlight under the pointer: the logo stays in line with the title
        var link = new Button
        {
            Name = ChannelLinkName, Content = content, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(-8, 0, -8, 0),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        AutomationName(link, channel.Name);
        link.Click += (_, _) => channel.Open();
        return link;
    }
}
