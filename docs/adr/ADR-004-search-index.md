# ADR-004: Search Index and Global Search

- **Status:** Accepted
- **Date:** 2026-12-10 (split out of ADR-002 and ADR-003; decisions from the ES mapping session); 2026-12-11 (example values, node moves); 2026-12-12 (tree shape contract); 2026-12-17 (document builder, ownership of read procedures, bulk load); 2026-12-24 (search API)
- **Decider:** Manas Khande

## Context

ADR-002 defines the SQL document model and the touch rule; ADR-003 defines who may see a
document. This ADR decides how a document is shaped in Elasticsearch and how users search
across all document types.

Prior production experience shapes it: dynamically created fields (including custom
attributes and field names containing dots) caused a mapping explosion during a major
version upgrade, and the removal of mapping types in a later upgrade required merging
per-type mappings into one mapping with filtered aliases. Hence: no automatic fields, one
merged mapping, every searchable field chosen on purpose.

The field-by-field mapping is `es/tenant-template/index_v1.json` (same for every tenant).
Index, alias and snapshot operations are in ADR-001.

## Decision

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
    "documentCode": "PO-2026-000041",
    "docTypeId": 2,
    "documentName": "Laptops and bags for new joiners",
    "statusId": 5, "statusName": "Sent to Supplier",
    "subTypeId": 1, "subTypeName": "Standard",
    "creatorId": 10000000012, "creatorName": "Amit Kulkarni",
    "modifiedBy": 10000000012, "modifiedByName": "Amit Kulkarni",
    "currency": "USD",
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
  `text` + `.keyword` with a lowercase normalizer: `"000123"` finds `PO-2026-000123` through the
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
- Query-time boosts per field are defined under Global search below.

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
  (ADR-002, change tracking).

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
- **Tree shape contract:** every tree field, built-in or custom, global or document-type
  specific (e.g. a future `contract.costCentre`), is indexed as
  `{ mapped: [{id, name}], pathIds: [...] }`. The access compiler supports only this shape, so a
  new tree is a mapping update + a `RuleAttribute` row + `DocumentTypeSetting` rows: big work for
  the product team, no change to the access-control code.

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

### Global search

```
User types "test"
  -> ONE ES call on the tenant alias:
       query:  multi_match on the boosted fields + allText
       filter: the user's access filter (always)
       aggs:   terms on document.docTypeId   (count per document type)
  -> API turns docTypeIds into names from the cached master
  -> UI: Purchase Orders (12) · Invoices (5) · Contracts (2)
  -> click -> that type's landing page (same query on the filtered alias, e.g. acme_invoices)
```

- **Counts respect access.** The access filter is in the same query as the aggregation, so a
  count never includes documents the user cannot open (a count of hidden documents is itself
  a leak; ADR-003).
- **Fields and boosts** are listed one by one (no wildcards) in a tenant table, cached per
  tenant (`boosts:{tenantId}`, invalidated via CDC like the rules):

```
SearchFieldBoost        (tenant DB)
  SearchFieldId  INT PK
  FieldKey       ES field path, unique (e.g. 'document.documentName')
  Boost          DECIMAL(6,2)
  IsActive       BIT
  CreatedOn, ModifiedOn
```

| Field | Boost |
|---|---|
| `document.documentCode` | 50 |
| `document.documentName` | 50 |
| `invoice.supplierInvoiceNumber` | 50 |
| `goodsReceipt.deliveryNoteNumber` | 40 |
| `requisition.justification` | 30 |
| `requisition.lines.description` | 30 |
| `purchaseOrder.lines.description` | 30 |
| `goodsReceipt.lines.description` | 30 |
| `invoice.lines.description` | 30 |
| `document.creatorName` | 25 |
| `document.supplier.name` | 25 |
| `document.modifiedByName` | 10 |
| `allText` (catch-all) | 1 |

- The table is **owned by development teams** (changed through releases, not a tenant UI).
  A row means "search this field": adding a field that holds hidden data would expose it
  through search, so changes go through normal code review. There is no runtime check.
- Boosts are query-time settings: changing them needs no reindex. Exact values are tuned later.
- Default rows are seeded from the tenant template (`006_tenant_settings.sql` creates the table,
  `007_reference_data.sql` inserts the 13 rows). The database rejects wildcards and spaces in
  `FieldKey` (CHECK).

### Search API (2026-12-24)

`POST /api/search` serves lists and global search with one Elasticsearch call; `GET /api/documents/{id}/access`
is the document-open check (ADR-003). `SearchQueryBuilder` is the only code that builds these queries, and it
cannot be called without the user's access results.

- **One combined access filter:** (type 1 AND its rule) OR (type 2 AND its rule) ... Each rule is tied to its own
  document type, so a PO rule can never let an invoice through. A blocked type is left out and returned with
  `available: false` and no count.
- **Chosen document types go in `post_filter`**, after counting, so the other types keep their counts when the
  user opens one type. Access and field filters stay in `query.bool.filter`, so counts respect them.
- **All words must match** (`operator: and`). With "or", a full code such as `PO-2026-000041` would match every
  document containing "PO" or "2026".
- **Filters are an allow-list:** type, status, supplier, creator, creation date, amount. An unknown field or an
  empty list is an error (400), never ignored: a misspelled filter must not return more.
- **Sorting:** relevance with text, newest modified without; the document ID breaks ties. More sort options: open.
- **Paging:** 25 per page, at most 100, only the first 10,000 results.
- **Partial results are refused:** if Elasticsearch cannot answer completely, the API returns 503.

### Building the search document (2026-12-17)

One builder (`Core/Search/SearchDocBuilder`) turns SQL data into search documents. The bulk load uses
it now; live sync will use the same code.

```
platform's builder
  1. dbo.Document_GetForSearch     creator, stakeholders, trees, RowVersion   (one call per batch)
  2. the type's class + procedure  its own object, supplier, sub-type, links  (one call per type)
  3. tree paths                    ancestors of the mapped nodes
  4. document = 1 + 3 + supplier, sub-type and links from 2;  {docTypeKey} = the type's own object
```

- **Strategy pattern:** one class per document type (`ISearchDocSource`), found by `DocTypeId` in a lookup
  list. The builder never names a type, so a new type changes no platform code.
- **Ownership:** `Document_GetForSearch` belongs to the Core Platform and Search teams; each
  `{Type}_GetForSearch` belongs to its product team. A change to the common procedure is accepted only
  if it helps more than one document type (security fixes excepted).
- **The platform makes both calls.** A team's class never calls the common procedure and never sees the
  `document` object, so no team can forget or overwrite the fields that decide who can see a document.
  Teams return supplier, sub-type and links in one fixed format; the platform places them.
- **No access fields, no entry to this index.** A type outside the `Document` tables (e.g. suppliers) says
  `UsesDocumentData = false` and supplies creator, people and trees itself, in the same shape, so the same
  rules work. Types with their own access design (users, pending tasks) get their own index, indexer and
  API, and never appear in global search.
- **Reading:** set-based, one call per batch, never one per document. All calls of a batch run in one
  SNAPSHOT transaction, so header, lines and `RowVersion` belong to the same moment.
- **Tree paths:** only parent IDs are kept in memory (4 bytes per node, about 0.3 MB for 70,000 nodes);
  node names come from SQL, because names can change and parents cannot. An unknown node reloads the tree
  once; if it is still unknown the batch stops. A path is never guessed.
  For a large multi-tenant service, the same interface (`ITreePaths`) can be backed by Redis, falling back
  to SQL + memory when Redis is down, with one load per tenant at a time.

### Bulk load (2026-12-17)

`SearchLoader load <tenant database>`: create the next version (`acme_v1`, `acme_v2`, ...) with refresh off ->
load in batches of 1,000, at most 4 in parallel -> compare counts per type with SQL -> switch all aliases in
one atomic call. The alias moves only if every count matches.
- **No resume.** A failed load is run again from the start: nobody uses the index before the alias moves.
- The limits on batch size and parallel batches protect the process: documents in flight, not trees, are
  what can exhaust memory. Migrations run as a separate process from live sync.
- `RowVersion` is the external version. A later `_reindex` (version upgrade, new mapping) must keep it
  (`version_type: external`); otherwise versions restart at 1 and an old event could overwrite newer data.

**Measured (Acme, 1,000,191 documents, local machine):** 3 min 57 s, 2.2 GB, all counts equal to SQL.
Category tree: 8.5 IDs per document, against 523 if descendants were stored (62 times more). The total
in the index (8,481,077) equals an independent SQL calculation.

**Open points**
- Plain word matching: "laptop" does not find "Laptops". Stemming needs a new index (Phase 2 or later).
- `_update_by_query` (name-change rule) raises the document version by itself, which can collide with
  `RowVersion`. Decide with the live-sync design; alternative: rebuild the affected documents.

## Options Considered

| Topic | Rejected | Reason |
|---|---|---|
| Lines, stakeholders, clauses | `nested` type | Each entry becomes a hidden Lucene document (a 50-line PO = 51 documents); slower queries and merges |
| Stakeholder pairing | Text key `"205\|2"` | Breaks the numeric filter rule; numeric key gives the same exact match |
| Hierarchy | Storing descendants | A node near the top of a 65,000+ node tree carries tens of thousands of IDs; every new node forces reindexing |
| Hierarchy | Single field with negative IDs for ancestors | Correct but implicit; hard to verify and review. Two explicit fields chosen |
| IDs | `keyword` | Project convention: all filter IDs are numeric |
| Stakeholder names | Indexed and searchable | Searching people is done with a user picker + `stakeholders.id` filter (exact); names in search add noise; a rename would reindex thousands of documents. Kept view-only instead |
| Creator name | Not indexed, looked up per page | Landing pages should need one ES call only |
| Linked documents | Copying fields of linked documents (one or more levels) | Every change to a contract would reindex all its POs (fan-out). Exception: a few stable fields from the direct parent (supplier, PO line item / description), kept fresh by touching dependents |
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
| Reading SQL | One JOIN over all tables | Rows multiply (20 lines x 4 people x 3 categories = 240 rows instead of 29) |
| Common procedure | Called inside each team's procedure | A team could skip or change the access fields |
| Links | A shared `Document_Link` table | The same link stored twice; the two copies could drift apart |
| Tree paths | Recursive SQL for every batch | Repeats the same work on the server that users are busy on |
| Search boosts | A tenant-editable setting | Boost rows decide which fields are searched; kept with development teams |

## Consequences

**Positive**
- One query searches all document types; per-type filtered aliases for type-specific screens.
- Access filters are simple `term` / `terms` queries on numeric fields.
- Landing pages and global search need one ES call each.
- Index stays small: no descendants, no nested documents, no deleted documents; personal data
  limited to user names (creator and modifier searchable, stakeholder names view-only).
- Clear ownership in the data itself: `document` (platform) vs type objects (product teams).
- Mapping problems fail loudly at indexing time instead of growing the mapping silently.

**Negative / accepted trade-offs**
- **Plain objects lose correlation between fields of the same entry.** "Item 501 *with*
  quantity > 5 in the same line" can match across lines. Such combined line-level filters are
  not supported. If one becomes necessary, in order of preference: a precomputed key (as with
  `stakeholders.typeKey`) -> child documents (e.g. lines as separate documents) -> `nested` on
  that field only. Mapping changes go through a versioned index + alias swap (ADR-001).
- **User names in the index** (`creatorName`, `modifiedByName`, view-only stakeholder names)
  are personal data. A rename requires update-by-query for creator / modifier names;
  view-only names may stay stale.
- **Renaming a master value or tree node** (status, sub-type, supplier, item, category /
  organisation / region) requires update-by-query on documents with that ID.
- **Node moves are not supported** (Phase 1): a node's parent is fixed after creation, so
  `pathIds` never go stale. Supporting moves later means rebuilding `pathIds` (update-by-query)
  for every document under the moved node.
- **Frequently updated documents** are re-indexed often: a contract's `spendToDate`, a PO's
  received / invoiced quantities, and every touch of a dependent (ADR-002).
- **Adding a field is a deliberate step** for product teams (mapping update before release);
  a forgotten mapping makes indexing of that type fail loudly.
- Relevance statistics are shared across document types within a tenant's index.
- Boost rows are trusted to code review: a row for a hidden field would make it searchable.

## Future Work
- Attachments as separate child documents in the tenant index, with access fields copied from
  the parent, so large extracted text is never reindexed on parent updates.
- Custom attributes per tenant without mapping explosion: a `nested` array
  `{ attributeId, valueKeyword, valueLong, valueDecimal, valueDate }` in a bounded zone of the
  mapping, attribute names in a SQL registry (so renames need no reindex and dotted names such
  as `how.many.pets` never become field paths), a per-document cap enforced by the
  application. Few tenants need it, so only their indexes carry the nested documents.
- Autocomplete, stemming and synonyms (analyzer work in a later phase; needs a new index +
  alias swap).
- Indexer error handling: transient errors retried, permanent errors (e.g. strict mapping)
  sent to a dead-letter queue with an alert (to be designed with the indexer).
