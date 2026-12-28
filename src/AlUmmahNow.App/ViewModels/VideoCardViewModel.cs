using System;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>One video tile. Text getters read the active language; shells rebuild on language change.</summary>
    public sealed class VideoCardViewModel
    {
        private readonly Localizer _localizer;

        public VideoCardViewModel(Video video, Localizer localizer)
        {
            Video = video;
            _localizer = localizer;
        }

        public Video Video { get; }
        public string Id => Video.Id;
        public string Title => Video.Title.For(_localizer.Language);
        public string Channel => Video.ChannelName.For(_localizer.Language);

        /// <summary>The channels, when others are credited; else null and the card shows <see cref="Channel"/>.</summary>
        public ChannelCredit? Credit => ChannelCredit.Of(Video);

        /// <summary>The channel, or the whole credit, as one text.</summary>
        public string Attribution => Credit?.Text(_localizer).Line ?? Channel;
        public string? ThumbnailUrl => Video.ThumbnailUrl;
        public string Duration => Video.DurationSeconds is { } d ? _localizer.Duration(d) : "";

        public string Stats => Metadata(_localizer, Video.Views, Video.PublishedAt);

        public static string Metadata(Localizer l, long? views, DateTimeOffset? publishedAt) =>
            l.Join(views is > 0 ? l.Views(views.Value, spellOutMillion: true) : null,
                publishedAt is { } at && at != DateTimeOffset.MinValue ? l.RelativeTime(at, Demo.DemoClock.Now) : null);
    }
}
