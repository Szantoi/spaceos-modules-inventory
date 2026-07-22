using Ardalis.Result;
using MediatR;

namespace SpaceOS.Modules.Inventory.Application.Queries.GetInventorySummary;

/// <summary>
/// Honest warehouse KPI summary — computed only from PanelStock + MaterialCatalog.
/// (WORLDS-INV-READ-API)
/// </summary>
public sealed record GetInventorySummaryQuery(Guid TenantId) : IRequest<Result<InventorySummaryResponse>>;

/// <summary>
/// <c>TotalQuantityByUnit</c> buckets raw physical quantity by <c>UnitOfMeasure</c> instead of a
/// single cross-material sum, because PanelStock quantities are not safely summable across
/// materials tracked in different units (e.g. "pcs" panels vs. a future "m" edge-banding SKU).
/// <c>TotalStockValue</c> IS safely summable across materials because it is expressed in a
/// single currency unit (quantity × MaterialCatalog.UnitCost per catalog row, then summed) —
/// no currency code is stored anywhere in the domain, so this assumes the tenant's single
/// implicit home currency (documented gap, not fabricated data).
/// <c>LowStockCount</c> uses the real, persisted <c>MaterialCatalog.ReorderPoint</c> field as
/// the threshold (not the unrelated hardcoded "&lt;= 5" constant baked into
/// PanelStock.ConsumeQuantity's LowStockAlertEvent trigger — that one is a pre-existing,
/// out-of-scope inconsistency in the domain, left untouched by this task).
/// </summary>
public sealed record InventorySummaryResponse(
    int ActiveMaterialTypeCount,
    IReadOnlyList<QuantityByUnit> TotalQuantityByUnit,
    int LowStockCount,
    decimal TotalStockValue,
    DateTime GeneratedAt);

public sealed record QuantityByUnit(string UnitOfMeasure, int Quantity);
