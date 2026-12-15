namespace MarvinMcp.Marvin;

public sealed class MarvinRateLimitException(int retryAfterSeconds, int dailyRemaining)
    : Exception($"Marvin request limit reached. Retry after {retryAfterSeconds} seconds. Daily requests remaining: {dailyRemaining}.")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
    public int DailyRemaining { get; } = dailyRemaining;
}

/// <summary>One in-process scheduler per Marvin account: minimum gap between requests and a daily counter.</summary>
public sealed class MarvinScheduler
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time;
    private readonly TimeSpan _minInterval;
    private readonly TimeSpan _queueTimeout;
    private readonly int _dailyLimit;
    private readonly TimeSpan _localOffset;
    private readonly Lock _state = new();
    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;
    private DateOnly _day = DateOnly.MinValue;
    private int _count;

    public MarvinScheduler(AppConfig config, TimeProvider time)
        : this(time, config.MarvinMinRequestInterval, config.MarvinDailyQueryLimit, config.MarvinHttpTimeout, config.LocalOffset)
    {
    }

    public MarvinScheduler(TimeProvider time, TimeSpan minInterval, int dailyLimit, TimeSpan httpTimeout, TimeSpan localOffset)
    {
        _time = time;
        _minInterval = minInterval;
        _dailyLimit = dailyLimit;
        _localOffset = localOffset;
        _queueTimeout = minInterval + httpTimeout;
    }

    public async Task<IDisposable> AcquireAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(_queueTimeout, ct).ConfigureAwait(false))
        {
            throw new MarvinRateLimitException(RetrySeconds(), Remaining());
        }
        try
        {
            while (true)
            {
                TimeSpan wait;
                lock (_state)
                {
                    var now = _time.GetUtcNow();
                    wait = _lastRequestAt + _minInterval - now;
                    if (wait <= TimeSpan.Zero)
                    {
                        var today = LocalDate(now);
                        if (_day != today)
                        {
                            _day = today;
                            _count = 0;
                        }
                        if (_count >= _dailyLimit)
                        {
                            throw new MarvinRateLimitException(SecondsUntilLocalMidnight(now), 0);
                        }
                        _count++;
                        _lastRequestAt = now;
                        return new Lease(_gate);
                    }
                }
                await Task.Delay(wait, _time, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    public int Remaining()
    {
        lock (_state)
        {
            var today = LocalDate(_time.GetUtcNow());
            return _day == today ? Math.Max(0, _dailyLimit - _count) : _dailyLimit;
        }
    }

    private int RetrySeconds()
    {
        var remaining = _lastRequestAt + _minInterval - _time.GetUtcNow();
        return Math.Max(1, (int)Math.Ceiling((remaining > TimeSpan.Zero ? remaining : _minInterval).TotalSeconds));
    }

    private DateOnly LocalDate(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(_localOffset).DateTime);

    private int SecondsUntilLocalMidnight(DateTimeOffset now)
    {
        var localDate = LocalDate(now);
        var nextMidnight = new DateTimeOffset(localDate.AddDays(1).ToDateTime(TimeOnly.MinValue), _localOffset);
        return Math.Max(1, (int)Math.Ceiling((nextMidnight - now).TotalSeconds));
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
