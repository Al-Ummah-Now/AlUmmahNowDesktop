using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.PlaylistSuggest
{
    /// <summary>
    /// Suggested playlists and suggested videos in Studio (wiki AUN-PLAYLIST-SUGGEST, /api/v1/playlist-suggestions).
    /// Backed by AlUmmahNow.Core (<c>CorePlaylistSuggestApi</c>) in the apps and <c>DemoPlaylistSuggestApi</c> in demo scenes.
    /// Every call names the channel: suggestions are per channel and need <c>playlist.manage</c> there (D15).
    /// </summary>
    public interface IPlaylistSuggestApi
    {
        Task<PlaylistSuggestionsPage> ListAsync(string channelId, PlaylistSuggestionStatus status, string? cursor, int limit, CancellationToken cancellationToken = default);
        Task<PlaylistSuggestion> GetAsync(string channelId, string id, CancellationToken cancellationToken = default);
        Task DismissAsync(string channelId, string id, string revision, string actionKey, CancellationToken cancellationToken = default);
        Task RestoreAsync(string channelId, string id, string actionKey, CancellationToken cancellationToken = default);
        Task AcceptAsync(string channelId, string id, string playlistId, string actionKey, CancellationToken cancellationToken = default);
        Task<PlaylistSuggestJob> ScanAsync(string channelId, string actionKey, CancellationToken cancellationToken = default);
        Task<PlaylistSuggestJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default);

        /// <summary>Waits until the job settles: Core's poller (from 2 s with backoff and jitter, at most 30 s).</summary>
        Task<PlaylistSuggestJob> PollJobAsync(string channelId, PlaylistSuggestJob job, CancellationToken cancellationToken = default);

        /// <summary>The picker's Suggested row (D14): seeded by the playlist being edited and the newest picked ids.</summary>
        Task<IReadOnlyList<SuggestedVideo>> SuggestedVideosAsync(string channelId, string? playlistId, IReadOnlyList<string> seed, int limit, CancellationToken cancellationToken = default);

        /// <summary>One key per user action, kept for any retry of that action.</summary>
        string NewActionKey();
    }

    /// <summary>The 2 s to 30 s jittered schedule Core's poller uses, for test and demo clients that poll by hand.</summary>
    public static class PlaylistSuggestPoller
    {
        public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(2);
        public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

        public static TimeSpan NextDelay(int attempt, double jitterUnit)
        {
            var clamped = Math.Max(0, Math.Min(1, jitterUnit));
            var baseSeconds = Math.Min(MaxDelay.TotalSeconds, InitialDelay.TotalSeconds * Math.Pow(2, Math.Max(0, attempt)));
            return TimeSpan.FromSeconds(Math.Min(MaxDelay.TotalSeconds, baseSeconds * (0.8 + 0.4 * clamped)));
        }

        public static async Task<PlaylistSuggestJob> PollAsync(
            Func<CancellationToken, Task<PlaylistSuggestJob>> fetch,
            PlaylistSuggestJob initial,
            Func<TimeSpan, CancellationToken, Task> delay,
            Func<double> jitter,
            CancellationToken cancellationToken)
        {
            var current = initial;
            for (var step = 0; current.IsActive && !cancellationToken.IsCancellationRequested; step++)
            {
                await delay(NextDelay(step, jitter()), cancellationToken).ConfigureAwait(false);
                current = await fetch(cancellationToken).ConfigureAwait(false);
            }
            return current;
        }
    }
}
