using Ardalis.Result;
using MediatR;
using SpaceOS.Modules.Inventory.Domain.Interfaces;

namespace SpaceOS.Modules.Inventory.Application.Queries.GetStockList;

public sealed class GetStockListQueryHandler : IRequestHandler<GetStockListQuery, Result<StockListResponse>>
{
    private readonly IInventoryRepository _repository;

    public GetStockListQueryHandler(IInventoryRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result<StockListResponse>> Handle(GetStockListQuery request, CancellationToken ct)
    {
        var (items, total) = await _repository
            .GetStockPageAsync(request.TenantId, request.MaterialType, request.Q, request.Page, request.PageSize, ct)
            .ConfigureAwait(false);

        var dtos = items.Select(a => new StockListItem(
            a.MaterialCatalogId,
            a.MaterialType,
            a.UnitOfMeasure,
            a.FullPanelQuantity,
            a.OffcutQuantity,
            a.TotalQuantity,
            a.UnitCost,
            a.ReorderPoint)).ToList();

        return Result<StockListResponse>.Success(new StockListResponse(dtos, total, request.Page, request.PageSize));
    }
}
