using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;

namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// The texts of a confirmation asked by i18n key: "&lt;key&gt;.heading", "&lt;key&gt;" (body) and "&lt;key&gt;.ok".
/// The heading and the body both take the arguments ("Leave {0}?"); an argument that is a "studio." key is shown
/// as its text.
/// </summary>
public sealed record ConfirmText(string Heading, string Body, string Ok, string Cancel)
{
    public static ConfirmText Of(Localizer l, string key, object[] args)
    {
        var shown = args.Select(a => a is string s && s.StartsWith("studio.", StringComparison.Ordinal) ? (object)l[s] : a).ToArray();
        var heading = key.StartsWith("duplicates.", StringComparison.Ordinal)
            ? DuplicateText.ConfirmHeading(l, key, shown)
            : l.Format(key + ".heading", shown);
        return new ConfirmText(heading, l.Format(key, shown), l[key + ".ok"], l["common.cancel"]);
    }
}
