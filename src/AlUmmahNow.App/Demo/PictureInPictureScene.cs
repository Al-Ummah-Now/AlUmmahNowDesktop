using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>Review the fixture after playback advances in the small window and again back in the app.</summary>
    public sealed class PictureInPictureScene
    {
        private readonly bool _return;
        private double? _entered;
        private double? _returned;

        public PictureInPictureScene(string scene) => _return = scene == "pip-return";

        /// <summary>A playlist of a Short and then a wide video, for the small window that goes on with the next one.</summary>
        public static Route.PlaybackQueue Queue(Localizer localizer)
        {
            var title = new LocalizedText(localizer["viewer.search.kind.playlist"]);
            return new Route.PlaybackQueue(title, new[]
            {
                new ViewerSearchItem("video", "fixture-short", title, null),
                new ViewerSearchItem("video", "fixture-next", title, null),
            }, 0, shorts: false);
        }

        public bool Ready { get; private set; }

        public void Sample(WatchViewModel watch)
        {
            if (!watch.IsPlaying) return;
            if (!_entered.HasValue && watch.Position > 0)
            {
                watch.TogglePictureInPicture();
                if (watch.Pip.Active) _entered = watch.Position;
            }
            else if (watch.Pip.Active && watch.Position > _entered + 1)
            {
                if (!_return) Ready = true;
                else if (!_returned.HasValue)
                {
                    watch.TogglePictureInPicture();
                    _returned = watch.Position;
                }
            }
            else if (_return && !watch.Pip.Active && watch.Position > _returned + 1) Ready = true;
        }
    }
}
