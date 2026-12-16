/* =====================================================================
   tenant-template/search/Requisition_GetForSearch.sql
   OWNER: Requisition team
   Read procedure for the search document builder (ADR-004). Read-only.

   No supplier (only a suggestion per line) and no outgoing links: both result
   sets keep the fixed format.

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

CREATE OR ALTER PROCEDURE dbo.Requisition_GetForSearch
    @DocumentIds NVARCHAR(MAX)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Ids TABLE (DocumentId BIGINT NOT NULL PRIMARY KEY);
    INSERT INTO @Ids (DocumentId)
    SELECT DISTINCT CAST(value AS BIGINT) FROM STRING_SPLIT(@DocumentIds, N',');

    -- 1. Sub-type + supplier
    SELECT h.DocumentId, h.SubTypeId, st.Name AS SubTypeName,
           CAST(NULL AS INT) AS SupplierId, CAST(NULL AS NVARCHAR(200)) AS SupplierName
    FROM @Ids i
    JOIN dbo.Requisition     h  ON h.DocumentId = i.DocumentId
    JOIN dbo.DocumentSubType st ON st.DocTypeId = h.DocTypeId AND st.SubTypeId = h.SubTypeId;

    -- 2. Links: none
    SELECT CAST(NULL AS BIGINT) AS DocumentId, CAST(NULL AS INT) AS LinkedDocTypeId, CAST(NULL AS BIGINT) AS LinkedDocumentId
    WHERE 1 = 0;

    -- 3. Header
    SELECT h.DocumentId, h.RequesterId, CONCAT(u.FirstName, N' ', u.LastName) AS RequesterName,
           h.RequiredByDate, h.Justification, h.BudgetCheckStatus
    FROM @Ids i
    JOIN dbo.Requisition h ON h.DocumentId   = i.DocumentId
    JOIN dbo.[User]      u ON u.GlobalUserId = h.RequesterId;

    -- 4. Lines
    SELECT l.DocumentId, l.LineId, l.LineNumber, l.ItemId, it.Name AS ItemName, l.Description, l.CategoryId,
           l.Quantity, l.UoMId, l.EstimatedUnitPrice, l.LineAmount, l.SuggestedSupplierId,
           l.OrderedQuantity, l.ConversionStatus
    FROM @Ids i
    JOIN dbo.RequisitionLine l  ON l.DocumentId = i.DocumentId
    LEFT JOIN dbo.Item       it ON it.ItemId    = l.ItemId
    ORDER BY l.DocumentId, l.LineNumber;
END
GO

SET NOEXEC OFF;
GO
