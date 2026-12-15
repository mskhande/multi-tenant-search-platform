using System.Data;
using System.Text.RegularExpressions;
using Bogus;
using DataGenerator.Rows;
using Microsoft.Data.SqlClient;

namespace DataGenerator.Generators;

/// <summary>
/// Random users. UserIds come from UserIdSeq (sp_sequence_get_range): the first N numbers are
/// reserved for the planted test users (session 9), random users start after them.
/// Role mix ~70/10/10/5/5 (test-data.md); activities and tree grants by role (Dec 14 decision).
/// Writes User + activities + grants (tenant DB) and UserLogin (TenantConfig), all active.
/// Session 8: every user gets a home org (leaf) and home city (kept in memory); org and region
/// grants are the home's ancestor at the role's level, so a user's own documents fall inside
/// their grants. The first random buyer is the star buyer (fixed demo name, ~5% of POs).
/// </summary>
public static partial class UserGenerator
{
    private const int SeedOffset = 5;           // trees +1/+2, suppliers +3, items +4
    private const float IndianShare = 0.6f;
    private const string StarFirstName = "Manas", StarLastName = "Khande";   // demo persona (session 8)

    // ActivityId = DocTypeId x 1000 + level (1 Full, 2 Semi), from 007_reference_data
    private const int ReqFull = 1001, ReqSemi = 1002, PoFull = 2001, GrFull = 3001, InvFull = 4001, ConFull = 5001;

    // Requester = everyone else (~70%)
    private static readonly (UserRole Role, double Share)[] RoleMix =
        [(UserRole.Buyer, 0.10), (UserRole.Receiver, 0.10), (UserRole.ApClerk, 0.05), (UserRole.Approver, 0.05)];

    [GeneratedRegex("[^a-z]")]
    private static partial Regex NotLetter();

    public static async Task RunAsync(GeneratorOptions options, TenantContext tenant, GeneratedData data)
    {
        var s = options.Settings;
        var tenantDb = DbConnections.ForDatabase(tenant.DatabaseName);

        // 1. Reserve UserIds: test users get 1..N (fixed), random users follow.
        long first = await ReserveUserIdsAsync(tenantDb, s.ReservedTestUsers + s.Users);
        if (first != 1)
            throw new InvalidOperationException(
                $"UserIdSeq started at {first}, expected 1: test users need fixed UserIds 1..{s.ReservedTestUsers}. Use --reset.");
        long firstRandomUserId = first + s.ReservedTestUsers;          // Acme: 16

        var r = new Randomizer(options.Seed + SeedOffset);
        var indian = new Faker("en_IND") { Random = r };
        var global = new Faker("en") { Random = r };
        var domain = tenant.DatabaseName["Tenant_".Length..].ToLowerInvariant() + ".example";   // acme.example

        var roles = BuildRoles(s.Users, r);
        var orgLeaves = data.OrgTree.BusinessNodesAt(data.OrgTree.MaxLevel);
        var cities = data.RegionTree.BusinessNodesAt(data.RegionTree.MaxLevel);
        bool starAssigned = false;

        var users = new List<UserRow>(s.Users);
        var logins = new List<UserLoginRow>(s.Users);
        var activities = new List<UserActivityRow>();
        var categoryGrants = new List<UserCategoryRow>();
        var orgGrants = new List<UserOrganisationRow>();
        var regionGrants = new List<UserRegionRow>();

        for (int i = 0; i < s.Users; i++)
        {
            long userId = firstRandomUserId + i;
            long gid = UserKey.Build(tenant.TenantId, userId);
            var role = roles[i];

            var faker = r.Bool(IndianShare) ? indian : global;
            var firstName = faker.Name.FirstName();
            var lastName = faker.Name.LastName();
            bool isStar = role == UserRole.Buyer && !starAssigned;   // first random buyer = lowest buyer UserId
            if (isStar)
            {
                (firstName, lastName) = (StarFirstName, StarLastName);   // random names above still drawn: others unchanged
                starAssigned = true;
            }
            var email = $"{Clean(firstName)}.{Clean(lastName)}.{userId}@{domain}";   // UserId keeps it unique

            users.Add(new UserRow(userId, gid, email, firstName, lastName, IsActive: true));
            logins.Add(new UserLoginRow(gid, email, IsActive: true));

            foreach (var activityId in ActivitiesFor(role))
                activities.Add(new UserActivityRow(gid, activityId));

            // Home org (leaf) and home city: where this user's documents are mapped.
            int homeOrg = orgLeaves[r.Number(0, orgLeaves.Count - 1)];
            int homeCity = cities[r.Number(0, cities.Count - 1)];

            // Grants: one node per tree; the more senior the role, the higher up the tree.
            // Org / region grants = the home's ancestor at that level (if the tree is shallower,
            // AncestorAtLevel returns the home itself). Category grant = the buyer's specialism.
            int? categoryGrant = null, orgGrant = null;
            switch (role)
            {
                case UserRole.Buyer:
                    categoryGrant = PickNode(data.CategoryLevels, 2, r);
                    orgGrant = data.OrgTree.AncestorAtLevel(homeOrg, 2);
                    regionGrants.Add(new(gid, data.RegionTree.AncestorAtLevel(homeCity, 1)));
                    break;
                case UserRole.Receiver:
                    orgGrant = data.OrgTree.AncestorAtLevel(homeOrg, 3);
                    break;
                case UserRole.ApClerk:
                    orgGrant = data.OrgTree.AncestorAtLevel(homeOrg, 2);
                    break;
                case UserRole.Approver:
                    categoryGrant = PickNode(data.CategoryLevels, 1, r);
                    orgGrant = data.OrgTree.AncestorAtLevel(homeOrg, 1);
                    regionGrants.Add(new(gid, data.RegionTree.AncestorAtLevel(homeCity, 1)));
                    break;
                    // Requester: no grants (sees own + stakeholder documents only)
            }
            if (categoryGrant is int c) categoryGrants.Add(new(gid, c));
            if (orgGrant is int o) orgGrants.Add(new(gid, o));

            data.Users.Add(new GeneratedUser(gid, role, $"{firstName} {lastName}", email,
                                             homeOrg, homeCity, categoryGrant, orgGrant, isStar));
        }

        // User first (tenant DB), then its login (TenantConfig), then activities and grants.
        await BulkWriter.WriteAsync(tenantDb, "dbo.[User]", users);
        await BulkWriter.WriteAsync(DbConnections.TenantConfig, "dbo.UserLogin", logins);
        await BulkWriter.WriteAsync(tenantDb, "dbo.UserActivity", activities);
        await BulkWriter.WriteAsync(tenantDb, "dbo.User_Category", categoryGrants);
        await BulkWriter.WriteAsync(tenantDb, "dbo.User_Organisation", orgGrants);
        await BulkWriter.WriteAsync(tenantDb, "dbo.User_Region", regionGrants);

        var mix = string.Join(", ", roles.GroupBy(x => x).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"));
        Console.WriteLine($"  dbo.[User]: {users.Count,7:N0} rows (UserIds {firstRandomUserId}..{firstRandomUserId + s.Users - 1}; 1..{s.ReservedTestUsers} reserved)");
        Console.WriteLine($"    roles: {mix}");
        Console.WriteLine($"  UserLogin: {logins.Count:N0} | activities: {activities.Count:N0} | grants: category {categoryGrants.Count:N0}, org {orgGrants.Count:N0}, region {regionGrants.Count:N0}");
        var star = data.Users.FirstOrDefault(u => u.IsStar);
        if (star is not null)
            Console.WriteLine($"    star buyer: {star.FullName} <{star.Email}>");
    }

    /// <summary>Exact role counts (floor of each share, rest = requesters), shuffled with the seed.</summary>
    private static UserRole[] BuildRoles(int total, Randomizer r)
    {
        var roles = new List<UserRole>(total);
        foreach (var (role, share) in RoleMix)
            roles.AddRange(Enumerable.Repeat(role, (int)Math.Floor(total * share)));
        roles.AddRange(Enumerable.Repeat(UserRole.Requester, total - roles.Count));
        return r.Shuffle(roles).ToArray();
    }

    private static int[] ActivitiesFor(UserRole role) => role switch
    {
        UserRole.Requester => [ReqSemi],
        UserRole.Buyer => [ReqFull, PoFull, ConFull],
        UserRole.Receiver => [GrFull],
        UserRole.ApClerk => [InvFull],
        UserRole.Approver => [ReqFull, PoFull, GrFull, InvFull, ConFull],
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    /// <summary>
    /// Random node at a level (1 = first level under the business root). If the tenant's tree is
    /// shallower (Globex org has 2 levels), the deepest existing level is used.
    /// </summary>
    private static int PickNode(List<int[]> levels, int level, Randomizer r)
    {
        var nodes = levels[Math.Min(level, levels.Count) - 1];
        return nodes[r.Number(0, nodes.Length - 1)];
    }

    private static string Clean(string name)
    {
        var cleaned = NotLetter().Replace(name.ToLowerInvariant(), "");
        return cleaned.Length > 0 ? cleaned : "user";
    }

    /// <summary>Takes 'count' numbers from UserIdSeq in one call; returns the first one.</summary>
    private static async Task<long> ReserveUserIdsAsync(string connectionString, int count)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();

        await using var cmd = new SqlCommand("sys.sp_sequence_get_range", conn) { CommandType = CommandType.StoredProcedure };
        cmd.Parameters.AddWithValue("@sequence_name", "dbo.UserIdSeq");
        cmd.Parameters.AddWithValue("@range_size", (long)count);
        var firstValue = new SqlParameter("@range_first_value", SqlDbType.Variant) { Direction = ParameterDirection.Output };
        cmd.Parameters.Add(firstValue);

        await cmd.ExecuteNonQueryAsync();
        return Convert.ToInt64(firstValue.Value);
    }
}