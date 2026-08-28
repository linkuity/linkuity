# People — Phone-Noise Sample

A 10-row dataset that teaches the **precise F56 fix** for a shared, unreliable
identifier. Phone is a household landline — genuinely unreliable for identity
(shared landlines, recently-recycled numbers, port confusion) — and it is left **on**
as a matching identifier. On its own it would false-merge two brothers who share the
number. Declaring `date_of_birth` **Exclusive** stops exactly that merge while keeping
phone's evidence, because the brothers' birthdays differ and an exclusive field's
disagreement vetoes a merge outright.

## The two fixes, and why this one is precise

Two brothers, James (`crm-001`) and Marcus (`crm-002`), share a last name, the
household phone `+12125559999`, and an address. They are different people — their
`date_of_birth` differs — and must not merge. There are two ways to stop the merge:

- **The blunt fix — switch phone off.** Give `phone` empty `roles: []` and it never
  contributes to matching, so nothing floors the brothers together. It works here, but
  it throws away a signal that in real data often helps distinguish or confirm people.
- **The precise fix — declare birthday exclusive (this sample).** Keep `phone` on, and
  declare `date_of_birth` `Exclusive`. The brothers' differing birthdays veto their
  pair before it is ever scored, so the shared phone cannot merge them — and every
  place phone genuinely helps is preserved. Being right does not cost the evidence.

## What this sample exercises

- **Birthday exclusivity changes the cluster boundary.** With phone on and
  `date_of_birth` exclusive, the brothers stay in separate clusters: their differing
  DOB is a contradiction the veto removes, touching only the `crm-001`/`crm-002` edge.
  Remove the `Exclusive` role (phone still on) and the shared household phone floors
  them to a false merge. The `Exclusive` declaration is doing the real work on this row
  pair — pinned by the two `SampleScenarioTests` below.
- **The shared phone is an active threat here, not an inert column.** `mkt-011` (Emma,
  Marketing) *also* carries the household phone `+12125559999`. Without birthday
  exclusivity, phone floors `mkt-011` to the brothers too, dragging Emma's record into
  a four-record false cluster. Birthday exclusivity vetoes every one of those
  cross-person edges (all disagree on DOB), leaving Emma to merge only with her true
  duplicate `crm-010` on their shared birthday.
- **Agreement, not disagreement, still merges.** Emma, Frank and Iris each merge
  because both records share an exact `date_of_birth`. An exclusive field only vetoes on
  *disagreement*; identical birthdays are no obstacle (and floor the pair as an
  identifier, exactly as before).
- **Phone is still normalized.** Raw `(212) 555-9999` becomes `+12125559999` in the
  golden record output.
- **Phone is still exported to Neo4j.** `phones.csv` and `has-phone.csv` populate in
  the Neo4j ZIP — the per-entity phone relationship is preserved.

## Pair veto vs. the grouping-level check

Every record in this sample populates `date_of_birth`, so the **pair veto**
(`ContradictionCheck`) is sufficient on its own — no accepted edge ever joins two
different birthdays. `Exclusivity violations: 0` reflects that the grouping-level
invariant (`ClusterExclusivityCheck`) holds; that check fires only when a record
*missing* the exclusive value bridges two that contradict, which does not happen here.

Note: in `matches.csv`, a pair sharing an exact strong-identifier field (e.g.
`date_of_birth` for Emma/Frank/Iris) scores in the auto-match band at the identifier
floor (~0.98), not a "perfect" 1.0.

The contrast is pinned by `SampleScenarioTests.PhoneNoise_BrothersStaySeparateWithBirthdayExclusive`
and `SampleScenarioTests.PhoneNoise_BrothersMergeWhenBirthdayNotExclusive` in
`src/Linkuity.Cli.Tests` — the tests load this sample (the second with the `Exclusive`
role removed from `date_of_birth`) and assert both halves of the boundary flip.

## Files

- `sample.csv` — 10 input rows, 7 distinct people, 2 sources (CRM + Marketing).
- `people-phone-noise.profile.json` — matching profile. `phone` is a matching
  identifier; `date_of_birth` carries the `Exclusive` role (compared with the `date`
  evaluator, one of the three the loader permits for an exclusive field).
- `people-phone-noise.merge.json` — merge policy. Per-field source-priority rules for
  building the golden record.
- `expectations.json` — assertions for `Run-Scenario.ps1`, including the
  `neo4jExports.nonEmpty` block that verifies Neo4j export populated.

## Cluster catalog

The sample produces 7 golden records:

| Cluster | Members | Phone scenario | What it proves |
|---|---|---|---|
| James Smith | `crm-001` | brothers — same household phone (`+12125559999`) as Marcus, but different `date_of_birth` | birthday exclusivity prevents the false-merge: phone is on and floors the pair, but the differing DOB vetoes the merge → separate. Remove the `Exclusive` role and the shared phone false-merges them |
| Marcus Smith | `crm-002` | brothers — same household phone as James | same boundary flip, viewed from Marcus's side |
| Emma Edwards | `crm-010`, `mkt-011` | `mkt-011` carries the household phone `+12125559999` too | shares an exact `date_of_birth` with `crm-010` → merges on that; the birthday veto keeps `mkt-011` out of the brothers' cluster despite the shared phone |
| Frank Foster | `crm-020`, `mkt-021` | phones agree (`0400`) | shares an exact `date_of_birth` → clean cluster; identical DOB is agreement, so no veto |
| Iris Ito | `crm-030`, `mkt-031` | phones differ by 1 digit (`0700` vs `0701`) | shared `date_of_birth` floors the match; the one-digit phone difference neither helps nor vetoes |
| Greg Green | `crm-040` | unique phone | CRM-only singleton |
| Henry Hill | `mkt-041` | unique phone | Marketing-only singleton |

## What to check in the output

After running the pipeline:

1. **Golden records phone field** — `output/golden-records.csv` shows phones in E.164
   form (`+12125550100`, not `(212) 555-0100`).
2. **Neo4j export** — `output/neo4j-export/phones.csv` lists distinct phone values;
   `output/neo4j-export/has-phone.csv` links each entity to its phone. Both are
   non-empty.

## Run the scenario

From the repo root:

```powershell
.\scripts\Run-Scenario.ps1 -Scenario samples\people-phone-noise -Mode Cli
```

Expected: all checks pass — `goldenRecordCount = 7`, 7 cluster member checks, ~14
`expectedFields.*` checks (phone in E.164 across clusters), 2 `neo4jExports.nonEmpty`
checks.

## Inspecting the result in Neo4j

After the standalone CLI run completes, `output/neo4j-export/load.cypher` plus the
sibling CSVs can be loaded into a Neo4j instance (drop the CSVs into Neo4j's `import/`
directory, then run `:source load.cypher`). Because the job's `contentType` is
`person`, every entity and golden-record node carries a `:Person` label alongside the
umbrella `:Entity` / `:GoldenRecord` label. The queries below use the umbrella labels
so they also work on graphs imported from an `organization` job.

### Overview — all 7 golden records and their members

Confirms the cluster topology of the sample at a glance.

```cypher
MATCH (g:GoldenRecord)<-[:RESOLVED_TO]-(m:Entity)
RETURN g.cluster_id AS cluster_id,
       g.first_name AS golden_first,
       g.last_name AS golden_last,
       g.phone AS golden_phone,
       count(m) AS member_count,
       collect(m.id) AS member_ids
ORDER BY member_count DESC, golden_last;
```

Expected: 7 rows. Emma, Frank, and Iris are 2-member clusters; the rest (James,
Marcus, Greg, Henry) are singletons.

### Pin #1 — James and Marcus stay in separate clusters despite the shared household phone

The core assertion of the sample: `crm-001` (James) and `crm-002` (Marcus) share the
same E.164 phone (`+12125559999`) — which, with phone on as an identifier, would floor
the pair to a merge — but they differ on `date_of_birth`, and `date_of_birth` is
declared `Exclusive`, so the veto holds them apart. If this query returns
`clustered_together: true`, the `Exclusive` declaration has stopped working.

```cypher
MATCH (a:Entity {id: 'crm-001'})-[:RESOLVED_TO]->(g1:GoldenRecord)
MATCH (b:Entity {id: 'crm-002'})-[:RESOLVED_TO]->(g2:GoldenRecord)
MATCH (a)-[:HAS_PHONE]->(p:Phone)
MATCH (b)-[:HAS_PHONE]->(p)
RETURN a.first_name AS left_first, a.last_name AS left_last,
       b.first_name AS right_first, b.last_name AS right_last,
       p.value AS shared_phone,
       g1.cluster_id = g2.cluster_id AS clustered_together,
       g1.cluster_id AS left_cluster, g2.cluster_id AS right_cluster;
```

Expected: one row, `shared_phone: "+12125559999"`, `clustered_together: false`. The
`MATCH (a)-[:HAS_PHONE]->(p:Phone) MATCH (b)-[:HAS_PHONE]->(p)` pattern verifies they
really do connect to the same `:Phone` node.

### Pin #2 — Emma's two rows merged on birthday, and the household phone did NOT drag them into the brothers

`crm-010` and `mkt-011` are the same person and merge on their shared `date_of_birth`.
`mkt-011` also carries the brothers' household phone `+12125559999`, but the birthday
veto keeps it out of the brothers' cluster.

```cypher
MATCH (:Entity {id: 'crm-010'})-[:RESOLVED_TO]->(g:GoldenRecord)
MATCH (m:Entity)-[:RESOLVED_TO]->(g)
OPTIONAL MATCH (m)-[:HAS_PHONE]->(p:Phone)
RETURN m.id AS member_id, m.source AS source,
       m.first_name AS first_name, m.last_name AS last_name,
       p.value AS source_phone,
       g.first_name AS golden_first, g.last_name AS golden_last,
       g.phone AS golden_phone
ORDER BY m.id;
```

Expected: 2 rows (`crm-010`, `mkt-011`) and no brothers — `mkt-011`'s `source_phone`
is `+12125559999` yet it clusters with Emma, not James/Marcus.

### Phone graph — every entity links to its phone, including the shared one

Confirms that phone is still exported. James, Marcus and Emma's `mkt-011` all connect
to the same shared `:Phone` node; everyone else has their own.

```cypher
MATCH (e:Entity)-[:HAS_PHONE]->(p:Phone)
RETURN p.value AS phone,
       count(e) AS entity_count,
       collect(e.id) AS entity_ids
ORDER BY entity_count DESC, phone;
```

Expected: 7 distinct phone values. `+12125559999` has 3 entities (`crm-001`,
`crm-002`, `mkt-011` — the shared household phone); `+12125550400` has 2 (`crm-020`,
`mkt-021` — Frank's two records agree on phone); all other phone values have 1 entity
each.
