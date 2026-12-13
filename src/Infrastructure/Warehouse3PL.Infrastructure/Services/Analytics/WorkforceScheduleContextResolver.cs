using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

public sealed record ResolvedWorkforceScheduleContext(
    Guid FacilityId,
    string FacilityTimezone,
    string FacilityLocalDate,
    DateOnly LocalWorkingDate,
    bool HasAuthoritativeSchedule,
    decimal TotalShiftMinutes,
    decimal ScheduledBreakMinutes,
    string ShiftMinutesSource,
    bool IsOvernightShift,
    bool? IsWorkingDay,
    string CalendarStatus,
    string? ReportingCurrencyCode,
    string? CountryCode);

/// <summary>
/// Phase 7.5.3: Authoritative multi-country workforce schedule, timezone, working-calendar,
/// holiday, DST, overnight-shift, and currency reference resolver.
/// Zero hardcoded country branches, zero hardcoded 480m/30m fallbacks, fail-closed CurrencyMaster validation.
/// </summary>
public static class WorkforceScheduleContextResolver
{
    public static TimeZoneInfo ResolveTimeZoneInfo(string? timezoneId)
    {
        if (string.IsNullOrWhiteSpace(timezoneId))
            return TimeZoneInfo.Utc;

        var trimmed = timezoneId.Trim();
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(trimmed);
        }
        catch (TimeZoneNotFoundException)
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var windowsId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(windowsId);
                }
                catch
                {
                    // Fall through to UTC
                }
            }
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    public static async Task<bool> IsCurrencyActiveInMasterAsync(
        IApplicationDbContext dbContext,
        string? currencyCode,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(currencyCode))
            return false;

        var norm = currencyCode.Trim().ToUpperInvariant();
        if (norm.Length != 3 || !norm.All(char.IsLetter))
            return false;

        return await dbContext.Currencies
            .AsNoTracking()
            .AnyAsync(c => c.CurrencyCode == norm && c.IsActive, ct);
    }

    public static async Task<string?> ResolveFacilityReportingCurrencyAsync(
        IApplicationDbContext dbContext,
        Guid facilityId,
        CancellationToken ct = default)
    {
        var facility = await dbContext.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId, ct);

        if (facility == null)
            return null;

        if (!string.IsNullOrWhiteSpace(facility.DefaultCurrencyCode) &&
            await IsCurrencyActiveInMasterAsync(dbContext, facility.DefaultCurrencyCode, ct))
        {
            return facility.DefaultCurrencyCode.Trim().ToUpperInvariant();
        }

        if (facility.DefaultLegalEntityId.HasValue)
        {
            var leCurrency = await dbContext.LegalEntities
                .AsNoTracking()
                .Where(le => le.Id == facility.DefaultLegalEntityId.Value)
                .Select(le => le.DefaultCurrencyCode)
                .FirstOrDefaultAsync(ct);

            if (!string.IsNullOrWhiteSpace(leCurrency) &&
                await IsCurrencyActiveInMasterAsync(dbContext, leCurrency, ct))
            {
                return leCurrency.Trim().ToUpperInvariant();
            }
        }

        if (!string.IsNullOrWhiteSpace(facility.CountryCode))
        {
            var countryCurrency = await dbContext.CountryProfiles
                .AsNoTracking()
                .Where(cp => cp.CountryCode == facility.CountryCode && cp.IsActive)
                .Select(cp => cp.DefaultCurrencyCode)
                .FirstOrDefaultAsync(ct);

            if (!string.IsNullOrWhiteSpace(countryCurrency) &&
                await IsCurrencyActiveInMasterAsync(dbContext, countryCurrency, ct))
            {
                return countryCurrency.Trim().ToUpperInvariant();
            }
        }

        return null;
    }

    public static async Task<(decimal? Rate, DateTime? EffectiveDateUtc, string? Provenance)> TryResolveApprovedFxRateAsync(
        IApplicationDbContext dbContext,
        string sourceCurrency,
        string targetCurrency,
        DateTime asOfUtc,
        CancellationToken ct = default)
    {
        var src = sourceCurrency.Trim().ToUpperInvariant();
        var dst = targetCurrency.Trim().ToUpperInvariant();
        if (src == dst)
            return (1.0m, asOfUtc, "SameCurrencyIdentity");

        var utcAsOf = DateTime.SpecifyKind(asOfUtc, DateTimeKind.Utc);
        var direct = await dbContext.FxRateRecords
            .AsNoTracking()
            .Where(r => r.BaseCurrencyCode == src &&
                        r.QuoteCurrencyCode == dst &&
                        r.IsActive &&
                        r.ApprovalStatus == FxRateApprovalStatus.VerifiedApproved &&
                        r.EffectiveFromUtc <= utcAsOf &&
                        (r.EffectiveToUtc == null || r.EffectiveToUtc >= utcAsOf))
            .OrderByDescending(r => r.EffectiveFromUtc)
            .ThenByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (direct != null && direct.MidRate > 0m)
        {
            var effectiveRate = direct.UnitMultiplier > 1
                ? Math.Round(direct.MidRate / direct.UnitMultiplier, 8, MidpointRounding.AwayFromZero)
                : direct.MidRate;
            return (effectiveRate, direct.EffectiveFromUtc, $"ApprovedFx:{direct.SourceAuthority}:{direct.EffectiveFromUtc:yyyy-MM-dd}");
        }

        var inverse = await dbContext.FxRateRecords
            .AsNoTracking()
            .Where(r => r.BaseCurrencyCode == dst &&
                        r.QuoteCurrencyCode == src &&
                        r.IsActive &&
                        r.ApprovalStatus == FxRateApprovalStatus.VerifiedApproved &&
                        r.EffectiveFromUtc <= utcAsOf &&
                        (r.EffectiveToUtc == null || r.EffectiveToUtc >= utcAsOf))
            .OrderByDescending(r => r.EffectiveFromUtc)
            .ThenByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (inverse != null && inverse.MidRate > 0m)
        {
            var forwardRate = inverse.UnitMultiplier > 1
                ? inverse.MidRate / inverse.UnitMultiplier
                : inverse.MidRate;
            var inverted = Math.Round(1m / forwardRate, 8, MidpointRounding.AwayFromZero);
            return (inverted, inverse.EffectiveFromUtc, $"ApprovedInverseFx:{inverse.SourceAuthority}:{inverse.EffectiveFromUtc:yyyy-MM-dd}");
        }

        return (null, null, null);
    }

    /// <summary>
    /// Computes exact elapsed minutes between WorkdayStartLocalTime and WorkdayEndLocalTime on a given
    /// local date in the specified timezone, accurately accounting for overnight shifts and DST transitions.
    /// </summary>
    public static (decimal ShiftMinutes, bool IsOvernight) ComputeDstAwareShiftMinutes(
        DateOnly shiftStartLocalDate,
        TimeSpan workdayStartLocal,
        TimeSpan workdayEndLocal,
        TimeZoneInfo tz)
    {
        var isOvernight = workdayEndLocal < workdayStartLocal;
        var shiftEndLocalDate = isOvernight ? shiftStartLocalDate.AddDays(1) : shiftStartLocalDate;

        var startLocalDt = DateTime.SpecifyKind(
            shiftStartLocalDate.ToDateTime(TimeOnly.FromTimeSpan(workdayStartLocal)),
            DateTimeKind.Unspecified);
        var endLocalDt = DateTime.SpecifyKind(
            shiftEndLocalDate.ToDateTime(TimeOnly.FromTimeSpan(workdayEndLocal)),
            DateTimeKind.Unspecified);

        var startOffset = tz.GetUtcOffset(startLocalDt);
        var endOffset = tz.GetUtcOffset(endLocalDt);

        var startUtc = new DateTimeOffset(startLocalDt, startOffset).ToUniversalTime();
        var endUtc = new DateTimeOffset(endLocalDt, endOffset).ToUniversalTime();

        var elapsedMinutes = (decimal)(endUtc - startUtc).TotalMinutes;
        return (Math.Max(0m, Math.Round(elapsedMinutes, 2, MidpointRounding.AwayFromZero)), isOvernight);
    }

    public static async Task<ResolvedWorkforceScheduleContext> ResolveAsync(
        IApplicationDbContext dbContext,
        Guid facilityId,
        DateTime timestampUtc,
        string? department = null,
        WarehouseLaborActivityType? activityType = null,
        Guid? zoneId = null,
        CancellationToken ct = default)
    {
        var utc = timestampUtc.Kind == DateTimeKind.Utc
            ? timestampUtc
            : DateTime.SpecifyKind(timestampUtc, DateTimeKind.Utc);

        var facility = await dbContext.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId, ct);

        var tzId = !string.IsNullOrWhiteSpace(facility?.Timezone) ? facility!.Timezone.Trim() : "UTC";
        var tz = ResolveTimeZoneInfo(tzId);
        var localDt = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
        var localDate = DateOnly.FromDateTime(localDt);

        var reportingCurrency = await ResolveFacilityReportingCurrencyAsync(dbContext, facilityId, ct);

        // Load effective-dated active FacilityCalendar for this facility
        var calendar = await dbContext.FacilityCalendars
            .AsNoTracking()
            .Where(c => c.FacilityId == facilityId &&
                        c.IsActive &&
                        c.EffectiveFromUtc <= utc &&
                        (c.EffectiveToUtc == null || c.EffectiveToUtc >= utc))
            .OrderByDescending(c => c.EffectiveFromUtc)
            .FirstOrDefaultAsync(ct);

        var isOvernight = false;
        var shiftStartLocalDate = localDate;
        if (calendar != null && calendar.WorkdayEndLocalTime < calendar.WorkdayStartLocalTime)
        {
            isOvernight = true;
            if (localDt.TimeOfDay < calendar.WorkdayEndLocalTime)
            {
                shiftStartLocalDate = localDate.AddDays(-1);
            }
        }

        // Evaluate working day status (HolidayCalendar + FacilityCalendar WeeklyRestDaysCsv)
        bool? isWorkingDay = null;
        string calendarStatus = "CalendarNotConfigured";

        var holiday = await dbContext.HolidayCalendars
            .AsNoTracking()
            .Where(h => h.IsActive &&
                        h.HolidayDate == shiftStartLocalDate &&
                        (h.FacilityId == facilityId ||
                         (h.FacilityId == null && facility != null && h.CountryCode == facility.CountryCode)))
            .OrderByDescending(h => h.FacilityId.HasValue)
            .FirstOrDefaultAsync(ct);

        if (holiday != null)
        {
            isWorkingDay = holiday.IsWorkingDayOverride;
            calendarStatus = holiday.IsWorkingDayOverride ? "WorkingHolidayOverride" : $"Holiday:{holiday.Name}";
        }
        else if (calendar != null)
        {
            var restDays = (calendar.WeeklyRestDaysCsv ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var dayName = shiftStartLocalDate.DayOfWeek.ToString();
            var isRestDay = restDays.Any(r => string.Equals(r, dayName, StringComparison.OrdinalIgnoreCase));
            isWorkingDay = !isRestDay;
            calendarStatus = isRestDay ? $"WeeklyRestDay:{dayName}" : "WorkingDay";
        }

        // Check effective-dated LaborStandardProfile for configured shift/break minutes
        var stdQuery = dbContext.LaborStandardProfiles
            .AsNoTracking()
            .Where(p => p.IsActive &&
                        (p.FacilityId == facilityId || p.FacilityId == null) &&
                        p.EffectiveFromUtc <= utc &&
                        (p.EffectiveToUtc == null || p.EffectiveToUtc >= utc) &&
                        (p.DefaultShiftMinutes.HasValue || p.DefaultScheduledBreakMinutes.HasValue));

        if (activityType.HasValue)
            stdQuery = stdQuery.Where(p => p.ActivityType == activityType.Value);
        else if (!string.IsNullOrWhiteSpace(department))
            stdQuery = stdQuery.Where(p => p.Department == department);

        if (zoneId.HasValue)
            stdQuery = stdQuery.Where(p => p.ZoneId == zoneId.Value || p.ZoneId == null);

        var matchingStandard = await stdQuery
            .OrderBy(p => p.FacilityId.HasValue && p.ZoneId.HasValue ? 0 :
                          p.FacilityId.HasValue ? 1 :
                          p.ZoneId.HasValue ? 2 : 3)
            .ThenByDescending(p => p.DefaultShiftMinutes.HasValue)
            .ThenByDescending(p => p.Version)
            .ThenByDescending(p => p.EffectiveFromUtc)
            .FirstOrDefaultAsync(ct);

        // Priority 1: LaborStandardProfile explicit DefaultShiftMinutes
        if (matchingStandard?.DefaultShiftMinutes is > 0m)
        {
            var breakMins = matchingStandard.DefaultScheduledBreakMinutes ?? 0m;
            return new ResolvedWorkforceScheduleContext(
                facilityId,
                tzId,
                shiftStartLocalDate.ToString("yyyy-MM-dd"),
                shiftStartLocalDate,
                HasAuthoritativeSchedule: true,
                TotalShiftMinutes: matchingStandard.DefaultShiftMinutes.Value,
                ScheduledBreakMinutes: breakMins,
                ShiftMinutesSource: "LaborStandardProfile",
                IsOvernightShift: isOvernight,
                IsWorkingDay: isWorkingDay,
                CalendarStatus: calendarStatus,
                ReportingCurrencyCode: reportingCurrency,
                CountryCode: facility?.CountryCode);
        }

        // Priority 2: Active FacilityCalendar workday window (DST & overnight aware)
        if (calendar != null && calendar.WorkdayStartLocalTime != calendar.WorkdayEndLocalTime)
        {
            var (calShiftMins, calOvernight) = ComputeDstAwareShiftMinutes(
                shiftStartLocalDate,
                calendar.WorkdayStartLocalTime,
                calendar.WorkdayEndLocalTime,
                tz);

            if (calShiftMins > 0m)
            {
                var breakMins = matchingStandard?.DefaultScheduledBreakMinutes ?? 0m;
                return new ResolvedWorkforceScheduleContext(
                    facilityId,
                    tzId,
                    shiftStartLocalDate.ToString("yyyy-MM-dd"),
                    shiftStartLocalDate,
                    HasAuthoritativeSchedule: true,
                    TotalShiftMinutes: calShiftMins,
                    ScheduledBreakMinutes: breakMins,
                    ShiftMinutesSource: "FacilityCalendar",
                    IsOvernightShift: calOvernight,
                    IsWorkingDay: isWorkingDay,
                    CalendarStatus: calendarStatus,
                    ReportingCurrencyCode: reportingCurrency,
                    CountryCode: facility?.CountryCode);
            }
        }

        // No authoritative schedule configured: fail closed without fabricating 480m/30m
        return new ResolvedWorkforceScheduleContext(
            facilityId,
            tzId,
            shiftStartLocalDate.ToString("yyyy-MM-dd"),
            shiftStartLocalDate,
            HasAuthoritativeSchedule: false,
            TotalShiftMinutes: 0m,
            ScheduledBreakMinutes: 0m,
            ShiftMinutesSource: "UnavailableSchedule",
            IsOvernightShift: isOvernight,
            IsWorkingDay: isWorkingDay,
            CalendarStatus: calendarStatus,
            ReportingCurrencyCode: reportingCurrency,
            CountryCode: facility?.CountryCode);
    }
}
