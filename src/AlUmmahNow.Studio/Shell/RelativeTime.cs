using AlUmmahNow.App.I18n;

namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// "2 hours ago" / «قبل ساعتين», as the web's <c>formatRelativeTime</c> shows comment and block times: minutes, hours
/// and days for the last 30 days, then the date. Arabic takes the CLDR plural forms and unpunctuated digits.
/// </summary>
public static class RelativeTime
{
    public static string Ago(Localizer l, DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not { } when) return "";
        var span = now - when;
        if (span < TimeSpan.FromMinutes(1)) return l["studio.ago.now"];
        if (span < TimeSpan.FromHours(1)) return l.Plural("studio.ago.minutes", (long)span.TotalMinutes);
        if (span < TimeSpan.FromDays(1)) return l.Plural("studio.ago.hours", (long)span.TotalHours);
        if (span < TimeSpan.FromDays(30)) return l.Plural("studio.ago.days", (long)span.TotalDays);
        return l.Date(when);
    }
}
