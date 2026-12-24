/* =====================================================================
   tenant-template/access/AccessRule_GetConfig.sql
   OWNER: Core Platform + Search teams
   The tenant's whole rule configuration (ADR-003). Read-only.
   Called when the shared cache has no copy, and by the rule check.

   Result sets: 1 rule words, 2 rules, 3 activity conditions,
                4 tree directions, 5 document types.
   Run only in a Tenant_ database.
   ===================================================================== */
IF DB_NAME() NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database.', 16, 1);
    SET NOEXEC ON;
END
GO

CREATE OR ALTER PROCEDURE dbo.AccessRule_GetConfig
AS
BEGIN
    SET NOCOUNT ON;

    -- 1. Rule words
    SELECT Token, Kind, EsField, DocTypeId, Operator, CompareValue, IsArray FROM dbo.RuleAttribute;

    -- 2. Rules
    SELECT RuleId, DocTypeId, Priority, IsDefault, Expression FROM dbo.AccessRule;

    -- 3. Activity conditions
    SELECT RuleId, ActivityId, ConditionType FROM dbo.AccessRule_Activity;

    -- 4. Tree directions
    SELECT s.DocTypeId, a.Token, s.Direction
    FROM dbo.DocumentTypeSetting s
    JOIN dbo.RuleAttribute       a ON a.RuleAttributeId = s.RuleAttributeId;

    -- 5. Document types
    SELECT DocTypeId FROM dbo.DocumentType;
END
GO

SET NOEXEC OFF;
GO
