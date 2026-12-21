using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

public sealed class VideosProfileTests
{
    private sealed class TestAuthSession : IAuthSession
    {
        public event EventHandler? AccountChanged;

        public AuthAccount? Account { get; private set; }
        public string Token { get; set; } = "bearer-token-1";
        public Exception? TokenError { get; set; }

        public void SetSignedIn(string? userId, string? email = "viewer@example.org", string? displayName = null)
        {
            Account = userId == null ? null : new AuthAccount(userId, email, displayName);
            AccountChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Restore() { }

        public Task SignInAsync(CancellationToken cancellationToken = default)
        {
            SetSignedIn("u1", "viewer@example.org", "Abdullah Al-Amin");
            return Task.CompletedTask;
        }

        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            if (TokenError != null) throw TokenError;
            if (Account == null) throw new AuthRequiredException("Not signed in");
            return Task.FromResult(Token);
        }

        public void SignOut() => SetSignedIn(null);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, string? Auth, string? Body)> Requests = new();
        public Func<HttpRequestMessage, string?, HttpResponseMessage> Responder = (_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"success":true,"result":{"profile":{"displayName":"Existing"}}}""") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var auth = request.Headers.Authorization?.ToString();
            lock (Requests)
            {
                Requests.Add((request.Method, request.RequestUri!.PathAndQuery, auth, body));
            }

            return Responder(request, body);
        }
    }

    private static (VideosProfileSession Session, TestAuthSession AuthSession, AuthViewModel AuthVm, RecordingHandler Handler) CreateHarness(
        string language = "en",
        string? timezone = "America/New_York",
        Action<string, string>? onCreated = null)
    {
        var authSession = new TestAuthSession();
        var authVm = new AuthViewModel(authSession);
        var handler = new RecordingHandler();
        var http = new HttpClient(handler);
        var api = new HttpVideosProfileClient(http, new Uri("https://api.videos.test"), authSession);
        var localizer = new Localizer(language);
        var session = new VideosProfileSession(
            authVm,
            () => authSession.Account is { Subject.Length: > 0 } a ? new VideosProfileAccount(a.Subject, a.Email, a.DisplayName) : null,
            api,
            localizer,
            timezone: () => timezone,
            onCreated: onCreated);
        return (session, authSession, authVm, handler);
    }

    [Fact]
    public async Task Missing_profile_404_opens_prompt_and_prefills_auth_display_name()
    {
        var (session, authSession, _, handler) = CreateHarness();
        using var _ = session;
        handler.Responder = (req, _) => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("""{"success":false,"error":"Profile not found"}"""),
        };

        authSession.SetSignedIn("usr_1", "abdullah@example.org", "  Abdullah Al-Amin  ");
        await session.EnsureCurrentAsync();

        Assert.NotNull(session.Prompt);
        Assert.Equal("usr_1", session.Prompt!.UserId);
        Assert.Equal("Abdullah Al-Amin", session.Prompt.DisplayName);
        Assert.True(session.Prompt.CanSubmit);
        Assert.False(session.IsProfileKnown("usr_1"));

        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("/api/profile?lang=en", req.Path);
        Assert.Equal("Bearer bearer-token-1", req.Auth);
    }

    [Theory]
    [InlineData("user@example.org", "user@example.org", "")]
    [InlineData("other@domain.test", "user@example.org", "")]
    [InlineData("@channel_handle", "user@example.org", "")]
    [InlineData("   ", "user@example.org", "")]
    [InlineData(null, "user@example.org", "")]
    [InlineData("  سارة علي  ", "sara@example.org", "سارة علي")]
    public void Prefill_rejects_emails_handles_and_blank_values(string? authName, string? email, string expected)
    {
        Assert.Equal(expected, VideosProfile.PrefillDisplayName(authName, email));
    }

    [Fact]
    public async Task Validation_rejects_empty_display_name_and_valid_submit_posts_only_displayName_and_timezone()
    {
        string? createdUser = null;
        string? createdName = null;
        var (session, authSession, _, handler) = CreateHarness(
            language: "ar",
            timezone: "Asia/Riyadh",
            onCreated: (u, n) => { createdUser = u; createdName = n; });
        using var _ = session;

        handler.Responder = (req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"success":false,"error":"Profile not found"}"""),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"success":true,"result":{"profile":{"id":"usr_new","displayName":"عمر الفاروق","resolvedDisplayName":"عمر الفاروق"}}}"""),
            };
        };

        // Auth name is an email -> pre-fill must be empty
        authSession.SetSignedIn("usr_new", "omar@example.org", "omar@example.org");
        await session.EnsureCurrentAsync();

        var prompt = Assert.IsType<VideosProfilePrompt>(session.Prompt);
        Assert.Equal("", prompt.DisplayName);
        Assert.False(prompt.CanSubmit);

        // Empty and whitespace submissions are rejected without calling POST /api/profiles
        prompt.DisplayName = "   ";
        Assert.False(prompt.CanSubmit);
        Assert.False(await prompt.SubmitAsync());
        Assert.Equal("profile.create.displayNameRequired", prompt.ErrorKey);
        Assert.Equal("أدخل اسمًا معروضًا.", prompt.ErrorText(new Localizer("ar")));
        Assert.Single(handler.Requests);

        // Typing clears the validation error
        prompt.DisplayName = "  عمر الفاروق  ";
        Assert.Null(prompt.ErrorKey);
        Assert.True(prompt.CanSubmit);

        // Valid submit sends POST /api/profiles with { displayName, timezone } only
        Assert.True(await prompt.SubmitAsync());
        Assert.Null(session.Prompt);
        Assert.True(session.IsProfileKnown("usr_new"));
        Assert.Equal("usr_new", createdUser);
        Assert.Equal("عمر الفاروق", createdName);

        Assert.Equal(2, handler.Requests.Count);
        var post = handler.Requests[1];
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal("/api/profiles?lang=ar", post.Path);
        Assert.Equal("Bearer bearer-token-1", post.Auth);

        using var doc = JsonDocument.Parse(post.Body!);
        var props = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
        Assert.Equal(2, props.Count);
        Assert.Equal("عمر الفاروق", props["displayName"]);
        Assert.Equal("Asia/Riyadh", props["timezone"]);

        // Subsequent checks for the same userId in this session do not re-fetch or re-prompt
        await session.EnsureCurrentAsync();
        Assert.Equal(2, handler.Requests.Count);
        Assert.Null(session.Prompt);
    }

    [Fact]
    public async Task Existing_profile_200_remembers_per_userId_without_showing_prompt()
    {
        var authSession = new TestAuthSession();
        // Already signed in at launch before VideosProfileSession is constructed
        authSession.SetSignedIn("usr_existing", "existing@example.org", "Existing User");
        var authVm = new AuthViewModel(authSession);
        var handler = new RecordingHandler
        {
            Responder = (req, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"success":true,"result":{"profile":{"id":"usr_existing","displayName":"Existing User"}}}"""),
            },
        };
        using var session = new VideosProfileSession(
            authVm,
            () => authSession.Account is { Subject.Length: > 0 } a ? new VideosProfileAccount(a.Subject, a.Email, a.DisplayName) : null,
            new HttpVideosProfileClient(new HttpClient(handler), new Uri("https://api.videos.test"), authSession),
            new Localizer("en"));

        await session.EnsureCurrentAsync();
        Assert.Null(session.Prompt);
        Assert.True(session.IsProfileKnown("usr_existing"));
        Assert.Single(handler.Requests);

        // Second check for same userId makes no extra HTTP call
        await session.EnsureCurrentAsync();
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("videos_banned")]
    [InlineData("videos_account_pending_deletion")]
    public async Task Forbidden_403_account_states_do_not_show_prompt(string code)
    {
        var (session, authSession, _, handler) = CreateHarness();
        using var _ = session;
        handler.Responder = (_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent($$"""{"success":false,"code":"{{code}}"}"""),
        };

        authSession.SetSignedIn("usr_blocked", "blocked@example.org", "Blocked User");
        await session.EnsureCurrentAsync();

        Assert.Null(session.Prompt);
        Assert.False(session.IsProfileKnown("usr_blocked"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData((HttpStatusCode)429)]
    public async Task Unauthorized_and_server_errors_are_fail_safe_and_do_not_show_prompt(HttpStatusCode status)
    {
        var (session, authSession, _, handler) = CreateHarness();
        using var _ = session;
        handler.Responder = (_, _) => new HttpResponseMessage(status)
        {
            Content = new StringContent("""{"success":false,"error":"temporary"}"""),
        };

        authSession.SetSignedIn("usr_err", "err@example.org", "User");
        await session.EnsureCurrentAsync();

        Assert.Null(session.Prompt);
        Assert.False(session.IsProfileKnown("usr_err"));
    }

    [Fact]
    public async Task Unauthenticated_guests_and_network_failures_do_not_show_prompt()
    {
        var (session, authSession, _, handler) = CreateHarness();
        using var _ = session;

        // Guest: no HTTP call and no prompt
        await session.EnsureCurrentAsync();
        Assert.Empty(handler.Requests);
        Assert.Null(session.Prompt);

        // Signed in while offline: fail-safe, no prompt, and not falsely marked as existing
        handler.Responder = (_, _) => throw new HttpRequestException("DNS lookup failed");
        authSession.SetSignedIn("usr_offline", "offline@example.org", "Offline User");
        await session.EnsureCurrentAsync();

        Assert.NotEmpty(handler.Requests);
        Assert.Null(session.Prompt);
        Assert.False(session.IsProfileKnown("usr_offline"));

        // Once network recovers and answers 404, re-checking opens the prompt
        handler.Responder = (_, _) => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"success":false}""") };
        await session.EnsureCurrentAsync();
        Assert.NotNull(session.Prompt);
        Assert.Equal("Offline User", session.Prompt!.DisplayName);
    }

    [Fact]
    public async Task Transient_submit_error_keeps_prompt_open_for_retry()
    {
        var failPost = true;
        var (session, authSession, _, handler) = CreateHarness(timezone: null);
        using var _ = session;
        handler.Responder = (req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"success":false}""") };
            }

            if (failPost)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("""{"success":false}""") };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"success":true,"result":{"profile":{"displayName":"Noor"}}}"""),
            };
        };

        authSession.SetSignedIn("usr_retry", "noor@example.org", "Noor");
        await session.EnsureCurrentAsync();

        var prompt = Assert.IsType<VideosProfilePrompt>(session.Prompt);
        Assert.False(await prompt.SubmitAsync());
        Assert.Equal("profile.create.failed", prompt.ErrorKey);
        Assert.Same(prompt, session.Prompt);

        failPost = false;
        Assert.True(await prompt.SubmitAsync());
        Assert.Null(session.Prompt);
        Assert.True(session.IsProfileKnown("usr_retry"));

        // When timezone is null, only displayName is sent in the JSON body
        using var doc = JsonDocument.Parse(handler.Requests.Last().Body!);
        var prop = Assert.Single(doc.RootElement.EnumerateObject());
        Assert.Equal("displayName", prop.Name);
        Assert.Equal("Noor", prop.Value.GetString());
    }

    [Fact]
    public void Local_iana_timezone_returns_iana_format()
    {
        Assert.Equal("UTC", VideosProfile.LocalIanaTimezone(TimeZoneInfo.Utc));
        var local = VideosProfile.LocalIanaTimezone();
        if (local != null)
        {
            Assert.True(local == "UTC" || local.Contains('/'), $"Expected IANA timezone, got '{local}'");
        }
    }

    [Fact]
    public async Task Pkce_auth_session_extracts_display_name_from_jwt_claims()
    {
        static string MakeJwt(string payload) =>
            "h." + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".s";

        var access = MakeJwt("""{"sub":"usr_pkce","properties":{"id":"usr_pkce","email":"amina@example.org","name":"Amina Khalid"}}""");
        var server = new SingleTokenHandler(access);
        var browser = new LoopbackBrowser();
        var store = new InMemorySecureStore();
        var pkce = new PkceAuthSession(new HttpClient(server), new Uri("https://auth.test"), "viewer", store, browser, "ok");

        await pkce.SignInAsync();
        Assert.Equal("usr_pkce", pkce.Account!.Subject);
        Assert.Equal("amina@example.org", pkce.Account.Email);
        Assert.Equal("Amina Khalid", pkce.Account.DisplayName);
    }

    [Fact]
    public void English_and_Arabic_profile_creation_strings_are_present_and_localized()
    {
        var keys = new[]
        {
            "profile.create.title",
            "profile.create.subtitle",
            "profile.create.displayNameLabel",
            "profile.create.displayNamePlaceholder",
            "profile.create.submit",
            "profile.create.saving",
            "profile.create.displayNameRequired",
            "profile.create.failed",
        };

        var en = new Localizer("en");
        var ar = new Localizer("ar");
        Assert.False(en.IsRtl);
        Assert.True(ar.IsRtl);

        var arabicLetters = new Regex(@"\p{IsArabic}");
        foreach (var key in keys)
        {
            Assert.True(en.Bundle("en").TryGetValue(key, out var enText) && !string.IsNullOrWhiteSpace(enText), $"Missing English key {key}");
            Assert.True(ar.Bundle("ar").TryGetValue(key, out var arText) && !string.IsNullOrWhiteSpace(arText), $"Missing Arabic key {key}");
            Assert.NotEqual(key, en[key]);
            Assert.NotEqual(key, ar[key]);
            Assert.NotEqual(en[key], ar[key]);
            Assert.Matches(arabicLetters, ar[key]);
            Assert.DoesNotMatch(arabicLetters, en[key]);
        }
    }

    private sealed class InMemorySecureStore : ISecureStore
    {
        private readonly Dictionary<string, byte[]> _items = new();
        public byte[]? Get(string key) => _items.TryGetValue(key, out var v) ? v : null;
        public void Set(string key, byte[] value) => _items[key] = value;
        public void Delete(string key) => _items.Remove(key);
        public string[] List(string prefix) => _items.Keys.ToArray();
    }

    private sealed class LoopbackBrowser : IBrowserLauncher
    {
        public void Open(Uri uri)
        {
            var q = HttpUtility.ParseQueryString(uri.Query);
            var redirect = new Uri(q["redirect_uri"]!);
            var state = q["state"];
            _ = Task.Run(async () =>
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, redirect.Port);
                using var stream = client.GetStream();
                var req = Encoding.ASCII.GetBytes($"GET /auth/callback?code=c1&state={state} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
                await stream.WriteAsync(req);
                using var reader = new StreamReader(stream);
                await reader.ReadToEndAsync();
            });
        }
    }

    private sealed class SingleTokenHandler : HttpMessageHandler
    {
        private readonly string _jwt;
        public SingleTokenHandler(string jwt) => _jwt = jwt;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"access_token":"{{_jwt}}","refresh_token":"r1","expires_in":3600}"""),
            });
    }
}
