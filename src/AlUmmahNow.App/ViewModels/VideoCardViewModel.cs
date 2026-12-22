using System;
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
        public string? ThumbnailUrl => Video.ThumbnailUrl;
        public string Duration => Video.DurationSeconds is { } d ? _localizer.Duration(d) : "";

        public string Stats => Metadata(_localizer, Video.Views, Video.PublishedAt);

        public static string Metadata(Localizer l, long? views, DateTimeOffset? publishedAt) =>
            l.Join(views is > 0 ? l.Views(views.Value, spellOutMillion: true) : null,
                publishedAt is { } at && at != DateTimeOffset.MinValue ? l.RelativeTime(at, Demo.DemoClock.Now) : null);
    }
}
