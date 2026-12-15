namespace DataGenerator;
using DataGenerator.Rows;

/// <summary>A leaf category plus the family it belongs to (used to name items).</summary>
public sealed record LeafCategory(int CategoryId, string Family);
public enum UserRole { Requester, Buyer, Receiver, ApClerk, Approver }

/// <summary>
/// A random user as later generators need it. Home org / home city are kept in memory only
/// (no table): documents are mapped to them (session 8 decision). Grants are derived from them,
/// so a user's documents usually fall inside their own grants.
/// </summary>
public sealed record GeneratedUser(
    long GlobalUserId, UserRole Role, string FullName, string Email,
    int HomeOrgId, int HomeCityId, int? CategoryGrantId, int? OrgGrantId, bool IsStar);

/// <summary>
/// What earlier generators created, kept in memory for later ones
/// (e.g. users get grants on tree nodes, items go on leaf categories).
/// Levels: index 0 = L1 (first level under the business root).
/// </summary>
public sealed class GeneratedData
{
    public List<int[]> CategoryLevels { get; } = [];
    public List<int[]> OrgLevels { get; } = [];
    public List<int[]> RegionLevels { get; } = [];
    public List<LeafCategory> LeafCategories { get; } = [];
    public List<int> SupplierIds { get; } = [];
    public List<ItemRow> Items { get; } = [];
    public List<GeneratedUser> Users { get; } = [];

    // Loaded from SQL right after the trees are written (TreeGenerator).
    public TreeIndex CategoryTree { get; set; } = null!;
    public TreeIndex OrgTree { get; set; } = null!;
    public TreeIndex RegionTree { get; set; } = null!;
}
