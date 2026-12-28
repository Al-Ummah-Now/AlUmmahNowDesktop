using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Collaborations;

/// <summary>The words of collaborations, the same on Linux and Windows.</summary>
public static class CollaborationWords
{
    /// <summary>A channel's name in the page's language; its handle when the server sends no name.</summary>
    public static string Name(Localizer l, CollaborationChannel channel) =>
        channel.Name.For(l.Language) is { Length: > 0 } name ? name : channel.Handle is { Length: > 0 } handle ? Localizer.Handle(handle) : "";

    public static string Title(Localizer l, Collaboration row) => row.Item?.Title.For(l.Language) ?? l["studio.collab.noItem"];

    /// <summary>"X invited you", or on a joined video "On X".</summary>
    public static string From(Localizer l, Collaboration row) =>
        l.Format(row.State == CollaborationState.Accepted ? "studio.collab.ownedBy" : "studio.collab.invitedBy", Localizer.Isolate(Name(l, row.OwnerChannel)));

    /// <summary>How long an invitation stays open, or null.</summary>
    public static string? Expires(Localizer l, Collaboration row, DateTimeOffset now)
    {
        if (row.State != CollaborationState.Waiting || row.ExpiresAt is not { } at) return null;
        var days = ChannelSettingsRules.DaysUntil(at, now);
        return days > 0 ? l.Plural("studio.move.expiresIn", days) : l["studio.move.expiresToday"];
    }

    public static string? Premieres(Localizer l, Collaboration row, DateTimeOffset now) =>
        row.Item?.ScheduledFor is { } at && at > now ? l.Format("studio.collab.premieres", l.DateTime(at)) : null;

    public static string Notice(Localizer l, CollaborationNotice notice) =>
        notice.Title is { } title ? l.Format(notice.Key, Localizer.Isolate(title.For(l.Language))) : l[notice.Key];

    /// <summary>A joined video's page on the website, or null while it can't be shown.</summary>
    public static string? Address(string webHost, string language, Collaboration row) =>
        row.Item is not { } item ? null : $"{webHost.TrimEnd('/')}/{language}/{(item.IsStream ? "live" : "video")}/{Uri.EscapeDataString(item.Id)}";

    /// <summary>"Can't be invited", and which channels of an upload.</summary>
    public static string NotInvited(Localizer l, IEnumerable<AlUmmahNow.Studio.Upload.CollaboratorPart> channels) =>
        l.Join(l["studio.collab.states.refused"], Names(l, channels.Select(channel => channel.NameFor(l.Language))));

    /// <summary>The names of channels in one line.</summary>
    public static string Names(Localizer l, IEnumerable<string> names) => string.Join(l.IsRtl ? "، " : ", ", names.Select(Localizer.Isolate));
}
