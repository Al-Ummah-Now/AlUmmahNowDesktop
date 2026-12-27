using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>Quran text never reaches the font that adds vowel marks. The lines are the website's.</summary>
public class CaptionVowelMarksTests
{
    private static readonly JsonElement[] Tracks = JsonDocument
        .Parse(File.ReadAllText(Path.Combine(Root(), "tests", "fixtures", "caption-vowel-marks.vectors.json")))
        .RootElement.GetProperty("tracks").EnumerateArray().ToArray();

    public static TheoryData<string> Names => new(Tracks.Select(t => t.GetProperty("name").GetString()!));

    private static string Drawn(Cue cue)
    {
        var text = QuranCaptionCredit.SplitQuranCredit(cue.Text).Text;
        return string.Concat(CaptionVowelMarks.Parts(text, cue.VowelMarkRuns).Select(p => p.HasVowelMarks ? $"⟦{p.Text}⟧" : p.Text));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Marks_only_what_is_not_quran(string name)
    {
        var track = Tracks.Single(t => t.GetProperty("name").GetString() == name).GetProperty("cues").EnumerateArray().ToList();
        var marked = track.Select(c => c.GetProperty("marked").GetString()!).ToList();
        var cues = track.Select((c, i) =>
        {
            var text = marked[i].Replace("⟦", "").Replace("⟧", "");
            var isCredited = c.TryGetProperty("credited", out var credited) && credited.GetBoolean();
            return new Cue(i, i + 1, isCredited ? text + "\n\u200fالمصدر: مؤسسة القرآن" : text);
        }).ToList();
        Assert.Equal(marked, CaptionVowelMarks.Mark(cues, "ar").Select(Drawn));
    }

    [Fact]
    public void Every_shared_line_is_there() => Assert.True(Tracks.Length >= 20);

    [Fact]
    public void Only_arabic_tracks()
    {
        Assert.All(new[] { "ar", "ar-EG", "AR" }, l => Assert.True(CaptionVowelMarks.IsArabic(l)));
        Assert.All(new[] { "en", "fa", "ur", "arc", "", null }, l => Assert.False(CaptionVowelMarks.IsArabic(l)));
        Assert.Empty(CaptionVowelMarks.Mark(new[] { new Cue(0, 1, "سلام") }, "fa")[0].VowelMarkRuns);
    }

    [Fact]
    public async Task The_font_is_used_only_when_chosen()
    {
        var player = new FakePlayer();
        var catalog = new FakeCatalog { Videos = { new Video { Id = "v", PlayUrl = "https://cdn/v.mp4" } }, Tracks = { new SubtitleTrack("ar", "العربية", "verse", true) } };
        catalog.Texts["verse"] = "WEBVTT\n\n00:00.000 --> 00:09.000\nقال تعالى: ﴿قل هو الله أحد﴾\n";
        var watch = new WatchViewModel(catalog, player, new FakeSession(), new Localizer("ar"));
        await watch.LoadAsync("v");
        player.Set(PlayerState.Playing);
        player.Tick(1);
        Assert.True(watch.HasArabicSubtitles);
        Assert.Equal(new CaptionPart("قال تعالى: ﴿قل هو الله أحد﴾", false), Assert.Single(watch.CaptionParts));

        var isTold = false;
        watch.PropertyChanged += (_, e) => isTold |= e.PropertyName == nameof(watch.CaptionParts);
        watch.AddsVowelMarks = true;
        Assert.True(isTold);
        Assert.Equal(new[] { new CaptionPart("قال تعالى:", true), new CaptionPart(" ﴿قل هو الله أحد﴾", false) }, watch.CaptionParts);
    }

    [Fact]
    public void The_choice_is_off_until_made_then_kept()
    {
        var store = new SettingsStore(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"));
        Assert.False(store.Load().CaptionVowelMarks);
        store.Save(new AppSettings { CaptionVowelMarks = true });
        Assert.True(store.Load().CaptionVowelMarks);
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "AlUmmahNow.sln"))) folder = folder.Parent;
        return folder.FullName;
    }
}
