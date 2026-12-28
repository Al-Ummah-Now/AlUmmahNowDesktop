using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Settings → General and Permissions (§14): the client's routes and bodies, the web's rules, and the view-models.</summary>
public sealed class StudioChannelSettingsTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioChannelSettingsClient _api;

    public StudioChannelSettingsTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioChannelSettingsClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private const string TeamJson = """
        {"success":true,"result":{"members":[{"userId":"u1","role":"owner","displayName":"Noor","isYou":true},{"userId":"u2","role":"admin","displayName":"Fatima"},{"userId":"u3","role":"editor"}],
         "invites":[{"id":"i1","role":"moderator","inviteeEmail":"a@b.org","expiresAt":"2026-12-10T00:00:00Z"}],"maxMembers":25}}
        """;

    // Client

    [Fact]
    public async Task TeamReadsMembersInvitesAndTheLimit()
    {
        _server.On("GET /v1/api/channels/c1/members", 200, TeamJson);
        var team = await _api.TeamAsync("c1");
        Assert.Equal(new[] { "u1", "u2", "u3" }, team.Members.Select(m => m.UserId));
        Assert.Equal(ChannelRole.Admin, team.Members[1].Role);
        Assert.True(team.Members[0].IsYou);
        Assert.Equal("a@b.org", team.Invites.Single().InviteeEmail);
        Assert.Equal(25, team.MaxMembers);
        Assert.Equal("c1", _server.Calls("GET /v1/api/channels/c1/members").Single().Headers["channelId"]);
    }

    [Theory]
    [InlineData("@noor", """{"handle":"noor","role":"editor"}""")]
    [InlineData("noor", """{"handle":"noor","role":"editor"}""")]
    [InlineData("name@example.org", """{"email":"name@example.org","role":"editor"}""")]
    public async Task InviteSendsAnEmailOrAHandle(string who, string body)
    {
        _server.On("POST /v1/api/channels/c1/invites", 200, TeamJson);
        await _api.InviteAsync("c1", who, ChannelRole.Editor);
        Assert.Equal(body, _server.Calls("POST /v1/api/channels/c1/invites").Single().Text);
    }

    [Fact]
    public async Task InviteNeverGivesTheOwnerRole()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _api.InviteAsync("c1", "@noor", ChannelRole.Owner));
        await Assert.ThrowsAsync<ArgumentException>(() => _api.ChangeRoleAsync("c1", "u2", ChannelRole.Owner));
    }

    [Fact]
    public async Task ARefusalWithSuccessFalseCarriesItsCode()
    {
        _server.On("POST /v1/api/channels/c1/invites", 200, """{"success":false,"code":"already_member"}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _api.InviteAsync("c1", "@noor", ChannelRole.Editor));
        Assert.Equal("already_member", ex.Code);
    }

    [Fact]
    public async Task RoleRemoveCancelAndActivityRoutes()
    {
        _server.On("PUT /v1/api/channels/c1/members/u3", 200, TeamJson);
        _server.On("DELETE /v1/api/channels/c1/members/u3", 200, """{"success":true}""");
        _server.On("DELETE /v1/api/channels/c1/invites/i1", 200, TeamJson);
        _server.On("GET /v1/api/channels/c1/audit", 200, """{"success":true,"result":{"entries":[{"id":"e1","action":"invite_sent","actorName":"Noor","newRole":"editor","createdAt":"2026-12-01T00:00:00Z"}],"nextCursor":"abc"}}""");
        await _api.ChangeRoleAsync("c1", "u3", ChannelRole.Moderator);
        await _api.RemoveMemberAsync("c1", "u3");
        await _api.CancelInviteAsync("c1", "i1");
        var page = await _api.ActivityAsync("c1", "x y");
        Assert.Equal("""{"role":"moderator"}""", _server.Calls("PUT /v1/api/channels/c1/members/u3").Single().Text);
        Assert.Single(_server.Calls("DELETE /v1/api/channels/c1/members/u3"));
        Assert.Single(_server.Calls("DELETE /v1/api/channels/c1/invites/i1"));
        Assert.Equal("?cursor=x%20y", _server.Calls("GET /v1/api/channels/c1/audit").Single().Query);
        Assert.Equal("abc", page.NextCursor);
        Assert.Equal(ChannelRole.Editor, page.Entries.Single().NewRole);
    }

    [Fact]
    public async Task PeopleAreMatchingChannelsWithoutThisOne()
    {
        _server.On("GET /v1/api/search/suggestions", 200, """{"data":[{"id":"c1","text":"Me","handle":"me"},{"id":"c7","text":"Noor Academy","handle":"nooracademy","thumbnailUrl":"https://x/a.png"}]}""");
        var people = await _api.PeopleAsync("c1", "@noor");
        Assert.Equal("c7", people.Single().Id);
        Assert.Equal("nooracademy", people.Single().Handle);
        var query = _server.Calls("GET /v1/api/search/suggestions").Single().Query;
        Assert.Contains("q=noor", query);
        Assert.Contains("types=channel", query);
        // An email or one letter asks nothing
        Assert.Empty(await _api.PeopleAsync("c1", "a@b.org"));
        Assert.Empty(await _api.PeopleAsync("c1", "@n"));
        Assert.Single(_server.Calls("GET /v1/api/search/suggestions"));
    }

    [Fact]
    public async Task MoveRoutesAndBody()
    {
        _server.On("GET /v1/api/channels/c1/move-offers", 200, """{"success":true,"result":{"offer":{"id":"o1","status":"offered","expiresAt":"2026-12-09T00:00:00Z","to":{"userId":"u2","name":"Fatima","nameLocalized":{"ar":"فاطمة"}}}}}""");
        _server.On("GET /v1/api/channels/c1/move-receivers", 200, """{"success":true,"result":{"items":[{"userId":"u2","name":"Fatima"}]}}""");
        _server.On("POST /v1/api/channels/c1/move-offers", 200, """{"success":true}""");
        _server.On("DELETE /v1/api/move-offers/o1", 200, """{"success":true}""");
        var state = await _api.MoveStateAsync("c1");
        Assert.Equal("o1", state.Offer!.Id);
        Assert.Equal("فاطمة", ChannelSettingsRules.MoveName(state.Offer.To, "ar"));
        Assert.Equal("u2", (await _api.MoveReceiversAsync("c1", "fat")).Single().UserId);
        Assert.Equal("?q=fat", _server.Calls("GET /v1/api/channels/c1/move-receivers").Single().Query);
        await _api.OfferMoveAsync("c1", "u2", "alnoor", keepContactEmail: true);
        Assert.Equal("""{"toUserId":"u2","confirm":"alnoor","keepContactEmail":true}""", _server.Calls("POST /v1/api/channels/c1/move-offers").Single().Text);
        await _api.WithdrawMoveAsync("o1");
        Assert.Single(_server.Calls("DELETE /v1/api/move-offers/o1"));
    }

    [Fact]
    public async Task DeleteChannelNamesTheNewMain()
    {
        _server.On("DELETE /v1/api/channels/c1", 200, """{"success":true,"result":{"newMainChannelId":"c2"}}""");
        Assert.Equal("c2", await _api.DeleteChannelAsync("c1", "c2"));
        Assert.Equal("?newMainChannelId=c2", _server.Calls("DELETE /v1/api/channels/c1").Single().Query);
    }

    [Fact]
    public async Task CreatorLimitsAreRead()
    {
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"tier":{"name":"Creator","nameAr":"صانع محتوى"},"limits":{"perHour":10,"perDay":50}}}""");
        var limits = await _api.CreatorAsync();
        Assert.True(limits.HasTier);
        Assert.Equal(10, limits.PerHour);
        Assert.Equal(50, limits.PerDay);
        Assert.Equal("صانع محتوى", limits.NameIn("ar"));
    }

    [Fact]
    public async Task TemplatesListSaveDefaultAndDelete()
    {
        _server.On("GET /v1/api/upload-defaults", 200, """
            {"success":true,"result":{"defaultTemplateId":"t2","templates":[
              {"id":"t1","name":"Weekly","nameLocalized":{"en":"Weekly","ar":"أسبوعي"},"usageCount":3,"template":{"title":"Week {{date}}","tags":["a","b"],"category":"khutbah","visibility":"unlisted","language":"ar"}},
              {"id":"t2","name":"Other","usageCount":0,"template":{"title":"T"}}]}}
            """);
        _server.On("POST /v1/api/upload-defaults", 200, """{"success":true}""");
        _server.On("PUT /v1/api/upload-defaults/t1", 200, """{"success":true}""");
        _server.On("PUT /v1/api/upload-defaults/t1/default", 200, """{"success":true}""");
        _server.On("DELETE /v1/api/upload-defaults/t1", 200, """{"success":true}""");
        var list = await _api.TemplatesAsync();
        Assert.Equal("t2", list.DefaultId);
        var t1 = list.Templates[0];
        Assert.Equal("أسبوعي", t1.NameIn("ar"));
        Assert.Equal(new[] { "a", "b" }, t1.Tags);
        Assert.Equal("unlisted", t1.Visibility);
        Assert.Equal("ar", t1.Language);

        await _api.SaveTemplateAsync(new UploadTemplate { NameAr = "جديد", TitleAr = "عنوان" });
        using (var body = JsonDocument.Parse(_server.Calls("POST /v1/api/upload-defaults").Single().Text))
        {
            Assert.Equal("جديد", body.RootElement.GetProperty("name").GetString());
            Assert.Equal("عنوان", body.RootElement.GetProperty("template").GetProperty("titleLocalized").GetProperty("ar").GetString());
        }

        await _api.SaveTemplateAsync(t1);
        await _api.SetDefaultTemplateAsync("t1");
        await _api.DeleteTemplateAsync("t1");
        Assert.Single(_server.Calls("PUT /v1/api/upload-defaults/t1"));
        Assert.Single(_server.Calls("PUT /v1/api/upload-defaults/t1/default"));
        Assert.Single(_server.Calls("DELETE /v1/api/upload-defaults/t1"));
        await Assert.ThrowsAsync<ArgumentException>(() => _api.SaveTemplateAsync(new UploadTemplate { NameEn = "x" }));
    }

    // Rules

    private static StudioChannel Channel(ChannelRole role, params string[] capabilities) =>
        new("c1", "Al Noor", "alnoor", null, true, role, capabilities, false);

    [Fact]
    public void WhoManagesWhichRole()
    {
        var owner = Channel(ChannelRole.Owner);
        var admin = Channel(ChannelRole.Admin, "channel.view_private", "members.view", "members.manage");
        var editor = Channel(ChannelRole.Editor, "video.upload");
        Assert.Equal(ChannelSettingsRules.MemberRoles, ChannelSettingsRules.Grantable(owner));
        Assert.Equal(new[] { ChannelRole.Editor, ChannelRole.Moderator }, ChannelSettingsRules.Grantable(admin));
        Assert.False(ChannelSettingsRules.CanManageRole(admin, ChannelRole.Admin));
        Assert.Empty(ChannelSettingsRules.Grantable(editor));
    }

    [Theory]
    [InlineData("alnoor", true)]
    [InlineData("@AlNoor", true)]
    [InlineData("⁦@alnoor⁩", true)]
    [InlineData(" alnoor ", true)]
    [InlineData("alnoo", false)]
    [InlineData("", false)]
    public void MoveIsConfirmedByTheHandle(string typed, bool ok) => Assert.Equal(ok, ChannelSettingsRules.MoveConfirmed(typed, "alnoor"));

    [Theory]
    [InlineData("Al Noor", true)]
    [InlineData("al noor", false)]
    [InlineData("Al", false)]
    public void DeleteIsConfirmedByTheName(string typed, bool ok) => Assert.Equal(ok, ChannelSettingsRules.DeleteConfirmed(typed, Channel(ChannelRole.Owner)));

    [Fact]
    public void ErrorAndActivityKeys()
    {
        Assert.Equal("member_limit", ChannelSettingsRules.TeamErrorKey("member_limit"));
        Assert.Equal("generic", ChannelSettingsRules.TeamErrorKey("something_new"));
        Assert.Equal("invite_sent_email", ChannelSettingsRules.ActivityKey(new TeamActivityEntry { Action = "invite_sent" }));
        Assert.Equal("invite_sent", ChannelSettingsRules.ActivityKey(new TeamActivityEntry { Action = "invite_sent", TargetUserId = "u4", TargetName = "Ibrahim" }));
        Assert.Equal(0, ChannelSettingsRules.DaysUntil(DateTimeOffset.UnixEpoch.AddHours(5), DateTimeOffset.UnixEpoch));
        Assert.Equal(2, ChannelSettingsRules.DaysUntil(DateTimeOffset.UnixEpoch.AddDays(2.5), DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData("image/png", "Logo", "Logo.png")]
    [InlineData("video/quicktime", "Intro", "Intro.mov")]
    [InlineData("audio/mpeg", "Nasheed.mp3", "Nasheed.mp3")]
    [InlineData("application/x-unknown", "a/b", "a_b")]
    public void SharedFilesDownloadUnderTheirName(string type, string name, string file) =>
        Assert.Equal(file, new StudioAsset { Id = "x", Name = name, ContentType = type }.FileName);

    [Fact]
    public void EveryTextTheRulesNameIsTranslated()
    {
        foreach (var language in new[] { "en", "ar" })
        {
            var l = new Localizer(language);
            foreach (var code in ChannelSettingsRules.TeamErrors.Append("generic")) Assert.NotEqual("studio.team.error." + code, l["studio.team.error." + code]);
            foreach (var code in ChannelSettingsRules.MoveErrors) Assert.NotEqual("studio.move.error." + code, l["studio.move.error." + code]);
            foreach (var action in ChannelSettingsRules.ActivityActions.Append("invite_sent_email")) Assert.NotEqual("studio.team.activity." + action, l["studio.team.activity." + action]);
            foreach (var v in TemplateVariable.All)
            {
                Assert.NotEqual("studio.uploadDefaults.variable." + v.Key, l["studio.uploadDefaults.variable." + v.Key]);
                Assert.NotEqual("studio.uploadDefaults.variable." + v.Key + ".example", l["studio.uploadDefaults.variable." + v.Key + ".example"]);
            }

            foreach (var role in ChannelSettingsRules.MemberRoles.Append(ChannelRole.Owner)) Assert.NotEqual("studio.team.role." + ChannelSettingsRules.RoleKey(role), TeamViewModel.RoleName(l, role));
        }
    }

    [Fact]
    public void ActivityAndInviteLinesReadInEachLanguage()
    {
        var at = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        var invite = new TeamInvite { Id = "i", Role = ChannelRole.Editor, ExpiresAt = at.AddDays(3).AddHours(1) };
        var changed = new TeamActivityEntry { Id = "e", Action = "role_changed", ActorName = "Noor", TargetName = "Yusuf", OldRole = ChannelRole.Editor, NewRole = ChannelRole.Moderator };
        var en = new Localizer("en");
        var ar = new Localizer("ar");
        Assert.Equal("Editor • expires in 3 days", TeamViewModel.InviteMeta(en, invite, at));
        Assert.DoesNotContain('3', TeamViewModel.InviteMeta(ar, invite, at).ToCharArray());
        Assert.Contains("٣", TeamViewModel.InviteMeta(ar, invite, at), StringComparison.Ordinal);
        Assert.Contains("Yusuf", TeamViewModel.ActivityLine(en, changed));
        Assert.Contains("Channel moderator", TeamViewModel.ActivityLine(en, changed));
        Assert.Equal("A deleted account was removed because their account was deleted", TeamViewModel.ActivityLine(en, new TeamActivityEntry { Id = "d", Action = "member_removed_account_deleted", TargetUserId = ChannelSettingsRules.DeletedUserId }));
    }

    [Fact]
    public void AnUnnamedPersonStartsALineWithACapitalAndANameKeepsItsSpelling()
    {
        var en = new Localizer("en");
        var ar = new Localizer("ar");
        var removed = new TeamActivityEntry { Id = "r", Action = "member_removed" };
        Assert.Equal("Someone removed someone", TeamViewModel.ActivityLine(en, removed));
        Assert.Equal("أزال شخص شخص", TeamViewModel.ActivityLine(ar, removed));
        Assert.Equal("amina removed someone", TeamViewModel.ActivityLine(en, new TeamActivityEntry { Id = "n", Action = "member_removed", ActorName = "amina" }));
        var invite = new TeamInvite { Id = "i", Role = ChannelRole.Editor };
        Assert.Equal("Someone", TeamViewModel.InviteeOf(en, invite));
        Assert.Equal("شخص", TeamViewModel.InviteeOf(ar, invite));
        Assert.Equal("Cancel the invitation for someone", TeamViewModel.CancelInviteLabel(en, invite));
    }

    // View-models

    private sealed class Setup
    {
        public required StudioShellViewModel Shell { get; init; }
        public required FakeAccounts Accounts { get; init; }
        public required GeneralViewModel General { get; init; }
        public required TeamViewModel Team { get; init; }
        public required UploadDefaultsViewModel Uploads { get; init; }
        public required ScriptedSettings Api { get; init; }
        public required StudioApiClient Client { get; init; }
    }

    private static async Task<Setup> CreateAsync(string role = "owner", string[]? capabilities = null, string features = """{"upload":true,"channelMove":true}""")
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "Noor", null, null, false));
        accounts.ActiveId = "u1";
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Al Noor", handle = "alnoor", isMain = true, role, capabilities = capabilities ?? Array.Empty<string>() },
                new { id = "c2", userId = "u1", name = "Second", handle = "second", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
            },
        });
        t.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        t.Responses["GET " + FeaturesClient.Route] = _ => "{\"version\":1,\"features\":" + features + "}";
        var client = new StudioApiClient(t);
        var shell = new StudioShellViewModel(accounts, client, new FeaturesClient(t));
        var api = new ScriptedSettings(new DemoStudioChannelSettings("en", () => new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)));
        var uploads = new UploadDefaultsViewModel(shell, api);
        var general = new GeneralViewModel(shell, api, uploads) { Language = () => "en" };
        var team = new TeamViewModel(shell, api, (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => shell.ActiveChannel != null && !general.IsLoading && (!general.IsAvailable || general.CanMove == false || general.Move != null || general.MoveLoadErrorKey != null));
        await ScreensSetup.Until(() => !team.IsLoading);
        return new Setup { Shell = shell, Accounts = accounts, General = general, Team = team, Uploads = uploads, Api = api, Client = client };
    }

    [Fact]
    public async Task OwnerSeesLimitsMoveDeleteAndTheirUploadDefaults()
    {
        var s = await CreateAsync();
        await ScreensSetup.Until(() => s.General.Limits != null && s.Uploads.Loaded);
        Assert.True(s.General.IsOwner && s.General.CanMove && s.General.CanDelete && s.General.CanSeeTeam);
        Assert.Equal(2, s.Uploads.Templates.Count);
        Assert.Equal("tpl-1", s.Uploads.DefaultId);
        var en = new Localizer("en");
        Assert.Equal(en["studio.general.ownedByYou"], s.General.OwnershipText(en));
        Assert.Contains("Creator", s.General.LimitsText(en));
        Assert.Equal(new[] { "c2" }, s.General.OtherChannels.Select(c => c.Id));
        Assert.Equal("c2", s.General.NewMainId);
    }

    [Fact]
    public async Task ATemplatesTagsAreEditedInTheTagField()
    {
        var s = await CreateAsync();
        await ScreensSetup.Until(() => s.Uploads.Loaded);
        s.Uploads.Edit(s.Uploads.Templates[0]);
        Assert.Equal(s.Uploads.Templates[0].Tags, s.Uploads.TagField.Tags);
        s.Uploads.TagField.Type("adab, " + new string('x', 60));
        await s.Uploads.SaveAsync();
        Assert.Equal("studio.tags.tooLong", s.Uploads.EditorErrorKey);
        Assert.NotNull(s.Uploads.Editing);
        s.Uploads.TagField.Type("#good_manners");
        Assert.Null(s.Uploads.EditorErrorKey);
        await s.Uploads.SaveAsync();
        Assert.Null(s.Uploads.Editing);
        Assert.Equal(new[] { "adab", "good manners" }, s.Uploads.Templates[0].Tags.TakeLast(2));
        s.Uploads.New();
        Assert.Empty(s.Uploads.TagField.Tags);
    }

    [Fact]
    public async Task MoveOfferNeedsTheReceiverAndTheHandle()
    {
        var s = await CreateAsync();
        await s.General.OpenMoveAsync();
        await ScreensSetup.Until(() => s.General.ReceiversLoaded);
        Assert.False(s.General.CanSendOffer);
        s.General.ChooseReceiver(s.General.Receivers.Single());
        s.General.MoveTyped = "@alno";
        Assert.False(s.General.CanSendOffer);
        s.General.MoveTyped = "@AlNoor";
        Assert.True(s.General.CanSendOffer);
        s.General.KeepContactEmail = true;
        await s.General.SendOfferAsync();
        Assert.Equal(("c1", "demo-21", "@AlNoor", true), s.Api.Offers.Single());
        Assert.Equal("studio.move.sent", s.General.MoveNotice!.Key);
        Assert.NotNull(s.General.Move?.Offer);
    }

    [Fact]
    public async Task MoveAsksForAFreshSignInOnceAndSendsAgain()
    {
        var s = await CreateAsync();
        await s.General.OpenMoveAsync();
        await ScreensSetup.Until(() => s.General.ReceiversLoaded);
        s.General.ChooseReceiver(s.General.Receivers.Single());
        s.General.MoveTyped = "alnoor";
        s.Api.ReauthOnce = true;
        var asked = new List<string>();
        s.General.Confirm = (key, _) =>
        {
            asked.Add(key);
            return Task.FromResult(true);
        };
        await s.General.SendOfferAsync();
        Assert.Equal(new[] { "studio.move.signIn" }, asked);
        Assert.Equal(1, s.Accounts.SignInsAgain);
        Assert.Equal(2, s.Api.OfferAttempts);
        Assert.Equal("studio.move.sent", s.General.MoveNotice!.Key);
    }

    [Fact]
    public async Task MoveWithoutTheFreshSignInSaysSo()
    {
        var s = await CreateAsync();
        await s.General.OpenMoveAsync();
        await ScreensSetup.Until(() => s.General.ReceiversLoaded);
        s.General.ChooseReceiver(s.General.Receivers.Single());
        s.General.MoveTyped = "alnoor";
        s.Api.ReauthOnce = true;
        s.Accounts.SignInAgainSucceeds = false;
        s.General.Confirm = (_, _) => Task.FromResult(true);
        await s.General.SendOfferAsync();
        Assert.Equal(1, s.Api.OfferAttempts);
        Assert.Equal("studio.move.error.reauth_required", s.General.MoveNotice!.Key);
        Assert.True(s.General.MoveNotice.IsError);
    }

    [Fact]
    public async Task MoveIsHiddenWhileTheFeatureIsOff()
    {
        var s = await CreateAsync(features: """{"upload":true}""");
        Assert.True(s.General.IsOwner);
        Assert.False(s.General.CanMove);
        await s.General.OpenMoveAsync();
        Assert.False(s.General.MoveOpen);
    }

    [Fact]
    public async Task DeleteNeedsTheExactNameAndAFailureIsShown()
    {
        var s = await CreateAsync();
        s.General.OpenDelete();
        s.General.DeleteTyped = "Al No";
        Assert.False(s.General.CanConfirmDelete);
        s.General.DeleteTyped = "Al Noor";
        Assert.True(s.General.CanConfirmDelete);
        await s.General.DeleteAsync();
        // The demo refuses deleting
        Assert.True(s.General.DeleteFailed);
        Assert.Equal(("c1", "c2"), s.Api.Deletes.Single());
    }

    [Fact]
    public async Task AdminSeesTheOwnerAndNoMoveOrDelete()
    {
        var s = await CreateAsync("admin", new[] { "channel.view_private", "members.view", "members.manage" });
        await ScreensSetup.Until(() => s.General.OwnerName != null);
        var en = new Localizer("en");
        Assert.False(s.General.IsOwner);
        Assert.False(s.General.CanMove);
        Assert.False(s.General.CanDelete);
        Assert.Contains("Abdullah Al-Amin", s.General.OwnershipText(en));
        Assert.Equal(en["studio.general.limitsOwnerOnly"], s.General.LimitsText(en));
        Assert.Equal(new[] { ChannelRole.Editor, ChannelRole.Moderator }, s.Team.Grantable);
        var fatima = s.Team.Team!.Members.Single(m => m.Role == ChannelRole.Admin);
        Assert.False(s.Team.CanManageMember(fatima));
        Assert.True(s.Team.CanManageMember(s.Team.Team.Members.Single(m => m.Role == ChannelRole.Editor)));
    }

    [Fact]
    public async Task EditorsAndModeratorsSeeNeitherPage()
    {
        var s = await CreateAsync("editor", new[] { "video.upload" });
        Assert.False(s.General.IsAvailable);
        Assert.False(s.Team.IsAvailable);
        Assert.Null(s.Team.Team);
        var pages = new StudioPages(s.Shell, new AlUmmahNow.Studio.Analytics.AnalyticsViewModel(s.Shell, s.Client));
        Assert.False(pages.IsVisible(StudioPages.General));
        Assert.False(pages.IsVisible(StudioPages.Permissions));
    }

    [Fact]
    public async Task InviteSuggestsChannelsAndShowsTheServersRefusal()
    {
        var s = await CreateAsync();
        Assert.Equal(4, s.Team.Team!.Members.Count);
        s.Team.InviteWho = "@noor";
        await s.Team.TypedAsync("@noor");
        Assert.Equal(2, s.Team.People.Count);
        s.Team.Pick(s.Team.People[0]);
        Assert.Equal("@nooracademy", s.Team.InviteWho);
        Assert.Empty(s.Team.People);
        s.Team.InviteRole = ChannelRole.Moderator;
        await s.Team.InviteAsync();
        Assert.Equal("studio.team.invited", s.Team.Notice!.Key);
        Assert.Equal(3, s.Team.Team!.Invites.Count);
        Assert.Equal("", s.Team.InviteWho);

        s.Team.InviteWho = "@missing";
        await s.Team.InviteAsync();
        Assert.Equal("studio.team.error.person_not_found", s.Team.Notice!.Key);
        Assert.True(s.Team.Notice.IsError);
    }

    [Fact]
    public async Task RoleRemoveAndCancelAskOrAct()
    {
        var s = await CreateAsync();
        var yusuf = s.Team.Team!.Members.Single(m => m.Role == ChannelRole.Editor);
        await s.Team.ChangeRoleAsync(yusuf, ChannelRole.Moderator);
        Assert.Equal(ChannelRole.Moderator, s.Team.Team!.Members.Single(m => m.UserId == yusuf.UserId).Role);

        var asked = new List<(string Key, object[] Args)>();
        s.Team.Confirm = (key, args) =>
        {
            asked.Add((key, args));
            return Task.FromResult(asked.Count > 1);
        };
        var en = new Localizer("en");
        await s.Team.RemoveAsync(yusuf, en);
        Assert.Equal(4, s.Team.Team!.Members.Count);
        await s.Team.RemoveAsync(yusuf, en);
        Assert.Equal(3, s.Team.Team!.Members.Count);
        Assert.Equal("studio.team.removeConfirm", asked[0].Key);
        Assert.Equal("Yusuf Ahmed", asked[0].Args.Single());

        await s.Team.CancelInviteAsync(s.Team.Team.Invites[0]);
        Assert.Single(s.Team.Team!.Invites);
        Assert.Equal("studio.team.inviteCancelled", s.Team.Notice!.Key);
        // The owner is never managed, nor yourself
        Assert.False(s.Team.CanManageMember(s.Team.Team.Members.Single(m => m.Role == ChannelRole.Owner)));
    }

    [Fact]
    public async Task ActivityLoadsOnItsTabAndShowsMore()
    {
        var s = await CreateAsync();
        s.Team.Tab = "activity";
        await ScreensSetup.Until(() => s.Team.ActivityLoaded && !s.Team.ActivityLoading);
        Assert.Equal(6, s.Team.Activity.Count);
        Assert.Equal("page-2", s.Team.ActivityCursor);
        await s.Team.MoreActivityAsync();
        Assert.Equal(9, s.Team.Activity.Count);
        Assert.Null(s.Team.ActivityCursor);
    }

    [Theory]
    [InlineData("en", "We couldn’t load the activity. Please try again.")]
    [InlineData("ar", "تعذّر تحميل النشاط. حاول مرة أخرى.")]
    public async Task AFailedActivityTalksAboutTheActivityNotTheTeam(string language, string words)
    {
        var s = await CreateAsync();
        s.Api.ActivityFails = true;
        s.Team.Tab = "activity";
        await ScreensSetup.Until(() => s.Team.ActivityFailed && !s.Team.ActivityLoading);
        Assert.Null(s.Team.LoadErrorKey);
        Assert.Equal(words, new Localizer(language)[TeamViewModel.ActivityFailedKey]);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        // Neither desktop page falls back to the team's words for it
        foreach (var os in new[] { "Linux", "Windows" })
        {
            var page = File.ReadAllText(Path.Combine(root!.FullName, "src", "AlUmmahNow.Studio." + os, "StudioPermissionsPage.cs"));
            Assert.Contains("TeamViewModel.ActivityFailedKey", page, StringComparison.Ordinal);
            Assert.DoesNotContain("studio.team.error.loadFailed", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ChangingChannelStartsAgain()
    {
        var s = await CreateAsync();
        s.Team.InviteWho = "@x";
        s.General.OpenDelete();
        s.Shell.SelectChannel(s.Shell.Channels.Single(c => c.Id == "c2"));
        Assert.Equal("", s.Team.InviteWho);
        Assert.False(s.General.DeleteOpen);
        await ScreensSetup.Until(() => s.Team.Team != null && !s.Team.IsLoading);
        Assert.Equal("c2", s.Api.TeamReads.Last());
    }

    [Fact]
    public async Task ATeamChangeThatFinishesAfterAChannelSwitchChangesNothing()
    {
        var s = await CreateAsync();
        var slowInvite = new TaskCompletionSource();
        s.Api.Hold = () => slowInvite.Task;
        s.Team.InviteWho = "@nooracademy";
        var invite = s.Team.InviteAsync();
        Assert.Equal("invite", s.Team.Busy);

        s.Shell.SelectChannel(s.Shell.Channels.Single(c => c.Id == "c2"));
        await ScreensSetup.Until(() => s.Team.Team != null && !s.Team.IsLoading);
        var second = s.Team.Team!;
        Assert.Null(s.Team.Busy);

        // A role change on the new channel is under way when the old invitation comes back
        var slowRole = new TaskCompletionSource();
        s.Api.Hold = () => slowRole.Task;
        var member = second.Members.First(m => s.Team.CanManageMember(m));
        var role = s.Team.Grantable.First(r => r != member.Role);
        var change = s.Team.ChangeRoleAsync(member, role);
        Assert.Equal(member.UserId, s.Team.Busy);

        slowInvite.SetResult();
        await invite;
        Assert.Same(second, s.Team.Team);
        Assert.Null(s.Team.Notice);
        Assert.Equal(member.UserId, s.Team.Busy);

        slowRole.SetResult();
        await change;
        Assert.Null(s.Team.Busy);
        Assert.Equal("studio.team.roleSaved", s.Team.Notice!.Key);
    }

    [Fact]
    public async Task ARoleChangeOrRemovalFromTheChannelLeftBehindChangesNothing()
    {
        foreach (var removal in new[] { false, true })
        {
            var s = await CreateAsync();
            s.Team.Confirm = (_, _) => Task.FromResult(true);
            var slow = new TaskCompletionSource();
            s.Api.Hold = () => slow.Task;
            var yusuf = s.Team.Team!.Members.Single(m => m.Role == ChannelRole.Editor);
            var pending = removal ? s.Team.RemoveAsync(yusuf, new Localizer("en")) : s.Team.ChangeRoleAsync(yusuf, ChannelRole.Moderator);
            Assert.Equal(yusuf.UserId, s.Team.Busy);

            s.Shell.SelectChannel(s.Shell.Channels.Single(c => c.Id == "c2"));
            await ScreensSetup.Until(() => s.Team.Team != null && !s.Team.IsLoading);
            var second = s.Team.Team!;
            slow.SetResult();
            await pending;
            Assert.Same(second, s.Team.Team);
            Assert.Null(s.Team.Notice);
            Assert.Null(s.Team.Busy);
        }
    }

    [Fact]
    public async Task SuggestionsForTheChannelLeftBehindNeverReachTheNewOne()
    {
        var s = await CreateAsync();
        var slow = new TaskCompletionSource();
        s.Api.Hold = () => slow.Task;
        var typed = s.Team.TypedAsync("@noor");
        s.Shell.SelectChannel(s.Shell.Channels.Single(c => c.Id == "c2"));
        slow.SetResult();
        await typed;
        Assert.Empty(s.Team.People);
        Assert.Equal("", s.Team.InviteWho);
    }

    [Fact]
    public async Task SendStaysBusyThroughTheSignInAndStopsWhenTheChannelChanges()
    {
        var s = await CreateAsync();
        await s.General.OpenMoveAsync();
        await ScreensSetup.Until(() => s.General.ReceiversLoaded);
        s.General.ChooseReceiver(s.General.Receivers.Single());
        s.General.MoveTyped = "alnoor";
        s.Api.ReauthOnce = true;
        var answer = new TaskCompletionSource<bool>();
        s.General.Confirm = (_, _) => answer.Task;
        var send = s.General.SendOfferAsync();
        Assert.Equal("send", s.General.MoveBusy);
        Assert.False(s.General.CanSendOffer);

        s.Shell.SelectChannel(s.Shell.Channels.Single(c => c.Id == "c2"));
        answer.SetResult(true);
        await send;
        Assert.Equal(0, s.Accounts.SignInsAgain);
        Assert.Equal(1, s.Api.OfferAttempts);
        Assert.Empty(s.Api.Offers);
        Assert.Null(s.General.MoveNotice);
        Assert.Null(s.General.MoveBusy);
    }

    [Fact]
    public void AnAssetNamedDotOrDotDotSavesUnderItsId()
    {
        foreach (var name in new[] { ".", "..", " .. " })
        {
            var asset = new StudioAsset { Id = "a1", Name = name, ContentType = "image/png" };
            Assert.Equal("a1.png", asset.FileName);
        }
    }

    [Fact]
    public async Task UploadDefaultsCreateEditDefaultAndDelete()
    {
        var s = await CreateAsync();
        await ScreensSetup.Until(() => s.Uploads.Loaded);
        var u = s.Uploads;
        u.New();
        Assert.True(u.IsNew);
        await u.SaveAsync();
        Assert.Equal("studio.uploadDefaults.nameRequired", u.EditorErrorKey);
        u.Editing!.NameAr = "قالب";
        await u.SaveAsync();
        Assert.Equal("studio.uploadDefaults.titleRequired", u.EditorErrorKey);
        u.Editing!.NameAr = "أسبوعي";
        u.Editing.TitleEn = "Week {{date}}";
        await u.SaveAsync();
        Assert.Null(u.Editing);
        Assert.Equal(3, u.Templates.Count);

        var quran = u.Templates.Single(t => t.Id == "tpl-2");
        u.Edit(quran);
        Assert.False(u.IsNew);
        Assert.NotSame(quran, u.Editing);
        u.Editing!.NameEn = "Changed";
        Assert.Equal("Quran recitation", u.Templates.Single(t => t.Id == "tpl-2").NameEn);
        u.CancelEdit();

        await u.SetDefaultAsync(quran);
        Assert.Equal("tpl-2", u.DefaultId);
        var asked = new List<object[]>();
        u.Language = () => "ar";
        u.Confirm = (_, args) =>
        {
            asked.Add(args);
            return Task.FromResult(true);
        };
        await u.DeleteAsync(quran);
        Assert.Equal("تلاوة القرآن", asked.Single().Single());
        Assert.DoesNotContain(u.Templates, t => t.Id == "tpl-2");
    }

    [Fact]
    public async Task ATemplateNeverSuggestsTheTagsOfTheChannelBefore()
    {
        var s = await CreateAsync();
        var tags = new ChannelTags();
        s.Uploads.TagsApi = tags;
        s.Uploads.TagField.Show();
        Assert.Equal(new[] { "of c1" }, s.Uploads.TagField.Suggestions.Select(t => t.Tag));
        s.Shell.SelectChannel(s.Shell.Channels.First(c => c.Id == "c2"));
        Assert.Equal(new[] { "of c2" }, s.Uploads.TagField.Suggestions.Select(t => t.Tag));
    }

    /// <summary>Each channel has one tag, named after it.</summary>
    private sealed class ChannelTags : ITagsApi
    {
        public Task<IReadOnlyList<TagSuggestion>> TagSuggestionsAsync(string channelId, string query, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagSuggestion>>(new[] { new TagSuggestion("of " + channelId, "en", "channel") });

        public Task<VideoTags> VideoTagsAsync(string channelId, VideoTagText video, IReadOnlyList<string> tags, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VideoTags(Array.Empty<TagSuggestion>(), false));

        public Task<IReadOnlyList<TagCounterpart>> TagCounterpartsAsync(string channelId, IReadOnlyList<string> tags, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TagCounterpart>>(Array.Empty<TagCounterpart>());
    }

    [Fact]
    public async Task UploadDefaultsAreHiddenWhileUploadIsOff()
    {
        var s = await CreateAsync(features: """{"channelMove":true}""");
        Assert.False(s.Uploads.IsAvailable);
        Assert.False(s.Uploads.Loaded);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task EveryDemoSceneReachesItsFrame(string language)
    {
        foreach (var scene in SettingsScenes.General.Concat(SettingsScenes.Permissions).Prepend(null))
        {
            var s = await CreateAsync();
            s.General.Language = () => language;
            await ScreensSetup.Until(() => s.Uploads.Loaded && s.General.Limits != null);
            if (scene != null) await SettingsScenes.RunAsync(s.General, s.Team, scene);
            if (scene == null || SettingsScenes.PageOf(scene) == StudioPages.General) Assert.True(SettingsScenes.GeneralOk(s.General, scene), scene);
            if (scene == null || SettingsScenes.PageOf(scene) == StudioPages.Permissions) Assert.True(SettingsScenes.PermissionsOk(s.Team, scene), scene);
        }
    }
}

/// <summary>The demo's answers, with what was asked recorded and a one-time fresh sign-in refusal.</summary>
internal sealed class ScriptedSettings : IStudioChannelSettingsApi
{
    private readonly DemoStudioChannelSettings _demo;

    public ScriptedSettings(DemoStudioChannelSettings demo) => _demo = demo;

    public readonly List<(string Channel, string To, string Confirm, bool Keep)> Offers = new();
    public readonly List<(string Channel, string? NewMain)> Deletes = new();
    public readonly List<string> TeamReads = new();
    public bool ReauthOnce;
    public bool ActivityFails;
    public int OfferAttempts;

    public Task<TeamState> TeamAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (TeamReads) TeamReads.Add(channelId);
        return _demo.TeamAsync(channelId, cancellationToken);
    }

    /// <summary>When set, team changes and suggestions wait for it first (a slow server).</summary>
    public Func<Task>? Hold;

    private async Task Wait()
    {
        if (Hold is { } hold) await hold();
    }

    public async Task<TeamState> InviteAsync(string channelId, string who, ChannelRole role, CancellationToken cancellationToken = default)
    {
        await Wait();
        return await _demo.InviteAsync(channelId, who, role, cancellationToken);
    }

    public async Task<IReadOnlyList<TeamPerson>> PeopleAsync(string channelId, string query, CancellationToken cancellationToken = default)
    {
        await Wait();
        return await _demo.PeopleAsync(channelId, query, cancellationToken);
    }

    public async Task<TeamState> CancelInviteAsync(string channelId, string inviteId, CancellationToken cancellationToken = default)
    {
        await Wait();
        return await _demo.CancelInviteAsync(channelId, inviteId, cancellationToken);
    }

    public async Task<TeamState> ChangeRoleAsync(string channelId, string userId, ChannelRole role, CancellationToken cancellationToken = default)
    {
        await Wait();
        return await _demo.ChangeRoleAsync(channelId, userId, role, cancellationToken);
    }

    public async Task RemoveMemberAsync(string channelId, string userId, CancellationToken cancellationToken = default)
    {
        await Wait();
        await _demo.RemoveMemberAsync(channelId, userId, cancellationToken);
    }
    public Task<TeamActivityPage> ActivityAsync(string channelId, string? cursor, CancellationToken cancellationToken = default) =>
        ActivityFails ? throw StudioApiException.FromServer("Down", 503, "unavailable") : _demo.ActivityAsync(channelId, cursor, cancellationToken);
    public Task<CreatorLimits> CreatorAsync(CancellationToken cancellationToken = default) => _demo.CreatorAsync(cancellationToken);
    public Task<MoveState> MoveStateAsync(string channelId, CancellationToken cancellationToken = default) => _demo.MoveStateAsync(channelId, cancellationToken);
    public Task<IReadOnlyList<MovePerson>> MoveReceiversAsync(string channelId, string query, CancellationToken cancellationToken = default) => _demo.MoveReceiversAsync(channelId, query, cancellationToken);

    public Task OfferMoveAsync(string channelId, string toUserId, string confirm, bool keepContactEmail, CancellationToken cancellationToken = default)
    {
        OfferAttempts++;
        if (ReauthOnce)
        {
            ReauthOnce = false;
            throw StudioApiException.FromServer("Sign in again", 403, "reauth_required");
        }

        Offers.Add((channelId, toUserId, confirm, keepContactEmail));
        return _demo.OfferMoveAsync(channelId, toUserId, confirm, keepContactEmail, cancellationToken);
    }

    public Task WithdrawMoveAsync(string offerId, CancellationToken cancellationToken = default) => _demo.WithdrawMoveAsync(offerId, cancellationToken);

    public Task<string?> DeleteChannelAsync(string channelId, string? newMainChannelId, CancellationToken cancellationToken = default)
    {
        Deletes.Add((channelId, newMainChannelId));
        return _demo.DeleteChannelAsync(channelId, newMainChannelId, cancellationToken);
    }

    public Task<UploadTemplateList> TemplatesAsync(CancellationToken cancellationToken = default) => _demo.TemplatesAsync(cancellationToken);
    public Task SaveTemplateAsync(UploadTemplate template, CancellationToken cancellationToken = default) => _demo.SaveTemplateAsync(template, cancellationToken);
    public Task DeleteTemplateAsync(string templateId, CancellationToken cancellationToken = default) => _demo.DeleteTemplateAsync(templateId, cancellationToken);
    public Task SetDefaultTemplateAsync(string templateId, CancellationToken cancellationToken = default) => _demo.SetDefaultTemplateAsync(templateId, cancellationToken);
}
