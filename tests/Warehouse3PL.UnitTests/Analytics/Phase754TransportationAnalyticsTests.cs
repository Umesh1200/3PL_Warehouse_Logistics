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
using Warehouse3PL.Infrastructure.Services.Reference;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Analytics;

public class Phase754TransportationAnalyticsTests
{
    private static async Task<(string DbName, Guid NpFacId, Guid UsFacId, Guid DeFacId, Guid ClientAId, Guid ClientBId)> SeedMultiCountryTransportEnvAsync()
    {
        var dbName = $"Phase754_Transport_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        ctx.Currencies.AddRange(
            CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "Rs", 2),
            CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2),
            CurrencyMaster.Create("EUR", "978", "Euro", "€", 2));

        var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-KTM-754", Name = "Kathmandu Transport Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
        var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NYC-754", Name = "New York Transport Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
        var deFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-BER-754", Name = "Berlin Transport Hub", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true };
        ctx.Facilities.AddRange(npFac, usFac, deFac);

        // Nepal: Saturday-only weekend!
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(npFac.Id, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday", new TimeSpan(9, 0, 0), new TimeSpan(17, 30, 0), new TimeSpan(16, 0, 0)));
        // US: Saturday,Sunday weekend
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(usFac.Id, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday,Sunday", new TimeSpan(8, 0, 0), new TimeSpan(17, 0, 0), new TimeSpan(16, 0, 0)));
        // Germany (third country): Saturday,Sunday weekend
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(deFac.Id, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday,Sunday", new TimeSpan(8, 0, 0), new TimeSpan(17, 0, 0), new TimeSpan(16, 0, 0)));

        var clientA = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-754-A", CompanyName = "Himalaya Retail", Status = ClientStatus.Active };
        var clientB = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-754-B", CompanyName = "Summit Exports", Status = ClientStatus.Active };
        ctx.Clients.AddRange(clientA, clientB);

        await ctx.SaveChangesAsync();
        return (dbName, npFac.Id, usFac.Id, deFac.Id, clientA.Id, clientB.Id);
    }

    [Fact]
    public async Task P754_MultiCountrySlaCalendar_NepalSaturdayOnly_UsDst_Germany_AndCarrierWideFallbackOrigin()
    {
        var (dbName, npFacId, usFacId, deFacId, _, _) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var calSvc = new WorkingCalendarService(ctx);

        // Carrier-wide Nepal SLA policy (OriginFacilityId == null!) -> inherits origin NP facility Saturday-only weekend via fallbackOriginFacilityId!
        // Friday 2026-06-05 10:00 Nepal (+05:45 = 04:15 UTC), before 17:00 cutoff, 1 business day:
        // Saturday 2026-06-06 is rest day -> Sunday 2026-06-07 IS a working day in Nepal!
        var npPolicy = CarrierContractualSlaPolicy.Create(
            "NPL-EXP", CarrierServiceLevel.StandardGround, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.BusinessDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: "UTC",
            originFacilityId: null, destinationCountry: "NP");
        var npEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            npPolicy, new DateTime(2026, 6, 5, 4, 15, 0, DateTimeKind.Utc), CancellationToken.None, fallbackOriginFacilityId: npFacId);
        var npTz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        Assert.Equal(new DateOnly(2026, 6, 7), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(npEdd, npTz)));

        // US EDT (UTC-4): Friday 2026-06-05 15:00 EDT (= 19:00 UTC), before 17:00 cutoff, 1 business day -> skips Sat & Sun -> Monday 2026-06-08!
        var usPolicy = CarrierContractualSlaPolicy.Create(
            "UPS", CarrierServiceLevel.StandardGround, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.BusinessDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: "America/New_York",
            originFacilityId: usFacId, destinationCountry: "US");
        var usEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            usPolicy, new DateTime(2026, 6, 5, 19, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        var usTz = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Assert.Equal(new DateOnly(2026, 6, 8), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(usEdd, usTz)));

        // Germany (Europe/Berlin, CEST UTC+2): Friday 2026-06-05 18:00 CEST (= 16:00 UTC) AFTER 17:00 cutoff -> rolls to Monday pickup -> 1 biz day = Tuesday 2026-06-09!
        var dePolicy = CarrierContractualSlaPolicy.Create(
            "DHL-DE", CarrierServiceLevel.SecondDayAir, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.BusinessDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: "Europe/Berlin",
            originFacilityId: deFacId, destinationCountry: "DE");
        var deEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            dePolicy, new DateTime(2026, 6, 5, 16, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        var deTz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.Equal(new DateOnly(2026, 6, 9), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(deEdd, deTz)));

        // CalendarDays service contract includes weekends (does NOT skip Sat/Sun!)
        var calDaysPolicy = CarrierContractualSlaPolicy.Create(
            "FEDEX-7D", CarrierServiceLevel.NextDayAir, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.CalendarDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: "America/New_York",
            originFacilityId: usFacId, destinationCountry: "US");
        var calDaysEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            calDaysPolicy, new DateTime(2026, 6, 5, 19, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 6, 6), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(calDaysEdd, usTz)));
    }

    [Fact]
    public async Task P754_OverviewKpis_ExactOtdrFadr_UnknownSlaExcluded_InvalidTransitExcluded_AndClientIsolation()
    {
        var (dbName, npFacId, _, _, clientA, clientB) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var t0 = new DateTime(2026, 6, 10, 4, 0, 0, DateTimeKind.Utc);

        // Client A: 3 delivered (1 on-time, 1 late, 1 unknown SLA policy!), 1 in-transit (MUST NOT count as delivered!)
        var s1 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-A1", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1");
        s1.RecordDeliveryAttempt(t0.AddDays(1), true);
        s1.RecordDelivery(t0.AddDays(1));

        var s2 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-A2", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1");
        s2.RecordDeliveryAttempt(t0.AddDays(2.5), false);
        s2.RecordDeliveryAttempt(t0.AddDays(3), true);
        s2.RecordDelivery(t0.AddDays(3));
        s2.RecordException(CanonicalDeliveryExceptionCategory.WeatherDisruption);

        // Unknown SLA outcome (no EDD) -> MUST NOT be counted as Late!
        var s3 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-A3", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, null, 0, "Default");
        s3.RecordDeliveryAttempt(t0.AddDays(2), true);
        s3.RecordDelivery(t0.AddDays(2));

        // In-transit (undelivered) -> MUST NOT be counted in Delivered or OTDR!
        var s4 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-A4", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1");

        // Client B: 1 delivered on-time -> MUST NOT leak into Client A query!
        var sB = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-B1", "NPL-EXP", CarrierServiceLevel.SecondDayAir, npFacId, clientB, t0, t0.AddDays(2), 2, "v1");
        sB.RecordDeliveryAttempt(t0.AddDays(1), true);
        sB.RecordDelivery(t0.AddDays(1));

        ctx.CarrierSlaComplianceRecords.AddRange(s1, s2, s3, s4, sB);
        await ctx.SaveChangesAsync();

        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));
        var svc = new TransportationIntelligenceService(ctx, proj);

        var ovA = await svc.GetTransportationOverviewAsync(t0.Date, t0.Date.AddDays(5), npFacId, clientA);
        Assert.Equal(4, ovA.DispatchedCount);
        Assert.Equal(3, ovA.DeliveredCount);
        Assert.Equal(1, ovA.InTransitCount);
        Assert.Equal(1, ovA.OnTimeCount);
        Assert.Equal(1, ovA.LateCount);
        Assert.Equal(1, ovA.UnknownSlaOutcomeCount);
        Assert.Equal(50.00m, ovA.OnTimeDeliveryRatePercent);       // 1 / (1 + 1) = 50% (unknown excluded!)
        Assert.Equal(66.67m, ovA.FirstAttemptDeliveryRatePercent); // 2 / 3 = 66.67%
        Assert.Equal(2.00m, ovA.MedianTransitDays);                // median of [1, 2, 3] = 2.0
        Assert.Equal(3, ovA.TransitSampleSize);
        Assert.False(ovA.IsStatisticallyReliable);                 // n = 3 < 30!

        // Client B sees ONLY its 1 shipment
        var ovB = await svc.GetTransportationOverviewAsync(t0.Date, t0.Date.AddDays(5), npFacId, clientB);
        Assert.Equal(1, ovB.DispatchedCount);
        Assert.Equal(100.00m, ovB.OnTimeDeliveryRatePercent);
    }

    [Fact]
    public async Task P754_MultiCurrencyFreight_NativePartitions_ApprovedFx_MissingFx_CurrencyMismatch_AndZeroVsMissing()
    {
        var (dbName, npFacId, _, _, clientA, _) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var t0 = new DateTime(2026, 6, 12, 6, 0, 0, DateTimeKind.Utc);

        // Seed VerifiedApproved USD -> NPR FX rate (1 USD = 135 NPR); NO EUR -> NPR FX rate!
        var fx = FxRateRecord.CreateDraft(
            "USD", "NPR", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), null,
            unitMultiplier: 1, buyRate: 134.5m, sellRate: 135.5m, midRate: 135.0m,
            sourceAuthority: FxRateSourceAuthority.NRB,
            bulletinVersion: "NRB-2026-06-01",
            publishedAtUtc: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        fx.Approve(Guid.NewGuid(), new DateTime(2026, 6, 1, 1, 0, 0, DateTimeKind.Utc), "Approved NRB rate");
        ctx.FxRateRecords.Add(fx);

        var shipNpr = Guid.NewGuid();
        var shipUsd = Guid.NewGuid();
        var shipEur = Guid.NewGuid();
        var shipMismatch = Guid.NewGuid();
        var shipZero = Guid.NewGuid();

        // 1. NPR shipment: expected 1000, actual reconciled 1100 (variance +100 NPR)
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientA, npFacId, shipNpr, "NPL-EXP", CarrierServiceLevel.StandardGround, 1000m, 0m, 0m, "NPR", "k-npr-est", t0, trackingNumber: "TRK-NPR", status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientA, npFacId, shipNpr, "NPL-EXP", CarrierServiceLevel.StandardGround, 1050m, 50m, 0m, "NPR", "k-npr-rec", t0.AddHours(1), trackingNumber: "TRK-NPR", status: CarrierCostStatus.Reconciled));

        // 2. USD shipment: actual 20 USD -> converts via VerifiedApproved FX (135) to 2700 NPR!
        ctx.CarrierCostRecords.Add(
            CarrierCostRecord.Create(clientA, npFacId, shipUsd, "UPS", CarrierServiceLevel.SecondDayAir, 20m, 0m, 0m, "USD", "k-usd-act", t0, trackingNumber: "TRK-USD", status: CarrierCostStatus.Invoiced));

        // 3. EUR shipment: actual 30 EUR -> NO approved EUR->NPR FX -> FxUnavailable!
        ctx.CarrierCostRecords.Add(
            CarrierCostRecord.Create(clientA, npFacId, shipEur, "DHL-DE", CarrierServiceLevel.SecondDayAir, 30m, 0m, 0m, "EUR", "k-eur-act", t0, trackingNumber: "TRK-EUR", status: CarrierCostStatus.Invoiced));

        // 4. Currency mismatch: expected NPR 500 vs actual USD 10 -> VarianceAmount MUST be null, HasCurrencyMismatch == true!
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientA, npFacId, shipMismatch, "NPL-EXP", CarrierServiceLevel.StandardGround, 500m, 0m, 0m, "NPR", "k-mm-est", t0, trackingNumber: "TRK-MM", status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientA, npFacId, shipMismatch, "NPL-EXP", CarrierServiceLevel.StandardGround, 10m, 0m, 0m, "USD", "k-mm-act", t0.AddHours(1), trackingNumber: "TRK-MM", status: CarrierCostStatus.Invoiced));

        // 5. Explicit zero charge (0.00 NPR) -> distinguished from missing cost!
        ctx.CarrierCostRecords.Add(
            CarrierCostRecord.Create(clientA, npFacId, shipZero, "NPL-EXP", CarrierServiceLevel.StandardGround, 0m, 0m, 0m, "NPR", "k-zero", t0, trackingNumber: "TRK-ZERO", status: CarrierCostStatus.Reconciled));

        await ctx.SaveChangesAsync();

        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));
        var svc = new TransportationIntelligenceService(ctx, proj);

        var summary = await svc.GetTransportationFreightSummaryAsync(t0.Date, t0.Date.AddDays(1), npFacId, null, requestedReportingCurrency: "NPR", asOfUtc: t0.AddHours(2));
        Assert.True(summary.IsMixedCurrency);
        Assert.Equal(3, summary.CurrencyPartitions.Count); // EUR, NPR, USD strictly partitioned!
        Assert.Equal(1, summary.CurrencyMismatchCount);
        Assert.Equal(1, summary.ShipmentsWithExplicitZeroCost);

        var nprPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "NPR");
        Assert.Equal(1000.00m, nprPart.ExpectedFreightCost);
        Assert.Equal(1100.00m, nprPart.ActualRecordedFreightCost);
        Assert.Equal(100.00m, nprPart.FreightVariance);
        Assert.Equal("SameCurrency", nprPart.FxStatus);

        var usdPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "USD");
        Assert.Equal(30.00m, usdPart.ActualRecordedFreightCost); // 20 + 10
        Assert.Equal("ConvertedApprovedFx", usdPart.FxStatus);
        Assert.Equal(135.0m, usdPart.AppliedFxRate);
        Assert.Equal(4050.00m, usdPart.ConvertedActualFreightCost); // 30 * 135

        var eurPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "EUR");
        Assert.Equal(30.00m, eurPart.ActualRecordedFreightCost);
        Assert.Equal("FxUnavailable", eurPart.FxStatus);
        Assert.Null(eurPart.ConvertedActualFreightCost);

        var mmRow = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipMismatch);
        Assert.True(mmRow.HasCurrencyMismatch);
        Assert.Null(mmRow.VarianceAmount);
        Assert.Equal("CurrencyMismatchUnavailable", mmRow.ReconciliationStatus);

        // Tomorrow recalculation MUST be rejected!
        var tomorrow = DateTime.UtcNow.Date.AddDays(1);
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RecalculateTransportationAnalyticsAsync(npFacId, tomorrow, tomorrow));
    }
}
