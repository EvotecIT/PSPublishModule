using System.Runtime.ExceptionServices;

namespace PowerForge;

/// <summary>Drain started operations before validation, rollback or deletion of shared staging.</summary>
internal static class ReleaseBatch
{
    internal static void Run(int count, int limit, CancellationToken token, Action<int> action)
        => Run(count, limit, token, (index, _) => action(index));

    internal static void Run(int count, int limit, CancellationToken token, Action<int, CancellationToken> action)
    {
        token.ThrowIfCancellationRequested();
        if (count < 2 || limit <= 1)
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                action(i, token);
            }
            return;
        }

        using var siblings = CancellationTokenSource.CreateLinkedTokenSource(token);
        ExceptionDispatchInfo? first = null;
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = limit, CancellationToken = token },
            (index, state) =>
            {
                if (state.IsStopped || token.IsCancellationRequested) return;
                try { action(index, siblings.Token); }
                catch (Exception ex)
                {
                    state.Stop();
                    if (Interlocked.CompareExchange(ref first, ExceptionDispatchInfo.Capture(ex), null) == null)
                        siblings.Cancel();
                }
            });
        first?.Throw();
    }
}
