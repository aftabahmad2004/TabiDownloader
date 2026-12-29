using System.Diagnostics;

namespace Tabi.Core;

/// <summary>Shared pacing limiter. Each caller reserves a time slot for the bytes it just read.</summary>
public sealed class RateLimiter(Func<long> bytesPerSecond)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _gate = new();
    private double _nextFree;

    public async ValueTask ThrottleAsync(int bytes, CancellationToken ct)
    {
        var limit = bytesPerSecond();
        if (limit <= 0) return;

        double wait;
        lock (_gate)
        {
            var now = _clock.Elapsed.TotalSeconds;
            _nextFree = Math.Max(_nextFree, now) + (double)bytes / limit;
            wait = _nextFree - now;
        }
        if (wait > 0.005) await Task.Delay(TimeSpan.FromSeconds(wait), ct);
    }
}
