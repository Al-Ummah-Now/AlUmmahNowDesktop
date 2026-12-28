using AlUmmahNow.App.I18n;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The upload form's parity with web Studio (§15): both languages per file, templates, the AI's category, Short or video,
/// Unlisted and Save as draft, a frame or an image as the thumbnail, and the comments setting.
/// </summary>
public sealed class UploadParityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private readonly List<Uploads> _services = new();
    private readonly Frames _frames = new();
    private readonly Form _form = new();
    private readonly Edit _edit = (Edit)(object)DispatchProxy.Create<IVideoEditApi, Edit>();

    public UploadParityTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "Lanterns", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _t.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { version = 1, features = new { upload = true, aiCategorySuggest = true } });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose() => TempFolder.Delete(_dir);

    private async Task<UploadsViewModel> CreateAsync(IStudioChannelSettingsApi? templates = null)
    {
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api, new FeaturesClient(_t));
        await shell.InitializeAsync();
        return new UploadsViewModel(shell, api, a =>
        {
            var s = new Uploads(a);
            _services.Add(s);
            return s;
        }, _dir, () => new DateTimeOffset(2026, 11, 10, 9, 5, 3, TimeSpan.Zero))
        {
            Thumbnails = (IVideoEditApi)(object)_edit,
            Frames = _frames,
            TemplatesApi = templates,
            FormApi = _form,
            Delay = (_, _) => Task.CompletedTask,
        };
    }

    private string Video(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, "x");
        return p;
    }

    // Images by their first bytes

    private static byte[] Jpeg(int width, int height, int size = 32)
    {
        var b = new byte[Math.Max(size, 32)];
        new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03 }.CopyTo(b, 0);
        return b;
    }

    private static byte[] Png(int width, int height)
    {
        var b = new byte[32];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(width)).CopyTo(b, 16);
        BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(height)).CopyTo(b, 20);
        return b;
    }

    private static byte[] WebP(int width, int height)
    {
        var b = new byte[32];
        "RIFF"u8.ToArray().CopyTo(b, 0);
        "WEBPVP8X"u8.ToArray().CopyTo(b, 8);
        var w = width - 1;
        var h = height - 1;
        b[24] = (byte)w;
        b[25] = (byte)(w >> 8);
        b[26] = (byte)(w >> 16);
        b[27] = (byte)h;
        b[28] = (byte)(h >> 8);
        b[29] = (byte)(h >> 16);
        return b;
    }

    [Fact]
    public void ThumbnailImagesAreKnownByTheirBytesAndTheWebsRules()
    {
        Assert.Equal((1280, 720), ThumbnailRules.ImageSize(Jpeg(1280, 720)));
        Assert.Equal((640, 360), ThumbnailRules.ImageSize(Png(640, 360)));
        Assert.Equal((1920, 1080), ThumbnailRules.ImageSize(WebP(1920, 1080)));

        Assert.Null(ThumbnailRules.Problem(Png(1280, 720), (1920, 1080), out var type));
        Assert.Equal("image/png", type);
        Assert.Null(ThumbnailRules.Problem(WebP(1280, 720), null, out type));
        Assert.Equal("image/webp", type);
        // A vertical video's thumbnail is vertical: 180×320 is big enough either way
        Assert.Null(ThumbnailRules.Problem(Jpeg(180, 320), (1080, 1920), out _));

        Assert.Equal("studio.upload.thumbnail.invalidType", ThumbnailRules.Problem("GIF89a-not-a-thumbnail-at-all"u8.ToArray(), null, out _));
        Assert.Equal("studio.upload.thumbnail.tooLarge", ThumbnailRules.Problem(Jpeg(1280, 720, ThumbnailRules.MaxBytes + 1), null, out _));
        Assert.Equal("studio.upload.thumbnail.tooSmall", ThumbnailRules.Problem(Jpeg(319, 180), null, out _));
        Assert.Equal("studio.upload.thumbnail.tooSmall", ThumbnailRules.Problem(Jpeg(320, 179), null, out _));
        Assert.Equal("studio.upload.thumbnail.wrongShape", ThumbnailRules.Problem(Jpeg(1280, 960), (1920, 1080), out _));
        // A header that says nothing of its size is no image
        Assert.Equal("studio.upload.thumbnail.invalidType", ThumbnailRules.Problem(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, null, out _));
    }

    // Templates

    [Fact]
    public void TemplateVariablesAreFilledAsTheWebFillsThem()
    {
        var template = new UploadTemplate
        {
            TitleEn = "{{series_name}} {{episode}} – {{date}} {{weekday}}",
            TitleAr = "{{channel_name}} {{hijri_month}} {{hijri_year}}",
            DescriptionEn = "Costs $1 and $$ at {{time}}",
            Tags = new[] { "a" },
            Visibility = "unlisted",
            Language = "ar",
            Category = "fiqh",
        };
        Assert.Equal(new[] { "episode", "series_name" }, UploadTemplateFill.InputsOf(template).Select(v => v.Key).OrderBy(k => k, StringComparer.Ordinal));

        var values = UploadTemplateFill.Apply(template, new TemplateContext
        {
            ChannelName = "Lanterns",
            Inputs = new Dictionary<string, string> { ["series_name"] = " Seerah ", ["episode"] = "4" },
        }, new DateTime(2026, 11, 10, 9, 5, 3));
        Assert.Equal("Seerah 4 – 11/10/2026 Tuesday", values.TitleEn);
        Assert.Equal("Lanterns جمادى الأولى ١٤٤٨", values.TitleAr);
        Assert.Equal("Costs $1 and $$ at 9:05:03 AM", values.DescriptionEn);
        Assert.Equal(UploadVisibility.Unlisted, values.Visibility);
        Assert.Equal("ar", values.Language);
        Assert.Equal("fiqh", values.Category);
    }

    [Fact]
    public async Task TheDefaultTemplateFillsTheFormAndNoneEmptiesIt()
    {
        var vm = await CreateAsync(new DemoStudioChannelSettings("en"));
        vm.AddFiles(new[] { Video("a.mp4") });
        await vm.LoadTemplatesAsync();
        Assert.Equal(2, vm.Templates.Count);
        Assert.Equal("tpl-1", vm.TemplateId);
        Assert.Empty(vm.TemplateInputs);
        Assert.Equal("Friday khutbah | 11/10/2026", vm.Defaults.TitlePattern);
        Assert.StartsWith("خطبة الجمعة | ", vm.Defaults.TitlePatternAr);
        Assert.Equal("khutbah", vm.Defaults.Category);
        Assert.True(vm.CategoryTouched);
        Assert.Equal("ar", vm.Defaults.Language);
        Assert.Equal(UploadVisibility.Public, vm.Defaults.Visibility);
        Assert.Equal("Friday khutbah | 11/10/2026", vm.Staged[0].Title);

        // A template with inputs waits for them
        vm.SelectTemplate("tpl-2");
        Assert.Equal(new[] { "surah", "ayah" }, vm.TemplateInputs.Select(v => v.Key).OrderByDescending(k => k, StringComparer.Ordinal));
        Assert.Equal("Friday khutbah | 11/10/2026", vm.Defaults.TitlePattern);
        vm.ApplyTemplate(UploadScenes.Inputs("ar"));
        Assert.Empty(vm.TemplateInputs);
        Assert.Equal("سورة الكهف، الآيات ١–١٠", vm.Staged[0].TitleAr);
        Assert.Equal(UploadVisibility.Unlisted, vm.Defaults.Visibility);
        Assert.Equal("quran_recitation", vm.Defaults.Category);

        vm.SelectTemplate(null);
        Assert.Null(vm.TemplateId);
        Assert.Equal(TitlePatterns.Default, vm.Defaults.TitlePattern);
        Assert.Equal("", vm.Defaults.TitlePatternAr);
        Assert.Null(vm.Defaults.Category);
        Assert.False(vm.CategoryTouched);
        Assert.Equal("en", vm.Defaults.Language);
        Assert.Equal(UploadVisibility.Public, vm.Defaults.Visibility);
    }

    [Theory]
    [InlineData("2026-06-16", "Muharram", "محرم")]
    [InlineData("2026-07-15", "Safar", "صفر")]
    [InlineData("2026-08-15", "Rabi al-Awwal", "ربيع الأول")]
    [InlineData("2026-09-15", "Rabi al-Thani", "ربيع الثاني")]
    [InlineData("2026-10-15", "Jumada al-Awwal", "جمادى الأولى")]
    [InlineData("2026-11-15", "Jumada al-Thani", "جمادى الثانية")]
    [InlineData("2026-01-15", "Rajab", "رجب")]
    [InlineData("2026-02-15", "Shaban", "شعبان")]
    [InlineData("2026-03-01", "Ramadan", "رمضان")]
    [InlineData("2026-04-15", "Shawwal", "شوال")]
    [InlineData("2026-05-15", "Dhul-Qadah", "ذو القعدة")]
    [InlineData("2026-06-15", "Dhul-Hijjah", "ذو الحجة")]
    public void MonthAndWeekdayNamesAreInTheLanguageOfTheField(string date, string english, string arabic)
    {
        const string text = "{{hijri_month}}/{{islamic_month}}/{{weekday}}";
        var day = DateTime.Parse(date, CultureInfo.InvariantCulture);
        var values = UploadTemplateFill.Apply(new UploadTemplate { TitleEn = text, DescriptionEn = text, TitleAr = text, DescriptionAr = text }, new TemplateContext(), day);

        Assert.Equal($"{english}/{english}/{day.DayOfWeek}", values.TitleEn);
        Assert.Equal(values.TitleEn, values.DescriptionEn);
        Assert.StartsWith($"{arabic}/{arabic}/", values.TitleAr);
        Assert.DoesNotMatch("[A-Za-z]", values.TitleAr);
        Assert.Equal(values.TitleAr, values.DescriptionAr);
    }

    // The same table as the web's (lib/upload/__tests__/template-variables.test.ts): change both together.
    [Theory]
    // The turn of a year
    [InlineData("2025-06-25", "29/12/1446", "Dhul-Hijjah", "ذو الحجة")]
    [InlineData("2025-06-26", "1/1/1447", "Muharram", "محرم")]
    // Ramadan starts and ends, in months that are not the ninth
    [InlineData("2026-02-17", "29/8/1447", "Shaban", "شعبان")]
    [InlineData("2026-02-18", "1/9/1447", "Ramadan", "رمضان")]
    [InlineData("2026-03-01", "12/9/1447", "Ramadan", "رمضان")]
    [InlineData("2026-03-19", "30/9/1447", "Ramadan", "رمضان")]
    [InlineData("2026-03-20", "1/10/1447", "Shawwal", "شوال")]
    // The turn of a year after a month of 29 days, and after one of 30
    [InlineData("2026-06-15", "29/12/1447", "Dhul-Hijjah", "ذو الحجة")]
    [InlineData("2026-06-16", "1/1/1448", "Muharram", "محرم")]
    [InlineData("2027-06-05", "30/12/1448", "Dhul-Hijjah", "ذو الحجة")]
    [InlineData("2027-06-06", "1/1/1449", "Muharram", "محرم")]
    [InlineData("2028-02-29", "4/10/1449", "Shawwal", "شوال")]
    // From 2029 a browser's own calendar can be a day away from the website's and the desktop's
    [InlineData("2030-05-03", "1/1/1452", "Muharram", "محرم")]
    // The last day of the published table
    [InlineData("2077-11-16", "30/12/1500", "Dhul-Hijjah", "ذو الحجة")]
    public void HijriVariablesAreTheUmmAlQuraDateAllDayLong(string day, string date, string english, string arabic)
    {
        const string text = "{{hijri_date}} {{hijri_year}} {{hijri_month}} {{islamic_month}} {{year}}-{{month}}-{{day}}";
        var year = date.Split('/')[2];
        foreach (var time in new[] { "00:00:00", "12:00:00", "23:59:59" })
        {
            var now = DateTime.Parse($"{day}T{time}", CultureInfo.InvariantCulture);
            var values = UploadTemplateFill.Apply(new UploadTemplate { TitleEn = text, TitleAr = text }, new TemplateContext(), now);
            Assert.Equal($"{date} {year} {english} {english} {day}", values.TitleEn);
            Assert.Equal(Localizer.EasternDigits($"{date} {year} {arabic} {arabic} {day}"), values.TitleAr);
        }
    }

    [Fact]
    public void AnArabicFieldHasItsDatesInArabicDigits()
    {
        const string text = "خطبة 2 | {{hijri_date}} | {{date}} {{time}} | {{episode}} {{channel_name}}";
        var values = UploadTemplateFill.Apply(new UploadTemplate { TitleAr = text, DescriptionAr = text, TitleEn = text }, new TemplateContext
        {
            ChannelName = "Studio 24",
            Inputs = new Dictionary<string, string> { ["episode"] = "4" },
        }, new DateTime(2026, 11, 10, 9, 5, 3));
        // What the person wrote, typed or named keeps its digits
        Assert.Equal("خطبة 2 | ٣٠/٥/١٤٤٨ | ١١/١٠/٢٠٢٦ ٩:٠٥:٠٣\u202FAM | 4 Studio 24", values.TitleAr);
        Assert.Equal(values.TitleAr, values.DescriptionAr);
        Assert.Equal("خطبة 2 | 30/5/1448 | 11/10/2026 9:05:03\u202FAM | 4 Studio 24", values.TitleEn);
    }

    [Theory]
    [InlineData(2077, 11, 17)]
    [InlineData(1900, 4, 29)]
    public void HijriVariablesAreLeftOutOnADayTheCalendarDoesNotCover(int year, int month, int day)
    {
        const string text = "Talk {{hijri_date}} {{hijri_year}} {{hijri_month}} {{islamic_month}} {{year}}";
        var values = UploadTemplateFill.Apply(new UploadTemplate { TitleEn = text }, new TemplateContext(), new DateTime(year, month, day, 12, 0, 0));
        Assert.Equal($"Talk {year}", values.TitleEn);
    }

    [Fact]
    public void AnEmptyVariableLeavesNoGap()
    {
        string Fill(string text) => UploadTemplateFill.Apply(new UploadTemplate { DescriptionEn = text }, new TemplateContext(), new DateTime(2026, 11, 10)).DescriptionEn;
        Assert.Equal("Recorded at on Tuesday.", Fill("Recorded at {{channel_name}} on {{weekday}}."));
        Assert.Equal("سُجّلت في يوم الثلاثاء.", UploadTemplateFill.Apply(new UploadTemplate { DescriptionAr = "سُجّلت في {{channel_name}} يوم {{weekday}}." }, new TemplateContext(), new DateTime(2026, 11, 10)).DescriptionAr);
        Assert.Equal("A talk by.", Fill("A talk by {{uploader_name}}."));
        Assert.Equal("- Part 1", Fill("{{channel_name}} - Part 1"));
        Assert.Equal("Talk - more", Fill("Talk {{channel_name}} - more"));
        Assert.Equal("Talk -", Fill("Talk - {{channel_name}}"));
        Assert.Equal("(Talk)", Fill("({{channel_name}} Talk)"));
        Assert.Equal("Line\nnext", Fill("Line\n{{channel_name}} next"));
        Assert.Equal("one  two", Fill("one  two"));
    }

    [Theory]
    [InlineData(true, "Noor Channel", "قناة النور")]
    [InlineData(false, "Noor", "Noor")]
    public async Task Template_uses_the_channel_names_and_weekday_for_each_field_language(bool localized, string english, string arabic)
    {
        var names = localized ? new Dictionary<string, string> { ["en"] = english, ["ar"] = arabic } : null;
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new[] { new { id = "c1", userId = "u1", name = "Noor", nameLocalized = names, isMain = true, role = "owner", capabilities = Array.Empty<string>() } },
        });
        var vm = await CreateAsync(new DemoStudioChannelSettings("ar"));
        await vm.LoadTemplatesAsync();

        await ScreensSetup.Until(() => vm.TemplateId == "tpl-1");
        Assert.Equal($"Recorded at {english} on Tuesday.", vm.Defaults.Description);
        Assert.Equal($"سُجّلت في {arabic} يوم الثلاثاء.", vm.Defaults.DescriptionAr);
    }

    [Fact]
    public async Task TheChannelThatArrivesAfterTheTemplateFillsItsName()
    {
        // The account comes first and its templates answer at once; the channel list arrives after
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api, new FeaturesClient(_t));
        var gate = new TaskCompletionSource();
        _t.Waits = gate.Task;
        var vm = new UploadsViewModel(shell, api, a => new Uploads(a), _dir, () => new DateTimeOffset(2026, 11, 10, 9, 5, 3, TimeSpan.Zero))
        {
            TemplatesApi = new DemoStudioChannelSettings("en"),
        };
        var init = shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.TemplateId == "tpl-1");
        Assert.Null(shell.ActiveChannel);
        Assert.Equal("Recorded at on Tuesday.", vm.Defaults.Description);
        gate.SetResult();
        await init;
        await ScreensSetup.Until(() => shell.ActiveChannel != null);
        Assert.Equal("Recorded at Lanterns on Tuesday.", vm.Defaults.Description);
        Assert.Equal("سُجّلت في Lanterns يوم الثلاثاء.", vm.Defaults.DescriptionAr);
    }

    [Fact]
    public async Task AnotherChannelRefillsOnlyTheTextLeftAsTheTemplateMadeIt()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Lanterns", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u1", name = " ", handle = "dawah", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c3", userId = "u1", name = "", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
            },
        });
        var vm = await CreateAsync(new DemoStudioChannelSettings("en"));
        await vm.LoadTemplatesAsync();
        Assert.Equal("Recorded at Lanterns on Tuesday.", vm.Defaults.Description);

        // A channel without a name is known by its handle; one with neither leaves no gap
        var shell = ShellOf(vm);
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.Equal("Recorded at @dawah on Tuesday.", vm.Defaults.Description);
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c3"));
        Assert.Equal("Recorded at on Tuesday.", vm.Defaults.Description);
        Assert.Equal("سُجّلت في يوم الثلاثاء.", vm.Defaults.DescriptionAr);

        // The person's own words stay
        vm.Defaults.Description = "My own words";
        vm.ApplyDefaults();
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c1"));
        Assert.Equal("My own words", vm.Defaults.Description);
        Assert.Equal("سُجّلت في Lanterns يوم الثلاثاء.", vm.Defaults.DescriptionAr);

        // "None" lets go of the template
        vm.SelectTemplate(null);
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.Equal("", vm.Defaults.DescriptionAr);
    }

    private static StudioShellViewModel ShellOf(UploadsViewModel vm) =>
        (StudioShellViewModel)typeof(UploadsViewModel).GetField("_shell", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;

    public class FailingTemplates : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IStudioChannelSettingsApi.TemplatesAsync)
                ? Task.FromException<UploadTemplateList>(new StudioApiException("down", 503))
                : throw new NotSupportedException();
    }

    [Fact]
    public async Task TemplatesThatDoNotLoadLeaveTheFormToBeFilledByHand()
    {
        var vm = await CreateAsync(DispatchProxy.Create<IStudioChannelSettingsApi, FailingTemplates>());
        await vm.LoadTemplatesAsync();
        Assert.True(vm.TemplatesFailed);
        Assert.Empty(vm.Templates);
        Assert.Null(vm.TemplateId);
    }

    // Each file's own text

    [Fact]
    public async Task AFilesOwnTextOutlivesSetForAll()
    {
        var vm = await CreateAsync();
        vm.AddFiles(new[] { Video("a.mp4"), Video("b.mp4") });
        vm.Defaults.TitlePatternAr = "حلقة {filename}";
        vm.ApplyDefaults();
        Assert.Equal("حلقة a", vm.Staged[0].TitleAr);
        vm.EditStaged(vm.Staged[0].FilePath, StagedField.TitleAr, "  عنوان خاص  ");
        vm.EditStaged(vm.Staged[0].FilePath, StagedField.DescriptionEn, "Own words");
        vm.Defaults.TitlePatternAr = "حلقة جديدة {filename}";
        vm.Defaults.Description = "For all";
        vm.ApplyDefaults();
        Assert.Equal("عنوان خاص", vm.Staged[0].TitleAr);
        Assert.Equal("Own words", vm.Staged[0].Description);
        Assert.Equal("حلقة جديدة b", vm.Staged[1].TitleAr);
        Assert.Equal("For all", vm.Staged[1].Description);

        // A file needs a title in one language or the other
        vm.EditStaged(vm.Staged[1].FilePath, StagedField.TitleEn, " ");
        Assert.True(vm.CanStart);
        vm.EditStaged(vm.Staged[1].FilePath, StagedField.TitleAr, "");
        Assert.False(vm.CanStart);
        vm.EditStaged(vm.Staged[1].FilePath, StagedField.TitleAr, "عنوان");
        Assert.True(vm.CanStart);
    }

    // The initiate

    [Fact]
    public void TheInitiateCarriesBothLanguagesAndTheVisibility()
    {
        PlannedUpload Plan(UploadVisibility v, DateTimeOffset? at = null) => new()
        {
            FilePath = "/v/a.mp4",
            Title = " Patience ",
            TitleAr = " الصبر ",
            Description = "",
            DescriptionAr = "عن الصبر",
            Visibility = v,
            IsPublic = v == UploadVisibility.Public,
            PublishAt = at,
        };

        var spec = UploadsViewModel.SpecFor(Plan(UploadVisibility.Unlisted), "c1");
        Assert.Equal("Patience", spec.Title);
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Patience", ["ar"] = "الصبر" }, spec.TitleLocalized);
        Assert.Equal("عن الصبر", spec.Description);
        Assert.Equal(new Dictionary<string, string> { ["ar"] = "عن الصبر" }, spec.DescriptionLocalized);
        Assert.Equal("unlisted", spec.Visibility);
        Assert.False(spec.IsPublic);
        Assert.False(spec.IsDraft);

        // Save as draft: a draft is private until it is published
        spec = UploadsViewModel.SpecFor(Plan(UploadVisibility.Draft), "c1");
        Assert.True(spec.IsDraft);
        Assert.False(spec.IsPublic);
        Assert.Equal("private", spec.Visibility);

        spec = UploadsViewModel.SpecFor(Plan(UploadVisibility.Public), "c1");
        Assert.Equal("public", spec.Visibility);
        Assert.True(spec.IsPublic);

        spec = UploadsViewModel.SpecFor(Plan(UploadVisibility.Scheduled, DateTimeOffset.UnixEpoch), "c1");
        Assert.Equal("private", spec.Visibility);
        Assert.False(spec.IsPublic);
        Assert.False(spec.IsDraft);

        // Arabic only: the server keeps the Arabic title
        var arabic = Plan(UploadVisibility.Private);
        arabic.Title = "";
        spec = UploadsViewModel.SpecFor(arabic, "c1");
        Assert.Equal("الصبر", spec.Title);
        Assert.Equal(new Dictionary<string, string> { ["ar"] = "الصبر" }, spec.TitleLocalized);
    }

    // After the video exists: format, comments and the thumbnail

    [Fact]
    public async Task FormatCommentsAndTheFrameAreSentOnceTheVideoExists()
    {
        var vm = await CreateAsync();
        vm.Defaults.Format = UploadFormat.Short;
        vm.Defaults.Comments = UploadComments.Held;
        vm.Defaults.Language = "ar";
        vm.Defaults.Visibility = UploadVisibility.Draft;
        vm.AddFiles(new[] { Video("a.mp4") });
        var path = vm.Staged[0].FilePath;
        await vm.PickFrameAsync(path, 25);
        Assert.Equal(ThumbnailKind.Frame, vm.Staged[0].Thumbnail?.Kind);
        Assert.Equal(25, vm.Staged[0].Thumbnail?.Position);
        Assert.Equal((path, 0.25), Assert.Single(_frames.Asked));
        vm.Start();
        var spec = _services[0].Specs.Single();
        Assert.True(spec.IsDraft);
        var kept = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "thumbnails")));

        _services[0].Finish("up1", "vid1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        using var body = JsonDocument.Parse(Assert.Single(_t.Calls("put_VideoUpdate")).BodyJson!);
        Assert.Equal("ar", body.RootElement.GetProperty("language").GetString());
        Assert.Equal("short", body.RootElement.GetProperty("format").GetString());
        Assert.Equal("held", body.RootElement.GetProperty("commentSettings").GetString());
        var sent = Assert.Single(_edit.Thumbnails);
        Assert.Equal(("c1", "vid1", "frame-25.jpg", "image/jpeg"), (sent.Channel, sent.Video, sent.Name, sent.Type));
        Assert.Equal(_frames.Frame, sent.Bytes);
        Assert.False(File.Exists(kept));
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task ARefusedThumbnailIsDroppedAndSaidSo()
    {
        _edit.Refuse = 422;
        var vm = await CreateAsync();
        vm.AddFiles(new[] { Video("a.mp4") });
        await vm.PickImageAsync(vm.Staged[0].FilePath, "/pictures/mine.png", Png(1280, 720));
        Assert.Equal(ThumbnailKind.Custom, vm.Staged[0].Thumbnail?.Kind);
        vm.Start();
        _services[0].Finish("up1", "vid1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        vm.Tick();
        Assert.Equal("studio.upload.thumbnailFailed", vm.ErrorKey);
        Assert.Equal("mine.png", Assert.Single(_edit.Thumbnails).Name);
        Assert.Null(vm.FinishStepFor("up1"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "thumbnails")));
    }

    [Fact]
    public async Task AnImageMustSuitTheVideo()
    {
        var vm = await CreateAsync();
        vm.AddFiles(new[] { Video("a.mp4") });
        var path = vm.Staged[0].FilePath;
        await vm.PickFrameAsync(path, 50);

        // Its shape is the video's (from its middle frame); the frame chosen before stays
        await vm.PickImageAsync(path, "square.jpg", Jpeg(800, 800));
        Assert.Equal("studio.upload.thumbnail.wrongShape", vm.ThumbnailProblemOf(path));
        Assert.Equal(ThumbnailKind.Frame, vm.Staged[0].Thumbnail?.Kind);

        // Over 2 MB is refused before it is read
        var big = Path.Combine(_dir, "big.jpg");
        File.WriteAllBytes(big, Jpeg(1280, 720, ThumbnailRules.MaxBytes + 10));
        await vm.PickImageFileAsync(path, big);
        Assert.Equal("studio.upload.thumbnail.tooLarge", vm.ThumbnailProblemOf(path));

        var good = Path.Combine(_dir, "good.jpg");
        File.WriteAllBytes(good, Jpeg(1280, 720));
        await vm.PickImageFileAsync(path, good);
        Assert.Null(vm.ThumbnailProblemOf(path));
        Assert.Equal(("good.jpg", "image/jpeg"), (vm.Staged[0].Thumbnail?.FileName, vm.Staged[0].Thumbnail?.ContentType));

        vm.ClearThumbnail(path);
        Assert.Null(vm.Staged[0].Thumbnail);

        // A frame that can't be read says so
        _frames.Frame = null;
        await vm.PickFrameAsync(path, 90);
        Assert.Equal("studio.upload.thumbnail.frameFailed", vm.ThumbnailProblemOf(path));
    }

    /// <summary>Windows can hold a read of a video for a minute, or for good: nothing else may wait for it that long.</summary>
    [Fact]
    public async Task AStuckFrameHoldsUpNothingElse()
    {
        var vm = await CreateAsync();
        vm.FrameTurn = vm.MiddleFrameWait = TimeSpan.FromMilliseconds(50);
        vm.AddFiles(new[] { Video("a.mp4") });
        var path = vm.Staged[0].FilePath;
        var stuck = new TaskCompletionSource<byte[]?>();
        foreach (var position in new[] { 10, 25, 50 }) _frames.Held[position / 100.0] = stuck.Task;

        // Both turns taken by reads that don't end, and the third waiting: the next frame is read all the same
        var held = new[] { 10, 25, 50 }.Select(p => vm.FrameOf(path, p)).ToList();
        await vm.PickFrameAsync(path, 90).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(90, vm.Staged[0].Thumbnail?.Position);

        // An own image does not wait for the middle frame
        await vm.PickImageAsync(path, "mine.jpg", Jpeg(1280, 720)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("mine.jpg", vm.Staged[0].Thumbnail?.FileName);

        // A frame that comes late is still shown on its tile, and does not take the place of what was chosen since
        var late = vm.PickFrameAsync(path, 25);
        await vm.PickFrameAsync(path, 75);
        stuck.SetResult(Jpeg(1280, 720));
        await late;
        Assert.All(await Task.WhenAll(held), Assert.NotNull);
        Assert.Equal(75, vm.Staged[0].Thumbnail?.Position);
    }

    // The AI's category

    [Fact]
    public async Task TheAiChoosesTheCategoryUntilAPersonDoes()
    {
        var vm = await CreateAsync();
        Assert.True(vm.AiCategoryOn);
        vm.AddFiles(new[] { Video("friday-khutbah.mp4") });
        Assert.Equal("khutbah", vm.Defaults.Category);
        Assert.True(vm.CategoryAiApplied);
        Assert.Equal(91, vm.SuggestionPercent);
        Assert.Equal("khutbah", vm.Staged[0].Category);
        var asked = Assert.Single(_form.Asked);
        Assert.StartsWith("upload-", asked.DraftKey, StringComparison.Ordinal);
        Assert.Equal("friday-khutbah", asked.Text.TitleEn);
        // The answer was read back with the form's key
        Assert.Equal(asked.DraftKey, Assert.Single(_form.Polled));

        // The same text is not asked again; a person's choice is final
        vm.ApplyDefaults();
        Assert.Single(_form.Asked);
        vm.PickCategory("fiqh");
        Assert.False(vm.CategoryAiApplied);
        Assert.Null(vm.SuggestionPercent);
        vm.EditStaged(vm.Staged[0].FilePath, StagedField.TitleEn, "Quran recitation");
        Assert.Single(_form.Asked);
        Assert.Equal("fiqh", vm.Defaults.Category);
    }

    [Fact]
    public async Task AnUnsureAiOffersItsOptions()
    {
        var vm = await CreateAsync();
        vm.AddFiles(new[] { Video("notes.mp4") });
        Assert.Null(vm.Defaults.Category);
        Assert.False(vm.CategoryAiApplied);
        Assert.Equal(new[] { "fiqh", "islamic_history" }, vm.SuggestionOptions.Select(o => o.Category));
    }

    [Fact]
    public void TheFormsTextIsSentAsTheWebSendsIt()
    {
        var text = new CategoryFormText { TitleAr = " الصبر ", DescriptionEn = "About patience", Tags = new[] { " a ", "" } };
        using var body = JsonDocument.Parse(text.Body("upload-1"));
        var r = body.RootElement;
        Assert.Equal("upload-1", r.GetProperty("draftKey").GetString());
        Assert.Equal("الصبر", r.GetProperty("title").GetString());
        Assert.Equal("الصبر", r.GetProperty("titleLocalized").GetProperty("ar").GetString());
        Assert.False(r.GetProperty("titleLocalized").TryGetProperty("en", out _));
        Assert.Equal("About patience", r.GetProperty("description").GetString());
        Assert.Equal(new[] { "a" }, r.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.True(new CategoryFormText { Tags = new[] { " " } }.IsEmpty);
        Assert.NotEqual(CategoryFormText.NewDraftKey(), CategoryFormText.NewDraftKey());
    }

    [Fact]
    public void WireNamesAreTheServers()
    {
        Assert.Equal(new[] { "auto", "short", "video" }, new[] { UploadFormat.Auto, UploadFormat.Short, UploadFormat.Video }.Select(UploadWire.Format));
        Assert.Equal(new[] { "on", "held", "off" }, new[] { UploadComments.On, UploadComments.Held, UploadComments.Off }.Select(UploadWire.Comments));
        Assert.Equal(UploadVisibility.Unlisted, UploadWire.FromTemplate("unlisted"));
        Assert.Equal(UploadVisibility.Private, UploadWire.FromTemplate("private"));
        Assert.Equal(UploadVisibility.Public, UploadWire.FromTemplate("public"));
    }

    // Fakes

    private sealed class Frames : IFrameGrabber
    {
        public byte[]? Frame = Jpeg(1280, 720);
        public readonly List<(string Path, double Fraction)> Asked = new();
        public readonly Dictionary<double, Task<byte[]?>> Held = new();

        public Task<byte[]?> FrameAsync(string path, double fraction, int width, CancellationToken cancellationToken = default)
        {
            lock (Asked) Asked.Add((path, fraction));
            return Held.GetValueOrDefault(fraction) ?? Task.FromResult(Frame);
        }
    }

    private sealed class Form : IUploadFormApi
    {
        public readonly List<(string DraftKey, CategoryFormText Text)> Asked = new();
        public readonly List<string> Polled = new();

        public Task<CategorySuggestion?> SuggestCategoryAsync(string channelId, string draftKey, CategoryFormText text, CancellationToken cancellationToken = default)
        {
            Asked.Add((draftKey, text));
            return Task.FromResult<CategorySuggestion?>(new CategorySuggestion { Status = "pending" });
        }

        public Task<CategorySuggestion?> DraftCategoryAsync(string channelId, string draftKey, CancellationToken cancellationToken = default)
        {
            Polled.Add(draftKey);
            var title = Asked[^1].Text.TitleEn;
            return Task.FromResult<CategorySuggestion?>(title.Contains("khutbah", StringComparison.Ordinal)
                ? new CategorySuggestion { Status = "done", Preselect = "khutbah", Confidence = 0.91, Options = new[] { new CategoryScore("khutbah", 0.91) } }
                : new CategorySuggestion { Status = "done", LowConfidence = true, Confidence = 0.3, Options = new[] { new CategoryScore("fiqh", 0.3), new CategoryScore("not_a_category", 0.2), new CategoryScore("islamic_history", 0.1) } });
        }
    }

    public class Edit : DispatchProxy
    {
        public readonly List<(string Channel, string Video, string Name, string Type, byte[] Bytes)> Thumbnails = new();
        public int? Refuse;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IVideoEditApi.UploadThumbnailAsync)) throw new NotSupportedException();
            lock (Thumbnails) Thumbnails.Add(((string)args![0]!, (string)args[1]!, (string)args[2]!, (string)args[3]!, (byte[])args[4]!));
            return Refuse is int status ? Task.FromException<string>(new StudioApiException("refused", status)) : Task.FromResult("https://t/thumb.jpg");
        }
    }

    private sealed class Uploads : IUploadService
    {
        public readonly List<UploadSpec> Specs = new();
        public readonly Dictionary<string, UploadSnapshot> Items = new();

        public Uploads(string account) => AccountId = account;

        public event EventHandler<string>? Changed;
        public string AccountId { get; }
        public IReadOnlyList<UploadSnapshot> List() => Items.Values.ToList();

        public string Enqueue(UploadSpec spec)
        {
            Specs.Add(spec);
            var id = "up" + Specs.Count;
            Items[id] = new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Queued, 0, 100, null, null);
            return id;
        }

        public void Finish(string id, string videoId)
        {
            var i = Items[id];
            Items[id] = new UploadSnapshot(id, i.FilePath, i.Title, UploadPhase.Done, 100, 100, videoId, null);
            Changed?.Invoke(this, id);
        }

        public void Pause(string id) { }
        public void Resume(string id) { }
        public void Retry(string id) { }
        public Task CancelAsync(string id) => Task.CompletedTask;
        public void GoOn()
        {
        }

        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(true);
        public void Remove(string id) => Items.Remove(id);
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
