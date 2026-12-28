using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Tags;

/// <summary>What the tag field's chips say, the same in the Windows and the Linux app.</summary>
public static class TagFieldText
{
    /// <summary>The language named beside an offered word: the word, a middle dot, then Arabic. It runs as the word does, so the dot is between them.</summary>
    public static string OfferLanguage(Localizer l, TagCounterpart offer) =>
        Language(l, offer) is not { } language ? ""
        : l.IsRtl ? language
        : (TagRules.IsRightToLeft(offer.Counterpart) ? "\u200F" : "") + l.Separator.TrimStart() + language;

    public static string About(Localizer l, TagCounterpart offer) => About(l, offer.Counterpart, Language(l, offer));

    /// <summary>What a screen reader hears after tags were added.</summary>
    public static string Added(Localizer l, IEnumerable<string> tags) => l.Format("studio.tags.added", string.Join(l.IsRtl ? "، " : ", ", tags.Select(Isolated)));

    /// <summary>A suggestion's tooltip: the whole tag, and where it comes from.</summary>
    public static string About(Localizer l, TagSuggestion suggestion) => About(l, suggestion.Tag, Source(l, suggestion));

    /// <summary>What a screen reader calls the button that adds it.</summary>
    public static string AddName(Localizer l, TagSuggestion suggestion) => About(l, l.Format("studio.tags.add", suggestion.Tag), Source(l, suggestion));

    public static string AddName(Localizer l, TagCounterpart offer) => About(l, l.Format("studio.tags.add", offer.Counterpart), Language(l, offer));

    public static string RemoveName(Localizer l, string tag) => l.Format("studio.tags.remove", tag);

    public static string DismissName(Localizer l, string tag) => l.Format("studio.tags.dismiss", tag);

    /// <summary>"From the title" and the like; null for a source this app does not know.</summary>
    public static string? Source(Localizer l, TagSuggestion suggestion) => suggestion.Source is "title" or "description" or "transcript" or "translation" or "channel" or "glossary"
        ? l["studio.tags.from." + suggestion.Source]
        : null;

    private static string? Language(Localizer l, TagCounterpart offer)
    {
        var code = offer.Language ?? (TagRules.IsRightToLeft(offer.Counterpart) ? "ar" : "en");
        return code is "ar" or "en" ? l["studio.language." + code] : null;
    }

    private static string About(Localizer l, string what, string? more) => l.Join(what, more);

    /// <summary>Keeps its own direction beside words that run the other way.</summary>
    private static string Isolated(string text) => "\u2068" + text + "\u2069";
}
