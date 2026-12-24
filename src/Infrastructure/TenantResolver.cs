using System.Data;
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

/// <summary>A user's tenant, and whether the user may log in.</summary>
public sealed record LoginRoute(Tenant Tenant, bool IsActive);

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

    /// <summary>
    /// For requests: one call that finds the user's own tenant and says if the user may log in.
    /// Null = unknown user. IsActive = login AND tenant are active.
    /// </summary>
    public static async Task<LoginRoute?> FindByUserAsync(long globalUserId)
    {
        await using var connection = new SqlConnection(DbConnections.TenantConfig);
        var row = await connection.QuerySingleOrDefaultAsync<RouteRow>(
            "dbo.UserLogin_GetRoute", new { GlobalUserId = globalUserId }, commandType: CommandType.StoredProcedure);

        return row is null ? null : new LoginRoute(
            new Tenant
            {
                TenantId = row.TenantId, DatabaseName = row.DatabaseName, SearchIndexAlias = row.SearchIndexAlias,
                SearchEndpoint = row.SearchEndpoint, Status = row.Status
            },
            row.LoginIsActive);
    }

    private sealed class RouteRow
    {
        public int TenantId { get; init; }
        public string DatabaseName { get; init; } = "";
        public string SearchIndexAlias { get; init; } = "";
        public byte Status { get; init; }
        public string SearchEndpoint { get; init; } = "";
        public bool LoginIsActive { get; init; }
    }
}
