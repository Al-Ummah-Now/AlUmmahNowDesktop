using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>What the viewer shows of its accounts; the session itself is tested on the real core (ViewerAccountsTests).</summary>
public sealed class AuthViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aun-accounts-" + Guid.NewGuid().ToString("N"));

    public AuthViewModelTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Session : IMultiAccountSession
    {
        public bool Refuse;
        public TaskCompletionSource? Browser;
        public int Added, Cancelled;
        public event EventHandler? AccountChanged;
        public AuthAccount? Account { get; private set; }
        public IReadOnlyList<StudioAccount> Accounts { get; private set; } = Array.Empty<StudioAccount>();
        public string? ActiveUserId => Account?.Subject;
        public void Restore() { }

        public void Use(string? id, params StudioAccount[] accounts)
        {
            Accounts = accounts;
            Account = id == null ? null : new AuthAccount(id, id + "@example.org");
            AccountChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task SignInAsync(CancellationToken ct = default)
        {
            if (Refuse) throw new AuthFailedException("refused");
            Use("u1", Of("u1"));
            return Task.CompletedTask;
        }

        public async Task AddAccountAsync(CancellationToken ct = default)
        {
            Added++;
            if (Refuse) throw new AuthFailedException("refused");
            if (Browser == null) return;
            try
            {
                await Browser.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Cancelled++;
                throw;
            }
        }

        public Task SwitchAsync(string userId, CancellationToken ct = default)
        {
            if (Refuse) throw new AuthFailedException("refused");
            Use(userId, Accounts.ToArray());
            return Task.CompletedTask;
        }

        public Task<string> GetAccessTokenAsync(CancellationToken ct = default) => Task.FromResult("token");
        public void SignOut() => Use(null);
    }

    private static StudioAccount Of(string id, string? name = null, bool needsReauth = false) => new(id, id + "@example.org", name, null, null, needsReauth);

    private sealed class RecordingContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback d, object? state) { Posts++; d(state); }
    }

    [Fact]
    public async Task Tracks_the_account_and_a_failed_sign_in()
    {
        var session = new Session();
        var vm = new AuthViewModel(session);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await vm.SignInAsync();
        Assert.True(vm.IsSignedIn);
        Assert.Equal("u1@example.org", vm.AccountName);
        Assert.Contains(nameof(AuthViewModel.IsSignedIn), changes);

        vm.SignOut();
        Assert.False(vm.IsSignedIn);
        session.Refuse = true;
        await vm.SignInAsync();
        Assert.True(vm.Failed);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Changes_from_worker_threads_reach_the_ui_context()
    {
        var session = new Session();
        var vm = new AuthViewModel(session);
        var ui = new RecordingContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            vm.Restore();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        await Task.Run(() => session.Use("u1", Of("u1")));
        Assert.Equal(1, ui.Posts);
        Assert.True(vm.IsSignedIn);
    }

    [Fact]
    public async Task Adding_an_account_never_blocks_the_menu_and_asking_again_starts_over()
    {
        var session = new Session { Browser = new TaskCompletionSource() };
        session.Use("u1", Of("u1"));
        var vm = new AuthViewModel(session);
        var first = vm.AddAccountAsync();
        Assert.False(vm.IsBusy);
        Assert.True(vm.IsSignedIn);
        var second = vm.AddAccountAsync();
        await first;
        Assert.Equal((2, 1), (session.Added, session.Cancelled));
        vm.SignOut();
        await second;
        Assert.Equal(2, session.Cancelled);

        session.Refuse = true;
        await vm.AddAccountAsync();
        Assert.False(vm.Failed);
    }

    private sealed class People : IViewerIdentityClient
    {
        public Func<Task> Before = () => Task.CompletedTask;
        public string Name = "Amina";

        public async Task<ViewerPerson> MeAsync(string? language, CancellationToken cancellationToken)
        {
            await Before();
            return new ViewerPerson(Name, null);
        }

        public Task<IReadOnlyList<StudioChannel>> MyChannelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StudioChannel>>(new[] { new StudioChannel("c1", "Noor", null, null, true, ChannelRole.Owner, Array.Empty<string>(), false) });
    }

    private (ViewerIdentityViewModel Vm, AuthViewModel Auth, Session Session, People Client) Identity(string language = "en")
    {
        var session = new Session();
        var auth = new AuthViewModel(session);
        var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        var client = new People();
        return (new ViewerIdentityViewModel(auth, store.Load(), store, new Localizer(language)) { Client = client }, auth, session, client);
    }

    [Theory]
    [InlineData("en", "Sign out", "Personal", "Sign-in needed")]
    [InlineData("ar", "تسجيل الخروج", "شخصي", "يلزم تسجيل الدخول")]
    public async Task The_menu_lists_the_other_people_and_names_who_signs_out(string language, string signOut, string personal, string needed)
    {
        var (vm, _, session, _) = Identity(language);
        session.Use("u1", Of("u1"));
        await vm.RefreshAsync();
        Assert.Empty(vm.OtherAccounts);
        Assert.Equal(signOut, vm.SignOutText);

        session.Use("u1", Of("u1"), Of("u2", "Maryam"), Of("u3", null, needsReauth: true));
        await vm.RefreshAsync();
        Assert.Equal(new[] { "u2", "u3" }, vm.OtherAccounts.Select(r => r.Id));
        Assert.Equal(new[] { personal, needed }, vm.OtherAccounts.Select(r => r.Tag));
        Assert.Equal("Maryam", vm.OtherAccounts[0].Name);
        Assert.All(vm.OtherAccounts, r => Assert.False(r.IsActive));
        Assert.Contains("Amina", vm.SignOutText);
    }

    [Fact]
    public async Task Switching_drops_the_acting_channel_and_name_at_once()
    {
        var (vm, auth, session, client) = Identity();
        session.Use("u1", Of("u1"), Of("u2"));
        await vm.RefreshAsync();
        vm.Choose(vm.Rows.Single(r => r.Kind == IdentityKind.Channel));
        Assert.Equal("c1", vm.ChannelId);

        var answer = new TaskCompletionSource();
        client.Before = () => answer.Task;
        await auth.SwitchAsync("u2");
        Assert.Null(vm.ChannelId);
        Assert.Equal("u2@example.org", vm.PersonName);
        answer.SetResult();
    }

    [Fact]
    public void An_account_under_a_new_id_keeps_its_acting_channel()
    {
        var settings = new AppSettings { ActingChannels = new Dictionary<string, string> { ["user:u1"] = "c1" } };
        Assert.True(settings.RenameAccount("user:u1", "u1"));
        Assert.Equal("c1", settings.ActingChannels["u1"]);
        Assert.Single(settings.ActingChannels);
        Assert.False(settings.RenameAccount("user:u1", "u1"));
        Assert.False(new AppSettings().RenameAccount("a", "b"));
    }
}
