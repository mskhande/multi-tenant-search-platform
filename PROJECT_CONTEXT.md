# PROJECT_CONTEXT.md

> Paste this file at the start of any AI chat (Claude, Gemini, DeepSeek) before asking for help.
> Update the "Plan & Progress" and "Session Log" sections at the end of every work session.
> Design details live in `/docs/adr` (ADR-001 to ADR-003, Accepted). Read them before changing the design.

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
| SQL tool | VS Code "SQL Server (mssql)" extension (run query: Ctrl+Shift+E) |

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
  `UserLogin` (GlobalUserId PK, Email unique, TenantId computed + FK, Status).
- **GlobalUserId = TenantId × 10^10 + UserId** (BIGINT). UserId from a SEQUENCE in the tenant DB.
  Stored in both `UserLogin` and the tenant `User` table (set once, for support). One `UserKey`
  helper builds/splits it. Every request checks token tenantId = GlobalUserId / 10^10.
- User creation: email free? → next UserId → insert User (Pending) → insert UserLogin → Active.
- Credentials: AES-GCM encrypted passwords, one common key, key-version byte. Rotation =
  update row + clear cache + rebuild client (no restart). Ops console tool (set/get/decrypt),
  reveals audited. `.env` holds only 2 bootstrap secrets: `ENCRYPTION_KEY`, TenantConfig connection.
- A heavy tenant moves to a dedicated SQL server / ES cluster by config only.
- ES: one index per tenant for all document types. `acme_v1` → alias `acme`;
  filtered aliases per type on `docTypeId` (`acme_purchaseorders`, ...).
- Accepted trade-off: one credential per server/cluster shared by its tenants.
  Future: per-tenant scoped ES API keys.

**ADR-002 Document model & search index**
- Master tables: `DocumentType`, `DocumentStatus` (DocTypeId, StatusId), `StakeholderType`,
  three tree tables `Category` / `Organisation` / `Region` (NodeId, ParentId, Name, Status).
- Common tables: `Document` (CreatorId = GlobalUserId, RowVersion), `Document_Stakeholder`
  (StakeholderId = GlobalUserId, StakeholderTypeId), `Document_Category/_Organisation/_Region`.
- 5 document types: header (PK = DocumentId) + lines; Contract also has `ContractClause`.
- **Touch rule:** every change to a document updates its `Document` row in the same transaction;
  `RowVersion` (read with the data) is the ES external version. Enforced by one write path +
  build test + consistency checker. `ModifiedOn` (UTC, set by SQL) is for people.
- Deleted documents are removed from ES (versioned delete).
- Search doc: merged mapping, `dynamic: strict`, IDs as `long`, stakeholders/lines/clauses as
  plain `object` (no `nested`), hierarchy as `{ mapped: [{id,name}], path: [{id,name}] }`.
- `stakeholderTypeKey = stakeholderId × 1000 + stakeholderTypeId` (exact pairing without nested).
  Limits system-wide TenantId to ≤ 922,336.
- `linkedDocuments: { contract: [4501], requisition: [2101] }`: IDs only, 1 level, stored on the
  referencing document. Keys are fixed technical names; display names in master tables.
- `creatorName` indexed and searchable (landing page = one ES call). Stakeholder names not indexed.
- No descendants stored.

**ADR-003 Access control**
- Visibility only. Approval/amount limits belong to document workflows.
- Platform boundary: search platform owns lists, search, filters, sorting, relevance and the
  document-open access check; product teams own detail pages and their data.
- Users get activities (access levels) directly. Roles are templates at user creation only.
  All user references in the tenant DB use GlobalUserId.
- `AccessRule` (DocTypeId + ActivityId → Expression), e.g.
  `Creator | Stakeholder | (Cat & Org & Reg)`. No activity → default rule `Creator`.
- `CustomRuleAttribute`: governed extension point (UserRef / Tree fields under `custom.*`).
  Phase 1 builds built-in tokens only.
- `DocumentTypeSetting`: direction per dimension (Down / Both) per tenant + doc type.
- Missing mapping or grant → that part fails (deny). One root per tree (filtered unique index);
  admin = grants on the three roots.
- **Rules run only in Elasticsearch** (one compiler). Document-open check = `ids` + access
  filter in ES; skipped right after creation. No SQL compiler, no equivalence tests.
- User status checked at login and on every cache miss; deactivation clears the user's cache
  via CDC → next request 401.
- Cache: `rules:{tenantId}` (TTL 60 min) + hash `dac:{tenantId}` → `{globalUserId}` (TTL 15 min);
  invalidated via CDC.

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
/sql                Schema scripts (TenantConfig, tenant template, reference data)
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
- Money `DECIMAL(19,4)`, quantities `DECIMAL(18,4)`, dates `DATETIME2` (UTC).
- C#: PascalCase types/methods, camelCase locals, async methods end in `Async`.
  Magic numbers (e.g. the 10^10 and 1000 multipliers) as named constants in one place.
- SQL tables: PascalCase singular (`Document`, `PurchaseOrderLine`); link tables `Document_Category`.
- ES: index `{tenant}_v{N}`, alias `{tenant}`, filtered aliases `{tenant}_{doctype}s`;
  fields camelCase.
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
- [ ] Small fix: ADR-001 TenantId limit 922,337,202 → 922,336 (system-wide, due to stakeholderTypeKey)
- [ ] Small fix: `.gitattributes` for line endings (LF/CRLF warning)
- [ ] Remaining design: ES mapping (field by field), indexer flow, search API shape
- [ ] SQL scripts: TenantConfig tables (Tenant, DbServer, SearchCluster, UserLogin)
- [ ] SQL scripts: tenant template (`Tenant_Acme`): master tables, trees (single root),
      users/activities/grants, Document + 5 doc types, AccessRule, DocumentTypeSetting,
      CustomRuleAttribute, UserIdSeq; reference data
- [ ] Credential encryption (AES-GCM) + ops console tool
- [ ] Second tenant (`Tenant_Globex`) from the same template
- [ ] Data generator (trees, users, 5 doc types; 100k → millions)
- [ ] ES index + aliases + initial bulk load
- [ ] Rule engine: parser + ES compiler + leak tests
- [ ] Search API (keyword, filters, aggregations, access filter) + document-open access check
- [ ] Leak test suite

### Phase 2 — Sync & Operations
- [ ] Enable SQL Server CDC per tenant DB
- [ ] Debezium + Redpanda in docker-compose
- [ ] Indexer: build search doc from header + lines + mappings + stakeholders + links;
      versioned upserts/deletes with RowVersion, re-read SQL state, retries, dead-letter queue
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
Line splits; attachments as child documents; custom attributes (flattened / key-value);
per-tenant search tuning; "Why can I see this?" panel; rule-level direction override;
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
| 2026-12-07 | Reviewed and accepted ADR-001 to 003 (committed + pushed). Key changes: GlobalUserId (TenantId×10^10+UserId), DbServer/SearchCluster tables with AES-GCM encrypted passwords, touch rule + RowVersion as ES version, stakeholderTypeKey, linkedDocuments, creatorName indexed, deleted docs removed from ES, single root per tree, rules ES-only (no SQL compiler), platform boundary, CustomRuleAttribute, user status handling, TTLs 60/15 min | Update context files; SQL scripts for TenantConfig | ADR-001 TenantId limit line; .gitattributes |
| 2026-12-06 | mssql extension connected; TenantConfig DB created. Designed tenancy, P2P document model, search index and access control; ADR-001 to 003 drafted (Proposed) | Review ADRs; SQL scripts for TenantConfig + Tenant_Acme | ADR review pending |
| 2026-12-02 | Repo, folders, Docker Compose (SQL Server 2022, ES 9.3.2, Kibana) running and verified | Design SQL schema | none |
| 2026-11-30 | Project planned, stack decided, context file created | Install tools; start Week 1 | Confirm OS + RAM |
