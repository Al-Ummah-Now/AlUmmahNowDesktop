using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AlUmmahNow.Platform.Windows.Tests;

internal static class WindowsSource
{
    public const string Viewer = "AlUmmahNow.Windows";
    public const string Studio = "AlUmmahNow.Studio.Windows";
    public const string Admin = "AlUmmahNow.Admin.Windows";
    public const string Shared = "Shared/WinUI";

    public static readonly string[] Projects = [Viewer, Studio, Admin, Shared];

    public static readonly CSharpParseOptions[] Configurations =
    [
        new(LanguageVersion.Latest, preprocessorSymbols: ["AUN_RELEASE"]),
        new(LanguageVersion.Latest, preprocessorSymbols: ["DEMO_HOOKS", "UPDATE_TEST"]),
    ];

    public static IEnumerable<SyntaxTree> Read(string project, CSharpParseOptions options)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root.FullName, "src")))
            root = root.Parent ?? throw new DirectoryNotFoundException("Repository source directory not found.");

        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", project), "*.cs", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root.FullName, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            yield return Parse(File.ReadAllText(file), options, relative);
        }
    }

    public static SyntaxTree Parse(string source, CSharpParseOptions options, string path = "")
    {
        var tree = CSharpSyntaxTree.ParseText(source, options, path);
        Assert.Empty(tree.GetDiagnostics());
        return tree;
    }

    public static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
