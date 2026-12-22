using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.App.I18n
{
    public static class AppLanguage
    {
        public const string Device = "device";
        public static readonly string[] Choices = { Device, "en", "ar" };

        public static int Index(string choice) => Math.Max(0, Array.IndexOf(Choices, choice));

        // Linux can supply a colon-separated list. A second preference never overrides the first.
        public static string Resolve(string? choice, string? primary)
        {
            if (choice is "ar" or "en") return choice;
            var code = primary?.Split('-', '_', '.', '@', ':')[0].ToLowerInvariant();
            // Tizen also exposes ISO 639-2 language codes.
            return code is "ar" or "ara" ? "ar" : "en";
        }

        public static string? LinuxPrimary() => new[] { "LANGUAGE", "LC_ALL", "LC_MESSAGES", "LANG" }
            .Select(Environment.GetEnvironmentVariable).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
    }

    // Read the current locale per request, including after a language change during playback.
    public sealed class ViewerLanguageHandler : DelegatingHandler
    {
        private readonly Localizer _localizer;
        public ViewerLanguageHandler(Localizer localizer, HttpMessageHandler? inner = null) : base(inner ?? new HttpClientHandler()) => _localizer = localizer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var language = _localizer.Language;
            request.Headers.AcceptLanguage.TryParseAdd(language);
            request.Headers.TryAddWithoutValidation("X-App-Locale", language);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
