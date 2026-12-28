using System.Text;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The Tools importer's sidecars on the Upload page: files named after a video (captions, chapters, a thumbnail,
/// metadata.csv, name.json and yt-dlp's name.info.json) found as it is added.
/// </summary>
public sealed class SidecarScannerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private string Video(string name) => Write(name, "x");

    private VideoSidecars Scan(string video) => SidecarScanner.Scan(new[] { video })[video];

    [Theory]
    [InlineData("x.en-US.mp4", "en-US")]
    [InlineData("x.EN-us.mkv", "en-US")]
    [InlineData("x.pt_BR.m4a", "pt-BR")]
    [InlineData("x.ar.mp4", "ar")]
    [InlineData("x.part2.mp4", null)]
    [InlineData("x.final.mp4", null)]
    [InlineData("x.v2.mp4", null)]
    [InlineData("x.1080p.mp4", null)]
    public void Shared_dub_detection_vectors(string name, string? language)
    {
        var main = Video("x.mp4");
        var other = Video(name);
        var result = SidecarScanner.Scan(new[] { main, other });

        if (language == null)
        {
            Assert.Empty(result[main].Dubs);
            Assert.True(result.ContainsKey(other));
            return;
        }
        var dub = Assert.Single(result[main].Dubs);
        Assert.Equal(new DubSidecar(language, other), dub);
        Assert.False(result.ContainsKey(other));
    }

    [Fact]
    public void Dubs_use_the_longest_owner_and_leave_captions_on_it()
    {
        var shortName = Video("x.mp4");
        var longName = Video("x.final.mp4");
        var english = Video("x.final.en-US.mkv");
        Video("x.final.en-US.mp4");
        Video("x.final.ar.mp4");
        Write("x.final.json", """{"language":"ar"}""");
        Write("x.final.en-US.srt", CaptionLanguageTests.EnglishVtt);

        var result = SidecarScanner.Scan(new[] { shortName, longName, english });
        Assert.Empty(result[shortName].Dubs);
        var owner = result[longName];
        Assert.Equal(english, Assert.Single(owner.Dubs).Path);
        Assert.Equal("en-us", Assert.Single(owner.Captions).Language);
        Assert.Contains(owner.Notes, n => n.Code == SidecarNoteCode.DubDuplicate);
        Assert.Contains(owner.Notes, n => n.Code == SidecarNoteCode.DubOriginalLanguage);
    }

    [Fact]
    public void A_video_with_a_language_suffix_and_no_owner_stays_a_video()
    {
        var orphan = Video("x.en-US.mp4");
        var row = Scan(orphan);
        Assert.Empty(row.Dubs);
        Assert.Contains(row.Notes, n => n.Code == SidecarNoteCode.DubWithoutVideo);
    }

    [Fact]
    public void Empty_duplicate_does_not_shadow_a_regional_Arabic_vtt()
    {
        var talk = Video("talk.mp4");
        Write("talk.ar_EG.srt", "");
        Write("talk.ar_EG.vtt", "WEBVTT\n\n00:00.000 --> 00:01.000\nمرحبا بكم");
        var track = Assert.Single(Scan(talk).Captions);
        Assert.Equal("ar-eg", track.Language);
        Assert.EndsWith(".vtt", track.Path);
    }

    [Fact]
    public void Captions_chapters_and_a_thumbnail_named_after_the_video_are_its_own()
    {
        var talk = Video("talk.mp4");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        Write("talk.en.vtt", CaptionLanguageTests.EnglishVtt);
        Write("talk.chapters.txt", "0:00 Intro\n1:00 Fasting\n");
        File.WriteAllBytes(Path.Combine(_dir, "talk.jpg"), new byte[] { 0xFF, 0xD8, 0xFF });
        // Another video's files are not this one's
        Video("talk.part2.mp4");
        Write("talk.part2.ar.srt", CaptionLanguageTests.ArabicSrt);

        var found = Scan(talk);

        Assert.Equal(new[] { ("ar", "talk.ar.srt"), ("en", "talk.en.vtt") }, found.Captions.Select(c => (c.Language, Path.GetFileName(c.Path))).OrderBy(c => c.Language));
        Assert.All(found.Captions, c => Assert.False(c.Detected));
        Assert.Equal("talk.chapters.txt", Path.GetFileName(found.ChaptersPath));
        Assert.Equal("talk.jpg", Path.GetFileName(found.ThumbnailPath));
        Assert.Empty(found.Notes);
        Assert.False(found.IsEmpty);
    }

    [Theory]
    [InlineData("talk.thumb.jpg")]
    [InlineData("talk.cover.png")]
    [InlineData("talk.thumbnail.webp")]
    [InlineData(".thumbs/talk.jpg")]
    public void A_thumbnail_by_any_of_its_names_or_in_the_thumbs_folder(string name)
    {
        var talk = Video("talk.mp4");
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, name))!).FullName, Path.GetFileName(name)), new byte[] { 1 });

        Assert.Equal(Path.GetFileName(name), Path.GetFileName(Scan(talk).ThumbnailPath));
    }

    [Fact]
    public void A_thumbnail_beside_the_video_comes_before_the_thumbs_folder()
    {
        var talk = Video("talk.mp4");
        Directory.CreateDirectory(Path.Combine(_dir, ".thumbs"));
        File.WriteAllBytes(Path.Combine(_dir, ".thumbs", "talk.jpg"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(_dir, "talk.cover.jpg"), new byte[] { 1 });

        Assert.Equal(Path.Combine(_dir, "talk.cover.jpg"), Scan(talk).ThumbnailPath);
    }

    [Fact]
    public void A_caption_with_a_word_that_is_no_language_is_not_a_caption()
    {
        var talk = Video("talk.mp4");
        Write("talk.backup copy.srt", CaptionLanguageTests.ArabicSrt);

        var found = Scan(talk);

        Assert.Empty(found.Captions);
        Assert.Empty(found.UnknownCaptions);
    }

    [Fact]
    public void Metadata_comes_from_the_csv_then_info_json_then_the_videos_json()
    {
        var talk = Video("talk.mp4");
        Write("metadata.csv", "file,title,title_ar,tags,category,visibility,playlist,language\n" +
                              "talk.mp4,CSV title,عنوان,\"fiqh, fasting\",lectures,unlisted,Ramadan,ar\n");
        Write("talk.info.json", """{"title":"yt-dlp title","description":"From YouTube","chapters":[{"start_time":0,"title":"Start"},{"start_time":75,"title":"Main"}]}""");
        Write("talk.json", """{"title":"JSON title","visibility":"private"}""");

        var found = Scan(talk);

        var m = found.Metadata;
        Assert.Equal("JSON title", m.TitleEn);
        Assert.Equal("عنوان", m.TitleAr);
        Assert.Equal("From YouTube", m.DescriptionEn);
        Assert.Equal(new[] { "fiqh", "fasting" }, m.Tags);
        Assert.Equal("lectures", m.Category);
        Assert.Equal("private", m.Visibility);
        Assert.Equal("Ramadan", m.PlaylistId);
        Assert.Equal("ar", m.Language);
        Assert.Equal(new[] { "metadata.csv", "talk.info.json", "talk.json" }, found.MetadataFiles);
        Assert.True(found.HasMetadata);
        Assert.Equal("0:00 Start\n1:15 Main", found.InfoChapters?.ReplaceLineEndings("\n").Trim());
        Assert.True(found.HasChapters);
    }

    [Fact]
    public void The_only_csv_of_a_folder_is_its_metadata_and_a_row_matches_without_the_extension()
    {
        var talk = Video("talk.mp4");
        Write("lessons.csv", "File,Title\ntalk,From the CSV\n");

        Assert.Equal("From the CSV", Scan(talk).Metadata.TitleEn);
    }

    [Fact]
    public void An_unreadable_csv_or_json_is_noted_and_the_rest_still_used()
    {
        var talk = Video("talk.mp4");
        Write("metadata.csv", "title\nno file column\n");
        Write("talk.json", "{ not json");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);

        var found = Scan(talk);

        Assert.Contains(found.Notes, n => n.Code == SidecarNoteCode.CsvUnreadable && n.Detail.StartsWith("metadata.csv", StringComparison.Ordinal));
        Assert.Contains(found.Notes, n => n.Code == SidecarNoteCode.MetadataUnreadable && n.Detail.StartsWith("talk.json", StringComparison.Ordinal));
        Assert.Single(found.Captions);
    }

    [Fact]
    public void A_file_with_nothing_beside_it_has_no_sidecars()
    {
        var talk = Video("talk.mp4");
        var found = Scan(talk);
        Assert.True(found.IsEmpty);
        Assert.Equal("talk", found.Metadata.Title);
    }

    // Caption languages (Tools PR #147)

    [Fact]
    public void A_caption_named_without_a_language_takes_the_one_its_text_is_in()
    {
        var ar = Video("ar.mp4");
        Write("ar.srt", CaptionLanguageTests.ArabicSrt);
        var en = Video("en.mp4");
        Write("en.vtt", CaptionLanguageTests.EnglishVtt);

        var found = SidecarScanner.Scan(new[] { ar, en });

        var arabic = Assert.Single(found[ar].Captions);
        Assert.Equal(("ar", true), (arabic.Language, arabic.Detected));
        var english = Assert.Single(found[en].Captions);
        Assert.Equal(("en", true), (english.Language, english.Detected));
        Assert.All(found.Values, v => Assert.Empty(v.Notes));
        Assert.All(found.Values, v => Assert.Empty(v.UnknownCaptions));
    }

    [Fact]
    public void The_language_in_the_name_wins_over_the_text()
    {
        var talk = Video("talk.mp4");
        Write("talk.en.srt", CaptionLanguageTests.ArabicSrt);

        var caption = Assert.Single(Scan(talk).Captions);

        Assert.Equal(("en", false), (caption.Language, caption.Detected));
    }

    [Fact]
    public void The_language_in_the_metadata_wins_over_the_text()
    {
        var talk = Video("talk.mp4");
        Write("talk.srt", CaptionLanguageTests.ArabicSrt);
        Write("talk.json", """{"language":"en"}""");

        var caption = Assert.Single(Scan(talk).Captions);

        Assert.Equal(("en", false), (caption.Language, caption.Detected));
    }

    [Fact]
    public void A_named_caption_is_used_ahead_of_a_detected_one_of_the_same_language()
    {
        var talk = Video("talk.mp4");
        Write("talk.vtt", CaptionLanguageTests.EnglishVtt);
        Write("talk.en.vtt", "WEBVTT\n\n00:00.000 --> 00:05.000\nSomething else entirely\n");

        var found = Scan(talk);

        var caption = Assert.Single(found.Captions);
        Assert.Equal(("talk.en.vtt", false), (Path.GetFileName(caption.Path), caption.Detected));
        var note = Assert.Single(found.Notes);
        Assert.Equal((SidecarNoteCode.CaptionLanguageTwice, "talk.vtt", "talk.en.vtt"), (note.Code, note.Detail, note.UsedFile));
    }

    [Fact]
    public void A_caption_whose_text_does_not_tell_is_noted_and_left_for_the_person()
    {
        var talk = Video("talk.mp4");
        var path = Write("talk.srt", "1\n00:00:01,000 --> 00:00:05,000\nAujourd'hui nous allons parler des règles du jeûne, qui sont nombreuses.\n");

        var found = Scan(talk);

        Assert.Empty(found.Captions);
        Assert.Equal(new[] { path }, found.UnknownCaptions);
        var note = Assert.Single(found.Notes);
        Assert.Equal((SidecarNoteCode.CaptionLanguageUnknown, "talk.srt"), (note.Code, note.Detail));
    }

    private VideoSidecars Unknown(params string[] captions)
    {
        var talk = Video("talk.mp4");
        foreach (var caption in captions) Write(caption, "1\n");
        return Scan(talk);
    }

    [Fact]
    public void A_chosen_language_adds_the_file_to_the_captions()
    {
        var video = Unknown("talk.srt", "talk.sbv");
        var srt = Path.Combine(_dir, "talk.srt");
        var sbv = Path.Combine(_dir, "talk.sbv");

        var chosen = SidecarScanner.WithChoices(video, new[] { (srt, (string?)"ar"), (sbv, (string?)null) });

        var caption = Assert.Single(chosen.Captions);
        Assert.Equal(("ar", srt, false, true), (caption.Language, caption.Path, caption.Detected, caption.Chosen));
        Assert.Equal(new[] { sbv }, chosen.UnknownCaptions);
        Assert.Equal("talk.sbv", Assert.Single(chosen.Notes).Detail);
        // Nothing chosen: the same video
        Assert.Same(video, SidecarScanner.WithChoices(video, new[] { (srt, (string?)null), (sbv, (string?)null) }));
    }

    [Fact]
    public void A_chosen_language_the_video_already_has_stays_out()
    {
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var video = Unknown("talk.srt", "talk.sbv");
        var srt = Path.Combine(_dir, "talk.srt");
        var sbv = Path.Combine(_dir, "talk.sbv");
        var choices = new[] { (srt, (string?)"en"), (sbv, (string?)"en") };

        Assert.False(CaptionChoices.IsFree(video, choices, srt, "ar"));
        Assert.True(CaptionChoices.IsFree(video, choices, srt, "en"));
        // The first file chosen for a language has it
        Assert.False(CaptionChoices.IsFree(video, choices, sbv, "en"));

        var chosen = SidecarScanner.WithChoices(video, choices);
        Assert.Equal(new[] { ("ar", "talk.ar.srt"), ("en", "talk.srt") }, chosen.Captions.Select(c => (c.Language, Path.GetFileName(c.Path))));
        Assert.Equal(new[] { sbv }, chosen.UnknownCaptions);
    }

    // The file's metadata over "Set for all"

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static StudioPlaylist Playlist(string id, string title, string ar) =>
        new(id, title, 0, true) { TitleLocalized = new Dictionary<string, string> { ["en"] = title, ["ar"] = ar } };

    private PlannedUpload PlanWith(string json, UploadDefaults? d = null, params StudioPlaylist[] playlists)
    {
        var talk = Video("talk.mp4");
        Write("talk.json", json);
        d ??= new UploadDefaults { TitlePattern = "{filename}", Description = "For all", Tags = new List<string> { "batch" }, PlaylistIds = new List<string> { "p0" } };
        return Assert.Single(UploadPlanner.Plan(new[] { talk }, d, Now, SidecarScanner.Scan(new[] { talk }), playlists));
    }

    [Fact]
    public void Each_value_the_file_gives_replaces_the_batch_one_and_the_rest_stay()
    {
        var plan = PlanWith("""{"title":"Own title","tags":["own"],"playlist":"رمضان","category":"Islamic Lectures"}""", null, Playlist("p1", "Ramadan", "رمضان"));

        Assert.Equal("Own title", plan.Title);
        Assert.Equal("For all", plan.Description);
        Assert.Equal(new[] { "own" }, plan.Tags);
        Assert.Equal(new[] { "p0", "p1" }, plan.PlaylistIds);
        Assert.Equal("islamic_lectures", plan.Category);
        Assert.Empty(plan.Issues);
        Assert.NotNull(plan.Sidecars);
    }

    private const string ArabicTitle = "شرح كتاب الزكاة";
    private const string ArabicDescription = "كلمة قصيرة عن أحكام الزكاة";

    [Theory]
    [InlineData(ArabicTitle, "en", "ar")]
    [InlineData("The book of Zakah", "ar", "en")]
    [InlineData("شرح كتاب الزكاة part 1", null, "ar")]
    [InlineData("2026 / 12", "ar-EG", "ar")]
    [InlineData("2026 / 12", null, "en")]
    [InlineData("كتاب book", "ar", "ar")]
    [InlineData("درس https://www.example.com/a/very/long/link www.example.com info@example.com", null, "ar")]
    [InlineData("Leçon sur la prière", "fr", "en")]
    [InlineData("Толкование Корана", "ar", "en")]
    [InlineData("نماز کی فضیلت اور اہمیت", "ur", "en")]
    [InlineData("آموزش نماز برای کودکان", "fa", "en")]
    public void A_text_without_its_language_is_placed_by_its_letters(string text, string? language, string expected) =>
        Assert.Equal(expected, CaptionLanguageDetector.FieldLanguage(text, language));

    [Fact]
    public void An_Arabic_title_goes_into_the_Arabic_field_and_a_named_one_stays_as_written()
    {
        var talk = Video("talk.mp4");
        Write("talk.info.json", $$"""{"title":"{{ArabicTitle}}","description":"About Zakah"}""");
        var info = Scan(talk).Metadata;
        Assert.Equal((null, ArabicTitle, "About Zakah", null), (info.TitleEn, info.TitleAr, info.DescriptionEn, info.DescriptionAr));

        var json = MetadataJson.Parse($$"""{"title":"{{ArabicTitle}}","description":"{{ArabicDescription}}"}""");
        Assert.Equal((null, ArabicTitle, null, ArabicDescription), (json.TitleEn, json.TitleAr, json.DescriptionEn, json.DescriptionAr));
        var csv = MetadataCsv.Parse($"file,title,description\na,{ArabicTitle},{ArabicDescription}\n").For("a")!;
        Assert.Equal((null, ArabicTitle, null, ArabicDescription), (csv.TitleEn, csv.TitleAr, csv.DescriptionEn, csv.DescriptionAr));

        foreach (var named in new[]
        {
            MetadataJson.Parse($$"""{"titleEn":"{{ArabicTitle}}","titleAr":"Zakah"}"""),
            MetadataJson.Parse($$"""{"title":{"en":"{{ArabicTitle}}","ar":"Zakah"} }"""),
            MetadataCsv.Parse($"file,title_en,title_ar\na,{ArabicTitle},Zakah\n").For("a")!,
        }) Assert.Equal((ArabicTitle, "Zakah"), (named.TitleEn, named.TitleAr));
    }

    [Fact]
    public void The_strongest_files_title_is_the_videos_and_a_placeholder_gives_way()
    {
        var talk = Video("talk.mp4");
        Write("metadata.csv", "file,title,description\ntalk,Zakah,From the sheet\n");
        Write("talk.info.json", $$"""{"title":"{{ArabicTitle}}","description":"{{ArabicDescription}}"}""");
        var plan = Planned(talk);
        Assert.Equal(("Zakah", ArabicTitle), (plan.Title, plan.TitleAr));
        var spec = UploadsViewModel.SpecFor(plan, "c1");
        Assert.Equal((ArabicTitle, ArabicDescription), (spec.Title, spec.Description));
        Assert.Equal("Zakah", spec.TitleLocalized!["en"]);

        // What the person types in English is the video's title again
        new StagedEdit { TitleEn = "The book of Zakah" }.ApplyTo(plan);
        Assert.Equal("The book of Zakah", plan.PrimaryTitle);

        Write("metadata.csv", "file,title\ntalk,video 12\n");
        var real = Planned(talk);
        Assert.Equal(("", ArabicTitle), (real.Title, real.TitleAr));
    }

    private static PlannedUpload Planned(string video, string pattern = "{filename}") =>
        Assert.Single(UploadPlanner.Plan(new[] { video }, new UploadDefaults { TitlePattern = pattern }, Now, SidecarScanner.Scan(new[] { video }), Array.Empty<StudioPlaylist>()));

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void The_files_name_is_no_English_title_beside_an_Arabic_one(string language)
    {
        var talk = Video("talk.mp4");
        Write("talk.info.json", $$"""{"title":"{{ArabicTitle}}"}""");

        var plan = Planned(talk);
        Assert.Equal(("", ArabicTitle, ArabicTitle), (plan.Title, plan.TitleAr, plan.PrimaryTitle));
        Assert.Equal(new[] { "ar" }, UploadsViewModel.SpecFor(plan, "c1").TitleLocalized!.Keys);
        // Its field is under Details: the row names it
        var l = new AlUmmahNow.App.I18n.Localizer(language);
        Assert.Contains(StagedText.Lines(l, plan, Array.Empty<StudioPlaylist>()), line => line.Kind == StagedLineKind.Found
            && line.Text.Contains(l.Format("studio.upload.sidecar.titleAr", AlUmmahNow.App.I18n.Localizer.Isolate(ArabicTitle)), StringComparison.Ordinal));

        // A title somebody wrote for all of them stays, in its own language
        var written = Planned(talk, "Lesson {n}");
        Assert.Equal(("Lesson 1", ArabicTitle, ArabicTitle), (written.Title, written.TitleAr, written.PrimaryTitle));
        // The video's own title is still the Arabic one, so the row names it until an English one is typed for this file
        Assert.Contains(StagedText.Lines(l, written, Array.Empty<StudioPlaylist>()), line => line.Text.Contains(ArabicTitle, StringComparison.Ordinal));
        new StagedEdit { TitleEn = "The book of Zakah" }.ApplyTo(written);
        Assert.DoesNotContain(StagedText.Lines(l, written, Array.Empty<StudioPlaylist>()), line => line.Text.Contains(ArabicTitle, StringComparison.Ordinal));
    }

    [Fact]
    public void The_description_file_is_read_only_when_no_other_file_has_one()
    {
        var talk = Video("talk.mp4");
        Write("talk.description", ArabicDescription + "\n");
        var alone = Scan(talk);
        Assert.Equal((null, ArabicDescription), (alone.Metadata.DescriptionEn, alone.Metadata.DescriptionAr));
        Assert.Equal(new[] { "talk.description" }, alone.MetadataFiles);

        Write("talk.info.json", """{"description":"From YouTube"}""");
        var both = Scan(talk);
        Assert.Equal(("From YouTube", null), (both.Metadata.DescriptionEn, both.Metadata.DescriptionAr));
        Assert.Equal(new[] { "talk.info.json" }, both.MetadataFiles);
    }

    [Fact]
    public void A_description_file_that_cannot_be_used_is_noted()
    {
        var talk = Video("talk.mp4");
        foreach (var bytes in new[] { new byte[] { 0xFF, 0xFE, 0x41, 0x00 }, Encoding.UTF8.GetBytes(new string('a', YtDlpDescription.MaxCharacters + 1)), new byte[YtDlpDescription.MaxBytes * 3] })
        {
            File.WriteAllBytes(Path.Combine(_dir, "talk.description"), bytes);
            var found = Scan(talk);
            var note = Assert.Single(found.Notes);
            Assert.Equal(SidecarNoteCode.MetadataUnreadable, note.Code);
            Assert.StartsWith("talk.description", note.Detail, StringComparison.Ordinal);
            Assert.Empty(found.MetadataFiles);
        }
    }

    [Fact]
    public void The_files_visibility_and_publish_date_replace_a_schedule_for_all()
    {
        var d = new UploadDefaults { TitlePattern = "{filename}", Visibility = UploadVisibility.Scheduled, ScheduleStart = Now.AddDays(1) };
        var unlisted = PlanWith("""{"visibility":"unlisted"}""", d);
        Assert.Equal((UploadVisibility.Unlisted, (DateTimeOffset?)null, false), (unlisted.Visibility, unlisted.PublishAt, unlisted.IsPublic));

        File.Delete(Path.Combine(_dir, "talk.json"));
        var later = PlanWith("""{"visibility":"public","publishAt":"2026-12-20T10:00:00Z"}""");
        Assert.Equal((UploadVisibility.Scheduled, (DateTimeOffset?)new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), false), (later.Visibility, later.PublishAt, later.IsPublic));
    }

    [Fact]
    public void Values_the_upload_cannot_use_are_left_out_and_noted()
    {
        var plan = PlanWith("""{"category":"cooking shows","language":"xx","playlist":"Missing","publishAt":"2026-01-01T00:00:00Z"}""");

        Assert.Null(plan.Category);
        Assert.Null(plan.Language);
        Assert.Equal(new[] { "p0" }, plan.PlaylistIds);
        Assert.Equal(UploadVisibility.Private, plan.Visibility);
        Assert.Equal(
            new[] { MetadataIssueKind.UnknownCategory, MetadataIssueKind.UnknownLanguage, MetadataIssueKind.PublishPassed, MetadataIssueKind.PlaylistNotFound },
            plan.Issues.Select(i => i.Kind));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void A_tag_that_is_too_long_never_stops_a_file_and_its_row_says_so(string language)
    {
        const string tag = "The rulings of fasting for travellers and the sick in Ramadan";
        const string used = "The rulings of fasting for travellers and the sick";
        var plan = PlanWith("""{"tags":["  fiqh  ","Friday   sermon ","#salah #FIQH","TAG"]}""".Replace("TAG", tag));
        Assert.Equal(new[] { "fiqh", "Friday sermon", "salah", used }, plan.Tags);
        Assert.Equal(new MetadataIssue(MetadataIssueKind.TagShortened, tag) { Used = used }, Assert.Single(plan.Issues));

        var l = new AlUmmahNow.App.I18n.Localizer(language);
        var line = Assert.Single(StagedText.Lines(l, plan, Array.Empty<StudioPlaylist>()), x => x.Kind == StagedLineKind.Problem);
        Assert.Contains(used, line.Text, StringComparison.Ordinal);

        var many = PlanWith("{\"tags\":\"" + string.Join("،", Enumerable.Range(1, 32).Select(i => "t" + i)) + "\"}");
        Assert.Equal(30, many.Tags.Count);
        Assert.Equal(new MetadataIssue(MetadataIssueKind.TagsLeftOut, "t31, t32"), Assert.Single(many.Issues));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void The_row_says_what_was_found_and_what_was_left_out(string language)
    {
        var l = new AlUmmahNow.App.I18n.Localizer(language);
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        Write("talk.vtt", CaptionLanguageTests.EnglishVtt);
        Write("talk.chapters.txt", "0:00 Intro\n");
        var plan = PlanWith("""{"category":"fiqh","visibility":"unlisted","playlist":"Missing","tags":["a"],"publishAt":"2027-01-02T10:00:00Z"}""");
        plan.Check = new FileCheck(FileCheckState.Uploaded);

        var lines = StagedText.Lines(l, plan, Array.Empty<StudioPlaylist>());

        Assert.All(lines, line => Assert.DoesNotContain("studio.", line.Text, StringComparison.Ordinal));
        Assert.Equal(l["studio.upload.check.uploaded"], lines[0].Text);
        Assert.Contains(lines, x => x.Kind == StagedLineKind.Found && x.Text.Contains(AlUmmahNow.App.I18n.Localizer.IsolateFileName("talk.json"), StringComparison.Ordinal));
        Assert.Contains(lines, x => x.Kind == StagedLineKind.Found && x.Text.Contains(l.Format("studio.upload.sidecar.detected", StagedText.Language(l, "en")), StringComparison.Ordinal));
        Assert.Contains(lines, x => x.Kind == StagedLineKind.Found && x.Text.Contains(l["studio.category.fiqh"], StringComparison.Ordinal));
        Assert.Contains(lines, x => x.Kind == StagedLineKind.Problem && x.Text == l.Format("studio.upload.sidecar.issue.playlistNotFound", AlUmmahNow.App.I18n.Localizer.Isolate("Missing")));
        // A tag keeps its # on its own side in either direction
        // and the list runs in the interface's direction
        Assert.Contains(lines, x => x.Text.Contains((language == "ar" ? "\u2067" : "\u2066") + "\u2068#a\u2069\u2069", StringComparison.Ordinal));
        // A date in the frame's own digits
        var publishes = Assert.Single(lines, x => x.Text.Contains(l.Format("studio.upload.sidecar.publishes", ""), StringComparison.Ordinal)).Text;
        if (language == "ar") Assert.DoesNotContain("2027", publishes, StringComparison.Ordinal);
        Assert.Equal(l.Format("studio.upload.start", 3), StagedText.StartLabel(l, 3));
        Assert.Equal(l["studio.upload.startOne"], StagedText.StartLabel(l, 1));
        Assert.Equal("zz", StagedText.Language(l, "zz"));
    }

    [Theory]
    [InlineData("en", "The server does not support this dub language.\nAttempt 1")]
    [InlineData("ar", "لا يدعم الخادم لغة هذه الدبلجة.\nالمحاولة ١")]
    public void Dub_failure_puts_the_attempt_count_on_its_own_line(string language, string expected)
    {
        var l = new AlUmmahNow.App.I18n.Localizer(language);
        Assert.Equal(expected, StagedText.DubProblem(l, new DubPart { Problem = "unsupportedLanguage", Attempts = 1 }));
    }

    [Fact]
    public void A_long_title_is_never_cut()
    {
        var title = new string('a', 150);
        var plan = PlanWith("{\"title\":\"" + title + "\"}");
        Assert.Equal(title, plan.Title);
        Assert.False(plan.TitleIsTooLong);
    }

    [Fact]
    public void A_title_over_the_cap_is_kept_whole_and_flagged()
    {
        var title = new string('a', VideoTitle.Max + 1);
        var plan = PlanWith("{\"title\":\"" + title + "\"}");
        Assert.Equal(title, plan.Title);
        Assert.True(plan.TitleIsTooLong);
    }
}

/// <summary>Caption files named without a language: their text tells Arabic and English apart, and nothing else (Tools PR #147).</summary>
public sealed class CaptionLanguageTests
{
    internal const string ArabicSrt =
        "1\n00:00:01,000 --> 00:00:04,000\nبسم الله الرحمن الرحيم، الحمد لله رب العالمين\n\n" +
        "2\n00:00:04,500 --> 00:00:09,000\nنتكلم اليوم عن أحكام الصيام، وهو ركن من أركان الإسلام\n\n" +
        "3\n00:00:09,500 --> 00:00:14,000\n<i>قال النبي صلى الله عليه وسلم</i>: من صام رمضان إيمانًا واحتسابًا غُفر له ما تقدم من ذنبه\n";

    internal const string EnglishVtt =
        "WEBVTT\nKind: captions\nLanguage: en\n\n" +
        "NOTE exported from the editor\n\n" +
        "intro\n00:00:01.000 --> 00:00:04.000 align:start position:0%\nIn the name of Allah, the Most Merciful.\n\n" +
        "00:00:04.500 --> 00:00:09.000\n<v Speaker>Today we are going to talk about the rulings of fasting,</v>\n\n" +
        "00:00:09.500 --> 00:00:14.000\nand why it is one of the pillars that you have to know.\n";

    private const string Urdu =
        "1\n00:00:01,000 --> 00:00:05,000\nالسلام علیکم، آج ہم روزے کے احکام کے بارے میں بات کریں گے۔\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nروزہ اسلام کا ایک اہم رکن ہے اور نبی ﷺ نے فرمایا۔\n";

    private const string Persian =
        "1\n00:00:01,000 --> 00:00:05,000\nسلام، امروز درباره احکام روزه صحبت می‌کنیم.\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nروزه یکی از ارکان مهم اسلام است و پیامبر چنین گفت.\n";

    private const string PersianPlain =
        "1\n00:00:01,000 --> 00:00:05,000\nسلام، امروز درباره احکام روزه صحبت می‌کنیم و این مهم است.\n";

    private const string French =
        "1\n00:00:01,000 --> 00:00:05,000\nAujourd'hui nous allons parler des règles du jeûne.\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nLe jeûne est un pilier important de l'islam, et le Prophète a dit qu'il est une protection.\n";

    private const string Malay =
        "1\n00:00:01,000 --> 00:00:05,000\nHari ini kita akan membincangkan hukum puasa.\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nPuasa adalah salah satu rukun Islam yang penting dan Nabi telah bersabda.\n";

    private const string Turkish =
        "1\n00:00:01,000 --> 00:00:05,000\nBugün oruç hükümlerini konuşacağız.\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nOruç İslam'ın önemli şartlarından biridir ve Peygamber şöyle buyurdu.\n";

    private const string German =
        "1\n00:00:01,000 --> 00:00:05,000\nHeute sprechen wir über die Regeln des Fastens.\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nDas Fasten ist eine wichtige Säule des Islam, und der Prophet hat gesagt, dass es ein Schutz ist.\n";

    private const string Spanish =
        "1\n00:00:01,000 --> 00:00:05,000\nHoy vamos a hablar de las reglas del ayuno.\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nEl ayuno es un pilar importante del islam, y el Profeta dijo que es una protección.\n";

    private const string ArabicWithEnglishWords =
        "1\n00:00:01,000 --> 00:00:05,000\nتابعونا على YouTube وعلى قناة Al Ummah Now\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nنتكلم اليوم عن أحكام الصيام في شهر رمضان المبارك، وعن زكاة الفطر وصلاة العيد\n\n" +
        "3\n00:00:09,500 --> 00:00:14,000\nوقد قال أهل العلم إن الصيام عبادة عظيمة، فلنحرص عليها\n";

    private const string Mixed =
        "1\n00:00:01,000 --> 00:00:05,000\nنتكلم اليوم عن أحكام الصيام\n\n" +
        "2\n00:00:05,500 --> 00:00:09,000\nToday we talk about the rulings of fasting\n";

    [Theory]
    [InlineData(ArabicSrt, "ar")]
    [InlineData(EnglishVtt, "en")]
    [InlineData(ArabicWithEnglishWords, "ar")]
    [InlineData(Urdu, null)]
    [InlineData(Persian, null)]
    [InlineData(PersianPlain, null)]
    [InlineData(French, null)]
    [InlineData(Malay, null)]
    [InlineData(Turkish, null)]
    [InlineData(German, null)]
    [InlineData(Spanish, null)]
    [InlineData(Mixed, null)]
    [InlineData("1\n00:00:00,000 --> 00:00:01,000\nHello there\n", null)]
    [InlineData("1\n00:00:00,000 --> 00:00:01,000\nمرحبًا بكم\n", null)]
    [InlineData("WEBVTT\n", null)]
    [InlineData("", null)]
    [InlineData("0:00:01.000,0:00:04.000\nThis is the first of the lessons that we have.\n\n0:00:04.500,0:00:08.000\nAnd it is about the fast.\n", "en")]
    public void Tells_arabic_and_english_and_nothing_else(string text, string? expected) =>
        Assert.Equal(expected, CaptionLanguageDetector.DetectText(text));

    [Fact]
    public void Timings_cue_numbers_names_and_tags_are_not_read()
    {
        var spoken = CaptionLanguageDetector.SpokenText(EnglishVtt);
        Assert.DoesNotContain("WEBVTT", spoken);
        Assert.DoesNotContain("Kind", spoken);
        Assert.DoesNotContain("exported", spoken);
        Assert.DoesNotContain("intro", spoken);
        Assert.DoesNotContain("-->", spoken);
        Assert.DoesNotContain("Speaker", spoken);
        Assert.Contains("Today we are going to talk", spoken);
        Assert.DoesNotContain("00:00", CaptionLanguageDetector.SpokenText(ArabicSrt));
    }

    [Fact]
    public void Numbers_alone_are_not_a_language()
    {
        var text = string.Concat(Enumerable.Range(1, 200).Select(i => $"{i}\n00:00:{i % 60:00},000 --> 00:00:{i % 60:00},500\n{i}\n\n"));
        Assert.Null(CaptionLanguageDetector.DetectText(text));
    }

    public static TheoryData<string, byte[], string> Encodings() => new()
    {
        { "utf-8 with its mark", Bytes(new UTF8Encoding(true), ArabicSrt), "ar" },
        { "utf-8 without", Bytes(new UTF8Encoding(false), EnglishVtt), "en" },
        { "utf-16 little-endian with its mark", Bytes(new UnicodeEncoding(false, true), EnglishVtt), "en" },
        { "utf-16 big-endian with its mark", Bytes(new UnicodeEncoding(true, true), ArabicSrt), "ar" },
        { "utf-16 little-endian without", Bytes(new UnicodeEncoding(false, false), ArabicSrt), "ar" },
        { "utf-16 little-endian without, English", Bytes(new UnicodeEncoding(false, false), EnglishVtt), "en" },
    };

    private static byte[] Bytes(Encoding encoding, string text) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Reads_utf8_and_utf16_files(string encoding, byte[] bytes, string expected)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "talk.srt");
            File.WriteAllBytes(path, bytes);
            Assert.True(expected == CaptionLanguageDetector.Detect(path), encoding);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Reads_only_the_start_of_a_long_file()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "talk.srt");
            var english = new StringBuilder();
            while (Encoding.UTF8.GetByteCount(english.ToString()) < CaptionLanguageDetector.MaxBytes + 1024) english.Append(EnglishVtt[7..]);
            var arabic = string.Concat(Enumerable.Repeat(ArabicSrt, 2000));
            File.WriteAllText(path, english + "\n\n" + arabic, new UTF8Encoding(false));
            Assert.Equal("en", CaptionLanguageDetector.Detect(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_cut_letter_at_the_64_kb_edge_does_no_harm()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var text = "x" + string.Concat(Enumerable.Repeat("بسم الله الرحمن الرحيم\n", 6000));
            var path = Path.Combine(dir, "talk.srt");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            Assert.Equal("ar", CaptionLanguageDetector.Detect(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
