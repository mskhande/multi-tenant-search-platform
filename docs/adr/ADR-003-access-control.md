# ADR-003: Access Control Model

- **Status:** Accepted
- **Date:** 2026-12-06 (proposed), 2026-12-07 (accepted)
- **Decider:** Manas Khande

## Context

Users must see only the documents they are entitled to, both in search and when opening a
document. Access depends on who created a document, who is a stakeholder on it, and where it
sits in three hierarchies (Category, Organisation, Region).

Lessons from a past production incident shape this design: a shared generic auth token with
wrong permissions caused wrong access-control results to be cached, and standard users saw
admin-level data across tenants for about a year. Hence: no hidden defaults, least privilege,
empty values never mean "everything", and every access result must be traceable.

## Scope

This engine decides **visibility only** (who can see a document). Authorisation of actions
(approve, edit, pay), including amount limits, belongs to each document type's workflow.

**Platform boundary:**
- **The search platform owns:** landing pages (lists), global search, advanced filters,
  sorting, relevance, and the access check when a document is opened.
- **Product teams own:** what a document's detail page shows and where that data comes from
  (SQL, MongoDB, ES or elsewhere). A detail page calls the platform's access check first,
  then loads its own data.

## Decision

### Users and activities (tenant DB)

```
User                  UserId BIGINT PK (SEQUENCE), GlobalUserId BIGINT UNIQUE,
                      Email, FirstName, LastName,
                      Status TINYINT (Pending / Active / Inactive), ManagerGlobalUserId
Activity              ActivityId INT PK, ActivityName (reference only)
UserActivity          GlobalUserId, ActivityId
User_Category         GlobalUserId, CategoryId     grants: stored as assigned, not expanded
User_Organisation     GlobalUserId, OrgId
User_Region           GlobalUserId, RegionId
```

- All user references use the **GlobalUserId** (ADR-001), the same value stored in ES
  (`creatorId`, `stakeholders.stakeholderId`).
- Activities are **access levels** assigned directly to users.
- **Roles are templates used at user creation** (selecting "Buyer" pre-fills activities).
  Roles are not stored against users; only activities are. Changing a template later does
  not change existing users.

### Rules: an expression per document type and activity

```
AccessRule
  RuleId        BIGINT PK
  DocTypeId     INT FK -> DocumentType
  ActivityId    INT FK -> Activity
  Expression
```

| Access level | Example expression |
|---|---|
| Restricted | `Creator` |
| Semi-restricted | `Creator \| Stakeholder` |
| Full | `Creator \| Stakeholder \| (Cat & Org & Reg)` |

- Grammar: `Creator`, `Stakeholder`, `Cat`, `Org`, `Reg`, registered custom tokens (see
  below), operators `|` (OR) and `&` (AND), parentheses. The expression defines which
  dimensions apply to each document type.
- Within one dimension, multiple grants combine with OR.
- Expressions are validated on save: unknown tokens or bad brackets are rejected.
- **No activity** -> default rule `Creator`.

### Custom rule attributes (extension point)

A product team that needs access on an extra field (for example a Reviewer, or a cost-centre
tree) requests it from the search team, who registers it:

```
CustomRuleAttribute        (in each tenant DB)
  AttributeId   INT PK
  Token                     e.g. "Reviewer", used in expressions
  DocTypeId     INT FK -> DocumentType
  EsField                   e.g. "custom.reviewerId"
  Kind          TINYINT     1 = UserRef, 2 = Tree
```

- **UserRef:** matches when the field equals the current user's GlobalUserId.
- **Tree:** same `mapped` / `path` shape and Down / Both logic as Category, Org and Region.
- Custom fields live under `custom.*`, are numeric, and are added to the mapping explicitly
  (`dynamic: strict` stays).
- Fields are added only through this governed process (product team -> search team), not
  from a UI, so mapping growth stays controlled.
- **Phase 1 builds only the built-in tokens.** The extension point is designed now; a demo
  attribute can follow later.

### Hierarchy direction: per tenant + document type + dimension

```
DocumentTypeSetting        (in each tenant DB)
  DocTypeId           INT PK, FK -> DocumentType
  CategoryDirection   TINYINT   0 = Down, 1 = Both
  OrgDirection        TINYINT
  RegionDirection     TINYINT
```

Evaluation for one dimension (Region shown):
- **Down:** `region.path.id` contains any of the user's grants
- **Both:** Down **OR** `region.mapped.id` contains any ancestor of the user's grants

Ancestors are matched against `mapped` (where the document is tagged), not `path`.
Otherwise a Mumbai user would see Delhi documents through their shared ancestors.

Example tree `Asia(1) > India(2) > Mumbai(3), Delhi(4)`, user granted Mumbai, direction Both:

| Document | mapped | path | Down: 3 in path? | Up: 2 or 1 in mapped? | Visible |
|---|---|---|---|---|---|
| Mumbai | [3] | [1,2,3] | yes | no | yes |
| Asia | [1] | [1] | no | yes | yes |
| Delhi | [4] | [1,2,4] | no | no | **no** |

### Tree roots and tenant admin

- Each tree table has **exactly one root** (`All Categories`, `All Organisations`, `Global`),
  created during tenant provisioning and never deleted.
- Enforced by a filtered unique index per tree table, e.g.
  `CREATE UNIQUE INDEX UX_Category_SingleRoot ON Category (ParentId) WHERE ParentId IS NULL;`
- **Tenant admin** = Full rule with grants on the three roots. No special query path.

### Edge cases (fail safe)

| Situation | Result |
|---|---|
| Document missing a mapping the rule uses | That part of the rule fails |
| User missing a grant the rule uses | That part fails -> effectively `Creator \| Stakeholder` |
| User has no activity | Default rule `Creator` |
| Conflicting activities (e.g. Restricted + Full) | Rejected by the API at user creation; if present anyway, most restrictive applies and a warning is logged |
| User status Pending or Inactive | Deny everything |
| Evaluation error | Deny |

Missing data only ever narrows access, never widens it.

### User status

- Checked **at login** and **during access evaluation** (every cache miss reloads the user).
- **Deactivation:** `User.Status = Inactive` -> CDC -> `HDEL dac:{tenantId} {globalUserId}`
  -> the user's next request misses the cache -> evaluation finds Inactive -> 401 -> UI
  redirects to login -> login is denied. No per-request status check and no token blacklist.

### One rule, one compiler (Elasticsearch)

```
Expression -> parse -> syntax tree -> Elasticsearch bool filter
```

- Access rules run **only in Elasticsearch**. SQL never evaluates rules.
- **Search and lists:** access filter attached to every query.
- **Opening a document:** access check API runs `ids = [documentId]` + access filter in ES.
  Found -> allowed; not found -> 403.
- **Right after creation:** the access check is skipped for the creator (the document may not
  be indexed yet; the save response returns the saved document).
- The central query builder is the only code that builds access filters or ES queries.

### Caching (two levels, Redis)

| Level | Key | Content | TTL |
|---|---|---|---|
| 1. Per tenant | `rules:{tenantId}` | Parsed rules + `DocumentTypeSetting` + custom attributes | 60 min |
| 2. Per user | hash `dac:{tenantId}`, field `{globalUserId}` | Evaluated access filter, ready to attach to a query | 15 min |

- Loaded on first request (cache-aside), not only at login.
- The token carries `tenantId` + `globalUserId` only. No permissions in the token.
- **Invalidation**, triggered by CDC events from the existing Debezium pipeline:
  - Rule, setting or custom attribute change -> delete `rules:{tenantId}` and `dac:{tenantId}`
  - User's activities, grants or status change -> `HDEL dac:{tenantId} {globalUserId}`
  - Tree node moved -> delete `dac:{tenantId}`
- TTL is a safety net in case an invalidation is missed.
- A failed or empty evaluation is cached as deny, never as "no filter".
- **Known limitation:** an evaluation in progress during invalidation can write back a stale
  entry, which lives until TTL expiry. Accepted; a version number per tenant would remove it.

## Options Considered

| Rejected | Reason |
|---|---|
| Elasticsearch document-level security | Paid feature; rules must stay in our own tested code |
| Second rule compiler for SQL | Two implementations that must agree; detail pages belong to product teams and use the ES access check |
| Storing descendants for upward visibility | Size and reindex churn on large trees (see ADR-002) |
| Up + Down as the default for every type | Widens access beyond need; upward visibility is a per-type exception |
| Role -> activity mapping stored per user | Roles are only templates; activities alone decide access |
| Separate query path for admins | Root-node grants reuse the same tested logic |
| Amount-based rules in the access engine | Workflow concern, not visibility |
| Per-request user status check / token blacklist | Cache clear on deactivation forces re-evaluation on the next request |

## Consequences

**Positive**
- One rule engine and one compiler; search and document-open checks always agree.
- Clear ownership between the search platform and product teams.
- New access dimensions can be added through custom rule attributes without changing the engine.

**Negative / accepted trade-offs**
- **If Elasticsearch is down,** search, lists and document-open access checks are unavailable.
- **Index lag (~1 s):** a newly created document is not visible in lists until indexed; the
  creator sees it through the save response.
- Correctness depends on the index being right; the consistency checker guards this.

## Safeguards and Tests

**Leak test suite (must always fail to see):**
- Cross-tenant access, including the same local `UserId` in two tenants (different
  GlobalUserIds, so cache entries never collide)
- Mumbai user must not see Delhi documents under direction Both
- Document missing a required mapping
- User missing a grant
- User with no activity sees only own documents
- Conflicting activities fall back to most restrictive
- Deactivated user is denied on the next request
- A second root node is rejected by the database

**Index consistency checker:** periodically samples documents and compares SQL with ES.
It checks that every `mapped.id` appears in `path.id`, that no configured dimension is empty,
and that deleted documents are absent, and re-queues mismatches before users notice.

**Audit:** every change to rules, settings, custom attributes, activities, grants and user
status is written to the MongoDB audit log.

## Future Work
- "Why can I see this?" explanation per search result (which part of the rule matched).
- Rule-level direction override (e.g. `Reg:Both` in an expression) if a tenant needs it per activity.
- Type-specific stakeholder rules (e.g. `Stakeholder:Approver` via `stakeholderTypeKey`).
- A demo custom rule attribute (e.g. `Reviewer`).
