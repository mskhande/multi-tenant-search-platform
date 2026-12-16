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
/// IDs of the hidden ZZ-Test branch in one tree (planted leak-test data, test-data.md section 3):
/// ZZ > A > A1 > A1a, ZZ > B > B1 > B1a, ZZ > B > B2.
/// </summary>
public sealed record ZzTestNodes(int Zz, int A, int B, int A1, int B1, int B2, int A1a, int B1a);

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

    // ZZ-Test nodes per tree (TreeGenerator), used only by planted users and documents.
    public ZzTestNodes ZzCategory { get; set; } = null!;
    public ZzTestNodes ZzOrg { get; set; } = null!;
    public ZzTestNodes ZzRegion { get; set; } = null!;
}
