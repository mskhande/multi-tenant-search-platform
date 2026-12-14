namespace DataGenerator.Rows;

// Property names = SQL column names (BulkWriter maps by name).
// CreatedOn / ModifiedOn: SQL defaults. ManagerGlobalUserId: left NULL (not used by access rules).

// Tenant DB (003_users_access.sql)
public sealed record UserRow(long UserId, long GlobalUserId, string Email, string FirstName, string LastName, bool IsActive);
public sealed record UserActivityRow(long GlobalUserId, int ActivityId);
public sealed record UserCategoryRow(long GlobalUserId, int CategoryId);
public sealed record UserOrganisationRow(long GlobalUserId, int OrgId);
public sealed record UserRegionRow(long GlobalUserId, int RegionId);

// TenantConfig (001_tables.sql + migration 002: Status -> IsActive). TenantId is computed: never sent.
public sealed record UserLoginRow(long GlobalUserId, string Email, bool IsActive);