using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

public readonly record struct ResolvedFiscalSequenceScope(
    int FiscalYear,
    string FiscalYearLabel,
    string? CountryCode,
    Guid? LegalEntityId,
    DateTime AuthoritativeDate,
    string ResolvedTimeZoneId);

/// <summary>
/// Resolves statutory fiscal year, label, and authoritative local date for locked invoice/credit-note sequencing.
/// For Nepal (NP), converts the UTC instant to Asia/Kathmandu (or configured country/facility timezone) and looks up
/// BikramSambatCalendarMonth (Shrawan 1 fiscal year reset, e.g. "2083/84"), failing closed if the calendar catalog
/// is missing or incomplete.
/// For US and other Gregorian jurisdictions, converts to the configured timezone and uses the Gregorian calendar year.
/// </summary>
public static class InvoiceSequenceFiscalResolver
{
    public static async Task<ResolvedFiscalSequenceScope> ResolveAsync(
        IApplicationDbContext dbContext,
        string? countryCode,
        Guid? legalEntityId,
        DateTime effectiveDateUtc,
        CancellationToken cancellationToken = default,
        string? timeZoneId = null,
        bool treatDateAsLocalCalendarDate = false,
        bool allowLegacyEmptyCalendarFallback = false)
    {
        var normalizedCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();
        var normalizedLegalEntityId = legalEntityId.HasValue && legalEntityId.Value != Guid.Empty ? legalEntityId : null;

        var resolvedTzId = timeZoneId?.Trim();
        if (string.IsNullOrWhiteSpace(resolvedTzId) && normalizedCountry != null)
        {
            resolvedTzId = await dbContext.CountryProfiles
                .AsNoTracking()
                .Where(c => c.CountryCode == normalizedCountry)
                .Select(c => c.PrimaryTimeZoneId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(resolvedTzId))
        {
            resolvedTzId = normalizedCountry switch
            {
                "NP" => "Asia/Kathmandu",
                "US" => "America/New_York",
                _ => "UTC"
            };
        }

        var tz = ResolveTimeZoneInfo(resolvedTzId);
        DateTime authoritativeDate;
        DateOnly dateOnly;

        if (treatDateAsLocalCalendarDate)
        {
            authoritativeDate = DateTime.SpecifyKind(effectiveDateUtc.Date, DateTimeKind.Utc);
            dateOnly = DateOnly.FromDateTime(authoritativeDate);
        }
        else
        {
            var utcInstant = effectiveDateUtc.Kind switch
            {
                DateTimeKind.Utc => effectiveDateUtc,
                DateTimeKind.Local => effectiveDateUtc.ToUniversalTime(),
                _ => DateTime.SpecifyKind(effectiveDateUtc, DateTimeKind.Utc)
            };
            var localTime = TimeZoneInfo.ConvertTimeFromUtc(utcInstant, tz);
            authoritativeDate = DateTime.SpecifyKind(localTime.Date, DateTimeKind.Utc);
            dateOnly = DateOnly.FromDateTime(localTime);
        }

        if (string.Equals(normalizedCountry, "NP", StringComparison.OrdinalIgnoreCase))
        {
            var bsMonth = await dbContext.BikramSambatCalendarMonths
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    m => m.GregorianStartDate <= dateOnly && m.GregorianEndDate >= dateOnly,
                    cancellationToken);

            if (bsMonth == null)
            {
                if (allowLegacyEmptyCalendarFallback &&
                    !await dbContext.BikramSambatCalendarMonths.AsNoTracking().AnyAsync(cancellationToken))
                {
                    var fallbackYear = dateOnly.Year;
                    return new ResolvedFiscalSequenceScope(
                        FiscalYear: fallbackYear,
                        FiscalYearLabel: fallbackYear.ToString(),
                        CountryCode: "NP",
                        LegalEntityId: normalizedLegalEntityId,
                        AuthoritativeDate: authoritativeDate,
                        ResolvedTimeZoneId: tz.Id);
                }

                throw new DomainException(
                    $"No BikramSambatCalendarMonth entry covers local Nepal date '{dateOnly:yyyy-MM-dd}' for Nepal fiscal sequencing.",
                    "BS_CALENDAR_MISSING");
            }

            var fiscalStartBsYear = bsMonth.BsMonth >= 4 ? bsMonth.BsYear : bsMonth.BsYear - 1;
            var label = !string.IsNullOrWhiteSpace(bsMonth.FiscalYearLabel)
                ? bsMonth.FiscalYearLabel
                : $"{fiscalStartBsYear}/{(fiscalStartBsYear + 1) % 100:D2}";

            return new ResolvedFiscalSequenceScope(
                FiscalYear: fiscalStartBsYear,
                FiscalYearLabel: label,
                CountryCode: "NP",
                LegalEntityId: normalizedLegalEntityId,
                AuthoritativeDate: authoritativeDate,
                ResolvedTimeZoneId: tz.Id);
        }

        var year = dateOnly.Year;
        return new ResolvedFiscalSequenceScope(
            FiscalYear: year,
            FiscalYearLabel: year.ToString(),
            CountryCode: normalizedCountry,
            LegalEntityId: normalizedLegalEntityId,
            AuthoritativeDate: authoritativeDate,
            ResolvedTimeZoneId: tz.Id);
    }

    private static TimeZoneInfo ResolveTimeZoneInfo(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            var fallback = timeZoneId switch
            {
                "Asia/Kathmandu" => "Nepal Standard Time",
                "America/New_York" => "Eastern Standard Time",
                "America/Chicago" => "Central Standard Time",
                _ => null
            };
            if (fallback != null)
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(fallback);
                }
                catch
                {
                    // Fall through to DomainException
                }
            }

            throw new DomainException($"Unknown or invalid timezone '{timeZoneId}' for fiscal sequencing.", "INVALID_TIMEZONE");
        }
    }
}
