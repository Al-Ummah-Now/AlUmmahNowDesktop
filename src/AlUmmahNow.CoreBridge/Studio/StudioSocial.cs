using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Studio → Social (wiki AUN-SOCIAL, SOC-1), the rules web Studio and the sender share
    /// (<c>packages/shared-types/src/social.ts</c>): networks, events, formats, post text templates, and how each network
    /// counts and cuts a post. The preview on the Post text card is composed by this code, as the web composes it.
    /// </summary>
    public static class SocialRules
    {
        public static readonly IReadOnlyList<string> Networks = new[] { "x", "telegram", "bluesky", "mastodon" };

        /// <summary>What a rule reacts to: a video, a Short, a live stream that starts, a community post.</summary>
        public static readonly IReadOnlyList<string> Events = new[] { "video", "short", "live", "post" };

        public static readonly IReadOnlyList<string> Languages = new[] { "en", "ar" };

        public static readonly IReadOnlyList<string> FeedKinds = new[] { "all", "videos", "shorts", "posts", "live" };

        public static readonly IReadOnlyList<string> WebhookEvents = new[] { "video.published", "short.published", "live.started", "post.published" };

        public static readonly IReadOnlyList<string> FailureReasons = new[]
        {
            "paused_by_admin", "no_longer_public", "reconnect_needed", "video_too_long", "video_too_large", "video_not_available", "network_not_configured", "generic",
        };

        public static readonly IReadOnlyList<string> TemplateFields = new[] { "title", "channel", "url", "text" };

        /// <summary>The longest template the API accepts.</summary>
        public const int TemplateMax = 1000;

        /// <summary>Webhooks a channel may have when the overview does not say.</summary>
        public const int MaxWebhooks = 5;

        /// <summary>How long a Telegram connect code works.</summary>
        public const int TelegramCodeMinutes = 30;

        /// <summary>A video or a Short may go out as the video itself or as a link; a live stream and a post only as a link.</summary>
        public static IReadOnlyList<string> FormatsFor(string socialEvent) =>
            socialEvent == "video" || socialEvent == "short" ? new[] { "video", "link" } : new[] { "link" };

        /// <summary>A new rule's format: the video itself wherever there is one.</summary>
        public static string DefaultFormat(string socialEvent) => FormatsFor(socialEvent)[0];

        public static string DefaultTemplate(string socialEvent) => socialEvent == "post" ? "{text}\n\n{url}" : "{title}\n\n{url}";

        /// <summary>The placeholders each kind of post can use, in the order the web's chips show them.</summary>
        public static IReadOnlyList<string> FieldsFor(string socialEvent) =>
            socialEvent == "post" ? new[] { "text", "title", "channel", "url" } : new[] { "title", "channel", "url" };

        /// <summary>The translation key of a webhook event ("video.published" → "video_published").</summary>
        public static string WebhookEventKey(string webhookEvent) => (webhookEvent ?? "").Replace('.', '_');

        private static readonly Regex Placeholder = new Regex(@"\{(title|channel|url|text)\}", RegexOptions.CultureInvariant);
        private static readonly Regex AnyPlaceholder = new Regex(@"\{([a-z_]+)\}", RegexOptions.CultureInvariant);
        private static readonly Regex SpaceBeforeBreak = new Regex(@"[ \t]+\n", RegexOptions.CultureInvariant);
        private static readonly Regex ManyBreaks = new Regex(@"\n{3,}", RegexOptions.CultureInvariant);
        private static readonly Regex Url = new Regex(@"https?://[^\s]+", RegexOptions.CultureInvariant);

        /// <summary>Fills the placeholders and tidies the blank lines, as the sender does.</summary>
        public static string RenderTemplate(string template, IReadOnlyDictionary<string, string> values)
        {
            var output = Placeholder.Replace(template ?? "", m => values.TryGetValue(m.Groups[1].Value, out var v) ? v ?? "" : "");
            return Tidy(output);
        }

        private static string Tidy(string text) => ManyBreaks.Replace(SpaceBeforeBreak.Replace(text, "\n"), "\n\n").Trim();

        /// <summary>What is wrong with a template: <c>empty</c>, <c>too_long</c>, <c>unknown_field</c>, <c>text_only_for_posts</c>.</summary>
        public static IReadOnlyList<string> TemplateProblems(string socialEvent, string body)
        {
            body = body ?? "";
            var problems = new List<string>();
            if (body.Trim().Length == 0) problems.Add("empty");
            if (body.Length > TemplateMax) problems.Add("too_long");
            if (AnyPlaceholder.Matches(body).Cast<Match>().Any(m => !TemplateFields.Contains(m.Groups[1].Value))) problems.Add("unknown_field");
            if (socialEvent != "post" && body.Contains("{text}")) problems.Add("text_only_for_posts");
            return problems;
        }

        /// <summary>How a network counts a post (spec §6.3, checked 2026-11-09).</summary>
        public enum CountRule
        {
            XWeighted,
            Graphemes,
            CharsUrl23,
            Chars,
        }

        public sealed class NetworkRule
        {
            public NetworkRule(CountRule count, int maxText, int maxCaption)
            {
                Count = count;
                MaxText = maxText;
                MaxCaption = maxCaption;
            }

            public CountRule Count { get; }
            public int MaxText { get; }
            public int MaxCaption { get; }
        }

        public static NetworkRule RuleFor(string network)
        {
            switch (network)
            {
                case "x": return new NetworkRule(CountRule.XWeighted, 280, 280);
                case "telegram": return new NetworkRule(CountRule.Chars, 4096, 1024);
                case "bluesky": return new NetworkRule(CountRule.Graphemes, 300, 300);
                default: return new NetworkRule(CountRule.CharsUrl23, 500, 500);
            }
        }

        private static List<string> Graphemes(string text)
        {
            var list = new List<string>();
            var e = StringInfo.GetTextElementEnumerator(text ?? "");
            while (e.MoveNext()) list.Add((string)e.Current);
            return list;
        }

        private static IEnumerable<int> CodePoints(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    yield return char.ConvertToUtf32(text[i], text[i + 1]);
                    i++;
                }
                else yield return text[i];
            }
        }

        /// <summary>Unicode Extended_Pictographic (the ranges emoji come from), which .NET regex has no class for.</summary>
        private static bool IsPictographic(int cp) =>
            cp == 0x00A9 || cp == 0x00AE || cp == 0x203C || cp == 0x2049 || cp == 0x2122 || cp == 0x2139
            || (cp >= 0x2194 && cp <= 0x2199) || cp == 0x21A9 || cp == 0x21AA || (cp >= 0x231A && cp <= 0x23FF)
            || cp == 0x24C2 || (cp >= 0x25AA && cp <= 0x25FE) || (cp >= 0x2600 && cp <= 0x27BF) || cp == 0x2934 || cp == 0x2935
            || (cp >= 0x2B05 && cp <= 0x2B55) || cp == 0x3030 || cp == 0x303D || cp == 0x3297 || cp == 0x3299
            || (cp >= 0x1F000 && cp <= 0x1FFFD && !(cp >= 0x1F1E6 && cp <= 0x1F1FF) && !(cp >= 0x1F3FB && cp <= 0x1F3FF));

        /// <summary>Removes each URL once, as the web's <c>rest.replace(m, '')</c> does, and counts them.</summary>
        private static string WithoutUrls(string text, out int urls)
        {
            urls = 0;
            var rest = text;
            foreach (Match m in Url.Matches(text))
            {
                urls++;
                var at = rest.IndexOf(m.Value, StringComparison.Ordinal);
                if (at >= 0) rest = rest.Remove(at, m.Value.Length);
            }
            return rest;
        }

        /// <summary>X's weighted length: a URL is 23, an emoji 2, CJK and most scripts above U+10FF 2, the rest 1.</summary>
        public static int XWeightedLength(string text)
        {
            var rest = WithoutUrls(text ?? "", out var urls);
            var length = urls * 23;
            foreach (var g in Graphemes(rest))
            {
                if (CodePoints(g).Any(IsPictographic))
                {
                    length += 2;
                    continue;
                }
                foreach (var cp in CodePoints(g))
                {
                    var light = cp <= 4351 || (cp >= 8192 && cp <= 8205) || (cp >= 8208 && cp <= 8223) || (cp >= 8242 && cp <= 8247);
                    length += light ? 1 : 2;
                }
            }
            return length;
        }

        public static int MeasureText(CountRule rule, string text)
        {
            text = text ?? "";
            switch (rule)
            {
                case CountRule.XWeighted:
                    return XWeightedLength(text);
                case CountRule.Graphemes:
                    return Graphemes(text).Count;
                case CountRule.CharsUrl23:
                    var rest = WithoutUrls(text, out var urls);
                    return urls * 23 + CodePoints(rest).Count();
                default:
                    return text.Length;
            }
        }

        /// <summary>Cuts the text to <paramref name="max"/>, keeping the last link whole after "…".</summary>
        public static string FitText(CountRule rule, string text, int max)
        {
            if (MeasureText(rule, text) <= max) return text;
            var links = Url.Matches(text).Cast<Match>().Select(m => m.Value).ToList();
            var link = links.Count > 0 ? links[links.Count - 1] : null;
            var at = link != null ? text.LastIndexOf(link, StringComparison.Ordinal) : -1;
            var before = link != null ? text.Substring(0, at) : text;
            var after = link != null ? text.Substring(at + link.Length) : "";
            var parts = Graphemes(before.TrimEnd());
            var sep = link != null ? "\n\n" : "";
            while (parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
                var candidate = (string.Concat(parts).TrimEnd() + "…" + sep + (link ?? "") + after).Trim();
                if (MeasureText(rule, candidate) <= max) return candidate;
            }
            var fallback = link ?? string.Concat(Graphemes(text).Take(max));
            return fallback.Length > max * 4 ? fallback.Substring(0, Math.Max(0, max * 4)) : fallback;
        }

        public static string StripUrls(string text) => Tidy(Url.Replace(text ?? "", ""));

        /// <summary>The post a network receives: the template filled in, links dropped from an X video post without a link, cut to fit.</summary>
        public static SocialPostText ComposePostText(string template, IReadOnlyDictionary<string, string> values, string network, string socialEvent, string format, bool includeLink, int? limit = null)
        {
            var rule = RuleFor(network);
            var text = RenderTemplate(template, values);
            var asVideo = format == "video" && (socialEvent == "video" || socialEvent == "short");
            if (asVideo && network == "x" && !includeLink) text = StripUrls(text);
            if (text.Trim().Length == 0) text = values.TryGetValue("title", out var title) ? title ?? "" : "";
            var max = limit is int own && own > 0 ? own : asVideo ? rule.MaxCaption : rule.MaxText;
            var fitted = FitText(rule.Count, text, max);
            return new SocialPostText(fitted, MeasureText(rule.Count, fitted), max, MeasureText(rule.Count, text), fitted != text);
        }

        /// <summary>A delivery's stored error → the reason Studio explains it with.</summary>
        public static string FailureReason(string? error)
        {
            if (string.IsNullOrEmpty(error)) return "generic";
            var head = error!.Split(':')[0].Trim();
            if (FailureReasons.Contains(head)) return head;
            if (head == "auth" || Regex.IsMatch(error, @"\bHTTP 401\b")) return "reconnect_needed";
            if (Regex.IsMatch(error, @"^media is \d+ MB\b")) return "video_too_large";
            return "generic";
        }

        /// <summary>Whether posting a link instead of the video fixes the failure.</summary>
        public static bool LinkFixes(string? error)
        {
            var reason = FailureReason(error);
            return reason == "video_too_long" || reason == "video_too_large" || reason == "video_not_available";
        }

        /// <summary>The preview tabs: one per connected network (site order); the network's first account decides its format.</summary>
        public static IReadOnlyList<SocialPreviewTarget> PreviewTargets(IEnumerable<SocialAccount> accounts, string socialEvent)
        {
            var list = accounts.ToList();
            var targets = new List<SocialPreviewTarget>();
            foreach (var network in Networks)
            {
                var account = list.FirstOrDefault(a => a.Network == network);
                if (account == null) continue;
                var rule = account.Rules.FirstOrDefault(r => r.Event == socialEvent);
                targets.Add(new SocialPreviewTarget(network, rule?.Format ?? DefaultFormat(socialEvent), rule?.IncludeLink == true, account.MaxChars));
            }
            return targets;
        }

        /// <summary>The placeholder values: the channel's newest item of the kind, else a sample titled <paramref name="sampleTitle"/>.</summary>
        public static IReadOnlyDictionary<string, string> PreviewValues(string socialEvent, string language, SocialPreview? preview, string sampleTitle, out bool fromSample)
        {
            var channel = preview != null && preview.Channel.TryGetValue(language, out var c) ? c : "";
            if (preview != null && preview.Items.TryGetValue(socialEvent, out var item))
            {
                fromSample = false;
                var title = item.Title.TryGetValue(language, out var t) ? t : "";
                var side = item.ByLanguage.TryGetValue(language, out var own) ? own : null;
                return new Dictionary<string, string>
                {
                    ["title"] = title,
                    ["channel"] = channel,
                    ["url"] = item.Url.TryGetValue(language, out var u) ? u : "",
                    ["text"] = side?.Text ?? item.Text ?? title,
                };
            }
            fromSample = true;
            return new Dictionary<string, string>
            {
                ["title"] = sampleTitle,
                ["channel"] = channel,
                ["url"] = preview != null && preview.ChannelUrl.TryGetValue(language, out var cu) ? cu : "",
                ["text"] = sampleTitle,
            };
        }

        /// <summary>How many images the newest post goes out with (its cards or photos); none for a sample or another kind.</summary>
        public static int PreviewImageCount(string socialEvent, string language, SocialPreview? preview, bool fromSample)
        {
            if (socialEvent != "post" || fromSample || preview == null || !preview.Items.TryGetValue("post", out var item)) return 0;
            return item.ByLanguage.TryGetValue(language, out var side) && side.Images is int own ? own : item.Images;
        }

        /// <summary>
        /// The picture the network shows with the post, and where (as the sender posts it, wiki AUN-SOCIAL "The cover goes
        /// with the post"): a native video shows its own frame; Telegram sends the cover as a photo with the text as its
        /// caption, or the photo alone and the text as a reply when longer than a caption (1,024), else its link preview of
        /// the page; Bluesky uploads a link card with the cover; X and Mastodon build a card from the page's link preview.
        /// </summary>
        /// <param name="text">The text as composed for the target.</param>
        /// <param name="url">The link the text would carry ({url} filled in).</param>
        public static SocialPreviewShape PreviewShape(SocialPreviewTarget target, string socialEvent, string language, string text, string url, SocialPreview? preview, bool fromSample)
        {
            if (target.Format == "video" && (socialEvent == "video" || socialEvent == "short")) return new SocialPreviewShape(SocialPreviewShape.Video);
            SocialPreviewItem? item = null;
            if (!fromSample) preview?.Items.TryGetValue(socialEvent, out item);
            SocialPreviewSide? side = null;
            if (item != null) item.ByLanguage.TryGetValue(language, out side);
            var cover = fromSample ? null : NonEmpty(side?.Cover ?? item?.Cover);
            string? card = null;
            if (fromSample) { if (preview != null && preview.ChannelCard.TryGetValue(language, out var cc)) card = cc; }
            else if ((side?.Card ?? item?.Card) is { } cards && cards.TryGetValue(language, out var c)) card = c;
            card = NonEmpty(card);
            if (PreviewImageCount(socialEvent, language, preview, fromSample) > 0) return new SocialPreviewShape(SocialPreviewShape.Images, cover);
            var hasLink = url.Length > 0 && text.Contains(url);
            if (target.Network == "telegram")
            {
                if (cover != null)
                {
                    var rule = RuleFor("telegram");
                    var length = MeasureText(rule.Count, text.Trim());
                    return new SocialPreviewShape(SocialPreviewShape.Photo, cover, length > rule.MaxCaption, length, rule.MaxCaption);
                }
                return hasLink ? new SocialPreviewShape(SocialPreviewShape.PageCard, card) : new SocialPreviewShape(SocialPreviewShape.None);
            }
            if (!hasLink) return new SocialPreviewShape(SocialPreviewShape.None);
            return target.Network == "bluesky" ? new SocialPreviewShape(SocialPreviewShape.UploadedCard, cover) : new SocialPreviewShape(SocialPreviewShape.PageCard, card);
        }

        private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    public sealed class SocialPostText
    {
        public SocialPostText(string text, int length, int limit, int fullLength, bool cut)
        {
            Text = text;
            Length = length;
            Limit = limit;
            FullLength = fullLength;
            Cut = cut;
        }

        public string Text { get; }
        public int Length { get; }
        public int Limit { get; }
        public int FullLength { get; }
        public bool Cut { get; }
    }

    /// <summary>The picture a network shows with the post (<see cref="SocialRules.PreviewShape"/>).</summary>
    public sealed class SocialPreviewShape
    {
        /// <summary>Posted as the video itself: the network shows its own frame from it.</summary>
        public const string Video = "video";
        /// <summary>A post with cards or photos: its first image, the rest in order.</summary>
        public const string Images = "images";
        /// <summary>Telegram: the cover as a photo, the text its caption (or a reply after it).</summary>
        public const string Photo = "photo";
        /// <summary>Bluesky: a link card with the cover, uploaded with the post.</summary>
        public const string UploadedCard = "uploadedCard";
        /// <summary>The card a network builds from the page's own link preview (its og:image).</summary>
        public const string PageCard = "pageCard";
        /// <summary>No picture: the text has no link.</summary>
        public const string None = "none";

        public SocialPreviewShape(string kind, string? image = null, bool reply = false, int captionLength = 0, int captionLimit = 0)
        {
            Kind = kind;
            Image = image;
            Reply = reply;
            CaptionLength = captionLength;
            CaptionLimit = captionLimit;
        }

        public string Kind { get; }

        /// <summary>The picture's URL; null when there is none to show (the note still says how the network carries it).</summary>
        public string? Image { get; }

        /// <summary>Photo: the text is longer than a caption, so the photo goes alone and the text follows as a reply.</summary>
        public bool Reply { get; }

        public int CaptionLength { get; }
        public int CaptionLimit { get; }
    }

    public sealed class SocialPreviewTarget
    {
        public SocialPreviewTarget(string network, string format, bool includeLink, int? limit)
        {
            Network = network;
            Format = format;
            IncludeLink = includeLink;
            Limit = limit;
        }

        public string Network { get; }
        public string Format { get; }
        public bool IncludeLink { get; }

        /// <summary>The account's own limit (a Mastodon server's), when known.</summary>
        public int? Limit { get; }
    }

    /// <summary>What one account posts for one kind of item.</summary>
    public sealed class SocialRule
    {
        public SocialRule(string socialEvent, bool enabled, string format, bool includeLink)
        {
            Event = socialEvent;
            Enabled = enabled;
            Format = format;
            IncludeLink = includeLink;
        }

        public string Event { get; }
        public bool Enabled { get; }
        public string Format { get; }
        public bool IncludeLink { get; }

        public SocialRule With(bool? enabled = null, string? format = null, bool? includeLink = null) =>
            new SocialRule(Event, enabled ?? Enabled, format ?? Format, includeLink ?? IncludeLink);

        internal static SocialRule Read(JsonElement e) =>
            new SocialRule(J.Str(e, "event") ?? "", J.Bool(e, "enabled"), J.Str(e, "format") ?? "link", J.Bool(e, "includeLink"));
    }

    /// <summary>A channel's connected account, as Studio sees it (never a token).</summary>
    public sealed class SocialAccount
    {
        public string Id { get; set; } = "";
        public string Network { get; set; } = "";
        public string Handle { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string? Instance { get; set; }
        public string? ProfileUrl { get; set; }
        public string Language { get; set; } = "en";

        /// <summary><c>active</c>, <c>needs_reconnect</c>, <c>revoked</c> or <c>suspended</c>.</summary>
        public string Status { get; set; } = "active";

        public string? StatusReason { get; set; }
        public DateTimeOffset? ConnectedAt { get; set; }
        public IReadOnlyList<SocialRule> Rules { get; set; } = Array.Empty<SocialRule>();
        public int? MaxChars { get; set; }

        public bool IsActive => Status == "active";

        public SocialRule? RuleFor(string socialEvent) => Rules.FirstOrDefault(r => r.Event == socialEvent);

        /// <summary>All four rules, the missing ones off, with <paramref name="socialEvent"/>'s changed (the web's <c>setRule</c>).</summary>
        public IReadOnlyList<SocialRule> RulesWith(string socialEvent, bool? enabled = null, string? format = null, bool? includeLink = null) =>
            SocialRules.Events.Select(e =>
            {
                var r = RuleFor(e) ?? new SocialRule(e, false, SocialRules.DefaultFormat(e), false);
                return e == socialEvent ? r.With(enabled, format, includeLink) : r;
            }).ToList();

        public SocialAccount Copy() => (SocialAccount)MemberwiseClone();

        internal static SocialAccount Read(JsonElement e) => new SocialAccount
        {
            Id = J.Str(e, "id") ?? "",
            Network = J.Str(e, "network") ?? "",
            Handle = J.Str(e, "handle") ?? "",
            DisplayName = J.Str(e, "displayName") ?? "",
            Instance = J.Str(e, "instance"),
            ProfileUrl = J.Str(e, "profileUrl"),
            Language = J.Str(e, "language") == "ar" ? "ar" : "en",
            Status = J.Str(e, "status") ?? "active",
            StatusReason = J.Str(e, "statusReason"),
            ConnectedAt = J.Date(e, "connectedAt"),
            Rules = J.Array(e, "rules").Select(SocialRule.Read).ToList(),
            MaxChars = J.NumOrNull(e, "maxChars") is double n && n > 0 ? (int)n : (int?)null,
        };
    }

    /// <summary>One post (or try) to a network.</summary>
    public sealed class SocialDelivery
    {
        public string Id { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string Network { get; set; } = "";
        public string Handle { get; set; } = "";
        public string Event { get; set; } = "";
        public string EntityId { get; set; } = "";
        public string? EntityTitle { get; set; }
        public string Format { get; set; } = "link";

        /// <summary><c>queued</c>, <c>sending</c>, <c>sent</c>, <c>failed</c>, <c>blocked</c> or <c>cancelled</c>.</summary>
        public string Status { get; set; } = "queued";

        public int Attempts { get; set; }
        public string? Error { get; set; }
        public string? RemoteUrl { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }

        public bool IsFailed => Status == "failed" || Status == "blocked";

        public SocialDelivery Copy() => (SocialDelivery)MemberwiseClone();

        /// <summary>
        /// A post held by the site's own cap (<c>x_budget_reached</c>, sent by servers that still name it) only waits:
        /// people are never told about site limits.
        /// </summary>
        private static bool WaitsForSite(JsonElement e) => J.Str(e, "error")?.Split(':')[0].Trim() == "x_budget_reached";

        internal static SocialDelivery Read(JsonElement e) => new SocialDelivery
        {
            Id = J.Str(e, "id") ?? "",
            AccountId = J.Str(e, "accountId") ?? "",
            Network = J.Str(e, "network") ?? "",
            Handle = J.Str(e, "handle") ?? "",
            Event = J.Str(e, "event") ?? "",
            EntityId = J.Str(e, "entityId") ?? "",
            EntityTitle = J.Str(e, "entityTitle"),
            Format = J.Str(e, "format") ?? "link",
            Status = WaitsForSite(e) ? "queued" : J.Str(e, "status") ?? "queued",
            Attempts = (int)J.Long(e, "attempts"),
            Error = WaitsForSite(e) ? null : J.Str(e, "error"),
            RemoteUrl = J.Str(e, "remoteUrl"),
            CreatedAt = J.Date(e, "createdAt"),
            UpdatedAt = J.Date(e, "updatedAt"),
        };
    }

    public sealed class SocialTemplate
    {
        public SocialTemplate(string socialEvent, string lang, string body)
        {
            Event = socialEvent;
            Lang = lang;
            Body = body;
        }

        public string Event { get; }
        public string Lang { get; }
        public string Body { get; }

        internal static SocialTemplate Read(JsonElement e) => new SocialTemplate(J.Str(e, "event") ?? "", J.Str(e, "lang") ?? "en", J.Str(e, "body") ?? "");
    }

    /// <summary>A signed outgoing webhook (Zapier, Make, n8n …).</summary>
    public sealed class SocialWebhook
    {
        public string Id { get; set; } = "";
        public string Url { get; set; } = "";
        public IReadOnlyList<string> Events { get; set; } = Array.Empty<string>();
        public bool Enabled { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }

        /// <summary>The last delivery's HTTP status ("200", "500", "timeout" …).</summary>
        public string? LastStatus { get; set; }

        public DateTimeOffset? LastDeliveryAt { get; set; }
        public int FailureCount { get; set; }

        /// <summary>A 2xx answer.</summary>
        public bool LastOk => LastStatus != null && LastStatus.Length == 3 && LastStatus[0] == '2' && char.IsDigit(LastStatus[1]) && char.IsDigit(LastStatus[2]);

        internal static SocialWebhook Read(JsonElement e) => new SocialWebhook
        {
            Id = J.Str(e, "id") ?? "",
            Url = J.Str(e, "url") ?? "",
            Events = J.Array(e, "events").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList(),
            Enabled = J.Bool(e, "enabled"),
            CreatedAt = J.Date(e, "createdAt"),
            LastStatus = J.Str(e, "lastStatus"),
            LastDeliveryAt = J.Date(e, "lastDeliveryAt"),
            FailureCount = (int)J.Long(e, "failureCount"),
        };
    }

    public sealed class SocialPreviewItem
    {
        public IReadOnlyDictionary<string, string> Title { get; set; } = new Dictionary<string, string>();
        public string? Text { get; set; }
        public IReadOnlyDictionary<string, string> Url { get; set; } = new Dictionary<string, string>();

        /// <summary>A community post's images or cards, which go out with it as images.</summary>
        public int Images { get; set; }

        /// <summary>The picture the post carries: Telegram's photo and Bluesky's card picture (the sender uploads it).</summary>
        public string? Cover { get; set; }

        /// <summary>The page's own link-preview image (og:image, 1200x630) per language: X and Mastodon's card.</summary>
        public IReadOnlyDictionary<string, string>? Card { get; set; }

        /// <summary>Community posts: each language's newest post, when it is not the same post for both.</summary>
        public IReadOnlyDictionary<string, SocialPreviewSide> ByLanguage { get; set; } = new Dictionary<string, SocialPreviewSide>();
    }

    /// <summary>One language's copy of a community post in the preview.</summary>
    public sealed class SocialPreviewSide
    {
        public string? Text { get; set; }
        public int? Images { get; set; }
        public string? Cover { get; set; }
        public IReadOnlyDictionary<string, string>? Card { get; set; }
    }

    /// <summary>The channel's newest items, for the Post text preview.</summary>
    public sealed class SocialPreview
    {
        public IReadOnlyDictionary<string, string> Channel { get; set; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> ChannelUrl { get; set; } = new Dictionary<string, string>();

        /// <summary>The channel page's link-preview image per language: the sample's card (the sample links to the channel).</summary>
        public IReadOnlyDictionary<string, string> ChannelCard { get; set; } = new Dictionary<string, string>();

        public IReadOnlyDictionary<string, SocialPreviewItem> Items { get; set; } = new Dictionary<string, SocialPreviewItem>();

        internal static IReadOnlyDictionary<string, string> Langs(JsonElement e, string name)
        {
            var map = new Dictionary<string, string>();
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? "";
                }
            }
            return map;
        }

        private static IReadOnlyDictionary<string, string>? LangsOrNull(JsonElement e, string name) =>
            e.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object ? Langs(e, name) : null;

        internal static SocialPreview? Read(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            var items = new Dictionary<string, SocialPreviewItem>();
            if (e.TryGetProperty("items", out var all) && all.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in all.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Object) continue;
                    var sides = new Dictionary<string, SocialPreviewSide>();
                    if (p.Value.TryGetProperty("byLanguage", out var by) && by.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var l in by.EnumerateObject())
                        {
                            if (l.Value.ValueKind != JsonValueKind.Object) continue;
                            sides[l.Name] = new SocialPreviewSide { Text = J.Str(l.Value, "text"), Images = (int?)J.LongOrNull(l.Value, "images"), Cover = J.Str(l.Value, "cover"), Card = LangsOrNull(l.Value, "card") };
                        }
                    }
                    items[p.Name] = new SocialPreviewItem
                    {
                        Title = Langs(p.Value, "title"),
                        Text = J.Str(p.Value, "text"),
                        Url = Langs(p.Value, "url"),
                        Images = (int)J.Long(p.Value, "images"),
                        Cover = J.Str(p.Value, "cover"),
                        Card = LangsOrNull(p.Value, "card"),
                        ByLanguage = sides,
                    };
                }
            }
            return new SocialPreview { Channel = Langs(e, "channel"), ChannelUrl = Langs(e, "channelUrl"), ChannelCard = Langs(e, "channelCard"), Items = items };
        }
    }

    /// <summary>GET /api/social/channel/:id: everything Studio → Social shows.</summary>
    public sealed class SocialOverview
    {
        public IReadOnlyList<SocialAccount> Accounts { get; set; } = Array.Empty<SocialAccount>();
        public IReadOnlyList<SocialTemplate> Templates { get; set; } = Array.Empty<SocialTemplate>();
        public IReadOnlyList<SocialDelivery> Deliveries { get; set; } = Array.Empty<SocialDelivery>();
        public IReadOnlyList<SocialWebhook> Webhooks { get; set; } = Array.Empty<SocialWebhook>();

        /// <summary>The networks a creator can connect now; one the site hasn't set up or switched off is not listed.</summary>
        public IReadOnlyList<string> Available { get; set; } = Array.Empty<string>();

        /// <summary>Feed URLs by kind, then language.</summary>
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Feeds { get; set; } = new Dictionary<string, IReadOnlyDictionary<string, string>>();

        public int WebhookLimit { get; set; } = SocialRules.MaxWebhooks;
        public SocialPreview? Preview { get; set; }

        public static SocialOverview Read(JsonElement root)
        {
            var available = new List<string>();
            if (root.TryGetProperty("networks", out var nets) && nets.ValueKind == JsonValueKind.Object)
            {
                foreach (var n in SocialRules.Networks)
                {
                    if (nets.TryGetProperty(n, out var v) && J.Bool(v, "available")) available.Add(n);
                }
            }
            var feeds = new Dictionary<string, IReadOnlyDictionary<string, string>>();
            if (root.TryGetProperty("feeds", out var f) && f.ValueKind == JsonValueKind.Object)
            {
                foreach (var kind in SocialRules.FeedKinds) feeds[kind] = SocialPreview.Langs(f, kind);
            }
            var limit = root.TryGetProperty("limits", out var limits) ? J.NumOrNull(limits, "webhooks") : null;
            return new SocialOverview
            {
                Accounts = J.Array(root, "accounts").Select(SocialAccount.Read).ToList(),
                Templates = J.Array(root, "templates").Select(SocialTemplate.Read).ToList(),
                Deliveries = J.Array(root, "deliveries").Select(SocialDelivery.Read).ToList(),
                Webhooks = J.Array(root, "webhooks").Select(SocialWebhook.Read).ToList(),
                Available = available,
                Feeds = feeds,
                WebhookLimit = limit is double l && l > 0 ? (int)l : SocialRules.MaxWebhooks,
                Preview = root.TryGetProperty("preview", out var p) ? SocialPreview.Read(p) : null,
            };
        }
    }

    /// <summary>POST …/connect: a page to open in the browser, or a Telegram code to post in the channel.</summary>
    public sealed class SocialConnectResult
    {
        public bool IsTelegram { get; set; }
        public string? AuthorizeUrl { get; set; }
        public string? Code { get; set; }
        public string? BotUsername { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }

        internal static SocialConnectResult Read(JsonElement e) => new SocialConnectResult
        {
            IsTelegram = J.Str(e, "kind") == "telegram",
            AuthorizeUrl = J.Str(e, "authorizeUrl"),
            Code = J.Str(e, "code"),
            BotUsername = J.Str(e, "botUsername"),
            ExpiresAt = J.Date(e, "expiresAt"),
        };
    }

    public sealed class SocialWebhookCreated
    {
        public SocialWebhookCreated(SocialWebhook webhook, string secret)
        {
            Webhook = webhook;
            Secret = secret;
        }

        public SocialWebhook Webhook { get; }

        /// <summary>The signing secret, shown once.</summary>
        public string Secret { get; }
    }

    /// <summary>api-videos <c>/api/social/channel/:channelId/*</c> (owner and channel admins, <c>channel.edit</c>).</summary>
    public interface IStudioSocialApi
    {
        Task<SocialOverview> OverviewAsync(string channelId, CancellationToken cancellationToken = default);

        Task<SocialConnectResult> ConnectAsync(string channelId, string network, string language, string returnLang, string? handle = null, string? instance = null, CancellationToken cancellationToken = default);

        /// <summary>Whether a Telegram code is still waiting to be posted in the channel.</summary>
        Task<bool> TelegramPendingAsync(string channelId, string code, CancellationToken cancellationToken = default);

        Task<SocialAccount> UpdateAccountAsync(string channelId, string accountId, string? language, IReadOnlyList<SocialRule>? rules, CancellationToken cancellationToken = default);

        Task DisconnectAsync(string channelId, string accountId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<SocialTemplate>> SaveTemplatesAsync(string channelId, IReadOnlyList<SocialTemplate> templates, CancellationToken cancellationToken = default);

        /// <summary>Queues a failed post again; <paramref name="format"/> <c>link</c> posts a link instead of the video.</summary>
        Task RetryAsync(string channelId, string deliveryId, string? format = null, CancellationToken cancellationToken = default);

        Task<SocialWebhookCreated> CreateWebhookAsync(string channelId, string url, IReadOnlyList<string> events, CancellationToken cancellationToken = default);

        Task<SocialWebhook> UpdateWebhookAsync(string channelId, string webhookId, bool? enabled, IReadOnlyList<string>? events = null, CancellationToken cancellationToken = default);

        Task DeleteWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default);

        Task TestWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default);

        Task<string> RotateSecretAsync(string channelId, string webhookId, CancellationToken cancellationToken = default);
    }

    public sealed class StudioSocialClient : IStudioSocialApi
    {
        private static readonly HttpMethod Patch = new HttpMethod("PATCH");
        private readonly StudioHttpClient _http;

        public StudioSocialClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Base(string channelId) => "/api/social/channel/" + StudioHttpClient.Segment(channelId);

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

        private async Task<T> Json<T>(HttpMethod method, string path, string channelId, string? body, Func<JsonElement, T> read, CancellationToken ct)
        {
            using var doc = await _http.SendJsonAsync(method, path, channelId, body, null, ct).ConfigureAwait(false);
            return read(doc.RootElement);
        }

        private async Task Send(HttpMethod method, string path, string channelId, string? body, CancellationToken ct) =>
            (await _http.SendJsonAsync(method, path, channelId, body, null, ct).ConfigureAwait(false)).Dispose();

        private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
        {
            w.WriteStartArray(name);
            foreach (var v in values) w.WriteStringValue(v);
            w.WriteEndArray();
        }

        public Task<SocialOverview> OverviewAsync(string channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Base(channelId), channelId, null, SocialOverview.Read, cancellationToken);

        public Task<SocialConnectResult> ConnectAsync(string channelId, string network, string language, string returnLang, string? handle = null, string? instance = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Base(channelId) + "/connect", channelId, Body(w =>
            {
                w.WriteString("network", network);
                w.WriteString("language", language == "ar" ? "ar" : "en");
                w.WriteString("returnLang", returnLang == "ar" ? "ar" : "en");
                if (!string.IsNullOrWhiteSpace(handle)) w.WriteString("handle", handle!.Trim());
                if (!string.IsNullOrWhiteSpace(instance)) w.WriteString("instance", instance!.Trim());
            }), SocialConnectResult.Read, cancellationToken);

        public Task<bool> TelegramPendingAsync(string channelId, string code, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Base(channelId) + "/telegram/" + StudioHttpClient.Segment(code), channelId, null, root => J.Bool(root, "pending"), cancellationToken);

        public Task<SocialAccount> UpdateAccountAsync(string channelId, string accountId, string? language, IReadOnlyList<SocialRule>? rules, CancellationToken cancellationToken = default) =>
            Json(Patch, Base(channelId) + "/accounts/" + StudioHttpClient.Segment(accountId), channelId, Body(w =>
            {
                if (language != null) w.WriteString("language", language == "ar" ? "ar" : "en");
                if (rules != null)
                {
                    w.WriteStartArray("rules");
                    foreach (var r in rules)
                    {
                        w.WriteStartObject();
                        w.WriteString("event", r.Event);
                        w.WriteBoolean("enabled", r.Enabled);
                        w.WriteString("format", r.Format);
                        w.WriteBoolean("includeLink", r.IncludeLink);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
            }), root => SocialAccount.Read(root.GetProperty("account")), cancellationToken);

        public Task DisconnectAsync(string channelId, string accountId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, Base(channelId) + "/accounts/" + StudioHttpClient.Segment(accountId), channelId, null, cancellationToken);

        public Task<IReadOnlyList<SocialTemplate>> SaveTemplatesAsync(string channelId, IReadOnlyList<SocialTemplate> templates, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<SocialTemplate>>(HttpMethod.Put, Base(channelId) + "/templates", channelId, Body(w =>
            {
                w.WriteStartArray("templates");
                foreach (var t in templates)
                {
                    w.WriteStartObject();
                    w.WriteString("event", t.Event);
                    w.WriteString("lang", t.Lang);
                    w.WriteString("body", t.Body);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }), root => J.Array(root, "templates").Select(SocialTemplate.Read).ToList(), cancellationToken);

        public Task RetryAsync(string channelId, string deliveryId, string? format = null, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Post, Base(channelId) + "/deliveries/" + StudioHttpClient.Segment(deliveryId) + "/retry", channelId, Body(w =>
            {
                if (!string.IsNullOrEmpty(format)) w.WriteString("format", format);
            }), cancellationToken);

        public Task<SocialWebhookCreated> CreateWebhookAsync(string channelId, string url, IReadOnlyList<string> events, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Base(channelId) + "/webhooks", channelId, Body(w =>
            {
                w.WriteString("url", (url ?? "").Trim());
                Strings(w, "events", events);
            }), root => new SocialWebhookCreated(SocialWebhook.Read(root.GetProperty("webhook")), J.Str(root, "secret") ?? ""), cancellationToken);

        public Task<SocialWebhook> UpdateWebhookAsync(string channelId, string webhookId, bool? enabled, IReadOnlyList<string>? events = null, CancellationToken cancellationToken = default) =>
            Json(Patch, Base(channelId) + "/webhooks/" + StudioHttpClient.Segment(webhookId), channelId, Body(w =>
            {
                if (enabled is bool on) w.WriteBoolean("enabled", on);
                if (events != null) Strings(w, "events", events);
            }), root => SocialWebhook.Read(root.GetProperty("webhook")), cancellationToken);

        public Task DeleteWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, Base(channelId) + "/webhooks/" + StudioHttpClient.Segment(webhookId), channelId, null, cancellationToken);

        public Task TestWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Post, Base(channelId) + "/webhooks/" + StudioHttpClient.Segment(webhookId) + "/test", channelId, "{}", cancellationToken);

        public Task<string> RotateSecretAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Base(channelId) + "/webhooks/" + StudioHttpClient.Segment(webhookId) + "/secret", channelId, "{}", root => J.Str(root, "secret") ?? "", cancellationToken);
    }
}
