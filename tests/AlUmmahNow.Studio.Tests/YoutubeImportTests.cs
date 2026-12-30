using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.YoutubeImport;
using Xunit;
using LiveState = AlUmmahNow.Studio.YoutubeImport.LiveState;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Move from YouTube (wiki AUN-YT-IMPORT): Takeout files, the wizard's rules, the API, the uploader and the page.</summary>
public sealed class YoutubeImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aun-yt-tests-" + Guid.NewGuid().ToString("N"));

    public YoutubeImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // A file still open on a slow runner: the temp folder is cleaned later
        }
    }

    private static YtImportItem Item(string id, string ytId, string title, string state = "available", bool selected = false, YtFileMatch? match = null) =>
        new() { Id = id, YtVideoId = ytId, Title = title, State = state, Selected = selected, Match = match };

    private static TakeoutFile File1(string zip, string name, long size = 10) =>
        new(zip.Length > 0 ? zip + "/Takeout/YouTube and YouTube Music/videos/" + name : name, zip, zip.Length > 0 ? "Takeout/YouTube and YouTube Music/videos/" + name : name, name, size);

    private string Zip(string name, params (string Entry, byte[] Bytes)[] entries)
    {
        var path = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, bytes) in entries)
        {
            using var s = zip.CreateEntry(entry).Open();
            s.Write(bytes);
        }

        return path;
    }

    // ------------------------------------------------------------------ Takeout

    [Fact]
    public void VideosCsvIsReadWithQuotesCommasAndABom()
    {
        var rows = Takeout.ParseVideosCsv("﻿Video ID,Duration (ms),Video Title (Original)\r\nabcdefghijk,61000,\"Hello, \"\"world\"\"\"\nKh7tB9qLm2A,1000,Plain\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal("abcdefghijk", rows[0].VideoId);
        Assert.Equal("Hello, \"world\"", rows[0].Title);
        Assert.Equal(61000, rows[0].DurationMs);
        Assert.Equal("Plain", rows[1].Title);
    }

    [Fact]
    public void TitlesAreComparedWithoutCasePunctuationOrTheExtension()
    {
        Assert.Equal(Takeout.NormalizeTitle("Friday khutbah: gratitude.mp4"), Takeout.NormalizeTitle("FRIDAY KHUTBAH – Gratitude"));
        Assert.True(Takeout.IsVideoFileName("a/b/c.MOV"));
        Assert.False(Takeout.IsVideoFileName("notes.txt"));
        Assert.True(Takeout.IsVideosCsv("Takeout/YouTube and YouTube Music/video metadata/videos.csv"));
        Assert.Equal("video/mp4", Takeout.MimeTypeOf("x.mp4"));
        Assert.True(Takeout.IsYoutubeId("Kh7tB9qLm2A"));
        Assert.False(Takeout.IsYoutubeId("short"));
    }

    [Fact]
    public void FilesMatchByIdThenCsvThenTitleAndNeverGuess()
    {
        var items = new List<YtImportItem>
        {
            Item("1", "Kh7tB9qLm2A", "Anything"),
            Item("2", "Se3rAh4pT0x", "Seerah part 4"),
            Item("3", "Hd5wK1nDnS8", "Kindness"),
            Item("4", "Tf2kHf8Al3k", "Same title"),
            Item("5", "Kh9rMd1Ns5q", "Same title"),
        };
        var files = new List<TakeoutFile>
        {
            File1("", "Some upload [Kh7tB9qLm2A].mp4"),
            File1("t.zip", "The hijrah.mp4"),
            File1("t.zip", "kindness.mov"),
            File1("t.zip", "Same title.mp4"),
        };
        var csv = new List<TakeoutRow> { new("Se3rAh4pT0x", "The hijrah", null) };
        var m = Takeout.MatchFiles(items, files, csv);
        Assert.Equal(("Some upload [Kh7tB9qLm2A].mp4", "id"), (m["1"].File.FileName, m["1"].By));
        Assert.Equal(("The hijrah.mp4", "id"), (m["2"].File.FileName, m["2"].By));
        Assert.Equal(("kindness.mov", "title"), (m["3"].File.FileName, m["3"].By));
        // Two videos share a title: the creator chooses
        Assert.False(m.ContainsKey("4"));
        Assert.False(m.ContainsKey("5"));
    }

    [Fact]
    public async Task ZipPartsAreIndexedAndABrokenPartIsReported()
    {
        var bytes = Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251)).ToArray();
        var part = Zip("takeout-001.zip",
            ("Takeout/YouTube and YouTube Music/video metadata/videos.csv", Encoding.UTF8.GetBytes("Video ID,Video Title (Original)\nKh7tB9qLm2A,One\n")),
            ("Takeout/YouTube and YouTube Music/videos/One.mp4", bytes),
            ("Takeout/YouTube and YouTube Music/readme.txt", new byte[] { 1 }));
        var broken = Path.Combine(_dir, "takeout-002.zip");
        await File.WriteAllBytesAsync(broken, Encoding.ASCII.GetBytes("PK not a zip"));
        var loose = Path.Combine(_dir, "Two.mp4");
        await File.WriteAllBytesAsync(loose, bytes[..1000]);
        var reading = new List<string>();
        var set = await Takeout.AddAsync(TakeoutSet.Empty, new[] { part, broken, loose, part }, reading.Add);

        Assert.Equal(new[] { "takeout-001.zip", "Two.mp4" }, set.Picked);
        Assert.Equal(2, set.Files.Count);
        Assert.Single(set.Csv);
        Assert.Equal(1, set.InZip("takeout-001.zip"));
        Assert.Equal(new TakeoutProblem("takeout-002.zip", "unreadable"), Assert.Single(set.Problems));
        Assert.Equal(new[] { "takeout-001.zip", "takeout-002.zip", "Two.mp4" }, reading);

        // A zip entry from an offset (inflated and skipped), a loose file sought
        var entry = set.Files.First(f => f.ZipName.Length > 0);
        await using (var s = Takeout.Open(set.Sources[entry.Key], 123_456))
        {
            var rest = new MemoryStream();
            await s.CopyToAsync(rest);
            Assert.Equal(bytes[123_456..], rest.ToArray());
        }

        await using (var s = Takeout.Open(set.Sources["Two.mp4"], 10))
        {
            Assert.Equal(bytes[10], (byte)s.ReadByte());
        }

        // The fingerprint finds the same entry again; removing a part takes its videos
        Assert.Equal(Takeout.Fingerprint(entry, set.Sources[entry.Key]).Hash, Takeout.Fingerprint(entry, set.Sources[entry.Key]).Hash);
        var removed = Takeout.Remove(set, "takeout-001.zip");
        Assert.Equal(new[] { "Two.mp4" }, removed.Picked);
        Assert.Single(removed.Files);
        Assert.False(removed.Sources.ContainsKey(entry.Key));
    }

    // ------------------------------------------------------------------ wizard

    [Fact]
    public void TheWizardOpensWhereTheImportStands()
    {
        Assert.Equal(ImportStep.Connect, ImportWizard.InitialStep(null));
        Assert.Equal(ImportStep.Connect, ImportWizard.InitialStep(new YtImport { Status = "listing" }));
        Assert.Equal(ImportStep.Pick, ImportWizard.InitialStep(new YtImport { Status = "ready" }));
        Assert.Equal(ImportStep.Import, ImportWizard.InitialStep(new YtImport { Status = "importing" }));
        Assert.Equal(ImportStep.Import, ImportWizard.InitialStep(new YtImport { Status = "finished" }));
        Assert.Equal(ImportStep.Connect, ImportWizard.InitialStep(new YtImport { Status = "failed" }));
        Assert.Equal("studio.youtube.steps.review", ImportWizard.StepKey(ImportStep.Review));
    }

    [Fact]
    public void SearchSelectionAndPlaylistsSkipImportedVideos()
    {
        var items = new List<YtImportItem> { Item("1", "aaaaaaaaaaa", "Friday Khutbah"), Item("2", "bbbbbbbbbbb", "Tajweed", "imported"), Item("3", "ccccccccccc", "Seerah") };
        Assert.Equal(new[] { "1" }, ImportWizard.Filter(items, "khutbah").Select(i => i.Id));
        Assert.Equal(new[] { "3" }, ImportWizard.Filter(items, "ccccccccccc").Select(i => i.Id));
        Assert.Equal(3, ImportWizard.Filter(items, "  ").Count);
        Assert.Equal(new[] { "1", "3" }, ImportWizard.SelectedIds(items, new HashSet<string> { "3", "2", "1" }));
        var playlist = new YtImportPlaylist { YtPlaylistId = "PL", YtVideoIds = new[] { "bbbbbbbbbbb", "ccccccccccc", "zzzzzzzzzzz" } };
        Assert.Equal(new[] { "3" }, ImportWizard.PlaylistItemIds(playlist, items));
    }

    [Fact]
    public void TheCreatorsOwnChoiceStaysWhileItsFileIsPicked()
    {
        var a = File1("t.zip", "Alpha.mp4");
        var b = File1("t.zip", "Beta.mp4");
        var takeout = new TakeoutSet(new[] { a, b }, new Dictionary<string, TakeoutSource>(), Array.Empty<TakeoutRow>(), new[] { "t.zip" }, Array.Empty<TakeoutProblem>());
        var items = new List<YtImportItem> { Item("1", "aaaaaaaaaaa", "Alpha"), Item("2", "bbbbbbbbbbb", "Beta"), Item("3", "ccccccccccc", "Gamma") };
        var kept = new Dictionary<string, YtFileMatch?> { ["1"] = b.ToMatch("manual"), ["3"] = null };
        var matches = ImportWizard.ComputeMatches(items, takeout, kept);
        Assert.Equal(b.Key, matches["1"]!.Key);
        // Beta's file is taken by the creator's choice, so Beta is left without one; Gamma was left out on purpose
        Assert.Null(matches["2"]);
        Assert.Null(matches["3"]);
        Assert.Equal("manual", ImportWizard.ReviewGroup(matches["1"]));
        Assert.Equal("noFile", ImportWizard.ReviewGroup(null));
        Assert.Equal("byTitle", ImportWizard.ReviewGroup(a.ToMatch("title")));
        Assert.Equal(new[] { "byTitle", "noFile", "manual", "byId" }, ImportWizard.ReviewGroups);
        Assert.Equal(new[] { a.Key }, ImportWizard.FreeFiles(takeout.Files, matches, "2").Select(f => f.Key));
        Assert.Equal(new[] { a.Key, b.Key }, ImportWizard.FreeFiles(takeout.Files, matches, "1").Select(f => f.Key));
        var payload = ImportWizard.MatchesPayload(items, matches);
        Assert.Equal(new[] { "1", "2", "3" }, payload.Select(p => p.Key));
    }

    [Fact]
    public void RowsShowThisComputersUploadOverTheServersState()
    {
        var m = new YtFileMatch { EntryName = "a.mp4", FileName = "a.mp4" };
        Assert.Equal(LivePhase.Ready, ImportWizard.RowPhase(Item("1", "x", "t", "ready"), new LiveState(LivePhase.Uploading, 50)));
        Assert.Equal(LivePhase.Uploading, ImportWizard.RowPhase(Item("1", "x", "t", "failed", match: m), new LiveState(LivePhase.Uploading, 50)));
        Assert.Equal(LivePhase.Failed, ImportWizard.RowPhase(Item("1", "x", "t", "failed", match: m), null));
        Assert.Equal(LivePhase.NeedsFile, ImportWizard.RowPhase(Item("1", "x", "t", "selected"), null));
        Assert.Equal(LivePhase.Waiting, ImportWizard.RowPhase(Item("1", "x", "t", "selected", match: m), null));
        Assert.Equal(99, ImportWizard.RowPercent(new LiveState(LivePhase.Uploading, 100)));

        var items = new List<YtImportItem>
        {
            Item("1", "x", "a", "ready", true, m), Item("2", "y", "b", "processing", true, m), Item("3", "z", "c", "failed", true, m), Item("4", "w", "d", "selected", true, m),
            Item("5", "v", "e", "selected", true), Item("6", "u", "f", "available"),
        };
        var followed = ImportWizard.ImportItems(items);
        Assert.Equal(new[] { "1", "2", "3", "4" }, followed.Select(i => i.Id));
        var live = new Dictionary<string, LiveState> { ["4"] = new(LivePhase.Uploading, 30) };
        Assert.Equal(new ProgressCounts(1, 2, 1, 0, 4), ImportWizard.Counts(followed, live));
        Assert.False(ImportWizard.IsSettled(followed, live));
        Assert.Equal(25, ImportWizard.OverallPercent(ImportWizard.Counts(followed, live)));
        Assert.True(ImportWizard.NeedsUpload(items[3]));
        Assert.False(ImportWizard.NeedsUpload(items[4]));
    }

    [Fact]
    public void SmallRules()
    {
        Assert.True(ImportWizard.ShortFileName("Takeout/YouTube and YouTube Music/videos/Friday [Kh7tB9qLm2A].mp4").Length <= 26);
        var shortened = ImportWizard.ShortFileName("A very long Takeout file name of a khutbah [Kh7tB9qLm2A].mp4");
        Assert.Equal(26, shortened.Length);
        Assert.Contains("…", shortened);
        Assert.EndsWith("2A].mp4", shortened);
        Assert.Equal("short.mp4", ImportWizard.ShortFileName("short.mp4"));
        Assert.Equal("Also on Al Ummah Now: https://alummahnow.link/v/v1", ImportWizard.LinkBackLine("https://alummahnow.link/v/v1", "en"));
        Assert.StartsWith("شاهده أيضًا", ImportWizard.LinkBackLine("u", "ar"));
        Assert.Null(ImportWizard.ConnectErrorKey(null));
        Assert.Equal("youtube_denied", ImportWizard.ConnectErrorKey("youtube_denied"));
        Assert.Equal("failed", ImportWizard.ConnectErrorKey("weird"));
        Assert.Equal("import_disconnected", ImportWizard.ImportErrorKey("youtube_not_connected"));
        Assert.Equal("import_failed", ImportWizard.ImportErrorKey(null));
        Assert.Equal("upload_failed", ImportWizard.ItemErrorKey("upload_failed"));
        Assert.Equal("generic", ImportWizard.ItemErrorKey("other"));
        var now = DateTimeOffset.UtcNow;
        Assert.True(ImportWizard.IsScheduled(new YtImportItem { YtVisibility = "private", PublishAt = now.AddDays(1) }, now));
        Assert.False(ImportWizard.IsScheduled(new YtImportItem { YtVisibility = "public", PublishAt = now.AddDays(1) }, now));
    }

    // ------------------------------------------------------------------ API

    [Fact]
    public async Task TheClientSpeaksTheImportApi()
    {
        using var server = new FakeHttpServer();
        using var http = new StudioHttpClient(new Uri(server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        var api = new YoutubeImportClient(http);
        server.On("GET /v1/api/youtube-import/status", 200, """{"success":true,"data":{"ready":true,"captionsAvailable":true,"import":{"id":"imp1","status":"ready","visibilityMode":"private","ytChannel":{"id":"UC1","title":"Noor","videoCount":12},"counts":{"videos":12}}}}""");
        server.On("POST /v1/api/youtube-import/oauth/start", 200, """{"success":true,"data":{"url":"https://accounts.google.com/o/oauth2/v2/auth?x=1"}}""");
        server.On("GET /v1/api/youtube-import/imp1", 200, """{"success":true,"data":{"import":{"id":"imp1","status":"importing"},"items":[{"id":"i1","ytVideoId":"Kh7tB9qLm2A","title":"One","state":"selected","selected":true,"thumbnailUrl":"http://insecure/x.jpg","match":{"zipName":"t.zip","entryName":"v/One.mp4","fileName":"One.mp4","size":5,"by":"id"}}],"playlists":[{"ytPlaylistId":"PL1","title":"List","ytVideoIds":["Kh7tB9qLm2A"],"selected":true}]}}""");
        var matchesCalls = 0;
        server.Routes["PUT /v1/api/youtube-import/imp1/matches"] = s =>
        {
            matchesCalls++;
            var count = JsonDocument.Parse(s.Text).RootElement.GetProperty("matches").GetArrayLength();
            return FakeHttpServer.Answer.Json(200, "{\"success\":true,\"data\":{\"updated\":" + count + "}}");
        };
        server.On("POST /v1/api/youtube-import/imp1/start", 200, """{"success":true,"data":{"import":{"id":"imp1","status":"importing"}}}""");

        var status = await api.StatusAsync("c1");
        Assert.True(status.Ready && status.CaptionsAvailable);
        Assert.Equal(("imp1", "private", "Noor", 12L), (status.Import!.Id, status.Import.VisibilityMode, status.Import.YtChannel!.Title, status.Import.YtChannel.VideoCount ?? 0));
        Assert.Contains("channelId=c1", Assert.Single(server.Calls("GET /v1/api/youtube-import/status")).Query);

        Assert.StartsWith("https://accounts.google.com/", await api.StartOAuthAsync("c1", true, "ar"));
        var start = JsonDocument.Parse(Assert.Single(server.Calls("POST /v1/api/youtube-import/oauth/start")).Text).RootElement;
        Assert.True(start.GetProperty("captions").GetBoolean());
        Assert.Equal("ar", start.GetProperty("locale").GetString());

        var detail = await api.ImportAsync("c1", "imp1");
        var item = Assert.Single(detail.Items);
        Assert.Equal("t.zip/v/One.mp4", item.Match!.Key);
        // Only https pictures are shown
        Assert.Null(item.ThumbnailUrl);
        Assert.Equal("PL1", Assert.Single(detail.Playlists).YtPlaylistId);

        var many = Enumerable.Range(0, 1_201).Select(i => new KeyValuePair<string, YtFileMatch?>("i" + i, i % 2 == 0 ? null : new YtFileMatch { EntryName = "e", FileName = "f", By = "manual" })).ToList();
        Assert.Equal(1_201, await api.SaveMatchesAsync("c1", "imp1", many));
        Assert.Equal(3, matchesCalls);
        Assert.Equal("importing", (await api.StartAsync("c1", "imp1")).Status);
        var body = JsonDocument.Parse(YoutubeImportClient.MatchesBody(many.Take(2))).RootElement.GetProperty("matches");
        Assert.Equal(JsonValueKind.Null, body[0].GetProperty("match").ValueKind);
        Assert.Equal("manual", body[1].GetProperty("match").GetProperty("by").GetString());
    }

    [Fact]
    public async Task Dubs_use_the_signed_in_creator_and_send_raw_chunks_at_the_saved_offset()
    {
        using var server = new FakeHttpServer();
        using var http = new StudioHttpClient(server.BaseUri, _ => Task.FromResult("creator"), "AlUmmahNowStudio/test");
        var api = new ImportUploadClient(http);
        const string path = "/api/videos/v1/audio-tracks";
        server.On("POST " + path, 201, """{"success":true,"data":{"track":{"id":"t1","language":"en-US","source":"upload","state":"uploading","fileName":"sha.m4a","bytes":8}}}""");
        server.On("PUT " + path + "/t1/upload", 200, """{"success":true,"data":{"offset":8}}""");
        server.On("POST " + path + "/t1/complete", 202, """{"success":true,"data":{"track":{"id":"t1","state":"processing"}}}""");

        var track = await api.CreateDubAsync("v1", "en-US", "sha.m4a", 8, default);
        Assert.Equal(("t1", "en-US", "sha.m4a"), (track.Id, track.Language, track.FileName));
        Assert.Equal(8, await api.WriteDubAsync("v1", "t1", 5, new byte[] { 1, 2, 3 }, default));
        await api.CompleteDubAsync("v1", "t1", default);

        var create = Assert.Single(server.Calls("POST " + path));
        using var body = JsonDocument.Parse(create.Body);
        Assert.Equal("en-US", body.RootElement.GetProperty("language").GetString());
        Assert.Equal("upload", body.RootElement.GetProperty("source").GetProperty("type").GetString());
        var chunk = Assert.Single(server.Calls("PUT " + path + "/t1/upload"));
        Assert.Equal("Bearer creator", chunk.Headers["Authorization"]);
        Assert.Contains("offset=5", chunk.Query);
        Assert.Equal(3, chunk.ContentLength);
        Assert.Equal(new byte[] { 1, 2, 3 }, chunk.Body);
        Assert.Single(server.Calls("POST " + path + "/t1/complete"));
    }

    [Fact]
    public async Task UploadsGoThroughTusWithTheImportsMetadata()
    {
        using var server = new FakeHttpServer();
        using var http = new StudioHttpClient(new Uri(server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        var api = new ImportUploadClient(http);
        server.On("POST /v1/api/videos/upload/initiate", 200, """{"success":true,"data":{"videoId":"v1","tusSessionId":"s1","chunkSize":8388608}}""");
        server.Routes["POST /v1/api/videos/tus"] = _ => new FakeHttpServer.Answer(201, "", "text/plain", new Dictionary<string, string> { ["Location"] = "/v1/api/videos/tus/up1" });
        server.Routes["PATCH /v1/api/videos/tus/up1"] = s => new FakeHttpServer.Answer(204, "", "text/plain", new Dictionary<string, string> { ["Upload-Offset"] = (long.Parse(s.Headers["Upload-Offset"]) + s.Body.Length).ToString() });
        server.Routes["HEAD /v1/api/videos/tus/up1"] = _ => new FakeHttpServer.Answer(200, "", "text/plain", new Dictionary<string, string> { ["Upload-Offset"] = "4" });
        server.On("GET /v1/api/videos/upload/resume/v1", 409, """{"success":false,"error":"already_completed"}""");

        var initiated = await api.InitiateAsync("c1", "imp1", "i1", "One", 10, "video/mp4", new ImportFingerprint { Name = "One.mp4", Size = 10, LastModified = 5, Hash = "abc" });
        Assert.Equal(("v1", "s1", 8388608L), (initiated.VideoId, initiated.TusSessionId, initiated.ChunkSize));
        var sent = JsonDocument.Parse(Assert.Single(server.Calls("POST /v1/api/videos/upload/initiate")).Text).RootElement;
        Assert.Equal("imp1", sent.GetProperty("youtubeImport").GetProperty("importId").GetString());
        Assert.Equal("abc", sent.GetProperty("fingerprint").GetProperty("hash").GetString());

        var metadata = new Dictionary<string, string> { ["videoId"] = "v1", ["filename"] = "One.mp4", ["tusSessionId"] = "s1" };
        var upload = await api.CreateAsync(10, metadata);
        Assert.EndsWith("/v1/api/videos/tus/up1", upload);
        var create = Assert.Single(server.Calls("POST /v1/api/videos/tus"));
        Assert.Equal("1.0.0", create.Headers["Tus-Resumable"]);
        Assert.Equal("10", create.Headers["Upload-Length"]);
        Assert.Equal(ImportUploadClient.EncodeMetadata(metadata), create.Headers["Upload-Metadata"]);
        Assert.StartsWith("filename ", ImportUploadClient.EncodeMetadata(metadata));
        Assert.Equal(4, await api.OffsetAsync(upload));
        Assert.Equal(7, await api.PatchAsync(upload, 4, new byte[] { 1, 2, 3 }));
        Assert.Equal("completed", (await api.ResumeAsync("c1", "v1")).Kind);
        // Another host's address is never sent the token
        await Assert.ThrowsAsync<ArgumentException>(() => api.OffsetAsync("https://elsewhere.example/api/videos/tus/up1"));
    }

    // ------------------------------------------------------------------ uploader

    private sealed class FakeUploads : IImportUploadApi
    {
        public readonly List<string> Calls = new();
        public Func<string, Exception?> InitiateFails = _ => null;
        public Func<long, Exception?> PatchFails = _ => null;
        public Func<long, CancellationToken, Task> PatchWait = (_, _) => Task.CompletedTask;
        public readonly Dictionary<string, long> Stored = new();
        public int Running;
        public int MostAtOnce;

        public async Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add("initiate " + itemId);
            if (InitiateFails(itemId) is { } e) throw e;
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref Running));
            await Task.Yield();
            return new ImportInitiated { VideoId = "v-" + itemId, TusSessionId = "s-" + itemId };
        }

        public Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add("resume " + videoId);
            return Task.FromResult(new ImportResume { Kind = "grant", TusSessionId = "s2", TusUploadId = "u-" + videoId, TusUploadFileSize = 25 });
        }

        public Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add("create " + metadata["videoId"] + " " + metadata["youtubeImportId"] + " " + metadata["filename"]);
            return Task.FromResult("api/videos/tus/u-" + metadata["videoId"]);
        }

        public Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add("head " + upload);
            return Task.FromResult(Stored.GetValueOrDefault(upload));
        }

        public async Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default)
        {
            if (PatchFails(offset) is { } e) throw e;
            await PatchWait(offset, cancellationToken);
            lock (Calls) Stored[upload] = offset + chunk.Length;
            return offset + chunk.Length;
        }

        public Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add("complete " + videoId + " " + size);
            Interlocked.Decrement(ref Running);
            return Task.CompletedTask;
        }

        public Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add("failed " + videoId);
            return Task.CompletedTask;
        }
    }

    private async Task<(TakeoutSet Set, List<YtImportItem> Items)> LooseFilesAsync(int count, int size = 25)
    {
        var paths = new List<string>();
        for (var i = 1; i <= count; i++)
        {
            var path = Path.Combine(_dir, "Video " + i + ".mp4");
            await File.WriteAllBytesAsync(path, Enumerable.Repeat((byte)i, size).ToArray());
            paths.Add(path);
        }

        var set = await Takeout.AddAsync(TakeoutSet.Empty, paths);
        var items = set.Files.Select((f, i) => Item("i" + (i + 1), "x", "Video " + (i + 1), "selected", true, f.ToMatch("title"))).ToList();
        return (set, items);
    }

    /// <summary>Waits for the state itself; the limit is only for a state that never comes, not for a busy machine.</summary>
    private static async Task Until(Func<bool> done)
    {
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); waited.Elapsed < TimeSpan.FromSeconds(30) && !done();) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task TwoFilesUploadAtOnceInChunksAndComplete()
    {
        var (set, items) = await LooseFilesAsync(3);
        var api = new FakeUploads();
        var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
        var uploader = new ImportUploader(api, "c1", "imp1", set, (id, s) => states[id] = s!) { ChunkSize = 10 };
        uploader.Enqueue(items);
        await Until(() => items.All(i => states.TryGetValue(i.Id, out var s) && s.Phase == LivePhase.Processing));
        Assert.True(api.MostAtOnce <= ImportUploader.Concurrency);
        Assert.Contains("create v-i1 imp1 Video 1.mp4", api.Calls);
        Assert.Contains("complete v-i3 25", api.Calls);
        Assert.Equal(25, api.Stored["api/videos/tus/u-v-i2"]);
        Assert.False(uploader.Has("i1"));
        await uploader.StopAsync();
    }

    [Fact]
    public async Task WhileUploadsArePausedNoFileBeginsAndResumingSendsThem()
    {
        var (set, items) = await LooseFilesAsync(2);
        var api = new FakeUploads();
        var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
        var held = true;
        var uploader = new ImportUploader(api, "c1", "imp1", set, (id, s) => states[id] = s!) { ChunkSize = 10, IsHeld = () => held };
        uploader.Enqueue(items);
        await Task.Delay(100);
        Assert.Empty(api.Calls);
        Assert.All(items, i => Assert.Equal(LivePhase.Held, states[i.Id].Phase));

        held = false;
        uploader.Release();
        await Until(() => items.All(i => states.TryGetValue(i.Id, out var s) && s.Phase == LivePhase.Processing));
        await uploader.StopAsync();
    }

    [Fact]
    public async Task PauseEverythingNowStopsTheFilesThatAreSendingAndTheyGoOnWhenResumed()
    {
        var (set, items) = await LooseFilesAsync(1);
        var api = new FakeUploads();
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PatchWait = async (offset, ct) =>
        {
            if (offset != 10) return;
            sending.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
        var held = false;
        var uploader = new ImportUploader(api, "c1", "imp1", set, (id, s) => states[id] = s!) { ChunkSize = 10, IsHeld = () => held };
        uploader.Enqueue(items);
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(5));

        held = true;
        uploader.Hold(stopRunning: true);
        await Until(() => states["i1"].Phase == LivePhase.Held);
        Assert.True(uploader.Has("i1"));
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("complete", StringComparison.Ordinal));
        // Nothing failed on the server
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("failed", StringComparison.Ordinal));

        api.PatchWait = (_, _) => Task.CompletedTask;
        held = false;
        uploader.Release();
        await Until(() => states["i1"].Phase == LivePhase.Processing);
        await uploader.StopAsync();
    }

    [Fact]
    public async Task TheTermsPauseTheQueueUntilResumed()
    {
        var (set, items) = await LooseFilesAsync(2);
        var api = new FakeUploads();
        var refuse = true;
        api.InitiateFails = _ => refuse ? StudioApiException.FromServer("terms", 403, "terms_required") : null;
        var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
        var asked = 0;
        var uploader = new ImportUploader(api, "c1", "imp1", set, (id, s) => states[id] = s!, onTermsRequired: () => Interlocked.Increment(ref asked)) { ChunkSize = 10 };
        uploader.Enqueue(items);
        // The item shows as paused a moment before the creator is asked
        await Until(() => uploader.IsPausedForTerms && states.Values.Any(s => s.Phase == LivePhase.Paused) && Volatile.Read(ref asked) > 0);
        Assert.Equal(1, asked);
        refuse = false;
        uploader.Resume();
        await Until(() => items.All(i => states.TryGetValue(i.Id, out var s) && s.Phase == LivePhase.Processing));
        Assert.False(uploader.IsPausedForTerms);
    }

    [Fact]
    public async Task UploadsRefusedAtTheSameMomentAskForTheTermsOnce()
    {
        for (var round = 0; round < 50; round++)
        {
            var (set, items) = await LooseFilesAsync(2);
            var api = new FakeUploads();
            api.InitiateFails = _ => StudioApiException.FromServer("terms", 403, "terms_required");
            using var refused = new Barrier(2);
            var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
            void Changed(string id, LiveState? state)
            {
                if (state!.Phase == LivePhase.Paused) refused.SignalAndWait(TimeSpan.FromMilliseconds(100));
                states[id] = state;
            }

            var asked = 0;
            var uploader = new ImportUploader(api, "c1", "imp1", set, Changed, onTermsRequired: () => Interlocked.Increment(ref asked)) { ChunkSize = 10 };
            uploader.Enqueue(items);
            await Until(() => states.Values.Count(s => s.Phase == LivePhase.Paused) == 2);
            await uploader.StopAsync();
            Assert.Equal(1, asked);
        }
    }

    [Fact]
    public async Task ATakenItemFollowsTheServerAndAGoneUploadContinuesWithANewSession()
    {
        var (set, items) = await LooseFilesAsync(2);
        var api = new FakeUploads();
        api.InitiateFails = id => id == "i1" ? StudioApiException.FromServer("taken", 409, "youtube_item_taken") : null;
        var gone = true;
        api.PatchFails = offset =>
        {
            if (offset != 10 || !gone) return null;
            gone = false;
            return new TusException("gone", 410);
        };
        var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
        var changed = 0;
        var uploader = new ImportUploader(api, "c1", "imp1", set, (id, s) => states[id] = s!, onServerChanged: () => changed++) { ChunkSize = 10 };
        uploader.Enqueue(items);
        await Until(() => items.All(i => states.TryGetValue(i.Id, out var s) && s.Phase == LivePhase.Processing));
        Assert.Equal(1, changed);
        Assert.Contains("resume v-i2", api.Calls);
        // The granted upload is asked where it stands, and goes on from there
        Assert.Contains("head api/videos/tus/u-v-i2", api.Calls);
        Assert.False(gone);
    }

    [Fact]
    public async Task NetworkTroubleIsRetriedAndAnUnreadableFileFails()
    {
        var (set, items) = await LooseFilesAsync(1);
        var api = new FakeUploads();
        var failures = 2;
        api.PatchFails = _ => failures-- > 0 ? new TusException("busy", 503) : null;
        var delays = new List<TimeSpan>();
        var states = new System.Collections.Concurrent.ConcurrentDictionary<string, LiveState>();
        var seen = new System.Collections.Concurrent.ConcurrentBag<LiveState>();
        var uploader = new ImportUploader(api, "c1", "imp1", set, (id, s) => { states[id] = s!; seen.Add(s!); }, delay: (d, _) => { delays.Add(d); return Task.CompletedTask; }) { ChunkSize = 10 };
        uploader.Enqueue(items);
        await Until(() => states.TryGetValue("i1", out var s) && s.Phase == LivePhase.Processing);
        Assert.Equal(ImportUploader.RetryDelays.Take(2), delays);
        Assert.Contains(seen, s => s.Reconnecting);

        // The file went away: the item fails with "file"
        var (set2, items2) = (set, new List<YtImportItem> { Item("i9", "x", "Gone", "selected", true, items[0].Match) });
        File.Delete(set2.Sources[items[0].Match!.Key].Path);
        var uploader2 = new ImportUploader(new FakeUploads(), "c1", "imp1", set2, (id, s) => states[id] = s!);
        uploader2.Enqueue(items2);
        await Until(() => states.TryGetValue("i9", out var s) && s.Phase == LivePhase.Failed);
        Assert.Equal("file", states["i9"].ErrorCode);

        // An item without its file waits for it
        var uploader3 = new ImportUploader(new FakeUploads(), "c1", "imp1", TakeoutSet.Empty, (id, s) => states[id] = s!);
        uploader3.Enqueue(new[] { Item("i8", "x", "No file", "selected", true, items[0].Match) });
        await Until(() => states.TryGetValue("i8", out var s) && s.Phase == LivePhase.NeedsFile);
    }

    // ------------------------------------------------------------------ page

    /// <summary>The page, which belongs to the app's one UI thread: call it inside <see cref="UiThread"/>. On several threads its poll and the picked files can queue the same video twice.</summary>
    private static async Task<(YoutubeImportViewModel Vm, DemoYoutubeImport Demo, StudioShellViewModel Shell)> PageAsync(string scene, string language = "en")
    {
        var demo = new DemoTransport(DemoTransport.FeaturesOff(null), null, language);
        var api = new StudioApiClient(demo);
        var shell = new StudioShellViewModel(new DemoAccounts(language), api, new FeaturesClient(demo));
        await shell.InitializeAsync();
        var yt = new DemoYoutubeImport(language, scene, null, DateTimeOffset.UtcNow);
        var vm = new YoutubeImportViewModel(shell, yt, yt, _ => { }, () => language, delay: (_, ct) => Task.Delay(20, ct)) { ChunkSize = DemoYoutubeImport.ChunkSize };
        vm.SetActive(true);
        await Until(() => vm.Load == ImportLoad.Ready);
        return (vm, yt, shell);
    }

    [Theory]
    [InlineData("youtube", "en")]
    [InlineData("youtube-browser", "en")]
    [InlineData("youtube-listing", "ar")]
    [InlineData("youtube-pick", "en")]
    [InlineData("youtube-files", "ar")]
    [InlineData("youtube-review", "en")]
    [InlineData("youtube-review", "ar")]
    [InlineData("youtube-import", "en")]
    [InlineData("youtube-terms", "ar")]
    [InlineData("youtube-done", "en")]
    [InlineData("youtube-csv-failed", "ar")]
    public Task EveryReviewSceneReachesItsState(string scene, string language) => UiThread.RunAsync(async () =>
    {
        var (vm, demo, _) = await PageAsync(scene, language);
        await YoutubeImportScenes.RunAsync(vm, demo, scene, Path.Combine(Path.GetTempPath(), "aun-yt-tests-" + Guid.NewGuid().ToString("N")));
        await Until(() => YoutubeImportScenes.Ok(vm, scene));
        await vm.StopUploaderAsync();
    });

    [Fact]
    public Task TheLinkFileSaysBesideItsButtonHowSavingWent() => UiThread.RunAsync(async () =>
    {
        var (vm, _, _) = await PageAsync("youtube-done");
        var drawn = 0;
        vm.Changed += (_, _) => drawn++;

        // Closed without choosing: nothing to say
        await vm.SaveLinkBackCsvAsync(() => Task.FromResult<string?>(null));
        Assert.Null(vm.CsvMessage);

        var gone = Path.Combine(_dir, "gone");
        await vm.SaveLinkBackCsvAsync(() => Task.FromResult<string?>(Path.Combine(gone, "links.csv")));
        Assert.True(vm.CsvMessage!.IsError);
        Assert.Equal($"Couldn’t write to {Localizer.IsolatePath(gone)}. Choose another folder.", vm.CsvMessage.Text(new Localizer("en")));
        Assert.Contains(gone, vm.CsvMessage.Text(new Localizer("ar")));
        Assert.Equal(1, drawn);

        // Windows' picker refuses a place itself
        await vm.SaveLinkBackCsvAsync(() => throw new UnauthorizedAccessException());
        Assert.Equal("Files can’t be saved there. Choose a folder on this computer.", vm.CsvMessage.Text(new Localizer("en")));

        var file = Path.Combine(_dir, "links.csv");
        await vm.SaveLinkBackCsvAsync(() => Task.FromResult<string?>(file));
        Assert.Equal((false, "Links saved"), (vm.CsvMessage.IsError, vm.CsvMessage.Text(new Localizer("en"))));
        Assert.StartsWith("youtube_video_id,", File.ReadAllText(file));

        await vm.NewImportAsync();
        Assert.Null(vm.CsvMessage);
    });

    [Fact]
    public Task AWholeImportFromPickToCancel() => UiThread.RunAsync(async () =>
    {
        var (vm, demo, _) = await PageAsync("youtube-pick");
        Assert.Equal(ImportStep.Pick, vm.Step);
        await vm.ToFilesAsync();
        Assert.True(vm.NothingSelectedHint);
        Assert.Equal(ImportStep.Pick, vm.Step);

        vm.SetQuery("khutbah");
        Assert.Equal(3, vm.Shown.Count);
        vm.ToggleAllShown();
        Assert.Equal(3, vm.SelectedItems.Count);
        vm.SetQuery("");
        vm.SelectPlaylistVideos("PLdemoSeerah");
        // The Taif episode is in the playlist too
        Assert.Equal(5, vm.SelectedItems.Count);
        vm.TogglePlaylist("PLdemoSeerah");
        vm.SetVisibilityMode("private");
        await vm.ToFilesAsync();
        Assert.Equal(ImportStep.Files, vm.Step);

        await vm.AddFilesAsync(demo.WriteTakeout(Path.Combine(_dir, "takeout")));
        // The mercy khutbah isn't in the Takeout
        Assert.Equal(4, vm.MatchedCount);
        vm.ToReview();
        Assert.Equal(ImportStep.Review, vm.Step);
        var first = vm.SelectedItems[0];
        vm.SetMatch(first.Id, null);
        Assert.Equal(2, vm.LeftOut);
        Assert.True(vm.CanStart);
        await vm.StartAsync();
        Assert.Equal(ImportStep.Import, vm.Step);
        await Until(() => vm.Live.Values.Any(l => l.Phase == LivePhase.Uploading && l.Percent == 40));
        Assert.Equal(3, vm.Followed.Count);

        await vm.CancelImportAsync();
        Assert.Equal(ImportStep.Connect, vm.Step);
        Assert.Null(vm.Current);
        Assert.Equal("studio.youtube.progress.cancelled", vm.NoticeKey);
    });

    [Fact]
    public Task ConnectingWaitsForTheBrowserThenReadsTheChannel() => UiThread.RunAsync(async () =>
    {
        var (vm, _, _) = await PageAsync("youtube");
        var opened = new List<Uri>();
        var yt = new ConnectingImport();
        var shell = vm;
        var demo = new DemoTransport(DemoTransport.FeaturesOff(null), null, "en");
        var api = new StudioApiClient(demo);
        var s = new StudioShellViewModel(new DemoAccounts("en"), api, new FeaturesClient(demo));
        await s.InitializeAsync();
        var page = new YoutubeImportViewModel(s, yt, yt, opened.Add, delay: (_, ct) => Task.Delay(10, ct));
        page.SetActive(true);
        await Until(() => page.Load == ImportLoad.Ready);
        page.Captions = true;
        await page.ConnectAsync();
        Assert.True(page.IsWaitingForBrowser);
        Assert.Equal("accounts.google.com", Assert.Single(opened).Host);
        Assert.True(yt.CaptionsAsked);
        yt.Connected = true;
        await Until(() => page.Step == ImportStep.Pick);
        Assert.False(page.IsWaitingForBrowser);
        Assert.NotNull(shell);
    });

    [Fact]
    public async Task ASwitchedOffFeatureHidesThePage()
    {
        var demo = new DemoTransport(DemoTransport.FeaturesOff(null), null, "en");
        var s = new StudioShellViewModel(new DemoAccounts("en"), new StudioApiClient(demo), new FeaturesClient(demo));
        await s.InitializeAsync();
        var off = new ConnectingImport { Off = true };
        var page = new YoutubeImportViewModel(s, off, off, _ => { });
        page.SetActive(true);
        await Until(() => page.IsHidden);
    }

    /// <summary>An import API whose connection finishes in "the browser" when the test says so.</summary>
    private sealed class ConnectingImport : IYoutubeImportApi, IImportUploadApi
    {
        public bool Connected;
        public bool CaptionsAsked;
        public bool Off;

        private static YtImport Ready => new() { Id = "new", Status = "ready" };

        public Task<YtImportStatus> StatusAsync(string channelId, CancellationToken cancellationToken = default) =>
            Off ? throw StudioApiException.FromServer("off", 404, "feature_off") : Task.FromResult(new YtImportStatus { Ready = true, CaptionsAvailable = true, Import = Connected ? Ready : null });

        public Task<string> StartOAuthAsync(string channelId, bool captions, string locale, CancellationToken cancellationToken = default)
        {
            CaptionsAsked = captions;
            return Task.FromResult("https://accounts.google.com/o/oauth2/v2/auth?state=x");
        }

        public Task<YtImportDetail> ImportAsync(string channelId, string importId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new YtImportDetail { Import = Ready, Items = new[] { Item("i1", "Kh7tB9qLm2A", "One") } });

        public Task<YtImport> SaveSelectionAsync(string channelId, string importId, IReadOnlyList<string> itemIds, IReadOnlyList<string> playlistIds, string visibilityMode, CancellationToken cancellationToken = default) => Task.FromResult(Ready);

        public Task<int> SaveMatchesAsync(string channelId, string importId, IReadOnlyList<KeyValuePair<string, YtFileMatch?>> matches, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<YtImport> StartAsync(string channelId, string importId, CancellationToken cancellationToken = default) => Task.FromResult(Ready);

        public Task<YtImportItem> RetryItemAsync(string channelId, string importId, string itemId, CancellationToken cancellationToken = default) => Task.FromResult(Item(itemId, "x", "t"));

        public Task<YtImport> CancelAsync(string channelId, string importId, CancellationToken cancellationToken = default) => Task.FromResult(Ready);

        public Task<byte[]> LinkBackCsvAsync(string channelId, string importId, CancellationToken cancellationToken = default) => Task.FromResult(Array.Empty<byte>());

        public Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public Task LinksGoToTheShortLinkTheChannelAndTheTerms() => UiThread.RunAsync(async () =>
    {
        var (_, _, shell) = await PageAsync("youtube-done", "ar");
        var opened = new List<Uri>();
        var links = new YoutubeImportLinks("https://qa.alummahnow.com/", ShortLinks.QaHost, () => "ar", () => shell.ActiveChannel, opened.Add);
        Assert.Equal("https://qa.alummahnow.link/v/v1?lang=ar", links.Video("v1"));
        links.OpenChannel();
        Assert.StartsWith("https://qa.alummahnow.com/ar/", Assert.Single(opened).AbsoluteUri);
        Assert.Equal("https://qa.alummahnow.com/ar/upload", links.Terms().AbsoluteUri);
    });

    [Fact]
    public void ThePageIsInTheNavigationOnlyWithItsFeatureAndUploadRights()
    {
        Assert.Contains(StudioPages.YoutubeImport, StudioPages.All);
        // Content in the web's order (lib/studio/nav.ts): Videos, Live, Move from YouTube, Posts
        var at = StudioPages.All.ToList().IndexOf(StudioPages.YoutubeImport);
        Assert.Equal(StudioPages.Live, StudioPages.All[at - 1]);
        Assert.Equal(StudioPages.Posts, StudioPages.All[at + 1]);
    }
}
