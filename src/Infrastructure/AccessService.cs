using System.Collections.Concurrent;
using Core.Rules;
using Core.Search;

namespace Infrastructure;

/// <summary>
/// Builds a user's access filters. Rules are cached per tenant (parsed + validated, 60 min);
/// the user's own data is read fresh every time (no user cache before CDC invalidation, Phase 2).
/// Phase 1: in memory. Redis later can replace the cache without changing the rule engine.
/// </summary>
public sealed class AccessService(ITreePaths treePaths, MappingFields fields)
{
    private static readonly TimeSpan RulesLifetime = TimeSpan.FromMinutes(60);
    private readonly ConcurrentDictionary<int, (TenantRules Rules, DateTime LoadedAtUtc)> _rules = new();

    public async Task<TenantRules> GetRulesAsync(ITenantSession session)
    {
        if (_rules.TryGetValue(session.TenantId, out var cached) && DateTime.UtcNow - cached.LoadedAtUtc < RulesLifetime)
            return cached.Rules;

        var rules = await AccessReader.ReadRulesAsync(session, fields);
        _rules[session.TenantId] = (rules, DateTime.UtcNow);
        return rules;
    }

    public async Task<(UserAccess User, IReadOnlyList<AccessResult> Results)> ForUserAsync(
        ITenantSession session, long globalUserId, IEnumerable<int> docTypeIds)
    {
        var rules = await GetRulesAsync(session);
        var user = await AccessReader.ReadUserAsync(session.TenantId, session, globalUserId, treePaths);
        return (user, docTypeIds.Select(id => AccessCompiler.For(rules, id, user)).ToList());
    }
}
