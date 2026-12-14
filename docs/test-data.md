# Test Data Specification

- **Status:** Draft for review (2026-12-11; review fixes: sequence, tree mappings, helper users, status name, admin counts;
  2026-12-12: rules per document type, full token names, missing-mapping tests moved to Organisation;
  2026-12-14: generator part 1 built: tree shape, `tenants.json`, `--reset`, reserved UserIds, user activities and grants)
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
- **Post-load checks** (PASS/FAIL, added to the SQL check script):
  - next value of `UserIdSeq` > `MAX(UserId)`
  - each IDENTITY column (`DocumentId`, `LineId`, tree IDs, ...) is ahead of its highest value
    (`DBCC CHECKIDENT ... NORESEED`)
  - every random document has at least one mapping in each of the three trees
  - no random document is mapped to the technical root or a `ZZ-Test` node
  - `DocumentNumbering.NextNumber` (current year) > the highest number used in that year's codes
- **Sizes:** `--docs` setting. Dev default: Acme 100k. Showcase: Acme 1M. Globex: 10k.
- The 1M dataset is generated once and kept (backup with a SQL `.bak` after generating).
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
  Names: ~60% Indian, ~40% global. Emails: `first.last.{UserId}@{tenant}.example` (reserved
  domain; the UserId keeps them unique across tenants).
- **Suppliers:** ~20% of suppliers get ~80% of documents.
- **Items** point to leaf categories only.

**Document chains (share of chains)**

| Chain | Share |
|---|---|
| REQ -> PO -> GR -> INV (full) | ~50% |
| Stopped partway (REQ only, REQ -> PO, REQ -> PO -> GR) | ~30% |
| PO -> GR -> INV (no requisition) | ~15% |
| INV without PO (services, utilities) | ~5% |

- ~20% of POs have several GRs / invoices (partial deliveries); ~40% of POs link to a contract.
- At 1M: roughly REQ 300k, PO 250k, GR 200k, INV 220k, Contract 30k.

**Values**
- **Dates:** Jan 2024 to Dec 2026, volume growing over time, quarter-end spikes (largest in
  March). Dates follow the chain (PO a few days after REQ, GR 1-4 weeks after PO, INV after GR).
- **Amounts:** all **USD** (multi-currency is future work). Mostly small with a long tail.
  Lines per document: mostly 1-3, up to 20.
- **Statuses** always match the chain stage (e.g. a REQ with a PO is Approved or Closed).
- **Codes:** `REQ-2026-000123` (prefix from `DocumentNumbering`, **creation** year, 6-digit number per
  type per year).
- **Supplier invoice numbers** in mixed formats per supplier (`INV/24-25/0012`, `2026-AB-77`,
  `DL778213`).
- **Search text:** justifications and line descriptions from templates
  ("Replacement laptops for new joiners, Pune office"); ~2% contain typos ("labtop").
- **Invoices:** ~5% have `MatchStatus = Disputed` (quantity or price differs from PO / GR).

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
| 2 | Branch buyer | PO Full | A x3 | 1 |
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
codes from a reserved range (`PO-2026-900001` onwards), names starting `ZZ-P` (e.g.
`ZZ-P01-001`), date 2026-06-01, one free-text line, USD 1,000, supplier `ZZ Test Supplier`,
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
| 2 | Branch buyer | **55 POs** (P01-P03) | P04-P15 | subtree only; parent, sibling, wrong org, missing mapping hidden |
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
