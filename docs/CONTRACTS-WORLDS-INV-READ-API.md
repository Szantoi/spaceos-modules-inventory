# WORLDS-INV-READ-API — warehouse read-model contract

Module-local contract doc for the three new read-only endpoints added under
`InventoryEndpoints.cs`. This lives inside `src/spaceos-modules-inventory/` because that is this
task's mutation boundary; the platform-level
`docs/knowledge/architecture/WORLDS_API_CONTRACTS_2026-07-18.md` (§3) describes the *old*
`GET /api/inventory/stock` contract and should be refreshed to match this doc as a follow-up —
that file lives outside this task's allowed paths, so it is intentionally not touched here.

There is no Swagger/OpenAPI generation in this host (minimal API, no `AddSwaggerGen`) — this
markdown file is the closest equivalent contract artifact for this module.

## Endpoints

All three require `RequireAuthorization("ManufacturerOnly")` (= any authenticated user) and a
`tid` claim (missing/invalid → **401**), same as every other endpoint in `InventoryEndpoints.cs`.
Tenant scoping is enforced in the repository layer via a SQL-translated `WHERE TenantId = @tid`
(see `InventoryRepository.cs`), independent of/in addition to the Postgres RLS session variable.

### `GET /api/inventory/stock`

Query: `materialType?`, `q?`, `page=1`, `pageSize=20`.

**Replaces** the old `GET /api/inventory/stock?materialType=` contract (single materialType →
single `StockLevelResponse`) that the warehouse portal called 7 times, once per hardcoded
materialType. `GetStockQuery`/`GetStockQueryHandler`/`StockLevelResponse` still exist unchanged —
they remain the in-process contract used by `InventoryProviderAdapter.IInventoryProvider`
(consumed by other modules in-process) — they are simply no longer reachable over this HTTP
route.

Response `200 StockListResponse`:

```jsonc
{
  "items": [
    {
      "materialCatalogId": "guid",
      "materialType": "MDF 18mm",
      "unitOfMeasure": "pcs",
      "fullPanelQuantity": 8,
      "offcutQuantity": 2,
      "totalQuantity": 10,
      "unitPrice": 8500.0,   // = MaterialCatalog.UnitCost — real, persisted domain field
      "reorderMin": 5        // = MaterialCatalog.ReorderPoint — real, persisted domain field
    }
  ],
  "total": 2,
  "page": 1,
  "pageSize": 20
}
```

One row per material catalog entry the tenant actually has `PanelStock` rows for (not every
catalog entry in the shared reference table). `materialType` does an exact, space-normalized
match (`"MDF18mm"` matches `"MDF 18mm"`, same normalization the rest of this module already
uses). `q` is a case-insensitive substring match against `materialType`, `description`, and
`supplierRef`.

`unitPrice`/`reorderMin` are populated because `MaterialCatalog.UnitCost`/`ReorderPoint` are real,
seeded, persisted fields (see `MaterialCatalogConfiguration.cs` `HasData`) — not invented. There
is no per-tenant price override and no lots/zones data in the domain, so none is exposed.

### `GET /api/inventory/movements`

Query: `materialType?`, `type?` (`Inbound|Consumption|Offcut|Scrap`, case-insensitive; unknown
value → **400**), `from?`, `to?` (ISO-8601; unparseable → **400**; `from > to` → **400**),
`page=1`, `pageSize=20`.

Response `200 MovementListResponse`, items sorted **`occurredAt` desc, `id` desc**
(deterministic — verified by a dedicated test with two movements sharing the same `occurredAt`):

```jsonc
{
  "items": [
    {
      "id": "guid",
      "materialType": "MDF 18mm",
      "movementType": "Inbound",
      "quantity": 8.0,
      "occurredAt": "2026-07-18T12:00:00Z",
      "reference": "PO-A-1"
    }
  ],
  "total": 3,
  "page": 1,
  "pageSize": 20
}
```

Read-only over the append-only `StockMovement` table — no writes, no mutation.

### `GET /api/inventory/summary`

No query params. Response `200 InventorySummaryResponse`:

```jsonc
{
  "activeMaterialTypeCount": 2,
  "totalQuantityByUnit": [ { "unitOfMeasure": "pcs", "quantity": 12 } ],
  "lowStockCount": 1,
  "totalStockValue": 91400.0,
  "generatedAt": "2026-07-22T10:00:00Z"
}
```

- `activeMaterialTypeCount` — distinct material catalog entries the tenant has `PanelStock` rows
  for.
- `totalQuantityByUnit` — raw physical quantity **bucketed by `unitOfMeasure`**, not a single
  cross-material sum. Physical quantities are not safely additive across materials tracked in
  different units (e.g. panel counts vs. a future metre-based edge-banding SKU), so this avoids
  fabricating a meaningless combined number. Today every seeded catalog entry uses `"pcs"`, so in
  practice this array currently has one bucket.
- `lowStockCount` — count of active materials whose total on-hand quantity is
  `<= MaterialCatalog.ReorderPoint`, a real per-catalog field. **Note:** this is a *different*
  threshold from the hardcoded `<= 5` constant baked into `PanelStock.ConsumeQuantity`'s
  `LowStockAlertEvent` trigger — that inconsistency already existed in the domain before this
  task and is out of scope to fix here; `ReorderPoint` is the more correct, configurable signal
  and is what this summary uses.
- `totalStockValue` — `Σ(totalQuantity × MaterialCatalog.UnitCost)` across all the tenant's active
  materials. Safe to sum across different physical units because currency is a single common
  unit (unlike raw physical quantity). **Documented gap:** the domain stores no currency code
  anywhere, so this number is only meaningful as "the tenant's one implicit home currency" — not
  fabricated, but not currency-labelled either.

## Pagination & validation policy (WORLDS-INV-READ-API)

- `page < 1` → **400**.
- `pageSize` outside `[1, 100]` → **400** (not silently clamped). This matches the existing
  `GET /api/inventory/offcuts` convention (`OffcutEndpoints.GetOffcutList`) so the whole module
  has one consistent pagination contract instead of two competing policies.
- `from`/`to` on `/movements`: unparseable date string → **400**; `from > to` → **400**.
- Unknown `type` on `/movements` → **400** with the list of valid `MovementType` names.

## Enum wire format

`movementType` on `/movements` items is the **string enum tag name** (`"Inbound"`,
`"Consumption"`, `"Offcut"`, `"Scrap"`), matching the majority convention already documented in
`docs/knowledge/architecture/WORLDS_API_CONTRACTS_2026-07-18.md` §3.4 (`OffcutStatus`,
`OffcutReservationStatus` are also string-tag-name; `ReservationStatus` is the one numeric
outlier). All response fields are camelCase.

## Data-source honesty notes (task constraint: no fabricated pricing/thresholds)

| Field | Source | Real? |
|---|---|---|
| `unitPrice` / (stock) | `MaterialCatalog.UnitCost` | Yes — persisted, seeded per material |
| `reorderMin` / (stock) | `MaterialCatalog.ReorderPoint` | Yes — persisted, seeded (default 5) |
| `totalStockValue` / (summary) | `Σ(quantity × UnitCost)` | Yes — derived from the above, no currency code stored (documented gap) |
| `lowStockCount` / (summary) | `quantity <= ReorderPoint` | Yes — real field, though unrelated to the separate hardcoded `<= 5` `LowStockAlertEvent` constant elsewhere in the domain |

Nothing here uses lots/zones data (out of scope per the task doc), and no field was defaulted to
a fake value where a real source was missing — everything either has a proven source or is
bucketed/omitted with the gap called out above.

## Implementation notes (repository layer)

`IInventoryRepository` gained:

- `GetStockPageAsync` / `GetAllStockAggregatesAsync` — tenant + `materialType`/`q` filtering is a
  single SQL-translated `join`+`Where` query (`InventoryRepository.FetchScopedStockRowsAsync`);
  only the tenant's own, already-filtered rows are ever pulled into memory. Grouping/summing
  those rows into one row per material catalog happens client-side afterwards
  (`BuildAggregates`) — EF Core's InMemory provider (used by this module's test suite) cannot
  translate `GroupBy` + a conditional `Sum` inside a projected constructor call to a compiled
  query (confirmed by hitting `InvalidOperationException: ... could not be translated` while
  building this feature); this shape keeps behaviour identical on Npgsql and InMemory instead of
  depending on provider-specific translation support.
- `GetMovementsPageAsync` — plain `Where` + `OrderByDescending(OccurredAt).ThenByDescending(Id)` +
  `Skip`/`Take` over `StockMovements`, fully SQL-translatable, no client-side aggregation needed
  (append-only row list, not an aggregate).

## Tests

`tests/SpaceOS.Modules.Inventory.Tests/Api/StockMovementSummaryEndpointsTests.cs` — real MediatR
handlers + real EF Core repository (InMemory provider) + real HTTP routing, only the JWT
validation itself swapped for `TenantHeaderAuthHandler` (reads tenant from an `X-Test-Tenant`
test-only header). Covers the mandatory tenant-A/tenant-B isolation proof on all three endpoints,
materialType/q filtering, the deterministic `occurredAt desc, id desc` movement tie-break, and the
real `unitPrice`/`reorderMin` sourcing.

Additional 400/validation-path coverage (mocked mediator, matching the existing
`InventoryEndpointsTests.cs` style) lives alongside the other `InventoryEndpoints` tests in that
same file.
