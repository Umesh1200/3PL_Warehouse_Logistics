using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Analytics;

/// <summary>
/// Phase 7.5.1B Mandatory Backend Correctness Remediation tests:
/// - Facility timezone resolution (Asia/Kathmandu &amp; America/New_York; no hardcoded America/Chicago)
/// - Removal of fabricated 10m unit-cost fallbacks (CostUnavailable tracking)
/// - Multi-currency partitioning (NPR + USD never silently summed)
/// - Authorized aging snapshot refresh idempotency &amp; currency provenance
/// - Deterministic seasonal classification methodology (non-ML)
/// </summary>
public sealed class Phase751BInventoryIntelligenceCorrectnessTests
{
    [Fact]
    public async Task ControlTowerExecutiveOverview_UsesAuthoritativeFacilityTimezone_ForNepalAndUs()
    {
        var dbName = $"P751B_Tz_{Guid.NewGuid():N}";
        var npFacId = Guid.NewGuid();
        var usFacId = Guid.NewGuid();

        using (var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName))
        {
            db.Facilities.AddRange(
                new Facility { Id = npFacId, FacilityCode = "NP-KTM", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true },
                new Facility { Id = usFacId, FacilityCode = "US-NYC", Name = "New York Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
            await db.SaveChangesAsync();

            var queryService = new AnalyticsQueryService(
                db,
                new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] },
                NullLogger<AnalyticsQueryService>.Instance);

            var npOverview = await queryService.GetExecutiveOverviewAsync(npFacId);
            var usOverview = await queryService.GetExecutiveOverviewAsync(usFacId);

            Assert.Equal("Asia/Kathmandu", npOverview.FreshnessMetadata.FacilityTimezone);
            Assert.Equal("America/New_York", usOverview.FreshnessMetadata.FacilityTimezone);
        }
    }

    [Fact]
    public async Task AbcClassification_RemovesFabricated10mFallback_AndPartitionsMixedCurrencies()
    {
        var dbName = $"P751B_Abc_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var npClientId = Guid.NewGuid();
        var usClientId = Guid.NewGuid();
        var pricedNpItemId = Guid.NewGuid();
        var unpricedNpItemId = Guid.NewGuid();
        var pricedUsItemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "NP-MIX", Name = "Nepal Mixed Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = npClientId, AccountCode = "NP-C1", CompanyName = "Nepal Client", Currency = "NPR", Status = ClientStatus.Active },
            new Client { Id = usClientId, AccountCode = "US-C2", CompanyName = "US Client", Currency = "USD", Status = ClientStatus.Active });
        db.Items.AddRange(
            new Item { Id = pricedNpItemId, ClientId = npClientId, Sku = "NP-PRICED", Description = "Priced NPR", UnitPrice = 500m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = unpricedNpItemId, ClientId = npClientId, Sku = "NP-UNPRICED", Description = "Unpriced NPR", UnitPrice = 0m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = pricedUsItemId, ClientId = usClientId, Sku = "US-PRICED", Description = "Priced USD", UnitPrice = 25m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });

        var now = DateTime.UtcNow;
        db.InventoryMovementEventLogs.AddRange(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, pricedNpItemId, "NP-PRICED", InventoryMovementEventType.OutboundPick, 10m, now.AddDays(-5), unitCost: 500m, isCanonicalDemand: true, unitCostCurrencyCode: "NPR"),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, unpricedNpItemId, "NP-UNPRICED", InventoryMovementEventType.OutboundPick, 50m, now.AddDays(-5), unitCost: 0m, isCanonicalDemand: true),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, usClientId, pricedUsItemId, "US-PRICED", InventoryMovementEventType.OutboundPick, 20m, now.AddDays(-5), unitCost: 25m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);

        // 1. Single-client Nepal run: unpriced SKU must NOT receive fabricated 10m cost
        var npRun = await proj.CalculateAbcClassificationBatchAsync(facId, npClientId);
        Assert.Equal("NPR", npRun.Summary.EffectiveCurrency);
        Assert.False(npRun.Summary.IsMixedCurrency);
        Assert.Equal("Asia/Kathmandu", npRun.Summary.FacilityTimezone);
        Assert.Equal(1, npRun.Summary.CostUnavailableSkuCount);
        Assert.Equal("Partial", npRun.Summary.ValuationStatus);

        var unpricedSku = Assert.Single(npRun.RankedSkus, s => s.ItemId == unpricedNpItemId);
        Assert.Equal(50m, unpricedSku.TotalUnitsDemanded); // physical units preserved
        Assert.Equal(0m, unpricedSku.UnitCost); // NEVER fabricated 10m!
        Assert.Null(unpricedSku.AuthoritativeUnitCost);
        Assert.True(unpricedSku.IsCostUnavailable);
        Assert.Equal("CostUnavailable", unpricedSku.ValuationStatus);

        // 2. Facility-wide mixed-currency run (NPR + USD): totals must be partitioned, never summed
        var mixedRun = await proj.CalculateAbcClassificationBatchAsync(facId, clientId: null);
        Assert.True(mixedRun.Summary.IsMixedCurrency);
        Assert.Null(mixedRun.Summary.EffectiveCurrency);
        Assert.Null(mixedRun.Summary.AuthoritativeTotalPortfolioValue);
        Assert.Equal("MixedCurrencyPartitioned", mixedRun.Summary.ValuationStatus);
        Assert.Contains(mixedRun.Summary.CurrencyPartitions, p => p.Currency == "NPR");
        Assert.Contains(mixedRun.Summary.CurrencyPartitions, p => p.Currency == "USD");
    }

    [Fact]
    public async Task InventoryAgingSnapshotRefresh_UsesAuthoritativeCurrencyAndTimezone_WithoutFabricatingCosts()
    {
        var dbName = $"P751B_Aging_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var npClientId = Guid.NewGuid();
        var usClientId = Guid.NewGuid();
        var locId = Guid.NewGuid();
        var npItemId = Guid.NewGuid();
        var unpricedItemId = Guid.NewGuid();
        var usItemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "NP-01", Name = "Kathmandu 3PL", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Locations.Add(new Location { Id = locId, FacilityId = facId, LocationCode = "A-01-01", Barcode = "A-01-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active });
        db.Clients.AddRange(
            new Client { Id = npClientId, AccountCode = "NP-1", CompanyName = "Nepal Co", Currency = "NPR", Status = ClientStatus.Active },
            new Client { Id = usClientId, AccountCode = "US-1", CompanyName = "US Co", Currency = "USD", Status = ClientStatus.Active });
        db.Items.AddRange(
            new Item { Id = npItemId, ClientId = npClientId, Sku = "NP-SKU-1", Description = "NPR SKU", UnitPrice = 250m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = unpricedItemId, ClientId = npClientId, Sku = "NP-SKU-0", Description = "Unpriced SKU", UnitPrice = 0m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = usItemId, ClientId = usClientId, Sku = "US-SKU-1", Description = "USD SKU", UnitPrice = 15m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        db.StockOnHand.AddRange(
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = npClientId, ItemId = npItemId, LocationId = locId, QtyAvailable = 10m, ReceivedAtUtc = DateTime.UtcNow.AddDays(-20) },
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = npClientId, ItemId = unpricedItemId, LocationId = locId, QtyAvailable = 5m, ReceivedAtUtc = DateTime.UtcNow.AddDays(-20) },
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = usClientId, ItemId = usItemId, LocationId = locId, QtyAvailable = 8m, ReceivedAtUtc = DateTime.UtcNow.AddDays(-20) });
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var asOf = DateTime.UtcNow.Date;

        var first = await proj.RefreshDailyInventoryAgingSnapshotsAsync(facId, null, asOf);
        var second = await proj.RefreshDailyInventoryAgingSnapshotsAsync(facId, null, asOf);

        Assert.Equal("Asia/Kathmandu", first.FacilityTimezone);
        Assert.Equal(3, first.SnapshotsCreated);
        Assert.Equal(3, second.SnapshotsCreated); // idempotent replacement
        Assert.Equal(1, first.UnpricedSkuCount);
        Assert.Contains("NPR", first.CurrenciesDetected);
        Assert.Contains("USD", first.CurrenciesDetected);

        var query = new AnalyticsQueryService(db, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, NullLogger<AnalyticsQueryService>.Instance);
        var mixedSummary = await query.GetInventoryHealthSummaryAsync(facId, asOf, clientId: null);
        Assert.True(mixedSummary.IsMixedCurrency);
        Assert.Null(mixedSummary.AuthoritativeTotalInventoryValue);
        Assert.Equal("MixedCurrencyPartitioned", mixedSummary.ValuationStatus);
        Assert.Equal(2, mixedSummary.CurrencyPartitions.Count);

        var npSummary = await query.GetInventoryHealthSummaryAsync(facId, asOf, clientId: npClientId);
        Assert.False(npSummary.IsMixedCurrency);
        Assert.Equal("NPR", npSummary.EffectiveCurrency);
        Assert.Equal(2500m, npSummary.AuthoritativeTotalInventoryValue);
        Assert.Equal(1, npSummary.CostUnavailableSkuCount);
        Assert.Equal("Partial", npSummary.ValuationStatus);
    }

    [Fact]
    public async Task SkuVelocityMultiWindow_ReportsExplicitDeterministicSeasonalMethodology()
    {
        var dbName = $"P751B_Vel_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.InventoryMovementEventLogs.Add(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, clientId, itemId, "SKU-SHORT", InventoryMovementEventType.OutboundPick, 30m, DateTime.UtcNow.AddDays(-5), unitCost: 10m, isCanonicalDemand: true));
        await db.SaveChangesAsync();

        var query = new AnalyticsQueryService(db, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, NullLogger<AnalyticsQueryService>.Instance);
        var mw = await query.GetSkuVelocityMultiWindowComparisonAsync(facId, itemId, DateTime.UtcNow, clientId);

        Assert.NotNull(mw);
        Assert.False(mw!.HasSufficientSeasonalHistory);
        Assert.False(mw.SeasonalPatternDetected);
        Assert.Contains("Insufficient Historical Evidence", mw.SeasonalClassificationMethodology);
        Assert.DoesNotContain("ML", mw.SeasonalClassificationMethodology, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AbcClassification_MixedCurrencyMonetary_RanksIndependentlyPerCurrencyPartition()
    {
        var dbName = $"P751B_F01_Part_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var npClientId = Guid.NewGuid();
        var usClientId = Guid.NewGuid();
        var npHighId = Guid.NewGuid();
        var npLowId = Guid.NewGuid();
        var npUnpricedId = Guid.NewGuid();
        var usHighId = Guid.NewGuid();
        var usLowId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "MIX-01", Name = "Multi-Currency Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = npClientId, AccountCode = "NP-C", CompanyName = "Nepal Co", Currency = "NPR", Status = ClientStatus.Active },
            new Client { Id = usClientId, AccountCode = "US-C", CompanyName = "US Co", Currency = "USD", Status = ClientStatus.Active });
        db.Items.AddRange(
            new Item { Id = npHighId, ClientId = npClientId, Sku = "NP-HIGH", Description = "High NPR", UnitPrice = 10000m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = npLowId, ClientId = npClientId, Sku = "NP-LOW", Description = "Low NPR", UnitPrice = 500m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = npUnpricedId, ClientId = npClientId, Sku = "NP-ZERO", Description = "Unpriced NPR", UnitPrice = 0m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = usHighId, ClientId = usClientId, Sku = "US-HIGH", Description = "High USD", UnitPrice = 200m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active },
            new Item { Id = usLowId, ClientId = usClientId, Sku = "US-LOW", Description = "Low USD", UnitPrice = 10m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });

        var now = DateTime.UtcNow;
        db.InventoryMovementEventLogs.AddRange(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, npHighId, "NP-HIGH", InventoryMovementEventType.OutboundPick, 10m, now.AddDays(-5), unitCost: 10000m, isCanonicalDemand: true, unitCostCurrencyCode: "NPR"),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, npLowId, "NP-LOW", InventoryMovementEventType.OutboundPick, 10m, now.AddDays(-5), unitCost: 500m, isCanonicalDemand: true, unitCostCurrencyCode: "NPR"),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, npUnpricedId, "NP-ZERO", InventoryMovementEventType.OutboundPick, 99m, now.AddDays(-5), unitCost: 0m, isCanonicalDemand: true),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, usClientId, usHighId, "US-HIGH", InventoryMovementEventType.OutboundPick, 10m, now.AddDays(-5), unitCost: 200m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, usClientId, usLowId, "US-LOW", InventoryMovementEventType.OutboundPick, 10m, now.AddDays(-5), unitCost: 10m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var run = await proj.CalculateAbcClassificationBatchAsync(facId, clientId: null);

        Assert.True(run.Summary.IsMixedCurrency);
        Assert.Null(run.Summary.AuthoritativeTotalPortfolioValue);
        Assert.Equal("MixedCurrencyPartitioned", run.Summary.ValuationStatus);
        Assert.Equal(2, run.Summary.CurrencyPartitions.Count);

        // Both NPR-HIGH and US-HIGH must independently be Rank #1 and ClassA within their respective currency partitions!
        var npHigh = Assert.Single(run.RankedSkus, s => s.ItemId == npHighId);
        var npLow = Assert.Single(run.RankedSkus, s => s.ItemId == npLowId);
        var usHigh = Assert.Single(run.RankedSkus, s => s.ItemId == usHighId);
        var usLow = Assert.Single(run.RankedSkus, s => s.ItemId == usLowId);
        var unpriced = Assert.Single(run.RankedSkus, s => s.ItemId == npUnpricedId);

        Assert.Equal(1, npHigh.Rank);
        Assert.Equal("NPR", npHigh.Currency);
        Assert.Equal(AbcClassificationCategory.ClassA, npHigh.AbcClass);
        Assert.Equal(2, npLow.Rank);
        Assert.Equal(100m, npLow.CumulativeContributionPercent);

        // US-HIGH raw monetary value (200*10=2,000) is numerically smaller than NP-LOW (500*10=5,000),
        // yet inside the independent USD partition it MUST be Rank #1, ClassA!
        Assert.Equal(1, usHigh.Rank);
        Assert.Equal("USD", usHigh.Currency);
        Assert.Equal(AbcClassificationCategory.ClassA, usHigh.AbcClass);
        Assert.Equal(2, usLow.Rank);
        Assert.Equal(100m, usLow.CumulativeContributionPercent);

        // Unpriced SKU must be excluded from monetary ranking
        Assert.True(unpriced.IsUnrankedMonetary);
        Assert.Equal(0, unpriced.Rank);
        Assert.Equal("CostUnavailable", unpriced.ValuationStatus);

        // Query with explicit currency filter returns only that currency's partition
        var query = new AnalyticsQueryService(db, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, NullLogger<AnalyticsQueryService>.Instance);
        var usdSummary = await query.GetAbcClassificationSummaryAsync(facId, currency: "USD");
        Assert.NotNull(usdSummary);
        Assert.False(usdSummary!.IsMixedCurrency);
        Assert.Equal("USD", usdSummary.EffectiveCurrency);
        Assert.Equal(2, usdSummary.TotalSkus);

        var usdSkus = await query.GetAbcRankedSkusAsync(facId, currency: "USD");
        Assert.Equal(2, usdSkus.Count);
        Assert.All(usdSkus, s => Assert.Equal("USD", s.Currency));
    }

    [Fact]
    public async Task AbcClassification_MixedCurrencyWeightedComposite_NormalizesWithinCurrencyPartition()
    {
        var dbName = $"P751B_F01_Comp_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var npClientId = Guid.NewGuid();
        var usClientId = Guid.NewGuid();
        var npItemId = Guid.NewGuid();
        var usItemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "COMP-1", Name = "Comp Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = npClientId, AccountCode = "NP-1", CompanyName = "NP", Currency = "NPR", Status = ClientStatus.Active },
            new Client { Id = usClientId, AccountCode = "US-1", CompanyName = "US", Currency = "USD", Status = ClientStatus.Active });
        db.Items.AddRange(
            new Item { Id = npItemId, ClientId = npClientId, Sku = "NP-COMP", Description = "NP", UnitPrice = 10000m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = usItemId, ClientId = usClientId, Sku = "US-COMP", Description = "US", UnitPrice = 100m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        db.InventoryMovementEventLogs.AddRange(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, npItemId, "NP-COMP", InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-5), unitCost: 10000m, isCanonicalDemand: true, unitCostCurrencyCode: "NPR"),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, usClientId, usItemId, "US-COMP", InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-5), unitCost: 100m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var run = await proj.CalculateAbcClassificationBatchAsync(
            facId, clientId: null, criteriaOverride: AbcClassificationCriteria.WeightedComposite);

        var npSku = Assert.Single(run.RankedSkus, s => s.ItemId == npItemId);
        var usSku = Assert.Single(run.RankedSkus, s => s.ItemId == usItemId);
        // Each is the sole SKU in its currency partition, so both normalize ACV to 100 within their own partition
        Assert.Equal(1, npSku.Rank);
        Assert.Equal(1, usSku.Rank);
        Assert.Equal(100m, npSku.CompositeScore);
        Assert.Equal(100m, usSku.CompositeScore);
    }

    [Fact]
    public async Task AbcClassification_PhysicalCriteria_RanksAcrossCurrenciesIncludingUnpricedSkus()
    {
        var dbName = $"P751B_F01_Phys_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var npClientId = Guid.NewGuid();
        var usClientId = Guid.NewGuid();
        var unpricedHighVolId = Guid.NewGuid();
        var usLowVolId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "PHYS-1", Name = "Phys Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = npClientId, AccountCode = "NP-1", CompanyName = "NP", Currency = "NPR", Status = ClientStatus.Active },
            new Client { Id = usClientId, AccountCode = "US-1", CompanyName = "US", Currency = "USD", Status = ClientStatus.Active });
        db.Items.AddRange(
            new Item { Id = unpricedHighVolId, ClientId = npClientId, Sku = "VOL-TOP", Description = "High Vol", UnitPrice = 0m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active },
            new Item { Id = usLowVolId, ClientId = usClientId, Sku = "VOL-LOW", Description = "Low Vol", UnitPrice = 50m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        db.InventoryMovementEventLogs.AddRange(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, unpricedHighVolId, "VOL-TOP", InventoryMovementEventType.OutboundPick, 500m, DateTime.UtcNow.AddDays(-5), unitCost: 0m, isCanonicalDemand: true),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, usClientId, usLowVolId, "VOL-LOW", InventoryMovementEventType.OutboundPick, 50m, DateTime.UtcNow.AddDays(-5), unitCost: 50m, isCanonicalDemand: true));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var run = await proj.CalculateAbcClassificationBatchAsync(
            facId, clientId: null, criteriaOverride: AbcClassificationCriteria.UnitVelocity);

        var top = Assert.Single(run.RankedSkus, s => s.ItemId == unpricedHighVolId);
        Assert.Equal(1, top.Rank);
        Assert.False(top.IsUnrankedMonetary);
        Assert.Equal(500m, top.TotalUnitsDemanded);
    }

    [Fact]
    public async Task AbcClassification_HistoricalLegacyRecords_DoNotRelabelWithCurrentCatalogCurrency()
    {
        var dbName = $"P751B_F01_Hist_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "HIST-1", Name = "Hist Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "C-HIST", CompanyName = "Hist Client", Currency = "EUR", Status = ClientStatus.Active });
        // Catalog item currency was later changed to EUR, but historical ABC record has null CurrencyCode (pre-migration)
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "LEGACY-SKU", Description = "Legacy", UnitPrice = 99m, UnitPriceCurrencyCode = "EUR", Status = ItemStatus.Active });

        db.SkuVelocityClassificationRecords.Add(new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ClientId = clientId,
            ItemId = itemId,
            Sku = "LEGACY-SKU",
            AbcClass = AbcClassificationCategory.ClassA,
            CriteriaUsed = AbcClassificationCriteria.AnnualConsumptionValue,
            RecordType = SkuClassificationRecordType.AbcParetoStratification,
            VelocityCategory = InventoryMovementVelocityCategory.FastMoving,
            ObservationWindow = VelocityObservationWindow.Days90,
            CalculationPeriodStartUtc = DateTime.UtcNow.AddDays(-150),
            CalculationPeriodEndUtc = DateTime.UtcNow.AddDays(-60),
            TotalUnitsDemanded = 900m,
            TotalPickTasksCount = 90,
            TotalDemandValue = 90000m,
            PeriodDemandValue = 90000m,
            AnnualizedConsumptionValue = 90000m,
            RankInPortfolio = 1,
            CumulativePercentage = 100m,
            CalculatedAtUtc = DateTime.UtcNow.AddDays(-60),
            Version = 1,
            CurrencyCode = null,
            ValuationStatus = null
        });
        await db.SaveChangesAsync();

        var query = new AnalyticsQueryService(db, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, NullLogger<AnalyticsQueryService>.Instance);
        var summary = await query.GetAbcClassificationSummaryAsync(facId, clientId);
        Assert.NotNull(summary);
        Assert.Equal("HistoricalProvenanceUnavailable", summary!.ValuationStatus);
        Assert.Null(summary.EffectiveCurrency);
        Assert.Null(summary.AuthoritativeTotalPortfolioValue);
    }

    [Fact]
    public async Task AbcClassification_MigrationAnalysis_FlagsIncompatibleCriteria()
    {
        var dbName = $"P751B_F01_Mig_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "MIG-1", Name = "Mig Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "C-MIG", CompanyName = "Mig Client", Currency = "USD", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "MIG-SKU", Description = "Mig", UnitPrice = 20m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        db.InventoryMovementEventLogs.Add(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, clientId, itemId, "MIG-SKU", InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-3), unitCost: 20m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var v1 = await proj.CalculateAbcClassificationBatchAsync(facId, clientId, criteriaOverride: AbcClassificationCriteria.AnnualConsumptionValue);
        var v2 = await proj.CalculateAbcClassificationBatchAsync(facId, clientId, criteriaOverride: AbcClassificationCriteria.UnitVelocity);

        var query = new AnalyticsQueryService(db, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, NullLogger<AnalyticsQueryService>.Instance);
        var mig = await query.GetAbcMigrationAnalysisAsync(facId, clientId, v1.Summary.Version, v2.Summary.Version);
        Assert.False(mig.IsCompatible);
        Assert.NotNull(mig.IncompatibilityReason);
        Assert.Contains("criteria", mig.IncompatibilityReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ThirdCountryAndCurrency_GermanyEurEuropeBerlin_WorksWithoutHardcodedCountryBranches()
    {
        var dbName = $"P751B_F04_DE_{Guid.NewGuid():N}";
        var deFacId = Guid.NewGuid();
        var deClientId = Guid.NewGuid();
        var deLocId = Guid.NewGuid();
        var deItemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = deFacId, FacilityCode = "DE-BER", Name = "Berlin Hub", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true });
        db.Locations.Add(new Location { Id = deLocId, FacilityId = deFacId, LocationCode = "BER-01", Barcode = "BER-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active });
        db.Clients.Add(new Client { Id = deClientId, AccountCode = "DE-C1", CompanyName = "Berlin Retail GmbH", Currency = "EUR", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = deItemId, ClientId = deClientId, Sku = "DE-EUR-01", Description = "Euro SKU", UnitPrice = 45m, UnitPriceCurrencyCode = "EUR", Status = ItemStatus.Active });
        db.StockOnHand.Add(new StockOnHand { Id = Guid.NewGuid(), FacilityId = deFacId, ClientId = deClientId, ItemId = deItemId, LocationId = deLocId, QtyAvailable = 10m, ReceivedAtUtc = DateTime.UtcNow.AddDays(-10) });
        db.InventoryMovementEventLogs.Add(InventoryMovementEventLog.Create(Guid.NewGuid(), deFacId, deClientId, deItemId, "DE-EUR-01", InventoryMovementEventType.OutboundPick, 5m, DateTime.UtcNow.AddDays(-2), unitCost: 45m, isCanonicalDemand: true, unitCostCurrencyCode: "EUR"));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var refresh = await proj.RefreshDailyInventoryAgingSnapshotsAsync(deFacId, deClientId, asOfDateUtc: null);
        Assert.Equal("Europe/Berlin", refresh.FacilityTimezone);
        Assert.Contains("EUR", refresh.CurrenciesDetected);

        var abc = await proj.CalculateAbcClassificationBatchAsync(deFacId, deClientId);
        Assert.Equal("Europe/Berlin", abc.Summary.FacilityTimezone);
        Assert.Equal("EUR", abc.Summary.EffectiveCurrency);
    }

    [Fact]
    public async Task InventoryAgingSnapshotRefresh_RejectsHistoricalAndFutureDates_AndResolvesPolicyPerClient()
    {
        var dbName = $"P751B_F05_Aging_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientA = Guid.NewGuid();
        var clientB = Guid.NewGuid();
        var locId = Guid.NewGuid();
        var itemA = Guid.NewGuid();
        var itemB = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "AG-01", Name = "Aging Hub", CountryCode = "US", Timezone = "UTC", DefaultCurrencyCode = "USD", IsActive = true });
        db.Locations.Add(new Location { Id = locId, FacilityId = facId, LocationCode = "A1", Barcode = "A1", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active });
        db.Clients.AddRange(
            new Client { Id = clientA, AccountCode = "CA", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active },
            new Client { Id = clientB, AccountCode = "CB", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active });
        db.Items.AddRange(
            new Item { Id = itemA, ClientId = clientA, Sku = "SKU-A", Description = "A", UnitPrice = 10m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active },
            new Item { Id = itemB, ClientId = clientB, Sku = "SKU-B", Description = "B", UnitPrice = 10m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });

        // Distinct client aging policies: Client A marks 60+ days as DeadStock; Client B marks 365+ days as DeadStock
        db.InventoryAgingPolicies.AddRange(
            InventoryAgingPolicy.Create("Strict Policy A", facId, clientA, slowMovingDays: 30, dormantDays: 45, deadStockDays: 60, nearExpiryDays: 30, criticalExpiryDays: 10, currency: "USD"),
            InventoryAgingPolicy.Create("Lenient Policy B", facId, clientB, slowMovingDays: 120, dormantDays: 180, deadStockDays: 365, nearExpiryDays: 30, criticalExpiryDays: 10, currency: "USD"));

        // Both have stock received 75 days ago
        var received75DaysAgo = DateTime.UtcNow.AddDays(-75);
        db.StockOnHand.AddRange(
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientA, ItemId = itemA, LocationId = locId, QtyAvailable = 10m, ReceivedAtUtc = received75DaysAgo },
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientB, ItemId = itemB, LocationId = locId, QtyAvailable = 10m, ReceivedAtUtc = received75DaysAgo });

        // Existing historical snapshot from 3 days ago
        var historicalDate = DateTime.UtcNow.Date.AddDays(-3);
        db.DailyInventoryAgingSnapshots.Add(new DailyInventoryAgingSnapshot
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ClientId = clientA,
            ItemId = itemA,
            Sku = "SKU-A",
            LocationId = locId,
            LocationCode = "A1",
            QuantityOnHand = 10m,
            HoldingStatus = InventoryHoldingStatus.Available,
            QtyAvailable = 10m,
            ReceiptAgeDays = 72,
            LastMovementAgeDays = 72,
            AgingBucket = InventoryAgingBucket.Aging_61_90,
            UnitCost = 10m,
            TotalInventoryValue = 100m,
            Currency = "USD",
            SnapshotDateUtc = historicalDate
        });
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);

        // Historical date refresh must be rejected and preserve existing historical snapshot
        await Assert.ThrowsAsync<ValidationException>(() =>
            proj.RefreshDailyInventoryAgingSnapshotsAsync(facId, null, historicalDate));
        Assert.Equal(1, db.DailyInventoryAgingSnapshots.Count(s => s.SnapshotDateUtc == historicalDate));

        // Future date refresh must be rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            proj.RefreshDailyInventoryAgingSnapshotsAsync(facId, null, DateTime.UtcNow.Date.AddDays(2)));

        // Current date facility-wide refresh must resolve policies independently per client
        var today = DateTime.UtcNow.Date;
        var res = await proj.RefreshDailyInventoryAgingSnapshotsAsync(facId, null, today);
        Assert.Equal(2, res.SnapshotsCreated);

        var snapA = Assert.Single(db.DailyInventoryAgingSnapshots, s => s.SnapshotDateUtc == today && s.ClientId == clientA);
        var snapB = Assert.Single(db.DailyInventoryAgingSnapshots, s => s.SnapshotDateUtc == today && s.ClientId == clientB);
        Assert.True(snapA.IsDeadStock);
        Assert.False(snapB.IsDeadStock);
    }

    [Fact]
    public async Task CalculateFacilitySkuVelocityBatch_PopulatesVelocityClassifications()
    {
        var dbName = $"P751B_F07_VelBatch_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "VB-1", Name = "Vel Hub", CountryCode = "US", Timezone = "UTC", DefaultCurrencyCode = "USD", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "C-VB", CompanyName = "VB Client", Currency = "USD", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "VB-SKU", Description = "VB", UnitPrice = 15m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        db.InventoryMovementEventLogs.Add(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, clientId, itemId, "VB-SKU", InventoryMovementEventType.OutboundPick, 90m, DateTime.UtcNow.AddDays(-5), unitCost: 15m, isCanonicalDemand: true));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var res = await proj.CalculateFacilitySkuVelocityBatchAsync(facId, clientId, VelocityObservationWindow.Days90);
        Assert.Equal(1, res.SkusCalculated);
        Assert.Equal(VelocityObservationWindow.Days90, res.Window);
    }

    [Fact]
    public async Task AbcClassification_CatalogUnitPriceBasis_StrictlyUsesCatalogPrice_NotHistoricalMovementTotalCost()
    {
        var dbName = $"P751B_F01R01_Cat_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "CAT-1", Name = "Catalog Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "C-CAT", CompanyName = "Cat Client", Currency = "USD", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "CAT-SKU", Description = "Cat Item", UnitPrice = 50m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        // Historical movement log has a totally different cost (999m -> TotalCostValue = 9990m)
        db.InventoryMovementEventLogs.Add(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, clientId, itemId, "CAT-SKU", InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-5), unitCost: 999m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"));

        var catalogPolicy = AbcClassificationPolicy.Create(
            "Catalog Basis Policy", facId, clientId,
            criteria: AbcClassificationCriteria.AnnualConsumptionValue,
            classAThresholdPercent: 80m, classBThresholdPercent: 95m,
            observationWindowDays: 90, observationWindow: VelocityObservationWindow.Days90,
            costBasis: InventoryValuationBasis.CatalogUnitPrice);
        db.AbcClassificationPolicies.Add(catalogPolicy);
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var run = await proj.CalculateAbcClassificationBatchAsync(facId, clientId, policyId: catalogPolicy.Id);

        var sku = Assert.Single(run.RankedSkus);
        Assert.Equal(50m, sku.AuthoritativeUnitCost);
        Assert.Equal(500m, sku.PeriodDemandValue); // 10 * 50m catalog price, NOT 9990m movement cost
        Assert.Equal("USD", sku.Currency);
        Assert.Equal("Complete", sku.ValuationStatus);
    }

    [Fact]
    public async Task AbcClassification_MovementCostWithoutCurrencyProvenance_NeverRelabelsWithCurrentCatalogCurrency_AndPreservesPhysicalClassification()
    {
        var dbName = $"P751B_F01R01_MovCur_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "MC-1", Name = "MC Hub", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "C-MC", CompanyName = "MC Client", Currency = "EUR", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "LEGACY-MOV", Description = "Legacy Movement", UnitPrice = 40m, UnitPriceCurrencyCode = "EUR", Status = ItemStatus.Active });
        // Legacy movement log has positive unitCost=250m but NULL UnitCostCurrencyCode
        db.InventoryMovementEventLogs.Add(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, clientId, itemId, "LEGACY-MOV", InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-5), unitCost: 250m, isCanonicalDemand: true, unitCostCurrencyCode: null));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);

        // Monetary basis must NOT relabel 250m as EUR; it must mark MovementCurrencyUnavailable and exclude from monetary ranking
        var monetaryRun = await proj.CalculateAbcClassificationBatchAsync(facId, clientId, criteriaOverride: AbcClassificationCriteria.AnnualConsumptionValue);
        var monSku = Assert.Single(monetaryRun.RankedSkus);
        Assert.Equal("MovementCurrencyUnavailable", monSku.ValuationStatus);
        Assert.True(monSku.IsUnrankedMonetary);
        Assert.Equal(0, monSku.Rank);
        Assert.Null(monSku.Currency);
        Assert.Null(monSku.AuthoritativeUnitCost);
        Assert.Null(monSku.AuthoritativeAnnualizedValue);

        // Physical criteria (UnitVelocity) must still rank normally by physical volume
        var physRun = await proj.CalculateAbcClassificationBatchAsync(facId, clientId, criteriaOverride: AbcClassificationCriteria.UnitVelocity);
        var physSku = Assert.Single(physRun.RankedSkus);
        Assert.Equal(1, physSku.Rank);
        Assert.False(physSku.IsUnrankedMonetary);
        Assert.Equal(10m, physSku.TotalUnitsDemanded);
    }

    [Fact]
    public async Task AbcClassification_PersistedRead_ReturnsCalculationTimeAuthoritativeUnitCost_AfterCatalogPriceChanges()
    {
        var dbName = $"P751B_F01R01_Read_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "RD-1", Name = "RD Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "C-RD", CompanyName = "RD Client", Currency = "USD", Status = ClientStatus.Active });
        var item = new Item { Id = itemId, ClientId = clientId, Sku = "PERSIST-SKU", Description = "Persist", UnitPrice = 100m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active };
        db.Items.Add(item);
        db.InventoryMovementEventLogs.Add(
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, clientId, itemId, "PERSIST-SKU", InventoryMovementEventType.OutboundPick, 5m, DateTime.UtcNow.AddDays(-2), unitCost: 100m, isCanonicalDemand: true, unitCostCurrencyCode: "USD"));
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        await proj.CalculateAbcClassificationBatchAsync(facId, clientId);

        // Mutate catalog price and currency AFTER classification was persisted
        item.UnitPrice = 999m;
        item.UnitPriceCurrencyCode = "EUR";
        await db.SaveChangesAsync();

        var query = new AnalyticsQueryService(db, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, NullLogger<AnalyticsQueryService>.Instance);
        var ranked = await query.GetAbcRankedSkusAsync(facId, clientId);
        var persisted = Assert.Single(ranked);
        Assert.Equal(100m, persisted.AuthoritativeUnitCost);
        Assert.Equal(100m, persisted.UnitCost);
        Assert.Equal("USD", persisted.Currency);
    }

    [Fact]
    public async Task InventoryAgingSnapshotRefresh_CanonicalUtcIdentity_RejectsAlternateLocalDateAcrossNepalDstAndBerlinBoundaries()
    {
        var dbName = $"P751B_F04R01_Utc_{Guid.NewGuid():N}";
        var npFacId = Guid.NewGuid();
        var usFacId = Guid.NewGuid();
        var deFacId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var npLocId = Guid.NewGuid();
        var usLocId = Guid.NewGuid();
        var deLocId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.AddRange(
            new Facility { Id = npFacId, FacilityCode = "KTM-TZ", Name = "Kathmandu", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true },
            new Facility { Id = usFacId, FacilityCode = "NYC-TZ", Name = "New York", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true },
            new Facility { Id = deFacId, FacilityCode = "BER-TZ", Name = "Berlin", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true });
        db.Locations.AddRange(
            new Location { Id = npLocId, FacilityId = npFacId, LocationCode = "K1", Barcode = "K1", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active },
            new Location { Id = usLocId, FacilityId = usFacId, LocationCode = "N1", Barcode = "N1", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active },
            new Location { Id = deLocId, FacilityId = deFacId, LocationCode = "B1", Barcode = "B1", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "TZ-C", CompanyName = "TZ Client", Currency = "USD", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "TZ-SKU", Description = "TZ", UnitPrice = 10m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        db.StockOnHand.AddRange(
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = npFacId, ClientId = clientId, ItemId = itemId, LocationId = npLocId, QtyAvailable = 5m, ReceivedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = usFacId, ClientId = clientId, ItemId = itemId, LocationId = usLocId, QtyAvailable = 5m, ReceivedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new StockOnHand { Id = Guid.NewGuid(), FacilityId = deFacId, ClientId = clientId, ItemId = itemId, LocationId = deLocId, QtyAvailable = 5m, ReceivedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) });

        // Pre-existing historical UTC snapshot on 2026-03-08 for US facility
        var historicalUsUtcDate = new DateTime(2026, 3, 8, 0, 0, 0, DateTimeKind.Utc);
        db.DailyInventoryAgingSnapshots.Add(new DailyInventoryAgingSnapshot
        {
            Id = Guid.NewGuid(), FacilityId = usFacId, ClientId = clientId, ItemId = itemId, Sku = "TZ-SKU",
            LocationId = usLocId, LocationCode = "N1", QuantityOnHand = 99m, HoldingStatus = InventoryHoldingStatus.Available,
            QtyAvailable = 99m, ReceiptAgeDays = 66, LastMovementAgeDays = 66, AgingBucket = InventoryAgingBucket.Aging_61_90,
            UnitCost = 10m, TotalInventoryValue = 990m, Currency = "USD", SnapshotDateUtc = historicalUsUtcDate
        });
        await db.SaveChangesAsync();

        // 1) Nepal UTC+05:45: 2026-12-11T19:30:00Z -> UTC is 2026-12-11, Kathmandu local is 2026-12-12
        var npClock = new DateTime(2026, 12, 11, 19, 30, 0, DateTimeKind.Utc);
        var npProj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance, () => npClock);
        await Assert.ThrowsAsync<ValidationException>(() =>
            npProj.RefreshDailyInventoryAgingSnapshotsAsync(npFacId, null, new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc)));
        var npOk = await npProj.RefreshDailyInventoryAgingSnapshotsAsync(npFacId, null, new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), npOk.SnapshotDateUtc);
        Assert.Equal("2026-12-12", npOk.FacilityLocalDate);
        Assert.Equal("Asia/Kathmandu", npOk.FacilityTimezone);

        // 2) US DST (EDT UTC-4): 2026-03-09T02:30:00Z -> UTC is 2026-03-09, New York local is 2026-03-08
        // Submitting 2026-03-08 MUST be rejected so yesterday's historical UTC snapshot (Qty=99) is NEVER overwritten!
        var usDstClock = new DateTime(2026, 3, 9, 2, 30, 0, DateTimeKind.Utc);
        var usProj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance, () => usDstClock);
        await Assert.ThrowsAsync<ValidationException>(() =>
            usProj.RefreshDailyInventoryAgingSnapshotsAsync(usFacId, null, historicalUsUtcDate));
        var preservedHist = Assert.Single(db.DailyInventoryAgingSnapshots, s => s.FacilityId == usFacId && s.SnapshotDateUtc == historicalUsUtcDate);
        Assert.Equal(99m, preservedHist.QuantityOnHand);
        var usOk = await usProj.RefreshDailyInventoryAgingSnapshotsAsync(usFacId, null, new DateTime(2026, 3, 9, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 3, 9, 0, 0, 0, DateTimeKind.Utc), usOk.SnapshotDateUtc);
        Assert.Equal("2026-03-08", usOk.FacilityLocalDate);

        // 3) Europe/Berlin CEST (UTC+2): 2026-07-15T22:30:00Z -> UTC is 2026-07-15, Berlin local is 2026-07-16
        var deClock = new DateTime(2026, 7, 15, 22, 30, 0, DateTimeKind.Utc);
        var deProj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance, () => deClock);
        await Assert.ThrowsAsync<ValidationException>(() =>
            deProj.RefreshDailyInventoryAgingSnapshotsAsync(deFacId, null, new DateTime(2026, 7, 16, 0, 0, 0, DateTimeKind.Utc)));
        var deOk = await deProj.RefreshDailyInventoryAgingSnapshotsAsync(deFacId, null, new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc), deOk.SnapshotDateUtc);
        Assert.Equal("2026-07-16", deOk.FacilityLocalDate);
    }

    [Fact]
    public async Task MovementIngestion_ExplicitEventTimeCurrencyNpr_PreservedDuringDelayedProcessing_AfterCatalogChangesToUsd()
    {
        var dbName = $"P751B_T01_Delayed_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        var fac = new Facility { Id = facId, FacilityCode = "T01-KTM", Name = "KTM", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
        var cli = new Client { Id = clientId, AccountCode = "T01-C", CompanyName = "Nepal Co", Currency = "NPR", Status = ClientStatus.Active };
        var item = new Item { Id = itemId, ClientId = clientId, Sku = "T01-SKU", Description = "Tea", UnitPrice = 500m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active };
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.Items.Add(item);
        await db.SaveChangesAsync();

        // Master-data currency changes to USD BEFORE delayed processing of the NPR event runs
        fac.DefaultCurrencyCode = "USD";
        cli.Currency = "USD";
        item.UnitPriceCurrencyCode = "USD";
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var eventId = Guid.NewGuid();
        await proj.ProcessInventoryMovementEventAsync(
            eventId, sequenceNumber: 1, facId, clientId, itemId, "T01-SKU",
            InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-2),
            unitCost: 500m, referenceNumber: "OP-NPR-1", isCanonicalDemand: true, unitCostCurrencyCode: "NPR");

        var persisted = Assert.Single(db.InventoryMovementEventLogs, l => l.EventId == eventId);
        Assert.Equal("NPR", persisted.UnitCostCurrencyCode);

        var abc = await proj.CalculateAbcClassificationBatchAsync(facId, clientId);
        var ranked = Assert.Single(abc.RankedSkus);
        Assert.Equal("NPR", ranked.Currency);
        Assert.Equal("Complete", ranked.ValuationStatus);
    }

    [Fact]
    public async Task MovementIngestion_MissingCurrency_RemainsNullAndNeverDerivesFromMutableMasterData()
    {
        var dbName = $"P751B_T01_Null_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "T01-US", Name = "US", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "T01-US-C", CompanyName = "US Co", Currency = "USD", Status = ClientStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "T01-NULL", Description = "NoCurr", UnitPrice = 50m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var eventId = Guid.NewGuid();
        await proj.ProcessInventoryMovementEventAsync(
            eventId, sequenceNumber: 1, facId, clientId, itemId, "T01-NULL",
            InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-2),
            unitCost: 250m, referenceNumber: "EXT-HTTP:NO-CURR", isCanonicalDemand: true, unitCostCurrencyCode: null);

        var persisted = Assert.Single(db.InventoryMovementEventLogs, l => l.EventId == eventId);
        Assert.Null(persisted.UnitCostCurrencyCode);

        var abc = await proj.CalculateAbcClassificationBatchAsync(facId, clientId, criteriaOverride: AbcClassificationCriteria.AnnualConsumptionValue);
        var ranked = Assert.Single(abc.RankedSkus);
        Assert.Equal("MovementCurrencyUnavailable", ranked.ValuationStatus);
        Assert.True(ranked.IsUnrankedMonetary);
        Assert.Equal(0, ranked.Rank);
        Assert.Null(ranked.Currency);
    }

    [Fact]
    public async Task MovementIngestion_JournalReplay_DeterministicallyPreservesEventTimeCurrencyAndNullProvenance_AfterMasterDataChanges()
    {
        var dbName = $"P751B_T01_Replay_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        var fac = new Facility { Id = facId, FacilityCode = "T01-RP", Name = "RP", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
        var cli = new Client { Id = clientId, AccountCode = "T01-RP-C", CompanyName = "RP Co", Currency = "NPR", Status = ClientStatus.Active };
        var item = new Item { Id = itemId, ClientId = clientId, Sku = "T01-RP-SKU", Description = "RP", UnitPrice = 100m, UnitPriceCurrencyCode = "NPR", Status = ItemStatus.Active };
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.Items.Add(item);
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance);
        var nprEventId = Guid.NewGuid();
        var nullEventId = Guid.NewGuid();

        await proj.ProcessInventoryMovementEventAsync(
            nprEventId, sequenceNumber: 1, facId, clientId, itemId, "T01-RP-SKU",
            InventoryMovementEventType.OutboundPick, 5m, DateTime.UtcNow.AddDays(-3),
            unitCost: 100m, referenceNumber: "OP-1", isCanonicalDemand: true, unitCostCurrencyCode: "NPR");

        await proj.ProcessInventoryMovementEventAsync(
            nullEventId, sequenceNumber: 2, facId, clientId, itemId, "T01-RP-SKU",
            InventoryMovementEventType.OutboundPick, 4m, DateTime.UtcNow.AddDays(-2),
            unitCost: 120m, referenceNumber: "OP-2", isCanonicalDemand: true, unitCostCurrencyCode: null);

        // Mutate all master-data currencies to EUR and delete projected logs before journal replay
        fac.DefaultCurrencyCode = "EUR";
        cli.Currency = "EUR";
        item.UnitPriceCurrencyCode = "EUR";
        db.InventoryMovementEventLogs.RemoveRange(db.InventoryMovementEventLogs.ToList());
        await db.SaveChangesAsync();

        var replayed = await proj.ReplayProjectionsAsync(AnalyticsProjectionService.SkuVelocityProjection, ProjectionReplayMode.FromBeginning);
        Assert.Equal(2, replayed);

        var restoredNpr = Assert.Single(db.InventoryMovementEventLogs, l => l.EventId == nprEventId);
        var restoredNull = Assert.Single(db.InventoryMovementEventLogs, l => l.EventId == nullEventId);
        Assert.Equal("NPR", restoredNpr.UnitCostCurrencyCode);
        Assert.Null(restoredNull.UnitCostCurrencyCode);
    }

    [Fact]
    public async Task HttpMovementValidation_RejectsInvalidAndInactiveCurrencyCodes_AndPreservesExternalHttpProvenance()
    {
        var dbName = $"P751B_T01_HttpVal_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        using var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] }, dbName);
        db.Currencies.AddRange(
            CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2, isActive: true),
            CurrencyMaster.Create("GBP", "826", "British Pound", "£", 2, isActive: false));
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "T01-HV", Name = "HV", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "T01-HV-C", CompanyName = "HV Co", Currency = "USD", Status = ClientStatus.Active });
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientId, FacilityId = facId, Status = FacilityAccessStatus.Active });
        db.Items.Add(new Item { Id = itemId, ClientId = clientId, Sku = "HV-SKU", Description = "HV", UnitPrice = 25m, UnitPriceCurrencyCode = "USD", Status = ItemStatus.Active });
        await db.SaveChangesAsync();

        var currentUser = new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] };
        var auth = new AnalyticsAuthorization(
            db,
            currentUser,
            new PartnerMasterAuthorization(db, currentUser));

        ProcessInventoryMovementEventRequest MakeReq(decimal cost, string? curr) => new()
        {
            EventId = Guid.NewGuid(),
            FacilityId = facId,
            ClientId = clientId,
            ItemId = itemId,
            Sku = "HV-SKU",
            EventType = InventoryMovementEventType.OutboundPick,
            Quantity = 5m,
            UnitCost = cost,
            UnitCostCurrencyCode = curr,
            ReferenceNumber = "EXT-REF-1",
            IsCanonicalDemand = true
        };

        // 1) Invalid non-ISO currency code rejected
        await Assert.ThrowsAsync<ValidationException>(() => auth.ValidateMovementEventResourcesAsync(MakeReq(25m, "FAKE")));

        // 2) Inactive CurrencyMaster code rejected
        await Assert.ThrowsAsync<ValidationException>(() => auth.ValidateMovementEventResourcesAsync(MakeReq(25m, "GBP")));

        // 3) Currency code without positive UnitCost rejected
        await Assert.ThrowsAsync<ValidationException>(() => auth.ValidateMovementEventResourcesAsync(MakeReq(0m, "USD")));

        // 4) Active configured currency accepted and tagged with EXT-HTTP: external provenance prefix
        var extRef = await auth.ValidateMovementEventResourcesAsync(MakeReq(25m, "usd"));
        Assert.StartsWith("EXT-HTTP:", extRef);

        // 5) Omitted currency accepted (preserves null provenance)
        var nullRef = await auth.ValidateMovementEventResourcesAsync(MakeReq(25m, null));
        Assert.StartsWith("EXT-HTTP:", nullRef);
    }
}
