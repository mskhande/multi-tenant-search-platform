namespace DataGenerator.Rows;

// Property names = SQL column names. IsActive / CreatedOn / ModifiedOn: SQL defaults.

public sealed record SupplierRow(int SupplierId, string Name);