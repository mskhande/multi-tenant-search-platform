namespace SecurityTests;

/// <summary>
/// docs/test-data.md sections 5-7, copied by hand. Never calculated from the access rules, so a mistake
/// in the rule engine cannot hide here. Changing planted data means changing the document AND this file.
/// </summary>
public static class Expected
{
    public const int REQ = 1, PO = 2, GR = 3, INV = 4, CON = 5;

    /// <summary>Planted group -> number of documents (section 6). 188 in total.</summary>
    public static readonly IReadOnlyDictionary<string, int> Groups = new Dictionary<string, int>
    {
        ["P01"] = 40, ["P02"] = 10, ["P03"] = 5, ["P04"] = 5, ["P05"] = 25, ["P06"] = 8, ["P07"] = 12, ["P08"] = 9,
        ["P09"] = 4, ["P10"] = 7, ["P11"] = 12, ["P12"] = 5, ["P13"] = 3, ["P14"] = 6, ["P15"] = 4,
        ["I01"] = 6, ["I02"] = 2,
        ["C01"] = 5, ["C02"] = 3, ["C03"] = 4, ["C04"] = 2, ["C05"] = 6, ["C06"] = 5
    };

    public sealed record User(string Name, long GlobalUserId, string Sees, int Pos, int Invoices, int Contracts)
    {
        public string Email => $"zz.{Name}@acme.test";
        public string[] Groups => Sees.Split(' ');
        public override string ToString() => Name;
    }

    /// <summary>Users who see planted documents and nothing else (section 7). UserId = # + 1.</summary>
    public static readonly IReadOnlyList<User> Users =
    [
        new("branch.buyer",     10000000003, "P01 P02 P03 I01",     55, 6, 0),    // #2  subtree only
        new("restricted.buyer", 10000000004, "P14",                  6, 0, 0),    // #3  "must NOT have" blocks rule 1
        new("semi.user",        10000000005, "P11 P12",             17, 0, 0),    // #4  creator + stakeholder
        new("no.activity",      10000000006, "P13",                  3, 0, 0),    // #5  default rule
        new("mumbai.user",      10000000007, "C01 C02 C03 C04",      0, 0, 14),   // #6  Both: ancestors yes, sibling no
        new("area.admin",       10000000010, "P01 P02 P03 P04 P05 P07 P08 P09 P10 P11 P12 P13 P14 P15", 147, 0, 0),   // #9
        new("multi.activity",   10000000011, "P01 P02 P03",         55, 0, 0),    // #10 first matching rule wins
        new("missing.grant",    10000000012, "P15",                  4, 0, 0),    // #11 missing grant fails that part
        new("mixed.level",      10000000013, "P01 P02 P03 P08 P09", 68, 0, 0),    // #12 OR across levels
        new("po.only",          10000000014, "P01 P02 P03 I02",     55, 2, 0),    // #13 rules are per type
    ];

    /// <summary>Deliberately disabled users: no login, and a valid token must not help them either.</summary>
    public static readonly IReadOnlyList<(string Name, long GlobalUserId)> Inactive =
        [("planter", 10000000001), ("inactive.user", 10000000008), ("filler", 10000000009)];

    public const string PlatformAdmin = "zz.platform.admin@acme.test";   // #1
    public const string TenantAdmin = "zz.tenant.admin@acme.test";       // #14
    public const string GlobexTwin = "zz.twin@globex.test";              // #8, same local UserId as the branch buyer
}
