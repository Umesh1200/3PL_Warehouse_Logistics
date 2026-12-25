using Warehouse3PL.Application.Common.Models;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// Phase 7.5.5: Multi-Country Profitability, Client &amp; Service Contribution,
/// Activity Cost-to-Serve with Shared-Cost Conservation, Revenue/AR Reconciliation,
/// and Facility-Scoped Transactional Recalculation service.
/// </summary>
public interface IProfitabilityAnalyticsService
{
    Task<ProfitabilityOverviewDto> GetProfitabilityOverviewAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? requestedReportingCurrency = null,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default);

    Task<ClientServiceProfitabilityDto> GetClientServiceProfitabilityAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default);

    Task<CostToServeAnalysisDto> GetCostToServeAnalysisAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default);

    Task<ProfitabilityReconciliationDto> GetProfitabilityReconciliationAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default);

    Task<ProfitabilityRecalculationResultDto> RecalculateProfitabilityAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default);
}
