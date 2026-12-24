using Core.Rules;
using Core.Search;
using Core.Search.Sources;
using Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace SearchLoader;

/// <summary>
/// "rules": checks a tenant's rule configuration (exit code 1 if anything is wrong, so a pipeline can block).
/// "access": shows which rule a user gets per document type, the filter, and how many documents it lets through.
/// </summary>
public static class AccessCommands
{
    private static MappingFields LoadMapping() =>
        MappingFields.FromFile(Path.Combine(DbConnections.RepoRoot, "es", "tenant-template", "index_v1.json"));

    public static async Task<int> CheckRulesAsync(Tenant tenant)
    {
        await using var session = await TenantSession.OpenAsync(tenant);
        var rules = (await AccessReader.ReadRuleConfigAsync(session)).Build(LoadMapping());

        Console.WriteLine($"Rule check: {tenant.DatabaseName}");
        foreach (var source in SearchSources.All)
        {
            var errors = rules.Errors.Where(e => e.DocTypeId == source.DocTypeId).ToList();
            Console.WriteLine($"  {source.Key,-15} {(errors.Count == 0 ? "OK" : "BLOCKED")}");
            foreach (var e in errors)
                Console.WriteLine($"      rule {e.RuleId}: {e.Message}");
        }

        if (rules.Errors.Count == 0) return 0;
        Console.WriteLine($"{rules.Errors.Count} error(s): the blocked document types return nothing until fixed.");
        return 1;
    }

    public static async Task ShowAccessAsync(Tenant tenant, long globalUserId, string? docTypeKey)
    {
        var sources = SearchSources.All
            .Where(s => docTypeKey is null || string.Equals(s.Key, docTypeKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (sources.Count == 0)
            throw new ArgumentException($"Unknown document type '{docTypeKey}'. Use one of: {string.Join(", ", SearchSources.All.Select(s => s.Key))}");

        var service = new AccessService(new MemoryTreePaths(), LoadMapping(), new NoTenantCache(), NullLogger<AccessService>.Instance);   // prints problems itself
        await using var session = await TenantSession.OpenAsync(tenant);
        var login = await TenantResolver.FindByUserAsync(globalUserId);
        var (user, results) = await service.ForUserAsync(session, globalUserId, login?.IsActive == true, sources.Select(s => s.DocTypeId));

        Console.WriteLine($"User {globalUserId} in {tenant.DatabaseName}: {(user.IsActive ? "active" : "DENIED")}");
        if (user.IsActive)
        {
            Console.WriteLine($"  activities: {(user.Activities.Count == 0 ? "none" : string.Join(", ", user.Activities.Order()))}");
            foreach (var (tree, grants) in user.Trees)
                Console.WriteLine($"  {tree} grants: {string.Join(", ", grants.Nodes)}   (ancestors: {string.Join(", ", grants.Ancestors)})");
        }
        foreach (var warning in user.Warnings)
            Console.WriteLine($"  note: {warning}");
        Console.WriteLine();

        using var es = new SearchIndexClient(tenant.SearchEndpoint);
        foreach (var result in results)
        {
            var source = sources.Single(s => s.DocTypeId == result.DocTypeId);
            var count = await es.CountWithAccessFilterAsync(SearchNames.DocTypeAlias(tenant.SearchIndexAlias, source.Key), result.Filter);
            Console.WriteLine($"  {source.Key,-15} {count,9:N0}   {result.Reason}");
        }

        if (results.Count == 1)
        {
            Console.WriteLine();
            Console.WriteLine("Access filter (goes into bool.filter):");
            Console.WriteLine(results[0].Filter.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
