/* =====================================================================
   tenantconfig/procedures/UserLogin_GetRoute.sql
   OWNER: Core Platform team
   First step of every API request (ADR-001). Read-only.

   Where does this user's tenant live, and may the user log in?
   No row = unknown user. The tenant comes from UserLogin, whose TenantId is
   computed from GlobalUserId, never from anything the caller sends.
   LoginIsActive = 1 only if BOTH the login and the tenant are active.
   ===================================================================== */
IF DB_NAME() <> N'TenantConfig'
BEGIN
    RAISERROR('Run this script in the TenantConfig database.', 16, 1);
    SET NOEXEC ON;
END
GO

CREATE OR ALTER PROCEDURE dbo.UserLogin_GetRoute
    @GlobalUserId BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    SELECT t.TenantId, t.DatabaseName, t.SearchIndexAlias, t.Status, c.Endpoint AS SearchEndpoint,
           CAST(CASE WHEN l.IsActive = 1 AND t.Status = 1 THEN 1 ELSE 0 END AS BIT) AS LoginIsActive
    FROM dbo.UserLogin l
    JOIN dbo.Tenant        t ON t.TenantId  = l.TenantId
    JOIN dbo.SearchCluster c ON c.ClusterId = t.SearchClusterId
    WHERE l.GlobalUserId = @GlobalUserId;
END
GO

SET NOEXEC OFF;
GO
