using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// Resolves dynamic carrier adapters from persisted CarrierMaster configuration (MDM-4.1).
/// Enforces MDM-5.2 boundary: ExternalConnector mode remains gated until MDM-5.2 authorization.
/// </summary>
public interface ICarrierAdapterFactory
{
    Task<IShippingCarrierService> GetAdapterAsync(
        string carrierCode,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default);

    IShippingCarrierService GetAdapter(CarrierMaster carrier);

    Task<bool> EnsureCarrierEligibleForOperationAsync(
        string carrierCode,
        CarrierServiceLevel? serviceLevel = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        bool requireLabelGeneration = false,
        CancellationToken cancellationToken = default);

    Task EnsureCarrierNotExternalGatedAsync(
        string carrierCode,
        CancellationToken cancellationToken = default);

    Task<CarrierRateResolutionResult> ResolveCarrierAndRateAsync(
        CarrierRateResolutionRequest request,
        CancellationToken cancellationToken = default);
}
