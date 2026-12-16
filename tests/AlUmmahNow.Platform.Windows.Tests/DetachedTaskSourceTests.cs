using System.Text.RegularExpressions;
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

            var source = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(source, @"\b_\s*=(?![=>])[^;{}]*?(?:\b\w*Async|\bTask\s*\.\s*Run)\s*\("))
            {
                var line = source[..match.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{relative}:{line}");
            }
        }

        Assert.True(offenders.Count == 0, "Observe detached tasks explicitly: " + string.Join(", ", offenders));
    }
}
