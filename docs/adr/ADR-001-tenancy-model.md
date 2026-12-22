# ADR-001: Tenancy Model

- **Status:** Accepted
- **Date:** 2026-12-06 (proposed), 2026-12-07 (accepted), 2026-12-09, 2026-12-10 (updated), 2026-12-11 (reference fix, dev-only login), 2026-12-12 (alias helper, test tenants, generator safety)
- **Decider:** Manas Khande

## Context

The platform serves multiple client companies (tenants) from one deployment. One tenant's
data must never be visible to another, in SQL or in search.

Prior production experience with two models informs this decision: database per client
(at two companies) and index per client on a shared Elasticsearch cluster, with a
configuration database mapping each tenant to its connection details.

## Decision

**Rule: never store more than one tenant's data in the same database or index.**

### SQL: database per tenant + configuration database

- One database per tenant (`Tenant_Acme`, `Tenant_Globex`, ...), all with the same schema.
- A configuration database, **`TenantConfig`**, holds:

```
Tenant
  TenantId          INT PK        stable, never reused
  Name
  DbServerId        INT FK -> DbServer
  DatabaseName                    e.g. "Tenant_Acme"
  SearchClusterId   INT FK -> SearchCluster
  SearchIndexAlias                tenant's main ES alias, e.g. "acme"
  Status            TINYINT       Active / Inactive (tenants are deactivated, never deleted)

DbServer
  DbServerId        INT PK
  Host                            e.g. sql-shared-01,1433
  Username                        plain (not a secret)
  PasswordEncrypted VARBINARY     AES-GCM: [keyVersion][nonce][tag][cipher]

SearchCluster
  ClusterId         INT PK
  Endpoint                        e.g. https://es-shared-01:9200
  Username                        plain (not a secret)
  PasswordEncrypted VARBINARY     AES-GCM: [keyVersion][nonce][tag][cipher]

UserLogin
  GlobalUserId      BIGINT PK     TenantId x 10^10 + UserId
  Email             unique
  TenantId          INT FK -> Tenant   computed from GlobalUserId (persisted)
  IsActive          BIT           1 = can log in (default 1; see creation order)
```

- Two access switches: `Tenant.Status` (whole company) and `UserLogin.IsActive` (one person).
  If `UserLogin` OR the tenant's `User` table says inactive -> deny.
  No status on `DbServer` / `SearchCluster` (operations decide on cleanup).

- **Login:** email -> `UserLogin` -> GlobalUserId + TenantId -> tenant DB -> user loaded -> token issued.
- **Requests:** token carries `tenantId` + `globalUserId` only -> `TenantResolver` checks they
  match, reads the tenant (cached) -> API builds the connection from `DbServer` +
  `DatabaseName` and connects.
- All reads of `TenantConfig` go through `TenantResolver` only.
- Search connection details live in `SearchCluster`; many tenants share a cluster. A heavy
  tenant moves to a dedicated cluster by changing `SearchClusterId` (config only, no code).
  The same applies to SQL via `DbServerId`.
- Per-tenant search tuning lives in the tenant's own database (e.g. `SearchFieldBoost`,
  ADR-004), not in `TenantConfig`.

### User identity: GlobalUserId

- Each tenant DB creates its own `UserId` (from a SEQUENCE).
- Platform-wide id: `GlobalUserId = TenantId x 10,000,000,000 + UserId` (BIGINT).
  Limits: UserId < 10^10 (CHECK constraint); TenantId <= 922,336 (system-wide limit due to stakeholders.typeKey in ADR-004).
- Stored in both `UserLogin` and the tenant's `User` table, set once and never updated,
  so support can match logs, cache and DB rows with a plain query.
- Built and split only by one helper (`UserKey`) in `/Core`.
- **Creation order:** email free in `UserLogin`? -> next UserId -> insert `User`
  (`IsActive = 0`) in tenant DB -> insert `UserLogin` -> set `User.IsActive = 1`.
  A failure leaves the user inactive (cannot log in). A half-created user = `IsActive = 0`
  with no `UserLogin` row; a retry or cleanup job resolves it.
- The tenant always comes from the caller's token, never from the request body
  (e.g. when an admin creates a user from the UI).

### Credentials (SQL servers and search clusters)

- Same pattern for `DbServer` and `SearchCluster`: plain username, AES-GCM encrypted
  password, one common key.
- One credential per SQL server / ES cluster, shared by the tenants on it.
- A key-version byte at the start of each encrypted value allows the key to be changed later.
- Rotation: update the row -> clear cache -> rebuild that server's / cluster's client.
  No restart.
- Ops console tool (not an API endpoint): set / get / decrypt a password.
  Every reveal is logged to the MongoDB audit log.
- Bootstrap secrets (only these two live outside the DB, in `.env`, gitignored):
  `ENCRYPTION_KEY` and the `TenantConfig` connection string. `appsettings.json` holds
  placeholders only; environment variables override them.

### Elasticsearch: index per tenant

- One index per tenant holding **all document types** (merged mapping, see ADR-004).
- Versioned index behind an alias; filtered aliases per document type on `docTypeId`:

```
acme_v1 (index)            -> alias: acme
  acme_requisitions        -> docTypeId = 1
  acme_purchaseorders      -> docTypeId = 2
  acme_goodsreceipts       -> docTypeId = 3
  acme_invoices            -> docTypeId = 4
  acme_contracts           -> docTypeId = 5
```

- Index count = tenant count, not tenants x document types.
- **Alias naming rule:** `{tenantAlias}_{lowercase(DocTypeKey)}s` (ES index and alias names
  must be lowercase), e.g. DocTypeKey `purchaseOrder` -> `acme_purchaseorders`. Aliases are
  created by the provisioning tool, not stored in the mapping file. One helper in `/Core`
  (e.g. `SearchNames.DocTypeAlias("acme", "purchaseOrder")` -> `acme_purchaseorders`) builds
  every alias name; the provisioning tool (create) and the query builder (query) both use it, so
  they can never disagree. Field names (`linkedDocuments.purchaseOrder`) use the key as is.
- **Mapping file:** one template for all tenants, `es/tenant-template/index_v1.json` (ADR-004).
- **Local settings (this project):** 1 primary shard, 0 replicas (single node), refresh
  interval 1 s (fits the p95 < 1 s sync target); refresh is turned off (`-1`) during the
  initial bulk load and restored afterwards.
- **Changes that need a new index** (more shards, analyzer or field-type changes): create
  `acme_v2` beside `acme_v1` -> bulk load from SQL or `_reindex` -> replay changes made since
  the load started (RowVersion makes replays safe) -> verify -> swap `acme` **and all filtered
  aliases** in one atomic `_aliases` call -> keep `v1` for rollback for a few days, then delete.

### Production deployment (documented, not built in this project)

| Tier | Cluster | Shards / replicas | Snapshots |
|---|---|---|---|
| Regular tenants | Shared | 1 / 1 | Daily |
| Critical / high-transaction tenants | Dedicated, 3+ nodes across availability zones (shard allocation awareness) | 1 / 2 | Hourly |

- 1 primary shard per tenant by default (Elastic's general guidance: about 10-50 GB per
  shard); a growing tenant moves to a new index with more shards (above).
- Replicas give **high availability** (node loss); **snapshots** give disaster recovery
  (region loss, bad writes, bulk deletes). Replicas copy a mistake instantly; snapshots do not.
- Snapshots go to blob storage **in another region**, 30-day retention, managed by Snapshot
  Lifecycle Management. ES snapshots are incremental in storage and complete when restored.
- Index per tenant allows restoring **one tenant** without touching others.
- **Recovery:** restore the latest snapshot -> replay changes since the snapshot from SQL /
  CDC (RowVersion rejects older versions). Deletes are replayed too, because documents are
  soft-deleted (`IsDeleted = 1` touches the `Document` row). The consistency checker is the
  final safety net.
- Restores are tested regularly.

**Test data in production:** real tenants never hold test data. QA sanity and leak tests run in
one or two dedicated **test tenants**, created by the data generator (planted `ZZ-Test` data,
`docs/test-data.md`). Generator safety:
- **Built in this project:** an explicit `--tenant` (exact `==` match on the name, no default)
  that must be in the generator's allow-list of test tenants; the first load runs only on a
  tenant with no users and no documents (fixed IDs need an empty database). QA's own data,
  created later through the application, is never wiped: the generator runs once per tenant.
- **Production (documented, not built):** the allow-list file is owned by senior DevOps engineers
  (CODEOWNERS, protected branch); the generator runs on shared environments only through the
  DevOps pipeline with its own credential, never with a person's credentials; every run is
  audited. Developers read and run it locally against local databases only.

## Options Considered

| Option | SQL | Elasticsearch | Verdict |
|---|---|---|---|
| Shared everything | One DB, `TenantId` on every table + RLS | One index, `tenant_id` field | Rejected: one missed filter leaks data |
| Shared index per entity | DB per tenant | `items` index, filtered alias per tenant | Rejected: tenants share an index |
| Index per tenant per entity | DB per tenant | `acme_items`, `acme_suppliers`, ... | Rejected: index count grows as tenants x entities |
| **Index per tenant, merged mapping** | **DB per tenant** | **One index per tenant, `docTypeId` field** | **Chosen** |

## Consequences

**Positive**
- Physical isolation per tenant in both SQL and search.
- No `TenantId` column or row-level security needed inside tenant databases.
- One reindex / alias swap per tenant covers all document types.
- A heavy tenant can move to a dedicated SQL server or ES cluster by configuration only.

**Negative / work this creates**
- **Routing becomes the security boundary.** Resolving the wrong tenant means connecting to
  the wrong database or index. Leak tests target `TenantResolver` and the query builder.
- **Schema changes** must reach every tenant DB -> a migration runner is needed.
- **Onboarding** needs a provisioning step: create DB, apply schema, enable CDC, create
  index and aliases, register in `TenantConfig`.
- **CDC:** Debezium watches multiple databases; CDC is enabled per tenant DB.
- **User creation spans two databases** (no shared transaction) -> the user stays inactive
  until both inserts succeed; retry / cleanup handles partial failures.
- **Accepted trade-off:** tenants on a server / cluster share one credential. Isolation
  relies on `TenantResolver`, alias-only access and leak tests, not on database or ES
  permissions.

## Safeguards
- The application never queries a raw index name, only aliases supplied by `TenantResolver`.
- A request without a resolved tenant is rejected. No default tenant, no generic token.
- Automated leak tests attempt cross-tenant access and must always fail.
- Every request checks that the token's `tenantId` equals `GlobalUserId / 10^10`;
  a mismatch is rejected and logged.
- `UserLogin` holds only routing columns (no names or personal data beyond email);
  only `TenantResolver` and auth code read it.
- The tenant is always taken from the caller's token, never from the request body.
  Only the provisioning tool sets a TenantId explicitly (first admin of a new tenant).
- **Dev-only login endpoint** (email -> token for that one user, for demos and tests without a
  UI) is registered only in the Development environment and never deployed. It issues the
  same identity-only token (`tenantId` + `globalUserId`) as the real login: one user, never a
  generic or shared token.

## Out of Scope
- One user belonging to multiple tenants.
- Per-tenant ES API keys scoped to the tenant's indices (could be created automatically
  during onboarding).
