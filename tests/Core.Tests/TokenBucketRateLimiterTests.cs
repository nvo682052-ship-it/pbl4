using System.Diagnostics;
using pbl4.Core;
using Xunit;

namespace pbl4.Core.Tests;

public sealed class TokenBucketRateLimiterTests
{
    [Fact]
    public async Task ConcurrentReservations_ShareOneBudget_EvenForBlocksLargerThanBucket()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = Stopwatch.StartNew();
        var limiter = new TokenBucketRateLimiter(1_000_000);

        // Each block costs 100 ms. A shared bucket must charge both reservations.
        await Task.WhenAll(limiter.WaitAsync(100_000, cts.Token), limiter.WaitAsync(100_000, cts.Token));
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(185));
    }

    [Fact]
    public async Task AWaitingTransfer_CanBeCanceled()
    {
        var limiter = new TokenBucketRateLimiter(1_000_000);
        using var cts = new CancellationTokenSource();
        var pending = limiter.WaitAsync(1_000_000, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }
}

