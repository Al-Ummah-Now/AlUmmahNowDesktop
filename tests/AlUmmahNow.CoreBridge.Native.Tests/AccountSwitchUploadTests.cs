using System.Net;
using System.Net.Sockets;
using System.Text;
using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Tests;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>Another account and back while the server has not answered yet, with the real upload engine.</summary>
public sealed class AccountSwitchUploadTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => TempFolder.Delete(_dir);

    [Fact]
    public Task The_uploads_of_an_account_are_there_after_another_one_and_back() => UiThread.RunAsync(async () =>
    {
        using var server = new SlowServer();
        var transport = new FakeTransport();
        transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        var accounts = new FakeAccounts { ActiveId = "u1" };
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.Saved.Add(new StudioAccount("u2", null, "B", null, null, false));
        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(accounts, api);
        await shell.InitializeAsync();
        var opened = new List<CoreUploadService>();
        using var vm = new UploadsViewModel(shell, api, account =>
        {
            opened.Add(Service(server.Url, account));
            return opened[^1];
        }, _dir);
        var file = Path.Combine(_dir, "talk.mp4");
        await File.WriteAllBytesAsync(file, new byte[200_000]);
        var id = opened.Single().Enqueue(new UploadSpec { FilePath = file, Title = "Talk", ChannelId = "c1", Visibility = "private" });
        await server.Asked.WaitAsync(TimeSpan.FromSeconds(20));

        await shell.SwitchAccountAsync("u2");
        await shell.SwitchAccountAsync("u1");

        Assert.Equal(new[] { "u1", "u2", "u1" }, opened.Select(s => s.AccountId));
        Assert.Null(vm.ErrorKey);
        // The page shows it at its next tick
        vm.Tick();
        Assert.Equal(id, Assert.Single(vm.Items).Id);
        // What the late answer says is not lost
        server.Answer();
        for (var tries = 0; opened[^1].List()[0].VideoId != "v1"; tries++)
        {
            Assert.True(tries < 200, "the answer was lost");
            await Task.Delay(50);
        }

        await opened[^1].StopAsync();
    });

    private CoreUploadService Service(string url, string account)
    {
        var store = Path.Combine(_dir, "store");
        var client = new ApiClient(new ApiClientConfig(url, "test", null, 30_000, 0, AunClient.FromUserAgent("AlUmmahNowStudioLinux/1.0.0")), new SignedIn());
        return new CoreUploadService(new UploadEngine(client, store, account, AunCoreMethods.UploadConfigDefault(), new SystemConnectivity()), store, account);
    }

    private sealed class SignedIn : TokenSource
    {
        public string? AccessToken() => "token";

        public string? Refresh() => null;
    }

    /// <summary>Answers nothing until it is told to, then only that the upload may begin.</summary>
    private sealed class SlowServer : IDisposable
    {
        private const string Started = """{"success":true,"result":{"videoId":"v1","tusSessionId":"s1","expiresAt":"2099-01-01T00:00:00Z","chunkSize":67108864,"resumable":true}}""";
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SlowServer()
        {
            _listener.Start();
            // Not on the test's UI thread
            _ = Task.Run(AcceptAsync);
        }

        public string Url => "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Task Asked => _asked.Task;

        public void Answer() => _answer.TrySetResult();

        public void Dispose() => _listener.Stop();

        private async Task AcceptAsync()
        {
            try
            {
                while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // The test is over
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            var buffer = new byte[64 * 1024];
            var read = await stream.ReadAsync(buffer);
            var starts = Encoding.ASCII.GetString(buffer, 0, read).Contains("/upload/initiate", StringComparison.Ordinal);
            if (starts)
            {
                _asked.TrySetResult();
                await _answer.Task;
            }

            var body = starts ? Started : "{}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(starts ? "200 OK" : "503 Busy")}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
        }
    }
}
