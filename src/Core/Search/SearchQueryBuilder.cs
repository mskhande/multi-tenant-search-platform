using System.Globalization;
using System.Text.Json.Nodes;
using Core.Rules;

namespace Core.Search;

/// <summary>
/// The only code that builds user-facing Elasticsearch queries (ADR-003). Every method needs the
/// user's access results, and there is no overload without them: no bypass, not even for admins.
/// </summary>
public static class SearchQueryBuilder
{
    public const string TypeCounts = "types";

    /// <summary>The fields a result list shows. Stakeholders, tree IDs and lines are never returned.</summary>
    public static readonly IReadOnlyList<string> ListFields =
    [
        SearchFields.DocumentId, SearchFields.DocumentCode, SearchFields.DocumentName, SearchFields.DocTypeId,
        SearchFields.StatusId, SearchFields.StatusName, SearchFields.SubTypeName,
        SearchFields.SupplierId, SearchFields.SupplierName, SearchFields.CreatorId, SearchFields.CreatorName,
        SearchFields.Currency, SearchFields.TotalAmount, SearchFields.CreatedOn, SearchFields.ModifiedOn
    ];

    /// <summary>
    /// One call for the page of results and the count per type.
    ///   query.bool.filter  access + field filters (yes / no, no scoring), so counts respect access too
    ///   query.bool.must    the search text, the only part that affects relevance
    ///   post_filter        the chosen document types, applied after counting: the other types keep
    ///                      their counts when the user opens one type
    /// </summary>
    public static JsonObject Search(SearchRequest request, IReadOnlyList<AccessResult> access, IReadOnlyList<FieldBoost> boosts)
    {
        if (request.Validate().Count > 0)
            throw new ArgumentException("The request must be validated before a query is built.", nameof(request));

        var filters = new JsonArray(AccessFilter(access));
        AddTerms(filters, SearchFields.StatusId, request.StatusIds);
        AddTerms(filters, SearchFields.SupplierId, request.SupplierIds);
        AddTerms(filters, SearchFields.CreatorId, request.CreatorIds);
        AddRange(filters, SearchFields.CreatedOn, ("gte", Day(request.CreatedFrom)), ("lt", Day(request.CreatedTo?.AddDays(1))));
        AddRange(filters, SearchFields.TotalAmount, ("gte", Number(request.AmountMin)), ("lte", Number(request.AmountMax)));

        var query = new JsonObject { ["filter"] = filters };
        if (request.HasText)
            query["must"] = new JsonArray(TextQuery(request.Text!.Trim(), boosts));

        var body = new JsonObject
        {
            ["from"] = (request.Page - 1) * request.PageSize,
            ["size"] = request.PageSize,
            ["track_total_hits"] = true,          // exact totals, not "10,000 or more"
            ["_source"] = new JsonArray(ListFields.Select(f => (JsonNode)f).ToArray()),
            ["query"] = new JsonObject { ["bool"] = query },
            ["aggs"] = new JsonObject
            {
                [TypeCounts] = new JsonObject
                {
                    ["terms"] = new JsonObject { ["field"] = SearchFields.DocTypeId, ["size"] = 1000 }
                }
            },
            // The document ID breaks ties, so a document never appears on two pages.
            ["sort"] = new JsonArray(
                Descending(request.HasText ? "_score" : SearchFields.ModifiedOn),
                Descending(SearchFields.DocumentId))
        };

        if (request.DocTypeIds is not null)
            body["post_filter"] = Terms(SearchFields.DocTypeId, request.DocTypeIds);

        return body;
    }

    /// <summary>Document-open check: one ID + the same access filter as search, so the two always agree.</summary>
    public static JsonObject CanOpen(long documentId, IReadOnlyList<AccessResult> access) => new()
    {
        ["query"] = new JsonObject
        {
            ["bool"] = new JsonObject
            {
                ["filter"] = new JsonArray(
                    new JsonObject { ["ids"] = new JsonObject { ["values"] = new JsonArray(documentId.ToString(CultureInfo.InvariantCulture)) } },
                    AccessFilter(access))
            }
        }
    };

    /// <summary>
    /// All document types in one filter: (type 1 AND its access rule) OR (type 2 AND its rule) ...
    /// Each rule is tied to its own type, so a PO rule can never let an invoice through.
    /// Blocked types are left out. Nothing left = match_none, never "no filter".
    /// </summary>
    public static JsonObject AccessFilter(IReadOnlyList<AccessResult> access)
    {
        var perType = access.Where(a => !a.Blocked).Select(a => (JsonNode)new JsonObject
        {
            ["bool"] = new JsonObject
            {
                ["filter"] = new JsonArray(
                    new JsonObject { ["term"] = new JsonObject { [SearchFields.DocTypeId] = a.DocTypeId } },
                    a.Filter.DeepClone())
            }
        }).ToArray();

        return perType.Length == 0
            ? AccessCompiler.MatchNone()
            : new JsonObject { ["bool"] = new JsonObject { ["should"] = new JsonArray(perType), ["minimum_should_match"] = 1 } };
    }

    /// <summary>
    /// All words must match (operator "and"). With "or", a full code such as PO-2026-000041 would match
    /// every document containing "PO" or "2026". allText holds the text of all boosted fields, so words
    /// spread over several fields still match.
    /// </summary>
    private static JsonObject TextQuery(string text, IReadOnlyList<FieldBoost> boosts)
    {
        // Without a field list Elasticsearch searches EVERY field, including ones never meant to be searchable.
        if (boosts.Count == 0)
            throw new InvalidOperationException("No active rows in SearchFieldBoost: text search is not possible.");

        return new JsonObject
        {
            ["multi_match"] = new JsonObject
            {
                ["query"] = text,
                ["type"] = "best_fields",
                ["operator"] = "and",
                ["fields"] = new JsonArray(boosts
                    .Select(b => (JsonNode)$"{b.Field}^{b.Boost.ToString("0.##", CultureInfo.InvariantCulture)}").ToArray())
            }
        };
    }

    // ------------------------------------------------------------------ JSON helpers

    private static void AddTerms<T>(JsonArray filters, string field, IReadOnlyList<T>? values)
    {
        if (values is not null) filters.Add((JsonNode)Terms(field, values));
    }

    private static JsonObject Terms<T>(string field, IReadOnlyList<T> values) =>
        new() { ["terms"] = new JsonObject { [field] = new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()) } };

    private static void AddRange(JsonArray filters, string field, params (string Op, JsonNode? Value)[] limits)
    {
        var range = new JsonObject();
        foreach (var (op, value) in limits)
            if (value is not null) range[op] = value;
        if (range.Count > 0)
            filters.Add((JsonNode)new JsonObject { ["range"] = new JsonObject { [field] = range } });
    }

    private static JsonNode? Day(DateOnly? day) => day is null ? null : day.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z";

    private static JsonNode? Number(decimal? value) => value is null ? null : JsonValue.Create(value.Value);

    private static JsonObject Descending(string field) => new() { [field] = new JsonObject { ["order"] = "desc" } };
}
