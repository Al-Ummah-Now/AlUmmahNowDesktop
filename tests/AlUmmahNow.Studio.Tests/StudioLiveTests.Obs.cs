using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Live;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed partial class StudioLiveTests
{
    private async Task<StudioLiveViewModel> StreamPage(string protocol)
    {
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """{"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Evening","status":"scheduled","kind":"live"}]}}""");
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """{"success":true,"result":{"ingest":{"protocol":"PROTOCOL","url":"https://edge.example.net/ingest/s1","streamKey":"page_secret_key","ffmpegExample":"ffmpeg -re -i INPUT \\\n  -c:v libx264 \\\n  https://edge.example.net/page_secret_key/index.m3u8"}}}""".Replace("PROTOCOL", protocol));
        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.Ingest != null);
        return vm;
    }

    /// <summary>These folders were refused before: others may write to them, or a link leads to them.</summary>
    [Fact]
    public void AnExportWorksInAnyFolderThePersonCanWriteTo()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var shared = Directory.CreateDirectory(Path.Combine(temp, "shared")).FullName;
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(shared, (UnixFileMode)0b111_111_111);
            var folders = new List<string> { shared, Path.Combine(shared, "inside", "deeper") };
            if (!OperatingSystem.IsWindows())
            {
                var link = Path.Combine(temp, "link");
                Directory.CreateSymbolicLink(link, shared);
                folders.Add(link);
            }

            foreach (var folder in folders)
            {
                var made = ObsProfileExport.WriteProfile(folder, HttpsIngest, "Noor", "Evening");
                Assert.True(made.IsPrivate);
                Assert.False(File.Exists(Path.Combine(made.DirectoryPath, "service.json"))); // OBS would offer "Start Streaming" with it
                Assert.False(File.Exists(Path.Combine(made.DirectoryPath, "streamEncoder.json")));
                if (OperatingSystem.IsWindows()) continue;
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(made.DirectoryPath, "basic.ini")));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(made.DirectoryPath));
            }
        }
        finally { Directory.Delete(temp, true); }
    }

    private static readonly AlUmmahNow.CoreBridge.Studio.StudioLiveIngest HttpsIngest = new()
    {
        Protocol = AlUmmahNow.CoreBridge.Studio.StudioLiveProtocol.HttpsHls,
        Url = "https://edge.example.net/ingest/s1",
        StreamKey = "https_secret_key",
    };

    [Fact]
    public async Task ARefusedExportNamesTheFolderAndAnotherOneCanBeChosen()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var vm = await StreamPage("https-hls");
            var blocked = Path.Combine(temp, "a-file");
            File.WriteAllText(blocked, "mine");
            vm.DetectObsProfilesDir = () => Path.Combine(blocked, "profiles");
            await vm.ExportToObsAsync();
            Assert.Equal(("studio.live.obs.failedFolder", true), Said(vm, LiveSpot.ObsExport));
            Assert.Contains(blocked, vm.MessageText(new Localizer("en"), LiveSpot.ObsExport));
            Assert.Contains(Localizer.IsolateLtr(blocked), vm.MessageText(new Localizer("ar"), LiveSpot.ObsExport));
            Assert.True(vm.CanChooseAnotherFolder);
            Assert.Equal("mine", File.ReadAllText(blocked));

            var other = Path.Combine(temp, "other");
            vm.PickObsFolder = () => Task.FromResult<string?>(other);
            await vm.ExportToObsAsync(elsewhere: true);
            Assert.False(vm.CanChooseAnotherFolder);
            var said = vm.Message(LiveSpot.ObsExport)!;
            Assert.Equal(["studio.live.obs.stepImport", "studio.live.obs.stepGoLive", "studio.live.obs.stepRecord"], said.Then.Select(m => m.Key));
            var text = vm.MessageText(new Localizer("en"), LiveSpot.ObsExport)!;
            Assert.Contains("Start Recording", text);
            Assert.DoesNotContain("page_secret_key", text);
            Assert.Single(Directory.GetDirectories(other));
        }
        finally { Directory.Delete(temp, true); }
    }

    [Theory]
    [InlineData("https-hls", false)]
    [InlineData("rtmp", true)]
    [InlineData("srt", true)]
    public async Task TheServiceFileIsOnlyForAServerObsCanReach(string protocol, bool offered)
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var vm = await StreamPage(protocol);
            var picked = 0;
            var path = Path.Combine(temp, "service.json");
            vm.PickObsServiceSavePath = _ => { picked++; return Task.FromResult<string?>(path); };
            await vm.SaveObsServiceFileAsync();
            Assert.Equal(offered, vm.TakesServerAndKey);
            Assert.Equal(offered ? 1 : 0, picked);
            Assert.Equal(offered, File.Exists(path));
        }
        finally { Directory.Delete(temp, true); }
    }

    /// <summary>The Windows picker makes an empty file for a new name before the app writes; it must not stay behind.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePickersEmptyFileBecomesTheWholeFileOrGoesAway(bool refused)
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var vm = await StreamPage("rtmp");
            var path = Path.Combine(temp, "service.json");
            vm.Confirm = (_, _) => throw new InvalidOperationException("The picker has asked already");
            vm.PickObsServiceSavePath = async _ =>
            {
                var picked = await SavePick.RunAsync(() => { File.Create(path).Dispose(); return Task.FromResult<string?>(path); });
                if (refused) Lock(temp);
                return picked;
            };
            await vm.SaveObsServiceFileAsync();
            Unlock(temp);
            Assert.Equal((refused ? "studio.live.obs.failedFolder" : "studio.live.obs.savedService", refused), Said(vm, LiveSpot.ObsService));
            if (refused) Assert.Empty(Directory.GetFileSystemEntries(temp));
            else Assert.Contains("page_secret_key", File.ReadAllText(path));
        }
        finally { Unlock(temp); Directory.Delete(temp, true); }
    }

    [Fact]
    public async Task ARefusedWriteLeavesTheFileThatWasThere()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var vm = await StreamPage("rtmp");
            var path = Path.Combine(temp, "service.json");
            File.WriteAllText(path, "mine");
            vm.PickObsServiceSavePath = async _ =>
            {
                var picked = await SavePick.RunAsync(() => Task.FromResult<string?>(path));
                Lock(temp);
                return picked;
            };
            await vm.SaveObsServiceFileAsync();
            Unlock(temp);
            Assert.Equal(("studio.live.obs.failedFolder", true), Said(vm, LiveSpot.ObsService));
            Assert.Equal("mine", File.ReadAllText(path));
            Assert.Single(Directory.GetFileSystemEntries(temp));
        }
        finally { Unlock(temp); Directory.Delete(temp, true); }
    }

    [Fact]
    public async Task APlaceWithoutAPathIsSaidBesideEachObsButton()
    {
        var vm = await StreamPage("rtmp");
        vm.PickObsServiceSavePath = _ => throw new IOException();
        await vm.SaveObsServiceFileAsync();
        Assert.Equal(("studio.insights.noFolder", true), Said(vm, LiveSpot.ObsService));
        vm.PickObsFolder = () => throw new IOException();
        await vm.ExportToObsAsync(elsewhere: true);
        Assert.Equal(("studio.insights.noFolder", true), Said(vm, LiveSpot.ObsExport));
        Assert.True(vm.CanChooseAnotherFolder);
    }

    [Fact]
    public async Task ACancelledPickAndAnOldEmptyFileAreLeftAlone()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            Assert.Null(await SavePick.RunAsync(() => Task.FromResult<string?>(null)));
            var old = Path.Combine(temp, "old.json");
            File.Create(old).Dispose();
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
            Assert.Equal(old, await SavePick.RunAsync(() => Task.FromResult<string?>(old)));
            Assert.True(File.Exists(old));
        }
        finally { Directory.Delete(temp, true); }
    }

    // Nothing can be written in the folder. On Windows this is a rule against new files, for the person themselves
    private static void Lock(string folder)
    {
        if (OperatingSystem.IsWindows()) Icacls(folder, "/deny", $"{Environment.UserName}:(OI)(CI)(WD,AD)");
        else File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    private static void Unlock(string folder)
    {
        if (OperatingSystem.IsWindows()) Icacls(folder, "/remove:d", Environment.UserName);
        else File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Icacls(params string[] args)
    {
        using var run = System.Diagnostics.Process.Start("icacls", args);
        run.WaitForExit();
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public async Task TheCopiedFfmpegCommandRunsWhereItIsPasted()
    {
        const string server = "ffmpeg -re -i INPUT \\\n  -c:v libx264 \\\n  -f hls https://edge.example.net/k/index.m3u8";
        Assert.Equal("ffmpeg -re -i \"video.mp4\" -c:v libx264 -f hls https://edge.example.net/k/index.m3u8", LiveFfmpeg.Command(server, windows: true));
        Assert.Equal(server.Replace("INPUT", "\"video.mp4\""), LiveFfmpeg.Command(server, windows: false));

        var vm = await StreamPage("https-hls");
        string? copied = null;
        vm.CopySecretToClipboard = text => { copied = text; return true; };
        Assert.True(vm.CopyFfmpegCommand());
        Assert.Contains("\"video.mp4\"", copied);
        Assert.Contains("page_secret_key", copied);
        Assert.DoesNotContain("page_secret_key", vm.DisplayedFfmpegCommand);
        Assert.Equal(OperatingSystem.IsWindows(), !copied!.Contains('\n'));
    }
}
