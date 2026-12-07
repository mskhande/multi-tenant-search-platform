/* =====================================================================
   TenantConfig - tests/001_safeguards.sql
   Proves the database itself enforces the ADR-001 safeguards.

   - Uses RESERVED TEST IDs (9001, 900001, 900002) that real data never
     uses, so it works on an empty or a fully loaded database.
   - Runs inside one transaction and rolls back: nothing is left behind.
   - Prints PASS / FAIL per check and a summary at the end.
   Run the whole file at once (no selection). Read the Messages tab.
   ===================================================================== */

USE TenantConfig;
SET NOCOUNT ON;
SET XACT_ABORT OFF;   -- a blocked insert must not abort the whole test

DECLARE @Failures INT = 0;

BEGIN TRAN;

/* ---- Setup: one test server, cluster, tenant and user ------------- */
INSERT INTO dbo.DbServer (DbServerId, Host, Username, PasswordEncrypted)
VALUES (9001, N'test-sql-host', N'test', 0x00);

INSERT INTO dbo.SearchCluster (ClusterId, Endpoint, Username, PasswordEncrypted)
VALUES (9001, N'https://test-es-host', N'test', 0x00);

INSERT INTO dbo.Tenant (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias)
VALUES (900001, N'Test Tenant', 9001, N'Tenant_Test', 9001, N'testtenant');

INSERT INTO dbo.UserLogin (GlobalUserId, Email)
VALUES (9000010000000001, N'test.user@test.local');   -- TenantId 900001, UserId 1

PRINT '--- TenantConfig safeguard checks ---';

/* ---- CHECK 0: TenantId is computed from GlobalUserId -------------- */
IF (SELECT TenantId FROM dbo.UserLogin WHERE GlobalUserId = 9000010000000001) = 900001
    PRINT 'PASS  TenantId computed from GlobalUserId';
ELSE
BEGIN
    PRINT 'FAIL  TenantId computed from GlobalUserId';
    SET @Failures += 1;
END

/* ---- CHECK 1: duplicate email (different case) -------------------- */
BEGIN TRY
    INSERT INTO dbo.UserLogin (GlobalUserId, Email) VALUES (9000010000000002, N'TEST.USER@test.local');
    PRINT 'FAIL  Duplicate email was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_UserLogin_Email%'
        PRINT 'PASS  Duplicate email blocked                (UQ_UserLogin_Email)';
    ELSE BEGIN PRINT 'FAIL  Duplicate email - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 2: user for a tenant that does not exist --------------- */
BEGIN TRY
    INSERT INTO dbo.UserLogin (GlobalUserId, Email) VALUES (9000020000000001, N'nobody@test.local');
    PRINT 'FAIL  User for missing tenant was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_UserLogin_Tenant%'
        PRINT 'PASS  User for missing tenant blocked        (FK_UserLogin_Tenant)';
    ELSE BEGIN PRINT 'FAIL  Missing tenant - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 3: second tenant reusing the same database ------------- */
BEGIN TRY
    INSERT INTO dbo.Tenant (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias)
    VALUES (900002, N'Test Tenant 2', 9001, N'Tenant_Test', 9001, N'testtenant2');
    PRINT 'FAIL  Shared database was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_Tenant_DatabaseName%'
        PRINT 'PASS  Shared database blocked                (UQ_Tenant_DatabaseName)';
    ELSE BEGIN PRINT 'FAIL  Shared database - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 4: second tenant reusing the same index alias ---------- */
BEGIN TRY
    INSERT INTO dbo.Tenant (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias)
    VALUES (900002, N'Test Tenant 2', 9001, N'Tenant_Test2', 9001, N'testtenant');
    PRINT 'FAIL  Shared index alias was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_Tenant_SearchIndexAlias%'
        PRINT 'PASS  Shared index alias blocked             (UQ_Tenant_SearchIndexAlias)';
    ELSE BEGIN PRINT 'FAIL  Shared alias - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 5: TenantId above the system-wide limit ---------------- */
BEGIN TRY
    INSERT INTO dbo.Tenant (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias)
    VALUES (922337, N'Test Too Big', 9001, N'Tenant_TestTooBig', 9001, N'testtoobig');
    PRINT 'FAIL  TenantId above limit was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_Tenant_TenantIdRange%'
        PRINT 'PASS  TenantId above limit blocked           (CK_Tenant_TenantIdRange)';
    ELSE BEGIN PRINT 'FAIL  TenantId limit - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 6: GlobalUserId with UserId part = 0 ------------------- */
BEGIN TRY
    INSERT INTO dbo.UserLogin (GlobalUserId, Email) VALUES (9000010000000000, N'zero@test.local');
    PRINT 'FAIL  UserId part = 0 was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_UserLogin_UserIdPart%'
        PRINT 'PASS  UserId part = 0 blocked                (CK_UserLogin_UserIdPart)';
    ELSE BEGIN PRINT 'FAIL  UserId part - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 7: invalid tenant status ------------------------------- */
BEGIN TRY
    INSERT INTO dbo.Tenant (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias, Status)
    VALUES (900002, N'Test Tenant 2', 9001, N'Tenant_Test2', 9001, N'testtenant2', 9);
    PRINT 'FAIL  Invalid status was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_Tenant_Status%'
        PRINT 'PASS  Invalid tenant status blocked          (CK_Tenant_Status)';
    ELSE BEGIN PRINT 'FAIL  Status - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

ROLLBACK;   -- remove all test rows

PRINT '-------------------------------------';
IF @Failures = 0
    PRINT 'ALL CHECKS PASSED';
ELSE
    PRINT CAST(@Failures AS VARCHAR(10)) + ' CHECK(S) FAILED';
