#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Encode;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Canned captions, brand kit, assets, analytics and renditions for CI screenshots (AUN_DEMO=1). Nothing is sent
/// to a server. Never used in a signed-in build.
/// </summary>
public sealed class DemoStudioServices : ICaptionsApi, IInstitutionApi, IInsightsApi, IRenditionsApi, IStudioLiveApi
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, CaptionDraft>> _drafts = new();
    private readonly List<StudioAsset> _assets;
    private readonly List<StudioLiveStream> _liveStreams;
    private readonly Dictionary<string, StudioLiveIngest> _liveIngests = new();
    private readonly HashSet<string> _receivingStreams = new();
    private bool _oldObsSettings;
    private readonly Dictionary<string, List<StudioLiveChatMessage>> _liveChat = new();
    private readonly Dictionary<string, List<StudioLiveChatMessage>> _heldChat = new();
    private readonly Dictionary<string, string?> _pinnedChatId = new();

    private BrandKit _kit = new()
    {
        NameEn = "Noor Channel",
        NameAr = "قناة النور",
        Primary = "#ffa037",
        Secondary = "#093041",
        TextColor = "#f7f1e8",
        Background = "#093041",
        Logo = "asset-logo",
        Intro = "asset-intro",
        Outro = "asset-outro",
        LowerThirdStyle = LowerThirdStyle.Bar,
        LowerThirdPosition = LowerThirdPosition.Start,
        Watermark = WatermarkCorner.TopEnd,
    };

    private readonly string _language;

    public DemoStudioServices(string language = "en")
    {
        _language = language;
        // The assets as a creator would name them, in the frame's language; the logo is the demo channel's own.
        var ar = language == "ar";
        _assets = new List<StudioAsset>
        {
            new StudioAsset { Id = "asset-logo", Kind = StudioAssetKind.Image, Name = ar ? "شعار النور" : "Noor logo", ContentType = "image/png", Bytes = LogoBytes().Length, CreatedAt = new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero) },
            new StudioAsset { Id = "asset-intro", Kind = StudioAssetKind.Video, Name = ar ? "مقدمة ٢٠٢٦" : "Intro 2026", ContentType = "video/mp4", Bytes = 6_480_000, CreatedAt = new DateTimeOffset(2026, 11, 9, 9, 0, 0, TimeSpan.Zero) },
            new StudioAsset { Id = "asset-outro", Kind = StudioAssetKind.Video, Name = ar ? "الخاتمة" : "Outro", ContentType = "video/mp4", Bytes = 3_120_000, CreatedAt = new DateTimeOffset(2026, 11, 8, 9, 0, 0, TimeSpan.Zero) },
            new StudioAsset { Id = "asset-bg", Kind = StudioAssetKind.Audio, Name = ar ? "نغمة الافتتاح" : "Opening chime", ContentType = "audio/mpeg", Bytes = 912_000, CreatedAt = new DateTimeOffset(2026, 11, 7, 9, 0, 0, TimeSpan.Zero) },
        };
        var q = CaptionSegment.Quran("{\"type\":\"quran\",\"range\":\"18:1\",\"status\":\"accepted\"}");
        var arCues = new[]
        {
            new CaptionCue("c1", 0, 2600, new[] { CaptionSegment.Text("السلام عليكم ورحمة الله وبركاته") }),
            new CaptionCue("c2", 2600, 6100, new[] { CaptionSegment.Text("نبدأ اليوم مع أول آية من سورة الكهف") }),
            new CaptionCue("c3", 6100, 9800, new[] { q }),
            new CaptionCue("c4", 9800, 13400, new[] { CaptionSegment.Text("وفيها حمد الله على إنزال الكتاب") }),
            new CaptionCue("c5", 13400, 17000, new[] { CaptionSegment.Text("ثم نتأمل معنى الآية") }),
            new CaptionCue("c6", 17000, 20500, new[] { CaptionSegment.Text("شاركونا أسئلتكم في التعليقات") }),
        };
        var en = new[]
        {
            new CaptionCue("e1", 0, 2600, new[] { CaptionSegment.Text("Peace be upon you all.") }),
            new CaptionCue("e2", 2600, 6100, new[] { CaptionSegment.Text("Today we start with the first verse of Surat al-Kahf.") }),
        };
        _drafts["demo-v1"] = new Dictionary<string, CaptionDraft>
        {
            ["ar"] = new(new CaptionDraftSummary { Language = "ar", Version = 3, Origin = CaptionOrigin.OnDevice, Edited = true, CueCount = arCues.Length, PublishedVersion = 2, UpdatedAt = new DateTimeOffset(2026, 11, 13, 18, 0, 0, TimeSpan.Zero), Track = CaptionTrack.Machine }, arCues),
            ["en"] = new(new CaptionDraftSummary { Language = "en", Version = 1, Origin = CaptionOrigin.Transcription, CueCount = en.Length, UpdatedAt = new DateTimeOffset(2026, 11, 12, 18, 0, 0, TimeSpan.Zero) }, en),
        };
        _liveStreams = new List<StudioLiveStream>
        {
            new StudioLiveStream
            {
                Id = "demo-live-1",
                ChannelId = "demo-c1",
                Title = ar ? "لقاء الجمعة المباشر: أسئلة المشاهدين" : "Friday evening Q&A — live",
                Description = ar ? "بث أسبوعي للإجابة عن أسئلة المشاهدين." : "Weekly live broadcast answering viewer questions.",
                Status = StudioLiveStatus.Scheduled,
                Kind = StudioLiveKind.Live,
                EventType = "jumuah",
                ScheduledStartTime = new DateTimeOffset(2026, 11, 27, 17, 0, 0, TimeSpan.Zero),
                IsPrivate = false,
                DateCreated = new DateTimeOffset(2026, 11, 21, 16, 0, 0, TimeSpan.Zero),
            },
            new StudioLiveStream
            {
                Id = "demo-live-2",
                ChannelId = "demo-c1",
                Title = ar ? "أمسية الأسرة والتقنية" : "Community evening: families & technology",
                Status = StudioLiveStatus.Ended,
                Kind = StudioLiveKind.Live,
                IsPrivate = false,
                DateCreated = new DateTimeOffset(2026, 11, 14, 19, 30, 0, TimeSpan.Zero),
                ActualStartTime = new DateTimeOffset(2026, 11, 14, 20, 0, 0, TimeSpan.Zero),
                ActualEndTime = new DateTimeOffset(2026, 11, 14, 21, 12, 0, TimeSpan.Zero),
                VodUrl = "https://cdn.alummahnow.example/vod/demo-live-2/index.m3u8",
            },
            new StudioLiveStream
            {
                Id = "demo-live-4",
                ChannelId = "demo-c1",
                Title = ar ? "حلقة التفسير: سورة الكهف" : "Tafsir circle: Surat al-Kahf",
                Status = StudioLiveStatus.Scheduled,
                Kind = StudioLiveKind.Premiere,
                EventType = "halqa",
                PremiereVideoId = "demo-v6",
                ReminderCount = 23,
                DateCreated = new DateTimeOffset(2026, 11, 19, 9, 0, 0, TimeSpan.Zero),
                ScheduledStartTime = new DateTimeOffset(2026, 11, 28, 18, 30, 0, TimeSpan.Zero),
            },
            new StudioLiveStream
            {
                Id = "demo-live-5",
                ChannelId = DemoWidgets.Second,
                Title = ar ? "حديث الأسرة: أسئلة الآباء والأمهات" : "Family talk: questions from parents",
                Status = StudioLiveStatus.Scheduled,
                Kind = StudioLiveKind.Live,
                DateCreated = AlUmmahNow.App.Demo.DemoClock.Now.AddDays(-1),
                ScheduledStartTime = AlUmmahNow.App.Demo.DemoClock.Now.AddDays(2).AddHours(6),
            },
            new StudioLiveStream
            {
                Id = "demo-live-3",
                ChannelId = "demo-c3",
                Title = ar ? "حلقة الأسبوع المباشرة" : "This week's halaqa, live",
                Status = StudioLiveStatus.Scheduled,
                Kind = StudioLiveKind.Live,
                IsPrivate = true,
                DateCreated = new DateTimeOffset(2026, 11, 20, 17, 0, 0, TimeSpan.Zero),
            },
        };
        _liveIngests["demo-live-1"] = MakeDemoIngest("aun_live_k9m4x7q2w8p5n3v6r1t0");
        _liveIngests["demo-live-3"] = MakeDemoIngest("aun_live_team_m2p8v4x1n7q3z9w5");

        var pinMsg = new StudioLiveChatMessage
        {
            Id = "demo-msg-1",
            StreamId = "demo-live-1",
            UserId = "demo-1",
            AuthorName = ar ? "قناة النور" : "Noor Channel",
            AuthorRole = "owner",
            Text = ar ? "أهلًا بكم جميعًا، اكتبوا أسئلتكم لنبدأ بها اللقاء." : "Welcome everyone — share your questions here for tonight's Q&A.",
            IsPinned = true,
            CreatedAt = new DateTimeOffset(2026, 11, 21, 18, 16, 0, TimeSpan.Zero),
            CreatedAtRaw = "2026-11-21T18:16:00Z",
        };
        _liveChat["demo-live-1"] = new List<StudioLiveChatMessage>
        {
            pinMsg,
            new StudioLiveChatMessage
            {
                Id = "demo-msg-2",
                StreamId = "demo-live-1",
                UserId = "viewer-1",
                AuthorName = ar ? "سارة المنصور" : "Sara Al-Mansour",
                Text = ar ? "السلام عليكم، الصوت والصورة واضحان جدًا." : "Peace be upon you, audio and video are coming through clearly.",
                CreatedAt = new DateTimeOffset(2026, 11, 21, 18, 17, 0, TimeSpan.Zero),
                CreatedAtRaw = "2026-11-21T18:17:00Z",
            },
            new StudioLiveChatMessage
            {
                Id = "demo-msg-3",
                StreamId = "demo-live-1",
                UserId = "viewer-2",
                AuthorName = ar ? "طارق زيد" : "Tariq Zaid",
                Text = ar ? "هل سيبقى تسجيل البث متاحًا في القناة؟" : "Will the recording stay available on the channel afterward?",
                CreatedAt = new DateTimeOffset(2026, 11, 21, 18, 18, 0, TimeSpan.Zero),
                CreatedAtRaw = "2026-11-21T18:18:00Z",
            },
        };
        _pinnedChatId["demo-live-1"] = pinMsg.Id;
        _heldChat["demo-live-1"] = new List<StudioLiveChatMessage>
        {
            new StudioLiveChatMessage
            {
                Id = "demo-held-1",
                StreamId = "demo-live-1",
                UserId = "viewer-3",
                AuthorName = ar ? "خالد سامي" : "Khalid Sami",
                Text = ar ? "أرسلت هذا التعليق مرتين بالخطأ، عذرًا!" : "Sorry for posting twice — checking if my message went through!",
                CreatedAt = new DateTimeOffset(2026, 11, 21, 18, 19, 0, TimeSpan.Zero),
                CreatedAtRaw = "2026-11-21T18:19:00Z",
            },
        };
    }

    /// <summary>As the server gives them today: HTTPS only, so no server and key for an encoder's own settings.</summary>
    private static StudioLiveIngest MakeHttpsDemoIngest(string key) => new()
    {
        Protocol = StudioLiveProtocol.HttpsHls,
        Url = "https://live-ingest.alummahnow.example/ingest/demo",
        StreamKey = key,
        FfmpegExample = "ffmpeg -re -i INPUT -c:v libx264 -c:a aac -f hls -method PUT https://live-ingest.alummahnow.example/ingest/demo/" + key + "/%v/index.m3u8",
    };

    private static StudioLiveIngest MakeDemoIngest(string key) => new()
    {
        Protocol = StudioLiveProtocol.Rtmp,
        Url = "rtmps://live-ingest.alummahnow.example/live",
        StreamKey = key,
        FfmpegExample = "ffmpeg -re -i input.mp4 -c:v libx264 -b:v 4500k -c:a aac -b:a 128k -f flv rtmps://live-ingest.alummahnow.example/live/" + key,
    };

    // Captions

    public Task<CaptionDraftList> DraftsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var drafts = _drafts.TryGetValue(videoId, out var d) ? d.Values.Select(x => x.Summary).ToList() : new List<CaptionDraftSummary>();
            return Task.FromResult(new CaptionDraftList { Drafts = drafts, TranscriptAvailable = false });
        }
    }

    public Task<CaptionDraft> DraftAsync(string videoId, string language, string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return _drafts.TryGetValue(videoId, out var d) && d.TryGetValue(language, out var draft)
                ? Task.FromResult(draft)
                : throw StudioApiException.FromServer("draft_not_found", 404, "draft_not_found");
        }
    }

    public Task<CaptionDraftSummary> SaveDraftAsync(string videoId, string language, int baseVersion, IReadOnlyList<CaptionCue> cues, string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var old = _drafts[videoId][language].Summary;
            var summary = new CaptionDraftSummary { Language = language, Version = old.Version + 1, Origin = old.Origin, Edited = true, CueCount = cues.Count, PublishedVersion = old.PublishedVersion, UpdatedAt = DateTimeOffset.UtcNow, Track = old.Track };
            _drafts[videoId][language] = new CaptionDraft(summary, CueEditing.ForSaving(cues));
            return Task.FromResult(summary);
        }
    }

    public Task DeleteDraftAsync(string videoId, string language, string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_drafts.TryGetValue(videoId, out var d)) d.Remove(language);
            return Task.CompletedTask;
        }
    }

    public Task<CaptionDraftSummary> PublishDraftAsync(string videoId, string language, int baseVersion, bool replaceUpload, string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var d = _drafts[videoId][language];
            d.Summary.PublishedVersion = d.Summary.Version;
            d.Summary.PublishedAt = DateTimeOffset.UtcNow;
            return Task.FromResult(d.Summary);
        }
    }

    public Task<IReadOnlyList<CaptionJob>> JobsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CaptionJob> jobs = videoId == "demo-v1"
            ? new[]
            {
                // Waiting for the site's caption budget: Studio only says "Waiting to start"
                new CaptionJob { Id = "job-2", Language = "ur", Status = CaptionJobStatus.WaitingBudget, MinutesReserved = 11, CreatedAt = new DateTimeOffset(2026, 11, 12, 18, 5, 0, TimeSpan.Zero) },
                new CaptionJob { Id = "job-1", Language = "en", Status = CaptionJobStatus.Ready, MinutesReserved = 11, MinutesCharged = 11, CreatedAt = new DateTimeOffset(2026, 11, 12, 17, 40, 0, TimeSpan.Zero) },
            }
            : Array.Empty<CaptionJob>();
        return Task.FromResult(jobs);
    }

    public Task<CaptionJob> StartJobAsync(string videoId, string language, bool replace, string? channelId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new CaptionJob { Id = "job-" + Guid.NewGuid().ToString("N").Substring(0, 6), Language = language, Status = CaptionJobStatus.Queued, MinutesReserved = 11, CreatedAt = DateTimeOffset.UtcNow });

    public Task<CaptionJob> CancelJobAsync(string videoId, string jobId, string? channelId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new CaptionJob { Id = jobId, Status = CaptionJobStatus.Cancelled });

    public Task<CaptionMinutes> MinutesAsync(string videoId, string? channelId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new CaptionMinutes { Via = "tier", MonthLimit = 120, MonthUsed = 34, Remaining = 86, MinutesNeeded = 11, ResetsAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) });

    /// <summary>Al-Kahf 18:1, the demo draft's Quran line: Uthmani text verbatim from Quran Foundation (api.quran.com, text_uthmani).</summary>
    public Task<QuranPassage?> QuranPassageAsync(string range, CancellationToken cancellationToken = default) =>
        Task.FromResult<QuranPassage?>(range == "18:1"
            ? new QuranPassage
            {
                Range = "18:1",
                Label = "18:1",
                Ayat = new[] { "ٱلْحَمْدُ لِلَّهِ ٱلَّذِىٓ أَنزَلَ عَلَىٰ عَبْدِهِ ٱلْكِتَـٰبَ وَلَمْ يَجْعَل لَّهُۥ عِوَجَا ۜ" },
                CreditEn = "Source: Quran Foundation",
                CreditAr = "المصدر: مؤسسة القرآن",
                CreditUrl = "https://quran.foundation/",
            }
            : null);

    public Task<int> SubmitTranscriptAsync(string videoId, string language, OnDeviceTranscript transcript, string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_drafts.TryGetValue(videoId, out var d)) _drafts[videoId] = d = new Dictionary<string, CaptionDraft>();
            if (d.ContainsKey(language) && !transcript.Replace) throw StudioApiException.FromServer("draft_exists", 409, "draft_exists");
            var cues = transcript.Segments.Select((s, i) => new CaptionCue("d" + (i + 1), s.StartMs, s.EndMs, new[] { CaptionSegment.Text(s.Text) })).ToList();
            d[language] = new CaptionDraft(new CaptionDraftSummary { Language = language, Version = 1, Origin = CaptionOrigin.OnDevice, CueCount = cues.Count, UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(1) }, cues);
            return Task.FromResult(cues.Count);
        }
    }

    // Institution

    public Task<BrandKitState> BrandKitAsync(string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            // The second demo channel is managed, not owned: its owner's kit, read-only.
            return Task.FromResult(new BrandKitState(_kit.Clone(), true, channelId == null));
        }
    }

    public Task<BrandKit> SaveBrandKitAsync(BrandKit kit, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _kit = kit.Clone();
            return Task.FromResult(_kit.Clone());
        }
    }

    public Task<StudioAssetLibrary> AssetsAsync(string? channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(new StudioAssetLibrary { Assets = _assets.ToList(), Bytes = _assets.Sum(a => a.Bytes), CanEdit = channelId == null });
        }
    }

    public Task<StudioAsset> AddAssetAsync(string name, byte[] bytes, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var asset = new StudioAsset { Id = "asset-" + Guid.NewGuid().ToString("N").Substring(0, 6), Kind = StudioAssetKind.Image, Name = name, ContentType = "image/png", Bytes = bytes.Length, CreatedAt = DateTimeOffset.UtcNow };
            _assets.Insert(0, asset);
            return Task.FromResult(asset);
        }
    }

    public Task<byte[]> AssetDataAsync(string assetId, string? channelId, CancellationToken cancellationToken = default) =>
        Task.FromResult(assetId == "asset-logo" ? LogoBytes() : Array.Empty<byte>());

    /// <summary>The demo channel's logo, for other demo pages (the Site page's logo).</summary>
    public static byte[] DemoLogo() => LogoBytes();

    /// <summary>The demo channel's logo: the site's lantern mark (Demo/demo-logo.png).</summary>
    public static byte[] LogoBytes()
    {
        using var stream = typeof(DemoStudioServices).Assembly.GetManifestResourceStream("AlUmmahNow.Studio.Demo.demo-logo.png");
        if (stream == null) return Array.Empty<byte>();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public Task DeleteAssetAsync(string assetId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _assets.RemoveAll(a => a.Id == assetId);
            if (_kit.Logo == assetId) _kit.Logo = null;
            if (_kit.Intro == assetId) _kit.Intro = null;
            if (_kit.Outro == assetId) _kit.Outro = null;
            return Task.CompletedTask;
        }
    }

    // Insights

    public Task<AnalyticsSummary> SummaryAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AnalyticsSummary { TotalViews = 6340, TotalLikes = 268, TotalComments = 41, TotalSubscribers = 312, TotalVideos = 8, AverageViewsPerVideo = 792.5, EngagementRate = 4.9 });

    public Task<IReadOnlyList<DailyMetric>> DailyAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        Task.FromResult(Days(from, to, 1.0));

    public Task<VideoStats> VideoAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var n = int.TryParse(videoId.Replace("demo-v", "", StringComparison.Ordinal), out var i) ? i : 1;
        var daily = Days(from, to, 1.0 / (n + 1));
        return Task.FromResult(new VideoStats
        {
            VideoId = videoId,
            Title = DemoTransport.VideoTitlesIn(_language).ElementAtOrDefault(n - 1) ?? videoId,
            Views = 1200 - (n * 130),
            RangeViews = daily.Sum(d => d.Views),
            RangeLikes = 40 - (n * 4),
            RangeComments = 8 - n,
            WatchTimeSeconds = daily.Sum(d => d.WatchTimeSeconds),
            AverageViewSeconds = 260 - (n * 12),
            EngagementRate = 5.6 - (n * 0.3),
            Daily = daily,
        });
    }

    public Task<RetentionCurve> RetentionAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RetentionCurve(184, Enumerable.Range(0, RetentionCurve.Buckets).Select(b => new RetentionPoint(b, Math.Round(Math.Max(0.18, 1 - (b * 0.035) - (b > 0 ? 0.08 : 0)), 3))).ToList()));

    private static IReadOnlyList<DailyMetric> Days(DateTimeOffset from, DateTimeOffset to, double scale)
    {
        var start = from.UtcDateTime.Date;
        var count = Math.Max(1, (int)(to.UtcDateTime.Date - start).TotalDays + 1);
        return Enumerable.Range(0, count).Select(i => new DailyMetric
        {
            Day = DateTime.SpecifyKind(start.AddDays(i), DateTimeKind.Utc),
            Views = (long)((180 + ((i * 37) % 120)) * scale),
            Likes = (long)((6 + (i % 5)) * scale),
            Comments = (long)((i % 3) * scale),
            Subscribers = (long)((2 + (i % 4)) * scale),
            WatchTimeSeconds = (36000 + ((i * 1700) % 9000)) * scale,
        }).ToList();
    }

    // Renditions

    public Task<RenditionStaging> CreateAsync(string videoId, IReadOnlyList<string> rungs, IReadOnlyList<StagedFile> files, string encoder, string? channelId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RenditionStaging("demo-staging", "uploading", 100L * 1024 * 1024));

    public Task PutFileAsync(string videoId, string stagingId, StagedFile file, byte[] bytes, string? channelId, CancellationToken cancellationToken = default) => Task.Delay(40, cancellationToken);

    public Task PutPartAsync(string videoId, string stagingId, StagedFile file, int part, byte[] bytes, string? channelId, CancellationToken cancellationToken = default) => Task.Delay(40, cancellationToken);

    public Task CompleteAsync(string videoId, string stagingId, string? channelId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task CancelAsync(string videoId, string stagingId, string? channelId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    // Live control room (E19 19.7)

    public Task<StudioLiveQuota?> LiveQuotaAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<StudioLiveQuota?>(new StudioLiveQuota
        {
            Allowed = true,
            Unlimited = false,
            HoursMonth = 20,
            UsedMinutes = 150,
            MaxStreamMinutes = 240,
            TermsAccepted = true,
        });

    public Task<StudioLivePage> ListLiveStreamsAsync(string channelId, string? cursor = null, int limit = 30, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = _liveStreams
                .Where(s => string.Equals(s.ChannelId, channelId, StringComparison.Ordinal))
                .OrderBy(s => s.Status == StudioLiveStatus.Live ? 0 : 1)
                .ThenByDescending(s => s.DateCreated)
                .Take(limit)
                .ToList();
            return Task.FromResult(new StudioLivePage(list, null));
        }
    }

    public Task<StudioLiveStream> GetLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var found = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            return Task.FromResult(found);
        }
    }

    public Task<StudioLiveStream> CreateLiveStreamAsync(StudioLiveCreateRequest request, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var id = "demo-live-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var stream = new StudioLiveStream
            {
                Id = id,
                ChannelId = channelId ?? "demo-c1",
                Title = request.Title.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description!.Trim(),
                IsPrivate = request.IsPrivate,
                Status = StudioLiveStatus.Scheduled,
                Kind = StudioLiveKind.Live,
                DateCreated = DateTimeOffset.UtcNow,
                ScheduledStartTime = request.ScheduledStartTime,
                EventType = request.EventType,
            };
            if (request.Chat is { } chat) Apply(stream, chat);
            _liveStreams.Insert(0, stream);
            _liveIngests[id] = MakeHttpsDemoIngest("aun_live_" + Guid.NewGuid().ToString("N").Substring(0, 16));
            return Task.FromResult(stream);
        }
    }

    public Task DeleteLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _liveStreams.RemoveAll(s => s.Id == streamId);
            _liveIngests.Remove(streamId);
            return Task.CompletedTask;
        }
    }

    public Task<StudioLiveIngestView> GetLiveIngestAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            if (!stream.HasEncoderIngest) throw StudioApiException.FromServer("premiere_no_ingest", 409, "premiere_no_ingest");
            var ingest = _liveIngests.TryGetValue(streamId, out var i) ? i : MakeDemoIngest("aun_live_demo_key");
            return Task.FromResult(new StudioLiveIngestView(ingest, BuildDemoLiveState(stream)));
        }
    }

    public Task<StudioLiveState> GetLiveStateAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            return Task.FromResult(BuildDemoLiveState(stream));
        }
    }

    public Task<StudioLiveIngestView> StartLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            stream.Status = StudioLiveStatus.Live;
            stream.ActualStartTime ??= new DateTimeOffset(2026, 11, 21, 18, 15, 0, TimeSpan.Zero);
            var ingest = _liveIngests.TryGetValue(streamId, out var i) ? i : MakeDemoIngest("aun_live_demo_key");
            return Task.FromResult(new StudioLiveIngestView(ingest, BuildDemoLiveState(stream)));
        }
    }

    public Task<StudioLiveState> EndLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            stream.Status = StudioLiveStatus.Ended;
            stream.ActualEndTime = new DateTimeOffset(2026, 11, 21, 19, 30, 0, TimeSpan.Zero);
            stream.VodUrl = "https://cdn.alummahnow.example/vod/" + streamId + "/index.m3u8";
            _receivingStreams.Remove(streamId);
            return Task.FromResult(BuildDemoLiveState(stream));
        }
    }

    /// <summary>CI screenshot scene (<c>live-onair</c>): puts <paramref name="streamId"/> on air with arriving encoder signal and live telemetry.</summary>
    /// <param name="since">When it went on air</param>
    /// <param name="oldObs">Sent by OBS with the settings of an old export</param>
    public void SimulateEncoderOnAir(string streamId = "demo-live-1", DateTimeOffset? since = null, bool oldObs = false)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId);
            if (stream == null) return;
            stream.Status = StudioLiveStatus.Live;
            stream.ActualStartTime = since ?? new DateTimeOffset(2026, 11, 21, 18, 15, 0, TimeSpan.Zero);
            _receivingStreams.Add(streamId);
            _oldObsSettings = oldObs;
        }
    }

    private StudioLiveState BuildDemoLiveState(StudioLiveStream stream)
    {
        var receiving = _receivingStreams.Contains(stream.Id);
        var isLive = stream.Status == StudioLiveStatus.Live;
        var isEnded = stream.IsSettled;
        return new StudioLiveState
        {
            StreamId = stream.Id,
            SessionId = "sess-" + stream.Id,
            Status = stream.Status,
            SessionStatus = isEnded ? "ended" : isLive ? "live" : "idle",
            Receiving = isLive && receiving,
            OldObsSettings = isLive && receiving && _oldObsSettings,
            StartedAt = stream.ActualStartTime,
            EndedAt = stream.ActualEndTime,
            BitrateKbps = isLive && receiving ? 4280 : null,
            Viewers = isLive ? (receiving ? 148 : 0) : null,
            VodUrl = stream.VodUrl,
            CanModerate = true,
            Kind = stream.Kind,
            Chat = new StudioLiveChatState
            {
                Enabled = stream.AllowChat,
                Replay = stream.ChatReplay,
                SlowModeSeconds = stream.SlowModeSeconds,
                SubscribersOnly = stream.SubscribersOnly,
                CanPost = !isEnded && stream.AllowChat,
            },
        };
    }

    public Task<StudioLiveChatPage> GetLiveChatAsync(string streamId, string? afterId = null, string? before = null, int limit = 50, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            if (!stream.AllowChat && !stream.IsSettled) throw StudioApiException.FromServer("not_found", 404, "not_found");
            var list = _liveChat.TryGetValue(streamId, out var msgs) ? msgs.ToList() : new List<StudioLiveChatMessage>();
            var pinnedId = _pinnedChatId.TryGetValue(streamId, out var pid) ? pid : null;
            var pinned = pinnedId == null ? null : list.FirstOrDefault(m => m.Id == pinnedId);
            return Task.FromResult(new StudioLiveChatPage(list.TakeLast(limit).ToList(), pinned, resync: false, hasMore: false, pollAfterMs: null));
        }
    }

    public Task<IReadOnlyList<StudioLiveChatMessage>> GetHeldLiveChatAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<StudioLiveChatMessage> held = _heldChat.TryGetValue(streamId, out var msgs)
                ? msgs.ToList()
                : Array.Empty<StudioLiveChatMessage>();
            return Task.FromResult(held);
        }
    }

    public Task<StudioLiveChatMessage> PostLiveChatAsync(string streamId, string text, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_liveChat.TryGetValue(streamId, out var list)) _liveChat[streamId] = list = new List<StudioLiveChatMessage>();
            var now = DateTimeOffset.UtcNow;
            var msg = new StudioLiveChatMessage
            {
                Id = "demo-msg-" + Guid.NewGuid().ToString("N").Substring(0, 8),
                StreamId = streamId,
                UserId = "demo-1",
                AuthorName = _language == "ar" ? "قناة النور" : "Noor Channel",
                AuthorRole = "owner",
                Text = (text ?? "").Trim(),
                CreatedAt = now,
            };
            list.Add(msg);
            return Task.FromResult(msg);
        }
    }

    public Task ModerateLiveChatAsync(string streamId, string messageId, StudioLiveChatAction action, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_liveChat.TryGetValue(streamId, out var list)) _liveChat[streamId] = list = new List<StudioLiveChatMessage>();
            _heldChat.TryGetValue(streamId, out var held);
            switch (action)
            {
                case StudioLiveChatAction.Remove:
                    list.RemoveAll(m => m.Id == messageId);
                    held?.RemoveAll(m => m.Id == messageId);
                    if (_pinnedChatId.TryGetValue(streamId, out var pid) && pid == messageId) _pinnedChatId[streamId] = null;
                    break;
                case StudioLiveChatAction.Restore:
                    if (held?.FirstOrDefault(m => m.Id == messageId) is { } heldMsg)
                    {
                        held.Remove(heldMsg);
                        list.Add(heldMsg);
                    }
                    break;
                case StudioLiveChatAction.Pin:
                    _pinnedChatId[streamId] = messageId;
                    break;
                case StudioLiveChatAction.Unpin:
                    _pinnedChatId[streamId] = null;
                    break;
                case StudioLiveChatAction.BlockAuthor:
                    var target = list.FirstOrDefault(m => m.Id == messageId) ?? held?.FirstOrDefault(m => m.Id == messageId);
                    if (target != null)
                    {
                        list.RemoveAll(m => m.UserId == target.UserId);
                        held?.RemoveAll(m => m.UserId == target.UserId);
                    }
                    break;
            }

            return Task.CompletedTask;
        }
    }

    public Task<StudioLiveChatSettings> UpdateLiveChatSettingsAsync(string streamId, StudioLiveChatSettings settings, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            Apply(stream, settings);
            return Task.FromResult(settings.Clone());
        }
    }

    private static void Apply(StudioLiveStream stream, StudioLiveChatSettings settings)
    {
        stream.AllowChat = settings.AllowChat;
        stream.ChatReplay = settings.ChatReplay;
        stream.SlowModeSeconds = settings.SlowModeSeconds;
        stream.SubscribersOnly = settings.SubscribersOnly;
        stream.AiHold = settings.AiHold;
    }

    public Task<StudioLiveStream> UpdateLiveStreamAsync(string streamId, StudioLiveUpdate update, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            if (update.ScheduledStartTime is { } at) stream.ScheduledStartTime = at;
            if (update.SetsEventType) stream.EventType = update.EventType;
            if (update.Cancel) stream.Status = StudioLiveStatus.Cancelled;
            return Task.FromResult(stream);
        }
    }

    public Task<StudioLiveStream> SchedulePremiereAsync(string videoId, StudioPremiereRequest request, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = new StudioLiveStream
            {
                Id = "demo-premiere-" + Guid.NewGuid().ToString("N").Substring(0, 8),
                ChannelId = channelId ?? "demo-c1",
                Title = string.IsNullOrWhiteSpace(request.Title) ? videoId : request.Title!.Trim(),
                Status = StudioLiveStatus.Scheduled,
                Kind = StudioLiveKind.Premiere,
                PremiereVideoId = videoId,
                EventType = request.EventType,
                ScheduledStartTime = request.ScheduledStartTime,
                DateCreated = DateTimeOffset.UtcNow,
            };
            if (request.Chat is { } chat) Apply(stream, chat);
            _liveStreams.Insert(0, stream);
            return Task.FromResult(stream);
        }
    }

    public Task<StudioLiveStream> SwapPremiereAsync(string streamId, string videoId, string? channelId = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var stream = _liveStreams.FirstOrDefault(s => s.Id == streamId)
                ?? throw StudioApiException.FromServer("not_found", 404, "not_found");
            stream.PremiereVideoId = videoId;
            return Task.FromResult(stream);
        }
    }
}

/// <summary>A pretend whisper for screenshots: two models, a short canned transcript. Never used live.</summary>
public sealed class DemoTranscriber : IOnDeviceTranscriber
{
    private readonly HashSet<string> _installed = new() { "base-q5_1" };

    public bool IsAvailable => true;

    public IReadOnlyList<TranscriptionModel> Models() => new[]
    {
        new TranscriptionModel("base-q5_1", _installed.Contains("base-q5_1"), 59_700_000),
        new TranscriptionModel("large-v3-turbo-q5_0", _installed.Contains("large-v3-turbo-q5_0"), 574_000_000),
    };

    public async Task DownloadAsync(string model, IProgress<double> progress, CancellationToken cancellationToken)
    {
        for (var i = 1; i <= 10; i++)
        {
            await Task.Delay(100, cancellationToken);
            progress.Report(i / 10.0);
        }

        _installed.Add(model);
    }

    public void DeleteModel(string id) => _installed.Remove(id);

    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string model, string mediaPath, string? language, IProgress<double> progress, CancellationToken cancellationToken)
    {
        for (var i = 1; i <= 10; i++)
        {
            await Task.Delay(150, cancellationToken);
            progress.Report(i / 10.0);
        }

        return new[] { new TranscriptSegment(0, 2000, "بسم الله"), new TranscriptSegment(2000, 4500, "الحمد لله رب العالمين") };
    }
}

/// <summary>Pretend packaging for screenshots: the server ladder's names and one small file per rung.</summary>
public sealed class DemoRenditionPackaging : IRenditionPackaging, IRungEncoder, IMediaProbe
{
    public IReadOnlyList<HlsRung> Ladder(int width, int height, int rotation) => new[]
    {
        new HlsRung { Name = "360p", Width = 640, Height = 360, Maxrate = 900_000, Bufsize = 1_800_000, AudioBitrate = 96_000 },
        new HlsRung { Name = "720p", Width = 1280, Height = 720, Maxrate = 3_000_000, Bufsize = 6_000_000, AudioBitrate = 128_000 },
    };

    public Task<HlsPackage> PackageAsync(string mp4, string outputDirectory, double segmentSeconds, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);
        File.WriteAllText(Path.Combine(outputDirectory, "index.m3u8"), "#EXTM3U\n");
        return Task.FromResult(new HlsPackage(new[] { new StagedFile("index.m3u8", 8) }, 1000));
    }

    public Task<HlsPackage> PackageRenditionAsync(string mp4, string outputDirectory, double segmentSeconds, HlsTrack track, CancellationToken cancellationToken) =>
        PackageAsync(mp4, outputDirectory, segmentSeconds, cancellationToken);

    public string AudioRendition => "audio";

    public int SharedAudioBitrate => 128_000;

    public IReadOnlyList<StagedFile> Files(string root, IReadOnlyList<string> rungs) =>
        rungs.Select(r => new StagedFile(r + "/index.m3u8", new FileInfo(Path.Combine(root, r, "index.m3u8")).Length)).ToList();

    /// <summary>The queue's review frames: each encode stops here and runs until it is cancelled, so it shows in progress.</summary>
    public static double? StallAt { get; set; }

    public async Task EncodeAsync(string source, string output, HlsRung rung, MediaSourceInfo info, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (StallAt is { } at)
        {
            progress.Report(at);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        for (var i = 1; i <= 5; i++)
        {
            await Task.Delay(200, cancellationToken);
            progress.Report(i / 5.0);
        }

        File.WriteAllBytes(output, new byte[] { 0 });
    }

    public Task<MediaSourceInfo> ProbeAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult(new MediaSourceInfo { Width = 1280, Height = 720, Fps = 30, HasVideo = true, HasAudio = true, DurationMs = 600_000 });
}
#endif
