#if DEMO_HOOKS
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI screenshots of the upload form's parity with web Studio (§15), the same on Linux and Windows:
/// <c>upload-details</c> (a file's Arabic title, its description and a frame as its thumbnail), <c>upload-template</c> (a
/// template that asks for its values, typed in), <c>upload-template-applied</c> (its values in the form: Unlisted) and
/// <c>upload-options</c> (no template: the AI's category, Upload as Short, Save as draft, comments held).
/// The Tools importer's bulk features: <c>upload-sidecars</c> (a folder with captions, chapters, a thumbnail, metadata.csv
/// and a caption whose language the scan could not tell) and <c>upload-already</c> (one of its files uploaded before).
/// These two stage their own folder. The transcription step: <c>upload-transcribe</c> (the batch transcribed on this
/// computer, with the server's translation) and <c>upload-transcribing</c> (uploaded, and being transcribed).
/// </summary>
public static class UploadScenes
{
    public const string Details = "upload-details";
    public const string Template = "upload-template";
    public const string TemplateApplied = "upload-template-applied";
    public const string Options = "upload-options";
    public const string Sidecars = "upload-sidecars";
    public const string Already = "upload-already";
    public const string Transcribe = "upload-transcribe";
    public const string Transcribing = "upload-transcribing";

    /// <summary>The scene has the page's "Transcribe on this computer" and the server's translation on.</summary>
    public static bool TranscribesOnDevice(string? scene) => scene is Transcribe or Transcribing;

    /// <summary>The demo video the file of <see cref="Already"/> became.</summary>
    public const string UploadedVideoId = "demo-uploaded-before";

    /// <summary>The template that asks for a surah and its ayat.</summary>
    public const string QuranTemplate = "tpl-2";

    public const string ArabicTitle = "حديث الأسبوع: الرفق في دقيقة";
    public const string EnglishDescription = "A one-minute reminder on gentleness, from this week's hadith.";

    public static bool Is(string scene) => scene is Details or Template or TemplateApplied or Options or Sidecars or Already or Transcribe or Transcribing;

    /// <summary>The scene stages its own files (no AUN_STAGE_DIR).</summary>
    public static bool StagesItsOwn(string scene) => scene is Sidecars or Already;

    private const string ArabicSrt =
        "1\n00:00:01,000 --> 00:00:04,000\nبسم الله الرحمن الرحيم، الحمد لله رب العالمين\n\n" +
        "2\n00:00:04,500 --> 00:00:09,000\nنتكلم اليوم عن الصبر عند البلاء، وهو من أعظم العبادات\n";

    private const string EnglishVtt =
        "WEBVTT\n\n00:00:01.000 --> 00:00:04.000\nIn the name of Allah, the Most Merciful.\n\n" +
        "00:00:04.500 --> 00:00:09.000\nToday we are going to talk about patience, and why it is one of the greatest acts of worship.\n";

    private const string FrenchSrt =
        "1\n00:00:01,000 --> 00:00:05,000\nAujourd'hui nous allons parler de la prière de la nuit et de ses mérites.\n";

    /// <summary>
    /// A folder as the Tools importer reads one, in the frame's language: three lessons, a metadata.csv with a row for two
    /// of them (one names a playlist the channel doesn't have), Arabic and English captions and chapters beside the first,
    /// a caption in neither language beside the second, and a thumbnail and its own JSON beside the third.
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

    /// <summary>A video of the queue is being transcribed (well under way) or its transcript was sent.</summary>
    private static bool Transcribed(UploadsViewModel vm) => vm.Items.Any(i => vm.TranscribeStatusOf(i.Id) is
        { Stage: TranscribeStage.Transcribing, Percent: >= 30 } or { Stage: TranscribeStage.Sent or TranscribeStage.Kept });

    /// <summary>The frame shows what the scene is of.</summary>
    public static bool Ok(UploadsViewModel vm, string scene) => scene switch
    {
        Details => vm.Staged.FirstOrDefault() is { Thumbnail: { Kind: ThumbnailKind.Frame, Position: 25 } },
        Template => vm.TemplateId == QuranTemplate && vm.TemplateInputs.Count == 2,
        TemplateApplied => vm.TemplateId == QuranTemplate && vm.TemplateInputs.Count == 0 && vm.Defaults.Visibility == UploadVisibility.Unlisted
            && vm.Staged.All(p => p.TitleAr.Length > 0),
        Transcribe => vm.TranscribeOnDevice && vm.TranscribeModel != null && vm.TranslateCaptions && vm.Staged.Count > 0,
        Transcribing => Transcribed(vm),
        Sidecars => vm.Staged.Count == 3 && vm.Staged.Any(p => p.Sidecars is { Captions.Count: 2, HasChapters: true })
            && vm.Staged.Any(p => vm.UnknownCaptionsOf(p.FilePath).Count == 1) && vm.Staged.Any(p => p.Issues.Count > 0) && vm.AlreadyUploadedCount == 0,
        Already => vm.Staged.Count == 3 && vm.AlreadyUploadedCount == 1 && vm.ToUploadCount == 2 && vm.CanStart,
        Options => vm.TemplateId == null && vm.CategoryAiApplied && vm.Defaults.Visibility == UploadVisibility.Draft && vm.Defaults.Format == UploadFormat.Short
            && vm.Defaults.Comments == UploadComments.Held,
        _ => true,
    };
}
#endif
