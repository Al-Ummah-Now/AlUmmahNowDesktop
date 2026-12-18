using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

public sealed class ViewerMediaStartupTests
{
    [Fact]
    public void Viewer_launch_defers_native_playback_objects()
    {
        var options = WindowsSource.Configurations[1];
        var files = WindowsSource.Read(WindowsSource.Viewer, options).ToArray();
        var app = files.Single(file => WindowsSource.NormalizedPath(file).EndsWith("/Program.cs"));
        var launch = app.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "LaunchAsync");
        Assert.DoesNotContain(launch.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Expression.ToString() == "player" && access.Name.Identifier.ValueText == "Player");

        var adapter = files.Single(file => WindowsSource.NormalizedPath(file).EndsWith("/WindowsMediaPlayer.cs"));
        var constructor = adapter.GetRoot().DescendantNodes().OfType<ConstructorDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "WindowsMediaPlayer");
        Assert.DoesNotContain(constructor.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(),
            creation => creation.Type.ToString() is "MediaPlayer" or "MediaPlayerElement");
        Assert.Contains(constructor.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(),
            creation => creation.Type.ToString() == "Lazy<MediaPlayer>");
    }
}
