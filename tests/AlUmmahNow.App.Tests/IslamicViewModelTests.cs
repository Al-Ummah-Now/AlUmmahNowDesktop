using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Islamic;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class IslamicViewModelTests
{
    /// <summary>Without the isolates Localizer.Join puts around each part.</summary>
    private static string Bare(string text) => text.Replace("\u2068", "").Replace("\u2069", "");

    private static IslamicViewModel Make(string language, bool enabled = true, bool season = false, int shift = 0)
    {
        var p = new IslamicPreferences { Enabled = enabled, CityId = DemoIslamic.Cairo.Id, RamadanMode = true, HijriShiftDays = shift };
        return new IslamicViewModel(new Localizer(language), p, new IslamicFeatures(), DemoIslamic.Cairo, DemoIslamic.Day, DemoIslamic.Hijri, DemoIslamic.NowMinute, season);
    }

    [Fact]
    public void English_strip_card_and_dates()
    {
        var vm = Make("en");
        Assert.Equal(Prayer.Asr, vm.Next);
        Assert.Equal("in 47 min", vm.Countdown);
        Assert.Equal("Asr 2:47 PM \u00B7 in 47 min \u00B7 Cairo", Bare(vm.StripText));
        Assert.Equal("3 Rajab 1448 AH", vm.Hijri);
        Assert.Equal("12 December 2026 · 3 Rajab 1448 AH", Bare(vm.FullDate(DemoIslamic.Day.Date)));
        Assert.Equal("136° from true north", vm.QiblaBearing);
        Assert.Equal(6, vm.Rows.Count);
        Assert.Single(vm.Rows, r => r.IsNext);
        Assert.Equal("Automatic — Egyptian General Authority", vm.MethodChoices[0].Label);
    }

    [Fact]
    public void Arabic_uses_arabic_digits_the_arabic_comma_and_no_grouping()
    {
        var vm = Make("ar");
        Assert.Equal("بعد ٤٧ دقيقة", vm.Countdown);
        Assert.Equal("العصر ٢:٤٧ م\u060C بعد ٤٧ دقيقة\u060C القاهرة", Bare(vm.StripText));
        Assert.Equal("٣ رجب ١٤٤٨ هـ", vm.Hijri);
        Assert.Equal("١٢ ديسمبر ٢٠٢٦، ٣ رجب ١٤٤٨ هـ", Bare(vm.FullDate(DemoIslamic.Day.Date)));
        Assert.Equal("١٣٦ درجة من الشمال الحقيقي", vm.QiblaBearing);
        foreach (var text in new[] { vm.StripText, vm.Hijri, vm.QiblaBearing, vm.RamadanLine, vm.SalahDetail(Prayer.Maghrib), vm.ShiftLabel(-2) })
            Assert.DoesNotMatch("[0-9]", text);
    }

    [Fact]
    public void Master_switch_off_hides_every_surface()
    {
        var vm = Make("en", enabled: false, season: true);
        Assert.True(vm.ShowSettings);
        Assert.False(vm.ShowStrip || vm.ShowHijri || vm.ShowQibla || vm.ShowRamadan || vm.ShowPrayerRows);
    }

    [Fact]
    public void Ramadan_rail_only_in_season_and_shift_moves_the_hijri_day()
    {
        Assert.False(Make("en").ShowRamadan);
        Assert.True(Make("en", season: true).ShowRamadan);
        Assert.Equal("4 Rajab 1448 AH", Make("en", shift: 1).Hijri);
        Assert.Equal("−2 days", Make("en").ShiftLabel(-2));
    }

    [Fact]
    public void A_video_has_the_hijri_date_of_its_own_day()
    {
        var published = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("17 November 2026 \u00B7 8 Jumada II 1448 AH", Bare(Make("en").VideoDate(published)!));
        Assert.Equal("١٧ نوفمبر ٢٠٢٦\u060C ٨ جمادى الآخرة ١٤٤٨ هـ", Bare(Make("ar").VideoDate(published)!));
        Assert.Null(Make("en").VideoDate(null));
        // No month from the provider: the date alone, never a guess
        Assert.Equal("1 January 2020", Bare(Make("en").VideoDate(new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.Zero))!));
    }

    [Fact]
    public void Ramadan_line_has_iftar_first() =>
        Assert.Equal("Iftar 5:01 PM \u00B7 Suhoor ends 5:12 AM", Bare(Make("en", season: true).RamadanLine));

    [Fact]
    public void Defaults_with_the_master_switch_on()
    {
        var p = new IslamicPreferences();
        Assert.False(p.Enabled);
        Assert.True(p.Qibla && p.HijriDate && p.RamadanMode);
        Assert.False(p.PauseAtPrayer);
        Assert.Empty(p.Reminders);
    }

    [Fact]
    public void Resume_later_stays_paused_and_offers_resume()
    {
        var pause = new SalahPause();
        Assert.True(pause.TryPause(isPlaying: true));
        pause.PlayerChanged(isPlaying: true); // the player has not answered yet
        Assert.Equal(SalahStep.Card, pause.Step);
        pause.PlayerChanged(isPlaying: false);
        pause.ResumeLater();
        pause.PlayerChanged(isPlaying: false);
        Assert.Equal(SalahStep.Resume, pause.Step);
        pause.PlayerChanged(isPlaying: true); // played by any control
        Assert.Equal(SalahStep.None, pause.Step);
        Assert.False(pause.TryPause(isPlaying: true));
    }

    [Fact]
    public void Keep_watching_closes_the_card_and_the_prayer_does_not_pause_again()
    {
        var pause = new SalahPause();
        Assert.False(pause.TryPause(isPlaying: false));
        Assert.True(pause.TryPause(isPlaying: true));
        pause.PlayerChanged(isPlaying: false);
        pause.Continue();
        Assert.Equal(SalahStep.None, pause.Step);
        Assert.False(pause.TryPause(isPlaying: true));
    }
}
