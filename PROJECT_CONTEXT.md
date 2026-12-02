# PROJECT_CONTEXT.md

> Paste this file at the start of any AI chat (Claude, Gemini, DeepSeek) before asking for help.
> Update the "Progress" and "Session Log" sections at the end of every work session.

## 1. Project Summary
**Name (working):** Multi-Tenant Search & Access Control Platform
**Owner:** Manas Khande
**Goal:** An open-source portfolio project showing deep expertise in SQL, Elasticsearch, NoSQL, and Role-Based Access Control (RBAC) in a multi-tenant SaaS setting.
**Domain:** Product / procurement catalog (items, suppliers, categories, prices) shared by multiple tenant companies.
**Timeline:** 4 weeks, ~3 hours/day, 5–6 days/week. Start: Dec 2026.

## 2. Tech Stack (decided — do not change without updating this file)
| Layer | Technology |
|---|---|
| Backend | .NET 10, C#, ASP.NET Core Web API |
| System of record | SQL Server 2022 Developer (Docker) |
| Search | Elasticsearch 9 + Kibana (free/basic license) |
| Change capture | Debezium (SQL Server CDC connector) |
| Message queue | Redpanda (Kafka-compatible) |
| NoSQL (documents) | MongoDB — tenant config + audit log |
| Cache | Redis — resolved user permissions |
| Load testing | k6 |
| Runtime | Docker Compose (local only, no cloud) |

## 3. Architecture (target)
```
Client → .NET Web API ──(writes)──> SQL Server
              │                         │ CDC
              │                         ▼
              │                 Debezium → Redpanda → .NET Indexer Worker → Elasticsearch
              │
              ├──(search, RBAC-filtered)──> Elasticsearch
              ├──(permission lookup)──> Redis (cache) ← SQL Server (roles/permissions)
              └──(tenant config, audit events)──> MongoDB
```

## 4. Key Design Decisions
- **Multi-tenancy:** shared database, `TenantId` column on every tenant-owned table; `tenant_id` field on every ES document.
- **RBAC enforced in application layer** (not Elastic's paid document-level security). Every search query gets mandatory tenant + permission filters injected by a central query builder — no endpoint builds raw ES queries.
- **Row-level security:** SQL Server RLS policies as a second line of defense.
- **Field-level security:** sensitive fields (e.g. `CostPrice`, `SupplierContact`) removed from responses based on permissions.
- **Zero-downtime reindex:** versioned ES indices behind an alias; swap alias after rebuild.
- **Leak tests:** automated tests that attempt cross-tenant and over-privilege access and must always fail.
- No employer code, schemas, or data reused — all original.

## 5. Planned Folder Structure
```
/src
  /Api              ASP.NET Core Web API
  /Indexer          Worker service: Redpanda → Elasticsearch
  /Core             Domain models, RBAC, query builder
  /Infrastructure   SQL, ES, Mongo, Redis clients
  /DataGenerator    Generates 10M+ rows of fake data
/tests
  /UnitTests
  /SecurityTests    Cross-tenant leak tests
/load-tests         k6 scripts
/docker             docker-compose.yml, init scripts
/docs               ADRs (architecture decision records), diagrams
```

## 6. Conventions
- C#: PascalCase types/methods, camelCase locals, async methods end in `Async`.
- SQL tables: PascalCase singular (`Item`, `Supplier`, `TenantUser`).
- ES indices: `items_v{N}` behind alias `items`.
- Commit after every small working step. Message format: `feat:`, `fix:`, `test:`, `docs:`.
- Dummy credentials only (in docker-compose / `.env.example`). Never commit real secrets.

## 7. Plan & Progress
### Week 1 — Foundation
- [ Done ] Install tools (Docker, .NET 10 SDK, Git, VS Code)
- [ Done ] Repo + folder structure + this file committed
- [ Done ] docker-compose: SQL Server + Elasticsearch + Kibana running
- [ ] SQL schema (tenants, items, suppliers, categories)
- [ ] Data generator (start 100k rows → scale to 10M)
- [ ] Basic search API over Elasticsearch (initial bulk load)

### Week 2 — Sync Pipeline
- [ ] Enable SQL Server CDC
- [ ] Debezium + Redpanda in docker-compose
- [ ] Indexer worker: consume events → upsert/delete in ES
- [ ] Measure sync lag (target < 1s)
- [ ] Zero-downtime reindex via alias swap

### Week 3 — RBAC
- [ ] Roles, permissions, user-role tables
- [ ] Central RBAC-aware ES query builder
- [ ] SQL Server row-level security
- [ ] Field-level filtering
- [ ] Redis permission cache + invalidation
- [ ] Security leak test suite

### Week 4 — NoSQL, Numbers, Polish
- [ ] MongoDB tenant config + audit log
- [ ] k6 load tests: p95 latency, throughput
- [ ] README with architecture diagram + measured results
- [ ] ADRs in /docs
- [ ] Final resume bullets

## 8. Measured Results (fill in as you go)
| Metric | Value |
|---|---|
| Rows in SQL | |
| ES sync lag (p95) | |
| Search latency (p95) | |
| Throughput (req/s) | |
| Reindex time (full) | |
| Leak tests passing | |

## 9. Session Log (newest first)
| Date | What was done | Next step | Open issues |
|---|---|---|---|
| 2026-12-02 | Repo, folders, Docker Compose (SQL Server 2022, ES 9.3.2, Kibana) running and verified | Design SQL schema | none |
| 2026-11-30 | Project planned, stack decided, context file created | Install tools; start Week 1 | Confirm OS + RAM |
