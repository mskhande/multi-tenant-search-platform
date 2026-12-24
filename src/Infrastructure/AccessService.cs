using Core.Rules;
using Core.Search;
using Microsoft.Extensions.Logging;

namespace Infrastructure;

/// <summary>
/// Builds a user's access filters. The tenant's rules come from the shared cache (a copy of the SQL rows,
/// 1 minute until CDC invalidation) and are parsed and checked here; the user's own data is read fresh
/// every time, so removed access stops with the next request.
/// Configuration problems go to the log (each at most once a minute): a blocked document type is an error,
/// an ignored grant a warning.
/// </summary>
public sealed class AccessService(ITreePaths treePaths, MappingFields fields, ITenantCache cache, ILogger<AccessService> log)
{
    private readonly LogThrottle _throttle = new();

    public async Task<TenantRules> GetRulesAsync(ITenantSession session)
    {
        var config = await cache.GetOrLoadAsync("rules", session.TenantId, () => AccessReader.ReadRuleConfigAsync(session));
        var rules = config.Build(fields);

        foreach (var error in rules.Errors)
            if (_throttle.ShouldLog($"rule {session.TenantId}/{error.RuleId}/{error.Message}"))
                log.LogError("Tenant {TenantId}: document type {DocTypeId} is BLOCKED for everyone, rule {RuleId}: {Problem}",
                    session.TenantId, error.DocTypeId, error.RuleId, error.Message);
        return rules;
    }

    public async Task<(UserAccess User, IReadOnlyList<AccessResult> Results)> ForUserAsync(
        ITenantSession session, long globalUserId, bool loginIsActive, IEnumerable<int> docTypeIds)
    {
        var rules = await GetRulesAsync(session);
        var user = await AccessReader.ReadUserAsync(session, globalUserId, loginIsActive, treePaths);

        // Only for active users: a refused login is normal, a grant that points nowhere is a data problem.
        if (user.IsActive)
            foreach (var warning in user.Warnings)
                if (_throttle.ShouldLog($"user {globalUserId}/{warning}"))
                    log.LogWarning("User {GlobalUserId}: {Problem}", globalUserId, warning);

        return (user, docTypeIds.Select(id => AccessCompiler.For(rules, id, user)).ToList());
    }
}
