namespace AlUmmahNow.Updates.Views;

/// <summary>How a word longer than its line breaks: a file's name, a path, an address or a code.</summary>
internal static class LongWords
{
    /// <summary>Breaks inside the word with no added hyphen: Pango adds one by default, and it reads as part of an address.</summary>
    public static void BreakWithoutHyphen(this Gtk.Label label)
    {
        label.SetWrapMode(Pango.WrapMode.WordChar);
        var attributes = Pango.AttrList.New();
        attributes.Insert(Pango.Functions.AttrInsertHyphensNew(false));
        label.SetAttributes(attributes);
    }
}
