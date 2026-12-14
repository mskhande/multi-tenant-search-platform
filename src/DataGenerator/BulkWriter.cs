using System.Data;
using System.Reflection;
using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>
/// Writes a list of row objects to one SQL table with SqlBulkCopy.
/// Columns are matched BY NAME (property name = column name), never by position.
/// Constraints, foreign keys and triggers stay ON (ADR-002: the database still enforces its rules).
/// </summary>
public static class BulkWriter
{
    private const SqlBulkCopyOptions Options =
        SqlBulkCopyOptions.CheckConstraints |   // CHECK + foreign keys are checked
        SqlBulkCopyOptions.FireTriggers |       // tree loop triggers run
        SqlBulkCopyOptions.KeepIdentity |       // our IDs are kept, not replaced by SQL
        SqlBulkCopyOptions.TableLock;           // faster; fine for a first load

    public static async Task WriteAsync<T>(string connectionString, string tableName, IReadOnlyCollection<T> rows)
    {
        if (rows.Count == 0) return;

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

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();

        using var bulk = new SqlBulkCopy(conn, Options, externalTransaction: null)
        {
            DestinationTableName = tableName,
            BatchSize = 10_000,
            BulkCopyTimeout = 0          // no timeout: big loads may take minutes
        };
        foreach (var p in properties)
            bulk.ColumnMappings.Add(p.Name, p.Name);

        await bulk.WriteToServerAsync(table);
    }
}