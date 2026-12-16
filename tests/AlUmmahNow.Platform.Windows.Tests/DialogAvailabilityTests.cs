using System.Runtime.InteropServices;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests
{
    public sealed class DialogAvailabilityTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Missing_or_detached_root_does_not_show_dialog(bool missing)
        {
            var dialog = new ContentDialog();
            var root = missing ? null : new XamlRoot();

            Assert.Equal(ContentDialogResult.None, await DialogAvailability.ShowAsync(dialog, root));
            Assert.Null(dialog.XamlRoot);
            Assert.False(dialog.WasShown);
        }

        [Fact]
        public async Task Returns_the_result_and_assigns_the_attached_root()
        {
            var dialog = new ContentDialog();
            var root = new XamlRoot { Content = new object() };

            Assert.Equal(ContentDialogResult.Primary, await DialogAvailability.ShowAsync(dialog, root));
            Assert.Same(root, dialog.XamlRoot);
            Assert.True(dialog.WasShown);
        }

        [Fact]
        public async Task A_root_that_detaches_during_assignment_is_handled()
        {
            var dialog = new ContentDialog { AssignFailure = new ArgumentException() };

            Assert.Equal(ContentDialogResult.None, await DialogAvailability.ShowAsync(dialog, new XamlRoot { Content = new object() }));
            Assert.False(dialog.WasShown);
        }

        [Fact]
        public async Task An_already_open_dialog_is_handled()
        {
            var dialog = new ContentDialog { ShowFailure = new COMException("already open", unchecked((int)0x80000019)) };

            Assert.Equal(ContentDialogResult.None, await DialogAvailability.ShowAsync(dialog, new XamlRoot { Content = new object() }));
        }

        [Fact]
        public async Task Unexpected_dialog_faults_reach_the_caller()
        {
            var fault = new COMException("unexpected", unchecked((int)0x80004005));
            var dialog = new ContentDialog { ShowFailure = fault };

            Assert.Same(fault, await Assert.ThrowsAsync<COMException>(
                () => DialogAvailability.ShowAsync(dialog, new XamlRoot { Content = new object() })));
        }
    }
}

// Stand-ins for the WinUI surface used by the linked helper. These tests run without a native window.
namespace Microsoft.UI.Xaml
{
    internal sealed class XamlRoot
    {
        public object? Content { get; init; }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    internal enum ContentDialogResult { None, Primary }

    internal sealed class ContentDialog
    {
        private XamlRoot? _root;

        public Exception? AssignFailure { get; init; }
        public Exception? ShowFailure { get; init; }
        public bool WasShown { get; private set; }

        public XamlRoot? XamlRoot
        {
            get => _root;
            set
            {
                if (AssignFailure != null) throw AssignFailure;
                _root = value;
            }
        }

        public Task<ContentDialogResult> ShowAsync()
        {
            WasShown = true;
            return ShowFailure == null
                ? Task.FromResult(ContentDialogResult.Primary)
                : Task.FromException<ContentDialogResult>(ShowFailure);
        }
    }
}
