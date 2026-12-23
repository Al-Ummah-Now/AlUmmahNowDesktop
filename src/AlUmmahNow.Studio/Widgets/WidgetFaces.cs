using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>
/// Turns the figures into what each widget says, in the app's language and with the same sums and formatters as the Analytics
/// page, so a number on the desktop is the number on the page.
/// </summary>
public static class WidgetFaces
{
    /// <param name="now">The app's clock</param>
    /// <param name="zone">For the time the figures are from; null is the computer's</param>
    /// <param name="several">The account has more than one channel, so the widget says whose numbers it has</param>
    public static WidgetFace Of(WidgetKind kind, WidgetSize size, WidgetSnapshot snapshot, Localizer l, DateTimeOffset now, TimeZoneInfo? zone = null, bool several = false)
    {
        var maker = new Maker(kind, size, snapshot, l, now, zone, several);
        var face = maker.Face();
        return face with { Spoken = Spoken(face, l) };
    }

    public static string NameOf(WidgetKind kind, Localizer l) => l[kind switch
    {
        WidgetKind.Channel => "studio.widgets.kind.channel",
        WidgetKind.Views => "studio.analytics.views",
        WidgetKind.Subscribers => "studio.widgets.kind.subscribers",
        WidgetKind.WatchTime => "studio.analytics.watchTime",
        WidgetKind.Latest => "studio.dashboard.latest",
        WidgetKind.Top => "studio.widgets.kind.top",
        WidgetKind.Live => "studio.widgets.kind.live",
        _ => "studio.widgets.kind.audience",
    }];

    public static string NameOf(WidgetSize size, Localizer l) => l[size switch
    {
        WidgetSize.Small => "studio.design.style.space.s",
        WidgetSize.Medium => "studio.design.style.space.m",
        _ => "studio.design.style.space.l",
    }];

    public static string NameOf(WidgetSet set, Localizer l) => l["studio.widgets.set." + set.ToString().ToLowerInvariant()];

    /// <summary>What a list calls a widget: its kind, and what tells it from another of that kind beside it.</summary>
    public static string TitleOf(WidgetPlace place, IEnumerable<WidgetPlace> beside, Localizer l)
    {
        var name = NameOf(place.Kind, l);
        var others = beside.Where(p => p.Kind == place.Kind && p.Id != place.Id).ToList();
        return others.Count == 0 ? name : l.Join(name, WidgetBoard.HasPeriod(place.Kind) ? NameOf(place.Period, l) : null, NameOf(place.Size, l));
    }

    /// <summary>"Last 28 days", as on the Analytics page.</summary>
    public static string NameOf(AnalyticsRangePreset period, Localizer l) => period == AnalyticsRangePreset.Days7
        ? l.Format("studio.analytics.days7", 7)
        : l.Plural("studio.analytics.days", AnalyticsDateWindow.DaysFor(period));

    public static string NameOf(WidgetPace pace, Localizer l) => l["studio.widgets.pace." + pace switch
    {
        WidgetPace.NearRealTime => "live",
        WidgetPace.Minutes5 => "5",
        WidgetPace.Minutes15 => "15",
        WidgetPace.Minutes30 => "30",
        WidgetPace.Hour => "60",
        _ => "manual",
    }];

    private static string Spoken(WidgetFace face, Localizer l)
    {
        var parts = new List<string?> { face.Label, face.Owner?.Line, face.LongContext ?? face.Context, face.OnAir };
        if (face.Loading) parts.Add(l["studio.widgets.loading"]);
        if (face.Message is { } message) parts.AddRange([message.Title, message.Body]);
        if (face.Headline is { } headline) parts.Add((headline.Number + " " + headline.After.Trim() + " " + face.HeadlineNote).Replace("  ", " ").Trim());
        parts.Add(face.Line);
        parts.Add(face.Note);
        if (face.Aside is { } aside) parts.Add(Changed(aside.Sign, aside.Figure, l) + (aside.Caption.Length > 0 ? " " + aside.Caption : ""));
        parts.AddRange(face.Stats.Select(s => l.Format("studio.analytics.readout", s.Label, s.Value) + (s.Note is { } note ? " " + Changed(s.Sign, note, l) : "")));
        foreach (var group in face.Groups)
        {
            parts.Add(group.Title);
            parts.AddRange(group.Rows.Select(r => l.Format("studio.analytics.readout", r.Name, r.Value)));
        }

        parts.AddRange(face.Clips.Select(c => c.Value.Length > 0 ? l.Format("studio.analytics.readout", Localizer.Isolate(c.Title), c.Value) : c.Title));
        if (face.Chart?.To is { } today) parts.Add(today);
        parts.Add(face.Stamp?.Long);
        return string.Join(l.IsRtl ? "، " : ", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct());
    }

    private static string Changed(WidgetSign sign, string figure, Localizer l) => sign switch
    {
        WidgetSign.Up => l.Format("studio.widgets.spoken.up", figure),
        WidgetSign.Down => l.Format("studio.widgets.spoken.down", figure),
        _ => figure,
    };

    private sealed class Maker(WidgetKind kind, WidgetSize size, WidgetSnapshot now, Localizer l, DateTimeOffset clock, TimeZoneInfo? zone, bool several)
    {
        private bool Small => size == WidgetSize.Small;
        private bool Large => size == WidgetSize.Large;
        private string Period => NameOf(now.Range, l);
        private string? Channel => now.Channel is { } channel ? Localizer.Isolate(channel.Name) : null;

        public WidgetFace Face()
        {
            var timed = kind is not (WidgetKind.Latest or WidgetKind.Live);
            var blank = new WidgetFace(kind, size, l.IsRtl, NameOf(kind, l), timed ? Period : "")
            {
                LongContext = !timed ? Channel : Channel is { } name ? Period + l.Separator + name : null,
            };
            if (now.Problem != WidgetProblem.None) return blank with { Context = "", LongContext = null, Message = Matter(now.Problem) };
            if (now.Channel is not { } channel) return blank with { Loading = true };
            if (kind == WidgetKind.Channel) blank = blank with { Label = Channel!, Context = several ? "" : Period, LongContext = null };
            if (several) blank = blank with { LongContext = null, Owner = new WidgetOwnerLine(kind == WidgetKind.Channel ? Period : Channel!, channel.Picture, Initials.For(channel.Name) ?? Initials.FirstLetter(channel.Name)) };
            if (kind == WidgetKind.Live ? !channel.SeesLive : !channel.SeesAnalytics) return blank with { Message = Matter(WidgetProblem.NoAccess) };
            return kind switch
            {
                WidgetKind.Top => With(now.Top, blank, Top),
                WidgetKind.Latest => Latest(blank),
                WidgetKind.Live => With(now.Streams, blank, Live),
                _ => With(now.Period, blank, OfPeriod),
            };
        }

        /// <summary>The figures of a part, with their time; or that they are on their way, or what is the matter.</summary>
        private WidgetFace With<T>(WidgetPiece<T> piece, WidgetFace blank, Func<T, WidgetFace, WidgetFace> make) where T : class
        {
            if (piece.Value is not { } value) return piece.Problem == WidgetProblem.None ? blank with { Loading = true } : blank with { Message = Matter(piece.Problem) };
            var at = piece.At ?? clock;
            // The server may say its own counters are older than its answer
            var counted = value switch { WidgetPeriod p => p.Data.TotalsUpdatedAt, WidgetVideo v => v.Data.TotalsUpdatedAt, _ => null };
            if (counted < at) at = counted.Value;
            var local = TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local);
            var today = TimeZoneInfo.ConvertTime(clock, zone ?? TimeZoneInfo.Local).Date == local.Date;
            var time = Clock(at);
            var full = today ? time : Localizer.Isolate(l.ShortDate(local.Date) + (l.IsRtl ? "، " : ", ") + time);
            var sign = piece.Problem switch { WidgetProblem.None => WidgetSign.Clock, WidgetProblem.Offline => WidgetSign.Offline, _ => WidgetSign.Warning };
            var stamp = new WidgetStamp(sign, today ? time : Localizer.Isolate(l.ShortDate(local.Date)), l.Format("studio.widgets.updated", full));
            return make(value, blank with { Stamp = stamp });
        }

        private WidgetMessage Matter(WidgetProblem problem) => problem switch
        {
            WidgetProblem.SignedOut when now.Expired || now.Problem == WidgetProblem.None =>
                new(WidgetSign.Key, l["studio.shell.reauthTitle"], l["studio.widgets.signIn.body"], l["studio.widgets.openStudio"], WidgetAction.OpenStudio),
            WidgetProblem.SignedOut => new(WidgetSign.Key, l["studio.widgets.signIn.title"], l["studio.widgets.signIn.body"], l["auth.signIn"], WidgetAction.OpenStudio),
            WidgetProblem.NoChannel => new(WidgetSign.Channel, l["studio.shell.noChannelTitle"], l["studio.widgets.noChannel.body"], l["studio.widgets.openStudio"], WidgetAction.OpenStudio),
            WidgetProblem.ChannelGone => new(WidgetSign.Channel, l["studio.widgets.gone.title"], l["studio.widgets.gone.body"], l["studio.widgets.gone.button"], WidgetAction.Menu),
            WidgetProblem.NoAccess when kind == WidgetKind.Live => new(WidgetSign.Lock, l["studio.widgets.noLive.title"], l["studio.widgets.noLive.body"]),
            WidgetProblem.NoAccess => new(WidgetSign.Lock, l["studio.widgets.noAccess.title"], l["studio.widgets.noAccess.body"]),
            WidgetProblem.Offline => new(WidgetSign.Offline, l["studio.widgets.offline.title"], l["studio.widgets.offline.body"], l["action.retry"], WidgetAction.Refresh),
            _ => new(WidgetSign.Warning, l["studio.widgets.failed.title"], l["studio.widgets.failed.body"], l["action.retry"], WidgetAction.Refresh),
        };

        private WidgetMessage NoVideos => new(WidgetSign.Film, l["studio.widgets.empty.title"], l["studio.widgets.empty.body"], l["studio.tab.upload"], WidgetAction.OpenUploads);

        // ---- The period ----

        private WidgetFace OfPeriod(WidgetPeriod period, WidgetFace face)
        {
            var data = period.Data;
            if (data is { TotalVideos: 0, TotalViews: 0 } && data.Daily.All(d => d.Views == 0)) return face with { Message = NoVideos };
            var sum = AnalyticsPeriodTotals.Sum(data.Daily);
            var before = now.Compared is { } compared ? AnalyticsPeriodTotals.Sum(compared.Daily) : null;
            return kind switch
            {
                WidgetKind.Channel => Overview(data, sum, before, face),
                WidgetKind.Views => Views(data, sum, before, face),
                WidgetKind.Subscribers => Subscribers(data, sum, face),
                WidgetKind.WatchTime => WatchTime(data, sum, before, face),
                _ => Audience(data.Traffic, face),
            };
        }

        private WidgetFace Overview(StudioChannelAnalyticsData data, AnalyticsPeriodTotals sum, AnalyticsPeriodTotals? before, WidgetFace face)
        {
            var subscribers = new WidgetStat(l["studio.widgets.kind.subscribers"], l.Stat(data.TotalSubscribers));
            var gained = sum.Subscribers > 0 ? subscribers with { Note = l.Stat(sum.Subscribers), Sign = WidgetSign.Up, Tone = WidgetTone.Good } : subscribers;
            var watch = Compared(l["studio.analytics.watchTime"], Watched(sum.WatchTimeSeconds), sum.WatchTimeSeconds, before?.WatchTimeSeconds);
            var length = Compared(l["studio.widgets.avgView"], l.Duration(sum.AvgViewDurationSeconds), sum.AvgViewDurationSeconds, before?.AvgViewDurationSeconds);
            return face with
            {
                Headline = Split(l.Views(sum.Views)),
                Aside = Change(sum.Views, before?.Views),
                Chart = Large ? Days(data.Daily, d => d.Views, v => l.Compact(v)) : null,
                Stats = Small ? [gained, watch with { Note = null, Sign = WidgetSign.None }]
                    : !Large ? [gained, watch, length]
                    : [
                        subscribers,
                        Compared(l["studio.analytics.subscribers"], l.Stat(sum.Subscribers), sum.Subscribers, before?.Subscribers),
                        watch,
                        length,
                        Compared(l["studio.analytics.likes"], l.Stat(sum.Likes), sum.Likes, before?.Likes),
                        Compared(l["studio.analytics.comments"], l.Stat(sum.Comments), sum.Comments, before?.Comments),
                    ],
            };
        }

        private WidgetFace Views(StudioChannelAnalyticsData data, AnalyticsPeriodTotals sum, AnalyticsPeriodTotals? before, WidgetFace face)
        {
            var days = data.Daily;
            var chart = Days(days, d => d.Views, v => l.Compact(v));
            var best = days.Count > 0 && sum.Views > 0 ? days.MaxBy(d => d.Views) : null;
            var average = days.Count > 0 ? (double)sum.Views / days.Count : 0;
            if (chart != null && Large && now.Compared is { } compared && compared.Daily.Count == days.Count && before is { Views: > 0 })
                chart = chart with { Before = compared.Daily.Select(d => (double)d.Views).ToList(), Middle = l["studio.widgets.periodBefore"], Top = l.Compact(days.Concat(compared.Daily).Max(d => d.Views)) };
            else if (chart != null && !Small && best != null)
                chart = chart with { Average = average, Middle = l.Format("studio.widgets.averageDay", l.Compact(Math.Round(average))) };
            var stats = new List<WidgetStat>();
            if (Large)
            {
                if (best != null) stats.Add(new WidgetStat(l["studio.widgets.bestDay"], l.Stat(best.Views), Localizer.Isolate(l.ShortDate(best.Day))));
                stats.Add(new WidgetStat(l["studio.widgets.aDay"], l.Stat(Math.Round(average))));
                if (before != null) stats.Add(new WidgetStat(l["studio.widgets.periodBefore"], l.Stat(before.Views)));
                stats.Add(new WidgetStat(l["studio.analytics.allTime"], l.Stat(data.TotalViews)));
            }

            return face with { Headline = Split(l.Stat(sum.Views)), Aside = Change(sum.Views, before?.Views), Chart = chart, Stats = stats };
        }

        private WidgetFace Subscribers(StudioChannelAnalyticsData data, AnalyticsPeriodTotals sum, WidgetFace face) => face with
        {
            Headline = Split(l.Stat(data.TotalSubscribers)),
            Aside = new WidgetAside(sum.Subscribers > 0 ? WidgetSign.Up : WidgetSign.Level, l.Number(sum.Subscribers), sum.Subscribers > 0 ? WidgetTone.Good : WidgetTone.Quiet,
                Small ? Period : l["studio.analytics.subscribers"]),
            Chart = Days(data.Daily, d => d.Subscribers, v => l.Compact(v)) is { } chart
                ? chart with { Middle = !Small && sum.Subscribers > 0 ? Best(data.Daily, d => d.Subscribers, v => l.Compact(v)) : null } : null,
        };

        private WidgetFace WatchTime(StudioChannelAnalyticsData data, AnalyticsPeriodTotals sum, AnalyticsPeriodTotals? before, WidgetFace face)
        {
            // One unit for every day, as the page's chart has it
            var hours = Localizer.WatchTimeUsesHours(data.Daily.Count > 0 ? data.Daily.Max(d => d.WatchTimeSeconds) : 0);
            var chart = Days(data.Daily, d => d.WatchTimeSeconds, v => l.WatchTime(v, hours));
            return face with
            {
                Headline = Split(Watched(sum.WatchTimeSeconds)),
                Aside = Change(sum.WatchTimeSeconds, before?.WatchTimeSeconds),
                Chart = chart is null || Small ? chart : chart with { Middle = l.Format("studio.analytics.readout", l["studio.widgets.avgView"], l.Duration(sum.AvgViewDurationSeconds)) },
            };
        }

        private WidgetFace Audience(TrafficData traffic, WidgetFace face)
        {
            var groups = new List<WidgetGroup>();
            void Add(string title, IReadOnlyList<TrafficBreakdownRow> rows, Func<string, string> name, int most)
            {
                if (rows.Count > 0) groups.Add(new WidgetGroup(l[title], rows.Take(most).Select(r => new WidgetRow(name(r.Key), Share(r), r.Share, l.Compact(r.Views))).ToList()));
            }

            Add("studio.analytics.traffic.title", traffic.TrafficRows(), k => Named("studio.analytics.traffic.source.", k), Large ? 4 : 5);
            if (Large)
            {
                Add("studio.analytics.origin.countriesTitle", traffic.OriginRows(traffic.Countries, limit: 3), k => k == TrafficData.OtherOrigin ? l["studio.analytics.origin.otherCountries"] : l.CountryName(k), 4);
                Add("studio.analytics.origin.devicesTitle", traffic.OriginRows(traffic.Devices), k => Named("studio.analytics.origin.device.", k), 3);
            }

            return groups.Count > 0 ? face with { Groups = groups }
                : face with { Message = new WidgetMessage(WidgetSign.Globe, l["studio.widgets.noAudience.title"], l["studio.widgets.noAudience.body"]) };
        }

        private string Named(string prefix, string key) => l[prefix + key] is var name && name == prefix + key ? key : name;

        private string Share(TrafficBreakdownRow row) => row.Views > 0 && row.Share < 0.005 ? l.Format("studio.analytics.lessThanOnePercent", l.Percent(0.01)) : l.Percent(row.Share);

        // ---- Videos ----

        private WidgetFace Top(WidgetTop top, WidgetFace face)
        {
            if (top.Items.Count == 0) return face with { Message = new WidgetMessage(WidgetSign.Rank, l["studio.widgets.noTop.title"], l["studio.widgets.noTop.body"]) };
            return face with
            {
                Clips = top.Items.Take(Large ? 6 : 3).Select(v => v.IsPublic
                    ? new WidgetClip(v.VideoId, Picture(v.ThumbnailUrl), v.TitleFor(l.Language), l.Views(v.Views), l.Join(l.Views(v.Views), Length(v.AvgViewDurationSeconds)))
                    : new WidgetClip(v.VideoId, null, l["studio.widgets.privateVideo"], l.Views(v.Views), l.Join(l.Views(v.Views), Length(v.AvgViewDurationSeconds)), Hidden: true)).ToList(),
            };
        }

        private string? Length(double seconds) => Large && seconds > 0 ? l.Format("studio.analytics.readout", l["studio.widgets.avgView"], l.Duration(seconds)) : null;

        private WidgetFace Latest(WidgetFace face)
        {
            if (now.Newest.Value is not { } newest)
                return now.Newest.Problem == WidgetProblem.None ? face with { Loading = true } : face with { Message = Matter(now.Newest.Problem) };
            if (newest.Video is not { } video) return face with { Message = NoVideos };
            return With(now.Video, face, (figures, with) =>
            {
                var data = figures.Data;
                var clip = new WidgetClip(video.Id, Picture(video.ThumbnailUrl), video.TitleFor(l.Language), "", video.DateCreated is { } at ? l.Format("studio.widgets.published", l.RelativeTime(at, clock)) : null);
                var chart = Large && Days(data.Daily, d => d.Views, v => l.Compact(v)) is { } days ? days with { Top = null } : null;
                var since = video.DateCreated is { } made && data.Daily.Count > 0 && made.UtcDateTime.Date >= data.Daily[0].Day.Date;
                List<WidgetStat> stats =
                [
                    // Since it was published, as on the video's own page
                    new(l["studio.analytics.views"], l.Stat(data.Views)), new(l["studio.analytics.likes"], l.Stat(data.Likes)), new(l["studio.analytics.comments"], l.Stat(data.Comments)),
                ];
                if (Large) stats.AddRange([new(l["studio.analytics.watchTime"], Watched(data.WatchTimeSeconds)), new(l["studio.widgets.avgView"], l.Duration(data.AvgViewDurationSeconds))]);
                return with with
                {
                    Clips = [clip],
                    Chart = chart,
                    Stats = stats,
                    // The chart's days, which the last two figures are of too
                    ChartTitle = Large ? l["studio.analytics.viewsChart"] : null,
                    ChartSpan = !Large ? null : since ? l["studio.widgets.sincePublished"] : l.Plural("studio.analytics.days", WidgetFeed.VideoDays),
                };
            });
        }

        private static Uri? Picture(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.IsFile) ? uri : null;

        // ---- Live ----

        private WidgetFace Live(WidgetStreams streams, WidgetFace face)
        {
            if (streams.OnAir is { } on)
            {
                var state = now.Air.Value is { } air && air.StreamId == on.Id ? air : null;
                var began = state?.StartedAt ?? on.ActualStartTime;
                var time = began is { } from ? For(clock - from) : null;
                // Viewers only when the server counts them: no count is not zero
                var viewers = state?.Viewers;
                return face with
                {
                    OnAir = l["studio.live.status.live"],
                    Headline = viewers is { } count ? Split(l.Number(count)) : time is null ? null : Split(time),
                    HeadlineNote = viewers is not null ? l["studio.widgets.watchingNow"] : time is null ? null : l["studio.widgets.onAirFor"],
                    Aside = viewers is null || time is null ? null : new WidgetAside(WidgetSign.None, time, WidgetTone.Quiet, l["studio.widgets.onAirFor"]),
                    Line = Title(on),
                    Note = began is { } first ? l.Format("studio.widgets.startedAt", Clock(first)) : null,
                    Stamp = now.Air.At is { } at && state != null ? With(now.Air, face, (_, f) => f).Stamp : face.Stamp,
                };
            }

            if (streams.Next is { ScheduledStartTime: { } start } next)
            {
                var local = TimeZoneInfo.ConvertTime(start, zone ?? TimeZoneInfo.Local);
                return face with
                {
                    Label = l["studio.widgets.nextLive"],
                    Headline = Split(l.ShortDate(local.Date)),
                    Aside = new WidgetAside(WidgetSign.None, Clock(start), WidgetTone.Quiet, Until(start - clock)),
                    Line = Title(next),
                    Note = next.Kind == StudioLiveKind.Premiere ? l["live.premiere"] : null,
                };
            }

            return face with { Message = new WidgetMessage(WidgetSign.Air, l["studio.widgets.noStream.title"], l["studio.widgets.noStream.body"], l["studio.widgets.goLive"], WidgetAction.OpenLive) };
        }

        private string Clock(DateTimeOffset at) => l.MinuteOfDay((int)TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).TimeOfDay.TotalMinutes);

        private string Title(StudioLiveStream stream) => stream.IsPrivate ? l["studio.widgets.privateStream"] : stream.Title;

        private string For(TimeSpan time) => time.TotalMinutes < 1 ? l.WatchTimeInUnit(1, false) : time.TotalHours < 1 ? l.WatchTimeInUnit(Math.Floor(time.TotalMinutes), false)
            : l.WatchTimeInUnit(Math.Floor(time.TotalHours), true) + (time.Minutes > 0 ? " " + l.WatchTimeInUnit(time.Minutes, false) : "");

        private string Until(TimeSpan time) => time.TotalMinutes < 1 ? l["studio.widgets.soon"]
            : time.TotalHours < 24 ? l.Format("studio.widgets.in", For(time)) : l.Plural("studio.widgets.inDays", (long)time.TotalDays);

        // ---- Small tools ----

        private WidgetChart? Days(IReadOnlyList<DailyMetric> days, Func<DailyMetric, double> value, Func<double, string> say)
        {
            if (days.Count < 2) return null;
            var values = days.Select(value).ToList();
            return new WidgetChart(values, Bars: days.Count <= 31, Localizer.Isolate(l.ShortDate(days[0].Day)), l.Format("studio.widgets.today", say(values[^1])))
            {
                Top = Large && values.Max() > 0 ? say(values.Max()) : null,
            };
        }

        private string? Best(IReadOnlyList<DailyMetric> days, Func<DailyMetric, double> value, Func<double, string> say) =>
            days.Count > 0 && days.MaxBy(value) is { } best ? l.Format("studio.widgets.bestDayLine", say(value(best)), Localizer.Isolate(l.ShortDate(best.Day))) : null;

        /// <summary>None is a word in Arabic, as in every tile: «٠» on its own is a dot.</summary>
        private string Watched(double seconds) => seconds < 1 && l.IsRtl ? l["stat.zero"] : l.WatchTime(seconds);

        private WidgetAside? Change(double current, double? previous) => AnalyticsViewModel.ChangePercent(current, previous) is not { } change
            ? SaysDays ? new WidgetAside(WidgetSign.None, "", WidgetTone.Quiet, Period) : null
            : new WidgetAside(Arrow(change), l.Percent(Math.Abs(change) / 100.0), Mood(change), SaysDays ? Period : l["studio.widgets.thanBefore"]);

        /// <summary>A small widget has no other place to say which days, unless its second line does.</summary>
        private bool SaysDays => Small && !(several && kind == WidgetKind.Channel);

        private WidgetStat Compared(string label, string value, double current, double? previous) => AnalyticsViewModel.ChangePercent(current, previous) is not { } change
            ? new WidgetStat(label, value)
            : new WidgetStat(label, value, l.Percent(Math.Abs(change) / 100.0), Arrow(change), Mood(change));

        private static WidgetSign Arrow(int change) => change > 0 ? WidgetSign.Up : change < 0 ? WidgetSign.Down : WidgetSign.Level;

        private static WidgetTone Mood(int change) => change > 0 ? WidgetTone.Good : change < 0 ? WidgetTone.Bad : WidgetTone.Quiet;

        /// <summary>"15.6K views" is a number and what follows it; a word on its own («لا يوجد», «ألفان») is the number.</summary>
        internal static WidgetHeadline Split(string text)
        {
            text = string.Concat(text.Where(c => c is not ('\u2066' or '\u2067' or '\u2068' or '\u2069')));
            var end = 0;
            while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '.' or ',' or '\u066B' or '\u066C')) end++;
            return end == 0 ? new WidgetHeadline(text) : new WidgetHeadline(text[..end], text[end..]);
        }
    }
}
