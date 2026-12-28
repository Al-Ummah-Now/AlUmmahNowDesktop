using System;
using System.Collections.Generic;
using System.Linq;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Credits
{
    /// <summary>One channel of a credit.</summary>
    public sealed class CreditedChannel
    {
        private readonly LocalizedText _name;

        public CreditedChannel(string id, LocalizedText name, string? avatarUrl, long? subscribers = null)
        {
            Id = id;
            _name = name;
            AvatarUrl = avatarUrl;
            Subscribers = subscribers;
        }

        /// <summary>Empty for an old import's own channel, which has no page.</summary>
        public string Id { get; }
        public string? AvatarUrl { get; }
        public long? Subscribers { get; }
        public string Name(string language) => _name.For(language);
    }

    /// <summary>
    /// The channels of a video or recording that credits others: its own first, then the others in the order that channel
    /// chose. Nothing here for an item that credits nobody, which shows its channel as it always did.
    /// </summary>
    public sealed class ChannelCredit
    {
        /// <summary>How many pictures a stack has at most.</summary>
        public const int Pictures = 3;

        private ChannelCredit(IReadOnlyList<CreditedChannel> channels, bool namesOnly)
        {
            Channels = channels;
            NamesOnly = namesOnly;
        }

        public IReadOnlyList<CreditedChannel> Channels { get; }

        /// <summary>Made for kids: no links, counts or Subscribe.</summary>
        public bool NamesOnly { get; }

        /// <summary>The channels whose pictures are stacked.</summary>
        public IEnumerable<CreditedChannel> Stack => Channels.Take(Pictures);

        public static ChannelCredit? Of(Video video) =>
            Of(video.ChannelId, video.ChannelName, video.ChannelAvatarUrl, video.Collaborators, video.MadeForKids);

        public static ChannelCredit? Of(LiveStream stream) =>
            Of(stream.ChannelId, stream.ChannelName, stream.ChannelAvatarUrl, stream.Collaborators, stream.MadeForKids);

        public static ChannelCredit? Of(ViewerSearchItem item) => item.Collaborators == null ? null :
            Of(item.ChannelId, item.Attribution ?? new LocalizedText(item.Subtitle ?? ""), item.AvatarUrl, item.Collaborators, false);

        private static ChannelCredit? Of(string? id, LocalizedText name, string? avatar, IReadOnlyList<Collaborator> others, bool namesOnly)
        {
            var credited = others.Where(c => c.Id != id).ToList();
            if (credited.Count == 0 || string.IsNullOrWhiteSpace(name.Fallback)) return null;
            return new ChannelCredit(new[] { new CreditedChannel(id ?? "", name, avatar) }
                .Concat(credited.Select(c => new CreditedChannel(c.Id, c.Name, c.AvatarUrl, c.Subscribers))).ToList(), namesOnly);
        }

        public CreditText Text(Localizer localizer) => new CreditText(this, localizer);
    }

    /// <summary>
    /// A credit's words. Two channels are both named where both names fit whole, else the first and "and 1 more"; from
    /// three it is always the first and how many follow. The first name may be cut, what follows never is.
    /// </summary>
    public sealed class CreditText
    {
        public CreditText(ChannelCredit credit, Localizer localizer)
        {
            var others = credit.Channels.Count - 1;
            First = credit.Channels[0].Name(localizer.Language);
            More = localizer.Plural("collab.more", others);
            Both = others == 1 ? Second(credit.Channels[1].Name(localizer.Language), localizer) : null;
            _localizer = localizer;
            Line = Join(First, Both ?? More);
        }

        private readonly Localizer _localizer;

        public string First { get; }

        /// <summary>"and 3 more".</summary>
        public string More { get; }

        /// <summary>"and" with the second of two names; null from three.</summary>
        public string? Both { get; }

        /// <summary>The whole credit as one text: for a screen reader, and where nothing can be measured.</summary>
        public string Line { get; }

        /// <summary>A name, whole or cut, and what follows it.</summary>
        public string Join(string first, string rest) => _localizer.InLineOrder(Localizer.Isolate(first) + " " + rest);

        /// <summary>What follows the first name where <paramref name="fits"/> says whether a text has the room.</summary>
        public string Rest(Func<string, bool> fits) => Both != null && fits(Both) ? Both : More;

        // The Arabic «و» joins an Arabic name and stands apart from any other
        private static string Second(string name, Localizer localizer)
        {
            var letter = name.FirstOrDefault(char.IsLetter);
            var arabic = letter >= '\u0600' && letter <= '\u06FF';
            return localizer.Format(arabic ? "collab.second" : "collab.second.latin", Localizer.Isolate(name));
        }
    }
}
