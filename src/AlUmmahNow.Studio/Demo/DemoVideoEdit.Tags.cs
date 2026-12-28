#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>The demo server's tag suggestions: the demo videos' own tags, a small glossary, and words found in a title.</summary>
public sealed partial class DemoVideoEdit : ITagsApi
{
    private static readonly (string En, string Ar)[] Glossary =
    {
        ("Friday sermon", "خطبة الجمعة"), ("Prayer", "صلاة"), ("Fajr prayer", "صلاة الفجر"), ("Fasting", "صيام"), ("Zakat", "زكاة"),
        ("Hajj", "حج"), ("Ramadan", "رمضان"), ("Quran", "قرآن"), ("Tafsir", "تفسير"), ("Hadith", "حديث"), ("Seerah", "سيرة"),
        ("Fiqh", "فقه"), ("Purification", "طهارة"), ("Ablution", "وضوء"), ("Surah Al-Kahf", "سورة الكهف"), ("Recitation", "تلاوة"),
        ("Family", "الأسرة"), ("Good character", "الأخلاق"), ("Supplication", "دعاء"), ("Patience", "الصبر"),
    };

    private readonly HashSet<string> _looked = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<TagSuggestion>> TagSuggestionsAsync(string channelId, string query, int limit, CancellationToken cancellationToken = default)
    {
        var key = TagRules.Key(query);
        var own = OwnTags().Select(t => new TagSuggestion(t, Language(t), "channel"));
        var words = Glossary.SelectMany(g => new[] { new TagSuggestion(g.En, "en", "glossary"), new TagSuggestion(g.Ar, "ar", "glossary") });
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<TagSuggestion>>(own.Concat(words)
            .Where(s => TagRules.Key(s.Tag).Contains(key, StringComparison.Ordinal) && seen.Add(TagRules.Key(s.Tag))).Take(limit).ToList());
    }

    /// <summary>The quick matches at once; a stored video's captions, and their translation, with the next request.</summary>
    public Task<VideoTags> VideoTagsAsync(string channelId, VideoTagText video, IReadOnlyList<string> tags, CancellationToken cancellationToken = default)
    {
        var found = Glossary.SelectMany(g => new[] { g.En, g.Ar })
            .Select(tag => (Tag: tag, Source: In(tag, video.TitleEn, video.TitleAr) ? "title" : In(tag, video.DescriptionEn, video.DescriptionAr) ? "description" : null))
            .Where(f => f.Source != null).Select(f => new TagSuggestion(f.Tag, Language(f.Tag), f.Source)).ToList();
        bool pending;
        lock (_gate) pending = _looked.Add(video.Key);
        if (!pending && video.VideoId != null)
        {
            found.AddRange(new[] { "Good character", "Supplication" }.Select(t => new TagSuggestion(t, "en", "translation")));
            found.AddRange(new[] { "الأخلاق", "دعاء" }.Select(t => new TagSuggestion(t, "ar", "transcript")));
        }

        return Task.FromResult(new VideoTags(found.Where(f => !TagRules.Has(tags, f.Tag)).ToList(), pending));
    }

    public Task<IReadOnlyList<TagCounterpart>> TagCounterpartsAsync(string channelId, IReadOnlyList<string> tags, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TagCounterpart>>(tags.Select(t =>
        {
            var key = TagRules.Key(t);
            foreach (var (en, ar) in Glossary)
            {
                if (TagRules.Key(en) == key) return new TagCounterpart(t, ar, "ar");
                if (TagRules.Key(ar) == key) return new TagCounterpart(t, en, "en");
            }

            return null;
        }).OfType<TagCounterpart>().ToList());

    private IEnumerable<string> OwnTags() => _videos.VideoTags().GroupBy(TagRules.Key).OrderByDescending(g => g.Count()).Select(g => g.First());

    private static string Language(string tag) => TagRules.IsRightToLeft(tag) ? "ar" : "en";

    private static bool In(string tag, params string[] texts) => texts.Any(t => TagRules.Key(t).Contains(TagRules.Key(tag), StringComparison.Ordinal));
}
#endif
