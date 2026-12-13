using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

public sealed record ResolvedWorkforceScheduleContext(
    Guid FacilityId,
    string? FacilityTimezone,
    bool IsTimezoneValid,
    string? FacilityLocalDate,
    DateOnly? LocalWorkingDate,
    bool HasAuthoritativeSchedule,
    bool HasAuthoritativeBreakConfig,
    decimal TotalShiftMinutes,
    decimal ScheduledBreakMinutes,
    string ShiftMinutesSource,
    string ScheduleBasis,
    bool IsOvernightShift,
    bool? IsWorkingDay,
    string CalendarStatus,
    string? ReportingCurrencyCode,
    string? CountryCode);

/// <summary>
/// Phase 7.5.3 (P753-F01): Authoritative multi-country workforce schedule, timezone, working-calendar,
/// holiday, DST (ambiguous &amp; nonexistent local times), overnight-shift, break-config, and currency resolver.
/// Fail-closed on missing/invalid timezone, non-working holidays/rest days, missing break config, and unseeded CurrencyMaster.
/// </summary>
public static class WorkforceScheduleContextResolver
{
    /// <summary>
    /// Fail-closed timezone lookup: missing or invalid timezone NEVER silently becomes authoritative UTC.
    /// </summary>
    public static (TimeZoneInfo? TimeZone, bool IsValid, string? EffectiveId) TryResolveTimeZoneInfo(string? timezoneId)
    {
        if (string.IsNullOrWhiteSpace(timezoneId))
            return (null, false, null);

        var trimmed = timezoneId.Trim();
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(trimmed);
            return (tz, true, trimmed);
        }
        catch (TimeZoneNotFoundException)
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var windowsId))
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(windowsId);
                    return (tz, true, trimmed);
                }
                catch
                {
                    return (null, false, trimmed);
                }
            }
            return (null, false, trimmed);
        }
        catch (InvalidTimeZoneException)
        {
            return (null, false, trimmed);
        }
    }

    public static TimeZoneInfo ResolveTimeZoneInfo(string? timezoneId)
    {
        var (tz, isValid, _) = TryResolveTimeZoneInfo(timezoneId);
        return isValid && tz != null ? tz : TimeZoneInfo.Utc;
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

    public static async Task<(decimal? Rate, DateTime? EffectiveDateUtc, string? Source, string? Provenance)> TryResolveApprovedFxRateAsync(
        IApplicationDbContext dbContext,
        string sourceCurrency,
        string targetCurrency,
        DateTime asOfUtc,
        CancellationToken ct = default)
    {
        var src = sourceCurrency.Trim().ToUpperInvariant();
        var dst = targetCurrency.Trim().ToUpperInvariant();
        if (src == dst)
            return (1.0m, asOfUtc, "SameCurrencyIdentity", "SameCurrencyIdentity");

        var utcAsOf = DateTime.SpecifyKind(asOfUtc, DateTimeKind.Utc);
        var direct = await dbContext.FxRateRecords
            .AsNoTracking()
            .Where(r => r.BaseCurrencyCode == src &&
                        r.QuoteCurrencyCode == dst &&
                        r.IsActive &&
                        r.ApprovalStatus == FxRateApprovalStatus.VerifiedApproved &&
                        r.EffectiveFromUtc <= utcAsOf &&
                        (r.EffectiveToUtc == null || utcAsOf < r.EffectiveToUtc))
            .OrderByDescending(r => r.EffectiveFromUtc)
            .ThenByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (direct != null && direct.MidRate > 0m)
        {
            var effectiveRate = direct.UnitMultiplier > 1
                ? Math.Round(direct.MidRate / direct.UnitMultiplier, 8, MidpointRounding.AwayFromZero)
                : direct.MidRate;
            var source = direct.SourceAuthority.ToString();
            return (effectiveRate, direct.EffectiveFromUtc, source, $"ApprovedFx:{source}:{direct.EffectiveFromUtc:yyyy-MM-dd}");
        }

        var inverse = await dbContext.FxRateRecords
            .AsNoTracking()
            .Where(r => r.BaseCurrencyCode == dst &&
                        r.QuoteCurrencyCode == src &&
                        r.IsActive &&
                        r.ApprovalStatus == FxRateApprovalStatus.VerifiedApproved &&
                        r.EffectiveFromUtc <= utcAsOf &&
                        (r.EffectiveToUtc == null || utcAsOf < r.EffectiveToUtc))
            .OrderByDescending(r => r.EffectiveFromUtc)
            .ThenByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (inverse != null && inverse.MidRate > 0m)
        {
            var forwardRate = inverse.UnitMultiplier > 1
                ? inverse.MidRate / inverse.UnitMultiplier
                : inverse.MidRate;
            var inverted = Math.Round(1m / forwardRate, 8, MidpointRounding.AwayFromZero);
            var source = inverse.SourceAuthority.ToString();
            return (inverted, inverse.EffectiveFromUtc, source, $"ApprovedInverseFx:{source}:{inverse.EffectiveFromUtc:yyyy-MM-dd}");
        }

        return (null, null, null, null);
    }

    /// <summary>
    /// Deterministically converts a facility-local wall-clock DateTime to UTC:
    /// - Nonexistent spring-forward gap time: advances to the first valid local instant after the gap.
    /// - Ambiguous fall-back overlap time: selects the earlier (daylight-saving / larger) UTC offset.
    /// </summary>
    public static DateTimeOffset ConvertLocalWallTimeToUtcDeterministic(DateTime localUnspecified, TimeZoneInfo tz)
    {
        var dt = DateTime.SpecifyKind(localUnspecified, DateTimeKind.Unspecified);

        if (tz.IsInvalidTime(dt))
        {
            // Advance minute-by-minute past the DST spring-forward gap to the first valid local instant
            var adjusted = dt;
            for (var i = 0; i < 180 && tz.IsInvalidTime(adjusted); i++)
            {
                adjusted = adjusted.AddMinutes(1);
            }
            var offset = tz.GetUtcOffset(adjusted);
            return new DateTimeOffset(adjusted, offset).ToUniversalTime();
        }

        if (tz.IsAmbiguousTime(dt))
        {
            // Deterministically select the earlier (daylight-saving / larger) UTC offset
            var offsets = tz.GetAmbiguousTimeOffsets(dt);
            var earlierOffset = offsets.Max();
            return new DateTimeOffset(dt, earlierOffset).ToUniversalTime();
        }

        return new DateTimeOffset(dt, tz.GetUtcOffset(dt)).ToUniversalTime();
    }

    /// <summary>
    /// Computes exact elapsed minutes between WorkdayStartLocalTime and WorkdayEndLocalTime on a given
    /// local date in the specified timezone, accurately handling overnight shifts, DST transitions,
    /// nonexistent spring-forward times, and ambiguous fall-back times.
    /// </summary>
    public static (decimal ShiftMinutes, bool IsOvernight) ComputeDstAwareShiftMinutes(
        DateOnly shiftStartLocalDate,
        TimeSpan workdayStartLocal,
        TimeSpan workdayEndLocal,
        TimeZoneInfo tz)
    {
        var isOvernight = workdayEndLocal < workdayStartLocal;
        var shiftEndLocalDate = isOvernight ? shiftStartLocalDate.AddDays(1) : shiftStartLocalDate;

        var startLocalDt = shiftStartLocalDate.ToDateTime(TimeOnly.FromTimeSpan(workdayStartLocal));
        var endLocalDt = shiftEndLocalDate.ToDateTime(TimeOnly.FromTimeSpan(workdayEndLocal));

        var startUtc = ConvertLocalWallTimeToUtcDeterministic(startLocalDt, tz);
        var endUtc = ConvertLocalWallTimeToUtcDeterministic(endLocalDt, tz);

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

        var reportingCurrency = await ResolveFacilityReportingCurrencyAsync(dbContext, facilityId, ct);

        // P753-F01: Fail closed on missing or invalid facility timezone (never silently treat as authoritative UTC)
        var (tz, isTzValid, effectiveTzId) = TryResolveTimeZoneInfo(facility?.Timezone);
        if (!isTzValid || tz == null)
        {
            return new ResolvedWorkforceScheduleContext(
                facilityId,
                FacilityTimezone: effectiveTzId,
                IsTimezoneValid: false,
                FacilityLocalDate: null,
                LocalWorkingDate: null,
                HasAuthoritativeSchedule: false,
                HasAuthoritativeBreakConfig: false,
                TotalShiftMinutes: 0m,
                ScheduledBreakMinutes: 0m,
                ShiftMinutesSource: "UnavailableInvalidTimezone",
                ScheduleBasis: "UnavailableInvalidTimezone",
                IsOvernightShift: false,
                IsWorkingDay: null,
                CalendarStatus: "TimezoneNotConfigured",
                ReportingCurrencyCode: reportingCurrency,
                CountryCode: facility?.CountryCode);
        }

        var localDt = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
        var localDate = DateOnly.FromDateTime(localDt);

        // Load effective-dated active FacilityCalendar (half-open interval [EffectiveFromUtc, EffectiveToUtc))
        var calendar = await dbContext.FacilityCalendars
            .AsNoTracking()
            .Where(c => c.FacilityId == facilityId &&
                        c.IsActive &&
                        c.EffectiveFromUtc <= utc &&
                        (c.EffectiveToUtc == null || utc < c.EffectiveToUtc))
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

        // Evaluate working day status (HolidayCalendar precedence: Facility > National, then FacilityCalendar WeeklyRestDaysCsv)
        bool? isWorkingDay = null;
        bool isHolidayNonWorking = false;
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
            isHolidayNonWorking = !holiday.IsWorkingDayOverride;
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

        // P753-F01: Do NOT treat normal facility opening hours as proof a worker was scheduled on a holiday or rest day!
        if (isWorkingDay == false)
        {
            var reason = isHolidayNonWorking ? "UnavailableHolidayNonWorkingDay" : "UnavailableWeeklyRestDay";
            return new ResolvedWorkforceScheduleContext(
                facilityId,
                FacilityTimezone: effectiveTzId,
                IsTimezoneValid: true,
                FacilityLocalDate: shiftStartLocalDate.ToString("yyyy-MM-dd"),
                LocalWorkingDate: shiftStartLocalDate,
                HasAuthoritativeSchedule: false,
                HasAuthoritativeBreakConfig: false,
                TotalShiftMinutes: 0m,
                ScheduledBreakMinutes: 0m,
                ShiftMinutesSource: reason,
                ScheduleBasis: reason,
                IsOvernightShift: isOvernight,
                IsWorkingDay: false,
                CalendarStatus: calendarStatus,
                ReportingCurrencyCode: reportingCurrency,
                CountryCode: facility?.CountryCode);
        }

        // Check effective-dated LaborStandardProfile for configured shift/break minutes (half-open interval)
        // P753-F01: Strictly exclude zone-specific standards when zoneId is null!
        var stdQuery = dbContext.LaborStandardProfiles
            .AsNoTracking()
            .Where(p => p.IsActive &&
                        (p.FacilityId == facilityId || p.FacilityId == null) &&
                        p.EffectiveFromUtc <= utc &&
                        (p.EffectiveToUtc == null || utc < p.EffectiveToUtc) &&
                        (p.DefaultShiftMinutes.HasValue || p.DefaultScheduledBreakMinutes.HasValue));

        if (activityType.HasValue)
            stdQuery = stdQuery.Where(p => p.ActivityType == activityType.Value);
        else if (!string.IsNullOrWhiteSpace(department))
            stdQuery = stdQuery.Where(p => p.Department == department);

        if (zoneId.HasValue)
            stdQuery = stdQuery.Where(p => p.ZoneId == zoneId.Value || p.ZoneId == null);
        else
            stdQuery = stdQuery.Where(p => p.ZoneId == null);

        var matchingStandard = await stdQuery
            .OrderBy(p => p.FacilityId.HasValue && p.ZoneId.HasValue ? 0 :
                          p.FacilityId.HasValue ? 1 :
                          p.ZoneId.HasValue ? 2 : 3)
            .ThenByDescending(p => p.DefaultShiftMinutes.HasValue)
            .ThenByDescending(p => p.DefaultScheduledBreakMinutes.HasValue)
            .ThenByDescending(p => p.Version)
            .ThenByDescending(p => p.EffectiveFromUtc)
            .FirstOrDefaultAsync(ct);

        // Priority 1: LaborStandardProfile explicit DefaultShiftMinutes
        if (matchingStandard?.DefaultShiftMinutes is > 0m)
        {
            // P753-F01: Missing break configuration (null) MUST NOT silently become authoritative zero break;
            // explicit 0m IS preserved as authoritative zero break!
            if (!matchingStandard.DefaultScheduledBreakMinutes.HasValue)
            {
                return new ResolvedWorkforceScheduleContext(
                    facilityId,
                    FacilityTimezone: effectiveTzId,
                    IsTimezoneValid: true,
                    FacilityLocalDate: shiftStartLocalDate.ToString("yyyy-MM-dd"),
                    LocalWorkingDate: shiftStartLocalDate,
                    HasAuthoritativeSchedule: false,
                    HasAuthoritativeBreakConfig: false,
                    TotalShiftMinutes: 0m,
                    ScheduledBreakMinutes: 0m,
                    ShiftMinutesSource: "UnavailableMissingBreakConfig",
                    ScheduleBasis: "UnavailableMissingBreakConfig",
                    IsOvernightShift: isOvernight,
                    IsWorkingDay: isWorkingDay,
                    CalendarStatus: calendarStatus,
                    ReportingCurrencyCode: reportingCurrency,
                    CountryCode: facility?.CountryCode);
            }

            return new ResolvedWorkforceScheduleContext(
                facilityId,
                FacilityTimezone: effectiveTzId,
                IsTimezoneValid: true,
                FacilityLocalDate: shiftStartLocalDate.ToString("yyyy-MM-dd"),
                LocalWorkingDate: shiftStartLocalDate,
                HasAuthoritativeSchedule: true,
                HasAuthoritativeBreakConfig: true,
                TotalShiftMinutes: matchingStandard.DefaultShiftMinutes.Value,
                ScheduledBreakMinutes: matchingStandard.DefaultScheduledBreakMinutes.Value,
                ShiftMinutesSource: "LaborStandardProfile",
                ScheduleBasis: "LaborStandardPolicyEstimate",
                IsOvernightShift: isOvernight,
                IsWorkingDay: isWorkingDay,
                CalendarStatus: calendarStatus,
                ReportingCurrencyCode: reportingCurrency,
                CountryCode: facility?.CountryCode);
        }

        // Priority 2: Active FacilityCalendar workday window (DST & overnight aware) + explicit break config
        if (calendar != null && calendar.WorkdayStartLocalTime != calendar.WorkdayEndLocalTime)
        {
            var (calShiftMins, calOvernight) = ComputeDstAwareShiftMinutes(
                shiftStartLocalDate,
                calendar.WorkdayStartLocalTime,
                calendar.WorkdayEndLocalTime,
                tz);

            if (calShiftMins > 0m)
            {
                if (matchingStandard?.DefaultScheduledBreakMinutes.HasValue != true)
                {
                    return new ResolvedWorkforceScheduleContext(
                        facilityId,
                        FacilityTimezone: effectiveTzId,
                        IsTimezoneValid: true,
                        FacilityLocalDate: shiftStartLocalDate.ToString("yyyy-MM-dd"),
                        LocalWorkingDate: shiftStartLocalDate,
                        HasAuthoritativeSchedule: false,
                        HasAuthoritativeBreakConfig: false,
                        TotalShiftMinutes: 0m,
                        ScheduledBreakMinutes: 0m,
                        ShiftMinutesSource: "UnavailableMissingBreakConfig",
                        ScheduleBasis: "UnavailableMissingBreakConfig",
                        IsOvernightShift: calOvernight,
                        IsWorkingDay: isWorkingDay,
                        CalendarStatus: calendarStatus,
                        ReportingCurrencyCode: reportingCurrency,
                        CountryCode: facility?.CountryCode);
                }

                return new ResolvedWorkforceScheduleContext(
                    facilityId,
                    FacilityTimezone: effectiveTzId,
                    IsTimezoneValid: true,
                    FacilityLocalDate: shiftStartLocalDate.ToString("yyyy-MM-dd"),
                    LocalWorkingDate: shiftStartLocalDate,
                    HasAuthoritativeSchedule: true,
                    HasAuthoritativeBreakConfig: true,
                    TotalShiftMinutes: calShiftMins,
                    ScheduledBreakMinutes: matchingStandard.DefaultScheduledBreakMinutes.Value,
                    ShiftMinutesSource: "FacilityCalendar",
                    ScheduleBasis: "FacilityCalendarPolicyEstimate",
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
            FacilityTimezone: effectiveTzId,
            IsTimezoneValid: true,
            FacilityLocalDate: shiftStartLocalDate.ToString("yyyy-MM-dd"),
            LocalWorkingDate: shiftStartLocalDate,
            HasAuthoritativeSchedule: false,
            HasAuthoritativeBreakConfig: false,
            TotalShiftMinutes: 0m,
            ScheduledBreakMinutes: 0m,
            ShiftMinutesSource: "UnavailableSchedule",
            ScheduleBasis: "UnavailableSchedule",
            IsOvernightShift: isOvernight,
            IsWorkingDay: isWorkingDay,
            CalendarStatus: calendarStatus,
            ReportingCurrencyCode: reportingCurrency,
            CountryCode: facility?.CountryCode);
    }
}
