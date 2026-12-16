using AlUmmahNow.App.Services;
using Xunit;

namespace AlUmmahNow.App.Tests;

public sealed class TaskObservationTests
{
    [Fact]
    public async Task Reports_a_fault_after_the_task_completes()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new InvalidOperationException("fault");
        var reports = new List<Exception>();
        var observer = TaskObservation.Observe(source.Task, reports.Add);

        Assert.False(observer.IsCompleted);
        source.SetException(fault);
        await observer;

        Assert.Same(fault, Assert.Single(Assert.IsType<AggregateException>(Assert.Single(reports)).InnerExceptions));
    }

    [Fact]
    public async Task Does_not_report_a_canceled_task()
    {
        var reports = new List<Exception>();
        await TaskObservation.Observe(Task.FromCanceled(new CancellationToken(canceled: true)), reports.Add);

        Assert.Empty(reports);
    }

    [Fact]
    public async Task Reports_all_faults_from_a_combined_task()
    {
        var first = new InvalidOperationException("first");
        var second = new ArgumentException("second");
        var task = Task.WhenAll(Task.FromException(first), Task.FromException(second));
        var reports = new List<Exception>();

        await TaskObservation.Observe(task, reports.Add);

        var aggregate = Assert.IsType<AggregateException>(Assert.Single(reports));
        Assert.Collection(aggregate.InnerExceptions, x => Assert.Same(first, x), x => Assert.Same(second, x));
    }

    [Fact]
    public async Task Reports_a_task_faulted_with_a_cancellation_exception()
    {
        var fault = new OperationCanceledException();
        var reports = new List<Exception>();

        await TaskObservation.Observe(Task.FromException(fault), reports.Add);

        Assert.Same(fault, Assert.Single(Assert.IsType<AggregateException>(Assert.Single(reports)).InnerExceptions));
    }
}
