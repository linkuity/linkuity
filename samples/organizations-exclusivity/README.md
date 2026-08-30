# Organizations — Exclusivity Sample

A 10-row dataset that teaches the **precise F56 fix** for organizations, on the one field
that is genuinely exclusive for a legal entity: its **registration number**. A
serviced-office reception phone is the org analog of a shared household landline — genuinely
useful, genuinely unreliable for identity, because unrelated tenants share it — and it is
left **on** as a matching identifier. On its own it would false-merge two unrelated companies
that share the line. Declaring `registration_number` **Exclusive** stops exactly that merge
while keeping the phone's evidence, because the two companies' registration numbers differ and
an exclusive field's disagreement vetoes a merge outright.

## Why registration number, and not domain or email

The shipped `organization-360` sample records the negative result: for an organization,
**neither `domain_name` nor `email` is safely exclusive**. A firm legitimately holds several
domains and several email addresses, so disagreement on either is evidence of nothing —
declaring them exclusive splits real companies apart. A **registration (incorporation) number**
is different: in its home jurisdiction it is 1:1 with the legal entity. Same number, same
company; different number, different company. It is the honest field to build an org
exclusivity demo on, which is why this is a *new* sample rather than a conversion of
`organization-360`.

## The two fixes, and why this one is precise

Two unrelated companies, Northwind Trading (`crm-001`) and Southgate Logistics (`crm-002`),
are tenants of the same serviced office. They share its address and its **reception phone**
`+442079460100`. They are different companies — their `registration_number` differs
(`09876543` vs `07654321`) — and must not merge. There are two ways to stop the merge:

- **The blunt fix — switch phone off.** Give `phone` empty `roles: []` and it never
  contributes to matching, so nothing floors the two tenants together. It works here, but it
  throws away a signal that in real data often confirms or distinguishes organizations.
- **The precise fix — declare registration exclusive (this sample).** Keep `phone` on, and
  declare `registration_number` `Exclusive`. The companies' differing registrations veto their
  pair before it is ever scored, so the shared reception phone cannot merge them — and every
  place phone genuinely helps is preserved. Being right does not cost the evidence.

## What this sample exercises

- **Registration exclusivity changes the cluster boundary.** With phone on and
  `registration_number` exclusive, the two tenants stay in separate clusters: their differing
  registration is a contradiction the veto removes, touching only the `crm-001`/`crm-002` edge.
  Remove the `Exclusive` role (phone still on) and the shared reception phone floors them to a
  false merge. The `Exclusive` declaration is doing the real work on this row pair — pinned by
  the two `SampleScenarioTests` below.
- **The shared reception phone is an active threat here, not an inert column.** `mkt-011`
  (Acme, Marketing) *also* carries the serviced-office phone `+442079460100`. Without
  registration exclusivity, phone floors `mkt-011` to the two tenants too, dragging Acme's
  record into a false cluster. Registration exclusivity vetoes every one of those cross-company
  edges (all disagree on registration), leaving Acme's `mkt-011` to merge only with its true
  duplicate `crm-010` on their shared registration and domain.
- **Agreement, not disagreement, still merges.** Acme (`crm-010`/`mkt-011`) merges on an
  agreeing `registration_number` despite a name variant (`Ltd` vs `Limited`); Globex merges
  cleanly. An exclusive field only vetoes on *disagreement*; identical registrations are no
  obstacle (and floor the pair as an identifier).
- **An exclusive registration number is compared on its canonical form.** Initech's two
  records carry the same registration written differently — `SC-45 6789` and `sc456789`. The
  `RegistrationNumber` semantic type normalizes both to `SC456789` (separators stripped,
  upper-cased) at ingest, so they compare equal and merge. Formatting is not a contradiction.
- **Phone is still normalized and exported.** Raw `+44 20 7946 0100` becomes `+442079460100`
  in the golden record, and `phones.csv` / `has-phone.csv` populate in the Neo4j ZIP.

## Pair veto vs. the grouping-level check

Every record in this sample populates `registration_number`, so the **pair veto**
(`ContradictionCheck`) is sufficient on its own — no accepted edge ever joins two different
registrations. `Exclusivity violations: 0` reflects that the grouping-level invariant
(`ClusterExclusivityCheck`) holds; that check fires only when a record *missing* the exclusive
value bridges two that contradict, which does not happen here.

The contrast is pinned by
`SampleScenarioTests.OrgExclusivity_UnrelatedTenantsStaySeparateWithRegistrationExclusive`
and `SampleScenarioTests.OrgExclusivity_UnrelatedTenantsMergeWhenRegistrationNotExclusive`
in `src/Linkuity.Cli.Tests` — the tests load this sample (the second with the `Exclusive`
role removed from `registration_number`) and assert both halves of the boundary flip.

## Files

- `sample.csv` — 10 input rows, 7 distinct companies, 2 sources (CRM + Marketing).
- `organizations-exclusivity.profile.json` — matching profile. `phone` and `domain_name` are
  matching identifiers; `registration_number` carries the `Exclusive` role (compared with the
  `exact` evaluator, one of the three the loader permits for an exclusive field).
- `organizations-exclusivity.merge.json` — merge policy. Per-field source-priority rules for
  building the golden record.
- `expectations.json` — assertions for `Run-Scenario.ps1`, including the
  `neo4jExports.nonEmpty` block that verifies Neo4j export populated.

## Cluster catalog

The sample produces 7 golden records:

| Cluster | Members | Registration scenario | What it proves |
|---|---|---|---|
| Northwind Trading | `crm-001` | unrelated tenant — same serviced-office reception phone (`+442079460100`) and address as Southgate, but different `registration_number` | registration exclusivity prevents the false-merge: phone is on and floors the pair, but the differing registration vetoes the merge → separate. Remove the `Exclusive` role and the shared phone false-merges them |
| Southgate Logistics | `crm-002` | unrelated tenant — same reception phone as Northwind | same boundary flip, viewed from the other tenant |
| Acme Widgets | `crm-010`, `mkt-011` | `mkt-011` carries the serviced-office phone `+442079460100` too | merges with `crm-010` on their shared `registration_number` (and domain) despite a `Ltd`/`Limited` name variant; the registration veto keeps `mkt-011` out of the tenants' cluster despite the shared phone |
| Globex Corporation | `crm-020`, `mkt-021` | everything agrees | clean cluster; identical registration is agreement, so no veto |
| Initech | `crm-030`, `mkt-031` | same registration, different formatting (`SC-45 6789` vs `sc456789`) | the `RegistrationNumber` normalizer folds both to `SC456789`, so they compare equal and merge; the one-digit phone difference neither helps nor vetoes |
| Umbrella Corporation | `crm-040` | unique registration | CRM-only singleton |
| Vandelay Industries | `mkt-041` | unique registration | Marketing-only singleton |

## What to check in the output

After running the pipeline:

1. **Golden records registration field** — `output/golden-records.csv` shows registration
   numbers in canonical form (`SC456789`, not `SC-45 6789`).
2. **Golden records phone field** — phones in E.164 form (`+442079460100`, not
   `+44 20 7946 0100`).
3. **Neo4j export** — `output/neo4j-export/phones.csv` lists distinct phone values;
   `output/neo4j-export/has-phone.csv` links each entity to its phone. Both are non-empty, and
   the shared reception phone links three entities (`crm-001`, `crm-002`, `mkt-011`).

## Run the scenario

From the repo root:

```powershell
.\scripts\Run-Scenario.ps1 -ScenarioPath samples\organizations-exclusivity
```

Expected: all checks pass — `goldenRecordCount = 7`, 7 cluster member checks, the
`expectedFields.*` checks (registration canonicalized, phone in E.164), and 2
`neo4jExports.nonEmpty` checks.

## Inspecting the result in Neo4j

After the standalone CLI run completes, `output/neo4j-export/load.cypher` plus the sibling
CSVs can be loaded into a Neo4j instance (drop the CSVs into Neo4j's `import/` directory, then
run `:source load.cypher`). Because the job's `contentType` is `organization`, every entity
and golden-record node carries an `:Organization` label alongside the umbrella `:Entity` /
`:GoldenRecord` label. The queries below use the umbrella labels so they also work on graphs
imported from a `person` job.

### Overview — all 7 golden records and their members

```cypher
MATCH (g:GoldenRecord)<-[:RESOLVED_TO]-(m:Entity)
RETURN g.cluster_id AS cluster_id,
       g.organization_name AS golden_name,
       g.registration_number AS golden_registration,
       g.phone AS golden_phone,
       count(m) AS member_count,
       collect(m.id) AS member_ids
ORDER BY member_count DESC, golden_name;
```

Expected: 7 rows. Acme, Globex, and Initech are 2-member clusters; the rest (Northwind,
Southgate, Umbrella, Vandelay) are singletons.

### Pin — the two tenants stay in separate clusters despite the shared reception phone

The core assertion of the sample: `crm-001` (Northwind) and `crm-002` (Southgate) share the
same E.164 phone (`+442079460100`) — which, with phone on as an identifier, would floor the
pair to a merge — but they differ on `registration_number`, and `registration_number` is
declared `Exclusive`, so the veto holds them apart. If this query returns
`clustered_together: true`, the `Exclusive` declaration has stopped working.

```cypher
MATCH (a:Entity {id: 'crm-001'})-[:RESOLVED_TO]->(g1:GoldenRecord)
MATCH (b:Entity {id: 'crm-002'})-[:RESOLVED_TO]->(g2:GoldenRecord)
MATCH (a)-[:HAS_PHONE]->(p:Phone)
MATCH (b)-[:HAS_PHONE]->(p)
RETURN a.organization_name AS left_name, a.registration_number AS left_registration,
       b.organization_name AS right_name, b.registration_number AS right_registration,
       p.value AS shared_phone,
       g1.cluster_id = g2.cluster_id AS clustered_together;
```

Expected: one row, `shared_phone: "+442079460100"`, `clustered_together: false`, with two
different registration numbers.

### Phone graph — the shared reception line links three entities

```cypher
MATCH (e:Entity)-[:HAS_PHONE]->(p:Phone)
RETURN p.value AS phone,
       count(e) AS entity_count,
       collect(e.id) AS entity_ids
ORDER BY entity_count DESC, phone;
```

Expected: 7 distinct phone values. `+442079460100` has 3 entities (`crm-001`, `crm-002`,
`mkt-011` — the shared serviced-office reception line); all other phone values have 1 entity
each.
