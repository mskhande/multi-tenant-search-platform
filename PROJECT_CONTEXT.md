# PROJECT_CONTEXT.md

> Paste this file at the start of any AI chat (Claude, Gemini, DeepSeek) before asking for help.
> Update the "Plan & Progress" and "Session Log" sections at the end of every work session.
> Design details live in `/docs/adr` (ADR-001 to ADR-004, Accepted). Read them before changing the design.

## 1. Project Summary
**Name (working):** Multi-Tenant Search & Access Control Platform
**Owner:** Manas Khande
**Repo:** https://github.com/mskhande/multi-tenant-search-platform
**Goal:** Open-source portfolio project showing Principal-level design of multi-tenant search,
data sync and data access control in a SaaS setting.
**Domain:** Procure-to-Pay (P2P): Requisition, Purchase Order, Goods Receipt, Invoice, Contract.
**Timeline:** ~2–3 hours/day, 5–6 days/week. Phase 1 target: before course starts (Jan 2027).
Full scope ~6–8 weeks + ~1 week UI.

## 2. Tech Stack (decided — do not change without updating this file)
| Layer | Technology |
|---|---|
| Backend | .NET 10, C#, ASP.NET Core Web API |
| System of record | SQL Server 2022 Developer (Docker) |
| Search | Elasticsearch 9.3.2 + Kibana (free/basic license) |
| Change capture | Debezium (SQL Server CDC connector) |
| Message queue | Redpanda (Kafka-compatible) |
| NoSQL | MongoDB — audit log |
| Cache | Redis — rules (per tenant) + evaluated access filters (per user) |
| Load testing | k6 |
| UI (Phase 3) | Blazor + MudBlazor |
| Runtime | Docker Compose (local only, no cloud) |
| SQL tool | VS Code "SQL Server (mssql)" extension (run query: Ctrl+Shift+E; pick the database in the status bar) — SSMS also fine |

## 3. Architecture (target)
```
Client → .NET Web API ──(writes)──> Tenant DB (one per tenant)
              │                         │ CDC
              │                         ▼
              │                 Debezium → Redpanda → .NET Indexer → Tenant's ES index
              │
              ├──(tenant lookup)──> TenantConfig DB (cached; encrypted credentials)
              ├──(search + access filter)──> Elasticsearch (tenant alias)
              ├──(rules, access filters)──> Redis
              └──(audit events)──> MongoDB
```

## 4. Key Design Decisions (summary — full detail in ADRs)
**ADR-001 Tenancy model**
- Never more than one tenant's data in the same database or index.
- SQL: database per tenant (`Tenant_Acme`, `Tenant_Globex`). `TenantConfig` DB holds:
  `Tenant` (TenantId, Name, DbServerId, DatabaseName, SearchClusterId, SearchIndexAlias, Status),
  `DbServer` and `SearchCluster` (host/endpoint, plain Username, PasswordEncrypted),
  `UserLogin` (GlobalUserId PK, Email unique, TenantId computed + FK, IsActive).
- **GlobalUserId = TenantId × 10^10 + UserId** (BIGINT). UserId from a SEQUENCE in the tenant DB.
  Stored in both `UserLogin` and the tenant `User` table (set once, for support). One `UserKey`
  helper builds/splits it. Every request checks token tenantId = GlobalUserId / 10^10.
- User creation: email free? → next UserId → insert User (Pending) → insert UserLogin → Active.
  The tenant always comes from the caller's token, never the request body; only the
  provisioning (tenant creation) tool sets a TenantId explicitly.
- Two switches: `Tenant.Status` and `UserLogin.IsActive`; if UserLogin or the tenant `User`
  table says inactive → deny. User creation: User (IsActive 0) → UserLogin → IsActive 1. No status on DbServer / SearchCluster.
- Credentials: AES-GCM encrypted passwords, one common key, key-version byte. Rotation =
  update row + clear cache + rebuild client (no restart). Ops console tool (set/get/decrypt),
  reveals audited. `.env` holds only 2 bootstrap secrets: `ENCRYPTION_KEY`, TenantConfig connection.
- A heavy tenant moves to a dedicated SQL server / ES cluster by config only.
- ES: one index per tenant for all document types. `acme_v1` → alias `acme`;
  filtered aliases per type on `docTypeId`, named `{tenantAlias}_{lowercase(DocTypeKey)}s`
  (`acme_purchaseorders`, ...). Local: 1 shard / 0 replicas, refresh 1 s (off during bulk load).
  Changes needing a new index → `acme_v2` + reindex + atomic swap of all aliases.
- Production note (documented, not built): regular tenants 1 replica + daily snapshots;
  critical tenants dedicated cluster, 2 replicas across zones + hourly snapshots; blob in
  another region, 30-day retention; recovery = restore + replay from SQL/CDC.
- Accepted trade-off: one credential per server/cluster shared by its tenants.
  Future: per-tenant scoped ES API keys.

**ADR-002 Document model**
- Master tables: `DocumentType` (DocTypeId, **DocTypeKey** fixed technical key, DocTypeName display),
  global `Status` + `DocumentType_Status` (allowed statuses per type), `StakeholderType`,
  `Activity`, `UoM`, `Supplier` (IsActive), `Item` (CategoryId, UoMId, IsActive).
- Three tree tables `Category` / `Organisation` / `Region` (CategoryId/OrgId/RegionId, ParentId,
  Name unique among siblings, IsActive). DB-enforced: one root, no self-parent, no loops (trigger).
- Common tables: `Document` (CreatorId = GlobalUserId, RowVersion), `Document_Stakeholder`
  (StakeholderId = GlobalUserId, StakeholderTypeId), `Document_Category/_Organisation/_Region`.
- 5 document types: header (PK = DocumentId) + lines; Contract also has `ContractClause`.
- **Touch rule:** every change to a document updates its `Document` row in the same transaction;
  `RowVersion` (read with the data) is the ES external version. Enforced by one write path +
  build test + consistency checker. `ModifiedOn` (UTC, set by SQL) is for people.
- Deleted documents are removed from ES (versioned delete).

- **Touch rule extended: touch yourself and your dependents** in the same transaction
  (derived fields stay fresh atomically).

**ADR-003 Access control**
- Visibility only. Approval/amount limits belong to document workflows.
- Platform boundary: search platform owns lists, search, filters, sorting, relevance and the
  document-open access check; product teams own detail pages and their data.
- Users get activities (access levels) directly. Roles are templates at user creation only.
  All user references in the tenant DB use GlobalUserId. `User.IsActive` (no workflow status).
- `AccessRule` (DocTypeId, Priority 1,2,3…, IsDefault, Expression) + `AccessRule_Activity`
  (MustHave 1 = needs ANY, 0 = must have NONE). First matching rule wins → default rule
  (optional, product team's choice) → otherwise deny. `vw_AccessRule` = readable view.
- `RuleAttribute`: every token (built-in + custom): Kind UserRef / Tree / FixedValue
  (Operator ==, !=, >, <…; CompareValue, IsArray). ES is the source of truth; product teams
  choose the field. Phase 1 builds built-in tokens only.
- `DocumentTypeSetting` rows (DocTypeId, RuleAttributeId, Direction Down/Both); Tree attributes
  only (composite FK). One service (rule engine + access control), 2-level cache; a user is
  evaluated for all doc types at first call. Token = identity only.
- Missing mapping or grant → that part fails (deny). One root per tree (filtered unique index);
  admin = grants on the three roots.
- **Rules run only in Elasticsearch** (one compiler). Document-open check = `ids` + access
  filter in ES; skipped right after creation. No SQL compiler, no equivalence tests.
- User status checked at login and on every cache miss; deactivation clears the user's cache
  via CDC → next request 401.
- Cache: `rules:{tenantId}` (TTL 60 min) + hash `dac:{tenantId}` → `{globalUserId}` (TTL 15 min);
  invalidated via CDC.
- **No bypass in the API**; admin/ops tools use a separate path + credential, audited.
- Global search counts always carry the access filter (details ADR-004).
- Approval progress is workflow data: in the type's own object if a team needs it, not DAC.

**ADR-004 Search index & global search** (split out of ADR-002/003 on Dec 10)
- **Search doc** (mapping: `es/tenant-template/index_v1.json`, 132 fields): `document` object
  (platform-owned: common fields, supplier, stakeholders, trees, linkedDocuments) + one object
  per type keyed by DocTypeKey (`purchaseOrder`, ...; team-owned: header, lines, clauses) +
  `allText` (copy_to, opt-in). Full field names kept (`document.documentCode`).
- **`dynamic: strict` everywhere.** Teams add fields by updating the mapping on purpose; a
  rejected document is logged with the field name. No dynamic mapping, no type guessing.
- Types: IDs `long`; money/qty `scaled_float` ×10000; business dates `yyyy-MM-dd`; names and
  codes `text` + `.keyword` (codes with lowercase normalizer); view-only names `keyword`
  `index:false`; stakeholders/lines/clauses plain `object` (no `nested`).
- Stakeholders `[{ id, typeId, typeKey, name, typeName }]`; `typeKey = id × 1000 + typeId`
  (TenantId ≤ 922,336). Names view-only, may go stale. ApprovalSequence not indexed.
- Trees `{ mapped: [{id, name}], pathIds: [...] }`: ancestors + self as IDs, deduplicated,
  ANY-match; no ancestor names, no descendants.
- `linkedDocuments` IDs only, 1 level, on the referencing doc (like a SQL FK), also derived
  from line links. DocTypeKeys: requisition, purchaseOrder, goodsReceipt, invoice, contract.
- Derived fields: GR supplier from its PO; GR/Invoice line `item` (+ GR description) from the
  PO line, kept fresh by the touch-dependents rule (ADR-002).
- Name-change rule: rename in SQL → CDC → update-by-query (except view-only names).
- **Global search:** one ES call = multi_match on explicit boosted fields + `allText`, access
  filter always, terms agg on docTypeId for per-type counts (counts respect DAC). Boosts in
  `SearchFieldBoost` (tenant DB, dev-owned, cached `boosts:{tenantId}`, no wildcards):
  code/name/supplierInvoiceNumber 50, deliveryNoteNumber 40, justification + line descriptions 30,
  creatorName + supplier.name 25, modifiedByName 10, allText 1.

## 5. Planned Folder Structure
```
/src
  /Api              ASP.NET Core Web API
  /Indexer          Worker service: Redpanda → Elasticsearch
  /Core             Domain models, rule engine (parser + ES compiler), query builder, UserKey
  /Infrastructure   SQL, ES, Mongo, Redis clients; credential encryption
  /Tools            Ops console tool (set/get/decrypt server and cluster passwords)
  /DataGenerator    Fake data generator (100k → millions)
  /Ui               Blazor demo UI (Phase 3)
/tests
  /UnitTests
  /SecurityTests    Leak tests, touch-rule test
/load-tests         k6 scripts
/docker             docker-compose.yml, init scripts
/es
  /tenant-template  index_v1.json (index settings + mapping, same for every tenant)
/sql
  /tenantconfig     001_tables.sql + tests/001_safeguards.sql
  /tenant-template  001..005 schema scripts shared by all tenants (+ tests/)
  /tenants/acme     000_create_database.sql (+ Acme-only data later)
/docs
  /adr              ADR-001 ... ADR-00N (file names: ADR-00N-short-name.md)
```

## 6. Conventions
- **All IDs/codes used in filters are INT/BIGINT (SQL) and integer/long (ES).** Text fields only
  for display and full-text search; never filter access on text.
  Exception: ISO 4217 currency codes (`CHAR(3)` / `keyword`).
- User references everywhere use **GlobalUserId**.
- Enum-like values (status, type, role) stored as TINYINT with a master table for names.
  IDs never change; display names can.
- Pure on/off → `IsActive BIT`; lifecycle (or likely to gain states) → `Status TINYINT`.
- `CreatedOn` / `ModifiedOn` NOT NULL, default `SYSUTCDATETIME()`; every UPDATE sets `ModifiedOn`.
- No triggers on transactional tables. Exception: loop prevention on the three tree tables.
- SQL scripts: re-runnable (`IF OBJECT_ID ... IS NULL`), named constraints (`PK_`, `UQ_`, `FK_`,
  `CK_`, `IX_`, `UX_`), template scripts start with a guard that refuses to run outside a
  `Tenant_` database. Every schema script gets a PASS/FAIL test script in `tests/`.
- Money `DECIMAL(19,4)`, quantities `DECIMAL(18,4)`. Audit timestamps `DATETIME2` (UTC);
  business dates (order, due, receipt, validity) `DATE`.
- Reserved words to avoid / bracket: `[User]` (bracketed), `LineNo` → use `LineNumber`.
- C#: PascalCase types/methods, camelCase locals, async methods end in `Async`.
  Magic numbers (e.g. the 10^10 and 1000 multipliers) as named constants in one place.
- SQL tables: PascalCase singular (`Document`, `PurchaseOrderLine`); link tables `Document_Category`.
- ES: index `{tenant}_v{N}`, alias `{tenant}`, filtered aliases `{tenant}_{lowercase(DocTypeKey)}s`;
  fields camelCase; object names singular (`document`, `purchaseOrder`); `dynamic: strict`;
  every searchable / allText / boosted field listed explicitly (no wildcards).
- Commit after every small working step. Message format: `feat:`, `fix:`, `test:`, `docs:`.
- Dummy credentials only (in `.env`, gitignored; `.env.example` committed). Never commit secrets.
  `appsettings.json` holds placeholders; environment variables override.
- No employer code, schemas, data or client names — all original.
- Workflow: discuss and decide first → AI writes only when asked → owner reviews → run → commit.

## 7. Plan & Progress

### Phase 1 — Core (target: before course starts)
- [x] Install tools (Docker, .NET 10 SDK, Git, VS Code)
- [x] Repo + folder structure + this file committed
- [x] docker-compose: SQL Server + Elasticsearch + Kibana running
- [x] VS Code mssql extension connected; `TenantConfig` database created
- [x] Design: tenancy, document model, access control (ADR-001 to ADR-003)
- [x] Review ADRs → Accepted → committed to `/docs/adr`
- [x] Small fix: ADR-001 TenantId limit 922,337,202 → 922,336 (system-wide, due to stakeholderTypeKey)
- [x] Small fix: `.gitattributes` for line endings (LF/CRLF warning)
- [x] ADR-001: tenant-from-token safeguard; ADR-002: schema decisions from the SQL session
- [x] SQL: TenantConfig tables (Tenant, DbServer, SearchCluster, UserLogin) + 8 safeguard checks
- [x] SQL: `Tenant_Acme` database created (000)
- [x] SQL template 001_masters (7 tables) + 002_trees (3 trees + Item + loop triggers) + 7 tree checks
- [x] SQL template 003_users_access (UserIdSeq, User, grants, RuleAttribute, AccessRule +
      AccessRule_Activity, DocumentTypeSetting, vw_AccessRule) + 17 checks
- [x] TenantConfig migration 002: UserLogin.Status → IsActive
- [x] SQL template 004_documents + 005_document_types (incl. DocumentSubType) + 15 checks
      → full tenant schema: 37 tables, 1 sequence, 1 view, 3 triggers; 47 checks passing
- [x] ADR-001/002/003 updated with the Dec 9 decisions
- [x] ES mapping design (7 groups, 5 example docs) + `es/tenant-template/index_v1.json`
- [x] ADR-001/002/003 updated with the Dec 10 mapping decisions; ADR-004 (search index + global search) split out
- [ ] Remaining design: data generator, indexer flow (incl. transient vs permanent errors), search API shape
- [ ] Reference data (doc types, statuses, allowed statuses, stakeholder types, activities, UoM,
      tree roots, sample rules)
- [ ] Credential encryption (AES-GCM) + ops console tool
- [ ] Second tenant (`Tenant_Globex`) from the same template
- [ ] Data generator (trees, users, 5 doc types; 100k → millions)
- [ ] ES index + aliases + initial bulk load
- [ ] Rule engine: parser + ES compiler + leak tests
- [ ] Search API (keyword, filters, aggregations, access filter) + document-open access check
- [ ] Leak test suite

**Session plan (alternate creative / routine; target Phase 1 ≈ early Jan):**
1. ✅ 003_users_access  2. ✅ 004 + 005  3. ✅ ES mapping design  →  NEXT: data generator design
4. Data generator build + reference data (incl. DocTypeKeys, SearchFieldBoost defaults) + Globex
5. ES index + aliases + first bulk load
6–7. Rule engine (parser + ES compiler)  8. Credential encryption + ops tool
9–10. Search API + global search + document-open check  11. Leak test suite → Phase 1 done

### Phase 2 — Sync & Operations
- [ ] Enable SQL Server CDC per tenant DB
- [ ] Debezium + Redpanda in docker-compose
- [ ] Indexer: build search doc from header + lines + mappings + stakeholders + links + derived
      fields; versioned upserts/deletes with RowVersion, re-read SQL state, retries, dead-letter
      queue; classify errors (transient → retry, permanent e.g. strict mapping → DLQ + alert;
      design to discuss)
- [ ] Measure sync lag (target p95 < 1s)
- [ ] Two-level Redis cache + CDC-driven invalidation (incl. user deactivation)
- [ ] Zero-downtime reindex via alias swap
- [ ] Index consistency checker
- [ ] MongoDB audit log
- [ ] k6 load tests: p95 latency, throughput

### Phase 3 — UI & Polish
- [ ] Blazor + MudBlazor: "log in as" switcher, document list, filters with counts
- [ ] README with architecture diagram + measured results (+ GEP v1→v3 sync evolution vs CDC)
- [ ] Final resume bullets

### Future Work (not planned now)
Line splits; attachments as child documents; custom attributes (nested key-value
`{attributeId, valueKeyword/Long/Decimal/Date}` + SQL registry); autocomplete / stemming /
synonyms; "Why can I see this?" panel; rule-level direction override;
users in multiple tenants; per-tenant scoped ES API keys; type-specific stakeholder rules
(`Stakeholder:Approver`); demo custom rule attribute (custom trees default to Down);
per-tenant display names.

## 8. Measured Results (fill in as you go)
| Metric | Value |
|---|---|
| Tenants / documents in SQL | |
| ES sync lag (p95) | |
| Search latency (p95) | |
| Throughput (req/s) | |
| Reindex time (full, per tenant) | |
| Leak tests passing | |
| Consistency checker mismatches | |

## 9. Session Log (newest first)
| Date | What was done | Next step | Open issues |
|---|---|---|---|
| 2026-12-10 | ES mapping designed in 7 groups + 5 example documents (one per type) and committed as `es/tenant-template/index_v1.json` (132 fields): `document` object (platform) + per-type objects (teams) + opt-in `allText`; strict everywhere; scaled_float money; codes/names text+keyword; view-only stakeholder names; trees `{mapped, pathIds}`; derived fields + touch-dependents rule; global search with explicit boosts in `SearchFieldBoost` and DAC-filtered per-type counts; no API bypass; production replica/snapshot tiers documented. ADR-001/002/003 updated; ADR-004 split out (search index + global search). Recalled interview stories: 5.5→7 mapping-type removal, dotted custom-attribute names, dynamic mapping at GEP | Data generator design | docTypeId long vs integer (ADR aligned to long); indexer error classification to discuss |
| 2026-12-09 | Full tenant SQL schema done. 003_users_access with a redesigned rule engine (priority rules + ShouldHave/MustNotHave activity conditions, optional default, RuleAttribute UserRef/Tree/FixedValue, row-based DocumentTypeSetting tree-only via composite FK, readable view) + 17 checks; UserLogin Status→IsActive migration; 004 Document + links and 005 five doc types (header composite key, DocumentSubType, LineId, DATE business dates, LineNumber) + 15 checks; ADR-001/002/003 updated | ES mapping design + data generator design | none |
| 2026-12-08 | First code. TenantConfig schema + 8 PASS/FAIL safeguard checks; Tenant_Acme created (SIMPLE recovery, snapshot reads); template 001_masters (DocTypeKey in DB, global Status + DocumentType_Status, Supplier/Item IsActive, UoM master) and 002_trees (one root, no self-parent, loop-prevention triggers as a deliberate exception) + 7 tree checks; .gitattributes; ADR-001/002 updated. ~9 commits pushed | Session 1: ES mapping design → 003_users_access | none |
| 2026-12-07 | Reviewed and accepted ADR-001 to 003 (committed + pushed). Key changes: GlobalUserId (TenantId×10^10+UserId), DbServer/SearchCluster tables with AES-GCM encrypted passwords, touch rule + RowVersion as ES version, stakeholderTypeKey, linkedDocuments, creatorName indexed, deleted docs removed from ES, single root per tree, rules ES-only (no SQL compiler), platform boundary, CustomRuleAttribute, user status handling, TTLs 60/15 min | Update context files; SQL scripts for TenantConfig | ADR-001 TenantId limit line; .gitattributes |
| 2026-12-06 | mssql extension connected; TenantConfig DB created. Designed tenancy, P2P document model, search index and access control; ADR-001 to 003 drafted (Proposed) | Review ADRs; SQL scripts for TenantConfig + Tenant_Acme | ADR review pending |
| 2026-12-02 | Repo, folders, Docker Compose (SQL Server 2022, ES 9.3.2, Kibana) running and verified | Design SQL schema | none |
| 2026-11-30 | Project planned, stack decided, context file created | Install tools; start Week 1 | Confirm OS + RAM |
