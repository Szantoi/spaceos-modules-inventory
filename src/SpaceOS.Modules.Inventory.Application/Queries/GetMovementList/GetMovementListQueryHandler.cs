using Ardalis.Result;
using MediatR;
using SpaceOS.Modules.Inventory.Domain.Interfaces;

namespace SpaceOS.Modules.Inventory.Application.Queries.GetMovementList;

public sealed class GetMovementListQueryHandler : IRequestHandler<GetMovementListQuery, Result<MovementListResponse>>
{
    private readonly IInventoryRepository _repository;

    public GetMovementListQueryHandler(IInventoryRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result<MovementListResponse>> Handle(GetMovementListQuery request, CancellationToken ct)
    {
        var (items, total) = await _repository
            .GetMovementsPageAsync(
                request.TenantId, request.MaterialType, request.Type, request.From, request.To,
                request.Page, request.PageSize, ct)
            .ConfigureAwait(false);

        // Small, tenant-independent reference table — one extra lookup, not one per row.
        var catalogs = await _repository.GetAllMaterialCatalogsAsync(ct).ConfigureAwait(false);
        var materialTypeById = catalogs.ToDictionary(c => c.Id, c => c.MaterialType);

        var dtos = items.Select(m => new MovementListItem(
            m.Id,
            materialTypeById.TryGetValue(m.MaterialCatalogId, out var name) ? name : "Unknown",
            m.MovementType.ToString(),
            m.Quantity,
            m.OccurredAt,
            m.Reference)).ToList();

        return Result<MovementListResponse>.Success(new MovementListResponse(dtos, total, request.Page, request.PageSize));
    }
}
