/* =====================================================================
   tenant-template/search/Contract_GetForSearch.sql
   OWNER: Contract team
   Read procedure for the search document builder (ADR-004). Read-only.

   No outgoing links (POs point to contracts, not the other way round).

   Fixed format of every team procedure:
   1 DocumentId, SubTypeId, SubTypeName, SupplierId, SupplierName
   2 DocumentId, LinkedDocTypeId, LinkedDocumentId
   3 the type's header   4 the type's lines   5 clauses

   @DocumentIds: comma-separated IDs ('501,502'). One call per batch, inside
   the caller's SNAPSHOT transaction. Run only in a Tenant_ database.
   ===================================================================== */
IF DB_NAME() NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database.', 16, 1);
    SET NOEXEC ON;
END
GO

CREATE OR ALTER PROCEDURE dbo.Contract_GetForSearch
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
    JOIN dbo.Contract        h  ON h.DocumentId = i.DocumentId
    JOIN dbo.DocumentSubType st ON st.DocTypeId = h.DocTypeId AND st.SubTypeId = h.SubTypeId
    JOIN dbo.Supplier        s  ON s.SupplierId = h.SupplierId;

    -- 2. Links: none
    SELECT CAST(NULL AS BIGINT) AS DocumentId, CAST(NULL AS INT) AS LinkedDocTypeId, CAST(NULL AS BIGINT) AS LinkedDocumentId
    WHERE 1 = 0;

    -- 3. Header
    SELECT h.DocumentId, h.StartDate, h.EndDate, h.AutoRenew, h.NoticePeriodDays, h.PaymentTerms, h.SpendToDate
    FROM @Ids i
    JOIN dbo.Contract h ON h.DocumentId = i.DocumentId;

    -- 4. Lines
    SELECT l.DocumentId, l.LineId, l.LineNumber, l.ItemId, it.Name AS ItemName, l.CategoryId,
           l.AgreedUnitPrice, l.UoMId, l.MinQuantity, l.MaxQuantity, l.ValidFrom, l.ValidTo
    FROM @Ids i
    JOIN dbo.ContractLine l  ON l.DocumentId = i.DocumentId
    LEFT JOIN dbo.Item    it ON it.ItemId    = l.ItemId
    ORDER BY l.DocumentId, l.LineNumber;

    -- 5. Clauses
    SELECT c.DocumentId, c.ClauseId, c.ClauseCode, c.Title, c.ClauseText
    FROM @Ids i
    JOIN dbo.ContractClause c ON c.DocumentId = i.DocumentId
    ORDER BY c.DocumentId, c.ClauseId;
END
GO

SET NOEXEC OFF;
GO
