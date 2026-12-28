#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI screenshots of the tag box, the same on Linux and Windows: <c>tags-editor</c> (the full editor scrolled to its tags:
/// Arabic and English ones, a long one, the tags found in the video and the other language's), <c>tags-long</c> (the same
/// after a pasted list with spaces around its tags and one that is too long), <c>tags-typing</c> (a tag of the other
/// language being typed beside the last one, and the suggestions like it), <c>tags-edit</c> (the quick edit dialog) and
/// <c>tags-bulk</c> (tags added to every selected video).
/// </summary>
public static class TagScenes
{
    public const string Editor = "tags-editor";
    public const string TooLong = "tags-long";
    public const string Typing = "tags-typing";
    public const string Edit = "tags-edit";
    public const string Bulk = "tags-bulk";

    /// <summary>49 characters: one under the longest tag there is.</summary>
    private const string LongTag = "Stories of the prophets for children and families";

    public static bool Is(string scene) => scene is Edit or Bulk || IsEditor(scene);

    public static bool IsDialog(string? scene) => scene is Edit or Bulk;

    public static bool IsEditor(string scene) => scene is Editor or TooLong or Typing;

    /// <summary>The demo's first video, about things that its tags can be found in.</summary>
    public static void Prepare(Dictionary<string, object?> video, string language)
    {
        const string en = "Friday sermon: patience in prayer";
        const string ar = "خطبة الجمعة: الصبر على الصلاة";
        video["title"] = language == "ar" ? ar : en;
        video["titleLocalized"] = new Dictionary<string, string> { ["en"] = en, ["ar"] = ar };
        video["description"] = language == "ar" ? "ما جاء في فضل صلاة الفجر." : "What we learn from the Fajr prayer.";
        video["tags"] = new[] { "Seerah", "فقه", LongTag, "السيرة النبوية", "Tafsir" };
    }

    public static StudioVideo Video(IReadOnlyList<StudioVideo> items, string language) =>
        items.FirstOrDefault(v => v.Tags.Contains(LongTag)) ?? items[0];

    /// <summary>What the scene types: a list as people paste it, with spaces to trim, a hash tag and a tag that is too long.</summary>
    public static void Type(TagFieldViewModel field, string scene, string language)
    {
        if (scene == Typing) field.Type(language == "ar" ? "Fa" : "ال");
        if (scene != TooLong) return;
        field.Type("   Hadith  ,  Good    character ، #صلاة_الفجر ، A sermon about patience and gratitude in good times and in hard times");
        field.Commit();
    }

    /// <summary>The scene as it should be: what is typed is there with its message, or with what is like it.</summary>
    public static bool Ok(TagFieldViewModel field, string scene) => scene switch
    {
        TooLong => field.ProblemKey != null,
        Typing => field.IsTyping && field.Suggestions.Count > 0,
        _ => field.FromVideo.Count > 0,
    };

    /// <summary>A dialog's scene: all that is offered is there.</summary>
    public static bool DialogOk(TagFieldViewModel field, string? scene) =>
        scene == Bulk ? field.Offers.Count > 0 : !field.IsFinding && field.FromVideo.Count > 0;

    /// <summary>The upload form's narrow column: a long tag, both languages, and one that is too long.</summary>
    public static void FillUpload(TagFieldViewModel field)
    {
        field.Type($"Ramadan, {LongTag}, صيام, A sermon about patience and gratitude in good times and in hard times");
        field.Commit();
    }

    public static bool UploadOk(TagFieldViewModel field) => field.ProblemKey != null && field.Tags.Contains(LongTag) && field.Offers.Count > 0;

    public static void Fill(BulkEditViewModel bulk)
    {
        bulk.Tick(BulkField.Tags, true);
        bulk.TagField.Type("Ramadan, صيام");
        bulk.TagField.Commit();
    }
}
#endif
