using DataGenerator.Rows;

namespace DataGenerator.Generators;

/// <summary>
/// The planted leak-test users (docs/test-data.md section 5). Fixed UserIds (reserved by
/// UserGenerator), fixed access, no randomness. They are NOT added to data.Users, so random
/// documents can never pick them as creator or stakeholder.
/// Acme: 15 users (#0 -> UserId 1 ... #14 -> UserId 15). Globex: 2 fillers + the twin of
/// Acme's branch buyer (same local UserId 3, different tenant).
/// </summary>
public static class PlantedUsers
{
    // Acme UserIds used by the planted documents (creator / stakeholder).
    public const long Planter = 1;             // #0
    public const long BranchBuyer = 3;         // #2, same UserId as the Globex twin
    public const long RestrictedBuyer = 4;     // #3
    public const long SemiUser = 5;            // #4
    public const long NoActivityUser = 6;      // #5
    public const long MissingGrantBuyer = 12;  // #11
    public const long PoOnlyUser = 14;         // #13

    // ActivityId = DocTypeId x 1000 + level (007_reference_data)
    private const int PoFull = 2001, PoSemi = 2002, PoAdmin = 2003, PoRestricted = 2004;
    private const int InvFull = 4001, ConFull = 5001;
    private static readonly int[] AdminAllTypes = [1003, 2003, 3003, 4003, 5003];

    private sealed record TestUser(
        long UserId, string Key, string Title, int[] Activities,
        int[] Categories, int[] Orgs, int[] Regions, bool IsActive = true);

    public static async Task RunAsync(GeneratorOptions options, TenantContext tenant, GeneratedData data)
    {
        var users = tenant.DatabaseName switch
        {
            "Tenant_Acme" => AcmeUsers(data),
            "Tenant_Globex" => GlobexUsers(),
            _ => throw new InvalidOperationException($"No planted test users defined for '{tenant.DatabaseName}'.")
        };
        if (users.Count != options.Settings.ReservedTestUsers)
            throw new InvalidOperationException(
                $"{users.Count} planted users, but tenants.json reserves {options.Settings.ReservedTestUsers} UserIds.");

        var domain = tenant.DatabaseName["Tenant_".Length..].ToLowerInvariant() + ".test";   // acme.test
        var userRows = new List<UserRow>();
        var logins = new List<UserLoginRow>();
        var activities = new List<UserActivityRow>();
        var categories = new List<UserCategoryRow>();
        var orgs = new List<UserOrganisationRow>();
        var regions = new List<UserRegionRow>();

        foreach (var u in users)
        {
            long gid = UserKey.Build(tenant.TenantId, u.UserId);
            var email = $"zz.{u.Key}@{domain}";
            userRows.Add(new UserRow(u.UserId, gid, email, "ZZ", u.Title, u.IsActive));
            logins.Add(new UserLoginRow(gid, email, u.IsActive));   // inactive users: disabled in BOTH places
            activities.AddRange(u.Activities.Select(a => new UserActivityRow(gid, a)));
            categories.AddRange(u.Categories.Select(n => new UserCategoryRow(gid, n)));
            orgs.AddRange(u.Orgs.Select(n => new UserOrganisationRow(gid, n)));
            regions.AddRange(u.Regions.Select(n => new UserRegionRow(gid, n)));
        }

        var tenantDb = DbConnections.ForDatabase(tenant.DatabaseName);
        await BulkWriter.WriteAsync(tenantDb, "dbo.[User]", userRows);
        await BulkWriter.WriteAsync(DbConnections.TenantConfig, "dbo.UserLogin", logins);
        await BulkWriter.WriteAsync(tenantDb, "dbo.UserActivity", activities);
        await BulkWriter.WriteAsync(tenantDb, "dbo.User_Category", categories);
        await BulkWriter.WriteAsync(tenantDb, "dbo.User_Organisation", orgs);
        await BulkWriter.WriteAsync(tenantDb, "dbo.User_Region", regions);

        Console.WriteLine($"  {users.Count} users, {activities.Count} activities, grants: category {categories.Count}, org {orgs.Count}, region {regions.Count}");
        foreach (var u in users)
            Console.WriteLine($"    UserId {u.UserId,2}  {u.Title,-20} {(u.IsActive ? "active  " : "INACTIVE")}  activities [{string.Join(", ", u.Activities)}]");
    }

    private static List<TestUser> AcmeUsers(GeneratedData data)
    {
        ZzTestNodes c = data.ZzCategory, o = data.ZzOrg, r = data.ZzRegion;
        int[] none = [];
        int[] techRoot = [TreeIndex.TechnicalRootId];
        int[] businessRoot = [TreeIndex.BusinessRootId];

        return
        [
            //  UserId             key                title                activities              category       org            region
            new(Planter,           "planter",         "Planter",           none,                   none,          none,          none,          IsActive: false),
            new(2,                 "platform.admin",  "Platform admin",    AdminAllTypes,          techRoot,      techRoot,      techRoot),
            new(BranchBuyer,       "branch.buyer",    "Branch buyer",      [PoFull, InvFull],      [c.A],         [o.A],         [r.A]),
            new(RestrictedBuyer,   "restricted.buyer","Restricted buyer",  [PoFull, PoRestricted], [c.A],         [o.A],         [r.A]),
            new(SemiUser,          "semi.user",       "Semi user",         [PoSemi],               none,          none,          none),
            new(NoActivityUser,    "no.activity",     "No-activity user",  none,                   none,          none,          none),
            new(7,                 "mumbai.user",     "Mumbai user",       [ConFull],              [c.Zz],        [o.Zz],        [r.B1]),
            new(8,                 "inactive.user",   "Inactive user",     [PoAdmin],              techRoot,      techRoot,      techRoot,      IsActive: false),
            new(9,                 "filler",          "Filler",            none,                   none,          none,          none,          IsActive: false),
            new(10,                "area.admin",      "Area admin",        [PoFull],               [c.Zz],        [o.Zz],        [r.Zz]),
            new(11,                "multi.activity",  "Multi-activity user", [PoFull, PoSemi],     [c.A],         [o.A],         [r.A]),
            new(MissingGrantBuyer, "missing.grant",   "Missing-grant buyer", [PoFull],             [c.A],         none,          [r.A]),
            new(13,                "mixed.level",     "Mixed-level buyer", [PoFull],               [c.A, c.B1],   [o.A, o.B1],   [r.A, r.B1]),
            new(PoOnlyUser,        "po.only",         "PO-only user",      [PoFull],               [c.A],         [o.A],         [r.A]),
            new(15,                "tenant.admin",    "Tenant admin",      AdminAllTypes,          businessRoot,  businessRoot,  businessRoot),
        ];
    }

    private static List<TestUser> GlobexUsers()
    {
        int[] none = [];
        int[] techRoot = [TreeIndex.TechnicalRootId];
        return
        [
            new(1,           "filler1", "Filler 1",    none,      none,     none,     none,     IsActive: false),
            new(2,           "filler2", "Filler 2",    none,      none,     none,     none,     IsActive: false),
            new(BranchBuyer, "twin",    "Globex twin", [PoAdmin], techRoot, techRoot, techRoot),
        ];
    }
}
