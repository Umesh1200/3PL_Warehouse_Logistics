using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Domain service implementation for market-basket product affinity mining and co-locational slotting rules (Phase 6.3.7.3).
/// Invariants:
/// 1. Canonical Demand: Aggregated at canonical order level. Repeat lines/allocations of a SKU within an order count once.
/// 2. Tenant & Facility Isolation: Strictly partitioned by ClientId and FacilityId.
/// 3. Statistical Reliability: Low-volume and rare-pair noise rejected via sample size, co-occurrence, support, and lift gates.
/// 4. Read-Only Invariance: Recommendations and clusters are advisory; operational inventory balances remain untouched.
/// </summary>
public class ProductAffinityMiningService : IProductAffinityMiningService
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ICurrentUserContext _currentUserContext;
    private readonly ILogger<ProductAffinityMiningService> _logger;

    /// <summary>
    /// Optional deterministic coordination hook invoked immediately before acquiring the publication lock.
    /// Used by concurrency, mid-flight revocation, and failure-lifecycle regression tests.
    /// </summary>
    public Func<CancellationToken, Task>? BeforePublishHookAsync { get; set; }

    public ProductAffinityMiningService(
        IApplicationDbContext dbContext,
        ICurrentUserContext currentUserContext,
        ILogger<ProductAffinityMiningService> logger)
    {
        _dbContext = dbContext;
        _currentUserContext = currentUserContext;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ProductAffinityMiningResultDto> MineAffinityAsync(
        MineProductAffinityRequestDto request,
        CancellationToken cancellationToken = default)
    {
        // P752-F06: Validate manual parameter overrides strictly — reject invalid values instead of silently substituting.
        ValidateMiningOverrides(request);

        // P752-F05: Enforce active facility, active non-deleted client, and active unrevoked ClientFacilityAccess.
        await ValidateActiveFacilityClientRelationshipAsync(request.FacilityId, request.ClientId, cancellationToken);

        DateTime evalTime = (request.AsOfDateUtc ?? DateTime.UtcNow).ToUniversalTime();
        var miningBatchId = Guid.NewGuid();

        // 1. Resolve Policy or Defaults
        var policy = await ResolvePolicyAsync(request.FacilityId, request.ClientId, cancellationToken);
        int windowDays = request.AnalysisWindowDays ?? policy.AnalysisWindowDays;
        int minOrderCount = request.MinOrderCount ?? policy.MinOrderCount;
        int minCoOccurrenceCount = request.MinCoOccurrenceCount ?? policy.MinCoOccurrenceCount;
        decimal minSupport = request.MinSupport ?? policy.MinSupport;
        decimal minConfidence = request.MinConfidence ?? policy.MinConfidence;
        decimal minLift = request.MinLift ?? policy.MinLift;
        decimal minClusterLift = request.MinClusterLift ?? policy.MinClusterLift;
        int maxClusterSize = request.MaxClusterSize ?? policy.MaxClusterSize;
        decimal effectiveAlphaFdr = request.AlphaFdr ?? policy.AlphaFdr ?? 0.05m;
        if (effectiveAlphaFdr <= 0m || effectiveAlphaFdr >= 0.5m)
        {
            throw new ValidationException(nameof(request.AlphaFdr), $"Effective AlphaFdr ({effectiveAlphaFdr}) must be strictly between 0 and 0.5.");
        }

        DateTime windowEnd = (request.WindowEndUtc ?? policy.SeasonalEndDateUtc ?? evalTime).ToUniversalTime();
        DateTime windowStart = (request.WindowStartUtc ?? policy.SeasonalStartDateUtc ?? windowEnd.AddDays(-windowDays)).ToUniversalTime();
        if (windowStart >= windowEnd)
        {
            throw new ValidationException(nameof(request.WindowStartUtc), "Observation window start must be strictly earlier than window end.");
        }

        bool isPersistedPolicy = policy.Id != Guid.Empty &&
            await _dbContext.ProductAffinityPolicies.AsNoTracking().AnyAsync(p => p.Id == policy.Id, cancellationToken);
        string methodologyNote = $"Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square (df=1) and Benjamini-Yekutieli FDR control (α = {effectiveAlphaFdr:0.####}) — deterministic statistics, not trained ML. Statistical association does not imply causation.";

        _logger.LogInformation(
            "Starting product affinity mining for Facility {FacilityId}, Client {ClientId}. Window: {Start} to {End}",
            request.FacilityId, request.ClientId, windowStart, windowEnd);

        bool allowUnassigned = request.IncludeUnassignedFacilityOrders ?? policy.IncludeUnassignedFacilityOrders;

        try
        {
        // 2. Extract Canonical Outbound Orders
        // Strict facility isolation: only include request.FacilityId unless allowUnassigned is explicitly true
        var ordersQuery = _dbContext.OutboundOrders
            .AsNoTracking()
            .Where(o => o.ClientId == request.ClientId)
            .Where(o => o.FacilityId == request.FacilityId || (allowUnassigned && o.FacilityId == Guid.Empty))
            .Where(o => !o.IsDeleted)
            .Where(o => o.Status != OutboundOrderStatus.Draft && o.Status != OutboundOrderStatus.Cancelled)
            .Where(o => o.OrderDateUtc >= windowStart && o.OrderDateUtc <= windowEnd);

        int totalOrdersScanned = await ordersQuery.CountAsync(cancellationToken);
        var orderIds = await ordersQuery.Select(o => o.Id).ToListAsync(cancellationToken);

        // 3. Extract Canonical Order Lines with Positive Demand
        // Phase 7.5.2: Enforce strict item client ownership so cross-client SKUs can never contaminate a client's basket
        var clientCatalogItemIds = await _dbContext.Items
            .AsNoTracking()
            .Where(i => i.ClientId == request.ClientId && !i.IsDeleted)
            .Select(i => new { i.Id, i.Sku })
            .ToListAsync(cancellationToken);
        var catalogItems = clientCatalogItemIds.ToDictionary(i => i.Id, i => i.Sku);

        var orderLines = await _dbContext.OutboundOrderLines
            .AsNoTracking()
            .Where(l => orderIds.Contains(l.OutboundOrderId) && !l.IsDeleted && l.Status != OutboundOrderLineStatus.Cancelled)
            .Where(l => l.QuantityOrdered > 0 || l.QuantityAllocated > 0 || l.QuantityShipped > 0)
            .Select(l => new { l.OutboundOrderId, l.ItemId })
            .ToListAsync(cancellationToken);

        // Enforce strict tenant isolation: if catalog items exist for this client, exclude any foreign-client item IDs
        var foreignItemIds = orderLines.Select(l => l.ItemId).Distinct().Where(id => !catalogItems.ContainsKey(id)).ToList();
        HashSet<Guid> excludedForeignItemIds = [];
        if (foreignItemIds.Count > 0)
        {
            var foreignOwned = await _dbContext.Items
                .AsNoTracking()
                .Where(i => foreignItemIds.Contains(i.Id) && i.ClientId != request.ClientId)
                .Select(i => i.Id)
                .ToListAsync(cancellationToken);
            excludedForeignItemIds = foreignOwned.ToHashSet();
        }
        if (excludedForeignItemIds.Count > 0)
        {
            orderLines = orderLines.Where(l => !excludedForeignItemIds.Contains(l.ItemId)).ToList();
        }

        // Group into distinct SKU baskets per order (canonical deduplication)
        var baskets = orderLines
            .GroupBy(l => l.OutboundOrderId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).Distinct().ToList());

        int totalQualifyingOrders = baskets.Count;

        // 4. Sample Size Reliability Gate (Workstream 6.3.7.3.5 / 6.3.7.3.6 / P752-F06)
        if (totalQualifyingOrders < minOrderCount)
        {
            string insufficientMsg = $"Qualifying order sample size ({totalQualifyingOrders}) is below the required minimum ({minOrderCount}). Affinity mining aborted to prevent rare-pair noise.";
            _logger.LogWarning(
                "Affinity mining failed closed: Qualifying order count {Count} is below minimum threshold {MinCount}",
                totalQualifyingOrders, minOrderCount);

            // P752-F06-R01: Invoke optional coordination hook, revalidate active relationship at publication boundary,
            // fence against newer published runs, and record InsufficientEvidence without erasing prior published results.
            if (request.SaveMinedAffinity)
            {
                if (BeforePublishHookAsync != null)
                {
                    await BeforePublishHookAsync(cancellationToken);
                }

                await ExecuteWithScopeLockAsync(request.FacilityId, request.ClientId, async ct =>
                {
                    await ValidateActiveFacilityClientRelationshipAsync(request.FacilityId, request.ClientId, ct);

                    var currentActive = await _dbContext.ProductAffinityMiningRuns
                        .AsNoTracking()
                        .Where(r => r.FacilityId == request.FacilityId && r.ClientId == request.ClientId && r.IsPersistedAsActive)
                        .OrderByDescending(r => r.CalculatedAtUtc)
                        .ThenByDescending(r => r.Id)
                        .FirstOrDefaultAsync(ct);

                    bool isSuperseded = currentActive != null && evalTime < currentActive.CalculatedAtUtc;
                    _dbContext.ProductAffinityMiningRuns.Add(new ProductAffinityMiningRun
                    {
                        MiningBatchId = miningBatchId,
                        FacilityId = request.FacilityId,
                        ClientId = request.ClientId,
                        PolicyId = isPersistedPolicy ? policy.Id : null,
                        PolicyName = policy.Name,
                        PolicyVersion = policy.Version,
                        WindowStartUtc = windowStart,
                        WindowEndUtc = windowEnd,
                        AnalysisWindowDays = windowDays,
                        EffectiveAlphaFdr = effectiveAlphaFdr,
                        MinOrderCount = minOrderCount,
                        MinCoOccurrenceCount = minCoOccurrenceCount,
                        MinSupport = minSupport,
                        MinConfidence = minConfidence,
                        MinLift = minLift,
                        MinClusterLift = minClusterLift,
                        MaxClusterSize = maxClusterSize,
                        TotalQualifyingOrders = totalQualifyingOrders,
                        CandidatePairsEvaluated = 0,
                        SignificantPairsCount = 0,
                        ClustersFormedCount = 0,
                        OutcomeStatus = isSuperseded ? "SupersededObsolete" : "InsufficientEvidence",
                        OutcomeReason = isSuperseded
                            ? $"Obsolete insufficient-evidence calculation ({evalTime:O}) superseded by newer published run {currentActive!.MiningBatchId} ({currentActive.CalculatedAtUtc:O})."
                            : insufficientMsg,
                        MethodologyNote = methodologyNote,
                        CalculatedAtUtc = evalTime,
                        IsPersistedAsActive = false
                    });
                    await _dbContext.SaveChangesAsync(ct);
                }, cancellationToken);
            }

            return new ProductAffinityMiningResultDto
            {
                MiningBatchId = miningBatchId,
                FacilityId = request.FacilityId,
                ClientId = request.ClientId,
                EvaluatedAtUtc = evalTime,
                WindowStartUtc = windowStart,
                WindowEndUtc = windowEnd,
                TotalOrdersScanned = totalOrdersScanned,
                TotalQualifyingOrders = totalQualifyingOrders,
                TotalUniqueItems = 0,
                TotalCandidatePairs = 0,
                StatisticallySignificantPairsCount = 0,
                ClustersFormedCount = 0,
                SampleSizeSufficient = false,
                AlphaFdrUsed = effectiveAlphaFdr,
                MethodologyNote = methodologyNote,
                StatusMessage = insufficientMsg
            };
        }

        // 5. Item Marginal Frequencies
        var itemCounts = new Dictionary<Guid, int>();
        foreach (var basket in baskets.Values)
        {
            foreach (var itemId in basket)
            {
                itemCounts[itemId] = itemCounts.GetValueOrDefault(itemId) + 1;
            }
        }

        int totalUniqueItems = itemCounts.Count;

        // 5. Pre-Defined Eligible SKU Universe (Catalog Snapshot independent of analysis window outcomes)
        // Include any item that had demand in the window if not already in catalog dictionary
        var items = new Dictionary<Guid, string>(catalogItems);
        foreach (var id in itemCounts.Keys)
        {
            if (!items.ContainsKey(id))
            {
                items[id] = id.ToString();
            }
        }

        // 6. Pair Co-Occurrence Counting (Canonical Pair Ordering: ItemAId < ItemBId)
        var pairCounts = new Dictionary<(Guid, Guid), int>();
        foreach (var basket in baskets.Values)
        {
            if (basket.Count < 2) continue;

            for (int i = 0; i < basket.Count; i++)
            {
                for (int j = i + 1; j < basket.Count; j++)
                {
                    var a = basket[i];
                    var b = basket[j];
                    var pairKey = a.CompareTo(b) < 0 ? (a, b) : (b, a);
                    pairCounts[pairKey] = pairCounts.GetValueOrDefault(pairKey) + 1;
                }
            }
        }

        // Total tested hypothesis family: all distinct unordered pairs in the eligible SKU universe (M_total = |P_0|)
        // Use long arithmetic to prevent integer overflow when eligibleSkuCount > 46,340
        long eligibleSkuCount = items.Count;
        long mTotalLong = eligibleSkuCount >= 2
            ? Math.Max((eligibleSkuCount * (eligibleSkuCount - 1L)) / 2L, pairCounts.Count)
            : Math.Max(pairCounts.Count, 1L);
        int totalCandidatePairs = mTotalLong > int.MaxValue ? int.MaxValue : (int)mTotalLong;

        // 7. Calculate Statistical Metrics (Support, Confidence, Lift, Chi-Square)
        var calculatedPairs = new List<ProductAffinityPair>();

        foreach (var (pairKey, coCount) in pairCounts)
        {
            var itemAId = pairKey.Item1;
            var itemBId = pairKey.Item2;

            int cA = itemCounts[itemAId];
            int cB = itemCounts[itemBId];

            var stats = ComputePairStatistics(totalQualifyingOrders, cA, cB, coCount);

            var pairEntity = new ProductAffinityPair
            {
                ClientId = request.ClientId,
                FacilityId = request.FacilityId,
                MiningBatchId = miningBatchId,
                ItemAId = itemAId,
                ItemASku = items.GetValueOrDefault(itemAId, itemAId.ToString()),
                ItemBId = itemBId,
                ItemBSku = items.GetValueOrDefault(itemBId, itemBId.ToString()),
                TotalOrdersEvaluated = totalQualifyingOrders,
                ItemAOrderCount = stats.ItemAOrderCount,
                ItemBOrderCount = stats.ItemBOrderCount,
                CoOccurrenceCount = stats.CoOccurrenceCount,
                Support = stats.SupportAB,
                ItemASupport = stats.SupportA,
                ItemBSupport = stats.SupportB,
                ConfidenceAtoB = stats.ConfidenceAtoB,
                ConfidenceBtoA = stats.ConfidenceBtoA,
                MaxConfidence = stats.MaxConfidence,
                KulczynskiMeasure = stats.KulczynskiMeasure,
                Lift = stats.Lift,
                ChiSquareStatistic = stats.ChiSquareStatistic,
                MinExpectedCellFrequency = stats.MinExpectedCellFrequency,
                HasYatesCorrection = stats.HasYatesCorrection,
                PValue = stats.PValue,
                IsStatisticallySignificant = false, // Evaluated via FDR and hard gates below
                WindowStartUtc = windowStart,
                WindowEndUtc = windowEnd,
                CalculatedAtUtc = evalTime
            };

            calculatedPairs.Add(pairEntity);
        }

        // 8. Statistical Reliability Gating & Benjamini-Yekutieli False Discovery Rate (FDR) Control
        // Evaluates FDR under arbitrary dependence across the complete family of tested candidate pair hypotheses (M_total)
        var allTestedPairs = calculatedPairs
            .Where(p => p.PValue.HasValue)
            .OrderBy(p => p.PValue!.Value)
            .ToList();

        long mTotal = Math.Max(mTotalLong, allTestedPairs.Count);
        decimal alphaFdr = effectiveAlphaFdr;

        // Benjamini-Yekutieli harmonic series factor c(M) for arbitrary dependence
        decimal cM = 0m;
        if (mTotal <= 10000)
        {
            for (long i = 1; i <= mTotal; i++)
            {
                cM += 1.0m / i;
            }
        }
        else
        {
            cM = (decimal)(Math.Log(mTotal) + 0.5772156649015328606 + 1.0 / (2.0 * mTotal));
        }
        if (cM <= 0m) cM = 1.0m;

        int maxK = 0;
        for (int k = 1; k <= allTestedPairs.Count; k++)
        {
            decimal fdrThreshold = (k / ((decimal)mTotal * cM)) * alphaFdr;
            if (allTestedPairs[k - 1].PValue!.Value <= fdrThreshold)
            {
                maxK = k;
            }
        }

        // Phase 7.5.2: Respect configured policy alphaFdr (do not hardcode chi2 >= 3.841 when alphaFdr differs from 0.05)
        var fdrAccepted = new HashSet<ProductAffinityPair>(allTestedPairs.Take(maxK));
        foreach (var pair in calculatedPairs)
        {
            bool passesBusinessGates = pair.CoOccurrenceCount >= minCoOccurrenceCount &&
                                       pair.Support >= minSupport &&
                                       pair.Lift >= minLift &&
                                       pair.MaxConfidence >= minConfidence &&
                                       (pair.MinExpectedCellFrequency ?? 0m) >= 1.0m;

            bool passesAlphaGate = pair.PValue.HasValue && pair.PValue.Value <= alphaFdr;

            pair.IsStatisticallySignificant = fdrAccepted.Contains(pair) &&
                                              passesBusinessGates &&
                                              passesAlphaGate &&
                                              pair.ChiSquareStatistic.HasValue &&
                                              pair.ChiSquareStatistic.Value > 0m;
        }

        var significantPairs = calculatedPairs
            .Where(p => p.IsStatisticallySignificant)
            .OrderByDescending(p => p.Lift)
            .ThenByDescending(p => p.Support)
            .ThenBy(p => p.ItemASku)
            .ThenBy(p => p.ItemBSku)
            .ToList();

        // 8. Deterministic Product Affinity Clustering (Workstream 6.3.7.3.8)
        var clusterCandidates = significantPairs
            .Where(p => p.Lift >= minClusterLift)
            .ToList();

        var formedClusters = BuildDeterministicClusters(
            clusterCandidates, items, itemCounts, request.FacilityId, request.ClientId,
            miningBatchId, maxClusterSize, windowStart, windowEnd, evalTime);

        // 9. Persist Mined Models Atomically under Facility+Client Advisory Lock with Fencing & Revalidation (P752-F06-R01)
        bool supersededByNewerRun = false;
        Guid? supersedingBatchId = null;

        if (request.SaveMinedAffinity)
        {
            if (BeforePublishHookAsync != null)
            {
                await BeforePublishHookAsync(cancellationToken);
            }

            await ExecuteWithScopeLockAsync(request.FacilityId, request.ClientId, async ct =>
            {
                // Revalidate active facility/client business relationship right at the protected publication boundary
                await ValidateActiveFacilityClientRelationshipAsync(request.FacilityId, request.ClientId, ct);

                var currentActiveRuns = await _dbContext.ProductAffinityMiningRuns
                    .Where(r => r.FacilityId == request.FacilityId && r.ClientId == request.ClientId && r.IsPersistedAsActive)
                    .OrderByDescending(r => r.CalculatedAtUtc)
                    .ThenByDescending(r => r.Id)
                    .ToListAsync(ct);

                var currentActive = currentActiveRuns.FirstOrDefault();

                // Fencing: never allow an earlier-evaluated calculation to overwrite a newer published active run
                if (currentActive != null && evalTime < currentActive.CalculatedAtUtc)
                {
                    supersededByNewerRun = true;
                    supersedingBatchId = currentActive.MiningBatchId;
                    _dbContext.ProductAffinityMiningRuns.Add(new ProductAffinityMiningRun
                    {
                        MiningBatchId = miningBatchId,
                        FacilityId = request.FacilityId,
                        ClientId = request.ClientId,
                        PolicyId = isPersistedPolicy ? policy.Id : null,
                        PolicyName = policy.Name,
                        PolicyVersion = policy.Version,
                        WindowStartUtc = windowStart,
                        WindowEndUtc = windowEnd,
                        AnalysisWindowDays = windowDays,
                        EffectiveAlphaFdr = alphaFdr,
                        MinOrderCount = minOrderCount,
                        MinCoOccurrenceCount = minCoOccurrenceCount,
                        MinSupport = minSupport,
                        MinConfidence = minConfidence,
                        MinLift = minLift,
                        MinClusterLift = minClusterLift,
                        MaxClusterSize = maxClusterSize,
                        TotalQualifyingOrders = totalQualifyingOrders,
                        CandidatePairsEvaluated = totalCandidatePairs,
                        SignificantPairsCount = significantPairs.Count,
                        ClustersFormedCount = formedClusters.Count,
                        OutcomeStatus = "SupersededObsolete",
                        OutcomeReason = $"Obsolete calculation ({evalTime:O}) superseded by newer published run {currentActive.MiningBatchId} ({currentActive.CalculatedAtUtc:O}).",
                        MethodologyNote = methodologyNote,
                        CalculatedAtUtc = evalTime,
                        IsPersistedAsActive = false
                    });
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }

                // Strictly ONE authoritative active published run per (FacilityId, ClientId) scope
                foreach (var prev in currentActiveRuns)
                {
                    prev.IsPersistedAsActive = false;
                }

                // Remove previous affinity pairs and clusters for this facility & client atomically
                var oldPairs = await _dbContext.ProductAffinityPairs
                    .Where(p => p.FacilityId == request.FacilityId && p.ClientId == request.ClientId)
                    .ToListAsync(ct);
                _dbContext.ProductAffinityPairs.RemoveRange(oldPairs);

                var oldClusters = await _dbContext.ProductAffinityClusters
                    .Include(c => c.Members)
                    .Where(c => c.FacilityId == request.FacilityId && c.ClientId == request.ClientId)
                    .ToListAsync(ct);
                _dbContext.ProductAffinityClusters.RemoveRange(oldClusters);

                // Add new records and authoritative published run provenance
                await _dbContext.ProductAffinityPairs.AddRangeAsync(calculatedPairs, ct);
                await _dbContext.ProductAffinityClusters.AddRangeAsync(formedClusters, ct);
                _dbContext.ProductAffinityMiningRuns.Add(new ProductAffinityMiningRun
                {
                    MiningBatchId = miningBatchId,
                    FacilityId = request.FacilityId,
                    ClientId = request.ClientId,
                    PolicyId = isPersistedPolicy ? policy.Id : null,
                    PolicyName = policy.Name,
                    PolicyVersion = policy.Version,
                    WindowStartUtc = windowStart,
                    WindowEndUtc = windowEnd,
                    AnalysisWindowDays = windowDays,
                    EffectiveAlphaFdr = alphaFdr,
                    MinOrderCount = minOrderCount,
                    MinCoOccurrenceCount = minCoOccurrenceCount,
                    MinSupport = minSupport,
                    MinConfidence = minConfidence,
                    MinLift = minLift,
                    MinClusterLift = minClusterLift,
                    MaxClusterSize = maxClusterSize,
                    TotalQualifyingOrders = totalQualifyingOrders,
                    CandidatePairsEvaluated = totalCandidatePairs,
                    SignificantPairsCount = significantPairs.Count,
                    ClustersFormedCount = formedClusters.Count,
                    OutcomeStatus = "Succeeded",
                    OutcomeReason = null,
                    MethodologyNote = methodologyNote,
                    CalculatedAtUtc = evalTime,
                    IsPersistedAsActive = true
                });
                await _dbContext.SaveChangesAsync(ct);
            }, cancellationToken);
        }

        // 10. Map to DTOs
        var pairDtos = significantPairs.Select(MapPairToDto).ToList();
        var clusterDtos = formedClusters.Select(MapClusterToDto).ToList();

        return new ProductAffinityMiningResultDto
        {
            MiningBatchId = miningBatchId,
            FacilityId = request.FacilityId,
            ClientId = request.ClientId,
            EvaluatedAtUtc = evalTime,
            WindowStartUtc = windowStart,
            WindowEndUtc = windowEnd,
            TotalOrdersScanned = totalOrdersScanned,
            TotalQualifyingOrders = totalQualifyingOrders,
            TotalUniqueItems = totalUniqueItems,
            TotalCandidatePairs = totalCandidatePairs,
            StatisticallySignificantPairsCount = significantPairs.Count,
            ClustersFormedCount = formedClusters.Count,
            SampleSizeSufficient = true,
            StatusMessage = supersededByNewerRun
                ? $"Calculation superseded by newer published run {supersedingBatchId}; active published model was preserved."
                : $"Affinity mining completed successfully: {significantPairs.Count} significant pairs identified, {formedClusters.Count} co-location clusters formed.",
            AlphaFdrUsed = alphaFdr,
            MethodologyNote = methodologyNote,
            SignificantPairs = pairDtos,
            Clusters = clusterDtos
        };
        }
        catch (Exception ex) when (ex is not ValidationException && ex is not ForbiddenException && ex is not OperationCanceledException)
        {
            // P752-F06-R01: Record genuine execution failures as explicit Failed attempts while preserving prior published results.
            if (request.SaveMinedAffinity)
            {
                try
                {
                    if (_dbContext is DbContext efDb)
                    {
                        efDb.ChangeTracker.Clear();
                    }
                    string truncatedReason = ex.Message.Length > 480 ? ex.Message[..480] : ex.Message;
                    await ExecuteWithScopeLockAsync(request.FacilityId, request.ClientId, async ct =>
                    {
                        _dbContext.ProductAffinityMiningRuns.Add(new ProductAffinityMiningRun
                        {
                            MiningBatchId = miningBatchId,
                            FacilityId = request.FacilityId,
                            ClientId = request.ClientId,
                            PolicyId = isPersistedPolicy ? policy.Id : null,
                            PolicyName = policy.Name,
                            PolicyVersion = policy.Version,
                            WindowStartUtc = windowStart,
                            WindowEndUtc = windowEnd,
                            AnalysisWindowDays = windowDays,
                            EffectiveAlphaFdr = effectiveAlphaFdr,
                            MinOrderCount = minOrderCount,
                            MinCoOccurrenceCount = minCoOccurrenceCount,
                            MinSupport = minSupport,
                            MinConfidence = minConfidence,
                            MinLift = minLift,
                            MinClusterLift = minClusterLift,
                            MaxClusterSize = maxClusterSize,
                            TotalQualifyingOrders = 0,
                            CandidatePairsEvaluated = 0,
                            SignificantPairsCount = 0,
                            ClustersFormedCount = 0,
                            OutcomeStatus = "Failed",
                            OutcomeReason = truncatedReason,
                            MethodologyNote = methodologyNote,
                            CalculatedAtUtc = evalTime,
                            IsPersistedAsActive = false
                        });
                        await _dbContext.SaveChangesAsync(ct);
                    }, CancellationToken.None);
                }
                catch (Exception recordEx)
                {
                    _logger.LogError(recordEx, "Failed to persist Failed affinity mining run audit record for Facility {FacilityId}, Client {ClientId}.", request.FacilityId, request.ClientId);
                }
            }
            throw;
        }
    }

    public async Task<ProductAffinityPairsPageDto> GetAffinityPairsPageAsync(
        Guid facilityId,
        Guid? clientId = null,
        decimal? minSupport = null,
        decimal? minConfidence = null,
        decimal? minLift = null,
        bool onlySignificant = false,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        int safePage = Math.Max(1, page);
        int safePageSize = Math.Clamp(pageSize, 1, 100);
        var policy = await ResolvePolicyAsync(facilityId, clientId, cancellationToken);
        var policyDto = MapPolicyToDto(policy);
        decimal activePolicyAlpha = policy.AlphaFdr ?? 0.05m;

        // P752-F05: Unconditionally resolve active authorized client set (active facility + active non-deleted client + active unrevoked ClientFacilityAccess).
        var activeClientIds = await GetActiveAuthorizedClientIdsAsync(facilityId, cancellationToken);
        List<Guid> scopedClientIds;

        if (clientId.HasValue && clientId.Value != Guid.Empty)
        {
            if (!activeClientIds.Contains(clientId.Value))
            {
                throw new ForbiddenException($"Client '{clientId.Value}' does not have an active, unrevoked relationship with active facility '{facilityId}'.");
            }
            scopedClientIds = [clientId.Value];
        }
        else
        {
            scopedClientIds = activeClientIds;
        }

        // Fail closed unconditionally when no active authorized clients exist — NEVER leak revoked/inactive historical rows.
        if (scopedClientIds.Count == 0)
        {
            return new ProductAffinityPairsPageDto
            {
                FacilityId = facilityId,
                ClientId = clientId,
                Items = [],
                TotalCount = 0,
                Page = safePage,
                PageSize = safePageSize,
                EffectivePolicy = policyDto,
                LastMinedAtUtc = null,
                TotalQualifyingOrders = 0,
                IsInsufficientEvidence = true,
                InsufficientEvidenceReason = "No active authorized client relationships exist for this facility scope.",
                MethodologyNote = $"Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square (df=1) and Benjamini-Yekutieli FDR control (active policy α = {activePolicyAlpha:0.####}) — deterministic statistics, not trained ML.",
                LastRunStatus = "NeverRun",
                ActivePolicyAlphaFdr = activePolicyAlpha,
                ClientRunProvenances = []
            };
        }

        var query = _dbContext.ProductAffinityPairs
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId && scopedClientIds.Contains(p.ClientId));

        // Compute unfiltered freshness & sample metadata for this scope
        var metaSummary = await query
            .GroupBy(_ => 1)
            .Select(g => new
            {
                LastMinedAtUtc = (DateTime?)g.Max(p => p.CalculatedAtUtc),
                MaxOrders = g.Max(p => p.TotalOrdersEvaluated),
                TotalScopePairs = g.Count()
            })
            .FirstOrDefaultAsync(cancellationToken);

        var runMeta = await BuildRunProvenanceSummaryAsync(facilityId, clientId, scopedClientIds, activePolicyAlpha, cancellationToken);

        if (onlySignificant)
            query = query.Where(p => p.IsStatisticallySignificant);
        if (minSupport.HasValue)
            query = query.Where(p => p.Support >= minSupport.Value);
        if (minConfidence.HasValue)
            query = query.Where(p => p.MaxConfidence >= minConfidence.Value);
        if (minLift.HasValue)
            query = query.Where(p => p.Lift >= minLift.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(p => p.ItemASku.ToLower().Contains(term) || p.ItemBSku.ToLower().Contains(term));
        }

        int totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(p => p.IsStatisticallySignificant)
            .ThenByDescending(p => p.Lift)
            .ThenByDescending(p => p.Support)
            .ThenBy(p => p.ItemASku)
            .ThenBy(p => p.ItemBSku)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(cancellationToken);

        int qualifyingOrders = runMeta.PersistedRun?.TotalQualifyingOrders ?? metaSummary?.MaxOrders ?? 0;
        DateTime? lastMinedAtUtc = runMeta.PersistedRun?.CalculatedAtUtc ?? metaSummary?.LastMinedAtUtc;
        bool hasPersistedData = metaSummary != null || runMeta.PersistedRun != null;
        bool insufficient = !hasPersistedData || qualifyingOrders < (runMeta.PersistedRun?.MinOrderCount ?? policy.MinOrderCount);
        string? insufficientReason = !hasPersistedData
            ? (runMeta.LatestRun?.OutcomeStatus == "InsufficientEvidence"
                ? runMeta.LatestRun.OutcomeReason
                : $"No persisted product affinity mining results exist for this scope. At least {policy.MinOrderCount} qualifying orders per client are required before statistically significant pairs can be mined.")
            : (qualifyingOrders < (runMeta.PersistedRun?.MinOrderCount ?? policy.MinOrderCount)
                ? $"Insufficient order history: {qualifyingOrders} qualifying orders evaluated, below policy minimum of {runMeta.PersistedRun?.MinOrderCount ?? policy.MinOrderCount}."
                : null);

        return new ProductAffinityPairsPageDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            Items = rows.Select(MapPairToDto).ToList(),
            TotalCount = totalCount,
            Page = safePage,
            PageSize = safePageSize,
            EffectivePolicy = policyDto,
            LastMinedAtUtc = lastMinedAtUtc,
            TotalQualifyingOrders = qualifyingOrders,
            IsInsufficientEvidence = insufficient,
            InsufficientEvidenceReason = insufficientReason,
            MethodologyNote = runMeta.MethodologyNote,
            LastRunStatus = runMeta.LastRunStatus,
            LastRunCalculatedAtUtc = runMeta.LastRunCalculatedAtUtc,
            LastRunOutcomeReason = runMeta.LastRunOutcomeReason,
            IsStale = runMeta.IsStale,
            StaleReason = runMeta.StaleReason,
            PersistedAlphaFdr = runMeta.PersistedAlphaFdr,
            ActivePolicyAlphaFdr = activePolicyAlpha,
            PersistedRunProvenance = runMeta.PersistedRun,
            ClientRunProvenances = runMeta.ClientProvenances
        };
    }

    public async Task<ProductAffinityClustersResponseDto> GetAffinityClustersWithMetaAsync(
        Guid facilityId,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var policy = await ResolvePolicyAsync(facilityId, clientId, cancellationToken);
        var policyDto = MapPolicyToDto(policy);
        decimal activePolicyAlpha = policy.AlphaFdr ?? 0.05m;

        // P752-F05: Unconditionally resolve active authorized client set.
        var activeClientIds = await GetActiveAuthorizedClientIdsAsync(facilityId, cancellationToken);
        List<Guid> scopedClientIds;

        if (clientId.HasValue && clientId.Value != Guid.Empty)
        {
            if (!activeClientIds.Contains(clientId.Value))
            {
                throw new ForbiddenException($"Client '{clientId.Value}' does not have an active, unrevoked relationship with active facility '{facilityId}'.");
            }
            scopedClientIds = [clientId.Value];
        }
        else
        {
            scopedClientIds = activeClientIds;
        }

        // Fail closed unconditionally when no active authorized clients exist.
        if (scopedClientIds.Count == 0)
        {
            return new ProductAffinityClustersResponseDto
            {
                FacilityId = facilityId,
                ClientId = clientId,
                Clusters = [],
                EffectivePolicy = policyDto,
                LastMinedAtUtc = null,
                TotalQualifyingOrders = 0,
                IsInsufficientEvidence = true,
                InsufficientEvidenceReason = "No active authorized client relationships exist for this facility scope.",
                MethodologyNote = $"Deterministic union-find co-location clusters (max size {policy.MaxClusterSize}, min cluster lift {policy.MinClusterLift:0.##}, active policy BY-FDR α = {activePolicyAlpha:0.####}). Advisory co-location recommendations only; statistical association does not imply causation.",
                LastRunStatus = "NeverRun",
                ActivePolicyAlphaFdr = activePolicyAlpha,
                ClientRunProvenances = []
            };
        }

        var clusterQuery = _dbContext.ProductAffinityClusters
            .AsNoTracking()
            .Include(c => c.Members)
            .Where(c => c.FacilityId == facilityId && scopedClientIds.Contains(c.ClientId));

        var pairQuery = _dbContext.ProductAffinityPairs
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId && scopedClientIds.Contains(p.ClientId));

        var clusters = await clusterQuery
            .OrderByDescending(c => c.AverageLift)
            .ThenBy(c => c.ClusterCode)
            .ToListAsync(cancellationToken);

        var metaSummary = await pairQuery
            .GroupBy(_ => 1)
            .Select(g => new
            {
                LastMinedAtUtc = (DateTime?)g.Max(p => p.CalculatedAtUtc),
                MaxOrders = g.Max(p => p.TotalOrdersEvaluated)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var runMeta = await BuildRunProvenanceSummaryAsync(facilityId, clientId, scopedClientIds, activePolicyAlpha, cancellationToken);

        int qualifyingOrders = runMeta.PersistedRun?.TotalQualifyingOrders ?? metaSummary?.MaxOrders ?? 0;
        DateTime? lastMinedAtUtc = runMeta.PersistedRun?.CalculatedAtUtc ?? metaSummary?.LastMinedAtUtc;
        bool hasPersistedData = metaSummary != null || runMeta.PersistedRun != null;
        bool insufficient = !hasPersistedData || qualifyingOrders < (runMeta.PersistedRun?.MinOrderCount ?? policy.MinOrderCount);
        string? insufficientReason = !hasPersistedData
            ? (runMeta.LatestRun?.OutcomeStatus == "InsufficientEvidence"
                ? runMeta.LatestRun.OutcomeReason
                : $"No persisted product affinity clusters exist for this scope. Run authorized affinity mining once at least {policy.MinOrderCount} qualifying orders are available.")
            : (qualifyingOrders < (runMeta.PersistedRun?.MinOrderCount ?? policy.MinOrderCount)
                ? $"Insufficient order history: {qualifyingOrders} qualifying orders evaluated, below policy minimum of {runMeta.PersistedRun?.MinOrderCount ?? policy.MinOrderCount}."
                : null);

        string clusterMethodology = runMeta.PersistedRun != null
            ? $"Deterministic union-find co-location clusters (max size {runMeta.PersistedRun.MaxClusterSize}, min cluster lift {runMeta.PersistedRun.MinClusterLift:0.##}, persisted BY-FDR α = {runMeta.PersistedRun.EffectiveAlphaFdr:0.####}). Advisory co-location recommendations only; statistical association does not imply causation."
            : (runMeta.ClientProvenances.Count > 1
                ? "Independent per-client deterministic union-find co-location clusters (see ClientRunProvenances for each client's persisted BY-FDR α and observation window). Advisory co-location recommendations only."
                : $"Deterministic union-find co-location clusters (max size {policy.MaxClusterSize}, min cluster lift {policy.MinClusterLift:0.##}, active policy BY-FDR α = {activePolicyAlpha:0.####}). Advisory co-location recommendations only; statistical association does not imply causation.");

        return new ProductAffinityClustersResponseDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            Clusters = clusters.Select(MapClusterToDto).ToList(),
            EffectivePolicy = policyDto,
            LastMinedAtUtc = lastMinedAtUtc,
            TotalQualifyingOrders = qualifyingOrders,
            IsInsufficientEvidence = insufficient,
            InsufficientEvidenceReason = insufficientReason,
            MethodologyNote = clusterMethodology,
            LastRunStatus = runMeta.LastRunStatus,
            LastRunCalculatedAtUtc = runMeta.LastRunCalculatedAtUtc,
            LastRunOutcomeReason = runMeta.LastRunOutcomeReason,
            IsStale = runMeta.IsStale,
            StaleReason = runMeta.StaleReason,
            PersistedAlphaFdr = runMeta.PersistedAlphaFdr,
            ActivePolicyAlphaFdr = activePolicyAlpha,
            PersistedRunProvenance = runMeta.PersistedRun,
            ClientRunProvenances = runMeta.ClientProvenances
        };
    }

    private static void ValidateMiningOverrides(MineProductAffinityRequestDto request)
    {
        if (request.AnalysisWindowDays.HasValue && (request.AnalysisWindowDays.Value < 1 || request.AnalysisWindowDays.Value > 3650))
            throw new ValidationException(nameof(request.AnalysisWindowDays), "AnalysisWindowDays must be between 1 and 3650.");
        if (request.MinOrderCount.HasValue && (request.MinOrderCount.Value < 1 || request.MinOrderCount.Value > 1_000_000))
            throw new ValidationException(nameof(request.MinOrderCount), "MinOrderCount must be between 1 and 1,000,000.");
        if (request.MinCoOccurrenceCount.HasValue && (request.MinCoOccurrenceCount.Value < 1 || request.MinCoOccurrenceCount.Value > 1_000_000))
            throw new ValidationException(nameof(request.MinCoOccurrenceCount), "MinCoOccurrenceCount must be between 1 and 1,000,000.");
        if (request.MinSupport.HasValue && (request.MinSupport.Value < 0m || request.MinSupport.Value > 1m))
            throw new ValidationException(nameof(request.MinSupport), "MinSupport must be between 0 and 1.");
        if (request.MinConfidence.HasValue && (request.MinConfidence.Value < 0m || request.MinConfidence.Value > 1m))
            throw new ValidationException(nameof(request.MinConfidence), "MinConfidence must be between 0 and 1.");
        if (request.MinLift.HasValue && (request.MinLift.Value <= 0m || request.MinLift.Value > 1000m))
            throw new ValidationException(nameof(request.MinLift), "MinLift must be strictly greater than 0 and at most 1000.");
        if (request.MinClusterLift.HasValue && (request.MinClusterLift.Value < 1.0m || request.MinClusterLift.Value > 1000m))
            throw new ValidationException(nameof(request.MinClusterLift), "MinClusterLift must be at least 1.0 and at most 1000.");
        if (request.MaxClusterSize.HasValue && (request.MaxClusterSize.Value < 2 || request.MaxClusterSize.Value > 100))
            throw new ValidationException(nameof(request.MaxClusterSize), "MaxClusterSize must be between 2 and 100.");
        if (request.AlphaFdr.HasValue && (request.AlphaFdr.Value <= 0m || request.AlphaFdr.Value >= 0.5m))
            throw new ValidationException(nameof(request.AlphaFdr), "AlphaFdr must be strictly between 0 and 0.5 (e.g., 0.01 or 0.05).");
        if (request.WindowStartUtc.HasValue && request.WindowEndUtc.HasValue && request.WindowStartUtc.Value >= request.WindowEndUtc.Value)
            throw new ValidationException(nameof(request.WindowStartUtc), "WindowStartUtc must be strictly earlier than WindowEndUtc.");
    }

    private async Task<List<Guid>> GetActiveAuthorizedClientIdsAsync(Guid facilityId, CancellationToken ct)
    {
        bool facilityActive = await _dbContext.Facilities
            .AsNoTracking()
            .AnyAsync(f => f.Id == facilityId && f.IsActive && !f.IsDeleted, ct);
        if (!facilityActive)
        {
            return [];
        }

        return await (
            from a in _dbContext.ClientFacilityAccesses.AsNoTracking()
            join c in _dbContext.Clients.AsNoTracking() on a.ClientId equals c.Id
            where a.FacilityId == facilityId
                  && a.Status == FacilityAccessStatus.Active
                  && a.RevokedAtUtc == null
                  && !c.IsDeleted
                  && c.Status == ClientStatus.Active
            select a.ClientId)
            .Distinct()
            .ToListAsync(ct);
    }

    private async Task ValidateActiveFacilityClientRelationshipAsync(Guid facilityId, Guid clientId, CancellationToken ct)
    {
        if (facilityId == Guid.Empty || clientId == Guid.Empty)
        {
            throw new ValidationException("Scope", "Valid FacilityId and ClientId are required for product affinity mining.");
        }

        bool facilityActive = await _dbContext.Facilities
            .AsNoTracking()
            .AnyAsync(f => f.Id == facilityId && f.IsActive && !f.IsDeleted, ct);
        if (!facilityActive)
        {
            throw new ForbiddenException($"Facility '{facilityId}' is inactive or does not exist.");
        }

        bool clientActive = await _dbContext.Clients
            .AsNoTracking()
            .AnyAsync(c => c.Id == clientId && !c.IsDeleted && c.Status == ClientStatus.Active, ct);
        if (!clientActive)
        {
            throw new ForbiddenException($"Client '{clientId}' is inactive, deleted, or does not exist.");
        }

        bool hasActiveAccess = await _dbContext.ClientFacilityAccesses
            .AsNoTracking()
            .AnyAsync(a => a.FacilityId == facilityId
                           && a.ClientId == clientId
                           && a.Status == FacilityAccessStatus.Active
                           && a.RevokedAtUtc == null, ct);
        if (!hasActiveAccess)
        {
            throw new ForbiddenException($"Client '{clientId}' does not have an active, unrevoked relationship with facility '{facilityId}'.");
        }
    }

    private async Task ExecuteWithScopeLockAsync(Guid facilityId, Guid clientId, Func<CancellationToken, Task> action, CancellationToken ct)
    {
        if (_dbContext is DbContext efDb && efDb.Database.IsRelational())
        {
            bool isPostgres = efDb.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
            var existingTx = efDb.Database.CurrentTransaction;
            if (existingTx == null)
            {
                var strategy = efDb.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async () =>
                {
                    await using var tx = await efDb.Database.BeginTransactionAsync(ct);
                    if (isPostgres)
                    {
                        string lockKey = $"affinity_mine:{facilityId:N}:{clientId:N}";
                        await efDb.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))", ct);
                    }
                    await action(ct);
                    await tx.CommitAsync(ct);
                });
                return;
            }
            if (isPostgres)
            {
                string lockKey = $"affinity_mine:{facilityId:N}:{clientId:N}";
                await efDb.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))", ct);
            }
            await action(ct);
            return;
        }

        await action(ct);
    }

    private async Task<(
        ProductAffinityMiningRunProvenanceDto? PersistedRun,
        ProductAffinityMiningRun? LatestRun,
        List<ProductAffinityMiningRunProvenanceDto> ClientProvenances,
        string LastRunStatus,
        DateTime? LastRunCalculatedAtUtc,
        string? LastRunOutcomeReason,
        bool IsStale,
        string? StaleReason,
        decimal? PersistedAlphaFdr,
        string MethodologyNote)> BuildRunProvenanceSummaryAsync(
        Guid facilityId,
        Guid? explicitClientId,
        List<Guid> scopedClientIds,
        decimal activePolicyAlpha,
        CancellationToken ct)
    {
        var runs = await _dbContext.ProductAffinityMiningRuns
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && scopedClientIds.Contains(r.ClientId))
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.CalculatedAtUtc)
            .ThenByDescending(r => r.Id)
            .ToListAsync(ct);

        var clientProvenances = new List<ProductAffinityMiningRunProvenanceDto>();
        foreach (var grp in runs.GroupBy(r => r.ClientId))
        {
            // P752-F06-R01: Authoritative published run is identified strictly by IsPersistedAsActive == true,
            // never inferred merely from latest timestamp. Ignore SupersededObsolete when checking latest valid attempt.
            var persistedForClient = grp.FirstOrDefault(r => r.IsPersistedAsActive);
            var latestForClient = grp.FirstOrDefault(r => !string.Equals(r.OutcomeStatus, "SupersededObsolete", StringComparison.OrdinalIgnoreCase))
                ?? grp.First();
            var clientPolicy = await ResolvePolicyAsync(facilityId, grp.Key, ct);
            decimal clientActiveAlpha = clientPolicy.AlphaFdr ?? 0.05m;

            bool clientStale = false;
            string? clientStaleReason = null;
            if (persistedForClient != null && latestForClient.Id != persistedForClient.Id && !latestForClient.IsPersistedAsActive)
            {
                clientStale = true;
                clientStaleReason = $"Latest mining attempt ({latestForClient.CalculatedAtUtc:yyyy-MM-dd HH:mm} UTC) ended with {latestForClient.OutcomeStatus}: {latestForClient.OutcomeReason ?? "see run log"}. Displaying historical results from {persistedForClient.CalculatedAtUtc:yyyy-MM-dd HH:mm} UTC.";
            }
            else if (persistedForClient != null && persistedForClient.EffectiveAlphaFdr != clientActiveAlpha)
            {
                clientStale = true;
                clientStaleReason = $"Active policy BY-FDR α ({clientActiveAlpha:0.####}) differs from persisted run α ({persistedForClient.EffectiveAlphaFdr:0.####}). Re-mine to apply current policy.";
            }

            var basis = persistedForClient ?? latestForClient;
            clientProvenances.Add(new ProductAffinityMiningRunProvenanceDto
            {
                RunId = basis.Id,
                MiningBatchId = basis.MiningBatchId,
                FacilityId = basis.FacilityId,
                ClientId = basis.ClientId,
                PolicyId = basis.PolicyId,
                PolicyName = basis.PolicyName,
                PolicyVersion = basis.PolicyVersion,
                WindowStartUtc = basis.WindowStartUtc,
                WindowEndUtc = basis.WindowEndUtc,
                AnalysisWindowDays = basis.AnalysisWindowDays,
                EffectiveAlphaFdr = basis.EffectiveAlphaFdr,
                MinOrderCount = basis.MinOrderCount,
                MinCoOccurrenceCount = basis.MinCoOccurrenceCount,
                MinSupport = basis.MinSupport,
                MinConfidence = basis.MinConfidence,
                MinLift = basis.MinLift,
                MinClusterLift = basis.MinClusterLift,
                MaxClusterSize = basis.MaxClusterSize,
                TotalQualifyingOrders = basis.TotalQualifyingOrders,
                CandidatePairsEvaluated = basis.CandidatePairsEvaluated,
                SignificantPairsCount = basis.SignificantPairsCount,
                ClustersFormedCount = basis.ClustersFormedCount,
                OutcomeStatus = latestForClient.OutcomeStatus,
                OutcomeReason = latestForClient.OutcomeReason,
                MethodologyNote = basis.MethodologyNote,
                CalculatedAtUtc = basis.CalculatedAtUtc,
                IsPersistedAsActive = persistedForClient != null,
                ActivePolicyAlphaFdr = clientActiveAlpha,
                IsStale = clientStale,
                StaleReason = clientStaleReason
            });
        }

        var latestOverall = runs.FirstOrDefault(r => !string.Equals(r.OutcomeStatus, "SupersededObsolete", StringComparison.OrdinalIgnoreCase))
            ?? runs.FirstOrDefault();
        var singleClientProv = explicitClientId.HasValue
            ? clientProvenances.FirstOrDefault(p => p.ClientId == explicitClientId.Value)
            : (clientProvenances.Count == 1 ? clientProvenances[0] : null);

        bool anyStale = clientProvenances.Any(p => p.IsStale);
        string? staleReason = singleClientProv?.StaleReason
            ?? clientProvenances.FirstOrDefault(p => p.IsStale)?.StaleReason;

        decimal? persistedAlpha = singleClientProv != null && singleClientProv.IsPersistedAsActive
            ? singleClientProv.EffectiveAlphaFdr
            : (clientProvenances.Where(p => p.IsPersistedAsActive).Select(p => p.EffectiveAlphaFdr).Distinct().Count() == 1
                ? clientProvenances.First(p => p.IsPersistedAsActive).EffectiveAlphaFdr
                : null);

        string methodologyNote;
        if (singleClientProv != null)
        {
            methodologyNote = singleClientProv.MethodologyNote;
        }
        else if (clientProvenances.Count > 1)
        {
            methodologyNote = "Independent per-client Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square (df=1) and Benjamini-Yekutieli FDR control — see ClientRunProvenances for each client's exact persisted α and observation window. Statistical association does not imply causation.";
        }
        else
        {
            methodologyNote = $"Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square (df=1) and Benjamini-Yekutieli FDR control (active policy α = {activePolicyAlpha:0.####}) — deterministic statistics, not trained ML. Statistical association does not imply causation.";
        }

        return (
            PersistedRun: singleClientProv != null && singleClientProv.IsPersistedAsActive ? singleClientProv : null,
            LatestRun: latestOverall,
            ClientProvenances: clientProvenances,
            LastRunStatus: latestOverall?.OutcomeStatus ?? "NeverRun",
            LastRunCalculatedAtUtc: latestOverall?.CalculatedAtUtc,
            LastRunOutcomeReason: latestOverall?.OutcomeReason,
            IsStale: anyStale,
            StaleReason: staleReason,
            PersistedAlphaFdr: persistedAlpha,
            MethodologyNote: methodologyNote);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProductAffinityPairDto>> GetSignificantPairsAsync(
        Guid facilityId,
        Guid clientId,
        decimal? minLift = null,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.ProductAffinityPairs
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId && p.ClientId == clientId && p.IsStatisticallySignificant);

        if (minLift.HasValue)
        {
            query = query.Where(p => p.Lift >= minLift.Value);
        }

        var pairs = await query
            .OrderByDescending(p => p.Lift)
            .ThenByDescending(p => p.Support)
            .ThenBy(p => p.ItemASku)
            .ThenBy(p => p.ItemBSku)
            .ToListAsync(cancellationToken);

        return pairs.Select(MapPairToDto).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProductAffinityClusterDto>> GetClustersAsync(
        Guid facilityId,
        Guid clientId,
        CancellationToken cancellationToken = default)
    {
        var clusters = await _dbContext.ProductAffinityClusters
            .AsNoTracking()
            .Include(c => c.Members)
            .Where(c => c.FacilityId == facilityId && c.ClientId == clientId)
            .OrderBy(c => c.ClusterCode)
            .ToListAsync(cancellationToken);

        return clusters.Select(MapClusterToDto).ToList();
    }

    /// <inheritdoc />
    public async Task<ProductAffinityClusterDto?> GetClusterForItemAsync(
        Guid facilityId,
        Guid clientId,
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        var cluster = await _dbContext.ProductAffinityClusters
            .AsNoTracking()
            .Include(c => c.Members)
            .FirstOrDefaultAsync(c => c.FacilityId == facilityId &&
                                      c.ClientId == clientId &&
                                      c.Members.Any(m => m.ItemId == itemId),
                                 cancellationToken);

        return cluster != null ? MapClusterToDto(cluster) : null;
    }

    /// <inheritdoc />
    public async Task<ProductAffinityPolicyDto> GetPolicyAsync(
        Guid facilityId,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var policy = await ResolvePolicyAsync(facilityId, clientId, cancellationToken);
        return MapPolicyToDto(policy);
    }

    /// <inheritdoc />
    public async Task<ProductAffinityPolicyDto> SavePolicyAsync(
        ProductAffinityPolicyDto dto,
        CancellationToken cancellationToken = default)
    {
        var existing = await _dbContext.ProductAffinityPolicies
            .FirstOrDefaultAsync(p => p.Id == dto.Id, cancellationToken);

        if (existing == null)
        {
            existing = new ProductAffinityPolicy
            {
                Id = dto.Id != Guid.Empty ? dto.Id : Guid.NewGuid(),
                FacilityId = dto.FacilityId,
                ClientId = dto.ClientId,
                Name = dto.Name,
                Description = dto.Description,
                AnalysisWindowDays = dto.AnalysisWindowDays,
                MinOrderCount = dto.MinOrderCount,
                MinCoOccurrenceCount = dto.MinCoOccurrenceCount,
                MinSupport = dto.MinSupport,
                MinConfidence = dto.MinConfidence,
                MinLift = dto.MinLift,
                MinClusterLift = dto.MinClusterLift,
                MaxClusterSize = dto.MaxClusterSize,
                WeightProductAffinity = dto.WeightProductAffinity,
                IncludeUnassignedFacilityOrders = dto.IncludeUnassignedFacilityOrders,
                SeasonalStartDateUtc = dto.SeasonalStartDateUtc,
                SeasonalEndDateUtc = dto.SeasonalEndDateUtc,
                IsActive = dto.IsActive,
                Version = dto.Version,
                AlphaFdr = dto.AlphaFdr > 0m && dto.AlphaFdr < 0.5m ? dto.AlphaFdr : 0.05m
            };
            await _dbContext.ProductAffinityPolicies.AddAsync(existing, cancellationToken);
        }
        else
        {
            existing.Name = dto.Name;
            existing.Description = dto.Description;
            existing.AnalysisWindowDays = dto.AnalysisWindowDays;
            existing.MinOrderCount = dto.MinOrderCount;
            existing.MinCoOccurrenceCount = dto.MinCoOccurrenceCount;
            existing.MinSupport = dto.MinSupport;
            existing.MinConfidence = dto.MinConfidence;
            existing.MinLift = dto.MinLift;
            existing.MinClusterLift = dto.MinClusterLift;
            existing.MaxClusterSize = dto.MaxClusterSize;
            existing.WeightProductAffinity = dto.WeightProductAffinity;
            existing.IncludeUnassignedFacilityOrders = dto.IncludeUnassignedFacilityOrders;
            existing.SeasonalStartDateUtc = dto.SeasonalStartDateUtc;
            existing.SeasonalEndDateUtc = dto.SeasonalEndDateUtc;
            existing.IsActive = dto.IsActive;
            existing.AlphaFdr = dto.AlphaFdr > 0m && dto.AlphaFdr < 0.5m ? dto.AlphaFdr : (existing.AlphaFdr ?? 0.05m);
            existing.Version += 1;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return MapPolicyToDto(existing);
    }

    #region Private Helper Methods

    private async Task<ProductAffinityPolicy> ResolvePolicyAsync(
        Guid facilityId,
        Guid? clientId,
        CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        // 1. Specific facility + client
        if (clientId.HasValue)
        {
            var clientPolicy = await _dbContext.ProductAffinityPolicies
                .AsNoTracking()
                .Where(p => p.FacilityId == facilityId &&
                            p.ClientId == clientId.Value &&
                            p.IsActive &&
                            (!p.SeasonalStartDateUtc.HasValue || p.SeasonalStartDateUtc.Value <= nowUtc) &&
                            (!p.SeasonalEndDateUtc.HasValue || p.SeasonalEndDateUtc.Value >= nowUtc))
                .OrderByDescending(p => p.Version)
                .FirstOrDefaultAsync(cancellationToken);

            if (clientPolicy != null) return clientPolicy;
        }

        // 2. Facility default
        var facilityPolicy = await _dbContext.ProductAffinityPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        p.ClientId == null &&
                        p.IsActive &&
                        (!p.SeasonalStartDateUtc.HasValue || p.SeasonalStartDateUtc.Value <= nowUtc) &&
                        (!p.SeasonalEndDateUtc.HasValue || p.SeasonalEndDateUtc.Value >= nowUtc))
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken);

        if (facilityPolicy != null) return facilityPolicy;

        // 3. System Default
        return new ProductAffinityPolicy
        {
            FacilityId = facilityId,
            ClientId = clientId,
            Name = "System Default Product Affinity Policy"
        };
    }

    private static List<ProductAffinityCluster> BuildDeterministicClusters(
        IReadOnlyList<ProductAffinityPair> candidatePairs,
        IReadOnlyDictionary<Guid, string> items,
        IReadOnlyDictionary<Guid, int> itemPickCounts,
        Guid facilityId,
        Guid clientId,
        Guid miningBatchId,
        int maxClusterSize,
        DateTime windowStart,
        DateTime windowEnd,
        DateTime evalTime)
    {
        var clusters = new List<List<Guid>>();
        var itemClusterMap = new Dictionary<Guid, int>();

        // Greedily build connected components with size limit
        foreach (var pair in candidatePairs)
        {
            var a = pair.ItemAId;
            var b = pair.ItemBId;

            bool aHasCluster = itemClusterMap.TryGetValue(a, out int cAIdx);
            bool bHasCluster = itemClusterMap.TryGetValue(b, out int cBIdx);

            if (!aHasCluster && !bHasCluster)
            {
                // Create new cluster
                var newCluster = new List<Guid> { a, b };
                int idx = clusters.Count;
                clusters.Add(newCluster);
                itemClusterMap[a] = idx;
                itemClusterMap[b] = idx;
            }
            else if (aHasCluster && !bHasCluster)
            {
                if (clusters[cAIdx].Count < maxClusterSize)
                {
                    clusters[cAIdx].Add(b);
                    itemClusterMap[b] = cAIdx;
                }
            }
            else if (!aHasCluster && bHasCluster)
            {
                if (clusters[cBIdx].Count < maxClusterSize)
                {
                    clusters[cBIdx].Add(a);
                    itemClusterMap[a] = cBIdx;
                }
            }
            else if (aHasCluster && bHasCluster && cAIdx != cBIdx)
            {
                // Both in different clusters: merge if combined size permits
                if (clusters[cAIdx].Count + clusters[cBIdx].Count <= maxClusterSize)
                {
                    var clusterToMerge = clusters[cBIdx];
                    foreach (var item in clusterToMerge)
                    {
                        clusters[cAIdx].Add(item);
                        itemClusterMap[item] = cAIdx;
                    }
                    clusterToMerge.Clear(); // Empty merged cluster
                }
            }
        }

        // Filter non-empty clusters and sort deterministically
        var validClusters = clusters
            .Where(c => c.Count >= 2)
            .OrderByDescending(c => c.Count)
            .ThenBy(c => items.GetValueOrDefault(c.First(), string.Empty))
            .ToList();

        var result = new List<ProductAffinityCluster>();
        int clusterCounter = 1;

        foreach (var memberIds in validClusters)
        {
            var distinctMemberIds = memberIds.Distinct().ToList();

            // Find within-cluster lift connectivity for each member
            var memberWithinLifts = new Dictionary<Guid, List<decimal>>();
            foreach (var m in distinctMemberIds)
            {
                memberWithinLifts[m] = new List<decimal>();
            }

            var clusterPairs = candidatePairs
                .Where(p => distinctMemberIds.Contains(p.ItemAId) && distinctMemberIds.Contains(p.ItemBId))
                .ToList();

            foreach (var cp in clusterPairs)
            {
                memberWithinLifts[cp.ItemAId].Add(cp.Lift);
                memberWithinLifts[cp.ItemBId].Add(cp.Lift);
            }

            // Identify Anchor Item:
            // 1. Highest sum of within-cluster lift
            // 2. Highest total order/pick frequency
            // 3. Lexicographical SKU string
            var anchorItemId = distinctMemberIds
                .OrderByDescending(m => memberWithinLifts[m].Sum())
                .ThenByDescending(m => itemPickCounts.GetValueOrDefault(m, 0))
                .ThenBy(m => items.GetValueOrDefault(m, string.Empty))
                .First();

            decimal avgClusterLift = clusterPairs.Count > 0
                ? Math.Round(clusterPairs.Average(cp => cp.Lift), 4)
                : 1.0m;
            decimal maxClusterLift = clusterPairs.Count > 0
                ? clusterPairs.Max(cp => cp.Lift)
                : 1.0m;

            var clusterEntity = new ProductAffinityCluster
            {
                ClientId = clientId,
                FacilityId = facilityId,
                MiningBatchId = miningBatchId,
                ClusterCode = $"PAC-{clusterCounter:D3}",
                PrimaryAnchorItemId = anchorItemId,
                PrimaryAnchorSku = items.GetValueOrDefault(anchorItemId, anchorItemId.ToString()),
                ItemCount = distinctMemberIds.Count,
                AverageLift = avgClusterLift,
                MaxLift = maxClusterLift,
                WindowStartUtc = windowStart,
                WindowEndUtc = windowEnd,
                CalculatedAtUtc = evalTime
            };

            foreach (var mId in distinctMemberIds)
            {
                var lifts = memberWithinLifts[mId];
                clusterEntity.Members.Add(new ProductAffinityClusterMember
                {
                    ClusterId = clusterEntity.Id,
                    ItemId = mId,
                    Sku = items.GetValueOrDefault(mId, mId.ToString()),
                    IsAnchor = mId == anchorItemId,
                    WithinClusterDegree = lifts.Count,
                    AverageWithinClusterLift = lifts.Count > 0 ? Math.Round(lifts.Average(), 4) : 0m
                });
            }

            result.Add(clusterEntity);
            clusterCounter++;
        }

        return result;
    }

    private static ProductAffinityPairDto MapPairToDto(ProductAffinityPair p) => new()
    {
        Id = p.Id,
        ClientId = p.ClientId,
        FacilityId = p.FacilityId,
        MiningBatchId = p.MiningBatchId,
        ItemAId = p.ItemAId,
        ItemASku = p.ItemASku,
        ItemBId = p.ItemBId,
        ItemBSku = p.ItemBSku,
        TotalOrdersEvaluated = p.TotalOrdersEvaluated,
        ItemAOrderCount = p.ItemAOrderCount,
        ItemBOrderCount = p.ItemBOrderCount,
        CoOccurrenceCount = p.CoOccurrenceCount,
        Support = p.Support,
        ItemASupport = p.ItemASupport,
        ItemBSupport = p.ItemBSupport,
        ConfidenceAtoB = p.ConfidenceAtoB,
        ConfidenceBtoA = p.ConfidenceBtoA,
        MaxConfidence = p.MaxConfidence,
        KulczynskiMeasure = p.KulczynskiMeasure,
        Lift = p.Lift,
        ChiSquareStatistic = p.ChiSquareStatistic,
        MinExpectedCellFrequency = p.MinExpectedCellFrequency,
        HasYatesCorrection = p.HasYatesCorrection,
        PValue = p.PValue,
        IsStatisticallySignificant = p.IsStatisticallySignificant,
        WindowStartUtc = p.WindowStartUtc,
        WindowEndUtc = p.WindowEndUtc,
        CalculatedAtUtc = p.CalculatedAtUtc
    };

    private static ProductAffinityClusterDto MapClusterToDto(ProductAffinityCluster c) => new()
    {
        Id = c.Id,
        ClientId = c.ClientId,
        FacilityId = c.FacilityId,
        MiningBatchId = c.MiningBatchId,
        ClusterCode = c.ClusterCode,
        PrimaryAnchorItemId = c.PrimaryAnchorItemId,
        PrimaryAnchorSku = c.PrimaryAnchorSku,
        ItemCount = c.ItemCount,
        AverageLift = c.AverageLift,
        MaxLift = c.MaxLift,
        WindowStartUtc = c.WindowStartUtc,
        WindowEndUtc = c.WindowEndUtc,
        CalculatedAtUtc = c.CalculatedAtUtc,
        Members = c.Members.Select(m => new ProductAffinityClusterMemberDto
        {
            Id = m.Id,
            ClusterId = m.ClusterId,
            ItemId = m.ItemId,
            Sku = m.Sku,
            IsAnchor = m.IsAnchor,
            WithinClusterDegree = m.WithinClusterDegree,
            AverageWithinClusterLift = m.AverageWithinClusterLift
        }).ToList()
    };

    private static ProductAffinityPolicyDto MapPolicyToDto(ProductAffinityPolicy p) => new()
    {
        Id = p.Id,
        FacilityId = p.FacilityId,
        ClientId = p.ClientId,
        Name = p.Name,
        Description = p.Description,
        AnalysisWindowDays = p.AnalysisWindowDays,
        MinOrderCount = p.MinOrderCount,
        MinCoOccurrenceCount = p.MinCoOccurrenceCount,
        MinSupport = p.MinSupport,
        MinConfidence = p.MinConfidence,
        MinLift = p.MinLift,
        MinClusterLift = p.MinClusterLift,
        MaxClusterSize = p.MaxClusterSize,
        WeightProductAffinity = p.WeightProductAffinity,
        IncludeUnassignedFacilityOrders = p.IncludeUnassignedFacilityOrders,
        SeasonalStartDateUtc = p.SeasonalStartDateUtc,
        SeasonalEndDateUtc = p.SeasonalEndDateUtc,
        IsActive = p.IsActive,
        Version = p.Version,
        AlphaFdr = p.AlphaFdr ?? 0.05m
    };

    /// <summary>
    /// Computes contingency table metrics, expected frequencies, chi-square statistic, and directional p-value.
    /// Under directional hypothesis H0: OR &lt;= 1.0 vs H1: OR &gt; 1.0, non-positive association (Lift &lt;= 1.0),
    /// zero co-occurrence (C = 0), or Cochran sparsity (minExpected &lt; 1.0) returns p-value 1.0 and chi-square 0.0.
    /// </summary>
    public static PairContingencyStatistics ComputePairStatistics(
        int totalOrders,
        int itemAOrderCount,
        int itemBOrderCount,
        int coOccurrenceCount)
    {
        decimal n = totalOrders;
        int cA = itemAOrderCount;
        int cB = itemBOrderCount;
        int coCount = coOccurrenceCount;

        decimal suppA = n > 0 ? Math.Round(cA / n, 4) : 0m;
        decimal suppB = n > 0 ? Math.Round(cB / n, 4) : 0m;
        decimal suppAB = n > 0 ? Math.Round(coCount / n, 4) : 0m;

        decimal confAtoB = cA > 0 ? Math.Round((decimal)coCount / cA, 4) : 0m;
        decimal confBtoA = cB > 0 ? Math.Round((decimal)coCount / cB, 4) : 0m;
        decimal maxConf = Math.Max(confAtoB, confBtoA);
        decimal kulc = Math.Round(0.5m * (confAtoB + confBtoA), 4);

        decimal lift = (cA > 0 && cB > 0 && n > 0)
            ? Math.Round((coCount * n) / (decimal)(cA * cB), 4)
            : 0m;

        // 2x2 Contingency Table Counts
        decimal n11 = coCount;
        decimal n10 = cA - coCount;
        decimal n01 = cB - coCount;
        decimal n00 = n - cA - cB + coCount;

        // Expected cell counts under independence H0
        decimal e11 = n > 0 ? (cA * (decimal)cB) / n : 0m;
        decimal e10 = n > 0 ? (cA * (n - cB)) / n : 0m;
        decimal e01 = n > 0 ? ((n - cA) * (decimal)cB) / n : 0m;
        decimal e00 = n > 0 ? ((n - cA) * (n - cB)) / n : 0m;
        decimal minExpected = Math.Min(Math.Min(e11, e10), Math.Min(e01, e00));

        // Directional Hypothesis Testing for Positive Association:
        // H0: OR(A, B) <= 1.0 (Lift <= 1.0) vs. H1: OR(A, B) > 1.0 (Lift > 1.0)
        decimal denominator = (decimal)cA * (n - cA) * cB * (n - cB);
        decimal? chiSquare = null;
        bool hasYates = false;
        decimal pValue = 1.0m;
        bool isPositive = false;

        if (denominator > 0 && minExpected >= 1.0m)
        {
            decimal crossDiff = (n11 * n00) - (n10 * n01);
            if (crossDiff > 0m) // Positive association direction (Lift > 1.0)
            {
                isPositive = true;
                if (minExpected < 5.0m)
                {
                    hasYates = true;
                    decimal correctedDiff = Math.Max(0m, crossDiff - (n / 2.0m));
                    if (correctedDiff > 0m)
                    {
                        decimal numerator = n * correctedDiff * correctedDiff;
                        chiSquare = Math.Round(numerator / denominator, 4);
                    }
                    else
                    {
                        chiSquare = 0m;
                    }
                }
                else
                {
                    decimal numerator = n * crossDiff * crossDiff;
                    chiSquare = Math.Round(numerator / denominator, 4);
                }

                if (chiSquare.HasValue && chiSquare.Value > 0m)
                {
                    double chiVal = (double)chiSquare.Value;
                    double z = Math.Sqrt(chiVal);
                    double p = Erfc(z / Math.Sqrt(2.0));
                    pValue = (decimal)Math.Round(p, 6);
                }
                else
                {
                    pValue = 1.0m;
                }
            }
            else
            {
                // Non-positive association (Lift <= 1.0): H0 cannot be rejected in favor of positive affinity
                chiSquare = 0m;
                pValue = 1.0m;
            }
        }
        else
        {
            // Degenerate table or Cochran sparsity (minExpected < 1.0 or zero margin): fails closed
            chiSquare = 0m;
            pValue = 1.0m;
        }

        return new PairContingencyStatistics
        {
            TotalOrders = totalOrders,
            ItemAOrderCount = cA,
            ItemBOrderCount = cB,
            CoOccurrenceCount = coCount,
            SupportA = suppA,
            SupportB = suppB,
            SupportAB = suppAB,
            ConfidenceAtoB = confAtoB,
            ConfidenceBtoA = confBtoA,
            MaxConfidence = maxConf,
            KulczynskiMeasure = kulc,
            Lift = lift,
            ChiSquareStatistic = chiSquare,
            MinExpectedCellFrequency = Math.Round(minExpected, 4),
            HasYatesCorrection = hasYates,
            PValue = pValue,
            IsDirectionallyPositive = isPositive
        };
    }

    /// <summary>
    /// Complementary error function approximation with maximal error &lt; 1.5e-7 (Abramowitz &amp; Stegun 7.1.26).
    /// Used to compute p-values for Chi-Square distribution with df = 1: p = erfc(sqrt(chi2 / 2)).
    /// </summary>
    private static double Erfc(double x)
    {
        if (x < 0) return 2.0 - Erfc(-x);
        double t = 1.0 / (1.0 + 0.3275911 * x);
        double poly = t * (0.254829592 + t * (-0.284496736 + t * (1.421413741 + t * (-1.453152027 + t * 1.061405429))));
        return poly * Math.Exp(-x * x);
    }

    #endregion
}
