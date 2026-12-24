namespace Core.Search;

/// <summary>
/// Names of the search index fields that queries and access rules use, written once. They must match
/// es/tenant-template/index_v1.json (a unit test checks every one of them).
/// Elasticsearch's own words (bool, filter, terms ...) stay as plain text where they are used.
/// </summary>
public static class SearchFields
{
    public const string DocumentId = "document.documentId";
    public const string DocumentCode = "document.documentCode";
    public const string DocumentName = "document.documentName";
    public const string DocTypeId = "document.docTypeId";
    public const string StatusId = "document.statusId";
    public const string StatusName = "document.statusName";
    public const string SubTypeName = "document.subTypeName";
    public const string SupplierId = "document.supplier.id";
    public const string SupplierName = "document.supplier.name";
    public const string CreatorId = "document.creatorId";
    public const string CreatorName = "document.creatorName";
    public const string Currency = "document.currency";
    public const string TotalAmount = "document.totalAmount";
    public const string CreatedOn = "document.createdOn";
    public const string ModifiedOn = "document.modifiedOn";

    public const string Category = "document.category";
    public const string Organisation = "document.organisation";
    public const string Region = "document.region";

    /// <summary>The document's nodes and everything above them: used to look DOWN from a grant.</summary>
    public static string PathIds(string tree) => tree + ".pathIds";

    /// <summary>Only the nodes the document is tagged with: used to look UP from a grant.</summary>
    public static string MappedId(string tree) => tree + ".mapped.id";
}
