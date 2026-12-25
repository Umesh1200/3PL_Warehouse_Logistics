using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Shipping;

public sealed class FleetDispatchService : IFleetDispatchService
{
    private static readonly Regex UrlSafeTokenRegex = new(@"^[A-Za-z0-9_-]{16,128}$", RegexOptions.Compiled);

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly IFinancialConfigurationResolver? _financialResolver;
    private readonly FleetDispatchAuthorization? _fleetAuth;

    public FleetDispatchService(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        IFinancialConfigurationResolver? financialResolver = null,
        FleetDispatchAuthorization? fleetAuth = null)
    {
        _db = db;
        _currentUser = currentUser;
        _financialResolver = financialResolver;
        _fleetAuth = fleetAuth;
    }

    // =========================================================================
    // 1. Driver Profiles
    // =========================================================================

    public async Task<IReadOnlyList<DriverProfileDto>> GetDriversAsync(
        Guid? facilityId = null,
        Guid? clientId = null,
        Guid? carrierMasterId = null,
        DriverProfileStatus? status = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.DriverProfiles.AsNoTracking().AsQueryable();

        if (facilityId.HasValue)
            query = query.Where(d => d.FacilityId == null || d.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            query = query.Where(d => d.ClientId == null || d.ClientId == clientId.Value);
        if (carrierMasterId.HasValue)
            query = query.Where(d => d.CarrierMasterId == carrierMasterId.Value);
        if (status.HasValue)
            query = query.Where(d => d.Status == status.Value);
        if (isActive.HasValue)
            query = query.Where(d => d.IsActive == isActive.Value);

        var list = await query.OrderBy(d => d.DriverCode).ToListAsync(cancellationToken);
        return list.Select(ToDto).ToList();
    }

    public async Task<DriverProfileDto?> GetDriverByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.DriverProfiles.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
        return entity == null ? null : ToDto(entity);
    }

    public async Task<DriverProfileDto> CreateDriverAsync(CreateDriverProfileRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateScopeReferencesAsync(request.LicenseCountryCode, request.FacilityId, request.ClientId, request.CarrierMasterId, cancellationToken);
        await ValidateDriverUserBindingAsync(request.UserId, request.FacilityId, request.ClientId, existingDriverId: null, cancellationToken);

        var normCode = request.DriverCode.Trim().ToUpperInvariant();
        var dup = await _db.DriverProfiles.AsNoTracking()
            .AnyAsync(d => d.DriverCode == normCode && d.FacilityId == request.FacilityId, cancellationToken);
        if (dup)
            throw new ConcurrencyException($"DriverProfile '{normCode}' already exists in the specified facility scope.");

        var entity = DriverProfile.Create(
            request.DriverCode,
            request.FullName,
            request.LicenseNumber,
            request.LicenseExpiryUtc,
            request.LicenseCountryCode,
            request.PhoneNumber,
            request.Email,
            request.NationalIdNumber,
            request.UserId,
            request.FacilityId,
            request.ClientId,
            request.CarrierMasterId,
            request.Notes);

        _db.DriverProfiles.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public Task<DriverProfileDto> UpdateDriverAsync(Guid id, UpdateDriverProfileRequest request, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: id, vehicleFleetId: null, exclusive: true, async () =>
        {
            var entity = await _db.DriverProfiles.FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(DriverProfile), id);

            if (_fleetAuth != null && _currentUser.IsAuthenticated)
            {
                await _fleetAuth.AuthorizeWriteAsync(entity.ClientId, entity.FacilityId, requireFacilityForScopedStaff: false, cancellationToken);
                await _fleetAuth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, requireFacilityForScopedStaff: false, cancellationToken);
            }

            await ValidateScopeReferencesAsync(request.LicenseCountryCode, request.FacilityId, request.ClientId, request.CarrierMasterId, cancellationToken);
            await ValidateDriverUserBindingAsync(request.UserId, request.FacilityId, request.ClientId, existingDriverId: id, cancellationToken);

            entity.Update(
                request.FullName,
                request.LicenseNumber,
                request.LicenseExpiryUtc,
                request.LicenseCountryCode,
                request.PhoneNumber,
                request.Email,
                request.NationalIdNumber,
                request.UserId,
                request.FacilityId,
                request.ClientId,
                request.CarrierMasterId,
                request.Notes);

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<DriverProfileDto> ActivateDriverAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: id, vehicleFleetId: null, exclusive: true, async () =>
        {
            var entity = await _db.DriverProfiles.FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(DriverProfile), id);

            entity.Activate(DateTime.UtcNow);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<DriverProfileDto> SuspendDriverAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: id, vehicleFleetId: null, exclusive: true, async () =>
        {
            var entity = await _db.DriverProfiles.FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(DriverProfile), id);

            entity.Suspend(reason);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<DriverProfileDto> RetireDriverAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: id, vehicleFleetId: null, exclusive: true, async () =>
        {
            var entity = await _db.DriverProfiles.FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(DriverProfile), id);

            entity.Retire(reason);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    // =========================================================================
    // 2. Vehicle Fleet
    // =========================================================================

    public async Task<IReadOnlyList<VehicleFleetDto>> GetVehiclesAsync(
        Guid? facilityId = null,
        Guid? carrierMasterId = null,
        VehicleFleetStatus? status = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.VehicleFleets.AsNoTracking().AsQueryable();

        if (facilityId.HasValue)
            query = query.Where(v => v.FacilityId == null || v.FacilityId == facilityId.Value);
        if (carrierMasterId.HasValue)
            query = query.Where(v => v.CarrierMasterId == carrierMasterId.Value);
        if (status.HasValue)
            query = query.Where(v => v.Status == status.Value);
        if (isActive.HasValue)
            query = query.Where(v => v.IsActive == isActive.Value);

        var list = await query.OrderBy(v => v.VehicleCode).ToListAsync(cancellationToken);
        return list.Select(ToDto).ToList();
    }

    public async Task<VehicleFleetDto?> GetVehicleByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.VehicleFleets.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
        return entity == null ? null : ToDto(entity);
    }

    public Task<VehicleFleetDto> CreateVehicleAsync(CreateVehicleFleetRequest request, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: request.DefaultDriverProfileId, vehicleFleetId: null, exclusive: false, async () =>
        {
            await ValidateScopeReferencesAsync(null, request.FacilityId, null, request.CarrierMasterId, cancellationToken);
            await ValidateDefaultDriverForVehicleAsync(request.DefaultDriverProfileId, request.FacilityId, request.CarrierMasterId, cancellationToken);

            var normCode = request.VehicleCode.Trim().ToUpperInvariant();
            var normReg = request.RegistrationNumber.Trim().ToUpperInvariant();

            if (await _db.VehicleFleets.AsNoTracking().AnyAsync(v => v.VehicleCode == normCode && v.FacilityId == request.FacilityId, cancellationToken))
                throw new ConcurrencyException($"VehicleCode '{normCode}' already exists in the specified facility scope.");
            if (await _db.VehicleFleets.AsNoTracking().AnyAsync(v => v.RegistrationNumber == normReg, cancellationToken))
                throw new ConcurrencyException($"RegistrationNumber '{normReg}' is already registered on another vehicle.");

            var entity = VehicleFleet.Create(
                request.VehicleCode,
                request.RegistrationNumber,
                request.VehicleType,
                request.MaxWeightCapacityKg,
                request.MaxVolumeCapacityCm3,
                request.MaxPackageCount,
                request.MakeModel,
                request.FacilityId,
                request.CarrierMasterId,
                request.DefaultDriverProfileId,
                request.RegistrationExpiryUtc,
                request.InsuranceExpiryUtc,
                request.Notes);

            _db.VehicleFleets.Add(entity);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<VehicleFleetDto> UpdateVehicleAsync(Guid id, UpdateVehicleFleetRequest request, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: request.DefaultDriverProfileId, vehicleFleetId: id, exclusive: true, async () =>
        {
            var entity = await _db.VehicleFleets.FirstOrDefaultAsync(v => v.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VehicleFleet), id);

            if (_fleetAuth != null && _currentUser.IsAuthenticated)
            {
                await _fleetAuth.AuthorizeWriteAsync(null, entity.FacilityId, requireFacilityForScopedStaff: false, cancellationToken);
                await _fleetAuth.AuthorizeWriteAsync(null, request.FacilityId, requireFacilityForScopedStaff: false, cancellationToken);
            }

            await ValidateScopeReferencesAsync(null, request.FacilityId, null, request.CarrierMasterId, cancellationToken);
            await ValidateDefaultDriverForVehicleAsync(request.DefaultDriverProfileId, request.FacilityId, request.CarrierMasterId, cancellationToken);

            var normReg = request.RegistrationNumber.Trim().ToUpperInvariant();
            if (await _db.VehicleFleets.AsNoTracking().AnyAsync(v => v.Id != id && v.RegistrationNumber == normReg, cancellationToken))
                throw new ConcurrencyException($"RegistrationNumber '{normReg}' is already registered on another vehicle.");

            entity.Update(
                request.RegistrationNumber,
                request.VehicleType,
                request.MaxWeightCapacityKg,
                request.MaxVolumeCapacityCm3,
                request.MaxPackageCount,
                request.MakeModel,
                request.FacilityId,
                request.CarrierMasterId,
                request.DefaultDriverProfileId,
                request.RegistrationExpiryUtc,
                request.InsuranceExpiryUtc,
                request.Notes);

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<VehicleFleetDto> ActivateVehicleAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: null, vehicleFleetId: id, exclusive: true, async () =>
        {
            var entity = await _db.VehicleFleets.FirstOrDefaultAsync(v => v.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VehicleFleet), id);

            entity.Activate(DateTime.UtcNow);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<VehicleFleetDto> SetVehicleMaintenanceAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: null, vehicleFleetId: id, exclusive: true, async () =>
        {
            var entity = await _db.VehicleFleets.FirstOrDefaultAsync(v => v.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VehicleFleet), id);

            entity.SetMaintenance(reason);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<VehicleFleetDto> SuspendVehicleAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: null, vehicleFleetId: id, exclusive: true, async () =>
        {
            var entity = await _db.VehicleFleets.FirstOrDefaultAsync(v => v.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VehicleFleet), id);

            entity.Suspend(reason);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<VehicleFleetDto> RetireVehicleAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithFleetLifecycleLockAsync(driverProfileId: null, vehicleFleetId: id, exclusive: true, async () =>
        {
            var entity = await _db.VehicleFleets.FirstOrDefaultAsync(v => v.Id == id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VehicleFleet), id);

            entity.Retire(reason);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    // =========================================================================
    // 3. Dispatch Policies
    // =========================================================================

    public async Task<IReadOnlyList<DispatchPolicyDto>> GetDispatchPoliciesAsync(
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        DispatchPolicyStatus? status = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.DispatchPolicies.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var norm = countryCode.Trim().ToUpperInvariant();
            query = query.Where(p => p.CountryCode == null || p.CountryCode == norm);
        }
        if (facilityId.HasValue)
            query = query.Where(p => p.FacilityId == null || p.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            query = query.Where(p => p.ClientId == null || p.ClientId == clientId.Value);
        if (status.HasValue)
            query = query.Where(p => p.Status == status.Value);
        if (isActive.HasValue)
            query = query.Where(p => p.IsActive == isActive.Value);

        var list = await query.OrderBy(p => p.PolicyCode).ThenByDescending(p => p.Version).ToListAsync(cancellationToken);
        return list.Select(ToDto).ToList();
    }

    public async Task<DispatchPolicyDto?> GetDispatchPolicyByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.DispatchPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        return entity == null ? null : ToDto(entity);
    }

    public async Task<DispatchPolicyDto> CreateDispatchPolicyAsync(CreateDispatchPolicyRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, request.CarrierMasterId, cancellationToken);

        var normCode = request.PolicyCode.Trim().ToUpperInvariant();
        var normCountry = string.IsNullOrWhiteSpace(request.CountryCode) ? null : request.CountryCode.Trim().ToUpperInvariant();

        var dup = await _db.DispatchPolicies.AsNoTracking()
            .AnyAsync(p =>
                p.PolicyCode == normCode &&
                p.CountryCode == normCountry &&
                p.FacilityId == request.FacilityId &&
                p.ClientId == request.ClientId &&
                p.CarrierMasterId == request.CarrierMasterId,
                cancellationToken);
        if (dup)
            throw new ConcurrencyException($"DispatchPolicy '{normCode}' already exists in the specified scope.");

        var entity = DispatchPolicy.Create(
            request.PolicyCode,
            request.Name,
            request.CountryCode,
            request.FacilityId,
            request.ClientId,
            request.CarrierMasterId,
            request.RequireDriverProfile,
            request.RequireVehicleAssignment,
            request.EnforceVehicleCapacity,
            request.RequireBillOfLadingBeforeDispatch,
            request.RequireCustodyAcknowledgment,
            request.EnableConditionalVcts,
            request.BlockDispatchOnMissingVctsData,
            request.VctsConsignmentThresholdAmount,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.Notes);

        _db.DispatchPolicies.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<DispatchPolicyDto> UpdateDispatchPolicyAsync(Guid id, UpdateDispatchPolicyRequest request, CancellationToken cancellationToken = default)
    {
        var entity = await _db.DispatchPolicies.FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(DispatchPolicy), id);

        entity.Update(
            request.Name,
            request.RequireDriverProfile,
            request.RequireVehicleAssignment,
            request.EnforceVehicleCapacity,
            request.RequireBillOfLadingBeforeDispatch,
            request.RequireCustodyAcknowledgment,
            request.EnableConditionalVcts,
            request.BlockDispatchOnMissingVctsData,
            request.VctsConsignmentThresholdAmount,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.Notes);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<DispatchPolicyDto> ActivateDispatchPolicyAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.DispatchPolicies.FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(DispatchPolicy), id);

        entity.Activate();
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<DispatchPolicyDto> ArchiveDispatchPolicyAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.DispatchPolicies.FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(DispatchPolicy), id);

        entity.Archive();
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<DispatchPolicyDto?> ResolveEffectivePolicyAsync(
        Guid facilityId,
        Guid clientId,
        string? carrierCode = null,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var facilityCountry = await _db.Facilities.AsNoTracking()
            .Where(f => f.Id == facilityId && !f.IsDeleted)
            .Select(f => f.CountryCode)
            .FirstOrDefaultAsync(cancellationToken);

        Guid? carrierMasterId = null;
        if (!string.IsNullOrWhiteSpace(carrierCode))
        {
            var normCode = carrierCode.Trim().ToUpperInvariant();
            carrierMasterId = await _db.CarrierMasters.AsNoTracking()
                .Where(c => c.CarrierCode == normCode &&
                            c.IsActive &&
                            c.Status == CarrierMasterStatus.Active &&
                            !c.IsDeleted &&
                            (c.FacilityId == null || c.FacilityId == facilityId) &&
                            (c.ClientId == null || c.ClientId == clientId) &&
                            (c.CountryCode == null || (facilityCountry != null && c.CountryCode == facilityCountry)))
                .OrderByDescending(c => (c.ClientId == clientId ? 4 : 0) + (c.FacilityId == facilityId ? 2 : 0) + (c.CountryCode != null ? 1 : 0))
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var candidates = await _db.DispatchPolicies.AsNoTracking()
            .Where(p => p.IsActive
                     && p.Status == DispatchPolicyStatus.Active
                     && p.EffectiveFromUtc <= now
                     && (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value > now)
                     && (p.FacilityId == null || p.FacilityId == facilityId)
                     && (p.ClientId == null || p.ClientId == clientId)
                     && (p.CountryCode == null || (facilityCountry != null && p.CountryCode == facilityCountry))
                     && (p.CarrierMasterId == null || (carrierMasterId.HasValue && p.CarrierMasterId == carrierMasterId.Value)))
            .ToListAsync(cancellationToken);

        var best = candidates
            .OrderByDescending(p =>
                (carrierMasterId.HasValue && p.CarrierMasterId == carrierMasterId.Value ? 8 : 0) +
                (p.ClientId == clientId ? 4 : 0) +
                (p.FacilityId == facilityId ? 2 : 0) +
                (!string.IsNullOrEmpty(p.CountryCode) && string.Equals(p.CountryCode, facilityCountry, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            .ThenByDescending(p => p.Version)
            .ThenByDescending(p => p.EffectiveFromUtc)
            .ThenBy(p => p.PolicyCode, StringComparer.Ordinal)
            .FirstOrDefault();

        return best == null ? null : ToDto(best);
    }

    // =========================================================================
    // 4. Operational Shipment Fleet Assignment & Conditional VCTS Readiness
    // =========================================================================

    public async Task<AssignShipmentFleetResult> AssignFleetToShipmentAsync(
        Guid shipmentId,
        AssignShipmentFleetRequest request,
        CancellationToken cancellationToken = default)
    {
        return await _db.ExecuteWithShipmentLockAsync(shipmentId, async () =>
        {
            var shipment = await _db.Shipments
                .IgnoreQueryFilters()
                .Include(s => s.Packages.Where(p => !p.IsDeleted))
                .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Shipment), shipmentId);

            if (request.ExpectedVersion.HasValue && request.ExpectedVersion.Value != shipment.Version)
                throw new ConcurrencyException(
                    $"Shipment '{shipment.ShipmentNumber}' was modified concurrently (expected {request.ExpectedVersion.Value}, current {shipment.Version}).");

            if (shipment.Status == ShipmentStatus.Cancelled)
                throw new InvalidDomainStateException($"Cannot assign fleet to cancelled shipment '{shipment.ShipmentNumber}'.");

            if (shipment.DeliveryStatus == TrackingMilestoneStatus.Delivered ||
                shipment.Packages.Any(p => !p.IsDeleted && p.CurrentTrackingStatus == TrackingMilestoneStatus.Delivered))
                throw new InvalidDomainStateException($"Cannot modify fleet assignment after delivery on shipment '{shipment.ShipmentNumber}'.");

            if (shipment.Status == ShipmentStatus.Dispatched &&
                (shipment.DriverProfileId != request.DriverProfileId || shipment.VehicleFleetId != request.VehicleFleetId) &&
                string.IsNullOrWhiteSpace(request.Reason))
            {
                throw new InvalidDomainStateException(
                    $"An explicit audit reason is required to change fleet or driver assignment on dispatched shipment '{shipment.ShipmentNumber}'.");
            }

            await using var fleetLocks = await _db.AcquireFleetUsageLocksAsync(
                request.DriverProfileId,
                request.VehicleFleetId,
                cancellationToken);

            var now = DateTime.UtcNow;
            DriverProfile? driver = null;
            if (request.DriverProfileId.HasValue)
            {
                driver = await _db.DriverProfiles
                    .FirstOrDefaultAsync(d => d.Id == request.DriverProfileId.Value && !d.IsDeleted, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(DriverProfile), request.DriverProfileId.Value);

                if (_fleetAuth != null && _currentUser.IsAuthenticated)
                {
                    await _fleetAuth.AuthorizeWriteAsync(driver.ClientId, driver.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
                    await _fleetAuth.AuthorizeCarrierParentReferenceAsync(null, driver.CarrierMasterId, isWrite: true, cancellationToken);
                }

                if (!driver.IsEligibleForDispatch(now))
                    throw new InvalidDomainStateException($"Driver '{driver.DriverCode}' is not active or has an expired license.");

                if (driver.FacilityId.HasValue && driver.FacilityId.Value != shipment.FacilityId)
                    throw new ValidationException(nameof(request.DriverProfileId), $"Driver '{driver.DriverCode}' is scoped to a different facility.");

                if (driver.ClientId.HasValue && driver.ClientId.Value != shipment.ClientId)
                    throw new ValidationException(nameof(request.DriverProfileId), $"Driver '{driver.DriverCode}' is scoped to a different client.");

                if (driver.UserId.HasValue)
                {
                    await OutboundOperationalAuthorization.ValidateAssignableDriverAsync(
                        _db, driver.UserId.Value, shipment.ClientId, shipment.FacilityId, cancellationToken);
                }
            }

            VehicleFleet? vehicle = null;
            if (request.VehicleFleetId.HasValue)
            {
                vehicle = await _db.VehicleFleets
                    .FirstOrDefaultAsync(v => v.Id == request.VehicleFleetId.Value && !v.IsDeleted, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(VehicleFleet), request.VehicleFleetId.Value);

                if (_fleetAuth != null && _currentUser.IsAuthenticated)
                {
                    await _fleetAuth.AuthorizeWriteAsync(null, vehicle.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
                    await _fleetAuth.AuthorizeCarrierParentReferenceAsync(null, vehicle.CarrierMasterId, isWrite: true, cancellationToken);
                }

                if (!vehicle.IsEligibleForDispatch(now))
                    throw new InvalidDomainStateException($"Vehicle '{vehicle.VehicleCode}' is not active or has expired registration/insurance.");

                if (vehicle.FacilityId.HasValue && vehicle.FacilityId.Value != shipment.FacilityId)
                    throw new ValidationException(nameof(request.VehicleFleetId), $"Vehicle '{vehicle.VehicleCode}' is scoped to a different facility.");

                var policy = await ResolveEffectivePolicyAsync(shipment.FacilityId, shipment.ClientId, shipment.CarrierCode, cancellationToken);
                if (policy == null || policy.EnforceVehicleCapacity)
                {
                    vehicle.ValidateCapacity(shipment.TotalWeightKg, shipment.TotalVolumeCm3, shipment.TotalPackagesCount);
                }
            }

            await OutboundOperationalAuthorization.ValidateFleetCarrierCompatibilityAsync(
                _db,
                shipment.FacilityId,
                shipment.ClientId,
                shipment.CarrierCode,
                driver?.CarrierMasterId,
                vehicle?.CarrierMasterId,
                cancellationToken);

            var previousDriverUserId = shipment.AssignedDriverUserId;
            shipment.DriverProfileId = driver?.Id;
            shipment.VehicleFleetId = vehicle?.Id;

            if (driver?.UserId.HasValue == true)
            {
                shipment.AssignedDriverUserId = driver.UserId.Value;
                if (shipment.Status == ShipmentStatus.Dispatched)
                {
                    if (previousDriverUserId != driver.UserId.Value || shipment.CustodyStatus != ShipmentCustodyStatus.Confirmed)
                    {
                        shipment.CustodyStatus = ShipmentCustodyStatus.PendingHandover;
                    }
                }
                else
                {
                    shipment.CustodyStatus = ShipmentCustodyStatus.Unassigned;
                }
            }
            else
            {
                shipment.AssignedDriverUserId = null;
                shipment.CustodyStatus = shipment.Status == ShipmentStatus.Dispatched
                    ? ShipmentCustodyStatus.Revoked
                    : ShipmentCustodyStatus.Unassigned;
            }
            shipment.Version++;

            _db.ShipmentAuditLogs.Add(new ShipmentAuditLog
            {
                ClientId = shipment.ClientId,
                FacilityId = shipment.FacilityId,
                ShipmentId = shipment.Id,
                Action = "FleetAssigned",
                UserId = _currentUser.UserId ?? Guid.Empty,
                TimestampUtc = now,
                Details = $"Assigned DriverProfile='{driver?.DriverCode ?? "None"}', Vehicle='{vehicle?.VehicleCode ?? "None"}' ({vehicle?.RegistrationNumber ?? "N/A"})" +
                          (string.IsNullOrWhiteSpace(request.Reason) ? string.Empty : $"; Reason: {request.Reason.Trim()}")
            });

            await _db.SaveChangesAsync(cancellationToken);

            return new AssignShipmentFleetResult(
                IsSuccess: true,
                ShipmentId: shipment.Id,
                ShipmentNumber: shipment.ShipmentNumber,
                DriverProfileId: driver?.Id,
                DriverCode: driver?.DriverCode,
                DriverName: driver?.FullName,
                VehicleFleetId: vehicle?.Id,
                VehicleCode: vehicle?.VehicleCode,
                VehicleRegistrationNumber: vehicle?.RegistrationNumber,
                Version: shipment.Version,
                Message: "Fleet and driver assignment persisted.");
        });
    }

    public Task<VctsReadinessEvaluationResult> EvaluateVctsReadinessAsync(
        Guid shipmentId,
        bool persistSnapshot = true,
        CancellationToken cancellationToken = default)
    {
        if (persistSnapshot)
        {
            return _db.ExecuteWithShipmentLockAsync(
                shipmentId,
                () => EvaluateVctsReadinessCoreAsync(shipmentId, persistSnapshot: true, cancellationToken));
        }

        return EvaluateVctsReadinessCoreAsync(shipmentId, persistSnapshot: false, cancellationToken);
    }

    private async Task<VctsReadinessEvaluationResult> EvaluateVctsReadinessCoreAsync(
        Guid shipmentId,
        bool persistSnapshot,
        CancellationToken cancellationToken)
    {
        var shipment = await _db.Shipments
            .IgnoreQueryFilters()
            .Include(s => s.Facility)
            .Include(s => s.DriverProfile)
            .Include(s => s.VehicleFleet)
            .Include(s => s.Packages.Where(p => !p.IsDeleted))
                .ThenInclude(p => p.OutboundOrder)
                    .ThenInclude(o => o.ShippingAddress)
            .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Shipment), shipmentId);

        if (persistSnapshot && (shipment.Status == ShipmentStatus.Dispatched || shipment.Status == ShipmentStatus.Cancelled))
        {
            throw new InvalidDomainStateException(
                $"Cannot overwrite historical VCTS readiness snapshot on {shipment.Status} shipment '{shipment.ShipmentNumber}'.");
        }

        var now = DateTime.UtcNow;
        var originCountry = (shipment.OriginFacilityCountryCode ?? shipment.Facility?.CountryCode ?? "US").Trim().ToUpperInvariant();
        var policy = await ResolveEffectivePolicyAsync(shipment.FacilityId, shipment.ClientId, shipment.CarrierCode, cancellationToken);

        bool hasActiveNpVctsCompliance = string.Equals(originCountry, "NP", StringComparison.OrdinalIgnoreCase) &&
            await _db.CountryCompliancePolicies.AsNoTracking()
                .AnyAsync(p => p.CountryCode == "NP" &&
                               p.PolicyCode == "NP-DRI-VCTS" &&
                               p.IsActive &&
                               p.ApprovalStatus == CompliancePolicyApprovalStatus.VerifiedApproved &&
                               p.EffectiveFromUtc <= now &&
                               (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value > now), cancellationToken);

        bool requiresVcts = string.Equals(originCountry, "NP", StringComparison.OrdinalIgnoreCase) &&
                            ((policy?.EnableConditionalVcts ?? false) || hasActiveNpVctsCompliance);

        if (!requiresVcts)
        {
            if (persistSnapshot)
            {
                shipment.VctsReadinessStatus = VctsReadinessStatus.NotRequired;
                shipment.VctsReferenceCode = null;
                shipment.VctsReadinessNotes = $"Conditional VCTS not required for origin country '{originCountry}'.";
                shipment.DispatchPolicyId = policy?.Id;
                shipment.DispatchPolicyCode = policy?.PolicyCode;
                shipment.Version++;
                await _db.SaveChangesAsync(cancellationToken);
            }

            return new VctsReadinessEvaluationResult(
                shipment.Id,
                shipment.ShipmentNumber,
                originCountry,
                VctsReadinessStatus.NotRequired,
                VctsReferenceCode: null,
                RequiresVcts: false,
                BlocksDispatch: false,
                ExternalSubmissionPerformed: false,
                MissingRequirements: [],
                Message: $"Conditional VCTS not required for origin country '{originCountry}'.");
        }

        var missing = new List<string>();

        // Resolve authoritative issuing LegalEntity from immutable shipment snapshot or facility's configured financial resolver.
        // Never substitute an unrelated Nepal LegalEntity.
        string? legalEntityPan = null;
        Guid? authoritativeLegalEntityId = shipment.IssuingLegalEntityId ?? shipment.Facility?.DefaultLegalEntityId;

        if (!authoritativeLegalEntityId.HasValue && _financialResolver != null)
        {
            try
            {
                var finCtx = await _financialResolver.ResolveAsync(
                    new FinancialResolutionRequest(
                        ClientId: shipment.ClientId,
                        FacilityId: shipment.FacilityId,
                        LegalEntityId: null,
                        EffectiveAtUtc: now,
                        TransactionCurrencyCode: shipment.Facility?.DefaultCurrencyCode,
                        RequireTaxRule: false),
                    cancellationToken);
                if (finCtx.EffectiveValue != null &&
                    string.Equals(finCtx.EffectiveValue.SellerCountryCode, "NP", StringComparison.OrdinalIgnoreCase))
                {
                    authoritativeLegalEntityId = finCtx.EffectiveValue.LegalEntityId;
                }
            }
            catch (DomainException)
            {
                // Unresolved financial legal entity -> handled as missing PAN below
            }
        }

        if (authoritativeLegalEntityId.HasValue)
        {
            legalEntityPan = await _db.LegalEntities.AsNoTracking()
                .Where(l => l.Id == authoritativeLegalEntityId.Value &&
                            !l.IsDeleted &&
                            l.IsActive &&
                            l.CountryCode == "NP")
                .Select(l => l.TaxRegistrationNumber)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(legalEntityPan))
            missing.Add("Consignor Nepal PAN/VAT from authoritative issuing LegalEntity");

        if (policy?.VctsConsignmentThresholdAmount.HasValue == true)
        {
            missing.Add("Consignment monetary value for VCTS threshold evaluation (unresolved — no declared consignment value on shipment)");
        }

        if (shipment.VehicleFleet == null || string.IsNullOrWhiteSpace(shipment.VehicleFleet.RegistrationNumber))
            missing.Add("Vehicle registration number (VehicleFleet)");

        if (shipment.DriverProfile == null || string.IsNullOrWhiteSpace(shipment.DriverProfile.LicenseNumber))
            missing.Add("Driver profile and license number (DriverProfile)");

        if (string.IsNullOrWhiteSpace(shipment.BillOfLadingNumber))
            missing.Add("Bill of Lading / Manifest number");

        if (shipment.TotalWeightKg <= 0m)
            missing.Add("Positive consignment weight (TotalWeightKg)");

        var activePackages = shipment.Packages.Where(p => !p.IsDeleted).ToList();
        var hasCompleteDestinations = activePackages.Count > 0 && activePackages.All(p =>
            p.OutboundOrder?.ShippingAddress != null &&
            !string.IsNullOrWhiteSpace(p.OutboundOrder.ShippingAddress.RecipientName) &&
            !string.IsNullOrWhiteSpace(p.OutboundOrder.ShippingAddress.AddressLine1) &&
            !string.IsNullOrWhiteSpace(p.OutboundOrder.ShippingAddress.City) &&
            !string.IsNullOrWhiteSpace(p.OutboundOrder.ShippingAddress.CountryCode));
        if (!hasCompleteDestinations)
            missing.Add("Complete consignee destination address for all packages");

        var status = missing.Count == 0 ? VctsReadinessStatus.ReadyPendingConnector : VctsReadinessStatus.MissingRequiredData;
        var refCode = status == VctsReadinessStatus.ReadyPendingConnector ? $"VCTS-READY-{shipment.ShipmentNumber}" : null;
        var blocksDispatch = status != VctsReadinessStatus.ReadyPendingConnector && (policy?.BlockDispatchOnMissingVctsData ?? false);
        var message = status == VctsReadinessStatus.ReadyPendingConnector
            ? $"Conditional Nepal VCTS readiness verified ({refCode}). Awaiting MDM-5.2 external DRI connector; no external submission performed."
            : $"Conditional Nepal VCTS missing required data: {string.Join("; ", missing)}.";

        if (persistSnapshot)
        {
            shipment.VctsReadinessStatus = status;
            shipment.VctsReferenceCode = refCode;
            shipment.VctsReadinessNotes = message;
            shipment.DispatchPolicyId = policy?.Id;
            shipment.DispatchPolicyCode = policy?.PolicyCode;
            shipment.Version++;
            await _db.SaveChangesAsync(cancellationToken);
        }

        return new VctsReadinessEvaluationResult(
            shipment.Id,
            shipment.ShipmentNumber,
            originCountry,
            status,
            refCode,
            RequiresVcts: true,
            BlocksDispatch: blocksDispatch,
            ExternalSubmissionPerformed: false,
            MissingRequirements: missing,
            Message: message);
    }

    // =========================================================================
    // 5. Controlled Public Tracking Shares
    // =========================================================================

    public async Task<IReadOnlyList<PublicTrackingShareDto>> GetPublicTrackingSharesForPackageAsync(
        Guid packageId,
        CancellationToken cancellationToken = default)
    {
        var shares = await _db.PublicTrackingShares
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.PackageId == packageId)
            .OrderByDescending(s => s.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return shares.Select(ToDto).ToList();
    }

    public async Task<PublicTrackingShareDto> CreatePublicTrackingShareAsync(
        Guid packageId,
        CreatePublicTrackingShareRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ExpiryHours < 1 || request.ExpiryHours > 720)
            throw new ValidationException(nameof(request.ExpiryHours), "ExpiryHours must be between 1 and 720 hours.");
        if (request.MaxAccessCount < 1 || request.MaxAccessCount > 5000)
            throw new ValidationException(nameof(request.MaxAccessCount), "MaxAccessCount must be between 1 and 5000.");

        var pkg = await _db.Packages
            .IgnoreQueryFilters()
            .Include(p => p.OutboundOrder)
                .ThenInclude(o => o.ShippingAddress)
            .FirstOrDefaultAsync(p => p.Id == packageId && !p.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Package), packageId);

        if (string.IsNullOrWhiteSpace(pkg.TrackingNumber))
            throw new InvalidDomainStateException($"Package '{pkg.PackageNumber}' does not have an assigned tracking number.");

        var addr = pkg.OutboundOrder?.ShippingAddress;
        var token = GenerateUrlSafeToken();
        var now = DateTime.UtcNow;

        var share = new PublicTrackingShare
        {
            ClientId = pkg.ClientId,
            FacilityId = pkg.FacilityId,
            PackageId = pkg.Id,
            ShipmentId = pkg.ShipmentId,
            PublicToken = token,
            TrackingNumber = pkg.TrackingNumber,
            CarrierCode = pkg.CarrierCode ?? "SIMULATED",
            MaskedRecipientName = MaskName(addr?.RecipientName),
            DestinationCity = addr?.City ?? "N/A",
            DestinationState = addr?.StateOrProvince ?? "N/A",
            MaskedPostalCode = MaskPostalCode(addr?.PostalCode),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(request.ExpiryHours),
            MaxAccessCount = request.MaxAccessCount
        };

        _db.PublicTrackingShares.Add(share);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(share);
    }

    public async Task<PublicTrackingShareDto> RevokePublicTrackingShareAsync(Guid shareId, CancellationToken cancellationToken = default)
    {
        var share = await _db.PublicTrackingShares
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.Id == shareId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(PublicTrackingShare), shareId);

        share.Revoke();
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(share);
    }

    public async Task<PublicTrackingViewDto?> ResolvePublicTrackingByTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var trimmed = token.Trim();
        if (!UrlSafeTokenRegex.IsMatch(trimmed)) return null;

        var now = DateTime.UtcNow;
        if ((_db as DbContext)?.Database.IsRelational() == true)
        {
            var updated = await _db.PublicTrackingShares
                .IgnoreQueryFilters()
                .Where(s => s.PublicToken == trimmed &&
                            !s.RevokedAtUtc.HasValue &&
                            s.ExpiresAtUtc > now &&
                            s.AccessCount < s.MaxAccessCount)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AccessCount, x => x.AccessCount + 1), cancellationToken);

            if (updated == 0) return null;
        }
        else
        {
            var trackedShare = await _db.PublicTrackingShares
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.PublicToken == trimmed, cancellationToken);
            if (trackedShare == null ||
                trackedShare.RevokedAtUtc.HasValue ||
                trackedShare.ExpiresAtUtc <= now ||
                trackedShare.AccessCount >= trackedShare.MaxAccessCount)
            {
                return null;
            }
            trackedShare.RecordAccess();
            await _db.SaveChangesAsync(cancellationToken);
        }

        var share = await _db.PublicTrackingShares
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.PublicToken == trimmed, cancellationToken);

        if (share == null || share.RevokedAtUtc.HasValue || share.ExpiresAtUtc <= now)
            return null;

        var pkg = await _db.Packages
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.Id == share.PackageId &&
                        !p.IsDeleted &&
                        p.ClientId == share.ClientId &&
                        p.FacilityId == share.FacilityId)
            .Select(p => new { p.CurrentTrackingStatus })
            .FirstOrDefaultAsync(cancellationToken);

        if (pkg == null) return null;

        var events = await _db.ShipmentTrackingEvents
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.PackageId == share.PackageId &&
                        e.ClientId == share.ClientId &&
                        e.FacilityId == share.FacilityId)
            .OrderByDescending(e => e.OccurredAtUtc)
            .Select(e => new PublicTrackingMilestoneDto(
                e.OccurredAtUtc,
                e.MilestoneStatus.ToString(),
                e.EventCity != null && e.EventStateOrProvince != null
                    ? e.EventCity + ", " + e.EventStateOrProvince
                    : (e.EventCity ?? e.EventStateOrProvince),
                FormatPublicMilestoneDescription(e.MilestoneStatus)))
            .ToListAsync(cancellationToken);

        return new PublicTrackingViewDto(
            share.TrackingNumber,
            share.CarrierCode,
            pkg.CurrentTrackingStatus.ToString(),
            share.MaskedRecipientName,
            share.DestinationCity,
            share.DestinationState,
            share.MaskedPostalCode,
            share.ExpiresAtUtc,
            events);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private async Task ValidateScopeReferencesAsync(
        string? countryCode,
        Guid? facilityId,
        Guid? clientId,
        Guid? carrierMasterId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var norm = countryCode.Trim().ToUpperInvariant();
            var exists = await _db.CountryProfiles.AsNoTracking()
                .AnyAsync(c => c.CountryCode == norm && c.IsActive, cancellationToken);
            if (!exists)
                throw new DomainException($"CountryCode '{norm}' is not an active CountryProfile.", "UNKNOWN_COUNTRY_PROFILE");
        }

        if (facilityId.HasValue)
        {
            var exists = await _db.Facilities.AsNoTracking()
                .AnyAsync(f => f.Id == facilityId.Value && !f.IsDeleted && f.IsActive, cancellationToken);
            if (!exists)
                throw new EntityNotFoundException("Facility", facilityId.Value);
        }

        if (clientId.HasValue)
        {
            var exists = await _db.Clients.AsNoTracking()
                .AnyAsync(c => c.Id == clientId.Value && !c.IsDeleted, cancellationToken);
            if (!exists)
                throw new EntityNotFoundException("Client", clientId.Value);
        }

        if (carrierMasterId.HasValue)
        {
            var carrier = await _db.CarrierMasters.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == carrierMasterId.Value && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CarrierMaster), carrierMasterId.Value);

            if (carrier.FacilityId.HasValue && carrier.FacilityId.Value != facilityId)
                throw new ValidationException(nameof(carrierMasterId),
                    $"CarrierMaster '{carrier.CarrierCode}' facility '{carrier.FacilityId}' is incompatible with facility '{facilityId}'.");
            if (carrier.ClientId.HasValue && carrier.ClientId.Value != clientId)
                throw new ValidationException(nameof(carrierMasterId),
                    $"CarrierMaster '{carrier.CarrierCode}' client '{carrier.ClientId}' is incompatible with client '{clientId}'.");
        }
    }

    private async Task ValidateDriverUserBindingAsync(
        Guid? userId,
        Guid? facilityId,
        Guid? clientId,
        Guid? existingDriverId,
        CancellationToken cancellationToken)
    {
        if (!userId.HasValue) return;

        var user = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId.Value && !u.IsDeleted && u.Status == UserStatus.Active, cancellationToken)
            ?? throw new ValidationException(nameof(userId), "Referenced driver User does not exist or is not active.");

        if (user.UserType != UserType.Driver)
            throw new ValidationException(nameof(userId), "Referenced User must have UserType.Driver.");

        if (facilityId.HasValue && user.AssignedFacilityId.HasValue && user.AssignedFacilityId.Value != facilityId.Value)
            throw new ValidationException(nameof(userId), "Driver User's AssignedFacilityId is incompatible with DriverProfile facility.");

        if (clientId.HasValue && user.ClientId.HasValue && user.ClientId.Value != clientId.Value)
            throw new ValidationException(nameof(userId), "Driver User's ClientId is incompatible with DriverProfile client.");

        if (!clientId.HasValue && user.ClientId.HasValue)
            throw new ValidationException(nameof(userId), "A client-scoped Driver User cannot be bound to an unscoped DriverProfile.");

        var dupUser = await _db.DriverProfiles.AsNoTracking()
            .AnyAsync(d => d.UserId == userId.Value && d.Id != existingDriverId, cancellationToken);
        if (dupUser)
            throw new ConcurrencyException("UserId is already bound to another DriverProfile.");
    }

    private async Task ValidateDefaultDriverForVehicleAsync(
        Guid? driverProfileId,
        Guid? facilityId,
        Guid? carrierMasterId,
        CancellationToken cancellationToken)
    {
        if (!driverProfileId.HasValue) return;

        var driver = await _db.DriverProfiles.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == driverProfileId.Value && !d.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(DriverProfile), driverProfileId.Value);

        if (driver.Status != DriverProfileStatus.Active || !driver.IsActive)
            throw new ValidationException(nameof(driverProfileId), "Default driver must be Active.");
        if (driver.ClientId.HasValue)
            throw new ValidationException(nameof(driverProfileId), "A client-restricted driver cannot be assigned as a vehicle's default driver.");
        if (driver.FacilityId.HasValue && driver.FacilityId.Value != facilityId)
            throw new ValidationException(nameof(driverProfileId), "Default driver belongs to a different facility.");
        if (driver.CarrierMasterId.HasValue && carrierMasterId.HasValue && driver.CarrierMasterId.Value != carrierMasterId.Value)
            throw new ValidationException(nameof(driverProfileId), "Default driver belongs to a different carrier.");
    }

    private static string FormatPublicMilestoneDescription(TrackingMilestoneStatus status) => status switch
    {
        TrackingMilestoneStatus.PendingHandover => "Awaiting carrier handover",
        TrackingMilestoneStatus.Accepted => "Accepted at origin facility",
        TrackingMilestoneStatus.InTransit => "In transit",
        TrackingMilestoneStatus.OutForDelivery => "Out for delivery",
        TrackingMilestoneStatus.Delivered => "Delivered",
        TrackingMilestoneStatus.DeliveryException => "Delivery update pending carrier resolution",
        TrackingMilestoneStatus.ReturnedToSender => "Returned to sender",
        _ => "Shipment milestone recorded"
    };

    private static string GenerateUrlSafeToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string MaskName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Customer";
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select(p => p.Length <= 1 ? "*" : $"{p[0]}***"));
    }

    private static string MaskPostalCode(string? postal)
    {
        if (string.IsNullOrWhiteSpace(postal)) return "***";
        var trimmed = postal.Trim();
        return trimmed.Length <= 2 ? "***" : $"***{trimmed[^2..]}";
    }

    private static string? MaskNationalId(string? nid)
    {
        if (string.IsNullOrWhiteSpace(nid)) return null;
        var t = nid.Trim();
        return t.Length <= 4 ? "****" : $"***{t[^4..]}";
    }

    internal static DriverProfileDto ToDto(DriverProfile d) => new(
        d.Id,
        d.DriverCode,
        d.FullName,
        d.PhoneNumber,
        d.Email,
        d.LicenseNumber,
        d.LicenseCountryCode,
        d.LicenseExpiryUtc,
        MaskNationalId(d.NationalIdNumber),
        d.UserId,
        d.FacilityId,
        d.ClientId,
        d.CarrierMasterId,
        d.Status,
        d.IsActive,
        d.ConfigRevision,
        d.Notes);

    internal static VehicleFleetDto ToDto(VehicleFleet v) => new(
        v.Id,
        v.VehicleCode,
        v.RegistrationNumber,
        v.VehicleType,
        v.MakeModel,
        v.FacilityId,
        v.CarrierMasterId,
        v.DefaultDriverProfileId,
        v.MaxWeightCapacityKg,
        v.MaxVolumeCapacityCm3,
        v.MaxPackageCount,
        v.RegistrationExpiryUtc,
        v.InsuranceExpiryUtc,
        v.Status,
        v.IsActive,
        v.ConfigRevision,
        v.Notes);

    internal static DispatchPolicyDto ToDto(DispatchPolicy p) => new(
        p.Id,
        p.PolicyCode,
        p.Name,
        p.CountryCode,
        p.FacilityId,
        p.ClientId,
        p.CarrierMasterId,
        p.RequireDriverProfile,
        p.RequireVehicleAssignment,
        p.EnforceVehicleCapacity,
        p.RequireBillOfLadingBeforeDispatch,
        p.RequireCustodyAcknowledgment,
        p.EnableConditionalVcts,
        p.BlockDispatchOnMissingVctsData,
        p.VctsConsignmentThresholdAmount,
        p.EffectiveFromUtc,
        p.EffectiveToUtc,
        p.Status,
        p.IsActive,
        p.Version,
        p.ConfigRevision,
        p.Notes);

    internal static PublicTrackingShareDto ToDto(PublicTrackingShare s) => new(
        s.Id,
        s.PackageId,
        s.ShipmentId,
        s.PublicToken,
        s.TrackingNumber,
        s.CarrierCode,
        s.MaskedRecipientName,
        s.DestinationCity,
        s.DestinationState,
        s.MaskedPostalCode,
        s.CreatedAtUtc,
        s.ExpiresAtUtc,
        s.RevokedAtUtc,
        s.AccessCount,
        s.MaxAccessCount,
        s.IsActive);
}
