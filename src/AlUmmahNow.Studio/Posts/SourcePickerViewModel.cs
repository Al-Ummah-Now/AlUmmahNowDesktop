using System.Collections.ObjectModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Posts;

/// <summary>A found passage, with its context once asked for (web SourceResult).</summary>
public sealed partial class SourceResult : ObservableObject
{
    public SourceResult(QafPassage passage, string citation)
    {
        Passage = passage;
        Citation = citation;
    }

    public QafPassage Passage { get; }

    /// <summary>The book, the author and the pages, in the post's language.</summary>
    public string Citation { get; }

    /// <summary>Insert quotation: only with a Qaf link to cite.</summary>
    public bool CanInsert => StudioSources.IsPassageUrl(Passage.Url);

    /// <summary>Read in Turath: only a Turath link.</summary>
    public bool HasTurath => StudioSources.IsTurathUrl(Passage.TurathUrl);

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private QafContext? _context;
    [ObservableProperty] private string? _errorKey;
}

/// <summary>An author or a book field (web CatalogField): a name, Look up and the choices.</summary>
public sealed partial class CatalogLookup : ObservableObject
{
    public CatalogLookup(QafCatalogType type) => Type = type;

    public QafCatalogType Type { get; }

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private bool _isLooking;
    [ObservableProperty] private IReadOnlyList<QafCandidate>? _choices;
    [ObservableProperty] private QafCandidate? _chosen;
    [ObservableProperty] private string? _errorKey;

    /// <summary>A new name forgets the choices and the chosen one (as the web).</summary>
    partial void OnQueryChanged(string value)
    {
        Choices = null;
        Chosen = null;
        OnPropertyChanged(nameof(CanLookUp));
    }

    partial void OnIsLookingChanged(bool value) => OnPropertyChanged(nameof(CanLookUp));

    public bool CanLookUp => Query.Trim().Length > 0 && !IsLooking;

    public string ChooseKey => Type == QafCatalogType.Author ? "studio.sources.chooseAuthor" : "studio.sources.chooseBook";
}

/// <summary>
/// Find a source (web QafSourcePicker / SourceSearch): searches classical books with Qaf and inserts the passage as a
/// quotation with its citation. The topic starts from the selected text, else the draft.
/// </summary>
public sealed partial class SourcePickerViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("sources");
    private readonly IStudioSourcesApi _api;
    private readonly string _channelId;
    private readonly Func<QafPassage, bool> _insert;
    private readonly Localizer _post;
    private CancellationTokenSource? _search;

    /// <param name="insert">Puts the passage in the draft; false when it does not fit.</param>
    public SourcePickerViewModel(IStudioSourcesApi api, string channelId, string postLocale, string topic, Func<QafPassage, bool> insert)
    {
        _api = api;
        _channelId = channelId;
        PostLocale = postLocale == "ar" ? "ar" : "en";
        _post = new Localizer(PostLocale);
        _insert = insert;
        _query = topic.Trim().Length > StudioSources.MaxQuery ? topic.Trim().Substring(0, StudioSources.MaxQuery) : topic.Trim();
    }

    public string PostLocale { get; }

    public CatalogLookup Author { get; } = new(QafCatalogType.Author);

    public CatalogLookup Book { get; } = new(QafCatalogType.Book);

    public ObservableCollection<SourceResult> Results { get; } = new();

    [ObservableProperty] private string _query;
    /// <summary>A slug of <see cref="StudioSources.Genres"/>, or null for all genres.</summary>
    [ObservableProperty] private string? _genre;
    [ObservableProperty] private string _fromYear = "";
    [ObservableProperty] private string _toYear = "";
    [ObservableProperty] private bool _isSearching;
    /// <summary>True once a search answered (no passages then shows studio.sources.noResults).</summary>
    [ObservableProperty] private bool _hasSearched;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _insertErrorKey;

    /// <summary>Raised when a passage went into the draft: the dialog closes.</summary>
    public event EventHandler? Inserted;

    public bool CanSearch => Query.Trim().Length > 0 && !IsSearching;

    public bool IsEmpty => HasSearched && Results.Count == 0 && ErrorKey == null;

    /// <summary>The reason a Qaf request failed (web useQafError).</summary>
    public static string ErrorKeyOf(Exception ex)
    {
        var key = KeyOf(ex switch
        {
            StudioApiException api => api.Code,
            RateLimitedException limited => limited.Code,
            _ => null,
        });
        // A 429 is per minute unless it names another limit (another 429 may carry free text in "error")
        return ex is RateLimitedException && key == "studio.sources.unavailable" ? "studio.sources.minute" : key;
    }

    private static string KeyOf(string? code) => code switch
    {
        "minute" => "studio.sources.minute",
        "week" => "studio.sources.week",
        "user_week" => "studio.sources.userWeek",
        "invalid_keys" => "studio.sources.invalidKey",
        "not_configured" => "studio.sources.notConfigured",
        "no_matching_books" => "studio.sources.noBooks",
        _ => "studio.sources.unavailable",
    };

    /// <summary>shared-types citation: the book and author, then the volumes and pages, in the post's language.</summary>
    public static string Citation(QafPassage passage, Localizer post)
    {
        var ar = post.IsRtl;
        var names = ar ? new[] { passage.BookTitleArabic, passage.AuthorNameArabic } : new[] { passage.BookTitle, passage.AuthorName };
        var sep = ar ? "، " : ", ";
        var pages = passage.Pages.Select(p => string.Join(sep, new[]
        {
            p.Volume == null ? "" : (ar ? "ج" : "vol.") + " " + post.InDigits(p.Volume),
            p.Page is long page ? (ar ? "ص" : "p.") + " " + post.Plain(page) : "",
        }.Where(s => s.Length > 0))).Where(s => s.Length > 0);
        return string.Join(sep, new[] { string.Join(" — ", names), string.Join(ar ? "؛ " : "; ", pages) }.Where(s => s.Length > 0));
    }

    /// <summary>A choice as the web lists it: the name, the book's author, and the death year (or how it is known).</summary>
    public string ChoiceText(QafCandidate c) => string.Join(PostLocale == "ar" ? "، " : ", ", new[]
    {
        c.Label,
        c.Type == QafCatalogType.Book ? c.AuthorLabel ?? "" : "",
        c.DeathYearAH is long year ? _post.Plain(year) : c.DeathInexactLabel ?? "",
    }.Where(s => s.Length > 0));

    /// <summary>A Hijri year as typed (Arabic or Western digits); null when empty, -1 when it is no year.</summary>
    private static long? Year(string typed)
    {
        var text = Localizer.NormalizeDigits(typed).Trim();
        if (text.Length == 0) return null;
        return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var year) && year >= 1 ? year : -1;
    }

    public async Task SearchAsync()
    {
        if (!CanSearch) return;
        var from = Year(FromYear);
        var to = Year(ToYear);
        if (from == -1 || to == -1 || (from is long f && to is long t && f > t))
        {
            ErrorKey = "studio.sources.invalidYears";
            return;
        }
        ErrorKey = null;
        InsertErrorKey = null;
        Results.Clear();
        HasSearched = false;
        IsSearching = true;
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        try
        {
            var found = await _api.SearchAsync(_channelId, new QafSearch
            {
                Query = Query.Trim(), Locale = PostLocale, Limit = 8, Genre = Genre,
                AuthorId = Author.Chosen is { Type: QafCatalogType.Author } a && long.TryParse(a.Id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : null,
                BookId = Book.Chosen is { Type: QafCatalogType.Book } b ? b.Id : null,
                FromYearAH = from, ToYearAH = to,
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var passage in found) Results.Add(new SourceResult(passage, Citation(passage, _post)));
            HasSearched = true;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("source search failed", ex);
            ErrorKey = ErrorKeyOf(ex);
        }
        catch (OperationCanceledException)
        {
            // a newer search
        }
        finally
        {
            if (ReferenceEquals(_search, cts)) IsSearching = false;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(CanSearch));
        }
    }

    public async Task LookUpAsync(CatalogLookup field)
    {
        if (!field.CanLookUp) return;
        field.ErrorKey = null;
        field.Choices = null;
        field.Chosen = null;
        field.IsLooking = true;
        try
        {
            field.Choices = await _api.CatalogAsync(_channelId, field.Type, field.Query, PostLocale);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or OperationCanceledException)
        {
            Logger.Warn("catalog lookup failed", ex);
            field.ErrorKey = ErrorKeyOf(ex);
        }
        finally
        {
            field.IsLooking = false;
        }
    }

    /// <summary>Show context / Hide context: the passages around it and the footnotes, read once.</summary>
    public async Task ToggleContextAsync(SourceResult result)
    {
        if (result.IsExpanded)
        {
            result.IsExpanded = false;
            return;
        }
        result.IsExpanded = true;
        if (result.Context != null) return;
        result.IsLoading = true;
        result.ErrorKey = null;
        try
        {
            result.Context = await _api.PassageAsync(_channelId, result.Passage.Id, PostLocale);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or OperationCanceledException)
        {
            Logger.Warn("passage context failed", ex);
            result.ErrorKey = ErrorKeyOf(ex);
        }
        finally
        {
            result.IsLoading = false;
        }
    }

    public bool Insert(SourceResult result)
    {
        if (!result.CanInsert) return false;
        if (!_insert(result.Passage))
        {
            InsertErrorKey = "studio.sources.tooLong";
            return false;
        }
        InsertErrorKey = null;
        Inserted?.Invoke(this, EventArgs.Empty);
        return true;
    }

    partial void OnQueryChanged(string value) => OnPropertyChanged(nameof(CanSearch));

    partial void OnIsSearchingChanged(bool value) => OnPropertyChanged(nameof(CanSearch));
}
