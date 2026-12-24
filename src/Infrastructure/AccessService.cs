using Core.Rules;
using Core.Search;

namespace Infrastructure;

/// <summary>
/// Builds a user's access filters. The tenant's rules come from the shared cache (a copy of the SQL rows,
/// 1 minute until CDC invalidation) and are parsed and checked here; the user's own data is read fresh
/// every time, so removed access stops with the next request.
/// </summary>
public sealed class AccessService(ITreePaths treePaths, MappingFields fields, ITenantCache cache)
{
    public async Task<TenantRules> GetRulesAsync(ITenantSession session)
    {
        var config = await cache.GetOrLoadAsync("rules", session.TenantId, () => AccessReader.ReadRuleConfigAsync(session));
        return config.Build(fields);
    }

    public async Task<(UserAccess User, IReadOnlyList<AccessResult> Results)> ForUserAsync(
        ITenantSession session, long globalUserId, bool loginIsActive, IEnumerable<int> docTypeIds)
    {
        var rules = await GetRulesAsync(session);
        var user = await AccessReader.ReadUserAsync(session, globalUserId, loginIsActive, treePaths);
        return (user, docTypeIds.Select(id => AccessCompiler.For(rules, id, user)).ToList());
    }
}
