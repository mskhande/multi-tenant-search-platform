namespace DataGenerator.Rows;

// One record per tree table. Property names = SQL column names (BulkWriter maps by name).
// IsActive / CreatedOn / ModifiedOn are left out: SQL defaults fill them (IsActive = 1).

public sealed record CategoryRow(int CategoryId, int? ParentId, string Name);

public sealed record OrganisationRow(int OrgId, int? ParentId, string Name);

public sealed record RegionRow(int RegionId, int? ParentId, string Name);