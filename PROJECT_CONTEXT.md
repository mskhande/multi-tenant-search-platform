# PROJECT_CONTEXT.md

> Paste this file at the start of any AI chat (Claude, Gemini, DeepSeek) before asking for help.
> Update the "Plan & Progress" and "Session Log" sections at the end of every work session.
> Design details live in `/docs/adr` (ADR-001 to ADR-004, Accepted). Read them before changing the design.

## 1. Project Summary
**Name (working):** Multi-Tenant Search & Access Control Platform
**Owner:** Manas Khande
**Repo:** https://github.com/mskhande/multi-tenant-search-platform
**Goal:** Open-source project showing the design of multi-tenant search,
data sync and data access control in a SaaS setting.
**Domain:** Procure-to-Pay (P2P): Requisition, Purchase Order, Goods Receipt, Invoice, Contract.
**Timeline:** ~3 hours/day, 4 days/week. Phase 1 built Dec 24, 2026 (small open points in section 7). Phase 2 core: ~15–18 sessions, target **Jan 31, 2027**. February onwards: Phase 2
leftovers + Phase 3 (UI ~1 week, agent ~1–2 weeks).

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
| Fake data | C# console + Bogus (fixed seed), `SqlBulkCopy` |
| UI (Phase 3) | Blazor + MudBlazor |
| Chatbot (Phase 3) | Python agent + LLM (calls the .NET API only) |
| Runtime | Docker Compose (local only, no cloud) |
| SQL tool | VS Code "SQL Server (mssql)" extension (run query: Ctrl+Shift+E; pick the database in the status bar) — SSMS also fine |
| C# IDE | Visual Studio Community 2026 (free for individuals); terminal: View → Terminal (Ctrl+`) |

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
- User creation: email free? → next UserId → insert User (IsActive 0) → insert UserLogin → User.IsActive 1.
  The tenant always comes from the caller's token, never the request body; only the
  provisioning (tenant creation) tool sets a TenantId explicitly.
- Two switches: `Tenant.Status` and `UserLogin.IsActive`; if UserLogin or the tenant `User`
  table says inactive → deny. No status on DbServer / SearchCluster.
- Credentials: AES-GCM encrypted passwords, one common key, key-version byte. Rotation =
  update row + clear cache + rebuild client (no restart). Ops console tool (set/get/decrypt),
  reveals audited. `.env` holds only 2 bootstrap secrets: `ENCRYPTION_KEY`, TenantConfig connection.
- A heavy tenant moves to a dedicated SQL server / ES cluster by config only.
- ES: one index per tenant for all document types. `acme_v1` → alias `acme`;
  filtered aliases per type on `docTypeId`, named `{tenantAlias}_{lowercase(DocTypeKey)}s`
  (`acme_purchaseorders`, ...). Local: 1 shard / 0 replicas, refresh 1 s (off during bulk load).
  One `/Core` helper builds alias names (provisioning + query builder); field names keep the
  camelCase key (`linkedDocuments.purchaseOrder`).
- Real tenants never hold test data: QA / leak tests run in dedicated test tenants made by the
  generator. Generator safety: explicit `--tenant`, exact `==` match, allow-list of test
  tenants, first load only on an empty tenant. Prod note: allow-list owned by senior DevOps
  (CODEOWNERS), runs on shared envs only via the DevOps pipeline, audited.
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
- **Reference data** (`007_reference_data.sql`, same for every tenant, insert-if-missing, never
  overwrites): pure reference (DocumentType, Status + 31 allowed pairs, 8 StakeholderTypes,
  20 Activities, built-in RuleAttributes) + seeded defaults a tenant may change (10 UoM,
  tree roots 1 = Root / 2 = business root, 15 direction rows, 15 rules, numbering, 13 boosts).
  Reserved ID ranges for tenant-extendable tables (UoMId / RuleAttributeId 1-100 = template).
- **Tenant settings** (`006_tenant_settings.sql`): `DocumentNumbering` (DocTypeId, Prefix
  REQ/PO/GR/INV/CON unique, CounterYear, NextNumber; code = prefix + **creation** year + 6
  digits) and `SearchFieldBoost`. Statuses: 11 global (Draft … Expired); Paid is not a status
  (Invoice.PaymentStatus).
- **Only exception to the one write path: the data generator** (first load, `SqlBulkCopy`,
  CDC off, SQL checks afterwards). App and UI always use `SaveAsync`.
- Tree node moves not supported (parent fixed after creation). Phase 1 data: USD only.

**ADR-003 Access control**
- Visibility only. Approval/amount limits belong to document workflows.
- Platform boundary: search platform owns lists, search, filters, sorting, relevance and the
  document-open access check; product teams own detail pages and their data.
- Users get activities (access levels) directly. Roles are templates at user creation only.
  All user references in the tenant DB use GlobalUserId. `User.IsActive` (no workflow status).
- `AccessRule` (DocTypeId, Priority 1,2,3…, IsDefault, Expression) + `AccessRule_Activity`
  (ConditionType 1 = AnyOf, 2 = NoneOf; 3 = AllOf possible later). First matching rule wins → default rule
  (optional, product team's choice) → otherwise deny. `vw_AccessRule` = readable view.
- `RuleAttribute`: every token (built-in + custom): Kind UserRef / Tree / FixedValue
  (Operator ==, !=, >, <…; CompareValue, IsArray). ES is the source of truth; product teams
  choose the field. Phase 1 builds built-in tokens only: Creator, Stakeholder, Category,
  Organisation, Region (full names).
- ActivityId = DocTypeId × 1000 + n (2001 PO Full … 2004 PO Restricted); room for product
  teams' own permissions. RuleId plain IDENTITY (people say "PO / priority 2").
- Seeded rules per type: rule 1 (Full or Admin, NOT Restricted) = REQ/GR/INV `Organisation`,
  PO `Category & Organisation`, Contract all three; rule 2 (Semi) `Creator | Stakeholder`;
  default `Creator`. Directions written explicitly: Contract Both on all 3 trees, rest Down.
- `DocumentTypeSetting` rows (DocTypeId, RuleAttributeId, Direction Down/Both); Tree attributes
  only (composite FK). One service (rule engine + access control), 2-level cache; a user is
  evaluated for all doc types at first call. Token = identity only.
- Missing mapping or grant → that part fails (deny). One root per tree (filtered unique index):
  a **hidden technical root**; under it the business root (`All Categories` / `All Organisations`
  / `Global`) and the hidden **`ZZ-Test`** branch (planted leak-test data). Tenant admin =
  grants on business roots; platform admin = grants on technical roots.
- Leak-test users, planted documents and expected counts: `docs/test-data.md` (known by
  construction, never by re-evaluating rules).
- **Rules run only in Elasticsearch** (one compiler). Document-open check = `ids` + access
  filter in ES; skipped right after creation. No SQL compiler, no equivalence tests.
- User status checked at login and on every cache miss; deactivation clears the user's cache
  via CDC → next request 401.
- Cache (target): `rules:{tenantId}` (TTL 60 min) + hash `dac:{tenantId}` → `{globalUserId}` (TTL 15 min);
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
  ANY-match; no ancestor names, no descendants. **Tree shape contract:** every tree (incl. future
  custom / type-specific ones) uses this shape, so a new tree needs no DAC code change.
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
- Node moves not supported (parent fixed), so `pathIds` never go stale.

**Data generator (designed Dec 11; full spec `docs/test-data.md`)**
- C# + Bogus, fixed seed (`--seed`), `--docs` setting. SQL first; ES built from SQL by the bulk loader.
- Sizes: Acme 100k (dev) / 1M (showcase, generated once and kept + `.bak`); Globex 10k.
- Acme: category ~65K nodes (business root + 4 levels: 12 / 160 / 2,800 / 62,000), org ~5K
  (5 / 40 / 400 / 4,500), region ~300 (6 continents / 40 countries / 250 cities); 1,000 users
  (uneven by role, UserIds from 16; 1–15 reserved for test users); 3,000 suppliers (80/20,
  near-duplicate names); 60K items (leaf categories). Globex: small trees, same region tree,
  30 users, 100 suppliers, 200 items.
- `src/DataGenerator/tenants.json` = allow-list + sizes. `--reset` (dev only) drops and rebuilds
  a test tenant from the SQL scripts, then regenerates (same seed = identical data).
- Chains (Dec 15): full REQ→PO→GR→INV 50%, REQ only 15%, REQ→PO 10%, REQ→PO→GR 5%, PO→GR→INV 15%,
  INV only (Non-PO) 5%; per-type totals are the result (100k run: REQ 23.8k, PO 23.5k, GR 25.3k,
  INV 24.4k, CON 3k). 20% partial deliveries; ~40% of PO chains link a contract (same supplier, valid
  dates). Contracts ~3%, generated first, may start Jan 2023.
- Fixed **as-of date** 2026-12-15 (`tenants.json`): nothing dated after it; chains stop there.
  Growth 22/33/45% per year, quarter-end ×1.3, March ×1.6. USD only; ~2% typos; ~5% disputed invoices.
- **Statuses derived from the facts** (existence + received / invoiced quantities); early stages
  mostly in the last 30 days. Workflow codes as C# enums (`WorkflowCodes.cs`) + table in test-data.md.
- People: home org + home city per user (memory only); grants = home's ancestor; chains follow the
  buyer (category branch) and requester (org / city); mild skew; **star buyer "Manas Khande"** (~6% of
  POs); demo personas printed after each run.
- Tree mappings: category = lines' categories, org = home org, region = home city; level mix
  L1 5 / L2 12 / L3 18 / leaf 65 (category, org); contracts higher in region.
- Codes: inserted as `TMP-{id}`, renumbered in SQL after the load (date order); `NextNumber` past the
  highest random number; 900k-per-type-per-year guard (planted range 900001+).
- Batches of 25k documents (`--batch-docs`), whole chains, one transaction each; post-load SQL steps
  and 10 post-load checks run automatically.
- Planted test data under `ZZ-Test` (same 4-level branch in all 3 trees): 14 test users,
  188 planted documents (155 PO, 8 invoices, 25 contracts), exact expected counts per user.
  "Missing" tests use Organisation (the tree every rule uses): P06 has no org mapping, user #11
  has no org grant. ZZ-Test is created by the generator, never by the template.

## 5. Planned Folder Structure
```
/src
  /Api              ASP.NET Core Web API
  /Indexer          Worker service: Redpanda → Elasticsearch
  /Core             Domain models, rule engine (parser + ES compiler), query builder, UserKey
  /Infrastructure   SQL, ES, Mongo, Redis clients; credential encryption
  /Tools            Ops console tool (set/get/decrypt server and cluster passwords)
  /DataGenerator    Fake data generator (100k → millions)
  /SearchLoader     Bulk load SQL → Elasticsearch (`load`, `show`) + rule check (`rules`) + access proof (`access`)
  /Ui               Blazor demo UI (Phase 3)
/tests
  /Core.Tests       Unit tests, xUnit (since Dec 23): rule parser, rule check, rule picking, compiler, query builder
  /Api.Tests        API over HTTP with SQL and ES replaced: status codes, tokens, access filter always sent
  /SecurityTests    Leak tests on the real servers (own command); touch-rule test later
/load-tests         k6 scripts
/docker             docker-compose.yml, init scripts
/es
  /tenant-template  index_v1.json (index settings + mapping, same for every tenant)
/sql
  /dev              explore_generated_data.sql (read-only checks of generated data)
  /tenantconfig     001_tables.sql + tests/001_safeguards.sql; 003_dev_tenants.sql (dev only); procedures/ (login route)
  /tenant-template  001..005 schema, 006 tenant settings, 007 reference data (+ tests/); access/ + search/ read procedures
  /tenants/acme     000_create_database.sql (+ Acme-only data later)
/docs
  /adr              ADR-001 ... ADR-00N (file names: ADR-00N-short-name.md)
  test-data.md      data generator + planted test data spec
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
- No employer code, schemas, data or client names — all original. No personal details. Checked before every commit
  (code, comments, docs, pictures, file names, commit messages).
- Workflow: discuss and decide first → AI writes only when asked → owner reviews → run → commit.
- Public files (this file, ADRs, README) never name past employers or clients; experience is
  described generically ("prior production experience").

**Glossary**
- **Role:** UI template that ticks a set of activities at user creation; never checked at runtime.
- **Activity:** access level held directly by a user; decides which rule applies.
  Names: `{Type} Full / Semi / Admin / Restricted`.
- **Tree grant:** a category / org / region node assigned to a user (`User_Category`, ...).
- **Rule:** priority + activity condition + expression (`Creator | Stakeholder | (Category & Organisation)`).
- Short description: "role-templated activities (RBAC-style) + attribute-based (ABAC)
  and relationship-based rules, compiled to Elasticsearch filters"; short form "RBAC + ABAC".

## 7. Plan & Progress

### Phase 1 — Core (target: ~Christmas 2026)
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
- [x] Data generator design + `docs/test-data.md` (planted leak-test data, 14 test users);
      ADR-001..004 updated (Dec 11)
- [ ] Remaining design: indexer flow (incl. transient vs permanent errors), search API shape
      (structured JSON search request, reused later by the chatbot)
- [x] Reference data design (Dec 12) + 003 `MustHave` → `ConditionType` + 006 tenant settings
      (DocumentNumbering, SearchFieldBoost) + 007 reference data → 39 tables, 73 checks passing
      in Tenant_Acme; test-data.md updated (per-type rules, org-based missing tests)
- [ ] Credential encryption (AES-GCM) + ops console tool (moved to February on Dec 12)
- [x] Second tenant (`Tenant_Globex`) from the same template (Dec 12: `sql/tenants/globex/000`
      + template 001–007; 65 tenant checks passing)
- [x] Data generator build per `docs/test-data.md` (Acme 100k dev / 1M showcase, Globex 10k)
  - [x] Part 1 (Dec 14): options + `tenants.json`, safety checks, `--reset`, BulkWriter, trees,
        suppliers, items, users + UserLogin; 65 tenant checks PASS on loaded Acme
  - [x] Part 2 (Dec 15): contracts + chains + batching + code renumbering + post-load checks +
        personas; DocumentSubType seeded in 007 (checks 18-19); Acme 100k in 50 s, 8 post-load
        checks + 67 tenant checks PASS
  - [x] Part 3 (Dec 17): ZZ-Test branch, 15 test users, 188 planted documents (DocumentIds 1-188),
        Globex 10k, Acme 1M (1,000,191 docs in 7 min 27 s), `.bak` of Acme + TenantConfig;
        10 post-load checks PASS. Size profiles dropped (`--docs` is enough)
- [x] Shared search-document builder (`Core/Search/SearchDocBuilder`) used by the bulk loader now and
      the Phase 2 indexer later (Dec 17)
- [x] ES index + aliases + initial bulk load (Dec 17: Globex 10k, Acme 1M)
- [x] Rule engine (Dec 23): parser, rule check (blocks a broken document type), rule picker,
      ES compiler; rules cached per tenant in memory; planted users match their expected counts
      through `SearchLoader access`; 54 unit tests
- [x] Search API (Dec 23: keyword, filters, counts per type, access filter) + document-open access check
      (`GET /api/documents/{documentId}/access` → 200 / 403 / 401; no UI in Phase 1)
- [x] Dev-only login endpoint (email → token for that user; Development environment only)
- [ ] Demo without UI: `.http` file (done, `src/Api/search.http`); still open: Postman collection (log in as test users,
      open planted documents) + Scalar/OpenAPI page
- [x] Leak test suite (Dec 24: `tests/SecurityTests`, 48 tests, exact document IDs, own command, needs Docker)

**Session plan (alternate creative / routine; target Phase 1 ≈ Christmas):**
1. ✅ 003_users_access  2. ✅ 004 + 005  3. ✅ ES mapping design  4. ✅ Data generator design
5. ✅ Reference data (006 + 007)
6. ✅ Tenant_Globex
7. ✅ Generator 1 (Dec 14): setup, Bogus + seed, safety checks, `--reset`, trees level by level,
   suppliers, items, users
8. ✅ Generator 2 (Dec 15): design (10 decisions) + build in 4 groups, 100k Acme run
9. ✅ Generator 3 (Dec 17): ZZ-Test, test users, planted documents, Globex 10k, 1M run + `.bak`
10. ✅ ES index + aliases + first bulk load, shared search-document builder (Dec 17)
11. ✅ Rule engine 1 (Dec 23): decisions + parser + rule check + first unit tests
12. ✅ Rule engine 2 (Dec 23): rule picker + ES compiler + `rules` / `access` commands; 12 checks exact (11 Acme users + Globex twin)
13–14. ✅ Search API + global search + document-open check + dev login + `.http` demo (Dec 23)
15. ✅ Leak test suite (Dec 24): 48 of 48 on Acme 1M + Globex → Phase 1 built
→ NEXT: code review of the API, then the loader (access rules reviewed, k6 baseline done, both Dec 24); then CDC. Redis for tenant data and access procedures: done Dec 24. Open from 13–14: sorting options, Scalar page, Postman, query catalogue, linked documents.
Credential encryption + ops tool → February (decided Dec 12).
Protect sessions 10–15 (the core proof). If slipping further, trim generator realism first.
Parked: stemming ("laptop" does not find "Laptops") + query catalogue as the first step of the search API design (sessions 13–14).
Parked (Dec 19): non-document entities that need access control (e.g. Supplier) get DocTypeId **900–999**
(1–899 = real document types); never in global search; not negative, because ActivityId = DocTypeId × 1000 + n.
Parked (Dec 19, Phase 2): ops tool to clear the DAC cache per tenant or per user (backup to CDC invalidation;
audited, separate ops credential). Role changes save activities + grants in one transaction.
Parked (Dec 23): "exists" operator for FixedValue words; custom-rule experiments in `Tenant_Globex`; per-user
access cache only together with CDC invalidation (Phase 2); global search shows a blocked type as "temporarily
unavailable" with no count (built Dec 23).
Machine: Windows, 16 GB RAM, ~500 GB free. SQL Server: max memory 4 GB inside a 5 GB container.
Docker total ~10 GB (`.wslconfig`): SQL 5 + ES 2 + Kibana 1 + Redis 0.1. Backups: `C:\dev\backups`. Never `docker compose down -v` (deletes data).

### Phase 2 — Sync & Operations (core target: Jan 31, 2027)
**Core by Jan 31, in this order:** CDC + Debezium + Redpanda (3–4) → indexer v1 + v2 (4–5) →
sync lag (1) → Redis cache + invalidation (2–3) → k6 (1–2), + 2–3 buffer = ~15–18 sessions.
If Phase 1 ends late, drop Redis to February before touching the indexer.
**February (1–2 sessions each):** indexer v3, alias-swap reindex,
consistency checker, MongoDB audit log.
- [ ] Enable SQL Server CDC per tenant DB (SQL Server Agent on: `MSSQL_AGENT_ENABLED=true`)
- [ ] Debezium + Redpanda in docker-compose (Debezium's own Kafka Connect image, not Redpanda
      Connect; one connector per tenant vs one for all: decide). First goal: insert a row in
      `Tenant_Acme.Document` → see the event in the Redpanda console
- [ ] Indexer v1: listen to `Document` change events only (touch rule) → re-read from SQL with
      the shared builder → versioned upsert/delete (RowVersion; ignore 409) → commit offset after
      the ES write (at-least-once)
- [ ] Indexer v2: retries, transient vs permanent errors (e.g. strict mapping → DLQ + alert)
- [ ] Indexer v3: name-change update-by-query (Feb)
- [ ] Measure sync lag (target p95 < 1s)
- [ ] Idea: activity simulator (creates REQs, moves open chains forward) through `SaveAsync` →
      CDC → ES: fresh demo data + live sync-lag demo (instead of a generator top-up mode)
- [x] Redis level 1 (Dec 24, moved forward): rules, type names, boosts; 1 min TTL, SQL when Redis is down
- [ ] Redis level 2 (per-user filters) + CDC-driven invalidation for both levels (incl. user deactivation), then TTL 60 / 15 min
- [ ] Zero-downtime reindex via alias swap (Feb)
- [ ] Index consistency checker (Feb)
- [ ] MongoDB audit log (Feb)
- [x] k6 baseline (Dec 24, before CDC): p95 62-64 ms mixed users, 88 ms admins (`load-tests/results`)
- [ ] k6 again after CDC + per-user cache; find the rare slow requests (1.9 s); times per document type

### Phase 3 — Prove the security (February onwards)
**Status: PROPOSED (Dec 15). Final decisions after Phase 2** (depends on Redis invalidation and the
activity simulator). Idea: Phase 3 shows the security,
not just a UI and a chatbot.

**Must do (proposed)**
- [ ] **Side-by-side screen** (Blazor + MudBlazor, one good screen): two "log in as" pickers, one
      shared search box, two result lists with filter counts. Same search, different results and
      counts per user (e.g. branch buyer 55 POs vs mixed-level buyer 68)
- [ ] **Demo control panel** (instead of a full creation form): short curated dropdowns (~8–10 real
      business nodes per tree, matched to the demo personas' grants, e.g. Asia > India > Mumbai /
      Delhi; ZZ-Test and the technical root never shown). Create a document (rest auto-filled) or
      **change a document's mapping** and watch it move between the two panels in ~1 s. Goes through
      `SaveAsync` (touch rule) → CDC → reindex, so it also proves Phase 2
- [ ] **"Try to break it" agent**: Python agent + LLM calls the .NET API with the **user's own token**
      (never a shared service token); structured JSON search requests; API validates (allow-listed
      fields / operators, names → IDs) and adds DAC; no ES access. Fallback if short on time: a
      simple text → filters parser with the same JSON format
- [ ] **Attack suite** for the agent: direct attacks ("ignore your rules…"), malicious instructions
      planted in document text, session attacks; every returned ID and count checked against the
      planted expected results (`docs/test-data.md`). Publish a result (e.g. "0 leaks in N attacks")
      only once measured
- [ ] README with architecture diagram + measured results (+ sync design evolution: polling →
      direct indexing → CDC)

**Stretch (proposed)**
- [ ] "Why can I see this?" panel: named parts of the access filter (ES `_name` / matched queries),
      same compiler; "why can't I see this?" is admin-only (it would reveal hidden documents)
- [ ] Live grant change from the control panel (needs Phase 2 Redis invalidation)

**Deferred / replaced (proposed):** per-user chat memory (a cross-user leak risk until designed
carefully); dashboards; full creation form with tree browsing (replaced by the control panel).

### Future Work (not planned now)
Line splits; attachments as child documents; custom attributes (nested key-value
`{attributeId, valueKeyword/Long/Decimal/Date}` + SQL registry); autocomplete / stemming /
synonyms; "Why can I see this?" panel; rule-level direction override;
users in multiple tenants; per-tenant scoped ES API keys; type-specific stakeholder rules
(`Stakeholder:Approver`); demo custom rule attribute (custom trees default to Down);
per-tenant display names; multi-currency (base-currency amount + exchange rates);
tree node moves (rebuild `pathIds` via update-by-query); `AllOf` condition type; generic grant
table for custom trees; `Stakeholder:OnBehalfOf` token via typeKey; per-tenant code format;
tune seeded rules per type; planted test for Category/Organisation Both on contracts; sorting
options in the search API (sortable fields, default sort, relevance vs date; with sessions 13–14).

## 8. Measured Results (fill in as you go)
| Metric | Value |
|---|---|
| Tenants / documents in SQL | Acme 1,000,191 (7 min 27 s end to end; 100,007 in 50 s); Globex 10,000 |
| Bulk load SQL → ES | Acme 1,000,191 docs in 3 min 57 s, 2.2 GB; Globex 10,000 in 5.6 s |
| Category IDs per document | 8.5 (ancestors) vs 523 (descendants): 62× fewer, 1M docs |
| ES sync lag (p95) | |
| Search latency (p95) | 62-64 ms mixed users, 88 ms admins (Dec 24, one laptop, 20 at the same time) |
| Throughput (req/s) | |
| Reindex time (full, per tenant) | |
| Leak tests passing | 49 of 49 (Dec 24, Acme 1M + Globex 10k) |
| Consistency checker mismatches | |

## 9. Session Log (newest first)
| Date | What was done | Next step | Open issues |
|---|---|---|---|
| 2026-12-24 | Code review of the access rules (parser, check, picker, compiler, reader, service, cache). Three fixes from it: blocked document types and ignored grants are now written to the log (the ADR promised an alert, the API did not do it); default rule moved from priority 3 to 1000 (seed + `migrations/001`), so more normal rules fit before it; index field names in one place (`SearchFields`), because the check and the compiler must use the same ones. 110 tests without servers. | API review, then CDC | Loader and generator review later |
| 2026-12-24 | k6 baseline before CDC (`load-tests/`, k6 in Docker, own script to pick users from SQL). Decisions: two separate runs, 50 mixed users as the main number and the two admins as the worst case; planted users left out (too few documents); mix list 35 / word 35 / word + filters 15 / code 5 / open 10. Result: mixed users p95 62-64 ms, admins p95 88 ms, no failures; first cold run p95 107 ms. Most of the time is the part shared by all actions (token, SQL, Redis, network), not the search itself. | Code review, then CDC | Rare slow requests (42 s cold, 1.9 s warm), cause unknown |
| 2026-12-24 | Redis level 1 + access procedures (Phase 2 work moved forward). Found in review: rules lived 60 min in the API's memory, so a stricter rule could go unnoticed for an hour. Decisions: Redis now, 1 min TTL until CDC, then 60; plain SQL rows stored, parsed on every read; Redis down = read SQL; type names and boosts too; user stays fresh until CDC. Database calls per request 4 → 2 (`UserLogin_GetRoute`, `User_GetAccess`; `AccessRule_GetConfig` on a cache miss); one-line lookups stay inline. Bug found by the new leak test: `localhost` tries IPv6 first on Windows and missed the 0.5 s limit, so Redis was never used (SQL fallback kept results right); now 127.0.0.1. 107 tests + 49 leak tests pass. | k6 baseline, then CDC | Code review still open |
| 2026-12-24 | Sessions 13–15: search API + leak tests. Decisions: one combined access filter, each rule tied to its document type; chosen types in `post_filter` so other counts stay; all words must match; unknown field or empty list = 400; missing document = same 403 as a hidden one; ES incomplete = 503; inline SQL with Dapper for now. Built: `src/Api`, `SearchQueryBuilder`, `CallerAccess`, `tests/Api.Tests` (97 tests without servers), `tests/SecurityTests` (48 leak tests, exact IDs, admins against SQL totals; not built with the solution because they need Docker). First run 47 of 48: a test assumed one hit for PO-2026-900001, but an allowed invoice with the same number and sub-type "Non-PO" also matches; test corrected, no leak. Final: 48 of 48. | Code review; access queries to stored procedures; Phase 2 (CDC) | Sorting options; stemming; query catalogue; linked documents; Scalar + Postman |
| 2026-12-23 | Sessions 11 + 12: rule engine. Decisions: `&` and `\|` mixed only with brackets; missing grant = explicit `match_none` for that part, OR always with `minimum_should_match: 1`, access clause always in `bool.filter`; `!=` plain (missing field shown, rule fields kept indexed by the rule configuration team; "exists" parked); non-default rule needs AnyOf, default rule has no conditions; unknown word, word of another type, field not in the mapping = errors; rules checked on what is in the DB (rule check before release + at load), any error blocks that document type for the tenant (global search: "temporarily unavailable", no count); NoneOf falls through to the next rule; grant ancestors from the in-memory tree parents (unknown grant node = that grant ignored); FixedValue list only with `==` / `!=`; compiler returns a JSON object; tenant-level rules cache only in Phase 1, users read fresh (2 tenant queries + TenantConfig login check). Built: `Core/Rules` (parser, validator, picker, compiler), `AccessReader` + `AccessService`, `SearchLoader rules` / `access`, `tests/Core.Tests` (54 tests, first unit tests in the repo). Rule check OK for Acme and Globex. Proof: branch buyer 55 POs + 6 invoices, mixed-level 68, Mumbai 14 contracts, missing-grant 4, restricted 6, semi 17, no-activity 3, area admin 147, multi-activity 55, PO-only 55 + 2 invoices, inactive and Globex twin denied: all equal to test-data.md. | Sessions 13–14: search API + global search + document-open check + dev login | Admin counts (#1, #14) and ID comparison in the leak tests (s15) |
| 2026-12-19 | Design discussion, no code change. Parked: DocTypeId 900–999 for non-document entities (e.g. Supplier access control, never in global search); ops tool to clear the DAC cache per tenant / user (CDC stays the main invalidation; app call + TTL as extra layers). Confirmed: either order of a role change is safe (missing grant = `match_none` for that branch only; unused grants never read), but save it as one change. Kept as is: suppliers without trees and item UoM realism (master-data quality, not this project's job). | Session 11: rule engine decisions + parser | Rename `l4Combos` → `L4Combos` (pending) |
| 2026-12-17 | Session 10. Solution `MultiTenantSearch.slnx` (Core, Infrastructure, SearchLoader + DataGenerator, .NET 10). Decisions: builder reads set-based through procedures, one per owning product team + one common (Core Platform + Search; changes only if they help more than one type); the platform makes both calls, teams return supplier / sub-type / links in a fixed format; strategy pattern with a lookup list; types without access fields never enter the index (users, pending tasks = own index + API; suppliers can join with their own people and trees); tree parents in memory, names from SQL, Redis possible later behind `ITreePaths`; failed load = start again. Bulk loader: next version, 1,000 x 4 parallel, counts per type, atomic alias switch. Results: Globex 10,000 in 5.6 s, Acme 1,000,191 in 3 min 57 s (2.2 GB), strict mapping accepted every document. `pathIds` total 8,481,077 = independent SQL result; 62x fewer IDs than descendants. Hand-written access filter for the branch buyer returned exactly 55 POs (design check, not yet the leak tests). | Sessions 11–12: rule engine (parser + ES compiler) | Stemming (s13–14); `_update_by_query` vs RowVersion (Phase 2) |
| 2026-12-17 | Generator part 3. ZZ-Test branch (8 nodes x 3 trees, after the random nodes), 15 planted Acme users + 3 Globex users (twin = UserId 3), 188 planted documents created first (DocumentIds always 1-188, codes 900001+). Decisions: size profiles dropped; branch buyer also gets Invoice Full (must see 6 invoices, so the Organisation rule is proven by a normal user); no planted REQ / GR (same rule as invoices; session 15 checks that all three types have the same rule saved). Post-load checks 8 → 10, incl. a group-by-group comparison with test-data.md. SQL Server container 2 → 5 GB, max memory 4 GB. Globex 10k first run OK; Acme 1,000,191 docs in 7 min 27 s; Acme + TenantConfig backed up. | Session 10: ES index + aliases + first bulk load | Leak tests: compare document IDs as well as counts (s15); rename via update-by-query can clash with RowVersion as ES version (Phase 2 indexer design) |
| 2026-12-15 | Generator part 2. Design (10 decisions): chain mix is the truth (per-type totals = result); DocumentSubType seeded in 007 (template, not generator); fixed as-of date 2026-12-15, growth 22/33/45, quarter-end spikes, chains stop at as-of (freshness later via an activity simulator through SaveAsync, not top-ups); amounts / lines defaults; statuses derived from facts + recent rule, workflow codes as enums; contracts first (from Jan 2023); people with home org / city, derived grants, star buyer Manas Khande, demo personas; tree mappings follow people and lines, level mix L1 5 / L2 12 / L3 18 / leaf 65; codes TMP- then SQL renumber in date order, 900k guard, NextNumber ignores planted range; batches of 25k whole chains, one transaction each. Build: 4 groups (foundation, people, documents, finish) + 007 sub-types + checks 18-19. 65,000+ fix (categoryLevels 62,100 → 65,072 business nodes). Result: Acme 100,007 docs in 50 s, first run without errors, 8 post-load checks + 67 tenant checks PASS. `sql/dev/explore_generated_data.sql` added (per-document levels close to target; pathIds ~8.5 vs ~532 descendants IDs per document). | Session 9: ZZ-Test, test users, planted docs, Globex 10k, size profiles, 1M run + `.bak` | Size profiles + 900k guard (s9); real pathIds/ES measurement (s10); query catalogue (s13–14); busiest AP clerk skew stronger than buyers (kept, realistic) |
| 2026-12-14 | Generator part 1 built (C# console, Bogus, `SqlBulkCopy` with CheckConstraints + FireTriggers + KeepIdentity + TableLock, columns mapped by name). Decisions: arguments only (`--tenant` exact and case-sensitive, `--seed` 42, `--docs`, `--reset`) + 10 s summary; `tenants.json` = allow-list + sizes; trees = business root + 4 levels (category 12 / 160 / 2,800 / 62,000, org 5 / 40 / 400 / 4,500), weighted random children with exact level totals, sequential IDs from 3, names in `TreeNames.cs`; region = fixed list 6 / 40 / 250; insert order trees → suppliers → items → users; UserIds 1–15 reserved for test users (one `sp_sequence_get_range`), random users from 16; activities + grants by role; names 60/40 Indian/global; `.example` emails; single-threaded; inline parameterised SQL in the generator (procs vs Dapper vs EF decided with the API). Dev tenants registered in TenantConfig (`003_dev_tenants.sql`, placeholder passwords until encryption). Full Acme load in 7.7 s: 70,219 tree nodes, 3,000 suppliers, 60,000 items, 1,000 users + UserLogin; same data after `--reset` (seed proven); sequence and IDENTITY counters ahead of max; 65 tenant checks PASS on loaded data. Moved C# work to Visual Studio Community 2026; fixed a vulnerable transitive package (`Microsoft.Bcl.Cryptography`). | Session 8: documents + chains, first 100k run | `UserKey` moves to `/Core` (session 10); service categories get goods-style names (parked, polish); stale comments in `003` (Cat/Org/Reg) and TenantConfig `001` (UserLogin Status); add a `.slnx`; Globex run not tried yet |
| 2026-12-12 | Reference data designed table by table and loaded. Decisions: reference data vs seeded defaults (template script, insert-if-missing, reserved ID ranges); code prefixes moved out of DocumentType into a new `DocumentNumbering` tenant-settings table (prefix + CounterYear + NextNumber, creation year); 11 global statuses + 31 allowed pairs (no Paid; GR uses Received); 8 stakeholder types (+ Observer, On Behalf Of; OBO = stakeholder type, no table); ActivityId = DocTypeId × 1000 + n; tree roots fixed 1/2, ZZ-Test only from the generator in test tenants; generator safety (exact tenant + allow-list + empty DB; prod: DevOps-owned allow-list, pipeline only); `MustHave` renamed `ConditionType` (AnyOf/NoneOf, AllOf possible); full token names; per-type rules (REQ/GR/INV Org, PO Cat+Org, Contract all 3, Contract Both on all trees); tree shape contract; RuleId plain IDENTITY. Scripts: 003 fix (18 checks), 006 tenant settings (8), 007 reference data (17) → 39 tables, 73 checks. test-data.md: P06 / #11 moved to Organisation, counts unchanged. ADR-001..004 updated. Then `Tenant_Globex` created from the same template (000 + 001–007), 65 tenant checks passing; Acme unaffected by accidental re-runs (re-runnable scripts proven) | Generator build (session 7) | Parked addition = sorting options (search API, later); test-data.md feels hard to read (walk through part by part) |
| 2026-12-11 | Data generator designed (6 decisions): Acme 100k dev / 1M showcase, Globex 10k; category ~60K / org ~5K / region ~300 nodes; 1,000 users, 3,000 suppliers, 60K items; P2P chain mix; USD only; fixed seed; SQL first, bulk insert as the one documented write-path exception. Hidden technical root + business root + ZZ-Test branch; 14 leak-test users and 188 planted documents with exact expected counts (`docs/test-data.md`). Chatbot security design (Phase 3 agent via the API with the user's token). Phase 2 estimate ~5–7 weeks. ADR-001..004 updated (example values, node moves not supported, generator exception, technical root); glossary added | Review test-data.md → reference data → Globex → generator build. Targets set: Phase 1 ~Dec 28, Phase 2 core Jan 31, rest Feb+. Review fixes to test-data.md: UserIds via `sp_sequence_get_range` + post-load checks, all random docs mapped to all 3 trees (generator rule only), helper users IsActive = 0, planted POs "Sent to Supplier", exact admin counts | Indexer flow + search API shape still to design; confirm reference-data rules match test-data.md section 4 |
| 2026-12-10 | ES mapping designed in 7 groups + 5 example documents (one per type) and committed as `es/tenant-template/index_v1.json` (132 fields): `document` object (platform) + per-type objects (teams) + opt-in `allText`; strict everywhere; scaled_float money; codes/names text+keyword; view-only stakeholder names; trees `{mapped, pathIds}`; derived fields + touch-dependents rule; global search with explicit boosts in `SearchFieldBoost` and DAC-filtered per-type counts; no API bypass; production replica/snapshot tiers documented. ADR-001/002/003 updated; ADR-004 split out (search index + global search). | Data generator design | docTypeId long vs integer (ADR aligned to long); indexer error classification to discuss |
| 2026-12-09 | Full tenant SQL schema done. 003_users_access with a redesigned rule engine (priority rules + ShouldHave/MustNotHave activity conditions, optional default, RuleAttribute UserRef/Tree/FixedValue, row-based DocumentTypeSetting tree-only via composite FK, readable view) + 17 checks; UserLogin Status→IsActive migration; 004 Document + links and 005 five doc types (header composite key, DocumentSubType, LineId, DATE business dates, LineNumber) + 15 checks; ADR-001/002/003 updated | ES mapping design + data generator design | none |
| 2026-12-08 | First code. TenantConfig schema + 8 PASS/FAIL safeguard checks; Tenant_Acme created (SIMPLE recovery, snapshot reads); template 001_masters (DocTypeKey in DB, global Status + DocumentType_Status, Supplier/Item IsActive, UoM master) and 002_trees (one root, no self-parent, loop-prevention triggers as a deliberate exception) + 7 tree checks; .gitattributes; ADR-001/002 updated. ~9 commits pushed | Session 1: ES mapping design → 003_users_access | none |
| 2026-12-07 | Reviewed and accepted ADR-001 to 003 (committed + pushed). Key changes: GlobalUserId (TenantId×10^10+UserId), DbServer/SearchCluster tables with AES-GCM encrypted passwords, touch rule + RowVersion as ES version, stakeholderTypeKey, linkedDocuments, creatorName indexed, deleted docs removed from ES, single root per tree, rules ES-only (no SQL compiler), platform boundary, CustomRuleAttribute, user status handling, TTLs 60/15 min | Update context files; SQL scripts for TenantConfig | ADR-001 TenantId limit line; .gitattributes |
| 2026-12-06 | mssql extension connected; TenantConfig DB created. Designed tenancy, P2P document model, search index and access control; ADR-001 to 003 drafted (Proposed) | Review ADRs; SQL scripts for TenantConfig + Tenant_Acme | ADR review pending |
| 2026-12-02 | Repo, folders, Docker Compose (SQL Server 2022, ES 9.3.2, Kibana) running and verified | Design SQL schema | none |
| 2026-11-30 | Project planned, stack decided, context file created | Install tools; start Week 1 | Confirm OS + RAM |
