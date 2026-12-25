using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Outbound.Picking.DTOs;
using Warehouse3PL.Application.Features.WarehouseMaster;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Outbound.Picking.Commands;

public record GeneratePickWaveCommand(PickWaveGenerationRequest Request) : IRequest<PickWaveDto>;

public class GeneratePickWaveCommandHandler : IRequestHandler<GeneratePickWaveCommand, PickWaveDto>
{
    private readonly IPickWaveGenerator _waveGenerator;
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly OutboundOperationalAuthorization _outboundAuth;
    private readonly PolicyMasterAuthorization? _policyAuth;

    public GeneratePickWaveCommandHandler(
        IPickWaveGenerator waveGenerator,
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        OutboundOperationalAuthorization outboundAuth,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _waveGenerator = waveGenerator;
        _context = context;
        _currentUser = currentUser;
        _outboundAuth = outboundAuth;
        _policyAuth = policyAuth;
    }

    public async Task<PickWaveDto> Handle(
        GeneratePickWaveCommand command,
        CancellationToken cancellationToken)
    {
        var request = command.Request;
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));

        _outboundAuth.ValidateStaffMutationFacilityAccess(request.FacilityId, nameof(GeneratePickWaveCommand));
        await AuthorizeWaveOperationAsync(_context, _currentUser, request.ClientId, request.FacilityId, cancellationToken);

        request.ActorUserId = _currentUser.UserId;

        // MDM25-W01 / R01: Serialize wave planning & persistence under client/facility operational lock
        // and revalidate DB-authoritative authorization + active client/facility access inside the lock.
        var (wave, estimatedTravelMeters) = await _context.ExecuteWithOperationalCommitmentLockAsync(
            request.ClientId,
            [request.FacilityId],
            async () =>
            {
                await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                    "WAVE_GEN",
                    request.FacilityId,
                    request.ClientId.ToString("N"),
                    cancellationToken);

                await AuthorizeWaveOperationAsync(_context, _currentUser, request.ClientId, request.FacilityId, cancellationToken);
                await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, request.FacilityId, cancellationToken);

                var result = await _waveGenerator.GenerateWaveAsync(request, cancellationToken);
                var generatedWave = result.Wave;

                _context.PickWaves.Add(generatedWave);

                foreach (var wo in generatedWave.WaveOrders)
                {
                    _context.PickWaveOrders.Add(wo);
                }

                foreach (var task in result.Tasks)
                {
                    _context.PickTasks.Add(task);
                }

                await _context.SaveChangesAsync(cancellationToken);
                return (generatedWave, result.Route.EstimatedTravelMeters);
            },
            cancellationToken);

        // Map to DTO
        return new PickWaveDto
        {
            Id = wave.Id,
            ClientId = wave.ClientId,
            FacilityId = wave.FacilityId,
            WaveNumber = wave.WaveNumber,
            WaveType = wave.WaveType,
            Status = wave.Status,
            Priority = wave.Priority,
            ZoneId = wave.ZoneId,
            TempClass = wave.TempClass,
            AssignedToUserId = wave.AssignedToUserId,
            ReleasedByUserId = wave.ReleasedByUserId,
            ReleasedAtUtc = wave.ReleasedAtUtc,
            StartedAtUtc = wave.StartedAtUtc,
            CompletedAtUtc = wave.CompletedAtUtc,
            CreatedAt = wave.CreatedAt,
            OrdersCount = wave.WaveOrders.Count,
            TasksCount = wave.Tasks.Count,
            TotalQuantityToPick = wave.Tasks.Sum(t => t.QuantityToPick),
            TotalQuantityPicked = wave.Tasks.Sum(t => t.QuantityPicked),
            EstimatedTravelMeters = estimatedTravelMeters,
            WaveOrders = wave.WaveOrders.Select(wo => new PickWaveOrderDto
            {
                Id = wo.Id,
                OutboundOrderId = wo.OutboundOrderId,
                OrderNumber = wo.OutboundOrder?.OrderNumber ?? string.Empty,
                CustomerName = wo.OutboundOrder?.CustomerName ?? string.Empty,
                Priority = wo.OutboundOrder?.Priority ?? 1,
                SequenceNumber = wo.SequenceNumber,
                OrderStatus = wo.OutboundOrder?.Status ?? Domain.Enums.OutboundOrderStatus.Released
            }).ToList(),
            Tasks = wave.Tasks.Select(t => new PickTaskDto
            {
                Id = t.Id,
                PickWaveId = t.PickWaveId,
                OutboundOrderId = t.OutboundOrderId,
                OrderNumber = t.OutboundOrder?.OrderNumber ?? string.Empty,
                OutboundOrderLineId = t.OutboundOrderLineId,
                InventoryAllocationId = t.InventoryAllocationId,
                StockOnHandId = t.StockOnHandId,
                ItemId = t.ItemId,
                Sku = t.Item?.Sku ?? string.Empty,
                ItemDescription = t.Item?.Description ?? string.Empty,
                SourceLocationId = t.SourceLocationId,
                SourceLocationCode = t.SourceLocation?.LocationCode ?? string.Empty,
                DestinationLocationId = t.DestinationLocationId,
                DestinationLocationCode = t.DestinationLocation?.LocationCode,
                LotId = t.LotId,
                ExpectedLpnCode = t.ExpectedLpnCode,
                QuantityToPick = t.QuantityToPick,
                QuantityPicked = t.QuantityPicked,
                ShortPickQuantity = t.ShortPickQuantity,
                PickSequence = t.PickSequence,
                Status = t.Status,
                ShortPickReason = t.ShortPickReason
            }).ToList()
        };
    }

    internal static async Task AuthorizeWaveOperationAsync(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        Guid clientId,
        Guid facilityId,
        CancellationToken cancellationToken)
    {
        var partnerAuth = new PartnerMasterAuthorization(context, currentUser);
        var caller = await partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);

        if (caller.UserType != Domain.Enums.UserType.Staff)
        {
            throw new ForbiddenException("Wave management is restricted to authorized warehouse staff.");
        }

        if (currentUser.RequestedFacilityId.HasValue && currentUser.RequestedFacilityId.Value != facilityId)
        {
            throw new ForbiddenException($"Requested facility header '{currentUser.RequestedFacilityId.Value}' conflicts with wave facility '{facilityId}'.");
        }

        if (currentUser.RequestedTenantId.HasValue && currentUser.RequestedTenantId.Value != clientId)
        {
            throw new ForbiddenException($"Requested tenant header '{currentUser.RequestedTenantId.Value}' conflicts with wave client '{clientId}'.");
        }

        if (!caller.IsSuperAdmin &&
            (!caller.Permissions.Contains(Permissions.Outbound.WavesManage) || !currentUser.HasPermission(Permissions.Outbound.WavesManage)))
        {
            throw new ForbiddenException($"Permission '{Permissions.Outbound.WavesManage}' is required.");
        }

        if (!caller.IsSuperAdmin)
        {
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Staff user has no assigned facility in database.");
            }

            if (caller.AssignedFacilityId.Value != facilityId ||
                (currentUser.FacilityId.HasValue && currentUser.FacilityId.Value != facilityId))
            {
                throw new ForbiddenException($"Staff member is not authorized for facility '{facilityId}'.");
            }
        }

        var hasActiveAccess = await context.ClientFacilityAccesses
            .AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId &&
                           a.FacilityId == facilityId &&
                           a.Status == Domain.Enums.FacilityAccessStatus.Active &&
                           !a.Client.IsDeleted &&
                           a.Client.Status == Domain.Enums.ClientStatus.Active,
                cancellationToken);

        if (!hasActiveAccess)
        {
            throw new ForbiddenException($"Client '{clientId}' does not have active facility access in facility '{facilityId}'.");
        }
    }
}

