using System.Collections.Concurrent;
using Core.Search;

namespace Infrastructure;

/// <summary>
/// Tree paths from memory. Keeps only each node's parent ID (4 bytes per node, ~0.3 MB for Acme's
/// three trees). Safe to keep: a node's parent never changes (ADR-002), so a path cannot go stale.
/// A node created after loading is not known yet: the tree is loaded again once; if it is still
/// missing, the batch stops. A path is never guessed, because it decides who can see a document.
/// </summary>
public sealed class MemoryTreePaths : ITreePaths
{
    private const int Unknown = -1, NoParent = 0;

    private readonly ConcurrentDictionary<(int TenantId, TreeKind Tree), int[]> _parents = new();
    private readonly SemaphoreSlim _loadLock = new(1, 1);   // one load at a time, others wait for it

    public async Task<IReadOnlyDictionary<int, int[]>> GetPathsAsync(ITenantSession session, TreeKind tree, IReadOnlyCollection<int> nodeIds)
    {
        if (nodeIds.Count == 0) return new Dictionary<int, int[]>();

        var key = (session.TenantId, tree);
        if (!_parents.TryGetValue(key, out var parents) || !KnowsAll(parents, nodeIds))
            parents = await LoadAsync(session, key, nodeIds);

        return nodeIds.ToDictionary(id => id, id => PathOf(parents, id, tree));
    }

    public async Task<IReadOnlyDictionary<int, int[]>> GetKnownPathsAsync(ITenantSession session, TreeKind tree, IReadOnlyCollection<int> nodeIds)
    {
        if (nodeIds.Count == 0) return new Dictionary<int, int[]>();

        var key = (session.TenantId, tree);
        if (!_parents.TryGetValue(key, out var parents) || !KnowsAll(parents, nodeIds))
            parents = await LoadAsync(session, key, nodeIds);   // reload once, same as GetPathsAsync

        return nodeIds.Where(id => IsKnown(parents, id)).Distinct()
                      .ToDictionary(id => id, id => PathOf(parents, id, tree));
    }

    private async Task<int[]> LoadAsync(ITenantSession session, (int TenantId, TreeKind Tree) key, IReadOnlyCollection<int> nodeIds)
    {
        await _loadLock.WaitAsync();
        try
        {
            if (_parents.TryGetValue(key, out var loaded) && KnowsAll(loaded, nodeIds))
                return loaded;   // another batch loaded it while we waited

            var (table, idColumn) = key.Tree switch
            {
                TreeKind.Category => ("dbo.Category", "CategoryId"),
                TreeKind.Organisation => ("dbo.Organisation", "OrgId"),
                TreeKind.Region => ("dbo.Region", "RegionId"),
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            var rows = await session.QueryAsync<NodeParent>($"SELECT {idColumn} AS NodeId, ParentId FROM {table};");

            var parents = new int[rows.Max(r => r.NodeId) + 1];   // index = node ID, value = parent ID
            Array.Fill(parents, Unknown);
            foreach (var row in rows)
                parents[row.NodeId] = row.ParentId ?? NoParent;

            _parents[key] = parents;
            return parents;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static bool KnowsAll(int[] parents, IReadOnlyCollection<int> nodeIds) => nodeIds.All(id => IsKnown(parents, id));

    private static bool IsKnown(int[] parents, int id) => id > 0 && id < parents.Length && parents[id] != Unknown;

    /// <summary>Root first, the node itself last: [1, 2, 5, 40, 112].</summary>
    private static int[] PathOf(int[] parents, int nodeId, TreeKind tree)
    {
        var path = new List<int>();
        for (int id = nodeId; id != NoParent; id = parents[id])
        {
            if (!IsKnown(parents, id))
                throw new InvalidOperationException($"{tree} node {id} not found: document not indexed.");
            path.Add(id);
        }
        path.Reverse();
        return path.ToArray();
    }

    private sealed class NodeParent
    {
        public int NodeId { get; init; }
        public int? ParentId { get; init; }
    }
}
