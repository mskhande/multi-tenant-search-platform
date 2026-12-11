/* =====================================================================
   tenant-template/003_users_access.sql
   Users, activities, grants and access rules (ADR-001 / ADR-003).
   Objects: UserIdSeq, [User], UserActivity, User_Category,
            User_Organisation, User_Region, RuleAttribute, AccessRule,
            AccessRule_Activity, DocumentTypeSetting, vw_AccessRule
   Run in a Tenant_ database (select it in VS Code first).
   Safe to re-run: objects are created only if they do not exist
   (the view is CREATE OR ALTER).

   Note: USER is a reserved word in SQL Server, so the table is always
   written as [User] (in brackets).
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
   UserIdSeq - number generator for UserId (not a table).
   The API takes the next value BEFORE inserting, so it can compute
   GlobalUserId = TenantId x 10^10 + UserId and insert both together.
   Never repeats; gaps are normal (failed inserts do not give numbers back).
   --------------------------------------------------------------------- */
IF NOT EXISTS (SELECT 1 FROM sys.sequences WHERE name = N'UserIdSeq' AND schema_id = SCHEMA_ID(N'dbo'))
BEGIN
    CREATE SEQUENCE dbo.UserIdSeq
        AS BIGINT
        START WITH 1
        INCREMENT BY 1
        MINVALUE 1
        MAXVALUE 9999999999
        NO CYCLE;
END
GO

/* ---------------------------------------------------------------------
   [User] - the real user record for this tenant.
   IsActive: 0 = cannot log in or see data. New users start at 0 and are
   set to 1 only after UserLogin (TenantConfig) is created. A user with
   IsActive = 0 and no UserLogin row is a half-created user (cleanup job).
   Access is denied if EITHER this table or UserLogin says inactive.
   Always set ModifiedOn on update.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.[User]', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[User]
    (
        UserId              BIGINT          NOT NULL,
        GlobalUserId        BIGINT          NOT NULL,
        Email               NVARCHAR(320)   NOT NULL,
        FirstName           NVARCHAR(100)   NOT NULL,
        LastName            NVARCHAR(100)   NOT NULL,
        IsActive            BIT             NOT NULL CONSTRAINT DF_User_IsActive   DEFAULT 0,
        ManagerGlobalUserId BIGINT          NULL,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_User_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_User_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_User                    PRIMARY KEY (UserId),
        CONSTRAINT UQ_User_GlobalUserId       UNIQUE (GlobalUserId),
        CONSTRAINT UQ_User_Email              UNIQUE (Email),
        CONSTRAINT FK_User_Manager            FOREIGN KEY (ManagerGlobalUserId) REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT CK_User_UserIdRange        CHECK (UserId BETWEEN 1 AND 9999999999),
        CONSTRAINT CK_User_GlobalUserIdMatch  CHECK (GlobalUserId % 10000000000 = UserId),
        CONSTRAINT CK_User_NotOwnManager      CHECK (ManagerGlobalUserId <> GlobalUserId)
    );

    CREATE INDEX IX_User_ManagerGlobalUserId ON dbo.[User] (ManagerGlobalUserId);
END
GO

/* ---------------------------------------------------------------------
   UserActivity - which activities (access levels) a user has.
   Composite PK: the same user + activity pair can exist only once.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.UserActivity', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UserActivity
    (
        GlobalUserId        BIGINT          NOT NULL,
        ActivityId          INT             NOT NULL,

        CONSTRAINT PK_UserActivity          PRIMARY KEY (GlobalUserId, ActivityId),
        CONSTRAINT FK_UserActivity_User     FOREIGN KEY (GlobalUserId) REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT FK_UserActivity_Activity FOREIGN KEY (ActivityId)   REFERENCES dbo.Activity (ActivityId)
    );

    CREATE INDEX IX_UserActivity_ActivityId ON dbo.UserActivity (ActivityId);
END
GO

/* ---------------------------------------------------------------------
   Grant tables - a user's grants in each tree (stored as assigned, not
   expanded). PK = (user, node); the extra index on the node column
   answers "who has a grant on node X" (FK check on node delete, admin
   screens).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.User_Category', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Category
    (
        GlobalUserId        BIGINT          NOT NULL,
        CategoryId          INT             NOT NULL,

        CONSTRAINT PK_User_Category          PRIMARY KEY (GlobalUserId, CategoryId),
        CONSTRAINT FK_User_Category_User     FOREIGN KEY (GlobalUserId) REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT FK_User_Category_Category FOREIGN KEY (CategoryId)   REFERENCES dbo.Category (CategoryId)
    );

    CREATE INDEX IX_User_Category_CategoryId ON dbo.User_Category (CategoryId);
END
GO

IF OBJECT_ID(N'dbo.User_Organisation', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Organisation
    (
        GlobalUserId        BIGINT          NOT NULL,
        OrgId               INT             NOT NULL,

        CONSTRAINT PK_User_Organisation              PRIMARY KEY (GlobalUserId, OrgId),
        CONSTRAINT FK_User_Organisation_User         FOREIGN KEY (GlobalUserId) REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT FK_User_Organisation_Organisation FOREIGN KEY (OrgId)        REFERENCES dbo.Organisation (OrgId)
    );

    CREATE INDEX IX_User_Organisation_OrgId ON dbo.User_Organisation (OrgId);
END
GO

IF OBJECT_ID(N'dbo.User_Region', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Region
    (
        GlobalUserId        BIGINT          NOT NULL,
        RegionId            INT             NOT NULL,

        CONSTRAINT PK_User_Region        PRIMARY KEY (GlobalUserId, RegionId),
        CONSTRAINT FK_User_Region_User   FOREIGN KEY (GlobalUserId) REFERENCES dbo.[User] (GlobalUserId),
        CONSTRAINT FK_User_Region_Region FOREIGN KEY (RegionId)     REFERENCES dbo.Region (RegionId)
    );

    CREATE INDEX IX_User_Region_RegionId ON dbo.User_Region (RegionId);
END
GO

/* ---------------------------------------------------------------------
   RuleAttribute - every token that may appear in a rule expression,
   built-in (Creator, Stakeholder, Cat, Org, Reg) or custom (added by a
   product team through the search team). Elasticsearch is the source of
   truth: EsField is the path in the search document, chosen by the
   product team (no naming restriction).
   Kind: 1 = UserRef   (EsField == the current user's GlobalUserId)
         2 = Tree      (user's grants + Down/Both direction)
         3 = FixedValue (EsField <Operator> CompareValue; CompareValue may
                         be a JSON array when IsArray = 1: == means "in",
                         != means "not in")
   IDs are fixed (assigned by reference data / the search team).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.RuleAttribute', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RuleAttribute
    (
        RuleAttributeId     TINYINT         NOT NULL,
        Token               NVARCHAR(50)    NOT NULL,
        Kind                TINYINT         NOT NULL,
        EsField             NVARCHAR(200)   NOT NULL,
        Operator            NVARCHAR(2)     NULL,
        CompareValue        NVARCHAR(500)   NULL,
        IsArray             BIT             NULL,
        IsCustom            BIT             NOT NULL CONSTRAINT DF_RuleAttribute_IsCustom   DEFAULT 0,
        DocTypeId           INT             NULL,     -- NULL = all document types
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_RuleAttribute_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_RuleAttribute_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_RuleAttribute              PRIMARY KEY (RuleAttributeId),
        CONSTRAINT UQ_RuleAttribute_Token        UNIQUE (Token),
        CONSTRAINT UQ_RuleAttribute_IdKind       UNIQUE (RuleAttributeId, Kind),   -- target of the Tree-only FK below
        CONSTRAINT FK_RuleAttribute_DocumentType FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT CK_RuleAttribute_Kind         CHECK (Kind IN (1, 2, 3)),
        CONSTRAINT CK_RuleAttribute_Operator     CHECK (Operator IN (N'==', N'!=', N'>', N'<', N'>=', N'<=')),
        -- FixedValue needs Operator + CompareValue + IsArray; other kinds must leave them empty
        CONSTRAINT CK_RuleAttribute_FixedValueFields CHECK (
               (Kind = 3  AND Operator IS NOT NULL AND CompareValue IS NOT NULL AND IsArray IS NOT NULL)
            OR (Kind <> 3 AND Operator IS NULL     AND CompareValue IS NULL     AND IsArray IS NULL)),
        -- Arrays: only == (in) or != (not in), and CompareValue must be valid JSON
        CONSTRAINT CK_RuleAttribute_Array CHECK (
               IsArray IS NULL OR IsArray = 0
            OR (Operator IN (N'==', N'!=') AND ISJSON(CompareValue) = 1))
    );
END
GO

/* ---------------------------------------------------------------------
   AccessRule - visibility rules per document type, checked in Priority
   order (1, 2, 3 ...). The first rule whose activity conditions match
   the user wins. The default rule (IsDefault = 1, no activity
   conditions) is checked last. No match and no default -> deny.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.AccessRule', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessRule
    (
        RuleId              INT IDENTITY(1, 1) NOT NULL,
        DocTypeId           INT             NOT NULL,
        Priority            SMALLINT        NOT NULL,
        IsDefault           BIT             NOT NULL CONSTRAINT DF_AccessRule_IsDefault  DEFAULT 0,
        Expression          NVARCHAR(1000)  NOT NULL,   -- e.g. Creator | Stakeholder | (Cat & Org & Reg)
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_AccessRule_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_AccessRule_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_AccessRule              PRIMARY KEY (RuleId),
        CONSTRAINT FK_AccessRule_DocumentType FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT UQ_AccessRule_Priority     UNIQUE (DocTypeId, Priority),
        CONSTRAINT CK_AccessRule_Priority     CHECK (Priority > 0)
    );

    -- At most one default rule per document type
    CREATE UNIQUE INDEX UX_AccessRule_OneDefault ON dbo.AccessRule (DocTypeId) WHERE IsDefault = 1;
END
GO

/* ---------------------------------------------------------------------
   AccessRule_Activity - activity conditions of a rule.
   ConditionType 1 (AnyOf):  the user needs ANY of these activities.
   ConditionType 2 (NoneOf): the user must have NONE of these activities.
   (A future 3 = AllOf needs only the rule engine + this CHECK.)
   Deleting a rule deletes its conditions (CASCADE). An activity used by
   a rule cannot be deleted (FK) - this prevents a NoneOf
   condition from silently disappearing and widening access.
   A default rule must have no rows here (checked by the test script).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.AccessRule_Activity', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccessRule_Activity
    (
        RuleId              INT             NOT NULL,
        ActivityId          INT             NOT NULL,
        ConditionType       TINYINT         NOT NULL,   -- 1 = AnyOf, 2 = NoneOf

        CONSTRAINT PK_AccessRule_Activity               PRIMARY KEY (RuleId, ActivityId),
        CONSTRAINT FK_AccessRule_Activity_Rule          FOREIGN KEY (RuleId)     REFERENCES dbo.AccessRule (RuleId) ON DELETE CASCADE,
        CONSTRAINT FK_AccessRule_Activity_Activity      FOREIGN KEY (ActivityId) REFERENCES dbo.Activity (ActivityId),
        CONSTRAINT CK_AccessRule_Activity_ConditionType CHECK (ConditionType IN (1, 2))
    );

    CREATE INDEX IX_AccessRule_Activity_ActivityId ON dbo.AccessRule_Activity (ActivityId);
END
GO

/* ---------------------------------------------------------------------
   DocumentTypeSetting - Down / Both direction per document type and
   Tree attribute (one row each). New trees need no schema change.
   Direction: 0 = Down, 1 = Both. A missing row means Down (narrower,
   fail-safe).
   AttributeKind is a fixed computed value (2 = Tree) used in a composite
   foreign key, so ONLY Tree attributes can get a direction.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.DocumentTypeSetting', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DocumentTypeSetting
    (
        DocTypeId           INT             NOT NULL,
        RuleAttributeId     TINYINT         NOT NULL,
        AttributeKind       AS CAST(2 AS TINYINT) PERSISTED,
        Direction           TINYINT         NOT NULL CONSTRAINT DF_DocumentTypeSetting_Direction  DEFAULT 0,
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_DocumentTypeSetting_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_DocumentTypeSetting               PRIMARY KEY (DocTypeId, RuleAttributeId),
        CONSTRAINT FK_DocumentTypeSetting_DocumentType  FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT FK_DocumentTypeSetting_TreeAttribute FOREIGN KEY (RuleAttributeId, AttributeKind)
                                                        REFERENCES dbo.RuleAttribute (RuleAttributeId, Kind),
        CONSTRAINT CK_DocumentTypeSetting_Direction     CHECK (Direction IN (0, 1))
    );
END
GO

/* ---------------------------------------------------------------------
   vw_AccessRule - readable view of the rules for people (support, demos,
   debugging). The code reads the tables, never this view.
   --------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_AccessRule
AS
SELECT
    r.RuleId,
    r.DocTypeId,
    dt.DocTypeName,
    r.Priority,
    r.IsDefault,
    STRING_AGG(CASE WHEN ra.ConditionType = 1 THEN a.ActivityName END, N', ') AS AnyOf,
    STRING_AGG(CASE WHEN ra.ConditionType = 2 THEN a.ActivityName END, N', ') AS NoneOf,
    r.Expression
FROM dbo.AccessRule r
JOIN dbo.DocumentType dt              ON dt.DocTypeId = r.DocTypeId
LEFT JOIN dbo.AccessRule_Activity ra  ON ra.RuleId    = r.RuleId
LEFT JOIN dbo.Activity a              ON a.ActivityId = ra.ActivityId
GROUP BY r.RuleId, r.DocTypeId, dt.DocTypeName, r.Priority, r.IsDefault, r.Expression;
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
