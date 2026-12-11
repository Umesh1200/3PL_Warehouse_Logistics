using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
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
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, pricedNpItemId, "NP-PRICED", InventoryMovementEventType.OutboundPick, 10m, now.AddDays(-5), unitCost: 500m, isCanonicalDemand: true),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, npClientId, unpricedNpItemId, "NP-UNPRICED", InventoryMovementEventType.OutboundPick, 50m, now.AddDays(-5), unitCost: 0m, isCanonicalDemand: true),
            InventoryMovementEventLog.Create(Guid.NewGuid(), facId, usClientId, pricedUsItemId, "US-PRICED", InventoryMovementEventType.OutboundPick, 20m, now.AddDays(-5), unitCost: 25m, isCanonicalDemand: true));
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
}
