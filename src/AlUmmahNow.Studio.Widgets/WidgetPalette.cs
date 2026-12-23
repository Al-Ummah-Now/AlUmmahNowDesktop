using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>The Fanous colours the widgets draw with, read from the brand's own token file, as the rest of the app has them.</summary>
public sealed record WidgetPalette(
    bool Dark, SKColor Surface, SKColor Raised,
    SKColor Text, SKColor TextSecondary, SKColor TextMuted,
    SKColor Accent, SKColor Glow, SKColor Edge, SKColor Motif, SKColor Outline,
    SKColor Success, SKColor Error, SKColor Primary, SKColor OnPrimary, SKColor Live, SKColor OnLive)
{
    public static readonly WidgetPalette Night = Read("Default", true);
    public static readonly WidgetPalette Day = Read("Light", false);

    /// <summary>
    /// The colours for a panel this solid. When more of the wallpaper comes through than by default, the quiet text and the
    /// coloured figures move towards the main text, so they stay readable over a white photo and over a black one.
    /// </summary>
    public static WidgetPalette Of(bool dark, float opacity)
    {
        var palette = dark ? Night : Day;
        return opacity >= WidgetBoard.DefaultOpacity / 100f ? palette : palette with
        {
            TextMuted = palette.TextSecondary,
            Success = Mix(palette.Success, palette.Text, 0.65f),
            Error = Mix(palette.Error, palette.Text, 0.65f),
        };
    }

    internal static SKColor Mix(SKColor a, SKColor b, float part) => new(
        (byte)(a.Red + (b.Red - a.Red) * part), (byte)(a.Green + (b.Green - a.Green) * part), (byte)(a.Blue + (b.Blue - a.Blue) * part), a.Alpha);

    private static WidgetPalette Read(string theme, bool dark)
    {
        var colors = App.Theme.Fanous.ReadXamlColors(App.Theme.Fanous.File("Fanous.Colors.xaml"))[theme];
        SKColor Of(string name) => new(colors["Fanous" + name + "Color"]);
        return new WidgetPalette(dark, Of("Surface"), Of("SurfaceRaised"), Of("TextPrimary"), Of("TextSecondary"), Of("TextMuted"),
            Of("Accent"), Of("FocusGlow"), Of("PrimaryEdge"), Of("Motif"), Of("Outline"), Of("SuccessText"), Of("ErrorText"), Of("Primary"), Of("OnPrimary"), Of("Live"), Of("OnLive"));
    }
}
