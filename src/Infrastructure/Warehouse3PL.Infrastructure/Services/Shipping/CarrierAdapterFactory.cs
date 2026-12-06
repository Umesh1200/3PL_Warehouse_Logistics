using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Shipping;

/// <summary>
/// Resolves dynamic IShippingCarrierService adapters and rate quotes from persisted CarrierMaster,
/// CarrierService, ShippingZone, and CarrierRateAgreement masters (MDM-4.1).
/// Preserves MDM-5.2 gate for ExternalConnector carriers.
/// </summary>
public sealed class CarrierAdapterFactory : ICarrierAdapterFactory
{
    private readonly IApplicationDbContext _db;
    private readonly ICarrierMasterService _carrierMasterService;
    private readonly ILogger<SimulatedCarrierService> _simLogger;

    public CarrierAdapterFactory(
        IApplicationDbContext db,
        ICarrierMasterService carrierMasterService,
        ILogger<SimulatedCarrierService> simLogger)
    {
        _db = db;
        _carrierMasterService = carrierMasterService;
        _simLogger = simLogger;
    }

    public async Task<IShippingCarrierService> GetAdapterAsync(
        string carrierCode,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(carrierCode))
            throw new ValidationException(nameof(carrierCode), "CarrierCode is required.");

        var normCode = carrierCode.Trim().ToUpperInvariant();
        string? facilityCountry = null;
        if (facilityId.HasValue)
        {
            facilityCountry = await _db.Facilities.AsNoTracking()
                .Where(f => f.Id == facilityId.Value && !f.IsDeleted)
                .Select(f => f.CountryCode)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var candidates = await _db.CarrierMasters.AsNoTracking()
            .Where(c => c.CarrierCode == normCode && c.IsActive && c.Status == CarrierMasterStatus.Active)
            .ToListAsync(cancellationToken);

        var matched = SelectMostSpecificCarrier(candidates, facilityCountry, facilityId, clientId);
        if (matched == null)
        {
            throw new EntityNotFoundException(nameof(CarrierMaster), normCode);
        }

        return GetAdapter(matched);
    }

    public IShippingCarrierService GetAdapter(CarrierMaster carrier)
    {
        ArgumentNullException.ThrowIfNull(carrier);

        if (carrier.IntegrationMode == CarrierIntegrationMode.ExternalConnector)
        {
            throw new DomainException(
                $"Carrier '{carrier.CarrierCode}' uses ExternalConnector mode, which is deferred to MDM-5.2.",
                "EXTERNAL_CARRIER_CONNECTOR_DEFERRED");
        }

        // Simulated and ManualLabel adapters are backed by the dynamic SimulatedCarrierService
        return new SimulatedCarrierService(_simLogger, this);
    }

    public async Task<CarrierRateResolutionResult> ResolveCarrierAndRateAsync(
        CarrierRateResolutionRequest request,
        CancellationToken cancellationToken = default)
    {
        var asOf = request.EffectiveAtUtc ?? DateTime.UtcNow;
        var destCountry = (request.DestinationCountryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (destCountry.Length != 2)
            throw new ValidationException(nameof(request.DestinationCountryCode), "DestinationCountryCode must be a 2-letter ISO code.");

        string? facilityCountry = null;
        if (request.FacilityId.HasValue)
        {
            facilityCountry = await _db.Facilities.AsNoTracking()
                .Where(f => f.Id == request.FacilityId.Value && !f.IsDeleted)
                .Select(f => f.CountryCode)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var carrierQuery = _db.CarrierMasters.AsNoTracking()
            .Include(c => c.Services.Where(s => !s.IsDeleted && s.IsActive))
            .Where(c => c.IsActive && c.Status == CarrierMasterStatus.Active && c.SupportsRateShopping);

        if (!string.IsNullOrWhiteSpace(request.CarrierCode))
        {
            var norm = request.CarrierCode.Trim().ToUpperInvariant();
            carrierQuery = carrierQuery.Where(c => c.CarrierCode == norm);
        }

        var allCarriers = await carrierQuery.ToListAsync(cancellationToken);
        var scopedCarriers = allCarriers
            .Where(c =>
                (c.ClientId == null || c.ClientId == request.ClientId) &&
                (c.FacilityId == null || c.FacilityId == request.FacilityId) &&
                (c.CountryCode == null || facilityCountry == null || string.Equals(c.CountryCode, facilityCountry, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(c => c.CarrierCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => SelectMostSpecificCarrier(g.ToList(), facilityCountry, request.FacilityId, request.ClientId)!)
            .Where(c => c != null && c.IntegrationMode != CarrierIntegrationMode.ExternalConnector)
            .OrderBy(c => c.CarrierCode, StringComparer.Ordinal)
            .ToList();

        var resolvedGlobalZone = await _carrierMasterService.ResolveZoneAsync(
            destCountry,
            request.DestinationStateOrProvince,
            request.DestinationPostalCode,
            request.DestinationCity,
            carrierMasterId: null,
            originFacilityId: request.FacilityId,
            cancellationToken);

        var agreements = await _db.CarrierRateAgreements.AsNoTracking()
            .Include(a => a.Tiers)
            .Where(a => a.IsActive
                     && a.EffectiveFromUtc <= asOf
                     && (!a.EffectiveToUtc.HasValue || a.EffectiveToUtc.Value >= asOf)
                     && (a.ClientId == null || a.ClientId == request.ClientId)
                     && (a.FacilityId == null || a.FacilityId == request.FacilityId))
            .ToListAsync(cancellationToken);

        var quotes = new List<CarrierRateQuoteItem>();
        foreach (var carrier in scopedCarriers)
        {
            var carrierZone = await _carrierMasterService.ResolveZoneAsync(
                destCountry,
                request.DestinationStateOrProvince,
                request.DestinationPostalCode,
                request.DestinationCity,
                carrierMasterId: carrier.Id,
                originFacilityId: request.FacilityId,
                cancellationToken) ?? resolvedGlobalZone;

            var services = carrier.Services
                .Where(s => !request.ServiceLevel.HasValue || s.ServiceLevel == request.ServiceLevel.Value)
                .OrderBy(s => s.ServiceLevel)
                .ToList();

            foreach (var svc in services)
            {
                if (svc.MaxPackageWeightKg.HasValue && request.WeightKg > svc.MaxPackageWeightKg.Value)
                    continue;

                var agreement = SelectBestAgreement(
                    agreements,
                    carrier,
                    svc,
                    carrierZone,
                    destCountry,
                    request.DestinationStateOrProvince,
                    request.DestinationPostalCode,
                    request.ClientId,
                    request.FacilityId);

                if (agreement != null)
                {
                    var amount = ComputeAgreementAmount(agreement, request);
                    var transit = carrierZone?.DefaultTransitDays ?? svc.TransitDaysMax;
                    quotes.Add(new CarrierRateQuoteItem(
                        carrier.Id,
                        carrier.CarrierCode,
                        carrier.Name,
                        carrier.IntegrationMode,
                        svc.Id,
                        svc.ServiceCode,
                        svc.ServiceName,
                        svc.ServiceLevel,
                        carrierZone?.ZoneId,
                        carrierZone?.ZoneCode,
                        agreement.Id,
                        agreement.AgreementCode,
                        amount,
                        agreement.Currency,
                        transit,
                        svc.IsGuaranteed,
                        IsSimulatedFallback: false));
                }
                else if (carrier.IntegrationMode == CarrierIntegrationMode.Simulated)
                {
                    var weight = Math.Max(0.5m, request.WeightKg);
                    var multiplier = svc.ServiceLevel switch
                    {
                        CarrierServiceLevel.SecondDayAir => 1.8m,
                        CarrierServiceLevel.NextDayAir => 2.6m,
                        CarrierServiceLevel.PriorityOvernight => 3.4m,
                        _ => 1.0m
                    };
                    var baseCost = carrier.Mode == CarrierMode.FreightLtl ? 45.00m + weight * 0.75m : 10.50m + weight * 1.60m;
                    var total = decimal.Round(baseCost * multiplier, 2, MidpointRounding.AwayFromZero);
                    quotes.Add(new CarrierRateQuoteItem(
                        carrier.Id,
                        carrier.CarrierCode,
                        carrier.Name,
                        carrier.IntegrationMode,
                        svc.Id,
                        svc.ServiceCode,
                        svc.ServiceName,
                        svc.ServiceLevel,
                        carrierZone?.ZoneId,
                        carrierZone?.ZoneCode,
                        AgreementId: null,
                        AgreementCode: null,
                        TotalAmount: total,
                        Currency: carrier.DefaultCurrencyCode,
                        EstimatedDeliveryDays: carrierZone?.DefaultTransitDays ?? svc.TransitDaysMax,
                        IsGuaranteed: svc.IsGuaranteed,
                        IsSimulatedFallback: true));
                }
            }
        }

        return new CarrierRateResolutionResult(resolvedGlobalZone, quotes);
    }

    private static CarrierMaster? SelectMostSpecificCarrier(
        IReadOnlyList<CarrierMaster> candidates,
        string? facilityCountry,
        Guid? facilityId,
        Guid? clientId)
    {
        return candidates
            .Where(c =>
                (c.ClientId == null || c.ClientId == clientId) &&
                (c.FacilityId == null || c.FacilityId == facilityId) &&
                (c.CountryCode == null || facilityCountry == null || string.Equals(c.CountryCode, facilityCountry, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(c =>
                (c.ClientId == clientId && clientId.HasValue ? 8 : 0) +
                (c.FacilityId == facilityId && facilityId.HasValue ? 4 : 0) +
                (c.CountryCode != null && facilityCountry != null && string.Equals(c.CountryCode, facilityCountry, StringComparison.OrdinalIgnoreCase) ? 2 : 0))
            .ThenBy(c => c.CreatedAt)
            .FirstOrDefault();
    }

    private static CarrierRateAgreement? SelectBestAgreement(
        IReadOnlyList<CarrierRateAgreement> agreements,
        CarrierMaster carrier,
        CarrierService service,
        ResolvedShippingZoneResult? zone,
        string destCountry,
        string? destState,
        string? destPostal,
        Guid? clientId,
        Guid? facilityId)
    {
        return agreements
            .Where(a =>
                (a.CarrierMasterId == carrier.Id || string.Equals(a.CarrierCode, carrier.CarrierCode, StringComparison.OrdinalIgnoreCase)) &&
                (!a.CarrierServiceId.HasValue || a.CarrierServiceId == service.Id) &&
                (!a.CarrierServiceLevel.HasValue || a.CarrierServiceLevel == service.ServiceLevel) &&
                (!a.ShippingZoneId.HasValue || (zone != null && a.ShippingZoneId == zone.ZoneId)) &&
                (string.IsNullOrWhiteSpace(a.DestinationCountryCode) || string.Equals(a.DestinationCountryCode, destCountry, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(a.DestinationStateOrProvince) || (!string.IsNullOrWhiteSpace(destState) && string.Equals(a.DestinationStateOrProvince, destState.Trim(), StringComparison.OrdinalIgnoreCase))) &&
                (string.IsNullOrWhiteSpace(a.DestinationPostalCodePrefix) || (!string.IsNullOrWhiteSpace(destPostal) && destPostal.Trim().StartsWith(a.DestinationPostalCodePrefix, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(a =>
                (a.ClientId == clientId && clientId.HasValue ? 16 : 0) +
                (a.FacilityId == facilityId && facilityId.HasValue ? 8 : 0) +
                (a.ShippingZoneId.HasValue && zone != null && a.ShippingZoneId == zone.ZoneId ? 4 : 0) +
                (a.CarrierServiceId == service.Id ? 2 : 0) +
                (a.CarrierServiceLevel == service.ServiceLevel ? 1 : 0))
            .ThenByDescending(a => a.Version)
            .FirstOrDefault();
    }

    private static decimal ComputeAgreementAmount(CarrierRateAgreement agreement, CarrierRateResolutionRequest req)
    {
        var actualWeight = Math.Max(0m, req.WeightKg);
        var billableWeight = actualWeight;

        if (agreement.DimensionalWeightDivisor.HasValue &&
            agreement.DimensionalWeightDivisor.Value > 0m &&
            req.LengthCm.HasValue && req.WidthCm.HasValue && req.HeightCm.HasValue)
        {
            var dimWeight = (req.LengthCm.Value * req.WidthCm.Value * req.HeightCm.Value) / agreement.DimensionalWeightDivisor.Value;
            if (dimWeight > billableWeight)
                billableWeight = dimWeight;
        }

        if (agreement.WeightRoundingIncrement.HasValue && agreement.WeightRoundingIncrement.Value > 0m)
        {
            var step = agreement.WeightRoundingIncrement.Value;
            billableWeight = Math.Ceiling(billableWeight / step) * step;
        }

        decimal charge;
        if (agreement.RateModel == RateModelType.FlatFee)
        {
            charge = agreement.BaseRate;
        }
        else if (agreement.Tiers.Count > 0 && agreement.TierModel != PricingTierCalculationModel.FlatRate)
        {
            var matchedTier = agreement.Tiers
                .OrderBy(t => t.TierNumber)
                .FirstOrDefault(t => billableWeight >= t.LowerBound && (!t.UpperBound.HasValue || billableWeight <= t.UpperBound.Value));
            var rate = matchedTier?.Rate ?? agreement.BaseRate;
            charge = billableWeight * rate;
        }
        else
        {
            charge = billableWeight * agreement.BaseRate;
        }

        if (agreement.MinimumCharge.HasValue && charge < agreement.MinimumCharge.Value)
            charge = agreement.MinimumCharge.Value;

        return decimal.Round(charge, 2, MidpointRounding.AwayFromZero);
    }
}
