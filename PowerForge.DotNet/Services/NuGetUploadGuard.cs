using System.Collections.Concurrent;

namespace PowerForge;

/// <summary>Serializes first attempts and retries on the release owner's thread.</summary>
internal sealed class NuGetUploadGuard(Action<string[]> validate) : IDisposable
{
    internal NuGetUploadGuard(Action validate) : this(_ => validate()) { }
    private readonly BlockingCollection<Action> _requests = new();

    private Exception? _refusal;

    internal void Validate() => Validate(Array.Empty<string>());

    internal void Validate(string[] paths)
    {
        if (_refusal != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_refusal).Throw();
        try { validate(paths); }
        catch (Exception error)
        {
            _refusal = error;
            throw;
        }
    }

    internal Task ValidateAsync() => ValidateAsync(Array.Empty<string>());

    internal Task ValidateAsync(string[] paths, bool followUp = false)
    {
        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { Validate(paths); }
            catch (Exception error)
            {
                // The owner rethrows the original refusal after draining. Let a worker
                // with a registry response finish recording it before that happens.
                request.SetException(followUp && error is not OperationCanceledException
                    && error is not DotNetRepositoryReleaseService.AdmissionStoppedException
                    ? new DotNetRepositoryReleaseService.AdmissionStoppedException(error)
                    : error);
                return;
            }
            request.SetResult(true);
        });
        return request.Task;
    }

    internal void Post(Action action) => _requests.Add(action);

    internal void Dispatch() => _requests.Take()();

    internal bool TryDispatch()
    {
        if (!_requests.TryTake(out var action)) return false;
        action();
        return true;
    }

    internal void Wait(Task uploads)
    {
        _ = uploads.ContinueWith(_ => _requests.CompleteAdding(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        foreach (var action in _requests.GetConsumingEnumerable()) action();
        uploads.GetAwaiter().GetResult();
    }

    public void Dispose() => _requests.Dispose();
}
