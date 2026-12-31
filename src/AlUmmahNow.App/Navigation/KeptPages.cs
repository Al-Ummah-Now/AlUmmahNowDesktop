using System;
using System.Collections.Generic;
using System.Linq;

namespace AlUmmahNow.App.Navigation
{
    /// <summary>
    /// The pages under the player, as they were left: Back shows the same page again, at the same scroll position and
    /// with the focus on the card that was opened (wiki AUN-FEED-RANKING, SH19).
    /// </summary>
    /// <typeparam name="T">What a shell needs to show a page again and to let it go.</typeparam>
    public sealed class KeptPages<T> where T : class
    {
        private const int Most = 4;

        private readonly Navigator _navigator;
        private readonly Action<T> _drop;
        private readonly List<(Route Route, string Look, T Page)> _pages = new List<(Route, string, T)>();

        public KeptPages(Navigator navigator, Action<T> drop)
        {
            _navigator = navigator;
            _drop = drop;
        }

        /// <summary>
        /// Whether the page that was shown stays under the one that is opened now. A page that is drawn anew for each
        /// change of what it shows would come back out of date.
        /// </summary>
        public bool Keeps(Route? shown) =>
            shown is not null and not (Route.Watch or Route.Live or Route.LiveList or Route.NewestShorts or Route.Library or Route.Settings)
            && _navigator.Current is Route.Watch && _navigator.Contains(shown);

        /// <param name="look">What the page was drawn with (language, theme, account…): with another it is drawn anew.</param>
        public void Keep(Route route, string look, T page)
        {
            _pages.Add((route, look, page));
            while (_pages.Count > Most) DropAt(0);
        }

        /// <summary>The page of the current route, if it is as it would be drawn now; the ones nobody can go back to are let go.</summary>
        public T? Take(string look)
        {
            T? taken = null;
            for (var i = _pages.Count - 1; i >= 0; i--)
            {
                var (route, drawn, page) = _pages[i];
                if (drawn == look && ReferenceEquals(route, _navigator.Current))
                {
                    taken = page;
                    _pages.RemoveAt(i);
                }
                else if (drawn != look || !_navigator.Contains(route) || ReferenceEquals(route, _navigator.Current)) DropAt(i);
            }

            return taken;
        }

        public void Clear()
        {
            while (_pages.Any()) DropAt(0);
        }

        private void DropAt(int index)
        {
            var page = _pages[index].Page;
            _pages.RemoveAt(index);
            _drop(page);
        }
    }
}
