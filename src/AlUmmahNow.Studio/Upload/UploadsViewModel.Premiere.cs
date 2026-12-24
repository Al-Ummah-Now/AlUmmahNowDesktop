namespace AlUmmahNow.Studio.Upload;

/// <summary>One file for a premiere (Live page): the same checks, queue and details as any upload.</summary>
public sealed partial class UploadsViewModel
{
    /// <summary><see cref="Items"/> are the active account's; before that an upload that is not in them may still exist.</summary>
    public bool HasListed { get; private set; }

    /// <summary>Whether the file was uploaded to the active channel before.</summary>
    public async Task<FileCheck> CheckFileAsync(string path)
    {
        if (_shell.ActiveChannel is not { } channel || _shell.ActiveAccount is not { } account) return new FileCheck(FileCheckState.Unknown);
        var ledger = _uploaded;
        var api = UploadCheck;
        var check = await Task.Run(() => CheckFileAsync(path, channel.Id, account.UserId, ledger, api));
        return ledger == _uploaded ? check.Apply(ledger, channel.Id, account.UserId) : new FileCheck(FileCheckState.Unknown);
    }

    /// <summary>Queues one file beside whatever is staged. The upload's id, or null when it was not queued.</summary>
    public string? QueueOne(PlannedUpload plan)
    {
        string? id = null;
        var said = ErrorKey;
        _ = Queue([plan], clearStaged: false, queued => id = queued);
        // The caller says it where the file was chosen
        ErrorKey = said;
        Tick();
        return id;
    }
}
