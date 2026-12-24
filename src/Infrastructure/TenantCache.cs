using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Infrastructure;

/// <summary>Shared copies of tenant-level data (rules, type names, boosts). Never anything about one user.</summary>
public interface ITenantCache
{
    /// <summary>The copy of "{name}:{tenantId}", or the result of load (SQL) when there is no usable copy.</summary>
    Task<T> GetOrLoadAsync<T>(string name, int tenantId, Func<Task<T>> load) where T : class;
}

/// <summary>Always reads SQL. For tools that must show the current state (SearchLoader).</summary>
public sealed class NoTenantCache : ITenantCache
{
    public Task<T> GetOrLoadAsync<T>(string name, int tenantId, Func<Task<T>> load) where T : class => load();
}

/// <summary>The few Redis commands the cache needs (separate, so the rules below can be tested without Redis).</summary>
public interface ICacheStore
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value, TimeSpan lifetime);
}

/// <summary>
/// Redis is only a faster copy; SQL is the source. Redis down, slow, or holding something unreadable means
/// "read SQL", never "no rules" (ADR-003). A SQL error is not hidden: the request fails.
/// </summary>
public sealed class TenantCache(ICacheStore store, ILogger<TenantCache> log) : ITenantCache
{
    /// <summary>
    /// How long a change in SQL can go unnoticed. 1 minute until CDC clears the copies (Phase 2), then 60.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private static readonly long WarnEveryMs = (long)TimeSpan.FromMinutes(1).TotalMilliseconds;
    private long _nextWarning = long.MinValue;

    // Strict: a missing or unknown field makes the copy unreadable instead of quietly filling in a default.
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<T> GetOrLoadAsync<T>(string name, int tenantId, Func<Task<T>> load) where T : class
    {
        var key = $"{name}:{tenantId}";
        try
        {
            if (await store.GetAsync(key) is { } text && JsonSerializer.Deserialize<T>(text, Json) is { } copy)
                return copy;
        }
        catch (Exception ex) when (ex is JsonException || IsRedisProblem(ex))
        {
            Warn(ex, key);
        }

        var fresh = await load();
        try
        {
            await store.SetAsync(key, JsonSerializer.Serialize(fresh, Json), Lifetime);
        }
        catch (Exception ex) when (IsRedisProblem(ex))
        {
            Warn(ex, key);
        }
        return fresh;
    }

    private static bool IsRedisProblem(Exception ex) => ex is RedisException or TimeoutException;

    /// <summary>At most one warning per minute, so a Redis outage does not flood the log.</summary>
    private void Warn(Exception ex, string key)
    {
        long now = Environment.TickCount64, next = Interlocked.Read(ref _nextWarning);
        if (now >= next && Interlocked.CompareExchange(ref _nextWarning, now + WarnEveryMs, next) == next)
            log.LogWarning("Cache copy {Key} not usable, reading SQL instead: {Problem}", key, ex.Message);
    }
}

/// <summary>
/// One shared connection. Waits half a second at most; while Redis is down, commands fail at once and
/// the client reconnects by itself in the background.
/// </summary>
public sealed class RedisStore(string endpoint, string password) : ICacheStore, IAsyncDisposable
{
    private const int WaitMs = 500;

    private readonly Lazy<Task<ConnectionMultiplexer>> _connection = new(() => ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions
    {
        EndPoints = { endpoint },
        Password = password,
        AbortOnConnectFail = false,          // start without Redis, connect when it is back
        ConnectTimeout = WaitMs,
        AsyncTimeout = WaitMs,
        SyncTimeout = WaitMs,
        BacklogPolicy = BacklogPolicy.FailFast
    }));

    public async Task<string?> GetAsync(string key) => await (await _connection.Value).GetDatabase().StringGetAsync(key);

    public async Task SetAsync(string key, string value, TimeSpan lifetime) =>
        await (await _connection.Value).GetDatabase().StringSetAsync(key, value, lifetime);

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated) await (await _connection.Value).DisposeAsync();
    }
}
