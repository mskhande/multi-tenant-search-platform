/* =====================================================================
   tenant-template/search/GoodsReceipt_GetForSearch.sql
   OWNER: Goods Receipt team
   Read procedure for the search document builder (ADR-004). Read-only.

   Supplier, item and description come from the purchase order (derived fields,
   ADR-004): a receipt does not store them itself.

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

CREATE OR ALTER PROCEDURE dbo.GoodsReceipt_GetForSearch
    @DocumentIds NVARCHAR(MAX)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Ids TABLE (DocumentId BIGINT NOT NULL PRIMARY KEY);
    INSERT INTO @Ids (DocumentId)
    SELECT DISTINCT CAST(value AS BIGINT) FROM STRING_SPLIT(@DocumentIds, N',');

    -- 1. Sub-type + supplier (from the PO)
    SELECT h.DocumentId, h.SubTypeId, st.Name AS SubTypeName, po.SupplierId, s.Name AS SupplierName
    FROM @Ids i
    JOIN dbo.GoodsReceipt    h  ON h.DocumentId  = i.DocumentId
    JOIN dbo.DocumentSubType st ON st.DocTypeId  = h.DocTypeId AND st.SubTypeId = h.SubTypeId
    JOIN dbo.PurchaseOrder   po ON po.DocumentId = h.OrderDocumentId
    JOIN dbo.Supplier        s  ON s.SupplierId  = po.SupplierId;

    -- 2. Links
    SELECT h.DocumentId, 2 AS LinkedDocTypeId, h.OrderDocumentId AS LinkedDocumentId         -- 2 = purchase order (header)
    FROM @Ids i
    JOIN dbo.GoodsReceipt h ON h.DocumentId = i.DocumentId
    UNION
    SELECT l.DocumentId, 2, pl.DocumentId                                                    -- 2 = purchase order (lines)
    FROM @Ids i
    JOIN dbo.GoodsReceiptLine  l  ON l.DocumentId = i.DocumentId
    JOIN dbo.PurchaseOrderLine pl ON pl.LineId    = l.OrderLineId;

    -- 3. Header
    SELECT h.DocumentId, h.ReceiptDate, h.ReceivedById,
           CASE WHEN u.GlobalUserId IS NULL THEN NULL ELSE CONCAT(u.FirstName, N' ', u.LastName) END AS ReceivedByName,
           h.DeliveryNoteNumber
    FROM @Ids i
    JOIN dbo.GoodsReceipt h ON h.DocumentId   = i.DocumentId
    LEFT JOIN dbo.[User]  u ON u.GlobalUserId = h.ReceivedById;

    -- 4. Lines (item + description from the PO line)
    SELECT l.DocumentId, l.LineId, l.LineNumber, l.OrderLineId, pl.ItemId, it.Name AS ItemName, pl.Description,
           l.ReceivedQuantity, l.AcceptedQuantity, l.RejectedQuantity, l.RejectionReason
    FROM @Ids i
    JOIN dbo.GoodsReceiptLine  l  ON l.DocumentId = i.DocumentId
    JOIN dbo.PurchaseOrderLine pl ON pl.LineId    = l.OrderLineId
    LEFT JOIN dbo.Item         it ON it.ItemId    = pl.ItemId
    ORDER BY l.DocumentId, l.LineNumber;
END
GO

SET NOEXEC OFF;
GO
