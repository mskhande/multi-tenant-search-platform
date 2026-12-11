/* =====================================================================
   tenant-template/006_tenant_settings.sql
   Tenant settings: tables whose default rows are seeded by the template
   (007_reference_data.sql) and which each tenant may later change in its
   own database (no TenantId column needed: one database per tenant).
   Tables: DocumentNumbering, SearchFieldBoost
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
   DocumentNumbering - how new document codes are built, per document
   type: {Prefix}-{year}-{number, 6 digits}  e.g. PO-2026-000846.
   Prefix: a tenant may choose its own (e.g. PR instead of REQ).
   CounterYear + NextNumber: the next number to hand out. When a document
   is created in a new year, the write path resets the counter to 1 and
   sets CounterYear (one UPDATE with a row lock, so two saves never get
   the same number; built with SaveAsync, Phase 3).
   The data generator assigns its own numbers and then sets NextNumber
   past the highest number it used (post-load check, docs/test-data.md).
   Always set ModifiedOn on update.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.DocumentNumbering', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DocumentNumbering
    (
        DocTypeId           INT             NOT NULL,
        Prefix              NVARCHAR(10)    NOT NULL,
        CounterYear         SMALLINT        NOT NULL,
        NextNumber          INT             NOT NULL CONSTRAINT DF_DocumentNumbering_NextNumber DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_DocumentNumbering_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_DocumentNumbering_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_DocumentNumbering              PRIMARY KEY (DocTypeId),
        CONSTRAINT FK_DocumentNumbering_DocumentType FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT UQ_DocumentNumbering_Prefix       UNIQUE (Prefix),   -- two types can never share a prefix
        CONSTRAINT CK_DocumentNumbering_CounterYear  CHECK (CounterYear BETWEEN 1900 AND 9999),
        CONSTRAINT CK_DocumentNumbering_NextNumber   CHECK (NextNumber >= 1)
    );
END
GO

/* ---------------------------------------------------------------------
   SearchFieldBoost - the fields global search runs on, with their boosts
   (ADR-004). A row means "search this field": adding a field that holds
   hidden data would expose it through search, so rows are owned by
   development teams (changed through releases and code review, not a
   tenant UI). Fields are listed one by one: wildcards are rejected by
   the database. Cached per tenant as boosts:{tenantId}.
   Always set ModifiedOn on update.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.SearchFieldBoost', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SearchFieldBoost
    (
        SearchFieldId       INT IDENTITY(1, 1) NOT NULL,
        FieldKey            NVARCHAR(200)   NOT NULL,   -- ES field path, e.g. document.documentName
        Boost               DECIMAL(6, 2)   NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_SearchFieldBoost_IsActive   DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_SearchFieldBoost_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_SearchFieldBoost_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_SearchFieldBoost            PRIMARY KEY (SearchFieldId),
        CONSTRAINT UQ_SearchFieldBoost_FieldKey   UNIQUE (FieldKey),
        CONSTRAINT CK_SearchFieldBoost_Boost      CHECK (Boost > 0),
        CONSTRAINT CK_SearchFieldBoost_NoWildcard CHECK (FieldKey NOT LIKE N'%*%' AND FieldKey NOT LIKE N'%?%' AND FieldKey NOT LIKE N'% %')
    );
END
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
