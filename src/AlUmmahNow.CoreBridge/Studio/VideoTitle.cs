namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// The one length rule for a video's, live stream's or premiere's title, per language (shared-types video-title.ts). A
    /// safety cap against runaway text, not a product limit: a longer title is refused with a message, never cut.
    /// </summary>
    public static class VideoTitle
    {
        /// <summary>Longest title per language, in characters (code points), as the server counts them.</summary>
        public const int Max = 1000;

        /// <summary>The server's error code for a title over the cap.</summary>
        public const string TooLongCode = "title_too_long";

        /// <summary>Characters as the server counts them: an emoji written as two UTF-16 units is one.</summary>
        public static int Length(string? title)
        {
            if (title == null) return 0;
            var count = title.Length;
            for (var i = 1; i < title.Length; i++)
            {
                if (char.IsSurrogatePair(title[i - 1], title[i])) count--;
            }

            return count;
        }

        /// <summary>Over the cap. Spaces around a title are not saved, so they don't count.</summary>
        public static bool IsTooLong(string? title) => title != null && title.Length > Max && Length(title.Trim()) > Max;

        /// <summary>
        /// A title for a sentence or a question ("Delete …?"), where it can't be clamped to a few lines: one line, cut at a
        /// word and ended with an ellipsis. Display only, never saved.
        /// </summary>
        public static string Short(string title, int max = 200)
        {
            var flat = string.Join(" ", title.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries));
            if (Length(flat) <= max) return flat;
            var end = 0;
            for (var points = 0; points < max - 1; points++) end += char.IsSurrogatePair(flat, end) ? 2 : 1;
            var space = flat.LastIndexOf(' ', end - 1);
            return flat.Substring(0, space > end * 0.6 ? space : end).TrimEnd() + "…";
        }
    }
}
