using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge.Passkeys;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>A signed-in account on this device (no secrets).</summary>
    public sealed class StudioAccount
    {
        public StudioAccount(string userId, string? email, string? displayName, string? avatarUrl, string? activeChannelId, bool needsReauth)
        {
            UserId = userId;
            Email = email;
            DisplayName = displayName;
            AvatarUrl = avatarUrl;
            ActiveChannelId = activeChannelId;
            NeedsReauth = needsReauth;
        }

        public string UserId { get; }
        public string? Email { get; }
        public string? DisplayName { get; }
        public string? AvatarUrl { get; }

        /// <summary>The channel this account last worked in.</summary>
        public string? ActiveChannelId { get; }

        /// <summary>The refresh token was rejected: sign in again.</summary>
        public bool NeedsReauth { get; }

        /// <summary>
        /// What to show for the account before its profile is read: the token's name, else email, else the id; never an
        /// @handle. The Studio shell shows <c>StudioShellViewModel.NameOf</c>, which prefers the profile's resolved name.
        /// </summary>
        public string Label => AccountName.Label(DisplayName, Email, UserId);
    }

    public enum SignInMode
    {
        /// <summary>Silent when the browser is already signed in, the form otherwise.</summary>
        Default,

        /// <summary>Always the sign-in form, to add another account.</summary>
        AddAccount,
    }

    /// <summary>
    /// Multi-account sign-in for the Studio: system browser, PKCE and a loopback redirect. Backed by
    /// aun-auth's AuthManager. <see cref="Changed"/> may fire on any thread.
    /// </summary>
    public interface IStudioAccounts
    {
        event EventHandler? Changed;

        IReadOnlyList<StudioAccount> Accounts { get; }
        StudioAccount? Active { get; }

        /// <summary>Re-reads the saved accounts (no network).</summary>
        void Reload();

        Task<StudioAccount> SignInAsync(SignInMode mode, CancellationToken cancellationToken = default);

        /// <summary>True where the platform passkey API exists: show "Sign in with a passkey" and "Add a passkey".</summary>
        bool PasskeysAvailable { get; }

        /// <summary>
        /// Signs in with the platform passkey sheet (no browser); the code goes through the same PKCE
        /// token exchange as the browser sign-in. Throws <see cref="PasskeyException"/>.
        /// </summary>
        Task<StudioAccount> SignInWithPasskeyAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Adds a passkey to the active account. When the server wants a recent sign-in, signs the
        /// same account in again in the browser and retries once. Throws <see cref="PasskeyException"/>.
        /// </summary>
        /// <param name="confirmSignInAgain">Asks in-app before the browser opens for that sign-in; false cancels.</param>
        Task<SavedPasskey> AddPasskeyAsync(Func<CancellationToken, Task<bool>>? confirmSignInAgain = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Signs the active account in again in the browser (a fresh sign-in, for actions the server only takes after a
        /// recent one, such as moving a channel). False when it was cancelled or another account signed in.
        /// </summary>
        Task<bool> SignInAgainAsync(CancellationToken cancellationToken = default);

        void Switch(string userId);

        /// <summary>
        /// Removes the account from this device and revokes its refresh token on the server. After the last one, opens
        /// auth's sign-out in the browser, so the web apps sign out too.
        /// </summary>
        Task SignOutAsync(string userId);

        /// <summary>Remembers the active account's channel.</summary>
        void SetActiveChannel(string? channelId);
    }
}
