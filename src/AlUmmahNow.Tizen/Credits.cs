using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.Navigation;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;

namespace AlUmmahNow.TizenTv
{
    /// <summary>
    /// The channels credited on what plays, over the video. The remote's Up opens the list at the reading side's far edge;
    /// Return opens a channel, Back closes it. This app has no account, so there is no Subscribe here.
    /// </summary>
    public sealed partial class TvApp
    {
        private const int CreditPanelWidth = 860, CreditRowHeight = 130;

        private CreditedChannelsViewModel? _credits;
        private View? _creditPanel;
        private readonly List<View> _creditRows = new List<View>();
        private int _creditIndex;

        /// <summary>The line of names, with the arrow that opens the list.</summary>
        private void AddCredit(ChannelCredit credit, int y, int width)
        {
            _credits = new CreditedChannelsViewModel(credit, null, null, _localizer, id => _navigator.Push(new Route.Channel(id)), () => Task.CompletedTask);
            _root!.Add(Label("▲", 24, Margin, y, 60));
            var names = CreditNames(credit, 24, width - 60, 72, y);
            names.PositionX = Mirror(Margin + 60, width - 60);
            _root.Add(names);
        }

        /// <summary>
        /// The names on one line, whole where they fit: from the longest form to the shortest, and then only the first name
        /// is cut, never how many follow.
        /// </summary>
        private TextLabel CreditNames(ChannelCredit credit, float size, int width, int height, int y)
        {
            var label = new TextLabel("")
            {
                PointSize = size, TextColor = Text, Size2D = new Size2D(width, height), Position2D = new Position2D(0, y),
                HorizontalAlignment = _localizer.IsRtl ? HorizontalAlignment.End : HorizontalAlignment.Begin,
            };
            bool Fits(string text)
            {
                label.Text = text;
                return label.NaturalSize2D.Width <= width;
            }

            var text = credit.Text(_localizer);
            var rest = text.Rest(both => Fits(text.Join(text.First, both)));
            for (var length = text.First.Length; !Fits(text.Join(length == text.First.Length ? text.First : text.First.Substring(0, length).TrimEnd() + "…", rest)) && length > 1;) length--;
            return label;
        }

        private void CloseCredits()
        {
            if (_creditPanel != null)
            {
                _root?.Remove(_creditPanel);
                _creditPanel.Dispose();
            }

            _creditPanel = null;
            _creditRows.Clear();
        }

        private void OpenCredits()
        {
            if (_credits == null || _creditPanel != null) return;
            _creditIndex = 0;
            _creditPanel = new View
            {
                Size2D = new Size2D(CreditPanelWidth, 1080), BackgroundColor = Night,
                Position2D = new Position2D(Mirror(ScreenWidth - CreditPanelWidth, CreditPanelWidth), 0),
            };
            _root!.Add(_creditPanel);
            _creditPanel.Add(CreditText(_credits.Title, 32, 64, 60, 100));
            foreach (var channel in _credits.Rows)
            {
                var row = new View
                {
                    Size2D = new Size2D(CreditPanelWidth - 64, CreditRowHeight - 10),
                    Position2D = new Position2D(32, 180 + (_creditRows.Count * CreditRowHeight)),
                };
                row.Add(CreditText(channel.Name, 24, 32, channel.SubscribersText.Length > 0 ? 8 : 28, 60));
                if (channel.SubscribersText.Length > 0) row.Add(CreditText(channel.SubscribersText, 18, 32, 66, 46));
                _creditPanel.Add(row);
                _creditRows.Add(row);
            }

            _creditPanel.Add(CreditText(_localizer["collab.tv.back"], 20, 64, 990, 60));
            HighlightCredit();
        }

        private TextLabel CreditText(string text, float size, int inset, int y, int height) => new TextLabel(text)
        {
            PointSize = size, TextColor = Text, Ellipsis = true,
            Size2D = new Size2D(CreditPanelWidth - (2 * inset) - (inset < 64 ? 64 : 0), height), Position2D = new Position2D(inset, y),
            HorizontalAlignment = _localizer.IsRtl ? HorizontalAlignment.End : HorizontalAlignment.Begin,
        };

        /// <summary>The chosen channel; none on a video made for kids, whose channels are names only. A long list moves up under it.</summary>
        private void HighlightCredit()
        {
            const int visible = 6;
            var first = Math.Max(0, _creditIndex - visible + 1);
            for (var i = 0; i < _creditRows.Count; i++)
            {
                var chosen = i == _creditIndex && _credits!.Rows[i].CanOpen;
                _creditRows[i].BackgroundColor = chosen ? Lantern : Color.Transparent;
                for (uint child = 0; child < _creditRows[i].ChildCount; child++)
                    if (_creditRows[i].GetChildAt(child) is TextLabel label) label.TextColor = chosen ? Night : Text;
                _creditRows[i].PositionY = 180 + ((i - first) * CreditRowHeight);
                if (i >= first && i < first + visible) _creditRows[i].Show();
                else _creditRows[i].Hide();
            }
        }

        /// <summary>Whether the key was for the list of channels.</summary>
        private bool CreditKey(string name)
        {
            if (_credits == null) return false;
            if (_creditPanel == null)
            {
                if (name != "Up") return false;
                OpenCredits();
                return true;
            }

            switch (name)
            {
                case "XF86Back": case "Escape": CloseCredits(); break;
                case "Return": _credits.Rows[_creditIndex].Open(); break;
                case "Up": case "Down":
                    _creditIndex = Math.Max(0, Math.Min(_creditRows.Count - 1, _creditIndex + (name == "Up" ? -1 : 1)));
                    HighlightCredit();
                    break;
            }

            return true;
        }
    }
}
