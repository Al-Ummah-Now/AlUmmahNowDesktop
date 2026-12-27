using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class HeaderFitTests
{
    // The icon, Back and Forward; the bell with its margins
    private const double Lead = 112;
    private const double Bell = 74;

    /// <summary>Every width, with a short (Arabic), the English and a long name (a brand's, or Windows' larger text): nothing overlaps.</summary>
    [Theory]
    [InlineData(95, 0)]
    [InlineData(95, Bell)]
    [InlineData(130, 0)]
    [InlineData(130, Bell)]
    [InlineData(300, Bell)]
    public void NothingLiesOverAnythingAtAnyWidth(double name, double bell)
    {
        var before = 0.0;
        for (var width = 100.0; width <= 2000; width++)
        {
            var fit = HeaderFit.For(width, Lead, name, bell, 640);
            var start = Lead + (fit.ShowName ? name : 0);
            Assert.True(fit.SearchOffset >= HeaderFit.Gap, $"{width}: over the name");
            if (fit.SearchWidth > 0) Assert.True(start + fit.SearchOffset + fit.SearchWidth <= width - bell - HeaderFit.Gap + 0.001, $"{width}: over the bell");
            Assert.InRange(fit.SearchWidth, 0, 640);
            // The name goes before the search is narrower than its words
            if (fit.SearchWidth < FawaneesHeader.SearchMinWidth) Assert.False(fit.ShowName);
            if (!fit.ShowName) Assert.True(width - Lead - name - bell - (2 * HeaderFit.Gap) < FawaneesHeader.SearchMinWidth);
            before = fit.SearchWidth;
        }

        Assert.Equal(640, before);
    }

    [Theory]
    // Wide: in the middle, at its full width
    [InlineData(1264, true, 640, 312)]
    // Narrower: still in the middle
    [InlineData(848, true, 340, 254)]
    // A 1366x768 laptop at 150%: beside the middle, against the name's gap
    [InlineData(735, true, 320, 254)]
    // The least width, the name still there, then without it
    [InlineData(560, true, 220, 254)]
    [InlineData(559, false, 320, 124)]
    // A 1280 px display at 200%
    [InlineData(464, false, 254, 124)]
    public void WhatGivesWayAndInWhatOrder(double width, bool name, double search, double left)
    {
        var fit = HeaderFit.For(width, Lead, 130, Bell, 640);
        Assert.Equal(name, fit.ShowName);
        Assert.Equal(search, fit.SearchWidth, 3);
        Assert.Equal(left, Lead + (name ? 130 : 0) + fit.SearchOffset, 3);
    }
}
