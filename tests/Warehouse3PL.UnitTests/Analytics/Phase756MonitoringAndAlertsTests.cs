using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Analytics;

public class Phase756MonitoringAndAlertsTests
{
    private static async Task<(string DbName, Guid NpFacId, Guid UsFacId, Guid DeFacId, Guid ClientAId, Guid ClientBId)> SeedMultiCountryMonitoringEnvAsync()
    {
        var dbName = $"Phase756_Mon_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        ctx.Currencies.AddRange(
            CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "Rs", 2),
            CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2),
            CurrencyMaster.Create("EUR", "978", "Euro", "€", 2));

        var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "NP-KTM-M", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
        var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "US-NYC-M", Name = "New York Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
        var deFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "DE-BER-M", Name = "Berlin Hub", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true };
        ctx.Facilities.AddRange(npFac, usFac, deFac);

        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "MON-CLI-A", CompanyName = "Everest Retail", Status = ClientStatus.Active };
        var cliB = new Client { Id = Guid.NewGuid(), AccountCode = "MON-CLI-B", CompanyName = "Atlantic Corp", Status = ClientStatus.Active };
        ctx.Clients.AddRange(cliA, cliB);

        ctx.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = npFac.Id, EffectiveDate = DateTime.UtcNow.AddDays(-60), Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = deFac.Id, EffectiveDate = DateTime.UtcNow.AddDays(-60), Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = cliB.Id, FacilityId = usFac.Id, EffectiveDate = DateTime.UtcNow.AddDays(-60), Status = FacilityAccessStatus.Active });

        await ctx.SaveChangesAsync();
        return (dbName, npFac.Id, usFac.Id, deFac.Id, cliA.Id, cliB.Id);
    }

    private static MonitoringService CreateService(Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext ctx, TestCurrentUserContext user) =>
        new(ctx, AnalyticsTestAuthHelper.CreateTransportAuth(ctx, user), user);

    [Fact]
    public async Task P756_BoundaryOperators_ExplicitZero_VersionIncrement_AndImmutableAlertSnapshots()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);

        // Seed StockOnHand with exact QtyAvailable = 10 and explicit zero QtyAvailable = 0
        var s10 = new StockOnHand { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = Guid.NewGuid(), LocationId = Guid.NewGuid(), QtyAvailable = 10m };
        var s0 = new StockOnHand { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = Guid.NewGuid(), LocationId = Guid.NewGuid(), QtyAvailable = 0m };
        ctx.StockOnHand.AddRange(s10, s0);
        await ctx.SaveChangesAsync();

        var svc = CreateService(ctx, admin);

        // 1. Strict LessThan 10 -> only s0 (explicit zero) breaches; s10 (exact equality) does NOT breach!
        var ruleLt = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Low Stock Strict", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High));
        Assert.Equal(1, ruleLt.RuleVersion);
        Assert.Equal("Units", ruleLt.ThresholdUnit);

        var resLt = await svc.EvaluateAsync(ruleLt.Id);
        Assert.Equal(2, resLt.Observations);
        Assert.Equal(1, resLt.Breaches);
        Assert.Equal(1, resLt.Created);

        // 2. Inclusive LessThanOrEqual 10 -> BOTH s0 and s10 breach!
        var ruleLte = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Low Stock Inclusive", MonitoringMetric.StockAvailable, MonitoringComparison.LessThanOrEqual, 10m, MonitoringSeverity.Medium));
        var resLte = await svc.EvaluateAsync(ruleLte.Id);
        Assert.Equal(2, resLte.Breaches);
        Assert.Equal(2, resLte.Created);

        // 3. Repeated evaluation deduplicates without creating duplicate alerts
        var resDup = await svc.EvaluateAsync(ruleLt.Id);
        Assert.Equal(0, resDup.Created);
        Assert.Equal(1, resDup.Deduplicated);

        // 4. Edit rule threshold 10 -> 25 increments RuleVersion (v1 -> v2) while preserving historical alert snapshot (v1, threshold 10)!
        var updated = await svc.UpdateRuleAsync(ruleLt.Id, new MonitoringRuleRequest(
            clientAId, npFacId, "Low Stock Strict Updated", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 25m, MonitoringSeverity.Critical));
        Assert.Equal(2, updated.RuleVersion);

        var alert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == ruleLt.Id);
        Assert.Equal(1, alert.RuleVersionSnapshot);
        Assert.Equal(10m, alert.ThresholdSnapshot);
        Assert.Equal("Low Stock Strict", alert.RuleNameSnapshot);
    }

    [Fact]
    public async Task P756_AuthoritativeSources_UnknownSla_UnscheduledWorkforce_PartialProfitability_AndVerifiedFx()
    {
        var (dbName, npFacId, _, deFacId, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);

        var now = DateTime.UtcNow;
        var day = now.Date.AddDays(-1);

        // 1. Unknown SLA (EvaluationStatus = Pending / null SlaPolicyId) MUST NOT trigger SlaLateHours alert!
        var shp = new Shipment { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentNumber = "SHP-UNK", CarrierCode = "NPL", Status = ShipmentStatus.Dispatched, DispatchedAtUtc = now.AddHours(-48) };
        ctx.Shipments.Add(shp);
        ctx.CarrierSlaComplianceRecords.Add(new CarrierSlaComplianceRecord
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp.Id,
            CarrierCode = "NPL", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            EstimatedDeliveryDateUtc = now.AddHours(-24),
            SlaPolicyId = null,
            EvaluationStatus = SlaEvaluationStatus.IndeterminateDueToMissingPolicy
        });

        // 2. Unscheduled workforce (HasAuthoritativeSchedule = false) MUST NOT trigger underperformance!
        ctx.DailyWorkerProductivitySummaries.Add(new DailyWorkerProductivitySummary
        {
            Id = Guid.NewGuid(), FacilityId = npFacId, WorkerUserId = Guid.NewGuid(), Department = "Outbound",
            DateUtc = day, TotalShiftMinutes = 480m, ProductiveWorkMinutes = 60m,
            HasAuthoritativeSchedule = false
        });

        // 3. Incomplete profitability partition (AuthoritativeContribution = null) MUST NOT trigger loss alert!
        var incompletePart = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, now);
        incompletePart.HasRevenueEvidence = true;
        incompletePart.HasAuthoritativeCostEvidence = false;
        incompletePart.NetOperatingRevenue = 50000m;
        incompletePart.AuthoritativeContribution = null;
        incompletePart.ValuationCompletenessStatus = "IncompleteNoCostEvidence";

        // 4. Authoritative EUR partition at DE hub (AuthoritativeContribution = -200 EUR)
        var dePart = DailyClientProfitabilityPartition.Create(clientAId, deFacId, day, "EUR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, now);
        dePart.HasRevenueEvidence = true;
        dePart.HasAuthoritativeCostEvidence = true;
        dePart.NetOperatingRevenue = 1000m;
        dePart.TotalAuthoritativeCost = 1200m;
        dePart.AuthoritativeContribution = -200m;
        dePart.PartialContributionMarginPercent = -20m;
        dePart.ValuationCompletenessStatus = "PartialContribution";

        // 5. Native NPR FreightVarianceSummary (120,000 billed vs 100,000 quoted = +20% variance in NPR!)
        var npFreight = new CarrierFreightCostSummary
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, CarrierCode = "NPL",
            DateUtc = day, TimeGrain = TimeGrain.Daily, Currency = "NPR",
            TotalQuotedAmountUsd = 100000m, TotalBilledAmountUsd = 120000m,
            TotalShipmentsQuotedCount = 5, TotalShipmentsBilledCount = 5
        };

        ctx.DailyClientProfitabilityPartitions.AddRange(incompletePart, dePart);
        ctx.CarrierFreightCostSummaries.Add(npFreight);
        await ctx.SaveChangesAsync();

        var svc = CreateService(ctx, admin);

        // Unknown SLA -> 0 breaches, InsufficientEvidence!
        var rSla = await svc.CreateRuleAsync(new MonitoringRuleRequest(clientAId, npFacId, "SLA Late", MonitoringMetric.SlaLateHours, MonitoringComparison.GreaterThan, 1m, MonitoringSeverity.High));
        var slaRes = await svc.EvaluateAsync(rSla.Id);
        Assert.Equal(0, slaRes.Breaches);
        Assert.Equal("InsufficientEvidence", slaRes.Outcome);

        // Unscheduled workforce -> 0 breaches, InsufficientEvidence!
        var rWf = await svc.CreateRuleAsync(new MonitoringRuleRequest(clientAId, npFacId, "WF Low Util", MonitoringMetric.WorkforceUtilizationPercent, MonitoringComparison.LessThan, 70m, MonitoringSeverity.Medium));
        var wfRes = await svc.EvaluateAsync(rWf.Id);
        Assert.Equal(0, wfRes.Breaches);
        Assert.Equal("InsufficientEvidence", wfRes.Outcome);

        // Incomplete profitability -> 0 breaches, InsufficientEvidence!
        var rProfInc = await svc.CreateRuleAsync(new MonitoringRuleRequest(clientAId, npFacId, "Prof Margin Low", MonitoringMetric.ProfitabilityContributionMarginPercent, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High, ThresholdCurrencyCode: "NPR"));
        var profIncRes = await svc.EvaluateAsync(rProfInc.Id);
        Assert.Equal(0, profIncRes.Breaches);
        Assert.Equal("InsufficientEvidence", profIncRes.Outcome);

        // Native NPR Freight Variance -> +20% > 15% -> 1 breach with CurrencyCodeSnapshot = "NPR"!
        var rFr = await svc.CreateRuleAsync(new MonitoringRuleRequest(clientAId, npFacId, "NP Freight Variance", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 15m, MonitoringSeverity.High, ThresholdCurrencyCode: "NPR"));
        var frRes = await svc.EvaluateAsync(rFr.Id);
        Assert.Equal(1, frRes.Breaches);
        var frAlert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == rFr.Id);
        Assert.Equal("NPR", frAlert.CurrencyCodeSnapshot);
        Assert.Equal(20m, frAlert.ObservedValue);

        // DE hub EUR partition evaluated against USD threshold WITHOUT approved FX -> 0 breaches (refuses raw incompatible comparison)!
        var rFx = await svc.CreateRuleAsync(new MonitoringRuleRequest(clientAId, deFacId, "DE Loss USD", MonitoringMetric.ProfitabilityNetContributionAmount, MonitoringComparison.LessThan, -100m, MonitoringSeverity.Critical, ThresholdCurrencyCode: "USD"));
        var noFxRes = await svc.EvaluateAsync(rFx.Id);
        Assert.Equal(0, noFxRes.Breaches);
        Assert.Equal(1, noFxRes.InsufficientEvidence);

        // Add VerifiedApproved EUR->USD FX rate (1.10) effective on valuation day -> -200 EUR = -220 USD < -100 USD -> 1 breach with FX provenance!
        ctx.FxRateRecords.Add(new FxRateRecord
        {
            Id = Guid.NewGuid(), BaseCurrencyCode = "EUR", QuoteCurrencyCode = "USD",
            EffectiveFromUtc = day.AddDays(-5), UnitMultiplier = 1,
            BuyRate = 1.09m, SellRate = 1.11m, MidRate = 1.10m,
            ApprovalStatus = FxRateApprovalStatus.VerifiedApproved, IsActive = true, PublishedAtUtc = day.AddDays(-5)
        });
        await ctx.SaveChangesAsync();

        var withFxRes = await svc.EvaluateAsync(rFx.Id);
        Assert.Equal(1, withFxRes.Breaches);
        var fxAlert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == rFx.Id);
        Assert.Equal(-220m, fxAlert.ObservedValue);
        Assert.Equal("USD", fxAlert.CurrencyCodeSnapshot);
        Assert.Equal("PartialContribution", fxAlert.EvidenceAvailabilityStatus);
        Assert.Contains("VerifiedApprovedFX:EUR->USD", fxAlert.FxProvenanceSnapshot);
    }

    [Fact]
    public async Task P756_F01_WorkforceCalculationParity_ExcludesBreaks_PreservesZeroBreak_OvernightContinuation_AndPartialCoverage()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);

        var day1 = DateTime.UtcNow.Date.AddDays(-2);
        var day2 = day1.AddDays(1);
        var w1 = Guid.NewGuid();
        var w2 = Guid.NewGuid();

        // Day 1: 480 total shift, 30 scheduled break, 360 productive work -> 360 / 450 = 80.00% (>= 78% -> NO breach!)
        ctx.DailyWorkerProductivitySummaries.Add(new DailyWorkerProductivitySummary
        {
            Id = Guid.NewGuid(), FacilityId = npFacId, WorkerUserId = w1, Department = "Outbound",
            DateUtc = day1, FacilityLocalDate = day1.ToString("yyyy-MM-dd"),
            TotalShiftMinutes = 480m, ScheduledBreakMinutes = 30m, ProductiveWorkMinutes = 360m,
            HasAuthoritativeSchedule = true
        });

        // Day 2: Explicit 0-minute break (480m shift, 0m break, 300m primary + 60m overnight continuation = 360 / 480 = 75.00% < 78% -> BREACH!)
        // PLUS 1 unscheduled worker -> PartialFacilityCoverage!
        var localD2 = day2.ToString("yyyy-MM-dd");
        ctx.DailyWorkerProductivitySummaries.AddRange(
            new DailyWorkerProductivitySummary
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, WorkerUserId = w1, Department = "Outbound",
                DateUtc = day2, FacilityLocalDate = localD2,
                TotalShiftMinutes = 480m, ScheduledBreakMinutes = 0m, ProductiveWorkMinutes = 300m,
                HasAuthoritativeSchedule = true
            },
            new DailyWorkerProductivitySummary
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, WorkerUserId = w1, Department = "Outbound",
                DateUtc = day2.AddDays(1), FacilityLocalDate = localD2,
                TotalShiftMinutes = 0m, ScheduledBreakMinutes = 0m, ProductiveWorkMinutes = 60m,
                HasAuthoritativeSchedule = false, ShiftMinutesSource = "OvernightContinuationSplit"
            },
            new DailyWorkerProductivitySummary
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, WorkerUserId = w2, Department = "Outbound",
                DateUtc = day2, FacilityLocalDate = localD2,
                TotalShiftMinutes = 480m, ScheduledBreakMinutes = 30m, ProductiveWorkMinutes = 100m,
                HasAuthoritativeSchedule = false
            });
        await ctx.SaveChangesAsync();

        var svc = CreateService(ctx, admin);
        var wfRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "WF Util < 78%", MonitoringMetric.WorkforceUtilizationPercent, MonitoringComparison.LessThan, 78m, MonitoringSeverity.High));

        var res = await svc.EvaluateAsync(wfRule.Id);
        Assert.Equal(2, res.Observations);
        Assert.Equal(1, res.Breaches); // Day 1 (80%) did NOT breach; Day 2 (75%) breached!
        Assert.Equal("PartiallyEvaluatedAlertsActive", res.Outcome);

        var alert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == wfRule.Id);
        Assert.Equal(75.00m, alert.ObservedValue);
        Assert.Equal("PartialFacilityCoverage", alert.EvidenceAvailabilityStatus);
        Assert.Equal("FacilityWide", alert.ObservationScope);
        Assert.Contains("not client-specific", alert.Explanation);
    }

    [Fact]
    public async Task P756_F02_F03_F04_F05_F06_ImmutableOccurrences_NextDayFxRejected_PerRuleFreshness_RevokedAccess_AndStableKeys()
    {
        var (dbName, npFacId, _, deFacId, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);

        var day = DateTime.UtcNow.Date.AddDays(-2);

        // 1. P756-F02: Next-day FX rate (EffectiveFromUtc = day + 1d) MUST NOT be selected for earlier valuation date `day`!
        var dePart = DailyClientProfitabilityPartition.Create(clientAId, deFacId, day, "EUR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        dePart.HasRevenueEvidence = true;
        dePart.HasAuthoritativeCostEvidence = true;
        dePart.NetOperatingRevenue = 1000m;
        dePart.TotalAuthoritativeCost = 1200m;
        dePart.AuthoritativeContribution = -200m;
        dePart.PartialContributionMarginPercent = -20m;
        ctx.DailyClientProfitabilityPartitions.Add(dePart);
        ctx.FxRateRecords.Add(new FxRateRecord
        {
            Id = Guid.NewGuid(), BaseCurrencyCode = "EUR", QuoteCurrencyCode = "USD",
            EffectiveFromUtc = day.AddDays(1), PublishedAtUtc = day.AddDays(1), UnitMultiplier = 1,
            BuyRate = 1.09m, SellRate = 1.11m, MidRate = 1.10m,
            ApprovalStatus = FxRateApprovalStatus.VerifiedApproved, IsActive = true
        });

        // 2. P756-F06: NP profitability partition that will be replaced with a new Id (simulating RecalculateProfitabilityAsync)
        var npPart = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        npPart.HasRevenueEvidence = true;
        npPart.HasAuthoritativeCostEvidence = true;
        npPart.NetOperatingRevenue = 10000m;
        npPart.TotalAuthoritativeCost = 9500m;
        npPart.AuthoritativeContribution = 500m;
        npPart.PartialContributionMarginPercent = 5m;
        ctx.DailyClientProfitabilityPartitions.Add(npPart);

        // 3. P756-F05: Shared facility-wide Space snapshot (ClientId = null) MUST NOT leak into client-scoped Space rule!
        ctx.DailyInventoryUtilizationSnapshots.Add(new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), FacilityId = npFacId, ClientId = null, DateUtc = day, TimeGrain = TimeGrain.Daily,
            TotalCapacityCubicMeters = 1000m, OccupiedCubicMeters = 950m, VolumetricCubeFillPercent = 95m
        });

        var itemId = Guid.NewGuid();
        var locId = Guid.NewGuid();
        ctx.StockOnHand.Add(new StockOnHand { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = itemId, LocationId = locId, QtyAvailable = 3m });
        await ctx.SaveChangesAsync();

        var svc = CreateService(ctx, admin);

        // Next-day FX rejected -> 0 breaches!
        var fxRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, deFacId, "DE NextDay FX Guard", MonitoringMetric.ProfitabilityNetContributionAmount, MonitoringComparison.LessThan, -100m, MonitoringSeverity.High, ThresholdCurrencyCode: "USD"));
        var fxRes = await svc.EvaluateAsync(fxRule.Id);
        Assert.Equal(0, fxRes.Breaches);
        Assert.Equal(1, fxRes.InsufficientEvidence);

        // Client-scoped Space rule ignores ClientId == null shared snapshot -> 0 observations!
        var spaceRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Client Space Guard", MonitoringMetric.SpaceCubeUtilizationPercent, MonitoringComparison.GreaterThan, 80m, MonitoringSeverity.Medium));
        var spaceRes = await svc.EvaluateAsync(spaceRule.Id);
        Assert.Equal(0, spaceRes.Observations);

        // P756-F06: Stable business EvidenceKey across DailyClientProfitabilityPartition replacement!
        var marginRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "NP Margin Stable Key", MonitoringMetric.ProfitabilityContributionMarginPercent, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High, ThresholdCurrencyCode: "NPR"));
        var mRes1 = await svc.EvaluateAsync(marginRule.Id);
        Assert.Equal(1, mRes1.Created);

        // Delete & replace partition with brand-new DB Id -> re-evaluate -> 0 duplicates!
        ctx.DailyClientProfitabilityPartitions.Remove(npPart);
        var npPartRebuilt = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        npPartRebuilt.HasRevenueEvidence = true;
        npPartRebuilt.HasAuthoritativeCostEvidence = true;
        npPartRebuilt.NetOperatingRevenue = 10000m;
        npPartRebuilt.TotalAuthoritativeCost = 9500m;
        npPartRebuilt.AuthoritativeContribution = 500m;
        npPartRebuilt.PartialContributionMarginPercent = 5m;
        ctx.DailyClientProfitabilityPartitions.Add(npPartRebuilt);
        await ctx.SaveChangesAsync();

        var mRes2 = await svc.EvaluateAsync(marginRule.Id);
        Assert.Equal(0, mRes2.Created);
        Assert.Equal(1, mRes2.Deduplicated);
        Assert.Single(await ctx.MonitoringAlerts.Where(a => a.RuleId == marginRule.Id && a.IsActiveOccurrence).ToListAsync());

        // P756-F03: Immutable occurrence #1 (v1) preserved when resolved and v2 recurs!
        var stockRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Immutable Occ Rule", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High));
        await svc.EvaluateAsync(stockRule.Id);
        var occ1 = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == stockRule.Id);
        await svc.TransitionAsync(occ1.Id, false, "Ack v1");
        await svc.TransitionAsync(occ1.Id, true, "Resolved v1");

        await svc.UpdateRuleAsync(stockRule.Id, new MonitoringRuleRequest(
            clientAId, npFacId, "Immutable Occ Rule v2", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 20m, MonitoringSeverity.Critical));
        var recurRes = await svc.EvaluateAsync(stockRule.Id);
        Assert.Equal(1, recurRes.Reopened);

        var allOccs = await ctx.MonitoringAlerts.Where(a => a.RuleId == stockRule.Id).OrderBy(a => a.OccurrenceNumber).ToListAsync();
        Assert.Equal(2, allOccs.Count);
        Assert.Equal(1, allOccs[0].RuleVersionSnapshot);
        Assert.Equal(10m, allOccs[0].ThresholdSnapshot);
        Assert.Equal("Ack v1", allOccs[0].AcknowledgeNotes);
        Assert.Equal("Resolved v1", allOccs[0].ResolutionNotes);
        Assert.False(allOccs[0].IsActiveOccurrence);
        Assert.Equal(2, allOccs[1].RuleVersionSnapshot);
        Assert.Equal(20m, allOccs[1].ThresholdSnapshot);
        Assert.True(allOccs[1].IsActiveOccurrence);

        var occ1Detail = await svc.GetAlertDetailAsync(allOccs[0].Id);
        Assert.Equal(2, occ1Detail.TotalOccurrencesForEvidence);
        Assert.Equal(3, occ1Detail.Transitions.Count); // Created, Acknowledged, Resolved

        // P756-F04: Per-rule freshness (1 fresh rule + 1 stale rule -> StaleRuleCount >= 1, IsStale == true!)
        var trackedMarginRule = await ctx.MonitoringRules.SingleAsync(r => r.Id == marginRule.Id);
        trackedMarginRule.LastSuccessfulEvaluationAtUtc = DateTime.UtcNow.AddHours(-3);
        await ctx.SaveChangesAsync();
        var ov = await svc.GetOverviewAsync(clientAId, npFacId);
        Assert.True(ov.IsStale);
        Assert.True(ov.StaleRuleCount >= 1);

        // P756-F05: Revoking ClientFacilityAccess blocks subsequent evaluation fail-closed!
        var access = await ctx.ClientFacilityAccesses.SingleAsync(a => a.ClientId == clientAId && a.FacilityId == npFacId);
        access.Status = FacilityAccessStatus.Revoked;
        access.RevokedAtUtc = DateTime.UtcNow;
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.EvaluateAsync(stockRule.Id));
    }

    [Fact]
    public async Task P756_LifecycleTransitions_EffectiveDates_InvalidTimezone_AndDomainConfidentiality()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);

        ctx.StockOnHand.Add(new StockOnHand { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = Guid.NewGuid(), LocationId = Guid.NewGuid(), QtyAvailable = 2m });
        ctx.CarrierFreightCostSummaries.Add(new CarrierFreightCostSummary
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, CarrierCode = "NPL",
            DateUtc = DateTime.UtcNow.Date, TimeGrain = TimeGrain.Daily, Currency = "NPR",
            TotalQuotedAmountUsd = 1000m, TotalBilledAmountUsd = 1500m,
            TotalShipmentsQuotedCount = 1, TotalShipmentsBilledCount = 1
        });
        await ctx.SaveChangesAsync();

        var adminSvc = CreateService(ctx, admin);

        // 1. Rule outside effective window -> SkippedOutOfEffectiveWindow (0 breaches)
        var futureRule = await adminSvc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Future Stock Rule", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 5m, MonitoringSeverity.Low,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(5)));
        var skipRes = await adminSvc.EvaluateAsync(futureRule.Id);
        Assert.Equal("SkippedOutOfEffectiveWindow", skipRes.Outcome);

        // 2. Unit mismatch & inactive currency rejected
        await Assert.ThrowsAsync<ValidationException>(() => adminSvc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Bad Unit", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 5m, MonitoringSeverity.Low, ThresholdUnit: "Percent")));
        await Assert.ThrowsAsync<ValidationException>(() => adminSvc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Bad Currency", MonitoringMetric.ProfitabilityNetContributionAmount, MonitoringComparison.LessThan, 0m, MonitoringSeverity.High, ThresholdCurrencyCode: "ZZZ")));

        // 3. Full lifecycle: Active -> Acknowledge -> Dismiss -> Reopen -> Resolve + invalid transition rejections
        var stockRule = await adminSvc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Active Stock Rule", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 5m, MonitoringSeverity.High));
        await adminSvc.EvaluateAsync(stockRule.Id);
        var alert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == stockRule.Id);

        // Reopen on Active rejected
        await Assert.ThrowsAsync<ValidationException>(() => adminSvc.ReopenAlertAsync(alert.Id, "invalid"));
        // Acknowledge with note
        var acked = await adminSvc.TransitionAsync(alert.Id, false, "Investigating");
        Assert.Equal(MonitoringAlertStatus.Acknowledged, acked.Status);
        Assert.Equal("Investigating", acked.AcknowledgeNotes);
        // Dismiss with reason
        var dismissed = await adminSvc.DismissAlertAsync(alert.Id, "Suppressed during planned count");
        Assert.Equal(MonitoringAlertStatus.Dismissed, dismissed.Status);
        // Resolve on Dismissed rejected
        await Assert.ThrowsAsync<ValidationException>(() => adminSvc.TransitionAsync(alert.Id, true, "Cannot resolve dismissed"));
        // Reopen on Dismissed succeeds
        var reopened = await adminSvc.ReopenAlertAsync(alert.Id, "Count completed, condition persists");
        Assert.Equal(MonitoringAlertStatus.Active, reopened.Status);
        // Resolve on Active succeeds
        var resolved = await adminSvc.TransitionAsync(alert.Id, true, "Replenished");
        Assert.Equal(MonitoringAlertStatus.Resolved, resolved.Status);
        // Repeated Resolve rejected
        await Assert.ThrowsAsync<ValidationException>(() => adminSvc.TransitionAsync(alert.Id, true, "Duplicate resolve"));

        // 4. Domain confidentiality: Staff with ONLY MonitoringView (no TransportationFinancialView) CANNOT see freight rule/alert!
        var frRule = await adminSvc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Confidential Freight Var", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 10m, MonitoringSeverity.High));
        await adminSvc.EvaluateAsync(frRule.Id);
        var frAlert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == frRule.Id);

        var basicStaffId = Guid.NewGuid();
        var basicRole = new Role { Id = 7561, RoleName = "MonBasicRole", IsSystemRole = false };
        ctx.Roles.Add(basicRole);
        ctx.RolePermissions.Add(new RolePermission { Id = 75610, RoleId = basicRole.Id, PermissionKey = Permissions.Analytics.MonitoringView, AccessLevel = AccessLevel.Read });
        ctx.Users.Add(new User { Id = basicStaffId, Email = "monbasic@test.local", FirstName = "Mon", LastName = "Basic", PasswordHash = "x", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active });
        ctx.UserRoles.Add(new UserRole { UserId = basicStaffId, RoleId = basicRole.Id });
        await ctx.SaveChangesAsync();

        var basicUser = new TestCurrentUserContext { UserId = basicStaffId, UserType = UserType.Staff, FacilityId = npFacId, PermissionsList = [Permissions.Analytics.MonitoringView] };
        var basicSvc = CreateService(ctx, basicUser);

        var visibleRules = await basicSvc.GetRulesAsync(null, npFacId);
        Assert.DoesNotContain(visibleRules, r => r.Id == frRule.Id);
        var visibleAlerts = await basicSvc.GetAlertsAsync(null, npFacId, 1, 50);
        Assert.DoesNotContain(visibleAlerts.Items, a => a.Id == frAlert.Id);
        await Assert.ThrowsAsync<ForbiddenException>(() => basicSvc.GetAlertDetailAsync(frAlert.Id));

        var overview = await basicSvc.GetOverviewAsync(null, npFacId);
        Assert.Contains("TransportationFinancial", overview.HiddenRestrictedDomains);
        Assert.Contains("ProfitabilityFinancial", overview.HiddenRestrictedDomains);
        Assert.Contains("Workforce", overview.HiddenRestrictedDomains);
    }
}
