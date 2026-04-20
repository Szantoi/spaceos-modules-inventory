using Microsoft.EntityFrameworkCore;
using SpaceOS.Modules.Inventory.Api.Endpoints;
using SpaceOS.Modules.Inventory.Api.Extensions;
using SpaceOS.Modules.Inventory.Infrastructure.Extensions;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInventoryApplication();
builder.Services.AddAuthentication().AddJwtBearer(opts => { opts.MapInboundClaims = false; });
builder.Services.AddAuthorization(opts =>
    opts.AddPolicy("ManufacturerOnly", p => p.RequireAuthenticatedUser()));

var connectionString = builder.Configuration.GetConnectionString("Inventory")
    ?? "Host=localhost;Database=spaceos;Username=spaceos_app;Password=changeme";

var workerConnStr = builder.Configuration["INVENTORY_WORKER_CONNECTION_STRING"]
    ?? throw new InvalidOperationException("INVENTORY_WORKER_CONNECTION_STRING not set");

builder.Services.AddDbContext<InventoryWorkerDbContext>(opts =>
    opts.UseNpgsql(workerConnStr));

builder.Services.AddInventoryInfrastructure(connectionString);

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapInventoryEndpoints();
app.MapOffcutEndpoints();
app.MapInternalInventoryEndpoints();
app.MapInventoryIntegrationEndpoints();
app.MapHealthChecks("/health");
app.Run();

public partial class Program { }
