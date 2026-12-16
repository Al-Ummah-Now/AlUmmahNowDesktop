using System;
using System.Threading.Tasks;
using AlUmmahNow.App.Services;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class CrashReportDescribeTests
{
    private static Exception Thrown(Action act)
    {
        try
        {
            act();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("nothing was thrown");
    }

    private static void ThrowArgument() => throw new ArgumentException();

    [Fact]
    public void A_plain_exception_is_reported_as_it_is()
    {
        var ex = Thrown(() => throw new InvalidOperationException("boom"));
        var (kind, message, stack) = DesktopCrashReports.Describe(ex);
        Assert.Equal("System.InvalidOperationException", kind);
        Assert.Equal("boom", message);
        Assert.Contains(nameof(A_plain_exception_is_reported_as_it_is), stack);
    }

    [Fact]
    public void An_unobserved_task_exception_names_the_exception_inside_it_with_its_stack()
    {
        // As TaskScheduler.UnobservedTaskException hands it over: an AggregateException with no stack of its own.
        var inner = Thrown(ThrowArgument);
        var unobserved = new AggregateException("A Task's exception(s) were not observed", inner);
        var (kind, message, stack) = DesktopCrashReports.Describe(unobserved);
        Assert.Equal("System.ArgumentException", kind);
        Assert.Equal(new ArgumentException().Message, message);
        Assert.Contains(nameof(ThrowArgument), stack);
    }

    [Fact]
    public async Task An_unobserved_task_report_skips_stackless_faults_and_wrappers()
    {
        var first = Task.FromException(new InvalidOperationException("stackless"));
        var second = Task.Run(ThrowArgument);
        var both = Task.WhenAll(first, second);
        await Task.WhenAny(both); // Wait for completion without rethrowing the first fault.
        Assert.Null(first.Exception!.InnerException!.StackTrace);

        var aggregate = new AggregateException(new InvalidOperationException("wrapper", both.Exception));
        var (kind, _, stack) = DesktopCrashReports.Describe(aggregate);

        Assert.Equal("System.ArgumentException", kind);
        Assert.Contains(nameof(ThrowArgument), stack);
    }

    [Fact]
    public async Task A_nested_aggregate_supplies_the_stack_when_its_leaf_has_no_frames()
    {
        var stackless = Task.FromException(new InvalidOperationException("stackless"));
        var task = Task.Run(() => WaitForFault(stackless));
        await Task.WhenAny(task);

        var (kind, _, stack) = DesktopCrashReports.Describe(task.Exception!);

        Assert.Equal("System.AggregateException", kind);
        Assert.Contains(nameof(WaitForFault), stack);
    }

    [Fact]
    public void A_stackless_non_aggregate_wrapper_uses_the_inner_stack()
    {
        var wrapper = new InvalidOperationException("wrapper", Thrown(ThrowArgument));

        var (kind, _, stack) = DesktopCrashReports.Describe(wrapper);

        Assert.Equal("System.ArgumentException", kind);
        Assert.Contains(nameof(ThrowArgument), stack);
    }

    [Fact]
    public void An_aggregate_with_no_frames_reports_an_empty_stack()
    {
        var aggregate = new AggregateException(new InvalidOperationException("first"), new ArgumentException("second"));

        var (kind, message, stack) = DesktopCrashReports.Describe(aggregate);

        Assert.Equal("System.InvalidOperationException", kind);
        Assert.Equal("first", message);
        Assert.Empty(stack);
    }

    private static void WaitForFault(Task task) => task.Wait();

    [Fact]
    public async Task A_faulted_task_nested_in_another_names_the_innermost_exception()
    {
        var task = Task.Run(() => Task.Run(ThrowArgument));
        var ex = await Record.ExceptionAsync(() => Task.WhenAll(task));
        var nested = new AggregateException(new AggregateException(ex!));
        Assert.Equal("System.ArgumentException", DesktopCrashReports.Describe(nested).Kind);
    }
}
