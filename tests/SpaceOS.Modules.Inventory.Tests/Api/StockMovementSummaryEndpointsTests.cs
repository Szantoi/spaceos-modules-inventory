using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SpaceOS.Modules.Inventory.Api.Endpoints;
using SpaceOS.Modules.Inventory.Api.Extensions;
using SpaceOS.Modules.Inventory.Application.Queries.GetInventorySummary;
using SpaceOS.Modules.Inventory.Application.Queries.GetMovementList;
using SpaceOS.Modules.Inventory.Application.Queries.GetStockList;
using SpaceOS.Modules.Inventory.Domain.Aggregates;
using SpaceOS.Modules.Inventory.Domain.Enums;
using SpaceOS.Modules.Inventory.Domain.Interfaces;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;
using SpaceOS.Modules.Inventory.Infrastructure.Repositories;
using Xunit;

namespace SpaceOS.Modules.Inventory.Tests.Api;

/// <summary>
/// Real end-to-end tests for the WORLDS-INV-READ-API endpoints: real MediatR handlers, real
/// EF Core repository (InMemory provider), real HTTP routing/auth — only the JWT validation
/// itself is swapped for <see cref="TenantHeaderAuthHandler"/> so a single test process can
/// authenticate as two distinct, caller-controlled tenants against the SAME database.
/// This is the mandatory tenant-A/tenant-B isolation proof for all three endpoints (task
/// acceptance criterion #6).
/// </summary>
public sealed class StockMovementSummaryEndpointsTests : IAsyncLifetime
{
    private static readonly Guid TenantA = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid CatalogMdf = new("10000000-0000-0000-0000-0000000000a1");
    private static readonly Guid CatalogHdf = new("10000000-0000-0000-0000-0000000000a2");

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var dbName = $"StockMovementSummaryTests-{Guid.NewGuid()}";

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        builder.Services.AddInventoryApplication();
        builder.Services.AddDbContext<InventoryDbContext>(o => o.UseInMemoryDatabase(dbName));
        builder.Services.AddScoped<IInventoryRepository, InventoryRepository>();

        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TenantHeaderAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization(opts =>
            opts.AddPolicy("ManufacturerOnly", p => p.RequireAuthenticatedUser()));
        builder.Services.AddRouting();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapInventoryEndpoints();
        await _app.StartAsync();

        await SeedAsync();

        var testServer = _app.Services.GetRequiredService<IServer>() as TestServer;
        _client = testServer!.CreateClient();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private async Task SeedAsync()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

        var mdf = MaterialCatalog.Create("MDF 18mm", 2800, 2070, 18, 8500m, "MDF-18", "MDF lap 18mm");
        typeof(MaterialCatalog).GetProperty(nameof(MaterialCatalog.Id))!.SetValue(mdf, CatalogMdf);
        var hdf = MaterialCatalog.Create("HDF 3mm", 2800, 2070, 3, 3200m, "HDF-3", "HDF lap 3mm");
        typeof(MaterialCatalog).GetProperty(nameof(MaterialCatalog.Id))!.SetValue(hdf, CatalogHdf);
        db.MaterialCatalogs.AddRange(mdf, hdf);

        // Tenant A: MDF (5 full-panel + 3 full-panel + 2 offcut = 10 total, well above ReorderPoint 5)
        //           HDF (2 total, at/under ReorderPoint 5 -> low stock)
        db.PanelStocks.AddRange(
            PanelStock.Create(TenantA, CatalogMdf, 2800, 2070, StockType.FullPanel, 5, "A-1"),
            PanelStock.Create(TenantA, CatalogMdf, 2800, 2070, StockType.FullPanel, 3, "A-2"),
            PanelStock.Create(TenantA, CatalogMdf, 2800, 2070, StockType.Offcut, 2, "A-3"),
            PanelStock.Create(TenantA, CatalogHdf, 2800, 2070, StockType.FullPanel, 2, "A-4"));

        // Tenant B: MDF only, 100 units — must never leak into tenant A's numbers.
        db.PanelStocks.Add(PanelStock.Create(TenantB, CatalogMdf, 2800, 2070, StockType.FullPanel, 100, "B-1"));

        var now = new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);
        db.StockMovements.AddRange(
            StockMovement.Record(TenantA, MovementType.Inbound, CatalogMdf, 8m, now.AddDays(-2), "PO-A-1"),
            StockMovement.Record(TenantA, MovementType.Consumption, CatalogMdf, 3m, now.AddDays(-1), "JOB-A-1"),
            StockMovement.Record(TenantA, MovementType.Inbound, CatalogHdf, 2m, now, "PO-A-2"),
            StockMovement.Record(TenantB, MovementType.Inbound, CatalogMdf, 100m, now, "PO-B-1"));

        await db.SaveChangesAsync();
    }

    private HttpRequestMessage Request(HttpMethod method, string url, Guid tenant)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Add(TenantHeaderAuthHandler.TenantHeader, tenant.ToString());
        req.Headers.Add("Authorization", "Test");
        return req;
    }

    // ── GET /stock — tenant isolation ───────────────────────────────────────────

    [Fact]
    public async Task Stock_TenantA_SeesOnlyOwnCatalogsAndCorrectTotals()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/stock?pageSize=50", TenantA));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<StockListResponse>();

        body!.Total.Should().Be(2);
        body.Items.Should().Contain(i => i.MaterialCatalogId == CatalogMdf
            && i.TotalQuantity == 10 && i.FullPanelQuantity == 8 && i.OffcutQuantity == 2);
        body.Items.Should().Contain(i => i.MaterialCatalogId == CatalogHdf && i.TotalQuantity == 2);
        body.Items.Should().NotContain(i => i.TotalQuantity == 100, "tenant B's stock must not leak into tenant A's list");
    }

    [Fact]
    public async Task Stock_TenantB_SeesOnlyOwnStock_NotTenantAs()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/stock?pageSize=50", TenantB));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<StockListResponse>();

        body!.Total.Should().Be(1);
        body.Items.Should().ContainSingle(i => i.MaterialCatalogId == CatalogMdf && i.TotalQuantity == 100);
        body.Items.Should().NotContain(i => i.MaterialCatalogId == CatalogHdf, "tenant B never touched HDF stock");
    }

    [Fact]
    public async Task Stock_MaterialTypeFilter_NormalizesSpaces()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/stock?materialType=MDF18mm", TenantA));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<StockListResponse>();

        body!.Total.Should().Be(1);
        body.Items.Single().MaterialCatalogId.Should().Be(CatalogMdf);
    }

    [Fact]
    public async Task Stock_FreeTextQuery_MatchesDescription()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/stock?q=hdf", TenantA));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<StockListResponse>();

        body!.Total.Should().Be(1);
        body.Items.Single().MaterialCatalogId.Should().Be(CatalogHdf);
    }

    [Fact]
    public async Task Stock_UnitPriceAndReorderMin_ComeFromMaterialCatalog()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/stock?materialType=MDF18mm", TenantA));
        var body = await resp.Content.ReadFromJsonAsync<StockListResponse>();

        var item = body!.Items.Single();
        item.UnitPrice.Should().Be(8500m); // MaterialCatalog.UnitCost seed value — real source, not fabricated.
        item.ReorderMin.Should().Be(5);    // MaterialCatalog.ReorderPoint default.
    }

    [Fact]
    public async Task Stock_MissingTenantAuth_Returns401()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/inventory/stock");
        req.Headers.Add("Authorization", "Test"); // no X-Test-Tenant header -> auth handler fails
        var resp = await _client.SendAsync(req);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── GET /movements — tenant isolation + deterministic sort ─────────────────

    [Fact]
    public async Task Movements_TenantA_SeesOnlyOwnMovements_SortedByOccurredAtDesc()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/movements", TenantA));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<MovementListResponse>();

        body!.Total.Should().Be(3);
        body.Items.Should().OnlyContain(i => i.Reference.EndsWith("-A-1") || i.Reference.EndsWith("-A-2"));
        body.Items.Select(i => i.OccurredAt).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task Movements_TenantB_SeesOnlyOwnMovement()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/movements", TenantB));
        var body = await resp.Content.ReadFromJsonAsync<MovementListResponse>();

        body!.Total.Should().Be(1);
        body.Items.Single().Reference.Should().Be("PO-B-1");
    }

    [Fact]
    public async Task Movements_FilterByType_Consumption()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/movements?type=Consumption", TenantA));
        var body = await resp.Content.ReadFromJsonAsync<MovementListResponse>();

        body!.Total.Should().Be(1);
        body.Items.Single().MovementType.Should().Be("Consumption");
    }

    [Fact]
    public async Task Movements_FilterByDateRange()
    {
        // `to` is <= (inclusive) filter — pick a cutoff strictly between PO-A-1 (day -2) and
        // JOB-A-1 (day -1) so only PO-A-1 qualifies.
        var to = new DateTime(2026, 7, 19, 0, 0, 0, DateTimeKind.Utc).ToString("O");
        var resp = await _client.SendAsync(
            Request(HttpMethod.Get, $"/api/inventory/movements?to={Uri.EscapeDataString(to)}", TenantA));
        var body = await resp.Content.ReadFromJsonAsync<MovementListResponse>();

        body!.Total.Should().Be(1);
        body.Items.Single().Reference.Should().Be("PO-A-1");
    }

    [Fact]
    public async Task Movements_DeterministicTieBreak_ByIdDescWhenOccurredAtEquals()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var repo = new InventoryRepository(db);

        var tenant = Guid.NewGuid();
        var sameInstant = new DateTime(2026, 7, 21, 0, 0, 0, DateTimeKind.Utc);
        var m1 = StockMovement.Record(tenant, MovementType.Inbound, CatalogMdf, 1m, sameInstant, "TIE-1");
        var m2 = StockMovement.Record(tenant, MovementType.Inbound, CatalogMdf, 1m, sameInstant, "TIE-2");
        await repo.AddStockMovementAsync(m1);
        await repo.AddStockMovementAsync(m2);
        await repo.SaveChangesAsync();

        var (items, total) = await repo.GetMovementsPageAsync(tenant, null, null, null, null, 1, 20);

        total.Should().Be(2);
        var expectedFirst = m1.Id.CompareTo(m2.Id) >= 0 ? m1.Id : m2.Id;
        items[0].Id.Should().Be(expectedFirst, "tie-break must be id desc when occurredAt is equal");
    }

    // ── GET /summary — tenant isolation ─────────────────────────────────────────

    [Fact]
    public async Task Summary_TenantA_ReflectsOnlyOwnStock()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/summary", TenantA));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadFromJsonAsync<InventorySummaryResponse>();

        body!.ActiveMaterialTypeCount.Should().Be(2);
        body.TotalQuantityByUnit.Should().ContainSingle(x => x.UnitOfMeasure == "pcs" && x.Quantity == 12);
        body.LowStockCount.Should().Be(1); // HDF: 2 <= ReorderPoint 5
        body.TotalStockValue.Should().Be(10 * 8500m + 2 * 3200m);
    }

    [Fact]
    public async Task Summary_TenantB_ReflectsOnlyOwnStock_NoCrossTenantLeak()
    {
        var resp = await _client.SendAsync(Request(HttpMethod.Get, "/api/inventory/summary", TenantB));
        var body = await resp.Content.ReadFromJsonAsync<InventorySummaryResponse>();

        body!.ActiveMaterialTypeCount.Should().Be(1);
        body.TotalQuantityByUnit.Should().ContainSingle(x => x.UnitOfMeasure == "pcs" && x.Quantity == 100);
        body.LowStockCount.Should().Be(0);
        body.TotalStockValue.Should().Be(100 * 8500m);
    }
}
