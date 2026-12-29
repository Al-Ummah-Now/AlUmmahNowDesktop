using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>The upload form's choices in the engine's initiate (§15): both languages, Unlisted, and Save as draft.</summary>
public sealed class UploadRequestTests
{
    private static UploadSpec Spec(string? visibility, bool isPublic = false, bool isDraft = false, string? reuploadVideoId = null) => new()
    {
        FilePath = "/v/a.mp4",
        Title = "Patience",
        Description = "About patience",
        TitleLocalized = new Dictionary<string, string> { ["en"] = "Patience", ["ar"] = " الصبر " },
        DescriptionLocalized = new Dictionary<string, string> { ["en"] = "About patience", ["ar"] = " " },
        ChannelId = "c1",
        IsPublic = isPublic,
        Visibility = visibility,
        IsDraft = isDraft,
        ReuploadVideoId = reuploadVideoId,
        Tags = new[] { "a", "b" },
        Category = "fiqh",
    };

    [Fact]
    public void BothLanguagesAndTheVisibilityAreSent()
    {
        var r = CoreUploadService.Request(Spec("unlisted"));
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Patience", ["ar"] = "الصبر" }, r.TitleLocalized);
        Assert.Equal(new Dictionary<string, string> { ["en"] = "About patience" }, r.DescriptionLocalized);
        Assert.Equal(Visibility.Unlisted, r.Visibility);
        Assert.False(r.IsPublic);
        Assert.Equal("a,b", r.Tags);
        Assert.Equal("fiqh", r.Category);

        Assert.Equal(Visibility.Public, CoreUploadService.Request(Spec("public", isPublic: true)).Visibility);
        Assert.Equal(Visibility.Private, CoreUploadService.Request(Spec("private")).Visibility);
        // No visibility: isPublic alone, as before
        Assert.Null(CoreUploadService.Request(Spec(null, isPublic: true)).Visibility);
        Assert.True(CoreUploadService.Request(Spec(null, isPublic: true)).IsPublic);
    }

    [Fact]
    public void ADraftStartsPrivate()
    {
        var r = CoreUploadService.Request(Spec("public", isPublic: true, isDraft: true));
        Assert.Equal(Visibility.Private, r.Visibility);
        Assert.False(r.IsPublic);
        Assert.True(r.IsDraft);
        Assert.False(CoreUploadService.Request(Spec("public", isPublic: true)).IsDraft);
    }

    [Fact]
    public void TheEngineIsToldThePickedAndTheKeptName()
    {
        var spec = Spec("public", reuploadVideoId: "v1");
        spec.ReuploadFileName = "khutbah.mp4";
        var r = CoreUploadService.Request(spec);
        Assert.Equal("a.mp4", r.FileName);
        Assert.Equal("khutbah.mp4", r.ReuploadFileName);
        Assert.Null(CoreUploadService.Request(Spec("public")).ReuploadFileName);
    }

    [Fact]
    public void UploadAgainGoesIntoTheFailedVideo()
    {
        var r = CoreUploadService.Request(Spec("unlisted", reuploadVideoId: "v1"));
        Assert.Equal("v1", r.ReuploadVideoId);
        Assert.Equal(Visibility.Unlisted, r.Visibility);
        Assert.False(r.IsDraft);

        // A new upload starts a new video
        Assert.Null(CoreUploadService.Request(Spec("public")).ReuploadVideoId);
        Assert.Null(CoreUploadService.Request(Spec("public", reuploadVideoId: " ")).ReuploadVideoId);
    }
}
