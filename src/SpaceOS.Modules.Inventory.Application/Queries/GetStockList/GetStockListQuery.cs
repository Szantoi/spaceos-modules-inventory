using Ardalis.Result;
using MediatR;

namespace SpaceOS.Modules.Inventory.Application.Queries.GetStockList;

/// <summary>
/// Single paginated, filterable stock list — replaces the warehouse portal's
/// 7 hardcoded per-materialType calls to the old GET /api/inventory/stock contract.
/// (WORLDS-INV-READ-API)
/// </summary>
public sealed record GetStockListQuery(
    Guid TenantId,
    string? MaterialType,
    string? Q,
    int Page,
    int PageSize) : IRequest<Result<StockListResponse>>;

public sealed record StockListResponse(
    IReadOnlyList<StockListItem> Items,
    int Total,
    int Page,
    int PageSize);

/// <summary>
/// One aggregated stock position per material catalog entry for the caller's tenant.
/// <c>UnitPrice</c> and <c>ReorderMin</c> are sourced straight from the real, persisted
/// <c>MaterialCatalog.UnitCost</c> / <c>MaterialCatalog.ReorderPoint</c> fields — never
/// fabricated. There is no per-tenant price override or lot/zone data in the domain, so
/// none is exposed here.
/// </summary>
public sealed record StockListItem(
    Guid MaterialCatalogId,
    string MaterialType,
    string UnitOfMeasure,
    int FullPanelQuantity,
    int OffcutQuantity,
    int TotalQuantity,
    decimal UnitPrice,
    int ReorderMin);
