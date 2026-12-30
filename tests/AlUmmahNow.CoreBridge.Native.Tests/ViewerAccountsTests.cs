using static AlUmmahNow.CoreBridge.Native.Tests.BrandTenantTests;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using AlUmmahNow.CoreBridge.Native.Studio;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>The viewer's session on the real core AuthManager, against a local OAuth server and a "browser" with its own sign-in.</summary>
public sealed class ViewerAccountsTests : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly string _issuer;
    private readonly ConcurrentQueue<string> _revoked = new();
    private readonly ConcurrentQueue<Uri> _opened = new();
    private readonly MemoryStore _store = new();
    // Who the browser is signed in as; null shows the form (or login_required to prompt=none)
    private string? _browserUser = "u1";
    private bool _browserAnswers = true;
    private bool _refuseRefresh, _outage;
    private TaskCompletionSource? _exchange, _exchanging;
    private int _expiresIn = 3600;
    private int _issued;
    // The access token the server gave out last
    private volatile string? _newest;
    private Func<string, string>? _callback;

    public ViewerAccountsTests()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _issuer = "http://127.0.0.1:" + ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        _server.Prefixes.Add(_issuer + "/");
        _server.Start();
        _ = Task.Run(ServeAsync);
    }

    public void Dispose() => _server.Close();

    private AccountsAuthSession Session(Action<string, string>? moved = null) =>
        AccountsAuthSession.ForViewer(Local(_issuer), "viewer-desktop", _store, new Browser(this), "done", moved ?? ((_, _) => { }), TimeSpan.FromSeconds(20));

    private Uri[] Prompts(string prompt) => _opened.Where(u => HttpUtility.ParseQueryString(u.Query)["prompt"] == prompt).ToArray();

    /// <summary>Signed in as u1 with an access token that needs a refresh the server refuses.</summary>
    private async Task<AccountsAuthSession> RejectedAsync()
    {
        _expiresIn = 1;
        var s = Session();
        await s.SignInAsync();
        _refuseRefresh = true;
        _expiresIn = 3600;
        return s;
    }

    [Fact]
    public async Task A_rejected_refresh_signs_in_again_without_the_form_once_for_all_callers()
    {
        // Many rounds: a caller that looks at the account only after another one renewed it must get the token too
        for (var round = 1; round <= 40; round++)
        {
            var s = await RejectedAsync();
            var tokens = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => s.GetAccessTokenAsync())));
            Assert.All(tokens, t => Assert.Equal(_newest, t));
            Assert.Equal(round, Prompts("none").Count());
            Assert.Equal("u1", s.Account!.Subject);
        }
    }

    [Fact]
    public async Task A_caller_that_read_the_refused_account_before_it_was_renewed_takes_the_new_token()
    {
        var s = await RejectedAsync();
        // The late caller has the old record in hand, and goes on only when the others are signed in again
        using var read = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var first = 1;
        _store.AfterGet = key =>
        {
            if (key != "aun/auth/account/u1" || Interlocked.Exchange(ref first, 0) == 0) return;
            read.Set();
            go.Wait(TimeSpan.FromSeconds(30));
        };
        var late = Task.Run(() => s.GetAccessTokenAsync());
        Assert.True(read.Wait(TimeSpan.FromSeconds(10)));
        string renewed;
        try
        {
            renewed = await s.GetAccessTokenAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Single(Prompts("none"));
            Assert.False(late.IsCompleted);
        }
        finally
        {
            go.Set();
        }

        Assert.Equal(renewed, await late);
        Assert.Single(Prompts("none"));
        Assert.False(Assert.Single(s.Accounts).NeedsReauth);
    }

    [Fact]
    public async Task When_the_browser_is_signed_out_too_the_viewer_shows_sign_in_and_asks_only_once()
    {
        var s = await RejectedAsync();
        _browserUser = null;
        await Assert.ThrowsAsync<AuthRequiredException>(() => s.GetAccessTokenAsync());
        Assert.Null(s.Account);
        await Assert.ThrowsAsync<AuthRequiredException>(() => s.GetAccessTokenAsync());
        Assert.Single(Prompts("none"));

        // The next start opens no browser either
        var again = Session();
        again.Restore();
        Assert.Null(again.Account);
        await Assert.ThrowsAsync<AuthRequiredException>(() => again.GetAccessTokenAsync());
        Assert.Single(Prompts("none"));

        _browserUser = "u1";
        await again.SignInAsync();
        Assert.Equal("u1", again.Account!.Subject);
        AssertTokenOf("u1", await again.GetAccessTokenAsync());
    }

    [Fact]
    public async Task A_slow_read_of_the_accounts_never_replaces_a_newer_one()
    {
        var s = await RejectedAsync();
        _browserUser = null;
        await Assert.ThrowsAsync<AuthRequiredException>(() => s.GetAccessTokenAsync());
        _browserUser = "u1";

        // A reader has the refused record in hand while the person signs in again
        using var read = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var first = 1;
        _store.AfterGet = key =>
        {
            if (key != "aun/auth/account/u1" || Interlocked.Exchange(ref first, 0) == 0) return;
            read.Set();
            go.Wait();
        };
        var slow = Task.Run(s.Restore);
        Assert.True(read.Wait(TimeSpan.FromSeconds(10)));
        var signIn = s.SignInAsync();
        await Task.WhenAny(signIn, Task.Delay(1000));
        go.Set();
        await Task.WhenAll(slow, signIn);

        Assert.False(Assert.Single(s.Accounts).NeedsReauth);
        Assert.Equal("u1", s.Account!.Subject);
    }

    [Fact]
    public async Task Another_person_in_the_browser_never_takes_over()
    {
        var s = await RejectedAsync();
        _browserUser = "u2";
        await Assert.ThrowsAsync<AuthRequiredException>(() => s.GetAccessTokenAsync());
        Assert.Null(s.Account);
        Assert.Equal("u1", Assert.Single(s.Accounts).UserId);
        Assert.Contains("token=rt-u2", _revoked);
    }

    [Fact]
    public async Task Choosing_another_account_stops_the_silent_sign_in()
    {
        var s = Session();
        await s.SignInAsync();
        _browserUser = "u2";
        await s.AddAccountAsync();
        Assert.Single(Prompts("login"));
        await s.SwitchAsync("u1");
        _refuseRefresh = true;
        _browserAnswers = false;
        await ExpireAsync("u1");
        var waiting = s.GetAccessTokenAsync();
        while (Prompts("none").Length == 0) await Task.Delay(20);
        Assert.Equal("u1", s.Account!.Subject);

        await s.SwitchAsync("u2");
        await Assert.ThrowsAsync<AuthRequiredException>(() => waiting);
        Assert.Equal("u2", s.Account!.Subject);
        AssertTokenOf("u2", await s.GetAccessTokenAsync());

        // u1 must sign in again; giving that up keeps u2
        _browserAnswers = true;
        await Assert.ThrowsAsync<AuthFailedException>(() => s.SwitchAsync("u1"));
        Assert.Equal("u2", s.Account!.Subject);
        var forms = Prompts("login").Length;
        _browserUser = "u1";
        await s.SwitchAsync("u1");
        Assert.Equal("u1", s.Account!.Subject);
        Assert.Equal(forms, Prompts("login").Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_choice_made_while_the_code_is_exchanged_stands(bool signOut)
    {
        var s = Session();
        await s.SignInAsync();
        _browserUser = "u2";
        await s.AddAccountAsync();
        await s.SwitchAsync("u1");
        _browserUser = "u1";
        _refuseRefresh = true;
        await ExpireAsync("u1");
        var gate = _exchange = new TaskCompletionSource();
        _exchanging = new TaskCompletionSource();
        var waiting = s.GetAccessTokenAsync();
        await _exchanging.Task;
        if (signOut) s.SignOut();
        else await s.SwitchAsync("u2");
        while (s.Account?.Subject != "u2") await Task.Delay(20);
        gate.SetResult();
        await Assert.ThrowsAsync<AuthRequiredException>(() => waiting);
        Assert.Equal("u2", s.Account!.Subject);
        Assert.Equal(signOut ? new[] { "u2" } : new[] { "u1", "u2" }, s.Accounts.Select(a => a.UserId).Order());
        AssertTokenOf("u2", await s.GetAccessTokenAsync());
    }

    [Fact]
    public async Task A_request_never_gets_the_token_of_an_account_chosen_meanwhile()
    {
        var s = Session();
        await s.SignInAsync();
        _browserUser = "u2";
        await s.AddAccountAsync();
        await s.SwitchAsync("u1");
        await ExpireAsync("u1");
        var gate = _exchange = new TaskCompletionSource();
        _exchanging = new TaskCompletionSource();
        var waiting = s.GetAccessTokenAsync();
        await _exchanging.Task;
        await s.SwitchAsync("u2");
        gate.SetResult();
        await Assert.ThrowsAsync<AuthRequiredException>(() => waiting);
    }

    [Fact]
    public void A_sign_out_with_a_locked_keyring_is_finished_when_it_opens()
    {
        var store = new RunOnlyFallbackStore(_store);
        _store.Set("k", new byte[] { 1 });
        _store.Broken = true;
        Assert.Throws<IOException>(() => store.Delete("k"));
        store.Set("k", new byte[] { 2 });
        Assert.Equal(new byte[] { 2 }, store.Get("k"));
        store.Delete("k");
        Assert.Null(store.Get("k"));
        Assert.Empty(store.List(""));
        _store.Broken = false;
        Assert.Null(store.Get("k"));
        Assert.Null(_store.Get("k"));
    }

    [Fact]
    public async Task Only_the_last_sign_out_ends_the_browser_session()
    {
        var s = Session();
        await s.SignInAsync();
        _browserUser = "u2";
        await s.AddAccountAsync();
        s.SignOut();
        while (s.Account?.Subject != "u1") await Task.Delay(20);
        while (!_revoked.Contains("token=rt-u2")) await Task.Delay(20);
        Assert.DoesNotContain(_opened, u => u.AbsolutePath == "/logout");

        s.SignOut();
        while (_opened.All(u => u.AbsolutePath != "/logout")) await Task.Delay(20);
        Assert.Null(s.Account);
        Assert.Contains("token=rt-u1", _revoked);
        Assert.Empty(_store.List("aun/auth/account/"));
        await Assert.ThrowsAsync<AuthFailedException>(() => s.SwitchAsync("gone"));
    }

    [Fact]
    public async Task An_outage_keeps_the_session_and_opens_nothing()
    {
        _expiresIn = 1;
        var s = Session();
        await s.SignInAsync();
        _outage = true;
        await Assert.ThrowsAsync<CatalogException>(() => s.GetAccessTokenAsync());
        Assert.NotNull(s.Account);
        Assert.Empty(Prompts("none"));
    }

    [Fact]
    public async Task Token_refreshes_are_no_news_to_the_views()
    {
        _expiresIn = 1;
        var s = Session();
        await s.SignInAsync();
        var raised = 0;
        s.AccountChanged += (_, _) => Interlocked.Increment(ref raised);
        await s.GetAccessTokenAsync();
        await s.GetAccessTokenAsync();
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Without_a_keyring_the_sign_in_lasts_for_this_run()
    {
        _store.Broken = true;
        var s = Session();
        s.Restore();
        await s.SignInAsync();
        Assert.Equal("u1", s.Account!.Subject);
        AssertTokenOf("u1", await s.GetAccessTokenAsync());
        var next = Session();
        next.Restore();
        Assert.Null(next.Account);
    }

    [Fact]
    public async Task A_forged_or_doubled_callback_never_signs_in()
    {
        var s = Session();
        foreach (var forged in new Func<string, string>[]
        {
            _ => "code=code-u2&state=forged",
            _ => "error=attacker_spoof&state=wrong",
            state => "code=code-u2&state=wrong&state=" + state,
            state => "error=access_denied&state=" + state,
        })
        {
            _callback = forged;
            await Assert.ThrowsAsync<AuthFailedException>(() => s.SignInAsync());
            Assert.Null(s.Account);
        }
    }

    [Fact]
    public async Task A_session_of_an_earlier_version_stays_signed_in()
    {
        SetLegacy(DateTimeOffset.UtcNow.AddMinutes(-5));
        (string, string)? moved = null;
        var s = Session((from, to) => moved = (from, to));
        s.Restore();
        Assert.Equal(("user:u1", "u1"), moved);
        Assert.Equal("u1", s.Account!.Subject);
        Assert.Equal("u1@example.com", s.Account.Email);
        Assert.Equal("Amina", s.Account.DisplayName);
        Assert.Null(_store.Get("auth.session"));
        // Its refresh token works, and nothing was opened
        AssertTokenOf("u1", await s.GetAccessTokenAsync());
        Assert.Empty(_opened);

        moved = null;
        var next = Session((from, to) => moved = (from, to));
        next.Restore();
        Assert.Equal("u1", next.Account!.Subject);
        Assert.Null(moved);
    }

    [Fact]
    public async Task An_earlier_session_never_replaces_a_newer_account_and_a_broken_one_is_dropped()
    {
        _browserUser = "u2";
        await Session().SignInAsync();
        SetLegacy(DateTimeOffset.UtcNow.AddHours(1));
        var s = Session((_, _) => Assert.Fail("moved"));
        s.Restore();
        Assert.Equal("u2", Assert.Single(s.Accounts).UserId);

        var other = new MemoryStore();
        other.Set("auth.session", Encoding.UTF8.GetBytes("{\"Access\":\"x\",\"Refresh\":\"y\"}"));
        Assert.Null(LegacyViewerSession.MoveTo(other, "default"));
        Assert.Null(other.Get("auth.session"));
    }

    private void SetLegacy(DateTimeOffset expiresAt) => _store.Set("auth.session", JsonSerializer.SerializeToUtf8Bytes(new
    {
        Access = Jwt("u1"),
        IdToken = Token("{\"sub\":\"u1\",\"name\":\"Amina\"}"),
        Refresh = "rt-u1",
        ExpiresAt = expiresAt,
    }));

    /// <summary>The stored access token of <paramref name="user"/> is out of date.</summary>
    private Task ExpireAsync(string user)
    {
        var key = "aun/auth/account/" + user;
        var node = System.Text.Json.Nodes.JsonNode.Parse(_store.Get(key)!)!;
        node["tokens"]!["expires_at_ms"] = 1;
        _store.Set(key, Encoding.UTF8.GetBytes(node.ToJsonString()));
        return Task.CompletedTask;
    }

    private sealed class MemoryStore : ISecureStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _items = new();
        public bool Broken;
        public Action<string>? AfterGet;

        public byte[]? Get(string key)
        {
            if (Broken) throw new IOException("no keyring");
            var value = _items.GetValueOrDefault(key);
            AfterGet?.Invoke(key);
            return value;
        }

        public void Set(string key, byte[] value) => _items[key] = Broken ? throw new IOException("no keyring") : value;
        public void Delete(string key) => _items.TryRemove(Broken ? throw new IOException("no keyring") : key, out _);
        public string[] List(string prefix) => Broken ? throw new IOException("no keyring") : _items.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
    }

    private sealed class Browser : IBrowserLauncher
    {
        private readonly ViewerAccountsTests _owner;
        public Browser(ViewerAccountsTests owner) => _owner = owner;

        public void Open(Uri uri)
        {
            _owner._opened.Enqueue(uri);
            var q = HttpUtility.ParseQueryString(uri.Query);
            if (uri.AbsolutePath == "/logout" || !_owner._browserAnswers) return;
            var state = Uri.EscapeDataString(q["state"]!);
            var answer = _owner._callback?.Invoke(state) ?? (_owner._browserUser is { } user ? "code=code-" + user + "&state=" + state : "error=login_required&state=" + state);
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient();
                await http.GetAsync(q["redirect_uri"] + "?" + answer);
            });
        }
    }

    private async Task ServeAsync()
    {
        while (_server.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _server.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            var form = ctx.Request.HasEntityBody ? new StreamReader(ctx.Request.InputStream).ReadToEnd() : "";
            var f = HttpUtility.ParseQueryString(form);
            var json = "{}";
            if (ctx.Request.Url!.AbsolutePath == "/token/revoke") _revoked.Enqueue("token=" + f["token"]);
            else if (_outage) ctx.Response.StatusCode = 503;
            else if (_exchange is { } gate && !(f["grant_type"] == "refresh_token" && _refuseRefresh))
            {
                _exchange = null;
                _exchanging!.SetResult();
                _ = gate.Task.ContinueWith(_ => Answer(ctx, Tokens(f)));
                continue;
            }
            else if (f["grant_type"] == "refresh_token" && _refuseRefresh)
            {
                ctx.Response.StatusCode = 400;
                json = "{\"error\":\"invalid_grant\"}";
            }
            else json = Tokens(f);

            Answer(ctx, json);
        }
    }

    private string Tokens(System.Collections.Specialized.NameValueCollection f)
    {
        var user = (f["code"] ?? f["refresh_token"] ?? "")[(f["code"] != null ? 5 : 3)..];
        return "{\"access_token\":\"" + (_newest = Jwt(user, Interlocked.Increment(ref _issued))) + "\",\"refresh_token\":\"rt-" + user + "\",\"expires_in\":" + _expiresIn + ",\"token_type\":\"bearer\"}";
    }

    private static void Answer(HttpListenerContext ctx, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    /// <summary>Every token differs, as a server's do: a caller tells a renewed one from the one it had by its text.</summary>
    private static string Jwt(string user, int number = 0) => Token("{\"sub\":\"user:" + user + "\",\"jti\":\"" + number + "\",\"properties\":{\"id\":\"" + user + "\",\"email\":\"" + user + "@example.com\"}}");

    private static void AssertTokenOf(string user, string token)
    {
        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        using var json = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')));
        Assert.Equal("user:" + user, json.RootElement.GetProperty("sub").GetString());
    }

    private static string Token(string payload)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return B64("{\"alg\":\"ES256\"}") + "." + B64(payload) + ".sig";
    }
}
