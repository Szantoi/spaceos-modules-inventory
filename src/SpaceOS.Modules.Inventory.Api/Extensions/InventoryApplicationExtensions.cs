using Microsoft.Extensions.DependencyInjection;
using SpaceOS.Modules.Inventory.Application.Commands.RecordConsumption;

namespace SpaceOS.Modules.Inventory.Api.Extensions;

public static class InventoryApplicationExtensions
{
    public static IServiceCollection AddInventoryApplication(this IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(
            typeof(RecordConsumptionCommandHandler).Assembly));
        return services;
    }
}
