using System.Globalization;

namespace AlUmmahNow.Studio.Upload;

internal static class DubMedia
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m4a", ".mp3", ".aac", ".opus", ".wav", ".flac",
    };

    // Some ICU versions construct CultureInfo for unknown tags. Validate the primary language against installed cultures.
    private static readonly HashSet<string> KnownLanguages = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
        .Where(c => c.Name.Length > 0)
        .Select(c => ImportMetadata.BaseLanguage(c.Name))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsAudio(string path) => AudioExtensions.Contains(Path.GetExtension(path));

    public static (string Stem, string Language)? Split(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || ImportMetadata.LanguageCode(name[(dot + 1)..]) is not { } tag
            || !KnownLanguages.Contains(ImportMetadata.BaseLanguage(tag))) return null;
        try
        {
            return (name[..dot], CultureInfo.GetCultureInfo(tag).Name);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
