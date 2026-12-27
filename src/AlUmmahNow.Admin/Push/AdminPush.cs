using System.Text.Json;

namespace AlUmmahNow.Admin.Push;

/// <summary>What a toast or deep link asks the app to do.</summary>
public enum PushAction { Open, Claim, Queue, Page }

public sealed class PushActivation
{
    /// <summary>The staff's other alerts (AlUmmahNow <c>staffToastXml</c>): reports, the site, costs, approvals.</summary>
    private static readonly string[] StaffPages = { "/moderation", "/status", "/costs", "/approvals" };

    private PushActivation(PushAction action, string reviewId = "", string page = "")
    {
        Action = action;
        ReviewId = reviewId;
        Page = page;
    }

    public PushAction Action { get; }

    /// <summary>The review of <see cref="PushAction.Open"/> and <see cref="PushAction.Claim"/>.</summary>
    public string ReviewId { get; }

    /// <summary>The path of <see cref="PushAction.Page"/> on the admin site: the app has the review queue only.</summary>
    public string Page { get; }

    /// <summary><see cref="Page"/> on <paramref name="adminSite"/>.</summary>
    public Uri PageOn(Uri adminSite) => new(adminSite, Page);

    /// <summary>
    /// The WNS toast (AlUmmahNow #1286 <c>reviewToastXml</c>): buttons send <c>open:&lt;id&gt;</c> and
    /// <c>claim:&lt;id&gt;</c>, the toast body launches <c>/moderation/review/&lt;id&gt;</c>, and their
    /// header sends <c>review-queue</c>. A staff alert launches its page. Anything else is ignored.
    /// </summary>
    public static PushActivation? Parse(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return null;
        var a = arguments.Trim();
        if (a.StartsWith("open:", StringComparison.Ordinal)) return Make(PushAction.Open, a.Substring(5));
        if (a.StartsWith("claim:", StringComparison.Ordinal)) return Make(PushAction.Claim, a.Substring(6));
        if (a == "review-queue") return new PushActivation(PushAction.Queue);
        if (StaffPages.Contains(a)) return new PushActivation(PushAction.Page, page: a);
        const string path = "/moderation/review/";
        if (a.StartsWith(path, StringComparison.Ordinal)) return Make(PushAction.Open, a.Substring(path.Length));
        return null;
    }

    private static PushActivation? Make(PushAction action, string id) => IsReviewId(id) ? new PushActivation(action, id) : null;

    /// <summary>Review ids are short opaque tokens; nothing with a path, query or scheme.</summary>
    public static bool IsReviewId(string id) =>
        id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>
/// The review an alert asked for, held while the app is locked, signed out or still starting: a tap can start the app.
/// </summary>
public sealed class PendingReview
{
    private string? _id;

    public void Ask(string reviewId) => _id = reviewId;

    /// <summary>The review to open now, once; null while the app is not <paramref name="ready"/> or none was asked for.</summary>
    public string? Take(bool ready)
    {
        if (!ready) return null;
        var id = _id;
        _id = null;
        return id;
    }

    /// <summary>Another person signs in: the last one's alert is not theirs.</summary>
    public void Forget() => _id = null;
}

/// <summary>The raw WNS notification that removes an alert claimed or decided elsewhere.</summary>
public sealed class PushClear
{
    public PushClear(string reviewId, string tag, string group)
    {
        ReviewId = reviewId;
        Tag = tag;
        Group = group;
    }

    public string ReviewId { get; }
    public string Tag { get; }
    public string Group { get; }

    public const string ReviewGroup = "review";

    /// <summary><c>{"kind":"review_clear","reviewId":"…","tag":"…","group":"review"}</c>; null for anything else.</summary>
    public static PushClear? Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("kind", out var kind) || kind.GetString() != "review_clear") return null;
            var id = root.TryGetProperty("reviewId", out var r) ? r.GetString() : null;
            if (id == null || !PushActivation.IsReviewId(id)) return null;
            var tag = root.TryGetProperty("tag", out var t) ? t.GetString() : null;
            var group = root.TryGetProperty("group", out var g) ? g.GetString() : null;
            return new PushClear(id, string.IsNullOrEmpty(tag) ? Tag16(id) : tag!, string.IsNullOrEmpty(group) ? ReviewGroup : group!);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The server's toast tag: first 16 hex digits of SHA-256(review id) (WNS tags are ≤ 16 chars).</summary>
    public static string Tag16(string reviewId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(reviewId));
        return Convert.ToHexString(hash).ToLowerInvariant().Substring(0, 16);
    }
}

public enum PushState { NotConfigured, Off, Registering, Registered, Failed }
