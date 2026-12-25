using Warehouse3PL.Domain.Common;

namespace Warehouse3PL.Domain.Entities.Analytics;

public enum MonitoringMetric
{
    StockAvailable = 0,
    ShipmentTransitHours = 1,
    SlaLateHours = 2,
    FreightVariancePercent = 3,
    DamagedStockPercent = 4,
    WorkforceUtilizationPercent = 5,
    ProfitabilityContributionMarginPercent = 6,
    ProfitabilityNetContributionAmount = 7,
    SpaceCubeUtilizationPercent = 8
}

public enum MonitoringComparison
{
    GreaterThan = 0,
    LessThan = 1,
    GreaterThanOrEqual = 2,
    LessThanOrEqual = 3
}

public enum MonitoringSeverity
{
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4
}

public enum MonitoringAlertStatus
{
    Active = 0,
    Acknowledged = 1,
    Resolved = 2,
    Dismissed = 3
}

public sealed class MonitoringRule : AuditableEntity<Guid>, ITenantEntity
{
    public MonitoringRule() { Id = Guid.NewGuid(); }
    public Guid ClientId { get; set; }
    public Guid FacilityId { get; set; }
    public string Name { get; set; } = "";
    public MonitoringMetric Metric { get; set; }
    public MonitoringComparison Comparison { get; set; }
    public decimal Threshold { get; set; }
    public MonitoringSeverity Severity { get; set; }
    public bool Enabled { get; set; } = true;

    // Phase 7.5.6: Versioning, unit/currency validation, effective dates, window/cooldown & evaluation freshness
    public int RuleVersion { get; set; } = 1;
    public string Category { get; set; } = "Operational";
    public string ThresholdUnit { get; set; } = "Units";
    public string? ThresholdCurrencyCode { get; set; }
    public DateTime? EffectiveFromUtc { get; set; }
    public DateTime? EffectiveToUtc { get; set; }
    public int EvaluationWindowDays { get; set; } = 366;
    public int CooldownMinutes { get; set; } = 0;
    public DateTime? LastEvaluatedAtUtc { get; set; }
    public DateTime? LastSuccessfulEvaluationAtUtc { get; set; }
    public string LastEvaluationStatus { get; set; } = "NotEvaluated";
    public string? LastEvaluationError { get; set; }
}

public sealed class MonitoringAlert : AuditableEntity<Guid>, ITenantEntity
{
    public MonitoringAlert() { Id = Guid.NewGuid(); }
    public Guid ClientId { get; set; }
    public Guid FacilityId { get; set; }
    public Guid RuleId { get; set; }
    public string EvidenceKey { get; set; } = "";
    public decimal ObservedValue { get; set; }
    public string Explanation { get; set; } = "";
    public MonitoringSeverity Severity { get; set; }
    public MonitoringAlertStatus Status { get; set; }
    public DateTime FirstObservedAtUtc { get; set; }
    public DateTime LastObservedAtUtc { get; set; }
    public Guid? AcknowledgedBy { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public string ResolutionNotes { get; set; } = "";

    // Phase 7.5.6: Immutable evaluation-time rule & evidence snapshot (never retroactively relabeled by rule edits!)
    public int RuleVersionSnapshot { get; set; } = 1;
    public string RuleNameSnapshot { get; set; } = "";
    public string MetricSnapshot { get; set; } = "";
    public string CategorySnapshot { get; set; } = "";
    public string ComparisonSnapshot { get; set; } = "";
    public decimal ThresholdSnapshot { get; set; }
    public string ThresholdUnitSnapshot { get; set; } = "";
    public string? CurrencyCodeSnapshot { get; set; }
    public string? FxProvenanceSnapshot { get; set; }
    public DateTime? EvidenceTimestampUtc { get; set; }
    public string EvidenceAvailabilityStatus { get; set; } = "Authoritative";
    public Guid? ResolvedBy { get; set; }
    public string? AcknowledgeNotes { get; set; }
    public Guid? DismissedBy { get; set; }
    public DateTime? DismissedAtUtc { get; set; }
    public string? DismissReason { get; set; }
    public int OccurrenceCount { get; set; } = 1;
    // P756-F03 & P756-F05: Immutable occurrence identity & explicit observation scope
    public int OccurrenceNumber { get; set; } = 1;
    public bool IsActiveOccurrence { get; set; } = true;
    public string ObservationScope { get; set; } = "ClientFacility";
}

public sealed class MonitoringAlertTransition : AuditableEntity<Guid>, ITenantEntity
{
    public MonitoringAlertTransition() { Id = Guid.NewGuid(); }
    public Guid AlertId { get; set; }
    public Guid RuleId { get; set; }
    public Guid ClientId { get; set; }
    public Guid FacilityId { get; set; }
    public int OccurrenceNumber { get; set; } = 1;
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = "";
    public string Action { get; set; } = "";
    public int RuleVersionSnapshot { get; set; } = 1;
    public decimal ThresholdSnapshot { get; set; }
    public decimal ObservedValueSnapshot { get; set; }
    public Guid? ActorUserId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class MonitoringEvaluationRun : AuditableEntity<Guid>, ITenantEntity
{
    public MonitoringEvaluationRun() { Id = Guid.NewGuid(); }
    public Guid ClientId { get; set; }
    public Guid FacilityId { get; set; }
    public Guid RuleId { get; set; }
    public string RuleNameSnapshot { get; set; } = "";
    public int RuleVersionSnapshot { get; set; } = 1;
    public string MetricSnapshot { get; set; } = "";
    public string CategorySnapshot { get; set; } = "";
    public string TriggerSource { get; set; } = "Manual";
    public DateTime StartedAtUtc { get; set; }
    public DateTime CompletedAtUtc { get; set; }
    public string Outcome { get; set; } = "EvaluatedNoAlerts";
    public int ObservationsCount { get; set; }
    public int BreachesCount { get; set; }
    public int AlertsCreatedCount { get; set; }
    public int AlertsUpdatedCount { get; set; }
    public int AlertsReopenedCount { get; set; }
    public int AlertsAutoResolvedCount { get; set; }
    public int DeduplicatedCount { get; set; }
    public int InsufficientEvidenceCount { get; set; }
    public string EvidenceBasis { get; set; } = "";
    public string? ErrorMessage { get; set; }
    public Guid? EvaluatedByUserId { get; set; }
}
