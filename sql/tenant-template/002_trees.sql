/* =====================================================================
   tenant-template/002_trees.sql
   Hierarchy trees (ADR-002 / ADR-003) and the Item master.
   Tables: Category, Organisation, Region, Item
   Run in a Tenant_ database (select it in VS Code first).
   Safe to re-run: each table is created only if it does not exist.

   Tree rules (same for all three trees):
   - ParentId points to the parent row in the same table; NULL = root.
   - Exactly ONE root per tree (filtered unique index). The root is
     created during tenant provisioning; the tenant admin gets a grant
     on it (ADR-003).
   - A node cannot be its own parent (CHECK).
   - Sibling names are unique (same name allowed under different parents).
   - Loops (A -> B -> A) are blocked by a trigger on each tree table.
     Deliberate exception to "no triggers": triggers are avoided on busy
     transactional tables, but trees are master data changed rarely by
     admins, where integrity matters more than write speed.
   - IsActive: 1 = usable on new mappings, 0 = not usable. Always set
     ModifiedOn on update.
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
   Category tree (e.g. All Categories > Indirect > IT > Laptops)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Category', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Category
    (
        CategoryId          INT IDENTITY(1, 1) NOT NULL,
        ParentId            INT             NULL,
        Name                NVARCHAR(200)   NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_Category_IsActive   DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Category_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Category_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_Category             PRIMARY KEY (CategoryId),
        CONSTRAINT FK_Category_Parent      FOREIGN KEY (ParentId) REFERENCES dbo.Category (CategoryId),
        CONSTRAINT CK_Category_NotOwnParent CHECK (ParentId <> CategoryId),
        CONSTRAINT UQ_Category_SiblingName UNIQUE (ParentId, Name)
    );

    CREATE UNIQUE INDEX UX_Category_SingleRoot ON dbo.Category (ParentId) WHERE ParentId IS NULL;
    -- No separate ParentId index: UQ_Category_SiblingName (ParentId, Name) already serves "children of X".
END
GO

/* ---------------------------------------------------------------------
   Organisation tree (e.g. All Organisations > Finance > Accounts Payable)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Organisation', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Organisation
    (
        OrgId               INT IDENTITY(1, 1) NOT NULL,
        ParentId            INT             NULL,
        Name                NVARCHAR(200)   NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_Organisation_IsActive   DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Organisation_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Organisation_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_Organisation              PRIMARY KEY (OrgId),
        CONSTRAINT FK_Organisation_Parent       FOREIGN KEY (ParentId) REFERENCES dbo.Organisation (OrgId),
        CONSTRAINT CK_Organisation_NotOwnParent CHECK (ParentId <> OrgId),
        CONSTRAINT UQ_Organisation_SiblingName  UNIQUE (ParentId, Name)
    );

    CREATE UNIQUE INDEX UX_Organisation_SingleRoot ON dbo.Organisation (ParentId) WHERE ParentId IS NULL;
    -- No separate ParentId index: UQ_Organisation_SiblingName (ParentId, Name) already serves "children of X".
END
GO

/* ---------------------------------------------------------------------
   Region tree (e.g. Global > Asia > India > Mumbai)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Region', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Region
    (
        RegionId            INT IDENTITY(1, 1) NOT NULL,
        ParentId            INT             NULL,
        Name                NVARCHAR(200)   NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_Region_IsActive   DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Region_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Region_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_Region              PRIMARY KEY (RegionId),
        CONSTRAINT FK_Region_Parent       FOREIGN KEY (ParentId) REFERENCES dbo.Region (RegionId),
        CONSTRAINT CK_Region_NotOwnParent CHECK (ParentId <> RegionId),
        CONSTRAINT UQ_Region_SiblingName  UNIQUE (ParentId, Name)
    );

    CREATE UNIQUE INDEX UX_Region_SingleRoot ON dbo.Region (ParentId) WHERE ParentId IS NULL;
    -- No separate ParentId index: UQ_Region_SiblingName (ParentId, Name) already serves "children of X".
END
GO

/* ---------------------------------------------------------------------
   Item - catalog items used on lines. CategoryId places the item in the
   Category tree; UoMId is its default unit of measure.
   IsActive: 0 = discontinued (not usable on new documents).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Item', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Item
    (
        ItemId              INT IDENTITY(1, 1) NOT NULL,
        Name                NVARCHAR(200)   NOT NULL,
        CategoryId          INT             NOT NULL,
        UoMId               TINYINT         NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_Item_IsActive   DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Item_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Item_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_Item          PRIMARY KEY (ItemId),
        CONSTRAINT FK_Item_Category FOREIGN KEY (CategoryId) REFERENCES dbo.Category (CategoryId),
        CONSTRAINT FK_Item_UoM      FOREIGN KEY (UoMId)      REFERENCES dbo.UoM (UoMId)
    );

    CREATE INDEX IX_Item_CategoryId ON dbo.Item (CategoryId);
END
GO

/* ---------------------------------------------------------------------
   Loop prevention triggers (one per tree).
   After a node is inserted or its ParentId changes, walk up from its new
   parent. If the walk reaches the node itself, the change would create a
   loop -> roll back with an error. Depth is capped at 1000 levels.
   --------------------------------------------------------------------- */
CREATE OR ALTER TRIGGER dbo.TR_Category_PreventLoop ON dbo.Category
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(ParentId) RETURN;

    DECLARE @Loops INT;

    WITH Ancestors AS
    (
        SELECT i.CategoryId AS StartId, i.ParentId AS AncestorId, 1 AS Depth
        FROM inserted i
        WHERE i.ParentId IS NOT NULL
        UNION ALL
        SELECT a.StartId, c.ParentId, a.Depth + 1
        FROM Ancestors a
        JOIN dbo.Category c ON c.CategoryId = a.AncestorId
        WHERE c.ParentId IS NOT NULL
          AND a.AncestorId <> a.StartId
          AND a.Depth < 1000
    )
    SELECT @Loops = COUNT(*) FROM Ancestors WHERE AncestorId = StartId
    OPTION (MAXRECURSION 1000);

    IF @Loops > 0
    BEGIN
        ROLLBACK TRANSACTION;
        THROW 50001, 'Category tree: this change would create a loop (a node cannot be under its own descendant).', 1;
    END
END
GO

CREATE OR ALTER TRIGGER dbo.TR_Organisation_PreventLoop ON dbo.Organisation
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(ParentId) RETURN;

    DECLARE @Loops INT;

    WITH Ancestors AS
    (
        SELECT i.OrgId AS StartId, i.ParentId AS AncestorId, 1 AS Depth
        FROM inserted i
        WHERE i.ParentId IS NOT NULL
        UNION ALL
        SELECT a.StartId, o.ParentId, a.Depth + 1
        FROM Ancestors a
        JOIN dbo.Organisation o ON o.OrgId = a.AncestorId
        WHERE o.ParentId IS NOT NULL
          AND a.AncestorId <> a.StartId
          AND a.Depth < 1000
    )
    SELECT @Loops = COUNT(*) FROM Ancestors WHERE AncestorId = StartId
    OPTION (MAXRECURSION 1000);

    IF @Loops > 0
    BEGIN
        ROLLBACK TRANSACTION;
        THROW 50002, 'Organisation tree: this change would create a loop (a node cannot be under its own descendant).', 1;
    END
END
GO

CREATE OR ALTER TRIGGER dbo.TR_Region_PreventLoop ON dbo.Region
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(ParentId) RETURN;

    DECLARE @Loops INT;

    WITH Ancestors AS
    (
        SELECT i.RegionId AS StartId, i.ParentId AS AncestorId, 1 AS Depth
        FROM inserted i
        WHERE i.ParentId IS NOT NULL
        UNION ALL
        SELECT a.StartId, r.ParentId, a.Depth + 1
        FROM Ancestors a
        JOIN dbo.Region r ON r.RegionId = a.AncestorId
        WHERE r.ParentId IS NOT NULL
          AND a.AncestorId <> a.StartId
          AND a.Depth < 1000
    )
    SELECT @Loops = COUNT(*) FROM Ancestors WHERE AncestorId = StartId
    OPTION (MAXRECURSION 1000);

    IF @Loops > 0
    BEGIN
        ROLLBACK TRANSACTION;
        THROW 50003, 'Region tree: this change would create a loop (a node cannot be under its own descendant).', 1;
    END
END
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
