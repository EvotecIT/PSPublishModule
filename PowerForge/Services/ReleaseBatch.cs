using System.Runtime.ExceptionServices;

namespace PowerForge;

/// <summary>Drain started operations before validation, rollback or deletion of shared staging.</summary>
internal static class ReleaseBatch
{
    internal static void Run(int count, int limit, CancellationToken token, Action<int> action)
    {
        token.ThrowIfCancellationRequested();
        if (count < 2 || limit <= 1)
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                action(i);
            }
            return;
        }

        ExceptionDispatchInfo? first = null;
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = limit, CancellationToken = token },
            (index, state) =>
            {
                if (state.IsStopped || token.IsCancellationRequested) return;
                try { action(index); }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref first, ExceptionDispatchInfo.Capture(ex), null);
                    state.Stop();
                }
            });
        first?.Throw();
    }
}
