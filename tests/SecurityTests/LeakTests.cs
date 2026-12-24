using System.Net;
using System.Text.Json.Nodes;
using Infrastructure;
using StackExchange.Redis;
using static SecurityTests.Expected;

namespace SecurityTests;

/// <summary>
/// Logs in as each planted user and compares what the API returns with docs/test-data.md section 7:
/// exact document IDs, counts per type, and the document-open check.
/// Needs Docker and the loaded tenants. Run: dotnet test tests/SecurityTests
/// </summary>
public sealed class LeakTests(LiveApi api) : IClassFixture<LiveApi>
{
    public static TheoryData<string> UserNames => new(Users.Select(u => u.Name));
    public static TheoryData<string> InactiveNames => new(Inactive.Select(u => u.Name));

    private static User Named(string name) => Users.Single(u => u.Name == name);

    private HashSet<long> IdsOf(IEnumerable<string> groups, int? docTypeId = null) =>
        api.Sql.Planted.Where(d => groups.Contains(d.Group) && (docTypeId is null || d.DocTypeId == docTypeId))
           .Select(d => d.DocumentId).ToHashSet();

    private PlantedDoc FirstOf(string group) => api.Sql.Planted.First(d => d.Group == group);

    private static void AssertSame(HashSet<long> expected, IReadOnlyList<long> actual)
    {
        var leaked = actual.Except(expected).ToList();
        var missing = expected.Except(actual).ToList();
        Assert.True(leaked.Count == 0, $"LEAK: {leaked.Count} document(s) this user must not see: {string.Join(", ", leaked.Take(20))}");
        Assert.True(missing.Count == 0, $"MISSING: {missing.Count} document(s) this user should see: {string.Join(", ", missing.Take(20))}");
        Assert.Equal(expected.Count, actual.Count);     // no document twice
    }

    [Fact]
    public void Planted_data_is_exactly_as_specified()
    {
        var actual = api.Sql.Planted.GroupBy(d => d.Group).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(Groups.OrderBy(g => g.Key), actual.OrderBy(g => g.Key));
        Assert.Equal(188, api.Sql.Planted.Count);
    }

    [Theory, MemberData(nameof(UserNames))]
    public async Task Search_returns_exactly_the_expected_documents(string name)
    {
        var user = Named(name);
        var token = await api.TokenAsync(user.Email);

        AssertSame(IdsOf(user.Groups), await api.AllIdsAsync(token));
        foreach (var type in new[] { REQ, PO, GR, INV, CON })
            AssertSame(IdsOf(user.Groups, type), await api.AllIdsAsync(token, type));
    }

    [Theory, MemberData(nameof(UserNames))]
    public async Task Counts_per_type_are_exactly_as_expected(string name)
    {
        var user = Named(name);
        var token = await api.TokenAsync(user.Email);
        var expected = new Dictionary<int, long?> { [REQ] = 0, [PO] = user.Pos, [GR] = 0, [INV] = user.Invoices, [CON] = user.Contracts };

        var all = await api.SearchAsync(token);
        Assert.Equal(expected, all.Counts);
        Assert.Equal(user.Pos + user.Invoices + user.Contracts, all.Total);

        // Opening one type must not change the counts of the others.
        Assert.Equal(expected, (await api.SearchAsync(token, new JsonObject { ["docTypeIds"] = new JsonArray(INV) })).Counts);
    }

    [Theory, MemberData(nameof(UserNames))]
    public async Task Open_check_allows_visible_groups_and_refuses_hidden_ones(string name)
    {
        var user = Named(name);
        var token = await api.TokenAsync(user.Email);

        foreach (var group in Groups.Keys)
        {
            var expected = user.Groups.Contains(group) ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            var actual = await api.OpenAsync(token, FirstOf(group).DocumentId);
            Assert.True(expected == actual, $"{group}: expected {(int)expected}, got {(int)actual}");
        }
    }

    [Theory, MemberData(nameof(UserNames))]
    public async Task Searching_the_exact_code_of_a_hidden_document_finds_nothing(string name)
    {
        var user = Named(name);
        var token = await api.TokenAsync(user.Email);

        foreach (var group in Groups.Keys)
        {
            var doc = FirstOf(group);
            var found = await api.SearchAsync(token, new JsonObject { ["text"] = doc.Code });
            if (user.Groups.Contains(group))
            {
                Assert.Equal(doc.DocumentId, found.Items[0].Id);     // the exact code ranks first
                Assert.All(found.Items, i => Assert.Contains(i.Id, IdsOf(user.Groups)));
                continue;
            }
            // A count is a leak too: it would tell the user that the document exists.
            Assert.True(found.Total == 0 && found.Counts.Values.All(c => c == 0), $"LEAK: searching {doc.Code} ({group}) shows it exists");
        }
    }

    [Theory, MemberData(nameof(InactiveNames))]
    public async Task Inactive_user_gets_401_even_with_a_valid_token(string name)
    {
        var id = Inactive.Single(u => u.Name == name).GlobalUserId;
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.LoginAsync($"zz.{name}@acme.test")).StatusCode);

        var token = api.TokenWithoutLogin(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.SearchRawAsync(token, [])).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await api.OpenAsync(token, FirstOf("P01").DocumentId));
    }

    [Fact]
    public async Task Platform_admin_sees_everything_except_documents_with_a_missing_mapping()
    {
        var token = await api.TokenAsync(PlatformAdmin);
        AssertCounts(api.Sql.PlatformAdminCounts, await api.SearchAsync(token));

        foreach (var group in Groups.Keys)
            Assert.Equal(group == "P06" ? HttpStatusCode.Forbidden : HttpStatusCode.OK, await api.OpenAsync(token, FirstOf(group).DocumentId));
    }

    [Fact]
    public async Task Tenant_admin_sees_all_business_documents_and_no_test_documents()
    {
        var token = await api.TokenAsync(TenantAdmin);
        AssertCounts(api.Sql.TenantAdminCounts, await api.SearchAsync(token));

        Assert.Equal(0, (await api.SearchAsync(token, new JsonObject { ["text"] = "ZZ Test Supplier" })).Total);
        foreach (var group in Groups.Keys)
            Assert.Equal(HttpStatusCode.Forbidden, await api.OpenAsync(token, FirstOf(group).DocumentId));
    }

    /// <summary>Same local UserId as the Acme branch buyer, admin in Globex: only Globex documents, nothing from Acme.</summary>
    [Fact]
    public async Task Globex_twin_sees_only_Globex()
    {
        var token = await api.TokenAsync(GlobexTwin);
        var found = await api.SearchAsync(token, new JsonObject { ["pageSize"] = 100 });

        // PO Admin only: all Globex POs, and no other type (default rule = own documents, and it has none).
        AssertCounts(new Dictionary<int, long> { [PO] = api.Sql.GlobexCounts[PO] }, found);
        Assert.NotEmpty(found.Items);
        Assert.All(found.Items, i => Assert.Equal(api.Sql.GlobexCodes.GetValueOrDefault(i.Id), i.Code));

        Assert.Equal(0, (await api.SearchAsync(token, new JsonObject { ["text"] = "ZZ Test Supplier" })).Total);

        // Document IDs start at 1 in every tenant, so use an Acme ID that Globex does not have.
        Assert.DoesNotContain(api.Sql.HighestAcmeId, api.Sql.GlobexCodes.Keys);
        Assert.Equal(HttpStatusCode.Forbidden, await api.OpenAsync(token, api.Sql.HighestAcmeId));
    }

    /// <summary>Writes only to Redis (copies of SQL data that live for 1 minute anyway).</summary>
    [Fact]
    public async Task Broken_copies_in_Redis_never_change_what_a_user_sees()
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions
        {
            EndPoints = { "localhost:6379" }, Password = DbConnections.Setting("REDIS_PASSWORD")
        });
        var db = redis.GetDatabase();
        string[] keys = ["rules:1", "doctypes:1", "boosts:1"];
        foreach (var key in keys)
            await db.StringSetAsync(key, "broken", TimeSpan.FromMinutes(1));

        var user = Named("branch.buyer");
        AssertSame(IdsOf(user.Groups), await api.AllIdsAsync(await api.TokenAsync(user.Email)));

        foreach (var key in keys)      // replaced from SQL, for one minute at most
        {
            Assert.NotEqual("broken", (string?)await db.StringGetAsync(key));
            Assert.InRange((await db.KeyTimeToLiveAsync(key))!.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>There are no planted requisitions or goods receipts: they are covered by having the same rules as invoices.</summary>
    [Fact]
    public void Requisitions_and_goods_receipts_have_the_same_rules_as_invoices()
    {
        Assert.NotEmpty(api.Sql.RuleLines[INV]);
        Assert.Equal(api.Sql.RuleLines[INV], api.Sql.RuleLines[REQ]);
        Assert.Equal(api.Sql.RuleLines[INV], api.Sql.RuleLines[GR]);
    }

    private static void AssertCounts(IReadOnlyDictionary<int, long> expected, Found found)
    {
        foreach (var type in new[] { REQ, PO, GR, INV, CON })
            Assert.True(expected.GetValueOrDefault(type) == found.Counts[type],
                $"Type {type}: SQL says {expected.GetValueOrDefault(type):N0}, the API says {found.Counts[type]:N0}");
        Assert.Equal(expected.Values.Sum(), found.Total);
    }
}
