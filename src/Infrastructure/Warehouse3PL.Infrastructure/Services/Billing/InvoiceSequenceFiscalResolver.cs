using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

internal readonly record struct ResolvedFiscalSequenceScope(
    int FiscalYear,
    string FiscalYearLabel,
    string? CountryCode,
    Guid? LegalEntityId);

/// <summary>
/// Resolves statutory fiscal year and label for locked invoice/credit-note sequencing.
/// For Nepal (NP), looks up BikramSambatCalendarMonth (Shrawan 1 fiscal year reset, e.g. "2083/84").
/// For US and other Gregorian jurisdictions, uses the Gregorian calendar year (e.g. "2026").
/// </summary>
internal static class InvoiceSequenceFiscalResolver
{
    public static async Task<ResolvedFiscalSequenceScope> ResolveAsync(
        IApplicationDbContext dbContext,
        string? countryCode,
        Guid? legalEntityId,
        DateTime effectiveDateUtc,
        CancellationToken cancellationToken = default)
    {
        var normalizedCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();

        if (string.Equals(normalizedCountry, "NP", StringComparison.OrdinalIgnoreCase))
        {
            var dateOnly = DateOnly.FromDateTime(effectiveDateUtc);
            var bsMonth = await dbContext.BikramSambatCalendarMonths
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    m => m.GregorianStartDate <= dateOnly && m.GregorianEndDate >= dateOnly,
                    cancellationToken);

            if (bsMonth == null)
            {
                if (!dbContext.IsRelationalDatabase && !await dbContext.BikramSambatCalendarMonths.AsNoTracking().AnyAsync(cancellationToken))
                {
                    var fallbackYear = effectiveDateUtc.Year;
                    return new ResolvedFiscalSequenceScope(fallbackYear, fallbackYear.ToString(), "NP", legalEntityId);
                }

                throw new DomainException(
                    $"No BikramSambatCalendarMonth entry covers Gregorian date '{dateOnly:yyyy-MM-dd}' for Nepal fiscal sequencing.",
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
                LegalEntityId: legalEntityId);
        }

        var year = effectiveDateUtc.Year;
        return new ResolvedFiscalSequenceScope(
            FiscalYear: year,
            FiscalYearLabel: year.ToString(),
            CountryCode: normalizedCountry,
            LegalEntityId: legalEntityId);
    }
}
