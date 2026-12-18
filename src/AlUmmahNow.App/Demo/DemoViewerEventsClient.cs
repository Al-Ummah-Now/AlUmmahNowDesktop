using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.App.Demo
{
    internal sealed class DemoViewerEventsClient : IEventsClient
    {
        private readonly bool _arabic;

        public DemoViewerEventsClient(bool arabic) => _arabic = arabic;

        public Task<UserFeatures> GetViewerFeaturesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(UserFeatures.Parse("""{"features":{"eventCalendar":true}}"""));

        public Task<IReadOnlyList<CalendarEvent>> ListUpcomingAsync(string? eventType = null, int limit = 24,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarEvent>>(new[]
            {
                new CalendarEvent("demo-live", "demo-channel", "Recitation and reflection", "تلاوة وتدبر", null,
                    _arabic ? "أمسية تلاوة" : "Evening recitation", null, "live", "live", "scheduled",
                    "2026-12-18T18:00:00Z", null, "/live/demo-live")
            });
    }
}
