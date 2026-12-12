using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Analytics;

public sealed class Phase752SpaceSlottingAndAffinityTests
{
    private static ApplicationDbContext CreateInMemoryDb(string name)
        => TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] },
            $"{name}_{Guid.NewGuid():N}");

    [Fact]
    public async Task SlottingEconomics_MultiCountry_NepalNpr_UsUsd_And_GermanyEur_ResolveAuthoritativelyWithoutCountryBranches()
    {
        using var db = CreateInMemoryDb(nameof(SlottingEconomics_MultiCountry_NepalNpr_UsUsd_And_GermanyEur_ResolveAuthoritativelyWithoutCountryBranches));
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

        var facNp = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-KTM", Name = "Kathmandu Hub", CountryCode = "NP", DefaultCurrencyCode = "NPR", Timezone = "Asia/Kathmandu" };
        var facUs = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-ORD", Name = "Chicago Hub", CountryCode = "US", DefaultCurrencyCode = "USD", Timezone = "America/Chicago" };
        var facDe = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-BER", Name = "Berlin Hub", CountryCode = "DE", DefaultCurrencyCode = "EUR", Timezone = "Europe/Berlin" };
        db.Facilities.AddRange(facNp, facUs, facDe);
        await db.SaveChangesAsync();

        var policyNp = SlottingPolicy.Create("NP Policy", facNp.Id, laborHourlyRateUsd: 450m, minLaborSavingsUsd: 100m);
        policyNp.CurrencyCode = "NPR";
        var policyUs = SlottingPolicy.Create("US Policy", facUs.Id, laborHourlyRateUsd: 28m, minLaborSavingsUsd: 5m);
        policyUs.CurrencyCode = "USD";
        var policyDe = SlottingPolicy.Create("DE Policy", facDe.Id, laborHourlyRateUsd: 32m, minLaborSavingsUsd: 6m);
        policyDe.CurrencyCode = "EUR";

        var ctxNp = await SlottingEconomicContextResolver.ResolveAsync(db, policyNp, facNp.Id, null, now, CancellationToken.None);
        var ctxUs = await SlottingEconomicContextResolver.ResolveAsync(db, policyUs, facUs.Id, null, now, CancellationToken.None);
        var ctxDe = await SlottingEconomicContextResolver.ResolveAsync(db, policyDe, facDe.Id, null, now, CancellationToken.None);

        Assert.True(ctxNp.IsEconomicEvaluationAvailable);
        Assert.Equal("NPR", ctxNp.CurrencyCode);
        Assert.Equal(450m, ctxNp.LaborHourlyRate);
        Assert.Equal("Asia/Kathmandu", ctxNp.FacilityTimezone);

        Assert.True(ctxUs.IsEconomicEvaluationAvailable);
        Assert.Equal("USD", ctxUs.CurrencyCode);
        Assert.Equal(28m, ctxUs.LaborHourlyRate);

        Assert.True(ctxDe.IsEconomicEvaluationAvailable);
        Assert.Equal("EUR", ctxDe.CurrencyCode);
        Assert.Equal(32m, ctxDe.LaborHourlyRate);
        Assert.Equal("Europe/Berlin", ctxDe.FacilityTimezone);
    }

    [Fact]
    public async Task SlottingEconomics_MissingCurrency_MissingCostRates_And_MissingFxRate_FailClosedAsUnavailable()
    {
        using var db = CreateInMemoryDb(nameof(SlottingEconomics_MissingCurrency_MissingCostRates_And_MissingFxRate_FailClosedAsUnavailable));
        var now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

        var facNoCurr = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NC", Name = "Unconfigured Hub", CountryCode = "NP", DefaultCurrencyCode = null, Timezone = "Asia/Kathmandu" };
        var facNpr = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NP", Name = "KTM Hub", CountryCode = "NP", DefaultCurrencyCode = "NPR", Timezone = "Asia/Kathmandu" };
        db.Facilities.AddRange(facNoCurr, facNpr);
        await db.SaveChangesAsync();

        var polNoCurr = SlottingPolicy.Create("NoCurr", facNoCurr.Id);
        polNoCurr.CurrencyCode = null;
        var ctxNoCurr = await SlottingEconomicContextResolver.ResolveAsync(db, polNoCurr, facNoCurr.Id, null, now, CancellationToken.None);
        Assert.False(ctxNoCurr.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableMissingCurrency", ctxNoCurr.Status);
        Assert.Null(ctxNoCurr.CurrencyCode);

        var polUnavailRates = SlottingPolicy.Create("UnavailRates", facNpr.Id);
        polUnavailRates.CurrencyCode = "NPR";
        polUnavailRates.EconomicCostBasis = "Unavailable";
        var ctxUnavailRates = await SlottingEconomicContextResolver.ResolveAsync(db, polUnavailRates, facNpr.Id, null, now, CancellationToken.None);
        Assert.False(ctxUnavailRates.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableMissingCostRates", ctxUnavailRates.Status);

        var polUsdInNpr = SlottingPolicy.Create("UsdPol", facNpr.Id, laborHourlyRateUsd: 25m);
        polUsdInNpr.CurrencyCode = "USD";
        var ctxMissingFx = await SlottingEconomicContextResolver.ResolveAsync(db, polUsdInNpr, facNpr.Id, null, now, CancellationToken.None);
        Assert.False(ctxMissingFx.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableFxRate", ctxMissingFx.Status);

        db.FxRateRecords.Add(new FxRateRecord
        {
            Id = Guid.NewGuid(),
            BaseCurrencyCode = "USD",
            QuoteCurrencyCode = "NPR",
            UnitMultiplier = 1,
            BuyRate = 134.5m,
            SellRate = 135.5m,
            MidRate = 135.0m,
            EffectiveFromUtc = now.AddDays(-1),
            PublishedAtUtc = now.AddDays(-1),
            ApprovalStatus = FxRateApprovalStatus.VerifiedApproved,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var ctxWithFx = await SlottingEconomicContextResolver.ResolveAsync(db, polUsdInNpr, facNpr.Id, null, now, CancellationToken.None);
        Assert.True(ctxWithFx.IsEconomicEvaluationAvailable);
        Assert.Equal("NPR", ctxWithFx.CurrencyCode);
        Assert.Equal(25m * 135.0m, ctxWithFx.LaborHourlyRate);
    }

    [Fact]
    public void Phase751BAbcProvenance_UnrankedMonetaryFastMover_IsNotTreatedAsClassC_AndNormalizesTiers()
    {
        var item = new Item { Id = Guid.NewGuid(), Sku = "SKU-UNRANKED-FAST", ClientId = Guid.NewGuid(), AbcVelocity = AbcVelocity.C };
        var rec = new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(),
            ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.AnnualConsumptionValue,
            ObservationWindow = VelocityObservationWindow.Days90,
            AbcClass = AbcClassificationCategory.ClassC,
            RankInPortfolio = 0,
            ValuationStatus = "CostUnavailable",
            VelocityCategory = InventoryMovementVelocityCategory.FastMoving,
            CalculatedAtUtc = DateTime.UtcNow.AddHours(-2)
        };

        var prov = SlottingEconomicContextResolver.ResolveAbcProvenance(item, [rec], 30, DateTime.UtcNow, isDeadStock: false);
        Assert.True(prov.IsUnrankedMonetary);
        Assert.Equal(AbcClassificationCategory.ClassA, prov.EffectiveAbcClass);
        Assert.Contains("UnrankedMonetary", prov.ProvenanceNote);

        Assert.Equal("A", SlottingEconomicContextResolver.NormalizeAbcTier("ClassA"));
        Assert.Equal("B", SlottingEconomicContextResolver.NormalizeAbcTier("ClassB"));
        Assert.Equal("C", SlottingEconomicContextResolver.NormalizeAbcTier("ClassC"));
        Assert.Equal("High", SlottingEconomicContextResolver.NormalizeVelocityTier("FastMoving"));
        Assert.Equal("Low", SlottingEconomicContextResolver.NormalizeVelocityTier("SlowMoving"));
    }

    [Fact]
    public void GeometricOccupancyEngine_DetailedEvaluation_HandlesFit_Rotation_Collision_And_MissingDimensions()
    {
        var loc = new Location { Id = Guid.NewGuid(), LocationCode = "A-01-01", LengthCm = 100m, WidthCm = 60m, HeightCm = 120m };
        var itemFit = new Item { Id = Guid.NewGuid(), Sku = "SKU-FIT", LengthCm = 50m, WidthCm = 30m, HeightCm = 40m, AllowPlanarRotation = true, StackabilityFactor = 2 };

        var evalFit = GeometricOccupancyEngine.EvaluatePackingDetailed(loc, [], itemFit, 4m);
        Assert.True(evalFit.IsGeometryAvailable);
        Assert.True(evalFit.CanFit);
        Assert.Equal("Normal", evalFit.SelectedOrientation);
        Assert.Equal(2, evalFit.CandidatePlacements.Count);
        Assert.Equal(3000m, evalFit.UnusedAreaCm2);

        var existing = new List<VirtualPlacement>
        {
            new() { ItemId = Guid.NewGuid(), Sku = "EXISTING", Quantity = 1, LengthCm = 90m, WidthCm = 55m, HeightCm = 40m, XCoordCm = 0m, YCoordCm = 0m, Orientation = PlanarOrientation.Normal, VerticalTierCount = 1, IsExistingPhysicalStock = true }
        };
        var evalCollide = GeometricOccupancyEngine.EvaluatePackingDetailed(loc, existing, itemFit, 1m);
        Assert.True(evalCollide.IsGeometryAvailable);
        Assert.False(evalCollide.CanFit);
        Assert.Contains("collision", evalCollide.RejectionReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var itemNoDims = new Item { Id = Guid.NewGuid(), Sku = "SKU-NODIMS", LengthCm = 0m, WidthCm = 0m, HeightCm = 0m };
        var evalMissing = GeometricOccupancyEngine.EvaluatePackingDetailed(loc, [], itemNoDims, 1m);
        Assert.False(evalMissing.IsGeometryAvailable);
        Assert.False(evalMissing.CanFit);
        Assert.Contains("Item LengthCm", evalMissing.UnavailableReason ?? string.Empty);
    }

    [Fact]
    public async Task ProductAffinityMining_EnforcesPolicyAlphaFdr_ClientIsolation_And_InsufficientSampleGate()
    {
        using var db = CreateInMemoryDb(nameof(ProductAffinityMining_EnforcesPolicyAlphaFdr_ClientIsolation_And_InsufficientSampleGate));
        var facId = Guid.NewGuid();
        var clientA = Guid.NewGuid();
        var clientB = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var itemA1 = new Item { Id = Guid.NewGuid(), ClientId = clientA, Sku = "CLI-A-TEA", ShortName = "Tea" };
        var itemA2 = new Item { Id = Guid.NewGuid(), ClientId = clientA, Sku = "CLI-A-SUGAR", ShortName = "Sugar" };
        var itemB1 = new Item { Id = Guid.NewGuid(), ClientId = clientB, Sku = "CLI-B-FOREIGN", ShortName = "Foreign" };
        db.Items.AddRange(itemA1, itemA2, itemB1);

        for (int i = 0; i < 35; i++)
        {
            var ord = new OutboundOrder
            {
                Id = Guid.NewGuid(),
                ClientId = clientA,
                FacilityId = facId,
                OrderNumber = $"ORD-{i:D3}",
                Status = OutboundOrderStatus.Completed,
                OrderDateUtc = now.AddDays(-5)
            };
            db.OutboundOrders.Add(ord);
            if (i < 20)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = itemA1.Id, QuantityOrdered = 2, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = itemA2.Id, QuantityOrdered = 2, Status = OutboundOrderLineStatus.Completed });
                if (i == 0)
                {
                    db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = itemB1.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                }
            }
            else if (i < 28)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = itemA1.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = itemA2.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
        }

        db.ProductAffinityPolicies.Add(new ProductAffinityPolicy
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ClientId = clientA,
            Name = "Strict Alpha Policy",
            MinOrderCount = 30,
            MinCoOccurrenceCount = 3,
            MinSupport = 0.05m,
            MinConfidence = 0.10m,
            MinLift = 1.10m,
            MinClusterLift = 1.15m,
            AlphaFdr = 0.01m,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var staffUser = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = facId };
        var svc = new ProductAffinityMiningService(db, staffUser, NullLogger<ProductAffinityMiningService>.Instance);

        var resA = await svc.MineAffinityAsync(new MineProductAffinityRequestDto { FacilityId = facId, ClientId = clientA, SaveMinedAffinity = true });
        Assert.True(resA.SampleSizeSufficient);
        Assert.Equal(0.01m, resA.AlphaFdrUsed);
        Assert.DoesNotContain(resA.SignificantPairs, p => p.ItemASku == "CLI-B-FOREIGN" || p.ItemBSku == "CLI-B-FOREIGN");

        var resB = await svc.MineAffinityAsync(new MineProductAffinityRequestDto { FacilityId = facId, ClientId = clientB, SaveMinedAffinity = true });
        Assert.False(resB.SampleSizeSufficient);

        var pageB = await svc.GetAffinityPairsPageAsync(facId, clientB);
        Assert.Empty(pageB.Items);
        Assert.True(pageB.IsInsufficientEvidence);
    }

    [Fact]
    public async Task SpaceUtilizationRefresh_EnforcesCanonicalUtcDate_And_ReportsFacilityLocalDate()
    {
        using var db = CreateInMemoryDb(nameof(SpaceUtilizationRefresh_EnforcesCanonicalUtcDate_And_ReportsFacilityLocalDate));
        var fixedNow = new DateTime(2026, 12, 12, 19, 30, 0, DateTimeKind.Utc);
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-KTM", Name = "KTM Hub", CountryCode = "NP", DefaultCurrencyCode = "NPR", Timezone = "Asia/Kathmandu" };
        var loc = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, LocationCode = "A-01-01", LocationType = LocationType.Bin, LengthCm = 100, WidthCm = 100, HeightCm = 100, MaxWeightKg = 500, IsActive = true };
        var locNoDims = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, LocationCode = "B-01-01", LocationType = LocationType.Bin, IsActive = true };
        db.Facilities.Add(fac);
        db.Locations.AddRange(loc, locNoDims);
        await db.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(db, NullLogger<AnalyticsProjectionService>.Instance, () => fixedNow);

        await Assert.ThrowsAsync<ValidationException>(() =>
            proj.RefreshFacilitySpaceUtilizationSnapshotsAsync(fac.Id, new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc)));

        var res = await proj.RefreshFacilitySpaceUtilizationSnapshotsAsync(fac.Id, new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(2, res.LocationsProcessed);
        Assert.Equal(new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc), res.SnapshotDateUtc);
        Assert.Equal("Asia/Kathmandu", res.FacilityTimezone);
        Assert.Equal("2026-12-13", res.FacilityLocalDate);
        Assert.Equal(1, res.MissingDimensionsLocationsCount);
    }

    [Fact]
    public async Task SlottingApproval_RejectsCancelledBatch_And_NeverMutatesStockOnHand()
    {
        using var db = CreateInMemoryDb(nameof(SlottingApproval_RejectsCancelledBatch_And_NeverMutatesStockOnHand));
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var policy = SlottingPolicy.Create("P1", facId, clientId);
        policy.CurrencyCode = "NPR";
        var loc1 = new Location { Id = Guid.NewGuid(), FacilityId = facId, LocationCode = "BULK-1", IsActive = true };
        var item = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "SKU-INV-01" };
        var stock = new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, ItemId = item.Id, LocationId = loc1.Id, QtyAvailable = 50m };
        var batch = SlottingRecommendationBatch.Create(facId, policy.Id, "SLOT-TEST-01", clientId);
        batch.Cancel("Operator cancelled");

        db.SlottingPolicies.Add(policy);
        db.Locations.Add(loc1);
        db.Items.Add(item);
        db.StockOnHand.Add(stock);
        db.SlottingRecommendationBatches.Add(batch);
        await db.SaveChangesAsync();

        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = facId };
        var svc = new SlottingOptimizationService(db, user, NullLogger<SlottingOptimizationService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ApproveRecommendationBatchAsync(batch.Id));

        var stockAfter = await db.StockOnHand.AsNoTracking().FirstAsync(s => s.Id == stock.Id);
        Assert.Equal(loc1.Id, stockAfter.LocationId);
        Assert.Equal(50m, stockAfter.QtyAvailable);
    }
}
