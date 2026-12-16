using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

public sealed class ContentDialogSourceTests
{
    // Bind the WinUI API identifiers without loading Windows assemblies on the test runner.
    private const string DialogApi = """
        namespace Microsoft.UI.Xaml
        {
            public class XamlRoot { }
            public class FrameworkElement { public XamlRoot XamlRoot { get; set; } }
        }
        namespace Microsoft.UI.Xaml.Controls
        {
            public class ContentDialog : FrameworkElement
            {
                public System.Threading.Tasks.Task ShowAsync() => null;
            }
        }
        """;

    [Theory]
    [InlineData(WindowsSource.Studio)]
    [InlineData(WindowsSource.Admin)]
    [InlineData(WindowsSource.Viewer)]
    [InlineData(WindowsSource.Shared)]
    public void Native_content_dialogs_use_the_shared_availability_guard(string project)
    {
        var offenders = WindowsSource.Configurations.SelectMany(options =>
        {
            var trees = WindowsSource.Read(project, options).ToArray();
            var dependencies = project == WindowsSource.Shared ? [] : WindowsSource.Read(WindowsSource.Shared, options);
            var compilation = Build(trees.Concat(dependencies), options);
            return trees.Where(tree => tree.FilePath.Replace(Path.DirectorySeparatorChar, '/') != "src/Shared/WinUI/DialogAvailability.cs")
                .SelectMany(tree => FindDirectCalls(compilation.GetSemanticModel(tree))
                    .Select(node => $"{tree.FilePath}:{WindowsSource.Line(node)}"));
        }).Distinct().ToList();

        Assert.True(offenders.Count == 0, "Use DialogAvailability for native content dialogs: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("var dialog = new ContentDialog { XamlRoot = root };", 1)]
    [InlineData("var dialog = new ContentDialog(); dialog.XamlRoot = root; await dialog.ShowAsync();", 2)]
    [InlineData("await new ContentDialog { XamlRoot = root }.ShowAsync();", 2)]
    [InlineData("ContentDialog dialog = new(); await dialog.ShowAsync();", 1)]
    [InlineData("var dialog = new ContentDialog(); await dialog?.ShowAsync();", 1)]
    [InlineData("var panel = new FrameworkElement { XamlRoot = root }; await new OtherDialog().ShowAsync();", 0)]
    public void Guard_checks_the_native_receiver(string statement, int expected)
    {
        var options = WindowsSource.Configurations[0];
        var tree = WindowsSource.Parse("""
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;
            class OtherDialog { public System.Threading.Tasks.Task ShowAsync() => null; }
            class Example
            {
                async System.Threading.Tasks.Task Show(XamlRoot root)
                {
            """ + "\n" + statement + "\n} }", options);
        Assert.Equal(expected, FindDirectCalls(Build([tree], options).GetSemanticModel(tree)).Count());
    }

    private static CSharpCompilation Build(IEnumerable<SyntaxTree> trees, CSharpParseOptions options) =>
        CSharpCompilation.Create("DialogSourceCheck", trees.Append(WindowsSource.Parse(DialogApi, options)),
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static IEnumerable<SyntaxNode> FindDirectCalls(SemanticModel model) =>
        model.SyntaxTree.GetRoot().DescendantNodes().Where(node => node switch
        {
            AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "XamlRoot" } member } =>
                IsContentDialog(model.GetTypeInfo(member.Expression).Type),
            AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "XamlRoot" },
                Parent: InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax creation } } =>
                IsContentDialog(model.GetTypeInfo(creation).Type),
            AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "XamlRoot" } } assignment =>
                IsContentDialog(model.GetEnclosingSymbol(assignment.SpanStart)?.ContainingType),
            InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "ShowAsync" } } call =>
                model.GetSymbolInfo(call).Symbol is IMethodSymbol method && IsContentDialog(method.ContainingType)
                && method.ContainingType.ToDisplayString() == "Microsoft.UI.Xaml.Controls.ContentDialog",
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ShowAsync" } member } =>
                IsContentDialog(model.GetTypeInfo(member.Expression).Type),
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax { Name.Identifier.ValueText: "ShowAsync" },
                Parent: ConditionalAccessExpressionSyntax access } =>
                IsContentDialog(model.GetTypeInfo(access.Expression).Type),
            _ => false,
        });

    private static bool IsContentDialog(ITypeSymbol? type)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.ToDisplayString() == "Microsoft.UI.Xaml.Controls.ContentDialog") return true;
        return false;
    }
}
