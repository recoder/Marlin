using MarvinMcp.Marvin;
using Microsoft.Extensions.Time.Testing;

namespace MarvinMcp.Tests;

public sealed class SchedulerAndCacheTests
{
    [Fact]
    public async Task Scheduler_SpacesRequestsByMinimumInterval()
    {
        var time = new FakeTimeProvider(TestConfig.Noon);
        var scheduler = new MarvinScheduler(time, TimeSpan.FromSeconds(3), 100, TimeSpan.FromSeconds(20), TimeSpan.Zero);

        using (await scheduler.AcquireAsync())
        {
        }

        time.Advance(TimeSpan.FromSeconds(1));
        var pending = scheduler.AcquireAsync();
        await Task.Delay(20);
        Assert.False(pending.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(2));
        using var lease = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(pending.IsCompleted);
    }

    [Fact]
    public async Task Scheduler_DailyLimit_ResetsAtLocalMidnight()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 22, 30, 0, TimeSpan.Zero));
        var scheduler = new MarvinScheduler(time, TimeSpan.Zero, dailyLimit: 2, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(60));

        using (await scheduler.AcquireAsync())
        {
        }
        Assert.Equal(1, scheduler.Remaining());
        using (await scheduler.AcquireAsync())
        {
        }
        Assert.Equal(0, scheduler.Remaining());

        var error = await Assert.ThrowsAsync<MarvinRateLimitException>(() => scheduler.AcquireAsync());
        Assert.Equal(0, error.DailyRemaining);
        Assert.InRange(error.RetryAfterSeconds, 1, 1800);

        // Local offset is +1h, so local midnight is 23:00 UTC.
        time.Advance(TimeSpan.FromSeconds(1800));
        using (await scheduler.AcquireAsync())
        {
        }
        Assert.Equal(1, scheduler.Remaining());
    }

    [Fact]
    public async Task Scheduler_QueueTimeout_ReturnsRateLimited()
    {
        var scheduler = new MarvinScheduler(TimeProvider.System, TimeSpan.Zero, 100, TimeSpan.FromMilliseconds(50), TimeSpan.Zero);
        using var held = await scheduler.AcquireAsync();
        var error = await Assert.ThrowsAsync<MarvinRateLimitException>(() => scheduler.AcquireAsync());
        Assert.Equal(99, error.DailyRemaining);
        Assert.True(error.RetryAfterSeconds >= 1);
    }

    [Fact]
    public async Task Cache_SingleFlight_CallsFactoryOnce()
    {
        var time = new FakeTimeProvider(TestConfig.Noon);
        var cache = new SingleFlightCache(time);
        var gate = new TaskCompletionSource<int>();
        var calls = 0;

        async Task<int> Factory(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return await gate.Task;
        }

        var tasks = Enumerable.Range(0, 10).Select(_ => cache.GetOrCreateAsync("key", TimeSpan.FromSeconds(60), Factory)).ToList();
        await Task.Delay(50);
        Assert.Equal(1, calls);
        gate.SetResult(42);

        var results = await Task.WhenAll(tasks);
        Assert.All(results, value => Assert.Equal(42, value));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Cache_ExpiresAfterTtl()
    {
        var time = new FakeTimeProvider(TestConfig.Noon);
        var cache = new SingleFlightCache(time);
        var calls = 0;
        Task<string> Factory(CancellationToken _)
        {
            calls++;
            return Task.FromResult($"value-{calls}");
        }

        Assert.Equal("value-1", await cache.GetOrCreateAsync("key", TimeSpan.FromSeconds(60), Factory));
        Assert.Equal("value-1", await cache.GetOrCreateAsync("key", TimeSpan.FromSeconds(60), Factory));
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal("value-2", await cache.GetOrCreateAsync("key", TimeSpan.FromSeconds(60), Factory));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Cache_DoesNotCacheFailures()
    {
        var time = new FakeTimeProvider(TestConfig.Noon);
        var cache = new SingleFlightCache(time);
        var calls = 0;

        Task<int> Factory(CancellationToken _)
        {
            calls++;
            if (calls == 1)
            {
                return Task.FromException<int>(new InvalidOperationException("boom"));
            }
            return Task.FromResult(7);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrCreateAsync("key", TimeSpan.FromSeconds(60), Factory));
        Assert.Equal(7, await cache.GetOrCreateAsync("key", TimeSpan.FromSeconds(60), Factory));
        Assert.Equal(2, calls);
    }
}
