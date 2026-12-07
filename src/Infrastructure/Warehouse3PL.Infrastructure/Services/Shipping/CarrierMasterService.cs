using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Shipping;

public sealed class CarrierMasterService : ICarrierMasterService
{
    private readonly IApplicationDbContext _db;

    public CarrierMasterService(IApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<CarrierMasterDto>> GetCarriersAsync(
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CarrierMasterStatus? status = null,
        bool? isActive = null,
        string? searchTerm = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.CarrierMasters
            .AsNoTracking()
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var normCountry = countryCode.Trim().ToUpperInvariant();
            query = query.Where(c => c.CountryCode == null || c.CountryCode == normCountry);
        }

        if (facilityId.HasValue)
            query = query.Where(c => c.FacilityId == null || c.FacilityId == facilityId.Value);

        if (clientId.HasValue)
            query = query.Where(c => c.ClientId == null || c.ClientId == clientId.Value);

        if (status.HasValue)
            query = query.Where(c => c.Status == status.Value);

        if (isActive.HasValue)
            query = query.Where(c => c.IsActive == isActive.Value);

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim().ToUpperInvariant();
            query = query.Where(c =>
                c.CarrierCode.ToUpper().Contains(term) ||
                c.Name.ToUpper().Contains(term));
        }

        var list = await query
            .OrderBy(c => c.CarrierCode)
            .ThenBy(c => c.CountryCode)
            .ToListAsync(cancellationToken);

        return list.Select(ToDto).ToList();
    }

    public async Task<CarrierMasterDto?> GetCarrierByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.CarrierMasters
            .AsNoTracking()
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        return entity == null ? null : ToDto(entity);
    }

    public async Task<CarrierMasterDto> CreateCarrierAsync(
        CreateCarrierMasterRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, cancellationToken);

        var normCode = request.CarrierCode.Trim().ToUpperInvariant();
        var normCountry = string.IsNullOrWhiteSpace(request.CountryCode) ? null : request.CountryCode.Trim().ToUpperInvariant();

        var duplicate = await _db.CarrierMasters.AsNoTracking()
            .AnyAsync(c =>
                c.CarrierCode == normCode &&
                c.CountryCode == normCountry &&
                c.FacilityId == request.FacilityId &&
                c.ClientId == request.ClientId,
                cancellationToken);

        if (duplicate)
        {
            throw new ConcurrencyException($"Carrier '{normCode}' already exists for the specified scope.");
        }

        var entity = CarrierMaster.Create(
            carrierCode: normCode,
            name: request.Name,
            mode: request.Mode,
            integrationMode: request.IntegrationMode,
            defaultCurrencyCode: request.DefaultCurrencyCode,
            countryCode: normCountry,
            facilityId: request.FacilityId,
            clientId: request.ClientId,
            scacCode: request.ScacCode,
            accountNumber: request.AccountNumber,
            trackingUrlTemplate: request.TrackingUrlTemplate,
            supportsLabelGeneration: request.SupportsLabelGeneration,
            supportsRateShopping: request.SupportsRateShopping,
            supportsTrackingWebhooks: request.SupportsTrackingWebhooks,
            notes: request.Notes);

        _db.CarrierMasters.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);

        return ToDto(entity);
    }

    public async Task<CarrierMasterDto> UpdateCarrierAsync(
        Guid id,
        UpdateCarrierMasterRequest request,
        CancellationToken cancellationToken = default)
    {
        var entity = await _db.CarrierMasters
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierMaster), id);

        await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, cancellationToken);

        if (entity.IsActive && request.IntegrationMode == CarrierIntegrationMode.ExternalConnector)
        {
            throw new DomainException(
                "External commercial carrier connectors are deferred to MDM-5.2; suspend carrier before switching to ExternalConnector mode.",
                "EXTERNAL_CARRIER_CONNECTOR_DEFERRED");
        }

        entity.UpdateDetails(
            request.Name,
            request.Mode,
            request.IntegrationMode,
            request.DefaultCurrencyCode,
            request.CountryCode,
            request.FacilityId,
            request.ClientId,
            request.ScacCode,
            request.AccountNumber,
            request.TrackingUrlTemplate,
            request.SupportsLabelGeneration,
            request.SupportsRateShopping,
            request.SupportsTrackingWebhooks,
            request.Notes);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<CarrierMasterDto> ActivateCarrierAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.CarrierMasters
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierMaster), id);

        if (entity.IntegrationMode == CarrierIntegrationMode.ExternalConnector)
        {
            throw new DomainException(
                "External commercial carrier connectors are deferred to MDM-5.2 and cannot be activated in MDM-4.1.",
                "EXTERNAL_CARRIER_CONNECTOR_DEFERRED");
        }

        entity.Activate();
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<CarrierMasterDto> SuspendCarrierAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        var entity = await _db.CarrierMasters
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierMaster), id);

        entity.Suspend(reason);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<CarrierMasterDto> RetireCarrierAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        var entity = await _db.CarrierMasters
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierMaster), id);

        entity.Retire(reason);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<CarrierServiceDto> AddServiceAsync(
        Guid carrierId,
        UpsertCarrierServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var carrier = await _db.CarrierMasters
            .Include(c => c.Services.Where(s => !s.IsDeleted))
            .FirstOrDefaultAsync(c => c.Id == carrierId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierMaster), carrierId);

        if (carrier.Status == CarrierMasterStatus.Retired)
            throw new InvalidDomainStateException($"Cannot add services to retired carrier '{carrier.CarrierCode}'.");

        var normServiceCode = request.ServiceCode.Trim().ToUpperInvariant();
        if (carrier.Services.Any(s => s.ServiceCode == normServiceCode))
            throw new ConcurrencyException($"ServiceCode '{normServiceCode}' already exists on carrier '{carrier.CarrierCode}'.");

        var svc = CarrierService.Create(
            carrier.Id,
            normServiceCode,
            request.ServiceName,
            request.ServiceLevel,
            request.TransitDaysMin,
            request.TransitDaysMax,
            request.IsGuaranteed,
            request.MaxPackageWeightKg,
            request.MaxPackageLengthCm,
            request.CutoffTimeLocal);

        _db.CarrierServices.Add(svc);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(svc);
    }

    public async Task<CarrierServiceDto> UpdateServiceAsync(
        Guid carrierId,
        Guid serviceId,
        UpsertCarrierServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var svc = await _db.CarrierServices
            .FirstOrDefaultAsync(s => s.Id == serviceId && s.CarrierMasterId == carrierId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierService), serviceId);

        svc.Update(
            request.ServiceName,
            request.ServiceLevel,
            request.TransitDaysMin,
            request.TransitDaysMax,
            request.IsGuaranteed,
            request.MaxPackageWeightKg,
            request.MaxPackageLengthCm,
            request.CutoffTimeLocal);

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(svc);
    }

    public async Task<CarrierServiceDto> SetServiceStatusAsync(
        Guid carrierId,
        Guid serviceId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        var svc = await _db.CarrierServices
            .FirstOrDefaultAsync(s => s.Id == serviceId && s.CarrierMasterId == carrierId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierService), serviceId);

        svc.SetActive(isActive);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(svc);
    }

    public async Task<IReadOnlyList<ShippingZoneDto>> GetZonesAsync(
        string? countryCode = null,
        Guid? carrierMasterId = null,
        Guid? originFacilityId = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.ShippingZones
            .AsNoTracking()
            .Include(z => z.Rules.Where(r => !r.IsDeleted))
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var normCountry = countryCode.Trim().ToUpperInvariant();
            query = query.Where(z => z.CountryCode == normCountry);
        }

        if (carrierMasterId.HasValue)
            query = query.Where(z => z.CarrierMasterId == null || z.CarrierMasterId == carrierMasterId.Value);

        if (originFacilityId.HasValue)
            query = query.Where(z => z.OriginFacilityId == null || z.OriginFacilityId == originFacilityId.Value);

        if (isActive.HasValue)
            query = query.Where(z => z.IsActive == isActive.Value);

        var zones = await query
            .OrderBy(z => z.CountryCode)
            .ThenBy(z => z.ZoneCode)
            .ToListAsync(cancellationToken);

        return zones.Select(ToDto).ToList();
    }

    public async Task<ShippingZoneDto?> GetZoneByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var zone = await _db.ShippingZones
            .AsNoTracking()
            .Include(z => z.Rules.Where(r => !r.IsDeleted))
            .FirstOrDefaultAsync(z => z.Id == id, cancellationToken);

        return zone == null ? null : ToDto(zone);
    }

    public async Task<ShippingZoneDto> CreateZoneAsync(
        CreateShippingZoneRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidateScopeReferencesAsync(request.CountryCode, request.OriginFacilityId, null, cancellationToken);

        if (request.CarrierMasterId.HasValue)
        {
            var carrier = await _db.CarrierMasters.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.CarrierMasterId.Value, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CarrierMaster), request.CarrierMasterId.Value);

            if (carrier.FacilityId.HasValue && carrier.FacilityId.Value != request.OriginFacilityId)
            {
                throw new ValidationException(nameof(request.OriginFacilityId),
                    $"ShippingZone origin facility '{request.OriginFacilityId}' is incompatible with CarrierMaster '{carrier.CarrierCode}' facility '{carrier.FacilityId}'.");
            }

            if (carrier.CountryCode != null &&
                !string.Equals(carrier.CountryCode, request.CountryCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException(nameof(request.CountryCode),
                    $"ShippingZone country '{request.CountryCode}' is incompatible with CarrierMaster '{carrier.CarrierCode}' country '{carrier.CountryCode}'.");
            }
        }

        var normCode = request.ZoneCode.Trim().ToUpperInvariant();
        var normCountry = request.CountryCode.Trim().ToUpperInvariant();
        var dup = await _db.ShippingZones.AsNoTracking()
            .AnyAsync(z =>
                z.ZoneCode == normCode &&
                z.CountryCode == normCountry &&
                z.CarrierMasterId == request.CarrierMasterId &&
                z.OriginFacilityId == request.OriginFacilityId,
                cancellationToken);

        if (dup)
            throw new ConcurrencyException($"ShippingZone '{normCode}' already exists for country '{normCountry}' in the specified scope.");

        var zone = ShippingZone.Create(
            normCode,
            request.Name,
            normCountry,
            request.ZoneType,
            request.CarrierMasterId,
            request.OriginFacilityId,
            request.DefaultTransitDays);

        _db.ShippingZones.Add(zone);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(zone);
    }

    public async Task<ShippingZoneDto> UpdateZoneAsync(
        Guid id,
        UpdateShippingZoneRequest request,
        CancellationToken cancellationToken = default)
    {
        var zone = await _db.ShippingZones
            .Include(z => z.Rules.Where(r => !r.IsDeleted))
            .FirstOrDefaultAsync(z => z.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ShippingZone), id);

        zone.Update(request.Name, request.ZoneType, request.DefaultTransitDays);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(zone);
    }

    public async Task<ShippingZoneDto> SetZoneStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken = default)
    {
        var zone = await _db.ShippingZones
            .Include(z => z.Rules.Where(r => !r.IsDeleted))
            .FirstOrDefaultAsync(z => z.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ShippingZone), id);

        zone.SetActive(isActive);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(zone);
    }

    public async Task<ShippingZoneRuleDto> AddZoneRuleAsync(
        Guid zoneId,
        CreateShippingZoneRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        var zone = await _db.ShippingZones
            .FirstOrDefaultAsync(z => z.Id == zoneId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ShippingZone), zoneId);

        var rule = ShippingZoneRule.Create(
            zone.Id,
            request.DestinationCountryCode,
            request.DestinationStateOrProvince,
            request.PostalCodePrefix,
            request.PostalCodeRangeStart,
            request.PostalCodeRangeEnd,
            request.DestinationCity,
            request.Priority);

        _db.ShippingZoneRules.Add(rule);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(rule);
    }

    public async Task RemoveZoneRuleAsync(Guid zoneId, Guid ruleId, CancellationToken cancellationToken = default)
    {
        var rule = await _db.ShippingZoneRules
            .FirstOrDefaultAsync(r => r.Id == ruleId && r.ShippingZoneId == zoneId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ShippingZoneRule), ruleId);

        rule.IsDeleted = true;
        rule.DeletedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ResolvedShippingZoneResult?> ResolveZoneAsync(
        string destinationCountryCode,
        string? stateOrProvince = null,
        string? postalCode = null,
        string? city = null,
        Guid? carrierMasterId = null,
        Guid? originFacilityId = null,
        CancellationToken cancellationToken = default)
    {
        var normCountry = (destinationCountryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (normCountry.Length != 2) return null;

        var zones = await _db.ShippingZones
            .AsNoTracking()
            .Include(z => z.Rules.Where(r => !r.IsDeleted && r.IsActive))
            .Where(z => z.IsActive
                     && (!carrierMasterId.HasValue ? z.CarrierMasterId == null : (z.CarrierMasterId == null || z.CarrierMasterId == carrierMasterId.Value))
                     && (!originFacilityId.HasValue ? z.OriginFacilityId == null : (z.OriginFacilityId == null || z.OriginFacilityId == originFacilityId.Value)))
            .ToListAsync(cancellationToken);

        var best = zones
            .SelectMany(z => z.Rules.Select(r => new
            {
                Zone = z,
                Rule = r,
                Score = r.MatchScore(normCountry, stateOrProvince, postalCode, city),
                ScopeWeight = (z.CarrierMasterId == carrierMasterId && carrierMasterId.HasValue ? 4 : 0)
                            + (z.OriginFacilityId == originFacilityId && originFacilityId.HasValue ? 2 : 0),
            }))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.ScopeWeight)
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Rule.Priority)
            .ThenBy(x => x.Zone.ZoneCode, StringComparer.Ordinal)
            .ThenBy(x => x.Zone.Id)
            .FirstOrDefault();

        if (best == null) return null;

        return new ResolvedShippingZoneResult(
            best.Zone.Id,
            best.Zone.ZoneCode,
            best.Zone.Name,
            best.Zone.ZoneType,
            best.Zone.DefaultTransitDays,
            best.Rule.Id,
            best.Score);
    }

    public async Task<IReadOnlyList<CarrierRateAgreementDto>> GetRateAgreementsAsync(
        string? carrierCode = null,
        Guid? carrierMasterId = null,
        Guid? clientId = null,
        Guid? facilityId = null,
        bool? isActive = null,
        DateTime? effectiveAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.CarrierRateAgreements
            .AsNoTracking()
            .Include(a => a.Tiers)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(carrierCode))
        {
            var norm = carrierCode.Trim().ToUpperInvariant();
            query = query.Where(a => a.CarrierCode == norm);
        }

        if (carrierMasterId.HasValue)
            query = query.Where(a => a.CarrierMasterId == carrierMasterId.Value);

        if (clientId.HasValue)
            query = query.Where(a => a.ClientId == null || a.ClientId == clientId.Value);

        if (facilityId.HasValue)
            query = query.Where(a => a.FacilityId == null || a.FacilityId == facilityId.Value);

        if (isActive.HasValue)
            query = query.Where(a => a.IsActive == isActive.Value);

        if (effectiveAtUtc.HasValue)
        {
            var asOf = effectiveAtUtc.Value;
            query = query.Where(a => a.EffectiveFromUtc <= asOf && (!a.EffectiveToUtc.HasValue || a.EffectiveToUtc.Value >= asOf));
        }

        var list = await query
            .OrderBy(a => a.CarrierCode)
            .ThenByDescending(a => a.EffectiveFromUtc)
            .ToListAsync(cancellationToken);

        return list.Select(ToDto).ToList();
    }

    public async Task<CarrierRateAgreementDto?> GetRateAgreementByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.CarrierRateAgreements
            .AsNoTracking()
            .Include(a => a.Tiers)
            .FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

        return entity == null ? null : ToDto(entity);
    }

    public async Task<CarrierRateAgreementDto> CreateRateAgreementAsync(
        CreateCarrierRateAgreementRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidateScopeReferencesAsync(null, request.FacilityId, request.ClientId, cancellationToken);

        var normCarrier = request.CarrierCode.Trim().ToUpperInvariant();
        CarrierMaster? carrier = null;
        if (request.CarrierMasterId.HasValue)
        {
            carrier = await _db.CarrierMasters.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.CarrierMasterId.Value, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CarrierMaster), request.CarrierMasterId.Value);

            if (carrier.FacilityId.HasValue && carrier.FacilityId.Value != request.FacilityId)
            {
                throw new ValidationException(nameof(request.FacilityId),
                    $"RateAgreement facility '{request.FacilityId}' is incompatible with CarrierMaster '{carrier.CarrierCode}' facility '{carrier.FacilityId}'.");
            }

            if (carrier.ClientId.HasValue && carrier.ClientId.Value != request.ClientId)
            {
                throw new ValidationException(nameof(request.ClientId),
                    $"RateAgreement client '{request.ClientId}' is incompatible with CarrierMaster '{carrier.CarrierCode}' client '{carrier.ClientId}'.");
            }

            normCarrier = carrier.CarrierCode;
        }

        Guid? resolvedServiceCarrierId = null;
        if (request.CarrierServiceId.HasValue)
        {
            var svc = await _db.CarrierServices.AsNoTracking()
                .Include(s => s.CarrierMaster)
                .FirstOrDefaultAsync(s => s.Id == request.CarrierServiceId.Value, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CarrierService), request.CarrierServiceId.Value);

            if (request.CarrierMasterId.HasValue && svc.CarrierMasterId != request.CarrierMasterId.Value)
            {
                throw new ValidationException(nameof(request.CarrierServiceId),
                    $"CarrierService '{svc.ServiceCode}' does not belong to CarrierMaster '{request.CarrierMasterId.Value}'.");
            }

            if (svc.CarrierMaster.FacilityId.HasValue && svc.CarrierMaster.FacilityId.Value != request.FacilityId)
            {
                throw new ValidationException(nameof(request.FacilityId),
                    $"RateAgreement facility '{request.FacilityId}' is incompatible with CarrierService parent CarrierMaster '{svc.CarrierMaster.CarrierCode}' facility '{svc.CarrierMaster.FacilityId}'.");
            }

            if (svc.CarrierMaster.ClientId.HasValue && svc.CarrierMaster.ClientId.Value != request.ClientId)
            {
                throw new ValidationException(nameof(request.ClientId),
                    $"RateAgreement client '{request.ClientId}' is incompatible with CarrierService parent CarrierMaster '{svc.CarrierMaster.CarrierCode}' client '{svc.CarrierMaster.ClientId}'.");
            }

            if (!string.Equals(svc.CarrierMaster.CarrierCode, normCarrier, StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException(nameof(request.CarrierServiceId),
                    $"CarrierService '{svc.ServiceCode}' belongs to carrier '{svc.CarrierMaster.CarrierCode}', not '{normCarrier}'.");
            }

            if (request.CarrierServiceLevel.HasValue && svc.ServiceLevel != request.CarrierServiceLevel.Value)
            {
                throw new ValidationException(nameof(request.CarrierServiceLevel),
                    $"CarrierServiceLevel '{request.CarrierServiceLevel.Value}' conflicts with CarrierService '{svc.ServiceCode}' level '{svc.ServiceLevel}'.");
            }

            resolvedServiceCarrierId = svc.CarrierMasterId;
        }

        if (request.ShippingZoneId.HasValue)
        {
            var zone = await _db.ShippingZones.AsNoTracking()
                .FirstOrDefaultAsync(z => z.Id == request.ShippingZoneId.Value, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ShippingZone), request.ShippingZoneId.Value);

            if (zone.CarrierMasterId.HasValue)
            {
                var zoneParent = await _db.CarrierMasters.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == zone.CarrierMasterId.Value, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CarrierMaster), zone.CarrierMasterId.Value);

                if (request.CarrierMasterId.HasValue && zoneParent.Id != request.CarrierMasterId.Value)
                {
                    throw new ValidationException(nameof(request.ShippingZoneId),
                        $"ShippingZone '{zone.ZoneCode}' belongs to a different CarrierMaster.");
                }

                if (resolvedServiceCarrierId.HasValue && zoneParent.Id != resolvedServiceCarrierId.Value)
                {
                    throw new ValidationException(nameof(request.ShippingZoneId),
                        $"ShippingZone '{zone.ZoneCode}' belongs to a different CarrierMaster than CarrierService '{request.CarrierServiceId}'.");
                }

                if (!string.Equals(zoneParent.CarrierCode, normCarrier, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ValidationException(nameof(request.ShippingZoneId),
                        $"ShippingZone '{zone.ZoneCode}' belongs to carrier '{zoneParent.CarrierCode}', not '{normCarrier}'.");
                }

                if (zoneParent.FacilityId.HasValue && zoneParent.FacilityId.Value != request.FacilityId)
                {
                    throw new ValidationException(nameof(request.FacilityId),
                        $"RateAgreement facility '{request.FacilityId}' is incompatible with ShippingZone parent CarrierMaster '{zoneParent.CarrierCode}' facility '{zoneParent.FacilityId}'.");
                }

                if (zoneParent.ClientId.HasValue && zoneParent.ClientId.Value != request.ClientId)
                {
                    throw new ValidationException(nameof(request.ClientId),
                        $"RateAgreement client '{request.ClientId}' is incompatible with ShippingZone parent CarrierMaster '{zoneParent.CarrierCode}' client '{zoneParent.ClientId}'.");
                }
            }

            if (zone.OriginFacilityId.HasValue && zone.OriginFacilityId.Value != request.FacilityId)
            {
                throw new ValidationException(nameof(request.ShippingZoneId),
                    $"ShippingZone '{zone.ZoneCode}' is scoped to facility '{zone.OriginFacilityId.Value}' and is incompatible with agreement facility '{request.FacilityId}'.");
            }

            if (!string.IsNullOrWhiteSpace(request.DestinationCountryCode) &&
                !string.Equals(zone.CountryCode, request.DestinationCountryCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException(nameof(request.DestinationCountryCode),
                    $"DestinationCountryCode '{request.DestinationCountryCode}' is incompatible with ShippingZone '{zone.ZoneCode}' country '{zone.CountryCode}'.");
            }
        }

        var effFrom = request.EffectiveFromUtc ?? DateTime.UtcNow;
        if (request.EffectiveToUtc.HasValue && request.EffectiveToUtc.Value <= effFrom)
        {
            throw new ValidationException(nameof(request.EffectiveToUtc), "EffectiveToUtc must be strictly after EffectiveFromUtc.");
        }

        var normAgreementCode = request.AgreementCode.Trim().ToUpperInvariant();
        var dupCode = await _db.CarrierRateAgreements.AsNoTracking()
            .AnyAsync(a => a.AgreementCode == normAgreementCode && a.CarrierCode == normCarrier, cancellationToken);
        if (dupCode)
        {
            throw new ConcurrencyException($"AgreementCode '{normAgreementCode}' already exists for carrier '{normCarrier}'.");
        }

        var agreement = CarrierRateAgreement.Create(
            carrierCode: normCarrier,
            agreementCode: normAgreementCode,
            name: request.Name,
            baseRate: request.BaseRate,
            currency: request.Currency,
            unitOfMeasure: request.UnitOfMeasure,
            rateModel: request.RateModel,
            tierModel: request.TierModel,
            effectiveFromUtc: effFrom,
            effectiveToUtc: request.EffectiveToUtc,
            serviceLevel: request.CarrierServiceLevel,
            facilityId: request.FacilityId,
            clientId: request.ClientId,
            zoneOrLane: request.ZoneOrLane,
            minimumCharge: request.MinimumCharge,
            dimensionalWeightDivisor: request.DimensionalWeightDivisor,
            weightRoundingIncrementKg: request.WeightRoundingIncrement);

        agreement.CarrierMasterId = request.CarrierMasterId;
        agreement.CarrierServiceId = request.CarrierServiceId;
        agreement.ShippingZoneId = request.ShippingZoneId;
        agreement.DestinationCountryCode = string.IsNullOrWhiteSpace(request.DestinationCountryCode) ? null : request.DestinationCountryCode.Trim().ToUpperInvariant();
        agreement.DestinationStateOrProvince = string.IsNullOrWhiteSpace(request.DestinationStateOrProvince) ? null : request.DestinationStateOrProvince.Trim();
        agreement.DestinationPostalCodePrefix = string.IsNullOrWhiteSpace(request.DestinationPostalCodePrefix) ? null : request.DestinationPostalCodePrefix.Trim().ToUpperInvariant();
        agreement.DestinationFacilityCode = string.IsNullOrWhiteSpace(request.DestinationFacilityCode) ? null : request.DestinationFacilityCode.Trim().ToUpperInvariant();
        agreement.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        if (request.Tiers != null)
        {
            foreach (var t in request.Tiers)
            {
                agreement.AddTier(t.TierNumber, t.LowerBound, t.UpperBound, t.Rate);
            }
        }

        _db.CarrierRateAgreements.Add(agreement);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(agreement);
    }

    public async Task<CarrierRateAgreementDto> SetRateAgreementStatusAsync(
        Guid id,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        var agreement = await _db.CarrierRateAgreements
            .Include(a => a.Tiers)
            .FirstOrDefaultAsync(a => a.Id == id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CarrierRateAgreement), id);

        agreement.IsActive = isActive;
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(agreement);
    }

    private async Task ValidateScopeReferencesAsync(
        string? countryCode,
        Guid? facilityId,
        Guid? clientId,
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
    }

    internal static CarrierMasterDto ToDto(CarrierMaster c) => new(
        c.Id,
        c.CarrierCode,
        c.Name,
        c.CountryCode,
        c.FacilityId,
        c.ClientId,
        c.Mode,
        c.IntegrationMode,
        c.DefaultCurrencyCode,
        c.ScacCode,
        c.AccountNumber,
        c.TrackingUrlTemplate,
        c.Status,
        c.IsActive,
        c.SupportsLabelGeneration,
        c.SupportsRateShopping,
        c.SupportsTrackingWebhooks,
        c.ConfigRevision,
        c.Notes,
        c.Services.OrderBy(s => s.ServiceCode).Select(ToDto).ToList());

    internal static CarrierServiceDto ToDto(CarrierService s) => new(
        s.Id,
        s.CarrierMasterId,
        s.ServiceCode,
        s.ServiceName,
        s.ServiceLevel,
        s.TransitDaysMin,
        s.TransitDaysMax,
        s.IsGuaranteed,
        s.MaxPackageWeightKg,
        s.MaxPackageLengthCm,
        s.CutoffTimeLocal,
        s.IsActive);

    internal static ShippingZoneDto ToDto(ShippingZone z) => new(
        z.Id,
        z.ZoneCode,
        z.Name,
        z.CarrierMasterId,
        z.CountryCode,
        z.OriginFacilityId,
        z.ZoneType,
        z.DefaultTransitDays,
        z.IsActive,
        z.Rules.OrderBy(r => r.Priority).Select(ToDto).ToList());

    internal static ShippingZoneRuleDto ToDto(ShippingZoneRule r) => new(
        r.Id,
        r.ShippingZoneId,
        r.DestinationCountryCode,
        r.DestinationStateOrProvince,
        r.PostalCodePrefix,
        r.PostalCodeRangeStart,
        r.PostalCodeRangeEnd,
        r.DestinationCity,
        r.Priority,
        r.IsActive);

    internal static CarrierRateAgreementDto ToDto(CarrierRateAgreement a) => new(
        a.Id,
        a.CarrierCode,
        a.CarrierMasterId,
        a.CarrierServiceId,
        a.ShippingZoneId,
        a.CarrierServiceLevel,
        a.AgreementCode,
        a.Name,
        a.FacilityId,
        a.ClientId,
        a.ZoneOrLane,
        a.DestinationCountryCode,
        a.DestinationStateOrProvince,
        a.DestinationPostalCodePrefix,
        a.DestinationFacilityCode,
        a.RateModel,
        a.TierModel,
        a.BaseRate,
        a.UnitOfMeasure,
        a.MinimumCharge,
        a.DimensionalWeightDivisor,
        a.WeightRoundingIncrement,
        a.Currency,
        a.EffectiveFromUtc,
        a.EffectiveToUtc,
        a.IsActive,
        a.Version,
        a.Notes,
        a.Tiers.OrderBy(t => t.TierNumber).Select(t => new CarrierRateTierDto(t.Id, t.TierNumber, t.LowerBound, t.UpperBound, t.Rate)).ToList());
}
