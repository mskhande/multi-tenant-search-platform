/* =====================================================================
   tenant-template/migrations/001_default_rule_priority.sql
   One-time change for tenants created before 2026-12-24.

   Moves the default rule of every document type from priority 3 to 1000, so
   3, 4, 5 ... are free for normal rules and the default is clearly last.
   Nobody's access changes: the rule engine always tries the default rule
   last, whatever its priority number is.

   Safe to re-run: changes only defaults that still have priority 3.
   Run in every Tenant_ database. New tenants get 1000 from 007.
   ===================================================================== */
IF DB_NAME() NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database.', 16, 1);
    SET NOEXEC ON;
END
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

UPDATE dbo.AccessRule
SET Priority = 1000, ModifiedOn = SYSUTCDATETIME()
WHERE IsDefault = 1 AND Priority = 3;

PRINT DB_NAME() + ': ' + CAST(@@ROWCOUNT AS VARCHAR(10)) + ' default rule(s) moved to priority 1000';
GO

SET NOEXEC OFF;
GO
