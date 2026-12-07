/* =====================================================================
   TenantConfig - 001_tables.sql
   Shared configuration database (ADR-001 Tenancy model).
   Tables: DbServer, SearchCluster, Tenant, UserLogin
   Safe to re-run: each table is created only if it does not exist.
   ===================================================================== */

USE TenantConfig;
GO

/* ---------------------------------------------------------------------
   DbServer - one row per SQL Server that hosts tenant databases.
   Password is AES-GCM encrypted: [keyVersion][nonce][tag][cipher].
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.DbServer', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DbServer
    (
        DbServerId          INT             NOT NULL,
        Host                NVARCHAR(255)   NOT NULL,
        Username            NVARCHAR(128)   NOT NULL,
        PasswordEncrypted   VARBINARY(512)  NOT NULL,
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_DbServer_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_DbServer      PRIMARY KEY (DbServerId),
        CONSTRAINT UQ_DbServer_Host UNIQUE (Host)
    );
END
GO

/* ---------------------------------------------------------------------
   SearchCluster - one row per Elasticsearch cluster.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.SearchCluster', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SearchCluster
    (
        ClusterId           INT             NOT NULL,
        Endpoint            NVARCHAR(500)   NOT NULL,
        Username            NVARCHAR(128)   NOT NULL,
        PasswordEncrypted   VARBINARY(512)  NOT NULL,
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_SearchCluster_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_SearchCluster          PRIMARY KEY (ClusterId),
        CONSTRAINT UQ_SearchCluster_Endpoint UNIQUE (Endpoint)
    );
END
GO

/* ---------------------------------------------------------------------
   Tenant - one row per client company.
   TenantId is assigned by onboarding (not IDENTITY), never reused.
   TenantId <= 922,336: system-wide limit (stakeholderTypeKey, ADR-002).
   UNIQUE on DatabaseName / SearchIndexAlias: never two tenants in one
   database or index (ADR-001 rule, enforced by the database itself).
   Status: 1 = Active, 2 = Inactive (deactivated, never deleted).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Tenant', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Tenant
    (
        TenantId            INT             NOT NULL,
        Name                NVARCHAR(200)   NOT NULL,
        DbServerId          INT             NOT NULL,
        DatabaseName        NVARCHAR(128)   NOT NULL,
        SearchClusterId     INT             NOT NULL,
        SearchIndexAlias    NVARCHAR(100)   NOT NULL,
        Status              TINYINT         NOT NULL CONSTRAINT DF_Tenant_Status     DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_Tenant_CreatedOn  DEFAULT SYSUTCDATETIME(),
        ModifiedOn          DATETIME2       NOT NULL CONSTRAINT DF_Tenant_ModifiedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_Tenant                  PRIMARY KEY (TenantId),
        CONSTRAINT UQ_Tenant_Name             UNIQUE (Name),
        CONSTRAINT UQ_Tenant_DatabaseName     UNIQUE (DatabaseName),
        CONSTRAINT UQ_Tenant_SearchIndexAlias UNIQUE (SearchIndexAlias),
        CONSTRAINT FK_Tenant_DbServer         FOREIGN KEY (DbServerId)      REFERENCES dbo.DbServer (DbServerId),
        CONSTRAINT FK_Tenant_SearchCluster    FOREIGN KEY (SearchClusterId) REFERENCES dbo.SearchCluster (ClusterId),
        CONSTRAINT CK_Tenant_TenantIdRange    CHECK (TenantId BETWEEN 1 AND 922336),
        CONSTRAINT CK_Tenant_Status           CHECK (Status IN (1, 2))
    );
END
GO

/* ---------------------------------------------------------------------
   UserLogin - routing only: which tenant does this email belong to?
   GlobalUserId = TenantId x 10^10 + UserId (UserId from the tenant DB).
   TenantId is computed from GlobalUserId, so the two can never disagree.
   Keep this table minimal: no names or other personal data beyond email.
   Status: 1 = Active, 2 = Inactive. If this OR the tenant's User table
   says not Active -> deny.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.UserLogin', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UserLogin
    (
        GlobalUserId        BIGINT          NOT NULL,
        Email               NVARCHAR(320)   NOT NULL,
        TenantId            AS CAST(GlobalUserId / 10000000000 AS INT) PERSISTED NOT NULL,
        Status              TINYINT         NOT NULL CONSTRAINT DF_UserLogin_Status    DEFAULT 1,
        CreatedOn           DATETIME2       NOT NULL CONSTRAINT DF_UserLogin_CreatedOn DEFAULT SYSUTCDATETIME(),

        CONSTRAINT PK_UserLogin        PRIMARY KEY (GlobalUserId),
        CONSTRAINT UQ_UserLogin_Email  UNIQUE (Email),
        CONSTRAINT FK_UserLogin_Tenant FOREIGN KEY (TenantId) REFERENCES dbo.Tenant (TenantId),
        CONSTRAINT CK_UserLogin_UserIdPart CHECK (GlobalUserId % 10000000000 > 0),
        CONSTRAINT CK_UserLogin_Status CHECK (Status IN (1, 2))
    );

    CREATE INDEX IX_UserLogin_TenantId ON dbo.UserLogin (TenantId);
END
GO
