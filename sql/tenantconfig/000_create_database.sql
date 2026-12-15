/* =====================================================================
   TenantConfig - 000_create_database.sql
   Creates the shared configuration database (ADR-001 Tenancy model).
   Run this first, then 001-003 in order.
   Safe to re-run: creates the database only if it does not exist.
   ===================================================================== */

USE master;
GO

IF DB_ID(N'TenantConfig') IS NULL
    CREATE DATABASE TenantConfig;
GO
