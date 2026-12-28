using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>The three comment lists of Studio → Comments (web <c>STUDIO_COMMENT_TABS</c>).</summary>
    public enum StudioCommentTab
    {
        Inbox,
        Held,
        Removed,
    }

    public enum StudioCommentKind
    {
        Video,
        Post,
    }

    /// <summary>One moderation action of <c>POST /api/channels/:id/comments/bulk</c> (web <c>STUDIO_COMMENT_ACTIONS</c>).</summary>
    public enum StudioCommentAction
    {
        Approve,
        Remove,
        Restore,
        Hold,
        Pin,
        Unpin,
        Heart,
        Unheart,

        /// <summary>Refuses the waiting new text of a public comment, which stays up with <see cref="StudioComment.PublicText"/>.</summary>
        DiscardEdit,
    }

    /// <summary>A comment on one of the channel's videos or posts, from the channel_comments index.</summary>
    public sealed class StudioComment
    {
        /// <summary>Most comments one bulk request may act on, and the largest list page (web <c>STUDIO_COMMENTS_BULK_MAX</c>).</summary>
        public const int BulkMax = 50;

        /// <summary>The web page's page size.</summary>
        public const int PageSize = 20;

        /// <summary>How long a removed comment stays restorable.</summary>
        public const int RemovedRetentionDays = 90;

        public string Id { get; set; } = "";
        public StudioCommentKind Kind { get; set; }
        public string TargetId { get; set; } = "";
        public string TargetTitle { get; set; } = "";
        public IReadOnlyDictionary<string, string> TargetTitleLocalized { get; set; } = new Dictionary<string, string>();
        public string TargetUrlPath { get; set; } = "";
        public string? ParentId { get; set; }
        public string Text { get; set; } = "";
        public DateTimeOffset? CreatedAt { get; set; }
        public string AuthorUserId { get; set; } = "";

        /// <summary>The channel it was written as, or null when written as the person.</summary>
        public string? AuthorChannelId { get; set; }
        public string AuthorName { get; set; } = "";
        public IReadOnlyDictionary<string, string> AuthorNameLocalized { get; set; } = new Dictionary<string, string>();
        public string? AuthorAvatarUrl { get; set; }

        /// <summary><c>published</c>, <c>held</c> or <c>removed</c>.</summary>
        public string Status { get; set; } = "published";

        /// <summary><c>moderation</c> (only the site's moderators can approve it), <c>channel_block</c>, or null (held for the channel).</summary>
        public string? HeldBy { get; set; }
        public bool IsPinned { get; set; }
        public bool IsHearted { get; set; }
        public int RepliesCount { get; set; }
        public bool HasChannelReply { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public string? RemovedByName { get; set; }

        /// <summary>Names the waiting <see cref="Text"/>: a decision counts only for the text it was made on.</summary>
        public string? TextVersion { get; set; }

        /// <summary>The comment is up and only its new <see cref="Text"/> waits: what everyone sees now.</summary>
        public string? PublicText { get; set; }

        public bool IsTopLevel => string.IsNullOrEmpty(ParentId);
        public bool HeldByModeration => string.Equals(HeldBy, "moderation", StringComparison.Ordinal);

        /// <summary><c>video:&lt;id&gt;</c> or <c>post:&lt;id&gt;</c>: the "Only comments on this" filter.</summary>
        public string TargetKey => (Kind == StudioCommentKind.Post ? "post:" : "video:") + TargetId;

        /// <summary>The title in <paramref name="language"/> when the creator wrote one, else the stored title.</summary>
        public string TitleIn(string language) =>
            TargetTitleLocalized.TryGetValue(language ?? "", out var t) && !string.IsNullOrWhiteSpace(t) ? t : TargetTitle;

        /// <summary>The author's name in <paramref name="language"/> when they have one, else their display name.</summary>
        public string AuthorIn(string language) =>
            AuthorNameLocalized.TryGetValue(language ?? "", out var n) && !string.IsNullOrWhiteSpace(n) ? n : AuthorName;

        public StudioComment With(Action<StudioComment> change)
        {
            var copy = (StudioComment)MemberwiseClone();
            change(copy);
            return copy;
        }

        internal static Dictionary<string, string> Localized(JsonElement e, string name)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? "";
                }
            }
            return map;
        }

        public static StudioComment Read(JsonElement e)
        {
            var author = e.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            var removedBy = e.TryGetProperty("removedBy", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
            return new StudioComment
            {
                Id = J.Str(e, "id") ?? "",
                Kind = string.Equals(J.Str(e, "kind"), "post", StringComparison.Ordinal) ? StudioCommentKind.Post : StudioCommentKind.Video,
                TargetId = J.Str(e, "targetId") ?? "",
                TargetTitle = J.Str(e, "targetTitle") ?? "",
                TargetTitleLocalized = Localized(e, "targetTitleLocalized"),
                TargetUrlPath = J.Str(e, "targetUrlPath") ?? "",
                ParentId = J.Str(e, "parentId"),
                Text = J.Str(e, "text") ?? "",
                CreatedAt = J.Date(e, "createdAt"),
                AuthorUserId = author.ValueKind == JsonValueKind.Object ? J.Str(author, "userId") ?? "" : "",
                AuthorChannelId = author.ValueKind == JsonValueKind.Object ? J.Str(author, "channelId") : null,
                AuthorName = author.ValueKind == JsonValueKind.Object ? J.Str(author, "displayName") ?? "" : "",
                AuthorNameLocalized = author.ValueKind == JsonValueKind.Object ? Localized(author, "displayNameLocalized") : new Dictionary<string, string>(),
                AuthorAvatarUrl = author.ValueKind == JsonValueKind.Object ? J.Str(author, "avatarUrl") : null,
                Status = J.Str(e, "status") ?? "published",
                HeldBy = J.Str(e, "heldBy"),
                IsPinned = J.Bool(e, "isPinned"),
                IsHearted = J.Bool(e, "isHearted"),
                RepliesCount = (int)J.Long(e, "repliesCount"),
                HasChannelReply = J.Bool(e, "hasChannelReply"),
                RemovedAt = J.Date(e, "removedAt"),
                RemovedByName = removedBy.ValueKind == JsonValueKind.Object ? J.Str(removedBy, "displayName") : null,
                TextVersion = J.Str(e, "textVersion"),
                PublicText = J.Str(e, "publicText"),
            };
        }
    }

    public sealed class StudioCommentQuery
    {
        public StudioCommentTab Tab { get; set; }
        public string? Search { get; set; }

        /// <summary><c>video:&lt;id&gt;</c> or <c>post:&lt;id&gt;</c>.</summary>
        public string? Target { get; set; }
        public bool NoReply { get; set; }
        public bool HasLink { get; set; }
        public string? Cursor { get; set; }
        public int Limit { get; set; } = StudioComment.PageSize;

        internal Dictionary<string, string> ToQuery()
        {
            var q = new Dictionary<string, string> { ["tab"] = StudioComments.TabKey(Tab) };
            if (!string.IsNullOrWhiteSpace(Search)) q["q"] = Search!.Trim();
            if (!string.IsNullOrEmpty(Target)) q["target"] = Target!;
            if (NoReply) q["noReply"] = "1";
            if (HasLink) q["hasLink"] = "1";
            if (!string.IsNullOrEmpty(Cursor)) q["cursor"] = Cursor!;
            q["limit"] = Math.Max(1, Math.Min(StudioComment.BulkMax, Limit)).ToString(CultureInfo.InvariantCulture);
            return q;
        }
    }

    public sealed class StudioCommentPage
    {
        public IReadOnlyList<StudioComment> Items { get; set; } = Array.Empty<StudioComment>();
        public string? NextCursor { get; set; }
        public int Total { get; set; }

        /// <summary>The channel's index is still being built: lists may be incomplete for a few minutes.</summary>
        public bool Indexing { get; set; }

        public static StudioCommentPage Read(JsonElement root) => new StudioCommentPage
        {
            Items = J.Array(root, "items").Select(StudioComment.Read).ToList(),
            NextCursor = J.Str(root, "nextCursor"),
            Total = (int)J.Long(root, "total"),
            Indexing = J.Bool(root, "indexing"),
        };
    }

    public sealed class StudioCommentSummary
    {
        public int Inbox { get; set; }
        public int Held { get; set; }
        public int Removed { get; set; }
        public IReadOnlyList<StudioComment> Recent { get; set; } = Array.Empty<StudioComment>();
        public bool Indexing { get; set; }

        public static StudioCommentSummary Read(JsonElement root) => new StudioCommentSummary
        {
            Inbox = (int)J.Long(root, "inbox"),
            Held = (int)J.Long(root, "held"),
            Removed = (int)J.Long(root, "removed"),
            Recent = J.Array(root, "recent").Select(StudioComment.Read).ToList(),
            Indexing = J.Bool(root, "indexing"),
        };
    }

    /// <summary>The text that waits now, after its writer changed the comment.</summary>
    public sealed class StudioCommentText
    {
        public StudioCommentText(string text, string? publicText, string? textVersion)
        {
            Text = text;
            PublicText = publicText;
            TextVersion = textVersion;
        }

        public string Text { get; }
        public string? PublicText { get; }
        public string? TextVersion { get; }

        internal static StudioCommentText? Read(JsonElement result) =>
            result.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.Object && J.Str(c, "text") is { } text
                ? new StudioCommentText(text, J.Str(c, "publicText"), J.Str(c, "textVersion"))
                : null;
    }

    /// <summary>One comment's outcome in a bulk action.</summary>
    public sealed class StudioCommentResult
    {
        public StudioCommentResult(string commentId, bool ok, string? error, StudioCommentText? current = null)
        {
            Current = current;
            CommentId = commentId;
            Ok = ok;
            Error = error;
        }

        public string CommentId { get; }
        public bool Ok { get; }

        /// <summary>e.g. <c>held_by_moderation</c>.</summary>
        public string? Error { get; }

        /// <summary>With <c>text_changed</c>: the text to decide on now. Nothing was done with the comment.</summary>
        public StudioCommentText? Current { get; }
    }

    /// <summary>Someone blocked from commenting on the channel (they aren't told).</summary>
    public sealed class StudioChannelBlock
    {
        public string UserId { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string? AvatarUrl { get; set; }
        public DateTimeOffset? BlockedAt { get; set; }

        public static StudioChannelBlock Read(JsonElement e) => new StudioChannelBlock
        {
            UserId = J.Str(e, "userId") ?? "",
            DisplayName = J.Str(e, "displayName") ?? "",
            AvatarUrl = J.Str(e, "avatarUrl"),
            BlockedAt = J.Date(e, "blockedAt"),
        };
    }

    /// <summary>
    /// Studio → Comments (web <c>lib/api/studio-comments.ts</c>): one inbox for the channel's video and post comments,
    /// moderation in bulk, channel blocks, and replies as the channel. Every route checks <c>comment.moderate</c>
    /// on the channel again; replying needs <c>channel.speak</c>.
    /// </summary>
    public interface IStudioCommentsApi
    {
        /// <summary><c>GET /api/channels/:id/comments</c></summary>
        Task<StudioCommentPage> ListCommentsAsync(string channelId, StudioCommentQuery query, CancellationToken cancellationToken = default);

        /// <summary><c>GET /api/channels/:id/comments/summary</c>: counts per list and the newest comments (Dashboard).</summary>
        Task<StudioCommentSummary> CommentSummaryAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary><c>POST /api/channels/:id/comments/bulk</c>: one action on 1 to 50 comments.</summary>
        Task<IReadOnlyList<StudioCommentResult>> ActOnCommentsAsync(string channelId, StudioCommentAction action, IReadOnlyList<StudioComment> comments, CancellationToken cancellationToken = default);

        /// <summary><c>GET /api/channels/:id/blocks</c></summary>
        Task<IReadOnlyList<StudioChannelBlock>> ListBlocksAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary><c>POST /api/channels/:id/blocks</c></summary>
        Task BlockAsync(string channelId, string userId, CancellationToken cancellationToken = default);

        /// <summary><c>DELETE /api/channels/:id/blocks/:userId</c></summary>
        Task UnblockAsync(string channelId, string userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Replies as the channel, one level deep (a reply to a reply goes under its top-level comment):
        /// <c>POST /api/videos/:id/comments</c> or <c>POST /api/community/channels/:channelId/posts/:postId/comments</c>.
        /// </summary>
        Task ReplyAsync(string channelId, StudioComment comment, string text, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reports a comment to the site's moderators: <c>POST /api/moderation/reports</c>. A second report of the same
        /// comment answers 409 (<see cref="StudioApiException.Status"/>).
        /// </summary>
        Task ReportAsync(string channelId, StudioComment comment, string reason, string? customReason, string? description, CancellationToken cancellationToken = default);
    }

    public static class StudioComments
    {
        public static readonly IReadOnlyList<StudioCommentTab> Tabs = new[] { StudioCommentTab.Inbox, StudioCommentTab.Held, StudioCommentTab.Removed };

        /// <summary>The report reasons, in the web form's order.</summary>
        public static readonly IReadOnlyList<string> ReportReasons = new[] { "child_safety", "inappropriate", "spam", "harassment", "copyright", "misinformation", "other" };

        /// <summary>Longest report details the web form takes.</summary>
        public const int MaxReportChars = 500;

        /// <summary>Longest reply the web form takes.</summary>
        public const int MaxReplyChars = 10000;

        public static string TabKey(StudioCommentTab tab) => tab switch
        {
            StudioCommentTab.Held => "held",
            StudioCommentTab.Removed => "removed",
            _ => "inbox",
        };

        public static string ActionKey(StudioCommentAction action) => action switch
        {
            StudioCommentAction.Approve => "approve",
            StudioCommentAction.Remove => "remove",
            StudioCommentAction.Restore => "restore",
            StudioCommentAction.Hold => "hold",
            StudioCommentAction.Pin => "pin",
            StudioCommentAction.Unpin => "unpin",
            StudioCommentAction.Heart => "heart",
            StudioCommentAction.DiscardEdit => "discard_edit",
            _ => "unheart",
        };

        public static string BulkBody(StudioCommentAction action, IEnumerable<StudioComment> comments)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("action", ActionKey(action));
                w.WriteStartArray("items");
                foreach (var c in comments)
                {
                    w.WriteStartObject();
                    w.WriteString("kind", c.Kind == StudioCommentKind.Post ? "post" : "video");
                    w.WriteString("targetId", c.TargetId);
                    w.WriteString("commentId", c.Id);
                    if (!string.IsNullOrEmpty(c.TextVersion)) w.WriteString("textVersion", c.TextVersion);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        internal static string Body(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                write(w);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    /// <summary><see cref="IStudioCommentsApi"/> over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioCommentsClient : IStudioCommentsApi
    {
        private readonly StudioHttpClient _http;

        public StudioCommentsClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Channel(string channelId) => "/api/channels/" + StudioHttpClient.Segment(channelId);

        private async Task<T> Json<T>(HttpMethod method, string path, string channelId, string? body, Func<JsonElement, T> read, IReadOnlyDictionary<string, string>? query, CancellationToken ct)
        {
            using var doc = await _http.SendJsonAsync(method, path, channelId, body, query, ct).ConfigureAwait(false);
            return read(doc.RootElement);
        }

        public Task<StudioCommentPage> ListCommentsAsync(string channelId, StudioCommentQuery query, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Channel(channelId) + "/comments", channelId, null, StudioCommentPage.Read, (query ?? new StudioCommentQuery()).ToQuery(), cancellationToken);

        public Task<StudioCommentSummary> CommentSummaryAsync(string channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Channel(channelId) + "/comments/summary", channelId, null, StudioCommentSummary.Read, null, cancellationToken);

        public Task<IReadOnlyList<StudioCommentResult>> ActOnCommentsAsync(string channelId, StudioCommentAction action, IReadOnlyList<StudioComment> comments, CancellationToken cancellationToken = default)
        {
            if (comments == null || comments.Count == 0) return Task.FromResult<IReadOnlyList<StudioCommentResult>>(Array.Empty<StudioCommentResult>());
            if (comments.Count > StudioComment.BulkMax) throw new ArgumentOutOfRangeException(nameof(comments), "At most 50 comments per request");
            return Json<IReadOnlyList<StudioCommentResult>>(HttpMethod.Post, Channel(channelId) + "/comments/bulk", channelId, StudioComments.BulkBody(action, comments),
                root => J.Array(root, "results").Select(r => new StudioCommentResult(J.Str(r, "commentId") ?? "", J.Bool(r, "ok"), J.Str(r, "error"), StudioCommentText.Read(r))).ToList(),
                null, cancellationToken);
        }

        public Task<IReadOnlyList<StudioChannelBlock>> ListBlocksAsync(string channelId, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<StudioChannelBlock>>(HttpMethod.Get, Channel(channelId) + "/blocks", channelId, null,
                root => J.Array(root, "items").Select(StudioChannelBlock.Read).ToList(), null, cancellationToken);

        public async Task BlockAsync(string channelId, string userId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Post, Channel(channelId) + "/blocks", channelId, StudioComments.Body(w => w.WriteString("userId", userId)), null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task UnblockAsync(string channelId, string userId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, Channel(channelId) + "/blocks/" + StudioHttpClient.Segment(userId), channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task ReplyAsync(string channelId, StudioComment comment, string text, CancellationToken cancellationToken = default)
        {
            if (comment == null) throw new ArgumentNullException(nameof(comment));
            var body = (text ?? "").Trim();
            if (body.Length == 0) throw new ArgumentException("A reply needs text", nameof(text));
            var parentId = string.IsNullOrEmpty(comment.ParentId) ? comment.Id : comment.ParentId!;
            string path;
            string json;
            if (comment.Kind == StudioCommentKind.Video)
            {
                path = "/api/videos/" + StudioHttpClient.Segment(comment.TargetId) + "/comments";
                json = StudioComments.Body(w => { w.WriteString("text", body); w.WriteString("parentCommentId", parentId); });
            }
            else
            {
                path = "/api/community/channels/" + StudioHttpClient.Segment(channelId) + "/posts/" + StudioHttpClient.Segment(comment.TargetId) + "/comments";
                json = StudioComments.Body(w => { w.WriteString("content", body); w.WriteString("parentCommentId", parentId); });
            }
            (await _http.SendJsonAsync(HttpMethod.Post, path, channelId, json, null, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task ReportAsync(string channelId, StudioComment comment, string reason, string? customReason, string? description, CancellationToken cancellationToken = default)
        {
            if (comment == null) throw new ArgumentNullException(nameof(comment));
            var json = StudioComments.Body(w =>
            {
                w.WriteString("entityType", "comment");
                w.WriteString("entityId", comment.Id);
                w.WriteString("reason", reason);
                // The server has one free text: the person's own reason comes first in it
                var details = string.Join("\n", new[] { customReason, description }.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0));
                if (details.Length > 0) w.WriteString("description", details);
            });
            (await _http.SendJsonAsync(HttpMethod.Post, "/api/moderation/reports", channelId, json, null, cancellationToken).ConfigureAwait(false)).Dispose();
        }
    }
}
