namespace SpaceOS.Modules.Inventory.Domain.ReadModels;

/// <summary>
/// Read-only, per-tenant aggregation of <see cref="Aggregates.PanelStock"/> rows for one
/// <see cref="Aggregates.MaterialCatalog"/> entry. Computed entirely in the repository layer
/// (SQL GROUP BY) — never by materializing PanelStock rows into memory first.
///
/// <c>UnitCost</c> and <c>ReorderPoint</c> are copied straight from the tenant-independent
/// <see cref="Aggregates.MaterialCatalog"/> reference row — both are real, persisted domain
/// fields (see MaterialCatalogConfiguration seed data), not invented values.
/// (WORLDS-INV-READ-API)
/// </summary>
public sealed record StockCatalogAggregate(
    Guid MaterialCatalogId,
    string MaterialType,
    string UnitOfMeasure,
    int FullPanelQuantity,
    int OffcutQuantity,
    int TotalQuantity,
    decimal UnitCost,
    int ReorderPoint);
