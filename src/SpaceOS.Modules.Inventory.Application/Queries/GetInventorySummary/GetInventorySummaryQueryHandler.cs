using Ardalis.Result;
using MediatR;
using SpaceOS.Modules.Inventory.Domain.Interfaces;

namespace SpaceOS.Modules.Inventory.Application.Queries.GetInventorySummary;

public sealed class GetInventorySummaryQueryHandler
    : IRequestHandler<GetInventorySummaryQuery, Result<InventorySummaryResponse>>
{
    private readonly IInventoryRepository _repository;

    public GetInventorySummaryQueryHandler(IInventoryRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result<InventorySummaryResponse>> Handle(GetInventorySummaryQuery request, CancellationToken ct)
    {
        var aggregates = await _repository.GetAllStockAggregatesAsync(request.TenantId, ct).ConfigureAwait(false);

        var byUnit = aggregates
            .GroupBy(a => a.UnitOfMeasure)
            .Select(g => new QuantityByUnit(g.Key, g.Sum(x => x.TotalQuantity)))
            .OrderBy(x => x.UnitOfMeasure)
            .ToList();

        var lowStockCount = aggregates.Count(a => a.TotalQuantity <= a.ReorderPoint);
        var totalStockValue = aggregates.Sum(a => a.TotalQuantity * a.UnitCost);

        return Result<InventorySummaryResponse>.Success(new InventorySummaryResponse(
            ActiveMaterialTypeCount: aggregates.Count,
            TotalQuantityByUnit: byUnit,
            LowStockCount: lowStockCount,
            TotalStockValue: totalStockValue,
            GeneratedAt: DateTime.UtcNow));
    }
}
