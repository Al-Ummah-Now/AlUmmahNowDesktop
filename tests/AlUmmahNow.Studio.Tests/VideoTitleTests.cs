using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>A title has one safety cap, 1,000 characters per language as the server counts them, and is never cut.</summary>
public sealed class VideoTitleTests
{
    internal static readonly string LongArabic =
        string.Join("، ", Enumerable.Repeat("تأملات في سورة الكهف وما فيها من الثبات على الحق", 6));

    [Fact]
    public void TheCapCountsCharactersAsTheServerDoes()
    {
        Assert.Equal(1000, VideoTitle.Max);
        Assert.True(LongArabic.Length > 100);
        Assert.False(VideoTitle.IsTooLong(null));
        Assert.False(VideoTitle.IsTooLong(LongArabic));
        Assert.False(VideoTitle.IsTooLong(new string('ع', 1000)));
        Assert.True(VideoTitle.IsTooLong(new string('ع', 1001)));
        // Spaces around it aren't saved; an emoji is one character, though it is two UTF-16 units
        Assert.False(VideoTitle.IsTooLong("  " + new string('x', 1000) + "  "));
        Assert.Equal(1000, VideoTitle.Length(string.Concat(Enumerable.Repeat("🌙", 1000))));
        Assert.False(VideoTitle.IsTooLong(string.Concat(Enumerable.Repeat("🌙", 1000))));
        Assert.True(VideoTitle.IsTooLong(string.Concat(Enumerable.Repeat("🌙", 1001))));
    }

    [Fact]
    public void TheMessageSaysTheCapInBothLanguages()
    {
        var en = VideoTitleText.TooLong(new Localizer("en"));
        Assert.Contains("1,000\u00A0characters", en);
        var ar = VideoTitleText.TooLong(new Localizer("ar"));
        Assert.Contains("١٠٠٠\u00A0حرف", ar);
        Assert.DoesNotContain(ar, c => char.IsAsciiLetterOrDigit(c) || c == ',');
        Assert.Null(VideoTitleText.Problem(new Localizer("ar"), LongArabic));
        Assert.Equal(ar, VideoTitleText.Problem(new Localizer("ar"), new string('ع', 1001)));
        Assert.Equal(ar, VideoTitleText.Show(new Localizer("ar"), VideoTitleText.TooLongKey));
    }

    [Theory]
    [InlineData(3, "٣\u00A0أحرف")]
    [InlineData(11, "١١\u00A0حرفًا")]
    [InlineData(100, "١٠٠\u00A0حرف")]
    public void ArabicCharactersAgreeWithTheirNumber(int count, string expected) =>
        Assert.Equal(expected, new Localizer("ar").CountNoun(count, "characters", compact: false));

    [Fact]
    public void ATitleFromALongFileNameIsKeptWhole()
    {
        var name = new string('م', 120);
        Assert.Equal(name, TitlePatterns.Apply("{filename}", "/videos/" + name + ".mp4", 1, 1, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void AnEditKeepsALongTitleAndRefusesOneOverTheCap()
    {
        var edit = new VideoEdit(new StudioVideo { Id = "v", Title = "Old" }) { Title = LongArabic };
        Assert.Null(edit.Problem);
        Assert.Equal(LongArabic, edit.ChangesFrom().Title);
        edit.Title = new string('x', 1001);
        Assert.True(edit.TitleIsTooLong);
        Assert.Equal(VideoTitleText.TooLongKey, edit.Problem);

        // An imported title over the cap is left alone while something else is edited
        var imported = new VideoEdit(new StudioVideo { Id = "v", Title = new string('x', 1200) }) { Description = "New" };
        Assert.Null(imported.Problem);
        Assert.Null(imported.ChangesFrom().Title);
    }

    [Fact]
    public void AShortTitleForAQuestionEndsAtAWord()
    {
        Assert.Equal("One two", VideoTitle.Short(" One\n two "));
        var cut = VideoTitle.Short(LongArabic, 60);
        Assert.True(VideoTitle.Length(cut) <= 60);
        Assert.EndsWith("…", cut);
        Assert.StartsWith(cut.TrimEnd('…') + " ", LongArabic + " ");
        Assert.Equal(new string('x', 9) + "…", VideoTitle.Short(new string('x', 20), 10));
    }
}
