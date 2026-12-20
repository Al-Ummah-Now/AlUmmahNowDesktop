using System;
using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.I18n
{
    /// <summary>
    /// The brand in a text: no text names one itself. <c>{brand}</c> is its name, <c>{brandUnbroken}</c> the same on one line,
    /// <c>{brandSite}</c> its address,
    /// <c>{brandChannelSites}</c> the domain of channels' own sites. Arabic only: <c>{brandFor}</c> is the name after the
    /// prefix «لـ», which changes how it is written, and <c>{brandWord:أوقفته|أوقفه}</c> is the word that agrees with a feminine or
    /// a masculine name. A word that stands alone before the name («في», «على», «من») needs nothing.
    /// </summary>
    public static class BrandText
    {
        private static readonly Regex Placeholder = new Regex(@"\{brand(?<kind>[A-Za-z]*)(?::(?<feminine>[^|{}]+)\|(?<masculine>[^|{}]+))?\}", RegexOptions.CultureInvariant);

        public static string Fill(string text, BrandInfo brand, string language) =>
            text.IndexOf("{brand", StringComparison.Ordinal) < 0 ? text : Placeholder.Replace(text, m => m.Groups["kind"].Value switch
            {
                "" => brand.Name(language),
                "Unbroken" => brand.Name(language).Replace(' ', '\u00A0'),
                "Site" => brand.Production.Site,
                "ChannelSites" => brand.ChannelSites,
                "For" when language == "ar" => ForArabic(brand.NameAr),
                "Word" when language == "ar" && m.Groups["feminine"].Success => m.Groups[brand.ArabicFeminine ? "feminine" : "masculine"].Value,
                _ => throw new FormatException("unknown brand placeholder " + m.Value),
            });

        /// <summary>
        /// «لـ» and a name: «ال» loses its alif («الأمة الآن» → «للأمة الآن»), another Arabic name is joined («نور» → «لنور»), and
        /// a name in Latin letters follows the letter's long form («لـVideoHat»).
        /// </summary>
        public static string ForArabic(string name) =>
            name.StartsWith("ال", StringComparison.Ordinal) ? "لل" + name.Substring(2)
            : name.Length > 0 && name[0] >= '\u0600' && name[0] <= '\u06FF' ? "ل" + name
            : "لـ" + name;
    }
}
