using Dapper;
using Microsoft.Data.SqlClient;

namespace Infrastructure;

/// <summary>Where a tenant lives (TenantConfig.dbo.Tenant).</summary>
public sealed class Tenant
{
    public int TenantId { get; init; }
    public string DatabaseName { get; init; } = "";
    public string SearchIndexAlias { get; init; } = "";
    public byte Status { get; init; }
}

/// <summary>
/// The only code that reads tenant routing (ADR-001). Exact name, active tenants only, no default.
/// Local development: servers come from .env (DbConnections); per-server credentials come with the
/// encryption work (February).
/// </summary>
public static class TenantResolver
{
    private const byte Active = 1;

    public static async Task<Tenant> FindAsync(string databaseName)
    {
        await using var connection = new SqlConnection(DbConnections.TenantConfig);
        var tenant = await connection.QuerySingleOrDefaultAsync<Tenant>(
            "SELECT TenantId, DatabaseName, SearchIndexAlias, Status FROM dbo.Tenant WHERE DatabaseName = @databaseName;",
            new { databaseName });

        if (tenant is null || !string.Equals(tenant.DatabaseName, databaseName, StringComparison.Ordinal))
            throw new InvalidOperationException($"Tenant '{databaseName}' not found (exact, case-sensitive name).");
        if (tenant.Status != Active)
            throw new InvalidOperationException($"Tenant '{databaseName}' is not active.");
        return tenant;
    }
}
