using System.Runtime.InteropServices;

namespace AlUmmahNow.Updates.Views;

/// <summary>
/// Arabic text on Linux in Noto Sans Arabic UI, shipped with the app in <c>fonts/</c> (the file is compiled into the
/// viewer and Studio).
/// <para>
/// The theme asks for the system font. Where that comes down to DejaVu Sans (GTK's "Sans" on most distributions, and the
/// fallback after Cantarell, Adwaita Sans or Ubuntu Sans, which have no Arabic), DejaVu draws the Arabic too: its dots
/// are a pixel wide at UI sizes and fade between pixels (the Save button's «حفظ» read «حفط», #190).
/// </para>
/// <para>
/// Noto Sans Arabic UI is Noto Sans Arabic, the face Studio's titles use and the nearest to Segoe UI's Arabic on
/// Windows, with the line height of Noto Sans: plain Noto Sans Arabic's lines are twice the font size, and every Arabic
/// row grew by a third. It is hinted, so its dots sit on whole pixels. Distributions don't package it, so it ships with
/// the app under the SIL Open Font License (<c>fonts/OFL.txt</c>).
/// </para>
/// <para>
/// The rule puts Noto Sans, Noto Sans Arabic UI and Noto Sans Arabic just before DejaVu Sans in every family list that
/// has it: a system font ahead of DejaVu keeps the Latin text, Noto Sans takes the Latin and digits DejaVu had, and
/// Arabic falls through to the Arabic faces. It goes by family, not by language, because Pango marks runs with the
/// locale's language ("c" under CI's C locale).
/// </para>
/// </summary>
public static class ArabicFont
{
    public const string Family = "Noto Sans Arabic UI";

    /// <summary>The fontconfig rule: Noto Sans and the Arabic faces go in just before DejaVu Sans.</summary>
    public const string Rule = """
        <?xml version="1.0"?>
        <!DOCTYPE fontconfig SYSTEM "urn:fontconfig:fonts.dtd">
        <fontconfig>
          <match target="pattern">
            <test name="family"><string>DejaVu Sans</string></test>
            <edit name="family" mode="prepend" binding="strong">
              <string>Noto Sans</string>
              <string>Noto Sans Arabic UI</string>
              <string>Noto Sans Arabic</string>
            </edit>
          </match>
        </fontconfig>
        """;

    /// <summary>
    /// Adds the app's fonts and the rule to the process's fontconfig; call it before GTK lays out any text. Returns
    /// whether the rule was added.
    /// </summary>
    public static bool Apply(string? fontsDir = null)
    {
        try
        {
            var config = FcConfigGetCurrent();
            if (config == IntPtr.Zero) return false;
            var dir = fontsDir ?? Path.Combine(AppContext.BaseDirectory, "fonts");
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.GetFiles(dir, "*.ttf")) FcConfigAppFontAddFile(config, file);
            }
            return FcConfigParseAndLoadFromMemory(config, Rule, complain: 1) != 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false; // a fontconfig older than 2.12.91 (2018): the system's choice stays
        }
    }

    private const string Fontconfig = "libfontconfig.so.1";
    [DllImport(Fontconfig)] private static extern IntPtr FcConfigGetCurrent();
    [DllImport(Fontconfig)] private static extern int FcConfigAppFontAddFile(IntPtr config, [MarshalAs(UnmanagedType.LPUTF8Str)] string file);
    [DllImport(Fontconfig)] private static extern int FcConfigParseAndLoadFromMemory(IntPtr config, [MarshalAs(UnmanagedType.LPUTF8Str)] string buffer, int complain);
}
