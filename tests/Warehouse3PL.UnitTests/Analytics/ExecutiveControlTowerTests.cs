using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Analytics;

/// <summary>
/// Comprehensive verification test suite for Phase 6.1:
/// Executive Control Tower, Real-Time Operational Visibility, Hourly Throughput Pacing,
/// Dock &amp; Yard Turn-Times, Order SLA Monitoring, Bottleneck Diagnostics &amp; Multi-Facility Rollups.
/// </summary>
public class ExecutiveControlTowerTests
{
    private class TestControlTowerFixture
    {
        public string DbName { get; } = Guid.NewGuid().ToString();
        public Guid ChicagoFacilityId { get; set; } = Guid.NewGuid();
        public Guid DallasFacilityId { get; set; } = Guid.NewGuid();
        public Guid AtlantaFacilityId { get; set; } = Guid.NewGuid();
        public Guid ClientAlphaId { get; set; } = Guid.NewGuid();
        public Guid ClientBetaId { get; set; } = Guid.NewGuid();
    }

    private static async Task<TestControlTowerFixture> SeedTestEnvironmentAsync()
    {
        var fix = new TestControlTowerFixture();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var fac1 = new Facility
        {
            Id = fix.ChicagoFacilityId,
            FacilityCode = "CHI-01",
            Name = "Chicago Central Logistics Hub",
            IsActive = true
        };

        var fac2 = new Facility
        {
            Id = fix.DallasFacilityId,
            FacilityCode = "DAL-02",
            Name = "Dallas Distribution Center",
            IsActive = true
        };

        var fac3 = new Facility
        {
            Id = fix.AtlantaFacilityId,
            FacilityCode = "ATL-03",
            Name = "Atlanta Gateway Terminal",
            IsActive = true
        };

        var client1 = new Client
        {
            Id = fix.ClientAlphaId,
            CompanyName = "Alpha Omnichannel Retail",
            AccountCode = "AOR01",
            Status = ClientStatus.Active,
            Currency = "USD"
        };

        var client2 = new Client
        {
            Id = fix.ClientBetaId,
            CompanyName = "Beta Direct Brands",
            AccountCode = "BDB02",
            Status = ClientStatus.Active,
            Currency = "USD"
        };

        await context.Facilities.AddRangeAsync(fac1, fac2, fac3);
        await context.Clients.AddRangeAsync(client1, client2);
        await context.SaveChangesAsync();

        return fix;
    }

    #region 1. Hourly Throughput & Pacing Tests

    [Fact]
    public async Task Test_01_HourlyThroughput_Aggregates_Buckets_Correctly()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);

        // Events at 09:15 and 09:45 should fall into 09:00:00 bucket
        var time0915 = new DateTime(2026, 11, 13, 9, 15, 0, DateTimeKind.Utc);
        var time0945 = new DateTime(2026, 11, 13, 9, 45, 0, DateTimeKind.Utc);
        // Event at 10:10 should fall into 10:00:00 bucket
        var time1010 = new DateTime(2026, 11, 13, 10, 10, 0, DateTimeKind.Utc);

        await projService.ProcessOrderReceivedAsync(Guid.NewGuid(), 1, fix.ChicagoFacilityId, fix.ClientAlphaId, time0915, 20);
        await projService.ProcessPickCompletedAsync(Guid.NewGuid(), 2, fix.ChicagoFacilityId, fix.ClientAlphaId, time0945, lines: 40, units: 160, pickDurationHours: 1.5m);
        await projService.ProcessOrderReceivedAsync(Guid.NewGuid(), 3, fix.ChicagoFacilityId, fix.ClientAlphaId, time1010, 35);

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var pacing = await queryService.GetHourlyThroughputPacingAsync(
            fix.ChicagoFacilityId,
            new DateTime(2026, 11, 13, 8, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc));

        Assert.Equal(2, pacing.Count);

        // 09:00 Bucket
        var bucket9 = pacing.First(p => p.HourTimestampUtc.Hour == 9);
        Assert.Equal(20, bucket9.OrdersReceivedCount);
        Assert.Equal(40, bucket9.LinesPickedCount);
        Assert.Equal(160, bucket9.UnitsPickedCount);
        Assert.Equal(106.67m, bucket9.UnitsPerLaborHour); // 160 / 1.5m = 106.67

        // 10:00 Bucket
        var bucket10 = pacing.First(p => p.HourTimestampUtc.Hour == 10);
        Assert.Equal(35, bucket10.OrdersReceivedCount);
        Assert.Equal(0, bucket10.UnitsPickedCount);
    }

    #endregion

    #region 2. Dock Door, Yard Occupancy & Turn-Time Analytics

    [Fact]
    public async Task Test_02_DockYard_Calculates_Wait_Service_And_TurnTimes_Accurately()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);
        var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);

        // Update physical capacity: 20 dock doors (12 occupied), 50 yard spots (35 occupied)
        await projService.ProcessDockYardCapacityUpdatedAsync(Guid.NewGuid(), 1, fix.ChicagoFacilityId, now, totalDoors: 20, occupiedDoors: 12, totalYardSpots: 50, occupiedYardSpots: 35);

        // Vehicle 1: CheckIn -> Spotted after 25m wait -> Dock Released after 45m service -> Departed (total turn time: 70m)
        await projService.ProcessTruckCheckedInAsync(Guid.NewGuid(), 2, fix.ChicagoFacilityId, now, 1);
        await projService.ProcessTruckSpottedAtDockAsync(Guid.NewGuid(), 3, fix.ChicagoFacilityId, now, yardWaitMinutes: 25m, 1);
        await projService.ProcessDockReleasedAsync(Guid.NewGuid(), 4, fix.ChicagoFacilityId, now, dockServiceMinutes: 45m, 1);
        await projService.ProcessTruckDepartedAsync(Guid.NewGuid(), 5, fix.ChicagoFacilityId, now, totalTurnTimeMinutes: 70m, 1);

        // Vehicle 2: CheckIn -> Spotted after 35m wait -> Dock Released after 55m service -> Departed (total turn time: 90m)
        await projService.ProcessTruckCheckedInAsync(Guid.NewGuid(), 6, fix.ChicagoFacilityId, now, 1);
        await projService.ProcessTruckSpottedAtDockAsync(Guid.NewGuid(), 7, fix.ChicagoFacilityId, now, yardWaitMinutes: 35m, 1);
        await projService.ProcessDockReleasedAsync(Guid.NewGuid(), 8, fix.ChicagoFacilityId, now, dockServiceMinutes: 55m, 1);
        await projService.ProcessTruckDepartedAsync(Guid.NewGuid(), 9, fix.ChicagoFacilityId, now, totalTurnTimeMinutes: 90m, 1);

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var dockStatus = await queryService.GetDockYardStatusAsync(fix.ChicagoFacilityId, now);

        Assert.Equal(60.00m, dockStatus.DockDoorUtilizationPercent); // 12 / 20 = 60.00%
        Assert.Equal(70.00m, dockStatus.YardOccupancyPercent); // 35 / 50 = 70.00%
        Assert.Equal(2, dockStatus.TrucksCheckedInCount);
        Assert.Equal(2, dockStatus.TrucksDepartedCount);

        // Average wait time = (25 + 35) / 2 = 30.00 mins
        Assert.Equal(30.00m, dockStatus.AverageYardWaitTimeMinutes);
        // Average dock service time = (45 + 55) / 2 = 50.00 mins
        Assert.Equal(50.00m, dockStatus.AverageDockServiceTimeMinutes);
        // Average total turn time = (70 + 90) / 2 = 80.00 mins
        Assert.Equal(80.00m, dockStatus.AverageTotalTurnTimeMinutes);
    }

    [Fact]
    public void Test_03_DockYard_Rejects_Negative_Times_Or_Invalid_Counts()
    {
        var snapshot = FacilityDockYardSnapshot.Create(Guid.NewGuid(), DateTime.UtcNow, TimeGrain.Daily);

        Assert.Throws<ValidationException>(() => snapshot.RecordTruckCheckIn(-1));
        Assert.Throws<ValidationException>(() => snapshot.RecordTruckSpottedAtDock(-10m, 1));
        Assert.Throws<ValidationException>(() => snapshot.RecordDockReleased(-5m, 1));
        Assert.Throws<ValidationException>(() => snapshot.RecordTruckDeparture(-20m, 1));
        Assert.Throws<ValidationException>(() => snapshot.UpdateCapacity(10, 15, 20, 10)); // occupied > total doors
    }

    #endregion

    #region 3. Order SLA Countdown & Fulfillment Risk Monitoring

    [Fact]
    public async Task Test_04_SlaCountdown_Evaluates_All_Six_Boundary_States()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var refTime = new DateTime(2026, 11, 13, 14, 0, 0, DateTimeKind.Utc);

        // 1. OnTrack: Cutoff is 18:00 (4 hours remaining > 2 hours)
        var orderOnTrack = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-SLA-01",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Target Store #102",
            Status = OutboundOrderStatus.Allocated,
            OrderDateUtc = refTime.AddHours(-2),
            RequiredShipDateUtc = refTime.AddHours(4)
        };

        // 2. ApproachingDeadline: Cutoff is 15:30 (90 mins remaining: between 60m and 120m)
        var orderApproaching = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-SLA-02",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Walmart DC #44",
            Status = OutboundOrderStatus.InProgress,
            OrderDateUtc = refTime.AddHours(-4),
            RequiredShipDateUtc = refTime.AddMinutes(90)
        };

        // 3. AtRisk: Cutoff is 14:40 (40 mins remaining: <= 60m)
        var orderAtRisk = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-SLA-03",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Best Buy Hub",
            Status = OutboundOrderStatus.InProgress,
            OrderDateUtc = refTime.AddHours(-3),
            RequiredShipDateUtc = refTime.AddMinutes(40)
        };

        // 4. Breached: Cutoff was 13:30 (30 mins past cutoff without completed dispatch)
        var orderBreached = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-SLA-04",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Home Depot #12",
            Status = OutboundOrderStatus.Allocated,
            OrderDateUtc = refTime.AddHours(-6),
            RequiredShipDateUtc = refTime.AddMinutes(-30)
        };

        // 5. CompletedWithinSla: Dispatched at 13:00 with RequiredShipDate 13:30
        var orderCompletedIn = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-SLA-05",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Costco #88",
            Status = OutboundOrderStatus.Completed,
            OrderDateUtc = refTime.AddHours(-8),
            RequiredShipDateUtc = refTime.AddMinutes(-30),
            DeliveredAtUtc = refTime.AddMinutes(-60),
            DeliveryStatusUpdatedAtUtc = refTime.AddMinutes(-60)
        };

        // 6. CompletedOutsideSla: Dispatched at 14:30 with RequiredShipDate 13:00
        var orderCompletedOut = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-SLA-06",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Kroger #99",
            Status = OutboundOrderStatus.Completed,
            OrderDateUtc = refTime.AddHours(-8),
            RequiredShipDateUtc = refTime.AddMinutes(-60),
            DeliveredAtUtc = refTime.AddMinutes(30),
            DeliveryStatusUpdatedAtUtc = refTime.AddMinutes(30)
        };

        var shpIn = new Shipment
        {
            Id = Guid.NewGuid(), ClientId = fix.ClientAlphaId, FacilityId = fix.ChicagoFacilityId,
            ShipmentNumber = "SHP-SLA-05", CarrierCode = "FEDEX",
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = refTime.AddMinutes(-60)
        };
        var shpOut = new Shipment
        {
            Id = Guid.NewGuid(), ClientId = fix.ClientAlphaId, FacilityId = fix.ChicagoFacilityId,
            ShipmentNumber = "SHP-SLA-06", CarrierCode = "FEDEX",
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = refTime.AddMinutes(30)
        };

        await context.OutboundOrders.AddRangeAsync(orderOnTrack, orderApproaching, orderAtRisk, orderBreached, orderCompletedIn, orderCompletedOut);
        await context.Shipments.AddRangeAsync(shpIn, shpOut);
        await context.Packages.AddRangeAsync(
            new Package { Id = Guid.NewGuid(), ClientId = fix.ClientAlphaId, FacilityId = fix.ChicagoFacilityId, OutboundOrderId = orderCompletedIn.Id, ShipmentId = shpIn.Id, PackageNumber = "PKG-SLA-05" },
            new Package { Id = Guid.NewGuid(), ClientId = fix.ClientAlphaId, FacilityId = fix.ChicagoFacilityId, OutboundOrderId = orderCompletedOut.Id, ShipmentId = shpOut.Id, PackageNumber = "PKG-SLA-06" });
        await context.SaveChangesAsync();

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var slaDashboard = await queryService.GetOrderFulfillmentSlaDashboardAsync(fix.ChicagoFacilityId, null, refTime);

        Assert.Equal(1, slaDashboard.OnTrackCount);
        Assert.Equal(1, slaDashboard.ApproachingDeadlineCount);
        Assert.Equal(1, slaDashboard.AtRiskCount);
        Assert.Equal(1, slaDashboard.BreachedCount);
        Assert.Equal(1, slaDashboard.CompletedWithinSlaCount);
        Assert.Equal(1, slaDashboard.CompletedOutsideSlaCount);

        // Total orders = 6. In compliance = CompletedWithin(1) + OnTrack(1) + Approaching(1) = 3 -> 50.00%
        Assert.Equal(50.00m, slaDashboard.SlaAdherencePercent);

        // Urgent list should contain Breached, AtRisk, and ApproachingDeadline in ascending remaining minutes
        Assert.Equal(3, slaDashboard.UrgentOrders.Count);
        Assert.Equal("ORD-SLA-04", slaDashboard.UrgentOrders[0].OrderNumber); // Breached (-30m)
        Assert.Equal("ORD-SLA-03", slaDashboard.UrgentOrders[1].OrderNumber); // AtRisk (40m)
        Assert.Equal("ORD-SLA-02", slaDashboard.UrgentOrders[2].OrderNumber); // Approaching (90m)
    }

    [Fact]
    public async Task Test_05_SlaCountdown_Timezone_Normalization()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        // 14:00 Central Time = 20:00 UTC
        var cutoffUtc = new DateTime(2026, 11, 13, 20, 0, 0, DateTimeKind.Utc);
        var currentUtc = new DateTime(2026, 11, 13, 19, 15, 0, DateTimeKind.Utc); // 45 mins before cutoff

        var order = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = "ORD-TZ-01",
            ClientId = fix.ClientAlphaId,
            FacilityId = fix.ChicagoFacilityId,
            CustomerName = "Nordstrom Direct",
            Status = OutboundOrderStatus.InProgress,
            OrderDateUtc = currentUtc.AddHours(-3),
            RequiredShipDateUtc = cutoffUtc
        };

        await context.OutboundOrders.AddAsync(order);
        await context.SaveChangesAsync();

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var dashboard = await queryService.GetOrderFulfillmentSlaDashboardAsync(fix.ChicagoFacilityId, null, currentUtc);

        // 45 mins remaining in UTC evaluation corresponds directly to AtRisk
        Assert.Equal(1, dashboard.AtRiskCount);
        Assert.Equal(45.0, dashboard.UrgentOrders[0].RemainingMinutes);
    }

    #endregion

    #region 4. Bottleneck Diagnostics & Heatmaps

    [Fact]
    public async Task Test_06_Bottleneck_Diagnostic_Receiving_Congestion_Severity()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);
        var now = DateTime.UtcNow;

        // Stage critical receiving congestion: average yard wait time = 75 minutes, yard occupancy = 90%
        await projService.ProcessDockYardCapacityUpdatedAsync(Guid.NewGuid(), 1, fix.ChicagoFacilityId, now, totalDoors: 10, occupiedDoors: 8, totalYardSpots: 20, occupiedYardSpots: 18);
        await projService.ProcessTruckCheckedInAsync(Guid.NewGuid(), 2, fix.ChicagoFacilityId, now, 6);
        await projService.ProcessTruckSpottedAtDockAsync(Guid.NewGuid(), 3, fix.ChicagoFacilityId, now, yardWaitMinutes: 450m, count: 6); // avg 75m

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var bottlenecks = await queryService.GetFacilityBottlenecksAsync(fix.ChicagoFacilityId, now);

        Assert.Equal(BottleneckSeverity.Critical, bottlenecks.ReceivingCongestion.Severity);
        Assert.Contains("Critical yard congestion", bottlenecks.ReceivingCongestion.SummaryMessage);
        // Health score should incur 25 point penalty -> 75
        Assert.Equal(75, bottlenecks.OverallHealthScore);
    }

    [Fact]
    public async Task Test_07_Bottleneck_Diagnostic_Picking_Backlog_Severity()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        // Create 25 allocated orders for Chicago (Warning threshold: > 20 orders)
        for (int i = 0; i < 25; i++)
        {
            await context.OutboundOrders.AddAsync(new OutboundOrder
            {
                Id = Guid.NewGuid(),
                OrderNumber = $"ORD-PICK-BACKLOG-{i:D2}",
                ClientId = fix.ClientAlphaId,
                FacilityId = fix.ChicagoFacilityId,
                CustomerName = $"Retail Store {i}",
                Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = DateTime.UtcNow.AddHours(-1)
            });
        }
        await context.SaveChangesAsync();

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var bottlenecks = await queryService.GetFacilityBottlenecksAsync(fix.ChicagoFacilityId, DateTime.UtcNow);

        Assert.Equal(BottleneckSeverity.Warning, bottlenecks.PickingBacklog.Severity);
        Assert.Equal(25, bottlenecks.PickingBacklog.QueueDepth);
        // Warning penalty is 10 points -> 90
        Assert.Equal(90, bottlenecks.OverallHealthScore);
    }

    #endregion

    #region 5. Multi-Facility Executive Rollup & Comparative Benchmarks

    [Fact]
    public async Task Test_08_MultiFacility_Executive_Rollup_Calculates_Network_Benchmarks()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);
        var now = DateTime.UtcNow.Date;

        // Chicago: 100 received, 80 dispatched (SDA 80%), Pick: 800 units over 8 hours (UPH = 100)
        await projService.ProcessOrderReceivedAsync(Guid.NewGuid(), 1, fix.ChicagoFacilityId, fix.ClientAlphaId, now, 100);
        await projService.ProcessPickCompletedAsync(Guid.NewGuid(), 2, fix.ChicagoFacilityId, fix.ClientAlphaId, now, lines: 200, units: 800, pickDurationHours: 8m);
        for (int i = 0; i < 8; i++)
        {
            await projService.ProcessOrderDispatchedAsync(Guid.NewGuid(), 10 + i, fix.ChicagoFacilityId, fix.ClientAlphaId, now, packages: 10, cycleTimeHours: 2.5m, eligibleCutoff: true, sameDayDispatched: true);
        }
        for (int i = 0; i < 2; i++)
        {
            await projService.ProcessOrderDispatchedAsync(Guid.NewGuid(), 20 + i, fix.ChicagoFacilityId, fix.ClientAlphaId, now, packages: 10, cycleTimeHours: 5.0m, eligibleCutoff: true, sameDayDispatched: false);
        }
        await projService.ProcessInventorySnapshotAsync(Guid.NewGuid(), 30, fix.ChicagoFacilityId, null, now, totalLocations: 1000, occupiedLocations: 800, totalCbm: 5000m, occupiedCbm: 4000m, 200, 10000, 500000m, 5, 200, 10000m);

        // Dallas: 50 received, 50 dispatched (SDA 100%), Pick: 600 units over 4 hours (UPH = 150)
        await projService.ProcessOrderReceivedAsync(Guid.NewGuid(), 31, fix.DallasFacilityId, fix.ClientBetaId, now, 50);
        await projService.ProcessPickCompletedAsync(Guid.NewGuid(), 32, fix.DallasFacilityId, fix.ClientBetaId, now, lines: 150, units: 600, pickDurationHours: 4m);
        for (int i = 0; i < 5; i++)
        {
            await projService.ProcessOrderDispatchedAsync(Guid.NewGuid(), 40 + i, fix.DallasFacilityId, fix.ClientBetaId, now, packages: 10, cycleTimeHours: 2.0m, eligibleCutoff: true, sameDayDispatched: true);
        }
        await projService.ProcessInventorySnapshotAsync(Guid.NewGuid(), 50, fix.DallasFacilityId, null, now, totalLocations: 1000, occupiedLocations: 600, totalCbm: 5000m, occupiedCbm: 3000m, 150, 8000, 400000m, 2, 100, 5000m);

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var multiFac = await queryService.GetMultiFacilityComparisonAsync(now);

        Assert.Equal(3, multiFac.Facilities.Count); // Chicago, Dallas, Atlanta
        Assert.Equal(150, multiFac.TotalOrdersReceivedToday); // 100 + 50 + 0
        Assert.Equal(15, multiFac.TotalOrdersDispatchedToday); // 10 + 5 + 0

        var chiSummary = multiFac.Facilities.First(f => f.FacilityId == fix.ChicagoFacilityId);
        Assert.Equal(80.00m, chiSummary.SameDayDispatchAdherencePercent);
        Assert.Equal(100.00m, chiSummary.UnitsPerLaborHour);
        Assert.Equal(80.00m, chiSummary.VolumetricCubeFillPercent);

        var dalSummary = multiFac.Facilities.First(f => f.FacilityId == fix.DallasFacilityId);
        Assert.Equal(100.00m, dalSummary.SameDayDispatchAdherencePercent);
        Assert.Equal(150.00m, dalSummary.UnitsPerLaborHour);
        Assert.Equal(60.00m, dalSummary.VolumetricCubeFillPercent);
    }

    #endregion

    #region 6. Multi-Tenant & Facility Access Security

    [Fact]
    public async Task Test_09_ControlTower_Enforces_Tenant_Security_Boundary()
    {
        var fix = await SeedTestEnvironmentAsync();

        // Non-staff user restricted to ClientAlpha
        var clientAlphaUser = new TestCurrentUserContext
        {
            UserType = UserType.Client,
            TenantId = fix.ClientAlphaId
        };

        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { TenantId = fix.ClientAlphaId, BypassTenantFilter = false },
            clientAlphaUser,
            fix.DbName);

        var queryService = new AnalyticsQueryService(context, clientAlphaUser, NullLogger<AnalyticsQueryService>.Instance);

        // Attempting to query ClientBeta SLA or profitability must throw UnauthorizedException
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            queryService.GetOrderFulfillmentSlaDashboardAsync(fix.ChicagoFacilityId, fix.ClientBetaId));

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            queryService.GetClientProfitabilityAsync(fix.ClientBetaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow));
    }

    [Fact]
    public async Task Test_10_ControlTower_Enforces_Facility_Security_Boundary()
    {
        var fix = await SeedTestEnvironmentAsync();

        // Supervisor restricted to Chicago
        var chicagoSupervisor = new TestCurrentUserContext
        {
            UserType = UserType.Client,
            FacilityId = fix.ChicagoFacilityId
        };

        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            chicagoSupervisor,
            fix.DbName);

        var queryService = new AnalyticsQueryService(context, chicagoSupervisor, NullLogger<AnalyticsQueryService>.Instance);

        // Attempting to query Dallas dock/yard status or bottlenecks must throw UnauthorizedException
        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            queryService.GetDockYardStatusAsync(fix.DallasFacilityId));

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            queryService.GetFacilityBottlenecksAsync(fix.DallasFacilityId));
    }

    #endregion

    #region 7. Metadata Freshness & Executive Overview

    [Fact]
    public async Task Test_11_ControlTower_Exposes_Accurate_Metric_Freshness_Metadata()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var overview = await queryService.GetExecutiveOverviewAsync(fix.ChicagoFacilityId, DateTime.UtcNow);

        Assert.NotNull(overview.FreshnessMetadata);
        Assert.Equal(DataFreshnessStatus.Unavailable, overview.FreshnessMetadata.FreshnessStatus);
        Assert.False(overview.FreshnessMetadata.HasProjectionEvidence);
        Assert.Null(overview.FreshnessMetadata.LastProjectionUpdateUtc);
        Assert.Equal("America/Chicago", overview.FreshnessMetadata.FacilityTimezone);
        Assert.Equal(1, overview.FreshnessMetadata.ProjectionVersion);
    }

    [Fact]
    public async Task Test_12_DockYard_Event_Ingestion_Idempotency()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);
        var eventId = Guid.NewGuid();
        var date = DateTime.UtcNow;

        // Process truck check-in
        await projService.ProcessTruckCheckedInAsync(eventId, 1, fix.ChicagoFacilityId, date, 1);

        var snapshot = await context.FacilityDockYardSnapshots
            .FirstOrDefaultAsync(s => s.FacilityId == fix.ChicagoFacilityId && s.DateUtc == date.Date);

        Assert.NotNull(snapshot);
        Assert.Equal(1, snapshot.TrucksCheckedInCount);

        // Replay exact same event (at-least-once delivery duplicate)
        await projService.ProcessTruckCheckedInAsync(eventId, 1, fix.ChicagoFacilityId, date, 1);

        snapshot = await context.FacilityDockYardSnapshots
            .FirstOrDefaultAsync(s => s.FacilityId == fix.ChicagoFacilityId && s.DateUtc == date.Date);

        // Count must remain 1, never double-counted to 2
        Assert.Equal(1, snapshot!.TrucksCheckedInCount);
    }

    [Fact]
    public async Task Test_13_ExecutiveOverview_Consolidates_All_Control_Tower_Panels()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);
        var now = DateTime.UtcNow;

        await projService.ProcessOrderReceivedAsync(Guid.NewGuid(), 1, fix.ChicagoFacilityId, fix.ClientAlphaId, now, 80);
        await projService.ProcessPickCompletedAsync(Guid.NewGuid(), 2, fix.ChicagoFacilityId, fix.ClientAlphaId, now, 100, 400, 4m);
        await projService.ProcessDockYardCapacityUpdatedAsync(Guid.NewGuid(), 3, fix.ChicagoFacilityId, now, 10, 5, 30, 15);

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var overview = await queryService.GetExecutiveOverviewAsync(fix.ChicagoFacilityId, now);

        Assert.NotNull(overview);
        Assert.Equal(80, overview.Summary.OrdersReceivedToday);
        Assert.Equal(400, overview.Summary.UnitsPickedToday);
        Assert.Equal(50.00m, overview.DockYardStatus.DockDoorUtilizationPercent);
        Assert.Equal(50.00m, overview.DockYardStatus.YardOccupancyPercent);
        Assert.Equal(100, overview.Bottlenecks.OverallHealthScore);
        Assert.Equal(DataFreshnessStatus.Live, overview.FreshnessMetadata.FreshnessStatus);
    }

    [Fact]
    public async Task Test_14_Replay_Purges_Hourly_And_DockYard_Snapshots_Cleanly()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] },
            fix.DbName);

        var projService = new AnalyticsProjectionService(context, NullLogger<AnalyticsProjectionService>.Instance);
        var now = DateTime.UtcNow;

        await projService.ProcessOrderReceivedAsync(Guid.NewGuid(), 1, fix.ChicagoFacilityId, fix.ClientAlphaId, now, 10);
        await projService.ProcessTruckCheckedInAsync(Guid.NewGuid(), 2, fix.ChicagoFacilityId, now, 2);

        var hourlyCount = await context.HourlyFacilityThroughputSnapshots.CountAsync();
        var dockCount = await context.FacilityDockYardSnapshots.CountAsync();
        Assert.Equal(1, hourlyCount);
        Assert.Equal(1, dockCount);

        // Replay FacilityProductivity (purges hourly snapshots)
        await projService.ReplayProjectionsAsync(AnalyticsProjectionService.FacilityProductivityProjection, ProjectionReplayMode.FromBeginning);
        Assert.Equal(1, await context.HourlyFacilityThroughputSnapshots.CountAsync());

        // Replay DockYard (purges dock snapshots)
        await projService.ReplayProjectionsAsync(AnalyticsProjectionService.DockYardProjection, ProjectionReplayMode.FromBeginning);
        Assert.Equal(1, await context.FacilityDockYardSnapshots.CountAsync());
    }

    [Fact]
    public async Task Test_15_Bottlenecks_Compute_Real_Packing_And_Dispatch_Delays_And_Facility_LocalDate()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var ktmFacId = Guid.NewGuid();
        await context.Facilities.AddAsync(new Facility
        {
            Id = ktmFacId,
            FacilityCode = "KTM-01",
            Name = "Kathmandu Logistics Hub",
            CountryCode = "NP",
            Timezone = "Asia/Kathmandu",
            IsActive = true
        });
        var locId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc); // 2026-12-18 01:45 in Asia/Kathmandu (+05:45)

        // Seed 6 active/suspended packing sessions with > 125m dwell (Critical PackingDelays = -25)
        for (int i = 0; i < 6; i++)
        {
            await context.PackingSessions.AddAsync(new PackingSession
            {
                Id = Guid.NewGuid(),
                FacilityId = ktmFacId,
                ClientId = fix.ClientAlphaId,
                PackingStationLocationId = locId,
                OutboundOrderId = orderId,
                OperatorUserId = Guid.NewGuid(),
                StartedAtUtc = now.AddMinutes(-(130 + i)),
                Status = i == 0 ? PackingSessionStatus.Suspended : PackingSessionStatus.Active
            });
        }

        // Seed 7 staged ReadyForDispatch shipments with 100m dwell (Warning DispatchDelays = -10)
        for (int i = 0; i < 7; i++)
        {
            await context.Shipments.AddAsync(new Shipment
            {
                Id = Guid.NewGuid(),
                FacilityId = ktmFacId,
                ClientId = fix.ClientAlphaId,
                ShipmentNumber = $"SHP-STG-{i:D2}",
                CarrierCode = "FEDEX",
                Status = ShipmentStatus.ReadyForDispatch,
                CreatedAt = now.AddMinutes(-100),
                SnapshotCapturedAtUtc = now.AddMinutes(-100)
            });
        }
        await context.SaveChangesAsync();

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var bottlenecks = await queryService.GetFacilityBottlenecksAsync(ktmFacId, now);

        Assert.Equal("Asia/Kathmandu", bottlenecks.FacilityTimezone);
        Assert.Equal("2026-12-18", bottlenecks.FacilityLocalDate);
        Assert.False(bottlenecks.ReceivingCongestion.HasOperationalEvidence);
        Assert.Equal("NoDockYardSnapshot", bottlenecks.ReceivingCongestion.EvidenceBasis);

        Assert.Equal(BottleneckSeverity.Critical, bottlenecks.PackingDelays.Severity);
        Assert.Equal(6, bottlenecks.PackingDelays.QueueDepth);
        Assert.True(bottlenecks.PackingDelays.MetricValue >= 130m);
        Assert.Equal("LivePackingSessions", bottlenecks.PackingDelays.EvidenceBasis);

        Assert.Equal(BottleneckSeverity.Warning, bottlenecks.DispatchDelays.Severity);
        Assert.Equal(7, bottlenecks.DispatchDelays.QueueDepth);
        Assert.Equal(100m, bottlenecks.DispatchDelays.MetricValue);
        Assert.Equal("EstimatedStagingWaitFromShipmentTimestamp", bottlenecks.DispatchDelays.EvidenceBasis);
        Assert.Equal("Estimated", bottlenecks.DispatchDelays.AvailabilityStatus);

        // 100 - 25 (Packing Critical) - 10 (Dispatch Warning) = 65
        Assert.Equal(65, bottlenecks.OverallHealthScore);
    }

    [Fact]
    public async Task Test_16_MultiFacility_And_Overview_Reflect_Real_Freshness_Bottlenecks_And_SlaBreaches()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var now = DateTime.UtcNow;
        var staleTimestamp = now.AddHours(-3);
        var staleSummary = DailyFacilityProductivitySummary.Create(fix.ChicagoFacilityId, now.Date, TimeGrain.Daily);
        staleSummary.UpdatedAt = staleTimestamp;
        await context.DailyFacilityProductivitySummaries.AddAsync(staleSummary);

        // Seed 2 breached outbound orders and 22 allocated orders at Dallas -> 1 bottleneck & 2 SLA breaches
        for (int i = 0; i < 22; i++)
        {
            await context.OutboundOrders.AddAsync(new OutboundOrder
            {
                Id = Guid.NewGuid(),
                OrderNumber = $"DAL-ORD-{i:D2}",
                ClientId = fix.ClientBetaId,
                FacilityId = fix.DallasFacilityId,
                CustomerName = "SLA Risk Buyer",
                Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = now.AddHours(-5),
                RequiredShipDateUtc = i < 2 ? now.AddMinutes(-20) : now.AddHours(4)
            });
        }
        await context.SaveChangesAsync();

        var queryService = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var overview = await queryService.GetExecutiveOverviewAsync(fix.ChicagoFacilityId, now);
        Assert.True(overview.FreshnessMetadata.HasProjectionEvidence);
        Assert.Equal(DataFreshnessStatus.Stale, overview.FreshnessMetadata.FreshnessStatus);

        var multi = await queryService.GetMultiFacilityComparisonAsync(now);
        var dal = multi.Facilities.Single(f => f.FacilityId == fix.DallasFacilityId);
        Assert.Equal(1, dal.ActiveBottlenecksCount);
        Assert.Equal(2, dal.CriticalSlaBreachesCount);
    }

    [Fact]
    public async Task Test_17_ControlTower_P757_Remediation_Enforces_Confidentiality_Isolation_SlaGating_And_Weighted_Rollups()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var now = new DateTime(2026, 12, 18, 14, 30, 0, DateTimeKind.Utc);
        var day = now.Date;

        // Seed canonical profitability partition at Chicago
        var part = DailyClientProfitabilityPartition.Create(
            fix.ClientAlphaId, fix.ChicagoFacilityId, day, "USD",
            ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, now);
        part.HasRevenueEvidence = true;
        part.HasAuthoritativeCostEvidence = true;
        part.NetOperatingRevenue = 5000m;
        part.FreightRevenue = 1000m;
        part.DirectTransportationCost = 700m;
        part.AuthoritativeContribution = 1500m;
        await context.DailyClientProfitabilityPartitions.AddAsync(part);

        // Seed Beta's overdue packing sessions at shared Chicago facility (must NOT leak to Client Alpha)
        var packLocId = Guid.NewGuid();
        var betaOrderId = Guid.NewGuid();
        for (int i = 0; i < 6; i++)
        {
            await context.PackingSessions.AddAsync(new PackingSession
            {
                Id = Guid.NewGuid(),
                FacilityId = fix.ChicagoFacilityId,
                ClientId = fix.ClientBetaId,
                PackingStationLocationId = packLocId,
                OutboundOrderId = betaOrderId,
                OperatorUserId = Guid.NewGuid(),
                StartedAtUtc = now.AddMinutes(-150),
                Status = PackingSessionStatus.Active
            });
        }

        // Seed weighted multi-facility productivity (Chicago: 100 units / 2 hrs = 50 UPH; Dallas: 10 units / 1 hr = 10 UPH -> weighted = 110/3 = 36.67, NOT unweighted avg 30.00)
        var chiProd = DailyFacilityProductivitySummary.Create(fix.ChicagoFacilityId, day, TimeGrain.Daily);
        chiProd.UnitsPickedCount = 100;
        chiProd.TotalPickHours = 2m;
        chiProd.EligibleOrdersCutoffCount = 9;
        chiProd.SameDayDispatchedCutoffCount = 9;
        var dalProd = DailyFacilityProductivitySummary.Create(fix.DallasFacilityId, day, TimeGrain.Daily);
        dalProd.UnitsPickedCount = 10;
        dalProd.TotalPickHours = 1m;
        dalProd.EligibleOrdersCutoffCount = 1;
        dalProd.SameDayDispatchedCutoffCount = 0;
        await context.DailyFacilityProductivitySummaries.AddRangeAsync(chiProd, dalProd);
        await context.SaveChangesAsync();

        // 1. Client scope on Control Tower Summary: redacts buy-side financial partitions & preserves full timestamp AsOfUtc
        var clientScope = new AuthorizedAnalyticsScope(
            UserId: Guid.NewGuid(),
            UserType: UserType.Client,
            IsSuperAdmin: false,
            FacilityId: fix.ChicagoFacilityId,
            ClientId: fix.ClientAlphaId,
            AuthorizedFacilities: new[] { fix.ChicagoFacilityId },
            HasMultiFacilityRead: false,
            Permissions: new HashSet<string> { Permissions.Analytics.ControlTowerView });

        var clientSvc = new AnalyticsQueryService(
            context,
            new TestCurrentUserContext { UserType = UserType.Client, TenantId = fix.ClientAlphaId, FacilityId = fix.ChicagoFacilityId },
            NullLogger<AnalyticsQueryService>.Instance);

        var cliSummary = await clientSvc.GetControlTowerSummaryAsync(fix.ChicagoFacilityId, now, default, clientScope);
        Assert.Equal("Restricted", cliSummary.FinancialValuationStatus);
        Assert.Null(cliSummary.AuthoritativeBilledRevenueToday);
        Assert.Null(cliSummary.AuthoritativeNetFreightMarginToday);
        Assert.Empty(cliSummary.FinancialCurrencyPartitions);
        Assert.Equal(now, cliSummary.AsOfUtc);

        // 2. Client scope on Bottlenecks: isolated from Client Beta's 6 overdue packing sessions
        var cliBottlenecks = await clientSvc.GetFacilityBottlenecksAsync(fix.ChicagoFacilityId, now, default, clientScope);
        Assert.Equal(0, cliBottlenecks.PackingDelays.QueueDepth);
        Assert.Equal(BottleneckSeverity.Normal, cliBottlenecks.PackingDelays.Severity);
        Assert.Equal("NoSnapshot", cliBottlenecks.ReceivingCongestion.AvailabilityStatus);
        Assert.False(cliBottlenecks.HasCompleteStageEvidence);

        // 3. Executive overview without SlaView omits SlaDashboard
        var cliOverview = await clientSvc.GetExecutiveOverviewAsync(fix.ChicagoFacilityId, now, default, clientScope);
        Assert.False(cliOverview.IsSlaAuthorized);
        Assert.Null(cliOverview.SlaDashboard);

        // 4. Hourly pacing rejects inverted and >31-day windows
        var staffSvc = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        await Assert.ThrowsAsync<ValidationException>(() =>
            staffSvc.GetHourlyThroughputPacingAsync(fix.ChicagoFacilityId, now, now.AddHours(-2)));
        await Assert.ThrowsAsync<ValidationException>(() =>
            staffSvc.GetHourlyThroughputPacingAsync(fix.ChicagoFacilityId, now.AddDays(-40), now));

        // 5. Weighted multi-facility network rollups
        var multi = await staffSvc.GetMultiFacilityComparisonAsync(now);
        Assert.Equal(36.67m, multi.NetworkBlendedUnitsPerLaborHour);
        Assert.Equal(90.00m, multi.NetworkSameDayDispatchAdherencePercent);
    }

    [Fact]
    public async Task Test_18_ControlTower_Residual_StaffClientConfinement_DeliveredDispatch_KathmanduWindow_And_MissingProjections()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var ktmFacId = Guid.NewGuid();
        await context.Facilities.AddAsync(new Facility
        {
            Id = ktmFacId, FacilityCode = "KTM-RES", Name = "Kathmandu Residual Hub",
            CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true
        });

        // 2026-12-18 00:30 NPT == 2026-12-17 18:45 UTC (local day starts at 2026-12-17 18:15 UTC)
        var nowUtc = new DateTime(2026, 12, 17, 18, 45, 0, DateTimeKind.Utc);

        // Seed Client A shipment dispatched & subsequently delivered inside Kathmandu local day!
        await context.Shipments.AddAsync(new Shipment
        {
            Id = Guid.NewGuid(), FacilityId = ktmFacId, ClientId = fix.ClientAlphaId,
            ShipmentNumber = "SHP-DELIV-A", CarrierCode = "NPL-AIR",
            Status = ShipmentStatus.Dispatched,
            DeliveryStatus = TrackingMilestoneStatus.Delivered,
            DispatchedAtUtc = new DateTime(2026, 12, 17, 18, 30, 0, DateTimeKind.Utc)
        });
        // Seed Client B overdue packing session at same facility (must be excluded when Staff selects Client A!)
        await context.PackingSessions.AddAsync(new PackingSession
        {
            Id = Guid.NewGuid(), FacilityId = ktmFacId, ClientId = fix.ClientBetaId,
            PackingStationLocationId = Guid.NewGuid(), OutboundOrderId = Guid.NewGuid(),
            OperatorUserId = Guid.NewGuid(), StartedAtUtc = nowUtc.AddMinutes(-150), Status = PackingSessionStatus.Active
        });
        // Seed overlapping 18:00 UTC hourly bucket for Kathmandu (+05:45 starts at 18:15 UTC)
        var overlappingBucket = HourlyFacilityThroughputSnapshot.Create(ktmFacId, new DateTime(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc));
        overlappingBucket.RecordOrderReceived(12);
        await context.HourlyFacilityThroughputSnapshots.AddAsync(overlappingBucket);

        // Seed profitability for Client A (NPR 1000) and Client B (NPR 9000) to verify Staff client confinement
        var partA = DailyClientProfitabilityPartition.Create(fix.ClientAlphaId, ktmFacId, nowUtc.Date, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, nowUtc);
        partA.HasRevenueEvidence = true; partA.HasAuthoritativeCostEvidence = true; partA.NetOperatingRevenue = 1000m; partA.AuthoritativeContribution = 300m;
        var partB = DailyClientProfitabilityPartition.Create(fix.ClientBetaId, ktmFacId, nowUtc.Date, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, nowUtc);
        partB.HasRevenueEvidence = true; partB.HasAuthoritativeCostEvidence = true; partB.NetOperatingRevenue = 9000m; partB.AuthoritativeContribution = 4000m;
        await context.DailyClientProfitabilityPartitions.AddRangeAsync(partA, partB);
        await context.SaveChangesAsync();

        var staffClientAScope = new AuthorizedAnalyticsScope(
            UserId: Guid.NewGuid(), UserType: UserType.Staff, IsSuperAdmin: false,
            FacilityId: ktmFacId, ClientId: fix.ClientAlphaId,
            AuthorizedFacilities: new[] { ktmFacId }, HasMultiFacilityRead: false,
            Permissions: new HashSet<string> { Permissions.Analytics.ControlTowerView, Permissions.Analytics.ProfitabilityView, Permissions.Analytics.ProductivityView });

        var svc = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff, FacilityId = ktmFacId }, NullLogger<AnalyticsQueryService>.Instance);

        // 1. Staff selecting Client A excludes Client B's packing bottleneck & Client B's profitability, and counts Delivered shipment!
        var bottlenecks = await svc.GetFacilityBottlenecksAsync(ktmFacId, nowUtc, default, staffClientAScope);
        Assert.Equal(0, bottlenecks.PackingDelays.QueueDepth);
        Assert.True(bottlenecks.DispatchDelays.HasOperationalEvidence);
        Assert.Equal("LiveDispatchEvents", bottlenecks.DispatchDelays.EvidenceBasis);

        var summary = await svc.GetControlTowerSummaryAsync(ktmFacId, nowUtc, default, staffClientAScope);
        Assert.Equal(1000m, summary.AuthoritativeBilledRevenueToday);
        Assert.Equal("UtcDailyProjectionBucket_FractionalTimezoneOffset", summary.ProjectionReportingWindowBasis);

        // 2. Kathmandu hourly pacing includes overlapping 18:00 UTC bucket with explicit fractional-offset disclosure
        var (_, _, localStartUtc, localEndUtc) = await svc.GetFacilityLocalDayWindowUtcAsync(ktmFacId, nowUtc);
        var pacing = await svc.GetHourlyThroughputPacingAsync(ktmFacId, localStartUtc, nowUtc, default, staffClientAScope);
        Assert.Single(pacing);
        Assert.Equal(12, pacing[0].OrdersReceivedCount);
        Assert.True(pacing[0].OverlapsFractionalTimezoneBoundary);
        Assert.NotNull(pacing[0].ReportingBucketNote);

        // 2b. Client caller on hourly pacing & summary has workforce telemetry redacted (P757-F01-R02)
        var clientScope = new AuthorizedAnalyticsScope(
            UserId: Guid.NewGuid(), UserType: UserType.Client, IsSuperAdmin: false,
            FacilityId: ktmFacId, ClientId: fix.ClientAlphaId,
            AuthorizedFacilities: new[] { ktmFacId }, HasMultiFacilityRead: false,
            Permissions: new HashSet<string> { Permissions.Analytics.ControlTowerView, Permissions.Analytics.ProductivityView });
        var clientPacing = await svc.GetHourlyThroughputPacingAsync(ktmFacId, localStartUtc, nowUtc, default, clientScope);
        Assert.True(clientPacing[0].IsWorkforceTelemetryRedacted);
        Assert.Equal(0, clientPacing[0].ActiveWorkerHeadcount);
        Assert.Equal(0m, clientPacing[0].UnitsPerLaborHour);
        var clientSummary = await svc.GetControlTowerSummaryAsync(ktmFacId, nowUtc, default, clientScope);
        Assert.True(clientSummary.IsWorkforceTelemetryRedacted);
        Assert.Equal(0m, clientSummary.UnitsPerLaborHourToday);

        // 2c. Contractual SLA adherence strictly separated from 24h heuristic fallback (P757-F04-R02)
        await context.OutboundOrders.AddRangeAsync(
            new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = "SLA-CONTRACT-OK", FacilityId = ktmFacId, ClientId = fix.ClientAlphaId,
                CustomerName = "Contract Buyer", Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = nowUtc.AddHours(-2), RequiredShipDateUtc = nowUtc.AddHours(6)
            },
            new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = "SLA-HEUR-LATE", FacilityId = ktmFacId, ClientId = fix.ClientAlphaId,
                CustomerName = "Heuristic Buyer", Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = nowUtc.AddHours(-30), RequiredShipDateUtc = null
            });
        await context.SaveChangesAsync();
        var slaDash = await svc.GetOrderFulfillmentSlaDashboardAsync(ktmFacId, fix.ClientAlphaId, nowUtc, default, staffClientAScope);
        Assert.Equal(1, slaDash.ContractualEvaluatedOrdersCount);
        Assert.Equal(100m, slaDash.ContractualSlaAdherencePercent);
        Assert.Equal(1, slaDash.HeuristicFallbackOrdersCount);
        Assert.Equal("IncompleteContractualCohort", slaDash.SlaDeadlineBasis);
        Assert.False(slaDash.HasCompleteContractualSlaCohort);
        Assert.Contains(slaDash.UrgentOrders, u => u.OrderNumber == "SLA-HEUR-LATE" && u.IsHeuristicDeadline);

        // 3. Missing executive projections report Unavailable (never Live) and partial coverage is disclosed
        var overview = await svc.GetExecutiveOverviewAsync(ktmFacId, nowUtc, default, staffClientAScope);
        Assert.Equal(DataFreshnessStatus.Unavailable, overview.FreshnessMetadata.FreshnessStatus);
        Assert.Null(overview.FreshnessMetadata.LastProjectionUpdateUtc);
        Assert.False(overview.FreshnessMetadata.HasProjectionEvidence);
        Assert.False(overview.FreshnessMetadata.HasCompleteProjectionCoverage);
        Assert.Equal(0, overview.FreshnessMetadata.ObservedProjectionSourceCount);
    }

    [Fact]
    public async Task Test_19_ControlTower_TerminalExceptions_NetworkScope_PerFacilityStaleFreshness_And_ContractualSla50Pct()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var now = DateTime.UtcNow;
        var day = now.Date;

        // 1. P757-F03-R03: Two facilities with projection ages 1 min (Chicago) and 120 min (Dallas) => Stale network freshness + Partial coverage!
        var chiProd = DailyFacilityProductivitySummary.Create(fix.ChicagoFacilityId, day, TimeGrain.Daily);
        chiProd.UpdatedAt = now.AddMinutes(-1);
        var dalProd = DailyFacilityProductivitySummary.Create(fix.DallasFacilityId, day, TimeGrain.Daily);
        dalProd.UpdatedAt = now.AddMinutes(-120);
        await context.DailyFacilityProductivitySummaries.AddRangeAsync(chiProd, dalProd);

        // 2. P757-F04-R03/R05: 1 contractual on-time (full early delivery) + 1 contractual late (verified late dispatch) + 1 Completed missing completion timestamp + 1 heuristic order => EXACTLY 50% contractual adherence!
        var lateDispOrderId = Guid.NewGuid();
        var lateDispShpId = Guid.NewGuid();
        await context.OutboundOrders.AddRangeAsync(
            new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = "SLA-ONTIME", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
                CustomerName = "OnTime Buyer", Status = OutboundOrderStatus.Completed,
                OrderDateUtc = now.AddHours(-4), RequiredShipDateUtc = now.AddHours(-1),
                DeliveryStatus = OrderDeliveryStatus.Delivered,
                DeliveredAtUtc = now.AddHours(-2)
            },
            new OutboundOrder
            {
                Id = lateDispOrderId, OrderNumber = "SLA-LATE", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
                CustomerName = "Late Buyer", Status = OutboundOrderStatus.Completed,
                OrderDateUtc = now.AddHours(-4), RequiredShipDateUtc = now.AddHours(-2),
                DeliveryStatus = OrderDeliveryStatus.Delivered,
                DeliveredAtUtc = now.AddHours(-1)
            },
            new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = "SLA-MISSING-TS", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
                CustomerName = "Missing Ts Buyer", Status = OutboundOrderStatus.Completed,
                OrderDateUtc = now.AddHours(-4), RequiredShipDateUtc = now.AddHours(-1),
                DeliveredAtUtc = null, DeliveryStatusUpdatedAtUtc = null
            },
            new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = "SLA-HEURISTIC", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
                CustomerName = "Heuristic Buyer", Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = now.AddHours(-30), RequiredShipDateUtc = null
            });
        await context.Shipments.AddAsync(new Shipment
        {
            Id = lateDispShpId, FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            ShipmentNumber = "SHP-SLA-LATE-19", CarrierCode = "FEDEX",
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = now.AddHours(-1)
        });
        await context.Packages.AddAsync(new Package
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            OutboundOrderId = lateDispOrderId, ShipmentId = lateDispShpId, PackageNumber = "PKG-SLA-LATE-19"
        });
        await context.SaveChangesAsync();

        var svc = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);

        // Multi-facility Staff scoped to Client Alpha (only authorized for Chicago, NOT Dallas)
        var multiStaffClientA = new AuthorizedAnalyticsScope(
            UserId: Guid.NewGuid(), UserType: UserType.Staff, IsSuperAdmin: false,
            FacilityId: null, ClientId: fix.ClientAlphaId,
            AuthorizedFacilities: new[] { fix.ChicagoFacilityId }, HasMultiFacilityRead: true,
            Permissions: new HashSet<string> { Permissions.Analytics.MultiFacilityView, Permissions.Analytics.ControlTowerView, Permissions.Analytics.SlaView });

        var multiComp = await svc.GetMultiFacilityComparisonAsync(now, default, multiStaffClientA);
        var onlyFac = Assert.Single(multiComp.Facilities);
        Assert.Equal(fix.ChicagoFacilityId, onlyFac.FacilityId);

        // Network executive overview across BOTH Chicago (1m) and Dallas (120m) => Stale + PartialProjectionSnapshots
        var netOverview = await svc.GetExecutiveOverviewAsync(null, now);
        Assert.Equal(DataFreshnessStatus.Stale, netOverview.FreshnessMetadata.FreshnessStatus);
        Assert.Equal("PartialProjectionSnapshots", netOverview.FreshnessMetadata.ProjectionEvidenceStatus);
        Assert.False(netOverview.FreshnessMetadata.HasCompleteProjectionCoverage);

        // Contractual SLA adherence: 1 on-time + 1 late = 50.00%, excluding missing completion timestamp & heuristic order!
        var sla = await svc.GetOrderFulfillmentSlaDashboardAsync(fix.ChicagoFacilityId, fix.ClientAlphaId, now, default, multiStaffClientA);
        Assert.Equal(2, sla.ContractualEvaluatedOrdersCount);
        Assert.Equal(50.00m, sla.ContractualSlaAdherencePercent);
        Assert.Equal(1, sla.MissingCompletionEvidenceOrdersCount);
        Assert.Equal(1, sla.HeuristicFallbackOrdersCount);
        Assert.False(sla.HasCompleteContractualSlaCohort);
    }

    [Fact]
    public async Task Test_20_ControlTower_R04_ExactActiveFacilityCoverage_ClientInvIsolation_1000OrderSla_And_DispatchVsDelivery()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var now = DateTime.UtcNow;
        var day = now.Date;

        // 1. P757-F03-R04: Active Chicago (all 3 projections), Active Dallas (no projections), Inactive Facility C (all 3 projections!)
        // Inactive Facility C MUST NOT count toward active facility coverage -> coverage must remain Partial!
        var inactiveFacId = Guid.NewGuid();
        await context.Facilities.AddAsync(new Facility
        {
            Id = inactiveFacId, FacilityCode = "INACT-C", Name = "Inactive Hub C", CountryCode = "US", Timezone = "UTC", IsActive = false
        });
        var chiProd = DailyFacilityProductivitySummary.Create(fix.ChicagoFacilityId, day, TimeGrain.Daily); chiProd.UpdatedAt = now.AddMinutes(-1);
        var chiDock = FacilityDockYardSnapshot.Create(fix.ChicagoFacilityId, day, TimeGrain.Daily); chiDock.UpdatedAt = now.AddMinutes(-1);
        var chiInvClientOnly = new DailyInventoryUtilizationSnapshot { Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId, DateUtc = day, TimeGrain = TimeGrain.Daily, UpdatedAt = now.AddMinutes(-1) };
        var inactProd = DailyFacilityProductivitySummary.Create(inactiveFacId, day, TimeGrain.Daily); inactProd.UpdatedAt = now.AddMinutes(-1);
        var inactDock = FacilityDockYardSnapshot.Create(inactiveFacId, day, TimeGrain.Daily); inactDock.UpdatedAt = now.AddMinutes(-1);
        var inactInv = new DailyInventoryUtilizationSnapshot { Id = Guid.NewGuid(), FacilityId = inactiveFacId, ClientId = null, DateUtc = day, TimeGrain = TimeGrain.Daily, UpdatedAt = now.AddMinutes(-1) };
        await context.DailyFacilityProductivitySummaries.AddRangeAsync(chiProd, inactProd);
        await context.FacilityDockYardSnapshots.AddRangeAsync(chiDock, inactDock);
        await context.DailyInventoryUtilizationSnapshots.AddRangeAsync(chiInvClientOnly, inactInv);
        await context.SaveChangesAsync();

        var svc = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);

        // Fresh client-specific inventory projection on Chicago cannot substitute for missing facility-wide (ClientId == null) inventory!
        var chiOv = await svc.GetExecutiveOverviewAsync(fix.ChicagoFacilityId, now);
        Assert.Null(chiOv.FreshnessMetadata.InventoryUtilizationLastUpdateUtc);
        Assert.False(chiOv.FreshnessMetadata.HasCompleteProjectionCoverage);
        Assert.Equal("PartialProjectionSnapshots", chiOv.FreshnessMetadata.ProjectionEvidenceStatus);

        // Even after adding facility-wide inventory on Chicago, Inactive Facility C cannot cover missing Active Dallas!
        await context.DailyInventoryUtilizationSnapshots.AddAsync(new DailyInventoryUtilizationSnapshot
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = null, DateUtc = day, TimeGrain = TimeGrain.Daily, UpdatedAt = now.AddMinutes(-1)
        });
        await context.SaveChangesAsync();
        var netOv = await svc.GetExecutiveOverviewAsync(null, now);
        Assert.False(netOv.FreshnessMetadata.HasCompleteProjectionCoverage);
        Assert.Equal("PartialProjectionSnapshots", netOv.FreshnessMetadata.ProjectionEvidenceStatus);

        // 2. P757-F04-R04: Order dispatched ON TIME via Shipment.DispatchedAtUtc <= RequiredShipDateUtc, delivered LATER => ON TIME!
        // Plus Completed order with ONLY DeliveryStatusUpdatedAtUtc (no DispatchedAtUtc or DeliveredAtUtc) => MissingCompletionEvidence!
        var dispOnTimeOrderId = Guid.NewGuid();
        var dispShipmentId = Guid.NewGuid();
        await context.OutboundOrders.AddRangeAsync(
            new OutboundOrder
            {
                Id = dispOnTimeOrderId, OrderNumber = "DISP-ONTIME-DELIV-LATE", FacilityId = fix.DallasFacilityId, ClientId = fix.ClientBetaId,
                CustomerName = "Ship SLA Buyer", Status = OutboundOrderStatus.Completed,
                OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = now.AddHours(-4),
                DeliveredAtUtc = now.AddHours(-1), DeliveryStatusUpdatedAtUtc = now.AddHours(-1)
            },
            new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = "COMPLETED-STATUS-ONLY", FacilityId = fix.DallasFacilityId, ClientId = fix.ClientBetaId,
                CustomerName = "Unverified Buyer", Status = OutboundOrderStatus.Completed,
                OrderDateUtc = now.AddHours(-8), RequiredShipDateUtc = now.AddHours(-2),
                DeliveredAtUtc = null, DeliveryStatusUpdatedAtUtc = now.AddHours(-3)
            });
        await context.Shipments.AddAsync(new Shipment
        {
            Id = dispShipmentId, FacilityId = fix.DallasFacilityId, ClientId = fix.ClientBetaId,
            ShipmentNumber = "SHP-ONTIME-01", CarrierCode = "FEDEX",
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = now.AddHours(-6)
        });
        await context.Packages.AddAsync(new Package
        {
            Id = Guid.NewGuid(), FacilityId = fix.DallasFacilityId, ClientId = fix.ClientBetaId,
            OutboundOrderId = dispOnTimeOrderId, ShipmentId = dispShipmentId, PackageNumber = "PKG-OT-1"
        });
        await context.SaveChangesAsync();

        var dalSla = await svc.GetOrderFulfillmentSlaDashboardAsync(fix.DallasFacilityId, fix.ClientBetaId, now);
        Assert.Equal(1, dalSla.ContractualEvaluatedOrdersCount);
        Assert.Equal(1, dalSla.CompletedWithinSlaCount);
        Assert.Equal(0, dalSla.CompletedOutsideSlaCount);
        Assert.Equal(100.00m, dalSla.ContractualSlaAdherencePercent);
        Assert.Equal(1, dalSla.MissingCompletionEvidenceOrdersCount);
        Assert.False(dalSla.HasCompleteContractualSlaCohort);

        // 3. P757-F04-R04: 500 late + 500 on-time contractual orders (1,000 total > old Take(500) cap) => EXACT 50.00%!
        var bulkOrders = new List<OutboundOrder>(1000);
        for (int i = 0; i < 500; i++)
        {
            bulkOrders.Add(new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = $"BULK-LATE-{i:D4}", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
                CustomerName = "Bulk Late", Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = now.AddHours(-12), RequiredShipDateUtc = now.AddMinutes(-30)
            });
            bulkOrders.Add(new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = $"BULK-OK-{i:D4}", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
                CustomerName = "Bulk OnTime", Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = now.AddHours(-2), RequiredShipDateUtc = now.AddHours(6)
            });
        }
        await context.OutboundOrders.AddRangeAsync(bulkOrders);
        await context.SaveChangesAsync();

        var bulkSla = await svc.GetOrderFulfillmentSlaDashboardAsync(fix.ChicagoFacilityId, fix.ClientAlphaId, now);
        Assert.Equal(1000, bulkSla.ContractualEvaluatedOrdersCount);
        Assert.Equal(50.00m, bulkSla.ContractualSlaAdherencePercent);
        Assert.Equal(20, bulkSla.UrgentOrders.Count);
    }

    [Fact]
    public async Task Test_21_ControlTower_R05_ShippingSlaEvidence_CompleteMultiPackageDispatch_And_LateDeliveryWithoutDispatch()
    {
        var fix = await SeedTestEnvironmentAsync();
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            fix.DbName);

        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var reqShip = now.AddHours(-4);

        // 1. Verified on-time dispatch followed by late delivery => CompletedWithinSla
        var ordOnTimeDisp = new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "R05-ONTIME-DISP", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            CustomerName = "OnTime Dispatch Buyer", Status = OutboundOrderStatus.Completed,
            OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = reqShip,
            DeliveryStatus = OrderDeliveryStatus.Delivered, DeliveredAtUtc = now.AddHours(-1)
        };
        var shpOnTime = new Shipment
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            ShipmentNumber = "SHP-R05-OT", CarrierCode = "FEDEX",
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = now.AddHours(-5)
        };
        var pkgOnTime = new Package
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            OutboundOrderId = ordOnTimeDisp.Id, ShipmentId = shpOnTime.Id, PackageNumber = "PKG-R05-OT"
        };

        // 2. Verified late dispatch => CompletedOutsideSla
        var ordLateDisp = new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "R05-LATE-DISP", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            CustomerName = "Late Dispatch Buyer", Status = OutboundOrderStatus.Completed,
            OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = reqShip,
            DeliveryStatus = OrderDeliveryStatus.Delivered, DeliveredAtUtc = now.AddHours(-1)
        };
        var shpLate = new Shipment
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            ShipmentNumber = "SHP-R05-LATE", CarrierCode = "FEDEX",
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = now.AddHours(-2)
        };
        var pkgLate = new Package
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            OutboundOrderId = ordLateDisp.Id, ShipmentId = shpLate.Id, PackageNumber = "PKG-R05-LATE"
        };

        // 3. Missing dispatch evidence with late delivery => Insufficient evidence (NOT a breach!)
        var ordLateDelivNoDisp = new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "R05-LATE-DELIV-NODISP", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            CustomerName = "Late Deliv No Disp Buyer", Status = OutboundOrderStatus.Completed,
            OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = reqShip,
            DeliveryStatus = OrderDeliveryStatus.Delivered, DeliveredAtUtc = now.AddHours(-1)
        };

        // 4. Verified full delivery BEFORE shipping deadline => CompletedWithinSla
        var ordEarlyFullDeliv = new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "R05-EARLY-DELIV", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            CustomerName = "Early Delivery Buyer", Status = OutboundOrderStatus.Completed,
            OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = reqShip,
            DeliveryStatus = OrderDeliveryStatus.Delivered, DeliveredAtUtc = now.AddHours(-6)
        };

        // 5. Incomplete multi-package dispatch evidence (pkg 1 dispatched on time, pkg 2 NOT dispatched) with late delivery => Insufficient evidence!
        var ordIncompleteMulti = new OutboundOrder
        {
            Id = Guid.NewGuid(), OrderNumber = "R05-INCOMPLETE-MULTI", FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            CustomerName = "Incomplete MultiPkg Buyer", Status = OutboundOrderStatus.Completed,
            OrderDateUtc = now.AddHours(-10), RequiredShipDateUtc = reqShip,
            DeliveryStatus = OrderDeliveryStatus.Delivered, DeliveredAtUtc = now.AddHours(-1)
        };
        var pkgMulti1 = new Package
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            OutboundOrderId = ordIncompleteMulti.Id, ShipmentId = shpOnTime.Id, PackageNumber = "PKG-R05-M1"
        };
        var pkgMulti2 = new Package
        {
            Id = Guid.NewGuid(), FacilityId = fix.ChicagoFacilityId, ClientId = fix.ClientAlphaId,
            OutboundOrderId = ordIncompleteMulti.Id, ShipmentId = null, PackageNumber = "PKG-R05-M2"
        };

        await context.OutboundOrders.AddRangeAsync(ordOnTimeDisp, ordLateDisp, ordLateDelivNoDisp, ordEarlyFullDeliv, ordIncompleteMulti);
        await context.Shipments.AddRangeAsync(shpOnTime, shpLate);
        await context.Packages.AddRangeAsync(pkgOnTime, pkgLate, pkgMulti1, pkgMulti2);
        await context.SaveChangesAsync();

        var svc = new AnalyticsQueryService(context, new TestCurrentUserContext { UserType = UserType.Staff }, NullLogger<AnalyticsQueryService>.Instance);
        var sla = await svc.GetOrderFulfillmentSlaDashboardAsync(fix.ChicagoFacilityId, fix.ClientAlphaId, now);

        // Conclusive orders = #1 (on-time disp) + #2 (late disp) + #4 (early full delivery) = 3 (2 on-time, 1 late => 66.67%)
        // Inconclusive orders = #3 (late delivery without dispatch) + #5 (incomplete multi-package dispatch) = 2
        Assert.Equal(3, sla.ContractualEvaluatedOrdersCount);
        Assert.Equal(2, sla.CompletedWithinSlaCount);
        Assert.Equal(1, sla.CompletedOutsideSlaCount);
        Assert.Equal(66.67m, sla.ContractualSlaAdherencePercent);
        Assert.Equal(2, sla.MissingCompletionEvidenceOrdersCount);
        Assert.False(sla.HasCompleteContractualSlaCohort);
        Assert.Equal("IncompleteContractualCohort", sla.SlaDeadlineBasis);
    }

    #endregion
}

