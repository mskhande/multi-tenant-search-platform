using Bogus;
using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// Items: each one is placed on a random LEAF category (about one per leaf on average, so some
/// leaves have none and some have 2-3). Name = brand + family + model code,
/// e.g. "Kuhn Laptops KX-482". UoM is mostly "Each".
/// </summary>
public static class ItemGenerator
{
    private const int SeedOffset = 4;   // trees +1/+2, suppliers +3

    // UoMIds from 007_reference_data: 1 EA, 2 BOX, 3 PK, 4 SET, 5 KG, 6 L, 7 M, 8 HR, 9 MON, 10 LIC
    private static readonly byte[] UoMIds = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    private static readonly float[] UoMWeights = [0.60f, 0.08f, 0.08f, 0.05f, 0.05f, 0.04f, 0.03f, 0.03f, 0.02f, 0.02f];

    public static async Task RunAsync(GeneratorOptions options, TenantContext tenant, GeneratedData data)
    {
        if (data.LeafCategories.Count == 0)
            throw new InvalidOperationException("Items need leaf categories: the tree generator must run first.");

        var r = new Randomizer(options.Seed + SeedOffset);
        var faker = new Faker("en") { Random = r };

        var rows = new List<ItemRow>(options.Settings.Items);
        for (int id = 1; id <= options.Settings.Items; id++)
        {
            var leaf = data.LeafCategories[r.Number(0, data.LeafCategories.Count - 1)];
            var name = $"{faker.Name.LastName()} {leaf.Family} {r.Replace("??-###")}";
            rows.Add(new ItemRow(id, name, leaf.CategoryId, r.WeightedRandom(UoMIds, UoMWeights)));
        }

        await BulkWriter.WriteAsync(DbConnections.ForDatabase(tenant.DatabaseName), "dbo.Item", rows);
        data.Items.AddRange(rows);
        Console.WriteLine($"  dbo.Item: {rows.Count,7:N0} rows");
    }
}