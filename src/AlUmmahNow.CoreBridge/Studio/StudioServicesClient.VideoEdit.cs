using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>The video editor's routes (<see cref="IVideoEditApi"/>).</summary>
    public sealed partial class StudioServicesClient : IVideoEditApi
    {

        private static string VideoPath(string videoId) => "/api/videos/" + Seg(videoId);

        private static string AudioPath(string videoId) => VideoPath(videoId) + "/audio-tracks";

        private async Task Send(HttpMethod method, string path, string? channelId, string? body, CancellationToken ct) =>
            (await _http.SendJsonAsync(method, path, channelId, body, null, ct).ConfigureAwait(false)).Dispose();

        public Task<VideoEditData> VideoForEditAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, VideoPath(videoId), channelId, null, VideoEditJson.Video, new Dictionary<string, string> { ["for"] = "edit" }, cancellationToken);

        public Task<VideoEditData?> SaveVideoAsync(string channelId, string videoId, VideoEditUpdate update, CancellationToken cancellationToken = default) =>
            Json<VideoEditData?>(HttpMethod.Put, VideoPath(videoId), channelId, update.ToJson(), r =>
            {
                var payload = J.Result(r);
                return payload.ValueKind == System.Text.Json.JsonValueKind.Object && payload.TryGetProperty("video", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Object
                    ? VideoEditJson.Video(v)
                    : null;
            }, null, cancellationToken);

        public Task<bool?> ChannelDefaultAllowDownloadsAsync(string channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/owner", channelId, null, VideoEditJson.ChannelDefaultDownloads, null, cancellationToken);

        public Task<string> TranslateAsync(string videoId, string text, string from, string to, string field, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteStartArray("items");
                w.WriteStartObject();
                w.WriteString("id", "t");
                w.WriteString("text", text);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteString("from", from);
                w.WriteString("to", to);
                w.WriteString("field", field);
                w.WriteString("videoId", videoId);
                w.WriteEndObject();
            });
            return Json(HttpMethod.Post, "/api/translate", null, body, r =>
                J.Array(J.Data(r), "items").Select(i => J.Str(i, "text")).FirstOrDefault(t => t != null) ?? throw new StudioApiException("The translation was not returned"),
                null, cancellationToken);
        }

        private static string TitleSuggestionPath(string videoId) => VideoPath(videoId) + "/captions/title-suggestion";

        public Task<CaptionTitleState> CaptionTitleAsync(string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, TitleSuggestionPath(videoId), null, null, r => VideoEditJson.TitleState(J.Data(r)), null, cancellationToken);

        public Task<TitlePair> SuggestCaptionTitleAsync(string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, TitleSuggestionPath(videoId), null, null, r => VideoEditJson.Pair(J.Data(r)), null, cancellationToken);

        public Task DismissCaptionTitleAsync(string videoId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, TitleSuggestionPath(videoId), null, null, cancellationToken);

        public Task<CategorySuggestion?> CategorySuggestionAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/videos/category-suggestions", channelId, null, VideoEditJson.Category,
                new Dictionary<string, string> { ["videoId"] = videoId }, cancellationToken);

        public async Task<string> UploadThumbnailAsync(string channelId, string videoId, string fileName, string contentType, byte[] bytes, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendMultipartAsync(HttpMethod.Post, VideoPath(videoId) + "/thumbnail", Array.Empty<KeyValuePair<string, string>>(),
                "thumbnail", fileName, contentType, bytes, channelId, cancellationToken).ConfigureAwait(false);
            return J.Str(J.Result(doc.RootElement), "thumbnailUrl") ?? throw new StudioApiException("The thumbnail address was not returned");
        }

        private static string SchedulePath(string videoId) => VideoPath(videoId) + "/schedule";

        public Task<VideoScheduleInfo?> ScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, SchedulePath(videoId), channelId, null, VideoEditJson.Schedule, null, cancellationToken);

        public Task<VideoScheduleInfo> ScheduleVideoAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, bool notifyOnPublish, bool change, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("scheduledPublishDate", Iso(at));
                w.WriteString("timezone", timeZone);
                w.WriteBoolean("notifyOnPublish", notifyOnPublish);
                w.WriteEndObject();
            });
            return Json(change ? PatchMethod : HttpMethod.Post, SchedulePath(videoId), channelId, body,
                r => VideoEditJson.Schedule(r) ?? new VideoScheduleInfo { At = at, TimeZone = timeZone, Status = J.Str(J.Result(r), "status") ?? "scheduled" },
                null, cancellationToken);
        }

        public Task CancelScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, SchedulePath(videoId), channelId, null, cancellationToken);

        public Task PublishNowAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Post, VideoPath(videoId) + "/publish-now", channelId, null, cancellationToken);

        private static string SubtitlesPath(string videoId) => VideoPath(videoId) + "/subtitles";

        public Task<SubtitleList> SubtitlesAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, SubtitlesPath(videoId), channelId, null, VideoEditJson.Subtitles, null, cancellationToken);

        public async Task<SubtitleTrackInfo?> UploadSubtitleAsync(string channelId, string videoId, string language, bool isDefault, string fileName, byte[] bytes, CancellationToken cancellationToken = default)
        {
            var fields = new[]
            {
                new KeyValuePair<string, string>("language", language),
                new KeyValuePair<string, string>("isDefault", isDefault ? "true" : "false"),
            };
            using var doc = await _http.SendMultipartAsync(HttpMethod.Post, SubtitlesPath(videoId), fields, "subtitle", fileName, "application/octet-stream", bytes, channelId, cancellationToken).ConfigureAwait(false);
            var data = J.Data(doc.RootElement);
            if (data.ValueKind == System.Text.Json.JsonValueKind.Object && (data.TryGetProperty("track", out var t) || data.TryGetProperty("subtitle", out t)) && t.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                return VideoEditJson.Subtitle(t);
            }

            return null;
        }

        /// <summary>Which track of the language (<c>?track=</c>); none sends nothing, as before two tracks.</summary>
        private async Task SendTrack(HttpMethod method, string path, string channelId, SubtitleSource? track, CancellationToken ct) =>
            (await _http.SendJsonAsync(method, path, channelId, null,
                track is { } t ? new Dictionary<string, string> { ["track"] = VideoEditJson.Track(t) } : null, ct).ConfigureAwait(false)).Dispose();

        public Task DeleteSubtitleAsync(string channelId, string videoId, string language, SubtitleSource? track, CancellationToken cancellationToken = default) =>
            SendTrack(HttpMethod.Delete, SubtitlesPath(videoId) + "/" + Seg(language), channelId, track, cancellationToken);

        public Task SetDefaultSubtitleAsync(string channelId, string videoId, string language, SubtitleSource? track, CancellationToken cancellationToken = default) =>
            SendTrack(HttpMethod.Put, SubtitlesPath(videoId) + "/" + Seg(language) + "/default", channelId, track, cancellationToken);

        public Task DecidePendingSubtitleAsync(string channelId, string videoId, string language, bool use, CancellationToken cancellationToken = default) =>
            use
                ? Send(HttpMethod.Post, SubtitlesPath(videoId) + "/" + Seg(language) + "/pending/accept", channelId, null, cancellationToken)
                : Send(HttpMethod.Delete, SubtitlesPath(videoId) + "/" + Seg(language) + "/pending", channelId, null, cancellationToken);

        public Task<IReadOnlyList<CaptionJob>> TranslateCaptionsAsync(string channelId, string videoId, string sourceLanguage, IReadOnlyList<string> languages, bool replace, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("sourceLanguage", sourceLanguage);
                w.WriteStartArray("languages");
                foreach (var l in languages) w.WriteStringValue(l);
                w.WriteEndArray();
                if (replace) w.WriteBoolean("replace", true);
                w.WriteEndObject();
            });
            return Json<IReadOnlyList<CaptionJob>>(HttpMethod.Post, Captions(videoId) + "/translations", channelId, body,
                r => J.Array(J.Data(r), "jobs").Select(CaptionJson.Job).ToList(), null, cancellationToken);
        }

        public Task<AudioTracksView> AudioTracksAsync(string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, AudioPath(videoId), null, null, VideoEditJson.Audio, null, cancellationToken);

        public Task<AudioTrackInfo?> AddAudioTrackFromStreamAsync(string videoId, AudioTrackDraft draft, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, AudioPath(videoId), null, VideoEditJson.AddAudioBody(draft), VideoEditJson.OneAudioTrack, null, cancellationToken);

        public Task<AudioTrackInfo?> UpdateAudioTrackAsync(string videoId, string trackId, string language, string label, string? kind, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("language", language);
                w.WriteString("label", label);
                if (kind != null) w.WriteString("kind", kind);
                w.WriteEndObject();
            });
            return Json(PatchMethod, AudioPath(videoId) + "/" + Seg(trackId), null, body, VideoEditJson.OneAudioTrack, null, cancellationToken);
        }

        public Task SetDefaultAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default) =>
            Send(PatchMethod, AudioPath(videoId) + "/" + Seg(trackId), null, "{\"isDefault\":true}", cancellationToken);

        public Task DeleteAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, AudioPath(videoId) + "/" + Seg(trackId), null, null, cancellationToken);

        public Task RetryAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Post, AudioPath(videoId) + "/" + Seg(trackId) + "/retry", null, null, cancellationToken);

        public Task DetectAudioStreamsAsync(string videoId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Post, AudioPath(videoId) + "/detect", null, null, cancellationToken);

        public Task<IReadOnlyList<VideoChapter>> ChaptersAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<VideoChapter>>(HttpMethod.Get, VideoPath(videoId) + "/chapters", channelId, null, VideoEditJson.Chapters, null, cancellationToken);

        public Task SaveChaptersAsync(string channelId, string videoId, IReadOnlyList<VideoChapter> chapters, string source, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Put, VideoPath(videoId) + "/chapters", channelId, VideoEditJson.ChaptersBody(chapters, source), cancellationToken);

        public Task<ShareKitInfo> ShareKitAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/social/channel/" + Seg(channelId) + "/share-kit/" + Seg(videoId), null, null, VideoEditJson.ShareKit, null, cancellationToken);

        public Task RemoveFromPlaylistAsync(string channelId, string playlistId, string videoId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, "/api/playlists/" + Seg(playlistId) + "/videos/" + Seg(videoId), channelId, null, cancellationToken);
    }
}
