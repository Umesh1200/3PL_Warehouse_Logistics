using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Analytics;

/// <summary>
/// Daily aggregated read model tracking worker-level productivity, unconflated rates, utilization, and labor efficiency.
/// DB-SPEC-3PL-2026 Phase 6.2 Labor, Productivity & Workforce Pacing Analytics.
/// </summary>
public class DailyWorkerProductivitySummary : AuditableEntity<Guid>
{
    public Guid WorkerUserId { get; set; }
    public Guid FacilityId { get; set; }
    public string Department { get; set; } = string.Empty;
    public DateTime DateUtc { get; set; }
    public TimeGrain TimeGrain { get; set; } = TimeGrain.Daily;

    // Shift & Duration Breakdown (Minutes)
    public decimal TotalShiftMinutes { get; set; } = 480m; // Default 8-hour shift
    public decimal ProductiveWorkMinutes { get; set; }
    public decimal IdleMinutes { get; set; }
    public decimal ScheduledBreakMinutes { get; set; } = 30m;

    // Completed Throughput Counts
    public int TasksCompleted { get; set; }
    public int UnitsCompleted { get; set; }
    public int LinesCompleted { get; set; }
    public int CartonsCompleted { get; set; }
    public int PalletsCompleted { get; set; }

    // Direct Labor Hours
    public decimal ActualLaborHours { get; set; }
    public decimal StandardLaborHours { get; set; }

    // Workforce Metrics & Pacing
    public decimal LaborEfficiencyPercent { get; set; }
    public decimal LaborUtilizationPercent { get; set; }
    public decimal UnitsPerHour { get; set; }
    public decimal LinesPerHour { get; set; }
    public decimal CartonsPerHour { get; set; }
    public decimal TasksPerHour { get; set; }
    public LaborPerformanceTier PerformanceTier { get; set; } = LaborPerformanceTier.Underperforming;

    // Direct Wage & Activity Costing
    public decimal HourlyWageRate { get; set; }
    public decimal TotalLaborCost { get; set; }
    public decimal LaborCostPerUnit { get; set; }
    public decimal LaborCostPerTask { get; set; }

    // Phase 7.5.3 Authoritative Schedule, Calendar & Monetary Provenance (additive nullable)
    public string? CurrencyCode { get; set; }
    public string? WageProvenanceStatus { get; set; }
    public string? ShiftMinutesSource { get; set; }
    public bool? HasAuthoritativeSchedule { get; set; }
    public string? FacilityLocalDate { get; set; }
    public string? FacilityTimezone { get; set; }
    public bool? IsWorkingDay { get; set; }
    public string? CalendarStatus { get; set; }
    public decimal? ObservedBreakMinutes { get; set; }
    public decimal? OvertimeMinutes { get; set; }
    public decimal? UnobservedMinutes { get; set; }
    public DateTime? LastCalculatedAtUtc { get; set; }

    // Phase 7.5.3 Remediation (P753-F01/F02/F03/F04) Provenance Columns (additive nullable)
    public string? EvaluationMode { get; set; }
    public string? ScheduleBasis { get; set; }
    public bool? HasAuthoritativeBreakConfig { get; set; }
    public bool? IsOvernightShift { get; set; }

    /// <summary>
    /// High-water mark of completed task intervals for preventing overlapping task duration double-counting.
    /// </summary>
    public DateTime? LastTaskCompletedAtUtc { get; set; }

    public DailyWorkerProductivitySummary()
    {
        Id = Guid.NewGuid();
    }

    public static DailyWorkerProductivitySummary Create(
        Guid workerUserId,
        Guid facilityId,
        string department,
        DateTime dateUtc,
        decimal totalShiftMinutes = 480m,
        decimal scheduledBreakMinutes = 30m,
        decimal hourlyWageRate = 0m)
    {
        if (workerUserId == Guid.Empty || facilityId == Guid.Empty)
            throw new InvalidDomainStateException("WorkerUserId and FacilityId are required.");

        var summary = new DailyWorkerProductivitySummary
        {
            WorkerUserId = workerUserId,
            FacilityId = facilityId,
            Department = string.IsNullOrWhiteSpace(department) ? "General" : department.Trim(),
            DateUtc = dateUtc.Date,
            TimeGrain = TimeGrain.Daily,
            TotalShiftMinutes = Math.Max(0m, totalShiftMinutes),
            ScheduledBreakMinutes = Math.Max(0m, scheduledBreakMinutes),
            HourlyWageRate = Math.Max(0m, hourlyWageRate)
        };

        summary.RecalculateMetrics();
        return summary;
    }

    public static DailyWorkerProductivitySummary CreateWithScheduleContext(
        Guid workerUserId,
        Guid facilityId,
        string department,
        DateTime dateUtc,
        bool hasAuthoritativeSchedule,
        decimal totalShiftMinutes,
        decimal scheduledBreakMinutes,
        string shiftMinutesSource,
        string? facilityLocalDate,
        string? facilityTimezone,
        bool? isWorkingDay,
        string? calendarStatus,
        decimal hourlyWageRate = 0m,
        string? currencyCode = null,
        string? wageProvenanceStatus = null,
        DateTime? calculatedAtUtc = null,
        string? evaluationMode = null,
        string? scheduleBasis = null,
        bool? hasAuthoritativeBreakConfig = null,
        bool? isOvernightShift = null)
    {
        if (workerUserId == Guid.Empty || facilityId == Guid.Empty)
            throw new InvalidDomainStateException("WorkerUserId and FacilityId are required.");

        var normalizedCurrency = string.IsNullOrWhiteSpace(currencyCode) ? null : currencyCode.Trim().ToUpperInvariant();
        var effectiveWageStatus = wageProvenanceStatus ?? (hourlyWageRate <= 0m
            ? "UnavailableMissingWage"
            : normalizedCurrency != null ? "AuthoritativeEventWage" : "UnavailableUnknownLegacyCurrency");

        var summary = new DailyWorkerProductivitySummary
        {
            WorkerUserId = workerUserId,
            FacilityId = facilityId,
            Department = string.IsNullOrWhiteSpace(department) ? "General" : department.Trim(),
            DateUtc = DateTime.SpecifyKind(dateUtc.Date, DateTimeKind.Utc),
            TimeGrain = TimeGrain.Daily,
            TotalShiftMinutes = hasAuthoritativeSchedule ? Math.Max(0m, totalShiftMinutes) : 0m,
            ScheduledBreakMinutes = hasAuthoritativeSchedule ? Math.Max(0m, scheduledBreakMinutes) : 0m,
            HasAuthoritativeSchedule = hasAuthoritativeSchedule,
            ShiftMinutesSource = shiftMinutesSource,
            FacilityLocalDate = facilityLocalDate,
            FacilityTimezone = facilityTimezone,
            IsWorkingDay = isWorkingDay,
            CalendarStatus = calendarStatus,
            HourlyWageRate = Math.Max(0m, hourlyWageRate),
            CurrencyCode = normalizedCurrency,
            WageProvenanceStatus = effectiveWageStatus,
            LastCalculatedAtUtc = calculatedAtUtc ?? DateTime.UtcNow,
            EvaluationMode = evaluationMode ?? "EventTimeAuthoritative",
            ScheduleBasis = scheduleBasis ?? shiftMinutesSource,
            HasAuthoritativeBreakConfig = hasAuthoritativeBreakConfig,
            IsOvernightShift = isOvernightShift
        };

        summary.RecalculateMetrics();
        return summary;
    }

    /// <summary>
    /// Records a completed task execution into the daily worker summary and recalculates all rates and tiers.
    /// Includes overlapping interval protection: clips any already-accounted active duration.
    /// </summary>
    public void RecordTaskExecution(
        int units,
        int lines,
        int cartons,
        int pallets,
        decimal actualSeconds,
        decimal standardSeconds,
        decimal? hourlyWageRate = null,
        DateTime? startedAtUtc = null,
        DateTime? completedAtUtc = null,
        string? currencyCode = null,
        string? wageProvenanceStatus = null,
        DateTime? calculatedAtUtc = null)
    {
        TasksCompleted++;
        UnitsCompleted += Math.Max(0, units);
        LinesCompleted += Math.Max(0, lines);
        CartonsCompleted += Math.Max(0, cartons);
        PalletsCompleted += Math.Max(0, pallets);

        // Overlapping interval protection
        decimal effectiveActualSeconds = actualSeconds;
        if (startedAtUtc.HasValue && completedAtUtc.HasValue && LastTaskCompletedAtUtc.HasValue)
        {
            if (completedAtUtc.Value <= LastTaskCompletedAtUtc.Value)
            {
                // Fully contained inside an already-credited interval
                effectiveActualSeconds = 0m;
            }
            else if (startedAtUtc.Value < LastTaskCompletedAtUtc.Value)
            {
                // Partially overlapping: credit only non-overlapping tail
                effectiveActualSeconds = (decimal)(completedAtUtc.Value - LastTaskCompletedAtUtc.Value).TotalSeconds;
            }

            if (completedAtUtc.Value > LastTaskCompletedAtUtc.Value)
            {
                LastTaskCompletedAtUtc = completedAtUtc.Value;
            }
        }
        else if (completedAtUtc.HasValue)
        {
            LastTaskCompletedAtUtc = completedAtUtc.Value;
        }

        var actualMins = Math.Max(0m, effectiveActualSeconds) / 60m;
        ProductiveWorkMinutes += actualMins;

        var stdHours = Math.Max(0m, standardSeconds) / 3600m;
        StandardLaborHours += stdHours;

        var normalizedCurrency = string.IsNullOrWhiteSpace(currencyCode) ? null : currencyCode.Trim().ToUpperInvariant();
        var taskActualHours = Math.Max(0m, effectiveActualSeconds) / 3600m;
        if (hourlyWageRate.HasValue && hourlyWageRate.Value > 0m)
        {
            if (string.Equals(WageProvenanceStatus, "MixedCurrencyPartitioned", StringComparison.OrdinalIgnoreCase))
            {
                // Already mixed-currency for this worker-day; never combine incompatible denominations
                HourlyWageRate = 0m;
                TotalLaborCost = 0m;
                LaborCostPerUnit = 0m;
                LaborCostPerTask = 0m;
            }
            else if (normalizedCurrency != null)
            {
                if (string.IsNullOrWhiteSpace(CurrencyCode))
                {
                    CurrencyCode = normalizedCurrency;
                    WageProvenanceStatus = wageProvenanceStatus ?? "AuthoritativeEventWage";
                    HourlyWageRate = hourlyWageRate.Value;
                    TotalLaborCost = Math.Round(TotalLaborCost + (taskActualHours * hourlyWageRate.Value), 2, MidpointRounding.AwayFromZero);
                }
                else if (string.Equals(CurrencyCode, normalizedCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    // Same currency: accumulate exact task-level cost so mid-day wage changes are preserved
                    TotalLaborCost = Math.Round(TotalLaborCost + (taskActualHours * hourlyWageRate.Value), 2, MidpointRounding.AwayFromZero);
                    HourlyWageRate = hourlyWageRate.Value;
                }
                else
                {
                    // Incompatible currency on same worker-day: fail closed to MixedCurrencyPartitioned (never sum raw NPR + USD!)
                    WageProvenanceStatus = "MixedCurrencyPartitioned";
                    CurrencyCode = null;
                    HourlyWageRate = 0m;
                    TotalLaborCost = 0m;
                    LaborCostPerUnit = 0m;
                    LaborCostPerTask = 0m;
                }
            }
            else if (string.IsNullOrWhiteSpace(CurrencyCode))
            {
                HourlyWageRate = hourlyWageRate.Value;
                WageProvenanceStatus = wageProvenanceStatus ?? "UnavailableUnknownLegacyCurrency";
            }
        }
        else if (string.IsNullOrWhiteSpace(WageProvenanceStatus) && HourlyWageRate <= 0m)
        {
            WageProvenanceStatus = "UnavailableMissingWage";
        }

        LastCalculatedAtUtc = calculatedAtUtc ?? DateTime.UtcNow;
        RecalculateMetrics();
    }

    /// <summary>
    /// Records an idle or non-productive interval into the daily worker summary.
    /// </summary>
    public void RecordIdleInterval(decimal durationMinutes, LaborIdleTimeReason reason)
    {
        if (durationMinutes <= 0m) return;

        if (reason == LaborIdleTimeReason.ScheduledBreak)
        {
            ObservedBreakMinutes = (ObservedBreakMinutes ?? 0m) + durationMinutes;
            if (HasAuthoritativeSchedule != true)
            {
                ScheduledBreakMinutes += durationMinutes;
            }
        }
        else
        {
            IdleMinutes += durationMinutes;
        }

        LastCalculatedAtUtc = DateTime.UtcNow;
        RecalculateMetrics();
    }

    /// <summary>
    /// Adjusts shift parameters (e.g. overtime or shortened shift).
    /// </summary>
    public void SetShiftDuration(decimal totalShiftMinutes, decimal scheduledBreakMinutes)
    {
        TotalShiftMinutes = Math.Max(0m, totalShiftMinutes);
        ScheduledBreakMinutes = Math.Max(0m, scheduledBreakMinutes);
        RecalculateMetrics();
    }

    /// <summary>
    /// Dynamically evaluates all unconflated throughput rates, efficiency %, utilization %, and performance tier.
    /// </summary>
    public void RecalculateMetrics()
    {
        var rawActualHours = ProductiveWorkMinutes / 60m;
        var rawStdHours = StandardLaborHours;

        // Efficiency % = (StandardLaborHours / ActualLaborHours) * 100
        if (rawActualHours > 0m)
        {
            LaborEfficiencyPercent = Math.Round((rawStdHours / rawActualHours) * 100m, 2, MidpointRounding.AwayFromZero);
            UnitsPerHour = Math.Round(UnitsCompleted / rawActualHours, 2, MidpointRounding.AwayFromZero);
            LinesPerHour = Math.Round(LinesCompleted / rawActualHours, 2, MidpointRounding.AwayFromZero);
            CartonsPerHour = Math.Round(CartonsCompleted / rawActualHours, 2, MidpointRounding.AwayFromZero);
            TasksPerHour = Math.Round(TasksCompleted / rawActualHours, 2, MidpointRounding.AwayFromZero);
        }
        else
        {
            LaborEfficiencyPercent = 0m;
            UnitsPerHour = 0m;
            LinesPerHour = 0m;
            CartonsPerHour = 0m;
            TasksPerHour = 0m;
        }

        ActualLaborHours = Math.Round(rawActualHours, 4, MidpointRounding.AwayFromZero);
        StandardLaborHours = Math.Round(rawStdHours, 4, MidpointRounding.AwayFromZero);

        // Utilization % = ProductiveWorkMinutes / (TotalShiftMinutes - EffectiveBreakMinutes) * 100
        if (HasAuthoritativeSchedule == false)
        {
            LaborUtilizationPercent = 0m;
            OvertimeMinutes = null;
            UnobservedMinutes = null;
        }
        else
        {
            var effectiveBreakMinutes = HasAuthoritativeSchedule == true
                ? Math.Max(ScheduledBreakMinutes, ObservedBreakMinutes ?? 0m)
                : ScheduledBreakMinutes;
            var netAvailableShiftMinutes = Math.Max(0m, TotalShiftMinutes - effectiveBreakMinutes);
            if (netAvailableShiftMinutes > 0m)
            {
                LaborUtilizationPercent = Math.Round((ProductiveWorkMinutes / netAvailableShiftMinutes) * 100m, 2, MidpointRounding.AwayFromZero);
                if (HasAuthoritativeSchedule == true)
                {
                    OvertimeMinutes = Math.Round(Math.Max(0m, ProductiveWorkMinutes - netAvailableShiftMinutes), 2, MidpointRounding.AwayFromZero);
                    UnobservedMinutes = Math.Round(Math.Max(0m, netAvailableShiftMinutes - ProductiveWorkMinutes - IdleMinutes), 2, MidpointRounding.AwayFromZero);
                }
            }
            else
            {
                LaborUtilizationPercent = 0m;
                if (HasAuthoritativeSchedule == true)
                {
                    OvertimeMinutes = null;
                    UnobservedMinutes = null;
                }
            }
        }

        // Performance Tier
        if (LaborEfficiencyPercent >= 120.0m)
        {
            PerformanceTier = LaborPerformanceTier.Exceptional;
        }
        else if (LaborEfficiencyPercent >= 95.0m)
        {
            PerformanceTier = LaborPerformanceTier.Standard;
        }
        else if (LaborEfficiencyPercent >= 80.0m)
        {
            PerformanceTier = LaborPerformanceTier.Developing;
        }
        else
        {
            PerformanceTier = LaborPerformanceTier.Underperforming;
        }

        // Financials: never combine mixed currencies; preserve task-accumulated costs for single-currency summaries
        if (string.Equals(WageProvenanceStatus, "MixedCurrencyPartitioned", StringComparison.OrdinalIgnoreCase))
        {
            TotalLaborCost = 0m;
            LaborCostPerUnit = 0m;
            LaborCostPerTask = 0m;
        }
        else if (HourlyWageRate > 0m)
        {
            if (TotalLaborCost <= 0m && ActualLaborHours > 0m)
            {
                TotalLaborCost = Math.Round(ActualLaborHours * HourlyWageRate, 2, MidpointRounding.AwayFromZero);
            }
            LaborCostPerUnit = UnitsCompleted > 0 ? Math.Round(TotalLaborCost / UnitsCompleted, 4, MidpointRounding.AwayFromZero) : 0m;
            LaborCostPerTask = TasksCompleted > 0 ? Math.Round(TotalLaborCost / TasksCompleted, 4, MidpointRounding.AwayFromZero) : 0m;
        }
        else
        {
            TotalLaborCost = 0m;
            LaborCostPerUnit = 0m;
            LaborCostPerTask = 0m;
        }
    }

    /// <summary>
    /// Phase 7.5.3 (P753-F02-R01): Demotes a later UTC snapshot date of an overnight shift to an
    /// overnight continuation split so the shift denominator is owned strictly once by the earliest
    /// canonical UTC snapshot date regardless of ingestion or recalculation order.
    /// </summary>
    public void MarkAsOvernightContinuationSplit(DateTime? calculatedAtUtc = null)
    {
        HasAuthoritativeSchedule = false;
        TotalShiftMinutes = 0m;
        ScheduledBreakMinutes = 0m;
        ShiftMinutesSource = "OvernightContinuationSplit";
        ScheduleBasis = "OvernightContinuationSplit";
        IsOvernightShift = true;
        LastCalculatedAtUtc = calculatedAtUtc ?? DateTime.UtcNow;
        RecalculateMetrics();
    }
}
