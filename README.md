# Multi-Tenant Search & Access Control Platform

**Status: Phase 1 of 3 is built; Phase 2 (live sync) is next.** Built in public. This page says plainly what exists today and what is planned. No number is claimed before it is measured.

Search for business documents across many client companies (tenants), where every result, count and "can I open this?" check is filtered by who the user is and what they may see. The domain is procure-to-pay (P2P): requisitions, purchase orders, goods receipts, invoices and contracts.

**In one line:** SQL Server per tenant → Elasticsearch index per tenant, with RBAC + ABAC access rules compiled into Elasticsearch filters and checked by automated leak tests: every planted test user must get exactly the expected documents.

![Target architecture](docs/architecture.png)

*Target architecture. Parts marked "planned" are not built yet.*

## Key ideas

- **No bypass, not even for admins.** Every query, including search counts and the document-open check, carries an access filter. Admins get the same filter with grants at the top of each tree; there is no "skip access" flag.
- **Access rules compiled to Elasticsearch.** Rules such as `Creator | Stakeholder | (Category & Organisation)` are parsed and turned into one Elasticsearch filter. One compiler, used everywhere; rules never run in SQL.
- **Up-and-down visibility on large trees.** Category, organisation and region trees (a 65,000-node category tree in the test data). Documents store their ancestors, never descendants, so the filter does not grow with the tree: 8.5 category IDs per document instead of 523 (measured on 1 million documents).
- **Strict tenant isolation.** One SQL Server database and one Elasticsearch index per tenant. The login token carries identity only (tenant and user), never permissions.
- **Proof before claims.** Planted documents and test users have exact expected counts, known by construction, so a wrong result shows up as a number mismatch. 49 leak tests compare the API's answers with them: document IDs, counts and the document-open check.

## What exists today

| Area | Status |
|---|---|
| Docker Compose: SQL Server 2022, Elasticsearch 9.3.2, Kibana, Redis 8 | ✅ Built |
| `TenantConfig` database (tenant routing, user logins) | ✅ Built |
| Tenant schema template: 39 tables, 1 sequence, 1 view, 3 triggers | ✅ Built |
| Reference data (document types, statuses, activities, access rules, tree roots) | ✅ Built |
| Two tenant databases from the same template (`Tenant_Acme`, `Tenant_Globex`) | ✅ Built |
| PASS/FAIL SQL check scripts: 67 tenant checks + 8 TenantConfig checks | ✅ All passing |
| **Data generator** (C# + Bogus, fixed seed, `SqlBulkCopy`, safety checks, `--reset`) | ✅ Built: masters, contracts, P2P chains, planted test data |
| Post-load data checks run by the generator: 10 | ✅ All passing |
| Planted leak-test data (`ZZ-Test` branch, 14 test users, 188 documents) | ✅ Loaded |
| Elasticsearch mapping (`es/tenant-template/index_v1.json`, 132 fields, strict) | ✅ Loaded for both tenants |
| Search document builder: one common read procedure + one per document type, one class per type | ✅ Built |
| Bulk loader: versioned index, count check per type, atomic alias switch | ✅ Built |
| **Rule engine**: parser, rule check, rule picker, Elasticsearch compiler | ✅ Built; planted test users get their exact expected counts |
| **Search API**: search with counts per document type, filters, document-open check (200 / 403 / 401), dev-only login | ✅ Built |
| **Redis cache** for tenant data (rules, type names, search boosts): 1 minute, falls back to SQL | ✅ Built; the per-user cache comes with change events (Phase 2) |
| **Leak test suite** (`tests/SecurityTests`): 49 tests through the real API, SQL Server, Elasticsearch and Redis | ✅ All passing |
| Unit + API tests (xUnit, no servers needed): 110 | ✅ All passing |
| Architecture decisions (ADR-001 to ADR-004) and test-data specification | ✅ Written |

## Measured so far

| Metric | Value |
|---|---|
| Documents generated (`Tenant_Acme`) | 1,000,191 in 7 min 27 s end to end, incl. post-load checks (100,007 in 50 s) |
| Master data generated | 70,219 tree nodes, 3,000 suppliers, 60,000 items, 1,000 users in 7.7 s |
| Repeatability | Same seed → identical data after `--reset` |
| Elasticsearch bulk load (`Tenant_Acme`) | 1,000,191 documents in 3 min 57 s, 2.2 GB, all counts equal to SQL |
| Category IDs stored per document | 8.5 (ancestors) vs 523 (descendants, the rejected design) |
| Leak tests on 1 million documents | 49 of 49 pass: exact document IDs for 10 planted users, both admins equal to SQL totals, inactive users and the other tenant denied, damaged cache copies ignored |
| Search latency, 50 mixed users (20 at the same time) | 95% within 62-64 ms, median 31-32 ms |
| Search latency, admins who may see all 1M documents | 95% within 88 ms, median 42 ms |
| Sync lag | Not measured yet (Phase 2) |

Latency was measured with k6 on **one laptop** that also ran SQL Server, Elasticsearch, Redis and the API, with access
filters and per-type counts on every search, after a warm-up. The first, cold run was slower, and rare slow requests
(up to 1.9 s) are still open: [all runs](load-tests/results/2026-12-24-baseline.md).

## Roadmap

**Phase 1: core (built December 2026)**
- [x] Tenant schema, reference data, two tenants, SQL checks
- [x] Data generator: trees, users, suppliers, items, contracts, P2P chains
- [x] Planted leak-test data, 1M-document showcase run
- [x] Elasticsearch index, aliases and first bulk load
- [x] Rule engine: parser + rule check + Elasticsearch compiler
- [x] Search API, global search with per-type counts, document-open check
- [x] Leak test suite

**Phase 2: sync and operations (target end of January 2027)**
- Change-data capture: SQL Server CDC → Debezium → Redpanda → .NET indexer, using `ROWVERSION` as the Elasticsearch version
- Measured sync lag (target p95 < 1 s)
- Redis: rules cache built (1 minute); next: per-user access filters, both cleared by the same change events
- k6 load tests on 1M documents: baseline done (p95 62-64 ms); target p95 < 50 ms with access filters on, repeated after live sync
- Later: MongoDB audit log, zero-downtime reindex via alias swap, index consistency checker

**Phase 3: UI and agent (from February 2027)**
- Blazor demo UI with a "log in as" switcher
- AI search agent (Python + LLM) that calls the API with the user's own token, so it can never see more than the user

**Idea, not planned yet:** a second consumer of the same change stream feeding a spend-analytics lakehouse (star schema), with the same access rules applied.

## Design documents

| Document | What it covers |
|---|---|
| [ADR-001: Tenancy model](docs/adr/ADR-001-tenancy-model.md) | Database and index per tenant, tenant routing, user identity, credentials, test tenants |
| [ADR-002: Document model](docs/adr/ADR-002-document-model.md) | P2P schema, reference data, change tracking and versioning |
| [ADR-003: Access control](docs/adr/ADR-003-access-control.md) | Rules, activities, tree direction, no-bypass policy, caching, edge cases |
| [ADR-004: Search index](docs/adr/ADR-004-search-index.md) | Search document shape, strict mapping, global search and boosts |
| [Test data specification](docs/test-data.md) | Data generator rules, planted leak-test users and documents, expected counts |

## Running what exists today

Requirements: Docker Desktop, .NET 10 SDK, and a SQL client (VS Code with the "SQL Server (mssql)" extension, or SSMS).

1. Copy `.env.example` to `.env` and set your own local passwords (`MSSQL_SA_PASSWORD`, `REDIS_PASSWORD`) and token signing key (`API_JWT_KEY`).
2. Start the containers: `docker compose up -d`
3. Connect to `localhost,1433` and run, in order:
   - `sql/tenantconfig/` scripts (000–003; 000 creates the database), then `sql/tenantconfig/tests/`
   - `sql/tenants/acme/000_create_database.sql`
   - In `Tenant_Acme`: `sql/tenant-template/001` to `007`, then the scripts in `sql/tenant-template/tests/`
   - Every check script prints PASS or FAIL per check and a summary.
   - `powershell -ExecutionPolicy Bypass -File sql\deploy-search-procedures.ps1` creates the access and search procedures in
     `TenantConfig` and both tenants (needs `Tenant_Globex` too: same steps as Acme).
4. Generate data (test tenants only; the tenant must be in `src/DataGenerator/tenants.json` and empty):
   ```
   dotnet run --project src/DataGenerator -- --tenant Tenant_Acme --docs 100000 --seed 42
   ```
   Add `--reset` to drop and rebuild the test tenant first. The generator prints a summary and waits 10 seconds before it starts, runs the post-load checks, and prints demo personas at the end.
5. Build the search index from SQL (Elasticsearch must be running):
   ```
   dotnet run --project src/SearchLoader -- load Tenant_Acme
   ```
   `show Tenant_Acme <document ID>` prints one complete search document.
6. Check the access rules and see what a user may see:
   ```
   dotnet run --project src/SearchLoader -- rules Tenant_Acme
   dotnet run --project src/SearchLoader -- access Tenant_Acme 10000000003
   ```
   `rules` checks the tenant's rule configuration (exit code 1 on any error). `access` prints, per
   document type, the rule the user gets, how many documents the filter lets through, and (for one
   type) the filter itself. `10000000003` is the planted branch buyer: 55 POs + 6 invoices.
7. Start the search API, then send the requests in `src/Api/search.http` (Visual Studio or the VS Code REST Client):
   ```
   dotnet run --project src/Api
   ```
   Log in as a planted user (no password, Development only), search, and open a visible and a hidden document.
8. Unit and API tests (no servers needed): `dotnet test MultiTenantSearch.slnx`
9. Leak tests (need both tenants loaded, see steps 3-5): `dotnet test tests/SecurityTests`
10. Load test (k6 runs in Docker): start the API with `dotnet run -c Release --project src/Api`, then in a second terminal
   `powershell -ExecutionPolicy Bypass -File load-tests\run.ps1` (add `-Users heavy` for the admins)

All credentials in this repository are local dummies. Never commit a real `.env`.

## Repository layout

```
docs/                 ADRs, test-data spec, architecture diagram
es/tenant-template/   Elasticsearch index settings + mapping (same for every tenant)
sql/tenantconfig/     Tenant routing + user login database
sql/tenant-template/  Tenant schema 001–007 + PASS/FAIL checks (tests/)
sql/tenants/          Per-tenant database creation
sql/tenantconfig/procedures/  Login and tenant routing, first step of every request
sql/tenant-template/migrations/  One-time changes for existing tenants
sql/tenant-template/access/  Read procedures for access (user, rules)
sql/tenant-template/search/  Read procedures for search, one file per owning team
sql/dev/              Read-only queries to explore generated data
src/Api/              Search API (ASP.NET Core) + search.http demo requests
src/DataGenerator/    C# fake-data generator
src/Core/             Search document builder (one class per document type), rule engine, query builder
src/Infrastructure/   SQL Server, Elasticsearch and Redis access
src/SearchLoader/     Bulk load from SQL into Elasticsearch, rule check, access proof
tests/Core.Tests/     Unit tests (xUnit)
tests/Api.Tests/      API tests with SQL and Elasticsearch replaced
tests/SecurityTests/  Leak tests on the real servers
load-tests/           k6 load test + results
```

## Tech stack

.NET 10 · SQL Server 2022 · Elasticsearch 9.3.2 · Debezium · Redpanda · Redis · MongoDB · k6 · Blazor · Docker Compose

## About

Built by Manas Khande ([LinkedIn](https://www.linkedin.com/in/manas-khande-74033354)). It applies lessons from 11+ years of building multi-tenant search and access-control systems in production, redesigned from scratch. All code, schemas and data are original.

License: MIT
