#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>Find a source for review frames: two well-known hadith passages with their citations, offline.</summary>
public sealed class DemoStudioSources : IStudioSourcesApi
{
    private static readonly QafPassage Muslim = new()
    {
        Id = "6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01",
        Title = "صحيح مسلم",
        Url = "https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01",
        TurathUrl = "https://app.turath.io/book/1727?page=2295",
        Text = "عجبًا لأمر المؤمن، إن أمره كله خير، وليس ذاك لأحد إلا للمؤمن، إن أصابته سراء شكر فكان خيرًا له، وإن أصابته ضراء صبر فكان خيرًا له.",
        Pages = new[] { new QafPage { Volume = "4", Page = 2295 } },
        BookId = "9a8b7c6d-5e4f-4a3b-9c2d-1e0f9a8b7c01", BookTitle = "Sahih Muslim", BookTitleArabic = "صحيح مسلم",
        AuthorId = 261, AuthorName = "Muslim ibn al-Hajjaj", AuthorNameArabic = "مسلم بن الحجاج",
    };

    private static readonly QafPassage Bukhari = new()
    {
        Id = "6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e02",
        Title = "صحيح البخاري",
        Url = "https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e02",
        TurathUrl = "https://app.turath.io/book/1681?page=114",
        Text = "ما يصيب المسلم من نصب ولا وصب ولا هم ولا حزن ولا أذى ولا غم، حتى الشوكة يشاكها، إلا كفر الله بها من خطاياه.",
        Pages = new[] { new QafPage { Volume = "7", Page = 114 } },
        BookId = "9a8b7c6d-5e4f-4a3b-9c2d-1e0f9a8b7c02", BookTitle = "Sahih al-Bukhari", BookTitleArabic = "صحيح البخاري",
        AuthorId = 256, AuthorName = "Muhammad ibn Ismail al-Bukhari", AuthorNameArabic = "محمد بن إسماعيل البخاري",
    };

    public Task<bool> IsEnabledAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<IReadOnlyList<QafPassage>> SearchAsync(string channelId, QafSearch search, CancellationToken cancellationToken = default)
    {
        IEnumerable<QafPassage> found = new[] { Muslim, Bukhari };
        if (search.AuthorId is long author) found = found.Where(p => p.AuthorId == author);
        if (search.BookId is { } book) found = found.Where(p => p.BookId == book);
        if (search.Query.Contains("nothing", StringComparison.OrdinalIgnoreCase)) found = Array.Empty<QafPassage>();
        return Task.FromResult<IReadOnlyList<QafPassage>>(found.Take(search.Limit).ToList());
    }

    public Task<IReadOnlyList<QafCandidate>> CatalogAsync(string channelId, QafCatalogType type, string query, string locale, CancellationToken cancellationToken = default)
    {
        var ar = locale == "ar";
        IReadOnlyList<QafCandidate> found = type == QafCatalogType.Author
            ? new[]
            {
                new QafCandidate { Type = QafCatalogType.Author, Id = "261", Label = ar ? "مسلم بن الحجاج" : "Muslim ibn al-Hajjaj", DeathYearAH = 261 },
                new QafCandidate { Type = QafCatalogType.Author, Id = "256", Label = ar ? "محمد بن إسماعيل البخاري" : "Muhammad ibn Ismail al-Bukhari", DeathYearAH = 256 },
            }
            : new[]
            {
                new QafCandidate { Type = QafCatalogType.Book, Id = Muslim.BookId, Label = ar ? "صحيح مسلم" : "Sahih Muslim", AuthorLabel = ar ? "مسلم بن الحجاج" : "Muslim ibn al-Hajjaj", DeathYearAH = 261 },
            };
        return Task.FromResult(found);
    }

    public Task<QafContext> PassageAsync(string channelId, string passageId, string locale, CancellationToken cancellationToken = default)
    {
        var passage = passageId == Bukhari.Id ? Bukhari : Muslim;
        return Task.FromResult(new QafContext
        {
            Passage = passage,
            Before = passage == Muslim
                ? new[] { new QafPassage { Id = Muslim.Id + "-b", Text = "باب المؤمن أمره كله خير" } }
                : Array.Empty<QafPassage>(),
            Footnotes = passage == Muslim ? "أخرجه مسلم في كتاب الزهد والرقائق." : null,
        });
    }
}
#endif
