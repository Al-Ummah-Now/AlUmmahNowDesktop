using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Comments;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio's Share buttons copy the links the web's Share buttons copy (shared-types shortLinkUrl).</summary>
public class StudioShareLinksTests
{
    private const string Host = "qa.alummahnow.link";

    private static StudioChannel Channel(string id, string? handle) =>
        new(id, "Noor", handle, null, true, ChannelRole.Owner, Array.Empty<string>(), false);

    [Fact]
    public void ChannelSharesItsHandleElseItsId()
    {
        Assert.Equal("https://qa.alummahnow.link/@noor.media", StudioShareLinks.Channel(Channel("c1", "noor.media"), Host, "en"));
        Assert.Equal("https://qa.alummahnow.link/@noor.media?lang=ar", StudioShareLinks.Channel(Channel("c1", "@noor.media"), Host, "ar"));
        // The Worker answers 404 to an Arabic handle: the id link opens the same @handle page
        Assert.Equal("https://qa.alummahnow.link/c/c1?lang=ar", StudioShareLinks.Channel(Channel("c1", "قناة_النور"), Host, "ar"));
        Assert.Equal("https://qa.alummahnow.link/c/c1", StudioShareLinks.Channel(Channel("c1", null), Host, "en"));
    }

    [Fact]
    public void ViewChannelUsesTheSameLink()
    {
        var arabic = Channel("c1", "قناة_النور");
        Assert.Equal(StudioShareLinks.Channel(arabic, Host, "ar"), ChannelActionsViewModel.ViewLink(arabic, Host, "ar"));
    }

    [Theory]
    [InlineData(PlaylistVisibility.Public, "https://qa.alummahnow.link/l/pl1?lang=ar")]
    [InlineData(PlaylistVisibility.Unlisted, "https://qa.alummahnow.link/l/pl1?lang=ar")]
    [InlineData(PlaylistVisibility.Private, null)]
    public void PlaylistSharesWhilePublicOrUnlisted(PlaylistVisibility visibility, string? expected) =>
        Assert.Equal(expected, StudioShareLinks.Playlist(new StudioPlaylistInfo { Id = "pl1", Visibility = visibility }, Host, "ar"));

    [Fact]
    public void PostSharesOncePublished()
    {
        Assert.Equal("https://qa.alummahnow.link/p/po1", StudioShareLinks.Post(new StudioPost { Id = "po1", State = PostState.Published }, Host, "en"));
        Assert.Equal("https://qa.alummahnow.link/p/po1?lang=ar", StudioShareLinks.Post(new StudioPost { Id = "po1", State = PostState.Published }, Host, "ar"));
        Assert.Null(StudioShareLinks.Post(new StudioPost { Id = "po1", State = PostState.Scheduled }, Host, "en"));
        Assert.Null(StudioShareLinks.Post(new StudioPost { Id = "bad/id", State = PostState.Published }, Host, "en"));
    }

    [Theory]
    [InlineData(PostAudience.Subscribers)]
    [InlineData(PostAudience.Members)]
    public void APostNotForEveryoneSharesItsOwnPage(PostAudience audience)
    {
        var site = VideoLinks.SiteHost(Host);
        var post = new StudioPost { Id = "po1", State = PostState.Published, Audience = audience };
        Assert.Equal($"https://{site}/en/post/po1", StudioShareLinks.Post(post, Host, "en"));
        Assert.Equal($"https://{site}/ar/post/po1", StudioShareLinks.Post(post, Host, "ar"));
        Assert.Equal($"https://{site}/ar/post/po1", StudioShareLinks.ViewPost(post, Host, "ar"));
        Assert.Null(StudioShareLinks.Post(new StudioPost { Id = "bad/id", State = PostState.Published, Audience = audience }, Host, "en"));
    }

    [Fact]
    public void ViewOpensAScheduledPostAndACommentsPostOnTheirPage()
    {
        var site = VideoLinks.SiteHost(Host);
        Assert.Equal("https://qa.alummahnow.link/p/po1", StudioShareLinks.ViewPost(new StudioPost { Id = "po1", State = PostState.Published }, Host, "en"));
        Assert.Equal($"https://{site}/en/post/po1", StudioShareLinks.ViewPost(new StudioPost { Id = "po1", State = PostState.Scheduled }, Host, "en"));
        Assert.Equal($"https://{site}/ar/post/po1", CommentsViewModel.SiteLink(new StudioComment { Kind = StudioCommentKind.Post, TargetId = "po1" }, Host, "ar"));
        Assert.Equal("https://qa.alummahnow.link/v/v1", CommentsViewModel.SiteLink(new StudioComment { Kind = StudioCommentKind.Video, TargetId = "v1" }, Host, "en"));
    }
}
