#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge.Studio;
using T = AlUmmahNow.CoreBridge.Studio.ChannelSectionTypes;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Customization → Layout for review frames and tests: Noor Channel's page as its editors see it (a spotlight, the
/// latest videos, picked videos and playlists, recommended scholars, and two sections visitors don't see), its tabs,
/// and what the pickers list, offline.
/// </summary>
public sealed class DemoStudioLayout : IStudioLayoutApi
{
    private readonly string _language;
    private readonly string? _thumbs;
    private readonly List<ChannelSection> _sections = new();
    private ChannelTabConfig _tabs;
    private int _next = 100;

    public DemoStudioLayout(string language = "ar", string? thumbnailFolder = null)
    {
        _language = language;
        _thumbs = thumbnailFolder;
        var ar = language == "ar";
        _sections.Add(new ChannelSection
        {
            Id = "s-spotlight", Type = T.Spotlight, Title = "channel_spotlight section", TrailerVideoId = "demo-v2", ReturningVideoId = "demo-v6",
            Trailer = Video(1), Returning = Video(5),
        });
        _sections.Add(new ChannelSection { Id = "s-latest", Type = T.RecentUploads, Title = "recent_uploads section", ItemCount = 12 });
        _sections.Add(new ChannelSection
        {
            Id = "s-start", Type = T.FeaturedVideos, Title = ar ? "ابدأ من هنا" : "Start here",
            VideoIds = new[] { "demo-v1", "demo-v3", "demo-v5" }, Videos = new[] { Video(0), Video(2), Video(4) },
        });
        _sections.Add(new ChannelSection
        {
            Id = "s-series", Type = T.MultiplePlaylists, Title = ar ? "سلاسلنا" : "Our series",
            PlaylistIds = new[] { "demo-p1", "demo-p2" }, Playlists = Playlists.Take(2).ToList(),
        });
        _sections.Add(new ChannelSection
        {
            Id = "s-scholars", Type = T.FeaturedChannels, Title = ar ? "علماؤنا" : "Our scholars",
            ChannelIds = new[] { "demo-x1", "demo-x2", "demo-x3" }, Channels = Scholars.Take(3).ToList(),
        });
        _sections.Add(new ChannelSection { Id = "s-posts", Type = T.CommunityPosts, Title = "community_posts section", PostMode = "latest", ItemCount = 3, EmptyHint = "communityTabHidden" });
        _sections.Add(new ChannelSection { Id = "s-liked", Type = T.LikedVideos, Title = "liked_videos section", ItemCount = 12, IsEmpty = true, EmptyHint = "consentMissing" });
        if (DemoHooks.Scene == CollaborationScenes.Layout) _sections.Insert(1, new ChannelSection { Id = "s-collaborations", Type = T.Collaborations, Title = "collaborations section", ItemCount = 12 });
        for (var i = 0; i < _sections.Count; i++) _sections[i].Position = i;

        _tabs = new ChannelTabConfig
        {
            DefaultTab = "home",
            Tabs = new[]
            {
                Tab("home", "Home", "الرئيسية", true), Tab("videos", "Videos", "المرئيات", true), Tab("shorts", "Shorts", "مقاطع قصيرة", false),
                Tab("live", "Live", "البث المباشر", true), Tab("playlists", "Playlists", "قوائم التشغيل", true), Tab("community", "Community", "المجتمع", false),
                Tab("channels", "Channels", "القنوات", true), Tab("about", "About", "حول", true),
            }.Select((t, i) => t.With(position: i)).ToList(),
        };
    }

    /// <summary>The last section sent (tests).</summary>
    public SectionInput? LastInput { get; private set; }

    /// <summary>The last order published (tests).</summary>
    public IReadOnlyList<string>? LastOrder { get; private set; }

    /// <summary>The last tabs saved (tests).</summary>
    public (string DefaultTab, IReadOnlyList<ChannelTab> Tabs)? LastTabs { get; private set; }

    /// <summary>The next write fails with this (tests).</summary>
    public StudioApiException? FailNext { get; set; }

    private static ChannelTab Tab(string id, string en, string ar, bool visible) =>
        new() { Id = id, Name = en, NameLocalized = new Dictionary<string, string> { ["en"] = en, ["ar"] = ar }, Visible = visible };

    private string? Thumbnail(int n)
    {
        if (string.IsNullOrEmpty(_thumbs)) return null;
        var n1 = n % 8 + 1;
        var localized = Path.Combine(_thumbs, $"thumb-{n1}.{_language}.jpg");
        var path = _language != "en" && File.Exists(localized) ? localized : Path.Combine(_thumbs, $"thumb-{n1}.jpg");
        return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
    }

    /// <summary>demo-v1 … demo-v8, in the frame's language.</summary>
    private SectionItem Video(int i) => new("demo-v" + (i + 1), DemoTransport.VideoTitlesIn(_language)[i], Thumbnail(i));

    private IReadOnlyList<SectionItem> Videos => Enumerable.Range(0, 8).Select(Video).ToList();

    private IReadOnlyList<SectionItem> Playlists => new[]
    {
        new SectionItem("demo-p1", _language == "ar" ? "تفسير سورة الكهف" : "Tafsir of Surah Al-Kahf", Thumbnail(0)),
        new SectionItem("demo-p2", _language == "ar" ? "السيرة النبوية" : "The Prophet’s biography", Thumbnail(1)),
        new SectionItem("demo-p3", _language == "ar" ? "فقه الصيام" : "Fiqh of fasting", Thumbnail(2)),
    };

    private IReadOnlyList<SectionItem> Scholars => new[]
    {
        new SectionItem("demo-x1", _language == "ar" ? "قناة الهدى" : "Al-Huda Channel", null, true, "@alhuda"),
        new SectionItem("demo-x2", _language == "ar" ? "المسجد مباشر" : "Masjid Live", null, true, "@masjidlive"),
        new SectionItem("demo-x3", _language == "ar" ? "قصص السيرة" : "Seerah Stories", null, true, "@seerahstories"),
        new SectionItem("demo-x4", _language == "ar" ? "دار القرآن" : "Dar al-Quran", null, true, "@daralquran"),
        new SectionItem("demo-x5", _language == "ar" ? "منبر الجمعة" : "Friday Minbar", null, true, "@fridayminbar"),
    };

    private void Fail()
    {
        if (FailNext is { } e)
        {
            FailNext = null;
            throw e;
        }
    }

    public Task<IReadOnlyList<ChannelSection>> SectionsAsync(string channelId, string language, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ChannelSection>>(_sections.OrderBy(s => s.Position).ToList());

    private ChannelSection From(SectionInput input, ChannelSection? old)
    {
        var videos = Videos;
        SectionItem? V(string? id) => id == null ? null : videos.FirstOrDefault(v => v.Id == id);
        var playlistIds = input.PlaylistIds ?? (input.PlaylistId != null ? new[] { input.PlaylistId } : Array.Empty<string>());
        return new ChannelSection
        {
            Id = old?.Id ?? "s-" + _next++,
            Type = old?.Type ?? input.Type,
            Title = input.Title,
            Position = old?.Position ?? _sections.Count,
            ItemCount = input.ItemCount ?? old?.ItemCount,
            VideoIds = input.VideoIds ?? Array.Empty<string>(),
            Videos = (input.VideoIds ?? Array.Empty<string>()).Select(V).OfType<SectionItem>().ToList(),
            PlaylistId = input.PlaylistId,
            PlaylistIds = input.PlaylistIds ?? Array.Empty<string>(),
            Playlists = playlistIds.Select(id => Playlists.FirstOrDefault(p => p.Id == id)).OfType<SectionItem>().ToList(),
            ChannelIds = input.ChannelIds ?? Array.Empty<string>(),
            Channels = (input.ChannelIds ?? Array.Empty<string>()).Select(id => Scholars.FirstOrDefault(c => c.Id == id)).OfType<SectionItem>().ToList(),
            TrailerVideoId = input.SendSpotlight ? input.TrailerVideoId : old?.TrailerVideoId,
            ReturningVideoId = input.SendSpotlight ? input.ReturningVideoId : old?.ReturningVideoId,
            Trailer = input.SendSpotlight ? V(input.TrailerVideoId) : old?.Trailer,
            Returning = input.SendSpotlight ? V(input.ReturningVideoId) : old?.Returning,
            Sort = input.Sort ?? old?.Sort,
            LiveFilter = input.LiveFilter ?? old?.LiveFilter,
            PostMode = input.PostMode ?? old?.PostMode,
            Consented = input.Consent ?? old?.Consented ?? false,
        };
    }

    public Task<ChannelSection> CreateSectionAsync(string channelId, SectionInput input, string language, CancellationToken cancellationToken = default)
    {
        LastInput = input;
        Fail();
        if (_sections.Count >= 12) throw StudioApiException.FromServer("section_limit", 400, "section_limit");
        var section = From(input, null);
        _sections.Add(section);
        return Task.FromResult(section);
    }

    public Task<ChannelSection> UpdateSectionAsync(string channelId, string sectionId, SectionInput input, string language, CancellationToken cancellationToken = default)
    {
        LastInput = input;
        Fail();
        var index = _sections.FindIndex(s => s.Id == sectionId);
        if (index < 0) throw StudioApiException.FromServer("not found", 404, "not_found");
        var section = _sections[index] = From(input, _sections[index]);
        return Task.FromResult(section);
    }

    public Task DeleteSectionAsync(string channelId, string sectionId, CancellationToken cancellationToken = default)
    {
        Fail();
        _sections.RemoveAll(s => s.Id == sectionId);
        for (var i = 0; i < _sections.Count; i++) _sections[i].Position = i;
        return Task.CompletedTask;
    }

    public Task ReorderSectionsAsync(string channelId, IReadOnlyList<string> sectionIds, CancellationToken cancellationToken = default)
    {
        LastOrder = sectionIds;
        Fail();
        foreach (var s in _sections) s.Position = sectionIds.ToList().IndexOf(s.Id) is var i && i >= 0 ? i : int.MaxValue;
        return Task.CompletedTask;
    }

    public Task<ChannelTabConfig> TabsAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult(_tabs);

    public Task<ChannelTabConfig> SaveTabsAsync(string channelId, string defaultTab, IReadOnlyList<ChannelTab> tabs, CancellationToken cancellationToken = default)
    {
        LastTabs = (defaultTab, tabs);
        Fail();
        _tabs = new ChannelTabConfig { DefaultTab = defaultTab, Tabs = tabs.Select((t, i) => t.With(position: i)).ToList() };
        return Task.FromResult(_tabs);
    }

    public Task<PickPage> ChannelVideosAsync(string channelId, string? cursor, string language, CancellationToken cancellationToken = default) =>
        Task.FromResult(cursor == null ? new PickPage(Videos.Take(6).ToList(), "2") : new PickPage(Videos.Skip(6).ToList(), null));

    public Task<PickPage> ChannelPlaylistsAsync(string channelId, string? cursor, string language, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PickPage(Playlists, null));

    public Task<IReadOnlyList<SectionItem>> SuggestAsync(string query, string type, string? channelId, int limit, int offset, CancellationToken cancellationToken = default)
    {
        IEnumerable<SectionItem> all = type switch { "video" => Videos, "playlist" => Playlists, _ => Scholars };
        var q = query.Trim();
        if (q.Length > 0) all = all.Where(i => i.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase) || (i.Subtitle ?? "").Contains(q, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<IReadOnlyList<SectionItem>>(all.Skip(offset).Take(limit).ToList());
    }

    public Task<PickedVideo?> VideoAsync(string videoId, string language, CancellationToken cancellationToken = default)
    {
        var video = Videos.FirstOrDefault(v => v.Id == videoId);
        return Task.FromResult(video == null ? null : new PickedVideo { Item = video, ChannelId = "demo-c1", IsPublic = videoId != "demo-v4" });
    }
}
#endif
