/* =====================================================================
   tenant-template/001_masters.sql
   Master (reference) tables for a tenant database (ADR-002).
   Tables: DocumentType, Status, DocumentType_Status, StakeholderType,
           Activity, UoM, Supplier
   Run in a Tenant_ database (select it in VS Code first).
   Safe to re-run: each table is created only if it does not exist.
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
   DocumentType - fixed IDs (1 Requisition ... 5 Contract), never change.
   DocTypeKey: fixed technical key (e.g. 'purchaseOrder'), NEVER updated.
     Used for ES field keys (linkedDocuments.purchaseOrder) and filtered
     alias names (acme_purchaseorders). Loaded and cached by the code.
   DocTypeName: display name only; may be renamed anytime (e.g. "PO").
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.DocumentType', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DocumentType
    (
        DocTypeId           INT             NOT NULL,
        DocTypeKey          NVARCHAR(50)    NOT NULL,
        DocTypeName         NVARCHAR(100)   NOT NULL,

        CONSTRAINT PK_DocumentType      PRIMARY KEY (DocTypeId),
        CONSTRAINT UQ_DocumentType_Key  UNIQUE (DocTypeKey),
        CONSTRAINT UQ_DocumentType_Name UNIQUE (DocTypeName)
    );
END
GO

/* ---------------------------------------------------------------------
   Status - one global, document-type-agnostic list
   (1 Draft, 2 Submitted, 3 Approved, ...). The same meaning always has
   the same ID, so "all Approved documents" is a single filter in search.
   Name is a display name and may be renamed.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Status', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Status
    (
        StatusId            TINYINT         NOT NULL,
        Name                NVARCHAR(100)   NOT NULL,

        CONSTRAINT PK_Status      PRIMARY KEY (StatusId),
        CONSTRAINT UQ_Status_Name UNIQUE (Name)
    );
END
GO

/* ---------------------------------------------------------------------
   DocumentType_Status - which statuses each document type allows
   (e.g. a PO can be Approved but never Paid). Configuration data:
   changes only when a workflow changes. Document (script 004) has a
   foreign key on (DocTypeId, StatusId) to this table, so invalid
   combinations are rejected by the database.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.DocumentType_Status', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DocumentType_Status
    (
        DocTypeId           INT             NOT NULL,
        StatusId            TINYINT         NOT NULL,

        CONSTRAINT PK_DocumentType_Status              PRIMARY KEY (DocTypeId, StatusId),
        CONSTRAINT FK_DocumentType_Status_DocumentType FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT FK_DocumentType_Status_Status       FOREIGN KEY (StatusId)  REFERENCES dbo.Status (StatusId)
    );
END
GO

/* ---------------------------------------------------------------------
   StakeholderType - 1 Requester, 2 Approver, 3 Buyer, ...
   Used in stakeholderTypeKey (GlobalUserId x 1000 + StakeholderTypeId).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.StakeholderType', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.StakeholderType
    (
        StakeholderTypeId   TINYINT         NOT NULL,
        Name                NVARCHAR(100)   NOT NULL,

        CONSTRAINT PK_StakeholderType      PRIMARY KEY (StakeholderTypeId),
        CONSTRAINT UQ_StakeholderType_Name UNIQUE (Name)
    );
END
GO

/* ---------------------------------------------------------------------
   Activity - access levels assigned directly to users (ADR-003).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Activity', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Activity
    (
        ActivityId          INT             NOT NULL,
        ActivityName        NVARCHAR(100)   NOT NULL,

        CONSTRAINT PK_Activity      PRIMARY KEY (ActivityId),
        CONSTRAINT UQ_Activity_Name UNIQUE (ActivityName)
    );
END
GO

/* ---------------------------------------------------------------------
   UoM - unit of measure, defined per tenant (EA, BOX, KG, L, ...).
   Lines store UoMId; Code is for display only.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.UoM', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UoM
    (
        UoMId               TINYINT         NOT NULL,
        Code                NVARCHAR(10)    NOT NULL,
        Name                NVARCHAR(50)    NOT NULL,

        CONSTRAINT PK_UoM      PRIMARY KEY (UoMId),
        CONSTRAINT UQ_UoM_Code UNIQUE (Code)
    );
END
GO

/* ---------------------------------------------------------------------
   Supplier - business data created by users, so IDs are auto-numbered.
   Name is not unique (one company can be registered more than once,
   e.g. per branch). Name is indexed in ES as supplier.name; a rename
   needs update-by-query on supplier.id.
   IsActive: 1 = can be used on new documents; 0 = not usable on new
   documents (existing documents keep it). Always set ModifiedOn on update.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Supplier', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Supplier
    (
        SupplierId          INT IDENTITY(1, 1) NOT NULL,
        Name                NVARCHAR(200)   NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_Supplier_IsActive   DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Supplier_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Supplier_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_Supplier PRIMARY KEY (SupplierId)
    );

    CREATE INDEX IX_Supplier_Name ON dbo.Supplier (Name);
END
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
