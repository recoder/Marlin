namespace MarvinMcp.Marvin;

/// <summary>Small in-memory cache with single-flight loading (one factory call per key at a time).</summary>
public sealed class SingleFlightCache(TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (DateTimeOffset ExpiresAt, object Value)> _values = [];
    private readonly Dictionary<string, TaskCompletionSource<object>> _pending = [];

    public Task<T> GetOrCreateAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken ct = default)
    {
        Task<object> task;
        lock (_lock)
        {
            if (_values.TryGetValue(key, out var cached) && cached.ExpiresAt > time.GetUtcNow())
            {
                return Task.FromResult((T)cached.Value);
            }
            if (_pending.TryGetValue(key, out var pending))
            {
                task = pending.Task;
            }
            else
            {
                var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[key] = completion;
                task = completion.Task;
                _ = Task.Run(() => FetchAsync(key, ttl, factory, completion, ct), CancellationToken.None);
            }
        }
        return CastAsync<T>(task);
    }

    private async Task FetchAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T>> factory,
        TaskCompletionSource<object> completion,
        CancellationToken ct)
    {
        try
        {
            var value = await factory(ct).ConfigureAwait(false);
            lock (_lock)
            {
                _values[key] = (time.GetUtcNow() + ttl, value!);
                _pending.Remove(key);
            }
            completion.SetResult(value!);
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _pending.Remove(key);
            }
            completion.SetException(ex);
        }
    }

    private static async Task<T> CastAsync<T>(Task<object> task) => (T)await task.ConfigureAwait(false);
}
