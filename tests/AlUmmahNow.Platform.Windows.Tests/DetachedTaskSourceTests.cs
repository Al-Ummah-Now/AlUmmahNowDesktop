using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

public sealed class DetachedTaskSourceTests
{
    private const string ViewerProgram = "src/AlUmmahNow.Windows/Program.cs";

    // Bind dispatcher callbacks without requiring WinUI at test runtime.
    private const string DispatcherApi = """
        namespace Microsoft.UI.Dispatching
        {
            public delegate void DispatcherQueueHandler();
            public enum DispatcherQueuePriority { Low, Normal, High }
            public class DispatcherQueue
            {
                public bool TryEnqueue(DispatcherQueueHandler callback) => true;
                public bool TryEnqueue(DispatcherQueuePriority priority, DispatcherQueueHandler callback) => true;
            }
        }
        namespace Microsoft.UI.Xaml
        {
            public class Window
            {
                public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; }
            }
        }
        """;

    [Theory]
    [InlineData(WindowsSource.Studio)]
    [InlineData(WindowsSource.Admin)]
    [InlineData(WindowsSource.Viewer)]
    [InlineData(WindowsSource.Shared)]
    public void Windows_ui_observes_detached_async_calls(string project)
    {
        var offenders = WindowsSource.Configurations.SelectMany(options =>
        {
            var trees = WindowsSource.Read(project, options).ToArray();
            var dependencies = project == WindowsSource.Shared ? [] : WindowsSource.Read(WindowsSource.Shared, options);
            var compilation = WindowsSource.Build(trees.Concat(dependencies), options, DispatcherApi);
            return trees.SelectMany(tree => DetachedTasks(compilation.GetSemanticModel(tree))
                .Select(node => $"{tree.FilePath}:{WindowsSource.Line(node)}"));
        }).Distinct().ToList();

        Assert.True(offenders.Count == 0, "Observe detached tasks explicitly: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("button.Click += async (_, _) => await LoadAsync();", true)]
    [InlineData("button.Click += async delegate { await LoadAsync(); };", true)]
    [InlineData("unknown.Click += async (_, _) => await LoadAsync();", true)]
    [InlineData("taskEvent += async () => await LoadAsync();", false)]
    [InlineData("Selector(async i => { await LoadAsync(); });", true)]
    [InlineData("dispatcher.TryEnqueue(async () => await LoadAsync());", true)]
    [InlineData("dispatcher.TryEnqueue(DispatcherQueuePriority.Low, async () => await LoadAsync());", true)]
    [InlineData("Action click = async () => await LoadAsync();", true)]
    [InlineData("Action click; click = async delegate { await LoadAsync(); };", true)]
    [InlineData("Func<Task> run = async () => await LoadAsync();", false)]
    [InlineData("Run(async () => await LoadAsync());", false)]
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
        const string fixture = """
            using Microsoft.UI.Dispatching;
            class Example
            {
                event EventHandler Click;
                event Func<Task> taskEvent;
                static Task LoadAsync() => Task.CompletedTask;
                static void Selector(Action<int> change) { }
                static void Run(Func<Task> action) { }
                async Task Run()
                {
                    var button = this;
                    var dispatcher = new DispatcherQueue();
            """;
        var options = WindowsSource.Configurations[0];
        var tree = WindowsSource.Parse(fixture + "\n" + statement + "\n} }", options);
        Assert.Equal(isDetached, DetachedTasks(WindowsSource.Build([tree], options, DispatcherApi).GetSemanticModel(tree)).Any());
    }

    [Theory]
    [InlineData(ViewerProgram, false)]
    [InlineData("src/another/Program.cs", true)]
    [InlineData("src/AlUmmahNow.Windows/Another.cs", true)]
    public void Only_the_viewer_framework_launch_override_is_exempt(string path, bool isDetached)
    {
        const string source = """
            class App
            {
                protected override async void OnLaunched(LaunchActivatedEventArgs args) => await LaunchAsync();
            }
            """;
        var options = WindowsSource.Configurations[0];
        var tree = WindowsSource.Parse(source, options, path);
        Assert.Equal(isDetached, DetachedTasks(WindowsSource.Build([tree], options, DispatcherApi).GetSemanticModel(tree)).Any());
    }

    private static IEnumerable<SyntaxNode> DetachedTasks(SemanticModel model) =>
        model.SyntaxTree.GetRoot().DescendantNodes().Where(node => node switch
        {
            AnonymousFunctionExpressionSyntax handler when handler.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword) =>
                RunsAsAsyncVoid(model, handler),
            AssignmentExpressionSyntax assignment => IsDetached(assignment),
            MethodDeclarationSyntax method => IsAsyncVoid(method.Modifiers, method.ReturnType)
                && !(WindowsSource.NormalizedPath(model.SyntaxTree) == ViewerProgram && IsViewerLaunchOverride(method)),
            LocalFunctionStatementSyntax method => IsAsyncVoid(method.Modifiers, method.ReturnType),
            _ => false,
        });

    private static bool RunsAsAsyncVoid(SemanticModel model, AnonymousFunctionExpressionSyntax handler)
    {
        if (model.GetTypeInfo(handler).ConvertedType is INamedTypeSymbol { DelegateInvokeMethod: { } invoke })
            return invoke.ReturnsVoid;

        // The portable compilation only stubs part of WinUI. Keep guarding event subscriptions
        // when the event's declaration is on a WinUI type the compilation cannot bind.
        SyntaxNode expression = handler;
        while (expression.Parent is ParenthesizedExpressionSyntax parentheses) expression = parentheses;
        return expression.Parent is AssignmentExpressionSyntax subscription
            && subscription.IsKind(SyntaxKind.AddAssignmentExpression) && subscription.Right == expression;
    }

    private static bool IsAsyncVoid(SyntaxTokenList modifiers, TypeSyntax returnType) =>
        modifiers.Any(SyntaxKind.AsyncKeyword) && returnType is PredefinedTypeSyntax type && type.Keyword.IsKind(SyntaxKind.VoidKeyword);

    private static bool IsViewerLaunchOverride(MethodDeclarationSyntax method) =>
        method.Identifier.ValueText == "OnLaunched" && method.Modifiers.Any(SyntaxKind.OverrideKeyword)
        && method.ParameterList.Parameters is [{ Type: IdentifierNameSyntax { Identifier.ValueText: "LaunchActivatedEventArgs" } }];

    private static bool IsDetached(AssignmentExpressionSyntax assignment)
    {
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
