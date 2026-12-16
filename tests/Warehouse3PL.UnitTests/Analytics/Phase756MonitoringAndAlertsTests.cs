using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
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

    [Fact]
    public async Task P756_F02_R01_CrossDateFreightVariance_MatchesAcrossDates_LifecycleReplacements_IndependentPackages_AndLabelsUnverifiedSummary()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);
        var svc = CreateService(ctx, admin);
        var now = DateTime.UtcNow;

        // 1. Cross-date shipment: Day -5 NPR 1,000 quote (outside 3-day window) vs Day -1 ActualConfirmed 1,250 superseded by Day 0 Reconciled 1,300 -> exact +30.00%
        var shp1 = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-5) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1250m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-1) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 1300m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) }
        );

        // 2. Independent package charge units on same shipment WITH identical 8-char GUID prefix: pkgA (+40% breach) vs pkgB (+35% breach) vs pkgC (+4% non-breach)
        // Verifies full 32-char PackageId:N prevents 8-char prefix collisions!
        var shp2 = Guid.NewGuid();
        var pkgA = Guid.Parse("abcdef01-0000-0000-0000-000000000001");
        var pkgB = Guid.Parse("abcdef01-0000-0000-0000-000000000002");
        var pkgC = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp2, PackageId = pkgA, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 500m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp2, PackageId = pkgA, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 700m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-3) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp2, PackageId = pkgB, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 500m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp2, PackageId = pkgB, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 675m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-3) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp2, PackageId = pkgC, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 500m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shp2, PackageId = pkgC, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 520m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-3) }
        );

        // 2b. Redundant shipment-level AND package-level costs on the SAME shipment -> zero double-counting!
        var shpRedundant = Guid.NewGuid();
        var redPkg1 = Guid.NewGuid();
        var redPkg2 = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpRedundant, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpRedundant, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 1250m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpRedundant, PackageId = redPkg1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 500m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpRedundant, PackageId = redPkg1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 625m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpRedundant, PackageId = redPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 500m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpRedundant, PackageId = redPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 625m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) }
        );

        // 2c. Cross-granularity shipment with authoritative Shipment + complete Package cohort (shipment-level quote NPR 1,000 + package-level actuals NPR 600 + 720 = 1,320 -> +32%)
        var shpCrossGran = Guid.NewGuid();
        var cgPkg1 = Guid.NewGuid();
        var cgPkg2 = Guid.NewGuid();
        ctx.Shipments.Add(new Shipment
        {
            Id = shpCrossGran, ClientId = clientAId, FacilityId = npFacId, ShipmentNumber = "SHP-CG-COMPLETE",
            CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1
        });
        ctx.Packages.AddRange(
            new Package { Id = cgPkg1, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpCrossGran, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-CG-1", GrossWeightKg = 1m },
            new Package { Id = cgPkg2, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpCrossGran, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-CG-2", GrossWeightKg = 1m }
        );
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpCrossGran, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-4) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpCrossGran, PackageId = cgPkg1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 600m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpCrossGran, PackageId = cgPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 720m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1) }
        );

        // 3. Zero-quote shipment & currency-mismatched shipment -> excluded as insufficient evidence (0 breaches)
        var shpZero = Guid.NewGuid();
        var shpMismatch = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpZero, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 0m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpZero, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 300m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMismatch, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMismatch, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1500m, Currency = "USD", CostAssessedAtUtc = now.AddHours(-1) }
        );
        await ctx.SaveChangesAsync();

        var rule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Cross-Date NPR Freight", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 20m, MonitoringSeverity.High,
            ThresholdCurrencyCode: "NPR", EvaluationWindowDays: 3));
        var res = await svc.EvaluateAsync(rule.Id);

        // Valid observations: shp1=30%, shp2(pkgA=40%, pkgB=35%, pkgC=4%), shpRedundant(redPkg1=25%, redPkg2=25%, shp suppressed!), shpCrossGran=32% -> 7 obs, 6 breaches, 2 insufficient (zero, mismatch)
        Assert.Equal(7, res.Observations);
        Assert.Equal(6, res.Breaches);
        Assert.Equal(6, res.Created);
        Assert.Equal(2, res.InsufficientEvidence);
        Assert.Equal("PartiallyEvaluatedAlertsActive", res.Outcome);

        var alerts = await ctx.MonitoringAlerts.Where(a => a.RuleId == rule.Id).OrderBy(a => a.ObservedValue).ToListAsync();
        Assert.Equal(6, alerts.Count);
        // Redundant shipment-level duplicate suppressed!
        Assert.DoesNotContain(alerts, a => a.EvidenceKey == $"freight:{shpRedundant:N}:shp:NPR");
        Assert.Contains(alerts, a => a.EvidenceKey == $"freight:{shpRedundant:N}:{redPkg1:N}:NPR" && a.ObservedValue == 25m);
        Assert.Contains(alerts, a => a.EvidenceKey == $"freight:{shpRedundant:N}:{redPkg2:N}:NPR" && a.ObservedValue == 25m);
        // Cross-granularity complement matched once!
        Assert.Contains(alerts, a => a.EvidenceKey == $"freight:{shpCrossGran:N}:shp:NPR" && a.ObservedValue == 32m);
        // Same 8-char prefix pkgA & pkgB remain distinct 77-char keys!
        Assert.Contains(alerts, a => a.EvidenceKey == $"freight:{shp2:N}:{pkgA:N}:NPR" && a.ObservedValue == 40m && a.EvidenceKey.Length == 77);
        Assert.Contains(alerts, a => a.EvidenceKey == $"freight:{shp2:N}:{pkgB:N}:NPR" && a.ObservedValue == 35m && a.EvidenceKey.Length == 77);
        Assert.Contains(alerts, a => a.EvidenceKey == $"freight:{shp1:N}:shp:NPR" && a.ObservedValue == 30m && a.EvidenceAvailabilityStatus == "AuthoritativeMatchedFreight");

        // 4. Summary fallback when no CarrierCostRecords exist: NEVER classified as AuthoritativeMatchedFreight!
        var clientSumId = Guid.NewGuid();
        ctx.Clients.Add(new Client { Id = clientSumId, CompanyName = "Summary Client", AccountCode = "SUM1", Status = ClientStatus.Active });
        ctx.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientSumId, FacilityId = npFacId, Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(-5) });
        ctx.CarrierFreightCostSummaries.Add(new CarrierFreightCostSummary
        {
            Id = Guid.NewGuid(), ClientId = clientSumId, FacilityId = npFacId, CarrierCode = "NPL-SUM",
            DateUtc = now.Date, TimeGrain = TimeGrain.Daily, Currency = "NPR",
            TotalQuotedAmountUsd = 1000m, TotalBilledAmountUsd = 1300m,
            TotalShipmentsQuotedCount = 2, TotalShipmentsBilledCount = 2
        });
        await ctx.SaveChangesAsync();

        var sumRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientSumId, npFacId, "Summary Fallback Freight", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 20m, MonitoringSeverity.Medium,
            ThresholdCurrencyCode: "NPR"));
        await svc.EvaluateAsync(sumRule.Id);
        var sumAlert = await ctx.MonitoringAlerts.SingleAsync(a => a.RuleId == sumRule.Id);
        Assert.Equal("UnverifiedSummaryVariance", sumAlert.EvidenceAvailabilityStatus);
        Assert.NotEqual("AuthoritativeMatchedFreight", sumAlert.EvidenceAvailabilityStatus);
    }

    [Fact]
    public async Task P756_F04_R01_F06_R01_StaleEvidence_NeverCreatesResolvesReopensOrOverwrites_AndPreservesLastSuccessTimestamp()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);
        var svc = CreateService(ctx, admin);
        var now = DateTime.UtcNow;

        // Seed fresh Day 0 breach (90% > 80%)
        var freshSnap = new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, DateUtc = now.Date,
            TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 90m
        };
        ctx.DailyInventoryUtilizationSnapshots.Add(freshSnap);
        await ctx.SaveChangesAsync();

        var rule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Cube Fill Stale Guard", MonitoringMetric.SpaceCubeUtilizationPercent, MonitoringComparison.GreaterThan, 80m, MonitoringSeverity.High,
            EvaluationWindowDays: 30));

        // Step A: Fresh breach -> alert created, LastSuccessfulEvaluationAtUtc recorded
        var r1 = await svc.EvaluateAsync(rule.Id);
        Assert.Equal("EvaluatedAlertsActive", r1.Outcome);
        Assert.Equal(1, r1.Created);
        var savedSuccessTs = (await ctx.MonitoringRules.AsNoTracking().SingleAsync(r => r.Id == rule.Id)).LastSuccessfulEvaluationAtUtc;
        Assert.NotNull(savedSuccessTs);
        var alert1 = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.RuleId == rule.Id);
        var savedObservedTs = alert1.LastObservedAtUtc;
        Assert.Equal(90m, alert1.ObservedValue);

        // Step B: Replace fresh snapshot with STALE non-breaching snapshot (Day -10, 50%)
        ctx.DailyInventoryUtilizationSnapshots.Remove(freshSnap);
        var staleNonBreach = new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, DateUtc = now.Date.AddDays(-10),
            TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 50m
        };
        ctx.DailyInventoryUtilizationSnapshots.Add(staleNonBreach);
        await ctx.SaveChangesAsync();

        var r2 = await svc.EvaluateAsync(rule.Id);
        Assert.Equal("StaleEvidenceOnly", r2.Outcome);
        Assert.Equal(0, r2.Observations);
        Assert.Equal(0, r2.AutoResolved);
        Assert.Equal(1, r2.InsufficientEvidence);

        // Existing active alert MUST remain Active with untouched ObservedValue & LastObservedAtUtc!
        var alertAfterStale = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.Id == alert1.Id);
        Assert.Equal(MonitoringAlertStatus.Active, alertAfterStale.Status);
        Assert.Equal(90m, alertAfterStale.ObservedValue);
        Assert.Equal(savedObservedTs, alertAfterStale.LastObservedAtUtc);

        // LastSuccessfulEvaluationAtUtc MUST NOT advance on StaleEvidenceOnly!
        var ruleAfterStale = await ctx.MonitoringRules.AsNoTracking().SingleAsync(r => r.Id == rule.Id);
        Assert.Equal("StaleEvidenceOnly", ruleAfterStale.LastEvaluationStatus);
        Assert.Equal(savedSuccessTs, ruleAfterStale.LastSuccessfulEvaluationAtUtc);

        // Overview MUST classify StaleEvidenceOnly as StaleEvaluation!
        var ov = await svc.GetOverviewAsync(clientAId, npFacId);
        Assert.Equal("StaleEvaluation", ov.EvaluationState);
        Assert.True(ov.IsStale);
        Assert.Equal(1, ov.StaleRuleCount);

        // Step C: Stale BREACHING snapshot (Day -10, 95%) MUST NOT create alert on a new rule & MUST NOT reopen closed alert!
        staleNonBreach.VolumetricCubeFillPercent = 95m;
        await ctx.SaveChangesAsync();

        await svc.TransitionAsync(alert1.Id, true, "Manually cleared");
        var r3 = await svc.EvaluateAsync(rule.Id);
        Assert.Equal("StaleEvidenceOnly", r3.Outcome);
        Assert.Equal(0, r3.Reopened);
        Assert.Equal(0, r3.Created);

        var staleNewRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "New Rule Stale Only", MonitoringMetric.SpaceCubeUtilizationPercent, MonitoringComparison.GreaterThan, 80m, MonitoringSeverity.Medium,
            EvaluationWindowDays: 30));
        var r4 = await svc.EvaluateAsync(staleNewRule.Id);
        Assert.Equal("StaleEvidenceOnly", r4.Outcome);
        Assert.Equal(0, r4.Created);
        Assert.Null((await ctx.MonitoringRules.AsNoTracking().SingleAsync(r => r.Id == staleNewRule.Id)).LastSuccessfulEvaluationAtUtc);

        // Step D: Mixed fresh AND stale observations in the SAME evaluation!
        // Re-open alert1 on a fresh date scenario: create a second active alert via Day -10? No, simulate an active
        // alert whose evidence date (Day -10) is now stale non-breach (50%) PLUS a second stale breach (Day -9, 95%)
        // PLUS a FRESH non-breaching Day 0 observation (40%) in the exact same evaluation!
        await svc.ReopenAlertAsync(alert1.Id, "Verify mixed fresh+stale isolation");
        staleNonBreach.VolumetricCubeFillPercent = 50m;
        var staleBreachDay9 = new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, DateUtc = now.Date.AddDays(-9),
            TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 95m
        };
        var freshNonBreachToday = new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, DateUtc = now.Date.AddDays(-1),
            TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 40m
        };
        ctx.DailyInventoryUtilizationSnapshots.AddRange(staleBreachDay9, freshNonBreachToday);
        await ctx.SaveChangesAsync();

        var rMixed = await svc.EvaluateAsync(rule.Id);
        // Only the 1 fresh observation (Day -1 = 40%) is evaluated; BOTH stale rows (Day -10, Day -9) are counted in InsufficientEvidence
        // and CANNOT create Day -9 alerts or auto-resolve alert1!
        Assert.Equal(1, rMixed.Observations);
        Assert.Equal(0, rMixed.AutoResolved);
        Assert.Equal(0, rMixed.Created);
        Assert.Equal(2, rMixed.InsufficientEvidence);
        Assert.Equal("PartiallyEvaluatedNoAlerts", rMixed.Outcome);
        var alert1AfterMixed = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.Id == alert1.Id);
        Assert.Equal(MonitoringAlertStatus.Active, alert1AfterMixed.Status);
        var mixedOv = await svc.GetOverviewAsync(clientAId, npFacId);
        Assert.Equal("PartiallyEvaluated", mixedOv.EvaluationState);

        // Clear Day -1 non-breach & stale Day -9 so Step D2 tests clean fresh recovery
        ctx.DailyInventoryUtilizationSnapshots.RemoveRange(staleBreachDay9, freshNonBreachToday);
        await ctx.SaveChangesAsync();

        // Step D2: Fresh recovery auto-resolves active alert cleanly!
        var freshBreach2 = new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, DateUtc = now.Date,
            TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 92m
        };
        ctx.DailyInventoryUtilizationSnapshots.Add(freshBreach2);
        await ctx.SaveChangesAsync();
        var r5 = await svc.EvaluateAsync(staleNewRule.Id);
        Assert.Equal(1, r5.Created);

        // Remove stale snapshot and drop fresh to 55% -> clean AutoResolved!
        ctx.DailyInventoryUtilizationSnapshots.Remove(staleNonBreach);
        freshBreach2.VolumetricCubeFillPercent = 55m;
        await ctx.SaveChangesAsync();
        var r6 = await svc.EvaluateAsync(staleNewRule.Id);
        Assert.Equal(1, r6.AutoResolved);
        Assert.Equal("EvaluatedNoAlerts", r6.Outcome);

        // Step E: Current-state operational StockAvailable with old UpdatedAt (20 days ago) STILL evaluates normally!
        ctx.StockOnHand.Add(new StockOnHand
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = Guid.NewGuid(), LocationId = Guid.NewGuid(),
            QtyAvailable = 2m, QtyDamaged = 0m, CreatedAt = now.AddDays(-25), UpdatedAt = now.AddDays(-20)
        });
        await ctx.SaveChangesAsync();
        var stockRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "Old UpdatedAt Current Stock", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High));
        var rStock = await svc.EvaluateAsync(stockRule.Id);
        Assert.Equal("EvaluatedAlertsActive", rStock.Outcome);
        Assert.Equal(1, rStock.Created);
    }

    [Fact]
    public async Task P756_F05_R01_FutureEffectiveAccessDenied_AndRevocationBeforePublicationPublishesZeroAlerts()
    {
        var (dbName, npFacId, _, _, _, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);
        var svc = CreateService(ctx, admin);
        var now = DateTime.UtcNow;

        // 1. Future-effective ClientFacilityAccess MUST be rejected on rule creation!
        var futureClientId = Guid.NewGuid();
        ctx.Clients.Add(new Client { Id = futureClientId, CompanyName = "Future Effective Client", AccountCode = "FUT1", Status = ClientStatus.Active });
        var access = new ClientFacilityAccess
        {
            ClientId = futureClientId, FacilityId = npFacId,
            Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(3)
        };
        ctx.ClientFacilityAccesses.Add(access);
        ctx.StockOnHand.Add(new StockOnHand
        {
            Id = Guid.NewGuid(), ClientId = futureClientId, FacilityId = npFacId,
            ItemId = Guid.NewGuid(), LocationId = Guid.NewGuid(), QtyAvailable = 1m
        });
        await ctx.SaveChangesAsync();

        await Assert.ThrowsAsync<ForbiddenException>(() => svc.CreateRuleAsync(new MonitoringRuleRequest(
            futureClientId, npFacId, "Future Access Stock Rule", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High)));

        // 2. Make access effective, create rule, then revoke deterministically right before publication!
        access.EffectiveDate = now.AddDays(-1);
        await ctx.SaveChangesAsync();

        var rule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            futureClientId, npFacId, "Revoked Before Publish Rule", MonitoringMetric.StockAvailable, MonitoringComparison.LessThan, 10m, MonitoringSeverity.High));

        svc.BeforePublishHook = async _ =>
        {
            // Simulate concurrent admin revocation on an independent DbContext before MonitoringService commits!
            using var revokeCtx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);
            var accToRevoke = await revokeCtx.ClientFacilityAccesses.SingleAsync(a => a.ClientId == futureClientId && a.FacilityId == npFacId);
            accToRevoke.Status = FacilityAccessStatus.Revoked;
            accToRevoke.RevokedAtUtc = DateTime.UtcNow;
            await revokeCtx.SaveChangesAsync();
        };

        await svc.EvaluateScheduledAsync(CancellationToken.None);

        // ZERO unauthorized alerts or transitions published, Failed run recorded, LastSuccessfulEvaluationAtUtc remains null!
        Assert.Empty(await ctx.MonitoringAlerts.Where(a => a.RuleId == rule.Id).ToListAsync());
        Assert.Empty(await ctx.MonitoringAlertTransitions.Where(t => t.RuleId == rule.Id).ToListAsync());
        var run = await ctx.MonitoringEvaluationRuns.SingleAsync(r => r.RuleId == rule.Id);
        Assert.Equal("Failed", run.Outcome);
        Assert.Contains("publication aborted", run.EvidenceBasis, StringComparison.OrdinalIgnoreCase);
        var updatedRule = await ctx.MonitoringRules.AsNoTracking().SingleAsync(r => r.Id == rule.Id);
        Assert.Equal("Failed", updatedRule.LastEvaluationStatus);
        Assert.Null(updatedRule.LastSuccessfulEvaluationAtUtc);

        // Manual evaluation after revocation throws ForbiddenException and publishes zero alerts
        svc.BeforePublishHook = null;
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.EvaluateAsync(rule.Id));
        Assert.Empty(await ctx.MonitoringAlerts.Where(a => a.RuleId == rule.Id).ToListAsync());
    }

    [Fact]
    public async Task P756_F02_R02_CrossGranularityCompleteness_CompositeStaleProtection_AndLegacyEightCharKeyCompat()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);
        var svc = CreateService(ctx, admin);
        var now = DateTime.UtcNow;

        // 1. Cross-granularity with MISSING package B actual (shipment quote NPR 1,000, pkgA actual NPR 600, pkgB pending):
        //    Must NEVER calculate -40%, must classify InsufficientEvidence, and must NEVER auto-resolve an active alert!
        var shpIncompleteActual = Guid.NewGuid();
        var incPkgA = Guid.NewGuid();
        var incPkgB = Guid.NewGuid();
        ctx.Shipments.Add(new Shipment
        {
            Id = shpIncompleteActual, ClientId = clientAId, FacilityId = npFacId, ShipmentNumber = "SHP-INC-ACT",
            CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1
        });
        ctx.Packages.AddRange(
            new Package { Id = incPkgA, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpIncompleteActual, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-INC-A", GrossWeightKg = 1m },
            new Package { Id = incPkgB, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpIncompleteActual, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-INC-B", GrossWeightKg = 1m }
        );
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpIncompleteActual, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpIncompleteActual, PackageId = incPkgA, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 600m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) }
        );

        // 2. Reverse cross-granularity with MISSING package quote (shipment actual NPR 1,320, quote ONLY for revPkgA NPR 500, revPkgB quote missing):
        var shpMissingQuote = Guid.NewGuid();
        var revPkgA = Guid.NewGuid();
        var revPkgB = Guid.NewGuid();
        ctx.Shipments.Add(new Shipment
        {
            Id = shpMissingQuote, ClientId = clientAId, FacilityId = npFacId, ShipmentNumber = "SHP-INC-QUO",
            CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1
        });
        ctx.Packages.AddRange(
            new Package { Id = revPkgA, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpMissingQuote, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-REV-A", GrossWeightKg = 1m },
            new Package { Id = revPkgB, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpMissingQuote, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-REV-B", GrossWeightKg = 1m }
        );
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMissingQuote, PackageId = revPkgA, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 500m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMissingQuote, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 1320m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) }
        );

        // 3. Mixed fresh + stale package actuals on complete cross-granularity shipment (mxPkgA actual Day -10 STALE, mxPkgB actual Day 0 FRESH):
        //    Recent pkgB MUST NOT mask stale pkgA -> tagged StaleProjection -> 0 fresh observations!
        var shpMixedFreshStale = Guid.NewGuid();
        var mxPkgA = Guid.NewGuid();
        var mxPkgB = Guid.NewGuid();
        ctx.Shipments.Add(new Shipment
        {
            Id = shpMixedFreshStale, ClientId = clientAId, FacilityId = npFacId, ShipmentNumber = "SHP-CG-STALE",
            CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1
        });
        ctx.Packages.AddRange(
            new Package { Id = mxPkgA, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpMixedFreshStale, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-MX-A", GrossWeightKg = 1m },
            new Package { Id = mxPkgB, ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = shpMixedFreshStale, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-MX-B", GrossWeightKg = 1m }
        );
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMixedFreshStale, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-12) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMixedFreshStale, PackageId = mxPkgA, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 600m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-10) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpMixedFreshStale, PackageId = mxPkgB, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 720m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1) }
        );
        await ctx.SaveChangesAsync();

        var rule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientAId, npFacId, "P756-F02-R02 Cohort & Stale Guard", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 20m, MonitoringSeverity.High,
            ThresholdCurrencyCode: "NPR", EvaluationWindowDays: 30));

        // Seed a pre-existing Active alert for shpIncompleteActual to prove incomplete cohort NEVER auto-resolves an active alert!
        var preAlert = new MonitoringAlert
        {
            RuleId = rule.Id, ClientId = clientAId, FacilityId = npFacId,
            EvidenceKey = $"freight:{shpIncompleteActual:N}:shp:NPR",
            Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, OccurrenceNumber = 1, OccurrenceCount = 1,
            ObservedValue = 25m, ThresholdSnapshot = 20m, RuleVersionSnapshot = 1,
            FirstObservedAtUtc = now.AddDays(-1), LastObservedAtUtc = now.AddDays(-1),
            MetricSnapshot = "FreightVariancePercent", CategorySnapshot = "Transportation", ComparisonSnapshot = "GreaterThan", ThresholdUnitSnapshot = "Percent",
            Explanation = "Prior breach"
        };
        ctx.MonitoringAlerts.Add(preAlert);
        await ctx.SaveChangesAsync();

        var res1 = await svc.EvaluateAsync(rule.Id);
        // 0 fresh observations! 2 insufficient incomplete cohorts + 1 stale mixed composite -> InsufficientEvidence = 3, StaleEvidenceOnly!
        Assert.Equal(0, res1.Observations);
        Assert.Equal(0, res1.Created);
        Assert.Equal(0, res1.AutoResolved);
        Assert.Equal(3, res1.InsufficientEvidence);
        Assert.Equal("StaleEvidenceOnly", res1.Outcome);
        var preAlertAfter = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.Id == preAlert.Id);
        Assert.Equal(MonitoringAlertStatus.Active, preAlertAfter.Status);

        // Now add pending incPkgB actual NPR 720 (total NPR 1,320 vs NPR 1,000 -> +32.00%)
        ctx.CarrierCostRecords.Add(new CarrierCostRecord
        {
            Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = shpIncompleteActual, PackageId = incPkgB,
            CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 720m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1)
        });
        await ctx.SaveChangesAsync();

        var res2 = await svc.EvaluateAsync(rule.Id);
        Assert.Equal(1, res2.Observations);
        Assert.Equal(1, res2.Breaches);
        Assert.Equal(1, res2.Updated);
        Assert.Equal(1, res2.Deduplicated);
        Assert.Equal(2, res2.InsufficientEvidence); // shpMissingQuote + stale shpMixedFreshStale remain unpromoted
        Assert.Equal("PartiallyEvaluatedAlertsActive", res2.Outcome);
        var updatedPreAlert = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.Id == preAlert.Id);
        Assert.Equal(32m, updatedPreAlert.ObservedValue);
        Assert.Equal("AuthoritativeMatchedFreight", updatedPreAlert.EvidenceAvailabilityStatus);

        // 4. Backward compatibility for previously persisted 8-char package EvidenceKey:
        //    Deduplicates continuing breach, preserves immutable legacy key, then cleanly auto-resolves on recovery!
        var clientLegacyId = Guid.NewGuid();
        ctx.Clients.Add(new Client { Id = clientLegacyId, CompanyName = "Legacy Key Client", AccountCode = "LEG1", Status = ClientStatus.Active });
        ctx.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientLegacyId, FacilityId = npFacId, Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(-5) });
        var shpLegacy = Guid.NewGuid();
        var pkgLegacy = Guid.NewGuid();
        var legActual = new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientLegacyId, FacilityId = npFacId, ShipmentId = shpLegacy, PackageId = pkgLegacy, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1400m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1) };
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientLegacyId, FacilityId = npFacId, ShipmentId = shpLegacy, PackageId = pkgLegacy, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            legActual
        );
        await ctx.SaveChangesAsync();

        var legRule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            clientLegacyId, npFacId, "Legacy 8-Char Key Compat", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 20m, MonitoringSeverity.High,
            ThresholdCurrencyCode: "NPR"));
        var legacyKeyStr = $"freight:{shpLegacy:N}:{pkgLegacy.ToString("N")[..8]}:NPR";
        var legAlert = new MonitoringAlert
        {
            RuleId = legRule.Id, ClientId = clientLegacyId, FacilityId = npFacId,
            EvidenceKey = legacyKeyStr,
            Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, OccurrenceNumber = 1, OccurrenceCount = 1,
            ObservedValue = 40m, ThresholdSnapshot = 20m, RuleVersionSnapshot = 1,
            FirstObservedAtUtc = now.AddHours(-5), LastObservedAtUtc = now.AddHours(-5),
            MetricSnapshot = "FreightVariancePercent", CategorySnapshot = "Transportation", ComparisonSnapshot = "GreaterThan", ThresholdUnitSnapshot = "Percent",
            Explanation = "Historical 8-char alert"
        };
        ctx.MonitoringAlerts.Add(legAlert);
        await ctx.SaveChangesAsync();

        var legEval1 = await svc.EvaluateAsync(legRule.Id);
        // Must deduplicate onto legAlert without creating a second Active alert or rewriting legacyKeyStr!
        Assert.Equal(0, legEval1.Created);
        Assert.Equal(1, legEval1.Updated);
        Assert.Equal(1, legEval1.Deduplicated);
        var allLegAlerts = await ctx.MonitoringAlerts.AsNoTracking().Where(a => a.RuleId == legRule.Id).ToListAsync();
        Assert.Single(allLegAlerts);
        Assert.Equal(legacyKeyStr, allLegAlerts[0].EvidenceKey);
        Assert.Equal(2, allLegAlerts[0].OccurrenceCount);

        // Now drop variance below threshold (Reconciled 1050 = +5%) -> legacy alert AutoResolved cleanly!
        ctx.CarrierCostRecords.Add(new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientLegacyId, FacilityId = npFacId, ShipmentId = shpLegacy, PackageId = pkgLegacy, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 1050m, Currency = "NPR", CostAssessedAtUtc = now });
        await ctx.SaveChangesAsync();

        var legEval2 = await svc.EvaluateAsync(legRule.Id);
        Assert.Equal(1, legEval2.AutoResolved);
        var resolvedLeg = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.Id == legAlert.Id);
        Assert.Equal(MonitoringAlertStatus.Resolved, resolvedLeg.Status);
        Assert.Equal(legacyKeyStr, resolvedLeg.EvidenceKey); // Immutable historical EvidenceKey preserved!

        // Now trigger recurrence (update Reconciled to 1350 = +35%) -> creates Occurrence #2 with full 32-char PackageId:N!
        var newerRev = await ctx.CarrierCostRecords.SingleAsync(c => c.ShipmentId == shpLegacy && c.Status == CarrierCostStatus.Reconciled);
        newerRev.TotalCarrierCost = 1350m;
        await ctx.SaveChangesAsync();
        var legEval3 = await svc.EvaluateAsync(legRule.Id);
        Assert.Equal(1, legEval3.Reopened);
        var afterReopenAlerts = await ctx.MonitoringAlerts.AsNoTracking().Where(a => a.RuleId == legRule.Id).OrderBy(a => a.OccurrenceNumber).ToListAsync();
        Assert.Equal(2, afterReopenAlerts.Count);
        Assert.Equal(legacyKeyStr, afterReopenAlerts[0].EvidenceKey);
        Assert.Equal(1, afterReopenAlerts[0].OccurrenceNumber);
        Assert.Equal($"freight:{shpLegacy:N}:{pkgLegacy:N}:NPR", afterReopenAlerts[1].EvidenceKey);
        Assert.Equal(2, afterReopenAlerts[1].OccurrenceNumber);
        // Reopening historical occurrence #1 must remain blocked while full-key occurrence #2 is Active!
        await Assert.ThrowsAsync<ValidationException>(() => svc.ReopenAlertAsync(afterReopenAlerts[0].Id, "Duplicate legacy reopen"));
    }

    [Fact]
    public async Task P756_F02_R02_AmbiguousLegacyEightCharKey_PreservedForManualReconciliation_AndNeverAutoResolvedByCollidingPackage()
    {
        var (dbName, npFacId, _, _, clientAId, _) = await SeedMultiCountryMonitoringEnvAsync();
        var admin = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, admin, dbName);
        var svc = CreateService(ctx, admin);
        var now = DateTime.UtcNow;

        var ambClientId = Guid.NewGuid();
        ctx.Clients.Add(new Client { Id = ambClientId, CompanyName = "Ambiguous Prefix Client", AccountCode = "AMB1", Status = ClientStatus.Active });
        ctx.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = ambClientId, FacilityId = npFacId, Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(-10) });

        var ambShp = Guid.NewGuid();
        var ambPkg1 = Guid.Parse("abcdef01-0000-0000-0000-000000000001"); // +40% breach
        var ambPkg2 = Guid.Parse("abcdef01-0000-0000-0000-000000000002"); // +5% non-breach (shares abcdef01 prefix!)
        ctx.Shipments.Add(new Shipment
        {
            Id = ambShp, ClientId = ambClientId, FacilityId = npFacId, ShipmentNumber = "SHP-AMB-LEGACY",
            CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1
        });
        ctx.Packages.AddRange(
            new Package { Id = ambPkg1, ClientId = ambClientId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = ambShp, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-AMB-1", GrossWeightKg = 1m },
            new Package { Id = ambPkg2, ClientId = ambClientId, FacilityId = npFacId, OutboundOrderId = Guid.NewGuid(), ShipmentId = ambShp, HandlingUnitId = Guid.NewGuid(), PackageNumber = "PKG-AMB-2", GrossWeightKg = 1m }
        );

        // First test Scenario A: ONLY ambPkg2 (+5%) has cost records in the evaluation window (ambPkg1 exists on shipment but no cost record yet)
        // Must STILL recognize abcdef01 prefix ambiguity and NEVER auto-resolve the historical alert!
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = ambClientId, FacilityId = npFacId, ShipmentId = ambShp, PackageId = ambPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = ambClientId, FacilityId = npFacId, ShipmentId = ambShp, PackageId = ambPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1050m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2) }
        );
        await ctx.SaveChangesAsync();

        var rule = await svc.CreateRuleAsync(new MonitoringRuleRequest(
            ambClientId, npFacId, "Ambiguous Legacy Prefix Guard", MonitoringMetric.FreightVariancePercent, MonitoringComparison.GreaterThan, 20m, MonitoringSeverity.High,
            ThresholdCurrencyCode: "NPR"));

        var ambiguousLegacyKey = $"freight:{ambShp:N}:abcdef01:NPR";
        var ambAlert = new MonitoringAlert
        {
            RuleId = rule.Id, ClientId = ambClientId, FacilityId = npFacId,
            EvidenceKey = ambiguousLegacyKey,
            Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, OccurrenceNumber = 1, OccurrenceCount = 1,
            ObservedValue = 40m, ThresholdSnapshot = 20m, RuleVersionSnapshot = 1,
            FirstObservedAtUtc = now.AddDays(-1), LastObservedAtUtc = now.AddDays(-1),
            MetricSnapshot = "FreightVariancePercent", CategorySnapshot = "Transportation", ComparisonSnapshot = "GreaterThan", ThresholdUnitSnapshot = "Percent",
            Explanation = "Ambiguous historical 8-char alert"
        };
        ctx.MonitoringAlerts.Add(ambAlert);
        await ctx.SaveChangesAsync();

        var resOnlyPkg2 = await svc.EvaluateAsync(rule.Id);
        Assert.Equal(1, resOnlyPkg2.Observations); // ambPkg2 (+5%)
        Assert.Equal(0, resOnlyPkg2.AutoResolved); // NEVER auto-resolves ambAlert!
        Assert.Equal(1, resOnlyPkg2.InsufficientEvidence); // Open ambiguous legacy alert reported truthfully
        Assert.Equal("PartiallyEvaluatedNoAlerts", resOnlyPkg2.Outcome);

        var untouchedLegacy = await ctx.MonitoringAlerts.AsNoTracking().SingleAsync(a => a.Id == ambAlert.Id);
        Assert.Equal(MonitoringAlertStatus.Active, untouchedLegacy.Status);
        Assert.Equal(40m, untouchedLegacy.ObservedValue);
        Assert.Equal(1, untouchedLegacy.OccurrenceCount);
        Assert.Equal(ambiguousLegacyKey, untouchedLegacy.EvidenceKey);

        // Scenario B: Now ALSO add ambPkg1 (+40%) -> ambPkg1 creates its own unambiguous 32-char alert, leaving ambAlert untouched for manual reconciliation!
        ctx.CarrierCostRecords.AddRange(
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = ambClientId, FacilityId = npFacId, ShipmentId = ambShp, PackageId = ambPkg1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2) },
            new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = ambClientId, FacilityId = npFacId, ShipmentId = ambShp, PackageId = ambPkg1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1400m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1) }
        );
        await ctx.SaveChangesAsync();

        var resBoth = await svc.EvaluateAsync(rule.Id);
        Assert.Equal(2, resBoth.Observations);
        Assert.Equal(1, resBoth.Breaches);
        Assert.Equal(1, resBoth.Created);
        Assert.Equal(0, resBoth.Updated);
        Assert.Equal(0, resBoth.AutoResolved);
        Assert.Equal("PartiallyEvaluatedAlertsActive", resBoth.Outcome);

        var alertsAfterBoth = await ctx.MonitoringAlerts.AsNoTracking().Where(a => a.RuleId == rule.Id).ToListAsync();
        Assert.Equal(2, alertsAfterBoth.Count);
        Assert.Contains(alertsAfterBoth, a => a.Id == ambAlert.Id && a.Status == MonitoringAlertStatus.Active && a.OccurrenceCount == 1);
        Assert.Contains(alertsAfterBoth, a => a.EvidenceKey == $"freight:{ambShp:N}:{ambPkg1:N}:NPR" && a.ObservedValue == 40m);

        // Scenario C: Operator manually resolves the ambiguous legacy alert -> subsequent clean state reports clean full-key status
        await svc.TransitionAsync(ambAlert.Id, true, "Manually reconciled to PKG-AMB-1");
        ctx.CarrierCostRecords.Add(new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = ambClientId, FacilityId = npFacId, ShipmentId = ambShp, PackageId = ambPkg1, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 1050m, Currency = "NPR", CostAssessedAtUtc = now });
        await ctx.SaveChangesAsync();

        var resAfterManual = await svc.EvaluateAsync(rule.Id);
        Assert.Equal(1, resAfterManual.AutoResolved); // Auto-resolves ONLY ambPkg1's unambiguous 32-char alert
        Assert.Equal("EvaluatedNoAlerts", resAfterManual.Outcome);
    }
}
