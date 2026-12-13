using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// Evaluates country/regional/facility working days and calculates contractual transit SLA delivery dates
/// using active <see cref="Domain.Entities.Reference.FacilityCalendar"/>, <see cref="Domain.Entities.Reference.HolidayCalendar"/>,
/// and facility/policy IANA timezones.
/// <para>
/// Contractual SLA semantics:
/// 1. Origin pickup &amp; daily cutoff timing use the explicitly configured <c>CutoffTimeZone</c> (including explicit <c>UTC</c>),
///    or fall back to the origin facility IANA timezone ONLY when <c>CutoffTimeZone</c> is absent/blank.
/// 2. Business-day transit &amp; destination delivery commitments use <c>DestinationCountry</c> (and <c>DestinationStateOrRegion</c>)
///    holidays/rest rules for cross-border lanes, or the bound facility calendar for domestic lanes.
/// 3. When <paramref name="requireAuthoritativeCalendar"/> is <c>true</c> (analytical transportation SLA paths),
///    hardcoded country weekend fallbacks are prohibited: <c>BusinessDays</c> requires an authoritative active
///    <see cref="Domain.Entities.Reference.FacilityCalendar"/>, and missing/invalid required timezones fail closed.
///    <c>CalendarDays</c> services do not require a business calendar.
/// 4. Ambiguous <see cref="DateTimeKind.Unspecified"/> timestamps and invalid configured timezones fail closed.
/// </para>
/// </summary>
public interface IWorkingCalendarService
{
    Task<WorkingDayEvaluationResult> EvaluateWorkingDayAsync(
        Guid facilityId,
        DateOnly localDate,
        CancellationToken cancellationToken = default);

    Task<DateTime> CalculateCommittedDeliveryDateUtcAsync(
        CarrierContractualSlaPolicy policy,
        DateTime dispatchUtc,
        CancellationToken cancellationToken = default,
        Guid? fallbackOriginFacilityId = null,
        bool requireAuthoritativeCalendar = false);
}
