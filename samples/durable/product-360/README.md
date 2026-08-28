# product-360 (durable sample)

Demonstrates that the matching engine resolves a **product** dataset end to end
through a **configuration-only `product.profile.json`** — no engine code changes
beyond the role generalisations (`FieldRole.Identifier` and `FieldRole.Exclusive`).
Product is not a built-in content type, so `--profiles product.profile.json` is
passed on every `ingest-incremental` step.

This sample is the flagship for **GTIN as an exclusive field (F56)**. A GTIN is the
cleanest example of a field that is *both* an identifier and exclusive: same GTIN
means same product (agreement settles it), and different GTIN means different
product (disagreement settles it, and no amount of similarity elsewhere may overturn
that). SKU is contrasted deliberately as an identifier that is **not** exclusive —
one product legitimately carries several SKUs (region variants), so a SKU
disagreement is evidence of nothing.

## What it shows

- **Config-only profile** — `product.profile.json` declares `sku` as an
  `Identifier` and `gtin` as both `Identifier` and `Exclusive`, each with `exact`
  similarity and weight 3.0. No C# code changes are required; the profile drives
  everything. (`exact` is one of the three evaluators the loader permits for an
  exclusive field — only `exact`, `date` and `numeric` return 1.0 exactly when two
  values are the same value.)
- **SKU is a non-exclusive identifier — a region variant still merges on GTIN.**
  `supp-020` (source: Supplier) uses a region-variant SKU `ALPHA-100-EU`, so its SKU
  key misses `cat-001`'s `ALPHA-100`. It still auto-merges because it shares GTIN
  `00012345600012`. A differing SKU does not veto anything — SKU is not exclusive.
- **GTIN exclusivity holds a same-SKU / different-GTIN row apart.** `shop-010`
  (source: Shop) shares SKU `ALPHA-100` with `cat-001` — the `exact-value` blocking
  strategy produces a shared SKU key, so the pair is evaluated — but it carries a
  **different** GTIN, `00099999900010`. Because `gtin` is exclusive, the differing
  GTIN **vetoes the merge outright**: `shop-010` ("Widget Alpha 2024", a
  differently-barcoded edition) is a **different product**, not a member of the Alpha
  cluster. Without exclusivity the shared SKU would have merged it. This is the row
  the sample exists to teach.
- **Same name, different identifiers → kept separate by rule, not by weighting.**
  `web-030` (source: Web) has a different SKU (`ZETA-900`) and a different GTIN
  (`00077777700030`) but the same `product_name` (`Widget Alpha`). The `token-name`
  strategy creates a shared name block so the pair is evaluated; the differing GTIN
  vetoes the merge before scoring even runs. The knockoff is held apart by the
  exclusivity **declaration** — not merely because the weighted score happened to
  land below the auto-match cut.

## Pair veto vs. the grouping-level check

Every record in this sample populates `gtin`, so the **pair veto**
(`ContradictionCheck`) is sufficient on its own: no accepted edge ever joins two
different GTINs, so no cluster can span two GTIN values. `Exclusivity violations: 0`
on every ingest confirms the grouping-level invariant (`ClusterExclusivityCheck`)
holds — it fires only when a record *missing* the exclusive value bridges two that
contradict, which does not happen here.

## Final state

| Cluster | Members | How |
|---------|---------|-----|
| Alpha cluster | cat-001, supp-020 | shared GTIN `00012345600012` (SKU differs — region variant) |
| shop-010 singleton | shop-010 | same SKU as Alpha but a **different** GTIN → held apart by GTIN exclusivity |
| Beta singleton | cat-002 | no matching record |
| Gamma singleton | cat-003 | no matching record |
| Web singleton | web-030 | different SKU **and** GTIN → vetoed, kept separate |

5 clusters total, no false merge. `shop-010` and `web-030` are each correctly kept
as their own entity because their GTIN differs from the Alpha product's.

> **Contrast with the pre-F56 sample.** Before GTIN was declared exclusive, `shop-010`
> merged into the Alpha cluster on the shared SKU (giving a 3-member Alpha cluster of
> cat-001/shop-010/supp-020), and `web-030` stayed separate only because its weighted
> score fell below the auto cut. Declaring `gtin` exclusive turns both separations into
> guarantees by rule: a different GTIN is a different product, full stop.

## Run it

```powershell
pwsh scripts/Run-DurableScenario.ps1 -ScenarioPath samples/durable/product-360
```

All checks should pass. Edit `product.profile.json` to retune weights, evaluators,
blocking, thresholds, or the exclusive declaration without touching any engine code.
