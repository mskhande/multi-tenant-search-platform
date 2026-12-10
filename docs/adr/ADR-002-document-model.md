# ADR-002: Document Model and Search Index Design

- **Status:** Accepted
- **Date:** 2026-12-06 (proposed), 2026-12-07 (accepted), 2026-12-09, 2026-12-10 (updated)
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
- **Deletes:** when `IsDeleted = 1`, the indexer deletes the document from ES (versioned
  with `RowVersion`). Search never shows deleted documents, so there is no `isDeleted`
  filter to forget. The indexer always re-reads current state from SQL, so a late old
  event finds `IsDeleted = 1` and deletes again instead of re-creating the document.
  Deleted documents remain in SQL; the MongoDB audit log records who deleted them.

### Search document (one per document, in the tenant's index)

The search document is shaped for search, not copied from SQL. It has three parts:

| Part | Owner | Content |
|---|---|---|
| `document` | Search platform | Common fields, supplier, stakeholders, the three trees, linked documents |
| `requisition` / `purchaseOrder` / `goodsReceipt` / `invoice` / `contract` | Product team of that type | Header fields, lines (and clauses), workflow fields |
| `allText` | Search platform | Catch-all search field, filled only by `copy_to` (never sent by the indexer) |

The object key of each type is its `DocTypeKey`. A document carries only its own type object.
The full mapping is `es/tenant-template/index_v1.json`.

```json
{
  "document": {
    "documentId": 2001,
    "documentCode": "PO-2026-00041",
    "docTypeId": 2,
    "documentName": "Laptops and bags for new joiners",
    "statusId": 5, "statusName": "Sent to Supplier",
    "subTypeId": 1, "subTypeName": "Standard",
    "creatorId": 10000000012, "creatorName": "Amit Kulkarni",
    "modifiedBy": 10000000012, "modifiedByName": "Amit Kulkarni",
    "currency": "INR",
    "totalAmount": 287920.0000,
    "revisionNo": 0,
    "createdOn": "2026-12-03T08:00:00Z",
    "modifiedOn": "2026-12-08T12:30:00Z",

    "supplier": { "id": 31, "name": "Dell Technologies India" },

    "stakeholders": [
      { "id": 10000000012, "typeId": 3, "typeKey": 10000000012003,
        "name": "Amit Kulkarni", "typeName": "Buyer" },
      { "id": 10000000005, "typeId": 1, "typeKey": 10000000005001,
        "name": "John Smith", "typeName": "Requester" }
    ],

    "category":     { "mapped": [ { "id": 42, "name": "Laptops" }, { "id": 57, "name": "Accessories" } ],
                      "pathIds": [1, 7, 42, 57] },
    "organisation": { "mapped": [ { "id": 12, "name": "IT Department" } ], "pathIds": [1, 3, 12] },
    "region":       { "mapped": [ { "id": 21, "name": "Mumbai" } ],        "pathIds": [1, 4, 21] },

    "linkedDocuments": { "contract": [4501], "requisition": [1017] }
  },

  "purchaseOrder": {
    "orderDate": "2026-12-03",
    "requiredByDate": "2026-12-20",
    "paymentTerms": "Net 45",
    "subTotal": 244000.0000,
    "taxAmount": 43920.0000,
    "lines": [
      { "lineId": 8801, "lineNumber": 1, "requisitionLineId": 3301, "contractLineId": 701,
        "item": { "id": 501, "name": "Dell Latitude 5450" },
        "description": "14-inch laptop, 16 GB RAM",
        "categoryId": 42, "quantity": 5.0000, "uomId": 1,
        "unitPrice": 45000.0000, "lineAmount": 225000.0000,
        "receivedQuantity": 5.0000, "invoicedQuantity": 0.0000, "lineStatus": 2 }
    ]
  }
}
```

**Mapping rules**
- One merged mapping for all document types; `document.docTypeId` distinguishes them.
- Same field name = same type in every document type.
- **`dynamic: strict` everywhere** (top level, `document`, every type object). An unknown field
  rejects the whole document; the indexer logs the document, tenant and field name
  (error handling: indexer design, Phase 2). Default field limit (1000) is not raised;
  v1 has 132 fields.
- **New fields are added on purpose:** a product team adds fields to its own object by updating
  the mapping (put-mapping; non-breaking, no reindex) as part of its own release. ES never
  creates fields by itself and never guesses types.
- IDs -> `long`. Workflow statuses inside documents (`matchStatus`, `lineStatus`, ...) -> `byte`.
  `lineNumber`, `noticePeriodDays` -> `short`. `revisionNo` -> `integer`.
- Money and quantities -> `scaled_float` (factor 10000): exact to 4 decimals, like
  `DECIMAL(19,4)`. Maximum about 922 trillion per value.
- Business dates -> `date`, format `yyyy-MM-dd`. `createdOn` / `modifiedOn` -> `date` (ISO, UTC).
- `currency` -> `keyword` (ISO exception).
- **Names** (`documentName`, `statusName`, `creatorName`, `supplier.name`, `mapped.name`,
  `item.name`, ...) -> `text` + `.keyword` (sorting, facets).
- **Codes** (`documentCode`, `supplierInvoiceNumber`, `deliveryNoteNumber`, `clauseCode`) ->
  `text` + `.keyword` with a lowercase normalizer: `"00123"` finds `PO-2026-00123` through the
  text field; `documentCode.keyword` gives exact, case-insensitive matches.
- Long free text (`justification`, line `description`, `rejectionReason`, clause `title`) ->
  `text`. `clauseText` -> its own `text` field, not copied to `allText` (long legal text would
  dilute relevance).
- **View-only fields** (stakeholder `name` / `typeName`, `requester.name`, `receivedBy.name`)
  -> `keyword` with `index: false` and `doc_values: false`: visible in `_source` for
  diagnostics, not searchable, no index cost.
- `stakeholders`, `lines`, `clauses` -> **plain `object`, not `nested`**.
- Landing pages are served from one ES call: every field they display is in the search document.
- `_source` is never disabled (`_reindex` depends on it).

**allText and global search**
- `allText` is filled by `copy_to` and is **opt-in**: only fields explicitly marked go in.
  A new field is never searchable by accident (a hidden field copied into `allText` would leak
  through search even if the UI never shows it).
- In `allText`: codes, names (document, status, sub-type, creator, modifier, supplier, tree
  nodes, items), currency, descriptions, justification, rejection reason, clause code and title.
- Not in `allText`: IDs, amounts, dates, statuses, view-only names, `clauseText`.
- Removing a field from `allText` needs a new index + reindex + alias swap (ADR-001).
- Query-time boosts per field are defined in ADR-003.

**Stakeholders**
- `stakeholders.id` (GlobalUserId): "documents where I am any stakeholder".
- `stakeholders.typeKey = id x 1000 + typeId` (long): "documents where I am the Approver".
  Keeps the person + type pairing exact without `nested`. Computed by the indexer only; not
  stored in SQL. Multiplier 1000 covers every TINYINT value.
- `stakeholders.typeId`: for display and debugging.
- `stakeholders.name` / `typeName`: **view-only** (diagnostics: an engineer sees who the IDs
  are). Not searchable, not in `allText`. **May go stale** after a rename: the ID is the truth,
  and no reindex is done for these names.
- `ApprovalSequence` is not indexed. Approval progress (e.g. who must approve now) is workflow
  data; if a product team needs it in search, it goes in that type's own object (ADR-003).
- **Limit:** the key must fit a BIGINT, so TenantId <= 922,336 (tighter than the
  GlobalUserId limit in ADR-001).

**Supplier**
- `document.supplier { id, name }` for Contract, PurchaseOrder and Invoice (from their headers)
  and GoodsReceipt (taken from its PO by the indexer). Requisitions have no supplier (only a
  suggestion per line), so the field is left out.
- One root-level field gives "everything for Supplier X" across types.

**Linked documents**
- `linkedDocuments`: an object keyed by `DocTypeKey`, each holding a `long` array of document
  IDs. Query: `document.linkedDocuments.contract = 4501`; "has any contract":
  `exists document.linkedDocuments.contract`.
- **One level, IDs only.** Details of a linked document are fetched by ID from the same tenant
  index; codes for display come from a lookup.
- Links are stored on the document that holds the reference (PO -> Contract, PO ->
  Requisition, GoodsReceipt -> PO, Invoice -> PO), filled from both header and line links
  (e.g. a PO's `requisition` link comes from its lines' `RequisitionLineId`). The referenced
  document does not store its back-links (same direction as a SQL foreign key).
- Keys: `requisition`, `purchaseOrder`, `goodsReceipt`, `invoice`, `contract`, the fixed
  technical names in `DocumentType.DocTypeKey` (never updated). Display names
  (`DocTypeName`) can change without touching the mapping.

**Derived fields (copied by the indexer from a directly linked document)**
- GoodsReceipt: `supplier` from its PO; each line's `item` and `description` from its PO line.
- Invoice: each line's `item` from its PO line (`null` for non-PO invoices). The invoice keeps
  its own `description` (the supplier's wording).
- Kept small and one level deep. Freshness is guaranteed by the extended touch rule
  (see Change tracking).

**Hierarchy fields**
```json
"category": { "mapped": [ { "id": 42, "name": "Laptops" } ], "pathIds": [1, 7, 42] }
```
- `mapped`: the nodes the document is actually mapped to, with names (searchable, in `allText`).
- `pathIds`: mapped nodes plus all their ancestors, **IDs only, no duplicates**, built by
  walking `ParentId`. Used only for access matching. Ancestor names are not stored (a breadcrumb
  is built from the cached tree), so a search for an ancestor name does not find the document;
  filters by ancestor still work through `pathIds`.
- With several mapped nodes, access is **ANY**: a grant on any one of them (or an ancestor)
  is enough.
- **Descendants are never stored.** See ADR-003 for how access uses `mapped` and `pathIds`.

**Names that come from masters or users**
- `creatorName`, `modifiedByName`, `statusName`, `subTypeName`, `supplier.name`,
  `mapped.name`, `item.name` are indexed and searchable. Filtering and facets always use the
  IDs; the API turns IDs into display names from cached masters.
- **Name-change rule:** a rename in SQL -> CDC -> update-by-query on the documents with that ID.
  Exception: view-only names (stakeholders, requester, receiver) are allowed to go stale.
- `docTypeName` is not indexed (global search counts per type come from `docTypeId`).

**What is not indexed**
- Deleted documents.
- `IsDeleted`, `RowVersion` (it is the ES `_version`), ship-to / bill-to address IDs,
  `ApprovalSequence`, ancestor names, `docTypeName`.
- Workflow status names (they have no master table; IDs only).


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
| Stakeholder names | Indexed and searchable | Searching people is done with a user picker + `stakeholders.id` filter (exact); names in search add noise; a rename would reindex thousands of documents. Kept view-only instead |
| Creator name | Not indexed, looked up per page | Landing pages should need one ES call only |
| Linked documents | Copying fields of linked documents (one or more levels) | Every change to a contract would reindex all its POs (fan-out). Exception: a few stable fields from the direct parent (supplier, PO line item / description), kept fresh by touching dependents |
| Version for ES | Timestamp (`ModifiedOn` / C# time) | Same-tick collisions, clocks moving back, server clock differences |
| Deleted documents | Keep in ES with `isDeleted` flag | One forgotten filter shows deleted documents |
| Unknown fields | `dynamic: true` (+ dynamic templates) | ES guesses types from the first value (a whole-number amount becomes `long` and later decimals are truncated), typos become permanent fields, dotted names expand into objects: the mapping explosion seen in production. Typed C# serialization does not prevent these |
| Unknown fields | `dynamic: false` / `runtime` | `false` is silent (data stored but not searchable, bugs unnoticed); `runtime` is slower to query. Strict + team-owned explicit mapping chosen |
| Common fields | Flat at the top level | A `document` object makes platform vs product-team ownership visible and lets each part be reviewed separately |
| Global search | One catch-all field only | Fields inside `allText` cannot be boosted separately; boosted fields + `allText` combined |
| Global search fields | Wildcards (`*.lines.description`) | A wildcard silently picks up future fields, including ones never meant to be searchable |
| `allText` | Every text field copied by default | A hidden field would become searchable; opt-in instead |
| Codes | `keyword` only | Users often type only the tail of a code (`00123`) |
| Money | `double` | Rounding errors; `scaled_float` is exact to 4 decimals |
| Hierarchy path | `path: [{id, name}]` | Ancestor names are display-only and would need reindexing on every ancestor rename; `pathIds` only |
| Approval order | Index `ApprovalSequence` | Pairing person + sequence needs `nested`; approval progress is workflow data owned by product teams |

## Consequences

**Positive**
- One query searches all document types; per-type filtered aliases for type-specific screens.
- Access filters are simple `term` / `terms` queries on numeric fields.
- Index stays small: no descendants, no nested documents, no deleted documents; personal data
  limited to user names (creator and modifier searchable, stakeholder names view-only).
- Clear ownership in the data itself: `document` (platform) vs type objects (product teams).
- Landing pages need one ES call.
- Versions always increase with the data they carry, at any indexer scale.

**Negative / accepted trade-offs**
- **Plain objects lose correlation between fields of the same entry.** "Item 9001 *with*
  quantity > 5 in the same line" can match across lines. Such combined line-level filters are
  not supported. If one becomes necessary, in order of preference: a precomputed key (as with
  `stakeholders.typeKey`) -> child documents (e.g. lines as separate documents) -> `nested` on
  that field only. Mapping changes go through a versioned index + alias swap.
- **The touch rule must be followed by every write path.** Enforced by one write path, a
  build test and the consistency checker.
- **User names in the index** (`creatorName`, `modifiedByName`, view-only stakeholder names)
  are personal data. A rename requires update-by-query for creator / modifier names;
  view-only names may stay stale.
- **Renaming a master value or tree node** (status, sub-type, supplier, item, category /
  organisation / region) requires update-by-query on documents with that ID.
- **Moving a node** to a new parent requires rebuilding `pathIds` for documents under it.
- **Frequently updated documents** are re-indexed often: a contract's `spendToDate`, a PO's
  received / invoiced quantities, and every touch of a dependent.
- **Adding a field is a deliberate step** for product teams (mapping update before release);
  a forgotten mapping makes indexing of that type fail loudly instead of silently.
- Relevance statistics are shared across document types within a tenant's index.

## Future Work
- Line splits (cost-centre allocation under lines).
- Attachments as separate child documents in the tenant index, with access fields copied from
  the parent, so large extracted text is never reindexed on parent updates.
- Custom attributes per tenant without mapping explosion: a `nested` array
  `{ attributeId, valueKeyword, valueLong, valueDecimal, valueDate }` in a bounded zone of the
  mapping, attribute names in a SQL registry (so renames need no reindex and dotted names such
  as `how.many.pets` never become field paths), a per-document cap enforced by the
  application. Few tenants need it, so only their indexes carry the nested documents.
- Autocomplete, stemming and synonyms (analyzer work in a later phase; needs a new index +
  alias swap). Field boosts are already per tenant (ADR-003).
- Per-tenant display names for document types and statuses.
