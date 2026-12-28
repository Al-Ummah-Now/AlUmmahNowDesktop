using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public class QuickEditTagsTests
{
    private static StudioVideo Video(params string[] tags) => new() { Id = "v1", Title = "Title", Tags = tags };

    [Fact]
    public void OnlyChangedTagsAreSaved()
    {
        var edit = new VideoEdit(Video("a", "b"));
        Assert.Null(edit.ChangesFrom().Tags);
        edit.TagField.Type("#new_tag");
        Assert.Null(edit.Problem);
        Assert.Equal(new[] { "a", "b", "new tag" }, edit.ChangesFrom().Tags);
    }

    [Fact]
    public void ATagThatCantBeAddedStopsTheSaveUnlessItWasThereBefore()
    {
        var tooLong = new string('x', 60);
        var stored = new VideoEdit(Video("a", tooLong));
        Assert.Null(stored.Problem);
        Assert.Null(stored.ChangesFrom().Tags);
        var edit = new VideoEdit(Video("a"));
        edit.TagField.Type(tooLong);
        Assert.Equal("studio.tags.tooLong", edit.Problem);
    }
}
