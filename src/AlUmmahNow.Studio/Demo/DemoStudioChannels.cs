#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>Channel actions for CI frames (AUN_DEMO=1): creating and leaving are accepted and counted; nothing is sent.</summary>
public sealed class DemoStudioChannels : IStudioChannelsApi
{
    private int _created;

    public List<string> Created { get; } = new();
    public List<string> Left { get; } = new();

    public Task<string> CreateChannelAsync(string name, CancellationToken cancellationToken = default)
    {
        Created.Add(name);
        return Task.FromResult("demo-new-" + Interlocked.Increment(ref _created));
    }

    public Task LeaveChannelAsync(string channelId, string userId, CancellationToken cancellationToken = default)
    {
        Left.Add(channelId);
        return Task.CompletedTask;
    }
}
#endif
