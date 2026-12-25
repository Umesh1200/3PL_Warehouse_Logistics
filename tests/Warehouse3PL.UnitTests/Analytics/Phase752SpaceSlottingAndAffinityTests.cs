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
        db.Currencies.AddRange(
            new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs", MinorUnits = 2, IsActive = true },
            new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true },
            new CurrencyMaster { CurrencyCode = "EUR", NumericCode = "978", Name = "Euro", Symbol = "€", MinorUnits = 2, IsActive = true });
        db.Facilities.AddRange(facNp, facUs, facDe);
        await db.SaveChangesAsync();

        var policyNp = SlottingPolicy.Create("NP Policy", facNp.Id, laborHourlyRateUsd: 450m, minLaborSavingsUsd: 100m, currencyCode: "NPR", economicCostBasis: "PolicyExplicit", hasExplicitEconomicRates: true);
        var policyUs = SlottingPolicy.Create("US Policy", facUs.Id, laborHourlyRateUsd: 28m, minLaborSavingsUsd: 5m, currencyCode: "USD", economicCostBasis: "PolicyExplicit", hasExplicitEconomicRates: true);
        var policyDe = SlottingPolicy.Create("DE Policy", facDe.Id, laborHourlyRateUsd: 32m, minLaborSavingsUsd: 6m, currencyCode: "EUR", economicCostBasis: "PolicyExplicit", hasExplicitEconomicRates: true);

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

        db.Currencies.AddRange(
            new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs", MinorUnits = 2, IsActive = true },
            new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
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

        var polUnavailRates = SlottingPolicy.Create("UnavailRates", facNpr.Id, currencyCode: "NPR", economicCostBasis: "Unavailable", hasExplicitEconomicRates: false);
        var ctxUnavailRates = await SlottingEconomicContextResolver.ResolveAsync(db, polUnavailRates, facNpr.Id, null, now, CancellationToken.None);
        Assert.False(ctxUnavailRates.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableMissingCostRates", ctxUnavailRates.Status);

        var polUsdInNpr = SlottingPolicy.Create("UsdPol", facNpr.Id, laborHourlyRateUsd: 25m, currencyCode: "USD", economicCostBasis: "PolicyExplicit", hasExplicitEconomicRates: true);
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
            ClientId = item.ClientId,
            ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.AnnualConsumptionValue,
            ObservationWindow = VelocityObservationWindow.Days90,
            AbcClass = AbcClassificationCategory.ClassC,
            RankInPortfolio = 0,
            ValuationStatus = "CostUnavailable",
            VelocityCategory = InventoryMovementVelocityCategory.FastMoving,
            TotalPickTasksCount = 60,
            CalculatedAtUtc = DateTime.UtcNow.AddHours(-2)
        };

        var prov = SlottingEconomicContextResolver.ResolveAbcProvenance(item, [rec], 30, DateTime.UtcNow, isDeadStock: false);
        Assert.True(prov.IsUnrankedMonetary);
        Assert.Equal(AbcClassificationCategory.ClassA, prov.EffectiveAbcClass);
        Assert.Equal("Unclassified", prov.EffectiveAbcLabel);
        Assert.Equal("OperationalVelocityFallback", prov.ClassificationSource);
        Assert.Contains("NonAuthoritativeMonetary", prov.ProvenanceNote);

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

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-AFF-1", Name = "Affinity Hub", CountryCode = "NP", DefaultCurrencyCode = "NPR", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = clientA, AccountCode = "CLI-A", CompanyName = "Client A", Status = ClientStatus.Active },
            new Client { Id = clientB, AccountCode = "CLI-B", CompanyName = "Client B", Status = ClientStatus.Active });
        db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = clientA, FacilityId = facId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientB, FacilityId = facId, Status = FacilityAccessStatus.Active });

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

    // ═══════════════════════════════════════════════════════════════════════════
    // P752-F01..F06 Consolidated Remediation Regression Tests
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task P752_F01_AuthoritativeEconomicSourceCurrency_RejectsLegacyNullRelabeling_ValidatesCurrencyMaster_AndSupportsEurAndFx()
    {
        using var db = CreateInMemoryDb(nameof(P752_F01_AuthoritativeEconomicSourceCurrency_RejectsLegacyNullRelabeling_ValidatesCurrencyMaster_AndSupportsEurAndFx));
        var now = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);

        db.Currencies.AddRange(
            new Warehouse3PL.Domain.Entities.Reference.CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true },
            new Warehouse3PL.Domain.Entities.Reference.CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs", MinorUnits = 2, IsActive = true },
            new Warehouse3PL.Domain.Entities.Reference.CurrencyMaster { CurrencyCode = "EUR", NumericCode = "978", Name = "Euro", Symbol = "€", MinorUnits = 2, IsActive = true },
            new Warehouse3PL.Domain.Entities.Reference.CurrencyMaster { CurrencyCode = "XXX", NumericCode = "999", Name = "Inactive Test", Symbol = "X", MinorUnits = 2, IsActive = false });

        var facNpr = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NP-F01", Name = "KTM Hub", CountryCode = "NP", DefaultCurrencyCode = "NPR", Timezone = "Asia/Kathmandu", IsActive = true };
        var facEur = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-DE-F01", Name = "Berlin Hub", CountryCode = "DE", DefaultCurrencyCode = "EUR", Timezone = "Europe/Berlin", IsActive = true };
        db.Facilities.AddRange(facNpr, facEur);
        await db.SaveChangesAsync();

        // 1. Legacy policy with NULL CurrencyCode in NPR facility -> MUST NOT relabel USD defaults as NPR
        var legacyNullPolicy = SlottingPolicy.Create("Legacy Null Currency", facNpr.Id, laborHourlyRateUsd: 25m);
        var ctxLegacy = await SlottingEconomicContextResolver.ResolveAsync(db, legacyNullPolicy, facNpr.Id, null, now, CancellationToken.None);
        Assert.False(ctxLegacy.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableUnknownPolicyCurrency", ctxLegacy.Status);
        Assert.Null(ctxLegacy.SourceCurrencyCode);
        Assert.Equal("NPR", ctxLegacy.CurrencyCode);
        Assert.Equal(0m, ctxLegacy.LaborHourlyRate);

        // 2. Inactive currency code "XXX" fails closed against CurrencyMaster
        var invalidCurrPolicy = SlottingPolicy.Create("Invalid Currency Policy", facNpr.Id, laborHourlyRateUsd: 25m);
        invalidCurrPolicy.CurrencyCode = "XXX";
        invalidCurrPolicy.HasExplicitEconomicRates = true;
        var ctxInvalid = await SlottingEconomicContextResolver.ResolveAsync(db, invalidCurrPolicy, facNpr.Id, null, now, CancellationToken.None);
        Assert.False(ctxInvalid.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableInvalidCurrency", ctxInvalid.Status);

        // 3. Explicit NPR policy -> Evaluated with exact NPR rates
        var explicitNprPolicy = SlottingPolicy.Create("Explicit NPR", facNpr.Id, laborHourlyRateUsd: 550m);
        explicitNprPolicy.CurrencyCode = "NPR";
        explicitNprPolicy.EconomicCostBasis = "PolicyExplicit";
        explicitNprPolicy.HasExplicitEconomicRates = true;
        var ctxNpr = await SlottingEconomicContextResolver.ResolveAsync(db, explicitNprPolicy, facNpr.Id, null, now, CancellationToken.None);
        Assert.True(ctxNpr.IsEconomicEvaluationAvailable);
        Assert.Equal("NPR", ctxNpr.SourceCurrencyCode);
        Assert.Equal("NPR", ctxNpr.CurrencyCode);
        Assert.Equal(1.0m, ctxNpr.AppliedFxRate);
        Assert.Equal(550m, ctxNpr.LaborHourlyRate);

        // 4. USD policy in NPR facility without approved FX -> UnavailableFxRate
        var usdPolicy = SlottingPolicy.Create("USD Policy", facNpr.Id, laborHourlyRateUsd: 25m);
        usdPolicy.CurrencyCode = "USD";
        usdPolicy.EconomicCostBasis = "PolicyExplicit";
        usdPolicy.HasExplicitEconomicRates = true;
        var ctxNoFx = await SlottingEconomicContextResolver.ResolveAsync(db, usdPolicy, facNpr.Id, null, now, CancellationToken.None);
        Assert.False(ctxNoFx.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableFxRate", ctxNoFx.Status);

        // 5. USD policy in NPR facility WITH VerifiedApproved FX (134.50) -> exact converted rates & provenance
        db.FxRateRecords.Add(new Warehouse3PL.Domain.Entities.Reference.FxRateRecord
        {
            Id = Guid.NewGuid(),
            BaseCurrencyCode = "USD",
            QuoteCurrencyCode = "NPR",
            MidRate = 134.50m,
            UnitMultiplier = 1,
            ApprovalStatus = FxRateApprovalStatus.VerifiedApproved,
            EffectiveFromUtc = now.AddDays(-2),
            IsActive = true
        });
        await db.SaveChangesAsync();

        var ctxFx = await SlottingEconomicContextResolver.ResolveAsync(db, usdPolicy, facNpr.Id, null, now, CancellationToken.None);
        Assert.True(ctxFx.IsEconomicEvaluationAvailable);
        Assert.Equal("USD", ctxFx.SourceCurrencyCode);
        Assert.Equal("NPR", ctxFx.CurrencyCode);
        Assert.Equal(134.50m, ctxFx.AppliedFxRate);
        Assert.Equal(3362.50m, ctxFx.LaborHourlyRate);

        // 6. Third-country EUR configuration
        var eurPolicy = SlottingPolicy.Create("Berlin EUR Policy", facEur.Id, laborHourlyRateUsd: 28m);
        eurPolicy.CurrencyCode = "EUR";
        eurPolicy.EconomicCostBasis = "PolicyExplicit";
        eurPolicy.HasExplicitEconomicRates = true;
        var ctxEur = await SlottingEconomicContextResolver.ResolveAsync(db, eurPolicy, facEur.Id, null, now, CancellationToken.None);
        Assert.True(ctxEur.IsEconomicEvaluationAvailable);
        Assert.Equal("EUR", ctxEur.SourceCurrencyCode);
        Assert.Equal("EUR", ctxEur.CurrencyCode);
        Assert.Equal(28m, ctxEur.LaborHourlyRate);
    }

    [Fact]
    public async Task P752_F02_UnsupportedEconomicFallbackRemoved_ExplicitZeroPreserved_AndUnavailableExcludedFromPriority()
    {
        using var db = CreateInMemoryDb(nameof(P752_F02_UnsupportedEconomicFallbackRemoved_ExplicitZeroPreserved_AndUnavailableExcludedFromPriority));
        var now = DateTime.UtcNow;
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F02", Name = "F02 Hub", DefaultCurrencyCode = "EUR", IsActive = true };
        db.Currencies.Add(new CurrencyMaster { CurrencyCode = "EUR", NumericCode = "978", Name = "Euro", Symbol = "€", MinorUnits = 2, IsActive = true });
        db.Facilities.Add(fac);
        await db.SaveChangesAsync();

        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = fac.Id };
        var relocSvc = new RelocationRecommendationService(db, user, NullLogger<RelocationRecommendationService>.Instance);

        var locA = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, LocationCode = "A-01", XCoord = 50m, YCoord = 0m, ZCoord = 4m, ShelfLevel = 4 };
        var locB = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, LocationCode = "B-01", XCoord = 5m, YCoord = 0m, ZCoord = 1m, ShelfLevel = 1 };

        // 1. Zero labor rate returns zeroed unavailable tuple (never 25/8.50/0.10/5/15)
        var zeroPolicy = new SlottingPolicy { LaborHourlyRateUsd = 0m, HandlingCostPerUnitUsd = 0m, BaseDisruptionCostUsd = 0m, GoldenZoneOpportunityGainUsd = 0m };
        var zeroEcon = relocSvc.CalculateTransparentEconomics(90m, 100m, 10m, 5m, locA, locB, zeroPolicy, "Standard", true);
        Assert.Equal((0m, 0m, 0m, 0m, 0m, 0m), zeroEcon);

        // 2. Explicit configured zero values (handling=0, disruption=0, oppGain=0) with valid laborRate=20 are preserved (never replaced by 0.10/15/8.50)
        var explicitZeroCostPolicy = new SlottingPolicy
        {
            CurrencyCode = "EUR",
            LaborHourlyRateUsd = 20m,
            HandlingCostPerUnitUsd = 0m,
            HeavyHandlingSurchargePerTierUsd = 0m,
            BaseDisruptionCostUsd = 0m,
            GoldenZoneOpportunityGainUsd = 0m,
            AmortizationMonths = 3m
        };
        var explicitZeroEcon = relocSvc.CalculateTransparentEconomics(0m, 100m, 10m, 35m, locA, locB, explicitZeroCostPolicy, "Standard", true);
        Assert.Equal(0m, explicitZeroEcon.grossSavings);
        Assert.Equal(0m, explicitZeroEcon.handlingCost);
        Assert.Equal(0m, explicitZeroEcon.disruptionCost);

        // 3. DTO-to-policy adapter preserves configured MaxAcceptableDisruptionCostUsd (42.5m, never hardcoded 30m)
        var dto = new SlottingPolicyDto
        {
            Id = Guid.NewGuid(),
            Name = "Custom Thresholds",
            CurrencyCode = "EUR",
            EconomicCostBasis = "PolicyExplicit",
            HasExplicitEconomicRates = true,
            LaborHourlyRateUsd = 20m,
            TargetMonthlySavingsUsd = 75m,
            MaxAcceptableRelocationCostUsd = 140m,
            MaxAcceptableDisruptionCostUsd = 42.5m,
            AmortizationMonths = 3m
        };
        var ctxDto = await SlottingEconomicContextResolver.ResolveAsync(db, dto, fac.Id, null, now, CancellationToken.None);
        Assert.True(ctxDto.IsEconomicEvaluationAvailable);
        Assert.Equal(42.5m, ctxDto.MaxAcceptableDisruptionCost);
        Assert.Equal(75m, ctxDto.TargetMonthlySavings);
        Assert.Equal(140m, ctxDto.MaxAcceptableRelocationCost);
    }

    [Fact]
    public void P752_F03_CompleteAbcProvenanceConsumption_RejectsLegacyNullAndIncompatiblePhysicalAlternatives()
    {
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var otherClientId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var item = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "SKU-F03-LEGACY", AbcVelocity = AbcVelocity.C };

        var legacyMonetary = new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ClientId = clientId,
            ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.AnnualConsumptionValue,
            ObservationWindow = VelocityObservationWindow.Days90,
            AbcClass = AbcClassificationCategory.ClassC,
            ValuationStatus = null,
            CurrencyCode = null,
            RankInPortfolio = 0,
            TotalPickTasksCount = 0,
            CalculatedAtUtc = now.AddDays(-2)
        };

        var stalePhysical = new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.UnitVelocity, ObservationWindow = VelocityObservationWindow.Days90,
            AbcClass = AbcClassificationCategory.ClassA, RankInPortfolio = 1, CalculatedAtUtc = now.AddDays(-45)
        };
        var wrongWindowPhysical = new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.UnitVelocity, ObservationWindow = VelocityObservationWindow.Days30,
            AbcClass = AbcClassificationCategory.ClassA, RankInPortfolio = 1, CalculatedAtUtc = now.AddDays(-1)
        };
        var foreignPhysical = new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = otherClientId, ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.UnitVelocity, ObservationWindow = VelocityObservationWindow.Days90,
            AbcClass = AbcClassificationCategory.ClassA, RankInPortfolio = 1, CalculatedAtUtc = now.AddDays(-1)
        };

        var provNoFallback = SlottingEconomicContextResolver.ResolveAbcProvenance(
            item, [legacyMonetary, stalePhysical, wrongWindowPhysical, foreignPhysical], 30, now, false, facId, clientId);
        Assert.True(provNoFallback.IsUnrankedMonetary);
        Assert.Equal("Unclassified", provNoFallback.EffectiveAbcLabel);
        Assert.Equal("UnclassifiedUnavailable", provNoFallback.ClassificationSource);

        var validPhysical = new SkuVelocityClassificationRecord
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, ItemId = item.Id,
            CriteriaUsed = AbcClassificationCriteria.UnitVelocity, ObservationWindow = VelocityObservationWindow.Days90,
            AbcClass = AbcClassificationCategory.ClassA, RankInPortfolio = 1, CalculatedAtUtc = now.AddDays(-3)
        };
        var provValidFallback = SlottingEconomicContextResolver.ResolveAbcProvenance(
            item, [legacyMonetary, stalePhysical, wrongWindowPhysical, foreignPhysical, validPhysical], 30, now, false, facId, clientId);
        Assert.True(provValidFallback.IsUnrankedMonetary);
        Assert.Equal("PhysicalAbcFallback", provValidFallback.ClassificationSource);
        Assert.Equal(AbcClassificationCategory.ClassA, provValidFallback.EffectiveAbcClass);
        Assert.Equal("ClassA", provValidFallback.EffectiveAbcLabel);
    }

    [Fact]
    public async Task P752_F04_AuthoritativeGeometricPacking_RejectsMissingDimensionsAndUnmeasuredExistingStock()
    {
        var noDimItem = new Item { Id = Guid.NewGuid(), Sku = "SKU-NODIMS", LengthCm = 0m, WidthCm = 0m, HeightCm = 0m };
        Assert.False(GeometricOccupancyEngine.TryPackItem(120m, 80m, 150m, [], noDimItem, 1m, out _));

        var tallItem = new Item { Id = Guid.NewGuid(), Sku = "SKU-TALL", LengthCm = 40m, WidthCm = 30m, HeightCm = 160m };
        Assert.False(GeometricOccupancyEngine.TryPackItem(120m, 80m, 150m, [], tallItem, 1m, out _));

        var noRotItem = new Item { Id = Guid.NewGuid(), Sku = "SKU-NOROT", LengthCm = 70m, WidthCm = 90m, HeightCm = 40m, AllowPlanarRotation = false };
        Assert.False(GeometricOccupancyEngine.TryPackItem(100m, 80m, 150m, [], noRotItem, 1m, out _));

        var rotItem = new Item { Id = Guid.NewGuid(), Sku = "SKU-ROT", LengthCm = 70m, WidthCm = 90m, HeightCm = 40m, AllowPlanarRotation = true };
        Assert.True(GeometricOccupancyEngine.TryPackItem(100m, 80m, 150m, [], rotItem, 1m, out var rotPlacements));
        Assert.Equal(PlanarOrientation.Rotated, rotPlacements[0].Orientation);

        using var db = CreateInMemoryDb(nameof(P752_F04_AuthoritativeGeometricPacking_RejectsMissingDimensionsAndUnmeasuredExistingStock));
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var loc = new Location { Id = Guid.NewGuid(), FacilityId = facId, LocationCode = "A-01", LengthCm = 120m, WidthCm = 80m, HeightCm = 150m, IsActive = true };
        var existingNoDims = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "SKU-EXIST-NODIMS", LengthCm = 0m, WidthCm = 0m, HeightCm = 0m };
        var candGood = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "SKU-CAND-GOOD", LengthCm = 30m, WidthCm = 20m, HeightCm = 20m };
        db.Locations.Add(loc);
        db.Items.AddRange(existingNoDims, candGood);
        db.StockOnHand.Add(new StockOnHand { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, LocationId = loc.Id, ItemId = existingNoDims.Id, QtyAvailable = 5m });
        await db.SaveChangesAsync();

        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = facId };
        var slotSvc = new SlottingOptimizationService(db, user, NullLogger<SlottingOptimizationService>.Instance);
        var packEval = await slotSvc.EvaluateGeometricPackingAsync(candGood.Id, loc.Id, 1m);
        Assert.False(packEval.IsGeometryAvailable);
        Assert.False(packEval.CanFit);
        Assert.Contains("SKU-EXIST-NODIMS", packEval.UnavailableReason ?? string.Empty);
    }

    [Fact]
    public async Task P752_F05_ProductAffinity_FailClosedScopeIsolation_AllRevoked_Inactive_AndForeignClient()
    {
        using var db = CreateInMemoryDb(nameof(P752_F05_ProductAffinity_FailClosedScopeIsolation_AllRevoked_Inactive_AndForeignClient));
        var facId = Guid.NewGuid();
        var clientA = Guid.NewGuid();
        var clientB = Guid.NewGuid();
        var clientInactive = Guid.NewGuid();
        var now = DateTime.UtcNow;

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-F05", Name = "F05 Hub", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = clientA, AccountCode = "F05-A", CompanyName = "Client A", Status = ClientStatus.Active },
            new Client { Id = clientB, AccountCode = "F05-B", CompanyName = "Client B", Status = ClientStatus.Active },
            new Client { Id = clientInactive, AccountCode = "F05-INACT", CompanyName = "Inactive Client", Status = ClientStatus.Suspended });
        var accessA = new ClientFacilityAccess { ClientId = clientA, FacilityId = facId, Status = FacilityAccessStatus.Active };
        var accessB = new ClientFacilityAccess { ClientId = clientB, FacilityId = facId, Status = FacilityAccessStatus.Active };
        var accessInactive = new ClientFacilityAccess { ClientId = clientInactive, FacilityId = facId, Status = FacilityAccessStatus.Active };
        db.ClientFacilityAccesses.AddRange(accessA, accessB, accessInactive);

        db.ProductAffinityPairs.AddRange(
            new ProductAffinityPair { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientA, ItemAId = Guid.NewGuid(), ItemASku = "A-1", ItemBId = Guid.NewGuid(), ItemBSku = "A-2", Lift = 1.6m, Support = 0.4m, MaxConfidence = 0.8m, IsStatisticallySignificant = true, TotalOrdersEvaluated = 40, CalculatedAtUtc = now },
            new ProductAffinityPair { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientB, ItemAId = Guid.NewGuid(), ItemASku = "B-1", ItemBId = Guid.NewGuid(), ItemBSku = "B-2", Lift = 1.8m, Support = 0.4m, MaxConfidence = 0.8m, IsStatisticallySignificant = true, TotalOrdersEvaluated = 40, CalculatedAtUtc = now },
            new ProductAffinityPair { Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientInactive, ItemAId = Guid.NewGuid(), ItemASku = "I-1", ItemBId = Guid.NewGuid(), ItemBSku = "I-2", Lift = 2.0m, Support = 0.5m, MaxConfidence = 0.9m, IsStatisticallySignificant = true, TotalOrdersEvaluated = 40, CalculatedAtUtc = now });
        await db.SaveChangesAsync();

        var staffUser = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = facId };
        var svc = new ProductAffinityMiningService(db, staffUser, NullLogger<ProductAffinityMiningService>.Instance);

        var pageBoth = await svc.GetAffinityPairsPageAsync(facId, null);
        Assert.Equal(2, pageBoth.TotalCount);
        Assert.DoesNotContain(pageBoth.Items, p => p.ClientId == clientInactive);

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ForbiddenException>(() =>
            svc.GetAffinityPairsPageAsync(facId, clientInactive));

        accessB.Status = FacilityAccessStatus.Revoked;
        accessB.RevokedAtUtc = now;
        await db.SaveChangesAsync();

        var pageOnlyA = await svc.GetAffinityPairsPageAsync(facId, null);
        Assert.Single(pageOnlyA.Items);
        Assert.Equal(clientA, pageOnlyA.Items[0].ClientId);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ForbiddenException>(() =>
            svc.GetAffinityPairsPageAsync(facId, clientB));

        accessA.Status = FacilityAccessStatus.Revoked;
        accessA.RevokedAtUtc = now;
        await db.SaveChangesAsync();

        var pageAllRevoked = await svc.GetAffinityPairsPageAsync(facId, null);
        Assert.Empty(pageAllRevoked.Items);
        Assert.Equal(0, pageAllRevoked.TotalCount);
        var clustersAllRevoked = await svc.GetAffinityClustersWithMetaAsync(facId, null);
        Assert.Empty(clustersAllRevoked.Clusters);
    }

    [Fact]
    public async Task P752_F06_ProductAffinity_ExactStats_PersistedRunProvenance_PolicyDrift_InsufficientStale_AndOverrideValidation()
    {
        using var db = CreateInMemoryDb(nameof(P752_F06_ProductAffinity_ExactStats_PersistedRunProvenance_PolicyDrift_InsufficientStale_AndOverrideValidation));
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-F06", Name = "F06 Hub", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "F06-C", CompanyName = "F06 Client", Status = ClientStatus.Active });
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientId, FacilityId = facId, Status = FacilityAccessStatus.Active });

        var a1 = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "F06-A1" };
        var a2 = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "F06-A2" };
        var a3 = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "F06-A3" };
        db.Items.AddRange(a1, a2, a3);

        for (int i = 0; i < 40; i++)
        {
            var ord = new OutboundOrder { Id = Guid.NewGuid(), ClientId = clientId, FacilityId = facId, OrderNumber = $"F06-{i:D3}", Status = OutboundOrderStatus.Completed, OrderDateUtc = now.AddDays(-3) };
            db.OutboundOrders.Add(ord);
            if (i < 16)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a1.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a2.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else if (i < 20)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a1.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a3.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else if (i < 24)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a2.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a3.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a3.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
        }

        var pol = new ProductAffinityPolicy
        {
            Id = Guid.NewGuid(), FacilityId = facId, ClientId = clientId, Name = "F06 Policy",
            MinOrderCount = 30, MinCoOccurrenceCount = 3, MinSupport = 0.05m, MinConfidence = 0.10m,
            MinLift = 1.10m, MinClusterLift = 1.25m, MaxClusterSize = 8, AlphaFdr = 0.05m, IsActive = true, Version = 1
        };
        db.ProductAffinityPolicies.Add(pol);
        await db.SaveChangesAsync();

        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = facId };
        var svc = new ProductAffinityMiningService(db, user, NullLogger<ProductAffinityMiningService>.Instance);

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            svc.MineAffinityAsync(new MineProductAffinityRequestDto { FacilityId = facId, ClientId = clientId, AlphaFdr = 0.90m }));
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            svc.MineAffinityAsync(new MineProductAffinityRequestDto { FacilityId = facId, ClientId = clientId, AnalysisWindowDays = 0 }));

        var run1 = await svc.MineAffinityAsync(new MineProductAffinityRequestDto { FacilityId = facId, ClientId = clientId, SaveMinedAffinity = true, AsOfDateUtc = now });
        Assert.True(run1.SampleSizeSufficient);
        var pair = Assert.Single(run1.SignificantPairs);
        Assert.Equal(0.40m, Math.Round(pair.Support, 2));
        Assert.Equal(0.80m, Math.Round(pair.ConfidenceAtoB, 2));
        Assert.Equal(0.80m, Math.Round(pair.ConfidenceBtoA, 2));
        Assert.Equal(0.80m, Math.Round(pair.KulczynskiMeasure, 2));
        Assert.Equal(1.60m, Math.Round(pair.Lift, 2));
        Assert.Single(run1.Clusters);

        pol.AlphaFdr = 0.01m;
        pol.Version = 2;
        await db.SaveChangesAsync();

        var pageAfterPolicyDrift = await svc.GetAffinityPairsPageAsync(facId, clientId);
        Assert.Equal(0.05m, pageAfterPolicyDrift.PersistedAlphaFdr);
        Assert.Equal(0.01m, pageAfterPolicyDrift.ActivePolicyAlphaFdr);
        Assert.True(pageAfterPolicyDrift.IsStale);
        Assert.Contains("0.01", pageAfterPolicyDrift.StaleReason ?? string.Empty);
        Assert.Contains("0.05", pageAfterPolicyDrift.StaleReason ?? string.Empty);

        var runInsufficient = await svc.MineAffinityAsync(new MineProductAffinityRequestDto
        {
            FacilityId = facId, ClientId = clientId, MinOrderCount = 100, SaveMinedAffinity = true, AsOfDateUtc = now.AddMinutes(5)
        });
        Assert.False(runInsufficient.SampleSizeSufficient);

        var pageAfterInsufficient = await svc.GetAffinityPairsPageAsync(facId, clientId);
        Assert.Equal(3, pageAfterInsufficient.Items.Count);
        Assert.Single(pageAfterInsufficient.Items, p => p.IsStatisticallySignificant);
        Assert.Equal("InsufficientEvidence", pageAfterInsufficient.LastRunStatus);
        Assert.True(pageAfterInsufficient.IsStale);
        Assert.Contains("InsufficientEvidence", pageAfterInsufficient.StaleReason ?? string.Empty);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // P752-F01-R01, P752-F02-R01, P752-F06-R01 Residual Acceptance Regressions
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task P752_F01_R01_CurrencyValidation_FailsClosedWhenMasterEmpty_AndRejectsMalformedInactiveUnknown()
    {
        using var db = CreateInMemoryDb(nameof(P752_F01_R01_CurrencyValidation_FailsClosedWhenMasterEmpty_AndRejectsMalformedInactiveUnknown));
        var now = DateTime.UtcNow;
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-EMPTY-CURR", Name = "Empty Master Hub", DefaultCurrencyCode = "NPR", IsActive = true };
        db.Facilities.Add(fac);
        await db.SaveChangesAsync();

        Assert.False(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "USD", CancellationToken.None));
        Assert.False(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "NPR", CancellationToken.None));

        var polNpr = SlottingPolicy.Create("EmptyMasterPol", fac.Id, laborHourlyRateUsd: 500m, currencyCode: "NPR", economicCostBasis: "PolicyExplicit", hasExplicitEconomicRates: true);
        var ctxEmpty = await SlottingEconomicContextResolver.ResolveAsync(db, polNpr, fac.Id, null, now, CancellationToken.None);
        Assert.False(ctxEmpty.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableInvalidCurrency", ctxEmpty.Status);

        db.Currencies.AddRange(
            new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs", MinorUnits = 2, IsActive = true },
            new CurrencyMaster { CurrencyCode = "ZZZ", NumericCode = "998", Name = "Inactive Test", Symbol = "Z", MinorUnits = 2, IsActive = false });
        await db.SaveChangesAsync();

        Assert.True(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "NPR", CancellationToken.None));
        Assert.False(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "ZZZ", CancellationToken.None));
        Assert.False(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "EUR", CancellationToken.None));
        Assert.False(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "NP", CancellationToken.None));
        Assert.False(await SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync(db, "123", CancellationToken.None));

        var ctxActive = await SlottingEconomicContextResolver.ResolveAsync(db, polNpr, fac.Id, null, now, CancellationToken.None);
        Assert.True(ctxActive.IsEconomicEvaluationAvailable);
        Assert.Equal("NPR", ctxActive.CurrencyCode);
    }

    [Fact]
    public async Task P752_F02_R01_ExplicitEconomicRateProvenance_CurrencyOnly_Partial_Complete_ExplicitZero_LegacyNull_AndVersionEdits()
    {
        using var db = CreateInMemoryDb(nameof(P752_F02_R01_ExplicitEconomicRateProvenance_CurrencyOnly_Partial_Complete_ExplicitZero_LegacyNull_AndVersionEdits));
        var now = DateTime.UtcNow;
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F02R01", Name = "F02-R01 Hub", DefaultCurrencyCode = "NPR", IsActive = true };
        db.Currencies.AddRange(
            new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs", MinorUnits = 2, IsActive = true },
            new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
        db.Facilities.Add(fac);
        await db.SaveChangesAsync();

        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = fac.Id };
        var slotSvc = new SlottingOptimizationService(db, user, NullLogger<SlottingOptimizationService>.Instance);

        var currencyOnlyDto = await slotSvc.CreatePolicyAsync(new CreateSlottingPolicyRequestDto
        {
            Name = "Currency Only Policy",
            FacilityId = fac.Id,
            CurrencyCode = "NPR"
        });
        Assert.False(currencyOnlyDto.HasExplicitEconomicRates);
        Assert.Equal("UnavailableIncompleteEconomicRates", currencyOnlyDto.EconomicCostBasis);
        Assert.Equal(0m, currencyOnlyDto.LaborHourlyRateUsd);
        var ctxCurrencyOnly = await SlottingEconomicContextResolver.ResolveAsync(db, currencyOnlyDto, fac.Id, null, now, CancellationToken.None);
        Assert.False(ctxCurrencyOnly.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableMissingCostRates", ctxCurrencyOnly.Status);

        var partialDto = await slotSvc.CreatePolicyAsync(new CreateSlottingPolicyRequestDto
        {
            Name = "Partial Economic Policy",
            FacilityId = fac.Id,
            CurrencyCode = "NPR",
            LaborHourlyRateUsd = 500m
        });
        Assert.False(partialDto.HasExplicitEconomicRates);
        Assert.Equal("UnavailableIncompleteEconomicRates", partialDto.EconomicCostBasis);
        var ctxPartial = await SlottingEconomicContextResolver.ResolveAsync(db, partialDto, fac.Id, null, now, CancellationToken.None);
        Assert.False(ctxPartial.IsEconomicEvaluationAvailable);

        var completeZeroDto = await slotSvc.CreatePolicyAsync(new CreateSlottingPolicyRequestDto
        {
            Name = "Complete Explicit NPR With Zeros",
            FacilityId = fac.Id,
            CurrencyCode = "NPR",
            LaborHourlyRateUsd = 600m,
            MinLaborSavingsUsd = 0m,
            HandlingCostPerUnitUsd = 0m,
            HeavyHandlingSurchargePerTierUsd = 0m,
            BaseDisruptionCostUsd = 0m,
            GoldenZoneOpportunityGainUsd = 0m,
            TargetMonthlySavingsUsd = 5000m,
            MaxAcceptableRelocationCostUsd = 10000m,
            MaxAcceptableDisruptionCostUsd = 2000m,
            AmortizationMonths = 3m
        });
        Assert.True(completeZeroDto.HasExplicitEconomicRates);
        Assert.Equal("PolicyExplicit", completeZeroDto.EconomicCostBasis);
        var ctxComplete = await SlottingEconomicContextResolver.ResolveAsync(db, completeZeroDto, fac.Id, null, now, CancellationToken.None);
        Assert.True(ctxComplete.IsEconomicEvaluationAvailable);
        Assert.Equal("NPR", ctxComplete.CurrencyCode);
        Assert.Equal(600m, ctxComplete.LaborHourlyRate);
        Assert.Equal(0m, ctxComplete.HandlingCostPerUnit);
        Assert.Equal(0m, ctxComplete.BaseDisruptionCost);
        Assert.Equal(0m, ctxComplete.GoldenZoneOpportunityGain);

        var legacyNullProvPolicy = SlottingPolicy.Create("Legacy Null Provenance", fac.Id, laborHourlyRateUsd: 450m, currencyCode: "NPR", hasExplicitEconomicRates: null);
        var ctxLegacyNull = await SlottingEconomicContextResolver.ResolveAsync(db, legacyNullProvPolicy, fac.Id, null, now, CancellationToken.None);
        Assert.False(ctxLegacyNull.IsEconomicEvaluationAvailable);
        Assert.Equal("UnavailableUnknownEconomicProvenance", ctxLegacyNull.Status);

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            slotSvc.CreatePolicyAsync(new CreateSlottingPolicyRequestDto
            {
                Name = "Negative Handling Policy",
                FacilityId = fac.Id,
                CurrencyCode = "NPR",
                HandlingCostPerUnitUsd = -1m
            }));
    }

    [Fact]
    public async Task P752_F06_R01_AuthoritativeAffinityPublication_OutOfOrderFencing_MidFlightRevocation_AndFailureLifecycle()
    {
        using var db = CreateInMemoryDb(nameof(P752_F06_R01_AuthoritativeAffinityPublication_OutOfOrderFencing_MidFlightRevocation_AndFailureLifecycle));
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var t0 = new DateTime(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc);
        var tNewer = t0.AddMinutes(10);
        var tFailure = t0.AddMinutes(20);

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-F06R01", Name = "F06-R01 Hub", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "F06R01-C", CompanyName = "F06-R01 Client", Status = ClientStatus.Active });
        var access = new ClientFacilityAccess { ClientId = clientId, FacilityId = facId, Status = FacilityAccessStatus.Active };
        db.ClientFacilityAccesses.Add(access);

        var a1 = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "R01-A1" };
        var a2 = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "R01-A2" };
        var a3 = new Item { Id = Guid.NewGuid(), ClientId = clientId, Sku = "R01-A3" };
        db.Items.AddRange(a1, a2, a3);

        for (int i = 0; i < 40; i++)
        {
            var ord = new OutboundOrder { Id = Guid.NewGuid(), ClientId = clientId, FacilityId = facId, OrderNumber = $"R01-{i:D3}", Status = OutboundOrderStatus.Completed, OrderDateUtc = t0.AddDays(-2) };
            db.OutboundOrders.Add(ord);
            if (i < 16)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a1.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a2.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else if (i < 20)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a1.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a3.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else if (i < 24)
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a2.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a3.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
            else
            {
                db.OutboundOrderLines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = ord.Id, ItemId = a3.Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
            }
        }
        await db.SaveChangesAsync();

        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = ["SuperAdmin"], FacilityId = facId };
        var svcNewer = new ProductAffinityMiningService(db, user, NullLogger<ProductAffinityMiningService>.Instance);
        var svcOlder = new ProductAffinityMiningService(db, user, NullLogger<ProductAffinityMiningService>.Instance);

        ProductAffinityMiningResultDto? newerResult = null;
        svcOlder.BeforePublishHookAsync = async ct =>
        {
            newerResult = await svcNewer.MineAffinityAsync(new MineProductAffinityRequestDto
            {
                FacilityId = facId, ClientId = clientId, AlphaFdr = 0.01m, AsOfDateUtc = tNewer, SaveMinedAffinity = true
            }, ct);
        };

        var olderResult = await svcOlder.MineAffinityAsync(new MineProductAffinityRequestDto
        {
            FacilityId = facId, ClientId = clientId, AlphaFdr = 0.05m, AsOfDateUtc = t0, SaveMinedAffinity = true
        });
        Assert.NotNull(newerResult);
        Assert.Contains("superseded", olderResult.StatusMessage, StringComparison.OrdinalIgnoreCase);

        var activeRuns = await db.ProductAffinityMiningRuns.Where(r => r.FacilityId == facId && r.ClientId == clientId && r.IsPersistedAsActive).ToListAsync();
        var onlyActive = Assert.Single(activeRuns);
        Assert.Equal(newerResult!.MiningBatchId, onlyActive.MiningBatchId);
        Assert.Equal(0.01m, onlyActive.EffectiveAlphaFdr);

        var persistedPairs = await db.ProductAffinityPairs.Where(p => p.FacilityId == facId && p.ClientId == clientId).ToListAsync();
        Assert.All(persistedPairs, p => Assert.Equal(newerResult.MiningBatchId, p.MiningBatchId));
        var persistedClusters = await db.ProductAffinityClusters.Where(c => c.FacilityId == facId && c.ClientId == clientId).ToListAsync();
        Assert.All(persistedClusters, c => Assert.Equal(newerResult.MiningBatchId, c.MiningBatchId));

        var supersededRun = await db.ProductAffinityMiningRuns.SingleAsync(r => r.MiningBatchId == olderResult.MiningBatchId);
        Assert.Equal("SupersededObsolete", supersededRun.OutcomeStatus);
        Assert.False(supersededRun.IsPersistedAsActive);

        var svcFailing = new ProductAffinityMiningService(db, user, NullLogger<ProductAffinityMiningService>.Instance)
        {
            BeforePublishHookAsync = _ => throw new InvalidOperationException("Simulated storage outage during publication")
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svcFailing.MineAffinityAsync(new MineProductAffinityRequestDto
            {
                FacilityId = facId, ClientId = clientId, AlphaFdr = 0.01m, AsOfDateUtc = tFailure, SaveMinedAffinity = true
            }));

        var pageAfterFailure = await svcNewer.GetAffinityPairsPageAsync(facId, clientId);
        Assert.Equal("Failed", pageAfterFailure.LastRunStatus);
        Assert.True(pageAfterFailure.IsStale);
        Assert.Equal(0.01m, pageAfterFailure.PersistedAlphaFdr);
        Assert.NotEmpty(pageAfterFailure.Items);

        var svcMidRevoke = new ProductAffinityMiningService(db, user, NullLogger<ProductAffinityMiningService>.Instance)
        {
            BeforePublishHookAsync = async ct =>
            {
                var trackedAccess = await db.ClientFacilityAccesses.FirstAsync(a => a.FacilityId == facId && a.ClientId == clientId, ct);
                trackedAccess.Status = FacilityAccessStatus.Revoked;
                trackedAccess.RevokedAtUtc = tFailure.AddMinutes(5);
                await db.SaveChangesAsync(ct);
            }
        };
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ForbiddenException>(() =>
            svcMidRevoke.MineAffinityAsync(new MineProductAffinityRequestDto
            {
                FacilityId = facId, ClientId = clientId, AlphaFdr = 0.02m, AsOfDateUtc = tFailure.AddMinutes(10), SaveMinedAffinity = true
            }));
    }
}
