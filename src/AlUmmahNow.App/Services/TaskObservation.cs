using System;
using System.Threading.Tasks;

namespace AlUmmahNow.App.Services;

/// <summary>Observes intentionally detached work and forwards its faults to the caller's reporter.</summary>
public static class TaskObservation
{
    public static async Task Observe(Task task, Action<Exception> report)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (task.IsCanceled)
        {
            // Cancellation of the operation is expected.
        }
        catch (Exception ex)
        {
            report(task.Exception ?? ex);
        }
    }
}
