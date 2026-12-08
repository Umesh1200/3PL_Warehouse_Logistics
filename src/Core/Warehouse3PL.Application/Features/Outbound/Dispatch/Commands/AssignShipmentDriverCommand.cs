using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Outbound.Dispatch.DTOs;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Outbound.Dispatch.Commands;

/// <summary>
/// Assigns, reassigns (pending handover acknowledgment when dispatched), or revokes
/// the courier driver identity bound to an outbound shipment under shipment row locking
/// and Shipment.Version optimistic concurrency.
/// </summary>
public record AssignShipmentDriverCommand(
    Guid ShipmentId,
    Guid? DriverUserId,
    uint? ExpectedVersion = null,
    string? Reason = null) : IRequest<AssignShipmentDriverResult>;

public sealed class AssignShipmentDriverCommandHandler : IRequestHandler<AssignShipmentDriverCommand, AssignShipmentDriverResult>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly OutboundOperationalAuthorization _outboundAuth;

    public AssignShipmentDriverCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        OutboundOperationalAuthorization outboundAuth)
    {
        _context = context;
        _currentUser = currentUser;
        _outboundAuth = outboundAuth;
    }

    public async Task<AssignShipmentDriverResult> Handle(
        AssignShipmentDriverCommand command,
        CancellationToken cancellationToken)
    {
        _outboundAuth.EnsureStaffOperationalIdentity(nameof(AssignShipmentDriverCommand));

        return await _context.ExecuteWithShipmentLockAsync(command.ShipmentId, async () =>
        {
            var shipment = await _context.Shipments
                .IgnoreQueryFilters()
                .Include(s => s.Packages)
                .FirstOrDefaultAsync(s => s.Id == command.ShipmentId && !s.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Shipment), command.ShipmentId);

            _outboundAuth.ValidateStaffMutationFacilityAccess(shipment.FacilityId, nameof(AssignShipmentDriverCommand));

            if (command.ExpectedVersion.HasValue && command.ExpectedVersion.Value != shipment.Version)
            {
                throw new ConcurrencyException(
                    $"Shipment '{shipment.ShipmentNumber}' was modified concurrently (expected version {command.ExpectedVersion.Value}, current version {shipment.Version}).");
            }

            if (shipment.Status == ShipmentStatus.Cancelled)
            {
                throw new InvalidDomainStateException(
                    $"Cannot assign a driver to cancelled shipment '{shipment.ShipmentNumber}'.");
            }

            if (shipment.DeliveryStatus == TrackingMilestoneStatus.Delivered ||
                shipment.Packages.Any(p => !p.IsDeleted && p.CurrentTrackingStatus == TrackingMilestoneStatus.Delivered))
            {
                throw new InvalidDomainStateException(
                    $"Cannot reassign or revoke driver custody after delivery on shipment '{shipment.ShipmentNumber}'.");
            }

            // Disallow un-audited driver custody reassignment or revocation once shipment is already dispatched.
            if (shipment.Status == ShipmentStatus.Dispatched &&
                shipment.AssignedDriverUserId != command.DriverUserId &&
                string.IsNullOrWhiteSpace(command.Reason))
            {
                throw new InvalidDomainStateException(
                    $"An explicit audit reason is required to reassign or revoke driver custody on dispatched shipment '{shipment.ShipmentNumber}'.");
            }

            var now = DateTime.UtcNow;
            string? driverName = null;
            string? driverEmail = null;
            var previousDriverProfileId = shipment.DriverProfileId;

            if (command.DriverUserId.HasValue)
            {
                var driverUser = await OutboundOperationalAuthorization.ValidateAssignableDriverAsync(
                    _context,
                    command.DriverUserId.Value,
                    shipment.ClientId,
                    shipment.FacilityId,
                    cancellationToken);

                driverName = $"{driverUser.FirstName} {driverUser.LastName}".Trim();
                driverEmail = driverUser.Email;

                if (shipment.DriverProfileId.HasValue)
                {
                    await using var fleetLocks = await _context.AcquireFleetUsageLocksAsync(
                        shipment.DriverProfileId,
                        shipment.VehicleFleetId,
                        cancellationToken);

                    var currentProfile = await _context.DriverProfiles
                        .FirstOrDefaultAsync(d => d.Id == shipment.DriverProfileId.Value && !d.IsDeleted, cancellationToken);

                    Guid? vehicleCarrierId = null;
                    if (shipment.VehicleFleetId.HasValue)
                    {
                        vehicleCarrierId = await _context.VehicleFleets
                            .AsNoTracking()
                            .Where(v => v.Id == shipment.VehicleFleetId.Value && !v.IsDeleted)
                            .Select(v => v.CarrierMasterId)
                            .FirstOrDefaultAsync(cancellationToken);
                    }

                    if (currentProfile != null &&
                        currentProfile.UserId.HasValue &&
                        currentProfile.UserId.Value == command.DriverUserId.Value)
                    {
                        if (!currentProfile.IsEligibleForDispatch(now))
                        {
                            throw new InvalidDomainStateException(
                                $"Assigned DriverProfile '{currentProfile.DriverCode}' is not active or has an expired license.");
                        }

                        if (currentProfile.FacilityId.HasValue && currentProfile.FacilityId.Value != shipment.FacilityId)
                        {
                            throw new ValidationException(nameof(command.DriverUserId),
                                $"Assigned DriverProfile '{currentProfile.DriverCode}' is scoped to a different facility.");
                        }

                        if (currentProfile.ClientId.HasValue && currentProfile.ClientId.Value != shipment.ClientId)
                        {
                            throw new ValidationException(nameof(command.DriverUserId),
                                $"Assigned DriverProfile '{currentProfile.DriverCode}' is scoped to a different client.");
                        }

                        await OutboundOperationalAuthorization.ValidateFleetCarrierCompatibilityAsync(
                            _context,
                            shipment.FacilityId,
                            shipment.ClientId,
                            shipment.CarrierCode,
                            currentProfile.CarrierMasterId,
                            vehicleCarrierId,
                            cancellationToken);
                    }
                    else
                    {
                        // Reconcile DriverProfileId with the newly assigned DriverUserId so they never contradict.
                        var replacementProfile = await _context.DriverProfiles
                            .AsNoTracking()
                            .Where(d => !d.IsDeleted &&
                                        d.UserId == command.DriverUserId.Value &&
                                        d.IsActive &&
                                        d.Status == DriverProfileStatus.Active &&
                                        d.LicenseExpiryUtc > now &&
                                        (d.FacilityId == null || d.FacilityId == shipment.FacilityId) &&
                                        (d.ClientId == null || d.ClientId == shipment.ClientId))
                            .OrderByDescending(d => (d.ClientId == shipment.ClientId ? 2 : 0) + (d.FacilityId == shipment.FacilityId ? 1 : 0))
                            .FirstOrDefaultAsync(cancellationToken);

                        if (replacementProfile != null)
                        {
                            await OutboundOperationalAuthorization.ValidateFleetCarrierCompatibilityAsync(
                                _context,
                                shipment.FacilityId,
                                shipment.ClientId,
                                shipment.CarrierCode,
                                replacementProfile.CarrierMasterId,
                                vehicleCarrierId,
                                cancellationToken);
                            shipment.DriverProfileId = replacementProfile.Id;
                        }
                        else
                        {
                            throw new InvalidDomainStateException(
                                $"Shipment '{shipment.ShipmentNumber}' has DriverProfile '{currentProfile?.DriverCode ?? shipment.DriverProfileId.ToString()}' bound to a different user, and driver user '{command.DriverUserId.Value}' has no compatible active DriverProfile. Reassign via fleet assignment.");
                        }
                    }
                }
            }
            else
            {
                shipment.DriverProfileId = null;
            }

            var previousDriverId = shipment.AssignedDriverUserId;
            var changed = previousDriverId != command.DriverUserId || previousDriverProfileId != shipment.DriverProfileId;

            if (!changed)
            {
                return new AssignShipmentDriverResult
                {
                    IsSuccess = true,
                    ShipmentId = shipment.Id,
                    ShipmentNumber = shipment.ShipmentNumber,
                    ShipmentStatus = shipment.Status,
                    CustodyStatus = shipment.CustodyStatus,
                    AssignedDriverUserId = shipment.AssignedDriverUserId,
                    AssignedDriverName = driverName,
                    AssignedDriverEmail = driverEmail,
                    Version = shipment.Version,
                    Message = "Shipment driver assignment already matches the requested driver (Idempotent)."
                };
            }

            var actorUserId = _currentUser.UserId ?? Guid.Empty;

            shipment.AssignedDriverUserId = command.DriverUserId;
            shipment.Version++;

            string action;
            if (shipment.Status == ShipmentStatus.Dispatched)
            {
                if (command.DriverUserId.HasValue)
                {
                    // Never synthesize a fake driver signature row; require explicit authenticated driver handover acknowledgment.
                    shipment.CustodyStatus = ShipmentCustodyStatus.PendingHandover;
                    action = "DriverReassignmentPendingHandover";
                }
                else
                {
                    shipment.CustodyStatus = ShipmentCustodyStatus.Revoked;
                    action = "DriverCustodyRevoked";
                }
            }
            else
            {
                shipment.CustodyStatus = ShipmentCustodyStatus.Unassigned;
                action = !command.DriverUserId.HasValue
                    ? "DriverRevoked"
                    : previousDriverId.HasValue
                        ? "DriverReassigned"
                        : "DriverAssigned";
            }

            _context.ShipmentAuditLogs.Add(new ShipmentAuditLog
            {
                ClientId = shipment.ClientId,
                FacilityId = shipment.FacilityId,
                ShipmentId = shipment.Id,
                Action = action,
                Details = $"PreviousDriver={previousDriverId?.ToString() ?? "None"}, NewDriver={command.DriverUserId?.ToString() ?? "None"}, CustodyStatus={shipment.CustodyStatus}, Reason={command.Reason?.Trim() ?? "N/A"}",
                UserId = actorUserId,
                TimestampUtc = now
            });

            await _context.SaveChangesAsync(cancellationToken);

            return new AssignShipmentDriverResult
            {
                IsSuccess = true,
                ShipmentId = shipment.Id,
                ShipmentNumber = shipment.ShipmentNumber,
                ShipmentStatus = shipment.Status,
                CustodyStatus = shipment.CustodyStatus,
                AssignedDriverUserId = shipment.AssignedDriverUserId,
                AssignedDriverName = driverName,
                AssignedDriverEmail = driverEmail,
                Version = shipment.Version,
                Message = command.DriverUserId.HasValue
                    ? (shipment.CustodyStatus == ShipmentCustodyStatus.PendingHandover
                        ? "Driver reassignment recorded; awaiting driver custody handover acknowledgment."
                        : "Driver assigned to shipment successfully.")
                    : "Driver assignment revoked successfully."
            };
        }, cancellationToken);
    }
}
