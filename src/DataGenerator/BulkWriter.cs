using System.Data;
using System.Reflection;
using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>
/// Writes a list of row objects to one SQL table with SqlBulkCopy.
/// Columns are matched BY NAME (property name = column name), never by position.
/// Constraints, foreign keys and triggers stay ON (ADR-002: the database still enforces its rules).
/// Two ways to call it:
///   - own connection (masters, trees, users): one table, committed on its own
///   - shared connection + transaction (document batches): many tables, all or nothing
/// </summary>
public static class BulkWriter
{
    private const SqlBulkCopyOptions Options =
        SqlBulkCopyOptions.CheckConstraints |   // CHECK + foreign keys are checked
        SqlBulkCopyOptions.FireTriggers |       // tree loop triggers run
        SqlBulkCopyOptions.KeepIdentity |       // our IDs are kept, not replaced by SQL
        SqlBulkCopyOptions.TableLock;           // faster; fine for a first load

    /// <summary>One table, own connection, committed on its own.</summary>
    public static async Task WriteAsync<T>(string connectionString, string tableName, IReadOnlyCollection<T> rows)
    {
        if (rows.Count == 0) return;

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await CopyAsync(conn, transaction: null, tableName, rows);
    }

    /// <summary>One table inside the caller's transaction (the caller commits or rolls back).</summary>
    public static async Task WriteAsync<T>(SqlConnection conn, SqlTransaction transaction, string tableName, IReadOnlyCollection<T> rows)
    {
        if (rows.Count == 0) return;
        await CopyAsync(conn, transaction, tableName, rows);
    }

    private static async Task CopyAsync<T>(SqlConnection conn, SqlTransaction? transaction, string tableName, IReadOnlyCollection<T> rows)
    {
        var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        var table = new DataTable();
        foreach (var p in properties)
            table.Columns.Add(p.Name, Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType);

        foreach (var row in rows)
        {
            var values = new object[properties.Length];
            for (int i = 0; i < properties.Length; i++)
                values[i] = properties[i].GetValue(row) ?? DBNull.Value;
            table.Rows.Add(values);
        }

        using var bulk = new SqlBulkCopy(conn, Options, transaction)
        {
            DestinationTableName = tableName,
            BatchSize = 10_000,          // rows per round trip (not our document batch)
            BulkCopyTimeout = 0          // no timeout: big loads may take minutes
        };
        foreach (var p in properties)
            bulk.ColumnMappings.Add(p.Name, p.Name);

        await bulk.WriteToServerAsync(table);
    }
}
