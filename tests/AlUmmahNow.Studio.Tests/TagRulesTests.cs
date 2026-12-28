using Xunit;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Tests;

/// <summary>The tag rules every app shares (AUN-939), case by case.</summary>
public class TagRulesTests
{
    private static readonly string Sixty = new('x', 60);

    [Theory]
    [InlineData("#fiqh #salah, prayer", "fiqh|salah|prayer")]
    [InlineData("#Friday sermon #fiqh", "Friday sermon|fiqh")]
    [InlineData("فقه، صلاة؛ #صلاة_الفجر", "فقه|صلاة|صلاة الفجر")]
    [InlineData("C#, ##x, #", "C#|x")]
    [InlineData("Fiqh, fiqh", "Fiqh")]
    [InlineData("صَلاة, صلاة", "صَلاة")]
    // Separators: a space is not one
    [InlineData("a,b،c;d؛e\tf\ng\r\nh", "a|b|c|d|e|f|g|h")]
    [InlineData("Friday sermon", "Friday sermon")]
    // Hashes
    [InlineData("＃fiqh ＃salah", "fiqh|salah")]
    [InlineData("notes #fiqh", "notes|fiqh")]
    [InlineData("# fiqh", "fiqh")]
    [InlineData("#### fiqh ## salah", "fiqh|salah")]
    [InlineData("F# #C#", "F#|C#")]
    [InlineData("snake_case, #snake_case", "snake_case|snake case")]
    [InlineData("\u200F#فقه \u200F#صلاة", "فقه|صلاة")]
    // Trim
    [InlineData("  fiqh  ", "fiqh")]
    [InlineData("Friday   sermon ", "Friday sermon")]
    [InlineData("Friday \u00A0\u2003 sermon", "Friday sermon")]
    [InlineData("\u200F\uFEFF fiqh \u200E\u200B,\u202Bصلاة\u202C", "fiqh|صلاة")]
    [InlineData(" , ،  ; \u200F ,", "")]
    [InlineData("", "")]
    // Repeats
    [InlineData("صـــلاة, صلاة, FIQH, fiqh", "صـــلاة|FIQH")]
    public void Splits(string text, string tags) => Assert.Equal(tags, string.Join("|", TagRules.Split(text)));

    [Fact]
    public void AListFromAFileFollowsTheSameRules() =>
        Assert.Equal(new[] { "fiqh", "Friday sermon", "salah", "C#" }, TagRules.Split(new[] { "  fiqh  ", "Friday   sermon ", null, "", "#salah, FIQH", "C#" }));

    [Fact]
    public void ATagThatIsTooLongStaysWholeAndTheOthersAreAdded()
    {
        var add = TagRules.Add(new[] { "fiqh" }, $"salah, {Sixty}, prayer");
        Assert.Equal(new[] { "fiqh", "salah", "prayer" }, add.Tags);
        Assert.Equal(new[] { "salah", "prayer" }, add.Added);
        Assert.Equal(new[] { Sixty }, add.Left);
        Assert.Equal(TagProblem.TooLong, add.Problem);
    }

    [Fact]
    public void FiftyUtf16UnitsIsTheLongest()
    {
        Assert.Equal(TagProblem.None, TagRules.Add(Array.Empty<string>(), new string('ص', 50)).Problem);
        Assert.Equal(TagProblem.TooLong, TagRules.Add(Array.Empty<string>(), new string('ص', 51)).Problem);
        // Two units each, as the server counts
        Assert.Equal(TagProblem.TooLong, TagRules.Add(Array.Empty<string>(), string.Concat(Enumerable.Repeat("🕌", 26))).Problem);
    }

    [Fact]
    public void WhatIsOverThirtyComesBack()
    {
        var add = TagRules.Add(Array.Empty<string>(), string.Join(",", Enumerable.Range(1, 32).Select(i => "t" + i)));
        Assert.Equal(30, add.Tags.Count);
        Assert.Equal(new[] { "t31", "t32" }, add.Left);
        Assert.Equal(TagProblem.TooMany, add.Problem);
        // One that is there already needs no room
        Assert.Equal(TagProblem.None, TagRules.Add(add.Tags, "T1").Problem);
    }

    [Theory]
    [InlineData("fiq", 0)]
    [InlineData("Friday ser", 0)]
    [InlineData("fiqh,", 5)]
    [InlineData("fiqh, sal", 5)]
    [InlineData("#fiqh #sal", 6)]
    [InlineData("#", 0)]
    public void KnowsWhichTagIsStillBeingTyped(string text, int from) => Assert.Equal(from, TagRules.UnfinishedFrom(text));

    [Fact]
    public void JoinedTagsReadBackTheSame()
    {
        var tags = new[] { "fiqh", "صلاة الفجر", "C#", "فقه", "Friday sermon" };
        Assert.Equal(tags, TagRules.Split(TagRules.Join(tags)));
    }

    [Fact]
    public void AFilesLongTagEndsAtItsLastWholeWord()
    {
        const string tag = "The rulings of fasting for travellers and the sick in Ramadan";
        var fit = TagRules.Fit(new[] { " fiqh ", tag, "#salah #FIQH" });
        Assert.Equal(new[] { "fiqh", "The rulings of fasting for travellers and the sick", "salah" }, fit.Tags);
        Assert.Equal(new[] { new KeyValuePair<string, string>(tag, "The rulings of fasting for travellers and the sick") }, fit.Shortened);
        Assert.Empty(fit.LeftOut);
        Assert.All(fit.Tags, t => Assert.True(t.Length <= TagRules.MaxLength));
    }

    [Fact]
    public void AFilesTagsOverTheLimitAreNamed()
    {
        var fit = TagRules.Fit(Enumerable.Range(1, 31).Select(i => "t" + i));
        Assert.Equal(30, fit.Tags.Count);
        Assert.Equal(new[] { "t31" }, fit.LeftOut);
    }

    [Fact]
    public void ALongWordIsNotCutInsideACharacter()
    {
        Assert.Equal(50, TagRules.Shorten(Sixty).Length);
        var emoji = TagRules.Shorten("x" + string.Concat(Enumerable.Repeat("🕌", 30)));
        Assert.Equal(49, emoji.Length);
        Assert.False(char.IsHighSurrogate(emoji[^1]));
        var marked = TagRules.Shorten(new string('ص', 49) + "صَّلاة");
        Assert.Equal('ص', marked[^1]);
    }

    [Fact]
    public void ATagReadsInItsOwnDirection()
    {
        Assert.True(TagRules.IsRightToLeft("صلاة الفجر"));
        Assert.True(TagRules.IsRightToLeft("2026 رمضان"));
        Assert.False(TagRules.IsRightToLeft("Friday sermon"));
        Assert.False(TagRules.IsRightToLeft("Quran قرآن"));
        Assert.False(TagRules.IsRightToLeft("2026"));
    }
}
