using System;
using System.Diagnostics;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.CoreBridge
{
    /// <summary>
    /// What a form does after the server said that this was too often (429): it keeps the text, says so
    /// (<see cref="TextKey"/>), and asks the server nothing until the time the answer named (<c>Retry-After</c>)
    /// is over. The person sends again; nothing is sent by itself.
    /// </summary>
    public sealed class SendPause
    {
        /// <summary>The website's words for it.</summary>
        public const string TextKey = "common.tooOften";

        /// <summary>The words say "a minute": a longer time from the server doesn't hold the form back beyond that.</summary>
        private static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);

        private readonly Func<TimeSpan> _clock;
        private TimeSpan? _until;

        /// <param name="clock">A time that only goes forward, so a corrected computer clock doesn't matter. Tests set their own.</param>
        public SendPause(Func<TimeSpan>? clock = null)
        {
            var watch = Stopwatch.StartNew();
            _clock = clock ?? (() => watch.Elapsed);
        }

        public bool IsOn => _until is { } until && _clock() < until;

        /// <summary>True when <paramref name="ex"/> says that this was too often.</summary>
        public bool Begins(Exception ex)
        {
            TimeSpan? wait;
            switch (ex)
            {
                case RateLimitedException limited: wait = limited.RetryAfter; break;
                case CatalogException { IsTooOften: true } refused: wait = refused.RetryAfter; break;
                case StudioApiException { Status: 429 }: wait = null; break;
                default: return false;
            }

            _until = wait is { } said ? _clock() + (said > Longest ? Longest : said) : null;
            return true;
        }
    }
}
