using System.Text.Json.Nodes;
using Core.Search;
using Infrastructure;

namespace Api;

/// <summary>Total = documents matching the request, including the chosen types. Counts = per type, for all types.</summary>
public sealed record SearchResponse(long Total, int Page, int PageSize, IReadOnlyList<TypeCount> DocumentTypes, IReadOnlyList<SearchItem> Items)
{
    public static SearchResponse From(JsonNode answer, SearchRequest request, CallerContext caller)
    {
        var counts = answer["aggregations"]![SearchQueryBuilder.TypeCounts]!["buckets"]!.AsArray()
            .ToDictionary(b => b!["key"]!.GetValue<int>(), b => b!["doc_count"]!.GetValue<long>());
        var names = caller.DocTypes.ToDictionary(t => t.DocTypeId);

        // A blocked type has NO count (null, not 0): "temporarily unavailable" (ADR-003).
        var types = caller.Access.OrderBy(a => a.DocTypeId).Select(a => new TypeCount(
            a.DocTypeId, names[a.DocTypeId].Key, names[a.DocTypeId].Name,
            a.Blocked ? null : counts.GetValueOrDefault(a.DocTypeId),
            Available: !a.Blocked)).ToList();

        var hits = answer["hits"]!;
        return new SearchResponse(
            hits["total"]!["value"]!.GetValue<long>(), request.Page, request.PageSize, types,
            hits["hits"]!.AsArray().Select(h => SearchItem.From(h!["_source"]!["document"]!)).ToList());
    }
}

public sealed record TypeCount(int DocTypeId, string Key, string Name, long? Count, bool Available);

public sealed record SearchItem(
    long DocumentId, string? Code, string? Name, int DocTypeId, int? StatusId, string? Status, string? SubType,
    int? SupplierId, string? Supplier, long? CreatorId, string? Creator,
    string? Currency, decimal? TotalAmount, DateTimeOffset? CreatedOn, DateTimeOffset? ModifiedOn)
{
    public static SearchItem From(JsonNode d) => new(
        d["documentId"]!.GetValue<long>(), (string?)d["documentCode"], (string?)d["documentName"], d["docTypeId"]!.GetValue<int>(),
        (int?)d["statusId"], (string?)d["statusName"], (string?)d["subTypeName"],
        (int?)d["supplier"]?["id"], (string?)d["supplier"]?["name"], (long?)d["creatorId"], (string?)d["creatorName"],
        (string?)d["currency"], (decimal?)d["totalAmount"], (DateTimeOffset?)d["createdOn"], (DateTimeOffset?)d["modifiedOn"]);
}
