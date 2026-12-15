using Microsoft.Data.SqlClient;

namespace DataGenerator;

/// <summary>
/// One tree (Category, Organisation or Region) loaded from SQL into memory: parent, level, children.
/// Levels: business root = 0, L1 = first level under it (same convention as test-data.md grants).
/// Loaded from SQL (not from the tree generator), so it also sees nodes added later (ZZ-Test, session 9).
/// </summary>
public sealed class TreeIndex
{
    public const int TechnicalRootId = 1;
    public const int BusinessRootId = 2;

    private readonly Dictionary<int, int> _parent = new();          // the technical root has no entry
    private readonly Dictionary<int, int> _level = new();           // technical root = -1, business root = 0
    private readonly Dictionary<int, bool> _inBusiness = new();     // under the business root?
    private readonly HashSet<int> _hasChildren = new();
    private readonly Dictionary<int, List<int>> _businessByLevel = new();
    private readonly Dictionary<int, string> _name = new();

    public string Name { get; }
    public int NodeCount => _level.Count;
    /// <summary>Deepest business level (Acme category 4, Globex org 2, region 3).</summary>
    public int MaxLevel { get; private set; }

    private TreeIndex(string name) => Name = name;

    public static async Task<TreeIndex> LoadAsync(string connectionString, string table, string idColumn, string name)
    {
        var index = new TreeIndex(name);
        var rows = new List<(int Id, int? ParentId, string Name)>();

        await using (var conn = new SqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new SqlCommand($"SELECT {idColumn}, ParentId, Name FROM {table};", conn);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetString(2)));
        }

        foreach (var (id, parentId, nodeName) in rows)
        {
            index._name[id] = nodeName;
            if (parentId is int p)
            {
                index._parent[id] = p;
                index._hasChildren.Add(p);
            }
        }

        foreach (var (id, _, _) in rows)
            index.Resolve(id);

        foreach (var (id, _, _) in rows)
            if (index._inBusiness[id] && index._level[id] >= 1)
            {
                int level = index._level[id];
                if (!index._businessByLevel.TryGetValue(level, out var list))
                    index._businessByLevel[level] = list = [];
                list.Add(id);
                index.MaxLevel = Math.Max(index.MaxLevel, level);
            }

        foreach (var list in index._businessByLevel.Values)
            list.Sort();   // stable order = same random picks for the same seed
        return index;
    }

    /// <summary>Works out level and "under business root" for a node (walks up, remembers results).</summary>
    private void Resolve(int id)
    {
        if (_level.ContainsKey(id)) return;
        if (!_parent.TryGetValue(id, out var parent))
        {
            _level[id] = -1;                       // technical root
            _inBusiness[id] = false;
            return;
        }
        Resolve(parent);
        _level[id] = _level[parent] + 1;
        _inBusiness[id] = id == BusinessRootId || _inBusiness[parent];
    }

    public int Level(int id) => _level[id];
    public string NodeName(int id) => _name[id];
    public bool IsLeaf(int id) => !_hasChildren.Contains(id);

    /// <summary>Business nodes at a level (1 = L1). A level deeper than the tree gives the deepest level.</summary>
    public IReadOnlyList<int> BusinessNodesAt(int level) => _businessByLevel[Math.Clamp(level, 1, MaxLevel)];

    /// <summary>
    /// The node's ancestor at the given level, or the node itself if it is already at or above it.
    /// Example: AncestorAtLevel(laptop leaf, 2) = its L2 "Hardware"-type node.
    /// </summary>
    public int AncestorAtLevel(int id, int level)
    {
        while (_level[id] > level && _parent.TryGetValue(id, out var parent))
            id = parent;
        return id;
    }
}
