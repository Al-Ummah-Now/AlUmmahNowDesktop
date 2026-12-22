using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// Viewer library ("You"): Watch later and personal playlists, with "Remove duplicates" gated by the
    /// <c>duplicates</c> key in GET /api/me/features (AUN-DUPLICATES contract).
    /// </summary>
    public sealed partial class ViewerLibraryViewModel : ObservableObject, IDisposable
    {
        private readonly IViewerLibraryApi _library;
        private readonly IDuplicatesApi _duplicates;
        private readonly AuthViewModel _auth;
        private readonly Func<TimeSpan, CancellationToken, Task>? _delay;
        private readonly CancellationTokenSource _life = new();

        [ObservableProperty] private UserFeatures _features = UserFeatures.None;
        [ObservableProperty] private IReadOnlyList<ViewerLibraryCollection> _collections = Array.Empty<ViewerLibraryCollection>();
        [ObservableProperty] private bool _isLoading;
        [ObservableProperty] private bool _loadFailed;
        [ObservableProperty] private PlaylistDuplicatesViewModel? _activeCleanup;

        public ViewerLibraryViewModel(
            IViewerLibraryApi library,
            IDuplicatesApi duplicates,
            AuthViewModel auth,
            Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            _library = library ?? throw new ArgumentNullException(nameof(library));
            _duplicates = duplicates ?? throw new ArgumentNullException(nameof(duplicates));
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _delay = delay;
            var subject = _auth.Subject;
            _auth.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AuthViewModel.IsSignedIn))
                {
                    if (!_auth.IsSignedIn || _auth.Subject != subject)
                    {
                        // Signed out, or another account: nothing of the last one stays
                        CloseCleanup();
                        Features = UserFeatures.None;
                        Collections = Array.Empty<ViewerLibraryCollection>();
                    }

                    subject = _auth.Subject;
                    if (_auth.IsSignedIn)
                    {
                        _ = LoadAsync();
                    }
                    OnPropertyChanged(nameof(IsSignedIn));
                    OnPropertyChanged(nameof(CanRemoveDuplicates));
                }
            };
        }

        public bool IsSignedIn => _auth.IsSignedIn;

        /// <summary>Hidden when off: only shown when signed in and GET /api/me/features has <c>duplicates: true</c>.</summary>
        public bool CanRemoveDuplicates => IsSignedIn && Features.IsOn(UserFeatures.Duplicates);

        public async Task LoadAsync()
        {
            if (!IsSignedIn)
            {
                Features = UserFeatures.None;
                Collections = Array.Empty<ViewerLibraryCollection>();
                OnPropertyChanged(nameof(CanRemoveDuplicates));
                return;
            }

            IsLoading = true;
            LoadFailed = false;
            try
            {
                var subject = _auth.Subject;
                var features = await _library.GetFeaturesAsync(_life.Token);
                var collections = await _library.ListCollectionsAsync(_life.Token);
                if (_auth.Subject != subject) return;
                Features = features;
                Collections = collections;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                LoadFailed = true;
            }
            finally
            {
                IsLoading = false;
                OnPropertyChanged(nameof(CanRemoveDuplicates));
            }
        }

        public async Task RefreshFeaturesAsync()
        {
            if (!IsSignedIn)
            {
                Features = UserFeatures.None;
                OnPropertyChanged(nameof(CanRemoveDuplicates));
                return;
            }

            try
            {
                Features = await _library.GetFeaturesAsync(_life.Token);
            }
            catch (Exception)
            {
                Features = UserFeatures.None;
            }

            if (!CanRemoveDuplicates) CloseCleanup();
            OnPropertyChanged(nameof(CanRemoveDuplicates));
        }

        public async Task<PlaylistDuplicatesViewModel?> OpenCleanupAsync(ViewerLibraryCollection collection, string title)
        {
            if (!CanRemoveDuplicates || collection == null) return null;
            CloseCleanup();
            var vm = new PlaylistDuplicatesViewModel(_duplicates, collection.CollectionType, collection.Id, title, _delay);
            vm.FeatureOff += (_, _) => _ = RefreshFeaturesAsync();
            vm.PlaylistChanged += (_, _) => _ = LoadAsync();
            ActiveCleanup = vm;
            await vm.LoadAsync();
            return vm;
        }

        public void CloseCleanup()
        {
            ActiveCleanup?.Dispose();
            ActiveCleanup = null;
        }

        public void Dispose()
        {
            CloseCleanup();
            _life.Cancel();
        }
    }
}
