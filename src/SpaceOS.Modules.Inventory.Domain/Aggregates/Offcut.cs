using SpaceOS.Modules.Inventory.Domain.Common;
using SpaceOS.Modules.Inventory.Domain.Enums;
using SpaceOS.Modules.Inventory.Domain.Events;

namespace SpaceOS.Modules.Inventory.Domain.Aggregates;

public class Offcut : AggregateRoot
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid MaterialCatalogId { get; private set; }
    public decimal WidthMm { get; private set; }
    public decimal HeightMm { get; private set; }
    public Guid? OriginCuttingSheetId { get; private set; }
    public OffcutStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private Offcut() { }

    public static Offcut Register(
        Guid tenantId,
        Guid materialCatalogId,
        decimal widthMm,
        decimal heightMm,
        Guid? originCuttingSheetId)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("TenantId required.", nameof(tenantId));
        if (materialCatalogId == Guid.Empty) throw new ArgumentException("MaterialCatalogId required.", nameof(materialCatalogId));
        if (widthMm <= 0) throw new ArgumentException("Width must be positive.", nameof(widthMm));
        if (heightMm <= 0) throw new ArgumentException("Height must be positive.", nameof(heightMm));

        var offcut = new Offcut
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            MaterialCatalogId = materialCatalogId,
            WidthMm = widthMm,
            HeightMm = heightMm,
            OriginCuttingSheetId = originCuttingSheetId,
            Status = OffcutStatus.Available,
            CreatedAt = DateTime.UtcNow
        };
        offcut.RaiseDomainEvent(new OffcutRegisteredEvent(offcut.Id, offcut.TenantId, offcut.MaterialCatalogId, offcut.WidthMm, offcut.HeightMm));
        return offcut;
    }

    public void MarkUsed()
    {
        if (Status != OffcutStatus.Available)
            throw new InvalidOperationException($"Cannot mark offcut as Used when status is {Status}.");
        Status = OffcutStatus.Used;
    }

    public void MarkWaste()
    {
        if (Status == OffcutStatus.Used)
            throw new InvalidOperationException("Cannot mark Used offcut as Waste.");
        Status = OffcutStatus.Waste;
    }
}
