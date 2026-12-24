namespace Core.Search;

/// <summary>
/// The contract every document type follows (strategy pattern, ADR-004). One class per type,
/// owned by that product team. The platform's builder calls it; it never calls the builder.
/// Only types that use OUR access rules belong here. Types with their own access design
/// (users, pending tasks) have their own index and indexer.
/// </summary>
public interface ISearchDocSource
{
    int DocTypeId { get; }

    /// <summary>= DocumentType.DocTypeKey: name of the team's object in the search document.</summary>
    string Key { get; }

    /// <summary>
    /// true: the platform reads the common part (creator, people, trees) from the Document tables.
    /// false: the team must supply it in TypePart.OwnCommon. No access fields = not indexed.
    /// </summary>
    bool UsesDocumentData { get; }

    /// <summary>Returns the team's own data for a whole batch (one procedure call, never one per document).</summary>
    Task<IReadOnlyDictionary<long, TypePart>> ReadAsync(ITenantSession session, IReadOnlyCollection<long> ids);
}

/// <summary>
/// An open read connection to ONE tenant's database. Everything read through one session belongs
/// to the same moment (snapshot), so header, lines and RowVersion always match.
/// </summary>
public interface ITenantSession
{
    int TenantId { get; }
    Task<IResultSets> ExecuteAsync(string procedureName, IReadOnlyCollection<long> documentIds);
    Task<IResultSets> ExecuteAsync(string procedureName, object? parameters = null);
    Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null);
}

/// <summary>The result sets of one procedure, read in order.</summary>
public interface IResultSets : IDisposable
{
    Task<IReadOnlyList<T>> ReadAsync<T>();
}

public enum TreeKind { Category, Organisation, Region }

/// <summary>
/// Gives each node's full path (ancestors + itself, IDs only). Today from memory; a Redis version
/// can replace it later without any change in the builder (ADR-004).
/// </summary>
public interface ITreePaths
{
    Task<IReadOnlyDictionary<int, int[]>> GetPathsAsync(ITenantSession session, TreeKind tree, IReadOnlyCollection<int> nodeIds);

    /// <summary>
    /// Same paths, but an unknown node is left out instead of stopping (used for access: one bad grant
    /// must only switch off that grant, never the user's whole access). The caller reports what is missing.
    /// </summary>
    Task<IReadOnlyDictionary<int, int[]>> GetKnownPathsAsync(ITenantSession session, TreeKind tree, IReadOnlyCollection<int> nodeIds);
}
