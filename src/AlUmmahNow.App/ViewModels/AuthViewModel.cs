using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.ViewModels
{
    public sealed partial class AuthViewModel : ObservableObject
    {
        private readonly IAuthSession _session;
        private SynchronizationContext? _ui;
        private CancellationTokenSource? _adding;

        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _failed;

        public AuthViewModel(IAuthSession session)
        {
            _session = session;
            _session.AccountChanged += (s, e) => RaiseOnUi();
        }

        public string? Subject => _session.Account?.Subject;
        public bool IsSignedIn => _session.Account != null;
        public string AccountName => _session.Account?.Email ?? "";
        public string? AuthDisplayName => _session.Account?.DisplayName;

        private IMultiAccountSession? Several => _session as IMultiAccountSession;

        /// <summary>Everyone signed in on this device.</summary>
        public IReadOnlyList<StudioAccount> Accounts => Several?.Accounts ?? Array.Empty<StudioAccount>();

        public bool CanAddAccount => Several != null;

        /// <summary>
        /// Signs another person in beside the ones here. The account in use stays usable meanwhile (a closed browser tab
        /// tells nobody), and asking again starts over.
        /// </summary>
        public Task AddAccountAsync() => ChangeAccountAsync((s, ct) => s.AddAccountAsync(ct));

        /// <summary>Uses another account; when it can't be used, the one in use stays.</summary>
        public Task SwitchAsync(string userId) => ChangeAccountAsync((s, ct) => s.SwitchAsync(userId, ct));

        private async Task ChangeAccountAsync(Func<IMultiAccountSession, CancellationToken, Task> change)
        {
            if (Several is not { } session) return;
            _ui = SynchronizationContext.Current ?? _ui;
            _adding?.Cancel();
            using var mine = _adding = new CancellationTokenSource();
            try
            {
                await change(session, mine.Token);
            }
            catch (OperationCanceledException)
            {
                // Asked again, or signed out meanwhile
            }
            catch (Exception ex) when (ex is AuthFailedException || ex is CatalogException)
            {
                // Closed or refused in the browser, which said so; the account in use stays
            }
            finally
            {
                if (_adding == mine) _adding = null;
            }
        }

        public void Restore()
        {
            _ui = SynchronizationContext.Current;
            _session.Restore();
        }

        public async Task SignInAsync(CancellationToken cancellationToken = default)
        {
            if (IsBusy) return;
            _ui = SynchronizationContext.Current ?? _ui;
            IsBusy = true;
            Failed = false;
            try
            {
                await _session.SignInAsync(cancellationToken);
            }
            catch (AuthFailedException)
            {
                Failed = true;
            }
            catch (CatalogException)
            {
                Failed = true;
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void SignOut()
        {
            _adding?.Cancel();
            _session.SignOut();
        }

        // Token refresh runs on worker threads, and views must only change on the UI thread.
        private void RaiseOnUi()
        {
            var ui = _ui;
            if (ui == null || ReferenceEquals(ui, SynchronizationContext.Current)) RaiseAccount();
            else ui.Post(_ => RaiseAccount(), null);
        }

        private void RaiseAccount()
        {
            OnPropertyChanged(nameof(Subject));
            OnPropertyChanged(nameof(IsSignedIn));
            OnPropertyChanged(nameof(AccountName));
            OnPropertyChanged(nameof(AuthDisplayName));
            OnPropertyChanged(nameof(Accounts));
        }
    }
}
