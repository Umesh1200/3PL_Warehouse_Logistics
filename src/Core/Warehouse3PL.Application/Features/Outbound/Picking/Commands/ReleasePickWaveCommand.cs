using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Outbound.Picking.DTOs;
using Warehouse3PL.Application.Features.WarehouseMaster;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Outbound.Picking.Commands;

public record ReleasePickWaveCommand(Guid PickWaveId) : IRequest<PickWaveDto>;

public class ReleasePickWaveCommandHandler : IRequestHandler<ReleasePickWaveCommand, PickWaveDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly OutboundOperationalAuthorization _outboundAuth;
    private readonly PolicyMasterAuthorization? _policyAuth;

    public ReleasePickWaveCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        OutboundOperationalAuthorization outboundAuth,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _outboundAuth = outboundAuth;
        _policyAuth = policyAuth;
    }

    public async Task<PickWaveDto> Handle(
        ReleasePickWaveCommand command,
        CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(command.PickWaveId, nameof(command.PickWaveId));
        _outboundAuth.EnsureStaffOperationalIdentity(nameof(ReleasePickWaveCommand));

        var preRead = await _context.PickWaves
            .AsNoTracking()
            .Where(w => w.Id == command.PickWaveId && !w.IsDeleted)
            .Select(w => new { w.ClientId, w.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Domain.Entities.Outbound.PickWave), command.PickWaveId);

        _outboundAuth.ValidateStaffMutationFacilityAccess(preRead.FacilityId, nameof(ReleasePickWaveCommand));
        await GeneratePickWaveCommandHandler.AuthorizeWaveOperationAsync(_context, _currentUser, preRead.ClientId, preRead.FacilityId, cancellationToken);

        Domain.Entities.Outbound.PickWave wave = null!;

        await _context.ExecuteWithOperationalCommitmentLockAsync(
            preRead.ClientId,
            [preRead.FacilityId],
            async () =>
            {
                await using var releaseLock = await _context.AcquireScopedIdempotencyLockAsync(
                    "WAVE_RELEASE",
                    preRead.FacilityId,
                    command.PickWaveId.ToString("N"),
                    cancellationToken);

                await GeneratePickWaveCommandHandler.AuthorizeWaveOperationAsync(_context, _currentUser, preRead.ClientId, preRead.FacilityId, cancellationToken);
                await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, preRead.FacilityId, cancellationToken);

                // F04: Authoritatively load wave state INSIDE the lifecycle lock
                var lockedWave = await _context.PickWaves
                    .Include(w => w.WaveOrders)
                        .ThenInclude(wo => wo.OutboundOrder)
                    .Include(w => w.Tasks)
                        .ThenInclude(t => t.Item)
                    .Include(w => w.Tasks)
                        .ThenInclude(t => t.SourceLocation)
                    .FirstOrDefaultAsync(w => w.Id == command.PickWaveId && !w.IsDeleted, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Domain.Entities.Outbound.PickWave), command.PickWaveId);

                if (!_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
                {
                    throw new ForbiddenException("Wave release requires an authenticated actor identity.");
                }

                // Revalidate operational release eligibility
                if (lockedWave.Tasks.Count == 0)
                {
                    throw new InvalidDomainStateException($"Pick wave '{lockedWave.WaveNumber}' has no pick tasks and cannot be released.");
                }

                var invalidOrder = lockedWave.WaveOrders
                    .Select(wo => wo.OutboundOrder)
                    .FirstOrDefault(o => o == null || o.IsDeleted || o.Status is Domain.Enums.OutboundOrderStatus.Cancelled or Domain.Enums.OutboundOrderStatus.OnHold or Domain.Enums.OutboundOrderStatus.Completed);
                if (invalidOrder != null)
                {
                    throw new InvalidDomainStateException($"Pick wave '{lockedWave.WaveNumber}' contains order '{invalidOrder.OrderNumber}' in non-releasable status '{invalidOrder.Status}'.");
                }

                // F04 & C01: Enforce effective release-time WavePolicy (including task-level grouping) consistently with automatic release
                var nowUtc = DateTime.UtcNow;
                var effectivePolicy = await _context.WavePolicies
                    .AsNoTracking()
                    .Where(p => p.FacilityId == lockedWave.FacilityId &&
                                !p.IsDeleted &&
                                p.IsActive &&
                                p.EffectiveFromUtc <= nowUtc &&
                                (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                                (p.ClientId == lockedWave.ClientId || p.ClientId == null))
                    .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
                    .ThenBy(p => p.Priority)
                    .ThenBy(p => p.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                WavePolicyValidator.ValidateWaveForPolicy(lockedWave, effectivePolicy, nowUtc);

                lockedWave.Release(_currentUser.UserId.Value);
                lockedWave.Version++;
                await _context.SaveChangesAsync(cancellationToken);
                wave = lockedWave;
                return lockedWave.Id;
            },
            cancellationToken);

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
                OutboundOrderLineId = t.OutboundOrderLineId,
                InventoryAllocationId = t.InventoryAllocationId,
                StockOnHandId = t.StockOnHandId,
                ItemId = t.ItemId,
                Sku = t.Item?.Sku ?? string.Empty,
                SourceLocationId = t.SourceLocationId,
                SourceLocationCode = t.SourceLocation?.LocationCode ?? string.Empty,
                QuantityToPick = t.QuantityToPick,
                QuantityPicked = t.QuantityPicked,
                ShortPickQuantity = t.ShortPickQuantity,
                PickSequence = t.PickSequence,
                Status = t.Status
            }).ToList()
        };
    }
}
