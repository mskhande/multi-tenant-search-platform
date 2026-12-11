/* =====================================================================
   tenants/globex/000_create_database.sql
   Creates the Tenant_Globex database (ADR-001: one database per tenant).
   Safe to re-run: creates the database only if it does not exist.

   After this, select Tenant_Globex in VS Code and run the
   tenant-template scripts 001-007 in order (then the tests).
   ===================================================================== */

USE master;
GO

IF DB_ID(N'Tenant_Globex') IS NULL
    CREATE DATABASE Tenant_Globex;
GO

/* Local dev: SIMPLE recovery keeps the log small (no log backups here).
   CDC works with SIMPLE recovery. */
ALTER DATABASE Tenant_Globex SET RECOVERY SIMPLE;
GO

/* Snapshot reads: the indexer reads a document (header, lines, mappings,
   RowVersion) as one consistent snapshot (ADR-002), and readers do not
   block writers. */
ALTER DATABASE Tenant_Globex SET ALLOW_SNAPSHOT_ISOLATION ON;
GO
ALTER DATABASE Tenant_Globex SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
GO
