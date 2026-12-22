using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace AlUmmahNow.App.Theme
{
    /// <summary>
    /// The Fawanees tokens from the shared native theme registry (AlUmmahNow packages/fanous-tokens,
    /// vendored by scripts/sync-fanous.sh): WinUI dictionaries and GTK stylesheets, for Studio and the viewer.
    /// </summary>
    public static class Fanous
    {
        /// <summary>The brand's theme, Light and Dark: the native registry's GTK stylesheets.</summary>
        public const string NativeLight = "native-" + CoreBridge.AppBrand.Theme + ".css";
        public const string NativeDark = "native-" + CoreBridge.AppBrand.Theme + "-dark.css";

        private static readonly Lazy<Dictionary<string, uint>> Dark = new Lazy<Dictionary<string, uint>>(() => ReadXamlColors(File("Fanous.Colors.xaml"))["Default"]);

        /// <summary>The theme's accent as it is on the night surfaces (Al Ummah Now's lantern gold), its light edge and its sheen; ARGB.</summary>
        public static uint Accent => Dark.Value["FanousPrimaryColor"];
        public static uint AccentEdge => Dark.Value["FanousPrimaryEdgeColor"];
        public static uint AccentSheen => Dark.Value["FanousPrimarySheenColor"];

        /// <summary>A registry color ("Background", "TextPrimary") as it is in the dark theme, for what lies over a video in both.</summary>
        public static uint Night(string name) => Dark.Value["Fanous" + name + "Color"];

        /// <summary>"#f4ae3a"</summary>
        public static string Hex(uint argb) => $"#{argb & 0xFFFFFF:x6}";

        /// <summary>"Fanous.Colors.xaml", "Fanous.Tokens.xaml", "style.css" (light), "style-dark.css".</summary>
        public static string File(string name)
        {
            var stream = typeof(Fanous).Assembly.GetManifestResourceStream("fanous/" + name) ?? throw new InvalidOperationException("missing resource fanous/" + name);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }

        /// <summary>
        /// The Color entries of a generated WinUI dictionary (Fanous.Colors.xaml), as ARGB per theme key
        /// ("Default" = dark, "Light"). Read as XML, so no XAML runtime is involved.
        /// </summary>
        public static Dictionary<string, Dictionary<string, uint>> ReadXamlColors(string xaml)
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var result = new Dictionary<string, Dictionary<string, uint>>();
            foreach (var theme in XDocument.Parse(xaml).Descendants().Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(x + "Key") != null))
            {
                var colors = new Dictionary<string, uint>();
                foreach (var c in theme.Elements().Where(e => e.Name.LocalName == "Color"))
                {
                    var hex = c.Value.Trim().TrimStart('#');
                    colors[(string)c.Attribute(x + "Key")!] = Convert.ToUInt32(hex.Length == 6 ? "FF" + hex : hex, 16);
                }

                result[(string)theme.Attribute(x + "Key")!] = colors;
            }

            return result;
        }
    }
}
