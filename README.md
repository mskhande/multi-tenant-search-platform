# Multi-Tenant Search & Access Control Platform

**Status: Phase 1 of 3, in progress.** Built in public. This page says plainly what exists today and what is planned.

An open-source platform for searching business documents across many client companies (tenants), where every search result is filtered by who the user is and what they are allowed to see. The domain is procure-to-pay (P2P): requisitions, purchase orders, goods receipts, invoices and contracts.

![Target architecture](docs/architecture.png)

*The diagram shows the target architecture. Parts marked "planned" are not built yet.*

## Key ideas

- **No bypass, not even for admins.** Every query, including search counts and the "can I open this document?" check, carries an access filter. Admins get the same filter with grants on the top of each tree; there is no "skip access" flag.
- **Access rules compiled to Elasticsearch.** Rules such as `Creator | Stakeholder | (Category & Organisation)` are parsed and turned into an Elasticsearch filter. One compiler, used everywhere.
- **Up-and-down visibility on large trees.** Category, organisation and region trees (designed for a 65,000-node category tree). Documents store their ancestors, never descendants, so the filter does not grow with the tree.
- **Strict tenant isolation.** One SQL Server database and one Elasticsearch index per tenant. The login token carries identity only (tenant and user), never permissions.
- **Proof before claims.** Leak tests use planted documents and test users with exact expected counts, so a wrong result is caught as a number mismatch.

## What exists today

| Area | Status |
|---|---|
| Docker Compose: SQL Server 2022, Elasticsearch 9.3.2, Kibana | ✅ Built |
| `TenantConfig` database (tenant routing, user logins) | ✅ Built |
| Tenant schema template: 39 tables, 1 sequence, 1 view, 3 triggers | ✅ Built |
| Reference data (document types, statuses, activities, access rules, tree roots) | ✅ Built |
| Two tenant databases from the same template (`Tenant_Acme`, `Tenant_Globex`) | ✅ Built |
| PASS/FAIL SQL check scripts: 73 checks | ✅ All passing |
| Elasticsearch mapping (`es/tenant-template/index_v1.json`, 132 fields, strict) | ✅ Designed, not yet loaded |
| Architecture decisions (ADR-001 to ADR-004) and test-data specification | ✅ Written |

There is no C# code in the repository yet; it starts with the data generator.

## Roadmap

**Phase 1: core (target end of December 2026)**
- Data generator (C# + Bogus, fixed seed): 1M documents, planted leak-test data
- Elasticsearch index, aliases and first bulk load
- Rule engine: parser + Elasticsearch compiler
- Search API, global search with per-type counts, document-open check
- Leak test suite

**Phase 2: sync and operations (target January–February 2027)**
- Change-data capture: SQL Server CDC → Debezium → Redpanda → .NET indexer, using `ROWVERSION` as the Elasticsearch version
- Measured sync lag
- Redis cache for rules and per-user access filters, cleared by the same change events
- k6 load tests on 1M documents (target: p95 < 50 ms with access filters on)
- MongoDB audit log, zero-downtime reindex, index consistency checker

**Phase 3: UI and agent (from February 2027)**
- Blazor demo UI with a "log in as" switcher
- AI search agent (Python + LLM) that calls the API with the user's own token, so it can never see more than the user

Measured results will be added here as they exist. No numbers are claimed before they are measured.

## Design documents

| Document | What it covers |
|---|---|
| [ADR-001: Tenancy model](docs/adr/ADR-001-tenancy-model.md) | Database and index per tenant, tenant routing, user identity, credentials, test tenants |
| [ADR-002: Document model](docs/adr/ADR-002-document-model.md) | P2P schema, reference data, change tracking and versioning |
| [ADR-003: Access control](docs/adr/ADR-003-access-control.md) | Rules, activities, tree direction, no-bypass policy, caching, edge cases |
| [ADR-004: Search index](docs/adr/ADR-004-search-index.md) | Search document shape, strict mapping, global search and boosts |
| [Test data specification](docs/test-data.md) | Data generator rules, planted leak-test users and documents, expected counts |

## Running what exists today

Requirements: Docker Desktop, and a SQL client (VS Code with the "SQL Server (mssql)" extension, or SSMS).

1. Copy `.env.example` to `.env` and set your own local passwords.
2. Start the containers: `docker compose up -d`
3. Connect to `localhost,1433` and run, in order:
   - `sql/tenantconfig/` scripts, then `sql/tenantconfig/tests/`
   - `sql/tenants/acme/000_create_database.sql`
   - In `Tenant_Acme`: `sql/tenant-template/001` to `007`, then the scripts in `sql/tenant-template/tests/`
4. Every check script prints PASS or FAIL per check and a summary.

All credentials in this repository are local dummies. Never commit a real `.env`.

## Tech stack

.NET 10 · SQL Server 2022 · Elasticsearch 9.3.2 · Debezium · Redpanda · Redis · MongoDB · k6 · Blazor · Docker Compose

## About

Built by Manas Khande. It applies lessons from 11+ years of building multi-tenant search and access-control systems in production, redesigned from scratch. All code, schemas and data are original.

License: MIT
