using Infrastructure;

namespace SecurityTests;

public sealed record PlantedDoc(long DocumentId, int DocTypeId, string Code, string Group);

/// <summary>
/// Facts read from SQL before the tests: which IDs the planted documents have, and plain totals for the
/// two admins and the Globex twin. Structural counts only, no access rules. Read-only.
/// </summary>
public sealed record SqlFacts(
    IReadOnlyList<PlantedDoc> Planted,
    IReadOnlyDictionary<int, long> PlatformAdminCounts,
    IReadOnlyDictionary<int, long> TenantAdminCounts,
    long HighestAcmeId,
    IReadOnlyDictionary<int, long> GlobexCounts,
    IReadOnlyDictionary<long, string> GlobexCodes,
    IReadOnlyDictionary<int, string[]> RuleLines)
{
    // A document counts when it has a mapping in every tree that its type's first rule uses
    // (docs/test-data.md section 7): Organisation always, Category for PO + Contract, Region for Contract.
    private const string AdminCounts =
        """
        WITH ZzCategory AS (
            SELECT CategoryId FROM dbo.Category WHERE Name = N'ZZ-Test' AND ParentId = 1
            UNION ALL
            SELECT c.CategoryId FROM dbo.Category c JOIN ZzCategory z ON c.ParentId = z.CategoryId
        ), ZzOrganisation AS (
            SELECT OrgId FROM dbo.Organisation WHERE Name = N'ZZ-Test' AND ParentId = 1
            UNION ALL
            SELECT o.OrgId FROM dbo.Organisation o JOIN ZzOrganisation z ON o.ParentId = z.OrgId
        ), ZzRegion AS (
            SELECT RegionId FROM dbo.Region WHERE Name = N'ZZ-Test' AND ParentId = 1
            UNION ALL
            SELECT r.RegionId FROM dbo.Region r JOIN ZzRegion z ON r.ParentId = z.RegionId
        ), ZzDocument AS (
            SELECT m.DocumentId FROM dbo.Document_Category m JOIN ZzCategory z ON z.CategoryId = m.CategoryId
            UNION
            SELECT m.DocumentId FROM dbo.Document_Organisation m JOIN ZzOrganisation z ON z.OrgId = m.OrgId
            UNION
            SELECT m.DocumentId FROM dbo.Document_Region m JOIN ZzRegion z ON z.RegionId = m.RegionId
        )
        SELECT d.DocTypeId, COUNT_BIG(*) AS Documents, COUNT_BIG(z.DocumentId) AS TestDocuments
        FROM dbo.Document d
        LEFT JOIN ZzDocument z ON z.DocumentId = d.DocumentId
        WHERE d.IsDeleted = 0
          AND EXISTS (SELECT 1 FROM dbo.Document_Organisation m WHERE m.DocumentId = d.DocumentId)
          AND (d.DocTypeId NOT IN (2, 5) OR EXISTS (SELECT 1 FROM dbo.Document_Category m WHERE m.DocumentId = d.DocumentId))
          AND (d.DocTypeId <> 5 OR EXISTS (SELECT 1 FROM dbo.Document_Region m WHERE m.DocumentId = d.DocumentId))
        GROUP BY d.DocTypeId;
        """;

    public static async Task<SqlFacts> ReadAsync()
    {
        await using var acme = await TenantSession.OpenAsync(await TenantResolver.FindAsync("Tenant_Acme"));
        await using var globex = await TenantSession.OpenAsync(await TenantResolver.FindAsync("Tenant_Globex"));

        var planted = await acme.QueryAsync<DocRow>(
            """
            SELECT DocumentId, DocTypeId, DocumentCode, DocumentName
            FROM dbo.Document
            WHERE DocumentName LIKE N'ZZ-[PIC][0-9][0-9]-[0-9][0-9][0-9]' AND IsDeleted = 0;
            """);
        var admin = await acme.QueryAsync<CountRow>(AdminCounts);
        var twin = await globex.QueryAsync<CountRow>(AdminCounts);
        var highest = await acme.QueryAsync<long>("SELECT MAX(DocumentId) FROM dbo.Document;");
        var globexDocs = await globex.QueryAsync<DocRow>("SELECT DocumentId, DocTypeId, DocumentCode, DocumentName FROM dbo.Document WHERE IsDeleted = 0;");

        // Each type's rules as text, with activity LEVELS (1 Full, 2 Semi, ...) so types can be compared.
        var rules = await acme.QueryAsync<RuleRow>(
            """
            SELECT r.DocTypeId, CONCAT(r.Priority, N' | default ', r.IsDefault, N' | ', r.Expression, N' | condition ',
                                       c.ConditionType, N' level ', c.ActivityId - r.DocTypeId * 1000) AS Line
            FROM dbo.AccessRule r
            LEFT JOIN dbo.AccessRule_Activity c ON c.RuleId = r.RuleId
            UNION ALL
            SELECT s.DocTypeId, CONCAT(N'direction ', a.Token, N' ', s.Direction)
            FROM dbo.DocumentTypeSetting s
            JOIN dbo.RuleAttribute a ON a.RuleAttributeId = s.RuleAttributeId;
            """);

        return new SqlFacts(
            planted.Select(d => new PlantedDoc(d.DocumentId, d.DocTypeId, d.DocumentCode, d.DocumentName.Substring(3, 3))).ToList(),
            admin.ToDictionary(c => c.DocTypeId, c => c.Documents),
            admin.ToDictionary(c => c.DocTypeId, c => c.Documents - c.TestDocuments),
            highest.Single(),
            twin.ToDictionary(c => c.DocTypeId, c => c.Documents),
            globexDocs.ToDictionary(d => d.DocumentId, d => d.DocumentCode),
            rules.GroupBy(r => r.DocTypeId).ToDictionary(g => g.Key, g => g.Select(r => r.Line).Order(StringComparer.Ordinal).ToArray()));
    }

    private sealed class DocRow
    {
        public long DocumentId { get; init; }
        public int DocTypeId { get; init; }
        public string DocumentCode { get; init; } = "";
        public string DocumentName { get; init; } = "";
    }

    private sealed class CountRow
    {
        public int DocTypeId { get; init; }
        public long Documents { get; init; }
        public long TestDocuments { get; init; }
    }

    private sealed class RuleRow
    {
        public int DocTypeId { get; init; }
        public string Line { get; init; } = "";
    }
}
