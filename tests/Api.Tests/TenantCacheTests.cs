using Core.Rules;
using Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Api.Tests;

/// <summary>Redis may be empty, broken or gone: the answer is always the SQL data, never "no rules".</summary>
public class TenantCacheTests
{
    private static readonly RuleConfig InSql = new(
        [new("Creator", RuleAttributeKind.UserRef, "document.creatorId", null)],
        [new(1, 2, 1, true, "Creator", [])],
        [new(5, "Region", TreeDirection.Both)],
        [1, 2, 5]);

    private readonly FakeStore _store = new();
    private int _sqlReads;

    private async Task<RuleConfig> Get(int tenantId = 1) =>
        await new TenantCache(_store, NullLogger<TenantCache>.Instance)
            .GetOrLoadAsync("rules", tenantId, () => { _sqlReads++; return Task.FromResult(InSql); });

    private static void AssertIsSql(RuleConfig config) => Assert.Equivalent(InSql, config, strict: true);

    [Fact]
    public async Task First_read_fills_the_cache_for_one_minute_and_the_next_one_uses_it()
    {
        AssertIsSql(await Get());
        AssertIsSql(await Get());

        Assert.Equal(1, _sqlReads);
        Assert.Equal(TimeSpan.FromMinutes(1), _store.Lifetime);
    }

    [Fact]
    public async Task Tenants_never_share_a_copy()
    {
        await Get(1);
        await Get(2);
        Assert.Equal(2, _sqlReads);
        Assert.Equal(["rules:1", "rules:2"], _store.Data.Keys.Order());
    }

    [Theory]
    [InlineData("rubbish")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]                                                        // fields missing
    [InlineData("""{"Attributes":null,"Rules":[],"Directions":[],"DocTypeIds":[]}""")]
    [InlineData("""{"Attributes":[],"Rules":[],"Directions":[],"DocTypeIds":[],"Extra":1}""")]
    public async Task Unreadable_copy_is_replaced_from_SQL(string broken)
    {
        _store.Data["rules:1"] = broken;
        AssertIsSql(await Get());
        AssertIsSql(await Get());
        Assert.Equal(1, _sqlReads);
    }

    [Fact]
    public async Task Redis_down_reads_SQL_every_time()
    {
        foreach (var problem in new Exception[] { new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"), new RedisTimeoutException("slow", CommandStatus.Unknown) })
        {
            _store.Problem = problem;
            AssertIsSql(await Get());
        }
        Assert.Equal(2, _sqlReads);
    }

    [Fact]
    public async Task SQL_error_is_not_hidden_and_nothing_is_stored()
    {
        var cache = new TenantCache(_store, NullLogger<TenantCache>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrLoadAsync<RuleConfig>("rules", 1, () => throw new InvalidOperationException("SQL is down")));
        Assert.Empty(_store.Data);
    }

    private sealed class FakeStore : ICacheStore
    {
        public Dictionary<string, string> Data { get; } = [];
        public TimeSpan Lifetime { get; private set; }
        public Exception? Problem { get; set; }

        public Task<string?> GetAsync(string key) => Problem is null ? Task.FromResult(Data.GetValueOrDefault(key)) : throw Problem;

        public Task SetAsync(string key, string value, TimeSpan lifetime)
        {
            if (Problem is not null) throw Problem;
            Data[key] = value;
            Lifetime = lifetime;
            return Task.CompletedTask;
        }
    }
}
