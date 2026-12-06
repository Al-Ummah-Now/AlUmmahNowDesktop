#if DEMO_HOOKS
using System.Text.Json.Nodes;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization.Design;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Customization → Design for review frames and tests: Noor Channel's design, published three times, with a draft
/// that adds a hero, a text block and a highlight block around its sections, offline.
/// </summary>
public sealed class DemoStudioDesign : IStudioDesignApi
{
    private readonly List<ChannelDesignVersion> _history = new();
    private readonly Dictionary<int, ChannelDesign> _versions = new();
    private ChannelDesign _draft;
    private int _etag = 1;
    private int _jobs;

    public DemoStudioDesign(string language = "ar")
    {
        var ar = language == "ar";
        var start = new DateTimeOffset(2026, 10, 2, 9, 30, 0, TimeSpan.Zero);
        _versions[1] = new ChannelDesign { ThemeRef = null, Modes = "both", Accent = null, Font = "theme" };
        _versions[2] = new ChannelDesign { ThemeRef = "nahas@1.0.0", Modes = "both", Accent = "#c2185b", Font = "naskh" };
        _versions[3] = new ChannelDesign { ThemeRef = null, Modes = "both", Accent = "#1f8a70", Font = "theme" };
        for (var v = 1; v <= 3; v++) _history.Insert(0, new ChannelDesignVersion { Version = v, PublishedAt = start.AddDays(17 * (v - 1)).AddHours(v) });

        var hero = PageBlocks.Empty("hero", "bdemohero001");
        hero["eyebrow"] = ar ? "قناة نور" : "Noor Channel";
        hero["title"] = ar ? "علم نافع، كل أسبوع" : "Beneficial knowledge, every week";
        hero["subtitle"] = ar ? "دروس في السيرة والتفسير والفقه، بالعربية والإنجليزية." : "Lessons in seerah, tafsir and fiqh, in Arabic and English.";
        var text = PageBlocks.Empty("markdown", "bdemotext002");
        text["text"] = ar ? "**جديد هذا الشهر:** سلسلة عن سورة الكهف." : "**New this month:** a series on Surah Al-Kahf.";
        var stats = PageBlocks.Empty("stats", "bdemostat003");
        stats["heading"] = ar ? "لماذا قناة نور" : "Why Noor Channel";
        stats["items"] = new JsonArray(
            new JsonObject { ["value"] = ar ? "١٢٠" : "120", ["label"] = ar ? "درسًا" : "Lessons", ["text"] = "", ["icon"] = "" },
            new JsonObject { ["value"] = ar ? "٢" : "2", ["label"] = ar ? "لغتان" : "Languages", ["text"] = "", ["icon"] = "" });
        _draft = _versions[3].With(layout: new[]
        {
            PageBlocks.BlockEntry(hero),
            PageBlocks.SectionEntry("s-1", "s-spotlight"),
            PageBlocks.BlockEntry(text),
            PageBlocks.SectionEntry("s-2", "s-latest"),
            PageBlocks.SectionEntry("s-3", "s-start"),
            PageBlocks.BlockEntry(stats),
            PageBlocks.SectionEntry("s-4", "s-series"),
            PageBlocks.SectionEntry("s-5", "s-scholars"),
            PageBlocks.SectionEntry("s-6", "s-posts"),
            PageBlocks.SectionEntry("s-7", "s-liked"),
        }, setLayout: true);
    }

    /// <summary>Without the entitlement: the Upgrade offer (scene design-upsell).</summary>
    public bool Entitled { get; set; } = true;

    /// <summary>The next draft save answers 409, as when another window changed it (scene design-conflict).</summary>
    public bool ConflictNext { get; set; }

    public int Saves { get; private set; }

    private int Live => _history.Count == 0 ? 0 : _history.Max(h => h.Version);

    public Task<ChannelDesignView> DesignAsync(string channelId, CancellationToken cancellationToken = default)
    {
        var themes = ThemeEngine.BuiltInIds.Select(id => new ChannelDesignTheme
        {
            Id = id,
            Version = ThemeEngine.BuiltIn(id)!.Version,
            Ref = id + "@" + ThemeEngine.BuiltIn(id)!.Version,
            NameEn = Names(id).En,
            NameAr = Names(id).Ar,
            BuiltIn = true,
        }).ToList();
        return Task.FromResult(new ChannelDesignView
        {
            Entitled = Entitled,
            Upgrade = "pay",
            Draft = Entitled ? _draft : ChannelDesign.Default,
            DraftEtag = Entitled ? "\"d" + _etag + "\"" : null,
            Published = Entitled && Live > 0 ? _versions[Live] : null,
            PublishedVersion = Entitled && Live > 0 ? Live : null,
            History = Entitled ? _history.ToList() : Array.Empty<ChannelDesignVersion>(),
            Themes = Entitled ? themes : Array.Empty<ChannelDesignTheme>(),
        });
    }

    private static (string En, string Ar) Names(string id) => id switch
    {
        "lantern" => ("Lantern", "الفانوس"),
        "zujaj" => ("Zujaj", "زجاج"),
        "nahas" => ("Nahas", "نحاس"),
        "fawanees" => ("Fawanees", "فوانيس"),
        _ => (id, id),
    };

    public Task<string> SaveDraftAsync(string channelId, ChannelDesign draft, string? etag, CancellationToken cancellationToken = default)
    {
        Saves++;
        if (ConflictNext)
        {
            ConflictNext = false;
            _etag++;
            throw StudioApiException.FromServer("PUT design/draft failed: HTTP 409 channel_design_conflict", 409, "channel_design_conflict");
        }

        _draft = draft;
        _etag++;
        return Task.FromResult("\"d" + _etag + "\"");
    }

    public Task<ChannelDesignJob> PublishAsync(string channelId, string etag, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var version = Live + 1;
        _versions[version] = _draft;
        _history.Insert(0, new ChannelDesignVersion { Version = version, PublishedAt = DateTimeOffset.UtcNow });
        return Task.FromResult(new ChannelDesignJob { Id = "job-" + ++_jobs, Status = "queued", Version = version });
    }

    public Task<ChannelDesignJob> RestoreAsync(string channelId, int version, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var next = Live + 1;
        _versions[next] = _versions.TryGetValue(version, out var old) ? old : ChannelDesign.Default;
        _draft = _versions[next];
        _history.Insert(0, new ChannelDesignVersion { Version = next, PublishedAt = DateTimeOffset.UtcNow });
        return Task.FromResult(new ChannelDesignJob { Id = "job-" + ++_jobs, Status = "queued", Version = next });
    }

    public Task<ChannelDesignJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChannelDesignJob { Id = jobId, Status = "succeeded" });

    public Task<string?> ThemePackageAsync(string cssUrl, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}
#endif
