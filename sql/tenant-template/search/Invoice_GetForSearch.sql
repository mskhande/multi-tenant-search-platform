/* =====================================================================
   tenant-template/search/Invoice_GetForSearch.sql
   OWNER: Invoice team
   Read procedure for the search document builder (ADR-004). Read-only.

   Item comes from the PO line. Non-PO invoices have no PO line (no link, no item),
   so those joins are LEFT.

   Fixed format of every team procedure:
   1 DocumentId, SubTypeId, SubTypeName, SupplierId, SupplierName
   2 DocumentId, LinkedDocTypeId, LinkedDocumentId
   3 the type's header   4 the type's lines

   @DocumentIds: comma-separated IDs ('501,502'). One call per batch, inside
   the caller's SNAPSHOT transaction. Run only in a Tenant_ database.
   ===================================================================== */
IF DB_NAME() NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database.', 16, 1);
    SET NOEXEC ON;
END
GO

CREATE OR ALTER PROCEDURE dbo.Invoice_GetForSearch
    @DocumentIds NVARCHAR(MAX)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Ids TABLE (DocumentId BIGINT NOT NULL PRIMARY KEY);
    INSERT INTO @Ids (DocumentId)
    SELECT DISTINCT CAST(value AS BIGINT) FROM STRING_SPLIT(@DocumentIds, N',');

    -- 1. Sub-type + supplier
    SELECT h.DocumentId, h.SubTypeId, st.Name AS SubTypeName, h.SupplierId, s.Name AS SupplierName
    FROM @Ids i
    JOIN dbo.Invoice         h  ON h.DocumentId = i.DocumentId
    JOIN dbo.DocumentSubType st ON st.DocTypeId = h.DocTypeId AND st.SubTypeId = h.SubTypeId
    JOIN dbo.Supplier        s  ON s.SupplierId = h.SupplierId;

    -- 2. Links
    SELECT DISTINCT l.DocumentId, 2 AS LinkedDocTypeId, pl.DocumentId AS LinkedDocumentId    -- 2 = purchase order (lines)
    FROM @Ids i
    JOIN dbo.InvoiceLine       l  ON l.DocumentId = i.DocumentId
    JOIN dbo.PurchaseOrderLine pl ON pl.LineId    = l.OrderLineId;

    -- 3. Header
    SELECT h.DocumentId, h.SupplierInvoiceNumber, h.InvoiceDate, h.DueDate, h.SubTotal, h.TaxAmount,
           h.MatchStatus, h.PaymentStatus
    FROM @Ids i
    JOIN dbo.Invoice h ON h.DocumentId = i.DocumentId;

    -- 4. Lines (item from the PO line)
    SELECT l.DocumentId, l.LineId, l.LineNumber, l.OrderLineId, pl.ItemId, it.Name AS ItemName, l.Description,
           l.Quantity, l.UnitPrice, l.LineAmount, l.TaxAmount, l.MatchStatus, l.QuantityVariance, l.PriceVariance
    FROM @Ids i
    JOIN dbo.InvoiceLine            l  ON l.DocumentId = i.DocumentId
    LEFT JOIN dbo.PurchaseOrderLine pl ON pl.LineId    = l.OrderLineId
    LEFT JOIN dbo.Item              it ON it.ItemId    = pl.ItemId
    ORDER BY l.DocumentId, l.LineNumber;
END
GO

SET NOEXEC OFF;
GO
