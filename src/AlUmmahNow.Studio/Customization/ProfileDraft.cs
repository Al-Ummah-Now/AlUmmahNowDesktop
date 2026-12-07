using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Customization;

/// <summary>
/// What Customization → Profile edits (web channelDraft.ts): the names and descriptions in both languages, the handle,
/// the About details, the pictures and the offline-downloads default.
/// </summary>
public sealed record ProfileDraft
{
    public const int MaxLinks = 10;
    public const int MaxLinkTitle = 50;
    public const int MaxLinkUrl = 500;

    private static readonly Regex EmailPattern = new(@"^[^\s@]+@[^\s@]+\.[^\s@]+\z", RegexOptions.CultureInvariant);

    public string NameEn { get; init; } = "";
    public string NameAr { get; init; } = "";
    public string DescriptionEn { get; init; } = "";
    public string DescriptionAr { get; init; } = "";
    public string Handle { get; init; } = "";
    public IReadOnlyList<ChannelLink> Links { get; init; } = Array.Empty<ChannelLink>();
    public string ContactEmail { get; init; } = "";
    public string Location { get; init; } = "";
    public string AvatarUrl { get; init; } = "";
    public string CoverUrl { get; init; } = "";
    public bool DefaultAllowDownloads { get; init; } = true;

    public static ProfileDraft From(ChannelProfile c) => new()
    {
        NameEn = ChannelProfile.EnglishOf(c.Name, c.NameLocalized),
        NameAr = c.NameLocalized.TryGetValue("ar", out var nameAr) ? nameAr : "",
        DescriptionEn = ChannelProfile.EnglishOf(c.Description, c.DescriptionLocalized),
        DescriptionAr = c.DescriptionLocalized.TryGetValue("ar", out var descriptionAr) ? descriptionAr : "",
        Handle = c.Handle ?? "",
        Links = c.Links.ToList(),
        ContactEmail = c.ContactEmail ?? "",
        Location = c.Location ?? "",
        AvatarUrl = c.AvatarUrl ?? "",
        CoverUrl = c.CoverUrl ?? "",
        DefaultAllowDownloads = c.DefaultAllowDownloads != false,
    };

    /// <summary>The fields that differ from <paramref name="saved"/>, as the web names them.</summary>
    public static IReadOnlyList<string> Changed(ProfileDraft saved, ProfileDraft draft)
    {
        var changed = new List<string>();
        if (draft.NameEn.Trim() != saved.NameEn.Trim()) changed.Add("nameEn");
        if (draft.NameAr.Trim() != saved.NameAr.Trim()) changed.Add("nameAr");
        if (draft.DescriptionEn.Trim() != saved.DescriptionEn.Trim()) changed.Add("descriptionEn");
        if (draft.DescriptionAr.Trim() != saved.DescriptionAr.Trim()) changed.Add("descriptionAr");
        var handle = ChannelHandles.Normalize(draft.Handle);
        // An emptied field keeps the current handle: no change
        if (handle != saved.Handle && !(handle.Length == 0 && saved.Handle.Length > 0)) changed.Add("handle");
        if (!CleanLinks(draft.Links).SequenceEqual(CleanLinks(saved.Links))) changed.Add("links");
        if (draft.ContactEmail.Trim() != saved.ContactEmail.Trim()) changed.Add("contactEmail");
        if (draft.Location.Trim() != saved.Location.Trim()) changed.Add("location");
        if (draft.DefaultAllowDownloads != saved.DefaultAllowDownloads) changed.Add("defaultAllowDownloads");
        return changed;
    }

    /// <summary>The links that are filled in, trimmed (empty rows are dropped).</summary>
    public static IReadOnlyList<ChannelLink> CleanLinks(IEnumerable<ChannelLink> links) =>
        links.Where(l => l.Title.Trim().Length > 0 || l.Url.Trim().Length > 0).Select(l => new ChannelLink(l.Title.Trim(), l.Url.Trim())).ToList();

    /// <summary>A title (≤ 50) and an http(s) address (≤ 500).</summary>
    public static bool IsValidLink(ChannelLink link)
    {
        var title = link.Title.Trim();
        var url = link.Url.Trim();
        if (title.Length == 0 || url.Length == 0 || title.Length > MaxLinkTitle || url.Length > MaxLinkUrl) return false;
        return Uri.TryCreate(url, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>A row being filled in that is not a valid link yet.</summary>
    public static bool IsIncompleteLink(ChannelLink link) => (link.Title.Trim().Length > 0 || link.Url.Trim().Length > 0) && !IsValidLink(link);

    public static bool IsValidContactEmail(string email) => email.Trim().Length == 0 || EmailPattern.IsMatch(email.Trim());

    public bool HasName => NameEn.Trim().Length > 0 || NameAr.Trim().Length > 0;
}
