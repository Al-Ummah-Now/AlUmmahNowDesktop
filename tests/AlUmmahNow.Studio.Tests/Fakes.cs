using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Passkeys;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Tests;

/// <summary>A message loop that is blocked, or gone: what is posted to it never runs.</summary>
public sealed class DeadLoop : SynchronizationContext
{
    public int Posted;

    public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref Posted);

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    /// <summary>What the UI thread does, with a loop that then does no more.</summary>
    public static DeadLoop Around(Action onUi)
    {
        var loop = new DeadLoop();
        var before = Current;
        SetSynchronizationContext(loop);
        try
        {
            onUi();
        }
        finally
        {
            SetSynchronizationContext(before);
        }

        return loop;
    }
}

/// <summary>
/// The app's one UI thread, with its message loop: all of the test runs on it, and so does what is posted. (xUnit's own
/// context runs what is posted on several threads at once, as no app does.)
/// </summary>
public sealed class UiThread : SynchronizationContext
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Do, object? State)> _posted = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _posted.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // The test is over, and its loop with it
        }
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public static Task RunAsync(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            var loop = new UiThread();
            SetSynchronizationContext(loop);
            try
            {
                var running = test();
                running.ContinueWith(_ => loop._posted.CompleteAdding(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                foreach (var (run, state) in loop._posted.GetConsumingEnumerable()) run(state);
                running.GetAwaiter().GetResult();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }) { IsBackground = true, Name = "UI" }.Start();
        return done.Task;
    }
}

/// <summary>Answers API calls from a table of operation id → JSON body (or exception).</summary>
public sealed class FakeTransport : IApiTransport
{
    public readonly List<ApiRequest> Sent = new();
    public readonly Dictionary<string, Func<ApiRequest, string>> Responses = new();
    public Func<string, string?, IReadOnlyList<Suggestion>>? Suggestions;
    public int SuggestCalls;

    /// <summary>Answers come only when this has completed.</summary>
    public Task? Waits;

    public async Task<string> SendAsync(ApiRequest request, CancellationToken cancellationToken = default)
    {
        lock (Sent) Sent.Add(request);
        if (Waits is { } waits) await waits;
        return Responses.TryGetValue(request.OperationId, out var f) ? f(request) : "{}";
    }

    public Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, int limit, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref SuggestCalls);
        return Task.FromResult(Suggestions?.Invoke(text, channelId) ?? Array.Empty<Suggestion>());
    }

    public IReadOnlyList<ApiRequest> Calls(string operationId)
    {
        lock (Sent) return Sent.Where(r => r.OperationId == operationId).ToList();
    }

    public static string Json(object value) => JsonSerializer.Serialize(value);
}

public sealed class FakeAccounts : IStudioAccounts
{
    public readonly List<StudioAccount> Saved = new();
    public string? ActiveId;
    public Exception? SignInError;
    public StudioAccount? NextSignIn;
    public readonly List<string> SignedOut = new();
    public string? LastChannel;

    public event EventHandler? Changed;

    public IReadOnlyList<StudioAccount> Accounts => Saved.ToList();
    public StudioAccount? Active => Saved.FirstOrDefault(a => a.UserId == ActiveId);

    public void Reload() { }

    public Task<StudioAccount> SignInAsync(SignInMode mode, CancellationToken cancellationToken = default)
    {
        if (SignInError != null) throw SignInError;
        var a = NextSignIn ?? new StudioAccount("u1", "a@example.com", "Amina", null, null, false);
        Saved.RemoveAll(x => x.UserId == a.UserId);
        Saved.Add(a);
        ActiveId = a.UserId;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(a);
    }

    public bool PasskeysAvailable { get; set; } = true;
    public Exception? PasskeyError;
    public int PasskeySignIns;
    public int PasskeysAdded;

    public Task<StudioAccount> SignInWithPasskeyAsync(CancellationToken cancellationToken = default)
    {
        PasskeySignIns++;
        if (PasskeyError != null) throw PasskeyError;
        return SignInAsync(SignInMode.Default, cancellationToken);
    }

    public int SignInsAgain { get; private set; }

    public bool SignInAgainSucceeds { get; set; } = true;

    public Task<bool> SignInAgainAsync(CancellationToken cancellationToken = default)
    {
        SignInsAgain++;
        return Task.FromResult(SignInAgainSucceeds);
    }

    public Task<SavedPasskey> AddPasskeyAsync(Func<CancellationToken, Task<bool>>? confirmSignInAgain = null, CancellationToken cancellationToken = default)
    {
        if (PasskeyError != null) throw PasskeyError;
        PasskeysAdded++;
        return Task.FromResult(new SavedPasskey("pk1", "Windows Hello", null));
    }

    public void Switch(string userId)
    {
        ActiveId = userId;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task SignOutAsync(string userId)
    {
        SignedOut.Add(userId);
        Saved.RemoveAll(a => a.UserId == userId);
        if (ActiveId == userId) ActiveId = Saved.FirstOrDefault()?.UserId;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public void SetActiveChannel(string? channelId) => LastChannel = channelId;
}

public static class TempFolder
{
    /// <summary>
    /// Deletes a test's folder, a few times over: the upload record of a file queued in the test may still be being
    /// written by its fingerprint (off the UI thread) as the test ends.
    /// </summary>
    public static void Delete(string dir)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(25);
            }
        }
    }
}
