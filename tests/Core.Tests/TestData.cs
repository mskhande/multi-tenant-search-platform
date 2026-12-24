using Core.Rules;
using Core.Search;

namespace Core.Tests;

/// <summary>The seeded rule configuration (007_reference_data.sql) and helpers shared by the tests.</summary>
internal static class TestData
{
    public const int REQ = 1, PO = 2, GR = 3, INV = 4, Contract = 5;
    public static readonly int[] AllTypes = { REQ, PO, GR, INV, Contract };

    // The 5 seeded words (007 block 9).
    public static readonly RuleAttributeInfo[] Seeded =
    {
        new("Creator",      RuleAttributeKind.UserRef, "document.creatorId",       null),
        new("Stakeholder",  RuleAttributeKind.UserRef, "document.stakeholders.id", null),
        new("Category",     RuleAttributeKind.Tree,    "document.category",        null),
        new("Organisation", RuleAttributeKind.Tree,    "document.organisation",    null),
        new("Region",       RuleAttributeKind.Tree,    "document.region",          null),
    };

    // The real mapping file, so the words are checked against what is really indexed.
    public static readonly MappingFields Fields =
        MappingFields.FromFile(RepoFiles.Get("es", "tenant-template", "index_v1.json"));

    // The 3 seeded rules of one type (007 blocks 10-11): Full / Admin AnyOf + Restricted NoneOf, Semi, default.
    public static List<AccessRuleInfo> SeededRules(int docTypeId, string rule1)
    {
        int Activity(int level) => docTypeId * 1000 + level;     // 1 Full, 2 Semi, 3 Admin, 4 Restricted
        int id = docTypeId * 10;
        return new List<AccessRuleInfo>
        {
            new(id + 1, docTypeId, 1, false, rule1, new List<RuleCondition>
            {
                new(Activity(1), ConditionType.AnyOf),
                new(Activity(3), ConditionType.AnyOf),
                new(Activity(4), ConditionType.NoneOf),
            }),
            new(id + 2, docTypeId, 2, false, "Creator | Stakeholder", new List<RuleCondition>
            {
                new(Activity(2), ConditionType.AnyOf),
            }),
            new(id + 3, docTypeId, 1000, true, "Creator", new List<RuleCondition>()),
        };
    }

    public static List<AccessRuleInfo> AllSeededRules() =>
        SeededRules(REQ, "Creator | Stakeholder | Organisation")
            .Concat(SeededRules(PO, "Creator | Stakeholder | (Category & Organisation)"))
            .Concat(SeededRules(GR, "Creator | Stakeholder | Organisation"))
            .Concat(SeededRules(INV, "Creator | Stakeholder | Organisation"))
            .Concat(SeededRules(Contract, "Creator | Stakeholder | (Category & Organisation & Region)"))
            .ToList();

    // Seeded directions (007 block 8): Contract Both on all three trees, everything else Down.
    public static List<DirectionSetting> SeededDirections() =>
        AllTypes.SelectMany(t => new[] { "Category", "Organisation", "Region" }
                .Select(tree => new DirectionSetting(t, tree, t == Contract ? TreeDirection.Both : TreeDirection.Down)))
            .ToList();

    public static TenantRules Rules(List<AccessRuleInfo>? rules = null, params RuleAttributeInfo[] extra) =>
        TenantRules.Build(Seeded.Concat(extra).ToList(), rules ?? AllSeededRules(), SeededDirections(), AllTypes, Fields);

    // ZZ-Test nodes in Acme (order ZZ, A, B, A1, B1, B2, A1a, B1a); technical root = 1.
    public const int CatZZ = 65075, CatA = 65076, OrgZZ = 4948, OrgA = 4949, RegZZ = 299, RegA = 300, RegB = 301, RegB1 = 303;

    public static UserAccess User(long globalUserId, int[] activities,
        (int[] Nodes, int[] Ancestors)? category = null,
        (int[] Nodes, int[] Ancestors)? organisation = null,
        (int[] Nodes, int[] Ancestors)? region = null,
        bool isActive = true)
    {
        var trees = new Dictionary<TreeKind, TreeGrants>();
        if (category is { } c) trees[TreeKind.Category] = new TreeGrants(c.Nodes, c.Ancestors);
        if (organisation is { } o) trees[TreeKind.Organisation] = new TreeGrants(o.Nodes, o.Ancestors);
        if (region is { } r) trees[TreeKind.Region] = new TreeGrants(r.Nodes, r.Ancestors);
        return new UserAccess(globalUserId, isActive, activities.ToHashSet(), trees, new List<string>());
    }
}
