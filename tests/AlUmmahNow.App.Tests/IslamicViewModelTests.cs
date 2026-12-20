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
        return new IslamicViewModel(new Localizer(language), p, new IslamicFeatures(), DemoIslamic.Cairo, DemoIslamic.Day, DemoIslamic.NowMinute, season);
    }

    [Fact]
    public void English_strip_card_and_dates()
    {
        var vm = Make("en");
        Assert.Equal(Prayer.Asr, vm.Next);
        Assert.Equal("in 47 min", vm.Countdown);
        Assert.Equal("Asr 2:47 PM \u00B7 in 47 min", Bare(vm.StripText));
        Assert.Equal("22 Jumada II 1448 AH", vm.Hijri);
        Assert.Equal("12 December 2026 · 22 Jumada II 1448 AH", Bare(vm.FullDate(DemoIslamic.Day.Date)));
        Assert.Equal("136° from true north", vm.QiblaBearing);
        Assert.Equal(6, vm.Rows.Count);
        Assert.Single(vm.Rows, r => r.IsNext);
        Assert.Equal("Automatic — Egyptian General Authority of Survey", vm.MethodChoices[0].Label);
    }

    [Fact]
    public void Arabic_uses_arabic_digits_the_arabic_comma_and_no_grouping()
    {
        var vm = Make("ar");
        Assert.Equal("بعد ٤٧ دقيقة", vm.Countdown);
        Assert.Equal("العصر ٢:٤٧ م\u060C بعد ٤٧ دقيقة", Bare(vm.StripText));
        Assert.Equal("٢٢ جمادى الآخرة ١٤٤٨ هـ", vm.Hijri);
        Assert.Equal("١٢ ديسمبر ٢٠٢٦، ٢٢ جمادى الآخرة ١٤٤٨ هـ", Bare(vm.FullDate(DemoIslamic.Day.Date)));
        Assert.Equal("١٣٦° من الشمال الحقيقي", vm.QiblaBearing);
        foreach (var text in new[] { vm.StripText, vm.Hijri, vm.QiblaBearing, vm.SuhoorLine, vm.IftarLine, vm.SalahDetail(Prayer.Maghrib), vm.ShiftLabel(-2) })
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
        Assert.Equal("23 Jumada II 1448 AH", Make("en", shift: 1).Hijri);
        Assert.Equal("−2 days", Make("en").ShiftLabel(-2));
    }
}
