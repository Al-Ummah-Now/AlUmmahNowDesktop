using System;

namespace AlUmmahNow.App.Media
{
    /// <summary>One presentation per watch session. Switching views never opens or seeks the player.</summary>
    public sealed class PictureInPicture
    {
        /// <summary>The small window's own title bar, above the video.</summary>
        public const int BarHeight = 36;

        /// <summary>The least width and picture height: the bar and the three media buttons fit.</summary>
        public const int MinWidth = 180;
        public const int MinHeight = 120;

        public bool Active { get; private set; }

        /// <summary>A queue goes on after this video: its end does not close the small window.</summary>
        public bool StaysAtEnd { get; set; }

        public event Action? Changed;

        public void Toggle(PlayerState state)
        {
            if (Active) Return();
            else if (state is PlayerState.Playing or PlayerState.Paused or PlayerState.Loading)
            {
                Active = true;
                Changed?.Invoke();
            }
        }

        /// <summary>The next video of a queue takes over the small window the one before it was in.</summary>
        public void Continue() => Active = true;

        public void PlaybackChanged(PlayerState state)
        {
            if (state == PlayerState.Ended && StaysAtEnd) return;
            if (state is PlayerState.Idle or PlayerState.Ended or PlayerState.Failed) Return();
        }

        public void Return()
        {
            if (!Active) return;
            Active = false;
            Changed?.Invoke();
        }

        // Bound the long edge and leave room for the buttons even on very narrow video.
        // The native surface always fits the complete picture within these bounds.
        public static (int Width, int Height) Size(double aspect, bool shorts)
        {
            if (!IsKnown(aspect)) aspect = shorts ? 9d / 16 : 16d / 9;
            return aspect >= 1
                ? (384, Math.Max(MinHeight, (int)Math.Round(384 / aspect)))
                : (Math.Max(MinWidth, (int)Math.Round(384 * aspect)), 384);
        }

        internal static bool IsKnown(double aspect) => aspect > 0 && !double.IsInfinity(aspect);
    }

    /// <summary>
    /// The picture's shape in one small window. It asks for a new size only when the shape is another one, so a size the
    /// person chose stays, also while the next video of a queue opens and its shape is not known yet.
    /// </summary>
    public sealed class PictureInPictureShape
    {
        private double? _aspect;

        /// <summary>The size of the picture when the window should take it, else null.</summary>
        public (int Width, int Height)? Update(double aspect, bool shorts)
        {
            if (!PictureInPicture.IsKnown(aspect)) aspect = 0;
            if (_aspect == aspect || (aspect == 0 && _aspect != null)) return null;
            var before = _aspect is { } known ? PictureInPicture.Size(known, shorts) : ((int, int)?)null;
            _aspect = aspect;
            var size = PictureInPicture.Size(aspect, shorts);
            return size == before ? null : size;
        }
    }
}
