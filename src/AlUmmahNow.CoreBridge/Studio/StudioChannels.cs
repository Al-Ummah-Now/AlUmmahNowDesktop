using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// The web Studio's channel switcher actions (StudioFrame): Create channel and Leave this channel. View channel is a
    /// short link (<see cref="ShortLinks.ChannelHandle"/>), no call.
    /// </summary>
    public interface IStudioChannelsApi
    {
        /// <summary>POST /api/channels {name}: the new channel's id. 403 <c>terms_required</c> until the creator Terms are accepted.</summary>
        Task<string> CreateChannelAsync(string name, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/channels/:id/members/:userId with the caller's own id: leaves a channel they help run.</summary>
        Task LeaveChannelAsync(string channelId, string userId, CancellationToken cancellationToken = default);
    }

    /// <summary><see cref="IStudioChannelsApi"/> over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioChannelsClient : IStudioChannelsApi
    {
        /// <summary>The server's channel name limit.</summary>
        public const int MaxNameLength = 100;

        private readonly StudioHttpClient _http;

        public StudioChannelsClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        public static string CreateBody(string name)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("name", name.Trim());
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public async Task<string> CreateChannelAsync(string name, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A channel needs a name", nameof(name));
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, "/api/channels", null, CreateBody(name), null, cancellationToken).ConfigureAwait(false);
            var result = J.Result(doc.RootElement);
            var channel = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("channel", out var c) ? c : result;
            return J.Str(channel, "id") ?? throw new StudioApiException("The new channel has no id", 200);
        }

        public async Task LeaveChannelAsync(string channelId, string userId, CancellationToken cancellationToken = default)
        {
            var path = "/api/channels/" + StudioHttpClient.Segment(channelId) + "/members/" + StudioHttpClient.Segment(userId);
            (await _http.SendJsonAsync(HttpMethod.Delete, path, channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();
        }
    }
}
