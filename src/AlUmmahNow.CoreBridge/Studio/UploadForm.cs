using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// The upload form's AI category ("AI suggests, uploader confirms", web useCategorySuggestion): the form's text is sent
    /// under a key of its own before any video exists, and the answer is read back with that key while the job runs.
    /// </summary>
    public interface IUploadFormApi
    {
        /// <summary><c>POST /api/videos/category-suggestions</c> <c>{draftKey, …text}</c>: at once when this text was read before, else <c>pending</c>.</summary>
        Task<CategorySuggestion?> SuggestCategoryAsync(string channelId, string draftKey, CategoryFormText text, CancellationToken cancellationToken = default);

        /// <summary><c>GET /api/videos/category-suggestions?draftKey=</c>.</summary>
        Task<CategorySuggestion?> DraftCategoryAsync(string channelId, string draftKey, CancellationToken cancellationToken = default);
    }

    /// <summary>What the AI reads of a form (web <c>formText</c>): only the fields that have text.</summary>
    public sealed class CategoryFormText
    {
        public string TitleEn { get; set; } = "";
        public string TitleAr { get; set; } = "";
        public string DescriptionEn { get; set; } = "";
        public string DescriptionAr { get; set; } = "";
        public IReadOnlyList<string> Tags { get; set; } = Array.Empty<string>();

        /// <summary>Nothing to read: no suggestion is asked for.</summary>
        public bool IsEmpty => Clean(TitleEn).Length == 0 && Clean(TitleAr).Length == 0 && Clean(DescriptionEn).Length == 0
            && Clean(DescriptionAr).Length == 0 && CleanTags().Count == 0;

        /// <summary>The same text gives the same key: a change asks again, a repeat does not.</summary>
        public string Key => string.Join("\u001f", new[] { Clean(TitleEn), Clean(TitleAr), Clean(DescriptionEn), Clean(DescriptionAr) }.Concat(CleanTags()));

        /// <summary>The body with <paramref name="draftKey"/> (web requestCategorySuggestion).</summary>
        public string Body(string draftKey) => CaptionJson.Write(w =>
        {
            var titleEn = Clean(TitleEn);
            var titleAr = Clean(TitleAr);
            var descriptionEn = Clean(DescriptionEn);
            var descriptionAr = Clean(DescriptionAr);
            var tags = CleanTags();
            w.WriteStartObject();
            w.WriteString("draftKey", draftKey);
            if (titleEn.Length > 0 || titleAr.Length > 0) w.WriteString("title", titleEn.Length > 0 ? titleEn : titleAr);
            Pair(w, "titleLocalized", titleEn, titleAr);
            if (descriptionEn.Length > 0 || descriptionAr.Length > 0) w.WriteString("description", descriptionEn.Length > 0 ? descriptionEn : descriptionAr);
            Pair(w, "descriptionLocalized", descriptionEn, descriptionAr);
            if (tags.Count > 0)
            {
                w.WriteStartArray("tags");
                foreach (var tag in tags) w.WriteStringValue(tag);
                w.WriteEndArray();
            }

            w.WriteEndObject();
        });

        private static void Pair(System.Text.Json.Utf8JsonWriter w, string name, string en, string ar)
        {
            if (en.Length == 0 && ar.Length == 0) return;
            w.WriteStartObject(name);
            if (en.Length > 0) w.WriteString("en", en);
            if (ar.Length > 0) w.WriteString("ar", ar);
            w.WriteEndObject();
        }

        private static string Clean(string? value) => (value ?? "").Trim();

        private List<string> CleanTags() => Tags.Select(t => (t ?? "").Trim()).Where(t => t.Length > 0).ToList();

        /// <summary>A form's key (web newDraftKey): 8–80 of A–Z a–z 0–9 _ -.</summary>
        public static string NewDraftKey() => "upload-" + Guid.NewGuid().ToString("N");
    }

    public sealed partial class StudioServicesClient : IUploadFormApi
    {
        private const string CategorySuggestionsPath = "/api/videos/category-suggestions";

        public Task<CategorySuggestion?> SuggestCategoryAsync(string channelId, string draftKey, CategoryFormText text, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, CategorySuggestionsPath, channelId, text.Body(draftKey), VideoEditJson.Category, null, cancellationToken);

        public Task<CategorySuggestion?> DraftCategoryAsync(string channelId, string draftKey, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, CategorySuggestionsPath, channelId, null, VideoEditJson.Category,
                new Dictionary<string, string> { ["draftKey"] = draftKey }, cancellationToken);
    }
}
