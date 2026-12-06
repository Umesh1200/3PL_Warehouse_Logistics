using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record CreateCarrierMasterRequest(
    string CarrierCode,
    string Name,
    CarrierMode Mode = CarrierMode.Parcel,
    CarrierIntegrationMode IntegrationMode = CarrierIntegrationMode.Simulated,
    string DefaultCurrencyCode = "USD",
    string? CountryCode = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    string? ScacCode = null,
    string? AccountNumber = null,
    string? TrackingUrlTemplate = null,
    bool SupportsLabelGeneration = true,
    bool SupportsRateShopping = true,
    bool SupportsTrackingWebhooks = false,
    string? Notes = null);

public sealed record UpdateCarrierMasterRequest(
    string Name,
    CarrierMode Mode,
    CarrierIntegrationMode IntegrationMode,
    string DefaultCurrencyCode,
    string? CountryCode,
    Guid? FacilityId,
    Guid? ClientId,
    string? ScacCode,
    string? AccountNumber,
    string? TrackingUrlTemplate,
    bool SupportsLabelGeneration,
    bool SupportsRateShopping,
    bool SupportsTrackingWebhooks,
    string? Notes);

public sealed record UpsertCarrierServiceRequest(
    string ServiceCode,
    string ServiceName,
    CarrierServiceLevel ServiceLevel,
    int TransitDaysMin = 1,
    int TransitDaysMax = 3,
    bool IsGuaranteed = false,
    decimal? MaxPackageWeightKg = null,
    decimal? MaxPackageLengthCm = null,
    string? CutoffTimeLocal = null);

public sealed record CreateShippingZoneRequest(
    string ZoneCode,
    string Name,
    string CountryCode,
    ShippingZoneType ZoneType = ShippingZoneType.Domestic,
    Guid? CarrierMasterId = null,
    Guid? OriginFacilityId = null,
    int? DefaultTransitDays = null);

public sealed record UpdateShippingZoneRequest(
    string Name,
    ShippingZoneType ZoneType,
    int? DefaultTransitDays);

public sealed record CreateShippingZoneRuleRequest(
    string DestinationCountryCode,
    string? DestinationStateOrProvince = null,
    string? PostalCodePrefix = null,
    string? PostalCodeRangeStart = null,
    string? PostalCodeRangeEnd = null,
    string? DestinationCity = null,
    int Priority = 100);

public sealed record CarrierRateTierInput(
    int TierNumber,
    decimal LowerBound,
    decimal? UpperBound,
    decimal Rate);

public sealed record CreateCarrierRateAgreementRequest(
    string CarrierCode,
    string AgreementCode,
    string Name,
    decimal BaseRate,
    string Currency = "USD",
    string UnitOfMeasure = "KG",
    RateModelType RateModel = RateModelType.PerUnit,
    PricingTierCalculationModel TierModel = PricingTierCalculationModel.FlatRate,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    CarrierServiceLevel? CarrierServiceLevel = null,
    Guid? CarrierMasterId = null,
    Guid? CarrierServiceId = null,
    Guid? ShippingZoneId = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    string? ZoneOrLane = null,
    string? DestinationCountryCode = null,
    string? DestinationStateOrProvince = null,
    string? DestinationPostalCodePrefix = null,
    string? DestinationFacilityCode = null,
    decimal? MinimumCharge = null,
    decimal? DimensionalWeightDivisor = null,
    decimal? WeightRoundingIncrement = null,
    string? Notes = null,
    IReadOnlyList<CarrierRateTierInput>? Tiers = null);

public interface ICarrierMasterService
{
    Task<IReadOnlyList<CarrierMasterDto>> GetCarriersAsync(
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CarrierMasterStatus? status = null,
        bool? isActive = null,
        string? searchTerm = null,
        CancellationToken cancellationToken = default);

    Task<CarrierMasterDto?> GetCarrierByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CarrierMasterDto> CreateCarrierAsync(CreateCarrierMasterRequest request, CancellationToken cancellationToken = default);
    Task<CarrierMasterDto> UpdateCarrierAsync(Guid id, UpdateCarrierMasterRequest request, CancellationToken cancellationToken = default);
    Task<CarrierMasterDto> ActivateCarrierAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CarrierMasterDto> SuspendCarrierAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);
    Task<CarrierMasterDto> RetireCarrierAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);

    Task<CarrierServiceDto> AddServiceAsync(Guid carrierId, UpsertCarrierServiceRequest request, CancellationToken cancellationToken = default);
    Task<CarrierServiceDto> UpdateServiceAsync(Guid carrierId, Guid serviceId, UpsertCarrierServiceRequest request, CancellationToken cancellationToken = default);
    Task<CarrierServiceDto> SetServiceStatusAsync(Guid carrierId, Guid serviceId, bool isActive, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ShippingZoneDto>> GetZonesAsync(
        string? countryCode = null,
        Guid? carrierMasterId = null,
        Guid? originFacilityId = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default);

    Task<ShippingZoneDto?> GetZoneByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ShippingZoneDto> CreateZoneAsync(CreateShippingZoneRequest request, CancellationToken cancellationToken = default);
    Task<ShippingZoneDto> UpdateZoneAsync(Guid id, UpdateShippingZoneRequest request, CancellationToken cancellationToken = default);
    Task<ShippingZoneDto> SetZoneStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken = default);
    Task<ShippingZoneRuleDto> AddZoneRuleAsync(Guid zoneId, CreateShippingZoneRuleRequest request, CancellationToken cancellationToken = default);
    Task RemoveZoneRuleAsync(Guid zoneId, Guid ruleId, CancellationToken cancellationToken = default);

    Task<ResolvedShippingZoneResult?> ResolveZoneAsync(
        string destinationCountryCode,
        string? stateOrProvince = null,
        string? postalCode = null,
        string? city = null,
        Guid? carrierMasterId = null,
        Guid? originFacilityId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CarrierRateAgreementDto>> GetRateAgreementsAsync(
        string? carrierCode = null,
        Guid? carrierMasterId = null,
        Guid? clientId = null,
        Guid? facilityId = null,
        bool? isActive = null,
        DateTime? effectiveAtUtc = null,
        CancellationToken cancellationToken = default);

    Task<CarrierRateAgreementDto?> GetRateAgreementByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CarrierRateAgreementDto> CreateRateAgreementAsync(CreateCarrierRateAgreementRequest request, CancellationToken cancellationToken = default);
    Task<CarrierRateAgreementDto> SetRateAgreementStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken = default);
}
