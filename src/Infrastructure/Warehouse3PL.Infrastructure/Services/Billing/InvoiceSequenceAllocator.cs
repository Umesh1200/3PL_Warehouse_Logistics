using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Infrastructure.Persistence;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Centralizes concurrency-safe invoice and credit-note sequence allocation and non-mutating dry-run previews.
/// On PostgreSQL, callers must execute <see cref="AllocateNumbersAsync"/> inside
/// <see cref="IApplicationDbContext.ExecuteWithInvoiceSequenceLockAsync{TResult}"/>.
/// </summary>
internal static class InvoiceSequenceAllocator
{
    public static string NormalizePrefix(string? prefix) =>
        string.IsNullOrWhiteSpace(prefix) ? "INV" : prefix.Trim().ToUpperInvariant();

    public static async Task<IReadOnlyList<string>> AllocateNumbersAsync(
        IApplicationDbContext dbContext,
        Guid clientId,
        int fiscalYear,
        string prefix,
        string clientCode,
        int count,
        CancellationToken cancellationToken,
        string? fiscalYearLabel = null,
        string? countryCode = null,
        Guid? legalEntityId = null)
    {
        if (count <= 0)
        {
            return Array.Empty<string>();
        }

        var normalizedPrefix = NormalizePrefix(prefix);
        var resolvedLabel = string.IsNullOrWhiteSpace(fiscalYearLabel) ? fiscalYear.ToString() : fiscalYearLabel.Trim();
        var resolvedCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();
        var resolvedLegalEntityId = legalEntityId.HasValue && legalEntityId.Value != Guid.Empty ? legalEntityId : null;
        InvoiceSequence sequence;

        if (!dbContext.IsRelationalDatabase)
        {
            sequence = dbContext.InvoiceSequences.Local.FirstOrDefault(
                    s => s.ClientId == clientId &&
                         s.LegalEntityId == resolvedLegalEntityId &&
                         string.Equals(s.CountryCode, resolvedCountry, StringComparison.OrdinalIgnoreCase) &&
                         s.FiscalYear == fiscalYear &&
                         string.Equals(s.Prefix, normalizedPrefix, StringComparison.OrdinalIgnoreCase))
                ?? await dbContext.InvoiceSequences
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(
                        s => s.ClientId == clientId &&
                             s.LegalEntityId == resolvedLegalEntityId &&
                             s.CountryCode == resolvedCountry &&
                             s.FiscalYear == fiscalYear &&
                             s.Prefix == normalizedPrefix,
                        cancellationToken)
                ?? await CreateAndAddSequenceAsync(dbContext, clientId, fiscalYear, normalizedPrefix, resolvedLabel, resolvedCountry, resolvedLegalEntityId, cancellationToken);
        }
        else
        {
            var appDb = dbContext as ApplicationDbContext
                ?? throw new InvalidOperationException("Relational sequence allocation requires ApplicationDbContext.");

            if (appDb.Database.CurrentTransaction == null)
            {
                throw new InvalidOperationException(
                    "Relational invoice sequence allocation requires an active database transaction.");
            }

            if (appDb.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var createdAt = DateTime.UtcNow;
                await appDb.Database.ExecuteSqlInterpolatedAsync(
                    $@"INSERT INTO invoice_sequences (sequence_id, client_id, fiscal_year, fiscal_year_label, country_code, legal_entity_id, prefix, last_sequence_number, created_at)
                       VALUES ({Guid.NewGuid()}, {clientId}, {fiscalYear}, {resolvedLabel}, {resolvedCountry}, {resolvedLegalEntityId}, {normalizedPrefix}, 0, {createdAt})
                       ON CONFLICT DO NOTHING",
                    cancellationToken);

                var trackedEntry = appDb.ChangeTracker.Entries<InvoiceSequence>()
                    .FirstOrDefault(e => e.Entity.ClientId == clientId &&
                                         e.Entity.LegalEntityId == resolvedLegalEntityId &&
                                         string.Equals(e.Entity.CountryCode, resolvedCountry, StringComparison.OrdinalIgnoreCase) &&
                                         e.Entity.FiscalYear == fiscalYear &&
                                         string.Equals(e.Entity.Prefix, normalizedPrefix, StringComparison.OrdinalIgnoreCase));

                if (trackedEntry != null)
                {
                    if (trackedEntry.State == EntityState.Unchanged)
                    {
                        await appDb.Database.ExecuteSqlInterpolatedAsync(
                            $@"SELECT 1 FROM invoice_sequences
                               WHERE client_id = {clientId}
                                 AND legal_entity_id IS NOT DISTINCT FROM {resolvedLegalEntityId}
                                 AND country_code IS NOT DISTINCT FROM {resolvedCountry}
                                 AND fiscal_year = {fiscalYear}
                                 AND prefix = {normalizedPrefix}
                               FOR UPDATE",
                            cancellationToken);
                        await trackedEntry.ReloadAsync(cancellationToken);
                    }
                    sequence = trackedEntry.Entity;
                }
                else
                {
                    var lockedRows = await appDb.InvoiceSequences
                        .FromSqlInterpolated(
                            $@"SELECT sequence_id, client_id, fiscal_year, fiscal_year_label, country_code, legal_entity_id, prefix, last_sequence_number, created_at, created_by, updated_at, updated_by
                               FROM invoice_sequences
                               WHERE client_id = {clientId}
                                 AND legal_entity_id IS NOT DISTINCT FROM {resolvedLegalEntityId}
                                 AND country_code IS NOT DISTINCT FROM {resolvedCountry}
                                 AND fiscal_year = {fiscalYear}
                                 AND prefix = {normalizedPrefix}
                               FOR UPDATE")
                        .IgnoreQueryFilters()
                        .ToListAsync(cancellationToken);

                    sequence = lockedRows.Single();
                }
            }
            else
            {
                sequence = await appDb.InvoiceSequences
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(
                        s => s.ClientId == clientId &&
                             s.LegalEntityId == resolvedLegalEntityId &&
                             s.CountryCode == resolvedCountry &&
                             s.FiscalYear == fiscalYear &&
                             s.Prefix == normalizedPrefix,
                        cancellationToken)
                    ?? await CreateAndAddSequenceAsync(dbContext, clientId, fiscalYear, normalizedPrefix, resolvedLabel, resolvedCountry, resolvedLegalEntityId, cancellationToken);
            }
        }

        if (string.IsNullOrWhiteSpace(sequence.FiscalYearLabel))
        {
            sequence.FiscalYearLabel = resolvedLabel;
        }
        if (string.IsNullOrWhiteSpace(sequence.CountryCode) && resolvedCountry != null)
        {
            sequence.CountryCode = resolvedCountry;
        }
        if (!sequence.LegalEntityId.HasValue && resolvedLegalEntityId.HasValue)
        {
            sequence.LegalEntityId = resolvedLegalEntityId;
        }

        var numbers = new string[count];
        for (int i = 0; i < count; i++)
        {
            numbers[i] = sequence.NextNumber(clientCode);
        }

        return numbers;
    }

    public static async Task<IReadOnlyList<string>> PreviewNumbersAsync(
        IApplicationDbContext dbContext,
        Guid clientId,
        int fiscalYear,
        string prefix,
        string clientCode,
        int count,
        CancellationToken cancellationToken,
        string? fiscalYearLabel = null,
        string? countryCode = null,
        Guid? legalEntityId = null)
    {
        if (count <= 0)
        {
            return Array.Empty<string>();
        }

        var normalizedPrefix = NormalizePrefix(prefix);
        var resolvedLabel = string.IsNullOrWhiteSpace(fiscalYearLabel) ? fiscalYear.ToString() : fiscalYearLabel.Trim();
        var resolvedCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();
        var resolvedLegalEntityId = legalEntityId.HasValue && legalEntityId.Value != Guid.Empty ? legalEntityId : null;
        var existing = await dbContext.InvoiceSequences
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(s => s.ClientId == clientId &&
                        s.LegalEntityId == resolvedLegalEntityId &&
                        s.CountryCode == resolvedCountry &&
                        s.FiscalYear == fiscalYear &&
                        s.Prefix == normalizedPrefix)
            .Select(s => new { s.LastSequenceNumber, s.FiscalYearLabel })
            .FirstOrDefaultAsync(cancellationToken);

        var previewSequence = InvoiceSequence.Create(
            clientId,
            fiscalYear,
            normalizedPrefix,
            existing?.FiscalYearLabel ?? resolvedLabel,
            resolvedCountry,
            resolvedLegalEntityId);
        previewSequence.LastSequenceNumber = existing?.LastSequenceNumber ?? 0;

        var numbers = new string[count];
        for (int i = 0; i < count; i++)
        {
            numbers[i] = previewSequence.NextNumber(clientCode);
        }

        return numbers;
    }

    private static async Task<InvoiceSequence> CreateAndAddSequenceAsync(
        IApplicationDbContext dbContext,
        Guid clientId,
        int fiscalYear,
        string normalizedPrefix,
        string? fiscalYearLabel,
        string? countryCode,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var sequence = InvoiceSequence.Create(clientId, fiscalYear, normalizedPrefix, fiscalYearLabel, countryCode, legalEntityId);
        await dbContext.InvoiceSequences.AddAsync(sequence, cancellationToken);
        return sequence;
    }
}
