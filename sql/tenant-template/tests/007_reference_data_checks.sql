/* =====================================================================
   tenant-template/tests/007_reference_data_checks.sql
   Proves 007_reference_data.sql loaded what the design says.
   - Read-only: changes nothing. Run in a Tenant_ database after 007.
   - Counts only the template rows (template IDs / keys), so it still
     passes after a tenant adds its own rows or the generator loads data.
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

DECLARE @Failures INT = 0;
DECLARE @N INT;

PRINT '--- Reference data checks ---';

/* ---- CHECK 1: 5 document types with the fixed keys ---------------- */
SELECT @N = COUNT(*) FROM dbo.DocumentType
WHERE (DocTypeId = 1 AND DocTypeKey = N'requisition')
   OR (DocTypeId = 2 AND DocTypeKey = N'purchaseOrder')
   OR (DocTypeId = 3 AND DocTypeKey = N'goodsReceipt')
   OR (DocTypeId = 4 AND DocTypeKey = N'invoice')
   OR (DocTypeId = 5 AND DocTypeKey = N'contract');
IF @N = 5 PRINT 'PASS  DocumentType: 5 types with fixed IDs and keys';
ELSE BEGIN PRINT 'FAIL  DocumentType: expected 5, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 2: 11 statuses ----------------------------------------- */
SELECT @N = COUNT(*) FROM dbo.Status WHERE StatusId BETWEEN 1 AND 11;
IF @N = 11 PRINT 'PASS  Status: 11 statuses';
ELSE BEGIN PRINT 'FAIL  Status: expected 11, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 3: status names needed by docs/test-data.md ------------ */
SELECT @N = COUNT(*) FROM dbo.Status
WHERE (StatusId = 5 AND Name = N'Sent to Supplier')
   OR (StatusId = 7 AND Name = N'Received')
   OR (StatusId = 10 AND Name = N'Active');
IF @N = 3 PRINT 'PASS  Status names used by planted data exist (Sent to Supplier, Received, Active)';
ELSE BEGIN PRINT 'FAIL  Planted-data status names: expected 3, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 4: allowed statuses per type (6 / 9 / 3 / 6 / 7 = 31) -- */
SELECT @N = COUNT(*) FROM dbo.DocumentType_Status WHERE DocTypeId BETWEEN 1 AND 5;
IF @N = 31
   AND (SELECT COUNT(*) FROM dbo.DocumentType_Status WHERE DocTypeId = 1) = 6
   AND (SELECT COUNT(*) FROM dbo.DocumentType_Status WHERE DocTypeId = 2) = 9
   AND (SELECT COUNT(*) FROM dbo.DocumentType_Status WHERE DocTypeId = 3) = 3
   AND (SELECT COUNT(*) FROM dbo.DocumentType_Status WHERE DocTypeId = 4) = 6
   AND (SELECT COUNT(*) FROM dbo.DocumentType_Status WHERE DocTypeId = 5) = 7
    PRINT 'PASS  DocumentType_Status: 31 rows (REQ 6, PO 9, GR 3, INV 6, CON 7)';
ELSE BEGIN PRINT 'FAIL  DocumentType_Status: found ' + CAST(@N AS VARCHAR(10)) + ' rows (or wrong split per type)'; SET @Failures += 1; END

/* ---- CHECK 5: planted statuses allowed for their types ------------ */
IF EXISTS (SELECT 1 FROM dbo.DocumentType_Status WHERE DocTypeId = 2 AND StatusId = 5)    -- PO  Sent to Supplier
   AND EXISTS (SELECT 1 FROM dbo.DocumentType_Status WHERE DocTypeId = 4 AND StatusId = 7) -- INV Received
   AND EXISTS (SELECT 1 FROM dbo.DocumentType_Status WHERE DocTypeId = 5 AND StatusId = 10) -- CON Active
    PRINT 'PASS  PO / Invoice / Contract allow their planted statuses';
ELSE BEGIN PRINT 'FAIL  A planted status is not allowed for its type'; SET @Failures += 1; END

/* ---- CHECK 6: 8 stakeholder types --------------------------------- */
SELECT @N = COUNT(*) FROM dbo.StakeholderType WHERE StakeholderTypeId BETWEEN 1 AND 8;
IF @N = 8 PRINT 'PASS  StakeholderType: 8 types';
ELSE BEGIN PRINT 'FAIL  StakeholderType: expected 8, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 7: 20 activities with IDs DocTypeId x 1000 + 1..4 ------ */
SELECT @N = COUNT(*) FROM dbo.Activity
WHERE ActivityId / 1000 BETWEEN 1 AND 5 AND ActivityId % 1000 BETWEEN 1 AND 4;
IF @N = 20 AND EXISTS (SELECT 1 FROM dbo.Activity WHERE ActivityId = 2004 AND ActivityName = N'PO Restricted')
    PRINT 'PASS  Activity: 20 activities (e.g. 2004 = PO Restricted)';
ELSE BEGIN PRINT 'FAIL  Activity: expected 20 with the x1000 pattern, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 8: 10 UoM defaults ------------------------------------- */
SELECT @N = COUNT(*) FROM dbo.UoM WHERE UoMId BETWEEN 1 AND 10;
IF @N = 10 PRINT 'PASS  UoM: 10 defaults';
ELSE BEGIN PRINT 'FAIL  UoM: expected 10, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 9: tree roots (1 = technical root, 2 = business root) -- */
IF EXISTS (SELECT 1 FROM dbo.Category     WHERE CategoryId = 1 AND ParentId IS NULL AND Name = N'Root')
   AND EXISTS (SELECT 1 FROM dbo.Category     WHERE CategoryId = 2 AND ParentId = 1 AND Name = N'All Categories')
   AND EXISTS (SELECT 1 FROM dbo.Organisation WHERE OrgId = 1      AND ParentId IS NULL AND Name = N'Root')
   AND EXISTS (SELECT 1 FROM dbo.Organisation WHERE OrgId = 2      AND ParentId = 1 AND Name = N'All Organisations')
   AND EXISTS (SELECT 1 FROM dbo.Region       WHERE RegionId = 1   AND ParentId IS NULL AND Name = N'Root')
   AND EXISTS (SELECT 1 FROM dbo.Region       WHERE RegionId = 2   AND ParentId = 1 AND Name = N'Global')
    PRINT 'PASS  Tree roots: Root (1) + business root (2) in all 3 trees';
ELSE BEGIN PRINT 'FAIL  Tree roots missing or wrong'; SET @Failures += 1; END

/* ---- CHECK 10: 5 built-in rule attributes ------------------------- */
SELECT @N = COUNT(*) FROM dbo.RuleAttribute
WHERE (RuleAttributeId = 1 AND Token = N'Creator'      AND Kind = 1)
   OR (RuleAttributeId = 2 AND Token = N'Stakeholder'  AND Kind = 1)
   OR (RuleAttributeId = 3 AND Token = N'Category'     AND Kind = 2)
   OR (RuleAttributeId = 4 AND Token = N'Organisation' AND Kind = 2)
   OR (RuleAttributeId = 5 AND Token = N'Region'       AND Kind = 2);
IF @N = 5 PRINT 'PASS  RuleAttribute: 5 built-in tokens';
ELSE BEGIN PRINT 'FAIL  RuleAttribute: expected 5, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 11: directions (15 rows; only Contract is Both) -------- */
SELECT @N = COUNT(*) FROM dbo.DocumentTypeSetting WHERE DocTypeId BETWEEN 1 AND 5 AND RuleAttributeId BETWEEN 3 AND 5;
IF @N = 15
   AND (SELECT COUNT(*) FROM dbo.DocumentTypeSetting WHERE Direction = 1 AND DocTypeId = 5 AND RuleAttributeId BETWEEN 3 AND 5) = 3
   AND NOT EXISTS (SELECT 1 FROM dbo.DocumentTypeSetting WHERE Direction = 1 AND DocTypeId BETWEEN 1 AND 4)
    PRINT 'PASS  DocumentTypeSetting: 15 rows, Contract Both on all 3 trees, rest Down';
ELSE BEGIN PRINT 'FAIL  DocumentTypeSetting: found ' + CAST(@N AS VARCHAR(10)) + ' rows (or wrong directions)'; SET @Failures += 1; END

/* ---- CHECK 12: 15 rules, one default (Creator) per type ----------- */
SELECT @N = COUNT(*) FROM dbo.AccessRule WHERE DocTypeId BETWEEN 1 AND 5;
IF @N = 15
   AND (SELECT COUNT(*) FROM dbo.AccessRule
        WHERE DocTypeId BETWEEN 1 AND 5 AND IsDefault = 1 AND Priority = 1000 AND Expression = N'Creator') = 5
    PRINT 'PASS  AccessRule: 15 rules, default "Creator" at priority 1000 for each type';
ELSE BEGIN PRINT 'FAIL  AccessRule: found ' + CAST(@N AS VARCHAR(10)) + ' rules (or defaults wrong)'; SET @Failures += 1; END

/* ---- CHECK 13: priority-1 trees per type (docs/test-data.md §4) -- */
SELECT @N = COUNT(*) FROM dbo.AccessRule
WHERE Priority = 1
  AND (   (DocTypeId IN (1, 3, 4) AND Expression = N'Creator | Stakeholder | Organisation')
       OR (DocTypeId = 2 AND Expression = N'Creator | Stakeholder | (Category & Organisation)')
       OR (DocTypeId = 5 AND Expression = N'Creator | Stakeholder | (Category & Organisation & Region)'));
IF @N = 5 PRINT 'PASS  Priority-1 rules: REQ/GR/INV Organisation, PO Category & Organisation, Contract all 3';
ELSE BEGIN PRINT 'FAIL  Priority-1 expressions: expected 5 matching, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 14: 20 conditions (15 AnyOf, 5 NoneOf = Restricted) ---- */
SELECT @N = COUNT(*) FROM dbo.AccessRule_Activity ra
JOIN dbo.AccessRule r ON r.RuleId = ra.RuleId
WHERE r.DocTypeId BETWEEN 1 AND 5;
IF @N = 20
   AND (SELECT COUNT(*) FROM dbo.AccessRule_Activity ra
        JOIN dbo.AccessRule r ON r.RuleId = ra.RuleId
        WHERE r.DocTypeId BETWEEN 1 AND 5 AND ra.ConditionType = 2
          AND r.Priority = 1 AND ra.ActivityId = r.DocTypeId * 1000 + 4) = 5
    PRINT 'PASS  AccessRule_Activity: 20 conditions, Restricted is NoneOf on every priority-1 rule';
ELSE BEGIN PRINT 'FAIL  AccessRule_Activity: found ' + CAST(@N AS VARCHAR(10)) + ' conditions (or NoneOf wrong)'; SET @Failures += 1; END

/* ---- CHECK 15: no condition points to another type's activity ----- */
IF NOT EXISTS (SELECT 1 FROM dbo.AccessRule_Activity ra
               JOIN dbo.AccessRule r ON r.RuleId = ra.RuleId
               WHERE r.DocTypeId BETWEEN 1 AND 5 AND ra.ActivityId / 1000 <> r.DocTypeId)
    PRINT 'PASS  Every condition uses an activity of its own document type';
ELSE BEGIN PRINT 'FAIL  A rule uses another document type''s activity'; SET @Failures += 1; END

/* ---- CHECK 16: numbering defaults (REQ PO GR INV CON) ------------- */
SELECT @N = COUNT(*) FROM dbo.DocumentNumbering
WHERE (DocTypeId = 1 AND Prefix = N'REQ') OR (DocTypeId = 2 AND Prefix = N'PO')
   OR (DocTypeId = 3 AND Prefix = N'GR')  OR (DocTypeId = 4 AND Prefix = N'INV')
   OR (DocTypeId = 5 AND Prefix = N'CON');
IF @N = 5 PRINT 'PASS  DocumentNumbering: 5 default prefixes';
ELSE BEGIN PRINT 'FAIL  DocumentNumbering: expected 5, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 17: 13 search field boosts ----------------------------- */
SELECT @N = COUNT(*) FROM dbo.SearchFieldBoost
WHERE FieldKey IN (N'document.documentCode', N'document.documentName', N'invoice.supplierInvoiceNumber',
                   N'goodsReceipt.deliveryNoteNumber', N'requisition.justification',
                   N'requisition.lines.description', N'purchaseOrder.lines.description',
                   N'goodsReceipt.lines.description', N'invoice.lines.description',
                   N'document.creatorName', N'document.supplier.name', N'document.modifiedByName', N'allText');
IF @N = 13 PRINT 'PASS  SearchFieldBoost: 13 default fields';
ELSE BEGIN PRINT 'FAIL  SearchFieldBoost: expected 13, found ' + CAST(@N AS VARCHAR(10)); SET @Failures += 1; END

/* ---- CHECK 18: 9 sub-type defaults (REQ 2, PO 2, GR 1, INV 2, CON 2) */
SELECT @N = COUNT(*) FROM dbo.DocumentSubType WHERE DocTypeId BETWEEN 1 AND 5 AND SubTypeId BETWEEN 1 AND 2;
IF @N = 9
   AND (SELECT COUNT(*) FROM dbo.DocumentSubType WHERE DocTypeId = 3 AND SubTypeId BETWEEN 1 AND 2) = 1
    PRINT 'PASS  DocumentSubType: 9 defaults (REQ 2, PO 2, GR 1, INV 2, CON 2)';
ELSE BEGIN PRINT 'FAIL  DocumentSubType: expected 9, found ' + CAST(@N AS VARCHAR(10)) + ' (or wrong split)'; SET @Failures += 1; END

/* ---- CHECK 19: sub-types the generator relies on ------------------ */
IF NOT EXISTS (SELECT 1 FROM dbo.DocumentType t
               WHERE t.DocTypeId BETWEEN 1 AND 5
                 AND NOT EXISTS (SELECT 1 FROM dbo.DocumentSubType s
                                 WHERE s.DocTypeId = t.DocTypeId AND s.SubTypeId = 1))
   AND EXISTS (SELECT 1 FROM dbo.DocumentSubType WHERE DocTypeId = 4 AND SubTypeId = 2 AND Name = N'Non-PO')
   AND EXISTS (SELECT 1 FROM dbo.DocumentSubType WHERE DocTypeId = 2 AND SubTypeId = 2 AND Name = N'Blanket')
    PRINT 'PASS  Every type has sub-type 1; Invoice 2 = Non-PO, PO 2 = Blanket';
ELSE BEGIN PRINT 'FAIL  Sub-types the generator needs are missing'; SET @Failures += 1; END

PRINT '-------------------------------------';
IF @Failures = 0
    PRINT 'ALL CHECKS PASSED';
ELSE
    PRINT CAST(@Failures AS VARCHAR(10)) + ' CHECK(S) FAILED';
GO

SET NOEXEC OFF;
GO
