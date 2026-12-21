using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class VideosProfileStudioTests
{
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();

    public VideosProfileStudioTests()
    {
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { success = true, data = Array.Empty<object>() });
    }

    private (StudioShellViewModel Shell, VideosProfileSession Session, Dictionary<string, string> SavedNames) CreateStudioHarness(
        string language = "en",
        string? timezone = "Europe/London")
    {
        var savedNames = new Dictionary<string, string>();
        var profileClient = new ProfileClient(_transport);
        var localizer = new Localizer(language);
        var shell = new StudioShellViewModel(
            _accounts,
            new StudioApiClient(_transport),
            profiles: profileClient,
            language: language,
            knownNames: savedNames,
            saveNames: names =>
            {
                savedNames.Clear();
                foreach (var kv in names) savedNames[kv.Key] = kv.Value;
            });
        var session = new VideosProfileSession(
            shell,
            () => shell.ActiveAccount is { NeedsReauth: false, UserId.Length: > 0 } a ? new VideosProfileAccount(a.UserId, a.Email, a.DisplayName) : null,
            profileClient,
            localizer,
            timezone: () => timezone,
            onCreated: shell.SetAccountProfileName,
            onAuthRequired: shell.ReportAuthRequired);
        return (shell, session, savedNames);
    }

    [Fact]
    public async Task Studio_launch_while_signed_in_with_404_prompts_and_submit_creates_profile_and_updates_account_name()
    {
        _accounts.Saved.Add(new StudioAccount("usr_s1", "creator@example.org", "  Zayd Ibn Harithah  ", null, null, false));
        _accounts.ActiveId = "usr_s1";
        _transport.Responses["GET " + ProfileClient.Route] = _ => throw StudioApiException.FromServer("not found", 404, null);
        _transport.Responses["POST " + VideosProfile.CreateRoute] = req =>
            FakeTransport.Json(new { success = true, result = new { profile = new { id = "usr_s1", displayName = "Zayd", resolvedDisplayName = "Zayd" } } });

        var (shell, session, savedNames) = CreateStudioHarness();
        using var _ = session;

        await shell.InitializeAsync();
        await session.EnsureCurrentAsync();

        var prompt = Assert.IsType<VideosProfilePrompt>(session.Prompt);
        Assert.Equal("usr_s1", prompt.UserId);
        Assert.Equal("Zayd Ibn Harithah", prompt.DisplayName);

        prompt.DisplayName = "   ";
        Assert.False(await prompt.SubmitAsync());
        Assert.Equal("profile.create.displayNameRequired", prompt.ErrorKey);
        Assert.Empty(_transport.Calls("POST " + VideosProfile.CreateRoute));

        prompt.DisplayName = "  Zayd  ";
        Assert.True(await prompt.SubmitAsync());
        Assert.Null(session.Prompt);
        Assert.True(session.IsProfileKnown("usr_s1"));
        Assert.Equal("Zayd", shell.ActiveAccountName);
        Assert.Equal("Zayd", savedNames["usr_s1"]);

        var post = Assert.Single(_transport.Calls("POST " + VideosProfile.CreateRoute));
        using var doc = JsonDocument.Parse(post.BodyJson!);
        Assert.Equal("Zayd", doc.RootElement.GetProperty("displayName").GetString());
        Assert.Equal("Europe/London", doc.RootElement.GetProperty("timezone").GetString());
    }

    [Fact]
    public async Task Studio_post_sign_in_and_account_switch_check_each_user_once_per_session()
    {
        var hasProfile = new HashSet<string> { "usr_1" };
        _transport.Responses["GET " + ProfileClient.Route] = _ =>
        {
            var active = _accounts.Active!.UserId;
            if (hasProfile.Contains(active))
            {
                return FakeTransport.Json(new { success = true, result = new { profile = new { id = active, resolvedDisplayName = "Known Creator" } } });
            }

            throw StudioApiException.FromServer("not found", 404, null);
        };
        _transport.Responses["POST " + VideosProfile.CreateRoute] = _ =>
        {
            var active = _accounts.Active!.UserId;
            hasProfile.Add(active);
            return FakeTransport.Json(new { success = true, result = new { profile = new { id = active, resolvedDisplayName = "Second Creator" } } });
        };

        var (shell, session, _) = CreateStudioHarness();
        using var _ = session;
        await shell.InitializeAsync();
        Assert.Null(session.Prompt);

        // First account signs in and already has a profile (200) -> no prompt
        _accounts.NextSignIn = new StudioAccount("usr_1", "one@example.org", "one@example.org", null, null, false);
        await shell.SignInAsync(SignInMode.Default);
        await session.EnsureCurrentAsync();
        Assert.Null(session.Prompt);
        Assert.True(session.IsProfileKnown("usr_1"));

        // Second account signs in without a profile (404) and email-like auth name -> empty prefill prompt
        _accounts.Saved.Add(new StudioAccount("usr_2", "two@example.org", "two@example.org", null, null, false));
        await shell.SwitchAccountAsync("usr_2");
        await session.EnsureCurrentAsync();

        var prompt = Assert.IsType<VideosProfilePrompt>(session.Prompt);
        Assert.Equal("usr_2", prompt.UserId);
        Assert.Equal("", prompt.DisplayName);

        prompt.DisplayName = "Second Creator";
        Assert.True(await prompt.SubmitAsync());
        Assert.Null(session.Prompt);
        Assert.True(session.IsProfileKnown("usr_2"));

        // Switching back to usr_1 does not prompt
        await shell.SwitchAccountAsync("usr_1");
        await session.EnsureCurrentAsync();
        Assert.Null(session.Prompt);
    }

    [Theory]
    [InlineData("banned_403")]
    [InlineData("pending_deletion_403")]
    [InlineData("unauthorized_401")]
    [InlineData("server_500")]
    [InlineData("network")]
    [InlineData("needs_reauth")]
    public async Task Studio_fail_safe_states_never_show_profile_prompt(string scenario)
    {
        var needsReauth = scenario == "needs_reauth";
        _accounts.Saved.Add(new StudioAccount("usr_fs", "fs@example.org", "Creator", null, null, needsReauth));
        _accounts.ActiveId = "usr_fs";
        _transport.Responses["GET " + ProfileClient.Route] = _ => scenario switch
        {
            "banned_403" => throw StudioApiException.FromServer("banned", 403, "videos_banned"),
            "pending_deletion_403" => throw StudioApiException.FromServer("pending deletion", 403, "videos_account_pending_deletion"),
            "unauthorized_401" => throw new AuthRequiredException("expired"),
            "server_500" => throw StudioApiException.FromServer("down", 500, null),
            _ => throw StudioApiException.Network("offline", new HttpRequestException()),
        };

        var (shell, session, _) = CreateStudioHarness();
        using var _ = session;
        await shell.InitializeAsync();
        await session.EnsureCurrentAsync();

        Assert.Null(session.Prompt);
    }
}
