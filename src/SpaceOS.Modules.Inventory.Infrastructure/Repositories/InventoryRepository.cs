using Microsoft.EntityFrameworkCore;
using SpaceOS.Modules.Inventory.Domain.Aggregates;
using SpaceOS.Modules.Inventory.Domain.Enums;
using SpaceOS.Modules.Inventory.Domain.Interfaces;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;

namespace SpaceOS.Modules.Inventory.Infrastructure.Repositories;

public class InventoryRepository : IInventoryRepository
{
    private readonly InventoryDbContext _db;

    public InventoryRepository(InventoryDbContext db)
    {
        _db = db;
    }

    // Normalize: strip spaces so "MDF18mm" matches DB value "MDF 18mm"
    private static string Normalize(string t) => t.Replace(" ", "");

    public async Task<MaterialCatalog?> GetMaterialCatalogByTypeAsync(string materialType, CancellationToken ct = default)
    {
        var norm = Normalize(materialType);
        return await _db.MaterialCatalogs.AsNoTracking()
            .FirstOrDefaultAsync(m => m.MaterialType.Replace(" ", "") == norm, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MaterialCatalog>> GetAllMaterialCatalogsAsync(CancellationToken ct = default)
        => await _db.MaterialCatalogs.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<PanelStock>> GetStockByMaterialTypeAsync(string materialType, CancellationToken ct = default)
    {
        var norm = Normalize(materialType);
        var catalogIds = await _db.MaterialCatalogs.AsNoTracking()
            .Where(m => m.MaterialType.Replace(" ", "") == norm)
            .Select(m => m.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return await _db.PanelStocks.AsNoTracking()
            .Where(s => catalogIds.Contains(s.MaterialCatalogId))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task AddPanelStockAsync(PanelStock stock, CancellationToken ct = default)
        => await _db.PanelStocks.AddAsync(stock, ct).ConfigureAwait(false);

    public async Task<PanelStock?> GetPanelStockByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.PanelStocks.FindAsync(new object[] { id }, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<Offcut>> GetAvailableOffcutsByMaterialTypeAsync(string materialType, CancellationToken ct = default)
    {
        var norm = Normalize(materialType);
        var catalogIds = await _db.MaterialCatalogs.AsNoTracking()
            .Where(m => m.MaterialType.Replace(" ", "") == norm)
            .Select(m => m.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return await _db.Offcuts.AsNoTracking()
            .Where(o => catalogIds.Contains(o.MaterialCatalogId) && o.Status == OffcutStatus.Available)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task AddOffcutAsync(Offcut offcut, CancellationToken ct = default)
        => await _db.Offcuts.AddAsync(offcut, ct).ConfigureAwait(false);

    public async Task<Offcut?> GetOffcutByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.Offcuts.FindAsync(new object[] { id }, ct).ConfigureAwait(false);

    public async Task AddStockMovementAsync(StockMovement movement, CancellationToken ct = default)
        => await _db.StockMovements.AddAsync(movement, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<StockMovement>> GetMovementsByMaterialTypeAndDateRangeAsync(
        string materialType, DateTime from, DateTime to, CancellationToken ct = default)
    {
        var norm = Normalize(materialType);
        var catalogIds = await _db.MaterialCatalogs.AsNoTracking()
            .Where(m => m.MaterialType.Replace(" ", "") == norm)
            .Select(m => m.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return await _db.StockMovements.AsNoTracking()
            .Where(m => catalogIds.Contains(m.MaterialCatalogId) && m.OccurredAt >= from && m.OccurredAt <= to)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
        => await _db.SaveChangesAsync(ct).ConfigureAwait(false);
}
