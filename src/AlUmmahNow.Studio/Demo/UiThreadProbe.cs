using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Demo;

/// <summary>Throwaway: on which thread the running app hears of another account.</summary>
public static class UiThreadProbe
{
    private sealed class Lines(string file)
    {
        public void Add(string line) => File.AppendAllText(file, line + Environment.NewLine);
    }

    public static async Task RunAsync(StudioShellViewModel shell, UploadsViewModel uploads, IStudioAccounts accounts)
    {
        if (Environment.GetEnvironmentVariable("AUN_PROBE_FILE") is not { Length: > 0 } file) return;
        var lines = new Lines(file);
        try
        {
            var ui = Environment.CurrentManagedThreadId;
            var context = SynchronizationContext.Current;
            lines.Add($"UI thread {ui}, context {context?.GetType().FullName ?? "NONE"}");
            await Task.Delay(1000);
            lines.Add($"after a wait: thread {Environment.CurrentManagedThreadId}, same context {ReferenceEquals(context, SynchronizationContext.Current)}, state {shell.State}");
            var changes = new List<int>();
            shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(StudioShellViewModel.ActiveAccount)) lock (changes) changes.Add(Environment.CurrentManagedThreadId);
            };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int wrong = 0, empty = 0, late = 0;
            for (var i = 0; i < 25; i++)
            {
                lines.Add($"  ui round {i} at {clock.ElapsedMilliseconds} ms");
                // Two menu clicks one after the other, the second not waiting for the first
                var away = shell.SwitchAccountAsync("demo-2");
                var back = shell.SwitchAccountAsync("demo-1");
                if (shell.ActiveAccount?.UserId != "demo-1") wrong++;
                uploads.Tick();
                if (uploads.Items.Count == 0) empty++;
                _ = Task.WhenAll(away, back);
                await Task.Delay(1);
            }

            lines.Add($"25 times away and back from the UI: account wrong {wrong}, list empty {empty}, changes {changes.Count}, on other threads {changes.Count(t => t != ui)}, last list {uploads.Items.Count}");
            changes.Clear();
            for (var i = 0; i < 25; i++)
            {
                lines.Add($"  other round {i} at {clock.ElapsedMilliseconds} ms");
                var from = await Task.Run(() =>
                {
                    accounts.Switch("demo-2");
                    accounts.Switch("demo-1");
                    accounts.Switch("demo-2");
                    return Environment.CurrentManagedThreadId;
                });
                if (from == ui) wrong++;
                await Task.Delay(5);
                if (shell.ActiveAccount?.UserId != "demo-2") late++;
                _ = shell.SwitchAccountAsync("demo-1");
                uploads.Tick();
                if (uploads.Items.Count == 0) empty++;
            }

            lines.Add($"25 times told on other threads: account wrong {wrong}, not there after 5 ms {late}, list empty {empty}, changes {changes.Count}, on other threads {changes.Count(t => t != ui)}");
            lines.Add("DONE at " + clock.ElapsedMilliseconds + " ms");
        }
        catch (Exception ex)
        {
            lines.Add("FAILED " + ex);
        }
    }
}
