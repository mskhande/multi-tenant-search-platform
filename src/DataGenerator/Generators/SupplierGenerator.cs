using Bogus;
using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// Suppliers: 60% Indian / 40% global company names (Bogus). About 10% are near-duplicates of an
/// earlier supplier ("Sharma Group" + "Sharma Group India") for the fuzzy-search demo.
/// The 80/20 popularity (20% of suppliers get 80% of documents) is applied later,
/// when documents pick their supplier (session 8).
/// </summary>
public static class SupplierGenerator
{
    private const int SeedOffset = 3;                 // trees use +1 / +2
    private const float IndianShare = 0.6f;
    private const float NearDuplicateShare = 0.1f;

    private static readonly string[] BranchSuffixes =
        ["India", "US", "UK", "Europe", "Asia Pacific", "Pvt Ltd", "Inc", "Services", "Global"];

    public static async Task RunAsync(GeneratorOptions options, TenantContext tenant, GeneratedData data)
    {
        var r = new Randomizer(options.Seed + SeedOffset);
        var indian = new Faker("en_IND") { Random = r };   // both fakers share ONE random chain
        var global = new Faker("en") { Random = r };

        var rows = new List<SupplierRow>(options.Settings.Suppliers);
        for (int id = 1; id <= options.Settings.Suppliers; id++)
        {
            string name;
            if (rows.Count > 0 && r.Bool(NearDuplicateShare))
            {
                var original = rows[r.Number(0, rows.Count - 1)].Name;
                name = $"{original} {r.ArrayElement(BranchSuffixes)}";
            }
            else
            {
                var faker = r.Bool(IndianShare) ? indian : global;
                name = faker.Company.CompanyName();
            }
            rows.Add(new SupplierRow(id, name));
        }

        await BulkWriter.WriteAsync(DbConnections.ForDatabase(tenant.DatabaseName), "dbo.Supplier", rows);
        data.SupplierIds.AddRange(rows.Select(s => s.SupplierId));
        Console.WriteLine($"  dbo.Supplier: {rows.Count,7:N0} rows");
    }
}