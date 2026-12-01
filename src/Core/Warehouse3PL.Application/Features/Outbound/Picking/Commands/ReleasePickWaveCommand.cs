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

                // F04: Enforce effective release-time WavePolicy consistently with automatic release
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

                if (effectivePolicy != null)
                {
                    if (effectivePolicy.PickingMethod != Domain.Enums.PickingMethod.Discrete)
                    {
                        throw new ValidationException(nameof(effectivePolicy.PickingMethod),
                            $"WavePolicy '{effectivePolicy.Name}' specifies unsupported PickingMethod '{effectivePolicy.PickingMethod}'.");
                    }

                    if (effectivePolicy.AllowedWaveType.HasValue && lockedWave.WaveType != effectivePolicy.AllowedWaveType.Value)
                    {
                        throw new ValidationException(nameof(lockedWave.WaveType),
                            $"Wave type '{lockedWave.WaveType}' is disallowed by effective WavePolicy '{effectivePolicy.Name}'. Only '{effectivePolicy.AllowedWaveType.Value}' is permitted.");
                    }

                    if (!effectivePolicy.AllowPartialAllocatedOrders &&
                        lockedWave.WaveOrders.Any(wo => wo.OutboundOrder?.Status == Domain.Enums.OutboundOrderStatus.PartiallyAllocated))
                    {
                        throw new ValidationException(nameof(effectivePolicy.AllowPartialAllocatedOrders),
                            $"Pick wave '{lockedWave.WaveNumber}' contains a partially allocated order disallowed by effective WavePolicy '{effectivePolicy.Name}'.");
                    }

                    if (effectivePolicy.ShippingCutoffTimeUtc.HasValue)
                    {
                        var cutoffUtc = nowUtc.Date + effectivePolicy.ShippingCutoffTimeUtc.Value;
                        if (cutoffUtc < nowUtc) cutoffUtc = cutoffUtc.AddDays(1);
                        var lateOrder = lockedWave.WaveOrders
                            .Select(wo => wo.OutboundOrder)
                            .FirstOrDefault(o => o?.RequiredShipDateUtc.HasValue == true && o.RequiredShipDateUtc.Value > cutoffUtc);
                        if (lateOrder != null)
                        {
                            throw new ValidationException(nameof(effectivePolicy.ShippingCutoffTimeUtc),
                                $"Order '{lateOrder.OrderNumber}' exceeds effective WavePolicy '{effectivePolicy.Name}' shipping cutoff ({cutoffUtc:O}).");
                        }
                    }

                    if (lockedWave.WaveOrders.Count > effectivePolicy.MaxOrdersPerWave)
                    {
                        throw new ValidationException(nameof(effectivePolicy.MaxOrdersPerWave),
                            $"Pick wave '{lockedWave.WaveNumber}' ({lockedWave.WaveOrders.Count} orders) exceeds effective WavePolicy '{effectivePolicy.Name}' MaxOrdersPerWave ({effectivePolicy.MaxOrdersPerWave}).");
                    }

                    var distinctLines = lockedWave.Tasks.Select(t => t.OutboundOrderLineId).Distinct().Count();
                    if (effectivePolicy.MaxOrderLinesPerWave.HasValue && distinctLines > effectivePolicy.MaxOrderLinesPerWave.Value)
                    {
                        throw new ValidationException(nameof(effectivePolicy.MaxOrderLinesPerWave),
                            $"Pick wave '{lockedWave.WaveNumber}' ({distinctLines} lines) exceeds effective WavePolicy '{effectivePolicy.Name}' MaxOrderLinesPerWave ({effectivePolicy.MaxOrderLinesPerWave.Value}).");
                    }

                    var totalUnits = lockedWave.Tasks.Sum(t => t.QuantityToPick);
                    if (effectivePolicy.MaxUnitsPerWave.HasValue && totalUnits > effectivePolicy.MaxUnitsPerWave.Value)
                    {
                        throw new ValidationException(nameof(effectivePolicy.MaxUnitsPerWave),
                            $"Pick wave '{lockedWave.WaveNumber}' ({totalUnits} units) exceeds effective WavePolicy '{effectivePolicy.Name}' MaxUnitsPerWave ({effectivePolicy.MaxUnitsPerWave.Value}).");
                    }
                }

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
