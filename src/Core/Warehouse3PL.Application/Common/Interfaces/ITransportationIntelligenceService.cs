using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// Phase 7.5.4: Facility/client-scoped Transportation Overview, Multi-Country SLA Intelligence,
/// Native-Currency Freight Cost &amp; Reconciliation Summary, and Authorized Recalculation service.
/// </summary>
public interface ITransportationIntelligenceService
{
    Task<TransportationOverviewDto> GetTransportationOverviewAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? carrierCode = null,
        CarrierServiceLevel? serviceLevel = null,
        CancellationToken cancellationToken = default);

    Task<TransportationFreightSummaryDto> GetTransportationFreightSummaryAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? carrierCode = null,
        CarrierServiceLevel? serviceLevel = null,
        string? requestedReportingCurrency = null,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default);

    Task<TransportationRecalculationResultDto> RecalculateTransportationAnalyticsAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default);
}
