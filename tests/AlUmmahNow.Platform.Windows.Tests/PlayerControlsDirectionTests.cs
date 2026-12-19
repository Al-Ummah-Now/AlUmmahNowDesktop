using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

/// <summary>Media controls stay left to right in Arabic, as on the website and Android (Material: media progress does not mirror).</summary>
public sealed class PlayerControlsDirectionTests
{
    [Theory]
    [InlineData("controls")]
    [InlineData("transport")]
    [InlineData("slider")]
    [InlineData("time")]
    public void The_player_row_and_its_parts_run_left_to_right(string name)
    {
        var options = WindowsSource.Configurations[1];
        var files = WindowsSource.Read(WindowsSource.Viewer, options).ToArray();
        var shell = files.Single(file => WindowsSource.NormalizedPath(file).EndsWith("/Shell.cs"));
        var watch = shell.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "BuildWatch");
        var made = watch.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Single(variable => variable.Identifier.ValueText == name);
        var creation = Assert.IsAssignableFrom<BaseObjectCreationExpressionSyntax>(made.Initializer?.Value);
        Assert.Contains(creation.Initializer!.Expressions.OfType<AssignmentExpressionSyntax>(),
            set => set.Left.ToString() == "FlowDirection" && set.Right.ToString() == "FlowDirection.LeftToRight");
    }

    [Fact]
    public void The_clock_takes_its_reading_order_from_its_direction_not_its_digits()
    {
        var options = WindowsSource.Configurations[1];
        var files = WindowsSource.Read(WindowsSource.Viewer, options).ToArray();
        var shell = files.Single(file => WindowsSource.NormalizedPath(file).EndsWith("/Shell.cs"));
        var time = shell.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "BuildWatch")
            .DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(variable => variable.Identifier.ValueText == "time");
        var creation = Assert.IsAssignableFrom<BaseObjectCreationExpressionSyntax>(time.Initializer?.Value);
        // Arabic-Indic digits made the detected order right to left: «٠:٤٠ / ٠:١٥», the duration first.
        Assert.Contains(creation.Initializer!.Expressions.OfType<AssignmentExpressionSyntax>(),
            set => set.Left.ToString() == "TextReadingOrder" && set.Right.ToString() == "TextReadingOrder.UseFlowDirection");
    }
}
