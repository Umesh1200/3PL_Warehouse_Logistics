using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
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

        // P755-F03-R01: Seed authoritative ClientFacilityAccess relationships (no empty-registry fallback!)
        var effDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ctx.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = clientA.Id, FacilityId = npFac.Id, EffectiveDate = effDate, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientB.Id, FacilityId = npFac.Id, EffectiveDate = effDate, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientA.Id, FacilityId = usFac.Id, EffectiveDate = effDate, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientB.Id, FacilityId = usFac.Id, EffectiveDate = effDate, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientC.Id, FacilityId = deFac.Id, EffectiveDate = effDate, Status = FacilityAccessStatus.Active });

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

    [Fact]
    public async Task P755_F02_R01_CrossPeriodCarrierLifecycleReplacement_AndAdjustmentDeduplication()
    {
        var (dbName, npFacId, _, _, clientAId, _, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day1 = DateTime.UtcNow.Date.AddDays(-5);
        var day2 = DateTime.UtcNow.Date.AddDays(-4);

        // Same underlying shipment charge: Day 1 ActualConfirmed NPR 28,000 -> Day 2 Reconciled NPR 30,000!
        var shpCross = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, npFacId, shpCross, "NPL", CarrierServiceLevel.StandardGround, 28000m, 0m, 0m, "NPR", "cp-act", day1.AddHours(10), status: CarrierCostStatus.ActualConfirmed),
            CarrierCostRecord.Create(clientAId, npFacId, shpCross, "NPL", CarrierServiceLevel.StandardGround, 30000m, 0m, 0m, "NPR", "cp-rec", day2.AddHours(10), status: CarrierCostStatus.Reconciled));

        // Shipment with adjustment NOT yet incorporated into TotalCarrierCost (10,000 + 2,500 delta = 12,500)
        var shpAdjUninc = Guid.NewGuid();
        var recUninc = CarrierCostRecord.Create(clientAId, npFacId, shpAdjUninc, "NPL", CarrierServiceLevel.StandardGround, 10000m, 0m, 0m, "NPR", "adj-uninc", day2.AddHours(11), status: CarrierCostStatus.Reconciled);
        recUninc.Adjustments.Add(CarrierCostAdjustment.Create(clientAId, npFacId, recUninc.Id, CarrierCostAdjustmentType.WeightDiscrepancy, "CINV-1", 10000m, 12500m, 0m, "NPR", "reweigh", "adj-k1", day2.AddHours(12)));

        // Shipment with adjustment ALREADY incorporated into TotalCarrierCost (TotalCarrierCost == AdjustedCarrierCost == 15,000 -> must NOT double-add +3,000!)
        var shpAdjInc = Guid.NewGuid();
        var recInc = CarrierCostRecord.Create(clientAId, npFacId, shpAdjInc, "NPL", CarrierServiceLevel.StandardGround, 15000m, 0m, 0m, "NPR", "adj-inc", day2.AddHours(13), status: CarrierCostStatus.Reconciled);
        recInc.Adjustments.Add(CarrierCostAdjustment.Create(clientAId, npFacId, recInc.Id, CarrierCostAdjustmentType.WeightDiscrepancy, "CINV-2", 12000m, 15000m, 0m, "NPR", "already applied", "adj-k2", day2.AddHours(14)));

        ctx.CarrierCostRecords.AddRange(recUninc, recInc);
        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);

        // Day 1 alone: superseded by Day 2 Reconciled -> ZERO NPR cost on Day 1!
        var ovD1 = await svc.GetProfitabilityOverviewAsync(day1, day1, npFacId);
        Assert.Empty(ovD1.CurrencyPartitions);

        // Day 2 alone: 30,000 (cross-period Reconciled winner) + 12,500 (unincorporated adj) + 15,000 (already incorporated adj) = 57,500!
        var ovD2 = await svc.GetProfitabilityOverviewAsync(day2, day2, npFacId);
        Assert.Equal(57500m, Assert.Single(ovD2.CurrencyPartitions).DirectTransportationCost);

        // Combined Day 1..Day 2: EXACT SAME 57,500 (zero double-counting of Day 1 28,000!)
        var ovBoth = await svc.GetProfitabilityOverviewAsync(day1, day2, npFacId);
        Assert.Equal(57500m, Assert.Single(ovBoth.CurrencyPartitions).DirectTransportationCost);

        // Separate & combined persisted recalculation produce exact same persisted total (57,500)
        await svc.RecalculateProfitabilityAsync(npFacId, day1, day1);
        await svc.RecalculateProfitabilityAsync(npFacId, day2, day2);
        var sumAfterSeparate = await ctx.DailyClientProfitabilityPartitions.Where(p => p.FacilityId == npFacId).SumAsync(p => p.DirectTransportationCost);
        Assert.Equal(57500m, sumAfterSeparate);

        await svc.RecalculateProfitabilityAsync(npFacId, day1, day2);
        var sumAfterCombined = await ctx.DailyClientProfitabilityPartitions.Where(p => p.FacilityId == npFacId).SumAsync(p => p.DirectTransportationCost);
        Assert.Equal(57500m, sumAfterCombined);
    }

    [Fact]
    public async Task P755_F03_R01_FailClosedAllocationOwnership_EmptyRegistry_PreGrant_PostRevocation_ValidHistorical_AndPolicyAuthority()
    {
        var dbName = $"Phase755_F03R01_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        ctx.Currencies.Add(CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2));
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F03R01", Name = "F03R01 Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-F03R01", CompanyName = "Access Test Client", Status = ClientStatus.Active };
        ctx.Facilities.Add(fac);
        ctx.Clients.Add(cli);

        var dayPre = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var dayValid = new DateTime(2026, 6, 5, 0, 0, 0, DateTimeKind.Utc);
        var dayPost = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);

        ctx.BillableActivities.AddRange(
            BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O-PRE", 10m, "LINE", dayPre.AddHours(9), "k-pre", "pre"),
            BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O-VAL", 10m, "LINE", dayValid.AddHours(9), "k-val", "valid"),
            BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.PickLine, "Order", Guid.NewGuid(), "O-POST", 10m, "LINE", dayPost.AddHours(9), "k-post", "post"));

        ctx.WorkerTaskExecutionLogs.AddRange(
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, Guid.NewGuid(), fac.Id, "Outbound", 10, 1, 0, 0, dayPre.AddHours(8), dayPre.AddHours(9), 3600m, 100m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, Guid.NewGuid(), fac.Id, "Outbound", 10, 1, 0, 0, dayValid.AddHours(8), dayValid.AddHours(9), 3600m, 100m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, Guid.NewGuid(), fac.Id, "Outbound", 10, 1, 0, 0, dayPost.AddHours(8), dayPost.AddHours(9), 3600m, 100m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeEventWage"));
        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);

        // 1. EMPTY ClientFacilityAccess registry -> FAIL CLOSED! 100% remains Unallocated!
        var ctsEmpty = await svc.GetCostToServeAnalysisAsync(dayValid, dayValid, fac.Id);
        var pEmpty = Assert.Single(ctsEmpty.AllocationPools);
        Assert.Equal("BuiltInAnalyticalConvention", pEmpty.PolicyAuthority);
        Assert.Null(pEmpty.PolicyEffectiveFromUtc);
        Assert.Equal("UnallocatedNoAuthorizedDriver", pEmpty.DriverBasis);
        Assert.Equal(0m, pEmpty.TotalAllocatedAmount);
        Assert.Equal(100m, pEmpty.UnallocatedAmount);
        Assert.True(pEmpty.IsConservationVerified);

        // 2. Grant historical access strictly from June 3 to June 8 (revoked June 8):
        //    - June 1 (pre-grant) -> Unallocated!
        //    - June 5 (valid historical before revocation) -> Allocated ($100)!
        //    - June 10 (post-revocation) -> Unallocated!
        ctx.ClientFacilityAccesses.Add(new ClientFacilityAccess
        {
            ClientId = cli.Id,
            FacilityId = fac.Id,
            EffectiveDate = new DateTime(2026, 6, 3, 0, 0, 0, DateTimeKind.Utc),
            Status = FacilityAccessStatus.Revoked,
            RevokedAtUtc = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc)
        });
        await ctx.SaveChangesAsync();

        var ctsAll = await svc.GetCostToServeAnalysisAsync(dayPre, dayPost, fac.Id);
        Assert.Equal(3, ctsAll.AllocationPools.Count);
        Assert.Equal(100m, ctsAll.AllocationPools[0].UnallocatedAmount); // Pre-grant rejected
        Assert.Equal(100m, ctsAll.AllocationPools[1].TotalAllocatedAmount); // Valid historical allocated!
        Assert.Equal("HomogeneousActivityUom", ctsAll.AllocationPools[1].DriverBasis);
        Assert.Equal(100m, ctsAll.AllocationPools[2].UnallocatedAmount); // Post-revocation rejected
    }

    [Fact]
    public async Task P755_F05_R01_CanonicalDownstreamConsumption_ThreeCurrenciesSameClientDay_AndControlTowerGuard()
    {
        var (dbName, npFacId, _, _, clientAId, _, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = DateTime.UtcNow.Date.AddDays(-2);
        var bpId = Guid.NewGuid();

        // Same client/facility/day with NPR, USD, AND EUR!
        ctx.Invoices.AddRange(
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-3C-NPR", day, "NPR", 50000m, 0m, category: InvoiceChargeCategory.Freight),
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-3C-USD", day, "USD", 1000m, 0m, category: InvoiceChargeCategory.Freight),
            MakeIssuedInvoice(clientAId, npFacId, bpId, "INV-3C-EUR", day, "EUR", 800m, 0m, category: InvoiceChargeCategory.Freight));
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "NPL", CarrierServiceLevel.StandardGround, 20000m, 0m, 0m, "NPR", "3c-np", day, status: CarrierCostStatus.Reconciled),
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "UPS", CarrierServiceLevel.StandardGround, 300m, 0m, 0m, "USD", "3c-us", day, status: CarrierCostStatus.Reconciled),
            CarrierCostRecord.Create(clientAId, npFacId, Guid.NewGuid(), "DHL", CarrierServiceLevel.StandardGround, 200m, 0m, 0m, "EUR", "3c-eu", day, status: CarrierCostStatus.Reconciled));
        await ctx.SaveChangesAsync();

        var svc = new ProfitabilityAnalyticsService(ctx);
        var recalc = await svc.RecalculateProfitabilityAsync(npFacId, day, day);

        // All 3 canonical partitions persisted; ZERO misleading single-currency legacy summary fabricated for mixed-currency day!
        Assert.Equal(3, recalc.CurrencyPartitionsRebuilt);
        Assert.Equal(0, recalc.DailySummariesRebuilt);
        Assert.Empty(await ctx.DailyClientProfitabilitySummaries.Where(d => d.FacilityId == npFacId && d.DateUtc == day).ToListAsync());

        // Downstream AnalyticsQueryService.GetClientProfitabilityAsync reads canonical partitions -> returns ALL 3 currencies!
        var querySvc = new AnalyticsQueryService(ctx, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] }, NullLogger<AnalyticsQueryService>.Instance);
        var clientProf = await querySvc.GetClientProfitabilityAsync(clientAId, day, day, npFacId);
        Assert.Equal(3, clientProf.Count);
        Assert.Equal(["EUR", "NPR", "USD"], clientProf.Select(c => c.Currency).OrderBy(c => c).ToArray());

        // Control Tower MUST NOT sum raw NPR + USD + EUR into a single scalar TotalBilledRevenue!
        // P755-F05-R01-T01: Explicitly exposes UnavailableMixedCurrency with null authoritative totals + native partitions!
        var ct = await querySvc.GetControlTowerSummaryAsync(npFacId, day);
        Assert.Equal(0m, ct.TotalBilledRevenueToday);
        Assert.Equal(0m, ct.NetFreightMarginToday);
        Assert.Equal("UnavailableMixedCurrency", ct.FinancialValuationStatus);
        Assert.Null(ct.FinancialCurrencyCode);
        Assert.Null(ct.AuthoritativeBilledRevenueToday);
        Assert.Null(ct.AuthoritativeNetFreightMarginToday);
        Assert.Equal(3, ct.FinancialCurrencyPartitions.Count);
        Assert.Equal(["EUR", "NPR", "USD"], ct.FinancialCurrencyPartitions.Select(p => p.CurrencyCode).ToArray());
        Assert.Equal(50000m, ct.FinancialCurrencyPartitions.Single(p => p.CurrencyCode == "NPR").NetOperatingRevenue);
        Assert.Equal(30000m, ct.FinancialCurrencyPartitions.Single(p => p.CurrencyCode == "NPR").AuthoritativeFreightMargin);
    }

    [Fact]
    public async Task P755_F05_R01_T01_DownstreamFinancialAvailability_DistinguishesBreakEvenUnavailablePartialNegativeAndLegacy()
    {
        var (dbName, npFacId, _, _, clientAId, _, _) = await SeedMultiCountryProfitabilityEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day1 = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc);
        var day3 = new DateTime(2026, 7, 3, 0, 0, 0, DateTimeKind.Utc);
        var day4 = new DateTime(2026, 7, 4, 0, 0, 0, DateTimeKind.Utc);
        var day5 = new DateTime(2026, 7, 5, 0, 0, 0, DateTimeKind.Utc);
        var legacyOnlyDay = new DateTime(2026, 7, 10, 0, 0, 0, DateTimeKind.Utc);

        // Day 1: Single-currency NPR actual break-even (Revenue = 10,000, Cost = 10,000 -> AuthoritativeContribution = 0m, Margin = 0%)
        var pBreakEven = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day1, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        pBreakEven.HasRevenueEvidence = true;
        pBreakEven.HasAuthoritativeCostEvidence = true;
        pBreakEven.FreightRevenue = 10000m;
        pBreakEven.NetOperatingRevenue = 10000m;
        pBreakEven.DirectTransportationCost = 10000m;
        pBreakEven.TotalAuthoritativeCost = 10000m;
        pBreakEven.AuthoritativeContribution = 0m;
        pBreakEven.PartialContributionMarginPercent = 0m;
        pBreakEven.ValuationCompletenessStatus = "PartialContribution";

        // Day 2: Revenue present (NPR 5,000), NO authoritative cost evidence -> Contribution & Margin MUST be NULL (Unavailable!)
        var pNoCost = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day2, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        pNoCost.HasRevenueEvidence = true;
        pNoCost.HasAuthoritativeCostEvidence = false;
        pNoCost.StorageRevenue = 5000m;
        pNoCost.NetOperatingRevenue = 5000m;
        pNoCost.AuthoritativeContribution = null;
        pNoCost.PartialContributionMarginPercent = null;
        pNoCost.ValuationCompletenessStatus = "IncompleteNoCostEvidence";

        // Day 3: Missing revenue (HasRevenueEvidence = false) -> UnavailableNoRevenue, Freight margin NULL
        var pNoRev = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day3, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        pNoRev.HasRevenueEvidence = false;
        pNoRev.HasAuthoritativeCostEvidence = true;
        pNoRev.AllocatedAuthoritativeLaborCost = 1200m;
        pNoRev.TotalAuthoritativeCost = 1200m;
        pNoRev.AuthoritativeContribution = null;
        pNoRev.PartialContributionMarginPercent = null;
        pNoRev.ValuationCompletenessStatus = "UnavailableNoRevenue";

        // Day 4: Negative net billed revenue (NPR -4,000) with authoritative cost (1,000) -> Contribution = -5,000, Margin NULL!
        var pNegRev = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day4, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
        pNegRev.HasRevenueEvidence = true;
        pNegRev.HasAuthoritativeCostEvidence = true;
        pNegRev.NetOperatingRevenue = -4000m;
        pNegRev.DirectTransportationCost = 1000m;
        pNegRev.TotalAuthoritativeCost = 1000m;
        pNegRev.AuthoritativeContribution = -5000m;
        pNegRev.PartialContributionMarginPercent = null;
        pNegRev.ValuationCompletenessStatus = "NegativeNetRevenue";

        // Day 5: Legacy-only summary inside [day1..day5] to trigger explicit CanonicalPartialCoverage!
        var legacyDay5 = DailyClientProfitabilitySummary.Create(clientAId, day5, TimeGrain.Daily, npFacId, "NPR");
        legacyDay5.BilledStorageRevenue = 3000m;
        legacyDay5.TotalBilledRevenue = 3000m;
        legacyDay5.NetCommercialMargin = 3000m;

        // Legacy-only reporting window on July 10 (no canonical partitions at all)
        var legacyOnly = DailyClientProfitabilitySummary.Create(clientAId, legacyOnlyDay, TimeGrain.Daily, npFacId, "USD");
        legacyOnly.BilledFreightRevenue = 2000m;
        legacyOnly.TotalBilledRevenue = 2000m;
        legacyOnly.CarrierFreightCost = 1200m;
        legacyOnly.NetFreightMargin = 800m;
        legacyOnly.FreightMarginPercent = 40m;
        legacyOnly.NetCommercialMargin = 800m;
        legacyOnly.CommercialMarginPercent = 40m;

        var legacyOnlyAgg = DailyClientProfitabilitySummary.Create(clientAId, legacyOnlyDay, TimeGrain.Daily, null, "USD");
        legacyOnlyAgg.BilledFreightRevenue = 2000m;
        legacyOnlyAgg.TotalBilledRevenue = 2000m;
        legacyOnlyAgg.CarrierFreightCost = 1200m;
        legacyOnlyAgg.NetFreightMargin = 800m;

        ctx.DailyClientProfitabilityPartitions.AddRange(pBreakEven, pNoCost, pNoRev, pNegRev);
        ctx.DailyClientProfitabilitySummaries.AddRange(legacyDay5, legacyOnly, legacyOnlyAgg);
        await ctx.SaveChangesAsync();

        var superUser = new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        var querySvc = new AnalyticsQueryService(ctx, superUser, NullLogger<AnalyticsQueryService>.Instance);

        // 1. GetClientProfitabilityAsync over [day1..day5] -> CanonicalPartialCoverage (Day 5 is legacy-only!)
        var rows = await querySvc.GetClientProfitabilityAsync(clientAId, day1, day5, npFacId);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal("CanonicalPartition", r.DataSourceBasis);
            Assert.Equal("CanonicalPartialCoverage", r.CoverageStatus);
            Assert.True(r.HasPartialCanonicalDateCoverage);
        });

        // Day 1: Actual zero break-even -> IsContributionAvailable = true, AuthoritativeContribution = 0m, Margin = 0%
        var r1 = rows.Single(r => r.DateUtc == day1);
        Assert.True(r1.IsContributionAvailable);
        Assert.True(r1.IsMarginAvailable);
        Assert.Equal(0m, r1.AuthoritativeContribution);
        Assert.Equal(0m, r1.AuthoritativeContributionMarginPercent);
        Assert.Equal(0m, r1.AuthoritativeFreightMargin);

        // Day 2: Unavailable contribution (no cost evidence) -> AuthoritativeContribution = NULL, IsContributionAvailable = false, FreightMargin = NULL!
        var r2 = rows.Single(r => r.DateUtc == day2);
        Assert.False(r2.IsContributionAvailable);
        Assert.False(r2.IsMarginAvailable);
        Assert.Null(r2.AuthoritativeContribution);
        Assert.Null(r2.AuthoritativeContributionMarginPercent);
        Assert.Null(r2.AuthoritativeFreightMargin);
        Assert.Equal("IncompleteNoCostEvidence", r2.ValuationCompletenessStatus);

        // Day 3: Missing revenue -> UnavailableNoRevenue, AuthoritativeContribution = NULL, AuthoritativeFreightMargin = NULL
        var r3 = rows.Single(r => r.DateUtc == day3);
        Assert.False(r3.HasAuthoritativeRevenueEvidence);
        Assert.False(r3.IsContributionAvailable);
        Assert.Null(r3.AuthoritativeContribution);
        Assert.Null(r3.AuthoritativeFreightMargin);
        Assert.Equal("UnavailableNoRevenue", r3.ValuationCompletenessStatus);

        // Day 4: Negative net revenue -> TotalBilledRevenue = -4000m, AuthoritativeContribution = -5000m, Margin = NULL!
        var r4 = rows.Single(r => r.DateUtc == day4);
        Assert.Equal(-4000m, r4.TotalBilledRevenue);
        Assert.True(r4.IsContributionAvailable);
        Assert.Equal(-5000m, r4.AuthoritativeContribution);
        Assert.False(r4.IsMarginAvailable);
        Assert.Null(r4.AuthoritativeContributionMarginPercent);
        Assert.Equal("NegativeNetRevenue", r4.ValuationCompletenessStatus);

        // 2. Single-currency Control Tower on Day 1 (break-even NPR) vs Day 2 (no freight evidence -> AuthoritativeNetFreightMarginToday = NULL)
        var ctDay1 = await querySvc.GetControlTowerSummaryAsync(npFacId, day1);
        Assert.Equal("AvailableSingleCurrency", ctDay1.FinancialValuationStatus);
        Assert.Equal("NPR", ctDay1.FinancialCurrencyCode);
        Assert.Equal(10000m, ctDay1.AuthoritativeBilledRevenueToday);
        Assert.Equal(0m, ctDay1.AuthoritativeNetFreightMarginToday);

        var ctDay2 = await querySvc.GetControlTowerSummaryAsync(npFacId, day2);
        Assert.Equal("AvailableSingleCurrency", ctDay2.FinancialValuationStatus);
        Assert.Equal(5000m, ctDay2.AuthoritativeBilledRevenueToday);
        Assert.Null(ctDay2.AuthoritativeNetFreightMarginToday);

        // 3. Legacy-only reporting period (July 10) -> explicit LegacyFallback / LegacySingleCurrency
        var legacyRows = await querySvc.GetClientProfitabilityAsync(clientAId, legacyOnlyDay, legacyOnlyDay, npFacId);
        var lRow = Assert.Single(legacyRows);
        Assert.Equal("LegacySummary", lRow.DataSourceBasis);
        Assert.Equal("LegacyFallback", lRow.CoverageStatus);
        Assert.False(lRow.HasPartialCanonicalDateCoverage);
        Assert.Equal(2000m, lRow.TotalBilledRevenue);
        Assert.Equal(800m, lRow.AuthoritativeFreightMargin);

        var ctLegacy = await querySvc.GetControlTowerSummaryAsync(null, legacyOnlyDay);
        Assert.Equal("LegacySingleCurrency", ctLegacy.FinancialValuationStatus);
        Assert.Equal("USD", ctLegacy.FinancialCurrencyCode);
        Assert.Equal(2000m, ctLegacy.AuthoritativeBilledRevenueToday);
        Assert.Equal(800m, ctLegacy.AuthoritativeNetFreightMarginToday);

        // 4. ProfitabilityIntelligenceService.GetReportAsync:
        //    - Multi-day group [day1..day2] has 1 costed day + 1 uncosted day -> NEVER treats Any(HasAuthoritativeCostEvidence) as complete!
        //    - Also detects uncovered legacy Day 5 when queried over [day1..day5]!
        var intelSvc = new ProfitabilityIntelligenceService(ctx, AnalyticsTestAuthHelper.CreateTransportAuth(ctx, superUser));

        var reportPartialCost = await intelSvc.GetReportAsync(day1, day2, clientAId, npFacId);
        Assert.Equal("CanonicalComplete", reportPartialCost.DataSourceBasis);
        Assert.False(reportPartialCost.HasPartialCanonicalDateCoverage);
        var cPartial = Assert.Single(reportPartialCost.Current);
        Assert.False(cPartial.HasCompleteAuthoritativeCostCoverage);
        Assert.Equal(1, cPartial.AuthoritativeCostCoveredDays);
        Assert.False(cPartial.IsContributionAvailable);
        Assert.False(cPartial.IsMarginAvailable);
        Assert.Null(cPartial.AuthoritativeContribution);
        Assert.Null(cPartial.ContributionPercent);
        Assert.Equal("IncompletePartialCostCoverage", cPartial.ValuationCompletenessStatus);
        Assert.Null(Assert.Single(reportPartialCost.Comparisons).ContributionDelta);

        var reportPartialDates = await intelSvc.GetReportAsync(day1, day5, clientAId, npFacId);
        Assert.Equal("CanonicalPartialCoverage", reportPartialDates.DataSourceBasis);
        Assert.True(reportPartialDates.HasPartialCanonicalDateCoverage);
        Assert.Equal(4, reportPartialDates.CanonicalCoveredDaysCount);
        Assert.Equal(1, reportPartialDates.LegacyOnlyUncoveredDaysCount);

        var reportBreakEvenOnly = await intelSvc.GetReportAsync(day1, day1, clientAId, npFacId);
        var cBreakEven = Assert.Single(reportBreakEvenOnly.Current);
        Assert.True(cBreakEven.HasCompleteAuthoritativeCostCoverage);
        Assert.True(cBreakEven.IsContributionAvailable);
        Assert.True(cBreakEven.IsMarginAvailable);
        Assert.Equal(0m, cBreakEven.AuthoritativeContribution);
        Assert.Equal(0m, cBreakEven.ContributionPercent);

        var reportLegacyOnly = await intelSvc.GetReportAsync(legacyOnlyDay, legacyOnlyDay, clientAId, npFacId);
        Assert.Equal("LegacySummaryFallback", reportLegacyOnly.DataSourceBasis);
        Assert.Equal(800m, Assert.Single(reportLegacyOnly.Current).AuthoritativeContribution);
    }
}
