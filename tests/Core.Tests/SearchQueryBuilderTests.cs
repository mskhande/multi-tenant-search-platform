using System.Text.Json.Nodes;
using Core.Rules;
using Core.Search;
using static Core.Tests.TestData;

namespace Core.Tests;

/// <summary>The access filter must be in every query, for every request, whatever the caller asks for.</summary>
public class SearchQueryBuilderTests
{
    private static readonly FieldBoost[] Boosts = [new("document.documentCode", 50m), new("allText", 1m), new("document.supplier.name", 2.5m)];

    private static UserAccess BranchBuyer() => User(10000000003, [2001, 4001],
        category: ([CatA], [1, CatZZ]), organisation: ([OrgA], [1, OrgZZ]), region: ([RegA], [1, RegZZ]));

    private static List<AccessResult> Access(UserAccess user, TenantRules? rules = null) =>
        AllTypes.Select(t => AccessCompiler.For(rules ?? TestData.Rules(), t, user)).ToList();

    private static JsonObject Build(SearchRequest request) => SearchQueryBuilder.Search(request, Access(BranchBuyer()), Boosts);

    private static JsonArray Filters(JsonObject body) => body["query"]!["bool"]!["filter"]!.AsArray();

    private static readonly SearchRequest Everything = new()
    {
        Text = "laptop", DocTypeIds = [PO], StatusIds = [5], SupplierIds = [31], CreatorIds = [10000000099],
        CreatedFrom = new DateOnly(2026, 1, 1), CreatedTo = new DateOnly(2026, 1, 31), AmountMin = 10.5m, AmountMax = 99m, Page = 3, PageSize = 50
    };

    [Fact]
    public void Access_filter_is_in_the_query_next_to_the_counts()
    {
        var expected = SearchQueryBuilder.AccessFilter(Access(BranchBuyer())).ToJsonString();

        foreach (var request in new[] { new SearchRequest(), new SearchRequest { Text = "laptop" }, Everything })
        {
            var body = Build(request);
            Assert.Equal(expected, Filters(body)[0]!.ToJsonString());
            Assert.NotNull(body["aggs"]!["types"]);
            Assert.DoesNotContain("\"global\"", body.ToJsonString());     // a global aggregation would ignore the filter
        }
    }

    [Fact]
    public void Each_rule_is_tied_to_its_own_document_type()
    {
        var parts = SearchQueryBuilder.AccessFilter(Access(BranchBuyer()))["bool"]!;

        Assert.Equal(1, parts["minimum_should_match"]!.GetValue<int>());
        Assert.Equal(AllTypes, parts["should"]!.AsArray()
            .Select(p => p!["bool"]!["filter"]![0]!["term"]!["document.docTypeId"]!.GetValue<int>()));
        Assert.All(parts["should"]!.AsArray(), p => Assert.Equal(2, p!["bool"]!["filter"]!.AsArray().Count));
    }

    [Fact]
    public void No_access_results_means_match_none_never_no_filter()
    {
        Assert.Equal("""{"match_none":{}}""", SearchQueryBuilder.AccessFilter([]).ToJsonString());
        Assert.Equal("""{"match_none":{}}""", Filters(SearchQueryBuilder.Search(new SearchRequest(), [], Boosts))[0]!.ToJsonString());
    }

    [Fact]
    public void Blocked_type_is_left_out_and_the_others_still_work()
    {
        var rules = AllSeededRules().Select(r => r.DocTypeId == INV ? r with { Expression = "Creator | Oops" } : r).ToList();
        var filter = SearchQueryBuilder.AccessFilter(Access(BranchBuyer(), TestData.Rules(rules)));

        var types = filter["bool"]!["should"]!.AsArray().Select(p => p!["bool"]!["filter"]![0]!["term"]!["document.docTypeId"]!.GetValue<int>());
        Assert.Equal([REQ, PO, GR, Contract], types);
    }

    [Fact]
    public void Inactive_user_matches_nothing_in_every_type()
    {
        var access = Access(User(10000000008, [2003], isActive: false));
        Assert.All(SearchQueryBuilder.AccessFilter(access)["bool"]!["should"]!.AsArray(),
            p => Assert.Equal("""{"match_none":{}}""", p!["bool"]!["filter"]![1]!.ToJsonString()));
    }

    [Fact]
    public void Document_open_check_uses_the_same_access_filter_as_search()
    {
        var access = Access(BranchBuyer());
        var filter = Filters(SearchQueryBuilder.CanOpen(42, access));

        Assert.Equal("""{"ids":{"values":["42"]}}""", filter[0]!.ToJsonString());
        Assert.Equal(SearchQueryBuilder.AccessFilter(access).ToJsonString(), filter[1]!.ToJsonString());
    }

    [Fact]
    public void Field_filters_are_added_next_to_access()
    {
        var filters = Filters(Build(Everything)).Skip(1).Select(f => f!.ToJsonString());
        Assert.Equal(
        [
            """{"terms":{"document.statusId":[5]}}""",
            """{"terms":{"document.supplier.id":[31]}}""",
            """{"terms":{"document.creatorId":[10000000099]}}""",
            """{"range":{"document.createdOn":{"gte":"2026-01-01T00:00:00Z","lt":"2026-02-01T00:00:00Z"}}}""",
            """{"range":{"document.totalAmount":{"gte":10.5,"lte":99}}}"""
        ], filters);
    }

    [Fact]
    public void Chosen_types_are_applied_after_counting()
    {
        var body = Build(new SearchRequest { DocTypeIds = [PO] });
        Assert.Equal("""{"terms":{"document.docTypeId":[2]}}""", body["post_filter"]!.ToJsonString());
        Assert.Single(Filters(body));
        Assert.Null(Build(new SearchRequest())["post_filter"]);
    }

    [Fact]
    public void Text_affects_ranking_only_and_all_words_must_match()
    {
        var body = Build(new SearchRequest { Text = "  PO-2026-000041 " });
        Assert.Equal(
            """{"multi_match":{"query":"PO-2026-000041","type":"best_fields","operator":"and","fields":["document.documentCode^50","allText^1","document.supplier.name^2.5"]}}""",
            Assert.Single(body["query"]!["bool"]!["must"]!.AsArray())!.ToJsonString());
        Assert.StartsWith("""[{"_score":""", body["sort"]!.ToJsonString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Without_text_the_newest_modified_come_first(string? text)
    {
        var body = Build(new SearchRequest { Text = text });
        Assert.Null(body["query"]!["bool"]!["must"]);
        Assert.Equal("""[{"document.modifiedOn":{"order":"desc"}},{"document.documentId":{"order":"desc"}}]""", body["sort"]!.ToJsonString());
    }

    [Fact]
    public void Text_search_without_boost_rows_stops_instead_of_searching_every_field() =>
        Assert.Throws<InvalidOperationException>(() =>
            SearchQueryBuilder.Search(new SearchRequest { Text = "x" }, Access(BranchBuyer()), []));

    [Fact]
    public void Every_field_used_exists_in_the_real_mapping()
    {
        Assert.All(SearchQueryBuilder.ListFields, f => Assert.True(Fields.Contains(f), f));

        var constants = typeof(SearchFields).GetFields().Select(f => (string)f.GetValue(null)!).ToList();
        Assert.Equal(18, constants.Count);
        Assert.All(constants, f => Assert.True(Fields.Contains(f), f));
        foreach (var tree in new[] { SearchFields.Category, SearchFields.Organisation, SearchFields.Region })
        {
            Assert.True(Fields.Contains(SearchFields.PathIds(tree)), tree);
            Assert.True(Fields.Contains(SearchFields.MappedId(tree)), tree);
        }
    }

    [Fact]
    public void Paging()
    {
        var body = Build(Everything);
        Assert.Equal(100, body["from"]!.GetValue<int>());
        Assert.Equal(50, body["size"]!.GetValue<int>());
        Assert.Empty(new SearchRequest { Page = 100, PageSize = 100 }.Validate());
    }

    public static TheoryData<string, SearchRequest> Invalid => new()
    {
        { "page", new() { Page = 0 } },
        { "page", new() { Page = 101, PageSize = 100 } },
        { "page", new() { Page = int.MaxValue, PageSize = 100 } },
        { "pageSize", new() { PageSize = 0 } },
        { "pageSize", new() { PageSize = 101 } },
        { "docTypeIds", new() { DocTypeIds = [] } },
        { "statusIds", new() { StatusIds = Enumerable.Range(1, 101).ToArray() } },
        { "text", new() { Text = new string('a', 201) } },
        { "createdFrom", new() { CreatedFrom = new(2026, 2, 1), CreatedTo = new(2026, 1, 1) } },
        { "createdTo", new() { CreatedTo = DateOnly.MaxValue } },
        { "amountMin", new() { AmountMin = 2, AmountMax = 1 } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_requests_are_named_and_never_built(string field, SearchRequest request)
    {
        Assert.Contains(field, request.Validate().Keys);
        Assert.Throws<ArgumentException>(() => Build(request));
    }
}
