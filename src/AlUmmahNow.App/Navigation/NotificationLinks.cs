using System;
using System.Linq;

namespace AlUmmahNow.App.Navigation;

public static class NotificationLinks
{
    public static Uri? Link(string? actionUrl, Uri origin, string language)
    {
        if (actionUrl == null || string.IsNullOrWhiteSpace(actionUrl) || actionUrl.Any(char.IsControl) || actionUrl.IndexOf('\\') >= 0) return null;
        if (!Uri.TryCreate(origin, actionUrl, out var target)
            || target.Scheme != origin.Scheme || target.Authority != origin.Authority || target.UserInfo.Length > 0)
            return null;

        var path = target.AbsolutePath;
        if (path is "/ar" or "/en") path = "/";
        else if (path.StartsWith("/ar/", StringComparison.Ordinal) || path.StartsWith("/en/", StringComparison.Ordinal))
            path = path.Substring(3);
        return new Uri(origin, "/" + language + path + target.Query + target.Fragment);
    }
}
