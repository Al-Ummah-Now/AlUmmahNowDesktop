using System.Diagnostics;
using System.Runtime.InteropServices;
using AlUmmahNow.App.Media;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.Linux;

/// <summary>
/// The font that adds vowel marks to Arabic subtitles (Tashkeel Captions, SIL OFL 1.1, <c>caption-font/</c> next to the
/// app). It is large (10 MB), so it is apart from the app's own fonts, which load at every start: this one is read only
/// once the viewer has chosen it.
/// </summary>
public static class CaptionFont
{
    public const string Family = "Tashkeel Captions";

    private static bool? _isLoaded;

    /// <summary>Adds the font to the running app. False when it cannot be read: subtitles keep the usual font.</summary>
    public static bool Load()
    {
        if (_isLoaded is { } known) return known;
        var time = Stopwatch.StartNew();
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "caption-font", "TashkeelCaptions.ttf");
            _isLoaded = File.Exists(file) && FcConfigAppFontAddFile(FcConfigGetCurrent(), file) != 0;
            // Pango keeps what it knows of the system's fonts until it is told
            if (_isLoaded == true) pango_fc_font_map_config_changed(pango_cairo_font_map_get_default());
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _isLoaded = false;
        }

        if (_isLoaded == true) Log.For("player").Info($"vowel marks font added in {time.ElapsedMilliseconds} ms");
        else Log.For("player").Warn("the vowel marks font could not be read");
        return _isLoaded.Value;
    }

    /// <summary>Puts the caption in the label, with the font on the parts that are its own.</summary>
    public static void Show(Gtk.Label label, string caption, IReadOnlyList<CaptionPart> parts)
    {
        if (parts.Any(p => p.HasVowelMarks) && Load()) label.SetMarkup(Markup(parts));
        else label.SetText(caption);
    }

    private static string Markup(IReadOnlyList<CaptionPart> parts) => string.Concat(parts.Select(p =>
    {
        var text = p.Text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        return p.HasVowelMarks ? $"<span font_family=\"{Family}\">{text}</span>" : text;
    }));

#if DEMO_HOOKS
    /// <summary>CI: how long Pango takes to lay out the first line and 200 long ones after it, and that marks are added.</summary>
    public static string Measure(Gtk.Label label)
    {
        Load();
        (double Ms, int Height) Lay(string line, bool marked)
        {
            var layout = label.CreatePangoLayout("");
            layout.SetWidth(900 * Pango.Constants.SCALE);
            layout.SetMarkup(Markup(new[] { new CaptionPart(line, marked) }), -1);
            var time = Stopwatch.StartNew();
            layout.GetPixelExtents(out var ink, out _);
            return (time.Elapsed.TotalMilliseconds, ink.Height);
        }

        var first = Lay("السلام عليكم", true).Ms;
        var times = CaptionFontLines.Long().Select(line => Lay(line, true).Ms).OrderBy(ms => ms).ToList();
        var (plain, marked) = (Lay("ملك", false).Height, Lay("ملك", true).Height);
        return FormattableString.Invariant($"VOWELMARKS first={Math.Round(first, 1)}ms median={Math.Round(times[times.Count / 2], 2)}ms slowest={Math.Round(times[^1], 2)}ms inkPlain={plain} inkMarked={marked}");
    }
#else
    public static string Measure(Gtk.Label label) => "";
#endif

    [DllImport("libfontconfig.so.1")] private static extern IntPtr FcConfigGetCurrent();
    [DllImport("libfontconfig.so.1")] private static extern int FcConfigAppFontAddFile(IntPtr config, [MarshalAs(UnmanagedType.LPUTF8Str)] string file);
    [DllImport("libpangocairo-1.0.so.0")] private static extern IntPtr pango_cairo_font_map_get_default();
    [DllImport("libpangoft2-1.0.so.0")] private static extern void pango_fc_font_map_config_changed(IntPtr map);
}
