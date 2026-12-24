/* =====================================================================
   tenant-template/access/User_GetAccess.sql
   OWNER: Core Platform + Search teams
   One user's access data, read on every API request (ADR-003). Read-only.

   Result sets: 1 status (no row = unknown user), 2 activities, 3 tree grants.
   Tree: 0 Category, 1 Organisation, 2 Region (= TreeKind in the code).
   Returns plain data only. Which rule applies is decided by the rule engine.
   Run only in a Tenant_ database.
   ===================================================================== */
IF DB_NAME() NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database.', 16, 1);
    SET NOEXEC ON;
END
GO

CREATE OR ALTER PROCEDURE dbo.User_GetAccess
    @GlobalUserId BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    -- 1. Status
    SELECT IsActive FROM dbo.[User] WHERE GlobalUserId = @GlobalUserId;

    -- 2. Activities
    SELECT ActivityId FROM dbo.UserActivity WHERE GlobalUserId = @GlobalUserId;

    -- 3. Tree grants, as assigned
    SELECT 0 AS Tree, CategoryId AS NodeId FROM dbo.User_Category     WHERE GlobalUserId = @GlobalUserId
    UNION ALL
    SELECT 1,         OrgId                FROM dbo.User_Organisation WHERE GlobalUserId = @GlobalUserId
    UNION ALL
    SELECT 2,         RegionId             FROM dbo.User_Region       WHERE GlobalUserId = @GlobalUserId;
END
GO

SET NOEXEC OFF;
GO
