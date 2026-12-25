using System.Text;
using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Shell;

/// <summary>Where an address may break when it is longer than its line.</summary>
public static class AddressText
{
    /// <summary>A longer piece than this (a token) may break anywhere, or it could widen its column past the window.</summary>
    public const int LongestPiece = 32;

    /// <summary>
    /// Pango markup that breaks an address only after a dot, a slash or a query's marks. A break after a hyphen of the
    /// address looks like a word cut in two, and an added hyphen looks like part of the address.
    /// </summary>
    public static string PangoMarkup(string text)
    {
        var markup = new StringBuilder("<span insert_hyphens=\"false\">");
        foreach (Match piece in Regex.Matches(text, @"[^./?&=\s]*[./?&=\s]+|[^./?&=\s]+"))
        {
            var words = piece.Value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            markup.Append(piece.Length > LongestPiece ? words : "<span allow_breaks=\"false\">" + words + "</span>");
        }

        return markup.Append("</span>").ToString();
    }
}
