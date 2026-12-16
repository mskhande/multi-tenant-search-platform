# Test Data Specification

- **Status:** Built (2026-12-17: ZZ-Test branch, test users, planted documents, Globex, 1M run; 2026-12-11; review fixes: sequence, tree mappings, helper users, status name, admin counts;
  2026-12-12: rules per document type, full token names, missing-mapping tests moved to Organisation;
  2026-12-14: generator part 1 built: tree shape, `tenants.json`, `--reset`, reserved UserIds, user activities and grants;
  2026-12-15: generator part 2 designed and built: chains, contracts, dates, statuses, mappings, batching, codes)
- **Owner:** Manas Khande
- **Related:** ADR-002 (data generator exception), ADR-003 (access rules, leak tests)

The data generator builds two things in one run:
1. **Random data**: large, realistic, used for search, performance and demos.
2. **Planted data**: a small, fixed set of users and documents in a hidden `ZZ-Test` branch.
   Leak tests compare results with the counts below. The counts are known **because the data
   was built that way**; no code re-evaluates the access rules (ADR-003: one compiler only).

## 1. Generation rules

- **Safety:** `--tenant` is required (exact `==` match on the tenant name, no default) and must be
  in the generator's allow-list of test tenants. The first load runs only on a tenant with no
  users and no documents (reference data from `007_reference_data.sql` must already be there).
  Real tenants never get test data (ADR-001).
- **`tenants.json`** (`src/DataGenerator`): the allow-list **and** the sizes per tenant in one file.
  `--tenant` is the database name (`Tenant_Acme`), matched exactly and case-sensitively; the tenant
  must also be registered and active in `TenantConfig.dbo.Tenant`.
- **`--reset` (development only):** drops the test tenant's database, rebuilds it from
  `000_create_database.sql` + template `001`-`007`, deletes the tenant's `UserLogin` rows, then
  generates. Same seed = identical data, so a reset loses nothing. Only tenants in `tenants.json`.
- **Fixed seed** (`--seed`, default 42): every run produces identical data.
- **SQL first.** Elasticsearch is built afterwards from SQL by the bulk loader.
- **Bulk insert** (`SqlBulkCopy`), the documented exception to the one write path (ADR-002).
  Trees are inserted level by level so the loop triggers fire. The SQL check scripts are run
  after every load. Run only with CDC disabled.
- **UserIds come from `UserIdSeq`:** the generator reserves the numbers it needs with
  `sp_sequence_get_range` before inserting users, so the sequence moves on and the next user
  created in the app never collides. On a fresh tenant DB the range starts at 1, so test users
  still get fixed UserIds.
- **Reserved test UserIds:** the first numbers of the range belong to the planted test users
  (Acme 1-15, Globex 1-3, `reservedTestUsers` in `tenants.json`); random users start after them
  (Acme: 16). One `sp_sequence_get_range` call reserves both.
- **As-of date** (`asOfDate` in `tenants.json`, 2026-12-15): nothing is dated after it. Fixed in the
  file, never "today", so the same seed always gives the same data. Fresher data later comes from
  an activity simulator through `SaveAsync` (Phase 2/3), not from a generator top-up mode.
- **Batching** (`--batch-docs`, default 25,000): whole chains only, one transaction per batch (all
  tables commit together), no resume (a crash = `--reset` and rerun). Batch size never changes
  WHAT is generated (one seeded random sequence). `SqlBulkCopy.BatchSize` = 10,000 rows.
- **Post-load steps** (generator, first-load exception, no `ModifiedOn` change):
  1. guard: at most 900,000 random documents per type per year (planted codes start at 900001)
  2. documents are inserted with temporary codes `TMP-{DocumentId}`, then renumbered in one
     set-based UPDATE per type: `ROW_NUMBER()` by creation year, ordered by `CreatedOn, DocumentId`
     (codes always follow dates, whatever the batching)
  3. `DocumentNumbering`: `CounterYear` = as-of year, `NextNumber` = highest **random** number + 1
     (the planted range 900001+ is ignored)
  4. `Contract.SpendToDate` = sum of its linked POs (cancelled POs excluded)
- **Post-load checks** (10, PASS/FAIL, printed by the generator):
  - no `TMP-` codes left
  - `DocumentNumbering`: `CounterYear` = as-of year, `NextNumber` > the highest random number of that year
  - current value of `UserIdSeq` >= `MAX(UserId)`
  - each IDENTITY column (`DocumentId`, `LineId`s, `ClauseId`, tree IDs, supplier, item) is ahead of
    its highest value
  - every random document has at least one mapping in each of the three trees
  - no random document is mapped to the technical root, the business root or a `ZZ-Test` node
  - PO line `ReceivedQuantity` = sum of its posted receipt lines; `InvoicedQuantity` = sum of its
    invoice lines
  - no random document uses a test user (creator or stakeholder)
  - Acme: the 23 planted groups match section 6 exactly (count, mappings, creator, stakeholders);
    other tenants: no planted documents
- **Demo personas**: the run ends with documents per type and the busiest users (star buyer,
  busiest buyer / AP clerk / receiver, top requester, top supplier) with their emails.
- **Sizes:** `--docs` setting (counts Document rows of all types, contracts included). Dev default:
  Acme 100k. Showcase: Acme 1M. Globex: 10k. The planted documents come on top of `--docs`.
  Named size profiles were considered and dropped (Dec 17): only the document count changes.
- The 1M dataset is generated once and kept (backup with a SQL `.bak` after generating;
  back up `TenantConfig` with it, because it holds the users' logins).
  Mapping changes are tried on Globex first, then Acme is reindexed.

## 2. Random data

| | Acme | Globex |
|---|---|---|
| Documents | 100k dev / 1M showcase | 10k |
| Category | business root + 4 levels, ~65,000 nodes (12 / 160 / 2,800 / 62,000) | 2 levels, ~30 |
| Organisation | business root + 4 levels, ~5,000 nodes (5 / 40 / 400 / 4,500) | 2 levels, ~8 |
| Region | ~300 nodes (Global > continent > country > city) | same as Acme |
| Users | 1,000 (uneven by role) | 30 |
| Suppliers | 3,000 (uneven, a few near-duplicate names) | 100 |
| Items | 60,000 (one per leaf category on average) | 200 |

- **Trees are uneven** (some branches much larger). Category shape (Acme):
  1 business root, 12, 160, 2,800, 62,000 nodes per level; children per parent are random
  (weighted), level totals exact.
- **Users by role:** requesters ~70%, buyers ~10%, receivers ~10%, AP clerks ~5%,
  approvers / admins ~5%. Buyers create most POs; AP clerks create invoices.

  | Role | Activities | Tree grants (one node per tree; L1 = first level under the business root) |
  |---|---|---|
  | Requester | REQ Semi | none (own + stakeholder documents only) |
  | Buyer | REQ Full, PO Full, CON Full | category L2, org L2, region L1 |
  | Receiver | GR Full | org L3 |
  | AP Clerk | INV Full | org L2 |
  | Approver / admin | Full on all 5 types | category L1, org L1, region L1 |

  If a tenant's tree is shallower (Globex org has 2 levels), the deepest existing level is used.
  Every user has a **home org** (a leaf) and a **home city**, kept in memory only (no table).
  Org and region grants are the home's ancestor at the role's level, so a user's own documents fall
  inside their grants. The category grant (buyers L2, approvers L1) is the user's specialism.
  **Star buyer:** the first random buyer is named **Manas Khande** (fixed demo persona) and creates
  ~5% of POs on top of the normal pool (100k run: 6.0%). Users have a mild "busyness" skew.
  Names: ~60% Indian, ~40% global. Emails: `first.last.{UserId}@{tenant}.example` (reserved
  domain; the UserId keeps them unique across tenants).
- **Suppliers:** ~20% of suppliers get ~80% of documents. A chain keeps one supplier (PO, GRs,
  invoices; REQ lines suggest it ~60% of the time). Every 10th supplier is a services / utilities
  supplier, used by non-PO invoices.
- **Items** point to leaf categories only. Buyers buy ~80% inside their category branch.

**Document chains (share of chains)**

| Chain | Share |
|---|---|
| REQ -> PO -> GR -> INV (full) | 50% |
| REQ only (never became a PO: rejected, cancelled, in progress) | 15% |
| REQ -> PO | 10% |
| REQ -> PO -> GR | 5% |
| PO -> GR -> INV (no requisition) | 15% |
| INV without PO (Non-PO sub-type: services, utilities) | 5% |

- The chain mix is the design; per-type totals are its result (Dec 15 decision).
- ~20% of POs have 2-3 GRs (partial deliveries), one invoice per posted GR; ~40% of PO chains
  look for a contract (same supplier, valid on the date; some find none).
- A chain stops at the last step dated on or before the as-of date, so recent chains are unfinished.
- Contracts: ~3% of documents, generated first (POs point to them), start from Jan 2023, 1-3 years,
  ~30% AutoRenew, 1-10 lines (80% item, 20% category-only), 3-8 clauses from templates.
  PO lines linked to a contract line use its `AgreedUnitPrice`. Draft contracts are never linked.
- **Measured (Acme 100k, seed 42):** REQ 23,808 · PO 23,458 · GR 25,293 · INV 24,448 ·
  Contract 3,000 · total 100,007 (the run stops at the chain that reaches `--docs`). 50 s end to end.
- **Measured (Acme 1M, seed 42, with planted documents):** REQ 236,544 · PO 235,381 · GR 252,871 ·
  INV 245,370 · Contract 30,025 · total 1,000,191. 7 min 27 s end to end.

**Values**
- **Dates:** Jan 2024 to the as-of date; chains per year 22% / 33% / 45%; quarter-end months x1.3,
  March x1.6. REQ -> PO 1-7 days, PO -> first GR 7-28 days (next GRs +7-21), GR -> INV 0-30 days.
  `CreatedOn` = business date + a time between 03:00 and 15:00 UTC.
- **Amounts:** all **USD** (multi-currency is future work). Unit prices long tail (most $5-$500,
  rare up to $50k); one tax rate per document (0 / 5 / 8 / 10%). Lines: 1 (45%), 2-3 (35%),
  4-10 (17%), 11-20 (3%); 85% item lines, 15% free-text service lines (HR / MON, L3 category).
  PO price within 5% of the REQ estimate (contract price exactly); GR / INV quantities and prices
  copied from the PO.
- **Statuses are derived from the facts, never random on their own** (all within the 31 allowed pairs):

  | Document | Facts | Status |
  |---|---|---|
  | REQ | has a PO | Closed |
  | REQ | no PO, last 30 days | Draft / Submitted / Approved |
  | REQ | no PO, older | Rejected / Cancelled / Approved |
  | PO | no posted GR, last 30 days | Draft / Submitted / Approved / Sent to Supplier |
  | PO | no posted GR, older | Sent to Supplier (90%) / Cancelled |
  | PO | received < ordered | Partially Received |
  | PO | fully received, not fully invoiced / fully invoiced | Received / Closed |
  | GR | normal / dated in the last 7 days (30%, chain stops there) | Received / Draft |
  | INV | disputed (~5%) | Submitted, MatchStatus Disputed, Unpaid |
  | INV | age <= 3 / <= 10 / older days | Received / Submitted / Approved (Paid if older than 45 days) |
  | Contract | by dates vs as-of (a few recent Draft) | Active / Expired |

- **Workflow codes** (no master table by design; `WorkflowCodes.cs` in the generator, moves to
  `/Core` with the API):

  | Field | Values |
  |---|---|
  | `MatchStatus` (invoice header + lines) | 1 Matched, 2 Disputed (NULL on non-PO invoices) |
  | `PaymentStatus` | 1 Unpaid, 2 Paid |
  | PO `LineStatus` | 1 Open, 2 Partially Received, 3 Received, 4 Closed |
  | REQ line `ConversionStatus` | 1 Not Converted, 2 Partially Converted, 3 Converted |
  | `BudgetCheckStatus` | 1 Passed, 2 Failed (NULL on drafts) |

- **Sub-types** (`DocumentSubType`, seeded by `007`): REQ Goods / Services (all lines service),
  PO Standard / Blanket (half of contract-linked POs), GR Standard, INV PO-based / Non-PO,
  CON Supply / Service Agreement.
- **People per document:** REQ by the requester (10% by a buyer "on behalf of"), 1-2 approvers,
  occasional observer; PO by the buyer, with the requester and 1-2 approvers; GR by a receiver near
  the org, with the buyer; INV by an AP clerk near the org, with the buyer and an approver;
  contract by its owner (a buyer), with an approver. No approvers on drafts.
- **Codes:** `REQ-2026-000123` (prefix from `DocumentNumbering`, **creation** year, 6-digit number per
  type per year, in date order: see the post-load steps).
- **Supplier invoice numbers** in mixed formats per supplier (`INV/24-25/0012`, `2026-AB-77`,
  `DL778213`).
- **Search text:** justifications and line descriptions from templates
  ("Replacement laptops for new joiners, Pune office"); ~2% contain typos ("labtop").
- **Invoices:** ~5% have `MatchStatus = Disputed` (quantity or price differs from PO / GR).

**Tree mappings (random data)** follow the people and the lines; one mapping set per chain:
- **Category** = the lines' categories, or their ancestor at one level chosen per document.
- **Organisation** = the requester's home org (or an ancestor). **Region** = the home city / country /
  continent (85 / 12 / 3%; contracts 30 / 55 / 15%, because Contract is Both).
- Category and org level mix: **L1 5% / L2 12% / L3 18% / leaf 65%** (L1 = first level under the
  business root; the business root itself is never used). Measured per document on 100k: close to target.
- A requester comes from the buyer's org area (90%); receivers / AP clerks / approvers are picked
  near the document's org.

**Always in random data:** every document is mapped to at least one category, one organisation
and one region node. (A generator rule only; the application does not validate this. Whether a
document type needs all three trees is the product team's choice, and ADR-003 already handles a
missing mapping safely.)

**Never in random data:** mappings to the technical root or any `ZZ-Test` node; users with
`zz.` emails; test users as creators or stakeholders.

## 3. Tree structure (all three trees)

```
Root                        L1  technical, hidden, nothing mapped here
├── All Categories          L2  business root (UI shows the tree from here)
│   └── ...                 L3+ random data
└── ZZ-Test                 L2  hidden from the UI
    ├── ZZ-Test A           L3
    │   └── ZZ-Test A1      L4
    │       └── ZZ-Test A1a L5
    └── ZZ-Test B           L3
        ├── ZZ-Test B1      L4
        │   └── ZZ-Test B1a L5
        └── ZZ-Test B2      L4
```

Business roots: `All Categories`, `All Organisations`, `Global`. The `ZZ-Test` branch has the
same shape in all three trees. Globex gets the same structure with an empty `ZZ-Test` branch.

Short names below: **ZZ** = `ZZ-Test` (L2), **A**, **A1**, **A1a**, **B**, **B1**, **B1a**, **B2**.

## 4. Access rules assumed (reference data)

Same three priorities for every document type (activity names `{Type} Full / Semi / Admin / Restricted`);
the trees checked by priority 1 differ per type:

| Priority | Activity condition | Expression |
|---|---|---|
| 1 | has `Full` or `Admin`, and NOT `Restricted` | REQ, GR, INV: `Creator \| Stakeholder \| Organisation` |
| | | PO: `Creator \| Stakeholder \| (Category & Organisation)` |
| | | Contract: `Creator \| Stakeholder \| (Category & Organisation & Region)` |
| 2 | has `Semi` | `Creator \| Stakeholder` |
| Default | none | `Creator` |

Direction: **Contract = Both on all three trees**; everything else Down.

Organisation is the one tree every type's rule uses, so the "missing mapping" and "missing grant"
tests (P06, #11) are built on Organisation. Region-specific behaviour is proven with Contracts (#6).

## 5. Test users

Created first, in this order, so local UserIds are fixed (Acme #0 -> UserId 1 ... #14 -> 15).
Emails `zz.<name>@acme.test`. Grants "x3" means the same node in all three trees.

| # | User | Activities | Tree grants | IsActive |
|---|---|---|---|---|
| 0 | Planter (creator of planted docs) | none | none | **0** |
| 1 | Platform admin | `Admin` for all 5 types | technical Root x3 | 1 |
| 2 | Branch buyer | PO Full + Invoice Full | A x3 | 1 |
| 3 | Restricted buyer | PO Full + PO Restricted | A x3 | 1 |
| 4 | Semi user | PO Semi | none | 1 |
| 5 | No-activity user | none | none | 1 |
| 6 | Mumbai user | Contract Full | category ZZ, org ZZ, region B1 | 1 |
| 7 | Inactive user | PO Admin | technical Root x3 | **0** |
| 8 | Filler (keeps the numbering; the Globex twin lives in Globex) | none | none | **0** |
| 9 | Area admin | PO Full | ZZ x3 | 1 |
| 10 | Multi-activity user | PO Full + PO Semi | A x3 | 1 |
| 11 | Missing-grant buyer | PO Full | category A, region A, **no org** | 1 |
| 12 | Mixed-level buyer | PO Full | A and B1, x3 | 1 |
| 13 | PO-only user | PO Full (no invoice activities) | A x3 | 1 |
| 14 | Tenant admin | `Admin` for all 5 types | business roots x3 | 1 |

**Globex twin (#8):** created in Globex with the **same local UserId as the Acme branch buyer
(UserId 3)**; two Globex filler users are created first. PO Admin, Globex technical roots x3.
Different GlobalUserIds, so tokens and cache entries never collide.

**Helper users** (Planter, Acme filler #8, the two Globex fillers) are complete users with
`IsActive = 0` in both `User` and `UserLogin`: deliberately disabled, so nobody can log in as
them, including through the dev-only login. (A user with no `UserLogin` row would look like a
half-created user under ADR-001, so that option is not used.) The Planter would otherwise see
the planted documents it created through the default `Creator` rule.

## 6. Planted documents (Acme)

All planted documents: creator = Planter (#0) unless stated, no stakeholders unless stated,
codes from a reserved range (`PO-2026-900001` onwards), names `ZZ-{group}-{number}` (e.g.
`ZZ-P01-001`, `ZZ-I01-001`, `ZZ-C01-001`), created before the random documents so
`DocumentId` is always 1-188, date 2026-06-01, one free-text line, USD 1,000, supplier `ZZ Test Supplier`,
status Sent to Supplier (POs) / Received (invoices) / Active (contracts). These status names
must exist exactly like this in the reference data.

**Purchase orders: 155**

| Group | Count | Category | Org | Region | Special |
|---|---|---|---|---|---|
| P01 | 40 | A | A | A | |
| P02 | 10 | A1 | A1 | A1 | child of A |
| P03 | 5 | A1a | A1a | A1a | grandchild of A |
| P04 | 5 | ZZ | ZZ | ZZ | parent of A |
| P05 | 25 | A | **B** | A | wrong org |
| P06 | 8 | A | **none** | A | missing org mapping |
| P07 | 12 | B | B | B | |
| P08 | 9 | B1 | B1 | B1 | |
| P09 | 4 | B1a | B1a | B1a | |
| P10 | 7 | B2 | B2 | B2 | |
| P11 | 12 | B2 | B2 | B2 | creator = #4 Semi user |
| P12 | 5 | B2 | B2 | B2 | #4 Semi user is stakeholder (Approver) |
| P13 | 3 | B2 | B2 | B2 | creator = #5 No-activity user |
| P14 | 6 | B2 | B2 | B2 | creator = #3 Restricted buyer |
| P15 | 4 | B2 | B2 | B2 | creator = #11 Missing-grant buyer |

**Invoices: 8**

| Group | Count | Category | Org | Region | Special |
|---|---|---|---|---|---|
| I01 | 6 | A | A | A | |
| I02 | 2 | B2 | B2 | B2 | creator = #13 PO-only user |

**Contracts: 25** (category A, org A; region varies; Contract = Both on all three trees)

| Group | Count | Region |
|---|---|---|
| C01 | 5 | B1 |
| C02 | 3 | B1a |
| C03 | 4 | B |
| C04 | 2 | ZZ |
| C05 | 6 | B2 |
| C06 | 5 | A |

## 7. Expected results

| # | User | Must see | Must NOT see | Proves |
|---|---|---|---|---|
| 1 | Platform admin | every document of every type, except P06 (8) | P06 | root grants see all; a missing mapping fails even for admins |
| 2 | Branch buyer | **55 POs** (P01-P03), **6 invoices** (I01) | P04-P15, I02 | subtree only; parent, sibling, wrong org, missing mapping hidden; the Organisation rule on invoices |
| 3 | Restricted buyer | **6 POs** (P14) | P01-P03 | "must NOT have" blocks rule 1; falls to default |
| 4 | Semi user | **17 POs** (P11 + P12) | all others | creator + stakeholder only |
| 5 | No-activity user | **3 POs** (P13) | all others | default rule = own documents |
| 6 | Mumbai user | **14 contracts** (C01-C04) | C05, C06; all POs | direction Both: ancestors yes, sibling no |
| 7 | Inactive user | **401** | everything | inactive user denied |
| 8 | Globex twin | Globex documents only; **0 Acme** | all Acme | tenant isolation with the same local UserId |
| 9 | Area admin | **147 POs** (all planted POs except P06) | P06; all random POs | broad grant covers the whole branch, nothing outside |
| 10 | Multi-activity user | **55 POs** (P01-P03) | as #2 | first matching rule wins (rule 2 alone would give 0) |
| 11 | Missing-grant buyer | **4 POs** (P15) | P01-P03 | a missing grant fails that part of the rule |
| 12 | Mixed-level buyer | **68 POs** (P01-P03, P08, P09) | P04-P07, P10-P15 | OR across levels; no upward or sideways leaks |
| 13 | PO-only user | **55 POs**, **2 invoices** (I02) | I01 | rules are per document type |
| 14 | Tenant admin | every document **except all planted ones** (155 POs, 8 invoices, 25 contracts) | all planted | test data invisible to business users |

- Admin counts (#1, #14) use a fresh SQL count per document type at test time (a plain
  structural count, not a rule evaluation), so they stay correct as other data changes:
  - **Platform admin:** documents with `IsDeleted = 0` **and** at least one mapping in each tree
    the type's priority-1 rule uses: REQ / GR / INV `Document_Organisation`; PO
    `Document_Category` + `Document_Organisation`; Contract all three.
  - **Tenant admin:** the same, **minus** documents with any mapping to a `ZZ-Test` node.
  - Example: 250,155 POs in SQL -> platform admin 250,147 (all but P06) -> tenant admin
    250,000 (no planted POs).
- For every user, three checks:
  1. Search per document type: total hits = expected.
  2. Global search counts per type = the same numbers (counts respect access).
  3. Document-open check: one visible document -> allowed; one document from each hidden group
     -> 403.

## 8. Load-test users (k6, not leak tests)

A few area admins with grants on large **real** nodes directly under the business roots
(e.g. category *IT*, region *Asia*). No exact count; the check is that every returned
document has one of the user's granted IDs in its `pathIds`.

## 9. Rules for everyone else

- Random data, the UI and Phase 2 write tests **never** use `ZZ-Test` nodes or the technical root.
- Phase 2 tests that write data use their own throwaway documents in the business tree.
- Nobody edits planted data. Changing it means changing this file and the expected counts together.
