using System.Text;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Captions;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public class CaptionTextTests
{
    [Theory]
    [InlineData(1256, "مرحبا بكم في درس اليوم")]
    [InlineData(28591, "Le café était déjà prêt.")]
    [InlineData(1200, "بسم الله الرحمن الرحيم")]
    [InlineData(1201, "بسم الله الرحمن الرحيم")]
    public void Legacy_and_bomless_captions_round_trip(int page, string speech)
    {
        var content = $"WEBVTT\r\n\r\n00:00.000 --> 00:01.000\r\n{speech}\r\n";
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.GetEncoding(page);
        Assert.Equal(content, CaptionText.Decode(encoding.GetBytes(content)));
    }

    [Fact]
    public void AnUncheckedTranslatedLineKeepsItsMarkUntilItIsChanged()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"language":"en","version":2,"origin":"translation","edited":false,"cueCount":2,"cues":[
              {"id":"c1","startMs":0,"endMs":2000,"segments":[{"type":"speech","text":" Peace "}],"translationNeedsReview":true},
              {"id":"c2","startMs":2000,"endMs":4000,"segments":[{"type":"speech","text":"Welcome"}],"translationNeedsReview":true}]}
            """);
        var cues = CueEditing.SetText(CaptionJson.Draft(doc.RootElement).Cues, 1, 0, "Welcome all");
        cues = CueEditing.Nudge(cues, 0, CueEditing.Edge.End, -CueEditing.NudgeMs)!;
        using var body = System.Text.Json.JsonDocument.Parse(CaptionJson.SaveBody(2, CueEditing.ForSaving(cues)));
        var sent = body.RootElement.GetProperty("cues").EnumerateArray().ToList();
        Assert.True(sent[0].GetProperty("translationNeedsReview").GetBoolean());
        // The server takes "true" or nothing
        Assert.False(sent[1].TryGetProperty("translationNeedsReview", out _));
    }

    [Fact]
    public void Limit_measures_utf8_after_decoding()
    {
        var arabic = new string('ب', CaptionText.MaxBytes / 2);
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1256)!;
        Assert.Equal(arabic, CaptionText.Decode(encoding.GetBytes(arabic)));
        Assert.Throws<FormatException>(() => CaptionText.Decode(encoding.GetBytes(arabic + "a")));
        Assert.Throws<FormatException>(() => CaptionText.Decode([0xFF, 0xFE, 0x41]));
    }

    [Theory]
    [InlineData("zh-Hans-CN", "zh-hans-cn")]
    [InlineData("en-US-orig", "en-us-orig")]
    [InlineData("ar_EG", "ar-eg")]
    [InlineData("../ar", null)]
    public void Language_normalization_preserves_distinct_tracks(string input, string? expected) =>
        Assert.Equal(expected, ImportMetadata.LanguageCode(input));

    [Fact]
    public void Translation_keeps_the_published_track_key() =>
        Assert.Equal("ar-eg-orig", ImportMetadata.TranslationSource(["en", "ar", "ar-eg-orig"], ["ar", "en"]));

    /// <summary>The server's caption languages (its SUPPORTED_SUBTITLE_LANGUAGES) are the ones a video can be edited in.</summary>
    [Fact]
    public void Every_caption_language_has_a_name()
    {
        foreach (var l in new[] { new Localizer("en"), new Localizer("ar") })
        {
            foreach (var code in EditLanguages.Codes)
            {
                Assert.True(l.Bundle(l.Language).ContainsKey(CaptionsViewModel.LanguageKey(code)), code);
                Assert.Equal(l[EditLanguages.NameKey(code)], CaptionsViewModel.LanguageName(l, code));
            }
        }
    }

    [Theory]
    [InlineData("en", "ar-EG", "Arabic")]
    [InlineData("en", "sw", "Other language (\u2066sw\u2069)")]
    [InlineData("ar", "sw", "لغة أخرى (\u2066sw\u2069)")]
    public void A_language_without_a_name_reads_as_words(string language, string code, string expected)
    {
        var name = CaptionsViewModel.LanguageName(new Localizer(language), code);
        Assert.Equal(expected, name);
        Assert.DoesNotContain("studio.", new Localizer(language)[CaptionsViewModel.LanguageKey(code)]);
    }
}
