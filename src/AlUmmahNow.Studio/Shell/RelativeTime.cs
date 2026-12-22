using AlUmmahNow.App.I18n;

namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// "2 hours ago" / «قبل ساعتين»: the shared <see cref="Localizer.RelativeTime"/>, or nothing without a time.
/// </summary>
public static class RelativeTime
{
    public static string Ago(Localizer l, DateTimeOffset? at, DateTimeOffset now) =>
        at is { } when ? l.RelativeTime(when, now) : "";
}
