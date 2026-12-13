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

        // Germany (third country EUR) on Monday 2026-06-08 09:00-10:00 UTC (11:00-12:00 CEST)
        // Uses FacilityCalendar (510m shift, 0m break) -> Utilization = 60 / 510 * 100 = 11.76%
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
        Assert.Equal(250.00m, npCost.AuthoritativeIdleTimeCost); // Only 30m non-break idle * 500 NPR/hr = 250 NPR (ScheduledBreak excluded!)
        Assert.Equal(750.00m, npCost.AuthoritativeTotalLaborCost);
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

        // Overnight shift: 22:00 to 06:00 local time
        ctx.FacilityCalendars.Add(FacilityCalendar.Create(
            usFac.Id,
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            effectiveToUtc: null,
            weeklyRestDaysCsv: "Sunday",
            workdayStartLocalTime: new TimeSpan(22, 0, 0),
            workdayEndLocalTime: new TimeSpan(6, 0, 0),
            defaultCutoffLocalTime: new TimeSpan(5, 0, 0),
            allowOvernight: true));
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

        // Update standard to v2 and deactivate via PUT -> historical log MUST keep v1 & original StandardDurationSeconds!
        var putRes = Assert.IsType<OkObjectResult>(await controller.UpdateStandardProfile(
            v1Dto.Id,
            new UpdateLaborStandardProfileRequest(BaseSetupSeconds: 99m, Version: 2, IsActive: false),
            CancellationToken.None));
        var updatedDto = Assert.IsType<LaborStandardProfileDto>(putRes.Value);
        Assert.Equal(2, updatedDto.Version);
        Assert.False(updatedDto.IsActive);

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
}
