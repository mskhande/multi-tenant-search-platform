/* =====================================================================
   tenant-template/004_documents.sql
   Common document tables shared by all document types (ADR-002).
   Tables: Document, Document_Stakeholder, Document_Category,
           Document_Organisation, Document_Region
   Run in a Tenant_ database (select it in VS Code first).
   Safe to re-run: each table is created only if it does not exist.

   TOUCH RULE (ADR-002): any change to a document's header, lines,
   stakeholders, mappings or links must also update its Document row
   (ModifiedOn, ModifiedBy) in the same transaction, so RowVersion moves.
   RowVersion (read together with the data) is the Elasticsearch version.
   ===================================================================== */

/* ---- Safety guard: refuse to run outside a Tenant_ database -------- */
DECLARE @CurrentDb SYSNAME = DB_NAME();
IF @CurrentDb NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database, not in %s.', 16, 1, @CurrentDb);
    SET NOEXEC ON;   -- skip everything below
END
GO

/* ---------------------------------------------------------------------
   Document - the common part of every document (one row per document).
   DocumentCode is unique within the tenant (codes carry a type prefix).
   StatusId must be allowed for the document type (composite FK to
   DocumentType_Status). CreatorId / ModifiedBy are GlobalUserIds.
   IsDeleted = 1: soft delete; the indexer removes it from ES.
   UQ_Document_IdType lets type-specific headers check that they belong
   to a document of the right type (composite FK in 005).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Document', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Document
    (
        DocumentId          BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentCode        NVARCHAR(50)    NOT NULL,
        DocTypeId           INT             NOT NULL,
        DocumentName        NVARCHAR(500)   NOT NULL,
        StatusId            TINYINT         NOT NULL,
        CreatorId           BIGINT          NOT NULL,
        Currency            CHAR(3)         NOT NULL,
        TotalAmount         DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_Document_TotalAmount DEFAULT 0,
        RevisionNo          INT             NOT NULL CONSTRAINT DF_Document_RevisionNo  DEFAULT 0,
        IsDeleted           BIT             NOT NULL CONSTRAINT DF_Document_IsDeleted   DEFAULT 0,
        RowVersion          ROWVERSION      NOT NULL,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Document_CreatedOn   DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Document_ModifiedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedBy          BIGINT          NOT NULL,

        CONSTRAINT PK_Document              PRIMARY KEY (DocumentId),
        CONSTRAINT UQ_Document_Code         UNIQUE (DocumentCode),
        CONSTRAINT UQ_Document_IdType       UNIQUE (DocumentId, DocTypeId),
        CONSTRAINT FK_Document_DocumentType FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT FK_Document_Status       FOREIGN KEY (DocTypeId, StatusId) REFERENCES dbo.DocumentType_Status (DocTypeId, StatusId),
        CONSTRAINT FK_Document_Creator      FOREIGN KEY (CreatorId)  REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT FK_Document_ModifiedBy   FOREIGN KEY (ModifiedBy) REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT CK_Document_Currency     CHECK (Currency COLLATE Latin1_General_BIN LIKE '[A-Z][A-Z][A-Z]'),
        CONSTRAINT CK_Document_RevisionNo   CHECK (RevisionNo >= 0)
    );

    CREATE INDEX IX_Document_CreatorId ON dbo.Document (CreatorId);
END
GO

/* ---------------------------------------------------------------------
   Document_Stakeholder - people involved in a document and their role.
   The same person may appear with different roles (e.g. Requester and
   Approver), but only once per role. ApprovalSequence only for approvers.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Document_Stakeholder', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Document_Stakeholder
    (
        DocumentId          BIGINT          NOT NULL,
        StakeholderId       BIGINT          NOT NULL,   -- GlobalUserId
        StakeholderTypeId   TINYINT         NOT NULL,
        ApprovalSequence    TINYINT         NULL,

        CONSTRAINT PK_Document_Stakeholder      PRIMARY KEY (DocumentId, StakeholderId, StakeholderTypeId),
        CONSTRAINT FK_Document_Stakeholder_Doc  FOREIGN KEY (DocumentId)        REFERENCES dbo.Document (DocumentId),
        CONSTRAINT FK_Document_Stakeholder_User FOREIGN KEY (StakeholderId)     REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT FK_Document_Stakeholder_Type FOREIGN KEY (StakeholderTypeId) REFERENCES dbo.StakeholderType (StakeholderTypeId),
        CONSTRAINT CK_Document_Stakeholder_Seq  CHECK (ApprovalSequence IS NULL OR ApprovalSequence > 0)
    );

    CREATE INDEX IX_Document_Stakeholder_StakeholderId ON dbo.Document_Stakeholder (StakeholderId);
END
GO

/* ---------------------------------------------------------------------
   Document mapping tables - which tree nodes a document is tagged to.
   Matched against the user's grants (User_Category etc.) by DAC in ES.
   No ON DELETE CASCADE: documents are soft-deleted, never hard-deleted
   in normal use, so an accidental hard delete is blocked instead.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Document_Category', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Document_Category
    (
        DocumentId          BIGINT          NOT NULL,
        CategoryId          INT             NOT NULL,

        CONSTRAINT PK_Document_Category          PRIMARY KEY (DocumentId, CategoryId),
        CONSTRAINT FK_Document_Category_Doc      FOREIGN KEY (DocumentId) REFERENCES dbo.Document (DocumentId),
        CONSTRAINT FK_Document_Category_Category FOREIGN KEY (CategoryId) REFERENCES dbo.Category (CategoryId)
    );

    CREATE INDEX IX_Document_Category_CategoryId ON dbo.Document_Category (CategoryId);
END
GO

IF OBJECT_ID(N'dbo.Document_Organisation', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Document_Organisation
    (
        DocumentId          BIGINT          NOT NULL,
        OrgId               INT             NOT NULL,

        CONSTRAINT PK_Document_Organisation              PRIMARY KEY (DocumentId, OrgId),
        CONSTRAINT FK_Document_Organisation_Doc          FOREIGN KEY (DocumentId) REFERENCES dbo.Document (DocumentId),
        CONSTRAINT FK_Document_Organisation_Organisation FOREIGN KEY (OrgId)      REFERENCES dbo.Organisation (OrgId)
    );

    CREATE INDEX IX_Document_Organisation_OrgId ON dbo.Document_Organisation (OrgId);
END
GO

IF OBJECT_ID(N'dbo.Document_Region', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Document_Region
    (
        DocumentId          BIGINT          NOT NULL,
        RegionId            INT             NOT NULL,

        CONSTRAINT PK_Document_Region        PRIMARY KEY (DocumentId, RegionId),
        CONSTRAINT FK_Document_Region_Doc    FOREIGN KEY (DocumentId) REFERENCES dbo.Document (DocumentId),
        CONSTRAINT FK_Document_Region_Region FOREIGN KEY (RegionId)   REFERENCES dbo.Region (RegionId)
    );

    CREATE INDEX IX_Document_Region_RegionId ON dbo.Document_Region (RegionId);
END
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
