using PowerForge;

namespace PowerForge.Tests;

public sealed class SigningSchedulerTests
{
    [Theory]
    [InlineData(1, "The handle is invalid", "already serial")]
    [InlineData(6, "0x80070006", "parallelism 1")]
    public void ProviderGuidanceIncludesLaterFailures(int parallelism, string providerError, string expected)
    {
        var hint = SigningScheduler.ProviderHint(new[] { "Timestamp failed", null, providerError }, parallelism);
        Assert.Contains(expected, hint);
    }

    [Theory]
    [InlineData(0, null, 1)]
    [InlineData(0, "invalid", 1)]
    [InlineData(0, "0", 1)]
    [InlineData(0, "6", 6)]
    [InlineData(1, "6", 1)]
    [InlineData(4, "1", 4)]
    [InlineData(0, "99", 32)]
    public void SigningDefaultsToSerialUnlessExplicitlyEnabled(int requested, string? configured, int expected)
        => Assert.Equal(expected, SigningScheduler.ResolveParallelism(requested, configured));

    [Fact]
    public void Run_FailureStopsNewItemsWhileItemsInFlightFinish()
    {
        // Item 1 fails only once item 2 is in flight. Item 2 then stays blocked until the
        // failure's finish callback runs, which the scheduler posts only after recording the
        // failure. Item 2 must still finish, and no later item may start.
        var timeout = TimeSpan.FromSeconds(30);
        using var item2Started = new ManualResetEventSlim();
        using var failureRecorded = new ManualResetEventSlim();
        var startedItems = new List<int>();
        var finishedItems = new Dictionary<int, SigningItemOutcome>();

        var result = SigningScheduler.Run(
            count: 8,
            parallelism: 2,
            index =>
            {
                switch (index)
                {
                    case 1:
                        if (!item2Started.Wait(timeout)) throw new TimeoutException("Item 2 never started.");
                        throw new InvalidOperationException("Signing denied");
                    case 2:
                        item2Started.Set();
                        if (!failureRecorded.Wait(timeout)) throw new TimeoutException("The failure was never reported.");
                        return SigningItemOutcome.Signed;
                    default:
                        return SigningItemOutcome.Signed;
                }
            },
            started: startedItems.Add,
            finished: (index, outcome, _) =>
            {
                finishedItems[index] = outcome;
                if (outcome == SigningItemOutcome.Failed) failureRecorded.Set();
            });

        var failure = Assert.Single(result.Failures);
        Assert.Equal(1, failure.Index);
        Assert.Equal("Signing denied", failure.Error?.Message);
        Assert.Equal(SigningItemOutcome.Signed, finishedItems[2]);
        Assert.Equal(new[] { 0, 1, 2 }, startedItems.OrderBy(index => index));
        Assert.All(Enumerable.Range(3, 5), index => Assert.False(result.Attempted[index]));
    }
}
