using AlUmmahNow.App.I18n;
using System;
using System.ComponentModel;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;

namespace AlUmmahNow.App.ViewModels;

/// <summary>Connects the shared inbox to the active account and serializes its requests.</summary>
public sealed class NotificationsSession : IDisposable
{
    private readonly INotifyPropertyChanged _accountSource;
    private readonly Func<string?> _activeAccount;
    private readonly Func<string, INotificationsClient> _clientFor;
    private readonly Localizer _localizer;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _accountLifetime;
    private string? _accountId;
    private SemaphoreSlim _requests = new(1);

    public NotificationsSession(INotifyPropertyChanged accountSource, Func<string?> activeAccount, Func<string, INotificationsClient> clientFor, Localizer localizer)
    {
        _accountSource = accountSource;
        _activeAccount = activeAccount;
        _clientFor = clientFor;
        _localizer = localizer;
        _accountSource.PropertyChanged += AccountChanged;
        _localizer.LanguageChanged += LanguageChanged;
        AccountChanged(null, new PropertyChangedEventArgs(null));
        _ = PollAsync();
    }

    public NotificationsViewModel? Inbox { get; private set; }
    public bool IsOpen { get; private set; }
    public event Action? Changed;

    public static Func<string, INotificationsClient> ClientFactory(HttpClient http, Uri api, IAuthSession session)
    {
        return id => new HttpNotificationsClient(http, api, async ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (session.Account?.Subject != id) throw new AuthRequiredException("The active account changed");
            var token = await session.GetAccessTokenAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (session.Account?.Subject != id) throw new AuthRequiredException("The active account changed");
            return token;
        });
    }

    private void LanguageChanged(object? sender, EventArgs e) => Changed?.Invoke();

    private void AccountChanged(object? sender, PropertyChangedEventArgs e)
    {
        var id = _activeAccount();
        if (id == _accountId) return;

        if (Inbox != null) Inbox.Dispose();
        _accountLifetime?.Cancel();
        _accountLifetime?.Dispose();
        _accountLifetime = id == null ? null : CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _accountId = id;
        IsOpen = false;
        _requests = new SemaphoreSlim(1);
        Inbox = id == null ? null : new NotificationsViewModel(_clientFor(id), _localizer);
        Changed?.Invoke();
        _ = RefreshAsync();
    }

    private async Task PollAsync()
    {
        var ct = _lifetime.Token;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private Task RefreshAsync() => IsOpen ? Task.CompletedTask : RunAsync((inbox, ct) => inbox.RefreshBadgeAsync(ct));

    public async Task OpenAsync()
    {
        IsOpen = true;
        await RunAsync((inbox, ct) => inbox.OpenInboxAsync(ct), waitForRefresh: true);
    }

    public void Close() => IsOpen = false;

    public Task MarkAllReadAsync() => RunAsync((inbox, ct) => inbox.MarkAllReadAsync(ct));
    public Task SetDailyQuietAsync(bool enabled) => RunAsync((inbox, ct) => inbox.SetDailyQuietAsync(enabled, ct));
    public Task SetPrayerQuietAsync(bool enabled) => RunAsync((inbox, ct) => inbox.SetPrayerQuietAsync(enabled, ct));
    public Task SetCollaborationNoticesAsync(bool on) => RunAsync((inbox, ct) => inbox.SetCollaborationNoticesAsync(on, ct));
    public Task MarkReadAsync(NotificationEntry item) => RunAsync((inbox, ct) => inbox.MarkReadAsync(item, ct));

    private async Task RunAsync(Func<NotificationsViewModel, CancellationToken, Task> action, bool waitForRefresh = false)
    {
        if (Inbox is not { } inbox || _accountLifetime is not { } lifetime) return;
        var ct = lifetime.Token;
        var requests = _requests;
        try
        {
            if (!await requests.WaitAsync(waitForRefresh ? Timeout.Infinite : 0, ct)) return;
            try
            {
                if (waitForRefresh && !IsOpen) return;
                var task = action(inbox, ct);
                if (waitForRefresh) Changed?.Invoke();
                await task;
            }
            finally
            {
                requests.Release();
                if (ReferenceEquals(Inbox, inbox)) Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        _accountSource.PropertyChanged -= AccountChanged;
        _localizer.LanguageChanged -= LanguageChanged;
        _lifetime.Cancel();
        _accountLifetime?.Dispose();
        _lifetime.Dispose();
        Inbox?.Dispose();
        Inbox = null;
    }
}
