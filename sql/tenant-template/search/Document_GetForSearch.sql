/* =====================================================================
   tenant-template/search/Document_GetForSearch.sql
   OWNER: Core Platform + Search teams
   Read procedure for the search document builder (ADR-004). Read-only.

   The platform's builder calls this first, then the team procedures. A team
   procedure never calls it, so no team can skip or change the access fields
   (creator, stakeholders, trees).
   A change here must help more than one document type (security fixes excepted).

   Result sets: 1 document, 2 stakeholders, 3 category, 4 organisation, 5 region.
   Trees: mapped nodes only; ancestors are added by the builder.
   Deleted documents ARE returned (IsDeleted = 1): the caller decides.

   @DocumentIds: comma-separated IDs ('501,502'). One call per batch, inside
   the caller's SNAPSHOT transaction. Run only in a Tenant_ database.
   ===================================================================== */
IF DB_NAME() NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database.', 16, 1);
    SET NOEXEC ON;
END
GO

CREATE OR ALTER PROCEDURE dbo.Document_GetForSearch
    @DocumentIds NVARCHAR(MAX)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Ids TABLE (DocumentId BIGINT NOT NULL PRIMARY KEY);
    INSERT INTO @Ids (DocumentId)
    SELECT DISTINCT CAST(value AS BIGINT) FROM STRING_SPLIT(@DocumentIds, N',');

    -- 1. Document
    SELECT d.DocumentId, d.DocumentCode, d.DocumentName, d.DocTypeId,
           CAST(d.RowVersion AS BIGINT) AS RowVersion, d.IsDeleted,
           d.StatusId, s.Name AS StatusName,
           d.CreatorId,  CONCAT(c.FirstName, N' ', c.LastName) AS CreatorName,
           d.ModifiedBy, CONCAT(m.FirstName, N' ', m.LastName) AS ModifiedByName,
           d.Currency, d.TotalAmount, d.RevisionNo, d.CreatedOn, d.ModifiedOn
    FROM @Ids i
    JOIN dbo.Document d ON d.DocumentId   = i.DocumentId
    JOIN dbo.Status   s ON s.StatusId     = d.StatusId
    JOIN dbo.[User]   c ON c.GlobalUserId = d.CreatorId
    JOIN dbo.[User]   m ON m.GlobalUserId = d.ModifiedBy;

    -- 2. Stakeholders
    SELECT x.DocumentId, x.StakeholderId, CONCAT(u.FirstName, N' ', u.LastName) AS StakeholderName,
           x.StakeholderTypeId, t.Name AS StakeholderTypeName
    FROM @Ids i
    JOIN dbo.Document_Stakeholder x ON x.DocumentId        = i.DocumentId
    JOIN dbo.[User]               u ON u.GlobalUserId      = x.StakeholderId
    JOIN dbo.StakeholderType      t ON t.StakeholderTypeId = x.StakeholderTypeId
    ORDER BY x.DocumentId, x.StakeholderTypeId, x.StakeholderId;

    -- 3. Category
    SELECT x.DocumentId, x.CategoryId AS NodeId, n.Name AS NodeName
    FROM @Ids i
    JOIN dbo.Document_Category x ON x.DocumentId = i.DocumentId
    JOIN dbo.Category          n ON n.CategoryId = x.CategoryId
    ORDER BY x.DocumentId, x.CategoryId;

    -- 4. Organisation
    SELECT x.DocumentId, x.OrgId AS NodeId, n.Name AS NodeName
    FROM @Ids i
    JOIN dbo.Document_Organisation x ON x.DocumentId = i.DocumentId
    JOIN dbo.Organisation          n ON n.OrgId      = x.OrgId
    ORDER BY x.DocumentId, x.OrgId;

    -- 5. Region
    SELECT x.DocumentId, x.RegionId AS NodeId, n.Name AS NodeName
    FROM @Ids i
    JOIN dbo.Document_Region x ON x.DocumentId = i.DocumentId
    JOIN dbo.Region          n ON n.RegionId   = x.RegionId
    ORDER BY x.DocumentId, x.RegionId;
END
GO

SET NOEXEC OFF;
GO
