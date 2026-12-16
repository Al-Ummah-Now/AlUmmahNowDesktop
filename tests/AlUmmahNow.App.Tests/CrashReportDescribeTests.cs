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
    public async Task A_faulted_task_nested_in_another_names_the_innermost_exception()
    {
        var task = Task.Run(() => Task.Run(ThrowArgument));
        var ex = await Record.ExceptionAsync(() => Task.WhenAll(task));
        var nested = new AggregateException(new AggregateException(ex!));
        Assert.Equal("System.ArgumentException", DesktopCrashReports.Describe(nested).Kind);
    }
}
