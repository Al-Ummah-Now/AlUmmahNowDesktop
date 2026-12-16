using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

public sealed class DetachedTaskSourceTests
{
    [Theory]
    [InlineData(WindowsSource.Studio)]
    [InlineData(WindowsSource.Admin)]
    [InlineData(WindowsSource.Viewer)]
    [InlineData(WindowsSource.Shared)]
    public void Windows_ui_observes_detached_async_calls(string project)
    {
        var offenders = WindowsSource.Configurations.SelectMany(options => WindowsSource.Read(project, options))
            .SelectMany(tree => DetachedTasks(tree, allowViewerLaunch: project == WindowsSource.Viewer && Path.GetFileName(tree.FilePath) == "Program.cs")
                .Select(node => $"{tree.FilePath}:{WindowsSource.Line(node)}"))
            .Distinct().ToList();

        Assert.True(offenders.Count == 0, "Observe detached tasks explicitly: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("button.Click += async (_, _) => await LoadAsync();", true)]
    [InlineData("button.Click += async delegate { await LoadAsync(); };", true)]
    [InlineData("_ = service.LoadAsync<Dictionary<string, int>>();", true)]
    [InlineData("_ = new ContentDialog { XamlRoot = root }.ShowAsync();", true)]
    [InlineData("_ = Task.Run(() => LoadAsync());", true)]
    [InlineData("_ = global::System.Threading.Tasks.Task.Run(() => Work());", true)]
    [InlineData("_ = operation.AsTask();", true)]
    [InlineData("_ = LoadAsync().ConfigureAwait(false);", true)]
    [InlineData("_ = service.LoadAsync()!.ConfigureAwait(false)!;", true)]
    [InlineData("_ = service.LoadAsync()!;", true)]
    [InlineData("async void NamedHandler(object sender, EventArgs args) => await LoadAsync();", true)]
    [InlineData("_ = await LoadAsync()!.ConfigureAwait(false);", false)]
    [InlineData("_ = await LoadAsync();", false)]
    [InlineData("_ = (await LoadAsync());", false)]
    [InlineData("button.Click += (_, _) => Ui.Observe(LoadAsync(), \"load\");", false)]
    [InlineData("// _ = LoadAsync();", false)]
    public void Guard_recognizes_detached_work(string statement, bool isDetached)
    {
        var tree = WindowsSource.Parse("async Task Example() {\n" + statement + "\n}", WindowsSource.Configurations[0]);
        Assert.Equal(isDetached, DetachedTasks(tree).Any(node => WindowsSource.Line(node) == 2));
    }

    [Fact]
    public void Only_the_viewer_framework_launch_override_is_exempt()
    {
        const string source = """
            class App
            {
                protected override async void OnLaunched(LaunchActivatedEventArgs args) => await LaunchAsync();
            }
            """;
        var tree = WindowsSource.Parse(source, WindowsSource.Configurations[0]);
        Assert.Empty(DetachedTasks(tree, allowViewerLaunch: true));
        Assert.Single(DetachedTasks(tree));
    }

    private static IEnumerable<SyntaxNode> DetachedTasks(SyntaxTree tree, bool allowViewerLaunch = false) =>
        tree.GetRoot().DescendantNodes().Where(node => node switch
        {
            AssignmentExpressionSyntax assignment => IsDetached(assignment),
            MethodDeclarationSyntax method => IsAsyncVoid(method.Modifiers, method.ReturnType)
                && !(allowViewerLaunch && IsViewerLaunchOverride(method)),
            LocalFunctionStatementSyntax method => IsAsyncVoid(method.Modifiers, method.ReturnType),
            _ => false,
        });

    private static bool IsAsyncVoid(SyntaxTokenList modifiers, TypeSyntax returnType) =>
        modifiers.Any(SyntaxKind.AsyncKeyword) && returnType is PredefinedTypeSyntax type && type.Keyword.IsKind(SyntaxKind.VoidKeyword);

    private static bool IsViewerLaunchOverride(MethodDeclarationSyntax method) =>
        method.Identifier.ValueText == "OnLaunched" && method.Modifiers.Any(SyntaxKind.OverrideKeyword)
        && method.ParameterList.Parameters is [{ Type: IdentifierNameSyntax { Identifier.ValueText: "LaunchActivatedEventArgs" } }];

    private static bool IsDetached(AssignmentExpressionSyntax assignment)
    {
        if (assignment.IsKind(SyntaxKind.AddAssignmentExpression))
            return Unwrap(assignment.Right) is AnonymousFunctionExpressionSyntax handler && !handler.AsyncKeyword.IsKind(SyntaxKind.None);

        return assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
            && assignment.Left is IdentifierNameSyntax { Identifier.ValueText: "_" }
            && IsAsyncCall(assignment.Right);
    }

    private static bool IsAsyncCall(ExpressionSyntax expression) => Unwrap(expression) switch
    {
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Run" } run } =>
            string.Concat(run.Expression.DescendantTokens().Select(token => token.ValueText)) is "Task" or "System.Threading.Tasks.Task" or "global::System.Threading.Tasks.Task",
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } => IsAsyncName(member.Name),
        InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax member } => IsAsyncName(member.Name),
        InvocationExpressionSyntax { Expression: SimpleNameSyntax name } => IsAsyncName(name),
        ConditionalAccessExpressionSyntax access => IsAsyncCall(access.WhenNotNull),
        ConditionalExpressionSyntax conditional => IsAsyncCall(conditional.WhenTrue) || IsAsyncCall(conditional.WhenFalse),
        BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression) => IsAsyncCall(coalesce.Left) || IsAsyncCall(coalesce.Right),
        _ => false,
    };

    private static bool IsAsyncName(SimpleNameSyntax name) => name.Identifier.ValueText is "AsTask" or "ConfigureAwait" || name.Identifier.ValueText.EndsWith("Async", StringComparison.Ordinal);

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        return expression switch
        {
            ParenthesizedExpressionSyntax parentheses => Unwrap(parentheses.Expression),
            PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression) => Unwrap(suppressed.Operand),
            _ => expression,
        };
    }
}
