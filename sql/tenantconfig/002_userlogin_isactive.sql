/* =====================================================================
   TenantConfig - 002_userlogin_isactive.sql   (migration)
   Changes UserLogin.Status (TINYINT 1/2) to UserLogin.IsActive (BIT).
   Convention: pure on/off flags are IsActive BIT; lifecycles are Status.
   Existing rows: Status 1 (Active) -> IsActive 1, Status 2 -> IsActive 0.
   Safe to re-run: does nothing if Status is already gone.
   ===================================================================== */

USE TenantConfig;
GO

IF COL_LENGTH(N'dbo.UserLogin', N'Status') IS NOT NULL
BEGIN
    -- 1. Add the new column (default 1: active once the login exists;
    --    the tenant's User.IsActive controls activation during creation)
    ALTER TABLE dbo.UserLogin
        ADD IsActive BIT NOT NULL CONSTRAINT DF_UserLogin_IsActive DEFAULT 1;
END
GO

IF COL_LENGTH(N'dbo.UserLogin', N'Status') IS NOT NULL
BEGIN
    -- 2. Copy existing values
    EXEC (N'UPDATE dbo.UserLogin SET IsActive = CASE WHEN Status = 1 THEN 1 ELSE 0 END;');

    -- 3. Remove the old column and its constraints
    ALTER TABLE dbo.UserLogin DROP CONSTRAINT CK_UserLogin_Status;
    ALTER TABLE dbo.UserLogin DROP CONSTRAINT DF_UserLogin_Status;
    ALTER TABLE dbo.UserLogin DROP COLUMN Status;
END
GO
