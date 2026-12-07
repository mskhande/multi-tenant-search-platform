/* =====================================================================
   tenant-template/tests/002_tree_checks.sql
   Proves the tree rules in 002_trees.sql work: no self-parent, no loops
   (direct or deep), valid moves allowed, single root.

   - Run in a Tenant_ database. Works whether or not the trees already
     have data: test nodes hang under the existing root (or a temporary
     root if the tree is empty) and are named '__TEST_...'.
   - The loop triggers roll back on error, so this test cannot use one
     big transaction. Instead it deletes its own test nodes at the end.
   - Prints PASS / FAIL per check and a summary. Read the Messages tab.
   ===================================================================== */

DECLARE @CurrentDb SYSNAME = DB_NAME();
IF @CurrentDb NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database, not in %s.', 16, 1, @CurrentDb);
    SET NOEXEC ON;
END
GO

SET NOCOUNT ON;
SET XACT_ABORT OFF;

DECLARE @Failures INT = 0;
DECLARE @Root INT, @CreatedRoot BIT = 0;
DECLARE @A INT, @B INT, @C INT, @Parent INT;

PRINT '--- Tree checks (Region, plus loop checks on Category and Organisation) ---';

/* ---- Setup: Region test chain  root > A > B > C ------------------- */
SELECT @Root = RegionId FROM dbo.Region WHERE ParentId IS NULL;
IF @Root IS NULL
BEGIN
    INSERT INTO dbo.Region (ParentId, Name) VALUES (NULL, N'__TEST_Root');
    SET @Root = SCOPE_IDENTITY();
    SET @CreatedRoot = 1;
END

INSERT INTO dbo.Region (ParentId, Name) VALUES (@Root, N'__TEST_Asia');   SET @A = SCOPE_IDENTITY();
INSERT INTO dbo.Region (ParentId, Name) VALUES (@A,    N'__TEST_India');  SET @B = SCOPE_IDENTITY();
INSERT INTO dbo.Region (ParentId, Name) VALUES (@B,    N'__TEST_Mumbai'); SET @C = SCOPE_IDENTITY();

/* ---- CHECK 1: node under itself -> CHECK constraint --------------- */
BEGIN TRY
    UPDATE dbo.Region SET ParentId = @A WHERE RegionId = @A;
    PRINT 'FAIL  Node under itself was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    IF ERROR_MESSAGE() LIKE '%CK_Region_NotOwnParent%'
        PRINT 'PASS  Node under itself blocked               (CK_Region_NotOwnParent)';
    ELSE BEGIN PRINT 'FAIL  Self-parent - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 2: A under its child B -> trigger --------------------- */
BEGIN TRY
    UPDATE dbo.Region SET ParentId = @B WHERE RegionId = @A;
    PRINT 'FAIL  Direct loop (A under its child) was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    IF ERROR_MESSAGE() LIKE '%would create a loop%'
        PRINT 'PASS  Direct loop blocked                     (TR_Region_PreventLoop)';
    ELSE BEGIN PRINT 'FAIL  Direct loop - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 3: A under its grandchild C -> trigger ---------------- */
BEGIN TRY
    UPDATE dbo.Region SET ParentId = @C WHERE RegionId = @A;
    PRINT 'FAIL  Deep loop (A under its grandchild) was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    IF ERROR_MESSAGE() LIKE '%would create a loop%'
        PRINT 'PASS  Deep loop blocked                       (TR_Region_PreventLoop)';
    ELSE BEGIN PRINT 'FAIL  Deep loop - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 4: valid move, C directly under A -> must be ALLOWED --- */
BEGIN TRY
    UPDATE dbo.Region SET ParentId = @A WHERE RegionId = @C;
    SELECT @Parent = ParentId FROM dbo.Region WHERE RegionId = @C;
    IF @Parent = @A
        PRINT 'PASS  Valid move allowed                      (C moved under A)';
    ELSE BEGIN PRINT 'FAIL  Valid move did not take effect'; SET @Failures += 1; END
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    PRINT 'FAIL  Valid move was BLOCKED: ' + ERROR_MESSAGE();
    SET @Failures += 1;
END CATCH

/* ---- CHECK 5: second root -> single-root index ------------------- */
BEGIN TRY
    INSERT INTO dbo.Region (ParentId, Name) VALUES (NULL, N'__TEST_SecondRoot');
    PRINT 'FAIL  Second root was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    IF ERROR_MESSAGE() LIKE '%UX_Region_SingleRoot%'
        PRINT 'PASS  Second root blocked                     (UX_Region_SingleRoot)';
    ELSE BEGIN PRINT 'FAIL  Second root - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 6: loop on Category ----------------------------------- */
DECLARE @CatRoot INT, @CatCreatedRoot BIT = 0, @CatX INT, @CatY INT;
SELECT @CatRoot = CategoryId FROM dbo.Category WHERE ParentId IS NULL;
IF @CatRoot IS NULL
BEGIN
    INSERT INTO dbo.Category (ParentId, Name) VALUES (NULL, N'__TEST_Root');
    SET @CatRoot = SCOPE_IDENTITY(); SET @CatCreatedRoot = 1;
END
INSERT INTO dbo.Category (ParentId, Name) VALUES (@CatRoot, N'__TEST_X'); SET @CatX = SCOPE_IDENTITY();
INSERT INTO dbo.Category (ParentId, Name) VALUES (@CatX,    N'__TEST_Y'); SET @CatY = SCOPE_IDENTITY();

BEGIN TRY
    UPDATE dbo.Category SET ParentId = @CatY WHERE CategoryId = @CatX;
    PRINT 'FAIL  Category loop was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    IF ERROR_MESSAGE() LIKE '%would create a loop%'
        PRINT 'PASS  Category loop blocked                   (TR_Category_PreventLoop)';
    ELSE BEGIN PRINT 'FAIL  Category loop - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 7: loop on Organisation ------------------------------- */
DECLARE @OrgRoot INT, @OrgCreatedRoot BIT = 0, @OrgX INT, @OrgY INT;
SELECT @OrgRoot = OrgId FROM dbo.Organisation WHERE ParentId IS NULL;
IF @OrgRoot IS NULL
BEGIN
    INSERT INTO dbo.Organisation (ParentId, Name) VALUES (NULL, N'__TEST_Root');
    SET @OrgRoot = SCOPE_IDENTITY(); SET @OrgCreatedRoot = 1;
END
INSERT INTO dbo.Organisation (ParentId, Name) VALUES (@OrgRoot, N'__TEST_X'); SET @OrgX = SCOPE_IDENTITY();
INSERT INTO dbo.Organisation (ParentId, Name) VALUES (@OrgX,    N'__TEST_Y'); SET @OrgY = SCOPE_IDENTITY();

BEGIN TRY
    UPDATE dbo.Organisation SET ParentId = @OrgY WHERE OrgId = @OrgX;
    PRINT 'FAIL  Organisation loop was ACCEPTED';
    SET @Failures += 1;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    IF ERROR_MESSAGE() LIKE '%would create a loop%'
        PRINT 'PASS  Organisation loop blocked               (TR_Organisation_PreventLoop)';
    ELSE BEGIN PRINT 'FAIL  Organisation loop - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- Cleanup: delete test nodes, children first ------------------ */
DELETE FROM dbo.Region       WHERE RegionId   IN (@C, @B);
DELETE FROM dbo.Region       WHERE RegionId   = @A;
DELETE FROM dbo.Category     WHERE CategoryId = @CatY;
DELETE FROM dbo.Category     WHERE CategoryId = @CatX;
DELETE FROM dbo.Organisation WHERE OrgId      = @OrgY;
DELETE FROM dbo.Organisation WHERE OrgId      = @OrgX;
IF @CreatedRoot    = 1 DELETE FROM dbo.Region       WHERE RegionId   = @Root;
IF @CatCreatedRoot = 1 DELETE FROM dbo.Category     WHERE CategoryId = @CatRoot;
IF @OrgCreatedRoot = 1 DELETE FROM dbo.Organisation WHERE OrgId      = @OrgRoot;

IF EXISTS (SELECT 1 FROM dbo.Region       WHERE Name LIKE N'[_][_]TEST[_]%')
OR EXISTS (SELECT 1 FROM dbo.Category     WHERE Name LIKE N'[_][_]TEST[_]%')
OR EXISTS (SELECT 1 FROM dbo.Organisation WHERE Name LIKE N'[_][_]TEST[_]%')
BEGIN
    PRINT 'WARN  Some __TEST_ nodes were not cleaned up - check the tree tables';
END

PRINT '-------------------------------------';
IF @Failures = 0
    PRINT 'ALL CHECKS PASSED';
ELSE
    PRINT CAST(@Failures AS VARCHAR(10)) + ' CHECK(S) FAILED';
GO

SET NOEXEC OFF;
GO
