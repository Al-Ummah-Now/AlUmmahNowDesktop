using System;

namespace AlUmmahNow.App.Media
{
    /// <summary>
    /// When the controls over the small window's video are seen: while paused, while the keyboard is on them, and for
    /// <see cref="HideAfter"/> seconds after the pointer moved or the video was tapped. Never over the ring of a video that
    /// is opening. The app gives the time, in seconds of any clock.
    /// </summary>
    public sealed class CompactControls
    {
        public const double HideAfter = 2;

        private double _until;
        private bool _isPlaying;
        private bool _isStarting;
        private bool _hasKeyboard;
        private (double X, double Y)? _pointer;

        public CompactControls(bool isPlaying, bool isStarting, double now)
        {
            _isPlaying = isPlaying;
            _isStarting = isStarting;
            _until = now + HideAfter;
            IsVisible = IsWanted(now);
        }

        public bool IsVisible { get; private set; }
        public event Action? Changed;

        /// <summary>The video was tapped or pressed.</summary>
        public void Show(double now)
        {
            _until = now + HideAfter;
            Update(now);
        }

        /// <summary>Toolkits also report a pointer that rests while what is under it changes: only a move counts.</summary>
        public void PointerAt(double x, double y, double now)
        {
            if (_pointer == (x, y)) return;
            _pointer = (x, y);
            Show(now);
        }

        public void Playback(bool isPlaying, bool isStarting, double now)
        {
            if (_isPlaying == isPlaying && _isStarting == isStarting) return;
            _isPlaying = isPlaying;
            _isStarting = isStarting;
            Show(now);
        }

        /// <summary>The keyboard's focus is on one of the controls, or has left them.</summary>
        public void Keyboard(bool isOnControls, double now)
        {
            if (_hasKeyboard == isOnControls) return;
            _hasKeyboard = isOnControls;
            Show(now);
        }

        public void Tick(double now) => Update(now);

        private bool IsWanted(double now) => !_isStarting && (!_isPlaying || _hasKeyboard || now < _until);

        private void Update(double now)
        {
            var wanted = IsWanted(now);
            if (wanted == IsVisible) return;
            IsVisible = wanted;
            Changed?.Invoke();
        }
    }
}
