/* =====================================================================
   tenant-template/search/PurchaseOrder_GetForSearch.sql
   OWNER: Purchase Order team
   Read procedure for the search document builder (ADR-004). Read-only.

   Links: contract (header or lines) and requisition (lines).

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

CREATE OR ALTER PROCEDURE dbo.PurchaseOrder_GetForSearch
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
    JOIN dbo.PurchaseOrder   h  ON h.DocumentId = i.DocumentId
    JOIN dbo.DocumentSubType st ON st.DocTypeId = h.DocTypeId AND st.SubTypeId = h.SubTypeId
    JOIN dbo.Supplier        s  ON s.SupplierId = h.SupplierId;

    -- 2. Links (UNION removes duplicates)
    SELECT h.DocumentId, 5 AS LinkedDocTypeId, h.ContractDocumentId AS LinkedDocumentId      -- 5 = contract (header)
    FROM @Ids i
    JOIN dbo.PurchaseOrder h ON h.DocumentId = i.DocumentId
    WHERE h.ContractDocumentId IS NOT NULL
    UNION
    SELECT l.DocumentId, 5, cl.DocumentId                                                    -- 5 = contract (lines)
    FROM @Ids i
    JOIN dbo.PurchaseOrderLine l  ON l.DocumentId = i.DocumentId
    JOIN dbo.ContractLine      cl ON cl.LineId    = l.ContractLineId
    UNION
    SELECT l.DocumentId, 1, rl.DocumentId                                                    -- 1 = requisition (lines)
    FROM @Ids i
    JOIN dbo.PurchaseOrderLine l  ON l.DocumentId = i.DocumentId
    JOIN dbo.RequisitionLine   rl ON rl.LineId    = l.RequisitionLineId;

    -- 3. Header
    SELECT h.DocumentId, h.OrderDate, h.RequiredByDate, h.PaymentTerms, h.SubTotal, h.TaxAmount
    FROM @Ids i
    JOIN dbo.PurchaseOrder h ON h.DocumentId = i.DocumentId;

    -- 4. Lines
    SELECT l.DocumentId, l.LineId, l.LineNumber, l.RequisitionLineId, l.ContractLineId,
           l.ItemId, it.Name AS ItemName, l.Description, l.CategoryId, l.Quantity, l.UoMId,
           l.UnitPrice, l.LineAmount, l.ReceivedQuantity, l.InvoicedQuantity, l.LineStatus
    FROM @Ids i
    JOIN dbo.PurchaseOrderLine l  ON l.DocumentId = i.DocumentId
    LEFT JOIN dbo.Item         it ON it.ItemId    = l.ItemId
    ORDER BY l.DocumentId, l.LineNumber;
END
GO

SET NOEXEC OFF;
GO
