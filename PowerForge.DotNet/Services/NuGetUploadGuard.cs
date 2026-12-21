using System.Collections.Concurrent;

namespace PowerForge;

/// <summary>Runs retry admission on the release owner's thread while it drains an upload or wave.</summary>
internal sealed class NuGetUploadGuard(Action validate) : IDisposable
{
    private readonly BlockingCollection<TaskCompletionSource<bool>> _requests = new();

    private Exception? _refusal;

    internal void Validate()
    {
        if (_refusal != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_refusal).Throw();
        try { validate(); }
        catch (Exception error)
        {
            _refusal = error;
            throw;
        }
    }

    internal Task ValidateAsync()
    {
        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests.Add(request);
        return request.Task;
    }

    internal void Wait(Task uploads)
    {
        _ = uploads.ContinueWith(_ => _requests.CompleteAdding(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        foreach (var request in _requests.GetConsumingEnumerable())
        {
            try { Validate(); }
            catch (Exception error) { request.SetException(error); continue; }
            request.SetResult(true);
        }
        uploads.GetAwaiter().GetResult();
    }

    public void Dispose() => _requests.Dispose();
}
