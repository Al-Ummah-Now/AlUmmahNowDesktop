using AlUmmahNow.CoreBridge;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// Built short links stay inside the short-link Worker's rules (AlUmmahNow packages/shared-types/src/short-links.ts:
/// ID_PATTERN and HANDLE_PATTERN), which answers 404 to anything else.
/// </summary>
public class ShortLinkWorkerRulesTests
{
    private const string Host = "alummahnow.link";

    [Theory]
    [InlineData("noor", "https://alummahnow.link/@noor")]
    [InlineData("@noor.media", "https://alummahnow.link/@noor.media")]
    [InlineData("a-b_c.d9", "https://alummahnow.link/@a-b_c.d9")]
    [InlineData("abc", "https://alummahnow.link/@abc")]
    public void Latin_handles_share_by_handle(string handle, string expected) =>
        Assert.Equal(expected, ShortLinks.ChannelHandle(handle, Host));

    [Theory]
    [InlineData("الأمة")]
    [InlineData("@قناة_النور")]
    [InlineData("noorالأمة")]
    [InlineData("ab")]
    [InlineData("noor.")]
    [InlineData(".noor")]
    [InlineData("@@noor")]
    [InlineData("no or")]
    [InlineData("nöor")]
    public void Handles_the_worker_refuses_build_nothing(string handle) =>
        Assert.Null(ShortLinks.ChannelHandle(handle, Host));

    [Fact]
    public void Handle_length_matches_the_worker()
    {
        Assert.NotNull(ShortLinks.ChannelHandle(new string('a', 30), Host));
        Assert.Null(ShortLinks.ChannelHandle(new string('a', 31), Host));
    }

    [Fact]
    public void A_channel_falls_back_to_its_id()
    {
        Assert.Equal("https://alummahnow.link/@noor?lang=ar", ShortLinks.Channel("ch_1", "noor", Host, "ar"));
        Assert.Equal("https://alummahnow.link/c/ch_1?lang=ar", ShortLinks.Channel("ch_1", "الأمة", Host, "ar"));
        Assert.Equal("https://alummahnow.link/c/ch_1", ShortLinks.Channel("ch_1", null, Host, "en"));
        Assert.Equal("https://alummahnow.link/c/ch_1", ShortLinks.Channel("ch_1", "", Host, "en"));
        Assert.Null(ShortLinks.Channel("bad/id", "الأمة", Host, "en"));
    }

    [Fact]
    public void Ids_match_the_worker()
    {
        Assert.Equal("https://alummahnow.link/p/" + new string('a', 64), ShortLinks.Post(new string('a', 64), Host));
        Assert.Null(ShortLinks.Post(new string('a', 65), Host));
        Assert.Null(ShortLinks.Playlist("_pl1", Host));
        Assert.Null(ShortLinks.Playlist("-pl1", Host));
        Assert.Null(ShortLinks.Video("_v1", Host));
        Assert.Equal("https://alummahnow.link/v/v1", ShortLinks.Video("v1", Host, playlistId: "_bad"));
        Assert.Equal("https://alummahnow.link/l/3f2a9c1e-7b4d-4e8a-9c2f-1a2b3c4d5e6f", ShortLinks.Playlist("3f2a9c1e-7b4d-4e8a-9c2f-1a2b3c4d5e6f", Host));
    }

    [Fact]
    public void Language_is_added_only_for_arabic()
    {
        Assert.Equal("https://alummahnow.link/p/po_1", ShortLinks.Post("po_1", Host, "en"));
        Assert.Equal("https://alummahnow.link/p/po_1?lang=ar", ShortLinks.Post("po_1", Host, "ar"));
        Assert.Equal("https://alummahnow.link/l/pl_1?lang=ar", ShortLinks.Playlist("pl_1", Host, "ar"));
    }
}
