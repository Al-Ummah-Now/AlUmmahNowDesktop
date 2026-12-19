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
        // The player is made on first use, on the playback lane, never at launch or on the UI thread.
        var creators = adapter.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(method => method.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                .Any(creation => creation.Type.ToString() == "MediaPlayer"))
            .Select(method => method.Identifier.ValueText);
        Assert.Equal(new[] { "EnsurePlayer" }, creators);
    }

    [Fact]
    public void System_media_controls_are_only_touched_on_the_player_lane()
    {
        var options = WindowsSource.Configurations[1];
        var files = WindowsSource.Read(WindowsSource.Viewer, options).ToArray();
        var adapter = files.Single(file => WindowsSource.NormalizedPath(file).EndsWith("/WindowsMediaPlayer.cs"));
        var session = adapter.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(type => type.Identifier.ValueText == "SmtcSession");
        var calls = session.Members.OfType<MethodDeclarationSyntax>()
            .Where(method => method.Modifiers.Any(m => m.ValueText == "public"))
            .ToArray();
        Assert.Equal(new[] { "SetMetadata", "SetPlayback", "Clear" }, calls.Select(m => m.Identifier.ValueText));
        // Each public call only hands its work to the lane: the UI thread never touches the controls.
        Assert.All(calls, method =>
        {
            var statements = method.Body?.Statements.ToArray() ?? Array.Empty<StatementSyntax>();
            var body = method.ExpressionBody?.Expression
                ?? Assert.IsType<ExpressionStatementSyntax>(Assert.Single(statements)).Expression;
            var call = Assert.IsType<InvocationExpressionSyntax>(body);
            Assert.Equal("_player.OnLane", call.Expression.ToString());
        });
    }
}
