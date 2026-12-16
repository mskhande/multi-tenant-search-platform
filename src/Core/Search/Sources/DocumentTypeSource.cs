using System.Text.Json.Serialization;

namespace Core.Search.Sources;

/// <summary>The lookup list. A new document type adds one line here.</summary>
public static class SearchSources
{
    public static IReadOnlyList<ISearchDocSource> All { get; } =
    [
        new RequisitionSource(),
        new PurchaseOrderSource(),
        new GoodsReceiptSource(),
        new InvoiceSource(),
        new ContractSource(),
    ];
}

/// <summary>
/// Shared reading steps for types with a {Type}_GetForSearch procedure in the fixed format:
/// 1 sub-type + supplier, 2 links, 3 header, 4 lines, then optional extras.
/// A team's class only names its procedure and lists its own fields.
/// </summary>
public abstract class DocumentTypeSource<THeader, TLine> : ISearchDocSource
    where THeader : HeaderRow<TLine>
    where TLine : SearchRow
{
    public abstract int DocTypeId { get; }
    public abstract string Key { get; }
    protected abstract string ProcedureName { get; }
    public bool UsesDocumentData => true;

    public async Task<IReadOnlyDictionary<long, TypePart>> ReadAsync(ITenantSession session, IReadOnlyCollection<long> ids)
    {
        using var sets = await session.ExecuteAsync(ProcedureName, ids);
        var shared = (await sets.ReadAsync<SharedRow>()).ToDictionary(x => x.DocumentId);
        var links = (await sets.ReadAsync<LinkRow>()).ToLookup(x => x.DocumentId);
        var headers = await sets.ReadAsync<THeader>();
        var lines = (await sets.ReadAsync<TLine>()).ToLookup(x => x.DocumentId);

        foreach (var header in headers)
            header.Lines = lines[header.DocumentId].ToArray();
        await ReadExtrasAsync(sets, headers);

        return headers.ToDictionary(h => h.DocumentId, h =>
        {
            var s = shared[h.DocumentId];
            return new TypePart(
                Body: h,
                SubTypeId: s.SubTypeId,
                SubTypeName: s.SubTypeName,
                Supplier: s.SupplierId is int supplierId ? new IdName(supplierId, s.SupplierName) : null,
                Links: links[h.DocumentId].Select(l => new DocumentLink(l.LinkedDocTypeId, l.LinkedDocumentId)).ToArray());
        });
    }

    /// <summary>For types with more result sets (contract clauses).</summary>
    protected virtual Task ReadExtrasAsync(IResultSets sets, IReadOnlyList<THeader> headers) => Task.CompletedTask;
}

// ---- Row base classes. Property names = SQL column names; [JsonIgnore] = not sent to Elasticsearch.

public abstract class SearchRow
{
    [JsonIgnore] public long DocumentId { get; init; }
}

public abstract class HeaderRow<TLine> : SearchRow
{
    public IReadOnlyList<TLine> Lines { get; set; } = [];
}

/// <summary>Every line has an ID, a number and (usually) an item.</summary>
public abstract class LineRow : SearchRow
{
    public long LineId { get; init; }
    public short LineNumber { get; init; }
    [JsonIgnore] public int? ItemId { get; init; }
    [JsonIgnore] public string? ItemName { get; init; }
    public IdName? Item => ItemId is int id ? new IdName(id, ItemName) : null;
}

public sealed class SharedRow : SearchRow
{
    public byte SubTypeId { get; init; }
    public string SubTypeName { get; init; } = "";
    public int? SupplierId { get; init; }
    public string? SupplierName { get; init; }
}

public sealed class LinkRow : SearchRow
{
    public int LinkedDocTypeId { get; init; }
    public long LinkedDocumentId { get; init; }
}
