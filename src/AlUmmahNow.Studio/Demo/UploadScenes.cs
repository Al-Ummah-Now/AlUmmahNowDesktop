#if DEMO_HOOKS
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI screenshots of the upload form's parity with web Studio (§15), the same on Linux and Windows:
/// <c>upload-details</c> (a file's Arabic title, its description and a frame as its thumbnail), <c>upload-template</c> (a
/// template that asks for its values, typed in), <c>upload-template-applied</c> (its values in the form: Unlisted) and
/// <c>upload-options</c> (no template: the AI's category, Upload as Short, Save as draft, comments held) and
/// <c>upload-tags</c> (the tags for all the files, one long and one too long, in the form's narrow column).
/// The Tools importer's bulk features: <c>upload-sidecars</c> (a folder with captions, chapters, a thumbnail, metadata.csv
/// and a caption whose language the scan could not tell) and <c>upload-already</c> (one of its files uploaded before).
/// These two stage their own folder. The transcription step: <c>upload-transcribe</c> (the batch transcribed on this
/// computer, with the server's translation) and <c>upload-transcribing</c> (uploaded, and being transcribed).
/// "Pause new uploads": <c>upload-queue-running</c> (three files sending, three queued, the first one's pre-encode
/// running and the others' waiting for a turn; the controls read Pause new uploads and Pause everything now),
/// <c>upload-paused-new</c> (the same queue after Pause new uploads: the three queued and the two pre-encodes wait for
/// Resume uploads, and the note says what still runs and will finish) and <c>upload-paused-all</c> (after Pause
/// everything now: the uploads stopped where they were, and the pre-encode stopped to begin again).
/// Slow and broken internet, the rows of the approved design: <c>upload-line-good</c>, <c>upload-line-slow</c>,
/// <c>upload-line-offline</c>, <c>upload-line-needs-you</c> (each reason a person has to act),
/// <c>upload-line-stopped</c> (the last two of them, for a low window) and <c>upload-line-ends</c>
/// (going on after a break, paused, uploaded, and uploaded after its publish time had passed) and
/// <c>upload-line-processed</c> (what became of uploaded videos: ready, still being processed, not processed, deleted).
/// </summary>
public static class UploadScenes
{
    public const string Details = "upload-details";
    public const string Template = "upload-template";
    public const string TemplateApplied = "upload-template-applied";
    public const string Options = "upload-options";
    public const string Tags = "upload-tags";
    public const string Sidecars = "upload-sidecars";
    public const string Already = "upload-already";
    public const string Transcribe = "upload-transcribe";
    public const string Transcribing = "upload-transcribing";
    public const string DubsProgress = "upload-dubs-progress";
    public const string DubsFailure = "upload-dubs-failure";
    public const string DubsNotes = "upload-dubs-notes";
    public const string DubsExisting = "upload-dubs-existing";
    public const string PausedNew = "upload-paused-new";
    public const string QueueRunning = "upload-queue-running";
    public const string PausedAll = "upload-paused-all";
    public const string LineGood = "upload-line-good";
    public const string LineSlow = "upload-line-slow";
    public const string LineOffline = "upload-line-offline";
    public const string LineNeedsYou = "upload-line-needs-you";
    public const string LineStopped = "upload-line-stopped";
    public const string LineEnds = "upload-line-ends";
    public const string LineProcessed = "upload-line-processed";

    /// <summary>The scenes of the queue alone, from its title.</summary>
    public static bool IsQueue(string? scene) => scene is PausedNew or PausedAll or QueueRunning || IsLine(scene);

    private static bool IsLine(string? scene) => scene is LineGood or LineSlow or LineOffline or LineNeedsYou or LineStopped or LineEnds or LineProcessed;

    /// <summary>The scene has the page's "Transcribe on this computer" and the server's translation on.</summary>
    public static bool TranscribesOnDevice(string? scene) => scene is Transcribe or Transcribing;

    /// <summary>The demo video the file of <see cref="Already"/> became.</summary>
    public const string UploadedVideoId = "demo-uploaded-before";

    /// <summary>The template that asks for a surah and its ayat.</summary>
    public const string QuranTemplate = "tpl-2";

    public const string ArabicTitle = "حديث الأسبوع: الرفق في دقيقة";
    public const string EnglishDescription = "A one-minute reminder on gentleness, from this week's hadith.";

    public static bool Is(string scene) => IsDubs(scene) || IsQueue(scene) || scene is Details or Template or TemplateApplied or Options or Tags or Sidecars or Already or Transcribe or Transcribing;

    private static bool IsDubs(string scene) => scene is DubsProgress or DubsFailure or DubsNotes or DubsExisting;

    /// <summary>The scene stages its own files (no AUN_STAGE_DIR).</summary>
    public static bool StagesItsOwn(string scene) => IsDubs(scene) || IsQueue(scene) || scene is Sidecars or Already;

    private const string ArabicSrt =
        "1\n00:00:01,000 --> 00:00:04,000\nبسم الله الرحمن الرحيم، الحمد لله رب العالمين\n\n" +
        "2\n00:00:04,500 --> 00:00:09,000\nنتكلم اليوم عن الصبر عند البلاء، وهو من أعظم العبادات\n";

    private const string EnglishVtt =
        "WEBVTT\n\n00:00:01.000 --> 00:00:04.000\nIn the name of Allah, the Most Merciful.\n\n" +
        "00:00:04.500 --> 00:00:09.000\nToday we are going to talk about patience, and why it is one of the greatest acts of worship.\n";

    private const string FrenchSrt =
        "1\n00:00:01,000 --> 00:00:05,000\nAujourd'hui nous allons parler de la prière de la nuit et de ses mérites.\n";

    /// <summary>
    /// A folder as the Tools importer reads one, in the frame's language: three videos, a metadata.csv with a row for two
    /// of them (one names a playlist the channel doesn't have), Arabic and English captions and chapters beside the first,
    /// a caption in neither language and yt-dlp's files with an Arabic title beside the second, and a thumbnail and its own JSON beside the third.
    /// </summary>
    public static IReadOnlyList<string> SidecarFolder(string language)
    {
        var ar = language == "ar";
        var dir = Path.Combine(Path.GetTempPath(), "aun-demo-sidecars-" + language);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        string[] names = ar
            ? new[] { "الصبر عند البلاء", "قيام الليل", "أسئلة وأجوبة" }
            : new[] { "Patience in hardship", "The night prayer", "Questions and answers" };
        var videos = names.Select(n => Path.Combine(dir, n + ".mp4")).ToArray();
        for (var i = 0; i < videos.Length; i++)
        {
            using var file = File.Create(videos[i]);
            file.SetLength(1_500_000L * (i + 2));
        }

        void Write(string name, string text) => File.WriteAllText(Path.Combine(dir, name), text, new System.Text.UTF8Encoding(false));
        Write("metadata.csv", "file,title,title_ar,tags,category,playlist\n"
            + $"{names[0]}.mp4,Patience in hardship,الصبر عند البلاء,\"{(ar ? "الصبر, مواعظ" : "patience, reminders")}\",islamic_lectures,{(ar ? "تفسير القرآن" : "Quran tafsir")}\n"
            + $"{names[2]}.mp4,Questions and answers,أسئلة وأجوبة,{(ar ? "فقه" : "fiqh")},fiqh,{(ar ? "سلسلة قديمة" : "Old series")}\n");
        Write(names[0] + ".ar.srt", ArabicSrt);
        Write(names[0] + ".en.vtt", EnglishVtt);
        Write(names[0] + ".chapters.txt", ar ? "0:00 المقدمة\n2:30 معنى الصبر\n9:10 الخاتمة\n" : "0:00 Introduction\n2:30 What patience is\n9:10 Closing\n");
        Write(names[1] + ".srt", FrenchSrt);
        // yt-dlp's files: an Arabic title goes into the Arabic field, and the description is in its own file
        Write(names[1] + ".info.json", """{"title":"قيام الليل وفضله"}""");
        Write(names[1] + ".description", "كلمة قصيرة عن فضل قيام الليل.\n");
        Write(names[2] + ".json", """{"description":"Answers to the questions sent this week.","description_ar":"إجابات أسئلة هذا الأسبوع.","visibility":"unlisted"}""");
        // A 1280×720 JPEG's header: enough for the thumbnail's checks
        var jpeg = new byte[64];
        new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x02, 0xD0, 0x05, 0x00, 0x03 }.CopyTo(jpeg, 0);
        File.WriteAllBytes(Path.Combine(dir, names[2] + ".jpg"), jpeg);
        return videos;
    }

    /// <summary>What a person types for the Quran template, in the frame's language (Arabic digits in Arabic).</summary>
    public static IReadOnlyDictionary<string, string> Inputs(string language) => language == "ar"
        ? new Dictionary<string, string> { ["surah"] = "الكهف", ["ayah"] = "١–١٠" }
        : new Dictionary<string, string> { ["surah"] = "Al-Kahf", ["ayah"] = "1–10" };

    /// <summary>What the form does before the page fills in its own fields; waits for the templates and the AI.</summary>
    public static async Task RunAsync(UploadsViewModel vm, string scene, string language)
    {
        for (var i = 0; i < 50 && vm.Templates.Count == 0; i++) await Task.Delay(100);
        switch (scene)
        {
            case DubsProgress or DubsFailure or DubsNotes or DubsExisting:
                await RunDubsAsync(vm, scene, language);
                break;
            case LineGood or LineSlow or LineOffline or LineNeedsYou or LineStopped or LineEnds or LineProcessed:
                await RunLineAsync(vm, scene, language);
                break;
            case PausedNew or PausedAll or QueueRunning:
                await RunQueueAsync(vm, scene, language);
                break;
            case Transcribe or Transcribing:
            {
                // The page turned them on as it was made; the same here, should it come later
                vm.TranscribeOnDevice = true;
                vm.TranslateCaptions = true;
                if (scene == Transcribe) break;
                for (var i = 0; i < 50 && vm.Staged.Count == 0; i++) await Task.Delay(100);
                vm.Start();
                // The first video uploaded and its speech being turned into text
                for (var i = 0; i < 200 && !Transcribed(vm); i++)
                {
                    await Task.Delay(50);
                    vm.Tick();
                }

                break;
            }
            case Sidecars or Already:
            {
                // The playlists first, so the CSV's playlist is found by its name
                for (var i = 0; i < 50 && vm.Playlists.Count == 0; i++) await Task.Delay(100);
                vm.ClearStaged();
                // No title for all the files: beside the second one's Arabic title the English one is empty. Already keeps the template's
                if (scene == Sidecars) vm.SelectTemplate(null);
                var files = SidecarFolder(language);
                if (scene == Already) vm.DemoUploadedBefore(files[0], UploadedVideoId);
                vm.AddFiles(files);
                for (var i = 0; i < 100 && vm.IsChecking; i++)
                {
                    await Task.Delay(50);
                    vm.Tick();
                }

                break;
            }

            case Details:
                for (var i = 0; i < 50 && vm.Staged.Count == 0; i++) await Task.Delay(100);
                if (vm.Staged.FirstOrDefault() is { } first) await vm.PickFrameAsync(first.FilePath, 25);
                break;
            case Template:
                vm.SelectTemplate(QuranTemplate);
                break;
            case TemplateApplied:
                vm.SelectTemplate(QuranTemplate);
                vm.ApplyTemplate(Inputs(language));
                break;
            case Tags:
                vm.SelectTemplate(null);
                TagScenes.FillUpload(vm.TagField);
                // The other language's tags are asked for after a pause in the typing
                for (var i = 0; i < 100 && !TagScenes.UploadOk(vm.TagField); i++) await Task.Delay(100);
                break;
            case Options:
                vm.SelectTemplate(null);
                vm.Defaults.Format = UploadFormat.Short;
                vm.Defaults.Visibility = UploadVisibility.Draft;
                vm.Defaults.Comments = UploadComments.Held;
                vm.DefaultsVersion++;
                vm.ApplyDefaults();
                // The AI answers after the text settles and one poll
                for (var i = 0; i < 100 && !vm.CategoryAiApplied; i++) await Task.Delay(100);
                break;
        }
    }

    /// <summary>What the three sending files have sent in the frames: 48.2, 31 and 22.5 MB, the same in every language.</summary>
    private static readonly long[] SentInFrame = { 50_541_773, 32_505_856, 23_592_960 };

    /// <summary>
    /// Six files queued: the simulated queue sends three at once; they are pinned at fixed amounts once under way. With
    /// <paramref name="pause"/>, "Pause new uploads" then holds the other three.
    /// </summary>
    /// <summary>The pre-encode of the queue's frames: one at a time, and it stays at this point.</summary>
    private const double EncodingInFrame = 0.4;

    private static async Task RunQueueAsync(UploadsViewModel vm, string scene, string language)
    {
        vm.Watch(null);
        // Encoded on this computer, one at a time: the first one's encode runs, the others wait for a turn
        if (vm.PreEncoder is { } pre)
        {
            DemoRenditionPackaging.StallAt = EncodingInFrame;
            vm.PreEncode = true;
            pre.MaxRunning = 1;
        }

        await StageAsync(vm, "paused-" + language, language == "ar"
            ? new[] { "خطبة الجمعة كاملة", "السيرة، الجزء الرابع", "أسئلة المجتمع وأجوبتها", "تذكير رمضان، اليوم الأول", "تذكير رمضان، اليوم الثاني", "يوم مفتوح في المسجد" }
            : new[] { "Friday khutbah, full", "Seerah, part four", "Community questions and answers", "Ramadan reminder, day one", "Ramadan reminder, day two", "Masjid open day" },
            new long[] { 184_000_000, 262_000_000, 321_000_000, 148_000_000, 96_000_000, 212_000_000 });
        vm.Start();
        for (var i = 0; i < 200 && vm.Items.Count(row => row is { Phase: UploadPhase.Uploading, SentBytes: > 0 }) < 3; i++)
        {
            await Task.Delay(50);
            vm.Tick();
        }

        var sending = vm.Items.Where(row => row.Phase == UploadPhase.Uploading).ToList();
        for (var i = 0; i < sending.Count && i < SentInFrame.Length; i++) vm.DemoQueue?.Pin(sending[i].Id, SentInFrame[i]);
        vm.Tick();
        for (var i = 0; i < 200 && !EncodeRuns(vm); i++)
        {
            await Task.Delay(50);
            vm.Tick();
        }

        if (scene == PausedNew) vm.PauseNewUploads();
        if (scene == PausedAll) vm.PauseEverythingNow();
        for (var i = 0; i < 100 && scene == PausedAll && vm.RunningEncodeCount > 0; i++) await Task.Delay(50);
        vm.Tick();
    }

    /// <summary>Files of these sizes, checked and ready to start, each with its own title in the frame's language.</summary>
    private static async Task StageAsync(UploadsViewModel vm, string folder, IReadOnlyList<string> titles, IReadOnlyList<long> sizes)
    {
        vm.ClearStaged();
        var dir = Path.Combine(Path.GetTempPath(), "aun-demo-" + folder);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var files = new List<string>();
        for (var i = 0; i < titles.Count; i++)
        {
            // A title may have signs a file name can't
            var path = Path.Combine(dir, $"{i + 1}.mp4");
            using (var file = File.Create(path)) file.SetLength(sizes[i]);
            files.Add(path);
        }

        vm.AddFiles(files);
        for (var i = 0; i < 100 && vm.IsChecking; i++)
        {
            await Task.Delay(20);
            vm.Tick();
        }

        for (var i = 0; i < titles.Count; i++) vm.RenameStaged(files[i], titles[i]);
    }

    /// <summary>One row of the slow-internet frames.</summary>
    private sealed record LineRow(string Title, UploadPhase Phase, int Percent, Action<UploadSnapshot>? More = null)
    {
        public UploadSnapshot On(UploadSnapshot u)
        {
            var row = new UploadSnapshot(u.Id, u.FilePath, u.Title, Phase, u.TotalBytes * Percent / 100, u.TotalBytes, "sim-" + u.Id[..8], null);
            More?.Invoke(row);
            return row;
        }
    }

    private static string TimePassed(bool ar) => ar ? "قيام الليل" : "The night prayer";

    private static IReadOnlyList<LineRow> LineRows(string scene, bool ar)
    {
        var patience = ar ? "خطبة الجمعة: الصبر" : "Friday khutbah: patience";
        var tafsir = ar ? "تفسير سورة الكهف، الجزء الثاني" : "Tafsir of Surah Al-Kahf, part 2";
        var ramadan = ar ? "تذكيرات رمضان" : "Ramadan reminders";
        var recording = ar
            ? "كلمة_عن_حقوق_الجار_التسجيل_الكامل_النسخة_النهائية_للنشر_على_القناة"
            : "VID_20261227_193015_Talk_on_the_rights_of_neighbours_full_recording_final";
        var turn = new LineRow(tafsir, UploadPhase.Queued, 8);
        var last = new LineRow(recording, UploadPhase.Queued, 0);
        var now = AlUmmahNow.App.Demo.DemoClock.Now;
        var deleted = new LineRow(ramadan, UploadPhase.Failed, 0, u => u.Stop = UploadStop.Deleted);
        var terms = new LineRow(recording, UploadPhase.Failed, 0, u => u.Stop = UploadStop.Terms);
        return scene switch
        {
            LineStopped => new[] { deleted, terms },
            LineGood => new[]
            {
                new LineRow(patience, UploadPhase.Uploading, 42, u => u.SecondsLeft = 240),
                new LineRow(tafsir, UploadPhase.Uploading, 18, u => u.SecondsLeft = 720),
                new LineRow(recording, UploadPhase.Uploading, 3),
            },
            LineSlow => new[]
            {
                new LineRow(patience, UploadPhase.Uploading, 42, u => { u.SecondsLeft = 10_800; u.IsSlow = true; }),
                turn,
                last,
            },
            LineOffline => new[] { new LineRow(patience, UploadPhase.Waiting, 42, u => u.Waiting = UploadWaiting.Internet), turn, last },
            LineEnds => new[]
            {
                new LineRow(patience, UploadPhase.Uploading, 42),
                new LineRow(tafsir, UploadPhase.Paused, 68),
                new LineRow(ramadan, UploadPhase.Done, 100),
                new LineRow(TimePassed(ar), UploadPhase.Done, 100),
            },
            LineProcessed => new[] { patience, tafsir, recording, ramadan }.Select(title => new LineRow(title, UploadPhase.Done, 100)).ToArray(),
            _ => new[]
            {
                new LineRow(tafsir, UploadPhase.Waiting, 68, u => u.Waiting = UploadWaiting.SignIn),
                new LineRow(patience, UploadPhase.Paused, 42, u => u.FinishBy = now.Date.AddDays(1)),
                new LineRow(ar ? "قيام الليل" : "The night prayer", UploadPhase.Failed, 0, u => u.Stop = UploadStop.FileGone),
                new LineRow(ar ? "السيرة: الهجرة" : "Seerah: the Hijrah", UploadPhase.Waiting, 0, u => { u.Waiting = UploadWaiting.Later; u.RetryAt = now.AddHours(5); }),
                deleted,
                terms,
            },
        };
    }

    private static async Task RunLineAsync(UploadsViewModel vm, string scene, string language)
    {
        vm.Watch(null);
        var rows = LineRows(scene, language == "ar");
        await StageAsync(vm, scene + "-" + language, rows.Select(r => r.Title).ToList(), rows.Select(_ => 200_000_000L).ToList());
        vm.Start();
        for (var i = 0; i < 200 && vm.Items.Count < rows.Count; i++)
        {
            await Task.Delay(20);
            vm.Tick();
        }

        void Pin(LineRow row)
        {
            if (vm.Items.FirstOrDefault(u => u.Title == row.Title) is { } u) vm.DemoQueue?.Pin(u.Id, row.On);
        }

        // "Continuing from": it was offline at the same place
        if (scene == LineEnds)
        {
            Pin(rows[0] with { Phase = UploadPhase.Waiting });
            vm.Tick();
        }

        foreach (var row in rows) Pin(row);
        if (scene == LineEnds && vm.Items.FirstOrDefault(u => u.Title == TimePassed(language == "ar")) is { } passed) vm.DemoPublishPassed(passed.Id);
        if (scene == LineProcessed)
        {
            // The second one is still being processed
            foreach (var (row, outcome) in new[] { (rows[0], UploadOutcome.Ready), (rows[2], UploadOutcome.Failed), (rows[3], UploadOutcome.Deleted) })
            {
                if (vm.Items.FirstOrDefault(u => u.Title == row.Title) is { } u) vm.DemoOutcome(u.Id, outcome);
            }
        }

        vm.Tick();
    }

    private static bool LineOk(UploadsViewModel vm, string scene)
    {
        var rows = LineRows(scene, vm.Items.Any(u => u.Title.Contains('ا', StringComparison.Ordinal)));
        return vm.Items.Count == rows.Count && rows.All(r => vm.Items.Any(u => u.Title == r.Title && u.Phase == r.Phase && u.SentBytes == u.TotalBytes * r.Percent / 100));
    }

    /// <summary>The first file's pre-encode runs and shows its progress; the other two wait for a turn.</summary>
    private static bool EncodeRuns(UploadsViewModel vm) =>
        vm.PreEncoder is not { } pre || (vm.RunningEncodeCount == 1
            && vm.Items.Any(row => pre.StatusOf(row.Id) is { IsRunning: true, Waiting: false, Stage: LocalRenditionStage.Encoding })
            && vm.Items.Count(row => pre.StatusOf(row.Id) is { Waiting: true }) == 2);

    /// <summary>Pre-encodes that wait for Resume uploads.</summary>
    private static int HeldEncodes(UploadsViewModel vm) => vm.PreEncoder is not { } pre ? 0 : vm.Items.Count(row => pre.StatusOf(row.Id) is { Held: true });

    private static async Task RunDubsAsync(UploadsViewModel vm, string scene, string language)
    {
        vm.ClearStaged();
        var ar = language == "ar";
        if (scene == DubsProgress)
        {
            vm.Watch(null);
            vm.DemoDubUpload("dub-wait", ar ? "لقطات من الحي" : "Around the neighborhood", UploadPhase.Uploading,
                new DubPart { Language = "en-US", State = "waiting" });
            vm.DemoDubUpload("extract", ar ? "جولة في المسجد" : "Mosque tour", UploadPhase.Done,
                new DubPart { Language = "pt-BR", State = "extracting" });
            vm.DemoDubUpload("upload", ar ? "زيارة إلى المعرض" : "A visit to the exhibition", UploadPhase.Done,
                new DubPart { Language = "zh-Hans", State = "uploading", UploadPercent = 62 });
            vm.DemoDubUpload("dub-done", ar ? "حديث الأسبوع" : "This week's reflection", UploadPhase.Done,
                new DubPart { Language = "ar-EG", State = "done" });
            return;
        }

        var folder = Directory.CreateTempSubdirectory("aun-demo-dubs-");
        string Fixture(string name, string text = "demo")
        {
            var path = Path.Combine(folder.FullName, name);
            File.WriteAllText(path, text);
            return path;
        }

        var title = ar ? "جولة في المسجد" : "Mosque tour";
        var video = Fixture(title + ".mp4");
        Fixture(title + ".en-US.m4a");

        if (scene == DubsNotes)
        {
            var orphan = Fixture((ar ? "ذكريات من الحي" : "Neighborhood memories") + ".en-US.mp4");
            Fixture(title + ".json", """{"language":"ar"}""");
            Fixture(title + ".ar.m4a");
            Fixture(title + ".en-US.wav");
            Fixture(title + ".pt-BR.m4a");
            vm.AddFiles(new[] { video, orphan });
            vm.RenameStaged(video, title);
            vm.RenameStaged(orphan, ar ? "ذكريات من الحي" : "Neighborhood memories");
            vm.ApplyDefaults();
            return;
        }

        vm.Watch(null);
        vm.DemoUploadedBefore(video, UploadedVideoId);
        vm.DubUpload = new ReviewDubApi(scene == DubsFailure);
        vm.AddFiles(new[] { video });
        for (var i = 0; i < 100 && vm.IsChecking; i++)
        {
            await Task.Delay(20);
            vm.Tick();
        }
        vm.RenameStaged(video, title);
        vm.Start();
        for (var i = 0; i < 100 && !DubReviewReady(vm, scene); i++)
        {
            vm.Tick();
            foreach (var row in vm.Items)
                foreach (var dub in vm.DubsFor(row.Id).Where(dub => dub.State == "processing"))
                    dub.NotBefore = null;
            await Task.Delay(20);
        }
    }

    private static bool DubReviewReady(UploadsViewModel vm, string scene) =>
        vm.Items.Any(row => vm.IsExistingDubRow(row.Id) &&
            vm.DubsFor(row.Id).Any(dub => scene == DubsFailure ? dub is { CanRetry: true, Problem: "unsupportedLanguage", Attempts: 1 } : dub.State == "done"));

    private sealed class ReviewDubApi(bool refuse) : IDubUploadApi
    {
        private AudioTrackInfo? _track;
        private readonly AudioTrackInfo _original = new() { Id = "orig", Kind = "original", Language = "ar", State = "ready", Source = "original" };

        public Task<AudioTracksView> ListDubsAsync(string videoId, CancellationToken ct) => Task.FromResult(
            new AudioTracksView { Ready = true, Tracks = _track == null ? new[] { _original } : new[] { _original, _track } });

        public Task<AudioTrackInfo> CreateDubAsync(string videoId, string language, string fileName, long size, CancellationToken ct)
        {
            // The old server refused en-US at request validation, before creating any track.
            if (refuse) throw StudioApiException.FromServer("Unsupported audio language", 400, "unsupported_language");
            _track = new AudioTrackInfo { Id = "dub-review", Kind = "dub", Language = language, State = "uploading",
                Source = "upload", FileName = fileName, Bytes = size };
            return Task.FromResult(_track);
        }

        public Task<long> WriteDubAsync(string videoId, string trackId, long offset, byte[] bytes, CancellationToken ct) =>
            Task.FromResult(offset + bytes.Length);
        public Task CompleteDubAsync(string videoId, string trackId, CancellationToken ct)
        {
            if (_track != null) _track.State = "ready";
            return Task.CompletedTask;
        }
        public Task RetryDubAsync(string videoId, string trackId, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>A video of the queue is being transcribed (well under way) or its transcript was sent.</summary>
    private static bool Transcribed(UploadsViewModel vm) => vm.Items.Any(i => vm.TranscribeStatusOf(i.Id) is
        { Stage: TranscribeStage.Transcribing, Percent: >= 30 } or { Stage: TranscribeStage.Sent or TranscribeStage.Kept });

    /// <summary>The frame shows what the scene is of.</summary>
    public static bool Ok(UploadsViewModel vm, string scene) => scene switch
    {
        DubsProgress => vm.Items.SelectMany(row => vm.DubsFor(row.Id)).Count() >= 4,
        DubsFailure or DubsExisting => DubReviewReady(vm, scene),
        QueueRunning => !vm.NewUploadsPaused && vm.Items.Count(row => row.Phase == UploadPhase.Queued) == 3
            && vm.Items.Count(row => row is { Phase: UploadPhase.Uploading } && SentInFrame.Contains(row.SentBytes)) == 3 && EncodeRuns(vm),
        PausedNew => vm.NewUploadsPaused && !vm.EverythingPaused && vm.HeldCount == 3 && vm.Items.Count(row => vm.IsHeld(row.Id) && row.Phase == UploadPhase.Paused) == 3
            && vm.Items.Count(row => row is { Phase: UploadPhase.Uploading } && SentInFrame.Contains(row.SentBytes)) == 3
            && (vm.PreEncoder == null || (vm.RunningEncodeCount == 1 && HeldEncodes(vm) == 2)),
        PausedAll => vm.EverythingPaused && vm.HeldCount == 6 && vm.Items.All(row => row.Phase == UploadPhase.Paused)
            && vm.Items.Count(row => SentInFrame.Contains(row.SentBytes)) == 3
            && (vm.PreEncoder == null || (vm.RunningEncodeCount == 0 && HeldEncodes(vm) == 3)),
        LineGood or LineSlow or LineOffline or LineNeedsYou or LineEnds or LineProcessed => LineOk(vm, scene),
        DubsNotes => Enum.GetValues<SidecarNoteCode>().Where(code => code is SidecarNoteCode.DubOriginalLanguage or SidecarNoteCode.DubWithoutVideo or SidecarNoteCode.DubDuplicate)
            .All(code => vm.Staged.Any(row => row.Sidecars?.Notes.Any(note => note.Code == code) == true)),
        Details => vm.Staged.FirstOrDefault() is { Thumbnail: { Kind: ThumbnailKind.Frame, Position: 25 } },
        Template => vm.TemplateId == QuranTemplate && vm.TemplateInputs.Count == 2,
        TemplateApplied => vm.TemplateId == QuranTemplate && vm.TemplateInputs.Count == 0 && vm.Defaults.Visibility == UploadVisibility.Unlisted
            && vm.Staged.All(p => p.TitleAr.Length > 0),
        Transcribe => vm.TranscribeOnDevice && vm.TranscribeModel != null && vm.TranslateCaptions && vm.Staged.Count > 0,
        Transcribing => Transcribed(vm),
        Sidecars => vm.Staged.Count == 3 && vm.Staged.Any(p => p.Sidecars is { Captions.Count: 2, HasChapters: true })
            && vm.Staged.Any(p => vm.UnknownCaptionsOf(p.FilePath).Count == 1) && vm.Staged.Any(p => p.Issues.Count > 0) && vm.AlreadyUploadedCount == 0,
        Already => vm.Staged.Count == 3 && vm.AlreadyUploadedCount == 1 && vm.ToUploadCount == 2 && vm.CanStart,
        Tags => TagScenes.UploadOk(vm.TagField),
        Options => vm.TemplateId == null && vm.CategoryAiApplied && vm.Defaults.Visibility == UploadVisibility.Draft && vm.Defaults.Format == UploadFormat.Short
            && vm.Defaults.Comments == UploadComments.Held,
        _ => true,
    };
}
#endif
