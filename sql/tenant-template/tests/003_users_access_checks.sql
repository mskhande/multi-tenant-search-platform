/* =====================================================================
   tenant-template/tests/003_users_access_checks.sql
   Proves the rules in 003_users_access.sql work.
   - Run in a Tenant_ database. Uses RESERVED TEST IDs / names
     (DocTypeId 990, ActivityId 990-992, RuleAttributeId 250-254,
     UserIds 9999999001+, '__TEST' names), so it works on empty or
     loaded databases.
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
DECLARE @U1 BIGINT = 9000019999999001;   -- test GlobalUserId (UserId 9999999001)
DECLARE @R1 INT;
DECLARE @Val NVARCHAR(400);

BEGIN TRAN;

/* ---- Setup ------------------------------------------------------- */
INSERT INTO dbo.DocumentType (DocTypeId, DocTypeKey, DocTypeName) VALUES (990, N'__testDoc', N'__TEST Doc');
INSERT INTO dbo.Activity (ActivityId, ActivityName) VALUES (990, N'__TEST ActA'), (991, N'__TEST ActB'), (992, N'__TEST ActC');

INSERT INTO dbo.RuleAttribute (RuleAttributeId, Token, Kind, EsField, IsCustom)
VALUES (250, N'__TEST_UserRef', 1, N'testUserField', 1),
       (251, N'__TEST_Tree',    2, N'testTreeField', 1);

INSERT INTO dbo.[User] (UserId, GlobalUserId, Email, FirstName, LastName)
VALUES (9999999001, @U1, N'__test1@test.local', N'Test', N'One');

INSERT INTO dbo.AccessRule (DocTypeId, Priority, Expression) VALUES (990, 1, N'Creator');
SET @R1 = SCOPE_IDENTITY();
INSERT INTO dbo.AccessRule_Activity (RuleId, ActivityId, ConditionType)
VALUES (@R1, 990, 1),    -- AnyOf: ActA
       (@R1, 991, 2);    -- NoneOf: ActB

PRINT '--- Users & access checks ---';

/* ---- CHECK 0: new user starts inactive ---------------------------- */
IF (SELECT IsActive FROM dbo.[User] WHERE GlobalUserId = @U1) = 0
    PRINT 'PASS  New user starts inactive (IsActive = 0)';
ELSE BEGIN PRINT 'FAIL  New user did not start inactive'; SET @Failures += 1; END

/* ---- CHECK 1: GlobalUserId does not match UserId ------------------ */
BEGIN TRY
    INSERT INTO dbo.[User] (UserId, GlobalUserId, Email, FirstName, LastName)
    VALUES (9999999002, 9000019999999009, N'__test2@test.local', N'Test', N'Two');
    PRINT 'FAIL  Mismatched GlobalUserId was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_User_GlobalUserIdMatch%'
        PRINT 'PASS  Mismatched GlobalUserId blocked        (CK_User_GlobalUserIdMatch)';
    ELSE BEGIN PRINT 'FAIL  Mismatch - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 2: duplicate email (different case) -------------------- */
BEGIN TRY
    INSERT INTO dbo.[User] (UserId, GlobalUserId, Email, FirstName, LastName)
    VALUES (9999999003, 9000019999999003, N'__TEST1@test.local', N'Test', N'Three');
    PRINT 'FAIL  Duplicate email was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_User_Email%'
        PRINT 'PASS  Duplicate email blocked                (UQ_User_Email)';
    ELSE BEGIN PRINT 'FAIL  Duplicate email - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 3: own manager ----------------------------------------- */
BEGIN TRY
    UPDATE dbo.[User] SET ManagerGlobalUserId = @U1 WHERE GlobalUserId = @U1;
    PRINT 'FAIL  Own manager was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_User_NotOwnManager%'
        PRINT 'PASS  Own manager blocked                    (CK_User_NotOwnManager)';
    ELSE BEGIN PRINT 'FAIL  Own manager - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 4: UserId out of range (0) ----------------------------- */
BEGIN TRY
    INSERT INTO dbo.[User] (UserId, GlobalUserId, Email, FirstName, LastName)
    VALUES (0, 9000010000000000, N'__test4@test.local', N'Test', N'Four');
    PRINT 'FAIL  UserId 0 was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_User_UserIdRange%'
        PRINT 'PASS  UserId out of range blocked            (CK_User_UserIdRange)';
    ELSE BEGIN PRINT 'FAIL  UserId range - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 5: same activity assigned twice ------------------------ */
INSERT INTO dbo.UserActivity (GlobalUserId, ActivityId) VALUES (@U1, 990);
BEGIN TRY
    INSERT INTO dbo.UserActivity (GlobalUserId, ActivityId) VALUES (@U1, 990);
    PRINT 'FAIL  Duplicate activity was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%PK_UserActivity%'
        PRINT 'PASS  Duplicate activity blocked             (PK_UserActivity)';
    ELSE BEGIN PRINT 'FAIL  Duplicate activity - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 6: grant on a category that does not exist ------------- */
BEGIN TRY
    INSERT INTO dbo.User_Category (GlobalUserId, CategoryId) VALUES (@U1, -1);
    PRINT 'FAIL  Grant on missing category was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_User_Category_Category%'
        PRINT 'PASS  Grant on missing category blocked      (FK_User_Category_Category)';
    ELSE BEGIN PRINT 'FAIL  Missing category - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 7: two rules with the same priority -------------------- */
BEGIN TRY
    INSERT INTO dbo.AccessRule (DocTypeId, Priority, Expression) VALUES (990, 1, N'Creator');
    PRINT 'FAIL  Duplicate priority was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_AccessRule_Priority%'
        PRINT 'PASS  Duplicate priority blocked             (UQ_AccessRule_Priority)';
    ELSE BEGIN PRINT 'FAIL  Duplicate priority - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 8: second default rule for the same doc type ----------- */
INSERT INTO dbo.AccessRule (DocTypeId, Priority, IsDefault, Expression) VALUES (990, 8, 1, N'Creator');
BEGIN TRY
    INSERT INTO dbo.AccessRule (DocTypeId, Priority, IsDefault, Expression) VALUES (990, 9, 1, N'Creator');
    PRINT 'FAIL  Second default rule was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UX_AccessRule_OneDefault%'
        PRINT 'PASS  Second default rule blocked            (UX_AccessRule_OneDefault)';
    ELSE BEGIN PRINT 'FAIL  Second default - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 9: FixedValue without operator ------------------------- */
BEGIN TRY
    INSERT INTO dbo.RuleAttribute (RuleAttributeId, Token, Kind, EsField, Operator, CompareValue, IsArray, IsCustom)
    VALUES (252, N'__TEST_FV', 3, N'x', NULL, N'1', 0, 1);
    PRINT 'FAIL  FixedValue without operator was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_RuleAttribute_FixedValueFields%'
        PRINT 'PASS  FixedValue without operator blocked    (CK_RuleAttribute_FixedValueFields)';
    ELSE BEGIN PRINT 'FAIL  FixedValue fields - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 10: array with > operator ------------------------------ */
BEGIN TRY
    INSERT INTO dbo.RuleAttribute (RuleAttributeId, Token, Kind, EsField, Operator, CompareValue, IsArray, IsCustom)
    VALUES (253, N'__TEST_Arr', 3, N'x', N'>', N'[1, 2]', 1, 1);
    PRINT 'FAIL  Array with > was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_RuleAttribute_Array%'
        PRINT 'PASS  Array with > blocked                   (CK_RuleAttribute_Array)';
    ELSE BEGIN PRINT 'FAIL  Array operator - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 11: array that is not valid JSON ----------------------- */
BEGIN TRY
    INSERT INTO dbo.RuleAttribute (RuleAttributeId, Token, Kind, EsField, Operator, CompareValue, IsArray, IsCustom)
    VALUES (254, N'__TEST_Arr2', 3, N'x', N'==', N'1, 2', 1, 1);
    PRINT 'FAIL  Non-JSON array was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_RuleAttribute_Array%'
        PRINT 'PASS  Non-JSON array blocked                 (CK_RuleAttribute_Array)';
    ELSE BEGIN PRINT 'FAIL  Array JSON - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 12: direction on a UserRef attribute ------------------- */
BEGIN TRY
    INSERT INTO dbo.DocumentTypeSetting (DocTypeId, RuleAttributeId, Direction) VALUES (990, 250, 1);
    PRINT 'FAIL  Direction on UserRef was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_DocumentTypeSetting_TreeAttribute%'
        PRINT 'PASS  Direction on UserRef blocked           (FK_DocumentTypeSetting_TreeAttribute)';
    ELSE BEGIN PRINT 'FAIL  Direction on UserRef - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 13: direction on a Tree attribute must be ALLOWED ------ */
BEGIN TRY
    INSERT INTO dbo.DocumentTypeSetting (DocTypeId, RuleAttributeId, Direction) VALUES (990, 251, 1);
    PRINT 'PASS  Direction on Tree allowed';
END TRY
BEGIN CATCH
    PRINT 'FAIL  Direction on Tree was BLOCKED: ' + ERROR_MESSAGE(); SET @Failures += 1;
END CATCH

/* ---- CHECK 14: deleting an activity used by a rule ---------------- */
BEGIN TRY
    DELETE FROM dbo.Activity WHERE ActivityId = 991;   -- used only as a NoneOf condition
    PRINT 'FAIL  Activity used by a rule was DELETED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_AccessRule_Activity_Activity%'
        PRINT 'PASS  Delete of activity in use blocked      (FK_AccessRule_Activity_Activity)';
    ELSE BEGIN PRINT 'FAIL  Activity delete - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 15: no default rule has activity conditions (data) ----- */
IF NOT EXISTS (SELECT 1 FROM dbo.AccessRule r
               JOIN dbo.AccessRule_Activity ra ON ra.RuleId = r.RuleId
               WHERE r.IsDefault = 1)
    PRINT 'PASS  No default rule has activity conditions';
ELSE BEGIN PRINT 'FAIL  A default rule has activity conditions'; SET @Failures += 1; END

/* ---- CHECK 16: readable view shows the lists ---------------------- */
SELECT @Val = ISNULL(AnyOf, N'') + N' | ' + ISNULL(NoneOf, N'')
FROM dbo.vw_AccessRule WHERE RuleId = @R1;
IF @Val = N'__TEST ActA | __TEST ActB'
    PRINT 'PASS  vw_AccessRule shows AnyOf / NoneOf';
ELSE BEGIN PRINT 'FAIL  vw_AccessRule shows: ' + ISNULL(@Val, N'(nothing)'); SET @Failures += 1; END

/* ---- CHECK 17: unknown ConditionType (3) -------------------------- */
BEGIN TRY
    INSERT INTO dbo.AccessRule_Activity (RuleId, ActivityId, ConditionType) VALUES (@R1, 992, 3);
    PRINT 'FAIL  ConditionType 3 was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_AccessRule_Activity_ConditionType%'
        PRINT 'PASS  Unknown ConditionType blocked          (CK_AccessRule_Activity_ConditionType)';
    ELSE BEGIN PRINT 'FAIL  ConditionType - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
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
