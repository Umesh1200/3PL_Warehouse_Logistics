using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;
namespace Warehouse3PL.UnitTests.Analytics;
public class DecisionIntelligenceAuditTests
{
    [Fact]
    public async Task LaborUsesWeightedHoursAndExactFacilityWithoutFutureOrOtherActivity()
    {
        var facility=Guid.NewGuid();var user=new TestCurrentUserContext{UserId=Guid.NewGuid(),UserType=UserType.Staff,FacilityId=facility,PermissionsList=[Permissions.Analytics.DecisionLaborView]};
        using var db=TestDbContextFactory.Create(new(){BypassTenantFilter=true},user,Guid.NewGuid().ToString());
        var day=DateTime.UtcNow.Date.AddDays(-1);
        WorkerTaskExecutionLog Log(Guid f,int units,int hours,WarehouseLaborActivityType activity=WarehouseLaborActivityType.Picking)=>new(){FacilityId=f,ActivityType=activity,UnitsProcessed=units,ActualDurationSeconds=hours*3600,StartedAtUtc=day,CompletedAtUtc=day.AddHours(hours)};
        db.AddRange(Log(facility,100,1),Log(facility,100,3),Log(Guid.NewGuid(),999,1),Log(facility,999,1,WarehouseLaborActivityType.Packing),new PickTask{FacilityId=facility,ClientId=Guid.NewGuid(),QuantityToPick=120,QuantityPicked=20},new PickTask{FacilityId=Guid.NewGuid(),ClientId=Guid.NewGuid(),QuantityToPick=999});
        await db.SaveChangesAsync();
        var service=new DecisionIntelligenceService(db,AnalyticsTestAuthHelper.CreateTransportAuth(db,user),user,new Scores());
        var result=await service.GetLaborAdviceAsync(facility,day,day);
        Assert.Equal(2,result.HistoricalExecutions);Assert.Equal(50,result.UnitsPerLaborHour);Assert.Equal(100,result.RemainingUnits);Assert.Equal(2,result.EstimatedLaborHoursToClear);
        await Assert.ThrowsAsync<ForbiddenException>(()=>service.GetLaborAdviceAsync(Guid.NewGuid(),day,day));
        user.UserType=UserType.Client;await Assert.ThrowsAsync<ForbiddenException>(()=>service.GetLaborAdviceAsync(facility,day,day));
    }

    [Fact]
    public async Task ConsolidatedOverviewSynthesizesAuthorizedDomainsWithoutMixingCurrenciesOrInsufficientCarriers()
    {
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var user = new TestCurrentUserContext
        {
            UserId = Guid.NewGuid(),
            UserType = UserType.Staff,
            FacilityId = facId,
            RolesList = ["SuperAdmin"]
        };
        using var db = TestDbContextFactory.Create(new() { BypassTenantFilter = true }, user, Guid.NewGuid().ToString());
        var now = DateTime.UtcNow;
        var day = now.Date;

        db.Currencies.Add(CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "Rs", 2));
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "KTM-01", Name = "Kathmandu", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true });
        db.DailyInventoryAgingSnapshots.Add(new DailyInventoryAgingSnapshot
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, ItemId = Guid.NewGuid(),
            Sku = "SKU-NP-EXP", LocationId = Guid.NewGuid(), LocationCode = "A-01",
            SnapshotDateUtc = day, QtyAvailable = 40m, DaysUntilExpiry = 5,
            AgingBucket = InventoryAgingBucket.Current_0_30, VelocityCategory = InventoryMovementVelocityCategory.FastMoving
        });
        db.DailyInventoryUtilizationSnapshots.Add(new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = null, DateUtc = day, TimeGrain = TimeGrain.Daily,
            VolumetricCubeFillPercent = 96m, PalletPositionOccupancyPercent = 92m
        });
        db.PickTasks.Add(new PickTask { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, QuantityToPick = 50, QuantityPicked = 10 });
        db.OutboundOrders.Add(new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "ORD-BREACH-1", FacilityId = facId, ClientId = clientId,
            CustomerName = "Everest Retail", Status = OutboundOrderStatus.Allocated,
            OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = now.AddMinutes(-15)
        });
        db.DailyCarrierPerformanceRecords.Add(new DailyCarrierPerformanceRecord
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, CarrierCode = "MISSING", DateUtc = day, TimeGrain = TimeGrain.Daily, DispatchedShipmentsCount = 5
        });
        db.DailyClientProfitabilityPartitions.Add(new DailyClientProfitabilityPartition
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, CurrencyCode = "NPR", DateUtc = day,
            NetOperatingRevenue = 5000m, DirectTransportationCost = 6200m, TotalAuthoritativeCost = 6700m,
            AuthoritativeContribution = -1700m, HasRevenueEvidence = true, HasAuthoritativeCostEvidence = true
        });
        db.MonitoringAlerts.Add(new MonitoringAlert
        {
            Id = Guid.NewGuid(), ClientId = clientId, FacilityId = facId, RuleId = Guid.NewGuid(),
            RuleNameSnapshot = "High Freight Drift", CategorySnapshot = "TransportationFinancial",
            MetricSnapshot = "FreightVariancePercent", ComparisonSnapshot = "GreaterThan", ThresholdSnapshot = 10m,
            ThresholdUnitSnapshot = "Percent", CurrencyCodeSnapshot = "NPR", ObservedValue = 25m,
            Explanation = "Observed +25% NPR freight drift.", Severity = MonitoringSeverity.High,
            Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true,
            FirstObservedAtUtc = now, LastObservedAtUtc = now
        });
        await db.SaveChangesAsync();

        var service = new DecisionIntelligenceService(db, AnalyticsTestAuthHelper.CreateTransportAuth(db, user), user, new Scores());
        var overview = await service.GetConsolidatedOverviewAsync(facId, null, day.AddDays(-1), day);

        Assert.True(overview.IsAdvisoryOnly);
        Assert.Equal("Asia/Kathmandu", overview.FacilityTimezone);
        Assert.Contains(overview.Recommendations, r => r.Domain == "Inventory" && r.Priority == "Critical");
        Assert.Contains(overview.Recommendations, r => r.Domain == "SpaceAndSlotting" && r.Priority == "Critical");
        Assert.Contains(overview.Recommendations, r => r.Domain == "Workforce" && r.EvidenceStatus == "InsufficientEvidence");
        Assert.Contains(overview.Recommendations, r => r.Domain == "Transportation" && r.EvidenceStatus == "InsufficientEvidence");
        Assert.Contains(overview.Recommendations, r => r.Domain == "Profitability" && r.CurrencyCode == "NPR" && r.Priority == "Critical");
        Assert.Contains(overview.Recommendations, r => r.Domain == "Monitoring" && r.CurrencyCode == "NPR");
    }

    [Fact]
    public async Task CarrierRanksRealRatesThenTransitThenCodeAndLeavesMissingEvidenceUnranked()
    {
        var user=new TestCurrentUserContext{UserId=Guid.NewGuid(),UserType=UserType.Staff,RolesList=["SuperAdmin"]};using var db=TestDbContextFactory.Create(new(){BypassTenantFilter=true},user,Guid.NewGuid().ToString());
        var scores=new Scores();var service=new DecisionIntelligenceService(db,AnalyticsTestAuthHelper.CreateTransportAuth(db,user),user,scores);var day=DateTime.UtcNow.Date;
        var result=await service.GetCarrierAdviceAsync(["C","B","A","MISSING","A"],day,day,null,null,null);
        Assert.Equal(new[]{"A","B","C","MISSING"},result.Candidates.Select(x=>x.CarrierCode));Assert.Equal(new int?[]{1,2,3,null},result.Candidates.Select(x=>x.Rank));Assert.Equal(4,scores.Calls);
        Assert.Contains("not a quotation",result.Basis);
    }

    [Fact]
    public async Task P757_Remediation_Enforces_CurrencyMaster_FreightMatching_StaleRanking_And_ClientLaborGate()
    {
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var staffUser = new TestCurrentUserContext
        {
            UserId = Guid.NewGuid(),
            UserType = UserType.Staff,
            FacilityId = facId,
            RolesList = ["SuperAdmin"]
        };
        using var db = TestDbContextFactory.Create(new() { BypassTenantFilter = true }, staffUser, Guid.NewGuid().ToString());
        var now = DateTime.UtcNow;
        var day = now.Date;
        var staleDay = day.AddDays(-12);

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "KTM-02", Name = "Kathmandu West", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true });

        // Stale Critical inventory alert (12 days old) vs Authoritative Critical SLA breach (today)
        db.DailyInventoryAgingSnapshots.Add(new DailyInventoryAgingSnapshot
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, ItemId = Guid.NewGuid(),
            Sku = "SKU-STALE", LocationId = Guid.NewGuid(), LocationCode = "A-01",
            SnapshotDateUtc = staleDay, QtyAvailable = 10m, DaysUntilExpiry = 2,
            AgingBucket = InventoryAgingBucket.Current_0_30, VelocityCategory = InventoryMovementVelocityCategory.FastMoving
        });
        db.OutboundOrders.Add(new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "ORD-LIVE-BREACH", FacilityId = facId, ClientId = clientId,
            CustomerName = "Live Buyer", Status = OutboundOrderStatus.Allocated,
            OrderDateUtc = now.AddHours(-6), RequiredShipDateUtc = now.AddMinutes(-30)
        });
        // Soft-deleted breached order must be ignored
        db.OutboundOrders.Add(new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "ORD-DELETED", FacilityId = facId, ClientId = clientId,
            CustomerName = "Deleted Buyer", Status = OutboundOrderStatus.Allocated, IsDeleted = true,
            OrderDateUtc = now.AddHours(-6), RequiredShipDateUtc = now.AddMinutes(-30)
        });

        // Summary freight variance (+40%) with equal shipment counts (used only when no CarrierCostRecords exist)
        var summary = CarrierFreightCostSummary.Create("NPL-AIR", facId, day, TimeGrain.Daily, "NPR", clientId);
        summary.TotalShipmentsQuotedCount = 5;
        summary.TotalShipmentsBilledCount = 5;
        summary.TotalQuotedAmountUsd = 1000m;
        summary.TotalBilledAmountUsd = 1400m;
        db.CarrierFreightCostSummaries.Add(summary);
        await db.SaveChangesAsync();

        var service = new DecisionIntelligenceService(db, AnalyticsTestAuthHelper.CreateTransportAuth(db, staffUser), staffUser, new Scores());

        // 1. Empty CurrencyMaster -> fail closed (suppresses monetary freight variance)
        var noCurrOv = await service.GetConsolidatedOverviewAsync(facId, null, staleDay, day);
        Assert.DoesNotContain(noCurrOv.Recommendations, r => r.RecommendationId.StartsWith("FREIGHT-VAR-"));

        // Authoritative Critical SLA must outrank Stale Critical Inventory
        var slaIdx = noCurrOv.Recommendations.ToList().FindIndex(r => r.RecommendationId.StartsWith("TRANS-SLA-"));
        var invIdx = noCurrOv.Recommendations.ToList().FindIndex(r => r.RecommendationId.StartsWith("INV-EXP-"));
        Assert.True(slaIdx >= 0 && invIdx > slaIdx, "Authoritative Critical SLA must rank ahead of Stale Critical Inventory.");

        // 2. Seed active NPR -> summary fallback emits explicit Unverified (never Partial/Authoritative)
        db.Currencies.Add(CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "Rs", 2));
        await db.SaveChangesAsync();
        var fallbackOv = await service.GetConsolidatedOverviewAsync(facId, null, staleDay, day);
        var fallbackFreight = Assert.Single(fallbackOv.Recommendations, r => r.RecommendationId.StartsWith("FREIGHT-VAR-"));
        Assert.Equal("Unverified", fallbackFreight.EvidenceStatus);

        // 3. Seed shipment-matched CarrierCostRecords -> emits Authoritative (+35% NPR)
        var shipId = Guid.NewGuid();
        db.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientId, facId, shipId, "NPL-AIR", CarrierServiceLevel.StandardGround, 1000m, 0m, 0m, "NPR", "k-est-1", now.AddMinutes(-30), status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientId, facId, shipId, "NPL-AIR", CarrierServiceLevel.StandardGround, 1350m, 0m, 0m, "NPR", "k-inv-1", now.AddMinutes(-10), status: CarrierCostStatus.Invoiced));
        await db.SaveChangesAsync();
        var authOv = await service.GetConsolidatedOverviewAsync(facId, null, staleDay, day);
        var authFreight = Assert.Single(authOv.Recommendations, r => r.RecommendationId.StartsWith("FREIGHT-VAR-"));
        Assert.Equal("Authoritative", authFreight.EvidenceStatus);

        // 4. Client holding only DecisionLaborView (no DecisionTransportationView) is rejected 403
        var clientLaborOnly = new TestCurrentUserContext
        {
            UserId = Guid.NewGuid(),
            UserType = UserType.Client,
            TenantId = clientId,
            FacilityId = facId,
            PermissionsList = [Permissions.Analytics.DecisionLaborView]
        };
        var cliSvc = new DecisionIntelligenceService(db, AnalyticsTestAuthHelper.CreateTransportAuth(db, clientLaborOnly), clientLaborOnly, new Scores());
        await Assert.ThrowsAsync<ForbiddenException>(() => cliSvc.GetConsolidatedOverviewAsync(facId, clientId, day, day));
    }
    private sealed class Scores:ICarrierScorecardService
    {
        public int Calls;
        public Task<CarrierScorecardDto> GetCarrierScorecardAsync(string code,DateTime start,DateTime end,Guid? facilityId=null,Guid? clientId=null,CarrierServiceLevel? serviceLevel=null,CancellationToken cancellationToken=default)
        {Calls++;return Task.FromResult(new CarrierScorecardDto{CarrierCode=code,SampleSize=code=="MISSING"?0:30,IsStatisticallyReliable=code!="MISSING",OnTimeDeliveryRatePercent=code=="MISSING"?null:code=="C"?80:90,AverageTransitDays=2});}
        public Task<TransitTimeDistributionDto> GetTransitTimeDistributionAsync(string c,DateTime s,DateTime e,Guid? f=null,Guid? t=null,CarrierServiceLevel? l=null,string? country=null,string? state=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<DeliveryExceptionIntelligenceDto> GetDeliveryExceptionIntelligenceAsync(string c,DateTime s,DateTime e,Guid? f=null,Guid? t=null,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
