using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

public sealed class DetachedTaskSourceTests
{
    [Theory]
    [InlineData("AlUmmahNow.Studio.Windows")]
    [InlineData("AlUmmahNow.Admin.Windows")]
    [InlineData("Shared/WinUI")]
    public void Windows_ui_observes_detached_async_calls(string project)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root.FullName, "src")))
            root = root.Parent ?? throw new DirectoryNotFoundException("Repository source directory not found.");

        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", project), "*.cs", SearchOption.AllDirectories);
        var offenders = new List<string>();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root.FullName, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;

            offenders.AddRange(DetachedTaskLines(File.ReadAllText(file)).Select(line => $"{relative}:{line}"));
        }

        Assert.True(offenders.Count == 0, "Observe detached tasks explicitly: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("button.Click += async (_, _) => await LoadAsync();", true)]
    [InlineData("button.Click += async delegate { await LoadAsync(); };", true)]
    [InlineData("_ = service.LoadAsync<Dictionary<string, int>>();", true)]
    [InlineData("_ = new ContentDialog { XamlRoot = root }.ShowAsync();", true)]
    [InlineData("_ = Task.Run(() => LoadAsync());", true)]
    [InlineData("_ = await LoadAsync();", false)]
    [InlineData("_ = (await LoadAsync());", false)]
    [InlineData("button.Click += (_, _) => Ui.Observe(LoadAsync(), \"load\");", false)]
    [InlineData("// _ = LoadAsync();", false)]
    public void Guard_recognizes_detached_work(string statement, bool isDetached)
    {
        Assert.Equal(isDetached, DetachedTaskLines("async Task Example() {\n" + statement + "\n}").Contains(2));
    }

    private static IEnumerable<int> DetachedTaskLines(string source)
    {
        var configurations = new[] { new[] { "AUN_RELEASE" }, new[] { "DEMO_HOOKS", "UPDATE_TEST" } };
        return configurations.SelectMany(symbols =>
        {
            var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(preprocessorSymbols: symbols));
            return tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                .Where(IsDetached)
                .Select(node => tree.GetLineSpan(node.Span).StartLinePosition.Line + 1);
        }).Distinct();
    }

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
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Task" }, Name.Identifier.ValueText: "Run" } } => true,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } => IsAsyncName(member.Name),
        InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax member } => IsAsyncName(member.Name),
        InvocationExpressionSyntax { Expression: SimpleNameSyntax name } => IsAsyncName(name),
        ConditionalAccessExpressionSyntax access => IsAsyncCall(access.WhenNotNull),
        ConditionalExpressionSyntax conditional => IsAsyncCall(conditional.WhenTrue) || IsAsyncCall(conditional.WhenFalse),
        BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression) => IsAsyncCall(coalesce.Left) || IsAsyncCall(coalesce.Right),
        _ => false,
    };

    private static bool IsAsyncName(SimpleNameSyntax name) => name.Identifier.ValueText.EndsWith("Async", StringComparison.Ordinal);

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parentheses) expression = parentheses.Expression;
        return expression;
    }
}
