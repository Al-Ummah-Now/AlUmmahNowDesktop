using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.CoreBridge
{
    public sealed class AuthAccount
    {
        public AuthAccount(string subject, string? email, string? displayName = null)
        {
            Subject = subject;
            Email = email;
            DisplayName = displayName;
        }

        public string Subject { get; }
        public string? Email { get; }
        public string? DisplayName { get; }
    }

    /// <summary>Thrown when an action needs sign-in, or a stored session is no longer valid.</summary>
    public sealed class AuthRequiredException : Exception
    {
        public AuthRequiredException(string message) : base(message) { }
    }

    /// <summary>Thrown when an interactive sign-in does not complete.</summary>
    public sealed class AuthFailedException : Exception
    {
        public AuthFailedException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>Sign-in and tokens of the account in use.</summary>
    public interface IAuthSession
    {
        event EventHandler? AccountChanged;

        AuthAccount? Account { get; }

        /// <summary>Restores a saved session, if any, without network access.</summary>
        void Restore();

        /// <summary>Runs an interactive browser sign-in.</summary>
        Task SignInAsync(CancellationToken cancellationToken = default);

        /// <summary>Returns a valid access token, refreshing when needed.</summary>
        /// <exception cref="AuthRequiredException">No session, or the session was rejected.</exception>
        Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

        void SignOut();
    }

    /// <summary>A session over every account signed in on this device; <see cref="IAuthSession.Account"/> is the active one.</summary>
    public interface IMultiAccountSession : IAuthSession
    {
        IReadOnlyList<StudioAccount> Accounts { get; }

        /// <summary>The account in use, also while it has to sign in again (<see cref="IAuthSession.Account"/> is null then).</summary>
        string? ActiveUserId { get; }

        /// <summary>Always the sign-in form, to add another account.</summary>
        Task AddAccountAsync(CancellationToken cancellationToken = default);

        /// <summary>Uses another account; one whose session was rejected signs in again first, without the form if the browser allows it.</summary>
        Task SwitchAsync(string userId, CancellationToken cancellationToken = default);
    }

    /// <summary>OS-owned secret storage. Same shape as the core's SecureStorage adapter.</summary>
    public interface ISecureStore
    {
        byte[]? Get(string key);
        void Set(string key, byte[] value);
        void Delete(string key);
        string[] List(string prefix);
    }

    public interface IBrowserLauncher
    {
        void Open(Uri uri);
    }
}
