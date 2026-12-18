using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
namespace Warehouse3PL.Infrastructure.Services.Analytics;

public sealed class DecisionIntelligenceService(IApplicationDbContext db, TransportationAnalyticsAuthorization authorization,
    ICurrentUserContext user, ICarrierScorecardService scorecards) : IDecisionIntelligenceService
{
    private const string AdvisoryDisclaimerText =
        "Advisory decision-support only. Insights summarize authoritative projections across authorized domains and never mutate stock balances, wave plans, monitoring alert states, carrier contracts, or financial ledgers.";

    private static (DateTime Start, DateTime End) Window(DateTime start, DateTime end)
    {
        start = (start.Kind == DateTimeKind.Local ? start.ToUniversalTime() : start).Date;
        end = (end.Kind == DateTimeKind.Local ? end.ToUniversalTime() : end).Date;
        if (end < start || (end-start).TotalDays > 365 || end.Year == 9999)
            throw new ValidationException("dates", "Use an ordered window of at most 366 UTC calendar days before year 9999.");
        return (DateTime.SpecifyKind(start, DateTimeKind.Utc), DateTime.SpecifyKind(end, DateTimeKind.Utc));
    }

    private static TimeZoneInfo ResolveTimeZone(string? timezoneId)
    {
        if (string.IsNullOrWhiteSpace(timezoneId)) return TimeZoneInfo.Utc;
        var trimmed = timezoneId.Trim();
        if (TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out var tz)) return tz;
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var win) && TimeZoneInfo.TryFindSystemTimeZoneById(win, out var wtz)) return wtz;
        return TimeZoneInfo.Utc;
    }

    private static string ToFacilityLocalDate(DateTime utcTimestamp, string? timezoneId)
    {
        var utc = utcTimestamp.Kind == DateTimeKind.Utc ? utcTimestamp : DateTime.SpecifyKind(utcTimestamp, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, ResolveTimeZone(timezoneId)).ToString("yyyy-MM-dd");
    }

    private static int PriorityWeight(string priority) => priority switch
    {
        "Critical" => 0,
        "High" => 1,
        "Medium" => 2,
        _ => 3
    };

    private static int EvidenceRank(string evidenceStatus) => evidenceStatus switch
    {
        "Authoritative" => 0,
        "Partial" => 1,
        "Unverified" => 2,
        "Stale" => 3,
        "InsufficientEvidence" => 4,
        _ => 5
    };

    private static bool HasPerm(PartnerMasterAuthorization.VerifiedCaller caller, string permission) =>
        caller.IsSuperAdmin || caller.Permissions.Contains(permission);

    private static bool HasAnyPerm(PartnerMasterAuthorization.VerifiedCaller caller, params string[] permissions) =>
        caller.IsSuperAdmin || permissions.Any(p => caller.Permissions.Contains(p));

    public async Task<LaborDecisionDto> GetLaborAdviceAsync(Guid facilityId, DateTime startDateUtc, DateTime endDateUtc, CancellationToken ct = default)
    {
        if (!user.IsAuthenticated) throw new UnauthorizedException("Authentication required.");
        if (!user.IsSuperAdmin && user.UserType != UserType.Staff) throw new ForbiddenException("Facility labor advice requires staff access.");
        if (facilityId == Guid.Empty) throw new ValidationException("facilityId", "A facility is required.");
        var (start,end) = Window(startDateUtc,endDateUtc);
        await authorization.ResolveAsync(null,facilityId,ct, Permissions.Analytics.DecisionLaborView, allowClient: false);
        var now=DateTime.UtcNow;
        var tasks=await db.PickTasks.AsNoTracking().Where(x=>x.FacilityId==facilityId&&!x.IsDeleted&&
            (x.Status==PickTaskStatus.Pending||x.Status==PickTaskStatus.Assigned||x.Status==PickTaskStatus.InProgress))
            .Select(x=>new {x.QuantityToPick,x.QuantityPicked,x.AssignedUserId}).ToListAsync(ct);
        // Workforce execution logs have no client identity: facility advice is staff-only.
        var history=await db.WorkerTaskExecutionLogs.AsNoTracking().Where(x=>x.FacilityId==facilityId&&
            x.ActivityType==WarehouseLaborActivityType.Picking&&x.StartedAtUtc>=start&&x.CompletedAtUtc<end.AddDays(1)&&
            x.CompletedAtUtc<=now&&x.CompletedAtUtc>x.StartedAtUtc&&x.ActualDurationSeconds>0&&x.UnitsProcessed>0)
            .Select(x=>new {x.UnitsProcessed,x.ActualDurationSeconds}).ToListAsync(ct);
        var remaining=tasks.Sum(x=>Math.Max(0,x.QuantityToPick-x.QuantityPicked));
        var hours=history.Sum(x=>x.ActualDurationSeconds)/3600m; var units=history.Sum(x=>(decimal)x.UnitsProcessed);
        decimal? rate=hours>0?units/hours:null;
        var unassigned=tasks.Count(x=>x.AssignedUserId==null);
        var advice=new List<string>();
        if(unassigned>0) advice.Add($"Review assignment of {unassigned} open picking tasks before moving staff from other work.");
        if(remaining>0) advice.Add("Prioritize the observed picking backlog; confirm worker qualifications, availability and other stage demand before rebalancing.");
        if(rate==null) advice.Add("Insufficient positive historical picking execution evidence for a clearance estimate.");
        if(tasks.Count==0) advice.Add("No open picking tasks observed; no picking rebalancing is recommended.");
        return new(facilityId,now,start,end,tasks.Count,unassigned,remaining,history.Count,units,hours,rate,
            rate>0?remaining/rate:null,advice);
    }

    public async Task<CarrierDecisionDto> GetCarrierAdviceAsync(IReadOnlyList<string> carrierCodes, DateTime startDateUtc, DateTime endDateUtc,
        Guid? clientId, Guid? facilityId, CarrierServiceLevel? serviceLevel, CancellationToken ct = default)
    {
        var (start,end)=Window(startDateUtc,endDateUtc);
        if(clientId==Guid.Empty||facilityId==Guid.Empty||serviceLevel.HasValue&&!Enum.IsDefined(serviceLevel.Value)||
            carrierCodes==null||carrierCodes.Count<1||carrierCodes.Count>20||carrierCodes.Any(x=>string.IsNullOrWhiteSpace(x)||!Regex.IsMatch(x,"^[A-Za-z0-9][A-Za-z0-9._-]{0,49}$")))
            throw new ValidationException("candidates","Supply 1..20 valid carrier codes, valid scope identifiers and service level.");
        var scope=await authorization.ResolveAsync(clientId,facilityId,ct, Permissions.Analytics.DecisionTransportationView);
        var rows=new List<CarrierDecisionCandidateDto>();
        foreach(var code in carrierCodes.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal))
        {
            var s=await scorecards.GetCarrierScorecardAsync(code,start,end,scope.FacilityId,scope.ClientId,serviceLevel,ct);
            var eligible=s.IsStatisticallyReliable&&s.SampleSize>0&&s.OnTimeDeliveryRatePercent.HasValue;
            rows.Add(new(code,s.SampleSize,s.IsStatisticallyReliable,s.OnTimeDeliveryRatePercent,s.AverageTransitDays,null,
                eligible?"Eligible for historical performance comparison.":"Insufficient reliable historical evidence; unranked."));
        }
        var ranked=rows.Where(x=>x.IsStatisticallyReliable&&x.SampleSize>0&&x.OnTimeDeliveryRatePercent.HasValue)
            .OrderByDescending(x=>x.OnTimeDeliveryRatePercent).ThenBy(x=>x.AverageTransitDays??decimal.MaxValue).ThenBy(x=>x.CarrierCode,StringComparer.Ordinal)
            .Select((x,i)=>x with {Rank=i+1}).ToList();
        return new(start,end,scope.ClientId,scope.FacilityId,serviceLevel,ranked.Concat(rows.Where(x=>!ranked.Any(r=>r.CarrierCode==x.CarrierCode))).ToList());
    }

    public async Task<ConsolidatedDecisionOverviewDto> GetConsolidatedOverviewAsync(
        Guid? facilityId,
        Guid? clientId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CarrierServiceLevel? serviceLevel = null,
        IReadOnlyList<string>? carrierCodes = null,
        CancellationToken ct = default)
    {
        if (facilityId == Guid.Empty) throw new ValidationException("facilityId", "Invalid empty facilityId.");
        if (clientId == Guid.Empty) throw new ValidationException("clientId", "Invalid empty clientId.");
        if (serviceLevel.HasValue && !Enum.IsDefined(serviceLevel.Value))
            throw new ValidationException("serviceLevel", "Invalid carrier service level.");
        if (carrierCodes != null && (carrierCodes.Count > 20 || carrierCodes.Any(x => string.IsNullOrWhiteSpace(x) || !Regex.IsMatch(x, "^[A-Za-z0-9][A-Za-z0-9._-]{0,49}$"))))
            throw new ValidationException("carrierCodes", "Carrier codes must be 1..20 valid alphanumeric identifiers.");

        var (start, end) = Window(startDateUtc, endDateUtc);
        var scope = await authorization.ResolveAnyAsync(
            clientId,
            facilityId,
            ct,
            isMutation: false,
            allowClient: true,
            Permissions.Analytics.DecisionLaborView,
            Permissions.Analytics.DecisionTransportationView);
        var caller = await authorization.VerifyCallerAsync(ct);
        if (caller.UserType == UserType.Client && !HasPerm(caller, Permissions.Analytics.DecisionTransportationView))
        {
            throw new ForbiddenException(
                $"Client access to consolidated decision intelligence requires '{Permissions.Analytics.DecisionTransportationView}'.");
        }

        var now = DateTime.UtcNow;
        var staleThresholdDate = now.Date.AddDays(-7);

        // P757-F02: Load active CurrencyMaster codes once; fail closed on monetary insights when empty or inactive.
        var activeCurrencyMap = new Dictionary<string, int>(
            (await db.Currencies.AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => new { c.CurrencyCode, c.MinorUnits })
                .ToListAsync(ct))
                .GroupBy(c => c.CurrencyCode.Trim().ToUpperInvariant())
                .Select(g => new KeyValuePair<string, int>(g.Key, g.First().MinorUnits)),
            StringComparer.OrdinalIgnoreCase);
        var activeCurrencyCodes = activeCurrencyMap.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Resolve authoritative facility list within verified caller scope
        var facQuery = db.Facilities.AsNoTracking().Where(f => !f.IsDeleted && f.IsActive);
        if (scope.FacilityId.HasValue)
        {
            facQuery = facQuery.Where(f => f.Id == scope.FacilityId.Value);
        }
        else if (scope.AuthorizedFacilities != null)
        {
            facQuery = facQuery.Where(f => scope.AuthorizedFacilities.Contains(f.Id));
        }

        var facilityMetaList = await facQuery
            .OrderBy(f => f.FacilityCode)
            .Select(f => new
            {
                f.Id,
                f.FacilityCode,
                Timezone = string.IsNullOrWhiteSpace(f.Timezone) ? "UTC" : f.Timezone.Trim()
            })
            .ToListAsync(ct);

        var facilityMap = facilityMetaList.ToDictionary(x => x.Id);
        var facilityIds = facilityMetaList.Select(x => x.Id).ToList();

        Guid? effectiveFacilityId = scope.FacilityId ?? (facilityMetaList.Count == 1 ? facilityMetaList[0].Id : null);
        var primaryFacilityMeta = effectiveFacilityId.HasValue && facilityMap.TryGetValue(effectiveFacilityId.Value, out var fm) ? fm : null;
        var topTimezone = primaryFacilityMeta?.Timezone ?? "UTC";
        var topLocalDate = ToFacilityLocalDate(now, topTimezone);

        var recommendations = new List<DecisionRecommendationDto>();
        var domainStatuses = new List<DecisionDomainStatusDto>();
        var isStaffCaller = caller.IsSuperAdmin || (caller.UserType == UserType.Staff && !caller.AssignedClientId.HasValue);

        (string Code, string Tz, string LocalDate) GetFacDisplay(Guid? fid)
        {
            if (fid.HasValue && facilityMap.TryGetValue(fid.Value, out var meta))
            {
                return (meta.FacilityCode, meta.Timezone, ToFacilityLocalDate(now, meta.Timezone));
            }
            return (primaryFacilityMeta?.FacilityCode ?? "NETWORK", topTimezone, topLocalDate);
        }

        // 1. INVENTORY INTELLIGENCE (Authorized: InventoryHealthView; Staff + Client)
        if (!HasPerm(caller, Permissions.Analytics.InventoryHealthView))
        {
            domainStatuses.Add(new(
                "Inventory",
                "RestrictedByPermission",
                "Unavailable",
                null,
                0,
                $"Requires '{Permissions.Analytics.InventoryHealthView}' permission."));
        }
        else if (facilityIds.Count == 0)
        {
            domainStatuses.Add(new("Inventory", "Authorized", "InsufficientEvidence", null, 0, "No active facilities in authorized scope."));
        }
        else
        {
            var agingQ = db.DailyInventoryAgingSnapshots.IgnoreQueryFilters().AsNoTracking()
                .Where(a => facilityIds.Contains(a.FacilityId) && a.SnapshotDateUtc >= start && a.SnapshotDateUtc <= end);
            if (scope.ClientId.HasValue) agingQ = agingQ.Where(a => a.ClientId == scope.ClientId.Value);

            // P757-F03-R01: Reduce to latest applicable observation per stable business identity BEFORE display limits,
            // and evaluate staleness independently per observation (fresh SKU A must never mask stale SKU B).
            var allAgingRows = await agingQ.ToListAsync(ct);
            var agingRows = allAgingRows
                .GroupBy(a => new { a.FacilityId, a.ClientId, a.ItemId, a.LocationId })
                .Select(g => g.OrderByDescending(x => x.SnapshotDateUtc).ThenByDescending(x => x.Id).First())
                .ToList();

            var domainRecs = new List<DecisionRecommendationDto>();
            DateTime? latestInvTs = agingRows.Count > 0 ? DateTime.SpecifyKind(agingRows.Max(a => a.SnapshotDateUtc), DateTimeKind.Utc) : null;
            var allInvStale = agingRows.Count > 0 && agingRows.All(a => a.SnapshotDateUtc.Date < staleThresholdDate);
            var anyInvStale = agingRows.Any(a => a.SnapshotDateUtc.Date < staleThresholdDate);

            var expiringRows = agingRows
                .Where(a => a.DaysUntilExpiry.HasValue && a.DaysUntilExpiry.Value <= 30 && a.QtyAvailable > 0m)
                .OrderBy(a => a.DaysUntilExpiry!.Value)
                .ThenByDescending(a => a.QtyAvailable)
                .ThenBy(a => a.Sku, StringComparer.Ordinal)
                .Take(3)
                .ToList();
            foreach (var row in expiringRows)
            {
                var (fCode, fTz, fDate) = GetFacDisplay(row.FacilityId);
                var rowIsStale = row.SnapshotDateUtc.Date < staleThresholdDate;
                var evStatus = rowIsStale ? "Stale" : "Authoritative";
                domainRecs.Add(new(
                    $"INV-EXP-{row.Id:N}",
                    "Inventory",
                    row.DaysUntilExpiry <= 7 ? "Critical" : "High",
                    evStatus,
                    $"Near-expiry inventory alert for SKU {row.Sku}",
                    $"{row.QtyAvailable:N0} available units at {row.LocationCode} have {row.DaysUntilExpiry} day(s) until expiry.",
                    "Advisory: Review FEFO allocation priority or coordinate client disposition workflow.",
                    "Authoritative DailyInventoryAgingSnapshot expiry countdown and lot quantity.",
                    $"AgingSnapshot {row.SnapshotDateUtc:yyyy-MM-dd} (Location {row.LocationCode})",
                    row.FacilityId, fCode, fTz, fDate, row.ClientId, null,
                    DateTime.SpecifyKind(row.SnapshotDateUtc, DateTimeKind.Utc),
                    "/app/analytics/inventory"));
            }

            var damagedOrDead = agingRows
                .Where(a => a.QtyDamaged > 0m || a.AgingBucket == InventoryAgingBucket.DeadStock_365Plus)
                .OrderByDescending(a => a.QtyDamaged)
                .ThenByDescending(a => a.QtyAvailable)
                .ThenBy(a => a.Sku, StringComparer.Ordinal)
                .Take(3)
                .ToList();
            foreach (var row in damagedOrDead)
            {
                var (fCode, fTz, fDate) = GetFacDisplay(row.FacilityId);
                var isDamaged = row.QtyDamaged > 0m;
                var rowIsStale = row.SnapshotDateUtc.Date < staleThresholdDate;
                domainRecs.Add(new(
                    $"INV-HEALTH-{row.Id:N}",
                    "Inventory",
                    isDamaged ? "High" : "Medium",
                    rowIsStale ? "Stale" : "Authoritative",
                    isDamaged ? $"Damaged stock quarantine check for {row.Sku}" : $"Dormant / dead stock review for {row.Sku}",
                    isDamaged
                        ? $"{row.QtyDamaged:N0} damaged units recorded at {row.LocationCode}."
                        : $"SKU {row.Sku} held in {row.AgingBucket} at {row.LocationCode} ({row.QtyAvailable:N0} available).",
                    "Advisory: Inspect holding status, initiate cycle count verification, or propose client stock clearance.",
                    "Authoritative DailyInventoryAgingSnapshot holding status and age bucket.",
                    $"AgingSnapshot {row.SnapshotDateUtc:yyyy-MM-dd}",
                    row.FacilityId, fCode, fTz, fDate, row.ClientId, null,
                    DateTime.SpecifyKind(row.SnapshotDateUtc, DateTimeKind.Utc),
                    "/app/analytics/inventory"));
            }

            recommendations.AddRange(domainRecs);
            var invStatus = agingRows.Count == 0
                ? "InsufficientEvidence"
                : allInvStale || (domainRecs.Count > 0 && domainRecs.All(r => r.EvidenceStatus == "Stale"))
                    ? "Stale"
                    : anyInvStale || domainRecs.Any(r => r.EvidenceStatus == "Stale")
                        ? "Partial"
                        : domainRecs.Count > 0 ? "Authoritative" : "NoExceptions";
            domainStatuses.Add(new(
                "Inventory",
                "Authorized",
                invStatus,
                latestInvTs,
                domainRecs.Count,
                agingRows.Count == 0
                    ? "No DailyInventoryAgingSnapshot records exist in the selected window."
                    : anyInvStale ? "One or more inventory identity snapshots are older than 7 days (Stale)." : null));
        }

        // 2. SPACE & SLOTTING (Staff-only; Permissions: WarehouseHeatmapView or SlottingView)
        if (!isStaffCaller)
        {
            domainStatuses.Add(new(
                "SpaceAndSlotting",
                "StaffOnlyRestricted",
                "Unavailable",
                null,
                0,
                "Warehouse layout utilization and slotting relocations are internal 3PL staff-only views."));
        }
        else if (!HasAnyPerm(caller, Permissions.Analytics.WarehouseHeatmapView, Permissions.Analytics.SlottingView))
        {
            domainStatuses.Add(new(
                "SpaceAndSlotting",
                "RestrictedByPermission",
                "Unavailable",
                null,
                0,
                $"Requires '{Permissions.Analytics.WarehouseHeatmapView}' or '{Permissions.Analytics.SlottingView}'."));
        }
        else
        {
            var spaceQ = db.DailyInventoryUtilizationSnapshots.AsNoTracking()
                .Where(s => facilityIds.Contains(s.FacilityId) && s.TimeGrain == TimeGrain.Daily && s.DateUtc >= start && s.DateUtc <= end);
            spaceQ = scope.ClientId.HasValue
                ? spaceQ.Where(s => s.ClientId == scope.ClientId.Value)
                : spaceQ.Where(s => s.ClientId == null);

            var latestSpaceRows = await spaceQ.OrderByDescending(s => s.DateUtc).Take(50).ToListAsync(ct);
            var batchQ = db.SlottingRecommendationBatches.AsNoTracking()
                .Where(b => facilityIds.Contains(b.FacilityId) && (b.Status == SlottingBatchStatus.Simulated || b.Status == SlottingBatchStatus.PendingApproval));
            if (scope.ClientId.HasValue) batchQ = batchQ.Where(b => b.ClientId == scope.ClientId.Value);
            var pendingBatches = await batchQ.OrderByDescending(b => b.SnapshotDateUtc).Take(10).ToListAsync(ct);

            var slotRecs = new List<DecisionRecommendationDto>();
            DateTime? latestUtilTs = latestSpaceRows.Count > 0 ? DateTime.SpecifyKind(latestSpaceRows.Max(s => s.DateUtc), DateTimeKind.Utc) : null;
            DateTime? latestBatchTs = pendingBatches.Count > 0 ? DateTime.SpecifyKind(pendingBatches.Max(b => b.SnapshotDateUtc), DateTimeKind.Utc) : null;
            DateTime? latestSpaceTs = latestUtilTs.HasValue && latestBatchTs.HasValue
                ? (latestUtilTs.Value >= latestBatchTs.Value ? latestUtilTs : latestBatchTs)
                : (latestUtilTs ?? latestBatchTs);
            var isSpaceStale = latestUtilTs.HasValue && latestUtilTs.Value.Date < staleThresholdDate;

            foreach (var cap in latestSpaceRows.GroupBy(s => s.FacilityId).Select(g => g.First()))
            {
                if (cap.VolumetricCubeFillPercent >= 85m || cap.PalletPositionOccupancyPercent >= 85m)
                {
                    var (fCode, fTz, fDate) = GetFacDisplay(cap.FacilityId);
                    var maxFill = Math.Max(cap.VolumetricCubeFillPercent, cap.PalletPositionOccupancyPercent);
                    slotRecs.Add(new(
                        $"SLOT-CAP-{cap.FacilityId:N}",
                        "SpaceAndSlotting",
                        maxFill >= 95m ? "Critical" : "High",
                        isSpaceStale ? "Stale" : "Authoritative",
                        $"High storage occupancy at {fCode} ({maxFill:N1}%)",
                        $"Pallet occupancy is {cap.PalletPositionOccupancyPercent:N1}% and volumetric cube fill is {cap.VolumetricCubeFillPercent:N1}%.",
                        "Advisory: Review slotting consolidation opportunities and high-fill zones before inbound peaks.",
                        "Latest facility DailyInventoryUtilizationSnapshot cube and pallet occupancy ratio.",
                        $"UtilizationSnapshot {cap.DateUtc:yyyy-MM-dd}",
                        cap.FacilityId, fCode, fTz, fDate, cap.ClientId, null,
                        DateTime.SpecifyKind(cap.DateUtc, DateTimeKind.Utc),
                        "/app/analytics/slotting"));
                }
            }

            foreach (var batch in pendingBatches.Take(3))
            {
                var (fCode, fTz, fDate) = GetFacDisplay(batch.FacilityId);
                var batchIsStale = batch.SnapshotDateUtc.Date < staleThresholdDate;
                slotRecs.Add(new(
                    $"SLOT-BATCH-{batch.Id:N}",
                    "SpaceAndSlotting",
                    "Medium",
                    batchIsStale ? "Stale" : "Authoritative",
                    $"Pending advisory slotting batch {batch.BatchNumber} ({batch.TotalProposedMoves} moves)",
                    $"Batch status is {batch.Status} with {batch.TotalProposedMoves} proposed relocation(s); average suitability score {batch.AverageSuitabilityScore:N1}.",
                    "Advisory: Review, approve, or discard candidate moves inside Slotting Optimization (no automatic stock move).",
                    "Persisted SlottingRecommendationBatch simulation record.",
                    $"Batch {batch.BatchNumber} ({batch.SnapshotDateUtc:yyyy-MM-dd})",
                    batch.FacilityId, fCode, fTz, fDate, batch.ClientId, batch.CurrencyCode,
                    DateTime.SpecifyKind(batch.SnapshotDateUtc, DateTimeKind.Utc),
                    "/app/analytics/slotting"));
            }

            recommendations.AddRange(slotRecs);
            var anySpaceStale = isSpaceStale || (latestSpaceTs.HasValue && latestSpaceTs.Value.Date < staleThresholdDate) || slotRecs.Any(r => r.EvidenceStatus == "Stale");
            var spaceStatus = latestSpaceRows.Count == 0 && pendingBatches.Count == 0
                ? "InsufficientEvidence"
                : anySpaceStale ? "Stale" : slotRecs.Count > 0 ? "Authoritative" : "NoExceptions";
            domainStatuses.Add(new(
                "SpaceAndSlotting",
                "Authorized",
                spaceStatus,
                latestSpaceTs,
                slotRecs.Count,
                latestSpaceRows.Count == 0 && pendingBatches.Count == 0 ? "No space utilization snapshots or slotting batches in scope." : null));
        }

        // 3. WORKFORCE & LABOR CAPACITY (Strictly Staff-only! DecisionLaborView or WorkforceView)
        LaborDecisionDto? laborPreview = null;
        if (!isStaffCaller)
        {
            domainStatuses.Add(new(
                "Workforce",
                "StaffOnlyRestricted",
                "Unavailable",
                null,
                0,
                "Workforce capacity and labor task records are strictly Staff-only internal analytics."));
        }
        else if (!HasAnyPerm(caller, Permissions.Analytics.DecisionLaborView, Permissions.Analytics.WorkforceView))
        {
            domainStatuses.Add(new(
                "Workforce",
                "RestrictedByPermission",
                "Unavailable",
                null,
                0,
                $"Requires '{Permissions.Analytics.DecisionLaborView}' or '{Permissions.Analytics.WorkforceView}'."));
        }
        else if (scope.ClientId.HasValue)
        {
            // Workforce logs have no client identity: enforce explicit scope transparency without mixing client filters
            domainStatuses.Add(new(
                "Workforce",
                "Authorized",
                "InsufficientEvidence",
                null,
                0,
                "Facility workforce execution logs are facility-wide and do not disaggregate by ClientId filter; clear ClientId to view facility labor advice."));
        }
        else
        {
            if (effectiveFacilityId.HasValue && HasPerm(caller, Permissions.Analytics.DecisionLaborView))
            {
                laborPreview = await GetLaborAdviceAsync(effectiveFacilityId.Value, start, end, ct);
            }

            var openTasks = await db.PickTasks.AsNoTracking()
                .Where(x => facilityIds.Contains(x.FacilityId) && !x.IsDeleted &&
                            (x.Status == PickTaskStatus.Pending || x.Status == PickTaskStatus.Assigned || x.Status == PickTaskStatus.InProgress))
                .Select(x => new { x.FacilityId, x.QuantityToPick, x.QuantityPicked, x.AssignedUserId })
                .ToListAsync(ct);

            var wfLogs = await db.WorkerTaskExecutionLogs.AsNoTracking()
                .Where(x => facilityIds.Contains(x.FacilityId) &&
                            x.ActivityType == WarehouseLaborActivityType.Picking &&
                            x.StartedAtUtc >= start && x.CompletedAtUtc < end.AddDays(1) &&
                            x.CompletedAtUtc <= now && x.CompletedAtUtc > x.StartedAtUtc &&
                            x.ActualDurationSeconds > 0 && x.UnitsProcessed > 0)
                .Select(x => new { x.FacilityId, x.UnitsProcessed, x.ActualDurationSeconds, x.CompletedAtUtc })
                .ToListAsync(ct);

            var wfRecs = new List<DecisionRecommendationDto>();
            foreach (var fid in facilityIds)
            {
                var fTasks = openTasks.Where(t => t.FacilityId == fid).ToList();
                var fLogs = wfLogs.Where(l => l.FacilityId == fid).ToList();
                var remainingUnits = fTasks.Sum(t => Math.Max(0, t.QuantityToPick - t.QuantityPicked));
                var unassignedCount = fTasks.Count(t => t.AssignedUserId == null);
                var laborHours = fLogs.Sum(l => l.ActualDurationSeconds) / 3600m;
                var observedUnits = fLogs.Sum(l => (decimal)l.UnitsProcessed);
                decimal? uph = laborHours > 0m ? Math.Round(observedUnits / laborHours, 2) : null;
                decimal? clearHours = uph > 0m ? Math.Round(remainingUnits / uph.Value, 2) : null;

                if (fTasks.Count > 0)
                {
                    var (fCode, fTz, fDate) = GetFacDisplay(fid);
                    var evStatus = uph.HasValue ? "Authoritative" : "InsufficientEvidence";
                    var pri = fTasks.Count > 25 || unassignedCount > 15 ? "Critical" : (unassignedCount > 0 || remainingUnits > 0 ? "High" : "Medium");
                    var summaryMsg = clearHours.HasValue
                        ? $"{fTasks.Count} open pick tasks ({unassignedCount} unassigned, {remainingUnits:N0} units remaining). Estimated {clearHours:N2} labor-hours at historical {uph:N2} UPH."
                        : $"{fTasks.Count} open pick tasks ({unassignedCount} unassigned, {remainingUnits:N0} units remaining). Historical picking throughput unavailable for clearance extrapolation.";
                    wfRecs.Add(new(
                        $"LABOR-PICK-{fid:N}",
                        "Workforce",
                        pri,
                        evStatus,
                        $"Open picking workload at {fCode}: {fTasks.Count} tasks",
                        summaryMsg,
                        unassignedCount > 0
                            ? $"Advisory: Review {unassignedCount} unassigned pick tasks and verify qualified picker shift capacity before rebalancing."
                            : "Advisory: Monitor active pick wave progress against worker shift capacity.",
                        "Weighted WorkerTaskExecutionLog picking UPH vs open PickTasks (labor-hours only; excludes elapsed clock assumptions and wage estimates).",
                        $"PickTasks ({fTasks.Count}) / ExecutionLogs ({fLogs.Count})",
                        fid, fCode, fTz, fDate, null, null,
                        now,
                        "/app/analytics/workforce"));
                }
            }

            recommendations.AddRange(wfRecs);
            DateTime? latestWfTs = wfLogs.Count > 0 ? DateTime.SpecifyKind(wfLogs.Max(l => l.CompletedAtUtc), DateTimeKind.Utc) : null;
            var wfStatus = openTasks.Count == 0 && wfLogs.Count == 0
                ? "InsufficientEvidence"
                : wfLogs.Count == 0 && openTasks.Count > 0
                    ? "InsufficientEvidence"
                    : wfRecs.Count > 0 ? "Authoritative" : "NoExceptions";
            domainStatuses.Add(new(
                "Workforce",
                "Authorized",
                wfStatus,
                latestWfTs,
                wfRecs.Count,
                wfLogs.Count == 0 ? "No positive historical picking execution logs in window; UPH and clearance labor-hours remain null." : null));
        }

        // 4. TRANSPORTATION, SLA & FREIGHT (General: DecisionTransportationView/TransportationView/SlaView; Financial freight: Staff + TransportationFinancialView)
        CarrierDecisionDto? carrierBenchmarks = null;
        if (!HasAnyPerm(caller, Permissions.Analytics.DecisionTransportationView, Permissions.Analytics.TransportationView, Permissions.Analytics.SlaView))
        {
            domainStatuses.Add(new(
                "Transportation",
                "RestrictedByPermission",
                "Unavailable",
                null,
                0,
                $"Requires '{Permissions.Analytics.DecisionTransportationView}', '{Permissions.Analytics.TransportationView}', or '{Permissions.Analytics.SlaView}'."));
        }
        else
        {
            var transRecs = new List<DecisionRecommendationDto>();
            DateTime? latestTransTs = null;
            var hasInsufficientCarrierSample = false;

            // 4a. SLA breaches & at-risk outbound orders
            var orderQ = db.OutboundOrders.AsNoTracking()
                .Where(o => !o.IsDeleted && facilityIds.Contains(o.FacilityId) && o.Status != OutboundOrderStatus.Cancelled && o.Status != OutboundOrderStatus.Completed);
            if (scope.ClientId.HasValue) orderQ = orderQ.Where(o => o.ClientId == scope.ClientId.Value);
            var openOrders = await orderQ
                .Select(o => new { o.FacilityId, o.OrderDateUtc, o.RequiredShipDateUtc })
                .ToListAsync(ct);

            foreach (var grp in openOrders.GroupBy(o => o.FacilityId))
            {
                // P757-F04-R02: Separate authoritative contractual RequiredShipDateUtc deadlines from 24h heuristic estimates!
                var contractualBreached = grp.Count(o => o.RequiredShipDateUtc.HasValue && o.RequiredShipDateUtc.Value < now);
                var contractualAtRisk = grp.Count(o => o.RequiredShipDateUtc.HasValue && o.RequiredShipDateUtc.Value >= now && o.RequiredShipDateUtc.Value <= now.AddHours(1));
                var heuristicBreached = grp.Count(o => !o.RequiredShipDateUtc.HasValue && o.OrderDateUtc.AddHours(24) < now);
                var heuristicAtRisk = grp.Count(o =>
                {
                    if (o.RequiredShipDateUtc.HasValue) return false;
                    var req = o.OrderDateUtc.AddHours(24);
                    return req >= now && req <= now.AddHours(1);
                });

                if (contractualBreached > 0 || contractualAtRisk > 0)
                {
                    var (fCode, fTz, fDate) = GetFacDisplay(grp.Key);
                    var heuristicNote = (heuristicBreached + heuristicAtRisk) > 0
                        ? $" Plus {heuristicBreached} breached / {heuristicAtRisk} at-risk order(s) under 24h heuristic fallback (missing RequiredShipDateUtc)."
                        : string.Empty;
                    transRecs.Add(new(
                        $"TRANS-SLA-{grp.Key:N}",
                        "Transportation",
                        contractualBreached > 0 ? "Critical" : "High",
                        "Authoritative",
                        contractualBreached > 0
                            ? $"Urgent SLA intervention at {fCode}: {contractualBreached} breached order(s)"
                            : $"Approaching SLA cutoff at {fCode}: {contractualAtRisk} at-risk order(s)",
                        $"{contractualBreached} active outbound order(s) have passed contractual RequiredShipDateUtc cutoff and {contractualAtRisk} are within 60 minutes.{heuristicNote}",
                        "Advisory: Expedite wave picking, packing prioritization, and carrier handover staging for urgent orders.",
                        "Authoritative OutboundOrders.RequiredShipDateUtc vs current UTC timestamp (strictly separated from 24h heuristic fallback).",
                        $"OutboundOrders Contractual ({contractualBreached + contractualAtRisk} urgent)",
                        grp.Key, fCode, fTz, fDate, scope.ClientId, null,
                        now,
                        "/app/analytics/transportation"));
                }
                else if (heuristicBreached > 0 || heuristicAtRisk > 0)
                {
                    var (fCode, fTz, fDate) = GetFacDisplay(grp.Key);
                    transRecs.Add(new(
                        $"TRANS-SLA-HEUR-{grp.Key:N}",
                        "Transportation",
                        heuristicBreached > 0 ? "High" : "Medium",
                        "Partial",
                        heuristicBreached > 0
                            ? $"Heuristic 24h SLA warning at {fCode}: {heuristicBreached} order(s) missing RequiredShipDateUtc"
                            : $"Heuristic 24h SLA approaching at {fCode}: {heuristicAtRisk} order(s) missing RequiredShipDateUtc",
                        $"{heuristicBreached} open order(s) exceed 24h from OrderDateUtc and {heuristicAtRisk} are within 60m (no contractual RequiredShipDateUtc persisted).",
                        "Advisory: Verify contractual ship-by dates on open orders and expedite aging fulfillment waves.",
                        "Heuristic 24h fallback (OrderDateUtc + 24h) because RequiredShipDateUtc is null; not an authoritative contractual SLA breach.",
                        $"OutboundOrders Heuristic24h ({heuristicBreached + heuristicAtRisk} estimated)",
                        grp.Key, fCode, fTz, fDate, scope.ClientId, null,
                        now,
                        "/app/analytics/transportation"));
                }
            }

            // 4b. Historical Carrier Ranking & Insufficient Sample Transparency
            if (HasAnyPerm(caller, Permissions.Analytics.DecisionTransportationView, Permissions.Analytics.TransportationView))
            {
                List<string> targetCarriers;
                if (carrierCodes != null && carrierCodes.Count > 0)
                {
                    targetCarriers = carrierCodes.Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
                }
                else
                {
                    var perfQ = db.DailyCarrierPerformanceRecords.AsNoTracking()
                        .Where(c => facilityIds.Contains(c.FacilityId) && c.DateUtc >= start && c.DateUtc <= end && c.TimeGrain == TimeGrain.Daily);
                    if (scope.ClientId.HasValue) perfQ = perfQ.Where(c => c.ClientId == scope.ClientId.Value);
                    targetCarriers = await perfQ
                        .Select(c => c.CarrierCode)
                        .Where(c => !string.IsNullOrWhiteSpace(c))
                        .Distinct()
                        .OrderBy(c => c)
                        .Take(10)
                        .ToListAsync(ct);
                }

                if (targetCarriers.Count > 0 && HasPerm(caller, Permissions.Analytics.DecisionTransportationView))
                {
                    carrierBenchmarks = await GetCarrierAdviceAsync(targetCarriers, start, end, scope.ClientId, effectiveFacilityId, serviceLevel, ct);
                    var perfTsQ = db.DailyCarrierPerformanceRecords.AsNoTracking()
                        .Where(c => facilityIds.Contains(c.FacilityId) && c.DateUtc >= start && c.DateUtc <= end && c.TimeGrain == TimeGrain.Daily);
                    if (scope.ClientId.HasValue) perfTsQ = perfTsQ.Where(c => c.ClientId == scope.ClientId.Value);
                    var maxPerfDate = await perfTsQ.Select(c => (DateTime?)c.DateUtc).MaxAsync(ct);
                    if (maxPerfDate.HasValue)
                    {
                        latestTransTs = DateTime.SpecifyKind(maxPerfDate.Value, DateTimeKind.Utc);
                    }
                    var reliable = carrierBenchmarks.Candidates.Where(c => c.IsStatisticallyReliable && c.Rank.HasValue).ToList();
                    var unreliable = carrierBenchmarks.Candidates.Where(c => !c.IsStatisticallyReliable).ToList();

                    if (reliable.Count > 0)
                    {
                        var top = reliable[0];
                        var (fCode, fTz, fDate) = GetFacDisplay(effectiveFacilityId);
                        transRecs.Add(new(
                            $"CARRIER-TOP-{top.CarrierCode}",
                            "Transportation",
                            "Low",
                            "Authoritative",
                            $"Top historical OTD carrier benchmark: {top.CarrierCode} ({top.OnTimeDeliveryRatePercent:N1}%)",
                            $"Rank #1 across {top.SampleSize} observed shipments (avg transit {top.AverageTransitDays?.ToString("N2") ?? "N/A"} days). Historical performance only — not a rate quote or SLA guarantee.",
                            "Advisory: Consider carrier scorecard ranking alongside active rate agreements and lane eligibility.",
                            "ICarrierScorecardService historical SLA delivery distribution (min sample n >= 30).",
                            $"CarrierScorecard ({top.CarrierCode}, n={top.SampleSize})",
                            effectiveFacilityId, fCode, fTz, fDate, scope.ClientId, null,
                            now,
                            "/app/analytics/transportation"));
                    }

                    if (unreliable.Count > 0)
                    {
                        hasInsufficientCarrierSample = true;
                        var (fCode, fTz, fDate) = GetFacDisplay(effectiveFacilityId);
                        transRecs.Add(new(
                            $"CARRIER-UNRANKED-{unreliable.Count}",
                            "Transportation",
                            "Medium",
                            "InsufficientEvidence",
                            $"{unreliable.Count} carrier(s) unranked due to insufficient sample (< 30)",
                            $"Unranked carriers: {string.Join(", ", unreliable.Select(u => $"{u.CarrierCode} (n={u.SampleSize})"))}. Statistical significance threshold prevents unreliable ranking.",
                            "Advisory: Collect at least 30 completed delivery outcomes before comparing carrier OTD benchmarks.",
                            "CarrierDecision threshold requiring SampleSize >= 30 and defined OTD outcome rate.",
                            "CarrierScorecard sample check",
                            effectiveFacilityId, fCode, fTz, fDate, scope.ClientId, null,
                            now,
                            "/app/analytics/transportation"));
                    }
                }
            }

            // 4c. Buy-side Freight Variance (Strictly Staff + TransportationFinancialView; P757-F02-R01 reuses accepted Phase 7.5.6 resolver)
            string? freightLimitationNote = null;
            var hasInsufficientFreight = false;
            if (isStaffCaller && HasPerm(caller, Permissions.Analytics.TransportationFinancialView))
            {
                if (activeCurrencyMap.Count == 0)
                {
                    freightLimitationNote = "Active CurrencyMaster reference table is empty; buy-side monetary freight variance suppressed (fail-closed).";
                }
                else
                {
                    var windowEndUtc = end.AddDays(1).AddTicks(-1);
                    var (freightObs, insufficientFreightCount) = await MonitoringService.ResolveFreightVarianceEvidenceForDecisionAsync(
                        db,
                        facilityIds,
                        scope.ClientId,
                        start,
                        windowEndUtc,
                        staleThresholdDate,
                        activeCurrencyMap,
                        ct);

                    if (insufficientFreightCount > 0)
                    {
                        hasInsufficientFreight = true;
                        freightLimitationNote = $"{insufficientFreightCount} freight cost unit(s) excluded due to incomplete lifecycle, cross-granularity cohort, or currency evidence.";
                    }

                    if (freightObs.Count > 0)
                    {
                        var maxFreightTs = DateTime.SpecifyKind(freightObs.Max(x => x.ObservedAtUtc), DateTimeKind.Utc);
                        if (!latestTransTs.HasValue || maxFreightTs > latestTransTs.Value) latestTransTs = maxFreightTs;

                        foreach (var obs in freightObs
                            .Where(o => o.VariancePercent >= 15m)
                            .OrderByDescending(o => o.VariancePercent)
                            .ThenBy(o => o.EvidenceKey, StringComparer.Ordinal)
                            .Take(10))
                        {
                            // P757-F02-R03: Keep UnverifiedSummaryVariance provenance strictly independent from StaleProjection freshness!
                            // A stale freight summary must NEVER claim authoritative shipment-level matching.
                            var isUnverified = obs.IsUnverifiedSummary || obs.AvailabilityStatus == "UnverifiedSummaryVariance";
                            var isStale = obs.AvailabilityStatus == "StaleProjection";
                            var evStatus = isUnverified
                                ? "Unverified"
                                : obs.AvailabilityStatus switch
                                {
                                    "AuthoritativeMatchedFreight" => "Authoritative",
                                    "StaleProjection" => "Stale",
                                    _ => "Unverified"
                                };
                            var roundedPct = Math.Round(obs.VariancePercent, 2);
                            var (fCode, fTz, fDate) = GetFacDisplay(obs.FacilityId);
                            var idSuffix = obs.PackageId.HasValue
                                ? $"{obs.ShipmentId:N}-{obs.PackageId:N}"
                                : obs.ShipmentId.HasValue
                                    ? $"{obs.ShipmentId:N}"
                                    : $"{obs.FacilityId:N}-{obs.CarrierCode}-{obs.ObservedAtUtc:yyyyMMdd}";
                            transRecs.Add(new(
                                $"FREIGHT-VAR-{idSuffix}-{obs.CurrencyCode}",
                                "Transportation",
                                roundedPct >= 30m ? "Critical" : "High",
                                evStatus,
                                isUnverified
                                    ? (isStale
                                        ? $"Unverified (Stale) summary freight variance for {obs.CarrierCode} ({obs.CurrencyCode}: +{roundedPct:N1}%)"
                                        : $"Unverified summary freight variance for {obs.CarrierCode} ({obs.CurrencyCode}: +{roundedPct:N1}%)")
                                    : $"Elevated carrier freight variance for {obs.CarrierCode} ({obs.CurrencyCode}: +{roundedPct:N1}%)",
                                $"Observed +{roundedPct:N2}% variance in native {obs.CurrencyCode} {obs.DetailSuffix}.",
                                isUnverified
                                    ? "Advisory: Reconcile underlying CarrierCostRecord entries before acting on summary freight variance."
                                    : "Advisory: Audit carrier invoices and accessorial charges before approving settlement.",
                                isUnverified
                                    ? (isStale
                                        ? "Unverified CarrierFreightCostSummary fallback (stale window > 7d; equal positive quoted/billed counts do not prove shipment-level identity)."
                                        : "Unverified CarrierFreightCostSummary fallback (equal positive quoted/billed counts; no shipment-level CarrierCostRecords present).")
                                    : "Authoritative Phase 7.5.6 freight evidence resolver (lifecycle replacement Reconciled > ActualConfirmed > Invoiced, cross-date quote matching, package cohort completeness).",
                                obs.EvidenceKey,
                                obs.FacilityId, fCode, fTz, fDate, obs.ClientId ?? scope.ClientId, obs.CurrencyCode,
                                DateTime.SpecifyKind(obs.ObservedAtUtc, DateTimeKind.Utc),
                                "/app/analytics/transportation"));
                        }
                    }
                }
            }
            else
            {
                freightLimitationNote = "Buy-side freight cost variance insights hidden (requires Staff + TransportationFinancialView).";
            }

            recommendations.AddRange(transRecs);
            var transStatus = (hasInsufficientCarrierSample || hasInsufficientFreight) &&
                              (transRecs.Count == 0 || transRecs.All(r => r.EvidenceStatus == "InsufficientEvidence"))
                ? "InsufficientEvidence"
                : transRecs.Count == 0
                    ? "NoExceptions"
                    : transRecs.All(r => r.EvidenceStatus == "Stale")
                        ? "Stale"
                        : transRecs.All(r => r.EvidenceStatus == "Unverified")
                            ? "Unverified"
                            : (hasInsufficientCarrierSample || hasInsufficientFreight || transRecs.Any(r => r.EvidenceStatus is "Unverified" or "Partial" or "Stale"))
                                ? "Partial"
                                : "Authoritative";
            domainStatuses.Add(new(
                "Transportation",
                "Authorized",
                transStatus,
                latestTransTs ?? (openOrders.Count > 0 ? now : null),
                transRecs.Count,
                freightLimitationNote));
        }

        // 5. PROFITABILITY & COST-TO-SERVE (Strictly Staff-only! ProfitabilityView; Native Currency Partitions Only!)
        if (!isStaffCaller)
        {
            domainStatuses.Add(new(
                "Profitability",
                "StaffOnlyRestricted",
                "Unavailable",
                null,
                0,
                "Profitability, direct labor cost pools, and buy-side margin analytics are strictly internal 3PL staff-only views."));
        }
        else if (!HasPerm(caller, Permissions.Analytics.ProfitabilityView))
        {
            domainStatuses.Add(new(
                "Profitability",
                "RestrictedByPermission",
                "Unavailable",
                null,
                0,
                $"Requires '{Permissions.Analytics.ProfitabilityView}' permission."));
        }
        else
        {
            var profQ = db.DailyClientProfitabilityPartitions.IgnoreQueryFilters().AsNoTracking()
                .Where(p => facilityIds.Contains(p.FacilityId) && p.DateUtc >= start && p.DateUtc <= end);
            if (scope.ClientId.HasValue) profQ = profQ.Where(p => p.ClientId == scope.ClientId.Value);

            // P757-F02-R01: Aggregate COMPLETE profitability partitions in scope before applying recommendation display limits!
            var partRows = await profQ.OrderByDescending(p => p.DateUtc).ToListAsync(ct);
            var profRecs = new List<DecisionRecommendationDto>();
            DateTime? latestProfTs = partRows.Count > 0 ? DateTime.SpecifyKind(partRows.Max(p => p.DateUtc), DateTimeKind.Utc) : null;
            var isProfStale = latestProfTs.HasValue && latestProfTs.Value.Date < staleThresholdDate;
            var hasPartialOnly = false;
            var skippedInactiveCurrency = false;

            foreach (var grp in partRows
                .GroupBy(p => new { p.FacilityId, p.ClientId, Currency = (p.CurrencyCode ?? "UNKNOWN").Trim().ToUpperInvariant() }))
            {
                if (activeCurrencyCodes.Count == 0 || !activeCurrencyCodes.Contains(grp.Key.Currency))
                {
                    skippedInactiveCurrency = true;
                    continue;
                }

                var rows = grp.ToList();
                var hasAnyRevenue = rows.Any(r => r.HasRevenueEvidence);
                var hasAnyCost = rows.Any(r => r.HasAuthoritativeCostEvidence);
                if (!hasAnyRevenue && !hasAnyCost)
                {
                    continue;
                }

                var netRev = rows.Sum(r => r.NetOperatingRevenue);
                var hasCompleteCost = rows.All(r => r.HasAuthoritativeCostEvidence && r.AuthoritativeContribution.HasValue);
                var unresolvedTax = rows.Sum(r => r.UnresolvedTaxCreditNotesCount);
                decimal? contrib = hasCompleteCost ? rows.Sum(r => r.AuthoritativeContribution!.Value) : null;
                var grpTs = DateTime.SpecifyKind(rows.Max(r => r.DateUtc), DateTimeKind.Utc);
                var rowEvStatus = grpTs.Date < staleThresholdDate ? "Stale" : "Partial";
                var (fCode, fTz, fDate) = GetFacDisplay(grp.Key.FacilityId);

                if (unresolvedTax > 0 || !hasCompleteCost)
                {
                    hasPartialOnly = true;
                    profRecs.Add(new(
                        $"PROF-INC-{grp.Key.FacilityId:N}-{grp.Key.ClientId:N}-{grp.Key.Currency}",
                        "Profitability",
                        unresolvedTax > 0 ? "High" : "Medium",
                        rowEvStatus,
                        $"Incomplete profitability cost/tax evidence ({grp.Key.Currency}) at {fCode}",
                        $"Net operating revenue is {netRev:N2} {grp.Key.Currency}; authoritative contribution unavailable ({unresolvedTax} unresolved tax credit note(s)).",
                        "Advisory: Reconcile carrier bills and tax credit notes before commercial margin review. PartialContribution — excludes overhead.",
                        "Canonical DailyClientProfitabilityPartition native currency partition (no cross-currency summing).",
                        $"ProfitabilityPartition {grp.Key.Currency}",
                        grp.Key.FacilityId, fCode, fTz, fDate, grp.Key.ClientId, grp.Key.Currency,
                        grpTs,
                        "/app/analytics/profitability"));
                }
                else if (contrib.HasValue && (netRev < 0m || contrib.Value < 0m))
                {
                    profRecs.Add(new(
                        $"PROF-NEG-{grp.Key.FacilityId:N}-{grp.Key.ClientId:N}-{grp.Key.Currency}",
                        "Profitability",
                        "Critical",
                        rowEvStatus,
                        $"Negative PartialContribution ({contrib.Value:N2} {grp.Key.Currency}) at {fCode}",
                        $"Net operating revenue {netRev:N2} {grp.Key.Currency} with PartialContribution {contrib.Value:N2} {grp.Key.Currency} (excludes overhead and unallocated costs).",
                        "Advisory: Review rate card billing, credit notes, and direct cost allocation with commercial finance.",
                        "Canonical DailyClientProfitabilityPartition native currency ledger.",
                        $"ProfitabilityPartition {grp.Key.Currency}",
                        grp.Key.FacilityId, fCode, fTz, fDate, grp.Key.ClientId, grp.Key.Currency,
                        grpTs,
                        "/app/analytics/profitability"));
                }
            }

            recommendations.AddRange(profRecs);
            var profStatus = partRows.Count == 0 || (profRecs.Count == 0 && (skippedInactiveCurrency || partRows.All(r => !r.HasRevenueEvidence && !r.HasAuthoritativeCostEvidence)))
                ? "InsufficientEvidence"
                : isProfStale
                    ? "Stale"
                    : profRecs.Count > 0 || hasPartialOnly ? "Partial" : "NoExceptions";
            domainStatuses.Add(new(
                "Profitability",
                "Authorized",
                profStatus,
                latestProfTs,
                profRecs.Count,
                partRows.Count == 0
                    ? "No canonical profitability partitions in scope."
                    : skippedInactiveCurrency
                        ? "One or more profitability partitions used inactive/unknown currency codes and were suppressed (fail-closed)."
                        : isProfStale
                            ? "Latest profitability partition is older than 7 days (Stale)."
                            : "All profitability figures represent PartialContribution in native currency partitions only."));
        }

        // 6. MONITORING & CONTROL TOWER ESCALATIONS (MonitoringView or ControlTowerView; domain-confidential!)
        if (!HasAnyPerm(caller, Permissions.Analytics.MonitoringView, Permissions.Analytics.ControlTowerView))
        {
            domainStatuses.Add(new(
                "Monitoring",
                "RestrictedByPermission",
                "Unavailable",
                null,
                0,
                $"Requires '{Permissions.Analytics.MonitoringView}' or '{Permissions.Analytics.ControlTowerView}'."));
        }
        else
        {
            var monRecs = new List<DecisionRecommendationDto>();
            DateTime? latestMonTs = null;

            if (HasPerm(caller, Permissions.Analytics.MonitoringView))
            {
                var alertQ = db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => facilityIds.Contains(a.FacilityId) && a.IsActiveOccurrence &&
                                (a.Status == MonitoringAlertStatus.Active || a.Status == MonitoringAlertStatus.Acknowledged));
                if (scope.ClientId.HasValue)
                {
                    alertQ = alertQ.Where(a => a.ClientId == scope.ClientId.Value && a.ObservationScope != "FacilityWide");
                }

                // P757-F01-R01: Enforce domain confidentiality in SQL BEFORE ordering and Take(50) truncation
                // so restricted financial/internal alerts can never crowd out authorized alerts!
                var restrictedCategories = new List<string>();
                if (!(isStaffCaller && HasPerm(caller, Permissions.Analytics.ProfitabilityView)))
                    restrictedCategories.Add("ProfitabilityFinancial");
                if (!(isStaffCaller && HasPerm(caller, Permissions.Analytics.TransportationFinancialView)))
                    restrictedCategories.Add("TransportationFinancial");
                if (!(isStaffCaller && HasPerm(caller, Permissions.Analytics.WorkforceView)))
                    restrictedCategories.Add("Workforce");
                if (!(isStaffCaller && HasAnyPerm(caller, Permissions.Analytics.WarehouseHeatmapView, Permissions.Analytics.SlottingView)))
                    restrictedCategories.Add("SpaceAndSlotting");
                if (restrictedCategories.Count > 0)
                {
                    alertQ = alertQ.Where(a => !restrictedCategories.Contains(a.CategorySnapshot));
                }

                var authorizedAlerts = await alertQ
                    .OrderByDescending(a => a.Severity)
                    .ThenByDescending(a => a.LastObservedAtUtc)
                    .Take(5)
                    .ToListAsync(ct);

                if (authorizedAlerts.Count > 0)
                    latestMonTs = DateTime.SpecifyKind(authorizedAlerts.Max(a => a.LastObservedAtUtc), DateTimeKind.Utc);

                foreach (var alert in authorizedAlerts)
                {
                    var (fCode, fTz, fDate) = GetFacDisplay(alert.FacilityId);
                    var pri = alert.Severity switch
                    {
                        MonitoringSeverity.Critical => "Critical",
                        MonitoringSeverity.High => "High",
                        MonitoringSeverity.Medium => "Medium",
                        _ => "Low"
                    };
                    // P757-F03-R01: Explicit evidence classification mapping (never promote UnverifiedSummaryVariance to Authoritative!)
                    var evStatus = alert.EvidenceAvailabilityStatus switch
                    {
                        var s when s.Contains("Stale", StringComparison.OrdinalIgnoreCase) => "Stale",
                        var s when s.Contains("Unverified", StringComparison.OrdinalIgnoreCase) => "Unverified",
                        var s when s.Contains("Insufficient", StringComparison.OrdinalIgnoreCase) => "InsufficientEvidence",
                        var s when s.Contains("Partial", StringComparison.OrdinalIgnoreCase) => "Partial",
                        "Authoritative" or "AuthoritativeMatchedFreight" or "AuthoritativeBusinessCalendarSla" or "AuthoritativeLive" => "Authoritative",
                        _ => "Unverified"
                    };
                    monRecs.Add(new(
                        $"MON-ALERT-{alert.Id:N}",
                        "Monitoring",
                        pri,
                        evStatus,
                        $"[{alert.Status}] {alert.RuleNameSnapshot} ({alert.ObservedValue:N2} {alert.ThresholdUnitSnapshot})",
                        alert.Explanation,
                        "Advisory: Inspect alert evidence timeline and transition status in Monitoring & Alerts (never auto-mutated).",
                        $"Rule v{alert.RuleVersionSnapshot} ({alert.MetricSnapshot} {alert.ComparisonSnapshot} {alert.ThresholdSnapshot:N2}).",
                        $"Alert #{alert.OccurrenceNumber} ({alert.EvidenceAvailabilityStatus})",
                        alert.FacilityId, fCode, fTz, fDate,
                        alert.ObservationScope == "FacilityWide" ? null : alert.ClientId,
                        alert.CurrencyCodeSnapshot,
                        DateTime.SpecifyKind(alert.LastObservedAtUtc, DateTimeKind.Utc),
                        "/app/analytics/monitoring"));
                }
            }

            if (HasPerm(caller, Permissions.Analytics.ControlTowerView))
            {
                var packQ = db.PackingSessions.AsNoTracking()
                    .Where(p => facilityIds.Contains(p.FacilityId) && !p.IsDeleted &&
                                (p.Status == PackingSessionStatus.Active || p.Status == PackingSessionStatus.Suspended) &&
                                p.StartedAtUtc <= now.AddMinutes(-60));
                var shipQ = db.Shipments.AsNoTracking()
                    .Where(s => facilityIds.Contains(s.FacilityId) && !s.IsDeleted &&
                                s.Status == ShipmentStatus.ReadyForDispatch &&
                                (s.SnapshotCapturedAtUtc ?? s.CreatedAt) <= now.AddMinutes(-90));
                if (scope.ClientId.HasValue)
                {
                    packQ = packQ.Where(p => p.ClientId == scope.ClientId.Value);
                    shipQ = shipQ.Where(s => s.ClientId == scope.ClientId.Value);
                }

                var stalledPackingCount = await packQ.CountAsync(ct);
                var stalledDispatchCount = await shipQ.CountAsync(ct);

                if (stalledPackingCount > 0 || stalledDispatchCount > 0)
                {
                    if (!latestMonTs.HasValue || now > latestMonTs.Value) latestMonTs = now;
                    var (fCode, fTz, fDate) = GetFacDisplay(effectiveFacilityId);
                    monRecs.Add(new(
                        $"CT-FLOW-BOTTLENECK",
                        "Monitoring",
                        stalledDispatchCount > 5 || stalledPackingCount > 5 ? "Critical" : "High",
                        "Authoritative",
                        $"Floor flow delay detected ({stalledPackingCount} aging pack, {stalledDispatchCount} aging dispatch)",
                        $"{stalledPackingCount} packing session(s) > 60m and {stalledDispatchCount} staged ReadyForDispatch shipment(s) > 90m.",
                        "Advisory: Inspect Control Tower Bottleneck Diagnostics and dispatch dock staging queues.",
                        "Live operational query on PackingSessions and ReadyForDispatch Shipments.",
                        "ControlTower Floor Bottlenecks",
                        effectiveFacilityId, fCode, fTz, fDate, scope.ClientId, null,
                        now,
                        "/app/dashboard"));
                }
            }

            recommendations.AddRange(monRecs);
            var monStatus = monRecs.Count == 0
                ? "NoExceptions"
                : monRecs.All(r => r.EvidenceStatus == "Stale")
                    ? "Stale"
                    : monRecs.All(r => r.EvidenceStatus == "Unverified")
                        ? "Unverified"
                        : monRecs.Any(r => r.EvidenceStatus is "Stale" or "Partial" or "Unverified" or "InsufficientEvidence")
                            ? "Partial"
                            : "Authoritative";
            domainStatuses.Add(new(
                "Monitoring",
                "Authorized",
                monStatus,
                latestMonTs,
                monRecs.Count,
                HasPerm(caller, Permissions.Analytics.MonitoringView)
                    ? null
                    : "Monitoring alert feed restricted; showing authorized Control Tower operational bottlenecks only."));
        }

        var sortedRecs = recommendations
            .OrderBy(r => PriorityWeight(r.Priority))
            .ThenBy(r => EvidenceRank(r.EvidenceStatus))
            .ThenByDescending(r => r.ObservedAtUtc)
            .ThenBy(r => r.Domain, StringComparer.Ordinal)
            .ThenBy(r => r.RecommendationId, StringComparer.Ordinal)
            .ToList();

        var authorizedCount = domainStatuses.Count(d => d.AccessStatus == "Authorized");
        var restrictedCount = domainStatuses.Count - authorizedCount;
        var insufficientCount = domainStatuses.Count(d => d.AccessStatus == "Authorized" && d.EvidenceStatus is "InsufficientEvidence" or "Stale" or "Partial" or "Unverified");

        var hasAnyAuthorizedEvidence = domainStatuses.Any(d => d.AccessStatus == "Authorized" && d.EvidenceStatus != "InsufficientEvidence");
        var freshness = !hasAnyAuthorizedEvidence
            ? DataFreshnessStatus.Unavailable
            : domainStatuses.Any(d => d.EvidenceStatus == "Stale")
                ? DataFreshnessStatus.Stale
                : DataFreshnessStatus.Live;

        var readiness = sortedRecs.Count == 0 && domainStatuses.Where(d => d.AccessStatus == "Authorized").All(d => d.EvidenceStatus == "InsufficientEvidence")
            ? "InsufficientEvidence"
            : freshness == DataFreshnessStatus.Stale
                ? "Stale"
                : insufficientCount > 0 || restrictedCount > 0
                    ? "Partial"
                    : sortedRecs.Count == 0 ? "NoExceptions" : "Authoritative";

        var summary = new DecisionOverviewSummaryDto(
            TotalRecommendations: sortedRecs.Count,
            CriticalCount: sortedRecs.Count(r => r.Priority == "Critical"),
            HighCount: sortedRecs.Count(r => r.Priority == "High"),
            MediumCount: sortedRecs.Count(r => r.Priority == "Medium"),
            LowCount: sortedRecs.Count(r => r.Priority == "Low"),
            AuthorizedDomainsCount: authorizedCount,
            RestrictedDomainsCount: restrictedCount,
            InsufficientEvidenceDomainsCount: insufficientCount);

        return new ConsolidatedDecisionOverviewDto(
            FacilityId: effectiveFacilityId,
            FacilityCode: primaryFacilityMeta?.FacilityCode,
            FacilityTimezone: topTimezone,
            FacilityLocalDate: topLocalDate,
            ClientId: scope.ClientId,
            StartDateUtc: start,
            EndDateUtc: end,
            EvaluatedAtUtc: now,
            FreshnessStatus: freshness,
            OverallReadinessStatus: readiness,
            IsAdvisoryOnly: true,
            AdvisoryDisclaimer: AdvisoryDisclaimerText,
            Summary: summary,
            DomainStatuses: domainStatuses,
            Recommendations: sortedRecs,
            LaborPreview: laborPreview,
            CarrierBenchmarks: carrierBenchmarks);
    }
}
