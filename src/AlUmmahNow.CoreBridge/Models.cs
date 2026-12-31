using System;
using System.Collections.Generic;

namespace AlUmmahNow.CoreBridge
{
    /// <summary>Text with per-language translations and a fallback.</summary>
    public sealed class LocalizedText
    {
        private readonly IReadOnlyDictionary<string, string> _translations;

        public LocalizedText(string fallback, IReadOnlyDictionary<string, string>? translations = null)
        {
            Fallback = fallback;
            _translations = translations ?? new Dictionary<string, string>();
        }

        public string Fallback { get; }

        /// <summary>Returns the translation, or the fallback when it is missing or blank.</summary>
        public string For(string language) =>
            _translations.TryGetValue(language, out var value) && !string.IsNullOrWhiteSpace(value) ? value : Fallback;
    }

    public sealed class Chapter
    {
        public Chapter(double start, double end, LocalizedText title)
        {
            Start = start;
            End = end;
            Title = title;
        }

        public double Start { get; }
        public double End { get; }
        public LocalizedText Title { get; }
    }

    public sealed class Video
    {
        public string Id { get; set; } = "";
        public LocalizedText Title { get; set; } = new LocalizedText("");
        public LocalizedText Description { get; set; } = new LocalizedText("");
        public LocalizedText ChannelName { get; set; } = new LocalizedText("");
        public string? ChannelId { get; set; }

        /// <summary>The account the video and its channel belong to.</summary>
        public string? OwnerId { get; set; }
        public string? ChannelAvatarUrl { get; set; }

        /// <summary>The other channels credited on it, after its own; empty when there are none or the server names none.</summary>
        public IReadOnlyList<Collaborator> Collaborators { get; set; } = Array.Empty<Collaborator>();

        /// <summary>Its channels are names only: no links and no Subscribe.</summary>
        public bool MadeForKids { get; set; }
        public string? ThumbnailUrl { get; set; }
        public string? PlayUrl { get; set; }
        public double? DurationSeconds { get; set; }
        public long Views { get; set; }
        public long? LikesCount { get; set; }
        public long? CommentsCount { get; set; }
        public long? SharesCount { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public string? Category { get; set; }
        public bool IsLive { get; set; }
        public bool IsFeatured { get; set; }
        public bool IsUpright { get; set; }

        /// <summary>By the rule of every app (shared-types video-format.ts): at most 3 minutes and not wide, or its uploader's choice.</summary>
        public bool IsShort { get; set; }
        public bool IsPublic { get; set; }
        public string UploadStatus { get; set; } = "";
        public IReadOnlyList<Chapter> Chapters { get; set; } = Array.Empty<Chapter>();

        /// <summary>Whose texts its captions carry, as the server names them (shared-types player-links.ts).</summary>
        public IReadOnlyList<string> CaptionSources { get; set; } = Array.Empty<string>();

        public bool IsPlayable => IsPublic && UploadStatus == "ready" && !string.IsNullOrEmpty(PlayUrl);
    }

    public sealed class VideoPage
    {
        public VideoPage(IReadOnlyList<Video> items, string? cursor)
        {
            Items = items;
            Cursor = cursor;
        }

        public IReadOnlyList<Video> Items { get; }
        public string? Cursor { get; }
    }

    public enum VideoSort { Date, Views, Title, Likes }

    public sealed class VideoQuery
    {
        public int Limit { get; set; } = 24;
        public VideoSort Sort { get; set; } = VideoSort.Date;
        public string? Category { get; set; }

        /// <summary>"video": everything but Shorts; "short": only Shorts; null: both.</summary>
        public string? Format { get; set; }
        public string? Cursor { get; set; }
    }

    public sealed class SubtitleTrack
    {
        public SubtitleTrack(string language, string label, string url, bool isDefault)
        {
            Language = language;
            Label = label;
            Url = url;
            IsDefault = isDefault;
        }

        public string Language { get; }
        public string Label { get; }
        public string Url { get; }
        public bool IsDefault { get; }
    }
}
