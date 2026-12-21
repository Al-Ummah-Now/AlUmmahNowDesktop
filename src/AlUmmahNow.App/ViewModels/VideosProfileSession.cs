using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>The signed-in account details used to check and pre-fill a Videos profile.</summary>
    public sealed class VideosProfileAccount
    {
        public VideosProfileAccount(string userId, string? email, string? authDisplayName)
        {
            UserId = userId;
            Email = email;
            AuthDisplayName = authDisplayName;
        }

        public string UserId { get; }
        public string? Email { get; }
        public string? AuthDisplayName { get; }
    }

    /// <summary>
    /// Form state for the "Create your profile" dialog shown when <c>GET /api/profile</c> returns 404.
    /// Only Display name is required (trimmed non-empty; pre-filled from Auth display name if available and not an email).
    /// </summary>
    public sealed partial class VideosProfilePrompt : ObservableObject
    {
        private readonly VideosProfileSession _owner;

        [ObservableProperty] private string _displayName;
        [ObservableProperty] private bool _isSubmitting;
        [ObservableProperty] private bool _isCompleted;
        [ObservableProperty] private string? _errorKey;

        internal VideosProfilePrompt(VideosProfileSession owner, string userId, string initialDisplayName)
        {
            _owner = owner;
            UserId = userId;
            _displayName = initialDisplayName;
        }

        public string UserId { get; }

        public bool CanSubmit => !IsSubmitting && !IsCompleted && VideosProfile.ValidateDisplayName(DisplayName) != null;

        public string? ErrorText(Localizer localizer) => ErrorKey is { } key ? localizer[key] : null;

        partial void OnDisplayNameChanged(string value)
        {
            ErrorKey = null;
            OnPropertyChanged(nameof(CanSubmit));
        }

        partial void OnIsSubmittingChanged(bool value) => OnPropertyChanged(nameof(CanSubmit));

        partial void OnIsCompletedChanged(bool value) => OnPropertyChanged(nameof(CanSubmit));

        public Task<bool> SubmitAsync(CancellationToken cancellationToken = default) =>
            _owner.SubmitPromptAsync(this, cancellationToken);
    }

    /// <summary>
    /// Ensures every signed-in account in Desktop Viewer and Studio has a Videos profile:
    /// checks <c>GET /api/profile</c> once per <c>userId</c> per session on launch-while-signed-in and post-sign-in,
    /// opens a <see cref="VideosProfilePrompt"/> only on 404, and fail-safely skips 403 (<c>videos_banned</c> /
    /// <c>videos_account_pending_deletion</c>), 401, transient errors and unauthenticated guests.
    /// </summary>
    public sealed partial class VideosProfileSession : ObservableObject, IDisposable
    {
        private static readonly Logger Logger = Log.For("profile");

        private readonly INotifyPropertyChanged _accountSource;
        private readonly Func<VideosProfileAccount?> _activeAccount;
        private readonly IVideosProfileApi _api;
        private readonly Localizer _localizer;
        private readonly Func<string?> _timezone;
        private readonly Action<string, string>? _onCreated;
        private readonly Action? _onAuthRequired;
        private readonly SynchronizationContext? _ui;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly object _gate = new object();
        private readonly HashSet<string> _knownUsers = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _forbiddenUsers = new HashSet<string>(StringComparer.Ordinal);

        private string? _observedUserId;
        private string? _inFlightUserId;
        private Task? _inFlightTask;
        private int _generation;
        private bool _disposed;

        [ObservableProperty] private VideosProfilePrompt? _prompt;

        public VideosProfileSession(
            INotifyPropertyChanged accountSource,
            Func<VideosProfileAccount?> activeAccount,
            IVideosProfileApi api,
            Localizer localizer,
            Func<string?>? timezone = null,
            Action<string, string>? onCreated = null,
            Action? onAuthRequired = null)
        {
            _accountSource = accountSource ?? throw new ArgumentNullException(nameof(accountSource));
            _activeAccount = activeAccount ?? throw new ArgumentNullException(nameof(activeAccount));
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
            _timezone = timezone ?? (() => VideosProfile.LocalIanaTimezone());
            _onCreated = onCreated;
            _onAuthRequired = onAuthRequired;
            _ui = SynchronizationContext.Current;
            _accountSource.PropertyChanged += OnAccountSourceChanged;
            OnAccountSourceChanged(null, new PropertyChangedEventArgs(null));
        }

        public event Action? Changed;

        /// <summary>True when <paramref name="userId"/> was confirmed to have a Videos profile in this session (200 or created).</summary>
        public bool IsProfileKnown(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            lock (_gate) return _knownUsers.Contains(userId);
        }

        /// <summary>Checks the active account's Videos profile if not yet verified in this session.</summary>
        public Task EnsureCurrentAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) return Task.CompletedTask;
            var account = _activeAccount();
            if (account == null || string.IsNullOrWhiteSpace(account.UserId))
            {
                Interlocked.Increment(ref _generation);
                lock (_gate)
                {
                    _inFlightUserId = null;
                    _inFlightTask = null;
                }
                SetPrompt(null);
                return Task.CompletedTask;
            }

            var userId = account.UserId;
            if (Prompt != null && Prompt.UserId != userId) SetPrompt(null);

            Task? taskToAwait = null;
            var generation = 0;
            lock (_gate)
            {
                if (_knownUsers.Contains(userId) || _forbiddenUsers.Contains(userId)) return Task.CompletedTask;
                if (Prompt?.UserId == userId) return Task.CompletedTask;
                if (_inFlightUserId == userId && _inFlightTask != null && !_inFlightTask.IsCompleted)
                {
                    taskToAwait = _inFlightTask;
                }
                else
                {
                    generation = Interlocked.Increment(ref _generation);
                    _inFlightUserId = userId;
                    taskToAwait = _inFlightTask = CheckAccountAsync(account, generation, cancellationToken);
                }
            }

            return taskToAwait!;
        }

        private async Task CheckAccountAsync(VideosProfileAccount account, int generation, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            VideosProfileCheckResult result;
            try
            {
                result = await _api.CheckCurrentAsync(_localizer.Language, linked.Token);
            }
            catch (OperationCanceledException)
            {
                ClearInFlight(account.UserId);
                return;
            }
            catch (Exception ex)
            {
                Logger.Warn("videos profile check failed", ex);
                ClearInFlight(account.UserId);
                return;
            }

            ClearInFlight(account.UserId);
            if (_disposed || generation != Volatile.Read(ref _generation)) return;
            var current = _activeAccount();
            if (current == null || current.UserId != account.UserId) return;

            switch (result.Status)
            {
                case VideosProfileStatus.Exists:
                    lock (_gate) _knownUsers.Add(account.UserId);
                    SetPrompt(null);
                    if (!string.IsNullOrWhiteSpace(result.ResolvedName))
                    {
                        OnUi(() => _onCreated?.Invoke(account.UserId, result.ResolvedName!));
                    }
                    break;

                case VideosProfileStatus.Forbidden:
                    lock (_gate) _forbiddenUsers.Add(account.UserId);
                    SetPrompt(null);
                    break;

                case VideosProfileStatus.Missing:
                    var prefill = VideosProfile.PrefillDisplayName(current.AuthDisplayName ?? account.AuthDisplayName, current.Email ?? account.Email);
                    SetPrompt(new VideosProfilePrompt(this, account.UserId, prefill));
                    break;

                case VideosProfileStatus.Unavailable:
                default:
                    // Fail-safe: transient error, 401 or unauthenticated guest -> no prompt.
                    break;
            }
        }

        internal async Task<bool> SubmitPromptAsync(VideosProfilePrompt prompt, CancellationToken cancellationToken)
        {
            if (_disposed || !ReferenceEquals(Prompt, prompt) || prompt.IsSubmitting || prompt.IsCompleted) return false;
            var valid = VideosProfile.ValidateDisplayName(prompt.DisplayName);
            if (valid == null)
            {
                prompt.ErrorKey = "profile.create.displayNameRequired";
                return false;
            }

            var current = _activeAccount();
            if (current == null || current.UserId != prompt.UserId)
            {
                SetPrompt(null);
                return false;
            }

            prompt.IsSubmitting = true;
            prompt.ErrorKey = null;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            try
            {
                var createdName = await _api.CreateAsync(valid, _timezone(), _localizer.Language, linked.Token);
                lock (_gate) _knownUsers.Add(prompt.UserId);
                prompt.IsCompleted = true;
                if (ReferenceEquals(Prompt, prompt)) SetPrompt(null);
                OnUi(() => _onCreated?.Invoke(prompt.UserId, string.IsNullOrWhiteSpace(createdName) ? valid : createdName));
                return true;
            }
            catch (StudioApiException ex) when (ex.Status == 403)
            {
                // Account became banned or pending deletion: fail-safe dismiss without blocking.
                lock (_gate) _forbiddenUsers.Add(prompt.UserId);
                if (ReferenceEquals(Prompt, prompt)) SetPrompt(null);
                return true;
            }
            catch (AuthRequiredException)
            {
                if (ReferenceEquals(Prompt, prompt)) SetPrompt(null);
                OnUi(() => _onAuthRequired?.Invoke());
                return false;
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex) when (ex is StudioApiException || ex is RateLimitedException || ex is CatalogException || ex is OperationCanceledException)
            {
                Logger.Warn("videos profile creation failed", ex);
                prompt.ErrorKey = "profile.create.failed";
                return false;
            }
            finally
            {
                prompt.IsSubmitting = false;
            }
        }

        private void OnAccountSourceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            var currentId = _activeAccount()?.UserId;
            if (string.IsNullOrWhiteSpace(currentId)) currentId = null;
            if (currentId == _observedUserId) return;
            _observedUserId = currentId;
            _ = TaskObservation.Observe(EnsureCurrentAsync(), ex => Logger.Warn("unhandled videos profile check error", ex));
        }

        private void ClearInFlight(string userId)
        {
            lock (_gate)
            {
                if (_inFlightUserId == userId)
                {
                    _inFlightUserId = null;
                    _inFlightTask = null;
                }
            }
        }

        private void SetPrompt(VideosProfilePrompt? next)
        {
            OnUi(() =>
            {
                if (ReferenceEquals(Prompt, next)) return;
                Prompt = next;
                Changed?.Invoke();
            });
        }

        private void OnUi(Action action)
        {
            if (_ui == null || ReferenceEquals(SynchronizationContext.Current, _ui)) action();
            else _ui.Post(_ => action(), null);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _accountSource.PropertyChanged -= OnAccountSourceChanged;
            _lifetime.Cancel();
            _lifetime.Dispose();
            SetPrompt(null);
        }
    }
}
