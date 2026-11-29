using System.Diagnostics;

namespace pbl4.Core;

public sealed class TokenBucketRateLimiter
{
    private readonly object _lock = new();
    private readonly double _capacity;
    private readonly long _refillBytesPerSecond;
    private double _tokens;
    private long _lastRefill = Stopwatch.GetTimestamp();

    public TokenBucketRateLimiter(long bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bytesPerSecond));
        }

        // Keep at most 50 ms of unused credit after a network or disk stall.
        _capacity = bytesPerSecond * 0.05;
        _refillBytesPerSecond = bytesPerSecond;
    }

    public Task WaitAsync(int bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes <= 0) return Task.CompletedTask;
        double delayMs;
        lock (_lock)
        {
            var now = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(_lastRefill, now).TotalSeconds;
            _lastRefill = now;
            // Reserve once. A negative balance includes earlier workers' reservations.
            _tokens = Math.Min(_capacity, _tokens + elapsed * _refillBytesPerSecond) - bytes;
            delayMs = -_tokens * 1000 / _refillBytesPerSecond;
        }
        return delayMs <= 0 ? Task.CompletedTask
            : Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(delayMs)), cancellationToken);
    }
}

