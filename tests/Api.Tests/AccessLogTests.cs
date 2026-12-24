using System.Text.Json;
using Core.Rules;
using Core.Search;
using Infrastructure;
using Microsoft.Extensions.Logging;

namespace Api.Tests;

/// <summary>A blocked document type or an ignored grant must be visible in the log, not only to the users.</summary>
public class AccessLogTests
{
    private const long User = 10000000003;
    private readonly ListLogger _log = new();

    private AccessService Service(string expression) => new(new NoTreePaths(),
        new MappingFields(["document.creatorId"]), new FixedCache(new RuleConfig(
            [new("Creator", RuleAttributeKind.UserRef, "document.creatorId", null)],
            [new(23, 2, 1000, true, expression, [])], [], [2])), _log);

    [Fact]
    public async Task Blocked_type_is_logged_as_an_error_once_a_minute()
    {
        var service = Service("Creatr");
        for (int i = 0; i < 3; i++)
            Assert.True((await service.ForUserAsync(new Session(), User, true, [2])).Results.Single().Blocked);

        var (level, text) = Assert.Single(_log.Lines);
        Assert.Equal(LogLevel.Error, level);
        Assert.Contains("Tenant 1", text);
        Assert.Contains("Unknown word 'Creatr'", text);
    }

    [Fact]
    public async Task Ignored_grant_is_logged_as_a_warning()
    {
        await Service("Creator").ForUserAsync(new Session("""[{"Tree":2,"NodeId":999}]"""), User, true, [2]);

        var (level, text) = Assert.Single(_log.Lines);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("Region grant 999 is not in the tree", text);
    }

    [Fact]
    public async Task Healthy_rules_and_refused_users_log_nothing()
    {
        await Service("Creator").ForUserAsync(new Session(), User, true, [2]);
        await Service("Creator").ForUserAsync(new Session(), User, loginIsActive: false, [2]);
        Assert.Empty(_log.Lines);
    }

    // ------------------------------------------------------------------ stand-ins

    private sealed class ListLogger : ILogger<AccessService>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
            Lines.Add((level, format(state, ex)));
    }

    private sealed class FixedCache(RuleConfig rules) : ITenantCache
    {
        public Task<T> GetOrLoadAsync<T>(string name, int tenantId, Func<Task<T>> load) where T : class => Task.FromResult((T)(object)rules);
    }

    /// <summary>A tree in which no node is known.</summary>
    private sealed class NoTreePaths : ITreePaths
    {
        private static Task<IReadOnlyDictionary<int, int[]>> None => Task.FromResult<IReadOnlyDictionary<int, int[]>>(new Dictionary<int, int[]>());
        public Task<IReadOnlyDictionary<int, int[]>> GetPathsAsync(ITenantSession s, TreeKind tree, IReadOnlyCollection<int> ids) => None;
        public Task<IReadOnlyDictionary<int, int[]>> GetKnownPathsAsync(ITenantSession s, TreeKind tree, IReadOnlyCollection<int> ids) => None;
    }

    /// <summary>User_GetAccess for an active user: status, activities, grants.</summary>
    private sealed class Session(string grants = "[]") : ITenantSession, IResultSets
    {
        private readonly Queue<string> _sets = new(["[true]", "[2001]", grants]);
        public int TenantId => 1;
        public Task<IResultSets> ExecuteAsync(string procedure, object? parameters = null) => Task.FromResult<IResultSets>(this);
        public Task<IResultSets> ExecuteAsync(string procedure, IReadOnlyCollection<long> ids) => throw new NotSupportedException();
        public Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<T>> ReadAsync<T>() => Task.FromResult<IReadOnlyList<T>>(JsonSerializer.Deserialize<List<T>>(_sets.Dequeue())!);
        public void Dispose() { }
    }
}
