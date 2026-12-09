/* =====================================================================
   tenant-template/005_document_types.sql
   Type-specific headers and lines for the 5 P2P document types (ADR-002).
   Tables: DocumentSubType,
           Requisition + RequisitionLine,
           Contract + ContractLine + ContractClause,
           PurchaseOrder + PurchaseOrderLine,
           GoodsReceipt + GoodsReceiptLine,
           Invoice + InvoiceLine
   (Contract is created before PurchaseOrder because PO lines point to
   contract lines.)
   Run in a Tenant_ database (select it in VS Code first).
   Safe to re-run: each table is created only if it does not exist.

   Conventions in this script:
   - Header PK = DocumentId (1-to-1 with Document). A fixed computed
     DocTypeId (e.g. 2 for PurchaseOrder) + composite FK to Document
     (DocumentId, DocTypeId) guarantees a PO header can only belong to a
     PO document. The same fixed DocTypeId + composite FK to
     DocumentSubType guarantees a PO can only get a PO sub-type.
   - Lines: own LineId (BIGINT IDENTITY) because other documents point to
     individual lines (three-way match); UNIQUE (DocumentId, LineNumber).
   - Links to other documents point to the specific header table
     (e.g. GoodsReceipt.OrderDocumentId -> PurchaseOrder), so a receipt
     can only point to a real PO.
   - Money DECIMAL(19,4), quantities DECIMAL(18,4), business dates DATE.
   - Workflow statuses inside documents (MatchStatus, PaymentStatus, ...)
     are product-team concerns: plain TINYINT, no master table.
   - Addresses are plain IDs (no Address table yet).
   - TOUCH RULE: any write to these tables must also update the Document
     row in the same transaction (see 004).
   ===================================================================== */

/* ---- Safety guard: refuse to run outside a Tenant_ database -------- */
DECLARE @CurrentDb SYSNAME = DB_NAME();
IF @CurrentDb NOT LIKE 'Tenant[_]%'
BEGIN
    RAISERROR('Run this script in a Tenant_ database, not in %s.', 16, 1, @CurrentDb);
    SET NOEXEC ON;   -- skip everything below
END
GO

/* ---------------------------------------------------------------------
   DocumentSubType - header "types" per document type, in one shared
   master (e.g. PO: Standard, Blanket; Invoice: PO-based, Non-PO).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.DocumentSubType', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DocumentSubType
    (
        DocTypeId           INT             NOT NULL,
        SubTypeId           TINYINT         NOT NULL,
        Name                NVARCHAR(100)   NOT NULL,

        CONSTRAINT PK_DocumentSubType              PRIMARY KEY (DocTypeId, SubTypeId),
        CONSTRAINT FK_DocumentSubType_DocumentType FOREIGN KEY (DocTypeId) REFERENCES dbo.DocumentType (DocTypeId),
        CONSTRAINT UQ_DocumentSubType_Name         UNIQUE (DocTypeId, Name)
    );
END
GO

/* =====================================================================
   REQUISITION  (DocTypeId 1)
   ===================================================================== */
IF OBJECT_ID(N'dbo.Requisition', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Requisition
    (
        DocumentId          BIGINT          NOT NULL,
        DocTypeId           AS CAST(1 AS INT) PERSISTED,
        SubTypeId           TINYINT         NOT NULL,
        RequesterId         BIGINT          NOT NULL,   -- GlobalUserId
        RequiredByDate      DATE            NULL,
        Justification       NVARCHAR(2000)  NULL,
        ShipToAddressId     BIGINT          NULL,
        BudgetCheckStatus   TINYINT         NULL,

        CONSTRAINT PK_Requisition           PRIMARY KEY (DocumentId),
        CONSTRAINT FK_Requisition_Document  FOREIGN KEY (DocumentId, DocTypeId) REFERENCES dbo.Document (DocumentId, DocTypeId),
        CONSTRAINT FK_Requisition_SubType   FOREIGN KEY (DocTypeId, SubTypeId)  REFERENCES dbo.DocumentSubType (DocTypeId, SubTypeId),
        CONSTRAINT FK_Requisition_Requester FOREIGN KEY (RequesterId) REFERENCES dbo.[User] (GlobalUserId)
    );
END
GO

IF OBJECT_ID(N'dbo.RequisitionLine', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RequisitionLine
    (
        LineId              BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentId          BIGINT          NOT NULL,
        LineNumber              SMALLINT        NOT NULL,
        ItemId              INT             NULL,       -- NULL = free-text line
        Description         NVARCHAR(500)   NOT NULL,
        CategoryId          INT             NULL,
        Quantity            DECIMAL(18, 4)  NOT NULL,
        UoMId               TINYINT         NOT NULL,
        EstimatedUnitPrice  DECIMAL(19, 4)  NULL,
        LineAmount          DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_RequisitionLine_LineAmount      DEFAULT 0,
        SuggestedSupplierId INT             NULL,
        OrderedQuantity     DECIMAL(18, 4)  NOT NULL CONSTRAINT DF_RequisitionLine_OrderedQuantity DEFAULT 0,
        ConversionStatus    TINYINT         NULL,

        CONSTRAINT PK_RequisitionLine             PRIMARY KEY (LineId),
        CONSTRAINT UQ_RequisitionLine_LineNumber      UNIQUE (DocumentId, LineNumber),
        CONSTRAINT FK_RequisitionLine_Requisition FOREIGN KEY (DocumentId)          REFERENCES dbo.Requisition (DocumentId),
        CONSTRAINT FK_RequisitionLine_Item        FOREIGN KEY (ItemId)              REFERENCES dbo.Item (ItemId),
        CONSTRAINT FK_RequisitionLine_Category    FOREIGN KEY (CategoryId)          REFERENCES dbo.Category (CategoryId),
        CONSTRAINT FK_RequisitionLine_UoM         FOREIGN KEY (UoMId)               REFERENCES dbo.UoM (UoMId),
        CONSTRAINT FK_RequisitionLine_Supplier    FOREIGN KEY (SuggestedSupplierId) REFERENCES dbo.Supplier (SupplierId),
        CONSTRAINT CK_RequisitionLine_LineNumber      CHECK (LineNumber > 0),
        CONSTRAINT CK_RequisitionLine_Quantity    CHECK (Quantity > 0)
    );
END
GO

/* =====================================================================
   CONTRACT  (DocTypeId 5)
   ===================================================================== */
IF OBJECT_ID(N'dbo.Contract', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Contract
    (
        DocumentId          BIGINT          NOT NULL,
        DocTypeId           AS CAST(5 AS INT) PERSISTED,
        SubTypeId           TINYINT         NOT NULL,
        SupplierId          INT             NOT NULL,
        StartDate           DATE            NOT NULL,
        EndDate             DATE            NULL,
        AutoRenew           BIT             NOT NULL CONSTRAINT DF_Contract_AutoRenew   DEFAULT 0,
        NoticePeriodDays    SMALLINT        NULL,
        PaymentTerms        NVARCHAR(100)   NULL,
        SpendToDate         DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_Contract_SpendToDate DEFAULT 0,

        CONSTRAINT PK_Contract          PRIMARY KEY (DocumentId),
        CONSTRAINT FK_Contract_Document FOREIGN KEY (DocumentId, DocTypeId) REFERENCES dbo.Document (DocumentId, DocTypeId),
        CONSTRAINT FK_Contract_SubType  FOREIGN KEY (DocTypeId, SubTypeId)  REFERENCES dbo.DocumentSubType (DocTypeId, SubTypeId),
        CONSTRAINT FK_Contract_Supplier FOREIGN KEY (SupplierId) REFERENCES dbo.Supplier (SupplierId),
        CONSTRAINT CK_Contract_Dates    CHECK (EndDate IS NULL OR EndDate >= StartDate)
    );
END
GO

IF OBJECT_ID(N'dbo.ContractLine', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ContractLine
    (
        LineId              BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentId          BIGINT          NOT NULL,
        LineNumber              SMALLINT        NOT NULL,
        ItemId              INT             NULL,
        CategoryId          INT             NULL,
        AgreedUnitPrice     DECIMAL(19, 4)  NOT NULL,
        UoMId               TINYINT         NOT NULL,
        MinQuantity         DECIMAL(18, 4)  NULL,
        MaxQuantity         DECIMAL(18, 4)  NULL,
        ValidFrom           DATE            NULL,
        ValidTo             DATE            NULL,

        CONSTRAINT PK_ContractLine            PRIMARY KEY (LineId),
        CONSTRAINT UQ_ContractLine_LineNumber     UNIQUE (DocumentId, LineNumber),
        CONSTRAINT FK_ContractLine_Contract   FOREIGN KEY (DocumentId) REFERENCES dbo.Contract (DocumentId),
        CONSTRAINT FK_ContractLine_Item       FOREIGN KEY (ItemId)     REFERENCES dbo.Item (ItemId),
        CONSTRAINT FK_ContractLine_Category   FOREIGN KEY (CategoryId) REFERENCES dbo.Category (CategoryId),
        CONSTRAINT FK_ContractLine_UoM        FOREIGN KEY (UoMId)      REFERENCES dbo.UoM (UoMId),
        CONSTRAINT CK_ContractLine_LineNumber     CHECK (LineNumber > 0),
        CONSTRAINT CK_ContractLine_ItemOrCat  CHECK (ItemId IS NOT NULL OR CategoryId IS NOT NULL),
        CONSTRAINT CK_ContractLine_Quantities CHECK (MinQuantity IS NULL OR MaxQuantity IS NULL OR MaxQuantity >= MinQuantity),
        CONSTRAINT CK_ContractLine_Validity   CHECK (ValidFrom IS NULL OR ValidTo IS NULL OR ValidTo >= ValidFrom)
    );
END
GO

IF OBJECT_ID(N'dbo.ContractClause', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ContractClause
    (
        ClauseId            BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentId          BIGINT          NOT NULL,
        ClauseCode          NVARCHAR(50)    NOT NULL,
        Title               NVARCHAR(200)   NOT NULL,
        ClauseText          NVARCHAR(MAX)   NOT NULL,

        CONSTRAINT PK_ContractClause          PRIMARY KEY (ClauseId),
        CONSTRAINT UQ_ContractClause_Code     UNIQUE (DocumentId, ClauseCode),
        CONSTRAINT FK_ContractClause_Contract FOREIGN KEY (DocumentId) REFERENCES dbo.Contract (DocumentId)
    );
END
GO

/* =====================================================================
   PURCHASE ORDER  (DocTypeId 2)
   ===================================================================== */
IF OBJECT_ID(N'dbo.PurchaseOrder', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PurchaseOrder
    (
        DocumentId          BIGINT          NOT NULL,
        DocTypeId           AS CAST(2 AS INT) PERSISTED,
        SubTypeId           TINYINT         NOT NULL,
        SupplierId          INT             NOT NULL,
        ContractDocumentId  BIGINT          NULL,
        OrderDate           DATE            NOT NULL,
        RequiredByDate      DATE            NULL,
        PaymentTerms        NVARCHAR(100)   NULL,
        ShipToAddressId     BIGINT          NULL,
        BillToAddressId     BIGINT          NULL,
        SubTotal            DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_PurchaseOrder_SubTotal  DEFAULT 0,
        TaxAmount           DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_PurchaseOrder_TaxAmount DEFAULT 0,

        CONSTRAINT PK_PurchaseOrder          PRIMARY KEY (DocumentId),
        CONSTRAINT FK_PurchaseOrder_Document FOREIGN KEY (DocumentId, DocTypeId) REFERENCES dbo.Document (DocumentId, DocTypeId),
        CONSTRAINT FK_PurchaseOrder_SubType  FOREIGN KEY (DocTypeId, SubTypeId)  REFERENCES dbo.DocumentSubType (DocTypeId, SubTypeId),
        CONSTRAINT FK_PurchaseOrder_Supplier FOREIGN KEY (SupplierId)         REFERENCES dbo.Supplier (SupplierId),
        CONSTRAINT FK_PurchaseOrder_Contract FOREIGN KEY (ContractDocumentId) REFERENCES dbo.Contract (DocumentId)
    );

    CREATE INDEX IX_PurchaseOrder_ContractDocumentId ON dbo.PurchaseOrder (ContractDocumentId);
END
GO

IF OBJECT_ID(N'dbo.PurchaseOrderLine', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PurchaseOrderLine
    (
        LineId              BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentId          BIGINT          NOT NULL,
        LineNumber              SMALLINT        NOT NULL,
        RequisitionLineId   BIGINT          NULL,
        ContractLineId      BIGINT          NULL,
        ItemId              INT             NULL,
        Description         NVARCHAR(500)   NOT NULL,
        CategoryId          INT             NULL,
        Quantity            DECIMAL(18, 4)  NOT NULL,
        UoMId               TINYINT         NOT NULL,
        UnitPrice           DECIMAL(19, 4)  NOT NULL,
        LineAmount          DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_PurchaseOrderLine_LineAmount       DEFAULT 0,
        ReceivedQuantity    DECIMAL(18, 4)  NOT NULL CONSTRAINT DF_PurchaseOrderLine_ReceivedQuantity DEFAULT 0,
        InvoicedQuantity    DECIMAL(18, 4)  NOT NULL CONSTRAINT DF_PurchaseOrderLine_InvoicedQuantity DEFAULT 0,
        LineStatus          TINYINT         NULL,

        CONSTRAINT PK_PurchaseOrderLine                 PRIMARY KEY (LineId),
        CONSTRAINT UQ_PurchaseOrderLine_LineNumber          UNIQUE (DocumentId, LineNumber),
        CONSTRAINT FK_PurchaseOrderLine_PurchaseOrder   FOREIGN KEY (DocumentId)        REFERENCES dbo.PurchaseOrder (DocumentId),
        CONSTRAINT FK_PurchaseOrderLine_RequisitionLine FOREIGN KEY (RequisitionLineId) REFERENCES dbo.RequisitionLine (LineId),
        CONSTRAINT FK_PurchaseOrderLine_ContractLine    FOREIGN KEY (ContractLineId)    REFERENCES dbo.ContractLine (LineId),
        CONSTRAINT FK_PurchaseOrderLine_Item            FOREIGN KEY (ItemId)            REFERENCES dbo.Item (ItemId),
        CONSTRAINT FK_PurchaseOrderLine_Category        FOREIGN KEY (CategoryId)        REFERENCES dbo.Category (CategoryId),
        CONSTRAINT FK_PurchaseOrderLine_UoM             FOREIGN KEY (UoMId)             REFERENCES dbo.UoM (UoMId),
        CONSTRAINT CK_PurchaseOrderLine_LineNumber          CHECK (LineNumber > 0),
        CONSTRAINT CK_PurchaseOrderLine_Quantity        CHECK (Quantity > 0)
    );

    CREATE INDEX IX_PurchaseOrderLine_RequisitionLineId ON dbo.PurchaseOrderLine (RequisitionLineId);
    CREATE INDEX IX_PurchaseOrderLine_ContractLineId    ON dbo.PurchaseOrderLine (ContractLineId);
END
GO

/* =====================================================================
   GOODS RECEIPT  (DocTypeId 3)
   ===================================================================== */
IF OBJECT_ID(N'dbo.GoodsReceipt', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.GoodsReceipt
    (
        DocumentId          BIGINT          NOT NULL,
        DocTypeId           AS CAST(3 AS INT) PERSISTED,
        SubTypeId           TINYINT         NOT NULL,
        OrderDocumentId     BIGINT          NOT NULL,
        ReceiptDate         DATE            NOT NULL,
        ReceivedById        BIGINT          NULL,       -- GlobalUserId
        DeliveryNoteNumber  NVARCHAR(100)   NULL,

        CONSTRAINT PK_GoodsReceipt            PRIMARY KEY (DocumentId),
        CONSTRAINT FK_GoodsReceipt_Document   FOREIGN KEY (DocumentId, DocTypeId) REFERENCES dbo.Document (DocumentId, DocTypeId),
        CONSTRAINT FK_GoodsReceipt_SubType    FOREIGN KEY (DocTypeId, SubTypeId)  REFERENCES dbo.DocumentSubType (DocTypeId, SubTypeId),
        CONSTRAINT FK_GoodsReceipt_Order      FOREIGN KEY (OrderDocumentId) REFERENCES dbo.PurchaseOrder (DocumentId),
        CONSTRAINT FK_GoodsReceipt_ReceivedBy FOREIGN KEY (ReceivedById)    REFERENCES dbo.[User] (GlobalUserId)
    );

    CREATE INDEX IX_GoodsReceipt_OrderDocumentId ON dbo.GoodsReceipt (OrderDocumentId);
END
GO

IF OBJECT_ID(N'dbo.GoodsReceiptLine', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.GoodsReceiptLine
    (
        LineId              BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentId          BIGINT          NOT NULL,
        LineNumber              SMALLINT        NOT NULL,
        OrderLineId         BIGINT          NOT NULL,
        ReceivedQuantity    DECIMAL(18, 4)  NOT NULL,
        AcceptedQuantity    DECIMAL(18, 4)  NOT NULL CONSTRAINT DF_GoodsReceiptLine_Accepted DEFAULT 0,
        RejectedQuantity    DECIMAL(18, 4)  NOT NULL CONSTRAINT DF_GoodsReceiptLine_Rejected DEFAULT 0,
        RejectionReason     NVARCHAR(500)   NULL,

        CONSTRAINT PK_GoodsReceiptLine              PRIMARY KEY (LineId),
        CONSTRAINT UQ_GoodsReceiptLine_LineNumber       UNIQUE (DocumentId, LineNumber),
        CONSTRAINT FK_GoodsReceiptLine_GoodsReceipt FOREIGN KEY (DocumentId)  REFERENCES dbo.GoodsReceipt (DocumentId),
        CONSTRAINT FK_GoodsReceiptLine_OrderLine    FOREIGN KEY (OrderLineId) REFERENCES dbo.PurchaseOrderLine (LineId),
        CONSTRAINT CK_GoodsReceiptLine_LineNumber       CHECK (LineNumber > 0)
    );

    CREATE INDEX IX_GoodsReceiptLine_OrderLineId ON dbo.GoodsReceiptLine (OrderLineId);
END
GO

/* =====================================================================
   INVOICE  (DocTypeId 4)
   ===================================================================== */
IF OBJECT_ID(N'dbo.Invoice', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Invoice
    (
        DocumentId            BIGINT          NOT NULL,
        DocTypeId             AS CAST(4 AS INT) PERSISTED,
        SubTypeId             TINYINT         NOT NULL,
        SupplierId            INT             NOT NULL,
        SupplierInvoiceNumber NVARCHAR(100)   NOT NULL,
        InvoiceDate           DATE            NOT NULL,
        DueDate               DATE            NULL,
        SubTotal              DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_Invoice_SubTotal  DEFAULT 0,
        TaxAmount             DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_Invoice_TaxAmount DEFAULT 0,
        MatchStatus           TINYINT         NULL,
        PaymentStatus         TINYINT         NULL,

        CONSTRAINT PK_Invoice                       PRIMARY KEY (DocumentId),
        CONSTRAINT FK_Invoice_Document              FOREIGN KEY (DocumentId, DocTypeId) REFERENCES dbo.Document (DocumentId, DocTypeId),
        CONSTRAINT FK_Invoice_SubType               FOREIGN KEY (DocTypeId, SubTypeId)  REFERENCES dbo.DocumentSubType (DocTypeId, SubTypeId),
        CONSTRAINT FK_Invoice_Supplier              FOREIGN KEY (SupplierId) REFERENCES dbo.Supplier (SupplierId),
        CONSTRAINT UQ_Invoice_SupplierInvoiceNumber UNIQUE (SupplierId, SupplierInvoiceNumber)
    );
END
GO

IF OBJECT_ID(N'dbo.InvoiceLine', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.InvoiceLine
    (
        LineId              BIGINT IDENTITY(1, 1) NOT NULL,
        DocumentId          BIGINT          NOT NULL,
        LineNumber              SMALLINT        NOT NULL,
        OrderLineId         BIGINT          NULL,       -- NULL for non-PO invoices
        Description         NVARCHAR(500)   NOT NULL,
        Quantity            DECIMAL(18, 4)  NOT NULL,
        UnitPrice           DECIMAL(19, 4)  NOT NULL,
        LineAmount          DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_InvoiceLine_LineAmount DEFAULT 0,
        TaxAmount           DECIMAL(19, 4)  NOT NULL CONSTRAINT DF_InvoiceLine_TaxAmount  DEFAULT 0,
        MatchStatus         TINYINT         NULL,
        QuantityVariance    DECIMAL(18, 4)  NULL,
        PriceVariance       DECIMAL(19, 4)  NULL,

        CONSTRAINT PK_InvoiceLine           PRIMARY KEY (LineId),
        CONSTRAINT UQ_InvoiceLine_LineNumber    UNIQUE (DocumentId, LineNumber),
        CONSTRAINT FK_InvoiceLine_Invoice   FOREIGN KEY (DocumentId)  REFERENCES dbo.Invoice (DocumentId),
        CONSTRAINT FK_InvoiceLine_OrderLine FOREIGN KEY (OrderLineId) REFERENCES dbo.PurchaseOrderLine (LineId),
        CONSTRAINT CK_InvoiceLine_LineNumber    CHECK (LineNumber > 0)
    );

    CREATE INDEX IX_InvoiceLine_OrderLineId ON dbo.InvoiceLine (OrderLineId);
END
GO

SET NOEXEC OFF;   -- restore normal execution for the next script in this tab
GO
