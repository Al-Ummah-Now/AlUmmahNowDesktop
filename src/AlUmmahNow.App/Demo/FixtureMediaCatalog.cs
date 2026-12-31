#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// CI's watch scenario (<c>AUN_FIXTURE_MEDIA=&lt;folder&gt;</c>, automation <c>watch:fixture</c>): the video
    /// <see cref="VideoId"/> plays <c>watch.mp4</c> with captions from <c>watch.vtt</c> and <c>watch.ar.vtt</c> in that folder, so the
    /// playback check never depends on a remote stream opening. Everything else (the home rails, any
    /// other video) still comes from the real catalog. Never used in a normal launch.
    /// </summary>
    public sealed class FixtureMediaCatalog : ICatalogClient
    {
        public const string VideoId = "fixture";
        public const string ShortId = "fixture-short";

        /// <summary><see cref="VideoId"/> from a channel without a logo.</summary>
        public const string NoLogoId = "fixture-no-logo";

        /// <summary><see cref="VideoId"/> as the next part, after the Short in the picture-in-picture trial's queue.</summary>
        public const string NextId = "fixture-next";

        private static string CaptionText(string scene) => scene switch
        {
            "caption-verse" => "قال الله تعالى:\n﴿إِنَّ مَعَ ٱلْعُسْرِ يُسْرًۭا﴾ (الشرح ٦)",
            "caption-english" => "Welcome to this video.\nWe start together from the beginning of the chapter.",
            _ => "أهلا بكم في هذا المرئي، ونبدأ معا من أول سورة الكهف\nإن شاء الله تعالى",
        };

        private static readonly LocalizedText About = new LocalizedText("", new Dictionary<string, string>
        {
            ["en"] = "The first of four short talks on Surah Al-Kahf: why it is read on Friday, and what its four stories share.",
            ["ar"] = "الأول من أربعة أحاديث قصيرة عن سورة الكهف: لماذا تُقرأ يوم الجمعة، وما الذي يجمع قصصها الأربع.",
        });

        internal const string ProcessingId = "demo-short-processing";

        private readonly ICatalogClient _inner;
        private readonly string _video;
        private readonly string _short;
        private readonly string _captions;
        private readonly string _arabicCaptions;

        public FixtureMediaCatalog(ICatalogClient inner, string folder)
        {
            _inner = inner;
            var root = Path.GetFullPath(folder);
            _video = new Uri(Path.Combine(root, "watch.mp4")).AbsoluteUri;
            _short = new Uri(Path.Combine(root, "short.mp4")).AbsoluteUri;
            _captions = new Uri(Path.Combine(root, "watch.vtt")).AbsoluteUri;
            _arabicCaptions = new Uri(Path.Combine(root, "watch.ar.vtt")).AbsoluteUri;
        }

        public Task<VideoPage> ListVideosAsync(VideoQuery query, CancellationToken cancellationToken = default) =>
            _inner.ListVideosAsync(query, cancellationToken);

        public Task<Video> GetVideoAsync(string id, CancellationToken cancellationToken = default)
        {
            if (id == ProcessingId)
                return Task.FromResult(new Video { Id = id, Title = DemoShorts.TitleOf(DemoShorts.IdOf(1))!, ChannelName = DemoCatalogClient.ChannelNames(1), IsShort = true, UploadStatus = "processing" });
            var isShort = DemoShorts.TitleOf(id) != null;
            var channel = DemoShorts.ChannelOf(id) ?? 2;
            return id is VideoId or NoLogoId or NextId || isShort
                ? Task.FromResult(new Video
                {
                    Id = id,
                    // The frames show this page: a real-looking video (its own title card), never "fixture" text.
                    Title = DemoShorts.TitleOf(id) ?? (id == NextId
                        ? new LocalizedText("Reflections on Surah Al-Kahf, part 2", new Dictionary<string, string> { ["en"] = "Reflections on Surah Al-Kahf, part 2", ["ar"] = "تأملات في سورة الكهف، الجزء الثاني" })
                        : new LocalizedText("Reflections on Surah Al-Kahf, part 1", new Dictionary<string, string> { ["en"] = "Reflections on Surah Al-Kahf, part 1", ["ar"] = "تأملات في سورة الكهف، الجزء الأول" })),
                    Description = id == ShortId ? About : new LocalizedText(""),
                    CaptionSources = id == ShortId ? new[] { "quranFoundation" } : Array.Empty<string>(),
                    ChannelName = DemoCatalogClient.ChannelNames(id == NoLogoId ? 1 : channel),
                    ChannelId = id == NoLogoId ? DemoViewerSearchClient.SubscribedChannelId : "demo-channel-" + channel,
                    ChannelAvatarUrl = id != NoLogoId && channel == 2 && DemoHooks.Thumbs is { } thumbs
                        ? new Uri(Path.GetFullPath(Path.Combine(thumbs, "channel-avatar.jpg"))).AbsoluteUri : null,
                    LikesCount = isShort ? 124 : null,
                    CommentsCount = isShort ? 3 : null,
                    SharesCount = isShort ? 18 : null,
                    Views = isShort ? 2400 : 0,
                    PublishedAt = isShort ? DemoClock.Now.AddDays(-3) : null,
                    PlayUrl = isShort ? _short : _video,
                    DurationSeconds = isShort ? 16 : 40,
                    IsUpright = isShort,
                    IsShort = isShort,
                    IsPublic = true,
                    UploadStatus = "ready",
                    Collaborators = DemoCollaborations.OnPage,
                    MadeForKids = DemoCollaborations.On && DemoHooks.Automation.EndsWith("-kids", System.StringComparison.Ordinal),
                })
                : _inner.GetVideoAsync(id, cancellationToken);
        }

        public Task<IReadOnlyList<SubtitleTrack>> GetSubtitleTracksAsync(string videoId, CancellationToken cancellationToken = default) =>
            DemoHooks.IsCaptionScene
                ? Task.FromResult<IReadOnlyList<SubtitleTrack>>(new[]
                {
                    DemoHooks.Automation == "caption-english" ? new SubtitleTrack("en", "English", _captions, true) : new SubtitleTrack("ar", "العربية", _arabicCaptions, true),
                })
                : videoId is VideoId or NoLogoId or NextId || DemoShorts.TitleOf(videoId) != null
                ? Task.FromResult<IReadOnlyList<SubtitleTrack>>(new[] { new SubtitleTrack("en", "English", _captions, true), new SubtitleTrack("ar", "العربية", _arabicCaptions, false) })
                : _inner.GetSubtitleTracksAsync(videoId, cancellationToken);

        public Task<string> GetTextAsync(string url, CancellationToken cancellationToken = default)
        {
            if (DemoHooks.IsCaptionScene && (url == _captions || url == _arabicCaptions))
                return Task.FromResult("WEBVTT\n\n00:00:00.000 --> 00:00:40.000\n" + CaptionText(DemoHooks.Automation));
            if (url == _captions || url == _arabicCaptions) return Task.FromResult(File.ReadAllText(new Uri(url).LocalPath));
            // The fixture is a plain MP4, not an HLS master: no renditions to list (Auto only).
            if (url == _video || url == _short) return Task.FromException<string>(new CatalogException("fixture video has no renditions"));
            return _inner.GetTextAsync(url, cancellationToken);
        }
    }
}
#endif
