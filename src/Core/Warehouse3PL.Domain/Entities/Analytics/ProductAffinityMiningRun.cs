using Warehouse3PL.Domain.Common;

namespace Warehouse3PL.Domain.Entities.Analytics;

/// <summary>
/// Phase 7.5.2 (P752-F06): Immutable persisted provenance record for each Product Affinity mining run
/// (per FacilityId + ClientId scope). Preserves exact effective policy version, AlphaFdr, thresholds,
/// observation window, qualifying sample counts, statistical methodology, and run outcome
/// ("Succeeded", "InsufficientEvidence", "Failed").
/// </summary>
public class ProductAffinityMiningRun : AuditableEntity<Guid>, ITenantEntity
{
    public Guid MiningBatchId { get; set; }
    public Guid FacilityId { get; set; }
    public Guid ClientId { get; set; }

    public Guid? PolicyId { get; set; }
    public string PolicyName { get; set; } = "System Default Affinity Policy";
    public int PolicyVersion { get; set; } = 1;

    public DateTime WindowStartUtc { get; set; }
    public DateTime WindowEndUtc { get; set; }
    public int AnalysisWindowDays { get; set; } = 90;

    public decimal EffectiveAlphaFdr { get; set; } = 0.05m;
    public int MinOrderCount { get; set; } = 30;
    public int MinCoOccurrenceCount { get; set; } = 3;
    public decimal MinSupport { get; set; } = 0.01m;
    public decimal MinConfidence { get; set; } = 0.10m;
    public decimal MinLift { get; set; } = 1.10m;
    public decimal MinClusterLift { get; set; } = 1.25m;
    public int MaxClusterSize { get; set; } = 8;

    public int TotalQualifyingOrders { get; set; }
    public int CandidatePairsEvaluated { get; set; }
    public int SignificantPairsCount { get; set; }
    public int ClustersFormedCount { get; set; }

    /// <summary>
    /// "Succeeded", "InsufficientEvidence", or "Failed".
    /// </summary>
    public string OutcomeStatus { get; set; } = "Succeeded";
    public string? OutcomeReason { get; set; }
    public string MethodologyNote { get; set; } = string.Empty;

    public DateTime CalculatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// True when this run replaced the active persisted pairs/clusters for the (FacilityId, ClientId) scope.
    /// False when the run ended in InsufficientEvidence or Failed, preserving prior successful results as historical/stale.
    /// </summary>
    public bool IsPersistedAsActive { get; set; }

    public ProductAffinityMiningRun()
    {
        Id = Guid.NewGuid();
    }
}
