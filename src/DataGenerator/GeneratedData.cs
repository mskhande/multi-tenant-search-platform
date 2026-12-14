namespace DataGenerator;
using DataGenerator.Rows;

/// <summary>A leaf category plus the family it belongs to (used to name items).</summary>
public sealed record LeafCategory(int CategoryId, string Family);
public enum UserRole { Requester, Buyer, Receiver, ApClerk, Approver }
public sealed record GeneratedUser(long GlobalUserId, UserRole Role);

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
}