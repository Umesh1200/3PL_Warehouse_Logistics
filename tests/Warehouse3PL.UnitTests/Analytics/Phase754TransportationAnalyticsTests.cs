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

        // Carrier-wide Nepal SLA policy (OriginFacilityId == null, CutoffTimeZone == null) -> inherits origin NP facility timezone & Saturday-only weekend via fallbackOriginFacilityId!
        // Friday 2026-06-05 10:00 Nepal (+05:45 = 04:15 UTC), before 17:00 cutoff, 1 business day:
        // Saturday 2026-06-06 is rest day -> Sunday 2026-06-07 IS a working day in Nepal!
        var npPolicy = CarrierContractualSlaPolicy.Create(
            "NPL-EXP", CarrierServiceLevel.StandardGround, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.BusinessDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: null,
            originFacilityId: null, destinationCountry: "NP");
        var npEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            npPolicy, new DateTime(2026, 6, 5, 4, 15, 0, DateTimeKind.Utc), CancellationToken.None,
            fallbackOriginFacilityId: npFacId, requireAuthoritativeCalendar: true);
        var npTz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        Assert.Equal(new DateOnly(2026, 6, 7), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(npEdd, npTz)));

        // P754-F01: Explicit "UTC" cutoff timezone MUST be preserved and NOT overwritten by origin facility Asia/Kathmandu!
        var explicitUtcPolicy = CarrierContractualSlaPolicy.Create(
            "NPL-UTC", CarrierServiceLevel.StandardGround, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.BusinessDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: "UTC",
            originFacilityId: npFacId, destinationCountry: "NP");
        var explicitUtcEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            explicitUtcPolicy, new DateTime(2026, 6, 5, 16, 30, 0, DateTimeKind.Utc), CancellationToken.None,
            requireAuthoritativeCalendar: true);
        Assert.Equal(new DateTime(2026, 6, 7, 23, 59, 59, DateTimeKind.Utc), explicitUtcEdd);

        // P754-F01: Missing business calendar for BusinessDays MUST fail closed (no hardcoded NP/US weekend assumption!),
        // whereas CalendarDays MUST succeed without requiring a business calendar!
        var noCalFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NOCAL-754", Name = "No-Calendar Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
        var noTzFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NOTZ-754", Name = "No-Timezone Hub", CountryCode = "US", Timezone = "", DefaultCurrencyCode = "USD", IsActive = true };
        ctx.Facilities.AddRange(noCalFac, noTzFac);
        await ctx.SaveChangesAsync();

        var noCalBizPolicy = CarrierContractualSlaPolicy.Create(
            "NPL-NOCAL", CarrierServiceLevel.StandardGround, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.BusinessDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: null,
            originFacilityId: noCalFac.Id, destinationCountry: "NP");
        var missingCalEx = await Assert.ThrowsAsync<DomainException>(() =>
            calSvc.CalculateCommittedDeliveryDateUtcAsync(noCalBizPolicy, new DateTime(2026, 6, 5, 4, 15, 0, DateTimeKind.Utc), CancellationToken.None, requireAuthoritativeCalendar: true));
        Assert.Equal("MISSING_BUSINESS_CALENDAR", missingCalEx.Code);

        var noCalCalendarDaysPolicy = CarrierContractualSlaPolicy.Create(
            "NPL-CALDAYS", CarrierServiceLevel.NextDayAir, transitCommitmentDays: 2,
            calculationType: TransitDayCalculationType.CalendarDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: null,
            originFacilityId: noCalFac.Id, destinationCountry: "NP");
        var noCalCalEdd = await calSvc.CalculateCommittedDeliveryDateUtcAsync(
            noCalCalendarDaysPolicy, new DateTime(2026, 6, 5, 4, 15, 0, DateTimeKind.Utc), CancellationToken.None, requireAuthoritativeCalendar: true);
        Assert.Equal(new DateOnly(2026, 6, 7), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(noCalCalEdd, npTz)));

        var missingTzPolicy = CarrierContractualSlaPolicy.Create(
            "US-NOTZ", CarrierServiceLevel.NextDayAir, transitCommitmentDays: 1,
            calculationType: TransitDayCalculationType.CalendarDays,
            dailyCutoffTime: new TimeSpan(17, 0, 0), cutoffTimeZone: null,
            originFacilityId: noTzFac.Id, destinationCountry: "US");
        var missingTzEx = await Assert.ThrowsAsync<DomainException>(() =>
            calSvc.CalculateCommittedDeliveryDateUtcAsync(missingTzPolicy, new DateTime(2026, 6, 5, 15, 0, 0, DateTimeKind.Utc), CancellationToken.None, requireAuthoritativeCalendar: true));
        Assert.Equal("MISSING_TIMEZONE", missingTzEx.Code);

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
        // P754-F03: shipMismatch has Expected = 500 NPR + Actual = 10 USD -> 500 NPR is preserved in NPR Expected (1000 + 500 = 1500)!
        Assert.Equal(1500.00m, nprPart.ExpectedFreightCost);
        Assert.Equal(1100.00m, nprPart.ActualRecordedFreightCost);
        Assert.Equal(100.00m, nprPart.FreightVariance);
        Assert.Equal("SameCurrency", nprPart.FxStatus);

        var usdPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "USD");
        Assert.Null(usdPart.ExpectedFreightCost);
        Assert.Equal(30.00m, usdPart.ActualRecordedFreightCost); // 20 + 10
        Assert.Equal("ConvertedApprovedFx", usdPart.FxStatus);
        Assert.Equal(135.0m, usdPart.AppliedFxRate);
        Assert.Equal(4050.00m, usdPart.ConvertedActualFreightCost); // 30 * 135

        var eurPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "EUR");
        Assert.Null(eurPart.ExpectedFreightCost);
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

    [Fact]
    public async Task P754_F02_MissingCompliance_NegativeTransit_AndOverviewScorecardParity()
    {
        var (dbName, npFacId, _, _, clientA, _) = await SeedMultiCountryTransportEnvAsync();
        var superId = Guid.NewGuid();
        var userCtx = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            userCtx,
            dbName);

        var superRole = new Role { Id = 99754, RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin", IsSystemRole = true };
        ctx.Roles.Add(superRole);
        ctx.Users.Add(new User { Id = superId, Email = "super754@t.local", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active, PasswordHash = "h" });
        ctx.UserRoles.Add(new UserRole { UserId = superId, RoleId = superRole.Id });
        await ctx.SaveChangesAsync();

        var t0 = new DateTime(2026, 6, 10, 4, 0, 0, DateTimeKind.Utc);
        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));

        // 1. Delivery event with NO prior compliance record MUST NOT fabricate OnTime=true, FirstAttempt=true, or 1.0d transit!
        var orphanShipId = Guid.NewGuid();
        await proj.ProcessShipmentDeliveredAsync(new Warehouse3PL.Domain.Events.Transportation.ShipmentDeliveredEvent
        {
            EventId = Guid.NewGuid(),
            FacilityId = npFacId,
            ClientId = clientA,
            ShipmentId = orphanShipId,
            TrackingNumber = "TRK-ORPHAN",
            CarrierCode = "ORPHAN-CAR",
            DeliveredAtUtc = t0.AddDays(1),
            SequenceNumber = 1,
            SourceStreamId = "test"
        });

        var orphanDaily = await ctx.DailyCarrierPerformanceRecords.SingleAsync(d => d.CarrierCode == "ORPHAN-CAR");
        Assert.Equal(1, orphanDaily.DeliveredShipmentsCount);
        Assert.Equal(0, orphanDaily.OnTimeDeliveredCount);
        Assert.Equal(0, orphanDaily.LateDeliveredCount);
        Assert.Equal(0, orphanDaily.FirstAttemptDeliveredCount);
        Assert.Null(orphanDaily.OnTimeDeliveryRatePercent);
        Assert.Null(orphanDaily.FirstAttemptDeliveryRatePercent);

        // 2. Mix of on-time, late, unknown-SLA, unknown-first-attempt, and negative-transit deliveries ->
        // Overview and CarrierScorecardService MUST agree identically!
        var sOnTime = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-P1", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1");
        sOnTime.RecordDeliveryAttempt(t0.AddDays(1), true);
        sOnTime.RecordDelivery(t0.AddDays(1));

        var sLateNoAttempt = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-P2", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1");
        sLateNoAttempt.RecordDelivery(t0.AddDays(3));

        var sUnknownSlaFailAttempt = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-P3", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, null, 0, "Default");
        sUnknownSlaFailAttempt.RecordDeliveryAttempt(t0.AddDays(1), false);
        sUnknownSlaFailAttempt.RecordDelivery(t0.AddDays(2));

        // Negative transit interval (delivered BEFORE dispatched!) -> rejected, NOT clamped to 0!
        var sNegTransit = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-P4", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1");
        sNegTransit.RecordDelivery(t0.AddHours(-3));
        Assert.Null(sNegTransit.ActualTransitDays);

        ctx.CarrierSlaComplianceRecords.AddRange(sOnTime, sLateNoAttempt, sUnknownSlaFailAttempt, sNegTransit);
        await ctx.SaveChangesAsync();

        var intel = new TransportationIntelligenceService(ctx, proj);
        var partnerAuth = new Warehouse3PL.Application.Common.Security.PartnerMasterAuthorization(ctx, userCtx);
        var auth = new TransportationAnalyticsAuthorization(ctx, userCtx, new Warehouse3PL.Application.Common.Security.AnalyticsAuthorization(ctx, userCtx, partnerAuth));
        var delaySvc = new DelayAttributionService(ctx, NullLogger<DelayAttributionService>.Instance);
        var scorecardSvc = new CarrierScorecardService(ctx, delaySvc, NullLogger<CarrierScorecardService>.Instance, auth);

        var ov = await intel.GetTransportationOverviewAsync(t0.Date, t0.Date.AddDays(5), npFacId, clientA, carrierCode: "NPL-EXP");
        var sc = await scorecardSvc.GetCarrierScorecardAsync("NPL-EXP", t0.Date, t0.Date.AddDays(5), npFacId, clientA);

        Assert.Equal(ov.OnTimeCount, sc.OnTimeCount);
        Assert.Equal(ov.LateCount, sc.LateCount);
        Assert.Equal(ov.UnknownSlaOutcomeCount, sc.UnknownSlaOutcomeCount);
        Assert.Equal(ov.OnTimeDeliveryRatePercent, sc.OnTimeDeliveryRatePercent);
        Assert.Equal(ov.FirstAttemptEligibleCount, sc.FirstAttemptEligibleCount);
        Assert.Equal(ov.FirstAttemptSuccessCount, sc.FirstAttemptSuccessCount);
        Assert.Equal(ov.FirstAttemptFailureCount, sc.FirstAttemptFailureCount);
        Assert.Equal(ov.FirstAttemptUnknownCount, sc.FirstAttemptUnknownCount);
        Assert.Equal(ov.FirstAttemptDeliveryRatePercent, sc.FirstAttemptDeliveryRatePercent);
        Assert.Equal(ov.ExcludedInvalidTransitCount, sc.ExcludedInvalidTransitCount);
        Assert.Equal(1, sc.ExcludedInvalidTransitCount);
        Assert.Equal(50.00m, sc.FirstAttemptDeliveryRatePercent);
    }

    [Fact]
    public async Task P754_F03_F04_F05_SameShipmentCrossCurrency_AuthoritativeRating_ClientAgreementIsolation_AndEmptyCurrencyMasterFailClosed()
    {
        var (dbName, npFacId, _, _, clientA, clientB) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var t0 = new DateTime(2026, 6, 15, 6, 0, 0, DateTimeKind.Utc);
        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));
        var svc = new TransportationIntelligenceService(ctx, proj);

        // 1. Single shipment with USD expected (100) + NPR actual (13500) -> independent partitions, no double-counting!
        var crossShipId = Guid.NewGuid();
        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientA, npFacId, crossShipId, "DHL-XB", CarrierServiceLevel.SecondDayAir, 100m, 0m, 0m, "USD", "k-xb-est", t0, trackingNumber: "TRK-XB", status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientA, npFacId, crossShipId, "DHL-XB", CarrierServiceLevel.SecondDayAir, 13500m, 0m, 0m, "NPR", "k-xb-act", t0.AddHours(2), trackingNumber: "TRK-XB", status: CarrierCostStatus.Invoiced));

        // 2. P754-F04: PerUnit KG agreement for Client A (BaseRate = 5.00 USD/kg, 10 kg shipment -> 50.00 USD, NOT 5.00 USD!)
        // Client B has NO agreement -> MUST NOT inherit Client A's private agreement!
        var agrClientA = CarrierRateAgreement.Create("UPS-RATE", "AGR-A-KG", "Client A Per-KG", baseRate: 5.00m, currency: "USD",
            unitOfMeasure: "KG", rateModel: RateModelType.PerUnit, effectiveFromUtc: t0.AddDays(-10),
            serviceLevel: CarrierServiceLevel.StandardGround, facilityId: npFacId, clientId: clientA);
        ctx.CarrierRateAgreements.Add(agrClientA);

        var shipClientAWeighted = new Warehouse3PL.Domain.Entities.Outbound.Shipment
        {
            Id = Guid.NewGuid(), ShipmentNumber = "SHP-RA1", ClientId = clientA, FacilityId = npFacId,
            CarrierCode = "UPS-RATE", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0, TotalWeightKg = 10m
        };
        var shipClientAMissingWeight = new Warehouse3PL.Domain.Entities.Outbound.Shipment
        {
            Id = Guid.NewGuid(), ShipmentNumber = "SHP-RA2", ClientId = clientA, FacilityId = npFacId,
            CarrierCode = "UPS-RATE", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0, TotalWeightKg = 0m
        };
        var shipClientB = new Warehouse3PL.Domain.Entities.Outbound.Shipment
        {
            Id = Guid.NewGuid(), ShipmentNumber = "SHP-RB1", ClientId = clientB, FacilityId = npFacId,
            CarrierCode = "UPS-RATE", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0, TotalWeightKg = 10m
        };
        ctx.Shipments.AddRange(shipClientAWeighted, shipClientAMissingWeight, shipClientB);

        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientA, npFacId, shipClientAWeighted.Id, "UPS-RATE", CarrierServiceLevel.StandardGround, 55m, 0m, 0m, "USD", "k-ra1", t0, trackingNumber: "TRK-RA1", status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientA, npFacId, shipClientAMissingWeight.Id, "UPS-RATE", CarrierServiceLevel.StandardGround, 20m, 0m, 0m, "USD", "k-ra2", t0, trackingNumber: "TRK-RA2", status: CarrierCostStatus.Invoiced),
            CarrierCostRecord.Create(clientB, npFacId, shipClientB.Id, "UPS-RATE", CarrierServiceLevel.StandardGround, 60m, 0m, 0m, "USD", "k-rb1", t0, trackingNumber: "TRK-RB1", status: CarrierCostStatus.Invoiced));

        await ctx.SaveChangesAsync();

        var summary = await svc.GetTransportationFreightSummaryAsync(t0.Date, t0.Date.AddDays(1), npFacId, null);
        Assert.Equal(4, summary.TotalShipmentsEvaluated);

        var usdPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "USD");
        Assert.Equal(150.00m, usdPart.ExpectedFreightCost); // 100 + 50
        Assert.Equal(135.00m, usdPart.ActualRecordedFreightCost); // 55 + 20 + 60

        var nprPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "NPR");
        Assert.Null(nprPart.ExpectedFreightCost);
        Assert.Equal(13500.00m, nprPart.ActualRecordedFreightCost);

        var ra1 = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipClientAWeighted.Id);
        Assert.Equal(50.00m, ra1.ExpectedCharge);
        Assert.Equal(5.00m, ra1.VarianceAmount);
        Assert.Contains("RatedPerKG", ra1.ExpectedChargeProvenance);

        var ra2 = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipClientAMissingWeight.Id);
        Assert.Null(ra2.ExpectedCharge);
        Assert.Equal("UnavailableIncompleteRatingInputs", ra2.ExpectedChargeProvenance);

        var rb1 = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipClientB.Id);
        Assert.Null(rb1.ExpectedCharge);

        // 3. P754-F05: Empty CurrencyMaster MUST fail closed!
        ctx.Currencies.RemoveRange(ctx.Currencies.ToList());
        await ctx.SaveChangesAsync();

        var emptyMasterSummary = await svc.GetTransportationFreightSummaryAsync(t0.Date, t0.Date.AddDays(1), npFacId, null);
        Assert.False(emptyMasterSummary.IsMonetaryDataAvailable);
        Assert.Empty(emptyMasterSummary.CurrencyPartitions);
    }

    [Fact]
    public async Task P754_F06_ScopedRecalculation_FacilityIsolation_ImmutableHistoricalSla_AndGlobalCheckpointPreservation()
    {
        var (dbName, npFacId, usFacId, _, clientA, _) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var t0 = new DateTime(2026, 6, 10, 4, 0, 0, DateTimeKind.Utc);

        var sNp = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-NP-R1", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientA, t0, t0.AddDays(2), 2, "v1-original");
        sNp.RecordDeliveryAttempt(t0.AddDays(1), true);
        sNp.RecordDelivery(t0.AddDays(1));

        var sUs = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), "TRK-US-R1", "UPS", CarrierServiceLevel.StandardGround, usFacId, clientA, t0, t0.AddDays(2), 2, "v1-us");
        sUs.RecordDeliveryAttempt(t0.AddDays(1), true);
        sUs.RecordDelivery(t0.AddDays(1));
        ctx.CarrierSlaComplianceRecords.AddRange(sNp, sUs);

        var usDailyBefore = DailyCarrierPerformanceRecord.Create("UPS", CarrierServiceLevel.StandardGround, usFacId, t0.Date, TimeGrain.Daily, clientA);
        usDailyBefore.RecordDispatch(7);
        ctx.DailyCarrierPerformanceRecords.Add(usDailyBefore);

        var cp = ProjectionCheckpoint.Create(TransportationProjectionService.SlaComplianceProjection, "global-stream");
        cp.UpdateWatermark(Guid.NewGuid(), 42, t0);
        ctx.ProjectionCheckpoints.Add(cp);

        var dedup = AnalyticsEventDeduplicationRecord.Create(TransportationProjectionService.SlaComplianceProjection, Guid.NewGuid(), "OriginalEvent");
        ctx.AnalyticsEventDeduplicationRecords.Add(dedup);
        await ctx.SaveChangesAsync();

        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));
        var svc = new TransportationIntelligenceService(ctx, proj);

        var res = await svc.RecalculateTransportationAnalyticsAsync(npFacId, t0.Date, t0.Date.AddDays(3));
        Assert.Equal("Completed", res.Status);
        Assert.Equal(1, res.ComplianceRecordsProcessed);
        Assert.True(res.DailyPerformanceRecordsRebuilt >= 1);
        Assert.Equal(1, res.LaneSummariesRebuilt);

        var usDailyAfter = await ctx.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.Id == usDailyBefore.Id);
        Assert.Equal(7, usDailyAfter.DispatchedShipmentsCount);

        var cpAfter = await ctx.ProjectionCheckpoints.AsNoTracking().SingleAsync(c => c.Id == cp.Id);
        Assert.Equal(42, cpAfter.LastProcessedSequenceNumber);
        Assert.True(await ctx.AnalyticsEventDeduplicationRecords.AnyAsync(d => d.Id == dedup.Id));

        var npCompAfter = await ctx.CarrierSlaComplianceRecords.AsNoTracking().SingleAsync(c => c.Id == sNp.Id);
        Assert.Equal("v1-original", npCompAfter.SlaPolicyVersion);
        Assert.Equal(true, npCompAfter.IsOnTime);
    }

    [Fact]
    public async Task P754_F04_R01_HistoricalAgreementSupersession_NoRetroactiveApplication_AndEstimatedReevaluationSeparation()
    {
        var (dbName, npFacId, _, _, clientA, _) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var t0 = new DateTime(2026, 6, 10, 6, 0, 0, DateTimeKind.Utc);

        // Historical agreement v1 (effective June 1..June 12, BaseRate = 4.00 USD/kg, NOW INACTIVE/superseded!)
        var agrV1 = CarrierRateAgreement.Create("HIST-CAR", "AGR-HIST", "Historical v1", baseRate: 4.00m, currency: "USD",
            unitOfMeasure: "KG", rateModel: RateModelType.PerUnit,
            effectiveFromUtc: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: new DateTime(2026, 6, 12, 0, 0, 0, DateTimeKind.Utc),
            serviceLevel: CarrierServiceLevel.StandardGround, facilityId: npFacId, clientId: clientA, version: 1);
        agrV1.IsActive = false; // Superseded!

        // Superseding agreement v2 (effective June 12 onward, BaseRate = 10.00 USD/kg, ACTIVE) — MUST NOT apply retroactively to June 10!
        var agrV2 = CarrierRateAgreement.Create("HIST-CAR", "AGR-HIST", "Superseding v2", baseRate: 10.00m, currency: "USD",
            unitOfMeasure: "KG", rateModel: RateModelType.PerUnit,
            effectiveFromUtc: new DateTime(2026, 6, 12, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: null,
            serviceLevel: CarrierServiceLevel.StandardGround, facilityId: npFacId, clientId: clientA, version: 2);

        ctx.CarrierRateAgreements.AddRange(agrV1, agrV2);

        // 1. Original persisted quote preserved unchanged after v1->v2 supersession
        var shipQuoted = new Warehouse3PL.Domain.Entities.Outbound.Shipment
        {
            Id = Guid.NewGuid(), ShipmentNumber = "SHP-H1", ClientId = clientA, FacilityId = npFacId,
            CarrierCode = "HIST-CAR", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0, TotalWeightKg = 10m
        };
        // 2. No quote, original dispatch weight = 10kg, later invoice BilledWeightKg = 15kg -> MUST rate with original 10kg under historical v1 (40.00 USD AuthoritativeHistoricalContract)!
        var shipHistWeight = new Warehouse3PL.Domain.Entities.Outbound.Shipment
        {
            Id = Guid.NewGuid(), ShipmentNumber = "SHP-H2", ClientId = clientA, FacilityId = npFacId,
            CarrierCode = "HIST-CAR", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0, TotalWeightKg = 10m
        };
        // 3. No quote, missing original weight (0kg), ONLY subsequent invoice BilledWeightKg = 15kg -> MUST be EstimatedReevaluation (60.00 USD), NOT folded into authoritative Expected/Variance!
        var shipSubseqWeight = new Warehouse3PL.Domain.Entities.Outbound.Shipment
        {
            Id = Guid.NewGuid(), ShipmentNumber = "SHP-H3", ClientId = clientA, FacilityId = npFacId,
            CarrierCode = "HIST-CAR", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0, TotalWeightKg = 0m
        };
        ctx.Shipments.AddRange(shipQuoted, shipHistWeight, shipSubseqWeight);

        var recH2 = CarrierCostRecord.Create(clientA, npFacId, shipHistWeight.Id, "HIST-CAR", CarrierServiceLevel.StandardGround, 55m, 0m, 0m, "USD", "k-h2", t0.AddHours(2), trackingNumber: "TRK-H2", status: CarrierCostStatus.Invoiced);
        recH2.BilledWeightKg = 15m;
        var recH3 = CarrierCostRecord.Create(clientA, npFacId, shipSubseqWeight.Id, "HIST-CAR", CarrierServiceLevel.StandardGround, 75m, 0m, 0m, "USD", "k-h3", t0.AddHours(2), trackingNumber: "TRK-H3", status: CarrierCostStatus.Invoiced);
        recH3.BilledWeightKg = 15m;

        ctx.CarrierCostRecords.AddRange(
            CarrierCostRecord.Create(clientA, npFacId, shipQuoted.Id, "HIST-CAR", CarrierServiceLevel.StandardGround, 35m, 0m, 0m, "USD", "k-h1-est", t0, trackingNumber: "TRK-H1", status: CarrierCostStatus.Estimated),
            CarrierCostRecord.Create(clientA, npFacId, shipQuoted.Id, "HIST-CAR", CarrierServiceLevel.StandardGround, 38m, 0m, 0m, "USD", "k-h1-act", t0.AddHours(2), trackingNumber: "TRK-H1", status: CarrierCostStatus.Invoiced),
            recH2,
            recH3);
        await ctx.SaveChangesAsync();

        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));
        var svc = new TransportationIntelligenceService(ctx, proj);

        var summary = await svc.GetTransportationFreightSummaryAsync(t0.Date, t0.Date.AddDays(5), npFacId, clientA);
        Assert.Equal(2, summary.ShipmentsWithExpectedCost);            // shipQuoted + shipHistWeight ONLY!
        Assert.Equal(1, summary.ShipmentsWithEstimatedReevaluation);   // shipSubseqWeight!

        var usdPart = Assert.Single(summary.CurrencyPartitions, p => p.CurrencyCode == "USD");
        Assert.Equal(75.00m, usdPart.ExpectedFreightCost);               // 35 (quote) + 40 (v1 historical 10kg * 4) — v2 (10/kg) NOT applied!
        Assert.Equal(60.00m, usdPart.ReconstructedEstimatedFreightCost); // 15kg * 4 = 60.00 strictly separate!
        Assert.Equal(18.00m, usdPart.FreightVariance);                   // (38 - 35) + (55 - 40) = 18.00 authoritative ONLY!
        Assert.Equal(15.00m, usdPart.EstimatedFreightVariance);          // 75 - 60 = 15.00 separate estimated variance!

        var row1 = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipQuoted.Id);
        Assert.Equal("AuthoritativeQuote", row1.ExpectedChargeBasis);
        Assert.Equal(35.00m, row1.ExpectedCharge);

        var row2 = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipHistWeight.Id);
        Assert.Equal("AuthoritativeHistoricalContract", row2.ExpectedChargeBasis);
        Assert.Equal(1, row2.AgreementVersion);
        Assert.Equal(40.00m, row2.ExpectedCharge);
        Assert.Equal(15.00m, row2.VarianceAmount);

        var row3 = Assert.Single(summary.ReconciliationRecords, r => r.ShipmentId == shipSubseqWeight.Id);
        Assert.Equal("EstimatedReevaluation", row3.ExpectedChargeBasis);
        Assert.Null(row3.ExpectedCharge);
        Assert.Null(row3.VarianceAmount);
        Assert.Equal(60.00m, row3.EstimatedReevaluatedCharge);
        Assert.Equal(15.00m, row3.EstimatedVarianceAmount);
    }

    [Fact]
    public async Task P754_F06_R01_CrossDateRecalculation_DispatchDeliveryExceptionDateBoundaries_AndReverseOrderConsistency()
    {
        var (dbName, npFacId, _, _, clientA, _) = await SeedMultiCountryTransportEnvAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day1 = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 6, 11, 0, 0, 0, DateTimeKind.Utc);
        var shipId = Guid.NewGuid();

        // Deterministic cross-date shipment: dispatched UTC Day 1, delivered UTC Day 2, exception on UTC Day 2!
        var comp = CarrierSlaComplianceRecord.Create(shipId, "TRK-XD1", "NPL-EXP", CarrierServiceLevel.StandardGround,
            npFacId, clientA, day1.AddHours(8), day2.AddHours(18), 2, "v1", destinationCountry: "NP", destinationStateOrRegion: "BAGMATI");
        comp.RecordDeliveryAttempt(day2.AddHours(10), true);
        comp.RecordDelivery(day2.AddHours(10));
        comp.RecordException(CanonicalDeliveryExceptionCategory.WeatherDisruption);
        ctx.CarrierSlaComplianceRecords.Add(comp);

        ctx.ShipmentDeliveryExceptions.Add(new Warehouse3PL.Domain.Entities.Outbound.ShipmentDeliveryException
        {
            Id = Guid.NewGuid(),
            ClientId = clientA,
            FacilityId = npFacId,
            ShipmentId = shipId,
            TrackingNumber = "TRK-XD1",
            CarrierCode = "NPL-EXP",
            ExceptionType = DeliveryExceptionType.WeatherOrNaturalDisaster,
            CarrierDescription = "Monsoon road delay",
            OccurredAtUtc = day2.AddHours(6),
            Status = DeliveryExceptionStatus.Open
        });
        await ctx.SaveChangesAsync();

        var proj = new TransportationProjectionService(ctx, NullLogger<TransportationProjectionService>.Instance, new WorkingCalendarService(ctx));
        var svc = new TransportationIntelligenceService(ctx, proj);

        // 1. Recalculate Day 2 FIRST (reverse order!) -> MUST capture delivery, lane transit, and Day 2 exception even though dispatch was Day 1!
        var resDay2 = await svc.RecalculateTransportationAnalyticsAsync(npFacId, day2, day2);
        Assert.Equal(0, resDay2.DispatchedRecordsProcessed);
        Assert.Equal(1, resDay2.DeliveredRecordsProcessed);
        Assert.Equal(1, resDay2.ExceptionsAttributed);
        Assert.Equal(1, resDay2.LaneSummariesRebuilt);

        // 2. Recalculate Day 1 -> MUST capture dispatch (1), zero deliveries, zero exceptions (no duplicate exception on Day 1!)
        var resDay1 = await svc.RecalculateTransportationAnalyticsAsync(npFacId, day1, day1);
        Assert.Equal(1, resDay1.DispatchedRecordsProcessed);
        Assert.Equal(0, resDay1.DeliveredRecordsProcessed);
        Assert.Equal(0, resDay1.ExceptionsAttributed);

        var d1Row = await ctx.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.FacilityId == npFacId && d.DateUtc == day1);
        var d2Row = await ctx.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.FacilityId == npFacId && d.DateUtc == day2);
        Assert.Equal(1, d1Row.DispatchedShipmentsCount);
        Assert.Equal(0, d1Row.DeliveredShipmentsCount);
        Assert.Equal(0, d1Row.DeliveryExceptionsCount);
        Assert.Equal(0, d2Row.DispatchedShipmentsCount);
        Assert.Equal(1, d2Row.DeliveredShipmentsCount);
        Assert.Equal(1, d2Row.OnTimeDeliveredCount);
        Assert.Equal(1, d2Row.DeliveryExceptionsCount);

        var laneDay2 = await ctx.LaneTransitSummaries.AsNoTracking().SingleAsync(l => l.OriginFacilityId == npFacId && l.DateUtc == day2);
        Assert.Equal(1, laneDay2.DeliveredShipmentsCount);

        // 3. Recalculate Day 1 + Day 2 combined -> produces IDENTICAL Day 1 and Day 2 totals (zero duplication!)
        var resBoth = await svc.RecalculateTransportationAnalyticsAsync(npFacId, day1, day2);
        Assert.Equal(1, resBoth.DispatchedRecordsProcessed);
        Assert.Equal(1, resBoth.DeliveredRecordsProcessed);
        Assert.Equal(1, resBoth.ExceptionsAttributed);
        Assert.Equal(1, resBoth.LaneSummariesRebuilt);

        var d1After = await ctx.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.FacilityId == npFacId && d.DateUtc == day1);
        var d2After = await ctx.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.FacilityId == npFacId && d.DateUtc == day2);
        Assert.Equal(1, d1After.DispatchedShipmentsCount);
        Assert.Equal(0, d1After.DeliveryExceptionsCount);
        Assert.Equal(1, d2After.DeliveredShipmentsCount);
        Assert.Equal(1, d2After.DeliveryExceptionsCount);
    }
}
