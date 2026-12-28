using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// The tag field's three questions (AUN-939). Only a server that has them answers; the field works the same without.
    /// </summary>
    public interface ITagsApi
    {
        /// <summary><c>GET /api/channels/{id}/tag-suggestions</c>: the channel's own tags, most used first, then the glossary's words.</summary>
        Task<IReadOnlyList<TagSuggestion>> TagSuggestionsAsync(string channelId, string query, int limit, CancellationToken cancellationToken = default);

        /// <summary><c>POST /api/channels/{id}/tag-suggestions</c>: tags found in one video's own words, best first.</summary>
        Task<VideoTags> VideoTagsAsync(string channelId, VideoTagText video, IReadOnlyList<string> tags, CancellationToken cancellationToken = default);

        /// <summary><c>POST /api/channels/{id}/tag-counterparts</c>: each tag in the other language, where there is one.</summary>
        Task<IReadOnlyList<TagCounterpart>> TagCounterpartsAsync(string channelId, IReadOnlyList<string> tags, CancellationToken cancellationToken = default);
    }

    /// <summary>A tag offered, never added without a tap.</summary>
    public sealed class TagSuggestion
    {
        public TagSuggestion(string tag, string? language, string? source)
        {
            Tag = tag;
            Language = language;
            Source = source;
        }

        public string Tag { get; }
        public string? Language { get; }

        /// <summary><c>channel</c>, <c>glossary</c>, <c>title</c>, <c>description</c>, <c>transcript</c> or <c>translation</c>.</summary>
        public string? Source { get; }
    }

    /// <summary>The tags found in a video, and whether the server is still looking (ask the same again).</summary>
    public sealed class VideoTags
    {
        public VideoTags(IReadOnlyList<TagSuggestion> suggestions, bool isPending)
        {
            Suggestions = suggestions;
            IsPending = isPending;
        }

        public IReadOnlyList<TagSuggestion> Suggestions { get; }
        public bool IsPending { get; }
    }

    /// <summary>One tag in the other language.</summary>
    public sealed class TagCounterpart
    {
        public TagCounterpart(string tag, string counterpart, string? language)
        {
            Tag = tag;
            Counterpart = counterpart;
            Language = language;
        }

        public string Tag { get; }
        public string Counterpart { get; }

        /// <summary>The counterpart's language.</summary>
        public string? Language { get; }
    }

    /// <summary>What a video says about itself. The server adds its captions when it has the id.</summary>
    public sealed class VideoTagText
    {
        /// <summary>Null before the video exists.</summary>
        public string? VideoId { get; set; }

        public string TitleEn { get; set; } = "";
        public string TitleAr { get; set; } = "";
        public string DescriptionEn { get; set; } = "";
        public string DescriptionAr { get; set; } = "";

        /// <summary>For a form with one title and one description: each goes to the language it is written in.</summary>
        public static VideoTagText Of(string? videoId, string? title, string? description)
        {
            var text = new VideoTagText { VideoId = videoId };
            if (TagRules.IsRightToLeft(title ?? "")) text.TitleAr = title!;
            else text.TitleEn = title ?? "";
            if (TagRules.IsRightToLeft(description ?? "")) text.DescriptionAr = description!;
            else text.DescriptionEn = description ?? "";
            return text;
        }

        /// <summary>There is nothing to find tags in.</summary>
        public bool IsEmpty => string.IsNullOrEmpty(VideoId) && Parts().All(p => p.Length == 0);

        /// <summary>The same text gives the same key: a change asks again, a repeat does not.</summary>
        public string Key => string.Join("\u001f", new[] { VideoId ?? "" }.Concat(Parts()));

        public string Body(IReadOnlyList<string> tags) => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            if (!string.IsNullOrEmpty(VideoId)) w.WriteString("videoId", VideoId);
            // A stored video's emptied text is sent as empty: left out, the server would read the stored one
            var isStored = !string.IsNullOrEmpty(VideoId);
            Pair(w, "title", TitleEn, TitleAr, isStored);
            Pair(w, "description", DescriptionEn, DescriptionAr, isStored);
            if (tags.Count > 0)
            {
                w.WriteStartArray("tags");
                foreach (var tag in tags) w.WriteStringValue(tag);
                w.WriteEndArray();
            }

            w.WriteEndObject();
        });

        private string[] Parts() => new[] { TitleEn.Trim(), TitleAr.Trim(), DescriptionEn.Trim(), DescriptionAr.Trim() };

        private static void Pair(Utf8JsonWriter w, string name, string en, string ar, bool isStored)
        {
            en = en.Trim();
            ar = ar.Trim();
            if (en.Length == 0 && ar.Length == 0 && !isStored) return;
            w.WriteStartObject(name);
            if (ar.Length > 0) w.WriteString("ar", ar);
            if (en.Length > 0) w.WriteString("en", en);
            w.WriteEndObject();
        }
    }

    public sealed partial class StudioServicesClient : ITagsApi
    {
        private static string TagSuggestionsPath(string channelId) => "/api/channels/" + Seg(channelId) + "/tag-suggestions";

        public Task<IReadOnlyList<TagSuggestion>> TagSuggestionsAsync(string channelId, string query, int limit, CancellationToken cancellationToken = default)
        {
            var asked = new Dictionary<string, string> { ["limit"] = FormattableString.Invariant($"{limit}") };
            if (query.Length > 0) asked["q"] = query;
            return Json(HttpMethod.Get, TagSuggestionsPath(channelId), channelId, null, r => Suggestions(J.Result(r)), asked, cancellationToken);
        }

        public Task<VideoTags> VideoTagsAsync(string channelId, VideoTagText video, IReadOnlyList<string> tags, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, TagSuggestionsPath(channelId), channelId, video.Body(tags),
                r => new VideoTags(Suggestions(J.Result(r)), J.Str(J.Result(r), "status") == "pending"), null, cancellationToken);

        public Task<IReadOnlyList<TagCounterpart>> TagCounterpartsAsync(string channelId, IReadOnlyList<string> tags, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<TagCounterpart>>(HttpMethod.Post, "/api/channels/" + Seg(channelId) + "/tag-counterparts", channelId,
                JsonSerializer.Serialize(new Dictionary<string, object> { ["tags"] = tags }),
                r => J.Array(J.Result(r), "counterparts")
                    .Select(c => new TagCounterpart(TagRules.Trim(J.Str(c, "tag")), TagRules.Trim(J.Str(c, "counterpart")), J.Str(c, "counterpartLanguage")))
                    .Where(c => c.Tag.Length > 0 && IsTag(c.Counterpart)).ToList(), null, cancellationToken);

        private static IReadOnlyList<TagSuggestion> Suggestions(JsonElement payload) => J.Array(payload, "suggestions")
            .Select(s => new TagSuggestion(TagRules.Trim(J.Str(s, "tag")), J.Str(s, "language"), J.Str(s, "source")))
            .Where(s => IsTag(s.Tag)).ToList();

        private static bool IsTag(string tag) => tag.Length > 0 && tag.Length <= TagRules.MaxLength;
    }
}
