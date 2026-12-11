/* =====================================================================
   tenant-template/tests/006_tenant_settings_checks.sql
   Proves the rules in 006_tenant_settings.sql work.
   - Run in a Tenant_ database. Uses RESERVED TEST IDs / names
     (DocTypeId 990-991, prefixes '__T1' / '__T2', '__test' field keys),
     so it works on empty or loaded databases.
   - Everything runs in one transaction and is rolled back.
     (IDENTITY numbers used by test rows are not given back - harmless.)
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
SET XACT_ABORT OFF;   -- a blocked insert must not abort the whole test

DECLARE @Failures INT = 0;

BEGIN TRAN;

/* ---- Setup ------------------------------------------------------- */
INSERT INTO dbo.DocumentType (DocTypeId, DocTypeKey, DocTypeName)
VALUES (990, N'__testDocA', N'__TEST Doc A'),
       (991, N'__testDocB', N'__TEST Doc B');

INSERT INTO dbo.DocumentNumbering (DocTypeId, Prefix, CounterYear) VALUES (990, N'__T1', 2026);

INSERT INTO dbo.SearchFieldBoost (FieldKey, Boost) VALUES (N'__test.fieldA', 10);

PRINT '--- Tenant settings checks ---';

/* ---- CHECK 1: numbering for a document type that does not exist --- */
BEGIN TRY
    INSERT INTO dbo.DocumentNumbering (DocTypeId, Prefix, CounterYear) VALUES (-1, N'__T9', 2026);
    PRINT 'FAIL  Numbering for missing doc type was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_DocumentNumbering_DocumentType%'
        PRINT 'PASS  Numbering for missing doc type blocked (FK_DocumentNumbering_DocumentType)';
    ELSE BEGIN PRINT 'FAIL  Missing doc type - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 2: two document types with the same prefix ------------- */
BEGIN TRY
    INSERT INTO dbo.DocumentNumbering (DocTypeId, Prefix, CounterYear) VALUES (991, N'__T1', 2026);
    PRINT 'FAIL  Duplicate prefix was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_DocumentNumbering_Prefix%'
        PRINT 'PASS  Duplicate prefix blocked               (UQ_DocumentNumbering_Prefix)';
    ELSE BEGIN PRINT 'FAIL  Duplicate prefix - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 3: NextNumber below 1 ---------------------------------- */
BEGIN TRY
    UPDATE dbo.DocumentNumbering SET NextNumber = 0 WHERE DocTypeId = 990;
    PRINT 'FAIL  NextNumber 0 was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_DocumentNumbering_NextNumber%'
        PRINT 'PASS  NextNumber 0 blocked                   (CK_DocumentNumbering_NextNumber)';
    ELSE BEGIN PRINT 'FAIL  NextNumber - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 4: CounterYear out of range ---------------------------- */
BEGIN TRY
    UPDATE dbo.DocumentNumbering SET CounterYear = 26 WHERE DocTypeId = 990;
    PRINT 'FAIL  CounterYear 26 was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_DocumentNumbering_CounterYear%'
        PRINT 'PASS  CounterYear out of range blocked       (CK_DocumentNumbering_CounterYear)';
    ELSE BEGIN PRINT 'FAIL  CounterYear - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 5: new numbering row starts at 1 ----------------------- */
IF (SELECT NextNumber FROM dbo.DocumentNumbering WHERE DocTypeId = 990) = 1
    PRINT 'PASS  New numbering row starts at NextNumber 1';
ELSE BEGIN PRINT 'FAIL  New numbering row did not start at 1'; SET @Failures += 1; END

/* ---- CHECK 6: same search field twice ----------------------------- */
BEGIN TRY
    INSERT INTO dbo.SearchFieldBoost (FieldKey, Boost) VALUES (N'__test.fieldA', 20);
    PRINT 'FAIL  Duplicate field key was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_SearchFieldBoost_FieldKey%'
        PRINT 'PASS  Duplicate field key blocked            (UQ_SearchFieldBoost_FieldKey)';
    ELSE BEGIN PRINT 'FAIL  Duplicate field key - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 7: wildcard field key ---------------------------------- */
BEGIN TRY
    INSERT INTO dbo.SearchFieldBoost (FieldKey, Boost) VALUES (N'__test.*.description', 30);
    PRINT 'FAIL  Wildcard field key was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_SearchFieldBoost_NoWildcard%'
        PRINT 'PASS  Wildcard field key blocked             (CK_SearchFieldBoost_NoWildcard)';
    ELSE BEGIN PRINT 'FAIL  Wildcard - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 8: boost of zero --------------------------------------- */
BEGIN TRY
    INSERT INTO dbo.SearchFieldBoost (FieldKey, Boost) VALUES (N'__test.fieldB', 0);
    PRINT 'FAIL  Boost 0 was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_SearchFieldBoost_Boost%'
        PRINT 'PASS  Boost 0 blocked                        (CK_SearchFieldBoost_Boost)';
    ELSE BEGIN PRINT 'FAIL  Boost - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

ROLLBACK;   -- remove all test rows

PRINT '-------------------------------------';
IF @Failures = 0
    PRINT 'ALL CHECKS PASSED';
ELSE
    PRINT CAST(@Failures AS VARCHAR(10)) + ' CHECK(S) FAILED';
GO

SET NOEXEC OFF;
GO
