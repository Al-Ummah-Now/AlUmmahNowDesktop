using System.Collections.Concurrent;
using System.Net;
using AlUmmahNow.Admin.Auth;
using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Native.Studio;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>
/// A seeded account signed in to QA the way the apps sign in: the core's own login, with a "browser" that fills in the
/// password form. Nothing is kept after the run, and no error carries an address, a code or an answer's text.
/// </summary>
internal sealed class QaAccount : IDisposable
{
    public const string UserAgent = AppBrand.Token + "StudioLinux/0.0.1";
    public const string AdminUserAgent = AppBrand.Token + "AdminWindows/0.0.1";
    private static readonly BrandTenant Qa = new(AppBrand.Current, AppBrand.Current.Qa);
    private readonly CoreStudioAccounts _accounts;

    private QaAccount(CoreStudioAccounts accounts)
    {
        _accounts = accounts;
        Session = new AccountsAuthSession(accounts);
        Transport = new CoreApiTransport(accounts, Qa.VideosApi, UserAgent, "en");
    }

    public AccountsAuthSession Session { get; }

    public CoreApiTransport Transport { get; }

    public CoreStudioAccounts Accounts => _accounts;

    public Task<string> TokenAsync(CancellationToken cancellationToken) => Session.GetAccessTokenAsync(cancellationToken);

    public void Dispose() => _accounts.Dispose();

    public static async Task<QaAccount> SignInAsync(string client, string name, string password)
    {
        var browser = new FormBrowser(name, password);
        var accounts = new CoreStudioAccounts(Qa, client, new MemoryStore(), browser, "done", TimeSpan.FromMinutes(1));
        var signingIn = accounts.SignInAsync(CoreBridge.Studio.SignInMode.Default);
        // A refused form never comes back to the app, so its failure is what to report
        if (await Task.WhenAny(signingIn, browser.Failed) == browser.Failed) await browser.Failed;
        await signingIn;
        return new QaAccount(accounts);
    }

    /// <summary>The Admin app has its own redirect scheme, so its login is finished here as the app does it.</summary>
    public static async Task<string> AdminTokenAsync(string password)
    {
        var config = new AuthConfig(Qa.Core.AuthUrl(), AppBrand.Current.Qa.AdminClient, AdminRedirect.Uri, new[] { "openid", "profile", "email", "offline_access" }, null, null, null);
        var manager = AuthManager.ForTenant(Qa.Core, config, new SecureStorageAdapter(new MemoryStore()));
        var request = manager.BeginLoginWithRedirect(new LoginPrompt.Default(), AdminRedirect.Uri);
        await manager.CompleteLogin((await new FormBrowser("qa-admin", password).RedirectAsync(new Uri(request.Url), AdminRedirect.Uri)).OriginalString);
        return await manager.AccessToken() ?? throw new InvalidOperationException("The QA sign-in gave no token");
    }

    private sealed class FormBrowser : IBrowserLauncher
    {
        private readonly string _email, _password;
        private readonly TaskCompletionSource _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FormBrowser(string name, string password) => (_email, _password) = (name + "@delivered.resend.dev", password);

        public Task Failed => _failed.Task;

        public void Open(Uri uri) => _ = Task.Run(async () =>
        {
            try
            {
                var redirect = await RedirectAsync(uri, "http://127.0.0.1:");
                using var http = new HttpClient();
                using var _ = await http.GetAsync(redirect);
            }
#pragma warning disable CA1031 // Handed to whoever waits for the sign-in
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _failed.TrySetException(ex is InvalidOperationException ? ex : new InvalidOperationException("The QA sign-in failed: " + ex.GetType().Name));
            }
        });

        /// <summary>Through the QA site's own pages to where it sends the app back.</summary>
        public async Task<Uri> RedirectAsync(Uri authorize, string callback)
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };

            async Task<Uri?> Step(HttpRequestMessage request)
            {
                if (request.RequestUri!.GetLeftPart(UriPartial.Authority) != Qa.AuthIssuer.GetLeftPart(UriPartial.Authority))
                    throw new InvalidOperationException("The QA sign-in led to another site");
                using var answer = await http.SendAsync(request);
                return answer.Headers.Location is { } place ? new Uri(request.RequestUri, place) : null;
            }

            async Task<Uri?> Follow(Uri? next)
            {
                for (var hops = 0; next != null && hops < 10 && !next.OriginalString.StartsWith(callback, StringComparison.Ordinal); hops++)
                    next = await Step(new HttpRequestMessage(HttpMethod.Get, next));
                return next;
            }

            await Follow(authorize);
            var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = _email, ["password"] = _password });
            var end = await Follow(await Step(new HttpRequestMessage(HttpMethod.Post, new Uri(Qa.AuthIssuer, "/password/authorize")) { Content = form }));
            return end ?? throw new InvalidOperationException("The QA sign-in did not finish");
        }
    }

    private sealed class MemoryStore : ISecureStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _items = new();
        public byte[]? Get(string key) => _items.GetValueOrDefault(key);
        public void Set(string key, byte[] value) => _items[key] = value;
        public void Delete(string key) => _items.TryRemove(key, out _);
        public string[] List(string prefix) => _items.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
    }
}
