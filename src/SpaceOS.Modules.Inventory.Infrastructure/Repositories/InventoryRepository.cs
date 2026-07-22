using Microsoft.EntityFrameworkCore;
using SpaceOS.Modules.Inventory.Domain.Aggregates;
using SpaceOS.Modules.Inventory.Domain.Enums;
using SpaceOS.Modules.Inventory.Domain.Interfaces;
using SpaceOS.Modules.Inventory.Domain.ReadModels;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;

namespace SpaceOS.Modules.Inventory.Infrastructure.Repositories;

public class InventoryRepository : IInventoryRepository
{
    private readonly InventoryDbContext _db;

    public InventoryRepository(InventoryDbContext db)
    {
        _db = db;
    }

    // Normalize: strip spaces so "MDF18mm" matches DB value "MDF 18mm".
    // Comparison is done in-memory (after ToList) to avoid EF/Npgsql translation
    // differences between InMemory and PostgreSQL providers.
    private static string Normalize(string t) => t.Replace(" ", "");

    private async Task<List<MaterialCatalog>> LoadAllCatalogsAsync(CancellationToken ct) =>
        await _db.MaterialCatalogs.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

    public async Task<MaterialCatalog?> GetMaterialCatalogByTypeAsync(string materialType, CancellationToken ct = default)
    {
        var norm = Normalize(materialType);
        var all = await LoadAllCatalogsAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(m => Normalize(m.MaterialType) == norm);
    }

    public async Task<IReadOnlyList<MaterialCatalog>> GetAllMaterialCatalogsAsync(CancellationToken ct = default)
        => await LoadAllCatalogsAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<PanelStock>> GetStockByMaterialTypeAsync(string materialType, CancellationToken ct = default)
    {
        var catalog = await GetMaterialCatalogByTypeAsync(materialType, ct).ConfigureAwait(false);
        if (catalog is null) return Array.Empty<PanelStock>();
        return await _db.PanelStocks.AsNoTracking()
            .Where(s => s.MaterialCatalogId == catalog.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task AddPanelStockAsync(PanelStock stock, CancellationToken ct = default)
        => await _db.PanelStocks.AddAsync(stock, ct).ConfigureAwait(false);

    public async Task<PanelStock?> GetPanelStockByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.PanelStocks.FindAsync(new object[] { id }, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<Offcut>> GetAvailableOffcutsByMaterialTypeAsync(string materialType, CancellationToken ct = default)
    {
        var catalog = await GetMaterialCatalogByTypeAsync(materialType, ct).ConfigureAwait(false);
        if (catalog is null) return Array.Empty<Offcut>();
        return await _db.Offcuts.AsNoTracking()
            .Where(o => o.MaterialCatalogId == catalog.Id && o.Status == OffcutStatus.Available)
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
        var catalog = await GetMaterialCatalogByTypeAsync(materialType, ct).ConfigureAwait(false);
        if (catalog is null) return Array.Empty<StockMovement>();
        return await _db.StockMovements.AsNoTracking()
            .Where(m => m.MaterialCatalogId == catalog.Id && m.OccurredAt >= from && m.OccurredAt <= to)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task AddOffcutReservationAsync(OffcutReservation reservation, CancellationToken ct = default)
        => await _db.OffcutReservations.AddAsync(reservation, ct).ConfigureAwait(false);

    public async Task<OffcutReservation?> GetOffcutReservationByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.OffcutReservations.FindAsync(new object[] { id }, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<OffcutReservation>> GetReservationsByOffcutIdAsync(Guid offcutId, CancellationToken ct = default)
        => await _db.OffcutReservations.AsNoTracking()
            .Where(r => r.OffcutId == offcutId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public async Task<(IReadOnlyList<Offcut> Items, int Total)> GetOffcutPagedAsync(
        string? status, string? materialCode, decimal? minVolumeM3, DateTime? createdAfter,
        int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.Offcuts.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status) &&
            Enum.TryParse<OffcutStatus>(status, ignoreCase: true, out var parsedStatus))
            query = query.Where(o => o.Status == parsedStatus);

        if (!string.IsNullOrWhiteSpace(materialCode))
            query = query.Where(o => o.MaterialCode == materialCode);

        if (minVolumeM3.HasValue)
            query = query.Where(o => o.VolumeM3 >= minVolumeM3.Value);

        if (createdAfter.HasValue)
            query = query.Where(o => o.CreatedAt >= createdAfter.Value);

        var total = await query.CountAsync(ct).ConfigureAwait(false);
        var items = await query
            .OrderByDescending(o => o.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return (items, total);
    }

    public async Task<IReadOnlyList<Offcut>> GetAllOffcutsAsync(CancellationToken ct = default)
        => await _db.Offcuts.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<Offcut>> GetOffcutsByOriginSheetIdAsync(Guid tenantId, Guid originSheetId, CancellationToken ct = default)
        => await _db.Offcuts.AsNoTracking()
            .Where(o => o.TenantId == tenantId && o.OriginCuttingSheetId == originSheetId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public async Task<OffcutBatch?> GetOffcutBatchAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken ct = default)
        => await _db.OffcutBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.TenantId == tenantId && b.SourceType == sourceType && b.SourceId == sourceId, ct)
            .ConfigureAwait(false);

    public async Task AddOffcutBatchAsync(OffcutBatch batch, CancellationToken ct = default)
        => await _db.OffcutBatches.AddAsync(batch, ct).ConfigureAwait(false);

    public async Task AddReorderOutboxAsync(InventoryReorderOutbox outbox, CancellationToken ct = default)
        => await _db.InventoryReorderOutboxes.AddAsync(outbox, ct).ConfigureAwait(false);

    public async Task<int> GetTotalStockQuantityAsync(Guid tenantId, Guid materialCatalogId, CancellationToken ct = default)
        => await _db.PanelStocks.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.MaterialCatalogId == materialCatalogId)
            .SumAsync(s => s.Quantity, ct)
            .ConfigureAwait(false);

    // ── Warehouse read model (WORLDS-INV-READ-API) ─────────────────────────────
    // Tenant + filter scoping (join + Where) happens entirely in SQL — the query below never
    // pulls the whole PanelStocks table into memory: only the tenant's own, already
    // materialType/q-filtered rows are fetched. Grouping/summing that small, per-tenant result
    // set client-side is a deliberate trade-off — EF Core's InMemory provider (used by this
    // module's tests) cannot translate GroupBy+conditional-Sum-in-Select-constructor to a
    // compiled query (verified: throws InvalidOperationException at runtime), and this shape
    // keeps behaviour identical between InMemory and Npgsql instead of relying on
    // provider-specific translation quirks.
    private async Task<List<StockRow>> FetchScopedStockRowsAsync(
        Guid tenantId, string? materialType, string? q, CancellationToken ct)
    {
        var query =
            from s in _db.PanelStocks.AsNoTracking()
            join c in _db.MaterialCatalogs.AsNoTracking() on s.MaterialCatalogId equals c.Id
            where s.TenantId == tenantId
            select new StockRow(
                c.Id, c.MaterialType, c.UnitOfMeasure, c.UnitCost, c.ReorderPoint,
                c.Description, c.SupplierRef, s.StockType, s.Quantity);

        if (!string.IsNullOrWhiteSpace(materialType))
        {
            var norm = Normalize(materialType);
            query = query.Where(x => x.MaterialType.Replace(" ", "") == norm);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.ToLower();
            query = query.Where(x =>
                x.MaterialType.ToLower().Contains(needle) ||
                x.Description.ToLower().Contains(needle) ||
                x.SupplierRef.ToLower().Contains(needle));
        }

        return await query.ToListAsync(ct).ConfigureAwait(false);
    }

    // Flat, SQL-projected (join + Where translated to a single query) row — grouped/summed
    // client-side afterwards in BuildAggregates. Description/SupplierRef only exist to support
    // the `q` free-text filter above; they are not part of the final response DTO.
    private sealed record StockRow(
        Guid MaterialCatalogId, string MaterialType, string UnitOfMeasure, decimal UnitCost, int ReorderPoint,
        string Description, string SupplierRef, StockType StockType, int Quantity);

    private static List<StockCatalogAggregate> BuildAggregates(IEnumerable<StockRow> rows) =>
        rows
            .GroupBy(r => new { r.MaterialCatalogId, r.MaterialType, r.UnitOfMeasure, r.UnitCost, r.ReorderPoint })
            .Select(g => new StockCatalogAggregate(
                g.Key.MaterialCatalogId,
                g.Key.MaterialType,
                g.Key.UnitOfMeasure,
                g.Where(r => r.StockType == StockType.FullPanel).Sum(r => r.Quantity),
                g.Where(r => r.StockType == StockType.Offcut).Sum(r => r.Quantity),
                g.Sum(r => r.Quantity),
                g.Key.UnitCost,
                g.Key.ReorderPoint))
            .OrderBy(a => a.MaterialType).ThenBy(a => a.MaterialCatalogId)
            .ToList();

    public async Task<(IReadOnlyList<StockCatalogAggregate> Items, int Total)> GetStockPageAsync(
        Guid tenantId, string? materialType, string? q, int page, int pageSize, CancellationToken ct = default)
    {
        var rows = await FetchScopedStockRowsAsync(tenantId, materialType, q, ct).ConfigureAwait(false);
        var aggregates = BuildAggregates(rows);

        var total = aggregates.Count;
        var items = aggregates.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return (items, total);
    }

    public async Task<IReadOnlyList<StockCatalogAggregate>> GetAllStockAggregatesAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        var rows = await FetchScopedStockRowsAsync(tenantId, materialType: null, q: null, ct).ConfigureAwait(false);
        return BuildAggregates(rows);
    }

    public async Task<(IReadOnlyList<StockMovement> Items, int Total)> GetMovementsPageAsync(
        Guid tenantId, string? materialType, MovementType? type, DateTime? from, DateTime? to,
        int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.StockMovements.AsNoTracking().Where(m => m.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(materialType))
        {
            var norm = Normalize(materialType);
            query = query.Where(m => _db.MaterialCatalogs
                .Any(c => c.Id == m.MaterialCatalogId && c.MaterialType.Replace(" ", "") == norm));
        }

        if (type.HasValue)
            query = query.Where(m => m.MovementType == type.Value);

        if (from.HasValue)
            query = query.Where(m => m.OccurredAt >= from.Value);

        if (to.HasValue)
            query = query.Where(m => m.OccurredAt <= to.Value);

        var total = await query.CountAsync(ct).ConfigureAwait(false);

        // Deterministic sort required by contract: occurredAt desc, id desc.
        var items = await query
            .OrderByDescending(m => m.OccurredAt)
            .ThenByDescending(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return (items, total);
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
        => await _db.SaveChangesAsync(ct).ConfigureAwait(false);
}
