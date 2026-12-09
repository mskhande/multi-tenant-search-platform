# ADR-002: Document Model and Search Index Design

- **Status:** Accepted
- **Date:** 2026-12-06 (proposed), 2026-12-07 (accepted), 2026-12-09 (updated)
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
  DocTypeKey                 fixed technical key, e.g. 'purchaseOrder'; NEVER updated.
                             Used for ES field keys and filtered alias names; cached by code.
  DocTypeName                display name only (can be renamed, e.g. "PO")

Status                       one global, document-type-agnostic list
  StatusId        TINYINT PK   1 Draft, 2 Submitted, 3 Approved, ...
  Name                       display name only
                             Same meaning = same ID, so "all Approved documents" is one filter.

DocumentType_Status          which statuses each document type allows (configuration data)
  DocTypeId       INT FK -> DocumentType
  StatusId        TINYINT FK -> Status
  PK (DocTypeId, StatusId)   e.g. a PO can be Approved but never Paid

StakeholderType
  StakeholderTypeId TINYINT PK   1 Requester, 2 Approver, 3 Buyer, ...
  Name                           display name only

Supplier
  SupplierId      INT PK (IDENTITY)
  Name                       indexed as supplier.name; not unique (e.g. per branch)
  IsActive        BIT        0 = not usable on new documents

UoM                          unit of measure, defined per tenant
  UoMId           TINYINT PK   1 EA, 2 BOX, 3 L, ...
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
- Exactly one root per tree (filtered unique index on `ParentId IS NULL`).
- A node cannot be its own parent (CHECK).
- No loops: a trigger on each tree table walks up from the new parent and rejects any
  change that would put a node under its own descendant.

Lines store `UoMId` (not text). Addresses (`ShipToAddressId`, `BillToAddressId`) are plain
IDs for now; an Address table is future work.

Three separate tree tables (not one table with a tree type) so a foreign key can never point
to the wrong tree.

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
level are a single `term` filter on a top-level field, independent of stakeholder data.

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
- The indexer reads the document data and `RowVersion` **in the same query** (one snapshot)
  and uses `RowVersion` as the ES external version. Old data always carries an old version,
  so a late, retried or parallel write can never overwrite newer data.
- Clock-based versions were rejected: same-tick collisions, clocks moving backwards and
  clock differences between servers can all produce a lower version for a newer change.
- **Enforcement (no triggers):**
  - Prevent: all document writes go through one write path (`DocumentRepository.SaveAsync`).
  - Detect: a build test changes only a line and asserts `RowVersion` changed.
  - Recover: the index consistency checker (Phase 2) re-queues any mismatched document.
- **Deletes:** when `IsDeleted = 1`, the indexer deletes the document from ES (versioned
  with `RowVersion`). Search never shows deleted documents, so there is no `isDeleted`
  filter to forget. The indexer always re-reads current state from SQL, so a late old
  event finds `IsDeleted = 1` and deletes again instead of re-creating the document.
  Deleted documents remain in SQL; the MongoDB audit log records who deleted them.

### Search document (one per document, in the tenant's index)

```json
{
  "documentId": 3001,
  "documentCode": "PO-2026-000845",
  "docTypeId": 2,
  "documentName": "Dell laptops - Finance Dec batch",
  "status": 3,
  "currency": "INR",
  "totalAmount": 1121000.00,
  "createdOn": "2026-11-05T10:00:00Z",

  "creatorId": 10000000150,
  "creatorName": "Ravi Sharma",
  "stakeholders": [
    { "stakeholderId": 10000000205, "stakeholderTypeId": 2,
      "stakeholderTypeKey": 10000000205002 }
  ],

  "category": {
    "mapped": [{ "id": 12, "name": "Laptops" }],
    "path":   [{ "id": 1, "name": "Indirect" }, { "id": 5, "name": "IT" }, { "id": 12, "name": "Laptops" }]
  },
  "org":    { "mapped": [...], "path": [...] },
  "region": { "mapped": [...], "path": [...] },

  "supplier": { "id": 501, "name": "Dell India Pvt Ltd" },

  "linkedDocuments": {
    "contract":    [4501],
    "requisition": [2101, 2102]
  },

  "lines": [
    { "lineNumber": 1, "itemId": 9001, "description": "Dell Latitude 5450",
      "quantity": 10, "unitPrice": 95000.00, "lineAmount": 950000.00 }
  ]
}
```

**Mapping rules**
- One merged mapping for all document types; `docTypeId` distinguishes them.
- Same field name = same type in every document type.
- `dynamic: strict`: unknown fields are rejected. Default field limit (1000) is not raised.
- IDs -> `long` (`docTypeId` -> `integer`). Amounts, quantities -> numeric. Dates -> `date`.
  `currency` -> `keyword` (ISO exception).
- Names (`path.name`, `supplier.name`, `creatorName`, descriptions, clause text) -> `text` +
  `.keyword` subfield.
- Landing pages are served from one ES call: every field they display is in the search document.
- `stakeholders`, `lines`, `clauses` -> **plain `object`, not `nested`**.

**Stakeholders**
- `stakeholderId` (GlobalUserId): "documents where I am any stakeholder".
- `stakeholderTypeKey = stakeholderId x 1000 + stakeholderTypeId` (long): "documents where
  I am the Approver". Keeps the person + type pairing exact without `nested`.
  Computed by the indexer only; not stored in SQL. Multiplier 1000 covers every TINYINT value.
- `stakeholderTypeId`: for display and debugging; names come from `StakeholderType`.
- **Limit:** the key must fit a BIGINT, so TenantId <= 922,336 (tighter than the
  GlobalUserId limit in ADR-001).

**Linked documents**
- `linkedDocuments`: an object keyed by document type, each holding a `long` array of
  document IDs. Query: `linkedDocuments.contract = 4501`; "has any contract":
  `exists linkedDocuments.contract`.
- **One level, IDs only.** IDs never change, so a change to a linked document never forces
  reindexing of the documents that point to it (no fan-out). Details of a linked document are
  fetched by ID from the same tenant index; codes for display come from a lookup.
- Links are stored on the document that holds the reference (PO -> Contract, PO ->
  Requisition, GoodsReceipt -> PO, Invoice -> PO), filled from both header and line links.
  The referenced document does not store its back-links.
- Keys (`requisition`, `purchaseOrder`, `goodsReceipt`, `invoice`, `contract`) are fixed
  technical names stored in `DocumentType.DocTypeKey` (never updated). Display names
  (`DocTypeName`) can change without touching the mapping. Filtered alias names follow the
  same key: `{tenantAlias}_{docTypeKey}s` (e.g. `acme_purchaseorders`).

**Hierarchy fields**
- `mapped`: the nodes the document is actually mapped to.
- `path`: mapped nodes plus all their ancestors (no duplicates), built by walking `ParentId`.
- **Descendants are never stored.** See ADR-003 for how access uses `mapped` and `path`.

**User names**
- `creatorName` **is indexed** and searchable: anyone who can see a document may see who
  created it, and landing pages show it without an extra lookup. Filtering still uses
  `creatorId`. A user rename (CDC on the tenant's `User` table) triggers update-by-query
  on `creatorId`.
- Stakeholder names are **not indexed** (personal data). Stakeholder name search resolves
  names to IDs via the user directory first, then filters on `stakeholders.stakeholderId`.

**What is not indexed**
- Stakeholder names.
- Deleted documents.

## Options Considered

| Topic | Rejected | Reason |
|---|---|---|
| Lines, stakeholders, clauses | `nested` type | Each entry becomes a hidden Lucene document (a 50-line PO = 51 documents); slower queries and merges |
| Stakeholder pairing | Text key `"205\|2"` | Breaks the numeric filter rule; numeric key gives the same exact match |
| Hierarchy | Storing descendants | A node near the top of a 65,000+ node tree carries tens of thousands of IDs; every new node forces reindexing |
| Hierarchy | Single field with negative IDs for ancestors | Correct but implicit; hard to verify and review. Two explicit fields chosen |
| Hierarchy tables | One table with a tree type column | A foreign key could point to the wrong tree |
| Statuses | Separate status list per document type | "All Approved documents" would need a different ID per type; facets would not merge |
| Document type keys | C# enum / separate ES document-type table | Key kept in `DocumentType.DocTypeKey`: visible in SQL, one source; alias names follow a naming rule |
| Tree loops | Check only in application code | Any direct SQL update could create a loop; a trigger enforces it in the database |
| Header types | One master table per document type | One shared `DocumentSubType` covers all five |
| Line keys | (DocumentId, LineNumber) as the key | Links would need two columns and break on renumbering; `LineId` is one stable pointer |
| Line number column | `LineNo` | `LINENO` is a reserved word in SQL Server; `LineNumber` used instead |
| IDs | `keyword` | Project convention: all filter IDs are numeric |
| Stakeholder names | Indexed | Personal data in the index; rename forces reindex |
| Creator name | Not indexed, looked up per page | Landing pages should need one ES call only |
| Linked documents | Copying fields of linked documents (one or more levels) | Every change to a contract would reindex all its POs (fan-out) |
| Version for ES | Timestamp (`ModifiedOn` / C# time) | Same-tick collisions, clocks moving back, server clock differences |
| Deleted documents | Keep in ES with `isDeleted` flag | One forgotten filter shows deleted documents |

## Consequences

**Positive**
- One query searches all document types; per-type filtered aliases for type-specific screens.
- Access filters are simple `term` / `terms` queries on numeric fields.
- Index stays small: no descendants, no nested documents, no deleted documents, and no
  personal data apart from the creator name.
- Landing pages need one ES call.
- Versions always increase with the data they carry, at any indexer scale.

**Negative / accepted trade-offs**
- **Plain objects lose correlation between fields of the same entry.** "Item 9001 *with*
  quantity > 5 in the same line" can match across lines. Such combined line-level filters are
  not supported. If one becomes necessary, in order of preference: a precomputed key (as with
  `stakeholderTypeKey`) -> child documents (e.g. lines as separate documents) -> `nested` on
  that field only. Mapping changes go through a versioned index + alias swap.
- **The touch rule must be followed by every write path.** Enforced by one write path, a
  build test and the consistency checker.
- **Creator name in the index** is personal data; a user rename requires update-by-query
  on `creatorId` (renames are rare).
- **Renaming a category / org / region node** requires update-by-query on documents with that ID.
- **Moving a node** to a new parent requires rebuilding `path` for documents under it.
- Relevance statistics are shared across document types within a tenant's index.

## Future Work
- Line splits (cost-centre allocation under lines).
- Attachments as separate child documents in the tenant index, with access fields copied from
  the parent, so large extracted text is never reindexed on parent updates.
- Custom attributes per tenant without mapping explosion (`flattened` type or nested
  key/value pattern).
- Per-tenant search tuning (synonyms, boosts, analyzers).
- Per-tenant display names for document types and statuses.
