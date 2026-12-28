using System;
using System.Collections.Generic;
using System.Text.Json;

namespace AlUmmahNow.CoreBridge.Temporary
{
    /// <summary>
    /// The <c>collaborators</c> of an answer. The server leaves the field out when nobody is credited, when the feature is
    /// off and when it cannot read them; anything else that is not a list of channels reads the same way, and never fails
    /// the video it came with.
    /// </summary>
    internal static class CollaboratorJson
    {
        internal static IReadOnlyList<Collaborator> Parse(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("collaborators", out var list) || list.ValueKind != JsonValueKind.Array)
                return Array.Empty<Collaborator>();
            var channels = new List<Collaborator>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in list.EnumerateArray())
            {
                var name = HttpCatalogClient.ChannelNameOf(row, "name", "nameLocalized");
                if (Str(row, "id") is not { Length: > 0 } id || name.Fallback.Length == 0 || !seen.Add(id)) continue;
                channels.Add(new Collaborator(id, name, Str(row, "handle"), SafeImage(Str(row, "avatarUrl")), Flag(row, "isVerified"),
                    row.TryGetProperty("subscriberCount", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var value) ? value : (long?)null));
            }

            return channels;
        }

        internal static bool Flag(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.True;

        internal static string? SafeImage(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var image) && image.Scheme == Uri.UriSchemeHttps ? url : null;

        private static string? Str(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
