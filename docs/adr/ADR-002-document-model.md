# ADR-002: Document Model and Search Index Design

- **Status:** Accepted
- **Date:** 2026-12-06 (proposed), 2026-12-07 (accepted), 2026-12-09, 2026-12-10 (updated; search index moved to ADR-004), 2026-12-11 (data generator exception, technical root, currency), 2026-12-12 (reference data, tenant settings, document numbering), 2026-12-15 (sub-types seeded, generator post-load steps)
- **Decider:** Manas Khande

## Context

The domain is Procure-to-Pay (P2P). Five document types share common properties
(code, status, creator, stakeholders, hierarchy mappings) and each has its own header and
line data. All five must be searchable together, with access control applied (ADR-003).

## Decision

### Conventions
- Every ID or code used in a filter is `INT` / `BIGINT` in SQL and `integer` / `long` in ES.
  Text is used only for display and full-text search, never for filtering access.
- **Exception:** international standard codes (ISO 4217 currency) are stored as-is:
  `CHAR(3)` in SQL, `keyword` in ES. They are fixed, global and already act as IDs.
- Money `DECIMAL(19,4)`, quantities `DECIMAL(18,4)`. Audit timestamps (`CreatedOn`,
  `ModifiedOn`) `DATETIME2` (UTC); business dates (order, due, receipt, contract validity)
  `DATE` (a calendar day, the same in every time zone).
- Enum-like values (status, type) stored as `TINYINT` with fixed values, named in a master table.
- Pure on/off flags are `IsActive BIT`; values with a lifecycle (more than two states, or
  likely to gain states) are `Status TINYINT`.
- IDs never change once assigned; display names live in master tables and can change freely.
- User references (`CreatorId`, `StakeholderId`) are the **GlobalUserId** (see ADR-001).
- **No triggers on transactional tables** (they slow every write). Exception: loop prevention
  on the three tree tables, which are master data changed rarely by admins, where integrity
  matters more than write speed.

### Master tables

```
DocumentType
  DocTypeId       INT PK     1 Requisition, 2 PurchaseOrder, 3 GoodsReceipt, 4 Invoice, 5 Contract
  DocTypeKey                 fixed technical key; NEVER updated. Values: requisition,
                             purchaseOrder, goodsReceipt, invoice, contract (camelCase, = ES
                             object and linkedDocuments keys; alias names use the lowercase form).
                             Cached by code.
  DocTypeName                display name only (can be renamed, e.g. "PO")
                             Code prefixes are NOT here: see DocumentNumbering (a tenant setting).

Status                       one global, document-type-agnostic list
  StatusId        TINYINT PK   1 Draft, 2 Submitted, 3 Approved, 4 Rejected, 5 Sent to Supplier,
                               6 Partially Received, 7 Received, 8 Closed, 9 Cancelled,
                               10 Active, 11 Expired
  Name                       display name only
                             Same meaning = same ID, so "all Approved documents" is one filter.

DocumentType_Status          which statuses each document type allows (configuration data)
  DocTypeId       INT FK -> DocumentType
  StatusId        TINYINT FK -> Status
  PK (DocTypeId, StatusId)   e.g. a PO can be Approved but never Expired (31 rows)
                             Payment is not a document status: invoices track it in
                             PaymentStatus (workflow field). A goods receipt uses Received
                             (same meaning as on a PO: the goods arrived).

StakeholderType
  StakeholderTypeId TINYINT PK   1 Requester, 2 Approver, 3 Buyer, 4 Receiver, 5 AP Clerk,
                                 6 Contract Owner, 7 Observer, 8 On Behalf Of
  Name                           display name only

Supplier
  SupplierId      INT PK (IDENTITY)
  Name                       indexed as supplier.name; not unique (e.g. per branch)
  IsActive        BIT        0 = not usable on new documents

UoM                          unit of measure, defined per tenant (seeded defaults)
  UoMId           TINYINT PK   1-100 template defaults (EA, BOX, PK, SET, KG, L, M, HR, MON, LIC),
                               101-255 the tenant's own
  Code                       display only (EA, BOX, L)
  Name

Item
  ItemId          INT PK (IDENTITY)
  Name
  CategoryId      INT FK -> Category
  UoMId           TINYINT FK -> UoM    default unit
  IsActive        BIT        0 = discontinued

Category / Organisation / Region      (three separate tables, same shape)
  CategoryId / OrgId / RegionId   INT PK (IDENTITY)
  ParentId        INT NULL FK -> same table   (NULL = root)
  Name                       unique among siblings
  IsActive        BIT        0 = not usable on new mappings
  CreatedOn, ModifiedOn
```

**Tree rules** (enforced by the database, tested by `tests/002_tree_checks.sql`):
- Exactly one root per tree (filtered unique index on `ParentId IS NULL`). The root is a hidden
  technical node; the business root and the test branch sit under it (ADR-003).
- A node's parent is fixed after creation (node moves are not supported; ADR-004).
- A node cannot be its own parent (CHECK).
- No loops: a trigger on each tree table walks up from the new parent and rejects any
  change that would put a node under its own descendant.

Lines store `UoMId` (not text). Addresses (`ShipToAddressId`, `BillToAddressId`) are plain
IDs for now; an Address table is future work.

Three separate tree tables (not one table with a tree type) so a foreign key can never point
to the wrong tree.

### Reference data and tenant settings

Filled by `007_reference_data.sql` (template, same script for every tenant):
- **Pure reference** (same in every tenant, never changed by a tenant): DocumentType, Status,
  DocumentType_Status, StakeholderType, Activity, built-in RuleAttribute rows.
- **Seeded defaults** (every tenant starts with them and may change its own copy later; one
  database per tenant, so no TenantId column is needed): UoM, tree roots, DocumentTypeSetting,
  AccessRule + conditions, DocumentNumbering, SearchFieldBoost, DocumentSubType.
- **DocumentSubType defaults** (SubTypeId 1-100 reserved for the template, per type): REQ Goods /
  Services, PO Standard / Blanket, GR Standard, Invoice PO-based / Non-PO, Contract Supply Agreement /
  Service Agreement. Seeded by the template (not the generator), so a new real tenant can create
  documents from day one. `tests/007_reference_data_checks.sql` checks 18-19 guard them.
- The script only inserts missing rows and never updates existing ones, so a tenant's changes
  survive a re-run. Where a tenant may add rows, the template keeps a reserved ID range
  (e.g. UoMId 1-100) so a future default never collides with a tenant's own row.
- Business data (users, suppliers, items, tree content, documents) is never reference data.

```
DocumentNumbering            (006_tenant_settings.sql) how new document codes are built
  DocTypeId       INT PK FK -> DocumentType
  Prefix          NVARCHAR(10) UNIQUE   defaults REQ, PO, GR, INV, CON; a tenant may change
  CounterYear     SMALLINT     1900-9999 the year the counter is counting for
  NextNumber      INT >= 1     next number to hand out
```
- Code = `{Prefix}-{creation year}-{6 digits}`, e.g. `PO-2026-000846`. The year is the
  **creation** year, never a business date (a backdated document must not reset the counter).
  Migrated documents keep their original codes and do not use the counter.
- The write path (`SaveAsync`, Phase 3) takes the number in one UPDATE with a row lock and
  resets it to 1 when the year changes. The generator inserts temporary codes, renumbers them in
  date order after the load, and sets `NextNumber` past the highest **random** number of the as-of
  year (planted test codes 900001+ are ignored; at most 900,000 random documents per type per year).

### Common tables (all document types)

```
Document
  DocumentId      BIGINT PK (IDENTITY)
  DocumentCode    unique within the tenant, e.g. PO-2026-000845
  DocTypeId       INT FK -> DocumentType
  DocumentName
  StatusId        TINYINT    FK (DocTypeId, StatusId) -> DocumentType_Status
  CreatorId       BIGINT     GlobalUserId, FK -> User; kept separate from stakeholders
  Currency        CHAR(3)    ISO 4217
  TotalAmount
  RevisionNo
  IsDeleted
  RowVersion      ROWVERSION used as the ES external version
  CreatedOn, ModifiedBy, ModifiedOn   ModifiedBy = GlobalUserId (FK); ModifiedOn UTC

Document_Stakeholder    DocumentId, StakeholderId (BIGINT, GlobalUserId, FK -> User),
                        StakeholderTypeId (TINYINT FK), ApprovalSequence
                        PK (DocumentId, StakeholderId, StakeholderTypeId): one person may
                        hold several roles, but each role only once
Document_Category       DocumentId, CategoryId
Document_Organisation   DocumentId, OrgId
Document_Region         DocumentId, RegionId
```

A document can map to several nodes in each tree. Which dimensions a document type uses is
defined by its access rules (ADR-003).

**Why the creator is separate from stakeholders:** "my documents" and the Restricted access
level are a single `term` filter on `document.creatorId`, independent of stakeholder data.

### Document types

Each header uses `DocumentId` as both primary key and foreign key to `Document`.

**Integrity rules (enforced by the database, tested by `tests/004_005_document_checks.sql`):**
- Each header has a fixed computed `DocTypeId` (e.g. 2 for PurchaseOrder) and a composite FK
  `(DocumentId, DocTypeId)` -> `Document`: a PO header can only belong to a PO document, and a
  document can never have two headers.
- Header "types" (OrderType, InvoiceType, ...) are one shared master `DocumentSubType`
  `(DocTypeId, SubTypeId, Name)`; headers store `SubTypeId` with a composite FK, so a PO can
  only get a PO sub-type.
- Lines have their own `LineId` (BIGINT IDENTITY) because other documents point to single
  lines (three-way match); `LineNumber` is unique per document.
- Links to other documents point to the specific header table (e.g. `GoodsReceipt.OrderDocumentId`
  -> `PurchaseOrder`), so a receipt can only reference a real PO.
- `ItemId` may be NULL on lines (free-text / service lines); contract lines need an item or a
  category. Basic sanity checks: quantity > 0, contract end >= start, min <= max quantity.
- Workflow statuses inside documents (MatchStatus, PaymentStatus, LineStatus, ...) are
  product-team concerns: plain `TINYINT`, no master table.
- Addresses are plain IDs (no Address table yet).

| Type | Header (type-specific fields) | Lines |
|---|---|---|
| Requisition | RequisitionType, RequesterId, RequiredByDate, Justification, ShipToAddressId, BudgetCheckStatus | ItemId, Description, CategoryId, Quantity, UoM, EstimatedUnitPrice, LineAmount, SuggestedSupplierId, OrderedQuantity, ConversionStatus |
| PurchaseOrder | OrderType, SupplierId, ContractDocumentId, OrderDate, RequiredByDate, PaymentTerms, ShipTo/BillToAddressId, SubTotal, TaxAmount | RequisitionLineId, ContractLineId, ItemId, Description, CategoryId, Quantity, UoM, UnitPrice, LineAmount, ReceivedQuantity, InvoicedQuantity, LineStatus |
| GoodsReceipt | OrderDocumentId, ReceiptType, ReceiptDate, ReceivedById, DeliveryNoteNumber | OrderLineId, ReceivedQuantity, AcceptedQuantity, RejectedQuantity, RejectionReason |
| Invoice | SupplierId, SupplierInvoiceNumber (unique per supplier), InvoiceType, InvoiceDate, DueDate, SubTotal, TaxAmount, MatchStatus, PaymentStatus | OrderLineId (null for non-PO), Description, Quantity, UnitPrice, LineAmount, TaxAmount, MatchStatus, QuantityVariance, PriceVariance |
| Contract | ContractType, SupplierId, StartDate, EndDate, AutoRenew, NoticePeriodDays, PaymentTerms, SpendToDate | ContractLine: ItemId/CategoryId, AgreedUnitPrice, UoM, Min/MaxQuantity, ValidFrom/To. ContractClause: ClauseCode, Title, ClauseText |

**Line-level links** (basis of the three-way match):
```
ContractLine --> PurchaseOrderLine <-- RequisitionLine (source)
                       ^      ^
          GoodsReceiptLine   InvoiceLine        (both via OrderLineId)
```

### Change tracking and versioning

- **Rule:** any change to a document's header, lines, stakeholders, mappings or links also
  updates its `Document` row (`ModifiedOn`, `ModifiedBy`) **in the same transaction**.
  This moves `RowVersion` on every change, including line-only changes and line deletes.
- **Touch yourself and your dependents:** when a change affects data that other documents copy
  (derived fields, e.g. a PO line description copied into its goods receipts), the same
  transaction also touches the dependent documents' `Document` rows, so CDC re-indexes them
  too. The product team that owns the change knows its dependents; the platform needs no
  P2P business rules. Atomic: a crash cannot leave a dependent stale (a separate
  "re-index document X" message after commit could be lost). A touch of a dependent may leave
  `ModifiedBy` unchanged so the real last editor stays visible. A manual re-index API exists only
  for operations and repair.
- The indexer reads the document data and `RowVersion` **in the same query** (one snapshot)
  and uses `RowVersion` as the ES external version. Old data always carries an old version,
  so a late, retried or parallel write can never overwrite newer data.
- Clock-based versions were rejected: same-tick collisions, clocks moving backwards and
  clock differences between servers can all produce a lower version for a newer change.
- **Enforcement (no triggers):**
  - Prevent: all document writes go through one write path (`DocumentRepository.SaveAsync`).
  - Detect: a build test changes only a line and asserts `RowVersion` changed.
  - Recover: the index consistency checker (Phase 2) re-queues any mismatched document.
- **The only exception: the data generator (first load).** It bulk-inserts complete documents
  table by table (`SqlBulkCopy`, IDs assigned by the generator with `KeepIdentity`), because
  1M documents through `SaveAsync` would take hours. This is safe because a first load has no
  changes to touch: every document is inserted complete and SQL sets `RowVersion` on insert.
  Foreign keys, CHECK constraints and tree triggers still apply (trees are inserted level by
  level so the triggers fire); the SQL check scripts are run afterwards, and Elasticsearch is
  then built from SQL by the bulk loader. Run only with CDC disabled. The application and the
  UI always use `SaveAsync`.
  Batches of whole chains are committed one transaction at a time. After the last batch the
  generator runs a few set-based **post-load UPDATEs** (still part of the first load, before
  anything is indexed): temporary codes -> real codes in date order, `DocumentNumbering` moved
  forward, `Contract.SpendToDate` = sum of linked POs. They deliberately do **not** set `ModifiedOn`
  (it would overwrite the generated dates), the one exception to "every UPDATE sets ModifiedOn".
- **Deletes:** when `IsDeleted = 1`, the indexer deletes the document from ES (versioned
  with `RowVersion`). Search never shows deleted documents, so there is no `isDeleted`
  filter to forget. The indexer always re-reads current state from SQL, so a late old
  event finds `IsDeleted = 1` and deletes again instead of re-creating the document.
  Deleted documents remain in SQL; the MongoDB audit log records who deleted them.

### Search index

How a document is shaped in Elasticsearch (fields, types, `allText`, stakeholders, trees,
linked and derived fields) and how global search works are decided in **ADR-004**. The
field-by-field mapping is `es/tenant-template/index_v1.json`.

## Options Considered

| Topic | Rejected | Reason |
|---|---|---|
| Hierarchy tables | One table with a tree type column | A foreign key could point to the wrong tree |
| Statuses | Separate status list per document type | "All Approved documents" would need a different ID per type; facets would not merge |
| Document type keys | C# enum / separate ES document-type table | Key kept in `DocumentType.DocTypeKey`: visible in SQL, one source; alias names follow a naming rule |
| Tree loops | Check only in application code | Any direct SQL update could create a loop; a trigger enforces it in the database |
| Header types | One master table per document type | One shared `DocumentSubType` covers all five |
| Line keys | (DocumentId, LineNumber) as the key | Links would need two columns and break on renumbering; `LineId` is one stable pointer |
| Line number column | `LineNo` | `LINENO` is a reserved word in SQL Server; `LineNumber` used instead |
| Version for ES | Timestamp (`ModifiedOn` / C# time) | Same-tick collisions, clocks moving back, server clock differences |
| Deleted documents | Keep in ES with `isDeleted` flag | One forgotten filter shows deleted documents |

## Consequences

**Positive**
- Every document type shares one common `Document` row, so one search document per document.
- Integrity is enforced by the database (composite keys, tree triggers, sanity checks).
- Versions always increase with the data they carry, at any indexer scale.

**Negative / accepted trade-offs**
- **The touch rule must be followed by every write path**, including touching dependent
  documents. Enforced by one write path, a build test and the consistency checker.
- Search-index trade-offs (plain objects, renames, re-index frequency): see ADR-004.

## Future Work
- Line splits (cost-centre allocation under lines).
- Multi-currency: a base-currency amount per document plus an exchange-rate table, so amount
  filters and sorting work across currencies (Phase 1 data is USD only).
- Per-tenant display names for document types and statuses.
- Search-index future work (attachments, custom attributes, analyzers): see ADR-004.
