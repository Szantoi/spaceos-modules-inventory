using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SpaceOS.Modules.Inventory.Contracts.Providers;
using SpaceOS.Modules.Inventory.Domain.Interfaces;
using SpaceOS.Modules.Inventory.Infrastructure.Adapters;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;
using SpaceOS.Modules.Inventory.Infrastructure.Repositories;

namespace SpaceOS.Modules.Inventory.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInventoryInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        services.AddDbContext<InventoryDbContext>(options =>
            options.UseNpgsql(connectionString, npg =>
                npg.MigrationsHistoryTable("__EFMigrationsHistory", "spaceos_inventory")));

        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddHttpContextAccessor();
        services.AddScoped<IHttpContextTenantAccessor, HttpContextTenantAccessor>();
        services.AddScoped<IInventoryProvider, InventoryProviderAdapter>();

        return services;
    }
}
