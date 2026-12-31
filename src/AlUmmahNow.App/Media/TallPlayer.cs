using System;

namespace AlUmmahNow.App.Media
{
    /// <summary>The place of a Short in its page: as tall as fits above its title, with the buttons beside it.</summary>
    public static class TallPlayer
    {
        public const int LeastHeight = 240;

        /// <param name="textHeight">How high the title and the channel under the video are at a width.</param>
        public static (int Width, int Height) Fit(double width, double height, Func<int, double> textHeight)
        {
            var most = Math.Max(LeastHeight, Math.Min(height, width * 16 / 9));
            // Narrower text can take another line, which takes height from the video again
            var tall = most;
            for (var i = 0; i < 3; i++) tall = Math.Max(LeastHeight, Math.Min(most, height - textHeight(WidthOf(tall))));
            return (WidthOf(tall), (int)tall);
        }

        private static int WidthOf(double height) => (int)Math.Round((int)height * 9 / 16.0);
    }
}
