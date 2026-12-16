using Bogus;
using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// Builds the Category, Organisation and Region trees under their business roots, level by level:
/// each level is bulk-inserted before the next, so the loop triggers always find the parent.
/// IDs are sequential from 3 (1 = technical root, 2 = business root, both from 007_reference_data).
/// Last, each tree gets the hidden ZZ-Test branch (planted leak-test data, test-data.md section 3),
/// beside the business root. It comes after the random nodes, so their IDs never change.
/// </summary>
public static class TreeGenerator
{
    private const int TechnicalRootId = 1;
    private const int BusinessRootId = 2;
    private const int FirstGeneratedId = 3;
    private const int MaxDepth = 4;            // business root + 4 levels (test-data.md)
    private const int CategorySeedOffset = 1;  // own seed per tree: adding a tree never shifts another
    private const int OrgSeedOffset = 2;

    private sealed record Node(int Id, string Label);   // Label = segment / family / function, used for names

    public static async Task RunAsync(GeneratorOptions options, TenantContext tenant, GeneratedData data)
    {
        var conn = DbConnections.ForDatabase(tenant.DatabaseName);
        await BuildCategoryAsync(options, conn, data);
        await BuildOrganisationAsync(options, conn, data);
        await BuildRegionAsync(conn, data);

        // ZZ-Test branch: after the random nodes (IDs continue), before the index is loaded (so it knows them).
        data.ZzCategory = await AddZzTestAsync(conn, "dbo.Category", NextId(data.CategoryLevels),
            (id, parentId, name) => new CategoryRow(id, parentId, name));
        data.ZzOrg = await AddZzTestAsync(conn, "dbo.Organisation", NextId(data.OrgLevels),
            (id, parentId, name) => new OrganisationRow(id, parentId, name));
        data.ZzRegion = await AddZzTestAsync(conn, "dbo.Region", NextId(data.RegionLevels),
            (id, parentId, name) => new RegionRow(id, parentId, name));

        // Parent / level lookups for users and documents (home org, grants, ancestor mappings).
        data.CategoryTree = await TreeIndex.LoadAsync(conn, "dbo.Category", "CategoryId", "Category");
        data.OrgTree = await TreeIndex.LoadAsync(conn, "dbo.Organisation", "OrgId", "Organisation");
        data.RegionTree = await TreeIndex.LoadAsync(conn, "dbo.Region", "RegionId", "Region");
    }

    // ------------------------------ Category ------------------------------
    private static async Task BuildCategoryAsync(GeneratorOptions options, string conn, GeneratedData data)
    {
        var r = new Randomizer(options.Seed + CategorySeedOffset);
        var l4Combos = (from a in TreeNames.L4Adjectives from g in TreeNames.L4Grades select (a, g)).ToArray();

        var (levels, hasChildren) = await BuildLevelsAsync(
            options.Settings.CategoryLevels, r, conn, "dbo.Category",
            capacity: (depth, parent) => depth switch
            {
                1 => TreeNames.Segments.Length,
                2 => FindSegment(parent.Label).Families.Length,
                3 => TreeNames.CategoryQualifiers.Length,
                _ => l4Combos.Length
            },
            names: (depth, parent, count) => depth switch
            {
                1 => r.Shuffle(TreeNames.Segments).Take(count).Select(s => (s.Name, s.Name)),
                2 => r.Shuffle(FindSegment(parent.Label).Families).Take(count).Select(f => (f, f)),
                3 => r.Shuffle(TreeNames.CategoryQualifiers).Take(count).Select(q => ($"{q} {parent.Label}", parent.Label)),
                _ => r.Shuffle(l4Combos).Take(count).Select(c => ($"{c.a} {parent.Label} {c.g}", parent.Label))
            },
            makeRow: (id, parentId, name) => new CategoryRow(id, parentId, name));

        foreach (var level in levels)
        {
            data.CategoryLevels.Add(level.Select(n => n.Id).ToArray());
            data.LeafCategories.AddRange(level
                .Where(n => !hasChildren.Contains(n.Id))
                .Select(n => new LeafCategory(n.Id, n.Label)));
        }
    }

    private static Segment FindSegment(string name) => TreeNames.Segments.First(s => s.Name == name);

    // ---------------------------- Organisation ----------------------------
    private static async Task BuildOrganisationAsync(GeneratorOptions options, string conn, GeneratedData data)
    {
        var r = new Randomizer(options.Seed + OrgSeedOffset);
        int costCentreNo = 0;

        var (levels, _) = await BuildLevelsAsync(
            options.Settings.OrgLevels, r, conn, "dbo.Organisation",
            capacity: (depth, parent) => depth switch
            {
                1 => TreeNames.BusinessUnits.Length,
                2 => TreeNames.Functions.Length,
                3 => TreeNames.TeamTypes.Count(t => t != parent.Label),   // no "Operations Operations"
                _ => int.MaxValue                                         // cost centres: unlimited
            },
            names: (depth, parent, count) => depth switch
            {
                1 => r.Shuffle(TreeNames.BusinessUnits).Take(count).Select(b => (b, b)),
                2 => r.Shuffle(TreeNames.Functions).Take(count).Select(f => (f, f)),
                3 => r.Shuffle(TreeNames.TeamTypes.Where(t => t != parent.Label)).Take(count)
                      .Select(t => ($"{parent.Label} {t}", parent.Label)),
                _ => Enumerable.Range(0, count).Select(_ => ($"CC-{++costCentreNo:D5}", parent.Label))
            },
            makeRow: (id, parentId, name) => new OrganisationRow(id, parentId, name));

        foreach (var level in levels)
            data.OrgLevels.Add(level.Select(n => n.Id).ToArray());
    }

    // ------------------------------- Region -------------------------------
    // Fixed list (6 continents / 40 countries / 250 cities), same for every tenant: no randomness.
    private static async Task BuildRegionAsync(string conn, GeneratedData data)
    {
        int nextId = FirstGeneratedId;

        var continentRows = new List<RegionRow>();
        var continentIds = new int[TreeNames.Continents.Length];
        for (int c = 0; c < TreeNames.Continents.Length; c++)
        {
            continentIds[c] = nextId++;
            continentRows.Add(new RegionRow(continentIds[c], BusinessRootId, TreeNames.Continents[c].Name));
        }

        var countryRows = new List<RegionRow>();
        var countries = new List<(int Id, Country Country)>();
        for (int c = 0; c < TreeNames.Continents.Length; c++)
            foreach (var country in TreeNames.Continents[c].Countries)
            {
                var id = nextId++;
                countryRows.Add(new RegionRow(id, continentIds[c], country.Name));
                countries.Add((id, country));
            }

        var cityRows = new List<RegionRow>();
        foreach (var (countryId, country) in countries)
            foreach (var city in country.Cities)
                cityRows.Add(new RegionRow(nextId++, countryId, city));

        foreach (var (rows, depth) in new[] { (continentRows, 1), (countryRows, 2), (cityRows, 3) })
        {
            await BulkWriter.WriteAsync(conn, "dbo.Region", rows);
            Console.WriteLine($"  dbo.Region L{depth}: {rows.Count,7:N0} nodes");
            data.RegionLevels.Add(rows.Select(x => x.RegionId).ToArray());
        }
    }

    // ------------------------------ ZZ-Test -------------------------------
    /// <summary>First free ID after the random nodes of a tree.</summary>
    private static int NextId(List<int[]> levels) => FirstGeneratedId + levels.Sum(level => level.Length);

    /// <summary>
    /// Adds the 8 ZZ-Test nodes under the technical root (same shape in all three trees),
    /// parents first. No randomness. Returns their IDs for the planted users and documents.
    /// </summary>
    private static async Task<ZzTestNodes> AddZzTestAsync<TRow>(
        string conn, string table, int firstId, Func<int, int, string, TRow> makeRow)
    {
        var n = new ZzTestNodes(
            Zz: firstId,
            A: firstId + 1, B: firstId + 2,
            A1: firstId + 3, B1: firstId + 4, B2: firstId + 5,
            A1a: firstId + 6, B1a: firstId + 7);

        var levels = new List<TRow[]>
        {
            new[] { makeRow(n.Zz, TechnicalRootId, "ZZ-Test") },
            new[] { makeRow(n.A, n.Zz, "ZZ-Test A"), makeRow(n.B, n.Zz, "ZZ-Test B") },
            new[] { makeRow(n.A1, n.A, "ZZ-Test A1"), makeRow(n.B1, n.B, "ZZ-Test B1"), makeRow(n.B2, n.B, "ZZ-Test B2") },
            new[] { makeRow(n.A1a, n.A1, "ZZ-Test A1a"), makeRow(n.B1a, n.B1, "ZZ-Test B1a") },
        };
        foreach (var rows in levels)
            await BulkWriter.WriteAsync<TRow>(conn, table, rows);

        Console.WriteLine($"  {table} ZZ-Test: {levels.Sum(rows => rows.Length)} nodes (IDs {n.Zz}..{n.B1a})");
        return n;
    }

    // ------------------------------ Shared --------------------------------
    /// <summary>Creates the levels under the business root, inserting one level at a time.</summary>
    private static async Task<(List<List<Node>> Levels, HashSet<int> HasChildren)> BuildLevelsAsync<TRow>(
        int[] levelTargets, Randomizer r, string conn, string table,
        Func<int, Node, int> capacity,
        Func<int, Node, int, IEnumerable<(string Name, string Label)>> names,
        Func<int, int, string, TRow> makeRow)
    {
        if (levelTargets.Length is < 1 or > MaxDepth)
            throw new InvalidOperationException($"{table}: 1 to {MaxDepth} levels allowed, tenants.json has {levelTargets.Length}.");

        int nextId = FirstGeneratedId;
        var parents = new List<Node> { new(BusinessRootId, "") };
        var levels = new List<List<Node>>();
        var hasChildren = new HashSet<int>();

        for (int depth = 1; depth <= levelTargets.Length; depth++)
        {
            var caps = parents.Select(p => capacity(depth, p)).ToArray();
            var counts = Distribute(levelTargets[depth - 1], caps, r, table, depth);

            var current = new List<Node>();
            var rows = new List<TRow>();
            for (int i = 0; i < parents.Count; i++)
            {
                if (counts[i] == 0) continue;
                hasChildren.Add(parents[i].Id);
                foreach (var (name, label) in names(depth, parents[i], counts[i]))
                {
                    var node = new Node(nextId++, label);
                    rows.Add(makeRow(node.Id, parents[i].Id, name));
                    current.Add(node);
                }
            }

            await BulkWriter.WriteAsync(conn, table, rows);
            Console.WriteLine($"  {table} L{depth}: {rows.Count,7:N0} nodes");
            levels.Add(current);
            parents = current;
        }
        return (levels, hasChildren);
    }

    /// <summary>
    /// Splits 'total' children over the parents unevenly (random weight 0.3-1.7 each),
    /// never more than a parent's capacity (available unique names). Sum is exactly 'total'.
    /// </summary>
    private static int[] Distribute(int total, int[] caps, Randomizer r, string table, int depth)
    {
        long capacity = caps.Sum(c => (long)c);
        if (total > capacity)
            throw new InvalidOperationException($"{table} L{depth}: {total:N0} nodes requested but only {capacity:N0} unique names available.");

        var weights = caps.Select(_ => r.Double(0.3, 1.7)).ToArray();
        double weightSum = weights.Sum();

        var counts = new int[caps.Length];
        for (int i = 0; i < caps.Length; i++)
            counts[i] = (int)Math.Min(caps[i], Math.Floor(total * weights[i] / weightSum));

        int remaining = total - counts.Sum();
        while (remaining > 0)
        {
            int i = r.Number(0, caps.Length - 1);
            if (counts[i] < caps[i]) { counts[i]++; remaining--; }
        }
        return counts;
    }
}