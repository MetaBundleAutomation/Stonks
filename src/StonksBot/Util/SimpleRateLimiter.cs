namespace StonksBot.Util;

public sealed class SimpleRateLimiter
{
    private readonly TimeSpan _minInterval;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    public SimpleRateLimiter(TimeSpan minInterval)
    {
        _minInterval = minInterval;
    }

    public async Task WaitAsync(CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var next = _last + _minInterval;
            if (next > now)
                await Task.Delay(next - now, ct);

            _last = DateTimeOffset.UtcNow;
        }
        finally
        {
            _mutex.Release();
        }
    }
}
