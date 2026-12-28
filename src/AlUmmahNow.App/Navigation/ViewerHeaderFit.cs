namespace AlUmmahNow.App.Navigation
{
    /// <summary>
    /// What gives way in the viewer's header as the window narrows (#302): first the search moves to a row of its own, then
    /// the app's name goes, then the theme button shows its icon in place of its word. No button ever goes, and the window
    /// is never narrower than the row they need (<see cref="MinWidth"/>). Widths are measured, so a longer language or
    /// larger text gives way earlier.
    /// </summary>
    public readonly struct ViewerHeaderFit
    {
        /// <summary>The narrowest search beside the buttons that still shows its words, with the space around it.</summary>
        public const double SearchMinWidth = 264;

        private ViewerHeaderFit(bool searchBelow, bool showName, bool themeIcon, double minWidth)
        {
            SearchBelow = searchBelow;
            ShowName = showName;
            ThemeIcon = themeIcon;
            MinWidth = minWidth;
        }

        public bool SearchBelow { get; }
        public bool ShowName { get; }
        public bool ThemeIcon { get; }

        /// <summary>The least width that holds every button.</summary>
        public double MinWidth { get; }

        /// <param name="width">The header's width, less its own padding.</param>
        /// <param name="buttons">Every button but the theme's, with the space beside each.</param>
        /// <param name="name">The app's name with the space beside it.</param>
        /// <param name="themeWord">The theme button with its word.</param>
        /// <param name="themeIcon">The theme button with its icon.</param>
        /// <param name="search">The least room for the search beside the buttons.</param>
        public static ViewerHeaderFit For(double width, double buttons, double name, double themeWord, double themeIcon, double search = SearchMinWidth) =>
            new ViewerHeaderFit(
                width < buttons + themeWord + name + search,
                width >= buttons + themeWord + name,
                width < buttons + themeWord,
                buttons + themeIcon);
    }
}
