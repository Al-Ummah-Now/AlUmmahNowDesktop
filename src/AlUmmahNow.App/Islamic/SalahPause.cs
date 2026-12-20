namespace AlUmmahNow.App.Islamic
{
    public enum SalahStep
    {
        /// <summary>Nothing over the player.</summary>
        None,

        /// <summary>The player is paused and the Time for salah card is over it.</summary>
        Card,

        /// <summary>"Resume later" was chosen: still paused, and the player shows Resume.</summary>
        Resume,
    }

    /// <summary>
    /// What the player shows around a prayer's pause. It pauses once for a prayer, never resumes by itself, and whatever
    /// is over the player goes as soon as the viewer plays the video again, by any control.
    /// </summary>
    public sealed class SalahPause
    {
        private bool _sawPaused;

        public SalahStep Step { get; private set; }

        /// <summary>Whether this prayer has paused a video already.</summary>
        public bool HasPaused { get; private set; }

        /// <summary>The prayer's time came while a video plays: true once, and the caller pauses the player.</summary>
        public bool TryPause(bool isPlaying)
        {
            if (HasPaused || !isPlaying) return false;
            HasPaused = true;
            _sawPaused = false;
            Step = SalahStep.Card;
            return true;
        }

        /// <summary>"Resume later": the card closes, the video stays paused and the player shows Resume.</summary>
        public void ResumeLater()
        {
            if (Step == SalahStep.Card) Step = SalahStep.Resume;
        }

        /// <summary>"Keep watching", or Resume: nothing is over the player, and the caller plays the video.</summary>
        public void Continue() => Step = SalahStep.None;

        /// <summary>The player's state. A player answers a pause a moment later, so "playing" counts only after it paused.</summary>
        public void PlayerChanged(bool isPlaying)
        {
            if (Step == SalahStep.None) return;
            if (!isPlaying) _sawPaused = true;
            else if (_sawPaused) Step = SalahStep.None;
        }

        /// <summary>The video was left; the prayer does not pause the next one again.</summary>
        public void Leave() => Step = SalahStep.None;
    }
}
