namespace Core.Search;

/// <summary>
/// The only code that builds index and alias names (ADR-001), so the loader, live sync and the
/// query builder can never disagree. Elasticsearch names must be lowercase.
/// </summary>
public static class SearchNames
{
    /// <summary>acme + 1 = acme_v1 (the real index; never queried directly).</summary>
    public static string Index(string tenantAlias, int version) => $"{tenantAlias}_v{version}";

    /// <summary>acme + purchaseOrder = acme_purchaseorders (filtered alias for one document type).</summary>
    public static string DocTypeAlias(string tenantAlias, string docTypeKey) => $"{tenantAlias}_{docTypeKey.ToLowerInvariant()}s";

    /// <summary>acme_v12 = 12.</summary>
    public static int VersionOf(string indexName) => int.Parse(indexName[(indexName.LastIndexOf("_v", StringComparison.Ordinal) + 2)..]);
}
