#if DEMO_HOOKS
using System.IO.Compression;
using System.Text;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Canned Move from YouTube answers for CI screenshots (AUN_DEMO=1): a YouTube channel of twelve videos and three
/// playlists, and an upload that stops at 40% so the progress shows. Nothing is sent anywhere, and the browser is
/// never opened. The scene picks where the import stands (<c>youtube</c>, <c>youtube-listing</c> … <c>youtube-done</c>).
/// </summary>
public sealed class DemoYoutubeImport : IYoutubeImportApi, IImportUploadApi
{
    public const string ImportId = "demo-yt-import";

    /// <summary>The demo's upload chunk: the first one of a held upload is 40% of its file.</summary>
    public const long ChunkSize = 400_000;

    /// <summary>The demo files' size.</summary>
    public const long FileSize = 1_000_000;

    private readonly object _gate = new();
    private readonly string _language;
    private readonly string _scene;
    private readonly DateTimeOffset _now;
    private readonly List<YtImportItem> _items;
    private readonly List<YtImportPlaylist> _playlists;
    private YtImport? _import;
    private int _uploads;

    public DemoYoutubeImport(string language, string scene, string? thumbs, DateTimeOffset now)
    {
        _language = language == "ar" ? "ar" : "en";
        _scene = scene;
        _now = now;
        _items = Videos.Select((v, i) => new YtImportItem
        {
            Id = "yt-item-" + (i + 1),
            YtVideoId = v.Id,
            Title = _language == "ar" ? v.Ar : v.En,
            PublishedAt = now.AddDays(-v.DaysAgo),
            PublishAt = v.Scheduled ? now.AddDays(4).AddHours(9) : null,
            DurationSeconds = v.Seconds,
            YtVisibility = v.Visibility,
            MadeForKids = v.Kids,
            ThumbnailUrl = Thumbnail(thumbs, i),
            State = v.Imported ? "imported" : "available",
            VideoId = v.Imported ? "demo-v" + (i + 1) : null,
        }).ToList();
        _playlists = new List<YtImportPlaylist>
        {
            new() { YtPlaylistId = "PLdemoKhutbahs", Title = _language == "ar" ? "خطب الجمعة" : "Friday khutbahs", YtVideoIds = new[] { Videos[0].Id, Videos[4].Id, Videos[9].Id } },
            new() { YtPlaylistId = "PLdemoSeerah", Title = _language == "ar" ? "السيرة النبوية" : "The Seerah", YtVideoIds = new[] { Videos[1].Id, Videos[6].Id } },
            new() { YtPlaylistId = "PLdemoKids", Title = _language == "ar" ? "قصص للأطفال" : "Stories for children", YtVisibility = "unlisted", YtVideoIds = new[] { Videos[7].Id } },
        };
        _import = Initial();
    }

    private sealed record DemoVideo(string Id, string En, string Ar, int DaysAgo, int Seconds, string Visibility = "public", bool Kids = false, bool Scheduled = false, bool Imported = false);

    private static readonly DemoVideo[] Videos =
    {
        new("Kh7tB9qLm2A", "Friday khutbah: gratitude", "خطبة الجمعة: الشكر", 6, 1834),
        new("Se3rAh4pT0x", "Seerah, part 4: the hijrah", "السيرة، الجزء الرابع: الهجرة", 13, 2710),
        new("Hd5wK1nDnS8", "Hadith of the week: kindness", "حديث الأسبوع: الرفق", 20, 312),
        new("Tf2kHf8Al3k", "Tafsir of Surah Al-Kahf, part 2", "تفسير سورة الكهف، الجزء الثاني", 27, 3125),
        new("Kh9rMd1Ns5q", "Friday khutbah: patience", "خطبة الجمعة: الصبر", 34, 1702),
        new("Ar1bVr6Lz0p", "Arabic grammar 12: verbs", "النحو العربي ١٢: الأفعال", 41, 1460, "unlisted"),
        new("Se4rAh5pT1y", "Seerah, part 3: Taif", "السيرة، الجزء الثالث: الطائف", 48, 2588),
        new("St0rYk1dZ9m", "The honest merchant", "التاجر الأمين", 55, 540, Kids: true),
        new("Ei2dPr4yR8n", "Eid prayer reminders", "تذكير بصلاة العيد", 1, 420, "private", Scheduled: true),
        new("Kh1rMd2Ns6w", "Friday khutbah: mercy", "خطبة الجمعة: الرحمة", 62, 1690),
        new("Tj5wD7bS3cs", "Tajweed basics", "أساسيات التجويد", 90, 1980, Imported: true),
        new("Op3nDy8Mq4j", "Masjid open day", "يوم المسجد المفتوح", 120, 260, "private"),
    };

    private static string? Thumbnail(string? folder, int index)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        var path = Path.Combine(folder, $"thumb-{(index % 8) + 1}.jpg");
        return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
    }

    private YtImport NewImport(string status) => new()
    {
        Id = ImportId,
        ChannelId = "demo-c1",
        Status = status,
        YtChannel = new YtChannelSummary { Id = "UCdemoNoor", Title = _language == "ar" ? "قناة النور" : "Noor Channel", VideoCount = Videos.Length },
        Captions = true,
        Connected = true,
        CreatedAt = _now.AddMinutes(-12),
    };

    /// <summary>Where the scene's import stands when the page opens.</summary>
    private YtImport? Initial()
    {
        switch (_scene)
        {
            case "youtube-listing":
                return NewImport("listing");
            case "youtube-pick" or "youtube-files" or "youtube-review":
                return NewImport("ready");
            case not ("youtube-import" or "youtube-terms" or "youtube-cancel" or "youtube-done" or "youtube-csv-failed"):
                // Connect: no import yet (and any other demo scene)
                return null;
        }

        // Importing (or finished): eight videos chosen, in every state of the Import step
        var imp = NewImport(_scene is "youtube-done" or "youtube-csv-failed" ? "finished" : "importing");
        var states = _scene is "youtube-done" or "youtube-csv-failed"
            ? new[] { "ready", "ready", "ready", "ready", "ready", "ready", "failed", "ready" }
            : new[] { "ready", "ready", "processing", "selected", "selected", "selected", "failed", "ready" };
        for (var i = 0; i < states.Length; i++)
        {
            var item = _items[i];
            item.Selected = true;
            item.State = states[i];
            var file = TakeoutName(i);
            item.Match = new YtFileMatch { ZipName = ZipName(1), EntryName = EntryOf(file), FileName = file, Size = FileSize, By = i == 3 ? "title" : "id" };
            if (states[i] is "ready" or "processing") item.VideoId = "demo-yt-v" + (i + 1);
            item.Thumbnail = states[i] == "ready" ? "done" : "pending";
            item.Captions = states[i] == "ready" ? (i == 1 && _scene is not ("youtube-done" or "youtube-csv-failed") ? "waiting_quota" : "done") : "pending";
            if (states[i] == "failed") item.Error = "upload_failed";
        }

        imp.VisibilityMode = "keep";
        return imp;
    }

    private string FileOf(int index) => Videos[index].En + ".mp4";

    private static string EntryOf(string fileName) => "Takeout/YouTube and YouTube Music/videos/" + fileName;

    /// <summary>The file's name in the demo Takeout: the English title, but video 4's is its title as the creator sees it.</summary>
    private string TakeoutName(int index) => index == 3 ? (_language == "ar" ? Videos[3].Ar : Videos[3].En) + ".mp4" : FileOf(index);

    private static string ZipName(int part) => $"takeout-20261120T101500Z-00{part}.zip";

    private YtImportCounts Counts() => new()
    {
        Videos = _items.Count,
        Selected = _items.Count(i => i.Selected),
        Matched = _items.Count(i => i.Match != null),
        Uploading = _items.Count(i => i.State == "uploading"),
        Processing = _items.Count(i => i.State == "processing"),
        Ready = _items.Count(i => i.State == "ready"),
        Failed = _items.Count(i => i.State == "failed"),
        Playlists = _playlists.Count,
    };

    private YtImportDetail Detail()
    {
        _import!.Counts = Counts();
        return new YtImportDetail { Import = _import, Items = _items.Select(i => i.Copy()).ToList(), Playlists = _playlists.ToList() };
    }

    // ------------------------------------------------------------------ IYoutubeImportApi

    public Task<YtImportStatus> StatusAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(new YtImportStatus { Ready = true, CaptionsAvailable = true, Import = _import });
    }

    /// <summary>The consent address (never opened in the demo: the page waits for the browser).</summary>
    public Task<string> StartOAuthAsync(string channelId, bool captions, string locale, CancellationToken cancellationToken = default) =>
        Task.FromResult("https://accounts.google.com/o/oauth2/v2/auth?demo=1");

    public Task<YtImportDetail> ImportAsync(string channelId, string importId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_import == null || importId != _import.Id) throw StudioApiException.FromServer("not found", 404, "youtube_import_not_found");
            return Task.FromResult(Detail());
        }
    }

    public Task<YtImport> SaveSelectionAsync(string channelId, string importId, IReadOnlyList<string> itemIds, IReadOnlyList<string> playlistIds, string visibilityMode, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var item in _items.Where(i => i.State != "imported"))
            {
                item.Selected = itemIds.Contains(item.Id);
                item.State = item.Selected ? "selected" : "available";
            }

            foreach (var p in _playlists) p.Selected = playlistIds.Contains(p.YtPlaylistId);
            _import!.VisibilityMode = visibilityMode;
            _import.Counts = Counts();
            return Task.FromResult(_import);
        }
    }

    public Task<int> SaveMatchesAsync(string channelId, string importId, IReadOnlyList<KeyValuePair<string, YtFileMatch?>> matches, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var m in matches)
            {
                if (_items.FirstOrDefault(i => i.Id == m.Key) is { } item) item.Match = m.Value;
            }

            return Task.FromResult(matches.Count);
        }
    }

    public Task<YtImport> StartAsync(string channelId, string importId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _import!.Status = "importing";
            return Task.FromResult(_import);
        }
    }

    public Task<YtImportItem> RetryItemAsync(string channelId, string importId, string itemId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var item = _items.First(i => i.Id == itemId);
            item.State = "selected";
            item.Error = null;
            return Task.FromResult(item.Copy());
        }
    }

    public Task<YtImport> CancelAsync(string channelId, string importId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _import!.Status = "cancelled";
            var cancelled = _import;
            _import = null;
            return Task.FromResult(cancelled);
        }
    }

    public Task<byte[]> LinkBackCsvAsync(string channelId, string importId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var lines = new List<string> { "youtube_video_id,youtube_url,al_ummah_now_url,title" };
            foreach (var i in _items.Where(i => i.State == "ready" && i.VideoId != null))
                lines.Add(i.YtVideoId + ",https://www.youtube.com/watch?v=" + i.YtVideoId + ",https://alummahnow.link/v/" + i.VideoId + ",\"" + i.Title.Replace("\"", "\"\"") + "\"");
            return Task.FromResult(Encoding.UTF8.GetBytes(string.Join("\r\n", lines) + "\r\n"));
        }
    }

    // ------------------------------------------------------------------ IImportUploadApi

    public async Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default)
    {
        if (_scene == "youtube-terms") throw StudioApiException.FromServer("terms", 403, "terms_required");
        int n;
        lock (_gate) n = ++_uploads;
        // The second upload stays at Preparing, so the frame shows both
        if (n == 2) await Task.Delay(Timeout.Infinite, cancellationToken);
        return new ImportInitiated { VideoId = "demo-yt-up-" + itemId, TusSessionId = "demo-session-" + itemId };
    }

    /// <summary>Gone, but for the Upload page's file uploaded before (scene upload-already): finished.</summary>
    public Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ImportResume { Kind = videoId == UploadScenes.UploadedVideoId ? "completed" : "gone" });

    public Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default) =>
        Task.FromResult(ImportUploadClient.TusPath + "/demo-" + metadata["videoId"]);

    public Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default) => Task.FromResult(0L);

    /// <summary>The first chunk arrives (40%); the next one never answers, so the frame shows the upload under way.</summary>
    public async Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default)
    {
        if (offset > 0) await Task.Delay(Timeout.Infinite, cancellationToken);
        return offset + chunk.Length;
    }

    public Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

    // ------------------------------------------------------------------ Takeout files

    /// <summary>
    /// The scene's Takeout files in <paramref name="folder"/>: part 1 holds videos.csv, eight of the videos (one named
    /// only by its title) and one more file; part 2 is a broken download.
    /// </summary>
    public string[] WriteTakeout(string folder)
    {
        Directory.CreateDirectory(folder);
        var part1 = Path.Combine(folder, ZipName(1));
        var part2 = Path.Combine(folder, ZipName(2));
        File.Delete(part1);
        using (var zip = ZipFile.Open(part1, ZipArchiveMode.Create))
        {
            var csv = new StringBuilder("Video ID,Duration (ms),Video Title (Original),Channel ID\n");
            // Video 4's file has its Arabic title in an Arabic Takeout: no id row, matched by title (check it)
            for (var i = 0; i < 8; i++)
            {
                if (i == 3) continue;
                csv.Append(Videos[i].Id).Append(',').Append(Videos[i].Seconds * 1000).Append(",\"").Append(Videos[i].En).Append("\",UCdemoNoor\n");
            }

            Write(zip, "Takeout/YouTube and YouTube Music/video metadata/videos.csv", Encoding.UTF8.GetBytes(csv.ToString()));
            var bytes = new byte[FileSize];
            for (var i = 0; i < 8; i++) Write(zip, EntryOf(TakeoutName(i)), bytes);

            Write(zip, EntryOf("Ramadan night, extra.mp4"), bytes);
        }

        File.WriteAllBytes(part2, Encoding.ASCII.GetBytes("PK\u0003\u0004 not a whole zip"));
        return new[] { part1, part2 };
    }

    private static void Write(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        using var s = entry.Open();
        s.Write(content);
    }
}
#endif
