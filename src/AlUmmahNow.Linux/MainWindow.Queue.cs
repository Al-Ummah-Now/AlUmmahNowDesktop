using AlUmmahNow.App.ViewModels;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private bool _advancingQueue;
    private Action<string>? _showQueueMessage;

    private Gtk.Widget BuildQueuePlayer(Route.PlaybackQueue queue, Gtk.Widget watch)
    {
        var panel = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        controls.SetMarginStart(16);
        controls.SetMarginEnd(16);
        controls.Append(ExploreHeading(queue.Title.For(_localizer.Language)));
        var prev = SearchButton(_localizer["viewer.queue.previous"], () => GoBackInQueue(queue));
        prev.SetSensitive(queue.Index > 0);
        controls.Append(prev);
        var next = SearchButton(_localizer["viewer.queue.next"], () => _ = AdvanceQueueAsync(queue));
        next.SetSensitive(_search?.CanAdvance(queue) == true);
        controls.Append(next);
        var message = Gtk.Label.New("");
        message.SetWrap(true);
        _showQueueMessage = key => message.SetText(_localizer[key]);
        controls.Append(message);
        panel.Append(controls);
        panel.Append(watch);
        return panel;
    }

    private void GoBackInQueue(Route.PlaybackQueue queue)
    {
        if (queue.Index > 0) _navigator.Replace(queue.At(queue.Index - 1));
    }

    private Gtk.Button? SubscribeButton(string id)
    {
        if (_search?.CardActions is not { } actions || _identity?.CanSubscribeTo(id) == false) return null;
        return CardAction("viewer.card.subscribe", async token =>
            await actions.ToggleSubscriptionAsync(id, token) ? "viewer.card.subscribed" : "viewer.card.subscribe");
    }

    private Gtk.Button CardAction(string label, Func<CancellationToken, Task<string>> action)
    {
        var button = Gtk.Button.NewWithLabel(_localizer[label]);
        button.OnClicked += (_, _) => _ = Run();
        return button;

        async Task Run()
        {
            button.SetSensitive(false);
            try { button.SetLabel(_localizer[await action(CancellationToken.None)]); }
            catch (AuthRequiredException) { await _auth.SignInAsync(); }
            catch (CatalogException) { button.SetLabel(_localizer["viewer.explore.error"]); }
            finally { button.SetSensitive(true); }
        }
    }

    private string FormatShortCount(long? count) =>
        count is { } value ? _localizer.Compact(value, spellOutMillion: true) : "";

    private void OnQueuePlayerStateChanged(object? sender, EventArgs e)
    {
        if (_player.State != PlayerState.Ended || _navigator.Current is not Route.PlaybackQueue queue) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            if (!ReferenceEquals(_navigator.Current, queue)) return false;
            if (queue.Repeats) _watch?.Reopen();
            else _ = AdvanceQueueAsync(queue);
            return false;
        });
    }

    private async Task AdvanceQueueAsync(Route.PlaybackQueue queue)
    {
        if (_advancingQueue || _search == null) return;
        _advancingQueue = true;
        try
        {
            if (!await _search.AdvanceAsync(queue) && ReferenceEquals(_navigator.Current, queue)) Stopped(_search.StoppedKey(queue));
        }
        catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
        {
            if (ReferenceEquals(_navigator.Current, queue)) Stopped("viewer.explore.error");
        }
        finally { _advancingQueue = false; }

        // Said in the app, and nothing more plays in the small window
        void Stopped(string message)
        {
            if (_player.State == PlayerState.Ended) _watch?.Pip.Return();
            _showQueueMessage?.Invoke(message);
        }
    }
}
