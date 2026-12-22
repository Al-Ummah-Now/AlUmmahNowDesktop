using System;

namespace AlUmmahNow.App.Media
{
    /// <summary>One presentation per watch session. Switching views never opens or seeks the player.</summary>
    public sealed class PictureInPicture
    {
        public bool Active { get; private set; }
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

        public void PlaybackChanged(PlayerState state)
        {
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
            if (!(aspect > 0) || double.IsInfinity(aspect)) aspect = shorts ? 9d / 16 : 16d / 9;
            return aspect >= 1
                ? (384, Math.Max(120, (int)Math.Round(384 / aspect)))
                : (Math.Max(180, (int)Math.Round(384 * aspect)), 384);
        }
    }
}
