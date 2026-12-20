using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// "This title is too long": one message for a title over <see cref="VideoTitle.Max"/>, whether the app or the server
/// (<c>title_too_long</c>) refuses it.
/// </summary>
public static class VideoTitleText
{
    /// <summary>The message's i18n key; it has the cap as its {0}, so it is shown with <see cref="Show"/>.</summary>
    public const string TooLongKey = "studio.videoTitle.tooLong";

    public static bool IsTooLong(Exception ex) => ex is StudioApiException { Code: VideoTitle.TooLongCode };

    /// <summary>"1,000 characters" / «١٠٠٠ حرف».</summary>
    public static string Cap(Localizer l) => l.CountNoun(VideoTitle.Max, "characters", compact: false);

    public static string TooLong(Localizer l) => l.Format(TooLongKey, Cap(l));

    /// <summary>The message under a title's field; null when the title fits.</summary>
    public static string? Problem(Localizer l, string? title) => VideoTitle.IsTooLong(title) ? TooLong(l) : null;

    /// <summary>The text of a view model's error key.</summary>
    public static string Show(Localizer l, string key) => key == TooLongKey ? TooLong(l) : l[key];
}
