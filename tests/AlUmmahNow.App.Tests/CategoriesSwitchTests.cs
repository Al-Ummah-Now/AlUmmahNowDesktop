using System.Net;
using System.Text;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>The TV's Home while an admin hides the video categories from viewers (AlUmmahNow #3063).</summary>
public class CategoriesSwitchTests
{
    private const string Hidden = """{"success":true,"result":{"categories":[],"hidden":true}}""";
    private const string Shown = """{"success":true,"result":{"categories":[{"value":"fiqh"}],"hidden":false}}""";
    private const string Before3063 = """{"success":true,"result":{"categories":[{"value":"fiqh"}]}}""";

    private readonly string _file = Path.Combine(Path.GetTempPath(), "aun-categories-" + Guid.NewGuid().ToString("N"), "settings.json");
    private readonly List<string?> _asked = new();

    /// <summary>The titles of Home's rows after a start of the app: what is known is read from the device.</summary>
    private async Task<string[]> Start(Func<CancellationToken, Task<bool>> ask, TimeSpan? wait = null)
    {
        _asked.Clear();
        var store = new SettingsStore(_file);
        var catalog = new FakeCatalog();
        catalog.Videos.Add(FakeCatalog.Ready("v", "fiqh"));
        catalog.FailWhen = query =>
        {
            _asked.Add(query.Category);
            return false;
        };
        var home = new HomeViewModel(catalog, new Localizer("en"), new Navigator(),
            categoriesHidden: new CategoriesSwitch(ask, store.Load(), store, wait).AreHiddenAsync);
        await home.LoadAsync();
        Assert.Equal(LoadState.Content, home.State);
        return home.Rails.Select(rail => rail.Title).ToArray();
    }

    private Task<string[]> Start(string? answer) => Start(new HttpCatalogClient(new HttpClient(new Wire(answer)), new Uri("https://api.example")).AreCategoriesHiddenAsync);

    private static readonly string[] Without = { "Latest", "Most watched" }, With = { "Latest", "Most watched", "Fiqh" };

    [Fact]
    public async Task Hidden_there_are_no_category_rows_and_none_is_asked_for()
    {
        Assert.Equal(Without, await Start(Hidden));
        Assert.All(_asked, Assert.Null);
    }

    [Theory]
    [InlineData(Shown)]
    [InlineData(Before3063)]
    public async Task Otherwise_the_rows_are_as_before(string answer)
    {
        Assert.Equal(With, await Start(answer));
        Assert.Equal(9, _asked.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no json")]
    [InlineData("""{"success":false}""")]
    public async Task Without_an_answer_the_last_one_counts_and_at_first_they_are_shown(string? unreadable)
    {
        Assert.Equal(With, await Start(unreadable));
        await Start(Hidden);
        Assert.Equal(Without, await Start(unreadable));
        await Start(Shown);
        Assert.Equal(With, await Start(unreadable));
    }

    [Fact]
    public async Task An_answer_after_the_wait_counts_from_the_next_start_on()
    {
        var answer = new TaskCompletionSource<bool>();
        Assert.Equal(With, await Start(_ => answer.Task, TimeSpan.Zero));
        answer.SetResult(true);
        Assert.Equal(Without, await Start(_ => new TaskCompletionSource<bool>().Task, TimeSpan.Zero));
    }

    private sealed class Wire : HttpMessageHandler
    {
        private readonly string? _answer;
        public Wire(string? answer) => _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/categories", request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(_answer == null ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content = new StringContent(_answer ?? "", Encoding.UTF8, "application/json"),
            });
        }
    }
}
