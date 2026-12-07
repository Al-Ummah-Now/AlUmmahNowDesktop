#if DEMO_HOOKS
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI screenshots of the upload form's parity with web Studio (§15), the same on Linux and Windows:
/// <c>upload-details</c> (a file's Arabic title, its description and a frame as its thumbnail), <c>upload-template</c> (a
/// template that asks for its values, typed in), <c>upload-template-applied</c> (its values in the form: Unlisted) and
/// <c>upload-options</c> (no template: the AI's category, Upload as Short, Save as draft, comments held).
/// </summary>
public static class UploadScenes
{
    public const string Details = "upload-details";
    public const string Template = "upload-template";
    public const string TemplateApplied = "upload-template-applied";
    public const string Options = "upload-options";

    /// <summary>The template that asks for a surah and its ayat.</summary>
    public const string QuranTemplate = "tpl-2";

    public const string ArabicTitle = "حديث الأسبوع: الرفق في دقيقة";
    public const string EnglishDescription = "A one-minute reminder on gentleness, from this week's hadith.";

    public static bool Is(string scene) => scene is Details or Template or TemplateApplied or Options;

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

    /// <summary>The frame shows what the scene is of.</summary>
    public static bool Ok(UploadsViewModel vm, string scene) => scene switch
    {
        Details => vm.Staged.FirstOrDefault() is { Thumbnail: { Kind: ThumbnailKind.Frame, Position: 25 } },
        Template => vm.TemplateId == QuranTemplate && vm.TemplateInputs.Count == 2,
        TemplateApplied => vm.TemplateId == QuranTemplate && vm.TemplateInputs.Count == 0 && vm.Defaults.Visibility == UploadVisibility.Unlisted
            && vm.Staged.All(p => p.TitleAr.Length > 0),
        Options => vm.TemplateId == null && vm.CategoryAiApplied && vm.Defaults.Visibility == UploadVisibility.Draft && vm.Defaults.Format == UploadFormat.Short
            && vm.Defaults.Comments == UploadComments.Held,
        _ => true,
    };
}
#endif
