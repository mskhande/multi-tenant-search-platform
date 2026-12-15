using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>
/// Prints document counts per type and a few "demo personas" (busiest users, top supplier) with
/// their emails, so demos (.http file, Postman, chatbot) always log in as the same people.
/// Same seed = same personas.
/// </summary>
public static class Personas
{
    public static async Task PrintAsync(TenantContext tenant, GeneratedData data)
    {
        await using var conn = new SqlConnection(DbConnections.ForDatabase(tenant.DatabaseName));
        await conn.OpenAsync();

        Console.WriteLine("Documents per type:");
        await using (var cmd = new SqlCommand("""
            SELECT t.DocTypeName, COUNT(d.DocumentId)
            FROM dbo.DocumentType t LEFT JOIN dbo.Document d ON d.DocTypeId = t.DocTypeId
            GROUP BY t.DocTypeId, t.DocTypeName ORDER BY t.DocTypeId;
            """, conn) { CommandTimeout = 0 })
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            long total = 0;
            while (await reader.ReadAsync())
            {
                total += reader.GetInt32(1);
                Console.WriteLine($"  {reader.GetString(0),-15} {reader.GetInt32(1),10:N0}");
            }
            Console.WriteLine($"  {"Total",-15} {total,10:N0}");
        }

        Console.WriteLine("Demo personas:");
        var star = data.Users.FirstOrDefault(u => u.IsStar);
        if (star is not null)
        {
            var starPos = await CountAsync(conn, "SELECT COUNT(*) FROM dbo.Document WHERE DocTypeId = 2 AND CreatorId = @id;", star.GlobalUserId);
            var allPos = await CountAsync(conn, "SELECT COUNT(*) FROM dbo.Document WHERE DocTypeId = 2;", 0);
            Console.WriteLine($"  Star buyer      {star.FullName} <{star.Email}>: {starPos:N0} POs ({100.0 * starPos / Math.Max(1, allPos):N1}%)");
        }
        await TopCreatorAsync(conn, "Busiest buyer", 2, "POs");
        await TopCreatorAsync(conn, "Busiest AP clerk", 4, "invoices");
        await TopCreatorAsync(conn, "Busiest receiver", 3, "receipts");
        await TopCreatorAsync(conn, "Top requester", 1, "requisitions");

        await using (var cmd = new SqlCommand("""
            SELECT TOP 1 s.Name, COUNT(*) AS Docs
            FROM (SELECT SupplierId FROM dbo.PurchaseOrder
                  UNION ALL SELECT SupplierId FROM dbo.Invoice
                  UNION ALL SELECT SupplierId FROM dbo.Contract) x
            JOIN dbo.Supplier s ON s.SupplierId = x.SupplierId
            GROUP BY s.SupplierId, s.Name ORDER BY COUNT(*) DESC, s.SupplierId;
            """, conn) { CommandTimeout = 0 })
        await using (var reader = await cmd.ExecuteReaderAsync())
            if (await reader.ReadAsync())
                Console.WriteLine($"  Top supplier    {reader.GetString(0)}: {reader.GetInt32(1):N0} POs / invoices / contracts");
    }

    private static async Task TopCreatorAsync(SqlConnection conn, string label, int docTypeId, string what)
    {
        await using var cmd = new SqlCommand("""
            SELECT TOP 1 u.FirstName + N' ' + u.LastName, u.Email, COUNT(*)
            FROM dbo.Document d JOIN dbo.[User] u ON u.GlobalUserId = d.CreatorId
            WHERE d.DocTypeId = @t
            GROUP BY u.GlobalUserId, u.FirstName, u.LastName, u.Email
            ORDER BY COUNT(*) DESC, u.GlobalUserId;
            """, conn) { CommandTimeout = 0 };
        cmd.Parameters.AddWithValue("@t", docTypeId);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
            Console.WriteLine($"  {label,-15} {reader.GetString(0)} <{reader.GetString(1)}>: {reader.GetInt32(2):N0} {what}");
    }

    private static async Task<long> CountAsync(SqlConnection conn, string sql, long id)
    {
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 0 };
        cmd.Parameters.AddWithValue("@id", id);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }
}
