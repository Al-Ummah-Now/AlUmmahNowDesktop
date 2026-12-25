using System.Text.RegularExpressions;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public class AddressTextTests
{
    private static string[] Whole(string text) =>
        Regex.Matches(AddressText.PangoMarkup(text), "<span allow_breaks=\"false\">([^<]*)</span>").Select(m => m.Groups[1].Value).ToArray();

    [Fact]
    public void AHostBreaksAfterItsDotsAndNeverAtItsHyphens() =>
        Assert.Equal(new[] { "_acme-challenge.", "www.", "noor-demo.", "qa-sites.", "alummahnow.", "com" }, Whole("_acme-challenge.www.noor-demo.qa-sites.alummahnow.com"));

    [Fact]
    public void AnAddressKeepsItsSchemeAndEscapesItsMarks() =>
        Assert.Equal(new[] { "https://", "example.", "org/", "v?", "a=", "1&amp;", "b=", "&lt;2" }, Whole("https://example.org/v?a=1&b=<2"));

    [Fact]
    public void ALongTokenMayBreakAnywhereWithoutAHyphen() =>
        Assert.Equal("<span insert_hyphens=\"false\">whsec_demo_1f3a9c27d41b8e6052a7d9c1e4b3f8a6d</span>", AddressText.PangoMarkup("whsec_demo_1f3a9c27d41b8e6052a7d9c1e4b3f8a6d"));

    [Theory]
    [InlineData("www.noor-demo.qa-sites.alummahnow.com")]
    [InlineData("https://hooks.zapier.com/hooks/catch/1234567/abcdefg/")]
    [InlineData("a message with spaces..")]
    public void NothingIsAddedOrLost(string text) => Assert.Equal(text, Regex.Replace(AddressText.PangoMarkup(text), "<[^>]*>", ""));
}
