using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>
/// Runs once after the last document batch (first-load exception, ADR-002: these UPDATEs do not
/// touch ModifiedOn, nothing is indexed yet):
///   1. Guard: at most 900,000 random documents per type per year (planted codes start at 900001)
///   2. Renumber TMP- codes into real codes in date order, per type and creation year
///   3. Move DocumentNumbering past the highest random number of the as-of year
///   4. Contract.SpendToDate = sum of its linked POs (cancelled POs excluded)
/// Then the post-load checks (PASS / FAIL, docs/test-data.md section 1).
/// </summary>
public static class PostLoad
{
    public static async Task<int> RunAsync(TenantContext tenant, GeneratorOptions options)
    {
        await using var conn = new SqlConnection(DbConnections.ForDatabase(tenant.DatabaseName));
        await conn.OpenAsync();
        short asOfYear = (short)options.Settings.AsOfDate.Year;

        // 1. Guard
        var tooMany = await ScalarAsync(conn, """
            SELECT COUNT(*) FROM (
                SELECT DocTypeId, YEAR(CreatedOn) AS Y FROM dbo.Document
                WHERE DocumentCode LIKE N'TMP-%'
                GROUP BY DocTypeId, YEAR(CreatedOn)
                HAVING COUNT(*) > @max) x;
            """, ("@max", DocumentCodes.MaxRandomPerTypePerYear));
        if (tooMany > 0)
            throw new InvalidOperationException(
                $"More than {DocumentCodes.MaxRandomPerTypePerYear:N0} documents of one type in one year: codes would reach the planted range (900001+). Lower --docs.");

        // 2. Renumber, one document type at a time (smaller transactions on big runs)
        for (int docTypeId = 1; docTypeId <= 5; docTypeId++)
        {
            await ExecAsync(conn, """
                UPDATE d
                SET DocumentCode = CONCAT(n.Prefix, N'-', x.CodeYear, N'-', RIGHT(CONCAT(N'000000', x.Seq), 6))
                FROM dbo.Document d
                JOIN (SELECT DocumentId,
                             YEAR(CreatedOn) AS CodeYear,
                             ROW_NUMBER() OVER (PARTITION BY YEAR(CreatedOn)
                                                ORDER BY CreatedOn, DocumentId) AS Seq   -- DocumentId breaks ties: same seed, same codes
                      FROM dbo.Document
                      WHERE DocTypeId = @t AND DocumentCode LIKE N'TMP-%') x ON x.DocumentId = d.DocumentId
                JOIN dbo.DocumentNumbering n ON n.DocTypeId = d.DocTypeId;
                """, ("@t", docTypeId));
        }
        Console.WriteLine("  Codes renumbered in date order (per type and creation year)");

        // 3. Counters: the app continues after the highest RANDOM number (planted 900001+ ignored)
        await ExecAsync(conn, """
            UPDATE n
            SET CounterYear = @y,
                NextNumber  = ISNULL(x.MaxSeq, 0) + 1,
                ModifiedOn  = SYSUTCDATETIME()
            FROM dbo.DocumentNumbering n
            LEFT JOIN (SELECT DocTypeId, MAX(CAST(RIGHT(DocumentCode, 6) AS INT)) AS MaxSeq
                       FROM dbo.Document
                       WHERE YEAR(CreatedOn) = @y
                         AND CAST(RIGHT(DocumentCode, 6) AS INT) < @planted
                       GROUP BY DocTypeId) x ON x.DocTypeId = n.DocTypeId;
            """, ("@y", asOfYear), ("@planted", DocumentCodes.PlantedRangeStart));
        Console.WriteLine($"  DocumentNumbering moved past the highest {asOfYear} numbers");

        // 4. SpendToDate
        await ExecAsync(conn, """
            UPDATE c
            SET SpendToDate = ISNULL(x.Spend, 0)
            FROM dbo.Contract c
            LEFT JOIN (SELECT po.ContractDocumentId, SUM(d.TotalAmount) AS Spend
                       FROM dbo.PurchaseOrder po
                       JOIN dbo.Document d ON d.DocumentId = po.DocumentId
                       WHERE po.ContractDocumentId IS NOT NULL AND d.StatusId <> 9   -- not Cancelled
                       GROUP BY po.ContractDocumentId) x ON x.ContractDocumentId = c.DocumentId;
            """);
        Console.WriteLine("  Contract SpendToDate = sum of linked POs");

        return await RunChecksAsync(conn, asOfYear);
    }

    /// <summary>Each check counts problems: 0 = PASS. Returns the number of failed checks.</summary>
    private static async Task<int> RunChecksAsync(SqlConnection conn, short asOfYear)
    {
        Console.WriteLine("Post-load checks:");
        int failures = 0;

        async Task Check(string name, string sql, params (string, object)[] parameters)
        {
            var problems = await ScalarAsync(conn, sql, parameters);
            Console.ForegroundColor = problems == 0 ? ConsoleColor.Green : ConsoleColor.Red;
            Console.WriteLine(problems == 0 ? $"  PASS  {name}" : $"  FAIL  {name} ({problems:N0} problems)");
            Console.ResetColor();
            if (problems != 0) failures++;
        }

        await Check("No temporary TMP- codes left",
            "SELECT COUNT(*) FROM dbo.Document WHERE DocumentCode LIKE N'TMP-%';");

        await Check($"DocumentNumbering: CounterYear {asOfYear}, NextNumber > highest random number", """
            SELECT COUNT(*) FROM dbo.DocumentNumbering n
            WHERE n.CounterYear <> @y
               OR n.NextNumber <= ISNULL((SELECT MAX(CAST(RIGHT(d.DocumentCode, 6) AS INT))
                                          FROM dbo.Document d
                                          WHERE d.DocTypeId = n.DocTypeId AND YEAR(d.CreatedOn) = @y
                                            AND CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted), 0);
            """, ("@y", asOfYear), ("@planted", DocumentCodes.PlantedRangeStart));

        await Check("UserIdSeq is ahead of MAX(UserId)", """
            SELECT CASE WHEN (SELECT CAST(current_value AS BIGINT) FROM sys.sequences WHERE name = N'UserIdSeq')
                             >= (SELECT ISNULL(MAX(UserId), 0) FROM dbo.[User]) THEN 0 ELSE 1 END;
            """);

        string[] identityTables =
        [
            "dbo.Document|DocumentId", "dbo.RequisitionLine|LineId", "dbo.PurchaseOrderLine|LineId",
            "dbo.GoodsReceiptLine|LineId", "dbo.InvoiceLine|LineId", "dbo.ContractLine|LineId",
            "dbo.ContractClause|ClauseId", "dbo.Category|CategoryId", "dbo.Organisation|OrgId",
            "dbo.Region|RegionId", "dbo.Supplier|SupplierId", "dbo.Item|ItemId",
        ];
        var identitySql = string.Join(" + ", identityTables.Select(t =>
        {
            var parts = t.Split('|');
            return $"CASE WHEN IDENT_CURRENT('{parts[0]}') >= ISNULL((SELECT MAX({parts[1]}) FROM {parts[0]}), 0) THEN 0 ELSE 1 END";
        }));
        await Check($"IDENTITY counters ahead of their highest value ({identityTables.Length} tables)", $"SELECT {identitySql};");

        await Check("Every document has a category, organisation and region mapping", """
            SELECT COUNT(*) FROM dbo.Document d
            WHERE NOT EXISTS (SELECT 1 FROM dbo.Document_Category     x WHERE x.DocumentId = d.DocumentId)
               OR NOT EXISTS (SELECT 1 FROM dbo.Document_Organisation x WHERE x.DocumentId = d.DocumentId)
               OR NOT EXISTS (SELECT 1 FROM dbo.Document_Region       x WHERE x.DocumentId = d.DocumentId);
            """);

        await Check("No mapping to a root or outside the business tree (technical root, business root, ZZ-Test)", """
            WITH bc AS (SELECT CategoryId FROM dbo.Category WHERE ParentId = 2
                        UNION ALL SELECT c.CategoryId FROM dbo.Category c JOIN bc ON c.ParentId = bc.CategoryId),
                 bo AS (SELECT OrgId FROM dbo.Organisation WHERE ParentId = 2
                        UNION ALL SELECT o.OrgId FROM dbo.Organisation o JOIN bo ON o.ParentId = bo.OrgId),
                 br AS (SELECT RegionId FROM dbo.Region WHERE ParentId = 2
                        UNION ALL SELECT g.RegionId FROM dbo.Region g JOIN br ON g.ParentId = br.RegionId)
            SELECT (SELECT COUNT(*) FROM dbo.Document_Category     x WHERE x.CategoryId NOT IN (SELECT CategoryId FROM bc))
                 + (SELECT COUNT(*) FROM dbo.Document_Organisation x WHERE x.OrgId      NOT IN (SELECT OrgId      FROM bo))
                 + (SELECT COUNT(*) FROM dbo.Document_Region       x WHERE x.RegionId   NOT IN (SELECT RegionId   FROM br));
            """);

        await Check("PO line ReceivedQuantity = sum of its posted receipt lines", """
            SELECT COUNT(*) FROM dbo.PurchaseOrderLine pl
            WHERE pl.ReceivedQuantity <> ISNULL((SELECT SUM(gl.ReceivedQuantity)
                                                 FROM dbo.GoodsReceiptLine gl
                                                 JOIN dbo.Document gd ON gd.DocumentId = gl.DocumentId
                                                 WHERE gl.OrderLineId = pl.LineId AND gd.StatusId = 7), 0);   -- Received
            """);

        await Check("PO line InvoicedQuantity = sum of its invoice lines", """
            SELECT COUNT(*) FROM dbo.PurchaseOrderLine pl
            WHERE pl.InvoicedQuantity <> ISNULL((SELECT SUM(il.Quantity) FROM dbo.InvoiceLine il
                                                 WHERE il.OrderLineId = pl.LineId), 0);
            """);

        Console.WriteLine(failures == 0 ? "  ALL POST-LOAD CHECKS PASSED" : $"  {failures} POST-LOAD CHECK(S) FAILED");
        return failures;
    }

    private static async Task ExecAsync(SqlConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(SqlConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }
}
