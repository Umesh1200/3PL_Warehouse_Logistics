using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Analytics;

public class Phase755ProfitabilityAnalyticsTests
{
    private static async Task<(string DbName, Guid NpFacId, Guid UsFacId, Guid DeFacId, Guid ClientAId, Guid ClientBId, Guid ClientCId)> SeedMultiCountryProfitabilityEnvAsync()
    {
        var dbName = $"Phase755_Prof_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        ctx.Currencies.AddRange(
            CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "Rs", 2),
            CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2),
            CurrencyMaster.Create("EUR", "978", "Euro", "€", 2));

        var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-KTM-755", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
        var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NYC-755", Name = "New York Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
        var deFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-BER-755", Name = "Berlin Hub", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true };
        ctx.Facilities.AddRange(npFac, usFac, deFac);

        var clientA = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-755-A", CompanyName = "Himalaya Retail", Status = ClientStatus.Active };
        var clientB = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-755-B", CompanyName = "Summit LossCo", Status = ClientStatus.Active };
        var clientC = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-755-C", CompanyName = "Berlin Global", Status = ClientStatus.Active };
        ctx.Clients.AddRange(clientA, clientB, clientC);

        await ctx.SaveChangesAsync();
        return (dbName, npFac.Id, usFac.Id, deFac.Id, clientA.Id, clientB.Id, clientC.Id);
    }

    private static Invoice MakeIssuedInvoice(
        Guid clientId,
        Guid facilityId,
        Guid billingPeriodId,
        string invoiceNumber,
        DateTime invoiceDateUtc,
        string currency,
        decimal subtotal,
        decimal taxAmount,
        decimal paidAmount = 0m,
        InvoiceStatus status = InvoiceStatus.Issued,
        InvoiceChargeCategory category = InvoiceChargeCategory.Handling)
    {
        var inv = new Invoice
        {
            Id = Guid.NewGuid(),
            ClientId = clientId,
            FacilityId = facilityId,
            BillingPeriodId = billingPeriodId,
            InvoiceNumber = invoiceNumber,
            InvoiceDate = DateTime.SpecifyKind(invoiceDateUtc.Date, DateTimeKind.Utc),
            DueDate = DateTime.SpecifyKind(invoiceDateUtc.Date.AddDays(30), DateTimeKind.Utc),
            Currency = currency,
            Status = status,
            SubtotalAmount = subtotal,
            TaxAmount = taxAmount,
            TotalAmount = subtotal + taxAmount,
            PaidAmount = paidAmount,
            OutstandingBalance = (subtotal + taxAmount) - paidAmount
        };
        inv.Lines.Add(InvoiceLine.Create(1, category, $"{category} Services", 1m, "UNIT", subtotal, subtotal, facilityId: facilityId));
        return inv;
    }

    [Fact]
    public async Task P755_TaxExcludedRevenue_CreditNotes_DraftVoid_PaymentsAR_AndAntiDoubleCounting()
    {
        var (dbName, npFacId, _, _, clientAId, _, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var bpId = Guid.NewGuid();
        var day = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);

        // Issued invoice: NPR 100,000 subtotal + NPR 13,000 VAT (13%) = 113,000 total; Paid 50,000 (AR settlement, NOT new revenue!)
        var issuedInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-001", day, "NPR", 100000m, 13000m, paidAmount: 50000m, InvoiceStatus.PartiallyPaid, InvoiceChargeCategory.Freight);
        // Draft invoice (must be EXCLUDED from Operating Revenue)
        var draftInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-DRAFT", day, "NPR", 25000m, 3250m, 0m, InvoiceStatus.Draft);
        // Voided invoice (must be EXCLUDED from Operating Revenue)
        var voidInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-VOID", day, "NPR", 15000m, 1950m, 0m, InvoiceStatus.Voided);
        ctx.Invoices.AddRange(issuedInv, draftInv, voidInv);

        // Credit Note issued against INV-NP-001: NPR 10,000 (reduces Net Operating Revenue to 90,000)
        var cn = CreditNote.Create(clientAId, issuedInv.Id, "CN-NP-001", day, "NPR", "Rate correction");
        cn.Status = CreditNoteStatus.Issued;
        cn.TotalAmount = 10000m;
        cn.OriginalInvoice = issuedInv;
        ctx.CreditNotes.Add(cn);

        // BillableActivity ALREADY INVOICED (must NOT be double-counted in UnbilledRatedActivityRevenue)
        var invoicedAct = BillableActivity.Create(clientAId, npFacId, BillableActivityType.CarrierFreight, "Shipment", Guid.NewGuid(), "SHP-1", 10m, "ORDER", day, "idem-inv-1", "Invoiced freight");
        invoicedAct.Status = BillableActivityStatus.Invoiced;
        invoicedAct.InvoiceId = issuedInv.Id;
        invoicedAct.Currency = "NPR";
        invoicedAct.TotalAmount = 100000m;

        // BillableActivity RATED BUT UNBILLED (tracked separately in UnbilledRatedActivityRevenue)
        var unbilledAct = BillableActivity.Create(clientAId, npFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "ORD-2", 5m, "ORDER", day, "idem-unb-1", "Unbilled pick");
        unbilledAct.Status = BillableActivityStatus.Rated;
        unbilledAct.InvoiceId = null;
        unbilledAct.Currency = "NPR";
        unbilledAct.TotalAmount = 7500m;
        ctx.BillableActivities.AddRange(invoicedAct, unbilledAct);

        // Direct Actual Carrier Cost = NPR 40,000 + Estimated quote on SAME shipment (must NOT double-count estimated!)
        var shpId = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, npFacId, shpId, "NPL-EXP", CarrierServiceLevel.StandardGround, 35000m, 5000m, 0m, "NPR", "cc-act-1", day, status: CarrierCostStatus.ActualConfirmed),
            CarrierCostRecord.Create(clientAId, npFacId, shpId, "NPL-EXP", CarrierServiceLevel.StandardGround, 36000m, 4000m, 0m, "NPR", "cc-est-dup", day, status: CarrierCostStatus.Estimated));

        // Estimated-only freight on a DIFFERENT uninvoiced shipment = NPR 8,000 (tracked separately, NEVER folded into Authoritative Contribution!)
        ctx.CarrierCostRecords.Add(
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "NPL-EXP", CarrierServiceLevel.StandardGround, 8000m, 0m, 0m, "NPR", "cc-est-only", day, status: CarrierCostStatus.Estimated));

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var ov = await svc.GetProfitabilityOverviewAsync(day, day, npFacId);
        var recon = await svc.GetProfitabilityReconciliationAsync(day, day, npFacId);

        Assert.Equal("Operational Contribution", ov.MetricLabel);
        Assert.Equal("NetBilledOperatingRevenue_TaxExcluded", ov.RevenueRecognitionBasis);

        var npPart = Assert.Single(ov.CurrencyPartitions);
        Assert.Equal("NPR", npPart.CurrencyCode);
        Assert.Equal(90000m, npPart.OperatingRevenue); // 100,000 - 10,000 credit note; excludes 13,000 VAT, Draft, Void, Payments!
        Assert.Equal(13000m, npPart.TaxCollectedExcluded);
        Assert.Equal(10000m, npPart.CreditNotesApplied);
        Assert.Equal(7500m, npPart.UnbilledRatedRevenue); // Only unbilled activity; invoiced activity excluded!
        Assert.Equal(40000m, npPart.DirectTransportationCost);
        Assert.Equal(40000m, npPart.TotalAuthoritativeCost);
        Assert.Equal(50000m, npPart.AuthoritativeContribution); // 90,000 - 40,000
        Assert.Equal(55.56m, npPart.AuthoritativeContributionMarginPercent);
        Assert.Equal(8000m, npPart.EstimatedUninvoicedFreightCost); // Duplicate estimate excluded; uninvoiced estimate kept separate!
        Assert.Equal(42000m, npPart.EstimatedAdjustedContribution); // 50,000 - 8,000

        var rRow = Assert.Single(recon.CurrencyReconciliations);
        Assert.Equal(100000m, rRow.PostedInvoiceSubtotalRevenue);
        Assert.Equal(10000m, rRow.CreditNotesDeducted);
        Assert.Equal(90000m, rRow.NetOperatingRevenue);
        Assert.Equal(13000m, rRow.TaxCollectedExcluded);
        Assert.Equal(25000m, rRow.DraftInvoiceSubtotalExcluded);
        Assert.Equal(15000m, rRow.VoidedInvoiceSubtotalExcluded);
        Assert.Equal(50000m, rRow.PaymentsReceivedNotNewRevenue);
        Assert.Equal(63000m, rRow.OutstandingReceivablesBalance);
        Assert.Equal(1, rRow.InvoicedActivityExcludedFromUnbilledCount);
        Assert.Equal(1, rRow.UnbilledRatedActivityCount);
    }

    [Fact]
    public async Task P755_SharedCostAllocationConservation_ZeroPennyDrift_AndAuthoritativeVsEstimatedIdle()
    {
        var (dbName, _, usFacId, _, clientAId, clientBId, clientCId) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = new DateTime(2026, 6, 11, 0, 0, 0, DateTimeKind.Utc);
        var bpId = Guid.NewGuid();

        // 3 equal-weight clients splitting $100.00 shared labor pool -> 33.34 + 33.33 + 33.33 = 100.00 (exact conservation, 0.00 residual!)
        ctx.Invoices.AddRange(
            MakeIssuedInvoice(clientAId, usFacId, bpId, "INV-US-A", day, "USD", 500m, 40m),
            MakeIssuedInvoice(clientBId, usFacId, bpId, "INV-US-B", day, "USD", 20m, 1.60m), // Loss-making after 33.33 allocated labor!
            MakeIssuedInvoice(clientCId, usFacId, bpId, "INV-US-C", day, "USD", 100m, 8m));

        ctx.BillableActivities.AddRange(
            BillableActivity.Create(clientAId, usFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O1", 10m, "UNIT", day, "k1", "pick"),
            BillableActivity.Create(clientBId, usFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O2", 10m, "UNIT", day, "k2", "pick"),
            BillableActivity.Create(clientCId, usFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O3", 10m, "UNIT", day, "k3", "pick"));

        var wf = DailyWorkerProductivitySummary.Create(Guid.NewGuid(), usFacId, "Outbound", day, 480m, 30m, 25m);
        wf.TotalLaborCost = 100.00m;
        wf.CurrencyCode = "USD";
        wf.WageProvenanceStatus = "Authoritative";
        ctx.DailyWorkerProductivitySummaries.Add(wf);

        // Estimated idle interval (non-authoritative) -> MUST NOT fold into Authoritative Contribution!
        ctx.WorkerIdleIntervalRecords.Add(WorkerIdleIntervalRecord.Create(
            Guid.NewGuid(), usFacId, "Outbound", day.AddHours(10), day.AddHours(12),
            LaborIdleTimeReason.SystemDowntime, true, "est idle", hourlyWageRate: 20m, currencyCode: "USD", wageProvenanceStatus: "Estimated"));

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var cts = await svc.GetCostToServeAnalysisAsync(day, day, usFacId);
        var clients = await svc.GetClientServiceProfitabilityAsync(day, day, usFacId);
        var ov = await svc.GetProfitabilityOverviewAsync(day, day, usFacId);

        var pool = Assert.Single(cts.AllocationPools);
        Assert.Equal("USD", pool.CurrencyCode);
        Assert.Equal(100.00m, pool.TotalPoolAmount);
        Assert.Equal(100.00m, pool.TotalAllocatedAmount);
        Assert.Equal(0.00m, pool.UnallocatedAmount);
        Assert.Equal(0.00m, pool.ConservationResidual);
        Assert.True(pool.IsConservationVerified);
        Assert.Equal(3, pool.ClientAllocations.Count);
        Assert.Equal(100.00m, pool.ClientAllocations.Sum(l => l.AssignedAmount));

        var usPart = Assert.Single(ov.CurrencyPartitions);
        Assert.Equal(100.00m, usPart.TotalAuthoritativeCost);
        Assert.Equal(40.00m, usPart.EstimatedIdleLaborCost); // 2h * $20/h kept separate!
        Assert.Equal(520.00m, usPart.AuthoritativeContribution); // (500+20+100) - 100

        var usGroup = Assert.Single(clients.CurrencyGroups);
        Assert.Equal("Profitable", usGroup.Clients.Single(c => c.ClientId == clientAId).SegmentClassification);
        Assert.Equal("LossMaking", usGroup.Clients.Single(c => c.ClientId == clientBId).SegmentClassification);
        Assert.Equal(1, usGroup.Clients.Single(c => c.ClientId == clientAId).RankWithinCurrency);
    }

    [Fact]
    public async Task P755_IncompleteNoCostEvidence_AndZeroRevenue_SafeNullMargin()
    {
        var (dbName, _, usFacId, _, clientAId, clientBId, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = new DateTime(2026, 6, 12, 0, 0, 0, DateTimeKind.Utc);
        var bpId = Guid.NewGuid();

        // Client A: Revenue $1,000 with ZERO cost records -> IncompleteNoCostEvidence (must NOT claim 100% profit!)
        ctx.Invoices.Add(MakeIssuedInvoice(clientAId, usFacId, bpId, "INV-NOCOST", day, "USD", 1000m, 0m));

        // Client B: Cost $250 with ZERO revenue -> ZeroRevenue, safe null margin!
        ctx.CarrierCostRecords.Add(CarrierCostRecord.Create(
            clientBId, usFacId, Guid.NewGuid(), "UPS", CarrierServiceLevel.StandardGround, 250m, 0m, 0m, "USD", "cc-zerorev", day, status: CarrierCostStatus.ActualConfirmed));

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var clients = await svc.GetClientServiceProfitabilityAsync(day, day, usFacId);
        var usGroup = Assert.Single(clients.CurrencyGroups);

        var rowA = usGroup.Clients.Single(c => c.ClientId == clientAId);
        Assert.Equal("IncompleteNoCostEvidence", rowA.ValuationCompleteness);
        Assert.Equal("Incomplete", rowA.SegmentClassification);
        Assert.Null(rowA.AuthoritativeContribution);
        Assert.Null(rowA.ContributionMarginPercent);

        var rowB = usGroup.Clients.Single(c => c.ClientId == clientBId);
        Assert.Equal("ZeroRevenue", rowB.ValuationCompleteness);
        Assert.Null(rowB.ContributionMarginPercent);
        Assert.Equal(-250m, rowB.AuthoritativeContribution);
    }

    [Fact]
    public async Task P755_MultiCountryNativePartitions_ApprovedFx_MissingFx_AndEmptyCurrencyMasterFailClosed()
    {
        var (dbName, npFacId, usFacId, deFacId, clientAId, clientBId, clientCId) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc);
        var bpId = Guid.NewGuid();

        // NP (NPR), US (USD), DE (EUR)
        ctx.Invoices.AddRange(
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-MC-NP", day, "NPR", 135000m, 17550m),
            MakeIssuedInvoice(clientBId, usFacId, bpId, "INV-MC-US", day, "USD", 2000m, 0m),
            MakeIssuedInvoice(clientCId, deFacId, bpId, "INV-MC-DE", day, "EUR", 1500m, 285m));

        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "NPL", CarrierServiceLevel.StandardGround, 35000m, 0m, 0m, "NPR", "mc-np", day, status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientBId, usFacId, Guid.NewGuid(), "UPS", CarrierServiceLevel.StandardGround, 500m, 0m, 0m, "USD", "mc-us", day, status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientCId, deFacId, Guid.NewGuid(), "DHL", CarrierServiceLevel.StandardGround, 400m, 0m, 0m, "EUR", "mc-de", day, status: CarrierCostStatus.Invoiced));

        // Approved FX ONLY for NPR -> USD (no EUR -> USD rate -> must report FxUnavailable!)
        var fxNprUsd = FxRateRecord.CreateDraft(
            "NPR", "USD", day.AddDays(-1), null,
            buyRate: 0.0074m, sellRate: 0.0076m, midRate: 0.0075m,
            sourceAuthority: FxRateSourceAuthority.NRB,
            bulletinVersion: "NRB-755",
            publishedAtUtc: day.AddDays(-1),
            unitMultiplier: 1,
            rateDirection: FxRateDirection.QuotePerUnitBase);
        fxNprUsd.ApprovalStatus = FxRateApprovalStatus.VerifiedApproved;
        fxNprUsd.IsActive = true;
        ctx.FxRateRecords.Add(fxNprUsd);

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var ov = await svc.GetProfitabilityOverviewAsync(day, day, facilityId: null, clientId: null, requestedReportingCurrency: "USD");

        Assert.True(ov.IsMixedCurrency);
        Assert.Equal(3, ov.CurrencyPartitions.Count); // EUR, NPR, USD — never mixed raw!

        var npr = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "NPR");
        Assert.Equal("ConvertedApprovedFx", npr.FxStatus);
        Assert.Equal(100000m, npr.AuthoritativeContribution);
        Assert.Equal(750.00m, npr.ConvertedAuthoritativeContribution); // 100,000 * 0.0075

        var usd = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "USD");
        Assert.Equal("SameCurrency", usd.FxStatus);
        Assert.Equal(1500.00m, usd.ConvertedAuthoritativeContribution);

        var eur = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "EUR");
        Assert.Equal("FxUnavailable", eur.FxStatus);
        Assert.Null(eur.ConvertedAuthoritativeContribution);

        // Fail-closed when CurrencyMaster is empty
        using var emptyCtx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            $"Phase755_EmptyCurr_{Guid.NewGuid():N}");
        var emptySvc = new ProfitabilityAnalyticsService(emptyCtx);
        await Assert.ThrowsAsync<ValidationException>(() =>
            emptySvc.GetProfitabilityOverviewAsync(day, day, requestedReportingCurrency: "USD"));
    }

    [Fact]
    public async Task P755_RecalculateProfitability_StrictlyFacilityScoped_Deterministic_AndRejectsFutureDate()
    {
        var (dbName, npFacId, usFacId, _, clientAId, clientBId, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = DateTime.UtcNow.Date.AddDays(-2);
        var bpId = Guid.NewGuid();

        ctx.Invoices.Add(MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-RECALC-NP", day, "NPR", 50000m, 6500m));
        ctx.CarrierCostRecords.Add(CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "NPL", CarrierServiceLevel.StandardGround, 20000m, 0m, 0m, "NPR", "cc-rec-np", day, status: CarrierCostStatus.Reconciled));

        // Existing summary in Facility B (US) MUST remain untouched when recalculating Facility A (NP)
        var facBSummary = DailyClientProfitabilitySummary.Create(clientBId, day, TimeGrain.Daily, usFacId, "USD");
        facBSummary.TotalBilledRevenue = 9999m;
        ctx.DailyClientProfitabilitySummaries.Add(facBSummary);

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);

        // Future date rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RecalculateProfitabilityAsync(npFacId, day, DateTime.UtcNow.Date.AddDays(1)));

        // Recalculate twice -> idempotent & deterministic
        var r1 = await svc.RecalculateProfitabilityAsync(npFacId, day, day);
        var r2 = await svc.RecalculateProfitabilityAsync(npFacId, day, day);
        Assert.Equal("Completed", r1.Status);
        Assert.Equal(1, r1.DailySummariesRebuilt);
        Assert.Equal(1, r2.DailySummariesRebuilt);

        var npRows = await ctx.DailyClientProfitabilitySummaries.Where(d => d.FacilityId == npFacId).ToListAsync();
        var npRow = Assert.Single(npRows);
        Assert.Equal(50000m, npRow.TotalBilledRevenue);
        Assert.Equal(20000m, npRow.CarrierFreightCost);
        Assert.Equal(30000m, npRow.NetCommercialMargin);

        // Facility B completely untouched
        var facBAfter = await ctx.DailyClientProfitabilitySummaries.SingleAsync(d => d.FacilityId == usFacId);
        Assert.Equal(9999m, facBAfter.TotalBilledRevenue);
    }
}
