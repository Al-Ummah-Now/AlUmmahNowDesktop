using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.CoreBridge.Native.Studio;

/// <summary>
/// Presents the active account as an <see cref="IAuthSession"/> for code that needs a bearer token. In the viewers a
/// rejected refresh first tries a silent sign-in in the browser; the person is signed out only when that says so.
/// Studio has its own "Sign-in needed" screen instead.
/// </summary>
public sealed class AccountsAuthSession : IMultiAccountSession
{
    private static readonly Logger Logger = Log.For("auth");

    private readonly CoreStudioAccounts _accounts;
    private readonly object _gate = new();
    // Accounts whose silent sign-in was tried since they last worked: it opens a browser tab, so never one per request
    private readonly HashSet<string> _tried = new();
    private readonly bool _silentSignIn;
    private Task? _reauthorizing;
    private CancellationTokenSource? _reauthorizingCancel;
    private string _shown = "";

    public AccountsAuthSession(CoreStudioAccounts accounts, bool silentSignIn = false)
    {
        _accounts = accounts;
        _silentSignIn = silentSignIn;
        _accounts.Changed += (_, _) =>
        {
            lock (_gate) _tried.ExceptWith(_accounts.Accounts.Where(a => !a.NeedsReauth).Select(a => a.UserId));
            RaiseIfChanged();
        };
    }

    /// <summary>
    /// The viewer apps' session. A session an earlier version kept is moved in first; <paramref name="moved"/> gets the
    /// person's old and new id then.
    /// </summary>
    public static AccountsAuthSession ForViewer(BrandTenant tenant, string clientId, ISecureStore store, IBrowserLauncher browser, string successMessage, Action<string, string> moved, TimeSpan? signInTimeout = null)
    {
        store = new RunOnlyFallbackStore(store);
        if (LegacyViewerSession.MoveTo(store, tenant.Core.Id()) is { } person) moved(person.OldId, person.UserId);
        return new AccountsAuthSession(new CoreStudioAccounts(tenant, clientId, store, browser, successMessage, signInTimeout), silentSignIn: true);
    }

    public event EventHandler? AccountChanged;

    /// <summary>Null when signed out, also for an account whose silent sign-in did not work (show Sign in).</summary>
    public AuthAccount? Account => _accounts.Active is { } a && !SignedOut(a) ? new AuthAccount(a.UserId, a.Email, a.DisplayName) : null;

    public IReadOnlyList<StudioAccount> Accounts => _accounts.Accounts;

    public string? ActiveUserId => _accounts.Active?.UserId;

    public void Restore()
    {
        _accounts.Reload();
        // Rejected before this start: opening the app must not open the browser; Sign in does
        lock (_gate) _tried.UnionWith(_accounts.Accounts.Where(a => a.NeedsReauth).Select(a => a.UserId));
        RaiseIfChanged();
    }

    public Task SignInAsync(CancellationToken cancellationToken = default) => SignInAsync(SignInMode.Default, cancellationToken);

    public Task AddAccountAsync(CancellationToken cancellationToken = default) => SignInAsync(SignInMode.AddAccount, cancellationToken);

    private Task SignInAsync(SignInMode mode, CancellationToken cancellationToken)
    {
        StopReauthorizing();
        return _accounts.SignInAsync(mode, cancellationToken);
    }

    public async Task SwitchAsync(string userId, CancellationToken cancellationToken = default)
    {
        StopReauthorizing();
        if (_accounts.Accounts.FirstOrDefault(a => a.UserId == userId) is not { NeedsReauth: true })
        {
            try
            {
                _accounts.Switch(userId);
            }
            catch (AunException ex)
            {
                throw new AuthFailedException("The account can't be used: " + ex.GetType().Name, ex);
            }

            return;
        }

        // "Sign-in needed": without the form if the browser allows it, and the account in use stays when it is given up
        var before = _accounts.Active?.UserId;
        if (await _accounts.ReauthorizeAsync(userId, cancellationToken).ConfigureAwait(false)
            || await _accounts.ReSignInAsync(userId, cancellationToken).ConfigureAwait(false)) return;
        if (before != null && _accounts.Active?.UserId != before) _accounts.Switch(before);
        throw new AuthFailedException("The account did not sign in again");
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        // The account that asks gets its own token or none, whatever is chosen while the refresh runs
        if (_accounts.Active?.UserId is not { } userId) throw new AuthRequiredException("Not signed in");
        try
        {
            if (await TokenOfAsync(userId, cancellationToken).ConfigureAwait(false) is { } token) return token;
            // The core marked the account in its record; read it before deciding
            _accounts.Reload();
            // Asked again in every case: another request may have renewed the account since this one was refused
            await ReauthorizeOnceAsync(userId).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (await TokenOfAsync(userId, cancellationToken).ConfigureAwait(false) is { } renewed) return renewed;
        }
        catch (AunException ex)
        {
            var mapped = CoreApiTransport.Map(ex, "access token");
            // The viewer's pages know an outage as a CatalogException
            throw _silentSignIn && mapped is not AuthRequiredException ? new CatalogException(mapped.Message, ex) : mapped;
        }

        throw new AuthRequiredException("Not signed in");
    }

    private async Task<string?> TokenOfAsync(string userId, CancellationToken cancellationToken)
    {
        var token = await _accounts.Manager.TokenForAccount(userId, false).WaitAsync(cancellationToken).ConfigureAwait(false);
        return _accounts.Active?.UserId == userId ? token : throw new AuthRequiredException("The active account changed");
    }

    public void SignOut()
    {
        StopReauthorizing();
        if (_accounts.Active is { } a) _ = SignOutAsync(a.UserId);
    }

    private async Task SignOutAsync(string userId)
    {
        try
        {
            await _accounts.SignOutAsync(userId).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AunException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Logger.Error("sign-out did not finish", ex);
        }
    }

    private bool SignedOut(StudioAccount account)
    {
        if (!account.NeedsReauth) return false;
        lock (_gate) return !_silentSignIn || (_tried.Contains(account.UserId) && _reauthorizing == null);
    }

    /// <summary>Token refreshes report too; only a different account, name or list is news to the views.</summary>
    private void RaiseIfChanged()
    {
        var now = string.Join("\n", _accounts.Accounts.Select(a => string.Join("\t", a.UserId, a.Email, a.DisplayName, a.AvatarUrl, a.NeedsReauth)).OrderBy(s => s, StringComparer.Ordinal))
            + "\n" + ActiveUserId + "\t" + (Account != null);
        lock (_gate)
        {
            if (now == _shown) return;
            _shown = now;
        }

        AccountChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The person chose something else meanwhile: a late answer must not bring the old account back.</summary>
    private void StopReauthorizing()
    {
        lock (_gate) _reauthorizingCancel?.Cancel();
    }

    /// <summary>
    /// Requests refused together wait for the same browser tab. Nothing to do for an account that works (again), that
    /// is no longer the one in use, or whose silent sign-in was already tried.
    /// </summary>
    private Task ReauthorizeOnceAsync(string userId)
    {
        lock (_gate)
        {
            if (_reauthorizing != null) return _reauthorizing;
            if (!_silentSignIn || _accounts.Active is not { NeedsReauth: true } a || a.UserId != userId) return Task.CompletedTask;
            if (!_tried.Add(userId)) return Task.CompletedTask;
            var cancel = _reauthorizingCancel = new CancellationTokenSource();
            return _reauthorizing = Task.Run(() => ReauthorizeAsync(userId, cancel.Token));
        }
    }

    private async Task ReauthorizeAsync(string userId, CancellationToken cancellationToken)
    {
        try
        {
            Logger.Info(await _accounts.ReauthorizeAsync(userId, cancellationToken).ConfigureAwait(false) ? "signed in again without the form" : "the browser is signed out too");
        }
        catch (OperationCanceledException)
        {
            Logger.Info("silent sign-in stopped: another choice was made");
        }
        catch (Exception ex) when (ex is AunException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Logger.Warn("silent sign-in failed", ex);
        }
        finally
        {
            lock (_gate)
            {
                _reauthorizing = null;
                _reauthorizingCancel?.Dispose();
                _reauthorizingCancel = null;
            }

            RaiseIfChanged();
        }
    }
}
