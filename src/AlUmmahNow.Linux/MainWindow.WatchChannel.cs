using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

/// <summary>The channel row under the video's title: logo, name over its subscriber count, Subscribe.</summary>
public sealed partial class MainWindow
{
    // The player's keys (Space, arrows) leave these buttons alone while they have the focus
    private const string ChannelActionClass = "watch-channel-action";

    /// <summary>The row of the page that is there (CI's scenarios ask).</summary>
    public WatchChannelViewModel? WatchChannel { get; private set; }

    private WatchChannelViewModel WatchChannelOf(WatchViewModel vm) => new(vm.Video!, _search?.CardActions, _identity, _localizer,
        _search?.Browse != null && _browseNavigation != null ? id => _navigator.Push(new Route.Channel(id)) : null, () => _auth.SignInAsync());

    /// <param name="isShort">Under a Short: without the logo.</param>
    private Gtk.Widget BuildWatchChannel(WatchViewModel vm, bool isShort = false)
    {
        var channel = WatchChannel = WatchChannelOf(vm);
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        words.SetValign(Gtk.Align.Center);
        var name = Gtk.Label.New(channel.Name);
        name.SetHalign(Gtk.Align.Start);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetMaxWidthChars(48);
        name.AddCssClass("heading");
        words.Append(name);
        var count = Gtk.Label.New(" ");
        count.SetHalign(Gtk.Align.Start);
        count.AddCssClass("dim-label");
        count.AddCssClass("caption");
        if (channel.HasChannel) words.Append(count);

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.Append(ChannelLink(channel, isShort ? 0 : 40, words));
        var subscribe = Gtk.Button.New();
        subscribe.SetValign(Gtk.Align.Center);
        subscribe.AddCssClass(ChannelActionClass);
        subscribe.OnClicked += (_, _) => _ = channel.ToggleAsync();
        if (channel.CanSubscribe) row.Append(subscribe);
        var error = Gtk.Label.New("");
        error.SetWrap(true);
        error.SetXalign(0);
        error.AddCssClass("watch-channel-error");
        row.Append(error);

        void Sync(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // A blank line until the count comes, so the row does not move
            count.SetText(channel.SubscribersText.Length > 0 ? channel.SubscribersText : " ");
            subscribe.SetLabel(channel.SubscribeText);
            subscribe.SetSensitive(!channel.IsBusy);
            if (channel.IsSubscribed) subscribe.RemoveCssClass("suggested-action");
            else subscribe.AddCssClass("suggested-action");
            error.SetText(channel.ErrorText);
            error.SetVisible(channel.Failed);
        }

        var left = new CancellationTokenSource();
        channel.PropertyChanged += Sync;
        _unbindWatch += () =>
        {
            channel.PropertyChanged -= Sync;
            left.Cancel();
        };
        Sync(null, new System.ComponentModel.PropertyChangedEventArgs(null));
        _ = channel.LoadAsync(left.Token);
        return row;
    }

    /// <summary>The logo and what stands beside it, as one button to the channel's page where there is one.</summary>
    /// <param name="size">The logo's; 0 for none.</param>
    private Gtk.Widget ChannelLink(WatchChannelViewModel channel, int size, Gtk.Widget beside)
    {
        var content = Gtk.Box.New(Gtk.Orientation.Horizontal, size > 30 ? 12 : 6);
        if (size > 0) content.Append(ViewerAvatar(channel.Name, channel.AvatarUrl, size));
        content.Append(beside);
        if (!channel.CanOpen) return content;
        var link = Gtk.Button.New();
        link.AddCssClass("flat");
        link.AddCssClass(ChannelActionClass);
        link.SetChild(content);
        AccessibleName.Set(link, channel.Name);
        link.OnClicked += (_, _) => channel.Open();
        return link;
    }
}
