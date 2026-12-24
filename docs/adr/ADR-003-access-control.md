# ADR-003: Access Control Model

- **Status:** Accepted
- **Date:** 2026-12-06 (proposed), 2026-12-07 (accepted), 2026-12-09, 2026-12-10 (updated; global search moved to ADR-004), 2026-12-11 (context wording, technical root, test branch), 2026-12-12 (ConditionType, full token names, rules per type, ID patterns)
- **Decider:** Manas Khande

## Context

Users must see only the documents they are entitled to, both in search and when opening a
document. Access depends on who created a document, who is a stakeholder on it, and where it
sits in three hierarchies (Category, Organisation, Region).

The main risk in a system like this is access that widens silently: a shortcut, a hidden
default or a stale cached result gives no error. Hence: no hidden defaults, least privilege,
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
User                  UserId BIGINT PK (from SEQUENCE UserIdSeq), GlobalUserId BIGINT UNIQUE,
                      Email UNIQUE, FirstName, LastName,
                      IsActive BIT (default 0), ManagerGlobalUserId (FK -> User)
Activity              ActivityId INT PK (= DocTypeId x 1000 + n), ActivityName
UserActivity          GlobalUserId, ActivityId          PK (both)
User_Category         GlobalUserId, CategoryId          PK (both); grants stored as assigned
User_Organisation     GlobalUserId, OrgId               PK (both)
User_Region           GlobalUserId, RegionId            PK (both)
```

- All user references use the **GlobalUserId** (ADR-001), the same value stored in ES
  (`document.creatorId`, `document.stakeholders.id`).
- `IsActive` is the only user state the platform cares about (can the user log in and see
  data?). HR / business states (onboarding, on leave, ...) are the tenant's own concern and
  are not modelled. A new user starts at `IsActive = 0` until creation completes (ADR-001).
- Activities are **access levels** assigned directly to users. IDs follow
  `DocTypeId x 1000 + n` (2001 PO Full, 2002 PO Semi, 2003 PO Admin, 2004 PO Restricted), so
  logs and failed tests are readable; up to 999 activities per type, because the same table
  may also hold product teams' own page permissions (the platform uses only 4 per type).
- **Roles are templates used at user creation** (selecting "Buyer" pre-fills activities).
  Roles are not stored against users; only activities are.

### Rule attributes: every token a rule can use

```
RuleAttribute
  RuleAttributeId  TINYINT PK (fixed IDs: 1-100 built-in, 101-255 custom)
  Token            UNIQUE        word used in expressions
  Kind             TINYINT       1 UserRef · 2 Tree · 3 FixedValue
  EsField                        path in the search document (ES is the source of truth)
  Operator                       ==, !=, >, <, >=, <=            (FixedValue only)
  CompareValue                   e.g. 'false', '0' or '[1, 2, 3]' (FixedValue only)
  IsArray          BIT           1 = CompareValue is a JSON list  (FixedValue only)
  IsCustom         BIT           0 = built-in, 1 = added by a product team (for views)
  DocTypeId        NULL = all document types
```

| Token | Kind | EsField | Compared with |
|---|---|---|---|
| Creator | UserRef | `document.creatorId` | the user's GlobalUserId |
| Stakeholder | UserRef | `document.stakeholders.id` | the user's GlobalUserId |
| Category / Organisation / Region | Tree | `document.category` / `document.organisation` / `document.region` | the user's grants + direction |
| e.g. NotConfidential | FixedValue | e.g. `contract.isConfidential` (a field in the product team's own object) | `== false` |

- **UserRef:** the field equals the current user's GlobalUserId.
- **Tree:** the user's grants, with the Down / Both direction from `DocumentTypeSetting`.
  `EsField` is the tree's base path; the compiler adds `.pathIds` (Down) and `.mapped.id`
  (upward check for Both), because every tree follows the shape contract in ADR-004.
- **FixedValue:** the field compared with a fixed value written in the attribute. With
  `IsArray = 1`, `==` means "is in the list" and `!=` means "is not in the list".
- Product teams decide what to index and where (any field name); the search team registers
  the attribute. The database enforces: FixedValue needs operator + value; other kinds must
  leave them empty; arrays allow only `==` / `!=` and must be valid JSON.
- **Phase 1 builds only the built-in tokens.** Custom attributes are designed now.

### Rules: priority order with activity conditions

```
AccessRule
  RuleId         INT PK (IDENTITY; people identify a rule by type + priority, e.g. "PO / 2")
  DocTypeId      INT FK -> DocumentType
  Priority       SMALLINT      1, 2, 3 ... (UNIQUE per document type)
  IsDefault      BIT           fallback rule, always checked last whatever its Priority
                               (at most one per document type; seeded at 1000, so 3, 4, 5 ... stay free)
  Expression     e.g. Creator | Stakeholder | (Category & Organisation & Region)

AccessRule_Activity              (activity conditions of a rule)
  RuleId         FK -> AccessRule (ON DELETE CASCADE)
  ActivityId     FK -> Activity   (an activity used by a rule cannot be deleted)
  ConditionType  TINYINT       1 = AnyOf (user needs ANY of these)
                               2 = NoneOf (user must have NONE of these)
                               (a future 3 = AllOf needs only the rule engine + the CHECK)
  PK (RuleId, ActivityId)

vw_AccessRule                    readable view: one row per rule with AnyOf /
                                 NoneOf as activity-name lists (for people; code reads
                                 the tables)
```

- **Evaluation per document type:** rules in priority order; the **first rule whose activity
  conditions match the user wins**; then the default rule if the product has one;
  **no match -> deny** (a warning is logged; the user sees nothing, nothing crashes).
- Whether a default rule exists, and what it allows, is the product team's decision
  (recommended: least access, e.g. `Creator`). A default rule has no activity conditions.
- Grammar: tokens from `RuleAttribute`, operators `|` (OR) and `&` (AND), parentheses.
  **`&` and `|` may not be mixed at one level without brackets**: `Creator | (Category & Organisation)`
  is valid, `Creator | Category & Organisation` is rejected, so nobody has to remember a precedence
  rule. Tokens are case-sensitive. Within one tree, multiple grants combine with OR.
- Rules can be written directly in SQL, so they are checked where they live: by the rule check
  and every time they are loaded (see "Rule configuration errors"), not only in a save screen.
- Conditions are rows, not JSON lists, so foreign keys protect them: deleting an activity
  that a "must NOT have" condition uses would otherwise silently widen access.

Example (PO): rule 1 = has *PO Full* or *PO Admin*, and NOT *PO Restricted* ->
`Creator | Stakeholder | (Category & Organisation)`; rule 2 = has *PO Semi* -> `Creator | Stakeholder`;
default -> `Creator`.

**Default rules seeded for every tenant** (`007_reference_data.sql`; product teams may change
them per tenant). Same three priorities for every type; the trees in rule 1 differ:

| Type | Rule 1 (Full or Admin, NOT Restricted) | Rule 2 (Semi) | Default |
|---|---|---|---|
| Requisition, Goods Receipt, Invoice | `Creator \| Stakeholder \| Organisation` | `Creator \| Stakeholder` | `Creator` |
| Purchase Order | `Creator \| Stakeholder \| (Category & Organisation)` | `Creator \| Stakeholder` | `Creator` |
| Contract | `Creator \| Stakeholder \| (Category & Organisation & Region)` | `Creator \| Stakeholder` | `Creator` |

The column was first named `MustHave BIT`; it read like "needs ALL" while meaning "needs ANY",
a dangerous misreading for whoever writes rules or the engine, so it became `ConditionType`.

### Hierarchy direction: per document type + tree attribute

```
DocumentTypeSetting        (one row per document type and Tree attribute)
  DocTypeId          FK -> DocumentType
  RuleAttributeId    FK -> RuleAttribute (Tree kind only)
  Direction          TINYINT   0 = Down, 1 = Both
  PK (DocTypeId, RuleAttributeId)
```

- Rows instead of one column per tree: a new tree (including a custom one) needs no schema
  change.
- A fixed computed `AttributeKind = 2` plus a composite FK to `RuleAttribute (Id, Kind)` lets
  only Tree attributes get a direction (Creator cannot be "Both").
- Rows are written **explicitly for every type x tree** (15 seeded: Contract is Both on all three
  trees, everything else Down), so nothing is a hidden default. A missing row still means
  **Down** (the narrower option), as a safety net for a forgotten row.

Evaluation for one tree (Region shown):
- **Down:** `document.region.pathIds` contains any of the user's grants
- **Both:** Down **OR** `document.region.mapped.id` contains any ancestor of the user's grants

Ancestors are matched against `mapped` (where the document is tagged), not `pathIds`.
Otherwise a Mumbai user would see Delhi documents through their shared ancestors.

Example tree `Asia(1) > India(2) > Mumbai(3), Delhi(4)`, user granted Mumbai, direction Both:

| Document | mapped | pathIds | Down: 3 in pathIds? | Up: 2 or 1 in mapped? | Visible |
|---|---|---|---|---|---|
| Mumbai | [3] | [1,2,3] | yes | no | yes |
| Asia | [1] | [1] | no | yes | yes |
| Delhi | [4] | [1,2,4] | no | no | **no** |

### Tree roots, test branch and admins

```
Root                  (L1, technical, hidden; nothing is ever mapped to it)
├── All Categories    (L2, business root; the UI shows the tree from here)
│   └── ...           (real data)
└── ZZ-Test           (L2, planted test data; hidden from the UI)
```
(`All Organisations` and `Global` for the other two trees.)

- Each tree table has **exactly one root**: a hidden technical node, created during tenant
  provisioning and never deleted (filtered unique index; loops are blocked by a trigger, see
  ADR-002). Fixed IDs in every tenant: technical root = 1, business root = 2.
- Under it: the **business root**, which users see and map documents to, and **`ZZ-Test`**,
  which holds planted test data for the leak tests (`docs/test-data.md`). `ZZ-Test` exists only
  in test tenants (created by the data generator, ADR-001); real tenants get the two roots only. The UI never shows
  `ZZ-Test`; random and UI-created data are never mapped to it.
- Because nothing is mapped to the technical root, direction **Both** can never make business
  documents visible to test users, or test documents visible to business users.
- **Tenant admin** = grants on the three business roots: all business data, no test data.
  **Platform admin** = grants on the three technical roots: everything. No special query path.

### Edge cases (fail safe)

| Situation | Result |
|---|---|
| Document missing a mapping the rule uses | That part of the rule fails |
| User missing a grant the rule uses | That part fails |
| No rule matches and no default rule | Deny (warning logged) |
| User inactive (`IsActive = 0` in User or UserLogin) | Deny everything |
| User ID belongs to another tenant | Deny everything |
| A grant points to a node that is not in the tree | That grant is ignored (logged); the user's other grants still work |
| The tenant's rule configuration for a type is wrong | That document type is **blocked** for the tenant (below) |
| Evaluation error | Deny |

Missing data only ever narrows access, never widens it.

### User status

- Checked **at login** and **during access evaluation** (every cache miss reloads the user).
- **Deactivation:** `User.IsActive = 0` -> CDC -> `HDEL dac:{tenantId} {globalUserId}`
  -> the user's next request misses the cache -> evaluation finds the user inactive -> 401 ->
  UI redirects to login -> login is denied. No per-request status check, no token blacklist.

### One rule, one compiler (Elasticsearch)

```
Expression -> parse -> syntax tree -> Elasticsearch bool filter
```

- Access rules run **only in Elasticsearch**. SQL never evaluates rules.
- The DAC service builds the **full ES query**: the user's activities select the rule; the
  user's grants and GlobalUserId fill in the values.
- **Search and lists:** access filter attached to every query.
- **Opening a document:** access check API runs `ids = [documentId]` + access filter in ES.
  Found -> allowed; not found -> 403. A document that does not exist gives the same 403, so IDs cannot be probed. Endpoint: `GET /api/documents/{documentId}/access`
  (200 / 403, 401 for an inactive user or bad token). The leak tests call it for every test
  user; the Phase 3 UI calls the same endpoint when a document is opened.
- **Right after creation:** the access check is skipped for the creator (the document may not
  be indexed yet; the save response returns the saved document).
- The central query builder is the only code that builds access filters or ES queries.
- **No bypass in the API.** Every search API query carries the access filter; there is no
  "skip access" flag or privileged path (one mistake on such a path would expose everything). Tenant admins go through the same filter with grants on the three
  roots. Operations / routine jobs that need unfiltered data use separate admin tools with
  their own ES credential (read-only where possible), never exposed to users, and every run is
  written to the audit log.

### Compiling a rule (decided Dec 23, built in sessions 11–12)

The compiler output is **one clause**, which the search API always puts into `bool.filter`
(yes / no, no scoring, cached by Elasticsearch). Only the search text affects relevance.

| Rule part | Elasticsearch |
|---|---|
| `A \| B` | `bool.should` + `minimum_should_match: 1`, **always written** (never rely on the default, which becomes 0 when a `filter` sits next to `should`) |
| `A & B` | `bool.filter` |
| UserRef word (`Creator`) | `term` on the field with the user's GlobalUserId |
| Tree word, direction Down | `terms` on `{tree}.pathIds` with the user's grants |
| Tree word, direction Both | Down **OR** `terms` on `{tree}.mapped.id` with the grants' ancestors |
| Tree word, user has no grant on that tree | `match_none` for **that part only** (explicit, never an empty or fake-ID list) |
| FixedValue `==` / `!=` | `term` / plain `must_not term` (list values: `terms` / `must_not terms`) |
| FixedValue `>` `<` `>=` `<=` | `range` (not allowed with a list value) |
| Inactive user, blocked type, no matching rule | `match_none` for the whole type |

- **`!=` is plain "not equal":** a document without the field is shown. The team that configures
  rules makes sure rule fields are always indexed with a value (e.g. a flag defaults to `false`).
  A separate "exists" operator is future work.
- `CompareValue` is read as JSON (`false`, `5`, `[1, 2]`); anything else is plain text.
- Grant ancestors come from the same in-memory tree parents the indexer uses for `pathIds`, so
  both always agree. The technical root is in the list; nothing is ever mapped to it.

### Rule configuration errors (rule check + block per document type)

| Check | Example |
|---|---|
| Text parses; `&` and `\|` mixed only with brackets | `Creator \| Category & Organisation` |
| A non-default rule has at least one AnyOf activity | otherwise it matches everyone and hides the rules below it |
| The default rule has no activity conditions | it is the fallback for everyone |
| Every word exists in `RuleAttribute` | `Categry` |
| The word is for this document type (`RuleAttribute.DocTypeId` NULL or equal) | a PO-only word in a Contract rule; with `!=` it would silently do nothing and widen access |
| The word's fields exist in the mapping file (`index_v1.json`); a Tree word needs `pathIds` + `mapped.id` and a grant table | a typo in `EsField` would match nothing (`==`) or everything (`!=`) without any error |
| A list value is used only with `==` / `!=` and is a JSON list | `> [1, 2]` |

- **Where it runs:** (1) the rule check across all tenant databases before a release
  (`SearchLoader rules <tenant>`, exit code 1 on any error, so the pipeline blocks and the owning
  team is told); (2) every time the rules are read, from the cache or from SQL (0.05 ms for all 15 rules; until Dec 24
  only at cache load, but the cache now holds plain rows, so its content is checked too).
- **Any error blocks the whole document type for that tenant** (match_none for every user + an
  error in the API log, at most once a minute; ignored grants are logged as warnings), even when only some users would be affected: one simple, predictable behaviour that
  support can recognise. Other document types and other tenants are not affected.
- **Global search** shows a blocked type as "temporarily unavailable", with **no count** (not 0),
  and its documents never appear in the mixed results.

### Global search counts

Global search (ADR-004) returns a count per document type. The access filter is in **the same
query** as the aggregation, so a count never includes documents the user cannot open (a count
of hidden documents is itself a leak).

### Workflow data is not access control

- Approval progress (e.g. `approvalPendingStakeholderIds`, "waiting for my approval") belongs
  to the product team's workflow. If a team wants it searchable, it goes in **that type's own
  object** (approval processes differ per document type and per tenant), not in `document`,
  and it is not a rule attribute. The platform does not build it.

### Service and caching (one service, two cache levels, Redis)

The rule engine (loads and parses rules, compiles to ES) and access control (evaluates users,
manages the cache) are **two components inside one service**, not separate services.

| Level | Key | Content | TTL |
|---|---|---|---|
| 1. Per tenant | `rules:{tenantId}` | Rules + conditions + `RuleAttribute` + `DocumentTypeSetting` | 60 min |
| 2. Per user | hash `dac:{tenantId}`, field `{globalUserId}` | Evaluated access filter for **every** document type | 15 min |

- **First call for a user:** tenant rules loaded (cache-aside) -> the user is evaluated for
  **all** document types at once -> cached; later calls for any document type hit the cache.
- **The login token carries `tenantId` + `globalUserId` only.** Activities and grants are
  loaded by the DAC service from the tenant DB and kept in the user cache, never put in the
  token (permissions stored in a token can be stale and must not be trusted blindly).
- **Invalidation**, triggered by CDC events from the existing Debezium pipeline:
  - Rule, condition, attribute or setting change -> delete `rules:{tenantId}` and `dac:{tenantId}`
  - User's activities, grants or IsActive change -> `HDEL dac:{tenantId} {globalUserId}`
  - Tree changes need no invalidation: node moves are not supported (ADR-004), and adding a
    node changes nothing in a cached filter (it holds grant IDs and their fixed ancestors)
- TTL is a safety net in case an invalidation is missed.
- A missing or unreadable cache copy, or Redis being down, means **read SQL**, never "no filter". If SQL cannot be
  read either, the request fails.
- Redis is never exposed publicly and requires a password (`.env`); TLS in production.
- **Built so far (Dec 24):** level 1 in Redis, with a TTL of **1 minute instead of 60 until CDC invalidation exists**.
  The first version kept the rules in the API's memory for 60 minutes: a stricter rule could go unnoticed for an hour,
  and clearing it needed a restart of every API server.
  - **What is stored:** the plain SQL rows (about 4 KB per tenant), not the parsed rules. They are parsed and checked on every
    read (0.05 ms), so a damaged copy is handled like a broken rule in SQL.
  - **Redis problems never stop a search:** wait at most 0.5 s, then read SQL. At most one warning per minute in the log.
  - Type names (`doctypes:{tenantId}`) and search boosts (`boosts:{tenantId}`) use the same cache.
- **The user is read fresh for every request until CDC**, in two procedure calls: `UserLogin_GetRoute` (TenantConfig:
  tenant + login active) and `User_GetAccess` (tenant DB: status, activities, grants). Level 2 waits for CDC: a user
  cache without invalidation would keep a removed grant working until the TTL ends.
- **Procedures return plain data only.** Which rule applies is decided by the rule engine, never in SQL.
- **Known limitation:** an evaluation in progress during invalidation can write back a stale
  entry, which lives until TTL expiry. Accepted; a version number per tenant would remove it.

## Options Considered

| Rejected | Reason |
|---|---|
| Elasticsearch document-level security | Paid feature; rules must stay in our own tested code |
| Second rule compiler for SQL | Two implementations that must agree; detail pages belong to product teams and use the ES access check |
| Storing descendants for upward visibility | Size and reindex churn on large trees (see ADR-004) |
| Up + Down as the default for every type | Widens access beyond need; upward visibility is a per-type exception |
| Role -> activity mapping stored per user | Roles are only templates; activities alone decide access |
| Separate query path for admins | Root-node grants reuse the same tested logic |
| Amount-based rules in the access engine | Workflow concern, not visibility |
| Per-request user status check / token blacklist | Cache clear on deactivation forces re-evaluation on the next request |
| One rule per activity (old draft) | Real users hold combinations of activities; priority + have / must-not-have conditions express them |
| Activity conditions as JSON lists in one table | Readable, but no foreign keys: a deleted activity could silently widen access; rows + a readable view instead |
| One direction column per tree | A new tree would need a schema change; rows per tree attribute instead |
| Permissions inside the login token | Can be stale or wrong and get trusted blindly |
| Rule engine and access control as separate services | Extra network calls and failure points for no benefit; two components in one service |
| A "skip access" flag for internal callers | One wrong token or flag exposes everything; admin tools use a separate path instead |
| Global search counts without the access filter | Counts would reveal that hidden documents exist |
| Approvers / approval order in `document` | Workflow, differs per type and tenant; belongs to the type's own object |

## Consequences

**Positive**
- One rule engine and one compiler; search and document-open checks always agree.
- Clear ownership between the search platform and product teams.
- New access dimensions (user references, trees, fixed-value filters) can be added through
  `RuleAttribute` without changing the engine or the schema.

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
- User whose activities match no rule gets only the default rule (or nothing if none)
- A "must NOT have" activity stops a broader rule from matching
- Rules are applied in priority order (first match wins)
- Deactivated user is denied on the next request
- A second root node is rejected by the database
- Global search counts per document type include only documents the user can see

The test users, planted documents and expected counts are specified in `docs/test-data.md`.
Expected counts are known by construction (planted data), never calculated by a second
implementation of the rules.

**Index consistency checker:** periodically samples documents and compares SQL with ES.
It checks that every `mapped.id` appears in `pathIds`, that no configured dimension is empty,
and that deleted documents are absent, and re-queues mismatches before users notice.

**Audit:** every change to rules, conditions, rule attributes, settings, activities, grants
and user IsActive is written to the MongoDB audit log.

**Schema tests:** `tests/003_users_access_checks.sql` (18 checks); seeded rules and settings:
`tests/007_reference_data_checks.sql` (17 checks).

**Unit tests** (`tests/Core.Tests`, xUnit): parser, rule check, rule picking and filter building,
using the seeded rules, the real mapping file and the planted test users.

**Proof command:** `SearchLoader access <tenant> <GlobalUserId> [type]` prints the chosen rule,
the filter and the count per document type. On Dec 23 it returned the expected count in 12
checks (11 planted Acme users + the Globex twin) (e.g. branch buyer 55 POs + 6 invoices, Mumbai user 14 contracts, inactive user
and Globex twin denied).

**Leak tests** (`tests/SecurityTests`, Dec 24): 49 tests log in as the planted users and call the real API on
the real servers. They compare exact document IDs, counts per type and the document-open check (one document
from every planted group), search for the exact code of hidden documents (no result **and** no count), compare
both admins with fresh SQL totals, and check inactive users (401 even with a valid token), the Globex twin, and that damaged copies in Redis change nothing.
Expected results are copied from `docs/test-data.md`, never calculated from the rules. If a server is off, the
tests fail; they are never skipped.

## Future Work
- "Why can I see this?" explanation per search result (which part of the rule matched).
- Rule-level direction override (e.g. `Region:Both` in an expression) if a tenant needs it per activity.
- Type-specific stakeholder rules (e.g. `Stakeholder:Approver` or `Stakeholder:OnBehalfOf` via
  `document.stakeholders.typeKey`): no new table or field, the key is already indexed.
- Custom trees: one generic grant table `(GlobalUserId, RuleAttributeId, NodeId)` instead of a
  `User_<Tree>` table per tree, so a new tree needs no schema change for grants.
- Standing delegation between users ("Amit may act for Priya") is about actions, not
  visibility: out of scope (a `UserDelegation` table in the workflow layer if ever needed).
- A planted test that proves Category / Organisation "Both" on contracts (today only Region
  Both is proven).
- A demo custom rule attribute (e.g. `Reviewer`, or a FixedValue filter), tried first in
  `Tenant_Globex` (small, no planted counts to break).
- An `exists` operator for FixedValue words, for tenants that want "only when the value is known".
