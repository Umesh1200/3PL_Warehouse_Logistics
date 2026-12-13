using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Xunit;

namespace Warehouse3PL.UnitTests.Analytics;

public class Phase753WorkforceAnalyticsTests
{
    private static async Task<(string DbName, Guid NpFacilityId, Guid UsFacilityId, Guid DeFacilityId, Guid WorkerNpId, Guid WorkerUsId, Guid WorkerDeId)> SeedMultiCountryEnvironmentAsync()
    {
        var dbName = $"P753_Workforce_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        ctx.Currencies.AddRange(
            CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "Rs", 2),
            CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2),
            CurrencyMaster.Create("EUR", "978", "Euro", "€", 2));

        var npFac = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-KTM-753",
            Name = "Kathmandu Fulfillment Hub",
            CountryCode = "NP",
            Timezone = "Asia/Kathmandu",
            DefaultCurrencyCode = "NPR",
            IsActive = true
        };
        var usFac = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-NYC-753",
            Name = "New York Regional DC",
            CountryCode = "US",
            Timezone = "America/New_York",
            DefaultCurrencyCode = "USD",
            IsActive = true
        };
        var deFac = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-BER-753",
            Name = "Berlin Logistics Center",
            CountryCode = "DE",
            Timezone = "Europe/Berlin",
            DefaultCurrencyCode = "EUR",
            IsActive = true
        };
        ctx.Facilities.AddRange(npFac, usFac, deFac);

        // Nepal: Saturday-only weekend, 09:00-17:30 (510 min shift)
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(
            npFac.Id,
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: null,
            weeklyRestDaysCsv: "Saturday",
            workdayStartLocalTime: new TimeSpan(9, 0, 0),
            workdayEndLocalTime: new TimeSpan(17, 30, 0),
            defaultCutoffLocalTime: new TimeSpan(16, 0, 0)));

        // US: Saturday,Sunday weekend, 08:00-16:00 (480 min shift)
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(
            usFac.Id,
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: null,
            weeklyRestDaysCsv: "Saturday,Sunday",
            workdayStartLocalTime: new TimeSpan(8, 0, 0),
            workdayEndLocalTime: new TimeSpan(16, 0, 0),
            defaultCutoffLocalTime: new TimeSpan(15, 0, 0)));

        // Germany (third country, zero hardcoded country branches): Saturday,Sunday weekend, 07:30-16:00 (510 min shift)
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(
            deFac.Id,
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: null,
            weeklyRestDaysCsv: "Saturday,Sunday",
            workdayStartLocalTime: new TimeSpan(7, 30, 0),
            workdayEndLocalTime: new TimeSpan(16, 0, 0),
            defaultCutoffLocalTime: new TimeSpan(15, 0, 0)));

        var workerNp = new User { Id = Guid.NewGuid(), Email = "sita.np@3pl.test", FirstName = "Sita", LastName = "Gurung", UserType = UserType.Staff, AssignedFacilityId = npFac.Id, Status = UserStatus.Active, PasswordHash = "hash" };
        var workerUs = new User { Id = Guid.NewGuid(), Email = "john.us@3pl.test", FirstName = "John", LastName = "Miller", UserType = UserType.Staff, AssignedFacilityId = usFac.Id, Status = UserStatus.Active, PasswordHash = "hash" };
        var workerDe = new User { Id = Guid.NewGuid(), Email = "anna.de@3pl.test", FirstName = "Anna", LastName = "Weber", UserType = UserType.Staff, AssignedFacilityId = deFac.Id, Status = UserStatus.Active, PasswordHash = "hash" };
        ctx.Users.AddRange(workerNp, workerUs, workerDe);

        await ctx.SaveChangesAsync();
        return (dbName, npFac.Id, usFac.Id, deFac.Id, workerNp.Id, workerUs.Id, workerDe.Id);
    }

    [Fact]
    public async Task P753_MultiCountry_NepalSaturdayOnly_US_AndThirdCountryGermany_ExactCalculations()
    {
        var (dbName, npFacId, usFacId, deFacId, workerNpId, workerUsId, workerDeId) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);

        // Nepal Picking Standard: 30s base + 5s/unit, shift 480m, break 30m -> net 450m
        await proj.UpsertLaborStandardProfileAsync(LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound",
            baseSetupSeconds: 30m, secondsPerUnit: 5m,
            facilityId: npFacId,
            effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: 480m, defaultScheduledBreakMinutes: 30m,
            currencyCode: "NPR", standardHourlyWageRate: 450m));

        // Sunday 2026-06-07 is a WORKING DAY in Nepal (Saturday-only weekend) and a REST DAY in US/DE!
        // UTC 2026-06-07 05:00 -> Asia/Kathmandu (+05:45) 10:45 local (2026-06-07)
        var npStart = new DateTime(2026, 6, 7, 4, 0, 0, DateTimeKind.Utc);
        var npEnd = new DateTime(2026, 6, 7, 5, 0, 0, DateTimeKind.Utc); // 3600s actual (1.0h)
        // Standard for 600 units = 30 + (600 * 5) = 3030s -> Efficiency = 3030 / 3600 * 100 = 84.17%, Variance = +570s
        await proj.ProcessWorkerTaskExecutionAsync(
            Guid.NewGuid(), 1, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
            workerNpId, npFacId, "Outbound",
            units: 600, lines: 20, cartons: 0, pallets: 0,
            startedAtUtc: npStart, completedAtUtc: npEnd,
            hourlyWageRate: 500m, wageCurrencyCode: "NPR");

        // Record 30m ScheduledBreak (excluded from idle cost & not double-counted) + 30m WaitingForReplenishment (non-break idle)
        await proj.ProcessWorkerIdleIntervalAsync(
            Guid.NewGuid(), 2, workerNpId, npFacId, "Outbound",
            npEnd, npEnd.AddMinutes(30), LaborIdleTimeReason.ScheduledBreak, true, "Lunch");
        await proj.ProcessWorkerIdleIntervalAsync(
            Guid.NewGuid(), 3, workerNpId, npFacId, "Outbound",
            npEnd.AddMinutes(30), npEnd.AddMinutes(60), LaborIdleTimeReason.WaitingForReplenishment, false, "Forklift wait");

        // Germany (third country EUR) explicit 0m break policy so FacilityCalendar (510m shift) is authoritative
        await proj.UpsertLaborStandardProfileAsync(LaborStandardProfile.Create(
            WarehouseLaborActivityType.Packing, "Packing",
            baseSetupSeconds: 20m, secondsPerUnit: 2m,
            facilityId: deFacId,
            effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: null, defaultScheduledBreakMinutes: 0m));

        // Germany (third country EUR) on Monday 2026-06-08 09:00-10:00 UTC (11:00-12:00 CEST)
        // Uses FacilityCalendar (510m shift, explicit 0m break) -> Utilization = 60 / 510 * 100 = 11.76%
        await proj.ProcessWorkerTaskExecutionAsync(
            Guid.NewGuid(), 4, Guid.NewGuid(), WarehouseLaborActivityType.Packing,
            workerDeId, deFacId, "Packing",
            units: 120, lines: 10, cartons: 30, pallets: 0,
            startedAtUtc: new DateTime(2026, 6, 8, 9, 0, 0, DateTimeKind.Utc),
            completedAtUtc: new DateTime(2026, 6, 8, 10, 0, 0, DateTimeKind.Utc),
            overrideStandardSeconds: 3600m,
            hourlyWageRate: 28.50m, wageCurrencyCode: "EUR");

        var query = new AnalyticsQueryService(
            ctx,
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            NullLogger<AnalyticsQueryService>.Instance);

        var npSummary = await query.GetFacilityWorkforceSummaryAsync(npFacId, new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Asia/Kathmandu", npSummary.FacilityTimezone);
        Assert.Equal("2026-06-07", npSummary.FacilityLocalDate);
        Assert.True(npSummary.IsWorkingDay); // Sunday is a working day in Nepal!
        Assert.Equal("WorkingDay", npSummary.CalendarStatus);
        Assert.Equal("LaborStandardProfile", npSummary.ShiftMinutesSource);
        Assert.True(npSummary.IsUtilizationAvailable);
        Assert.Equal(84.17m, npSummary.BlendedLaborEfficiencyPercent);
        Assert.Equal(13.33m, npSummary.BlendedLaborUtilizationPercent); // 60 / 450 * 100 = 13.33%
        Assert.Equal(600.00m, npSummary.BlendedUnitsPerHour);
        Assert.Equal("NPR", npSummary.CurrencyCode);
        Assert.Equal(500.00m, npSummary.TotalLaborCost);

        var npCost = await query.GetLaborCostAnalysisAsync(npFacId, new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 7, 23, 59, 59, DateTimeKind.Utc));
        Assert.Equal("NPR", npCost.CurrencyCode);
        Assert.Equal(500.00m, npCost.AuthoritativeDirectProductiveCost);
        // P753-F03-R01: Idle without immutable interval-time wage is explicitly separated as EstimatedIdleTimeCost (NOT merged into AuthoritativeTotalLaborCost!)
        Assert.Equal(0.00m, npCost.AuthoritativeIdleTimeCost);
        Assert.Equal(500.00m, npCost.AuthoritativeTotalLaborCost);
        Assert.Equal(250.00m, npCost.EstimatedIdleTimeCost); // Only 30m non-break idle * 500 NPR/hr = 250 NPR (ScheduledBreak excluded!)
        Assert.Equal(750.00m, npCost.EstimatedTotalLaborCost);
        Assert.Equal("EstimatedWorkerNearestTask12h", npCost.IdleCostAllocationMethod);
        Assert.Equal(30.00m, npCost.ExcludedScheduledBreakMinutes);

        var deSummary = await query.GetFacilityWorkforceSummaryAsync(deFacId, new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Europe/Berlin", deSummary.FacilityTimezone);
        Assert.Equal("FacilityCalendar", deSummary.ShiftMinutesSource);
        Assert.Equal(11.76m, deSummary.BlendedLaborUtilizationPercent); // 60 / 510 * 100
        Assert.Equal("EUR", deSummary.CurrencyCode);
        Assert.Equal(28.50m, deSummary.TotalLaborCost);

        // Verify Sunday is a WeeklyRestDay in US
        var usSunContext = await WorkforceScheduleContextResolver.ResolveAsync(ctx, usFacId, new DateTime(2026, 6, 7, 15, 0, 0, DateTimeKind.Utc));
        Assert.False(usSunContext.IsWorkingDay);
        Assert.Equal("WeeklyRestDay:Sunday", usSunContext.CalendarStatus);
    }

    [Fact]
    public async Task P753_OvernightShift_And_UsDaylightSavingTransitions_ExactElapsedMinutes()
    {
        var dbName = $"P753_OvernightDst_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var usFac = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-DST-753",
            Name = "NYC Overnight Hub",
            CountryCode = "US",
            Timezone = "America/New_York",
            DefaultCurrencyCode = "USD",
            IsActive = true
        };
        ctx.Facilities.Add(usFac);

        // Overnight shift: 22:00 to 06:00 local time + explicit 0m break policy
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(
            usFac.Id,
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: null,
            weeklyRestDaysCsv: "Sunday",
            workdayStartLocalTime: new TimeSpan(22, 0, 0),
            workdayEndLocalTime: new TimeSpan(6, 0, 0),
            defaultCutoffLocalTime: new TimeSpan(5, 0, 0),
            allowOvernight: true));
        ctx.LaborStandardProfiles.Add(LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound", 20m,
            facilityId: usFac.Id,
            effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: null, defaultScheduledBreakMinutes: 0m));
        await ctx.SaveChangesAsync();

        var nyTz = WorkforceScheduleContextResolver.ResolveTimeZoneInfo("America/New_York");

        // Normal overnight shift (2026-06-10 22:00 -> 2026-06-11 06:00): 480m
        var (normalMins, isOvernight) = WorkforceScheduleContextResolver.ComputeDstAwareShiftMinutes(
            new DateOnly(2026, 6, 10), new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), nyTz);
        Assert.True(isOvernight);
        Assert.Equal(480m, normalMins);

        // US Spring-Forward DST night (2026-03-07 22:00 EST -> 2026-03-08 06:00 EDT): 7 real hours = 420m!
        var (springMins, _) = WorkforceScheduleContextResolver.ComputeDstAwareShiftMinutes(
            new DateOnly(2026, 3, 7), new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), nyTz);
        Assert.Equal(420m, springMins);

        // US Fall-Back DST night (2026-10-31 22:00 EDT -> 2026-11-01 06:00 EST): 9 real hours = 540m!
        var (fallMins, _) = WorkforceScheduleContextResolver.ComputeDstAwareShiftMinutes(
            new DateOnly(2026, 10, 31), new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), nyTz);
        Assert.Equal(540m, fallMins);

        // Task at 2026-06-11 02:00 EDT (06:00 UTC) belongs to overnight shift starting 2026-06-10!
        var overnightResolved = await WorkforceScheduleContextResolver.ResolveAsync(
            ctx, usFac.Id, new DateTime(2026, 6, 11, 6, 0, 0, DateTimeKind.Utc));
        Assert.True(overnightResolved.IsOvernightShift);
        Assert.Equal("2026-06-10", overnightResolved.FacilityLocalDate);
        Assert.Equal(480m, overnightResolved.TotalShiftMinutes);
    }

    [Fact]
    public async Task P753_MissingScheduleAndMissingWage_FailClosedWithoutHardcoded480mOr20Usd()
    {
        var dbName = $"P753_Missing_{Guid.NewGuid():N}";
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        // Facility with NO FacilityCalendar and NO LaborStandardProfile shift override
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NOSCHED", Name = "Unconfigured Site", CountryCode = "US", Timezone = "UTC", IsActive = true };
        var worker = new User { Id = Guid.NewGuid(), Email = "w@test.com", FirstName = "Alex", LastName = "NoSched", UserType = UserType.Staff, AssignedFacilityId = fac.Id, Status = UserStatus.Active, PasswordHash = "hash" };
        ctx.Facilities.Add(fac);
        ctx.Users.Add(worker);
        await ctx.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);
        var start = new DateTime(2026, 6, 12, 10, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 6, 12, 11, 0, 0, DateTimeKind.Utc);

        // Zero wage, no schedule
        await proj.ProcessWorkerTaskExecutionAsync(
            Guid.NewGuid(), 1, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
            worker.Id, fac.Id, "Outbound", 100, 10, 0, 0, start, end,
            overrideStandardSeconds: 3600m, hourlyWageRate: 0m, wageCurrencyCode: null);
        await proj.ProcessWorkerIdleIntervalAsync(
            Guid.NewGuid(), 2, worker.Id, fac.Id, "Outbound",
            end, end.AddMinutes(60), LaborIdleTimeReason.SystemDowntime, false, "Conveyor jam");

        var query = new AnalyticsQueryService(
            ctx,
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            NullLogger<AnalyticsQueryService>.Instance);

        var summary = await query.GetFacilityWorkforceSummaryAsync(fac.Id, start.Date);
        Assert.False(summary.HasAuthoritativeSchedule);
        Assert.False(summary.IsUtilizationAvailable);
        Assert.Equal("UnavailableSchedule", summary.ShiftMinutesSource);
        // Physical metrics remain valid!
        Assert.Equal(1, summary.TotalTasksCompleted);
        Assert.Equal(100, summary.TotalUnitsProcessed);
        Assert.Equal(100.00m, summary.BlendedUnitsPerHour);
        Assert.Equal(100.00m, summary.BlendedLaborEfficiencyPercent);

        // Cost analysis MUST NOT fabricate $20/hr for the 60m idle interval!
        var cost = await query.GetLaborCostAnalysisAsync(fac.Id, start.Date, start.Date.AddDays(1));
        Assert.False(cost.IsMonetaryDataAvailable);
        Assert.Equal("UnavailableMissingWage", cost.ValuationStatus);
        Assert.Null(cost.AuthoritativeTotalLaborCost);
        Assert.Null(cost.AuthoritativeIdleTimeCost);
        Assert.Equal(0m, cost.IdleTimeCost); // Never 20.0m!
        Assert.Equal(1, cost.MissingWageTaskCount);
    }

    [Fact]
    public async Task P753_CurrencyPartitions_UnknownLegacyCurrency_AndVerifiedApprovedFx()
    {
        var (dbName, npFacId, _, _, workerNpId, _, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        // Seed VerifiedApproved FX: 1 USD = 135.00 NPR
        var fx = new FxRateRecord
        {
            Id = Guid.NewGuid(),
            BaseCurrencyCode = "USD",
            QuoteCurrencyCode = "NPR",
            EffectiveFromUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            UnitMultiplier = 1,
            BuyRate = 134.50m,
            SellRate = 135.50m,
            MidRate = 135.00m,
            SourceAuthority = FxRateSourceAuthority.NRB,
            BulletinVersion = "2026-06",
            PublishedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ApprovalStatus = FxRateApprovalStatus.VerifiedApproved,
            IsActive = true
        };
        ctx.FxRateRecords.Add(fx);

        var t0 = new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc);
        // Log 1: 1h @ 600 NPR
        // Log 2: 1h @ 20 USD
        // Log 3: Legacy log with 25/hr and NULL currency (MUST NOT be relabeled as NPR!)
        ctx.WorkerTaskExecutionLogs.AddRange(
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerNpId, npFacId, "Outbound", 50, 5, 0, 0, t0, t0.AddHours(1), 3600m, hourlyWageRate: 600m, currencyCode: "NPR"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Packing, workerNpId, npFacId, "Packing", 20, 2, 10, 0, t0.AddHours(1), t0.AddHours(2), 3600m, hourlyWageRate: 20m, currencyCode: "USD"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Putaway, workerNpId, npFacId, "Inbound", 10, 1, 0, 1, t0.AddHours(2), t0.AddHours(3), 3600m, hourlyWageRate: 25m, currencyCode: null));
        await ctx.SaveChangesAsync();

        var query = new AnalyticsQueryService(
            ctx,
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            NullLogger<AnalyticsQueryService>.Instance);

        var cost = await query.GetLaborCostAnalysisAsync(npFacId, t0.AddHours(-1), t0.AddHours(5));
        Assert.True(cost.IsMixedCurrency);
        Assert.Equal("MixedCurrencyPartitioned", cost.ValuationStatus);
        Assert.Equal(2, cost.CurrencyPartitions.Count);
        Assert.Equal(1, cost.UnknownCurrencyTaskCount);
        Assert.Equal(600.00m, cost.CurrencyPartitions.Single(p => p.CurrencyCode == "NPR").TotalLaborCost);
        Assert.Equal(20.00m, cost.CurrencyPartitions.Single(p => p.CurrencyCode == "USD").TotalLaborCost);
        // Converted to facility reporting currency NPR: 600 + (20 * 135) = 3300 NPR!
        Assert.Equal("NPR", cost.ReportingCurrencyCode);
        Assert.Equal(3300.00m, cost.ConvertedTotalLaborCost);
        Assert.Contains("ApprovedFx", cost.FxRateProvenance);
    }

    [Fact]
    public async Task P753_EffectiveDatedStandards_PreserveHistoricalProvenance_AndRejectInvalidCurrency()
    {
        var (dbName, npFacId, _, _, workerNpId, _, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var staffCtx = new TestCurrentUserContext
        {
            UserId = workerNpId,
            UserType = UserType.Staff,
            FacilityId = npFacId,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = [Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceManageStandards, Permissions.Analytics.WorkforceCostView]
        };
        var query = new AnalyticsQueryService(ctx, staffCtx, NullLogger<AnalyticsQueryService>.Instance);
        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);
        var auth = AnalyticsTestAuthHelper.CreateAnalyticsAuth(ctx, staffCtx);
        var controller = new WorkforceAnalyticsController(query, proj, auth, ctx);

        // Reject unknown/inactive currency fail-closed
        await Assert.ThrowsAsync<ValidationException>(() =>
            controller.CreateOrUpdateStandardProfile(new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Picking, "Outbound", 20m, SecondsPerUnit: 4m,
                FacilityId: npFacId, CurrencyCode: "ZZZ", StandardHourlyWageRate: 100m), CancellationToken.None));

        // Create v1 effective 2026-01-01
        var v1Res = Assert.IsType<CreatedAtActionResult>(await controller.CreateOrUpdateStandardProfile(
            new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Picking, "Outbound", 20m, SecondsPerUnit: 4m,
                FacilityId: npFacId, Version: 1, EffectiveFromUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                DefaultShiftMinutes: 480m, DefaultScheduledBreakMinutes: 30m, CurrencyCode: "NPR", StandardHourlyWageRate: 400m),
            CancellationToken.None));
        var v1Dto = Assert.IsType<LaborStandardProfileDto>(v1Res.Value);

        // Execute task on 2026-03-01 -> binds to v1
        var taskTime = new DateTime(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
        await proj.ProcessWorkerTaskExecutionAsync(
            Guid.NewGuid(), 1, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
            workerNpId, npFacId, "Outbound", 10, 1, 0, 0, taskTime.AddMinutes(-2), taskTime,
            hourlyWageRate: 400m, wageCurrencyCode: "NPR");

        // P753-F06: In-place material mutation of consumed standard MUST be rejected!
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            controller.UpdateStandardProfile(
                v1Dto.Id,
                new UpdateLaborStandardProfileRequest(BaseSetupSeconds: 99m, Version: 2),
                CancellationToken.None));

        // Safe retirement (IsActive = false) IS permitted, and preserves historical log v1 provenance!
        var putRes = Assert.IsType<OkObjectResult>(await controller.UpdateStandardProfile(
            v1Dto.Id,
            new UpdateLaborStandardProfileRequest(IsActive: false),
            CancellationToken.None));
        var updatedDto = Assert.IsType<LaborStandardProfileDto>(putRes.Value);
        Assert.Equal(1, updatedDto.Version);
        Assert.False(updatedDto.IsActive);

        // Create new version v2 after retiring v1 -> succeeds and leaves historical log untouched!
        var v2Res = Assert.IsType<CreatedAtActionResult>(await controller.CreateOrUpdateStandardProfile(
            new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Picking, "Outbound", 99m, SecondsPerUnit: 8m,
                FacilityId: npFacId, Version: 2, EffectiveFromUtc: new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
                DefaultShiftMinutes: 480m, DefaultScheduledBreakMinutes: 30m, CurrencyCode: "NPR", StandardHourlyWageRate: 420m),
            CancellationToken.None));
        var v2Dto = Assert.IsType<LaborStandardProfileDto>(v2Res.Value);
        Assert.Equal(2, v2Dto.Version);

        var persistedLog = await ctx.WorkerTaskExecutionLogs.SingleAsync();
        Assert.Equal(v1Dto.Id, persistedLog.StandardProfileId);
        Assert.Equal(1, persistedLog.StandardProfileVersion);
        Assert.Equal(60m, persistedLog.StandardDurationSeconds); // 20 + 10*4 = 60s preserved!
        Assert.Equal("ConfiguredLaborStandard", persistedLog.StandardEvaluationSource);
    }

    [Fact]
    public async Task P753_WorkforcePrivacy_CrossFacilityHistoryIsolation_AndIndependentCostViewPermission()
    {
        var (dbName, npFacId, usFacId, _, workerNpId, workerUsId, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day1 = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 6, 11, 0, 0, 0, DateTimeKind.Utc);

        // WorkerNp worked at NP on day1 (first row) AND historically at US on day2!
        var sumNp = DailyWorkerProductivitySummary.CreateWithScheduleContext(
            workerNpId, npFacId, "Outbound", day1, true, 480m, 30m, "FacilityCalendar", "2026-06-10", "Asia/Kathmandu", true, "WorkingDay", 500m, "NPR");
        sumNp.RecordTaskExecution(50, 5, 0, 0, 1800m, 1800m, 500m, day1.AddHours(4), day1.AddHours(4.5), "NPR");

        var sumUsHist = DailyWorkerProductivitySummary.CreateWithScheduleContext(
            workerNpId, usFacId, "Outbound", day2, true, 480m, 30m, "FacilityCalendar", "2026-06-11", "America/New_York", true, "WorkingDay", 25m, "USD");
        sumUsHist.RecordTaskExecution(40, 4, 0, 0, 1800m, 1800m, 25m, day2.AddHours(10), day2.AddHours(10.5), "USD");

        ctx.DailyWorkerProductivitySummaries.AddRange(sumNp, sumUsHist);
        await ctx.SaveChangesAsync();

        // Facility-scoped Staff at NP with WorkforceView ONLY (NO WorkforceCostView)
        var npManagerCtx = new TestCurrentUserContext
        {
            UserId = workerNpId,
            UserType = UserType.Staff,
            FacilityId = npFacId,
            PermissionsList = [Permissions.Analytics.WorkforceView]
        };
        var query = new AnalyticsQueryService(ctx, npManagerCtx, NullLogger<AnalyticsQueryService>.Instance);
        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);
        var auth = AnalyticsTestAuthHelper.CreateAnalyticsAuth(ctx, npManagerCtx);
        var controller = new WorkforceAnalyticsController(query, proj, auth, ctx);

        // Must return ONLY the NP row (SQL-filtered) and NULL monetary fields (never 0!)
        var prodRes = Assert.IsType<OkObjectResult>(await controller.GetWorkerProductivity(workerNpId, day1, day2, CancellationToken.None));
        var prodRows = Assert.IsAssignableFrom<IReadOnlyList<WorkerProductivityDto>>(prodRes.Value);
        Assert.Single(prodRows);
        Assert.Equal(npFacId, prodRows[0].FacilityId);
        Assert.Null(prodRows[0].HourlyWageRate);
        Assert.Null(prodRows[0].TotalLaborCost);
        Assert.Null(prodRows[0].CurrencyCode);

        // Must reject direct labor cost analysis call (HTTP 403 / ForbiddenException)
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            controller.GetLaborCostAnalysis(npFacId, day1, day2, CancellationToken.None));

        // Must reject querying a worker assigned to US facility
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            controller.GetWorkerProductivity(workerUsId, day1, day2, CancellationToken.None));
    }

    [Fact]
    public async Task P753_F01_WorkingHoliday_NonWorkingHoliday_RestDay_MissingBreak_ZeroBreak_InvalidTimezone_ZoneExclusion_AndDst()
    {
        var (dbName, npFacId, usFacId, _, _, _, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        // 1. Invalid timezone facility MUST NOT silently become authoritative UTC
        var badTzFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "BAD-TZ", Name = "Bad TZ", CountryCode = "US", Timezone = "Mars/Olympus_Mons", IsActive = true };
        var zoneSpecificId = Guid.NewGuid();
        ctx.Facilities.Add(badTzFac);
        ctx.HolidayCalendars.AddRange(
            // Non-working holiday on Monday 2026-06-08 in Nepal
            HolidayCalendar.Create("NP", HolidayScope.Facility, new DateOnly(2026, 6, 8), "Dashain Closure", facilityId: npFacId, isWorkingDayOverride: false),
            // Working holiday override on Saturday 2026-06-13 in Nepal (normally rest day!)
            HolidayCalendar.Create("NP", HolidayScope.Facility, new DateOnly(2026, 6, 13), "Peak Saturday Override", facilityId: npFacId, isWorkingDayOverride: true));
        // Zone-specific standard with 600m shift & 15m break (MUST be excluded when zoneId == null!)
        ctx.LaborStandardProfiles.Add(LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound", 20m,
            facilityId: npFacId, zoneId: zoneSpecificId,
            effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: 600m, defaultScheduledBreakMinutes: 15m));
        // US facility standard with shift 480m and NULL break -> MUST fail closed (UnavailableMissingBreakConfig)!
        ctx.LaborStandardProfiles.Add(LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound", 20m,
            facilityId: usFacId,
            effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: 480m, defaultScheduledBreakMinutes: null));
        await ctx.SaveChangesAsync();

        // Invalid timezone fails closed
        var badTzCtx = await WorkforceScheduleContextResolver.ResolveAsync(ctx, badTzFac.Id, new DateTime(2026, 6, 8, 10, 0, 0, DateTimeKind.Utc));
        Assert.False(badTzCtx.IsTimezoneValid);
        Assert.False(badTzCtx.HasAuthoritativeSchedule);
        Assert.Equal("UnavailableInvalidTimezone", badTzCtx.ShiftMinutesSource);

        // Non-working holiday fails closed on schedule (does not treat opening hours as worker attendance)
        var nonWorkHol = await WorkforceScheduleContextResolver.ResolveAsync(ctx, npFacId, new DateTime(2026, 6, 8, 5, 0, 0, DateTimeKind.Utc), "Outbound", WarehouseLaborActivityType.Picking, zoneSpecificId);
        Assert.False(nonWorkHol.IsWorkingDay);
        Assert.False(nonWorkHol.HasAuthoritativeSchedule);
        Assert.Equal("UnavailableHolidayNonWorkingDay", nonWorkHol.ShiftMinutesSource);

        // Working holiday override on Saturday IS a working day and applies zone-specific standard when zoneId matches
        var workHol = await WorkforceScheduleContextResolver.ResolveAsync(ctx, npFacId, new DateTime(2026, 6, 13, 5, 0, 0, DateTimeKind.Utc), "Outbound", WarehouseLaborActivityType.Picking, zoneSpecificId);
        Assert.True(workHol.IsWorkingDay);
        Assert.True(workHol.HasAuthoritativeSchedule);
        Assert.Equal(600m, workHol.TotalShiftMinutes);
        Assert.Equal(15m, workHol.ScheduledBreakMinutes);

        // Zone-specific standard MUST be excluded when zoneId == null!
        var noZone = await WorkforceScheduleContextResolver.ResolveAsync(ctx, npFacId, new DateTime(2026, 6, 13, 5, 0, 0, DateTimeKind.Utc), "Outbound", WarehouseLaborActivityType.Picking, zoneId: null);
        Assert.NotEqual(600m, noZone.TotalShiftMinutes);
        Assert.Equal("UnavailableMissingBreakConfig", noZone.ShiftMinutesSource);

        // Missing break config (null) MUST NOT silently become 0m
        var missingBreak = await WorkforceScheduleContextResolver.ResolveAsync(ctx, usFacId, new DateTime(2026, 6, 8, 15, 0, 0, DateTimeKind.Utc), "Outbound", WarehouseLaborActivityType.Picking);
        Assert.False(missingBreak.HasAuthoritativeSchedule);
        Assert.False(missingBreak.HasAuthoritativeBreakConfig);
        Assert.Equal("UnavailableMissingBreakConfig", missingBreak.ShiftMinutesSource);

        // Deterministic DST nonexistent (2026-03-08 02:30 America/New_York) and ambiguous (2026-11-01 01:30 America/New_York) handling
        var nyTz = WorkforceScheduleContextResolver.ResolveTimeZoneInfo("America/New_York");
        var springGapUtc = WorkforceScheduleContextResolver.ConvertLocalWallTimeToUtcDeterministic(new DateTime(2026, 3, 8, 2, 30, 0), nyTz);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), springGapUtc); // Advances to 03:00 EDT = 07:00 UTC

        var fallAmbUtc = WorkforceScheduleContextResolver.ConvertLocalWallTimeToUtcDeterministic(new DateTime(2026, 11, 1, 1, 30, 0), nyTz);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), fallAmbUtc); // Earlier EDT (-04:00) = 05:30 UTC
    }

    [Fact]
    public async Task P753_F02_HistoricalRecalculation_PreservesEventTimeSchedule_OvernightSingleDenominator_AndIdempotency()
    {
        var (dbName, npFacId, _, _, workerNpId, _, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);

        // Seed initial standard with 480m shift / 30m break
        var std = LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound", 20m, secondsPerUnit: 4m,
            facilityId: npFacId, effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: 480m, defaultScheduledBreakMinutes: 30m);
        await proj.UpsertLaborStandardProfileAsync(std);

        var day = new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc);
        await proj.ProcessWorkerTaskExecutionAsync(
            Guid.NewGuid(), 1, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
            workerNpId, npFacId, "Outbound", 100, 10, 0, 0, day.AddHours(4), day.AddHours(5),
            hourlyWageRate: 500m, wageCurrencyCode: "NPR");

        // Now alter standard shift to 300m -> HistoricalReconstruction MUST keep original event-time 480m/30m!
        std.DefaultShiftMinutes = 300m;
        await ctx.SaveChangesAsync();

        var r1 = await proj.RecalculateFacilityWorkforceSummariesAsync(npFacId, day, day, allowEstimatedReevaluation: false);
        var r2 = await proj.RecalculateFacilityWorkforceSummariesAsync(npFacId, day, day, allowEstimatedReevaluation: false);
        Assert.Equal("HistoricalReconstruction", r1.EvaluationMode);
        Assert.Equal(1, r1.SummariesRecalculated);
        Assert.Equal(1, r2.SummariesRecalculated);

        var rebuilt = await ctx.DailyWorkerProductivitySummaries.SingleAsync(s => s.WorkerUserId == workerNpId && s.DateUtc == day);
        Assert.Equal(480m, rebuilt.TotalShiftMinutes);
        Assert.Equal(30m, rebuilt.ScheduledBreakMinutes);
        Assert.Equal("HistoricalReconstruction", rebuilt.EvaluationMode);

        // Overnight shift spanning 2 UTC dates: denominator assigned strictly ONCE!
        var nightWorker = Guid.NewGuid();
        var log1 = WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, nightWorker, npFacId, "Outbound", 20, 2, 0, 0,
            new DateTime(2026, 6, 10, 22, 30, 0, DateTimeKind.Utc), new DateTime(2026, 6, 10, 23, 30, 0, DateTimeKind.Utc),
            3600m, 500m, currencyCode: "NPR", facilityLocalDate: "2026-06-10",
            eventShiftMinutes: 480m, eventScheduledBreakMinutes: 30m, eventHasAuthoritativeSchedule: true,
            eventShiftMinutesSource: "FacilityCalendar", eventFacilityTimezone: "UTC", eventIsWorkingDay: true,
            eventCalendarStatus: "WorkingDay", eventIsOvernightShift: true);
        var log2 = WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, nightWorker, npFacId, "Outbound", 20, 2, 0, 0,
            new DateTime(2026, 6, 11, 1, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 11, 2, 0, 0, DateTimeKind.Utc),
            3600m, 500m, currencyCode: "NPR", facilityLocalDate: "2026-06-10",
            eventShiftMinutes: 480m, eventScheduledBreakMinutes: 30m, eventHasAuthoritativeSchedule: true,
            eventShiftMinutesSource: "FacilityCalendar", eventFacilityTimezone: "UTC", eventIsWorkingDay: true,
            eventCalendarStatus: "WorkingDay", eventIsOvernightShift: true);
        ctx.WorkerTaskExecutionLogs.AddRange(log1, log2);
        await ctx.SaveChangesAsync();

        await proj.RecalculateFacilityWorkforceSummariesAsync(npFacId, new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 11, 0, 0, 0, DateTimeKind.Utc));
        var nightSums = await ctx.DailyWorkerProductivitySummaries
            .Where(s => s.WorkerUserId == nightWorker)
            .OrderBy(s => s.DateUtc)
            .ToListAsync();
        Assert.Equal(2, nightSums.Count);
        Assert.Equal(480m, nightSums[0].TotalShiftMinutes);
        Assert.True(nightSums[0].HasAuthoritativeSchedule);
        Assert.Equal(0m, nightSums[1].TotalShiftMinutes);
        Assert.False(nightSums[1].HasAuthoritativeSchedule);
        Assert.Equal("OvernightContinuationSplit", nightSums[1].ShiftMinutesSource);
    }

    [Fact]
    public async Task P753_F03_WorkerSpecificIdleCost_UnequalWages_NoDuplicateMultiCurrencyIdle_AndStandardWageVariance()
    {
        var (dbName, npFacId, _, _, workerA, workerB, workerNoWage) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var stdProf = LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound", 0m, secondsPerUnit: 36m,
            facilityId: npFacId, effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            currencyCode: "NPR", standardHourlyWageRate: 400m);
        ctx.LaborStandardProfiles.Add(stdProf);

        var t0 = new DateTime(2026, 6, 14, 4, 0, 0, DateTimeKind.Utc);
        // Worker A: 1h actual, 1h std @ 600 NPR/hr -> 600 NPR direct; 30m idle -> MUST cost 300 NPR (0.5 * 600, NOT avg of 600 & 300 = 450!)
        // Worker B: 1h actual, 1h std @ 300 NPR/hr -> 300 NPR direct; 0m idle
        // Worker C (no wage): 30m idle -> MUST be unpriced (never borrow A/B's wage!)
        ctx.WorkerTaskExecutionLogs.AddRange(
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerA, npFacId, "Outbound", 100, 10, 0, 0, t0, t0.AddHours(1), 3600m, hourlyWageRate: 600m, standardProfileId: stdProf.Id, currencyCode: "NPR"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerB, npFacId, "Outbound", 100, 10, 0, 0, t0, t0.AddHours(1), 3600m, hourlyWageRate: 300m, standardProfileId: stdProf.Id, currencyCode: "NPR"));
        ctx.WorkerIdleIntervalRecords.AddRange(
            WorkerIdleIntervalRecord.Create(workerA, npFacId, "Outbound", t0.AddHours(1), t0.AddHours(1.5), LaborIdleTimeReason.WaitingForReplenishment),
            WorkerIdleIntervalRecord.Create(workerNoWage, npFacId, "Outbound", t0.AddHours(1), t0.AddHours(1.5), LaborIdleTimeReason.SystemDowntime));
        await ctx.SaveChangesAsync();

        var query = new AnalyticsQueryService(
            ctx,
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            NullLogger<AnalyticsQueryService>.Instance);

        var cost = await query.GetLaborCostAnalysisAsync(npFacId, t0.AddHours(-1), t0.AddHours(4));
        Assert.Equal("EstimatedWorkerNearestTask12h", cost.IdleCostAllocationMethod);
        Assert.Equal(900.00m, cost.AuthoritativeDirectProductiveCost); // 600 + 300
        Assert.Equal(0.00m, cost.AuthoritativeIdleTimeCost);           // No immutable interval-time wage on idle records
        Assert.Equal(900.00m, cost.AuthoritativeTotalLaborCost);       // Authoritative total NEVER includes estimated idle!
        Assert.Equal(300.00m, cost.EstimatedIdleTimeCost);             // 0.5h * 600 NPR (Worker A's own wage, NOT facility average 450!)
        Assert.Equal(1200.00m, cost.EstimatedTotalLaborCost);          // 900 + 300 explicitly labeled as estimated
        Assert.Equal(30.00m, cost.UnpricedIdleMinutes);                // Worker C's 30m idle stays unpriced!
        Assert.Equal(1, cost.UnpricedIdleIntervalCount);
        Assert.Equal("PartialCoverage", cost.ValuationStatus);
        // Configured standard wage cost: 2 std hours * 400 NPR = 800 NPR; StandardWageRateVariance = 900 - 800 = +100 NPR
        Assert.Equal(800.00m, cost.ConfiguredStandardWageCost);
        Assert.Equal(100.00m, cost.StandardWageRateVariance);
    }

    [Fact]
    public async Task P753_F04_LegacyNullScheduleProvenance_NeverTreatedAsAuthoritative()
    {
        var (dbName, npFacId, _, _, workerNpId, workerUsId, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var day = new DateTime(2026, 6, 16, 0, 0, 0, DateTimeKind.Utc);
        // Legacy pre-migration row: HasAuthoritativeSchedule == null, default 480m/30m
        var legacyRow = DailyWorkerProductivitySummary.Create(workerNpId, npFacId, "Outbound", day, totalShiftMinutes: 480m, scheduledBreakMinutes: 30m);
        legacyRow.RecordTaskExecution(100, 10, 0, 0, 3600m, 3600m, 500m, currencyCode: "NPR");
        Assert.Null(legacyRow.HasAuthoritativeSchedule);

        ctx.DailyWorkerProductivitySummaries.Add(legacyRow);
        await ctx.SaveChangesAsync();

        var query = new AnalyticsQueryService(
            ctx,
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            NullLogger<AnalyticsQueryService>.Instance);

        var facSum = await query.GetFacilityWorkforceSummaryAsync(npFacId, day);
        Assert.False(facSum.HasAuthoritativeSchedule);
        Assert.False(facSum.IsUtilizationAvailable);
        Assert.Equal("LegacyUnknownProvenance", facSum.ScheduleBasis);
        Assert.Equal(0m, facSum.ScheduleCoveragePercent);
        Assert.Equal(1, facSum.UnscheduledSummaryCount);
        // Physical metrics remain preserved!
        Assert.Equal(100, facSum.TotalUnitsProcessed);
        Assert.Equal(100.00m, facSum.BlendedLaborEfficiencyPercent);

        var workerRows = await query.GetWorkerProductivityAsync(workerNpId, day, day);
        Assert.Single(workerRows);
        Assert.False(workerRows[0].HasAuthoritativeSchedule);
        Assert.False(workerRows[0].IsUtilizationAvailable);
        Assert.Equal("LegacyUnknownProvenance", workerRows[0].ScheduleBasis);
    }

    [Fact]
    public async Task P753_F05_And_F06_StandardsMonetaryConfigAuth_OverlapRejection_AndNoCurrencyOnlyRedenomination()
    {
        var (dbName, npFacId, _, _, workerNpId, _, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        // Staff with WorkforceManageStandards ONLY (NO WorkforceCostView)
        var opsMgrCtx = new TestCurrentUserContext
        {
            UserId = workerNpId,
            UserType = UserType.Staff,
            FacilityId = npFacId,
            PermissionsList = [Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceManageStandards]
        };
        var opsQuery = new AnalyticsQueryService(ctx, opsMgrCtx, NullLogger<AnalyticsQueryService>.Instance);
        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);
        var opsAuth = AnalyticsTestAuthHelper.CreateAnalyticsAuth(ctx, opsMgrCtx);
        var opsController = new WorkforceAnalyticsController(opsQuery, proj, opsAuth, ctx);

        // P753-F05: WorkforceManageStandards WITHOUT WorkforceCostView MUST be rejected (403) when setting wage/currency!
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            opsController.CreateOrUpdateStandardProfile(new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Picking, "Outbound", 20m, FacilityId: npFacId,
                CurrencyCode: "NPR", StandardHourlyWageRate: 500m), CancellationToken.None));

        // Operational non-monetary standard creation succeeds for WorkforceManageStandards!
        var opsCreated = Assert.IsType<CreatedAtActionResult>(await opsController.CreateOrUpdateStandardProfile(
            new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Packing, "Packing", 25m, FacilityId: npFacId, Version: 1,
                EffectiveFromUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), CancellationToken.None));
        var opsStd = Assert.IsType<LaborStandardProfileDto>(opsCreated.Value);

        // P753-F06: Overlapping active interval for same scope MUST be rejected!
        await Assert.ThrowsAsync<ValidationException>(() =>
            opsController.CreateOrUpdateStandardProfile(new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Packing, "Packing", 30m, FacilityId: npFacId, Version: 2,
                EffectiveFromUtc: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)), CancellationToken.None));

        // Full cost+standards manager (separate Staff user at NP with both WorkforceManageStandards + WorkforceCostView)
        // can create a monetary standard, but currency-only redenomination MUST be rejected!
        var finMgr = new User { Id = Guid.NewGuid(), Email = "fin.mgr.np@3pl.test", FirstName = "Fin", LastName = "Manager", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active, PasswordHash = "hash" };
        ctx.Users.Add(finMgr);
        await ctx.SaveChangesAsync();

        var finMgrCtx = new TestCurrentUserContext
        {
            UserId = finMgr.Id,
            UserType = UserType.Staff,
            FacilityId = npFacId,
            PermissionsList = [Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceManageStandards, Permissions.Analytics.WorkforceCostView]
        };
        var finController = new WorkforceAnalyticsController(
            new AnalyticsQueryService(ctx, finMgrCtx, NullLogger<AnalyticsQueryService>.Instance),
            proj,
            AnalyticsTestAuthHelper.CreateAnalyticsAuth(ctx, finMgrCtx),
            ctx);

        var finCreated = Assert.IsType<CreatedAtActionResult>(await finController.CreateOrUpdateStandardProfile(
            new CreateLaborStandardProfileRequest(
                WarehouseLaborActivityType.Putaway, "Inbound", 40m, FacilityId: npFacId, Version: 1,
                EffectiveFromUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CurrencyCode: "NPR", StandardHourlyWageRate: 450m), CancellationToken.None));
        var finStd = Assert.IsType<LaborStandardProfileDto>(finCreated.Value);

        await Assert.ThrowsAsync<ValidationException>(() =>
            finController.UpdateStandardProfile(finStd.Id, new UpdateLaborStandardProfileRequest(CurrencyCode: "USD"), CancellationToken.None));

        // Unused standard CAN be deactivated cleanly
        var deactivated = Assert.IsType<OkObjectResult>(await opsController.UpdateStandardProfile(
            opsStd.Id, new UpdateLaborStandardProfileRequest(IsActive: false), CancellationToken.None));
        Assert.False(Assert.IsType<LaborStandardProfileDto>(deactivated.Value).IsActive);
    }

    [Fact]
    public async Task P753_F02_R01_OvernightShift_DateRangeIndependent_ReverseOrder_MissingProvenance_AndTomorrowRejection()
    {
        var (dbName, _, _, _, workerId, _, _) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var nightFac = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-NIGHT-R01",
            Name = "Overnight Invariance Hub",
            CountryCode = "US",
            Timezone = "UTC",
            DefaultCurrencyCode = "USD",
            IsActive = true
        };
        ctx.Facilities.Add(nightFac);
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(
            nightFac.Id, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null,
            "Saturday,Sunday", new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), new TimeSpan(5, 0, 0), allowOvernight: true));
        ctx.LaborStandardProfiles.Add(LaborStandardProfile.Create(
            WarehouseLaborActivityType.Picking, "Outbound", 0m, secondsPerUnit: 36m,
            facilityId: nightFac.Id, effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            defaultShiftMinutes: 480m, defaultScheduledBreakMinutes: 30m,
            currencyCode: "USD", standardHourlyWageRate: 25m));
        await ctx.SaveChangesAsync();

        var proj = new AnalyticsProjectionService(ctx, NullLogger<AnalyticsProjectionService>.Instance);
        var query = new AnalyticsQueryService(ctx, new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] }, NullLogger<AnalyticsQueryService>.Instance);

        var day1 = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc);

        // Two tasks in ONE overnight shift (22:00-06:00 UTC) spanning UTC Day 1 and UTC Day 2
        await proj.ProcessWorkerTaskExecutionAsync(Guid.NewGuid(), 1, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
            workerId, nightFac.Id, "Outbound", 100, 10, 0, 0,
            new DateTime(2026, 6, 8, 22, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 8, 23, 0, 0, DateTimeKind.Utc),
            hourlyWageRate: 25m, wageCurrencyCode: "USD");
        await proj.ProcessWorkerTaskExecutionAsync(Guid.NewGuid(), 2, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
            workerId, nightFac.Id, "Outbound", 100, 10, 0, 0,
            new DateTime(2026, 6, 9, 1, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 9, 2, 0, 0, DateTimeKind.Utc),
            hourlyWageRate: 25m, wageCurrencyCode: "USD");

        async Task AssertInvarianceAsync()
        {
            var sums = await ctx.DailyWorkerProductivitySummaries.AsNoTracking()
                .Where(s => s.FacilityId == nightFac.Id && s.WorkerUserId == workerId)
                .OrderBy(s => s.DateUtc)
                .ToListAsync();
            Assert.Equal(2, sums.Count);
            Assert.Equal(480m, sums[0].TotalShiftMinutes);
            Assert.True(sums[0].HasAuthoritativeSchedule);
            Assert.Equal(60m, sums[0].ProductiveWorkMinutes);
            Assert.Equal(0m, sums[1].TotalShiftMinutes);
            Assert.False(sums[1].HasAuthoritativeSchedule);
            Assert.Equal("OvernightContinuationSplit", sums[1].ShiftMinutesSource);
            Assert.Equal(60m, sums[1].ProductiveWorkMinutes);

            // Aggregated roster across [Day 1, Day 2]: numerator = 60 + 60 = 120m, single denominator = 450m -> 26.67%!
            var roster = await query.GetFacilityWorkersAsync(nightFac.Id, day1, day2);
            var w = Assert.Single(roster);
            Assert.True(w.IsUtilizationAvailable);
            Assert.Equal(26.67m, w.UtilizationPercent);

            // Querying Day 2 alone: denominator is unavailable (0m), productive time remains intact!
            var day2Sum = await query.GetFacilityWorkforceSummaryAsync(nightFac.Id, day2);
            Assert.False(day2Sum.IsUtilizationAvailable);
            Assert.Equal(1.0m, day2Sum.TotalProductiveHours);
        }

        // 1. Both dates together
        await proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, day1, day2);
        await AssertInvarianceAsync();

        // 2. Day 2 independently MUST NOT duplicate the 480m denominator!
        await proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, day2, day2);
        await AssertInvarianceAsync();

        // 3. Day 1 independently
        await proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, day1, day1);
        await AssertInvarianceAsync();

        // 4. Reverse order (Day 2 then Day 1)
        await proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, day2, day2);
        await proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, day1, day1);
        await AssertInvarianceAsync();

        // 5. Missing overnight shift identity (FacilityLocalDate = null) -> fail closed!
        var day3 = new DateTime(2026, 6, 12, 0, 0, 0, DateTimeKind.Utc);
        ctx.WorkerTaskExecutionLogs.Add(WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerId, nightFac.Id, "Outbound", 50, 5, 0, 0,
            day3.AddHours(1), day3.AddHours(2), 1800m, 25m, currencyCode: "USD",
            facilityLocalDate: null, eventShiftMinutes: 480m, eventScheduledBreakMinutes: 30m,
            eventHasAuthoritativeSchedule: true, eventShiftMinutesSource: "LaborStandardProfile",
            eventFacilityTimezone: "UTC", eventIsWorkingDay: true, eventCalendarStatus: "WorkingDay",
            eventIsOvernightShift: true));
        await ctx.SaveChangesAsync();
        await proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, day3, day3);
        var missingProvSum = await ctx.DailyWorkerProductivitySummaries.AsNoTracking()
            .SingleAsync(s => s.FacilityId == nightFac.Id && s.DateUtc == day3);
        Assert.False(missingProvSum.HasAuthoritativeSchedule);
        Assert.Equal(0m, missingProvSum.TotalShiftMinutes);
        Assert.Equal("UnavailableOvernightShiftProvenance", missingProvSum.ShiftMinutesSource);

        // 6. Tomorrow and future UTC dates MUST be rejected!
        var tomorrow = DateTime.UtcNow.Date.AddDays(1);
        await Assert.ThrowsAsync<ValidationException>(() =>
            proj.RecalculateFacilityWorkforceSummariesAsync(nightFac.Id, tomorrow, tomorrow));
    }

    [Fact]
    public async Task P753_F03_R01_AuthoritativeVsEstimatedIdle_WageAndCurrencyChanges_EqualDistanceConflicts_BoundarySpanning()
    {
        var (dbName, npFacId, _, _, workerA, workerB, workerC) = await SeedMultiCountryEnvironmentAsync();
        using var ctx = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            dbName);

        var t0 = new DateTime(2026, 6, 15, 4, 0, 0, DateTimeKind.Utc);
        var query = new AnalyticsQueryService(
            ctx,
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            NullLogger<AnalyticsQueryService>.Instance);

        // 1. Authoritative interval-time wage (Worker A: 1h @ NPR 200 direct + 30m authoritative idle @ NPR 240 = NPR 120 auth idle)
        //    + ScheduledBreak (30m -> MUST be excluded!)
        ctx.WorkerTaskExecutionLogs.Add(WorkerTaskExecutionLog.Create(
            Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerA, npFacId, "Outbound", 100, 10, 0, 0,
            t0, t0.AddHours(1), 3600m, hourlyWageRate: 200m, currencyCode: "NPR"));
        ctx.WorkerIdleIntervalRecords.AddRange(
            WorkerIdleIntervalRecord.Create(workerA, npFacId, "Outbound", t0.AddHours(1), t0.AddHours(1.5),
                LaborIdleTimeReason.WaitingForReplenishment, hourlyWageRate: 240m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeIntervalWage"),
            WorkerIdleIntervalRecord.Create(workerA, npFacId, "Outbound", t0.AddHours(1.5), t0.AddHours(2.0),
                LaborIdleTimeReason.ScheduledBreak, hourlyWageRate: 240m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeIntervalWage"));

        // 2. Worker B: wage changes within window (NPR 300 before idle, NPR 500 after idle) -> interval spanning wage boundary MUST be Ambiguous!
        //    Plus equal-distance same-currency conflict (30m gap before @ NPR 300, 30m gap after @ NPR 500) -> Ambiguous!
        ctx.WorkerTaskExecutionLogs.AddRange(
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerB, npFacId, "Outbound", 100, 10, 0, 0,
                t0, t0.AddHours(1), 3600m, hourlyWageRate: 300m, currencyCode: "NPR"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerB, npFacId, "Outbound", 100, 10, 0, 0,
                t0.AddHours(2.5), t0.AddHours(3.5), 3600m, hourlyWageRate: 500m, currencyCode: "NPR"));
        ctx.WorkerIdleIntervalRecords.Add(
            WorkerIdleIntervalRecord.Create(workerB, npFacId, "Outbound", t0.AddHours(1.5), t0.AddHours(2.0), LaborIdleTimeReason.SystemDowntime));

        // 3. Worker C: currency change across equal distance (NPR 400 before, USD 20 after) -> Ambiguous, ZERO duplicate cross-currency attribution!
        ctx.WorkerTaskExecutionLogs.AddRange(
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerC, npFacId, "Outbound", 100, 10, 0, 0,
                t0, t0.AddHours(1), 3600m, hourlyWageRate: 400m, currencyCode: "NPR"),
            WorkerTaskExecutionLog.Create(Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerC, npFacId, "Outbound", 100, 10, 0, 0,
                t0.AddHours(2.5), t0.AddHours(3.5), 3600m, hourlyWageRate: 20m, currencyCode: "USD"));
        ctx.WorkerIdleIntervalRecords.Add(
            WorkerIdleIntervalRecord.Create(workerC, npFacId, "Outbound", t0.AddHours(1.5), t0.AddHours(2.0), LaborIdleTimeReason.SystemDowntime));

        // 4. Worker A: idle interval 20 hours later (outside +/- 12h applicability window) -> Unpriced (not extrapolated!)
        ctx.WorkerIdleIntervalRecords.Add(
            WorkerIdleIntervalRecord.Create(workerA, npFacId, "Outbound", t0.AddHours(22), t0.AddHours(22.5), LaborIdleTimeReason.WaitingForReplenishment));

        // 5. Worker A: unambiguous non-waged idle within +/- 12h (at t0+2.5h, 1.5h after t0+1h task, no conflicting later log) -> Estimated NPR 100 (0.5h * 200)
        ctx.WorkerIdleIntervalRecords.Add(
            WorkerIdleIntervalRecord.Create(workerA, npFacId, "Outbound", t0.AddHours(2.5), t0.AddHours(3.0), LaborIdleTimeReason.WaitingForReplenishment));

        await ctx.SaveChangesAsync();

        var cost = await query.GetLaborCostAnalysisAsync(npFacId, t0.AddHours(-1), t0.AddHours(24));
        Assert.True(cost.IsMixedCurrency);
        Assert.Equal("MixedAuthoritativeAndEstimated", cost.IdleCostAllocationMethod);
        Assert.Equal(30.00m, cost.ExcludedScheduledBreakMinutes);
        Assert.Equal(30.00m, cost.EstimatedIdleMinutes);
        Assert.Equal(1, cost.EstimatedIdleIntervalCount);
        Assert.Equal(60.00m, cost.AmbiguousIdleMinutes);       // Worker B (30m) + Worker C (30m)
        Assert.Equal(2, cost.AmbiguousIdleIntervalCount);
        Assert.Equal(90.00m, cost.UnpricedIdleMinutes);        // Worker B (30m) + Worker C (30m) + Worker A >12h (30m)
        Assert.Equal(3, cost.UnpricedIdleIntervalCount);

        var nprPart = Assert.Single(cost.CurrencyPartitions, p => p.CurrencyCode == "NPR");
        Assert.Equal(1400.00m, nprPart.DirectProductiveCost);       // 200 + 300 + 500 + 400
        Assert.Equal(120.00m, nprPart.AuthoritativeIdleTimeCost);   // Worker A authoritative 30m @ 240
        Assert.Equal(1520.00m, nprPart.AuthoritativeTotalLaborCost);// 1400 + 120 (NO estimated idle merged!)
        Assert.Equal(100.00m, nprPart.EstimatedIdleTimeCost);       // Worker A estimated 30m @ 200
        Assert.Equal(1620.00m, nprPart.EstimatedTotalLaborCost);    // 1520 + 100

        var usdPart = Assert.Single(cost.CurrencyPartitions, p => p.CurrencyCode == "USD");
        Assert.Equal(20.00m, usdPart.DirectProductiveCost);
        Assert.Equal(0.00m, usdPart.AuthoritativeIdleTimeCost);
        Assert.Equal(0.00m, usdPart.EstimatedIdleTimeCost);         // Zero duplicate cross-currency attribution!
        Assert.Equal(20.00m, usdPart.AuthoritativeTotalLaborCost);
    }
}
