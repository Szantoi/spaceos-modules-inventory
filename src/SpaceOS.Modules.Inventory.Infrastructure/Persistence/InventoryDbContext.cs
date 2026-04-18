using Microsoft.EntityFrameworkCore;
using SpaceOS.Modules.Inventory.Domain.Aggregates;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence.Configurations;

namespace SpaceOS.Modules.Inventory.Infrastructure.Persistence;

public class InventoryDbContext : DbContext
{
    public InventoryDbContext(DbContextOptions<InventoryDbContext> options) : base(options) { }

    public DbSet<MaterialCatalog> MaterialCatalogs => Set<MaterialCatalog>();
    public DbSet<PanelStock> PanelStocks => Set<PanelStock>();
    public DbSet<Offcut> Offcuts => Set<Offcut>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationItem> ReservationItems => Set<ReservationItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("spaceos_inventory");
        modelBuilder.ApplyConfiguration(new MaterialCatalogConfiguration());
        modelBuilder.ApplyConfiguration(new PanelStockConfiguration());
        modelBuilder.ApplyConfiguration(new OffcutConfiguration());
        modelBuilder.ApplyConfiguration(new StockMovementConfiguration());
        modelBuilder.ApplyConfiguration(new ReservationConfiguration());
        modelBuilder.ApplyConfiguration(new ReservationItemConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}
