using Ardalis.Result;
using MediatR;
using SpaceOS.Modules.Inventory.Domain.Enums;

namespace SpaceOS.Modules.Inventory.Application.Queries.GetMovementList;

/// <summary>
/// Paginated, filterable movement log over the append-only StockMovement table.
/// (WORLDS-INV-READ-API)
/// </summary>
public sealed record GetMovementListQuery(
    Guid TenantId,
    string? MaterialType,
    MovementType? Type,
    DateTime? From,
    DateTime? To,
    int Page,
    int PageSize) : IRequest<Result<MovementListResponse>>;

public sealed record MovementListResponse(
    IReadOnlyList<MovementListItem> Items,
    int Total,
    int Page,
    int PageSize);

/// <summary>
/// <c>MovementType</c> is wired as the enum's string tag name (e.g. "Inbound"), matching the
/// majority enum-wire convention already used elsewhere in this module
/// (see docs/knowledge/architecture/WORLDS_API_CONTRACTS_2026-07-18.md §3.4 — OffcutStatus /
/// OffcutReservationStatus are also string-tag-name on the wire; ReservationStatus is the one
/// numeric outlier).
/// </summary>
public sealed record MovementListItem(
    Guid Id,
    string MaterialType,
    string MovementType,
    decimal Quantity,
    DateTime OccurredAt,
    string Reference);
