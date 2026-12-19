namespace PowerForge.Tests;

public sealed class ReleaseBatchTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void BoundedWorkersCompleteEachItemOnce(int limit)
    {
        using var concurrent = new ManualResetEventSlim();
        var counts = new int[200];
        int active = 0;
        ReleaseBatch.Run(counts.Length, limit, CancellationToken.None, i =>
        {
            int current = Interlocked.Increment(ref active);
            if (current > 1) concurrent.Set();
            Assert.InRange(current, 1, limit);
            Assert.True(concurrent.Wait(TimeSpan.FromSeconds(10)));
            Interlocked.Increment(ref counts[i]);
            Interlocked.Decrement(ref active);
        });
        Assert.All(counts, n => Assert.Equal(1, n));
        Assert.Equal(0, active);
    }

    [Fact]
    public void FailureDrainsWorkersAndPreservesOriginalError()
    {
        int active = 0;
        var error = new IOException("Upload failed");
        Assert.Same(error, Assert.Throws<IOException>(() =>
            ReleaseBatch.Run(200, 3, CancellationToken.None, i =>
            {
                Interlocked.Increment(ref active);
                try
                {
                    if (i == 0) throw error;
                    Thread.Sleep(10);
                }
                finally { Interlocked.Decrement(ref active); }
            })));
        Assert.Equal(0, active);
    }

    [Fact]
    public void CancellationStopsQueuedWork()
    {
        using var cts = new CancellationTokenSource();
        int count = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => ReleaseBatch.Run(200, 4, cts.Token, _ =>
        {
            Interlocked.Increment(ref count);
            cts.Cancel();
        }));
        Assert.InRange(count, 1, 4);
    }
}
