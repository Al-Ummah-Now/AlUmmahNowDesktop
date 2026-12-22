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

    private WatchChannelViewModel WatchChannelOf(WatchViewModel vm) => new(vm.Video!, _search?.CardActions, _auth.Subject, _localizer,
        _search?.Browse != null && _browseNavigation != null ? id => _navigator.Push(new Route.Channel(id)) : null, () => _auth.SignInAsync());

    private FrameworkElement BuildWatchChannel(WatchViewModel vm)
    {
        var channel = WatchChannel = WatchChannelOf(vm);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = channel.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480,
        });
        var count = new TextBlock { FontSize = 13 }.Dim(0.75);
        if (channel.HasChannel) words.Children.Add(count);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(ChannelLink(channel, 40, words));
        var subscribe = new Button { Name = SubscribeName, VerticalAlignment = VerticalAlignment.Center };
        subscribe.Click += (_, _) => CrashLog.Observe(channel.ToggleAsync(), "change channel subscription");
        if (channel.CanSubscribe) row.Children.Add(subscribe);
        var error = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 280,
            Foreground = ViewerTheme.Brush("ErrorText", IsDark, HighContrastRole.Text),
        };
        row.Children.Add(error);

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
        return row;
    }

    /// <summary>The logo and what stands beside it, as one button to the channel's page where there is one.</summary>
    private static FrameworkElement ChannelLink(WatchChannelViewModel channel, int size, FrameworkElement beside)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = size > 30 ? 12 : 6 };
        content.Children.Add(ViewerAvatar(channel.Name, channel.AvatarUrl, size));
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
