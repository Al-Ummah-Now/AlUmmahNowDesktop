using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using Xunit;
using Xunit.Abstractions;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The OBS export into real folders as people have them. The Windows ones run on CI's Windows runner
/// (.github/workflows/obs-live.yml), which also gives the drives: AUN_EXFAT and AUN_SHARE are folders on them.
/// </summary>
public sealed class ObsFolderTests(ITestOutputHelper output) : IDisposable
{
    private readonly List<string> _made = [];
    private static readonly string Id = Guid.NewGuid().ToString("N")[..8];
    private static readonly StudioLiveIngest Ingest = new()
    {
        Protocol = StudioLiveProtocol.Rtmp, Url = "rtmps://live.example.net/app", StreamKey = "folder_test_key",
    };

    private string Make(string path)
    {
        Directory.CreateDirectory(path);
        _made.Add(path);
        return path;
    }

    private string Home(string name) => Make(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), $"aun-obs-{name}-{Id}-{_made.Count}"));

    private void Exports(string folder, bool isPrivate = true)
    {
        var made = ObsProfileExport.WriteProfile(folder, Ingest, "Noor Channel", "Evening");
        var (name, dir) = (made.ProfileName, made.DirectoryPath);
        output.WriteLine($"{name} in {dir}, private: {made.IsPrivate}");
        Assert.Equal(isPrivate, made.IsPrivate);
        Assert.Equal(Path.GetFullPath(folder), Path.GetDirectoryName(dir));
        Assert.Contains("folder_test_key", File.ReadAllText(Path.Combine(dir, "service.json")));
        Assert.Contains("Name=" + name, File.ReadAllText(Path.Combine(dir, "basic.ini")));
        ObsProfileExport.WriteServiceFile(Path.Combine(folder, "service.json"), Ingest);
        Assert.Contains("folder_test_key", File.ReadAllText(Path.Combine(folder, "service.json")));
        Directory.Delete(dir, true);
        File.Delete(Path.Combine(folder, "service.json"));
        Assert.Empty(Directory.GetFileSystemEntries(folder, ".*.tmp"));
    }

    [Fact]
    public void AFolderInTheHomeFolder() => Exports(Home("plain"));

    [Theory]
    [InlineData(Environment.SpecialFolder.MyDocuments)]
    [InlineData(Environment.SpecialFolder.DesktopDirectory)]
    [InlineData(Environment.SpecialFolder.ApplicationData)]
    public void APersonsOwnFolders(Environment.SpecialFolder folder)
    {
        if (Environment.GetFolderPath(folder) is not { Length: > 0 } path || !Directory.Exists(path)) return;
        Exports(Make(Path.Combine(path, "aun-obs-" + Id)));
    }

    [Fact]
    public void AJunctionOrLinkInThePath()
    {
        var real = Home("real");
        var link = Path.Combine(Home("links"), "Documents");
        if (OperatingSystem.IsWindows())
        {
            using var made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"") { UseShellExecute = false })!;
            made.WaitForExit();
            Assert.Equal(0, made.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, real);
        try
        {
            Exports(link);
            Exports(Directory.CreateDirectory(Path.Combine(link, "OBS")).FullName);
        }
        finally { Directory.Delete(link); }
    }

    [Theory]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1099")] // An account that was removed from this PC
    [InlineData("S-1-15-2-1")]                                     // Every app that comes from the Store
    [InlineData("S-1-5-32-545")]                                   // Everyone who signs in on this PC
    [InlineData("S-1-1-0")]
    public void AFolderWhereAnotherAccountMayWrite(string sid)
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Home("shared");
        Allow(folder, sid);
        Exports(folder);
        Exports(Directory.CreateDirectory(Path.Combine(folder, "inside")).FullName);
    }

    [SupportedOSPlatform("windows")]
    private static void Allow(string folder, string sid)
    {
        var info = new DirectoryInfo(folder);
        var rules = info.GetAccessControl();
        rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(rules);
    }

    [Theory]
    [InlineData("C:\\")]
    [InlineData("D:\\")]
    public void AFolderDirectlyUnderADrive(string drive)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(drive)) return;
        Exports(Make(Path.Combine(drive, "aun-obs-" + Id)));
    }

    /// <summary>The folder as OBS leaves it: made without any rules of its own, with and without a profile in it yet.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObsOwnFolder(bool profiles)
    {
        var data = Make(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "aun-obs-data-" + Id));
        var obs = Directory.CreateDirectory(Path.Combine(data, "obs-studio")).FullName;
        if (profiles) Directory.CreateDirectory(Path.Combine(obs, "basic", "profiles", "Untitled"));
        var found = ObsProfileExport.DetectObsProfilesDirectory(_ => null, data, data, isWindows: true)!;
        Assert.Equal(Path.Combine(obs, "basic", "profiles"), found);
        Exports(found);
    }

    /// <summary>A USB stick or an SD card (exFAT) and a folder of another computer, where files have no owner.</summary>
    [Theory]
    [InlineData("AUN_EXFAT")]
    [InlineData("AUN_SHARE")]
    public void ADriveWithoutPermissions(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } drive) return;
        Exports(Make(Path.Combine(drive, "aun-obs-" + Id)), variable != "AUN_EXFAT");
    }

    /// <summary>
    /// What the Live page gives for a stream, for scripts/try-obs.py: the exported profile where a real OBS looks for it,
    /// and the command its copy button copies. Nothing here says the key: this may be a real stream on QA.
    /// </summary>
    [Fact]
    public void WhatAPersonTakesToObsAndFfmpeg()
    {
        if (Environment.GetEnvironmentVariable("AUN_TRIAL_INGEST") is not { Length: > 0 } file) return;
        using var given = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        string Text(string name) => given.RootElement.GetProperty(name).GetString()!;
        var protocol = Text("url").StartsWith("rtmp", StringComparison.Ordinal) ? StudioLiveProtocol.Rtmp : StudioLiveProtocol.HttpsHls;
        var ingest = new StudioLiveIngest { Protocol = protocol, Url = Text("url"), StreamKey = Text("streamKey") };
        var folder = ObsProfileExport.DetectObsProfilesDirectory();
        Assert.NotNull(folder);
        var made = ObsProfileExport.WriteProfile(folder!, ingest, "Noor Channel", "Evening");
        File.WriteAllText(file + ".profile", made.ProfileName);
        File.WriteAllText(file + ".command", LiveFfmpeg.Command(Text("ffmpegExample"), OperatingSystem.IsWindows()));
    }

    public void Dispose()
    {
        foreach (var path in _made.Where(Directory.Exists)) Directory.Delete(path, true);
    }
}
