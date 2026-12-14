using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>The tenant the generator will fill (from TenantConfig).</summary>
public sealed record TenantContext(int TenantId, string DatabaseName);

/// <summary>
/// Database safety checks (the allow-list check is in GeneratorOptions).
/// Any failure stops the generator before a single row is written.
/// </summary>
public static class SafetyChecks
{
    /// <summary>Tenant must be registered in TenantConfig, exact name, and active.</summary>
    public static async Task<TenantContext> FindTenantAsync(string databaseName)
    {
        await using var conn = new SqlConnection(DbConnections.TenantConfig);
        await conn.OpenAsync();

        await using var cmd = new SqlCommand(
            "SELECT TenantId, DatabaseName, Status FROM dbo.Tenant WHERE DatabaseName = @db;", conn);
        cmd.Parameters.AddWithValue("@db", databaseName);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException($"Tenant '{databaseName}' is not registered in TenantConfig.dbo.Tenant.");

        var tenantId = reader.GetInt32(0);
        var storedName = reader.GetString(1);
        var status = reader.GetByte(2);

        // SQL comparisons are usually case-insensitive, so re-check exactly in C#.
        if (!string.Equals(storedName, databaseName, StringComparison.Ordinal))
            throw new InvalidOperationException($"Exact name mismatch: TenantConfig has '{storedName}', you typed '{databaseName}'.");
        if (status != 1)
            throw new InvalidOperationException($"Tenant '{databaseName}' is not Active (Status = {status}).");

        return new TenantContext(tenantId, storedName);
    }

    /// <summary>Database exists, reference data is loaded, and no business data yet.</summary>
    public static async Task EnsureReadyAndEmptyAsync(TenantContext tenant)
    {
        var problems = new List<string>();

        // 1. Database exists (checked from master, because connecting to a missing DB fails).
        await using (var master = new SqlConnection(DbConnections.Master))
        {
            await master.OpenAsync();
            await using var cmd = new SqlCommand("SELECT COUNT(*) FROM sys.databases WHERE name = @db;", master);
            cmd.Parameters.AddWithValue("@db", tenant.DatabaseName);
            if ((int)(await cmd.ExecuteScalarAsync())! == 0)
                throw new InvalidOperationException($"Database '{tenant.DatabaseName}' does not exist. Run 000 + 001-007 first (or use --reset).");
        }

        // 2. Reference data present + business tables empty (one query).
        const string sql = """
            SELECT
              (SELECT COUNT(*) FROM dbo.DocumentType)                                 AS DocTypes,
              (SELECT COUNT(*) FROM dbo.Activity)                                     AS Activities,
              (SELECT COUNT(*) FROM dbo.Category     WHERE CategoryId IN (1, 2))
            + (SELECT COUNT(*) FROM dbo.Organisation WHERE OrgId      IN (1, 2))
            + (SELECT COUNT(*) FROM dbo.Region       WHERE RegionId   IN (1, 2))      AS Roots,
              (SELECT COUNT(*) FROM dbo.Category)
            + (SELECT COUNT(*) FROM dbo.Organisation)
            + (SELECT COUNT(*) FROM dbo.Region)                                       AS TreeNodes,
              (SELECT COUNT(*) FROM dbo.[User])                                       AS Users,
              (SELECT COUNT(*) FROM dbo.Supplier)                                     AS Suppliers,
              (SELECT COUNT(*) FROM dbo.Item)                                         AS Items,
              (SELECT COUNT(*) FROM dbo.Document)                                     AS Documents;
            """;

        await using (var conn = new SqlConnection(DbConnections.ForDatabase(tenant.DatabaseName)))
        {
            await conn.OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();

            Expect(problems, "DocumentType rows (reference data)", r.GetInt32(0), 5);
            Expect(problems, "Activity rows (reference data)", r.GetInt32(1), 20);
            Expect(problems, "Tree roots 1 + 2 in all 3 trees", r.GetInt32(2), 6);
            Expect(problems, "Tree nodes (only roots allowed)", r.GetInt32(3), 6);
            Expect(problems, "Users", r.GetInt32(4), 0);
            Expect(problems, "Suppliers", r.GetInt32(5), 0);
            Expect(problems, "Items", r.GetInt32(6), 0);
            Expect(problems, "Documents", r.GetInt32(7), 0);
        }

        // 3. No UserLogin rows for this tenant (they live in TenantConfig).
        await using (var conn = new SqlConnection(DbConnections.TenantConfig))
        {
            await conn.OpenAsync();
            await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.UserLogin WHERE TenantId = @id;", conn);
            cmd.Parameters.AddWithValue("@id", tenant.TenantId);
            Expect(problems, "UserLogin rows for this tenant", (int)(await cmd.ExecuteScalarAsync())!, 0);
        }

        if (problems.Count > 0)
            throw new InvalidOperationException(
                "Safety checks failed (use --reset for a clean dev rerun):" + Environment.NewLine +
                string.Join(Environment.NewLine, problems.Select(p => "  - " + p)));
    }

    private static void Expect(List<string> problems, string what, int actual, int expected)
    {
        if (actual != expected)
            problems.Add($"{what}: expected {expected}, found {actual}");
    }
}