using AlUmmahNow.App.ViewModels;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private bool _advancingQueue;
    private Action<string>? _showQueueMessage;

    private FrameworkElement BuildQueuePlayer(Route.PlaybackQueue queue, FrameworkElement watch)
    {
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(16, 0, 16, 0) };
        controls.Children.Add(ExploreHeading(queue.Title.For(_localizer.Language)));
        var prev = SearchButton(_localizer["viewer.queue.previous"], () => GoBackInQueue(queue));
        prev.IsEnabled = queue.Index > 0;
        controls.Children.Add(prev);
        var next = SearchButton(_localizer["viewer.queue.next"], () => CrashLog.Observe(AdvanceQueueAsync(queue), "advance viewer queue"));
        next.IsEnabled = _search?.CanAdvance(queue) == true;
        controls.Children.Add(next);
        var message = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _showQueueMessage = key => message.Text = _localizer[key];
        controls.Children.Add(message);
        panel.Children.Add(controls);
        Grid.SetRow(watch, 1);
        panel.Children.Add(watch);
        return panel;
    }

    private void GoBackInQueue(Route.PlaybackQueue queue)
    {
        if (queue.Index > 0) _navigator.Replace(queue.At(queue.Index - 1));
    }

    private Button? SubscribeButton(string id)
    {
        if (_search?.CardActions is not { } actions || _identity?.CanSubscribeTo(id) == false) return null;
        return CardAction("viewer.card.subscribe", async token =>
            await actions.ToggleSubscriptionAsync(id, token) ? "viewer.card.subscribed" : "viewer.card.subscribe");
    }

    private Button CardAction(string label, Func<CancellationToken, Task<string>> action)
    {
        var button = new Button { Content = _localizer[label] };
        button.Click += (_, _) => CrashLog.Observe(Run(), "run viewer card action");
        return button;

        async Task Run()
        {
            button.IsEnabled = false;
            try { button.Content = _localizer[await action(CancellationToken.None)]; }
            catch (AuthRequiredException) { await _auth.SignInAsync(); }
            catch (CatalogException) { button.Content = _localizer["viewer.explore.error"]; }
            finally { button.IsEnabled = true; }
        }
    }

    private string FormatShortCount(long? count) =>
        count is { } value ? _localizer.Compact(value, spellOutMillion: true) : "";

    private void OnQueuePlayerStateChanged(object? sender, EventArgs e)
    {
        if (_player.State != PlayerState.Ended || _navigator.Current is not Route.PlaybackQueue queue) return;
        _root.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_navigator.Current, queue)) return;
            if (queue.Repeats) _watch?.Reopen();
            else CrashLog.Observe(AdvanceQueueAsync(queue), "advance viewer queue");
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
