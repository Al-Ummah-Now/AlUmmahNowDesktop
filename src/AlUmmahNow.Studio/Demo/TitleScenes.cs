#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI screenshots of long video titles, the same on Linux and Windows: <c>title-long</c> (the Videos list, its first video
/// with a title of some 200 characters), <c>title-edit</c> (that video in the quick edit dialog), <c>title-edit-over</c>
/// (a title over <see cref="VideoTitle.Max"/> typed there) and <c>title-editor-over</c> (the same in the full editor).
/// </summary>
public static class TitleScenes
{
    public const string List = "title-long";
    public const string Edit = "title-edit";
    public const string EditOver = "title-edit-over";
    public const string EditorOver = "title-editor-over";

    public static bool Is(string scene) => scene is List or Edit or EditOver or EditorOver;

    /// <summary>The scene shows "This title is too long".</summary>
    public static bool IsOver(string scene) => scene is EditOver or EditorOver;

    public static bool IsDialog(string scene) => scene is Edit or EditOver;

    public static string Long(string language) => language == "ar"
        ? "تأملات في سورة الكهف، الجزء الأول: قصة الفتية الذين آمنوا بربهم، وما فيها من الثبات على الحق والصبر والتوكل على الله، مع أسئلة المشاهدين التي وصلتنا هذا الأسبوع وأجوبتها، ونصائح عملية للشباب والأسرة في كل بيت"
        : "Reflections on Surah Al-Kahf, part one: the story of the young people who believed in their Lord, what it teaches about staying firm, patience and trust in Allah, with answers to the questions you sent us this week";

    /// <summary>The video whose title is <see cref="Long"/>: not always the first one (a stuck upload is listed above it).</summary>
    public static StudioVideo Video(IReadOnlyList<StudioVideo> items, string language) =>
        items.FirstOrDefault(v => v.Title == Long(language)) ?? items[0];

    public static string Over(string language)
    {
        var text = Long(language);
        while (!VideoTitle.IsTooLong(text)) text += (language == "ar" ? "، " : ", ") + Long(language);
        return text;
    }
}
#endif
