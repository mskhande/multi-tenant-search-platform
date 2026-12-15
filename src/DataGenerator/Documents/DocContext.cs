using Bogus;
using DataGenerator.Rows;

namespace DataGenerator.Documents;

/// <summary>One line as planned for a chain; REQ, PO, GR and invoice lines are all built from it.</summary>
public sealed record LineSpec(
    int? ItemId, string Description, int CategoryId, decimal Quantity, byte UoMId, decimal UnitPrice, long? ContractLineId);

/// <summary>Tree nodes a document is mapped to (one set per chain: every document in it shares it).</summary>
public sealed record Mapping(int[] CategoryIds, int OrgId, int RegionId);

public sealed record ContractLineInfo(long LineId, int? ItemId, int CategoryId, string Description, byte UoMId, decimal Price);

/// <summary>What POs need to know about a contract (kept in memory after the contract phase).</summary>
public sealed record ContractInfo(long DocumentId, int SupplierId, long OwnerId, DateTime Start, DateTime End, ContractLineInfo[] Lines);

/// <summary>
/// Shared state and helpers for the document phase (contracts, then chains): ONE seeded random
/// sequence, people / supplier / item pools, dates, amounts, tree mappings and IDs.
/// Every choice is made in a fixed order, so the same seed always gives the same data,
/// whatever the batch size.
/// </summary>
public sealed class DocContext
{
    private const int SeedOffset = 6;                // trees +1/+2, suppliers +3, items +4, users +5
    private const float StarBuyerShare = 0.05f;      // ~5% of POs (session 8: star buyer)
    private const float TopSupplierShare = 0.2f;     // 20% of suppliers ...
    private const float TopSupplierUse = 0.8f;       // ... get 80% of documents
    private const float BranchItemShare = 0.8f;      // buyers mostly buy inside their category branch
    public const double ContractShareOfDocs = 0.03;  // ~30k of 1M

    private sealed record Pool(GeneratedUser[] Users, float[] Weights);

    public Randomizer R { get; }
    public GeneratorOptions Options { get; }
    public GeneratedData Data { get; }
    public string ConnectionString { get; }
    public IdCounters Ids { get; } = new();
    public int DocsGenerated { get; private set; }

    /// <summary>Nothing is dated after this day (tenants.json, never "today").</summary>
    public DateTime AsOf { get; }
    public DateTime AsOfEnd => AsOf.AddDays(1).AddSeconds(-1);
    /// <summary>Documents: Jan of (as-of year - 2). Contracts may start one year earlier.</summary>
    public DateTime ContractsFrom => new(AsOf.Year - 3, 1, 1);
    public int ContractCount => Math.Max(1, (int)Math.Round(Options.Docs * ContractShareOfDocs));

    public GeneratedUser? Star { get; }

    private readonly Dictionary<UserRole, Pool> _byRole = new();
    private readonly Dictionary<(UserRole Role, int Level, int OrgId), Pool> _byOrg = new();
    private readonly Pool _everyone;
    private readonly int[] _topSuppliers, _otherSuppliers, _serviceSuppliers;
    private readonly ItemRow[] _allItems;
    private readonly Dictionary<int, ItemRow[]> _itemsByBranch;
    private readonly List<ContractInfo> _contracts = [];
    private readonly Dictionary<long, List<ContractInfo>> _contractsByOwner = new();
    private readonly Dictionary<int, int> _invoiceSequence = new();

    private static readonly float[] YearWeights = [0.22f, 0.33f, 0.45f];                           // growth
    private static readonly int[] Months = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
    private static readonly float[] MonthWeights = [1f, 1f, 1.6f, 1f, 1f, 1.3f, 1f, 1f, 1.3f, 1f, 1f, 1.3f];  // quarter ends, March biggest

    public DocContext(GeneratorOptions options, TenantContext tenant, GeneratedData data)
    {
        Options = options;
        Data = data;
        ConnectionString = DbConnections.ForDatabase(tenant.DatabaseName);
        R = new Randomizer(options.Seed + SeedOffset);
        AsOf = options.Settings.AsOfDate.ToDateTime(TimeOnly.MinValue);

        // People: one "busyness" weight per user (mild skew), drawn in user order.
        var weights = data.Users.Select(_ => (float)Math.Pow(0.3 + 1.4 * R.Double(), 2)).ToArray();
        _everyone = new Pool(data.Users.ToArray(), weights);
        var byRole = new Dictionary<UserRole, (List<GeneratedUser> U, List<float> W)>();
        var byOrg = new Dictionary<(UserRole, int, int), (List<GeneratedUser> U, List<float> W)>();
        for (int i = 0; i < data.Users.Count; i++)
        {
            var u = data.Users[i];
            Add(byRole, u.Role, u, weights[i]);
            for (int level = 1; level <= data.OrgTree.MaxLevel; level++)
                Add(byOrg, (u.Role, level, data.OrgTree.AncestorAtLevel(u.HomeOrgId, level)), u, weights[i]);
        }
        foreach (var (key, v) in byRole) _byRole[key] = new Pool(v.U.ToArray(), v.W.ToArray());
        foreach (var (key, v) in byOrg) _byOrg[key] = new Pool(v.U.ToArray(), v.W.ToArray());
        Star = data.Users.FirstOrDefault(u => u.IsStar);

        // Suppliers: shuffled once; the first 20% are the "popular" ones. Every 10th is a services /
        // utilities supplier (used by non-PO invoices).
        var shuffled = R.Shuffle(data.SupplierIds).ToArray();
        int topCount = Math.Max(1, (int)(shuffled.Length * TopSupplierShare));
        _topSuppliers = shuffled[..topCount];
        _otherSuppliers = shuffled.Length > topCount ? shuffled[topCount..] : shuffled;
        _serviceSuppliers = shuffled.Where((_, i) => i % 10 == 0).ToArray();

        // Items grouped by their L2 category (a buyer's category grant is an L2 node).
        _allItems = data.Items.ToArray();
        _itemsByBranch = data.Items
            .GroupBy(item => data.CategoryTree.AncestorAtLevel(item.CategoryId, 2))
            .ToDictionary(g => g.Key, g => g.ToArray());
    }

    private static void Add<TKey>(Dictionary<TKey, (List<GeneratedUser> U, List<float> W)> map, TKey key, GeneratedUser u, float w)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var entry))
            map[key] = entry = (new List<GeneratedUser>(), new List<float>());
        entry.U.Add(u);
        entry.W.Add(w);
    }

    // ------------------------------------------------------------ random helpers
    /// <summary>Weighted pick; weights do not need to add up to 1.</summary>
    public T Weighted<T>(T[] items, float[] weights)
    {
        double total = 0;
        foreach (var w in weights) total += w;
        double x = R.Double() * total;
        for (int i = 0; i < items.Length; i++)
        {
            x -= weights[i];
            if (x < 0) return items[i];
        }
        return items[^1];
    }

    private double Gaussian()
    {
        double u1 = 1.0 - R.Double(), u2 = R.Double();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    public static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    // ------------------------------------------------------------ people
    private T PickFrom<T>(Pool pool, Func<GeneratedUser, T> select) => select(Weighted(pool.Users, pool.Weights));

    public GeneratedUser PickAny(UserRole role) =>
        _byRole.TryGetValue(role, out var pool) ? PickFrom(pool, u => u) : PickFrom(_everyone, u => u);

    /// <summary>A user of this role close to the org node: same ancestor at 'level', else one level up, ... else anyone.</summary>
    public GeneratedUser PickNear(UserRole role, int orgId, int level)
    {
        for (int l = Math.Min(level, Data.OrgTree.MaxLevel); l >= 1; l--)
            if (_byOrg.TryGetValue((role, l, Data.OrgTree.AncestorAtLevel(orgId, l)), out var pool))
                return PickFrom(pool, u => u);
        return PickAny(role);
    }

    public GeneratedUser PickBuyer() =>
        Star is not null && R.Bool(StarBuyerShare) ? Star : PickAny(UserRole.Buyer);

    /// <summary>1-2 different approvers near the org (approvers hold L1 grants).</summary>
    public List<GeneratedUser> PickApprovers(int orgId, int count)
    {
        var list = new List<GeneratedUser>(count);
        for (int i = 0; i < count; i++)
        {
            var a = PickNear(UserRole.Approver, orgId, 1);
            if (!list.Contains(a)) list.Add(a);
        }
        return list;
    }

    // ------------------------------------------------------------ suppliers and items
    public int PickSupplier() => R.Bool(TopSupplierUse)
        ? _topSuppliers[R.Number(0, _topSuppliers.Length - 1)]
        : _otherSuppliers[R.Number(0, _otherSuppliers.Length - 1)];

    public int PickServiceSupplier() => _serviceSuppliers[R.Number(0, _serviceSuppliers.Length - 1)];

    public ItemRow PickItem(int? branch) =>
        branch is int b && R.Bool(BranchItemShare) && _itemsByBranch.TryGetValue(b, out var items)
            ? items[R.Number(0, items.Length - 1)]
            : _allItems[R.Number(0, _allItems.Length - 1)];

    /// <summary>Family name for texts = the L2 category name ("Laptops").</summary>
    public string Family(int categoryId) =>
        Data.CategoryTree.NodeName(Data.CategoryTree.AncestorAtLevel(categoryId, 2));

    // ------------------------------------------------------------ lines and amounts
    /// <summary>1 line 45%, 2-3 35%, 4-10 17%, 11-20 3%.</summary>
    public int LineCount() => Weighted<int>([1, 2, 3, 4], [0.45f, 0.35f, 0.17f, 0.03f]) switch
    {
        1 => 1,
        2 => R.Number(2, 3),
        3 => R.Number(4, 10),
        _ => R.Number(11, 20),
    };

    /// <summary>Long tail: most $5-$500, some up to $5k, rare up to $50k.</summary>
    public decimal Price()
    {
        double p = Math.Exp(Math.Log(60) + 1.2 * Gaussian());
        return Round2((decimal)Math.Clamp(p, 5.0, 50_000.0));
    }

    public decimal Quantity(byte uomId) => uomId switch
    {
        UoMs.Hour => R.Number(1, 200),
        UoMs.Month => R.Number(1, 12),
        5 or 6 or 7 => R.Number(1, 500),                                    // KG, L, M
        _ => Math.Max(1, (int)Math.Round(1 + 49 * Math.Pow(R.Double(), 3))), // goods: mostly small
    };

    public decimal TaxRate() => Weighted<decimal>([0m, 0.05m, 0.08m, 0.10m], [0.15f, 0.25f, 0.30f, 0.30f]);

    /// <summary>
    /// One planned line: from a contract line (60% when the chain has a contract), an item line
    /// (85%, item mostly from the buyer's branch) or a free-text service line (broader L3 category).
    /// </summary>
    public LineSpec MakeLine(int? branch, ContractInfo? contract)
    {
        if (contract is not null && R.Bool(0.6f))
        {
            var cl = contract.Lines[R.Number(0, contract.Lines.Length - 1)];
            return new LineSpec(cl.ItemId, cl.Description, cl.CategoryId, Quantity(cl.UoMId), cl.UoMId, cl.Price, cl.LineId);
        }

        var item = PickItem(branch);
        if (R.Bool(0.85f))
            return new LineSpec(item.ItemId, DocText.MaybeTypo(R, item.Name), item.CategoryId,
                                Quantity(item.UoMId), item.UoMId, Price(), null);

        byte uom = R.Bool(0.7f) ? UoMs.Hour : UoMs.Month;
        int category = Data.CategoryTree.AncestorAtLevel(item.CategoryId, 3);
        var text = DocText.MaybeTypo(R, DocText.ServiceLine(R, Family(item.CategoryId)));
        decimal price = uom == UoMs.Hour ? R.Number(20, 150) : Price();
        return new LineSpec(null, text, category, Quantity(uom), uom, price, null);
    }

    // ------------------------------------------------------------ tree mappings
    /// <summary>Category / org level mix: leaf 65%, L3 18%, L2 12%, L1 5% (never the business root).</summary>
    private int MappingLevel() => Weighted<int>([4, 3, 2, 1], [0.65f, 0.18f, 0.12f, 0.05f]);

    /// <summary>
    /// Category = the lines' categories (or their ancestor at one chosen level), org = the home org
    /// (or an ancestor), region = home city / country / continent. Contracts sit higher in region.
    /// </summary>
    public Mapping MakeMapping(IEnumerable<int> lineCategoryIds, int homeOrgId, int homeCityId, bool isContract)
    {
        int categoryLevel = MappingLevel();
        var categories = lineCategoryIds.Select(c => Data.CategoryTree.AncestorAtLevel(c, categoryLevel)).Distinct().ToArray();
        int org = Data.OrgTree.AncestorAtLevel(homeOrgId, MappingLevel());
        int regionLevel = isContract
            ? Weighted<int>([3, 2, 1], [0.30f, 0.55f, 0.15f])
            : Weighted<int>([3, 2, 1], [0.85f, 0.12f, 0.03f]);
        int region = Data.RegionTree.AncestorAtLevel(homeCityId, regionLevel);
        return new Mapping(categories, org, region);
    }

    // ------------------------------------------------------------ dates
    /// <summary>Chain start: years (as-of year - 2 .. as-of year) 22/33/45, quarter-end spikes, never after as-of.</summary>
    public DateTime SampleChainStart()
    {
        int[] years = [AsOf.Year - 2, AsOf.Year - 1, AsOf.Year];
        while (true)
        {
            int year = Weighted(years, YearWeights);
            int month = Weighted(Months, MonthWeights);
            var date = new DateTime(year, month, R.Number(1, DateTime.DaysInMonth(year, month)));
            if (date <= AsOf) return date;
        }
    }

    /// <summary>CreatedOn = the business day + a time between 03:00 and 15:00 UTC (Indian office hours).</summary>
    public DateTime Created(DateTime day) => day.AddSeconds(R.Number(3 * 3600, 15 * 3600));

    public double AgeDays(DateTime day) => (AsOf - day).TotalDays;

    // ------------------------------------------------------------ contracts
    public void RegisterContract(ContractInfo contract)
    {
        _contracts.Add(contract);
        if (!_contractsByOwner.TryGetValue(contract.OwnerId, out var list))
            _contractsByOwner[contract.OwnerId] = list = [];
        list.Add(contract);
    }

    /// <summary>A contract valid on the date (and 2 weeks after): the buyer's own first, else a few random tries.</summary>
    public ContractInfo? FindContract(GeneratedUser buyer, DateTime date)
    {
        var until = date.AddDays(14);
        if (_contractsByOwner.TryGetValue(buyer.GlobalUserId, out var own))
        {
            var valid = own.Where(c => c.Start <= date && c.End >= until).ToList();
            if (valid.Count > 0) return valid[R.Number(0, valid.Count - 1)];
        }
        for (int i = 0; i < 20 && _contracts.Count > 0; i++)
        {
            var c = _contracts[R.Number(0, _contracts.Count - 1)];
            if (c.Start <= date && c.End >= until) return c;
        }
        return null;
    }

    public string NextSupplierInvoiceNumber(int supplierId, DateTime invoiceDate)
    {
        int next = _invoiceSequence.GetValueOrDefault(supplierId) + 1;
        _invoiceSequence[supplierId] = next;
        return DocText.SupplierInvoiceNumber(supplierId, next, invoiceDate);
    }

    // ------------------------------------------------------------ common rows
    /// <summary>
    /// Adds the Document row (temporary code TMP-{id}, renumbered after the load), stakeholders and
    /// the three tree mappings. The caller adds the type's header and lines.
    /// </summary>
    public void AddDocument(DocumentBatch b, long documentId, DocType type, string name, DocStatus status,
                            long creatorId, DateTime createdOn, long modifiedBy, decimal total, Mapping map,
                            List<(long Id, StakeholderKind Kind, byte? Seq)> stakeholders)
    {
        var modifiedOn = createdOn.AddSeconds(R.Number(0, 3 * 86400));
        if (modifiedOn > AsOfEnd) modifiedOn = AsOfEnd;
        if (name.Length > 500) name = name[..500];

        b.Documents.Add(new DocumentRow(documentId, DocumentCodes.TempPrefix + documentId, (int)type, name, (byte)status,
                                        creatorId, DocumentCodes.Currency, total, 0, createdOn, modifiedOn, modifiedBy));

        var seen = new HashSet<(long, StakeholderKind)>();
        foreach (var (id, kind, seq) in stakeholders)
            if (seen.Add((id, kind)))
                b.Stakeholders.Add(new DocumentStakeholderRow(documentId, id, (byte)kind, seq));

        foreach (var c in map.CategoryIds)
            b.Categories.Add(new DocumentCategoryRow(documentId, c));
        b.Organisations.Add(new DocumentOrganisationRow(documentId, map.OrgId));
        b.Regions.Add(new DocumentRegionRow(documentId, map.RegionId));

        DocsGenerated++;
    }
}
