using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Models;

public sealed record CarrierServiceDto(
    Guid Id,
    Guid CarrierMasterId,
    string ServiceCode,
    string ServiceName,
    CarrierServiceLevel ServiceLevel,
    int TransitDaysMin,
    int TransitDaysMax,
    bool IsGuaranteed,
    decimal? MaxPackageWeightKg,
    decimal? MaxPackageLengthCm,
    string? CutoffTimeLocal,
    bool IsActive);

public sealed record CarrierMasterDto(
    Guid Id,
    string CarrierCode,
    string Name,
    string? CountryCode,
    Guid? FacilityId,
    Guid? ClientId,
    CarrierMode Mode,
    CarrierIntegrationMode IntegrationMode,
    string DefaultCurrencyCode,
    string? ScacCode,
    string? AccountNumber,
    string? TrackingUrlTemplate,
    CarrierMasterStatus Status,
    bool IsActive,
    bool SupportsLabelGeneration,
    bool SupportsRateShopping,
    bool SupportsTrackingWebhooks,
    long ConfigRevision,
    string? Notes,
    IReadOnlyList<CarrierServiceDto> Services);

public sealed record ShippingZoneRuleDto(
    Guid Id,
    Guid ShippingZoneId,
    string DestinationCountryCode,
    string? DestinationStateOrProvince,
    string? PostalCodePrefix,
    string? PostalCodeRangeStart,
    string? PostalCodeRangeEnd,
    string? DestinationCity,
    int Priority,
    bool IsActive);

public sealed record ShippingZoneDto(
    Guid Id,
    string ZoneCode,
    string Name,
    Guid? CarrierMasterId,
    string CountryCode,
    Guid? OriginFacilityId,
    ShippingZoneType ZoneType,
    int? DefaultTransitDays,
    bool IsActive,
    IReadOnlyList<ShippingZoneRuleDto> Rules);

public sealed record CarrierRateTierDto(
    Guid Id,
    int TierNumber,
    decimal LowerBound,
    decimal? UpperBound,
    decimal Rate);

public sealed record CarrierRateAgreementDto(
    Guid Id,
    string CarrierCode,
    Guid? CarrierMasterId,
    Guid? CarrierServiceId,
    Guid? ShippingZoneId,
    CarrierServiceLevel? CarrierServiceLevel,
    string AgreementCode,
    string Name,
    Guid? FacilityId,
    Guid? ClientId,
    string? ZoneOrLane,
    string? DestinationCountryCode,
    string? DestinationStateOrProvince,
    string? DestinationPostalCodePrefix,
    string? DestinationFacilityCode,
    RateModelType RateModel,
    PricingTierCalculationModel TierModel,
    decimal BaseRate,
    string UnitOfMeasure,
    decimal? MinimumCharge,
    decimal? DimensionalWeightDivisor,
    decimal? WeightRoundingIncrement,
    string Currency,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    bool IsActive,
    int Version,
    string? Notes,
    IReadOnlyList<CarrierRateTierDto> Tiers);

public sealed record ResolvedShippingZoneResult(
    Guid ZoneId,
    string ZoneCode,
    string ZoneName,
    ShippingZoneType ZoneType,
    int? DefaultTransitDays,
    Guid MatchedRuleId,
    int MatchScore);

public sealed record CarrierRateResolutionRequest(
    string? CarrierCode,
    Guid? FacilityId,
    Guid? ClientId,
    string DestinationCountryCode,
    string? DestinationStateOrProvince,
    string? DestinationPostalCode,
    string? DestinationCity,
    decimal WeightKg,
    decimal? LengthCm = null,
    decimal? WidthCm = null,
    decimal? HeightCm = null,
    CarrierServiceLevel? ServiceLevel = null,
    DateTime? EffectiveAtUtc = null,
    int? PieceCount = null);

public sealed record CarrierRateQuoteItem(
    Guid CarrierMasterId,
    string CarrierCode,
    string CarrierName,
    CarrierIntegrationMode IntegrationMode,
    Guid? CarrierServiceId,
    string ServiceCode,
    string ServiceName,
    CarrierServiceLevel ServiceLevel,
    Guid? ResolvedZoneId,
    string? ResolvedZoneCode,
    Guid? AgreementId,
    string? AgreementCode,
    decimal TotalAmount,
    string Currency,
    int EstimatedDeliveryDays,
    bool IsGuaranteed,
    bool IsSimulatedFallback);

public sealed record CarrierRateResolutionResult(
    ResolvedShippingZoneResult? ResolvedZone,
    IReadOnlyList<CarrierRateQuoteItem> Quotes);
