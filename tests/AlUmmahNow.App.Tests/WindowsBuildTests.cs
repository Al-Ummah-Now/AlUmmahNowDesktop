using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// The Windows apps' build settings that no Windows runner is needed to read: per-monitor DPI awareness (blurry text
/// at 125%/150% otherwise) and production packages for every release tag.
/// </summary>
public class WindowsBuildTests
{
    private static readonly string Root = FindRoot();

    [Theory]
    [InlineData("AlUmmahNow.Windows")]
    [InlineData("AlUmmahNow.Studio.Windows")]
    [InlineData("AlUmmahNow.Admin.Windows")]
    public void Every_Windows_app_is_per_monitor_dpi_aware(string project)
    {
        var dir = Path.Combine(Root, "src", project);
        var csproj = XDocument.Load(Path.Combine(dir, project + ".csproj"));
        var manifests = csproj.Descendants("ApplicationManifest").ToList();
        // Unconditional, so the unpackaged (zip, setup, MSI) and the MSIX builds both embed it
        Assert.Single(manifests);
        Assert.Null(manifests[0].Attribute("Condition"));
        Assert.Null(manifests[0].Parent!.Attribute("Condition"));
        // Beside the project for Al Ummah Now and Admin; another brand's is written from the same template (scripts/brands.mjs)
        var brand = project switch { "AlUmmahNow.Windows" => "$(BrandViewerDir)", "AlUmmahNow.Studio.Windows" => "$(BrandStudioDir)", _ => "" };
        Assert.Equal(brand + "app.manifest", manifests[0].Value);

        var manifest = XDocument.Load(Path.Combine(dir, "app.manifest"));
        string Setting(string name) => manifest.Descendants().Single(e => e.Name.LocalName == name).Value.Trim();
        Assert.Equal("PerMonitorV2", Setting("dpiAwareness").Split(',')[0].Trim());
        Assert.Equal("true/pm", Setting("dpiAware"), ignoreCase: true);
        Assert.Contains(manifest.Descendants(), e => e.Name.LocalName == "supportedOS" && (string?)e.Attribute("Id") == "{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}");
    }

    [Fact]
    public void Every_release_tag_builds_production_packages()
    {
        var release = File.ReadAllText(Path.Combine(Root, ".github", "workflows", "release.yml"));
        // A preview tag is a public download as much as a full one; only dry runs stay on QA
        Assert.Contains("if [ \"$GITHUB_EVENT_NAME\" = push ]; then prod=true; else prod=false; fi", release);
        Assert.DoesNotContain("pre=true; prod=false", release);
        // The windows job checks the built exe and the MSIX
        Assert.Contains("./scripts/check-dpi-manifest.ps1 \"out/publish/${{ matrix.exe }}\"", release);
        Assert.Contains("./scripts/check-dpi-manifest.ps1 $msix.FullName", release);
    }

    [Fact]
    public void Full_releases_publish_at_once_as_latest_on_the_stable_channel()
    {
        var release = File.ReadAllText(Path.Combine(Root, ".github", "workflows", "release.yml"));
        // The daily full release is no draft waiting for a person
        Assert.Contains("then mode=--prerelease; else mode=--latest; fi", release);
        Assert.DoesNotContain("mode=--draft", release);
        Assert.Contains("CHANNEL: ${{ needs.verify.outputs.prerelease == 'true' && 'beta' || 'stable' }}", release);
        var daily = File.ReadAllText(Path.Combine(Root, ".github", "workflows", "daily-release.yml"));
        Assert.StartsWith("name: Daily release\n", daily.Replace("\r\n", "\n"));
        Assert.Contains("scripts/next-release-tag.sh", daily);
        Assert.False(File.Exists(Path.Combine(Root, ".github", "workflows", "daily-preview.yml")));
    }

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        return root!.FullName;
    }
}
