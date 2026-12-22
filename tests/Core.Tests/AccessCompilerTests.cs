using Core.Rules;
using static Core.Tests.TestData;

namespace Core.Tests;

/// <summary>Rule picking + filter building for the planted test users (docs/test-data.md).</summary>
public class AccessCompilerTests
{
    private static readonly TenantRules Seeded = TestData.Rules();

    // Branch buyer (UserId 3): PO Full + Invoice Full, grants on A in all three trees.
    private static UserAccess BranchBuyer() => User(10000000003, new[] { 2001, 4001 },
        category: (new[] { CatA }, new[] { 1, CatZZ }),
        organisation: (new[] { OrgA }, new[] { 1, OrgZZ }),
        region: (new[] { RegA }, new[] { 1, RegZZ }));

    private static string Json(AccessResult r) => r.Filter.ToJsonString();

    [Fact]
    public void Branch_buyer_PO_gets_rule_1_with_both_trees_Down()
    {
        var result = AccessCompiler.For(Seeded, PO, BranchBuyer());

        Assert.Equal(21, result.RuleId);
        Assert.Equal(
            """{"bool":{"should":[{"term":{"document.creatorId":10000000003}},{"term":{"document.stakeholders.id":10000000003}},""" +
            """{"bool":{"filter":[{"terms":{"document.category.pathIds":[65076]}},{"terms":{"document.organisation.pathIds":[4949]}}]}}],""" +
            "\"minimum_should_match\":1}}",
            Json(result));
    }

    [Fact]
    public void Branch_buyer_invoices_use_the_Organisation_rule()
    {
        var result = AccessCompiler.For(Seeded, INV, BranchBuyer());

        Assert.Equal(41, result.RuleId);
        Assert.Contains("""{"terms":{"document.organisation.pathIds":[4949]}}""", Json(result));
        Assert.DoesNotContain("category", Json(result));
    }

    [Fact]
    public void Missing_grant_becomes_match_none_for_that_part_only()
    {
        // Missing-grant buyer (UserId 12): PO Full, category A + region A, NO organisation grant.
        var user = User(10000000012, new[] { 2001 },
            category: (new[] { CatA }, new[] { 1, CatZZ }),
            region: (new[] { RegA }, new[] { 1, RegZZ }));

        var json = Json(AccessCompiler.For(Seeded, PO, user));

        Assert.Contains("""{"term":{"document.creatorId":10000000012}}""", json);   // own POs still visible
        Assert.Contains("""{"match_none":{}}""", json);
        Assert.Contains("\"minimum_should_match\":1", json);
    }

    [Fact]
    public void Contract_trees_are_Both_ancestors_checked_against_mapped()
    {
        // Mumbai user (UserId 7): Contract Full; region grant B1, whose ancestors are 1, ZZ, B.
        var user = User(10000000007, new[] { 5001 },
            category: (new[] { CatZZ }, new[] { 1 }),
            organisation: (new[] { OrgZZ }, new[] { 1 }),
            region: (new[] { RegB1 }, new[] { 1, RegZZ, RegB }));

        var json = Json(AccessCompiler.For(Seeded, Contract, user));

        Assert.Contains(
            """{"bool":{"should":[{"terms":{"document.region.pathIds":[303]}},{"terms":{"document.region.mapped.id":[1,299,301]}}],"minimum_should_match":1}}""",
            json);
        Assert.DoesNotContain("region.pathIds\":[1", json);   // ancestors never go to pathIds
    }

    [Fact]
    public void NoneOf_skips_rule_1_and_falls_to_the_default()
    {
        // Restricted buyer (UserId 4): PO Full + PO Restricted.
        var result = AccessCompiler.For(Seeded, PO, User(10000000004, new[] { 2001, 2004 },
            category: (new[] { CatA }, new[] { 1, CatZZ }), organisation: (new[] { OrgA }, new[] { 1, OrgZZ })));

        Assert.Equal(23, result.RuleId);
        Assert.Equal("""{"term":{"document.creatorId":10000000004}}""", Json(result));
    }

    [Fact]
    public void First_matching_rule_wins()
    {
        // Multi-activity user (UserId 11): PO Full + PO Semi -> rule 1, not rule 2.
        var result = AccessCompiler.For(Seeded, PO, User(10000000011, new[] { 2001, 2002 }));
        Assert.Equal(21, result.RuleId);
    }

    [Fact]
    public void No_activity_gets_the_default_rule()
    {
        var result = AccessCompiler.For(Seeded, PO, User(10000000006, Array.Empty<int>()));
        Assert.Equal(23, result.RuleId);
    }

    [Fact]
    public void No_matching_rule_and_no_default_is_denied()
    {
        var rules = TestData.Rules(AllSeededRules().Where(r => !(r.DocTypeId == PO && r.IsDefault)).ToList());
        var result = AccessCompiler.For(rules, PO, User(10000000006, Array.Empty<int>()));

        Assert.Null(result.RuleId);
        Assert.Equal("""{"match_none":{}}""", Json(result));
    }

    [Fact]
    public void Inactive_user_is_denied_everything()
    {
        var user = User(10000000008, new[] { 2003 }, category: (new[] { 1 }, Array.Empty<int>()), isActive: false);
        foreach (var type in AllTypes)
            Assert.Equal("""{"match_none":{}}""", Json(AccessCompiler.For(Seeded, type, user)));
    }

    [Fact]
    public void Blocked_type_is_denied_and_other_types_still_work()
    {
        var rules = AllSeededRules();
        var i = rules.FindIndex(r => r.DocTypeId == PO && r.Priority == 1);
        rules[i] = rules[i] with { Expression = "Creator | Categry" };
        var tenant = TestData.Rules(rules);

        var po = AccessCompiler.For(tenant, PO, BranchBuyer());
        var inv = AccessCompiler.For(tenant, INV, BranchBuyer());

        Assert.True(po.Blocked);
        Assert.Equal("""{"match_none":{}}""", Json(po));
        Assert.False(inv.Blocked);
        Assert.Equal(41, inv.RuleId);
    }

    // ---------------------------------------------------------------- fixed values (decision c)

    private static string Fixed(string op, string value, bool isArray = false)
    {
        var word = new RuleAttributeInfo("Fixed", RuleAttributeKind.FixedValue, "document.subTypeId", null, op, value, isArray);
        var attributes = new Dictionary<string, RuleAttributeInfo> { ["Fixed"] = word };
        return AccessCompiler.Compile(new WordNode("Fixed"), attributes, new Dictionary<string, TreeDirection>(),
            User(10000000003, Array.Empty<int>())).ToJsonString();
    }

    [Fact]
    public void Fixed_equal() =>
        Assert.Equal("""{"term":{"document.subTypeId":2}}""", Fixed("==", "2"));

    [Fact]
    public void Fixed_not_equal_is_plain_must_not_without_exists() =>   // decision 3
        Assert.Equal("""{"bool":{"must_not":[{"term":{"document.subTypeId":2}}]}}""", Fixed("!=", "2"));

    [Fact]
    public void Fixed_in_list() =>
        Assert.Equal("""{"terms":{"document.subTypeId":[1,2]}}""", Fixed("==", "[1, 2]", isArray: true));

    [Fact]
    public void Fixed_not_in_list() =>
        Assert.Equal("""{"bool":{"must_not":[{"terms":{"document.subTypeId":[1,2]}}]}}""", Fixed("!=", "[1, 2]", isArray: true));

    [Fact]
    public void Fixed_greater_than() =>
        Assert.Equal("""{"range":{"document.subTypeId":{"gt":1}}}""", Fixed(">", "1"));

    [Fact]
    public void Fixed_text_value_stays_text() =>
        Assert.Equal("""{"term":{"document.subTypeId":"abc"}}""", Fixed("==", "abc"));
}
