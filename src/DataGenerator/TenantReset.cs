using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>
/// DEV ONLY (--reset): drops the tenant database, rebuilds it from the repo's SQL scripts
/// (000 + template 001-007 + access and search procedures) and deletes the tenant's UserLogin rows. Only tenants that passed
/// the allow-list (tenants.json) and are registered in TenantConfig ever get here.
/// </summary>
public static partial class TenantReset
{
    // Fixed list, no wildcard: an extra .sql file in the folder never runs by accident.
    private static readonly string[] TemplateScripts =
    [
        "001_masters.sql", "002_trees.sql", "003_users_access.sql", "004_documents.sql",
        "005_document_types.sql", "006_tenant_settings.sql", "007_reference_data.sql",
        "access/User_GetAccess.sql",
        "access/AccessRule_GetConfig.sql",
        "search/Document_GetForSearch.sql",
        "search/Requisition_GetForSearch.sql",
        "search/PurchaseOrder_GetForSearch.sql",
        "search/GoodsReceipt_GetForSearch.sql",
        "search/Invoice_GetForSearch.sql",
        "search/Contract_GetForSearch.sql",
    ];

    [GeneratedRegex(@"^Tenant_[A-Za-z0-9]+$")]
    private static partial Regex SafeDatabaseName();

    // A line containing only GO (optionally followed by a -- comment) ends a batch.
    [GeneratedRegex(@"^\s*GO\s*(?:--.*)?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoLine();

    public static async Task RunAsync(TenantContext tenant)
    {
        var db = tenant.DatabaseName;
        if (!SafeDatabaseName().IsMatch(db))
            throw new InvalidOperationException($"Reset refused: '{db}' is not a Tenant_ database name.");

        var tenantFolder = db["Tenant_".Length..].ToLowerInvariant();          // Tenant_Acme -> acme
        var createScript = Path.Combine(DbConnections.RepoRoot, "sql", "tenants", tenantFolder, "000_create_database.sql");
        var templateDir = Path.Combine(DbConnections.RepoRoot, "sql", "tenant-template");

        // Check every script exists BEFORE dropping anything.
        var missing = TemplateScripts.Select(f => Path.Combine(templateDir, f)).Prepend(createScript)
                                     .Where(f => !File.Exists(f)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException("Reset aborted, script(s) not found:" + Environment.NewLine +
                                                string.Join(Environment.NewLine, missing));

        Console.WriteLine($"Reset: dropping {db} ...");
        await using (var master = new SqlConnection(DbConnections.Master))
        {
            await master.OpenAsync();
            await ExecAsync(master, $"""
                IF DB_ID(N'{db}') IS NOT NULL
                BEGIN
                    ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                    DROP DATABASE [{db}];
                END
                """);
        }
        SqlConnection.ClearAllPools();   // pooled connections to the dropped DB are dead

        Console.WriteLine("Reset: running 000_create_database.sql ...");
        await RunScriptAsync(DbConnections.Master, createScript);

        foreach (var file in TemplateScripts)
        {
            Console.WriteLine($"Reset: running {file} ...");
            await RunScriptAsync(DbConnections.ForDatabase(db), Path.Combine(templateDir, file));
        }

        await using (var config = new SqlConnection(DbConnections.TenantConfig))
        {
            await config.OpenAsync();
            await using var cmd = new SqlCommand("DELETE FROM dbo.UserLogin WHERE TenantId = @id;", config);
            cmd.Parameters.AddWithValue("@id", tenant.TenantId);
            var deleted = await cmd.ExecuteNonQueryAsync();
            Console.WriteLine($"Reset: removed {deleted:N0} UserLogin rows for TenantId {tenant.TenantId}.");
        }

        Console.WriteLine("Reset: done.");
    }

    /// <summary>Runs a .sql file the way VS Code / SSMS do: split on GO, send batch by batch.</summary>
    private static async Task RunScriptAsync(string connectionString, string path)
    {
        var batches = GoLine().Split(await File.ReadAllTextAsync(path));

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();

        for (int i = 0; i < batches.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(batches[i])) continue;
            try
            {
                await ExecAsync(conn, batches[i]);
            }
            catch (SqlException ex)
            {
                throw new InvalidOperationException($"{Path.GetFileName(path)}, batch {i + 1}: {ex.Message}", ex);
            }
        }
    }

    private static async Task ExecAsync(SqlConnection conn, string sql)
    {
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 300 };
        await cmd.ExecuteNonQueryAsync();
    }
}