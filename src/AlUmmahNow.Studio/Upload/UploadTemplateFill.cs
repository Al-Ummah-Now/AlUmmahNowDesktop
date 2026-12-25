using System.Globalization;
using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.App.I18n;

namespace AlUmmahNow.Studio.Upload;

/// <summary>What the person types for a template's input variables, and who and when the upload is.</summary>
public sealed class TemplateContext
{
    public string ChannelName { get; init; } = "";
    public IReadOnlyDictionary<string, string> ChannelNameLocalized { get; init; } = new Dictionary<string, string>();
    public string UploaderName { get; init; } = "";

    /// <summary>{{episode}}, {{surah}} … as typed, by the variable's key (episode, season, series_name, part, surah, ayah, juz).</summary>
    public IReadOnlyDictionary<string, string> Inputs { get; init; } = new Dictionary<string, string>();
}

/// <summary>A template with its variables filled in (web ProcessedMetadata).</summary>
public sealed class TemplateValues
{
    public string TitleEn { get; init; } = "";
    public string TitleAr { get; init; } = "";
    public string DescriptionEn { get; init; } = "";
    public string DescriptionAr { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public string? Category { get; init; }
    public UploadVisibility? Visibility { get; init; }
    public string? Language { get; init; }
}

/// <summary>
/// The web's template variables (lib/upload/template-variables.ts processTemplateVariables), filled the same way: dates and
/// numbers with 0–9 in an English field and ٠–٩ in an Arabic one, the Umm al-Qura date of the same day, and plain text
/// replacement (a value with <c>$1</c> or <c>$$</c> goes in as typed). What a person typed or named keeps its digits. Two differences: a weekday, a month and the channel's
/// name are in the language of the field they fill, and a variable with nothing to fill in (a channel without a name, an
/// input left empty) takes one of the spaces around it with it, so no double space is left.
/// </summary>
public static class UploadTemplateFill
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    private static readonly UmAlQuraCalendar UmmAlQura = new();
    private static readonly Localizer English = new("en");
    private static readonly Localizer Arabic = new("ar");

    /// <summary>The dates and times the app writes itself: their digits are the field's.</summary>
    private static readonly HashSet<string> Computed = new(StringComparer.Ordinal)
    {
        "{{date}}", "{{time}}", "{{datetime}}", "{{year}}", "{{month}}", "{{day}}", "{{hijri_date}}", "{{hijri_year}}", "{{upload_date}}",
    };

    /// <summary>The input variables the template uses (web requiresUserInput), in the variables' order.</summary>
    public static IReadOnlyList<TemplateVariable> InputsOf(UploadTemplate template)
    {
        var text = string.Join(" ", template.TitleEn, template.TitleAr, template.DescriptionEn, template.DescriptionAr);
        return TemplateVariable.All.Where(v => v.RequiresInput && text.Contains(v.Token, StringComparison.Ordinal)).ToList();
    }

    public static TemplateValues Apply(UploadTemplate template, TemplateContext context, DateTime now)
    {
        string Input(string key) => context.Inputs.TryGetValue(key, out var v) ? v.Trim() : "";
        var hijri = HijriDateOf(now);
        var date = now.ToString("M/d/yyyy", En);
        var variables = new (string Token, string Value)[]
        {
            ("{{date}}", date),
            // Browsers put a narrow no-break space before AM/PM (ICU 72+)
            ("{{time}}", now.ToString("h:mm:ss\u202Ftt", En)),
            ("{{datetime}}", now.ToString("M/d/yy, h:mm:ss\u202Ftt", En)),
            ("{{year}}", now.Year.ToString(CultureInfo.InvariantCulture)),
            ("{{month}}", now.Month.ToString("00", CultureInfo.InvariantCulture)),
            ("{{day}}", now.Day.ToString("00", CultureInfo.InvariantCulture)),
            ("{{weekday}}", ""),
            ("{{hijri_date}}", hijri is { } h ? string.Create(CultureInfo.InvariantCulture, $"{h.Day}/{h.Month}/{h.Year}") : ""),
            ("{{hijri_year}}", hijri?.Year.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("{{hijri_month}}", ""),
            ("{{islamic_month}}", ""),
            ("{{episode}}", Input("episode")),
            ("{{season}}", Input("season")),
            ("{{series_name}}", Input("series_name")),
            ("{{part}}", Input("part")),
            ("{{surah}}", Input("surah")),
            ("{{ayah}}", Input("ayah")),
            ("{{juz}}", Input("juz")),
            ("{{channel_name}}", ""),
            ("{{uploader_name}}", context.UploaderName),
            ("{{video_title}}", ""),
            ("{{video_duration}}", ""),
            ("{{upload_date}}", date),
        };

        string Fill(string text, Localizer locale)
        {
            foreach (var (token, sharedValue) in variables)
            {
                if (!text.Contains(token, StringComparison.Ordinal)) continue;
                var value = token switch
                {
                    "{{weekday}}" => locale.Weekday(now.DayOfWeek),
                    "{{hijri_month}}" or "{{islamic_month}}" => hijri is { } day ? locale.HijriMonth(day.Month) : "",
                    "{{channel_name}}" => LocalizedTitle.Pick(context.ChannelName, context.ChannelNameLocalized, locale.Language),
                    _ => locale.Language == "ar" && Computed.Contains(token) ? Localizer.EasternDigits(sharedValue) : sharedValue,
                };
                text = value.Length > 0 ? text.Replace(token, value, StringComparison.Ordinal) : WithoutGap(text, token);
            }

            return text;
        }

        return new TemplateValues
        {
            TitleEn = Fill(template.TitleEn, English),
            TitleAr = Fill(template.TitleAr, Arabic),
            DescriptionEn = Fill(template.DescriptionEn, English),
            DescriptionAr = Fill(template.DescriptionAr, Arabic),
            Tags = template.Tags.ToList(),
            Category = template.Category,
            Visibility = UploadWire.FromTemplate(template.Visibility),
            Language = template.Language,
        };
    }

    /// <summary>The Hijri date of a local day, or null outside the calendar's table (1318 to 1500 AH).</summary>
    private static (int Day, int Month, int Year)? HijriDateOf(DateTime day) =>
        day < UmmAlQura.MinSupportedDateTime || day > UmmAlQura.MaxSupportedDateTime
            ? null
            : (UmmAlQura.GetDayOfMonth(day), UmmAlQura.GetMonth(day), UmmAlQura.GetYear(day));

    /// <summary>
    /// Removes an empty variable and the spaces beside it, keeping one between two words: "at {{x}} on" is "at on",
    /// "by {{x}}." is "by.", "{{x}} - talk" is "- talk".
    /// </summary>
    private static string WithoutGap(string text, string token) =>
        Regex.Replace(text, @"[ \t]*" + Regex.Escape(token) + @"[ \t]*", m =>
        {
            var start = m.Index;
            var end = m.Index + m.Length;
            var spaced = m.Length > token.Length;
            var between = start > 0 && !char.IsWhiteSpace(text[start - 1]) && !OpeningMarks.Contains(text[start - 1]) && end < text.Length && !char.IsWhiteSpace(text[end]) && !ClosingMarks.Contains(text[end]);
            return spaced && between ? " " : "";
        });

    private const string OpeningMarks = "([{\u00AB";
    private const string ClosingMarks = ".,;:!?)]}\u00BB\u060C\u061B\u061F";
}
