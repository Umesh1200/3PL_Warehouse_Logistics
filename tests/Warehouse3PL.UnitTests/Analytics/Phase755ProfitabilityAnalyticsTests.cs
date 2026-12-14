using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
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
            CurrencyMaster.Create("EUR", "978", "Euro", "€", 2),
            CurrencyMaster.Create("JPY", "392", "Japanese Yen", "¥", 0));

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
        InvoiceChargeCategory? category = InvoiceChargeCategory.Handling)
    {
        var taxRate = subtotal > 0m && taxAmount > 0m ? Math.Round(taxAmount / subtotal * 100m, 2) : 0m;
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
            TaxRate = taxRate,
            TaxAmount = taxAmount,
            TotalAmount = subtotal + taxAmount,
            PaidAmount = paidAmount,
            OutstandingBalance = (subtotal + taxAmount) - paidAmount
        };
        if (category.HasValue)
        {
            inv.Lines.Add(InvoiceLine.Create(1, category.Value, $"{category.Value} Services", 1m, "UNIT", subtotal, subtotal, facilityId: facilityId));
        }
        return inv;
    }

    [Fact]
    public async Task P755_F01_Nepal13Vat_CreditNoteTaxSplit_NegativeNetRevenue_NoLineUnattributed_AndAntiDoubleCounting()
    {
        var (dbName, npFacId, _, _, clientAId, clientBId, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var bpId = Guid.NewGuid();
        var day = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);
        var priorDay = day.AddDays(-20);

        // 1. Taxable Nepal 13% VAT invoice: NPR 100,000 subtotal + 13,000 VAT = 113,000 total; Paid 50,000
        var taxableInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-001", day, "NPR", 100000m, 13000m, paidAmount: 50000m, InvoiceStatus.PartiallyPaid, InvoiceChargeCategory.Freight);
        // 2. Prior-period taxable invoice (NPR 20,000 + 2,600 VAT = 22,600) that gets FULL reversal in current period!
        var priorInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-PRIOR", priorDay, "NPR", 20000m, 2600m, 0m, InvoiceStatus.Issued, InvoiceChargeCategory.Storage);
        // 3. Zero-tax invoice (NPR 10,000 + 0 VAT) with partial credit note (NPR 4,000) linked to its Storage line
        var zeroTaxInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-ZERO", day, "NPR", 10000m, 0m, 0m, InvoiceStatus.Issued, InvoiceChargeCategory.Storage);
        // 4. Invoice WITHOUT lines (NPR 5,000) -> MUST go to UnattributedInvoiceRevenue (NEVER Handling!)
        var noLineInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-NOLINE", day, "NPR", 5000m, 0m, 0m, InvoiceStatus.Issued, category: null);
        // 5. Draft & Voided invoices (EXCLUDED from revenue)
        var draftInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-DRAFT", day, "NPR", 25000m, 3250m, 0m, InvoiceStatus.Draft);
        var voidInv = MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-NP-VOID", day, "NPR", 15000m, 1950m, 0m, InvoiceStatus.Voided);
        // 6. Client B: prior-period zero-tax invoice reversed in current period -> NEGATIVE net billed revenue (-12,000)!
        var clientBPrior = MakeIssuedInvoice(clientBId, npFacId, bpId, "INV-NP-B-PRIOR", priorDay, "NPR", 12000m, 0m, 0m, InvoiceStatus.Issued, InvoiceChargeCategory.Vas);
        ctx.Invoices.AddRange(taxableInv, priorInv, zeroTaxInv, noLineInv, draftInv, voidInv, clientBPrior);

        // Credit Note A1: Full reversal of priorInv (TotalAmount = 22,600 -> RevenueDeduction = 20,000, TaxReversal = 2,600!)
        var cnFull = CreditNote.Create(clientAId, priorInv.Id, "CN-NP-FULL", day, "NPR", "Full invoice reversal");
        cnFull.Status = CreditNoteStatus.Issued;
        cnFull.TotalAmount = 22600m;
        cnFull.Lines.Add(CreditNoteLine.Create(1, "Storage reversal", 1m, 22600m, 22600m, priorInv.Lines.First().Id));
        cnFull.OriginalInvoice = priorInv;

        // Credit Note A2: Partial credit (5,650) against taxableInv (13% VAT) -> UNRESOLVED tax split (do NOT fabricate!)
        var cnPartialTaxable = CreditNote.Create(clientAId, taxableInv.Id, "CN-NP-UNRES", day, "NPR", "Partial taxable credit");
        cnPartialTaxable.Status = CreditNoteStatus.Issued;
        cnPartialTaxable.TotalAmount = 5650m;
        cnPartialTaxable.OriginalInvoice = taxableInv;

        // Credit Note A3: Partial credit (4,000) against zeroTaxInv -> ResolvedZeroTax (deducts 4,000 from Storage!)
        var cnZeroTax = CreditNote.Create(clientAId, zeroTaxInv.Id, "CN-NP-ZTAX", day, "NPR", "Zero-tax adjustment");
        cnZeroTax.Status = CreditNoteStatus.Applied;
        cnZeroTax.TotalAmount = 4000m;
        cnZeroTax.Lines.Add(CreditNoteLine.Create(1, "Storage credit", 1m, 4000m, 4000m, zeroTaxInv.Lines.First().Id));
        cnZeroTax.OriginalInvoice = zeroTaxInv;

        // Credit Note on VOIDED invoice -> MUST be ignored (no duplicate deduction!)
        var cnOnVoid = CreditNote.Create(clientAId, voidInv.Id, "CN-NP-VOID", day, "NPR", "Already voided");
        cnOnVoid.Status = CreditNoteStatus.Issued;
        cnOnVoid.TotalAmount = 16950m;
        cnOnVoid.OriginalInvoice = voidInv;

        // Credit Note B1: Full reversal of clientBPrior -> Client B has NetOperatingRevenue = -12,000 (negative preserved!)
        var cnB = CreditNote.Create(clientBId, clientBPrior.Id, "CN-NP-B", day, "NPR", "Client B prior reversal");
        cnB.Status = CreditNoteStatus.Issued;
        cnB.TotalAmount = 12000m;
        cnB.OriginalInvoice = clientBPrior;

        ctx.CreditNotes.AddRange(cnFull, cnPartialTaxable, cnZeroTax, cnOnVoid, cnB);

        // Anti-double-counting: 1 invoiced activity + 1 unbilled rated activity
        var invAct = BillableActivity.Create(clientAId, npFacId, BillableActivityType.CarrierFreight, "Shipment", Guid.NewGuid(), "SHP-1", 10m, "ORDER", day, "idem-inv-1", "Invoiced");
        invAct.Status = BillableActivityStatus.Invoiced;
        invAct.InvoiceId = taxableInv.Id;
        invAct.Currency = "NPR";
        invAct.TotalAmount = 100000m;

        var unbAct = BillableActivity.Create(clientAId, npFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "ORD-2", 5m, "ORDER", day, "idem-unb-1", "Unbilled");
        unbAct.Status = BillableActivityStatus.Rated;
        unbAct.Currency = "NPR";
        unbAct.TotalAmount = 7500m;
        ctx.BillableActivities.AddRange(invAct, unbAct);

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var ov = await svc.GetProfitabilityOverviewAsync(day, day, npFacId);
        var recon = await svc.GetProfitabilityReconciliationAsync(day, day, npFacId);
        var clients = await svc.GetClientServiceProfitabilityAsync(day, day, npFacId);

        // Client A Posted = 100,000 + 10,000 + 5,000 = 115,000; Resolved CN deductions = 20,000 + 4,000 = 24,000 -> Net A = 91,000
        // Client B Posted = 0; Resolved CN deduction = 12,000 -> Net B = -12,000 (NEGATIVE preserved!)
        // Facility Total Net Operating Revenue = 91,000 - 12,000 = 79,000
        var npPart = Assert.Single(ov.CurrencyPartitions);
        Assert.Equal(79000m, npPart.OperatingRevenue);
        Assert.Equal(13000m, npPart.TaxCollectedExcluded);
        Assert.Equal(36000m, npPart.CreditNotesApplied); // 20,000 + 4,000 + 12,000
        Assert.Equal(2600m, npPart.CreditNotesTaxReversed); // Full reversal VAT tracked separately!
        Assert.Equal(1, npPart.UnresolvedTaxCreditNotesCount);
        Assert.Equal(5650m, npPart.UnresolvedTaxCreditNotesAmount); // Partial taxable CN NOT fabricated!
        Assert.Equal(7500m, npPart.UnbilledRatedRevenue);

        var rRow = Assert.Single(recon.CurrencyReconciliations);
        Assert.Equal(115000m, rRow.PostedInvoiceSubtotalRevenue);
        Assert.Equal(36000m, rRow.CreditNotesDeducted);
        Assert.Equal(2600m, rRow.CreditNotesTaxReversed);
        Assert.Equal(5650m, rRow.UnresolvedTaxCreditNotesAmount);
        Assert.Equal(79000m, rRow.NetOperatingRevenue);
        Assert.Equal(25000m, rRow.DraftInvoiceSubtotalExcluded);
        Assert.Equal(15000m, rRow.VoidedInvoiceSubtotalExcluded);
        Assert.Equal(50000m, rRow.PaymentsReceivedNotNewRevenue);
        Assert.Equal(1, rRow.InvoicedActivityExcludedFromUnbilledCount);

        var grp = Assert.Single(clients.CurrencyGroups);
        var rowA = grp.Clients.Single(c => c.ClientId == clientAId);
        Assert.Equal(91000m, rowA.OperatingRevenue);
        Assert.Equal(5000m, rowA.UnattributedInvoiceRevenue); // No-line invoice NOT dumped into Handling!
        Assert.Null(rowA.HandlingRevenue);
        Assert.Equal(-14000m, rowA.StorageRevenue); // +10,000 - 20,000 (full) - 4,000 (zero-tax)

        var rowB = grp.Clients.Single(c => c.ClientId == clientBId);
        Assert.Equal(-12000m, rowB.OperatingRevenue); // Negative net billed revenue preserved!
        Assert.Equal("NegativeNetRevenue", rowB.ValuationCompleteness);
        Assert.Null(rowB.PartialContributionMarginPercent);
    }

    [Fact]
    public async Task P755_F02_CarrierLifecycleDeduplication_AdditiveCharges_AndCrossPeriodEstimateExclusion()
    {
        var (dbName, _, usFacId, _, clientAId, _, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day1 = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);

        // Shipment 1: Lifecycle replacement chain (Estimated 100 -> ActualConfirmed 110 -> Invoiced 115 -> Reconciled 120)
        // MUST NOT sum 110+115+120! Only Reconciled 120 wins!
        var shp1 = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, usFacId, shp1, "UPS", CarrierServiceLevel.StandardGround, 100m, 0m, 0m, "USD", "s1-est", day1, status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientAId, usFacId, shp1, "UPS", CarrierServiceLevel.StandardGround, 110m, 0m, 0m, "USD", "s1-act", day1.AddHours(1), status: CarrierCostStatus.ActualConfirmed),
            CarrierCostRecord.Create(clientAId, usFacId, shp1, "UPS", CarrierServiceLevel.StandardGround, 115m, 0m, 0m, "USD", "s1-inv", day1.AddHours(2), status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientAId, usFacId, shp1, "UPS", CarrierServiceLevel.StandardGround, 120m, 0m, 0m, "USD", "s1-rec", day1.AddHours(3), status: CarrierCostStatus.Reconciled));

        // Shipment 2: Two independent additive packages on the same shipment (Pkg1 = 50, Pkg2 = 75 -> sum = 125!)
        var shp2 = Guid.NewGuid();
        var pkg1 = Guid.NewGuid();
        var pkg2 = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, usFacId, shp2, "UPS", CarrierServiceLevel.StandardGround, 50m, 0m, 0m, "USD", "s2-p1", day1, packageId: pkg1, status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientAId, usFacId, shp2, "UPS", CarrierServiceLevel.StandardGround, 75m, 0m, 0m, "USD", "s2-p2", day1, packageId: pkg2, status: CarrierCostStatus.Invoiced));

        // Shipment 3: Estimated in Day1 (80) AND ActualConfirmed in Day2 (90) -> Day1 report MUST exclude Estimate because authoritative actual exists!
        var shp3 = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, usFacId, shp3, "UPS", CarrierServiceLevel.StandardGround, 80m, 0m, 0m, "USD", "s3-est", day1, status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientAId, usFacId, shp3, "UPS", CarrierServiceLevel.StandardGround, 90m, 0m, 0m, "USD", "s3-act", day2, status: CarrierCostStatus.ActualConfirmed));

        // Shipment 4: Truly uninvoiced Estimated-only (45) -> tracked separately in EstimatedUninvoicedFreightCost
        var shp4 = Guid.NewGuid();
        ctx.CarrierCostRecords.Add(
            CarrierCostRecord.Create(clientAId, usFacId, shp4, "UPS", CarrierServiceLevel.StandardGround, 45m, 0m, 0m, "USD", "s4-est", day1, status: CarrierCostStatus.Estimated));

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var ov = await svc.GetProfitabilityOverviewAsync(day1, day1, usFacId);

        var usPart = Assert.Single(ov.CurrencyPartitions);
        Assert.Equal(245.00m, usPart.DirectTransportationCost); // 120 (shp1 reconciled) + 50 + 75 (shp2 additive packages)
        Assert.Equal(45.00m, usPart.EstimatedUninvoicedFreightCost); // Only shp4; shp3 excluded because day2 actual exists!
    }

    [Fact]
    public async Task P755_F02_WorkforceMixedCurrencyTaskLogs_ScheduledBreakExcluded_AndBoundedNearestTask12h()
    {
        var (dbName, npFacId, _, _, clientAId, _, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = new DateTime(2026, 6, 11, 0, 0, 0, DateTimeKind.Utc);
        var workerId = Guid.NewGuid();

        // Client A has 1 valid activity so daily pools allocate to Client A
        ctx.BillableActivities.Add(BillableActivity.Create(clientAId, npFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O1", 10m, "LINE", day.AddHours(9), "act-wf-1", "pick"));

        // Same worker on same day executes 1h NPR task (NPR 1,000) AND 1h USD task (USD 20) -> MixedCurrencyPartitioned summary!
        // Profitability MUST read WorkerTaskExecutionLogs and preserve BOTH NPR 1,000 and USD 20!
        var logNpr = WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerId, npFacId, "Outbound",
            units: 10, lines: 1, cartons: 0, pallets: 0,
            day.AddHours(8), day.AddHours(9), standardDurationSeconds: 3600m,
            hourlyWageRate: 1000m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeEventWage");
        var logUsd = WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerId, npFacId, "Outbound",
            units: 10, lines: 1, cartons: 0, pallets: 0,
            day.AddHours(14), day.AddHours(15), standardDurationSeconds: 3600m,
            hourlyWageRate: 20m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage");
        ctx.WorkerTaskExecutionLogs.AddRange(logNpr, logUsd);

        // Even if a DailyWorkerProductivitySummary exists for same worker-day, MUST NOT double-count!
        var summary = DailyWorkerProductivitySummary.Create(workerId, npFacId, "Outbound", day, 480m, 30m, 0m);
        summary.WageProvenanceStatus = "MixedCurrencyPartitioned";
        ctx.DailyWorkerProductivitySummaries.Add(summary);

        // Idle 1: ScheduledBreak (1h, even with wage!) -> MUST be EXCLUDED!
        ctx.WorkerIdleIntervalRecords.Add(WorkerIdleIntervalRecord.Create(
            workerId, npFacId, "Outbound", day.AddHours(12), day.AddHours(13),
            LaborIdleTimeReason.ScheduledBreak, true, "lunch", hourlyWageRate: 1000m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeIntervalWage"));

        // Idle 2: Authoritative interval wage (30m @ NPR 1,000/h = NPR 500) -> Allocated Authoritative Idle!
        ctx.WorkerIdleIntervalRecords.Add(WorkerIdleIntervalRecord.Create(
            workerId, npFacId, "Outbound", day.AddHours(9).AddMinutes(15), day.AddHours(9).AddMinutes(45),
            LaborIdleTimeReason.EquipmentUnavailable, true, "auth idle", hourlyWageRate: 1000m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeIntervalWage"));

        // Idle 3: Unpriced non-break idle between logNpr (09:00, NPR 1000) and logUsd (14:00, USD 20) -> BOUNDARY-SPANNING CONFLICT -> MUST be excluded as Ambiguous!
        ctx.WorkerIdleIntervalRecords.Add(WorkerIdleIntervalRecord.Create(
            workerId, npFacId, "Outbound", day.AddHours(10), day.AddHours(11),
            LaborIdleTimeReason.SystemDowntime, true, "ambiguous between NPR and USD"));

        // Idle 4: Unpriced non-break idle for worker2 with ONLY one USD $30/h task 1h earlier -> Bounded EstimatedWorkerNearestTask12h (1h = USD 30)!
        var worker2Id = Guid.NewGuid();
        ctx.WorkerTaskExecutionLogs.Add(WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, worker2Id, npFacId, "Outbound",
            10, 1, 0, 0, day.AddHours(8), day.AddHours(9), 3600m,
            hourlyWageRate: 30m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage"));
        ctx.WorkerIdleIntervalRecords.Add(WorkerIdleIntervalRecord.Create(
            worker2Id, npFacId, "Outbound", day.AddHours(10), day.AddHours(11),
            LaborIdleTimeReason.WaitingForTask, true, "valid 12h estimate"));

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var ov = await svc.GetProfitabilityOverviewAsync(day, day, npFacId);

        Assert.Equal(2, ov.CurrencyPartitions.Count);

        var npr = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "NPR");
        Assert.Equal(1500.00m, npr.AllocatedSharedCost); // 1,000 task + 500 authoritative idle; ScheduledBreak excluded!
        Assert.Null(npr.EstimatedIdleLaborCost); // Ambiguous idle excluded!

        var usd = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "USD");
        Assert.Equal(50.00m, usd.AllocatedSharedCost); // 20 (worker1) + 30 (worker2)
        Assert.Equal(30.00m, usd.EstimatedIdleLaborCost); // worker2 bounded 12h estimate kept separate!
    }

    [Fact]
    public async Task P755_F03_DailyGrainAllocation_IncompatibleUoms_NoInvoiceFallback_MinorUnits_ClientPrivacy_AndDateRangeInvariance()
    {
        var (dbName, _, usFacId, _, clientAId, clientBId, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day1 = new DateTime(2026, 6, 12, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc);
        var bpId = Guid.NewGuid();

        // Day 1: Incompatible UOMs (Client A = 100 UNIT, Client B = 2 PALLET) -> MUST use NormalizedBillableActivityCount (1 vs 1 -> 50/50 split!), NOT 100 vs 2!
        // Also Client B has an invalid Quantity=0 activity -> MUST NOT substitute 1!
        ctx.BillableActivities.AddRange(
            BillableActivity.Create(clientAId, usFacId, BillableActivityType.PickUnit, "Order", Guid.NewGuid(), "O1", 100m, "UNIT", day1.AddHours(10), "d1-a", "units"),
            BillableActivity.Create(clientBId, usFacId, BillableActivityType.StoragePalletDay, "Snap", Guid.NewGuid(), "S1", 2m, "PALLET", day1.AddHours(10), "d1-b", "pallets"),
            BillableActivity.Create(clientBId, usFacId, BillableActivityType.PickUnit, "Order", Guid.NewGuid(), "O2", 0m, "UNIT", day1.AddHours(11), "d1-zero", "zero qty ignored"));

        var logD1 = WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, Guid.NewGuid(), usFacId, "Outbound", 10, 1, 0, 0, day1.AddHours(8), day1.AddHours(9), 3600m, hourlyWageRate: 100m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage");
        // Day 2: Invoice exists but ZERO BillableActivities -> MUST NOT fall back to invoice count; 100% stays Unallocated!
        ctx.Invoices.Add(MakeIssuedInvoice(clientAId, usFacId, bpId, "INV-D2", day2, "USD", 500m, 0m));
        var logD2 = WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, Guid.NewGuid(), usFacId, "Outbound", 10, 1, 0, 0, day2.AddHours(8), day2.AddHours(9), 3600m, hourlyWageRate: 80m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage");
        ctx.WorkerTaskExecutionLogs.AddRange(logD1, logD2);

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);

        // Date-range invariance: Day1 alone + Day2 alone == Day1..Day2 together!
        var ctsD1 = await svc.GetCostToServeAnalysisAsync(day1, day1, usFacId);
        var ctsD2 = await svc.GetCostToServeAnalysisAsync(day2, day2, usFacId);
        var ctsBoth = await svc.GetCostToServeAnalysisAsync(day1, day2, usFacId);

        var pD1 = Assert.Single(ctsD1.AllocationPools);
        Assert.Equal("NormalizedBillableActivityCount", pD1.DriverUnit);
        Assert.Equal(2m, pD1.AllocationDenominator);
        Assert.Equal(50.00m, pD1.ClientAllocations.Single(l => l.ClientId == clientAId).AssignedAmount);
        Assert.Equal(50.00m, pD1.ClientAllocations.Single(l => l.ClientId == clientBId).AssignedAmount);
        Assert.Equal(0.00m, pD1.ConservationResidual);

        var pD2 = Assert.Single(ctsD2.AllocationPools);
        Assert.Equal(0.00m, pD2.TotalAllocatedAmount);
        Assert.Equal(80.00m, pD2.UnallocatedAmount); // No invoice-count fallback!
        Assert.True(pD2.IsConservationVerified);

        // Multi-day report preserves EXACT same daily pools (no pooling across days!)
        Assert.Equal(2, ctsBoth.AllocationPools.Count);
        Assert.Equal(50.00m, ctsBoth.AllocationPools[0].ClientAllocations.Single(l => l.ClientId == clientAId).AssignedAmount);
        Assert.Equal(80.00m, ctsBoth.AllocationPools[1].UnallocatedAmount);

        // Client-filtered privacy: filtering to Client A preserves Client A's exact $50 share AND does NOT expose Client B!
        var ctsClientA = await svc.GetCostToServeAnalysisAsync(day1, day2, usFacId, clientAId);
        var pClientA = Assert.Single(ctsClientA.AllocationPools);
        var onlyLine = Assert.Single(pClientA.ClientAllocations);
        Assert.Equal(clientAId, onlyLine.ClientId);
        Assert.Equal(50.00m, onlyLine.AssignedAmount);

        // Currency MinorUnits precision (JPY = 0 decimal places): 100 JPY split across 2 equal clients -> 50 + 50 = 100, MinorUnits == 0!
        ctx.WorkerTaskExecutionLogs.Add(WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, Guid.NewGuid(), usFacId, "Outbound",
            10, 1, 0, 0, day1.AddHours(14), day1.AddHours(15), 3600m,
            hourlyWageRate: 101m, currencyCode: "JPY", wageProvenanceStatus: "AuthoritativeEventWage"));
        await ctx.SaveChangesAsync();

        var ctsJpy = await svc.GetCostToServeAnalysisAsync(day1, day1, usFacId);
        var jpyPool = ctsJpy.AllocationPools.Single(p => p.CurrencyCode == "JPY");
        Assert.Equal(0, jpyPool.CurrencyMinorUnits);
        Assert.Equal(101m, jpyPool.TotalPoolAmount);
        Assert.Equal(101m, jpyPool.TotalAllocatedAmount);
        Assert.Equal(0m, jpyPool.ConservationResidual);
        Assert.All(jpyPool.ClientAllocations, l => Assert.Equal(Math.Truncate(l.AssignedAmount), l.AssignedAmount));
    }

    [Fact]
    public async Task P755_F04_F05_UnifiedLiveVsPersistedParity_MultiCurrencySameClientDay_AndTruthfulPartialLabels()
    {
        var (dbName, npFacId, usFacId, _, clientAId, clientBId, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = DateTime.UtcNow.Date.AddDays(-2);
        var bpId = Guid.NewGuid();

        // SAME Client A on SAME Day at NP facility has BOTH NPR and USD invoices + costs!
        ctx.Invoices.AddRange(
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-DUAL-NPR", day, "NPR", 50000m, 6500m, category: InvoiceChargeCategory.Freight),
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-DUAL-USD", day, "USD", 1000m, 0m, category: InvoiceChargeCategory.Freight));

        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "NPL", CarrierServiceLevel.StandardGround, 20000m, 0m, 0m, "NPR", "dual-cc-np", day, status: CarrierCostStatus.Reconciled),
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "DHL", CarrierServiceLevel.StandardGround, 400m, 0m, 0m, "USD", "dual-cc-us", day, status: CarrierCostStatus.Reconciled));

        // Facility B sentinel partition MUST remain untouched when recalculating NP facility
        var facBPart = DailyClientProfitabilityPartition.Create(clientBId, usFacId, day, "USD", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        facBPart.NetOperatingRevenue = 9999m;
        ctx.DailyClientProfitabilityPartitions.Add(facBPart);

        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);

        // Future date rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RecalculateProfitabilityAsync(npFacId, day, DateTime.UtcNow.Date.AddDays(1)));

        // Recalculate twice -> idempotent, BOTH NPR & USD persisted in DailyClientProfitabilityPartitions!
        var r1 = await svc.RecalculateProfitabilityAsync(npFacId, day, day);
        var r2 = await svc.RecalculateProfitabilityAsync(npFacId, day, day);
        Assert.Equal(2, r1.CurrencyPartitionsRebuilt);
        Assert.Equal(2, r2.CurrencyPartitionsRebuilt);

        var liveOv = await svc.GetProfitabilityOverviewAsync(day, day, npFacId);
        var liveClients = await svc.GetClientServiceProfitabilityAsync(day, day, npFacId);
        var persistedParts = await ctx.DailyClientProfitabilityPartitions
            .Where(p => p.FacilityId == npFacId && p.DateUtc == day)
            .OrderBy(p => p.CurrencyCode)
            .ToListAsync();

        Assert.Equal(2, persistedParts.Count);
        Assert.Equal(["NPR", "USD"], persistedParts.Select(p => p.CurrencyCode).ToArray());

        // 100% live-vs-persisted parity for BOTH currencies!
        foreach (var p in persistedParts)
        {
            var liveP = liveOv.CurrencyPartitions.Single(x => x.CurrencyCode == p.CurrencyCode);
            Assert.Equal(liveP.OperatingRevenue, p.NetOperatingRevenue);
            Assert.Equal(liveP.TotalAuthoritativeCost, p.TotalAuthoritativeCost);
            Assert.Equal(liveP.AuthoritativeContribution, p.AuthoritativeContribution);
            Assert.Equal(liveP.PartialContributionMarginPercent, p.PartialContributionMarginPercent);
            Assert.Null(liveP.AuthoritativeContributionMarginPercent); // Withheld until full overhead GL exists
        }

        // P755-F04: Truthful partial labels (NEVER guaranteed "Profitable"!)
        Assert.Equal("Partial Operational Contribution", liveOv.MetricLabel);
        Assert.Equal(0, liveOv.ProfitableClientSegmentsCount);
        Assert.Equal(2, liveOv.PartialPositiveClientSegmentsCount);
        Assert.All(liveClients.CurrencyGroups.SelectMany(g => g.Clients), c =>
            Assert.Equal("PartialPositiveContribution", c.SegmentClassification));

        // Facility B completely untouched
        var facBAfter = await ctx.DailyClientProfitabilityPartitions.SingleAsync(p => p.FacilityId == usFacId);
        Assert.Equal(9999m, facBAfter.NetOperatingRevenue);
    }

    [Fact]
    public async Task P755_F06_MultiCountryNativePartitions_ApprovedFx_MissingFx_ReportingMode_AndEmptyCurrencyMasterFailClosed()
    {
        var (dbName, npFacId, usFacId, deFacId, clientAId, clientBId, clientCId) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc);
        var bpId = Guid.NewGuid();

        ctx.Invoices.AddRange(
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-MC-NP", day, "NPR", 135000m, 17550m),
            MakeIssuedInvoice(clientBId, usFacId, bpId, "INV-MC-US", day, "USD", 2000m, 0m),
            MakeIssuedInvoice(clientCId, deFacId, bpId, "INV-MC-DE", day, "EUR", 1500m, 285m));

        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "NPL", CarrierServiceLevel.StandardGround, 35000m, 0m, 0m, "NPR", "mc-np", day, status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientBId, usFacId, Guid.NewGuid(), "UPS", CarrierServiceLevel.StandardGround, 500m, 0m, 0m, "USD", "mc-us", day, status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientCId, deFacId, Guid.NewGuid(), "DHL", CarrierServiceLevel.StandardGround, 400m, 0m, 0m, "EUR", "mc-de", day, status: CarrierCostStatus.Invoiced));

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
        var ov = await svc.GetProfitabilityOverviewAsync(day, day, facilityId: null, clientId: null, requestedReportingCurrency: "USD", asOfUtc: day.AddHours(12));

        Assert.Equal("CurrentStatePeriodWithFxValuationAsOf", ov.ReportingMode);
        Assert.Equal(day.AddHours(12), ov.FxValuationAsOfUtc);
        Assert.True(ov.IsMixedCurrency);
        Assert.Equal(3, ov.CurrencyPartitions.Count);

        var npr = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "NPR");
        Assert.Equal("ConvertedApprovedFx", npr.FxStatus);
        Assert.Equal(750.00m, npr.ConvertedAuthoritativeContribution);

        var eur = ov.CurrencyPartitions.Single(p => p.CurrencyCode == "EUR");
        Assert.Equal("FxUnavailable", eur.FxStatus);
        Assert.Null(eur.ConvertedAuthoritativeContribution);

        using var emptyCtx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            $"Phase755_EmptyCurr_{Guid.NewGuid():N}");
        var emptySvc = new ProfitabilityAnalyticsService(emptyCtx);
        await Assert.ThrowsAsync<ValidationException>(() =>
            emptySvc.GetProfitabilityOverviewAsync(day, day, requestedReportingCurrency: "USD"));
    }
}
