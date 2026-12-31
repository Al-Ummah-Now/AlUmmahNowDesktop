using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Services
{
    /// <summary>
    /// Whether the video categories are hidden from viewers. Without an answer in time the last one this device had
    /// counts, and without any they are shown. A later answer counts from the next time on, so nothing shown goes away.
    /// </summary>
    public sealed class CategoriesSwitch
    {
        private readonly Func<CancellationToken, Task<bool>> _ask;
        private readonly AppSettings _settings;
        private readonly SettingsStore _store;
        private readonly TimeSpan _wait;

        /// <param name="wait">How long Home waits for the answer, 1.5 seconds as on the website.</param>
        public CategoriesSwitch(Func<CancellationToken, Task<bool>> ask, AppSettings settings, SettingsStore store, TimeSpan? wait = null)
        {
            _ask = ask;
            _settings = settings;
            _store = store;
            _wait = wait ?? TimeSpan.FromSeconds(1.5);
        }

        public async Task<bool> AreHiddenAsync(CancellationToken cancellationToken)
        {
            await Task.WhenAny(ReadAsync(cancellationToken), Task.Delay(_wait));
            return _settings.CategoriesHidden == true;
        }

        private async Task ReadAsync(CancellationToken cancellationToken)
        {
            try
            {
                var hidden = await _ask(cancellationToken);
                if (_settings.CategoriesHidden == hidden) return;
                _settings.CategoriesHidden = hidden;
                _store.Save(_settings);
            }
            catch (Exception e) when (e is CatalogException or JsonException or OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                // The last answer counts; one that could not be saved, until the app closes
            }
        }
    }
}
