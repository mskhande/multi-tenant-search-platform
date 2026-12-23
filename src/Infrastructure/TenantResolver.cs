using Dapper;
using Microsoft.Data.SqlClient;

namespace Infrastructure;

/// <summary>Where a tenant lives: its database, search cluster and alias (TenantConfig).</summary>
public sealed class Tenant
{
    public int TenantId { get; init; }
    public string DatabaseName { get; init; } = "";
    public string SearchIndexAlias { get; init; } = "";
    public string SearchEndpoint { get; init; } = "";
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
            """
            SELECT t.TenantId, t.DatabaseName, t.SearchIndexAlias, t.Status, c.Endpoint AS SearchEndpoint
            FROM dbo.Tenant t
            JOIN dbo.SearchCluster c ON c.ClusterId = t.SearchClusterId
            WHERE t.DatabaseName = @databaseName;
            """,
            new { databaseName });

        if (tenant is null || !string.Equals(tenant.DatabaseName, databaseName, StringComparison.Ordinal))
            throw new InvalidOperationException($"Tenant '{databaseName}' not found (exact, case-sensitive name).");
        if (tenant.Status != Active)
            throw new InvalidOperationException($"Tenant '{databaseName}' is not active.");
        return tenant;
    }

    /// <summary>For requests: the tenant comes from the caller's token. Null = unknown or not active.</summary>
    public static async Task<Tenant?> FindActiveAsync(int tenantId)
    {
        await using var connection = new SqlConnection(DbConnections.TenantConfig);
        return await connection.QuerySingleOrDefaultAsync<Tenant>(
            """
            SELECT t.TenantId, t.DatabaseName, t.SearchIndexAlias, t.Status, c.Endpoint AS SearchEndpoint
            FROM dbo.Tenant t
            JOIN dbo.SearchCluster c ON c.ClusterId = t.SearchClusterId
            WHERE t.TenantId = @tenantId AND t.Status = @Active;
            """,
            new { tenantId, Active });
    }
}
