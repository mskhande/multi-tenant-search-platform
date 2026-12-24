/* =====================================================================
   tenant-template/007_reference_data.sql
   Reference data + seeded defaults for every tenant (Dec 12 design).
   Run in a Tenant_ database AFTER 001-006 (select it in VS Code first).

   Two kinds of rows:
   - Pure reference (same in every tenant, never changed by a tenant):
     DocumentType, Status, DocumentType_Status, StakeholderType,
     Activity, RuleAttribute (built-ins)
   - Seeded defaults (every tenant starts with these, may change its own
     copy later): UoM, tree roots, DocumentTypeSetting, AccessRule +
     conditions, DocumentNumbering, SearchFieldBoost, DocumentSubType

   Safe to re-run: every insert is "insert if missing". Existing rows are
   NEVER updated, so a tenant's own changes are kept.
   All inserts run in one transaction: all or nothing.

   ID ranges reserved for the template (tenant-added rows use higher IDs):
     UoMId 1-100, RuleAttributeId 1-100, SubTypeId 1-100 (per type).
   Fixed IDs: ActivityId = DocTypeId x 1000 + level (1 Full, 2 Semi,
   3 Admin, 4 Restricted); tree roots: 1 = technical root, 2 = business
   root. AccessRule, SearchFieldBoost: plain IDENTITY.
   The ZZ-Test branch is NOT created here (test tenants only: generator).
   ===================================================================== */

/* ---- Safety guard: refuse to run outside a Tenant_ database -------- */
DECLARE @CurrentDb SYSNAME = DB_NAME();
IF @CurrentDb NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database, not in %s.', 16, 1, @CurrentDb);
    SET NOEXEC ON;   -- skip everything below
END
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;   -- any error rolls back everything

DECLARE @ActivityMultiplier INT = 1000;   -- ActivityId = DocTypeId x 1000 + level

BEGIN TRAN;

/* ---- 1. DocumentType (5) ------------------------------------------ */
INSERT INTO dbo.DocumentType (DocTypeId, DocTypeKey, DocTypeName)
SELECT v.DocTypeId, v.DocTypeKey, v.DocTypeName
FROM (VALUES (1, N'requisition',   N'Requisition'),
             (2, N'purchaseOrder', N'Purchase Order'),
             (3, N'goodsReceipt',  N'Goods Receipt'),
             (4, N'invoice',       N'Invoice'),
             (5, N'contract',      N'Contract')) v (DocTypeId, DocTypeKey, DocTypeName)
WHERE NOT EXISTS (SELECT 1 FROM dbo.DocumentType d WHERE d.DocTypeId = v.DocTypeId);

/* ---- 2. Status (11, one global list) ------------------------------ */
INSERT INTO dbo.Status (StatusId, Name)
SELECT v.StatusId, v.Name
FROM (VALUES ( 1, N'Draft'),
             ( 2, N'Submitted'),
             ( 3, N'Approved'),
             ( 4, N'Rejected'),
             ( 5, N'Sent to Supplier'),
             ( 6, N'Partially Received'),
             ( 7, N'Received'),
             ( 8, N'Closed'),
             ( 9, N'Cancelled'),
             (10, N'Active'),
             (11, N'Expired')) v (StatusId, Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Status s WHERE s.StatusId = v.StatusId);

/* ---- 3. DocumentType_Status (31: which type allows which status) -- */
INSERT INTO dbo.DocumentType_Status (DocTypeId, StatusId)
SELECT v.DocTypeId, v.StatusId
FROM (VALUES (1, 1), (1, 2), (1, 3), (1, 4), (1, 8), (1, 9),                                -- REQ
             (2, 1), (2, 2), (2, 3), (2, 4), (2, 5), (2, 6), (2, 7), (2, 8), (2, 9),        -- PO
             (3, 1), (3, 7), (3, 9),                                                        -- GR
             (4, 1), (4, 2), (4, 3), (4, 4), (4, 7), (4, 9),                                -- INV
             (5, 1), (5, 2), (5, 3), (5, 4), (5, 9), (5, 10), (5, 11)                       -- CON
     ) v (DocTypeId, StatusId)
WHERE NOT EXISTS (SELECT 1 FROM dbo.DocumentType_Status x
                  WHERE x.DocTypeId = v.DocTypeId AND x.StatusId = v.StatusId);

/* ---- 4. StakeholderType (8) --------------------------------------- */
INSERT INTO dbo.StakeholderType (StakeholderTypeId, Name)
SELECT v.Id, v.Name
FROM (VALUES (1, N'Requester'),
             (2, N'Approver'),
             (3, N'Buyer'),
             (4, N'Receiver'),
             (5, N'AP Clerk'),
             (6, N'Contract Owner'),
             (7, N'Observer'),
             (8, N'On Behalf Of')) v (Id, Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.StakeholderType s WHERE s.StakeholderTypeId = v.Id);

/* ---- 5. Activity (20 = 5 types x 4 levels) ------------------------ */
INSERT INTO dbo.Activity (ActivityId, ActivityName)
SELECT t.DocTypeId * @ActivityMultiplier + l.Lvl, t.ShortName + N' ' + l.LevelName
FROM (VALUES (1, N'REQ'), (2, N'PO'), (3, N'GR'), (4, N'INV'), (5, N'CON')) t (DocTypeId, ShortName)
CROSS JOIN (VALUES (1, N'Full'), (2, N'Semi'), (3, N'Admin'), (4, N'Restricted')) l (Lvl, LevelName)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Activity a
                  WHERE a.ActivityId = t.DocTypeId * @ActivityMultiplier + l.Lvl);

/* ---- 6. UoM (10 defaults, IDs 1-100 reserved for the template) ---- */
INSERT INTO dbo.UoM (UoMId, Code, Name)
SELECT v.UoMId, v.Code, v.Name
FROM (VALUES ( 1, N'EA',  N'Each'),
             ( 2, N'BOX', N'Box'),
             ( 3, N'PK',  N'Pack'),
             ( 4, N'SET', N'Set'),
             ( 5, N'KG',  N'Kilogram'),
             ( 6, N'L',   N'Litre'),
             ( 7, N'M',   N'Metre'),
             ( 8, N'HR',  N'Hour'),
             ( 9, N'MON', N'Month'),
             (10, N'LIC', N'Licence')) v (UoMId, Code, Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.UoM u WHERE u.UoMId = v.UoMId);

/* ---- 7. Tree roots: 1 = technical root, 2 = business root --------- */
SET IDENTITY_INSERT dbo.Category ON;
INSERT INTO dbo.Category (CategoryId, ParentId, Name)
SELECT 1, NULL, N'Root' WHERE NOT EXISTS (SELECT 1 FROM dbo.Category WHERE CategoryId = 1);
INSERT INTO dbo.Category (CategoryId, ParentId, Name)
SELECT 2, 1, N'All Categories' WHERE NOT EXISTS (SELECT 1 FROM dbo.Category WHERE CategoryId = 2);
SET IDENTITY_INSERT dbo.Category OFF;

SET IDENTITY_INSERT dbo.Organisation ON;
INSERT INTO dbo.Organisation (OrgId, ParentId, Name)
SELECT 1, NULL, N'Root' WHERE NOT EXISTS (SELECT 1 FROM dbo.Organisation WHERE OrgId = 1);
INSERT INTO dbo.Organisation (OrgId, ParentId, Name)
SELECT 2, 1, N'All Organisations' WHERE NOT EXISTS (SELECT 1 FROM dbo.Organisation WHERE OrgId = 2);
SET IDENTITY_INSERT dbo.Organisation OFF;

SET IDENTITY_INSERT dbo.Region ON;
INSERT INTO dbo.Region (RegionId, ParentId, Name)
SELECT 1, NULL, N'Root' WHERE NOT EXISTS (SELECT 1 FROM dbo.Region WHERE RegionId = 1);
INSERT INTO dbo.Region (RegionId, ParentId, Name)
SELECT 2, 1, N'Global' WHERE NOT EXISTS (SELECT 1 FROM dbo.Region WHERE RegionId = 2);
SET IDENTITY_INSERT dbo.Region OFF;

/* ---- 8. RuleAttribute (5 built-in tokens, IDs 1-100 reserved) ----- */
INSERT INTO dbo.RuleAttribute (RuleAttributeId, Token, Kind, EsField, IsCustom)
SELECT v.Id, v.Token, v.Kind, v.EsField, 0
FROM (VALUES (1, N'Creator',      1, N'document.creatorId'),
             (2, N'Stakeholder',  1, N'document.stakeholders.id'),
             (3, N'Category',     2, N'document.category'),
             (4, N'Organisation', 2, N'document.organisation'),
             (5, N'Region',       2, N'document.region')) v (Id, Token, Kind, EsField)
WHERE NOT EXISTS (SELECT 1 FROM dbo.RuleAttribute r WHERE r.RuleAttributeId = v.Id);

/* ---- 9. DocumentTypeSetting (15 explicit rows: 12 Down, 3 Both) --- */
/*      Contract (5) is Both on all three trees; everything else Down. */
INSERT INTO dbo.DocumentTypeSetting (DocTypeId, RuleAttributeId, Direction)
SELECT t.DocTypeId, a.RuleAttributeId, CASE WHEN t.DocTypeId = 5 THEN 1 ELSE 0 END
FROM (VALUES (1), (2), (3), (4), (5)) t (DocTypeId)
CROSS JOIN (VALUES (3), (4), (5)) a (RuleAttributeId)
WHERE NOT EXISTS (SELECT 1 FROM dbo.DocumentTypeSetting s
                  WHERE s.DocTypeId = t.DocTypeId AND s.RuleAttributeId = a.RuleAttributeId);

/* ---- 10. AccessRule (15 = 3 per type) ----------------------------- */
/*  Priority 1: Full or Admin, and NOT Restricted -> broad rule; the   */
/*              trees it checks differ per type:                       */
/*                REQ, GR, INV: Organisation                           */
/*                PO:           Category & Organisation                */
/*                Contract:     Category & Organisation & Region       */
/*  Priority 2: Semi                              -> own + stakeholder */
/*  Priority 1000: default (no conditions)        -> own documents     */
INSERT INTO dbo.AccessRule (DocTypeId, Priority, IsDefault, Expression)
SELECT r.DocTypeId, r.Priority, r.IsDefault, r.Expression
FROM (VALUES (1, 1, 0, N'Creator | Stakeholder | Organisation'),                                -- REQ
             (2, 1, 0, N'Creator | Stakeholder | (Category & Organisation)'),                   -- PO
             (3, 1, 0, N'Creator | Stakeholder | Organisation'),                                -- GR
             (4, 1, 0, N'Creator | Stakeholder | Organisation'),                                -- INV
             (5, 1, 0, N'Creator | Stakeholder | (Category & Organisation & Region)'),          -- CON
             (1, 2, 0, N'Creator | Stakeholder'), (2, 2, 0, N'Creator | Stakeholder'),
             (3, 2, 0, N'Creator | Stakeholder'), (4, 2, 0, N'Creator | Stakeholder'),
             (5, 2, 0, N'Creator | Stakeholder'),
             (1, 1000, 1, N'Creator'), (2, 1000, 1, N'Creator'), (3, 1000, 1, N'Creator'),   -- far away: 3, 4, 5 ... stay free
             (4, 1000, 1, N'Creator'), (5, 1000, 1, N'Creator')
     ) r (DocTypeId, Priority, IsDefault, Expression)
WHERE NOT EXISTS (SELECT 1 FROM dbo.AccessRule a
                  WHERE a.DocTypeId = r.DocTypeId AND a.Priority = r.Priority)
  AND (r.IsDefault = 0
       OR NOT EXISTS (SELECT 1 FROM dbo.AccessRule a
                      WHERE a.DocTypeId = r.DocTypeId AND a.IsDefault = 1));

/* ---- 11. AccessRule_Activity (20 conditions) ---------------------- */
/*  ConditionType 1 = AnyOf, 2 = NoneOf. Only rules that have no       */
/*  conditions yet get the template ones (a tenant's edits are kept).  */
INSERT INTO dbo.AccessRule_Activity (RuleId, ActivityId, ConditionType)
SELECT a.RuleId, a.DocTypeId * @ActivityMultiplier + c.Lvl, c.ConditionType
FROM dbo.AccessRule a
JOIN (VALUES (1, 1, 1),    -- priority 1: Full       AnyOf
             (1, 3, 1),    -- priority 1: Admin      AnyOf
             (1, 4, 2),    -- priority 1: Restricted NoneOf
             (2, 2, 1)     -- priority 2: Semi       AnyOf
     ) c (Priority, Lvl, ConditionType) ON c.Priority = a.Priority
WHERE a.DocTypeId BETWEEN 1 AND 5
  AND a.IsDefault = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.AccessRule_Activity x WHERE x.RuleId = a.RuleId);

/* ---- 12. DocumentNumbering (5 defaults, counter starts this year) - */
INSERT INTO dbo.DocumentNumbering (DocTypeId, Prefix, CounterYear)
SELECT v.DocTypeId, v.Prefix, YEAR(SYSUTCDATETIME())
FROM (VALUES (1, N'REQ'), (2, N'PO'), (3, N'GR'), (4, N'INV'), (5, N'CON')) v (DocTypeId, Prefix)
WHERE NOT EXISTS (SELECT 1 FROM dbo.DocumentNumbering n WHERE n.DocTypeId = v.DocTypeId);

/* ---- 13. SearchFieldBoost (13 defaults, ADR-004) ------------------ */
INSERT INTO dbo.SearchFieldBoost (FieldKey, Boost)
SELECT v.FieldKey, v.Boost
FROM (VALUES (N'document.documentCode',            50),
             (N'document.documentName',            50),
             (N'invoice.supplierInvoiceNumber',    50),
             (N'goodsReceipt.deliveryNoteNumber',  40),
             (N'requisition.justification',        30),
             (N'requisition.lines.description',    30),
             (N'purchaseOrder.lines.description',  30),
             (N'goodsReceipt.lines.description',   30),
             (N'invoice.lines.description',        30),
             (N'document.creatorName',             25),
             (N'document.supplier.name',           25),
             (N'document.modifiedByName',          10),
             (N'allText',                           1)) v (FieldKey, Boost)
WHERE NOT EXISTS (SELECT 1 FROM dbo.SearchFieldBoost b WHERE b.FieldKey = v.FieldKey);

/* ---- 14. DocumentSubType (9 defaults, SubTypeId 1-100 reserved) -- */
/*  Header "types" per document type. Invoice Non-PO = invoices with   */
/*  no order (lines have no OrderLineId).                              */
INSERT INTO dbo.DocumentSubType (DocTypeId, SubTypeId, Name)
SELECT v.DocTypeId, v.SubTypeId, v.Name
FROM (VALUES (1, 1, N'Goods'),
             (1, 2, N'Services'),
             (2, 1, N'Standard'),
             (2, 2, N'Blanket'),
             (3, 1, N'Standard'),
             (4, 1, N'PO-based'),
             (4, 2, N'Non-PO'),
             (5, 1, N'Supply Agreement'),
             (5, 2, N'Service Agreement')) v (DocTypeId, SubTypeId, Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.DocumentSubType s
                  WHERE s.DocTypeId = v.DocTypeId AND s.SubTypeId = v.SubTypeId);

COMMIT;

PRINT 'Reference data loaded (missing rows inserted, existing rows kept).';
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
