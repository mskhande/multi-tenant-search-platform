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

        return await RunChecksAsync(conn, asOfYear, tenant, options.Settings.ReservedTestUsers);
    }

    /// <summary>Each check counts problems: 0 = PASS. Returns the number of failed checks.</summary>
    private static async Task<int> RunChecksAsync(SqlConnection conn, short asOfYear, TenantContext tenant, int reservedTestUsers)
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

        await Check("Every random document has a category, organisation and region mapping", """
            SELECT COUNT(*) FROM dbo.Document d
            WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted
              AND (NOT EXISTS (SELECT 1 FROM dbo.Document_Category     x WHERE x.DocumentId = d.DocumentId)
                OR NOT EXISTS (SELECT 1 FROM dbo.Document_Organisation x WHERE x.DocumentId = d.DocumentId)
                OR NOT EXISTS (SELECT 1 FROM dbo.Document_Region       x WHERE x.DocumentId = d.DocumentId));
            """, ("@planted", DocumentCodes.PlantedRangeStart));

        await Check("No random document mapped to a root or outside the business tree (technical root, business root, ZZ-Test)", """
            WITH bc AS (SELECT CategoryId FROM dbo.Category WHERE ParentId = 2
                        UNION ALL SELECT c.CategoryId FROM dbo.Category c JOIN bc ON c.ParentId = bc.CategoryId),
                 bo AS (SELECT OrgId FROM dbo.Organisation WHERE ParentId = 2
                        UNION ALL SELECT o.OrgId FROM dbo.Organisation o JOIN bo ON o.ParentId = bo.OrgId),
                 br AS (SELECT RegionId FROM dbo.Region WHERE ParentId = 2
                        UNION ALL SELECT g.RegionId FROM dbo.Region g JOIN br ON g.ParentId = br.RegionId)
            SELECT (SELECT COUNT(*) FROM dbo.Document_Category x JOIN dbo.Document d ON d.DocumentId = x.DocumentId
                    WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted AND x.CategoryId NOT IN (SELECT CategoryId FROM bc))
                 + (SELECT COUNT(*) FROM dbo.Document_Organisation x JOIN dbo.Document d ON d.DocumentId = x.DocumentId
                    WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted AND x.OrgId NOT IN (SELECT OrgId FROM bo))
                 + (SELECT COUNT(*) FROM dbo.Document_Region x JOIN dbo.Document d ON d.DocumentId = x.DocumentId
                    WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted AND x.RegionId NOT IN (SELECT RegionId FROM br));
            """, ("@planted", DocumentCodes.PlantedRangeStart));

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

        // ---- Planted leak-test data (test-data.md sections 5 and 6) ----
        await Check("No random document uses a test user (creator or stakeholder)", """
            SELECT (SELECT COUNT(*) FROM dbo.Document d
                    WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted AND d.CreatorId % 10000000000 <= @reserved)
                 + (SELECT COUNT(*) FROM dbo.Document_Stakeholder s JOIN dbo.Document d ON d.DocumentId = s.DocumentId
                    WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) < @planted AND s.StakeholderId % 10000000000 <= @reserved);
            """, ("@planted", DocumentCodes.PlantedRangeStart), ("@reserved", reservedTestUsers));

        if (tenant.DatabaseName == "Tenant_Acme")
            await Check("Planted documents match the specification (23 groups, 188 documents)", PlantedGroupsSql,
                        ("@planted", DocumentCodes.PlantedRangeStart));
        else
            await Check("No planted documents in this tenant",
                "SELECT COUNT(*) FROM dbo.Document WHERE TRY_CAST(RIGHT(DocumentCode, 6) AS INT) >= @planted;",
                ("@planted", DocumentCodes.PlantedRangeStart));

        Console.WriteLine(failures == 0 ? "  ALL POST-LOAD CHECKS PASSED" : $"  {failures} POST-LOAD CHECK(S) FAILED");
        return failures;
    }

    /// <summary>
    /// The tables of test-data.md section 6, written out a second time on purpose: a typo in
    /// PlantedDocuments.cs shows up here. Compares data only; it never evaluates access rules.
    /// Result = groups that are missing, extra or different ('-' = no mapping).
    /// </summary>
    private const string PlantedGroupsSql = """
        WITH expected AS (
            SELECT * FROM (VALUES
                    (N'ZZ-P01', 2, 40, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test A', 1, 0),
                    (N'ZZ-P02', 2, 10, N'ZZ-Test A1', N'ZZ-Test A1', N'ZZ-Test A1', 1, 0),
                    (N'ZZ-P03', 2,  5, N'ZZ-Test A1a', N'ZZ-Test A1a', N'ZZ-Test A1a', 1, 0),
                    (N'ZZ-P04', 2,  5, N'ZZ-Test', N'ZZ-Test', N'ZZ-Test', 1, 0),
                    (N'ZZ-P05', 2, 25, N'ZZ-Test A', N'ZZ-Test B', N'ZZ-Test A', 1, 0),
                    (N'ZZ-P06', 2,  8, N'ZZ-Test A', N'-', N'ZZ-Test A', 1, 0),
                    (N'ZZ-P07', 2, 12, N'ZZ-Test B', N'ZZ-Test B', N'ZZ-Test B', 1, 0),
                    (N'ZZ-P08', 2,  9, N'ZZ-Test B1', N'ZZ-Test B1', N'ZZ-Test B1', 1, 0),
                    (N'ZZ-P09', 2,  4, N'ZZ-Test B1a', N'ZZ-Test B1a', N'ZZ-Test B1a', 1, 0),
                    (N'ZZ-P10', 2,  7, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 1, 0),
                    (N'ZZ-P11', 2, 12, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 5, 0),
                    (N'ZZ-P12', 2,  5, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 1, 1),
                    (N'ZZ-P13', 2,  3, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 6, 0),
                    (N'ZZ-P14', 2,  6, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 4, 0),
                    (N'ZZ-P15', 2,  4, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 12, 0),
                    (N'ZZ-I01', 4,  6, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test A', 1, 0),
                    (N'ZZ-I02', 4,  2, N'ZZ-Test B2', N'ZZ-Test B2', N'ZZ-Test B2', 14, 0),
                    (N'ZZ-C01', 5,  5, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test B1', 1, 0),
                    (N'ZZ-C02', 5,  3, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test B1a', 1, 0),
                    (N'ZZ-C03', 5,  4, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test B', 1, 0),
                    (N'ZZ-C04', 5,  2, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test', 1, 0),
                    (N'ZZ-C05', 5,  6, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test B2', 1, 0),
                    (N'ZZ-C06', 5,  5, N'ZZ-Test A', N'ZZ-Test A', N'ZZ-Test A', 1, 0)
                ) v (Grp, DocTypeId, Docs, Cat, Org, Reg, CreatorUserId, Stakeholders)),
             planted AS (
                SELECT LEFT(d.DocumentName, 6) AS Grp, d.DocTypeId, d.CreatorId % 10000000000 AS CreatorUserId,
                       ISNULL((SELECT STRING_AGG(n.Name, N',') FROM dbo.Document_Category x
                               JOIN dbo.Category n ON n.CategoryId = x.CategoryId WHERE x.DocumentId = d.DocumentId), N'-') AS Cat,
                       ISNULL((SELECT STRING_AGG(n.Name, N',') FROM dbo.Document_Organisation x
                               JOIN dbo.Organisation n ON n.OrgId = x.OrgId WHERE x.DocumentId = d.DocumentId), N'-') AS Org,
                       ISNULL((SELECT STRING_AGG(n.Name, N',') FROM dbo.Document_Region x
                               JOIN dbo.Region n ON n.RegionId = x.RegionId WHERE x.DocumentId = d.DocumentId), N'-') AS Reg,
                       (SELECT COUNT(*) FROM dbo.Document_Stakeholder s WHERE s.DocumentId = d.DocumentId) AS Stakeholders
                FROM dbo.Document d
                WHERE TRY_CAST(RIGHT(d.DocumentCode, 6) AS INT) >= @planted),
             actual AS (
                SELECT Grp, DocTypeId, Cat, Org, Reg, CreatorUserId, Stakeholders, COUNT(*) AS Docs
                FROM planted GROUP BY Grp, DocTypeId, Cat, Org, Reg, CreatorUserId, Stakeholders)
        SELECT COUNT(*)
        FROM expected e
        FULL JOIN actual a ON a.Grp = e.Grp AND a.DocTypeId = e.DocTypeId AND a.Docs = e.Docs
                          AND a.Cat = e.Cat AND a.Org = e.Org AND a.Reg = e.Reg
                          AND a.CreatorUserId = e.CreatorUserId AND a.Stakeholders = e.Stakeholders
        WHERE e.Grp IS NULL OR a.Grp IS NULL;
        """;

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
