using System.Net;
using System.Net.Http.Json;
using Ardalis.Result;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpaceOS.Modules.Inventory.Api.Endpoints;
using SpaceOS.Modules.Inventory.Application.Commands.RecordConsumption;
using SpaceOS.Modules.Inventory.Application.Commands.RecordInbound;
using SpaceOS.Modules.Inventory.Application.Commands.RecordOffcut;
using SpaceOS.Modules.Inventory.Application.Queries.GetConsumptionTrend;
using SpaceOS.Modules.Inventory.Application.Queries.GetInventorySummary;
using SpaceOS.Modules.Inventory.Application.Queries.GetMovementList;
using SpaceOS.Modules.Inventory.Application.Queries.GetStockList;
using Xunit;

namespace SpaceOS.Modules.Inventory.Tests.Api;

public class InventoryEndpointsTests
{
    private HttpClient CreateAuthenticatedClient(Mock<IMediator> mediatorMock)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(mediatorMock.Object);
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization(opts =>
            opts.AddPolicy("ManufacturerOnly", p => p.RequireAuthenticatedUser()));
        builder.Services.AddRouting();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapInventoryEndpoints();
        app.StartAsync().GetAwaiter().GetResult();

        var testServer = app.Services.GetRequiredService<IServer>() as TestServer;
        var client = testServer!.CreateClient();
        // Add auth header so TestAuthHandler picks it up
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Test");
        return client;
    }

    // ── GET /stock (WORLDS-INV-READ-API — paginated read model) ────────────────
    // NOTE: this REPLACES the old single-materialType GetStockQuery contract on this route.
    // GetStockQuery/StockLevelResponse still exist and are exercised elsewhere (they remain the
    // in-process IInventoryProvider contract used by InventoryProviderAdapter), just no longer
    // reachable over HTTP here — see GetStockQueryHandlerTests.cs for that coverage, and
    // StockMovementSummaryEndpointsTests.cs for the real tenant-scoped integration tests of the
    // new endpoints.

    [Fact]
    public async Task GetStockList_Returns200WithPagedResult()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<GetStockListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<StockListResponse>.Success(
                new StockListResponse(new List<StockListItem>(), 0, 1, 20)));

        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/stock?materialType=MDF+18mm");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetStockList_ZeroPage_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/stock?page=0");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mediatorMock.Verify(m => m.Send(It.IsAny<GetStockListQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetStockList_PageSizeTooLarge_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/stock?pageSize=101");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetStockList_PageSizeZero_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/stock?pageSize=0");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── GET /movements (WORLDS-INV-READ-API) ────────────────────────────────────

    [Fact]
    public async Task GetMovements_Returns200WithPagedResult()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<GetMovementListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<MovementListResponse>.Success(
                new MovementListResponse(new List<MovementListItem>(), 0, 1, 20)));

        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/movements");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetMovements_UnknownType_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/movements?type=NotARealType");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mediatorMock.Verify(m => m.Send(It.IsAny<GetMovementListQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetMovements_InvalidFromDate_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/movements?from=not-a-date");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetMovements_FromAfterTo_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync(
            "/api/inventory/movements?from=2026-07-20T00:00:00Z&to=2026-07-01T00:00:00Z");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetMovements_PageSizeTooLarge_Returns400()
    {
        var mediatorMock = new Mock<IMediator>();
        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/movements?pageSize=999");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── GET /summary (WORLDS-INV-READ-API) ──────────────────────────────────────

    [Fact]
    public async Task GetSummary_Returns200()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<GetInventorySummaryQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<InventorySummaryResponse>.Success(
                new InventorySummaryResponse(0, new List<QuantityByUnit>(), 0, 0m, DateTime.UtcNow)));

        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/summary");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // NOTE (WORLDS-INV-OFFCUT-ROUTEFIX): GET /api/inventory/offcuts is no longer mapped here —
    // it moved to OffcutEndpoints.GetOffcutList (sole route owner; see OffcutEndpointsTests.cs
    // and OffcutRouteRegistrationTests.cs for coverage, including the materialType legacy
    // compatibility branch that used to live in this file).

    [Fact]
    public async Task GetConsumptionTrend_Returns200()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<GetConsumptionTrendQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ConsumptionTrendResponse>.Success(
                new ConsumptionTrendResponse("MDF 18mm", new List<DailyConsumptionEntry>(), 0m)));

        var client = CreateAuthenticatedClient(mediatorMock);
        var response = await client.GetAsync("/api/inventory/trend?materialType=MDF+18mm");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RecordConsumption_WithoutAuth_Returns401()
    {
        var mediatorMock = new Mock<IMediator>();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(mediatorMock.Object);
        // Register auth but use a scheme that denies everyone
        builder.Services.AddAuthentication("NoAuth")
            .AddScheme<AuthenticationSchemeOptions, NoAuthHandler>("NoAuth", _ => { });
        builder.Services.AddAuthorization(opts =>
            opts.AddPolicy("ManufacturerOnly", p => p.RequireAuthenticatedUser()));
        builder.Services.AddRouting();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapInventoryEndpoints();
        await app.StartAsync();

        var testServer = app.Services.GetRequiredService<IServer>() as TestServer;
        var client = testServer!.CreateClient(); // No auth → 401

        var payload = new { MaterialType = "MDF 18mm", Thickness = 18m, Area = 5.5m, PanelCount = 1, Reason = "test", OccurredAt = DateTime.UtcNow };
        var response = await client.PostAsJsonAsync("/api/inventory/movements/consumption", payload);
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RecordConsumption_WithAuth_Returns200()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<RecordConsumptionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        var client = CreateAuthenticatedClient(mediatorMock);
        var payload = new { MaterialType = "MDF 18mm", Thickness = 18m, Area = 5.5m, PanelCount = 1, Reason = "Gyártás", OccurredAt = DateTime.UtcNow };
        var response = await client.PostAsJsonAsync("/api/inventory/movements/consumption", payload);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RecordInbound_WithAuth_Returns201()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<RecordInboundCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        var client = CreateAuthenticatedClient(mediatorMock);
        var payload = new { MaterialType = "MDF 18mm", Thickness = 18m, Area = 50m, PanelCount = 10, Reference = "PO-001", OccurredAt = DateTime.UtcNow };
        var response = await client.PostAsJsonAsync("/api/inventory/movements/inbound", payload);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task RecordInbound_UnknownMaterialType_Returns404()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<RecordInboundCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.NotFound("Material type 'UNKNOWN' not found."));

        var client = CreateAuthenticatedClient(mediatorMock);
        var payload = new { MaterialType = "UNKNOWN", Thickness = 18m, Area = 50m, PanelCount = 10, Reference = "PO-001", OccurredAt = DateTime.UtcNow };
        var response = await client.PostAsJsonAsync("/api/inventory/movements/inbound", payload);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RecordOffcut_WithAuth_Returns200()
    {
        var mediatorMock = new Mock<IMediator>();
        mediatorMock.Setup(m => m.Send(It.IsAny<RecordOffcutCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        var client = CreateAuthenticatedClient(mediatorMock);
        var payload = new { MaterialType = "MDF 18mm", WidthMm = 500m, HeightMm = 300m, OriginCuttingSheetId = (Guid?)null };
        var response = await client.PostAsJsonAsync("/api/inventory/movements/offcut", payload);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // NOTE: the old GetStock_ReturnsNotFound_WhenMaterialMissing test is gone — the new
    // GetStockList contract is list-shaped (unknown/no-match materialType filters return 200
    // with an empty page, not 404; there is no single-resource "not found" concept for a list).
}
