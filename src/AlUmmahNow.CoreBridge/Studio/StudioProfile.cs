using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>A link on the channel's About tab.</summary>
    public sealed class ChannelLink : IEquatable<ChannelLink>
    {
        public ChannelLink(string title, string url)
        {
            Title = title ?? "";
            Url = url ?? "";
        }

        public string Title { get; }
        public string Url { get; }

        public bool Equals(ChannelLink? other) => other != null && Title == other.Title && Url == other.Url;

        public override bool Equals(object? obj) => Equals(obj as ChannelLink);

        public override int GetHashCode() => (Title.GetHashCode() * 397) ^ Url.GetHashCode();
    }

    /// <summary>The picture being changed: the round channel picture or the 4:1 banner.</summary>
    public enum ChannelImageKind { Avatar, Cover }

    /// <summary>The channel as its owner edits it (GET /api/channels/:id/owner).</summary>
    public sealed class ChannelProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public IReadOnlyDictionary<string, string> NameLocalized { get; set; } = new Dictionary<string, string>();
        public string Description { get; set; } = "";
        public IReadOnlyDictionary<string, string> DescriptionLocalized { get; set; } = new Dictionary<string, string>();
        public string? Handle { get; set; }
        public IReadOnlyList<ChannelLink> Links { get; set; } = Array.Empty<ChannelLink>();
        public string? ContactEmail { get; set; }
        public string? Location { get; set; }
        public string? AvatarUrl { get; set; }
        public string? CoverUrl { get; set; }

        /// <summary>Missing means on (the server's default).</summary>
        public bool? DefaultAllowDownloads { get; set; }

        public static ChannelProfile Parse(JsonElement e) => new ChannelProfile
        {
            Id = J.Str(e, "id") ?? "",
            Name = J.Str(e, "name") ?? "",
            NameLocalized = Strings(e, "nameLocalized"),
            Description = J.Str(e, "description") ?? "",
            DescriptionLocalized = Strings(e, "descriptionLocalized"),
            Handle = J.Str(e, "handle"),
            Links = J.Array(e, "links").Select(l => new ChannelLink(J.Str(l, "title") ?? "", J.Str(l, "url") ?? "")).ToList(),
            ContactEmail = J.Str(e, "contactEmail"),
            Location = J.Str(e, "location"),
            AvatarUrl = J.Str(e, "avatarUrl"),
            CoverUrl = J.Str(e, "coverUrl"),
            DefaultAllowDownloads = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("defaultAllowDownloads", out var d)
                ? (d.ValueKind == JsonValueKind.True ? true : d.ValueKind == JsonValueKind.False ? false : (bool?)null)
                : null,
        };

        private static IReadOnlyDictionary<string, string> Strings(JsonElement e, string name)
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

        /// <summary>
        /// shared-types englishOf: the English name when given, else the plain field unless it is the Arabic one.
        /// </summary>
        public static string EnglishOf(string? plain, IReadOnlyDictionary<string, string> localized)
        {
            var en = (localized.TryGetValue("en", out var e) ? e : "").Trim();
            if (en.Length > 0) return en;
            var text = (plain ?? "").Trim();
            return text.Length > 0 && text != (localized.TryGetValue("ar", out var a) ? a : "").Trim() ? text : "";
        }
    }

    /// <summary>PUT /api/channels/:id. Null fields are not sent.</summary>
    public sealed class ChannelProfileUpdate
    {
        public string? Name { get; set; }
        public IReadOnlyDictionary<string, string>? NameLocalized { get; set; }
        public string? Description { get; set; }
        public IReadOnlyDictionary<string, string>? DescriptionLocalized { get; set; }
        public string? Handle { get; set; }
        public IReadOnlyList<ChannelLink>? Links { get; set; }
        public string? ContactEmail { get; set; }
        public string? Location { get; set; }
        public bool? DefaultAllowDownloads { get; set; }

        /// <summary>Empty removes the picture (uploads have their own routes).</summary>
        public string? AvatarUrl { get; set; }

        /// <summary>Empty removes the banner.</summary>
        public string? CoverUrl { get; set; }

        public string ToJson()
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                if (Name != null) w.WriteString("name", Name);
                if (NameLocalized != null) Map(w, "nameLocalized", NameLocalized);
                if (Description != null) w.WriteString("description", Description);
                if (DescriptionLocalized != null) Map(w, "descriptionLocalized", DescriptionLocalized);
                if (Handle != null) w.WriteString("handle", Handle);
                if (Links != null)
                {
                    w.WriteStartArray("links");
                    foreach (var l in Links)
                    {
                        w.WriteStartObject();
                        w.WriteString("title", l.Title);
                        w.WriteString("url", l.Url);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                }

                if (ContactEmail != null) w.WriteString("contactEmail", ContactEmail);
                if (Location != null) w.WriteString("location", Location);
                if (DefaultAllowDownloads is bool d) w.WriteBoolean("defaultAllowDownloads", d);
                if (AvatarUrl != null) w.WriteString("avatarUrl", AvatarUrl);
                if (CoverUrl != null) w.WriteString("coverUrl", CoverUrl);
                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void Map(Utf8JsonWriter w, string name, IReadOnlyDictionary<string, string> map)
        {
            w.WriteStartObject(name);
            foreach (var kv in map) w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();
        }
    }

    /// <summary>GET /api/channels/handles/:handle/availability.</summary>
    public sealed class HandleAvailability
    {
        public bool Available { get; set; }
        public string Handle { get; set; } = "";

        /// <summary>too_short, too_long, invalid_characters, reserved or taken.</summary>
        public string? Reason { get; set; }
    }

    /// <summary>GET/PUT /api/channels/:id/translation-settings.</summary>
    public sealed class ChannelTranslationSettings
    {
        public bool ViewerTitles { get; set; }
        public bool PlatformEnabled { get; set; }
    }

    /// <summary>A Quran Foundation translation (GET /api/quran/translations).</summary>
    public sealed class QuranEdition
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string? Author { get; set; }
        public string Language { get; set; } = "";

        /// <summary>As the web lists it: the name, and the author when the name does not already carry it.</summary>
        public string Label => Author is { Length: > 0 } a && !Name.Contains(a) ? Name + " (" + a + ")" : Name;
    }

    public enum QuranEditionSource { Default, Platform, Channel }

    /// <summary>The channel's Quran translation for a language, and where it comes from.</summary>
    public sealed class ChannelQuranEdition
    {
        public string Language { get; set; } = "";
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public QuranEditionSource Source { get; set; }
    }

    public interface IStudioProfileApi
    {
        Task<ChannelProfile> GetAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>Throws <see cref="StudioApiException"/> with the server's code and reason (handle taken, move in progress).</summary>
        Task<ChannelProfile> UpdateAsync(string channelId, ChannelProfileUpdate update, CancellationToken cancellationToken = default);

        /// <summary>PUT /api/channels/:id/avatar or /cover, form field "photo"; the channel as saved.</summary>
        Task<ChannelProfile> UploadImageAsync(string channelId, ChannelImageKind kind, byte[] jpeg, string fileName, CancellationToken cancellationToken = default);

        Task<HandleAvailability> HandleAvailabilityAsync(string channelId, string handle, CancellationToken cancellationToken = default);

        Task<ChannelTranslationSettings> TranslationSettingsAsync(string channelId, CancellationToken cancellationToken = default);

        Task<ChannelTranslationSettings> SetViewerTitlesAsync(string channelId, bool on, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<QuranEdition>> QuranEditionsAsync(string language, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<ChannelQuranEdition>> ChannelQuranEditionsAsync(string channelId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<ChannelQuranEdition>> SetQuranEditionAsync(string channelId, string language, long id, CancellationToken cancellationToken = default);

        /// <summary>Use the default: the channel's own choice is dropped.</summary>
        Task<IReadOnlyList<ChannelQuranEdition>> ResetQuranEditionAsync(string channelId, string language, CancellationToken cancellationToken = default);
    }

    /// <summary>The handle rules the web checks before asking the server (lib/channel-url.ts; the API decides).</summary>
    public static class ChannelHandles
    {
        public const int MinLength = 3;
        public const int MaxLength = 30;
        private static readonly Regex Format = new Regex(@"^[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?\z", RegexOptions.CultureInvariant);

        /// <summary>Trimmed, without leading @.</summary>
        public static string Normalize(string? raw) => (raw ?? "").Trim().TrimStart('@');

        /// <summary>too_short, too_long, invalid_characters, or null when it may be asked about.</summary>
        public static string? LocalProblem(string input)
        {
            var handle = Normalize(input);
            if (handle.Length < MinLength) return "too_short";
            if (handle.Length > MaxLength) return "too_long";
            return Format.IsMatch(handle) ? null : "invalid_characters";
        }
    }

    public sealed class StudioProfileClient : IStudioProfileApi
    {
        private readonly StudioHttpClient _http;

        public StudioProfileClient(StudioHttpClient http) => _http = http;

        private static string Channel(string channelId) => "/api/channels/" + StudioHttpClient.Segment(channelId);

        public async Task<ChannelProfile> GetAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/owner", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return ChannelProfile.Parse(J.Result(doc.RootElement));
        }

        public async Task<ChannelProfile> UpdateAsync(string channelId, ChannelProfileUpdate update, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, Channel(channelId), channelId, update.ToJson(), null, cancellationToken).ConfigureAwait(false);
            var result = J.Result(doc.RootElement);
            return ChannelProfile.Parse(result.ValueKind == JsonValueKind.Object && result.TryGetProperty("channel", out var c) ? c : result);
        }

        public async Task<ChannelProfile> UploadImageAsync(string channelId, ChannelImageKind kind, byte[] jpeg, string fileName, CancellationToken cancellationToken = default)
        {
            var path = Channel(channelId) + (kind == ChannelImageKind.Avatar ? "/avatar" : "/cover");
            using var doc = await _http.SendFormAsync(HttpMethod.Put, path, new[] { new StudioFormFile("photo", fileName, "image/jpeg", jpeg) }, channelId, cancellationToken).ConfigureAwait(false);
            return ChannelProfile.Parse(J.Result(doc.RootElement));
        }

        public async Task<HandleAvailability> HandleAvailabilityAsync(string channelId, string handle, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/channels/handles/" + StudioHttpClient.Segment(handle) + "/availability", channelId, null,
                new Dictionary<string, string> { ["channelId"] = channelId }, cancellationToken).ConfigureAwait(false);
            var r = J.Result(doc.RootElement);
            return new HandleAvailability { Available = J.Bool(r, "available"), Handle = J.Str(r, "handle") ?? handle, Reason = J.Str(r, "reason") };
        }

        public async Task<ChannelTranslationSettings> TranslationSettingsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/translation-settings", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return Settings(J.Data(doc.RootElement));
        }

        public async Task<ChannelTranslationSettings> SetViewerTitlesAsync(string channelId, bool on, CancellationToken cancellationToken = default)
        {
            // The web sends no channelId header on these three writes: the server lets admins make them only without it (memberMayActAs)
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, Channel(channelId) + "/translation-settings", null, on ? "{\"viewerTitles\":true}" : "{\"viewerTitles\":false}", null, cancellationToken).ConfigureAwait(false);
            return Settings(J.Data(doc.RootElement));
        }

        private static ChannelTranslationSettings Settings(JsonElement e) => new ChannelTranslationSettings
        {
            ViewerTitles = J.Bool(e, "viewerTitles"),
            PlatformEnabled = J.Bool(e, "platformEnabled"),
        };

        public async Task<IReadOnlyList<QuranEdition>> QuranEditionsAsync(string language, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/quran/translations", null, null, new Dictionary<string, string> { ["language"] = language }, cancellationToken).ConfigureAwait(false);
            return J.Array(J.Data(doc.RootElement), "editions").Select(e => new QuranEdition
            {
                Id = J.Long(e, "id"),
                Name = J.Str(e, "name") ?? "",
                Author = J.Str(e, "author"),
                Language = J.Str(e, "language") ?? language,
            }).ToList();
        }

        public async Task<IReadOnlyList<ChannelQuranEdition>> ChannelQuranEditionsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/quran-translations", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return Editions(doc.RootElement);
        }

        public async Task<IReadOnlyList<ChannelQuranEdition>> SetQuranEditionAsync(string channelId, string language, long id, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, Channel(channelId) + "/quran-translations/" + StudioHttpClient.Segment(language), null,
                "{\"id\":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", null, cancellationToken).ConfigureAwait(false);
            return Editions(doc.RootElement);
        }

        public async Task<IReadOnlyList<ChannelQuranEdition>> ResetQuranEditionAsync(string channelId, string language, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Delete, Channel(channelId) + "/quran-translations/" + StudioHttpClient.Segment(language), null, null, null, cancellationToken).ConfigureAwait(false);
            return Editions(doc.RootElement);
        }

        internal static IReadOnlyList<ChannelQuranEdition> Editions(JsonElement root) =>
            J.Array(J.Data(root), "editions").Select(e => new ChannelQuranEdition
            {
                Language = J.Str(e, "language") ?? "",
                Id = J.Long(e, "id"),
                Name = J.Str(e, "name") ?? "",
                Source = J.Str(e, "source") switch
                {
                    "channel" => QuranEditionSource.Channel,
                    "platform" => QuranEditionSource.Platform,
                    _ => QuranEditionSource.Default,
                },
            }).ToList();
    }
}
