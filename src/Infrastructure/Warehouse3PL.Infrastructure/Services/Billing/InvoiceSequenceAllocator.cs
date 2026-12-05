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
public static class InvoiceSequenceAllocator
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
        InvoiceSequence? sequence;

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
                        cancellationToken);

            if (sequence == null)
            {
                var initialSeq = await ComputeHistoricalHighWaterMarkAsync(
                    dbContext, clientId, fiscalYear, resolvedLabel, normalizedPrefix, resolvedCountry, resolvedLegalEntityId, cancellationToken);
                sequence = await CreateAndAddSequenceAsync(
                    dbContext, clientId, fiscalYear, normalizedPrefix, resolvedLabel, resolvedCountry, resolvedLegalEntityId, initialSeq, cancellationToken);
            }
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
                var trackedEntry = appDb.ChangeTracker.Entries<InvoiceSequence>()
                    .FirstOrDefault(e => e.Entity.ClientId == clientId &&
                                         e.Entity.LegalEntityId == resolvedLegalEntityId &&
                                         string.Equals(e.Entity.CountryCode, resolvedCountry, StringComparison.OrdinalIgnoreCase) &&
                                         e.Entity.FiscalYear == fiscalYear &&
                                         string.Equals(e.Entity.Prefix, normalizedPrefix, StringComparison.OrdinalIgnoreCase));

                if (trackedEntry == null)
                {
                    var initialSeq = await ComputeHistoricalHighWaterMarkAsync(
                        dbContext, clientId, fiscalYear, resolvedLabel, normalizedPrefix, resolvedCountry, resolvedLegalEntityId, cancellationToken);
                    var createdAt = DateTime.UtcNow;
                    await appDb.Database.ExecuteSqlInterpolatedAsync(
                        $@"INSERT INTO invoice_sequences (sequence_id, client_id, fiscal_year, fiscal_year_label, country_code, legal_entity_id, prefix, last_sequence_number, created_at)
                           VALUES ({Guid.NewGuid()}, {clientId}, {fiscalYear}, {resolvedLabel}, {resolvedCountry}, {resolvedLegalEntityId}, {normalizedPrefix}, {initialSeq}, {createdAt})
                           ON CONFLICT DO NOTHING",
                        cancellationToken);
                }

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
                        cancellationToken);

                if (sequence == null)
                {
                    var initialSeq = await ComputeHistoricalHighWaterMarkAsync(
                        dbContext, clientId, fiscalYear, resolvedLabel, normalizedPrefix, resolvedCountry, resolvedLegalEntityId, cancellationToken);
                    sequence = await CreateAndAddSequenceAsync(
                        dbContext, clientId, fiscalYear, normalizedPrefix, resolvedLabel, resolvedCountry, resolvedLegalEntityId, initialSeq, cancellationToken);
                }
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

        var initialLastSeq = existing?.LastSequenceNumber
            ?? await ComputeHistoricalHighWaterMarkAsync(
                dbContext, clientId, fiscalYear, resolvedLabel, normalizedPrefix, resolvedCountry, resolvedLegalEntityId, cancellationToken);

        var previewSequence = InvoiceSequence.Create(
            clientId,
            fiscalYear,
            normalizedPrefix,
            existing?.FiscalYearLabel ?? resolvedLabel,
            resolvedCountry,
            resolvedLegalEntityId);
        previewSequence.LastSequenceNumber = initialLastSeq;

        var numbers = new string[count];
        for (int i = 0; i < count; i++)
        {
            numbers[i] = previewSequence.NextNumber(clientCode);
        }

        return numbers;
    }

    private static async Task<int> ComputeHistoricalHighWaterMarkAsync(
        IApplicationDbContext dbContext,
        Guid clientId,
        int fiscalYear,
        string resolvedLabel,
        string normalizedPrefix,
        string? resolvedCountry,
        Guid? resolvedLegalEntityId,
        CancellationToken cancellationToken)
    {
        var prefixToken = $"{normalizedPrefix}-{resolvedLabel}-";
        int maxDocSeq = 0;

        if (string.Equals(normalizedPrefix, "INV", StringComparison.OrdinalIgnoreCase))
        {
            var invNumbers = await dbContext.Invoices
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(i => i.ClientId == clientId &&
                            i.LegalEntityId == resolvedLegalEntityId &&
                            i.InvoiceNumber.StartsWith(prefixToken))
                .Select(i => i.InvoiceNumber)
                .ToListAsync(cancellationToken);

            foreach (var num in invNumbers)
            {
                maxDocSeq = Math.Max(maxDocSeq, ParseTrailingSequenceNumber(num));
            }
        }
        else if (string.Equals(normalizedPrefix, "CRN", StringComparison.OrdinalIgnoreCase))
        {
            var crnNumbers = await dbContext.CreditNotes
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(c => c.ClientId == clientId &&
                            (c.LegalEntityId == resolvedLegalEntityId ||
                             (c.LegalEntityId == null && c.OriginalInvoice.LegalEntityId == resolvedLegalEntityId)) &&
                            c.CreditNoteNumber.StartsWith(prefixToken))
                .Select(c => c.CreditNoteNumber)
                .ToListAsync(cancellationToken);

            foreach (var num in crnNumbers)
            {
                maxDocSeq = Math.Max(maxDocSeq, ParseTrailingSequenceNumber(num));
            }
        }

        if (!resolvedLegalEntityId.HasValue || maxDocSeq > 0)
        {
            var legacyMax = await dbContext.InvoiceSequences
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(s => s.ClientId == clientId &&
                            s.LegalEntityId == null &&
                            s.FiscalYear == fiscalYear &&
                            s.Prefix == normalizedPrefix &&
                            (s.CountryCode == null || s.CountryCode == resolvedCountry))
                .Select(s => (int?)s.LastSequenceNumber)
                .MaxAsync(cancellationToken) ?? 0;

            maxDocSeq = Math.Max(maxDocSeq, legacyMax);
        }

        return maxDocSeq;
    }

    private static int ParseTrailingSequenceNumber(string? documentNumber)
    {
        if (string.IsNullOrWhiteSpace(documentNumber))
        {
            return 0;
        }

        var lastDash = documentNumber.LastIndexOf('-');
        if (lastDash < 0 || lastDash >= documentNumber.Length - 1)
        {
            return 0;
        }

        return int.TryParse(documentNumber.AsSpan(lastDash + 1), out var parsed) && parsed > 0
            ? parsed
            : 0;
    }

    private static async Task<InvoiceSequence> CreateAndAddSequenceAsync(
        IApplicationDbContext dbContext,
        Guid clientId,
        int fiscalYear,
        string normalizedPrefix,
        string? fiscalYearLabel,
        string? countryCode,
        Guid? legalEntityId,
        int initialLastSequenceNumber,
        CancellationToken cancellationToken)
    {
        var sequence = InvoiceSequence.Create(clientId, fiscalYear, normalizedPrefix, fiscalYearLabel, countryCode, legalEntityId);
        sequence.LastSequenceNumber = initialLastSequenceNumber;
        await dbContext.InvoiceSequences.AddAsync(sequence, cancellationToken);
        return sequence;
    }
}
