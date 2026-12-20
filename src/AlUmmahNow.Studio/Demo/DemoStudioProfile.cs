#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Customization → Profile for review frames and tests: Noor Channel's profile, its title cards as banner and picture,
/// a handle check (alnoor is current; taken, reserved and admin are not free), and the translation settings, offline.
/// </summary>
public sealed class DemoStudioProfile : IStudioProfileApi
{
    private readonly string? _thumbs;
    private readonly string _language;
    private ChannelProfile _channel;
    private ChannelTranslationSettings _settings = new() { ViewerTitles = true, PlatformEnabled = true };
    private readonly List<ChannelQuranEdition> _editions = new()
    {
        new() { Language = "ar", Id = 0, Name = "", Source = QuranEditionSource.Default },
        new() { Language = "en", Id = 20, Name = "Saheeh International", Source = QuranEditionSource.Default },
        new() { Language = "ur", Id = 97, Name = "Tafheem-ul-Quran - Abul Ala Maududi", Source = QuranEditionSource.Channel },
    };

    /// <param name="thumbnailFolder">tests/fixtures/studio-thumbs: thumb-1 is the banner and thumb-2 the picture.</param>
    public DemoStudioProfile(string language = "ar", string? thumbnailFolder = null)
    {
        _language = language;
        _thumbs = thumbnailFolder;
        _channel = new ChannelProfile
        {
            Id = "demo-c1",
            Name = "Noor Channel",
            NameLocalized = new Dictionary<string, string> { ["en"] = "Noor Channel", ["ar"] = "قناة النور" },
            Description = "Videos on tafsir, seerah and fiqh, every week.",
            DescriptionLocalized = new Dictionary<string, string>
            {
                ["en"] = "Videos on tafsir, seerah and fiqh, every week.",
                ["ar"] = "مرئيات في التفسير والسيرة والفقه، كل أسبوع.",
            },
            Handle = "alnoor",
            Links = new[]
            {
                new ChannelLink(language == "ar" ? "موقع المسجد" : "Masjid website", "https://example.org"),
                new ChannelLink(language == "ar" ? "جدول البث المباشر" : "Live stream schedule", "https://example.org/schedule"),
            },
            ContactEmail = "noor@example.org",
            Location = language == "ar" ? "القاهرة، مصر" : "Cairo, Egypt",
            CoverUrl = Thumbnail(1),
            AvatarUrl = Thumbnail(2),
            DefaultAllowDownloads = true,
        };
    }

    /// <summary>The last update sent (tests).</summary>
    public ChannelProfileUpdate? LastUpdate { get; private set; }

    /// <summary>The handles asked about (tests).</summary>
    public List<string> Asked { get; } = new();

    /// <summary>The next update fails with this (tests).</summary>
    public StudioApiException? FailNextUpdate { get; set; }

    private string? Thumbnail(int n)
    {
        if (string.IsNullOrEmpty(_thumbs)) return null;
        var localized = Path.Combine(_thumbs, $"thumb-{n}.{_language}.jpg");
        var path = _language != "en" && File.Exists(localized) ? localized : Path.Combine(_thumbs, $"thumb-{n}.jpg");
        return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
    }

    private ChannelProfile Copy() => new()
    {
        Id = _channel.Id, Name = _channel.Name, NameLocalized = _channel.NameLocalized, Description = _channel.Description,
        DescriptionLocalized = _channel.DescriptionLocalized, Handle = _channel.Handle, Links = _channel.Links.ToList(),
        ContactEmail = _channel.ContactEmail, Location = _channel.Location, AvatarUrl = _channel.AvatarUrl, CoverUrl = _channel.CoverUrl,
        DefaultAllowDownloads = _channel.DefaultAllowDownloads,
    };

    public Task<ChannelProfile> GetAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult(Copy());

    public Task<ChannelProfile> UpdateAsync(string channelId, ChannelProfileUpdate update, CancellationToken cancellationToken = default)
    {
        LastUpdate = update;
        if (FailNextUpdate is { } fail)
        {
            FailNextUpdate = null;
            return Task.FromException<ChannelProfile>(fail);
        }

        var c = Copy();
        if (update.Name != null) c.Name = update.Name;
        if (update.NameLocalized != null) c.NameLocalized = update.NameLocalized;
        if (update.Description != null) c.Description = update.Description;
        if (update.DescriptionLocalized != null) c.DescriptionLocalized = update.DescriptionLocalized;
        if (update.Handle != null) c.Handle = update.Handle;
        if (update.Links != null) c.Links = update.Links;
        if (update.ContactEmail != null) c.ContactEmail = update.ContactEmail;
        if (update.Location != null) c.Location = update.Location;
        if (update.DefaultAllowDownloads is bool d) c.DefaultAllowDownloads = d;
        if (update.AvatarUrl != null) c.AvatarUrl = update.AvatarUrl;
        if (update.CoverUrl != null) c.CoverUrl = update.CoverUrl;
        _channel = c;
        return Task.FromResult(Copy());
    }

    public async Task<ChannelProfile> UploadImageAsync(string channelId, ChannelImageKind kind, byte[] jpeg, string fileName, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(Path.GetTempPath(), "aun-demo-" + (kind == ChannelImageKind.Avatar ? "avatar" : "cover") + "-" + Guid.NewGuid().ToString("N") + ".jpg");
        await File.WriteAllBytesAsync(path, jpeg, cancellationToken);
        var url = new Uri(path).AbsoluteUri;
        if (kind == ChannelImageKind.Avatar) _channel.AvatarUrl = url;
        else _channel.CoverUrl = url;
        return Copy();
    }

    public Task<HandleAvailability> HandleAvailabilityAsync(string channelId, string handle, CancellationToken cancellationToken = default)
    {
        Asked.Add(handle);
        var reason = handle.ToLowerInvariant() switch
        {
            "taken" or "masjidmedia" => "taken",
            "admin" or "support" => "reserved",
            _ => null,
        };
        return Task.FromResult(new HandleAvailability { Available = reason == null, Handle = handle, Reason = reason });
    }

    public Task<ChannelTranslationSettings> TranslationSettingsAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult(_settings);

    public Task<ChannelTranslationSettings> SetViewerTitlesAsync(string channelId, bool on, CancellationToken cancellationToken = default)
    {
        _settings = new ChannelTranslationSettings { ViewerTitles = on, PlatformEnabled = _settings.PlatformEnabled };
        return Task.FromResult(_settings);
    }

    public Task<IReadOnlyList<QuranEdition>> QuranEditionsAsync(string language, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<QuranEdition> list = language switch
        {
            "en" => new[]
            {
                new QuranEdition { Id = 20, Name = "Saheeh International", Language = "en" },
                new QuranEdition { Id = 85, Name = "M.A.S. Abdel Haleem", Author = "Abdul Haleem", Language = "en" },
                new QuranEdition { Id = 84, Name = "T. Usmani", Author = "Mufti Taqi Usmani", Language = "en" },
            },
            "ur" => new[]
            {
                new QuranEdition { Id = 97, Name = "Tafheem-ul-Quran - Abul Ala Maududi", Author = "Abul Ala Maududi", Language = "ur" },
                new QuranEdition { Id = 234, Name = "Fatah Muhammad Jalandhari", Language = "ur" },
            },
            "fr" => new[] { new QuranEdition { Id = 31, Name = "Muhammad Hamidullah", Language = "fr" } },
            _ => new[] { new QuranEdition { Id = 1000 + language.Length, Name = "Quran Foundation (" + language + ")", Language = language } },
        };
        return Task.FromResult(list);
    }

    public Task<IReadOnlyList<ChannelQuranEdition>> ChannelQuranEditionsAsync(string channelId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ChannelQuranEdition>>(_editions.ToList());

    public async Task<IReadOnlyList<ChannelQuranEdition>> SetQuranEditionAsync(string channelId, string language, long id, CancellationToken cancellationToken = default)
    {
        if (FailNextUpdate is { } fail)
        {
            FailNextUpdate = null;
            throw fail;
        }

        var name = (await QuranEditionsAsync(language, cancellationToken)).FirstOrDefault(e => e.Id == id)?.Name ?? "";
        _editions.RemoveAll(e => e.Language == language);
        _editions.Add(new ChannelQuranEdition { Language = language, Id = id, Name = name, Source = QuranEditionSource.Channel });
        return _editions.ToList();
    }

    public async Task<IReadOnlyList<ChannelQuranEdition>> ResetQuranEditionAsync(string channelId, string language, CancellationToken cancellationToken = default)
    {
        var first = (await QuranEditionsAsync(language, cancellationToken)).First();
        _editions.RemoveAll(e => e.Language == language);
        _editions.Add(new ChannelQuranEdition { Language = language, Id = first.Id, Name = first.Name, Source = QuranEditionSource.Default });
        return _editions.ToList();
    }
}
#endif
