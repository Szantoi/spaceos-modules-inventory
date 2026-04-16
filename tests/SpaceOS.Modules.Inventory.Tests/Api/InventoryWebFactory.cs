using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;

namespace SpaceOS.Modules.Inventory.Tests.Api;

/// <summary>
/// WebApplicationFactory for Inventory integration tests.
/// Replaces PostgreSQL + Npgsql with in-memory EF Core.
/// TenantSessionInterceptor is internal — not referenced directly;
/// the in-memory DbContext is registered fresh without it.
/// </summary>
public sealed class InventoryWebFactory : WebApplicationFactory<Program>
{
    // Each factory instance gets its own isolated DB so parallel tests don't collide.
    private readonly string _dbName = $"InventoryTest-{Guid.NewGuid()}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureServices(services =>
        {
            // ── Remove real DbContext (Npgsql + TenantSessionInterceptor) ──────
            var dbOpts = services
                .Where(d => d.ServiceType == typeof(DbContextOptions<InventoryDbContext>))
                .ToList();
            foreach (var d in dbOpts) services.Remove(d);

            // ── Add in-memory DbContext (no TenantSessionInterceptor needed) ──
            services.AddDbContext<InventoryDbContext>(opts =>
                opts.UseInMemoryDatabase(_dbName));
        });
    }
}
