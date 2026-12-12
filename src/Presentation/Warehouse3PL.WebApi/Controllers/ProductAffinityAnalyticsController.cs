using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

/// <summary>
/// Phase 7.5.2: DB-authoritative Product Affinity &amp; Co-Location Clustering API.
/// Exposes persisted mined pairs, deterministic clusters, effective policy, and authorized manual mining.
/// Enforces strict client tenant isolation — never mines or exposes cross-client order baskets.
/// </summary>
[Authorize]
[Tags("Analytics - Product Affinity & Co-Location Clustering")]
[Route("api/v1/analytics/affinity")]
public class ProductAffinityAnalyticsController : BaseApiController
{
    private readonly IProductAffinityMiningService _affinityService;
    private readonly IApplicationDbContext _dbContext;
    private readonly AnalyticsAuthorization _auth;

    public ProductAffinityAnalyticsController(
        IProductAffinityMiningService affinityService,
        IApplicationDbContext dbContext,
        AnalyticsAuthorization auth)
    {
        _affinityService = affinityService ?? throw new ArgumentNullException(nameof(affinityService));
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
    }

    [HttpGet("facility/{facilityId}/pairs")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(ProductAffinityPairsPageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAffinityPairs(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId = null,
        [FromQuery] decimal? minSupport = null,
        [FromQuery] decimal? minConfidence = null,
        [FromQuery] decimal? minLift = null,
        [FromQuery] bool onlySignificant = false,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.SlottingView],
            facilityId,
            clientId,
            allowClient: false,
            allowNullFacilityForMultiFacility: false,
            ct: ct);

        var result = await _affinityService.GetAffinityPairsPageAsync(
            scope.FacilityId ?? facilityId,
            scope.ClientId,
            minSupport,
            minConfidence,
            minLift,
            onlySignificant,
            search,
            page,
            pageSize,
            ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/clusters")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(ProductAffinityClustersResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAffinityClusters(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId = null,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.SlottingView],
            facilityId,
            clientId,
            allowClient: false,
            allowNullFacilityForMultiFacility: false,
            ct: ct);

        var result = await _affinityService.GetAffinityClustersWithMetaAsync(
            scope.FacilityId ?? facilityId,
            scope.ClientId,
            ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/policy")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(ProductAffinityPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEffectiveAffinityPolicy(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId = null,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.SlottingView],
            facilityId,
            clientId,
            allowClient: false,
            allowNullFacilityForMultiFacility: false,
            ct: ct);

        var result = await _affinityService.GetPolicyAsync(
            scope.FacilityId ?? facilityId,
            scope.ClientId,
            ct);
        return Ok(result);
    }

    [HttpPost("facility/{facilityId}/mine")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(ProductAffinityMiningResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> MineFacilityAffinity(
        [FromRoute] Guid facilityId,
        [FromBody] MineFacilityProductAffinityHttpRequestDto? request = null,
        CancellationToken ct = default)
    {
        var req = request ?? new MineFacilityProductAffinityHttpRequestDto();
        var scope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.SlottingManage],
            facilityId,
            req.ClientId,
            allowClient: false,
            allowGlobalScope: false,
            ct: ct);

        var effFacilityId = scope.FacilityId ?? facilityId;
        var effClientId = scope.ClientId ?? req.ClientId;

        if (effClientId.HasValue && effClientId.Value != Guid.Empty)
        {
            var singleResult = await _affinityService.MineAffinityAsync(
                new MineProductAffinityRequestDto
                {
                    FacilityId = effFacilityId,
                    ClientId = effClientId.Value,
                    AnalysisWindowDays = req.AnalysisWindowDays,
                    MinOrderCount = req.MinOrderCount,
                    MinCoOccurrenceCount = req.MinCoOccurrenceCount,
                    MinSupport = req.MinSupport,
                    MinConfidence = req.MinConfidence,
                    MinLift = req.MinLift,
                    MinClusterLift = req.MinClusterLift,
                    MaxClusterSize = req.MaxClusterSize,
                    AlphaFdr = req.AlphaFdr,
                    SaveMinedAffinity = true
                },
                ct);
            return Ok(singleResult);
        }

        // Facility-wide Staff trigger: mine each active client at this facility INDEPENDENTLY.
        // Invariant: NEVER combine or cross-contaminate order baskets across different clients.
        var activeClientIds = await _dbContext.ClientFacilityAccesses
            .AsNoTracking()
            .Where(a => a.FacilityId == effFacilityId &&
                        a.Status == FacilityAccessStatus.Active &&
                        a.RevokedAtUtc == null)
            .Select(a => a.ClientId)
            .Distinct()
            .ToListAsync(ct);

        if (activeClientIds.Count == 0)
        {
            return Ok(new ProductAffinityMiningResultDto
            {
                MiningBatchId = Guid.NewGuid(),
                FacilityId = effFacilityId,
                ClientId = Guid.Empty,
                EvaluatedAtUtc = DateTime.UtcNow,
                WindowStartUtc = DateTime.UtcNow.AddDays(-(req.AnalysisWindowDays ?? 90)),
                WindowEndUtc = DateTime.UtcNow,
                SampleSizeSufficient = false,
                StatusMessage = "No active clients are assigned to this facility for product affinity mining."
            });
        }

        var allSigPairs = new List<ProductAffinityPairDto>();
        var allClusters = new List<ProductAffinityClusterDto>();
        int totalOrdersScanned = 0;
        int totalQualifyingOrders = 0;
        int totalUniqueItems = 0;
        int totalCandidatePairs = 0;
        bool anySufficient = false;
        decimal alphaUsed = req.AlphaFdr ?? 0.05m;
        DateTime evaluatedAt = DateTime.UtcNow;
        DateTime windowStart = evaluatedAt.AddDays(-(req.AnalysisWindowDays ?? 90));
        DateTime windowEnd = evaluatedAt;

        foreach (var cid in activeClientIds)
        {
            var res = await _affinityService.MineAffinityAsync(
                new MineProductAffinityRequestDto
                {
                    FacilityId = effFacilityId,
                    ClientId = cid,
                    AnalysisWindowDays = req.AnalysisWindowDays,
                    MinOrderCount = req.MinOrderCount,
                    MinCoOccurrenceCount = req.MinCoOccurrenceCount,
                    MinSupport = req.MinSupport,
                    MinConfidence = req.MinConfidence,
                    MinLift = req.MinLift,
                    MinClusterLift = req.MinClusterLift,
                    MaxClusterSize = req.MaxClusterSize,
                    AlphaFdr = req.AlphaFdr,
                    SaveMinedAffinity = true
                },
                ct);

            totalOrdersScanned += res.TotalOrdersScanned;
            totalQualifyingOrders += res.TotalQualifyingOrders;
            totalUniqueItems += res.TotalUniqueItems;
            totalCandidatePairs += res.TotalCandidatePairs;
            anySufficient |= res.SampleSizeSufficient;
            alphaUsed = res.AlphaFdrUsed;
            windowStart = res.WindowStartUtc;
            windowEnd = res.WindowEndUtc;
            allSigPairs.AddRange(res.SignificantPairs);
            allClusters.AddRange(res.Clusters);
        }

        return Ok(new ProductAffinityMiningResultDto
        {
            MiningBatchId = Guid.NewGuid(),
            FacilityId = effFacilityId,
            ClientId = Guid.Empty,
            EvaluatedAtUtc = evaluatedAt,
            WindowStartUtc = windowStart,
            WindowEndUtc = windowEnd,
            TotalOrdersScanned = totalOrdersScanned,
            TotalQualifyingOrders = totalQualifyingOrders,
            TotalUniqueItems = totalUniqueItems,
            TotalCandidatePairs = totalCandidatePairs,
            StatisticallySignificantPairsCount = allSigPairs.Count,
            ClustersFormedCount = allClusters.Count,
            SampleSizeSufficient = anySufficient,
            AlphaFdrUsed = alphaUsed,
            StatusMessage = anySufficient
                ? $"Independently mined {activeClientIds.Count} active client(s): {allSigPairs.Count} significant pairs and {allClusters.Count} co-location clusters (zero cross-client basket mixing)."
                : $"Insufficient qualifying order history across {activeClientIds.Count} active client(s) for statistically significant affinity mining.",
            SignificantPairs = allSigPairs,
            Clusters = allClusters
        });
    }
}
