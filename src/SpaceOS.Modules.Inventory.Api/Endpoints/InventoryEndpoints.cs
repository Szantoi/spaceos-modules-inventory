using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SpaceOS.Modules.Contracts.Inventory.DTOs;
using SpaceOS.Modules.Inventory.Application.Commands.RecordConsumption;
using SpaceOS.Modules.Inventory.Application.Commands.RecordInbound;
using SpaceOS.Modules.Inventory.Application.Commands.RecordOffcut;
using SpaceOS.Modules.Inventory.Application.Handlers;
using SpaceOS.Modules.Inventory.Application.Queries.GetConsumptionTrend;
using SpaceOS.Modules.Inventory.Application.Queries.GetInventorySummary;
using SpaceOS.Modules.Inventory.Application.Queries.GetMovementList;
using SpaceOS.Modules.Inventory.Application.Queries.GetStockList;
using SpaceOS.Modules.Inventory.Domain.Enums;

namespace SpaceOS.Modules.Inventory.Api.Endpoints;

public static class InventoryEndpoints
{
    // Pagination policy (WORLDS-INV-READ-API): pageSize outside [1, MaxPageSize] -> 400
    // (not silently clamped). Mirrors the existing OffcutEndpoints.GetOffcutList convention
    // so the whole module has one pagination contract.
    private const int MaxPageSize = 100;
    private const int DefaultPageSize = 20;

    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/inventory")
            .RequireAuthorization("ManufacturerOnly");

        // WORLDS-INV-READ-API: single paginated/filterable read model replacing the warehouse
        // portal's 7 hardcoded per-materialType calls. This REPLACES the old GET /stock
        // contract (single materialType -> single StockLevelResponse); that old query/handler
        // (GetStockQuery/GetStockQueryHandler/StockLevelResponse) is kept as-is because it is
        // still used in-process by InventoryProviderAdapter.IInventoryProvider — it is just no
        // longer reachable over this HTTP route.
        group.MapGet("/stock", GetStockList);
        group.MapGet("/movements", GetMovements);
        group.MapGet("/summary", GetSummary);

        // NOTE (WORLDS-INV-OFFCUT-ROUTEFIX): the GET /offcuts mapping that used to live here
        // was removed — it duplicated OffcutEndpoints.GetOffcutList on the exact same route
        // (GET /api/inventory/offcuts) and caused a live AmbiguousMatchException. The paginated
        // OffcutEndpoints.GetOffcutList is now the sole owner of that route; it also serves the
        // old flat-array shape for the `materialType` query param for backward compatibility
        // (see OffcutEndpoints.cs). GetOffcutsQuery/GetOffcutsQueryHandler are kept — they are
        // still used in-process by InventoryProviderAdapter.IInventoryProvider.
        group.MapPost("/movements/consumption", RecordConsumption);
        group.MapPost("/movements/inbound", RecordInbound);
        group.MapPost("/movements/offcut", RecordOffcut);
        group.MapGet("/trend", GetConsumptionTrend);

        // Reservations
        group.MapPost("/reservations", ReserveStock);
        group.MapDelete("/reservations/{correlationId:guid}", ReleaseReservation);
        group.MapGet("/reservations", GetReservations);

        return app;
    }

    private static async Task<IResult> GetStockList(
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken ct,
        string? materialType = null,
        string? q = null,
        int page = 1,
        int pageSize = DefaultPageSize)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        if (page < 1)
            return Results.BadRequest("page must be >= 1.");
        if (pageSize is < 1 or > MaxPageSize)
            return Results.BadRequest($"pageSize must be between 1 and {MaxPageSize}.");

        var query = new GetStockListQuery(tenantId, materialType, q, page, pageSize);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result.Value);
    }

    private static async Task<IResult> GetMovements(
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken ct,
        string? materialType = null,
        string? type = null,
        string? from = null,
        string? to = null,
        int page = 1,
        int pageSize = DefaultPageSize)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        if (page < 1)
            return Results.BadRequest("page must be >= 1.");
        if (pageSize is < 1 or > MaxPageSize)
            return Results.BadRequest($"pageSize must be between 1 and {MaxPageSize}.");

        MovementType? movementType = null;
        if (!string.IsNullOrWhiteSpace(type))
        {
            if (!Enum.TryParse<MovementType>(type, ignoreCase: true, out var parsedType))
                return Results.BadRequest(
                    $"Unknown movement type: '{type}'. Valid values: {string.Join(", ", Enum.GetNames<MovementType>())}.");
            movementType = parsedType;
        }

        if (!TryParseDate(from, "from", out var fromDate, out var fromError))
            return Results.BadRequest(fromError);
        if (!TryParseDate(to, "to", out var toDate, out var toError))
            return Results.BadRequest(toError);

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
            return Results.BadRequest("'from' must be earlier than or equal to 'to'.");

        var query = new GetMovementListQuery(tenantId, materialType, movementType, fromDate, toDate, page, pageSize);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result.Value);
    }

    private static async Task<IResult> GetSummary(
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken ct)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var result = await mediator.Send(new GetInventorySummaryQuery(tenantId), ct).ConfigureAwait(false);
        return Results.Ok(result.Value);
    }

    private static bool TryParseDate(string? raw, string paramName, out DateTime? parsed, out string? error)
    {
        parsed = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        if (!DateTime.TryParse(
                raw,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out var value))
        {
            error = $"Invalid '{paramName}' date: '{raw}'.";
            return false;
        }

        parsed = value;
        return true;
    }

    private static async Task<IResult> RecordConsumption(
        RecordConsumptionRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var command = new RecordConsumptionCommand(tenantId, request.MaterialType, request.Thickness, request.Area, request.PanelCount, request.Reason, request.OccurredAt);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok() : Results.BadRequest(result.Errors);
    }

    private static async Task<IResult> RecordInbound(
        RecordInboundRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var command = new RecordInboundCommand(tenantId, request.MaterialType, request.Thickness, request.Area, request.PanelCount, request.Reference, request.OccurredAt);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        if (result.IsSuccess) return Results.Created();
        if (result.Status == Ardalis.Result.ResultStatus.NotFound) return Results.NotFound(result.Errors);
        return Results.BadRequest(result.Errors);
    }

    private static async Task<IResult> RecordOffcut(
        RecordOffcutRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var command = new RecordOffcutCommand(tenantId, request.MaterialType, request.WidthMm, request.HeightMm, request.OriginCuttingSheetId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok() : Results.BadRequest(result.Errors);
    }

    private static async Task<IResult> GetConsumptionTrend(
        string? materialType,
        DateTime? from,
        DateTime? to,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetConsumptionTrendQuery(
            materialType ?? "MDF 18mm",
            from ?? DateTime.UtcNow.AddMonths(-1),
            to ?? DateTime.UtcNow);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : Results.BadRequest(result.Errors);
    }

    private static async Task<IResult> ReserveStock(
        ReserveStockRequest request,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var command = new ReserveStockCommand(
            tenantId,
            request.CorrelationId,
            request.ConsumerModule,
            request.ConsumerContextJson,
            request.CreatedByUserId,
            request.Items.Select(i => (i.StockItemId, i.MaterialCode, i.Quantity)).ToList(),
            request.Ttl);

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        if (!result.IsSuccess) return Results.BadRequest(result.Errors);
        return Results.Created($"/api/inventory/reservations/{result.Value.Id}", result.Value);
    }

    private static async Task<IResult> ReleaseReservation(
        Guid correlationId,
        string? reason,
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var result = await mediator
            .Send(new ReleaseReservationCommand(tenantId, correlationId, reason), ct)
            .ConfigureAwait(false);

        return result.IsSuccess ? Results.Ok() : Results.NotFound(result.Errors);
    }

    private static async Task<IResult> GetReservations(
        IMediator mediator,
        HttpContext httpContext,
        CancellationToken ct,
        string? consumerModule = null,
        Guid? correlationId = null,
        DateTimeOffset? createdAfter = null,
        DateTimeOffset? createdBefore = null,
        int skip = 0,
        int take = 100)
    {
        var tenantId = GetTenantId(httpContext);
        if (tenantId == Guid.Empty) return Results.Unauthorized();

        var filter = new ReservationFilter(consumerModule, null, correlationId,
            createdAfter, createdBefore, skip, Math.Clamp(take, 1, 500));

        var result = await mediator
            .Send(new GetReservationsQuery(tenantId, filter), ct)
            .ConfigureAwait(false);

        return Results.Ok(result.Value ?? new List<ReservationDto>());
    }

    private static Guid GetTenantId(HttpContext ctx)
    {
        var claim = ctx.User?.FindFirst("tid")?.Value;
        return Guid.TryParse(claim, out var id) ? id : Guid.Empty;
    }
}

public sealed record RecordConsumptionRequest(string MaterialType, decimal Thickness, decimal Area, int PanelCount, string Reason, DateTime OccurredAt);
public sealed record RecordInboundRequest(string MaterialType, decimal Thickness, decimal Area, int PanelCount, string Reference, DateTime OccurredAt);
public sealed record RecordOffcutRequest(string MaterialType, decimal WidthMm, decimal HeightMm, Guid? OriginCuttingSheetId);

public sealed record ReserveStockRequest(
    Guid CorrelationId,
    string ConsumerModule,
    string? ConsumerContextJson,
    Guid? CreatedByUserId,
    IReadOnlyList<ReserveStockItemRequest> Items,
    TimeSpan Ttl);

public sealed record ReserveStockItemRequest(Guid StockItemId, string MaterialCode, decimal Quantity);
