namespace DataGenerator.Rows;

// Property names = SQL column names (BulkWriter maps by name). Source: 004_documents.sql, 005_document_types.sql.
// Left out on purpose (SQL fills them): Document.IsDeleted (0), RowVersion, computed DocTypeId on headers.
// Business dates (DATE columns) are DateTime with no time part; audit times are DateTime UTC.

// ---- Common (004) ----
public sealed record DocumentRow(
    long DocumentId, string DocumentCode, int DocTypeId, string DocumentName, byte StatusId,
    long CreatorId, string Currency, decimal TotalAmount, int RevisionNo,
    DateTime CreatedOn, DateTime ModifiedOn, long ModifiedBy);

public sealed record DocumentStakeholderRow(long DocumentId, long StakeholderId, byte StakeholderTypeId, byte? ApprovalSequence);
public sealed record DocumentCategoryRow(long DocumentId, int CategoryId);
public sealed record DocumentOrganisationRow(long DocumentId, int OrgId);
public sealed record DocumentRegionRow(long DocumentId, int RegionId);

// ---- Requisition (1) ----
public sealed record RequisitionRow(
    long DocumentId, byte SubTypeId, long RequesterId, DateTime? RequiredByDate,
    string? Justification, long? ShipToAddressId, byte? BudgetCheckStatus);

public sealed record RequisitionLineRow(
    long LineId, long DocumentId, short LineNumber, int? ItemId, string Description, int? CategoryId,
    decimal Quantity, byte UoMId, decimal? EstimatedUnitPrice, decimal LineAmount,
    int? SuggestedSupplierId, decimal OrderedQuantity, byte? ConversionStatus);

// ---- Contract (5) ----
public sealed record ContractRow(
    long DocumentId, byte SubTypeId, int SupplierId, DateTime StartDate, DateTime? EndDate,
    bool AutoRenew, short? NoticePeriodDays, string? PaymentTerms, decimal SpendToDate);

public sealed record ContractLineRow(
    long LineId, long DocumentId, short LineNumber, int? ItemId, int? CategoryId, decimal AgreedUnitPrice,
    byte UoMId, decimal? MinQuantity, decimal? MaxQuantity, DateTime? ValidFrom, DateTime? ValidTo);

public sealed record ContractClauseRow(long ClauseId, long DocumentId, string ClauseCode, string Title, string ClauseText);

// ---- Purchase order (2) ----
public sealed record PurchaseOrderRow(
    long DocumentId, byte SubTypeId, int SupplierId, long? ContractDocumentId, DateTime OrderDate,
    DateTime? RequiredByDate, string? PaymentTerms, long? ShipToAddressId, long? BillToAddressId,
    decimal SubTotal, decimal TaxAmount);

public sealed record PurchaseOrderLineRow(
    long LineId, long DocumentId, short LineNumber, long? RequisitionLineId, long? ContractLineId,
    int? ItemId, string Description, int? CategoryId, decimal Quantity, byte UoMId, decimal UnitPrice,
    decimal LineAmount, decimal ReceivedQuantity, decimal InvoicedQuantity, byte? LineStatus);

// ---- Goods receipt (3) ----
public sealed record GoodsReceiptRow(
    long DocumentId, byte SubTypeId, long OrderDocumentId, DateTime ReceiptDate,
    long? ReceivedById, string? DeliveryNoteNumber);

public sealed record GoodsReceiptLineRow(
    long LineId, long DocumentId, short LineNumber, long OrderLineId, decimal ReceivedQuantity,
    decimal AcceptedQuantity, decimal RejectedQuantity, string? RejectionReason);

// ---- Invoice (4) ----
public sealed record InvoiceRow(
    long DocumentId, byte SubTypeId, int SupplierId, string SupplierInvoiceNumber, DateTime InvoiceDate,
    DateTime? DueDate, decimal SubTotal, decimal TaxAmount, byte? MatchStatus, byte? PaymentStatus);

public sealed record InvoiceLineRow(
    long LineId, long DocumentId, short LineNumber, long? OrderLineId, string Description,
    decimal Quantity, decimal UnitPrice, decimal LineAmount, decimal TaxAmount, byte? MatchStatus,
    decimal? QuantityVariance, decimal? PriceVariance);
