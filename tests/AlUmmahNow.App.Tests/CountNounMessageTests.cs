using AlUmmahNow.App.I18n;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// Messages whose noun follows a count agree with it (owner 2026-12-20, «أطول من ١٠٠ حرفًا»): 1 and 2 are words,
/// 3–10 the plural, 11–99 the accusative singular, 100 and up the genitive singular; English "1 character".
/// </summary>
public class CountNounMessageTests
{
    private static readonly Localizer Ar = new("ar");
    private static readonly Localizer En = new("en");

    [Theory]
    [InlineData(1, "أطول من حرف واحد")]
    [InlineData(2, "أطول من حرفين")]
    [InlineData(3, "أطول من ٣ أحرف")]
    [InlineData(10, "أطول من ١٠ أحرف")]
    [InlineData(11, "أطول من ١١ حرفًا")]
    [InlineData(99, "أطول من ٩٩ حرفًا")]
    [InlineData(100, "أطول من ١٠٠ حرف")]
    [InlineData(101, "أطول من ١٠١ حرف")]
    [InlineData(1000, "أطول من ١٠٠٠ حرف")]
    public void Bulk_rename_too_long(long max, string expected) =>
        Assert.Equal(expected, Ar.Plural("studio.bulk.rename.problemTooLong", max));

    [Theory]
    [InlineData(1, "اليوم الأخير")]
    [InlineData(2, "آخر يومين")]
    [InlineData(7, "آخر ٧ أيام")]
    [InlineData(28, "آخر ٢٨ يومًا")]
    [InlineData(365, "آخر ٣٦٥ يومًا")]
    [InlineData(100, "آخر ١٠٠ يوم")]
    public void Analytics_range(long days, string expected) => Assert.Equal(expected, Ar.Plural("studio.analytics.days", days));

    [Theory]
    [InlineData(5, "كل ٥ ثوانٍ")]
    [InlineData(10, "كل ١٠ ثوانٍ")]
    [InlineData(30, "كل ٣٠ ثانية")]
    [InlineData(60, "كل ٦٠ ثانية")]
    public void Slow_mode(long seconds, string expected) => Assert.Equal(expected, Ar.Plural("studio.live.chat.slowModeEvery", seconds));

    [Theory]
    [InlineData(1, "اقتراح واحد")]
    [InlineData(2, "اقتراحان")]
    [InlineData(3, "٣ اقتراحات")]
    [InlineData(11, "١١ اقتراحًا")]
    [InlineData(101, "١٠١ اقتراح")]
    public void Suggestions(long count, string expected) => Assert.Equal(expected, Ar.Plural("studio.videos.suggestions", count));

    [Fact]
    public void Search_card_counts_agree_and_stay_compact_from_a_thousand()
    {
        string Ar1(long n, string noun) => Ar.CountNoun(n, noun).Replace("\u00A0", " ");
        Assert.Equal("مشترك واحد", Ar1(1, "viewer.card.subscribers"));
        Assert.Equal("٥ مشتركين", Ar1(5, "viewer.card.subscribers"));
        Assert.Equal("٥٠ مشتركًا", Ar1(50, "viewer.card.subscribers"));
        Assert.Equal("ألفا مشترك", Ar1(2000, "viewer.card.subscribers"));
        Assert.Equal("مرئيان", Ar1(2, "viewer.card.videos"));
        Assert.Equal("١٢ مرئيًا", Ar1(12, "viewer.card.videos"));
        Assert.Equal("1 subscriber", En.CountNoun(1, "viewer.card.subscribers").Replace("\u00A0", " "));
        Assert.Equal("1 video", En.CountNoun(1, "viewer.card.videos").Replace("\u00A0", " "));
    }

    [Fact]
    public void Live_quota_and_caption_minutes()
    {
        Assert.Equal("١٠ ساعات بث", Ar.PluralDecimal("studio.live.quota.hours", 10));
        Assert.Equal("٢٫٥ ساعة بث", Ar.PluralDecimal("studio.live.quota.hours", 2.5));
        Assert.Equal("ساعتي بث", Ar.PluralDecimal("studio.live.quota.hours", 2));
        Assert.Equal("1 live hour", En.PluralDecimal("studio.live.quota.hours", 1));
        Assert.Equal("دقيقتين", Ar.Plural("studio.live.quota.minutes", 2));
        Assert.Equal("تتبقى ٥ دقائق ترجمة نصية هذا الشهر.", Ar.Plural("studio.captions.minutes.left", 5));
        Assert.Equal("يحتاج هذا المرئي إلى دقيقتين. المتبقي لك هذا الشهر ٣٠ دقيقة.",
            Ar.PluralWith("studio.captions.minutes.needed", 2, 2L, Ar.Plural("studio.edit.translateCaptions.minutes", 30)));
        Assert.Equal("٣ من ٥٠ ملفًا، ١ م.ب من ٢ م.ب", Ar.PluralWith("studio.assets.usage", 50, "٣", "٥٠", "١ م.ب", "٢ م.ب"));
        Assert.Equal("This video needs 1 minute. 30 left this month.", En.PluralWith("studio.captions.minutes.needed", 1, 1L, En.Plural("studio.edit.translateCaptions.minutes", 30)));
        Assert.Equal("أُعيدت إليك دقيقتا تفريغ.", Ar.Plural("studio.edit.translateCaptions.refunded", 2));
        Assert.Equal("Your 1 caption minute was given back.", En.Plural("studio.edit.translateCaptions.refunded", 1));
    }
}
