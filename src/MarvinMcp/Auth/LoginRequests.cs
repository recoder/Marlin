namespace MarvinMcp.Auth;

public sealed record AuthorizeRequest(
    string ClientId,
    string ClientName,
    string RedirectUri,
    string? State,
    string CodeChallenge,
    string Resource,
    string Scope);

/// <summary>Short-lived in-memory store for pending login pages (CSRF and OAuth parameters).</summary>
public sealed class LoginRequestStore(TimeProvider time)
{
    private readonly Dictionary<string, (AuthorizeRequest Request, DateTimeOffset ExpiresAt)> _pending = [];
    private readonly Lock _lock = new();

    public string Add(AuthorizeRequest request)
    {
        var id = OpaqueTokens.New();
        lock (_lock)
        {
            Purge();
            _pending[id] = (request, time.GetUtcNow() + TimeSpan.FromMinutes(10));
        }
        return id;
    }

    public bool TryGet(string? id, out AuthorizeRequest request)
    {
        request = null!;
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }
        lock (_lock)
        {
            Purge();
            if (!_pending.TryGetValue(id, out var entry))
            {
                return false;
            }
            request = entry.Request;
            return true;
        }
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            _pending.Remove(id);
        }
    }

    private void Purge()
    {
        var now = time.GetUtcNow();
        foreach (var key in _pending.Where(x => x.Value.ExpiresAt <= now).Select(x => x.Key).ToList())
        {
            _pending.Remove(key);
        }
    }
}

/// <summary>Limits login submissions: 5 per minute per IP and 30 per minute in total.</summary>
public sealed class LoginAttemptLimiter(TimeProvider time)
{
    private const int PerIpLimit = 5;
    private const int GlobalLimit = 30;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, Queue<DateTimeOffset>> _perIp = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _global = new();
    private readonly Lock _lock = new();

    public bool TryAcquire(string ip, out TimeSpan retryAfter)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var cutoff = now - Window;
            while (_global.Count > 0 && _global.Peek() <= cutoff)
            {
                _global.Dequeue();
            }
            if (!_perIp.TryGetValue(ip, out var queue))
            {
                queue = new Queue<DateTimeOffset>();
                _perIp[ip] = queue;
            }
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= PerIpLimit || _global.Count >= GlobalLimit)
            {
                var oldest = queue.Count >= PerIpLimit ? queue.Peek() : _global.Peek();
                var wait = oldest + Window - now;
                retryAfter = wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait;
                return false;
            }
            queue.Enqueue(now);
            _global.Enqueue(now);
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }
}
