#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The video editor's server in demo mode: the demo channel's videos (shared with the list, so a save shows there),
/// with a schedule, captions files, audio tracks, chapters and a share kit kept in memory. No network.
/// </summary>
public sealed partial class DemoVideoEdit : IVideoEditApi, IUploadFormApi
{
    private readonly DemoTransport _videos;
    private readonly object _gate = new();
    private readonly Dictionary<string, Extra> _extra = new();

    public DemoVideoEdit(DemoTransport videos) => _videos = videos;

    /// <summary>The same captions as the Captions page.</summary>
    public ICaptionsApi? Captions { get; set; }

    private sealed class Extra
    {
        public Dictionary<string, string> Descriptions { get; } = new() { ["en"] = "", ["ar"] = "" };
        public string CommentSettings { get; set; } = "on";
        public bool? AllowDownloads { get; set; }
        public string Format { get; set; } = "auto";
        public bool Unlisted { get; set; }
        public VideoScheduleInfo? Schedule { get; set; }
        public List<SubtitleTrackInfo> Subtitles { get; } = new();
        public List<PendingSubtitleInfo> PendingSubtitles { get; } = new();
        public List<AudioTrackInfo> Audio { get; } = new();
        public bool Detected { get; set; }
        public List<VideoChapter> Chapters { get; } = new();
        public bool TitleDismissed { get; set; }
    }

    private Extra For(string videoId)
    {
        lock (_gate)
        {
            if (_extra.TryGetValue(videoId, out var extra)) return extra;
            extra = new Extra();
            var english = _videos.Language == "en";
            // Arabic as uploaded, and English twice: the creator's own file beside a machine translation of the Arabic,
            // which the server keeps apart (AUN-CAPTION-ORIGINS); an imported Arabic file waits for a decision.
            var now = DemoClock.Now;
            extra.Subtitles.Add(new SubtitleTrackInfo
            {
                Language = "ar", Label = english ? "Arabic" : "العربية", IsDefault = true, FileSize = 18_432, Status = SubtitleStatus.Active,
                UploadedAt = now.AddDays(-3),
            });
            extra.Subtitles.Add(new SubtitleTrackInfo
            {
                Language = "en", Label = "English", FileSize = 15_360, Status = SubtitleStatus.Active, UploadedAt = now.AddDays(-2),
            });
            extra.Subtitles.Add(new SubtitleTrackInfo
            {
                Language = "en", Label = "English (auto-translated)", FileSize = 16_896, Status = SubtitleStatus.Active, UploadedAt = now.AddDays(-1),
                Source = SubtitleSource.Machine, Note = SubtitleNote.AutoTranslated, KeptBeside = true,
            });
            extra.PendingSubtitles.Add(new PendingSubtitleInfo { Language = "ar", Format = "srt", FileSize = 19_210, Cues = 214, AddedAt = now.AddHours(-5) });
            extra.Audio.Add(new AudioTrackInfo { Id = videoId + "-a0", Language = "ar", Label = "العربية", Kind = "original", IsDefault = true, State = "ready", Source = "original" });
            extra.Audio.Add(new AudioTrackInfo { Id = videoId + "-a1", Language = "en", Label = "English", Kind = "dub", State = "ready", Source = "stream" });
            if (videoId == "demo-v1")
            {
                extra.Chapters.Add(new VideoChapter { Id = "c1", StartTime = 0, EndTime = 300, Title = english ? "Introduction" : "المقدمة" });
                extra.Chapters.Add(new VideoChapter { Id = "c2", StartTime = 300, EndTime = 1500, Title = english ? "The people of the cave" : "أصحاب الكهف" });
                extra.Chapters.Add(new VideoChapter { Id = "c3", StartTime = 1500, EndTime = 2675, Title = english ? "Takeaways" : "الفوائد" });
            }

            _extra[videoId] = extra;
            return extra;
        }
    }

    private static string Text(Dictionary<string, object?> v, string key) => v.TryGetValue(key, out var value) && value is string s ? s : "";

    private static IReadOnlyDictionary<string, string> Localized(Dictionary<string, object?> v) =>
        v.TryGetValue("titleLocalized", out var value) && value is Dictionary<string, string> titles ? titles : new Dictionary<string, string>();

    private static IReadOnlyList<string> Tags(Dictionary<string, object?> v) =>
        v.TryGetValue("tags", out var value) && value is IEnumerable<string?> tags ? tags.Where(t => t != null).Select(t => t!).ToList() : Array.Empty<string>();

    private VideoEditData Read(Dictionary<string, object?> v)
    {
        var extra = For(Text(v, "id"));
        var processing = Equals(v["uploadStatus"], "processing");
        return new VideoEditData
        {
            Id = Text(v, "id"),
            ChannelId = Text(v, "channelId"),
            Title = Text(v, "title"),
            Description = Text(v, "description"),
            TitleLocalized = Localized(v),
            DescriptionLocalized = new Dictionary<string, string>(extra.Descriptions),
            ThumbnailUrl = Text(v, "thumbnailUrl"),
            UploadStatus = Text(v, "uploadStatus"),
            IsPublic = v["isPublic"] is true,
            IsUnlisted = v["isPublic"] is not true && extra.Unlisted,
            CommentSettings = extra.CommentSettings,
            AllowDownloads = extra.AllowDownloads,
            Format = extra.Format,
            Tags = Tags(v),
            Category = v.TryGetValue("category", out var category) ? category as string : null,
            DurationSeconds = Convert.ToDouble(v["duration"] ?? 0, System.Globalization.CultureInfo.InvariantCulture),
            StudioStatus = processing ? "processing" : "published",
            StudioTranscode = processing ? "running" : null,
            ScheduledPublishDate = extra.Schedule?.At,
            ScheduledPublishStatus = extra.Schedule?.Status,
            Language = v.TryGetValue("language", out var language) ? language as string : null,
        };
    }

    private T Video<T>(string videoId, Func<Dictionary<string, object?>, T> read) =>
        _videos.WithVideo(videoId, v => v == null ? throw StudioApiException.FromServer("not found", 404, "not_found") : read(v));

    public Task<VideoEditData> VideoForEditAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Video(videoId, Read));

    public Task<VideoEditData?> SaveVideoAsync(string channelId, string videoId, VideoEditUpdate update, CancellationToken cancellationToken = default) =>
        Task.FromResult<VideoEditData?>(Video(videoId, v =>
        {
            var extra = For(videoId);
            var titles = new Dictionary<string, string> { ["en"] = update.TitleEn, ["ar"] = update.TitleAr };
            v["titleLocalized"] = titles;
            v["title"] = update.TitleAr.Length > 0 && Equals(v["language"], "ar") ? update.TitleAr : update.TitleEn.Length > 0 ? update.TitleEn : update.TitleAr;
            extra.Descriptions["en"] = update.DescriptionEn;
            extra.Descriptions["ar"] = update.DescriptionAr;
            v["description"] = update.DescriptionEn.Length > 0 ? update.DescriptionEn : update.DescriptionAr;
            if (update.ThumbnailUrl != null) v["thumbnailUrl"] = update.ThumbnailUrl;
            if (update.Visibility != null)
            {
                v["isPublic"] = update.Visibility == "public";
                extra.Unlisted = update.Visibility == "unlisted";
            }

            if (update.Tags != null) v["tags"] = update.Tags.ToArray();
            v["category"] = update.Category;
            extra.CommentSettings = update.CommentSettings;
            if (update.AllowDownloads != null) extra.AllowDownloads = update.AllowDownloads;
            extra.Format = update.Format;
            return Read(v);
        }));

    public Task<bool?> ChannelDefaultAllowDownloadsAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult<bool?>(true);

    /// <summary>A demo title's other language when it is one; otherwise the text marked as translated.</summary>
    public Task<string> TranslateAsync(string videoId, string text, string from, string to, string field, CancellationToken cancellationToken = default)
    {
        var source = DemoTransport.VideoTitlesIn(from).ToList();
        var index = source.IndexOf(text.Trim());
        return Task.FromResult(index >= 0 ? DemoTransport.VideoTitlesIn(to)[index] : text);
    }

    public Task<CaptionTitleState> CaptionTitleAsync(string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new CaptionTitleState { Ready = true, Dismissed = For(videoId).TitleDismissed });

    public Task<TitlePair> SuggestCaptionTitleAsync(string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new TitlePair("Seerah: the early years in Makkah", "السيرة: السنوات الأولى في مكة"));

    public Task DismissCaptionTitleAsync(string videoId, CancellationToken cancellationToken = default)
    {
        For(videoId).TitleDismissed = true;
        return Task.CompletedTask;
    }

    public Task<CategorySuggestion?> CategorySuggestionAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult<CategorySuggestion?>(new CategorySuggestion
        {
            Status = "done",
            Preselect = "islamic_history",
            Confidence = 0.86,
            Options = new[] { new CategoryScore("islamic_history", 0.86), new CategoryScore("islamic_lectures", 0.09), new CategoryScore("dawah", 0.05) },
        });

    // A simulated upload's video ("sim-…") is not in the list: its thumbnail is taken as it is
    public Task<string> UploadThumbnailAsync(string channelId, string videoId, string fileName, string contentType, byte[] bytes, CancellationToken cancellationToken = default) =>
        Task.FromResult(videoId.StartsWith("sim-", StringComparison.Ordinal) ? "https://demo.invalid/thumbnails/" + videoId + ".jpg" : Video(videoId, v => Text(v, "thumbnailUrl")));

    private readonly Dictionary<string, CategorySuggestion> _drafts = new();

    /// <summary>
    /// The upload form's AI category: first "pending" (the form polls), then the category its text is about: a khutbah, the
    /// Quran, a hadith, or a low-confidence guess with options.
    /// </summary>
    public Task<CategorySuggestion?> SuggestCategoryAsync(string channelId, string draftKey, CategoryFormText text, CancellationToken cancellationToken = default)
    {
        var said = (text.TitleEn + " " + text.TitleAr + " " + text.DescriptionEn + " " + text.DescriptionAr + " " + string.Join(" ", text.Tags)).ToLowerInvariant();
        static CategorySuggestion Done(string category, double confidence, params (string, double)[] others) => new()
        {
            Status = "done",
            Preselect = category,
            Confidence = confidence,
            Options = new[] { new CategoryScore(category, confidence) }.Concat(others.Select(o => new CategoryScore(o.Item1, o.Item2))).ToList(),
        };
        var answer = said.Contains("khutbah") || said.Contains("خطبة")
            ? Done("khutbah", 0.91, ("islamic_lectures", 0.06), ("dawah", 0.03))
            : said.Contains("surah") || said.Contains("quran") || said.Contains("سورة")
                ? Done("quran_recitation", 0.88, ("quran_tafsir", 0.09), ("islamic_lectures", 0.03))
                : said.Contains("hadith") || said.Contains("حديث")
                    ? Done("hadith_studies", 0.84, ("islamic_lectures", 0.1), ("dawah", 0.06))
                    : new CategorySuggestion
                    {
                        Status = "done",
                        LowConfidence = true,
                        Confidence = 0.41,
                        Options = new[] { new CategoryScore("islamic_lectures", 0.41), new CategoryScore("dawah", 0.33), new CategoryScore("islamic_lifestyle", 0.26) },
                    };
        lock (_gate) _drafts[draftKey] = answer;
        return Task.FromResult<CategorySuggestion?>(new CategorySuggestion { Status = "pending" });
    }

    public Task<CategorySuggestion?> DraftCategoryAsync(string channelId, string draftKey, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(_drafts.GetValueOrDefault(draftKey));
    }

    public Task<VideoScheduleInfo?> ScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult(For(videoId).Schedule);

    public Task<VideoScheduleInfo> ScheduleVideoAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, bool notifyOnPublish, bool change, CancellationToken cancellationToken = default)
    {
        var schedule = new VideoScheduleInfo { At = at, TimeZone = timeZone, Status = "scheduled" };
        For(videoId).Schedule = schedule;
        return Task.FromResult(schedule);
    }

    public Task CancelScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
    {
        For(videoId).Schedule = null;
        return Task.CompletedTask;
    }

    public Task PublishNowAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
    {
        For(videoId).Schedule = null;
        Video(videoId, v => v["isPublic"] = true);
        return Task.CompletedTask;
    }

    public Task<SubtitleList> SubtitlesAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var extra = For(videoId);
            // The server's order: languages as stored, the creator's track before the machine's
            var languages = extra.Subtitles.Select(t => t.Language).Distinct().ToList();
            var tracks = extra.Subtitles.OrderBy(t => languages.IndexOf(t.Language)).ThenBy(t => t.Source).ToList();
            return Task.FromResult(new SubtitleList { Tracks = tracks, Pending = extra.PendingSubtitles.ToList() });
        }
    }

    public Task<SubtitleTrackInfo?> UploadSubtitleAsync(string channelId, string videoId, string language, bool isDefault, string fileName, byte[] bytes, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = For(videoId).Subtitles;
            var replaced = list.RemoveAll(t => t.Language == language && t.Source == SubtitleSource.Creator) > 0;
            // A creator's track added beside a default machine one takes the default over (shared-types withSubtitleTrack)
            var takesOver = !replaced && list.Any(t => t.Language == language && t.IsDefault);
            if (isDefault || takesOver) list.ForEach(t => t.IsDefault = false);
            var track = new SubtitleTrackInfo { Language = language, Label = language, IsDefault = isDefault || takesOver || list.Count == 0, FileSize = bytes.Length, UploadedAt = DemoClock.Now, Status = SubtitleStatus.Active };
            list.Add(track);
            return Task.FromResult<SubtitleTrackInfo?>(track);
        }
    }

    private static SubtitleTrackInfo? Find(List<SubtitleTrackInfo> list, string language, SubtitleSource? track) =>
        track is { } source
            ? list.FirstOrDefault(t => t.Language == language && t.Source == source)
            : list.FirstOrDefault(t => t.Language == language && t.Source == SubtitleSource.Creator) ?? list.FirstOrDefault(t => t.Language == language);

    public Task DeleteSubtitleAsync(string channelId, string videoId, string language, SubtitleSource? track, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = For(videoId).Subtitles;
            if (track == null && list.Count(t => t.Language == language) > 1)
                throw StudioApiException.FromServer("demo: which track", 409, "subtitle_track_required");
            if (Find(list, language, track) is not { } removed) throw StudioApiException.FromServer("demo: no such track", 404, null);
            list.Remove(removed);
            // The language's other track inherits the default
            if (removed.IsDefault && list.FirstOrDefault(t => t.Language == language) is { } other) other.IsDefault = true;
        }

        return Task.CompletedTask;
    }

    public Task SetDefaultSubtitleAsync(string channelId, string videoId, string language, SubtitleSource? track, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = For(videoId).Subtitles;
            if (Find(list, language, track) is not { } chosen) throw StudioApiException.FromServer("demo: no such track", 404, null);
            list.ForEach(t => t.IsDefault = t == chosen);
        }

        return Task.CompletedTask;
    }

    public Task DecidePendingSubtitleAsync(string channelId, string videoId, string language, bool use, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var extra = For(videoId);
            if (extra.PendingSubtitles.FirstOrDefault(p => p.Language == language) is not { } pending)
                throw StudioApiException.FromServer("demo: no import waiting", 404, "pending_subtitle_not_found");
            extra.PendingSubtitles.Remove(pending);
            if (use && Find(extra.Subtitles, language, SubtitleSource.Creator) is { } own)
            {
                own.FileSize = pending.FileSize;
                own.UploadedAt = DemoClock.Now;
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CaptionJob>> TranslateCaptionsAsync(string channelId, string videoId, string sourceLanguage, string? sourceVersionId, IReadOnlyList<string> languages, Guid requestId, CancellationToken cancellationToken = default) =>
        Captions?.TranslateCaptionsAsync(channelId, videoId, sourceLanguage, sourceVersionId, languages, requestId, cancellationToken)
        ?? Task.FromResult<IReadOnlyList<CaptionJob>>(languages.Select(l => new CaptionJob { Id = "demo-t-" + l, Language = l, Kind = "translate", SourceLanguage = sourceLanguage, SourceVersionId = sourceVersionId, Status = CaptionJobStatus.Queued }).ToList());

    public Task<AudioTracksView> AudioTracksAsync(string videoId, CancellationToken cancellationToken = default)
    {
        var ready = Video(videoId, v => !Equals(v["uploadStatus"], "processing"));
        lock (_gate)
        {
            var extra = For(videoId);
            var tracks = extra.Audio.Select(t => new AudioTrackInfo
            {
                Id = t.Id, Language = t.Language, Label = t.Label, Kind = t.Kind, IsDefault = t.IsDefault, State = t.State, Source = t.Source,
            }).ToList();
            return Task.FromResult(new AudioTracksView
            {
                Tracks = tracks,
                PackageStatus = "ready",
                Allowed = 3,
                Used = tracks.Count(t => t.Source != "original"),
                Ready = ready,
                Detected = extra.Detected ? new[] { new DetectedAudioStream { Index = 0, Language = "ara", Channels = 2 }, new DetectedAudioStream { Index = 1, Language = "urd", Channels = 2 } } : null,
            });
        }
    }

    public Task<AudioTrackInfo?> AddAudioTrackFromStreamAsync(string videoId, AudioTrackDraft draft, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = For(videoId).Audio;
            if (list.Any(t => t.Language == draft.Language && t.Kind == draft.Kind)) throw StudioApiException.FromServer("duplicate", 409, "duplicate_track");
            if (draft.IsDefault) list.ForEach(t => t.IsDefault = false);
            var track = new AudioTrackInfo { Id = videoId + "-a" + list.Count, Language = draft.Language, Label = draft.Label, Kind = draft.Kind, IsDefault = draft.IsDefault, State = "ready", Source = "stream" };
            list.Add(track);
            return Task.FromResult<AudioTrackInfo?>(track);
        }
    }

    public Task<AudioTrackInfo?> UpdateAudioTrackAsync(string videoId, string trackId, string language, string label, string? kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var track = For(videoId).Audio.FirstOrDefault(t => t.Id == trackId);
            if (track == null) return Task.FromResult<AudioTrackInfo?>(null);
            track.Language = language;
            track.Label = label;
            if (kind != null) track.Kind = kind;
            return Task.FromResult<AudioTrackInfo?>(track);
        }
    }

    public Task SetDefaultAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default)
    {
        lock (_gate) For(videoId).Audio.ForEach(t => t.IsDefault = t.Id == trackId);
        return Task.CompletedTask;
    }

    public Task DeleteAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default)
    {
        lock (_gate) For(videoId).Audio.RemoveAll(t => t.Id == trackId && t.Source != "original");
        return Task.CompletedTask;
    }

    public Task RetryAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DetectAudioStreamsAsync(string videoId, CancellationToken cancellationToken = default)
    {
        For(videoId).Detected = true;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VideoChapter>> ChaptersAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<VideoChapter>>(For(videoId).Chapters.Select(c => c.Copy()).ToList());
    }

    public Task SaveChaptersAsync(string channelId, string videoId, IReadOnlyList<VideoChapter> chapters, string source, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = For(videoId).Chapters;
            list.Clear();
            list.AddRange(chapters.Select(c => c.Copy()));
        }

        return Task.CompletedTask;
    }

    public Task<ShareKitInfo> ShareKitAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Video(videoId, v =>
        {
            if (v["isPublic"] is not true) return new ShareKitInfo { Available = false, Reason = "not_public" };
            var titles = Localized(v);
            var en = titles.TryGetValue("en", out var t) ? t : Text(v, "title");
            var ar = titles.TryGetValue("ar", out var a) ? a : Text(v, "title");
            return new ShareKitInfo
            {
                Available = true,
                Kind = "video",
                Captions = new Dictionary<string, string> { ["en"] = "New video: " + en, ["ar"] = "مرئي جديد: " + ar },
                Links = new Dictionary<string, string>
                {
                    ["en"] = ShortLinks.Video(videoId, lang: "en") ?? "",
                    ["ar"] = ShortLinks.Video(videoId, lang: "ar") ?? "",
                },
                ThumbnailUrl = Text(v, "thumbnailUrl"),
            };
        }));

    public Task RemoveFromPlaylistAsync(string channelId, string playlistId, string videoId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
#endif
