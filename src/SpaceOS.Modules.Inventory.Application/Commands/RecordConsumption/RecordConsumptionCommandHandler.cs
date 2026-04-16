using Ardalis.Result;
using MediatR;
using SpaceOS.Modules.Inventory.Domain.Aggregates;
using SpaceOS.Modules.Inventory.Domain.Enums;
using SpaceOS.Modules.Inventory.Domain.Interfaces;

namespace SpaceOS.Modules.Inventory.Application.Commands.RecordConsumption;

public sealed class RecordConsumptionCommandHandler : IRequestHandler<RecordConsumptionCommand, Result>
{
    private readonly IInventoryRepository _repository;

    public RecordConsumptionCommandHandler(IInventoryRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result> Handle(RecordConsumptionCommand request, CancellationToken ct)
    {
        var catalog = await _repository.GetMaterialCatalogByTypeAsync(request.MaterialType, ct).ConfigureAwait(false);
        if (catalog is null)
            return Result.NotFound($"Material type '{request.MaterialType}' not found.");

        var movement = StockMovement.Record(
            request.TenantId,
            MovementType.Consumption,
            catalog.Id,
            request.Area,
            request.OccurredAt,
            request.Reason);

        await _repository.AddStockMovementAsync(movement, ct).ConfigureAwait(false);
        await _repository.SaveChangesAsync(ct).ConfigureAwait(false);

        return Result.Success();
    }
}
