using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Live
{
    /// <summary>
    /// What is live on one channel's page: on air now, coming, and past streams that can be watched. It is read apart from
    /// the page's videos and posts, so neither waits for the other or fails with it.
    /// </summary>
    public sealed class ChannelLiveViewModel
    {
        /// <summary>Between reads while the page is on screen. Only what is on air is asked for then: one call a minute.</summary>
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        /// <summary>A stream this long past its time never started (the server's rule for a channel's live section).</summary>
        public static readonly TimeSpan NeverStarted = TimeSpan.FromHours(6);

        /// <summary>Coming back to the window sooner than this after a read asks for nothing.</summary>
        private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(15);

        /// <summary>Pages of ended streams read in a row to find the first recordings.</summary>
        private const int PagesForRecordings = 3;

        private readonly string _channelId;
        private readonly ILiveClient _live;
        private readonly Localizer _localizer;
        private readonly CancellationToken _token;
        private readonly Func<DateTimeOffset> _now;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly HashSet<LiveStatus> _read = new();
        private IReadOnlyList<LiveCardViewModel> _newest = Array.Empty<LiveCardViewModel>();
        private IReadOnlyList<LiveCardViewModel> _older = Array.Empty<LiveCardViewModel>();
        private string? _pastNext;
        private bool _isIncomplete;
        private int _latest;
        private TimeSpan _wait;
        private DateTimeOffset _readAt = DateTimeOffset.MinValue;

        /// <param name="token">Canceled when the page is gone.</param>
        public ChannelLiveViewModel(string channelId, ILiveClient live, Localizer localizer, CancellationToken token,
            Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            _channelId = channelId;
            _live = live;
            _localizer = localizer;
            _token = token;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            _delay = delay ?? Task.Delay;
        }

        /// <summary>Other streams than before, or a failure that came or went. A viewer count alone changes only its card.</summary>
        public event Action? Changed;

        public IReadOnlyList<LiveCardViewModel> OnAir { get; private set; } = Array.Empty<LiveCardViewModel>();

        /// <summary>The soonest first.</summary>
        public IReadOnlyList<LiveCardViewModel> Coming { get; private set; } = Array.Empty<LiveCardViewModel>();

        /// <summary>Over, with a recording; the newest first.</summary>
        public IReadOnlyList<LiveCardViewModel> Past => _newest.Concat(_older.Where(o => _newest.All(n => n.Id != o.Id))).ToList();

        /// <summary>Something could not be read and there is nothing earlier to show in its place.</summary>
        public bool HasFailed { get; private set; }

        /// <summary>The first read has come back, with an answer or without.</summary>
        public bool IsReady { get; private set; }
        public bool IsEmpty => OnAir.Count + Coming.Count + _newest.Count + _older.Count == 0;
        public bool HasMorePast => _pastNext != null;
        public bool IsLoadingMore { get; private set; }

        /// <summary>The window is minimized or covered: nothing is asked for.</summary>
        public bool IsHidden { get; set; }

        /// <summary>Asks once a minute while the page is on screen, until it is gone. The first read is the page's own.</summary>
        public async Task FollowAsync()
        {
            try
            {
                while (!_token.IsCancellationRequested)
                {
                    await _delay(_wait > Interval ? _wait : Interval, _token);
                    if (!IsHidden) await RefreshAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // The page is gone
            }
        }

        /// <summary>The person is back at the window.</summary>
        public Task ReturnAsync() => IsReady && _now() - _readAt >= Fresh && _wait == TimeSpan.Zero ? LoadAsync() : Task.CompletedTask;

        /// <summary>Everything. The latest read is the one that is shown.</summary>
        public async Task LoadAsync()
        {
            var load = ++_latest;
            // A shorter read that comes in between must not leave this one's half undone
            _isIncomplete = true;
            var onAir = AnswerAsync(() => _live.ChannelStreamsAsync(_channelId, LiveStatus.Live, null, _token));
            var coming = AnswerAsync(() => _live.ChannelStreamsAsync(_channelId, LiveStatus.Scheduled, null, _token));
            var past = AnswerAsync(() => RecordingsAsync(null));
            await Task.WhenAll(onAir, coming, past);
            if (load != _latest || _token.IsCancellationRequested) return;
            var before = Shape();
            _wait = TimeSpan.Zero;
            _isIncomplete = false;
            _readAt = _now();
            if (Take(await onAir, LiveStatus.Live) is { } live) OnAir = Cards(live.Streams.Where(s => s.Status == LiveStatus.Live));
            if (Take(await coming, LiveStatus.Scheduled) is { } next) Coming = Cards(Upcoming(next.Streams));
            if (Take(await past, LiveStatus.Ended) is { } over)
            {
                _newest = Cards(over.Streams);
                if (_older.Count == 0) _pastNext = over.Next;
            }

            HasFailed = _read.Count < 3;
            var first = !IsReady;
            IsReady = true;
            if (first || Shape() != before) Changed?.Invoke();
        }

        /// <summary>What is on air, and everything again when that changed: a stream that ended has become a recording.</summary>
        public async Task RefreshAsync()
        {
            if (_isIncomplete || !IsReady)
            {
                await LoadAsync();
                return;
            }

            var load = ++_latest;
            var answer = await AnswerAsync(() => _live.ChannelStreamsAsync(_channelId, LiveStatus.Live, null, _token));
            if (load != _latest || _token.IsCancellationRequested) return;
            _wait = TimeSpan.Zero;
            _readAt = _now();
            if (Take(answer, LiveStatus.Live) is not { } page) return;
            var before = Shape();
            var streams = page.Streams.Where(s => s.Status == LiveStatus.Live).ToList();
            var isSame = new HashSet<string>(streams.Select(s => s.Id)).SetEquals(OnAir.Select(c => c.Id));
            OnAir = Cards(streams);
            if (Shape() != before) Changed?.Invoke();
            if (!isSame) await LoadAsync();
        }

        public async Task LoadMorePastAsync()
        {
            if (_pastNext is not { } cursor || IsLoadingMore) return;
            IsLoadingMore = true;
            Changed?.Invoke();
            var (page, _) = await AnswerAsync(() => RecordingsAsync(cursor));
            IsLoadingMore = false;
            if (_token.IsCancellationRequested) return;
            if (page != null && cursor == _pastNext)
            {
                var known = new HashSet<string>(Past.Select(c => c.Id));
                _older = _older.Concat(Cards(page.Streams.Where(s => !known.Contains(s.Id)))).ToList();
                _pastNext = page.Next;
            }

            Changed?.Invoke();
        }

        private IEnumerable<LiveStream> Upcoming(IEnumerable<LiveStream> streams)
        {
            var oldest = _now() - NeverStarted;
            return streams.Where(s => s.Status == LiveStatus.Scheduled && !(s.ScheduledStart <= oldest))
                .OrderBy(s => s.ScheduledStart ?? DateTimeOffset.MaxValue);
        }

        private async Task<LiveStreamsPage> RecordingsAsync(string? cursor)
        {
            var found = new List<LiveStream>();
            for (var i = 0; i < PagesForRecordings; i++)
            {
                var page = await _live.ChannelStreamsAsync(_channelId, LiveStatus.Ended, cursor, _token);
                found.AddRange(page.Streams.Where(s => s.Status == LiveStatus.Ended && s.HasRecording));
                cursor = page.Next;
                if (found.Count > 0 || cursor == null) break;
            }

            return new LiveStreamsPage(found.OrderByDescending(s => s.EndedAt ?? s.StartedAt ?? DateTimeOffset.MinValue).ToList(), cursor);
        }

        private static async Task<(LiveStreamsPage? Page, Exception? Error)> AnswerAsync(Func<Task<LiveStreamsPage>> ask)
        {
            try
            {
                return (await ask(), null);
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException || ex is OperationCanceledException)
            {
                return (null, ex);
            }
        }

        /// <summary>The page, or null when what was read before stays. Live switched off is an empty page.</summary>
        private LiveStreamsPage? Take((LiveStreamsPage? Page, Exception? Error) answer, LiveStatus status)
        {
            if (answer.Page is { } page)
            {
                _read.Add(status);
                return page;
            }

            var refused = answer.Error as CatalogException;
            if (refused is { IsNotFound: true })
            {
                _read.Add(status);
                if (status == LiveStatus.Ended)
                {
                    _older = Array.Empty<LiveCardViewModel>();
                    _pastNext = null;
                }

                return new LiveStreamsPage(Array.Empty<LiveStream>());
            }

            _isIncomplete = true;
            if (refused?.RetryAfter is { } wait && wait > _wait) _wait = wait < TimeSpan.FromHours(1) ? wait : TimeSpan.FromHours(1);
            return null;
        }

        /// <summary>One card for a stream as long as it is on the page, however often it is read.</summary>
        private IReadOnlyList<LiveCardViewModel> Cards(IEnumerable<LiveStream> streams)
        {
            var known = new Dictionary<string, LiveCardViewModel>();
            foreach (var card in OnAir.Concat(Coming).Concat(_newest).Concat(_older)) known[card.Id] = card;
            return streams.GroupBy(s => s.Id).Select(g => g.First()).Select(stream =>
            {
                if (!known.TryGetValue(stream.Id, out var card) || Shape(card.Stream) != Shape(stream)) return new LiveCardViewModel(stream, _localizer);
                card.Stream = stream;
                return card;
            }).ToList();
        }

        private string Shape() => string.Join("|", new[] { OnAir, Coming, Past }.Select(cards => string.Join(";", cards.Select(c => Shape(c.Stream)))))
            + "|" + _pastNext + "|" + HasFailed;

        private static string Shape(LiveStream s) => s.Id + "," + s.Status + "," + s.Title + "," + s.ThumbnailUrl + "," + s.ScheduledStart;
    }
}
