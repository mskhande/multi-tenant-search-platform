sql
/* =====================================================================
   TenantConfig - 003_dev_tenants.sql   (DEV ONLY)
   Registers the local SQL server, ES cluster and the two dev tenants.
   PasswordEncrypted = 0x00 is a PLACEHOLDER (credential encryption is
   built in February); local tools use the .env connection instead.
   Safe to re-run: inserts only missing rows.
   ===================================================================== */
USE TenantConfig;
GO

INSERT INTO dbo.DbServer (DbServerId, Host, Username, PasswordEncrypted)
SELECT 1, N'localhost,1433', N'sa', 0x00
WHERE NOT EXISTS (SELECT 1 FROM dbo.DbServer WHERE DbServerId = 1);

INSERT INTO dbo.SearchCluster (ClusterId, Endpoint, Username, PasswordEncrypted)
SELECT 1, N'http://localhost:9200', N'elastic', 0x00
WHERE NOT EXISTS (SELECT 1 FROM dbo.SearchCluster WHERE ClusterId = 1);

INSERT INTO dbo.Tenant (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias)
SELECT v.TenantId, v.Name, 1, v.DatabaseName, 1, v.Alias
FROM (VALUES (1, N'Acme',   N'Tenant_Acme',   N'acme'),
             (2, N'Globex', N'Tenant_Globex', N'globex')) v (TenantId, Name, DatabaseName, Alias)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Tenant t WHERE t.TenantId = v.TenantId);

SELECT TenantId, Name, DatabaseName, SearchIndexAlias, Status FROM dbo.Tenant;
GO