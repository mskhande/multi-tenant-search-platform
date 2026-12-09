/* =====================================================================
   tenant-template/tests/004_005_document_checks.sql
   Proves the rules in 004_documents.sql and 005_document_types.sql work.
   - Run in a Tenant_ database. Uses RESERVED TEST IDs / names
     (StatusId 250-251, SubTypeId 250-251, UoMId 250, StakeholderTypeId
     250-251, '__TEST' names). Document types 1-5 are created only if they
     do not exist yet, so it works on empty or loaded databases.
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
DECLARE @U   BIGINT = 9000019999999001;   -- test GlobalUserId (UserId 9999999001)
DECLARE @Sup INT;
DECLARE @PO BIGINT, @PO2 BIGINT, @INV BIGINT, @INV2 BIGINT, @CON BIGINT, @CON2 BIGINT, @GR BIGINT;
DECLARE @RvBefore BINARY(8), @RvAfter BINARY(8);

BEGIN TRAN;

/* ---- Setup: masters --------------------------------------------- */
IF NOT EXISTS (SELECT 1 FROM dbo.DocumentType WHERE DocTypeId = 1) INSERT INTO dbo.DocumentType VALUES (1, N'__test_requisition',   N'__TEST Requisition');
IF NOT EXISTS (SELECT 1 FROM dbo.DocumentType WHERE DocTypeId = 2) INSERT INTO dbo.DocumentType VALUES (2, N'__test_purchaseOrder', N'__TEST Purchase Order');
IF NOT EXISTS (SELECT 1 FROM dbo.DocumentType WHERE DocTypeId = 3) INSERT INTO dbo.DocumentType VALUES (3, N'__test_goodsReceipt',  N'__TEST Goods Receipt');
IF NOT EXISTS (SELECT 1 FROM dbo.DocumentType WHERE DocTypeId = 4) INSERT INTO dbo.DocumentType VALUES (4, N'__test_invoice',       N'__TEST Invoice');
IF NOT EXISTS (SELECT 1 FROM dbo.DocumentType WHERE DocTypeId = 5) INSERT INTO dbo.DocumentType VALUES (5, N'__test_contract',      N'__TEST Contract');

INSERT INTO dbo.Status (StatusId, Name) VALUES (250, N'__TEST Status All'), (251, N'__TEST Status PO only');
INSERT INTO dbo.DocumentType_Status (DocTypeId, StatusId)
VALUES (1, 250), (2, 250), (3, 250), (4, 250), (5, 250), (2, 251);   -- 251 allowed for PO only

INSERT INTO dbo.DocumentSubType (DocTypeId, SubTypeId, Name)
VALUES (1, 250, N'__TEST Sub'), (2, 250, N'__TEST Sub'), (3, 250, N'__TEST Sub'),
       (4, 250, N'__TEST Sub'), (5, 250, N'__TEST Sub'), (4, 251, N'__TEST Invoice only');

INSERT INTO dbo.StakeholderType (StakeholderTypeId, Name) VALUES (250, N'__TEST Requester'), (251, N'__TEST Approver');
INSERT INTO dbo.UoM (UoMId, Code, Name) VALUES (250, N'__T', N'__TEST Unit');
INSERT INTO dbo.Supplier (Name) VALUES (N'__TEST Supplier');
SET @Sup = SCOPE_IDENTITY();

INSERT INTO dbo.[User] (UserId, GlobalUserId, Email, FirstName, LastName)
VALUES (9999999001, @U, N'__test1@test.local', N'Test', N'One');

/* ---- Setup: documents and headers -------------------------------- */
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-PO-1', 2, N'Test PO', 250, @U, 'INR', @U);                 SET @PO   = SCOPE_IDENTITY();
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-PO-2', 2, N'Test PO 2', 250, @U, 'INR', @U);               SET @PO2  = SCOPE_IDENTITY();
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-INV-1', 4, N'Test Invoice', 250, @U, 'INR', @U);           SET @INV  = SCOPE_IDENTITY();
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-INV-2', 4, N'Test Invoice 2', 250, @U, 'INR', @U);         SET @INV2 = SCOPE_IDENTITY();
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-CON-1', 5, N'Test Contract', 250, @U, 'INR', @U);          SET @CON  = SCOPE_IDENTITY();
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-CON-2', 5, N'Test Contract 2', 250, @U, 'INR', @U);        SET @CON2 = SCOPE_IDENTITY();
INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
VALUES (N'__TEST-GR-1', 3, N'Test GR', 250, @U, 'INR', @U);                 SET @GR   = SCOPE_IDENTITY();

INSERT INTO dbo.PurchaseOrder (DocumentId, SubTypeId, SupplierId, OrderDate) VALUES (@PO, 250, @Sup, '2026-12-01');
INSERT INTO dbo.Invoice (DocumentId, SubTypeId, SupplierId, SupplierInvoiceNumber, InvoiceDate)
VALUES (@INV, 250, @Sup, N'__TEST-SUP-INV-1', '2026-12-05');
INSERT INTO dbo.Contract (DocumentId, SubTypeId, SupplierId, StartDate) VALUES (@CON, 250, @Sup, '2026-01-01');
INSERT INTO dbo.PurchaseOrderLine (DocumentId, LineNumber, Description, Quantity, UoMId, UnitPrice)
VALUES (@PO, 1, N'Test line', 1, 250, 10);

PRINT '--- Document checks ---';

/* ---- CHECK 1: duplicate document code ----------------------------- */
BEGIN TRY
    INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
    VALUES (N'__TEST-PO-1', 2, N'Dup', 250, @U, 'INR', @U);
    PRINT 'FAIL  Duplicate document code was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_Document_Code%'
        PRINT 'PASS  Duplicate document code blocked        (UQ_Document_Code)';
    ELSE BEGIN PRINT 'FAIL  Duplicate code - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 2: status not allowed for the document type ------------ */
BEGIN TRY
    INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
    VALUES (N'__TEST-INV-X', 4, N'Bad status', 251, @U, 'INR', @U);   -- 251 is PO-only
    PRINT 'FAIL  Status not allowed for type was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_Document_Status%'
        PRINT 'PASS  Status not allowed for type blocked    (FK_Document_Status)';
    ELSE BEGIN PRINT 'FAIL  Status for type - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 3: currency not 3 capital letters ---------------------- */
BEGIN TRY
    INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
    VALUES (N'__TEST-PO-X', 2, N'Bad currency', 250, @U, 'inr', @U);
    PRINT 'FAIL  Lowercase currency was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_Document_Currency%'
        PRINT 'PASS  Invalid currency blocked               (CK_Document_Currency)';
    ELSE BEGIN PRINT 'FAIL  Currency - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 4: creator is not a real user -------------------------- */
BEGIN TRY
    INSERT INTO dbo.Document (DocumentCode, DocTypeId, DocumentName, StatusId, CreatorId, Currency, ModifiedBy)
    VALUES (N'__TEST-PO-Y', 2, N'Ghost creator', 250, -1, 'INR', @U);
    PRINT 'FAIL  Unknown creator was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_Document_Creator%'
        PRINT 'PASS  Unknown creator blocked                (FK_Document_Creator)';
    ELSE BEGIN PRINT 'FAIL  Creator - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 5: same person, two roles -> ALLOWED ------------------- */
BEGIN TRY
    INSERT INTO dbo.Document_Stakeholder (DocumentId, StakeholderId, StakeholderTypeId) VALUES (@PO, @U, 250);
    INSERT INTO dbo.Document_Stakeholder (DocumentId, StakeholderId, StakeholderTypeId, ApprovalSequence) VALUES (@PO, @U, 251, 1);
    PRINT 'PASS  Same person in two roles allowed';
END TRY
BEGIN CATCH
    PRINT 'FAIL  Same person in two roles was BLOCKED: ' + ERROR_MESSAGE(); SET @Failures += 1;
END CATCH

/* ---- CHECK 6: same person, same role twice ------------------------ */
BEGIN TRY
    INSERT INTO dbo.Document_Stakeholder (DocumentId, StakeholderId, StakeholderTypeId) VALUES (@PO, @U, 250);
    PRINT 'FAIL  Same role twice was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%PK_Document_Stakeholder%'
        PRINT 'PASS  Same role twice blocked                (PK_Document_Stakeholder)';
    ELSE BEGIN PRINT 'FAIL  Same role - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 7: PO header on an invoice document -------------------- */
BEGIN TRY
    INSERT INTO dbo.PurchaseOrder (DocumentId, SubTypeId, SupplierId, OrderDate) VALUES (@INV, 250, @Sup, '2026-12-01');
    PRINT 'FAIL  PO header on an invoice was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_PurchaseOrder_Document%'
        PRINT 'PASS  PO header on an invoice blocked        (FK_PurchaseOrder_Document)';
    ELSE BEGIN PRINT 'FAIL  Wrong header - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 8: PO with an invoice-only sub-type -------------------- */
BEGIN TRY
    INSERT INTO dbo.PurchaseOrder (DocumentId, SubTypeId, SupplierId, OrderDate) VALUES (@PO2, 251, @Sup, '2026-12-01');
    PRINT 'FAIL  Invoice sub-type on a PO was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_PurchaseOrder_SubType%'
        PRINT 'PASS  Wrong sub-type blocked                 (FK_PurchaseOrder_SubType)';
    ELSE BEGIN PRINT 'FAIL  Sub-type - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 9: goods receipt pointing to an invoice ---------------- */
BEGIN TRY
    INSERT INTO dbo.GoodsReceipt (DocumentId, SubTypeId, OrderDocumentId, ReceiptDate) VALUES (@GR, 250, @INV, '2026-12-03');
    PRINT 'FAIL  GR pointing to an invoice was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%FK_GoodsReceipt_Order%'
        PRINT 'PASS  GR pointing to an invoice blocked      (FK_GoodsReceipt_Order)';
    ELSE BEGIN PRINT 'FAIL  GR link - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 10: duplicate line number ------------------------------ */
BEGIN TRY
    INSERT INTO dbo.PurchaseOrderLine (DocumentId, LineNumber, Description, Quantity, UoMId, UnitPrice)
    VALUES (@PO, 1, N'Dup line', 1, 250, 10);
    PRINT 'FAIL  Duplicate line number was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_PurchaseOrderLine_LineNumber%'
        PRINT 'PASS  Duplicate line number blocked          (UQ_PurchaseOrderLine_LineNumber)';
    ELSE BEGIN PRINT 'FAIL  Line number - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 11: zero quantity -------------------------------------- */
BEGIN TRY
    INSERT INTO dbo.PurchaseOrderLine (DocumentId, LineNumber, Description, Quantity, UoMId, UnitPrice)
    VALUES (@PO, 2, N'Zero qty', 0, 250, 10);
    PRINT 'FAIL  Zero quantity was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_PurchaseOrderLine_Quantity%'
        PRINT 'PASS  Zero quantity blocked                  (CK_PurchaseOrderLine_Quantity)';
    ELSE BEGIN PRINT 'FAIL  Quantity - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 12: contract ending before it starts ------------------- */
BEGIN TRY
    INSERT INTO dbo.Contract (DocumentId, SubTypeId, SupplierId, StartDate, EndDate)
    VALUES (@CON2, 250, @Sup, '2026-06-01', '2026-01-01');
    PRINT 'FAIL  Contract ending before start was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_Contract_Dates%'
        PRINT 'PASS  Contract ending before start blocked   (CK_Contract_Dates)';
    ELSE BEGIN PRINT 'FAIL  Contract dates - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 13: contract line with neither item nor category ------- */
BEGIN TRY
    INSERT INTO dbo.ContractLine (DocumentId, LineNumber, AgreedUnitPrice, UoMId) VALUES (@CON, 1, 10, 250);
    PRINT 'FAIL  Contract line without item/category was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%CK_ContractLine_ItemOrCat%'
        PRINT 'PASS  Contract line needs item or category   (CK_ContractLine_ItemOrCat)';
    ELSE BEGIN PRINT 'FAIL  Contract line - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 14: same supplier invoice number twice ----------------- */
BEGIN TRY
    INSERT INTO dbo.Invoice (DocumentId, SubTypeId, SupplierId, SupplierInvoiceNumber, InvoiceDate)
    VALUES (@INV2, 250, @Sup, N'__TEST-SUP-INV-1', '2026-12-06');
    PRINT 'FAIL  Duplicate supplier invoice number was ACCEPTED'; SET @Failures += 1;
END TRY
BEGIN CATCH
    IF ERROR_MESSAGE() LIKE '%UQ_Invoice_SupplierInvoiceNumber%'
        PRINT 'PASS  Duplicate supplier invoice no. blocked (UQ_Invoice_SupplierInvoiceNumber)';
    ELSE BEGIN PRINT 'FAIL  Supplier invoice no. - unexpected error: ' + ERROR_MESSAGE(); SET @Failures += 1; END
END CATCH

/* ---- CHECK 15: RowVersion moves when the Document row is touched -- */
SELECT @RvBefore = RowVersion FROM dbo.Document WHERE DocumentId = @PO;
UPDATE dbo.Document SET ModifiedOn = SYSUTCDATETIME(), ModifiedBy = @U WHERE DocumentId = @PO;
SELECT @RvAfter = RowVersion FROM dbo.Document WHERE DocumentId = @PO;
IF @RvAfter > @RvBefore
    PRINT 'PASS  RowVersion increases on update         (touch rule basis)';
ELSE BEGIN PRINT 'FAIL  RowVersion did not increase'; SET @Failures += 1; END

ROLLBACK;   -- remove all test rows

PRINT '-------------------------------------';
IF @Failures = 0
    PRINT 'ALL CHECKS PASSED';
ELSE
    PRINT CAST(@Failures AS VARCHAR(10)) + ' CHECK(S) FAILED';
GO

SET NOEXEC OFF;
GO
