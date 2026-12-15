using Warehouse3PL.Domain.Entities.Analytics;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record MonitoringRuleRequest(
    Guid ClientId,
    Guid FacilityId,
    string Name,
    MonitoringMetric Metric,
    MonitoringComparison Comparison,
    decimal Threshold,
    MonitoringSeverity Severity,
    bool Enabled = true,
    string? ThresholdUnit = null,
    string? ThresholdCurrencyCode = null,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    int? EvaluationWindowDays = null,
    int? CooldownMinutes = null);

public sealed record MonitoringEvaluationResult(
    int Observations,
    int Breaches,
    int Created,
    int Reopened,
    string EvidenceBasis)
{
    public Guid EvaluationRunId { get; init; }
    public int Updated { get; init; }
    public int AutoResolved { get; init; }
    public int Deduplicated { get; init; }
    public int InsufficientEvidence { get; init; }
    public string Outcome { get; init; } = "EvaluatedNoAlerts";
    public DateTime StartedAtUtc { get; init; }
    public DateTime CompletedAtUtc { get; init; }
    public int RuleVersion { get; init; } = 1;
}

public sealed record MonitoringScopeEvaluationResult(
    Guid? FacilityId,
    Guid? ClientId,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    int ApplicableRulesCount,
    int SucceededRulesCount,
    int FailedRulesCount,
    int InsufficientEvidenceRulesCount,
    int SkippedOutOfWindowRulesCount,
    int AlertsCreatedCount,
    int AlertsUpdatedCount,
    int AlertsReopenedCount,
    int AlertsAutoResolvedCount,
    int DeduplicatedCount,
    string Outcome,
    IReadOnlyList<MonitoringEvaluationRun> Runs);

public sealed record MonitoringAlertPage(
    IReadOnlyList<MonitoringAlert> Items,
    int TotalCount,
    int PageNumber,
    int PageSize);

public sealed record MonitoringEvaluationRunPage(
    IReadOnlyList<MonitoringEvaluationRun> Items,
    int TotalCount,
    int PageNumber,
    int PageSize);

public sealed record MonitoringCategoryBreakdownDto(
    string Category,
    int ActiveCount,
    int AcknowledgedCount,
    int TotalCount);

public sealed record MonitoringFacilityBreakdownDto(
    Guid FacilityId,
    string FacilityCode,
    string FacilityName,
    int ActiveCount,
    int CriticalCount);

public sealed record MonitoringClientBreakdownDto(
    Guid ClientId,
    string ClientName,
    int ActiveCount,
    int CriticalCount);

public sealed record MonitoringTrendPointDto(
    DateTime DateUtc,
    int AlertsCreated,
    int AlertsResolved,
    int EvaluationRuns);

public sealed record MonitoringOverviewDto(
    Guid? FacilityId,
    string? FacilityCode,
    string? FacilityName,
    string? FacilityTimezone,
    string? CountryCode,
    string? FacilityLocalDate,
    Guid? ClientId,
    DateTime EvaluatedAtUtc,
    string EvaluationState,
    int ActiveAlertCount,
    int AcknowledgedAlertCount,
    int ResolvedAlertCount,
    int DismissedAlertCount,
    int TotalHistoricalAlertCount,
    int NewlyGenerated24hCount,
    int Acknowledged24hCount,
    int Resolved24hCount,
    int CriticalActiveCount,
    int HighActiveCount,
    int MediumActiveCount,
    int LowActiveCount,
    int TotalRuleCount,
    int EnabledRuleCount,
    int DisabledRuleCount,
    DateTime? LastSuccessfulEvaluationUtc,
    int FailedOrIncompleteEvaluationsCount,
    bool IsStale,
    string? StaleReason,
    bool ScheduledWorkerEnabled,
    bool NotificationChannelsProductionEnabled,
    IReadOnlyList<MonitoringCategoryBreakdownDto> CategoryBreakdown,
    IReadOnlyList<MonitoringFacilityBreakdownDto> FacilityBreakdown,
    IReadOnlyList<MonitoringClientBreakdownDto> ClientBreakdown,
    IReadOnlyList<MonitoringTrendPointDto> Trend,
    IReadOnlyList<string> HiddenRestrictedDomains)
{
    // P756-F04: Per-rule freshness & applicability completeness metrics
    public int ApplicableRuleCount { get; init; }
    public int OutOfWindowRuleCount { get; init; }
    public int StaleRuleCount { get; init; }
    public int UnevaluatedRuleCount { get; init; }
    public int FailedRuleCount { get; init; }
    public int PartiallyEvaluatedRuleCount { get; init; }
    public int FreshnessThresholdMinutes { get; init; } = 60;
}

public sealed record MonitoringAlertDetailDto(
    MonitoringAlert Alert,
    string? FacilityCode,
    string? FacilityName,
    string? FacilityTimezone,
    string? CountryCode,
    string? ClientName,
    int CurrentRuleVersion,
    decimal CurrentRuleThreshold,
    bool CurrentRuleEnabled,
    bool IsStaleEvidence,
    string StaleEvidenceReason,
    bool NotificationDispatchedExternally)
{
    public IReadOnlyList<MonitoringAlertTransition> Transitions { get; init; } = [];
    public int TotalOccurrencesForEvidence { get; init; } = 1;
}

public interface IMonitoringService
{
    Task<MonitoringRule> CreateRuleAsync(MonitoringRuleRequest request, CancellationToken ct = default);
    Task<MonitoringRule> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct = default);
    Task<MonitoringRule> UpdateRuleAsync(Guid id, MonitoringRuleRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<MonitoringRule>> GetRulesAsync(Guid? clientId, Guid? facilityId, CancellationToken ct = default);
    Task<MonitoringEvaluationResult> EvaluateAsync(Guid id, CancellationToken ct = default);
    Task<MonitoringScopeEvaluationResult> EvaluateScopeAsync(Guid? clientId, Guid? facilityId, CancellationToken ct = default);
    Task<MonitoringAlertPage> GetAlertsAsync(
        Guid? clientId,
        Guid? facilityId,
        int page,
        int size,
        CancellationToken ct = default,
        MonitoringAlertStatus? status = null,
        MonitoringSeverity? severity = null,
        string? category = null,
        Guid? ruleId = null,
        MonitoringMetric? metric = null);
    Task<MonitoringAlertDetailDto> GetAlertDetailAsync(Guid id, CancellationToken ct = default);
    Task<MonitoringAlert> TransitionAsync(Guid id, bool resolve, string notes, CancellationToken ct = default);
    Task<MonitoringAlert> ReopenAlertAsync(Guid id, string reason, CancellationToken ct = default);
    Task<MonitoringAlert> DismissAlertAsync(Guid id, string reason, CancellationToken ct = default);
    Task<MonitoringOverviewDto> GetOverviewAsync(Guid? clientId, Guid? facilityId, int windowDays = 30, CancellationToken ct = default);
    Task<MonitoringEvaluationRunPage> GetEvaluationHistoryAsync(
        Guid? clientId,
        Guid? facilityId,
        int page,
        int size,
        Guid? ruleId = null,
        string? outcome = null,
        CancellationToken ct = default);
}
