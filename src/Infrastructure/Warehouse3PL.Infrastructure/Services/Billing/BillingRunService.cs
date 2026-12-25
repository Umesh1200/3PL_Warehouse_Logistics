using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Service orchestrating automated commercial billing runs.
/// Groups rated activities into invoices per currency and facility, assigns sequential numbers,
/// marks activities as invoiced, and seals the billing period.
/// DB-SPEC-3PL-2026 Phase 5.5 Invoicing Engine &amp; AR Ledger.
/// </summary>
public class BillingRunService : IBillingRunService
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ILogger<BillingRunService> _logger;
    private readonly IFinancialConfigurationResolver? _financialResolver;
    private readonly ICurrentUserContext? _currentUserContext;
    private readonly IDateTimeProvider? _dateTimeProvider;
    private readonly bool _allowLegacyEmptyNepalCalendarFallback;

    public BillingRunService(
        IApplicationDbContext dbContext,
        ILogger<BillingRunService> logger,
        IFinancialConfigurationResolver? financialResolver = null,
        ICurrentUserContext? currentUserContext = null,
        IDateTimeProvider? dateTimeProvider = null,
        bool allowLegacyEmptyNepalCalendarFallback = false)
    {
        _dbContext = dbContext;
        _logger = logger;
        _financialResolver = financialResolver;
        _currentUserContext = currentUserContext;
        _dateTimeProvider = dateTimeProvider;
        _allowLegacyEmptyNepalCalendarFallback = allowLegacyEmptyNepalCalendarFallback;
    }

    public async Task<BillingRunResult> ExecuteBillingRunAsync(
        BillingRunRequest request,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Initiating commercial billing run for Client {ClientId}, Period {BillingPeriodId}, DryRun: {DryRun}",
            request.ClientId, request.BillingPeriodId, request.DryRun);

        if (request.DryRun)
        {
            var dryPeriod = await _dbContext.BillingPeriods
                .AsNoTracking()
                .Include(p => p.Client)
                .FirstOrDefaultAsync(p => p.Id == request.BillingPeriodId && p.ClientId == request.ClientId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(BillingPeriod), request.BillingPeriodId);

            return await ExecuteBillingRunCoreAsync(dryPeriod, request, trackEntities: false, cancellationToken);
        }

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            billingPeriodId: request.BillingPeriodId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var period = await _dbContext.BillingPeriods
                    .Include(p => p.Client)
                    .FirstOrDefaultAsync(p => p.Id == request.BillingPeriodId && p.ClientId == request.ClientId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(BillingPeriod), request.BillingPeriodId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(period, cancellationToken);

                return await ExecuteBillingRunCoreAsync(period, request, trackEntities: true, cancellationToken);
            });
    }

    private async Task<BillingRunResult> ExecuteBillingRunCoreAsync(
        BillingPeriod period,
        BillingRunRequest request,
        bool trackEntities,
        CancellationToken cancellationToken)
    {
        if (period.Status == BillingPeriodStatus.Closed || period.Status == BillingPeriodStatus.Invoiced)
        {
            throw new InvalidDomainStateException(
                $"Billing period '{period.PeriodCode}' is already '{period.Status}'. Cannot run billing on a sealed or invoiced period.");
        }

        if (period.FacilityId.HasValue && request.FacilityId.HasValue && request.FacilityId.Value != period.FacilityId.Value)
        {
            throw new InvalidDomainStateException(
                $"BILLING_PERIOD_FACILITY_MISMATCH: Requested Facility '{request.FacilityId.Value}' does not match BillingPeriod '{period.PeriodCode}' facility '{period.FacilityId.Value}'.");
        }

        var effectiveFacilityFilter = request.FacilityId ?? period.FacilityId;

        if (_currentUserContext is { IsAuthenticated: true, IsStaff: true, IsSuperAdmin: false } &&
            _currentUserContext.FacilityId.HasValue)
        {
            if (!request.DryRun && !period.FacilityId.HasValue)
            {
                throw new ForbiddenException(
                    "Facility-scoped Staff cannot execute a committed billing run that seals a client-wide billing period.");
            }

            if (effectiveFacilityFilter.HasValue && effectiveFacilityFilter.Value != _currentUserContext.FacilityId.Value)
            {
                throw new ForbiddenException(
                    $"Facility-scoped Staff cannot execute billing for facility '{effectiveFacilityFilter.Value}' outside assigned facility '{_currentUserContext.FacilityId.Value}'.");
            }
        }

        if (!period.FacilityId.HasValue && request.FacilityId.HasValue)
        {
            var hasOtherFacilityActivities = await _dbContext.BillableActivities
                .AnyAsync(a => a.ClientId == request.ClientId &&
                               (a.BillingPeriodId == request.BillingPeriodId ||
                                (a.BillingPeriodId == null && a.OccurredAtUtc >= period.StartDateUtc && a.OccurredAtUtc <= period.EndDateUtc)) &&
                               a.FacilityId != request.FacilityId.Value &&
                               a.InvoiceId == null &&
                               a.Status != BillableActivityStatus.Cancelled,
                    cancellationToken);
            if (hasOtherFacilityActivities)
            {
                throw new InvalidDomainStateException(
                    $"PARTIAL_FACILITY_BILLING_FOR_CLIENT_WIDE_PERIOD: Cannot execute a facility-filtered billing run for Facility '{request.FacilityId.Value}' against client-wide BillingPeriod '{period.PeriodCode}' while billable activities remain outstanding at other facilities.");
            }
        }

        // 1. Detect unrated activities in the billing period (never include activities explicitly assigned to another period)
        var unratedQuery = _dbContext.BillableActivities
            .Where(a => a.ClientId == request.ClientId &&
                        (a.BillingPeriodId == request.BillingPeriodId ||
                         (a.BillingPeriodId == null && a.OccurredAtUtc >= period.StartDateUtc && a.OccurredAtUtc <= period.EndDateUtc)) &&
                        a.Status == BillableActivityStatus.PendingRating);

        if (effectiveFacilityFilter.HasValue)
        {
            unratedQuery = unratedQuery.Where(a => a.FacilityId == effectiveFacilityFilter.Value);
        }

        var unratedCount = await unratedQuery.CountAsync(cancellationToken);
        if (unratedCount > 0)
        {
            throw new InvalidDomainStateException(
                $"Cannot execute billing run for period '{period.PeriodCode}'. Found {unratedCount} unrated billable activities with status '{BillableActivityStatus.PendingRating}'. All activities must be rated or excluded prior to billing run.");
        }

        // 2. Query eligible rated and waived activities
        IQueryable<BillableActivity> eligibleQuery = _dbContext.BillableActivities
            .Where(a => a.ClientId == request.ClientId &&
                        (a.BillingPeriodId == request.BillingPeriodId ||
                         (a.BillingPeriodId == null && a.OccurredAtUtc >= period.StartDateUtc && a.OccurredAtUtc <= period.EndDateUtc)) &&
                        (a.Status == BillableActivityStatus.Rated || a.Status == BillableActivityStatus.Waived) &&
                        a.InvoiceId == null);

        if (effectiveFacilityFilter.HasValue)
        {
            eligibleQuery = eligibleQuery.Where(a => a.FacilityId == effectiveFacilityFilter.Value);
        }

        if (!trackEntities)
        {
            eligibleQuery = eligibleQuery.AsNoTracking();
        }

        var eligibleActivities = await eligibleQuery
            .OrderBy(a => a.OccurredAtUtc)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);

        if (eligibleActivities.Count == 0)
        {
            _logger.LogInformation("No uninvoiced billable activities found for period '{PeriodCode}'.", period.PeriodCode);
            return new BillingRunResult(
                BillingPeriodId: period.Id,
                ClientId: request.ClientId,
                IsSuccess: true,
                DryRun: request.DryRun,
                InvoicesCreatedCount: 0,
                TotalActivitiesInvoicedCount: 0,
                TotalInvoicedAmount: 0m,
                InvoiceSummaries: Array.Empty<InvoiceSummaryDto>());
        }

        var clientCode = !string.IsNullOrWhiteSpace(period.Client?.AccountCode)
            ? period.Client.AccountCode
            : "CLI";

        if (_financialResolver != null && request.TaxRate != 0m)
        {
            throw new DomainException(
                "Request-supplied TaxRate cannot override mandatory authoritative financial tax configuration.",
                "REQUEST_TAX_RATE_OVERRIDE_PROHIBITED");
        }

        // 3. Group activities by Currency and (if not consolidated) Facility
        var activityGroups = eligibleActivities
            .GroupBy(a => new
            {
                Currency = _financialResolver != null
                    ? (string.IsNullOrWhiteSpace(a.Currency) ? null : a.Currency.Trim().ToUpperInvariant())
                    : (string.IsNullOrWhiteSpace(a.Currency) ? "USD" : a.Currency.Trim().ToUpperInvariant()),
                FacilityId = request.ConsolidateByFacility ? (Guid?)null : a.FacilityId
            })
            .OrderBy(g => g.Key.Currency ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(g => g.Key.FacilityId ?? Guid.Empty)
            .ToList();

        var now = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;

        // Resolve issuing legal entity, seller country, financial configuration, and fiscal sequence scope
        // independently per billing group BEFORE allocating any sequence numbers (shared between DryRun and Commit).
        var preparedGroups = new List<(
            string? Currency,
            Guid? FacilityId,
            List<BillableActivity> Activities,
            ResolvedFinancialConfiguration? ResolvedCfg,
            ResolvedFiscalSequenceScope FiscalScope)>(activityGroups.Count);

        foreach (var group in activityGroups)
        {
            var groupFacilityIds = group.Select(a => a.FacilityId).Distinct().ToList();
            var facMetaList = await _dbContext.Facilities.AsNoTracking()
                .Where(f => groupFacilityIds.Contains(f.Id) && !f.IsDeleted && f.IsActive)
                .Select(f => new { f.Id, f.DefaultLegalEntityId, f.CountryCode, f.Timezone })
                .ToListAsync(cancellationToken);

            var facLegalIds = facMetaList
                .Select(f => f.DefaultLegalEntityId)
                .Distinct()
                .ToList();

            ResolvedFinancialConfiguration? resolvedCfg = null;
            Guid? targetLegalEntityId = request.LegalEntityId;

            if (_financialResolver != null)
            {
                if (facLegalIds.Count > 1)
                {
                    throw new DomainException(
                        "Consolidated billing group spans facilities with different issuing LegalEntities.",
                        "MIXED_LEGAL_ENTITY_BILLING_GROUP");
                }

                var facilityDefaultLegalId = facLegalIds.FirstOrDefault();
                if (request.LegalEntityId.HasValue && facilityDefaultLegalId.HasValue && facilityDefaultLegalId.Value != request.LegalEntityId.Value)
                {
                    throw new DomainException(
                        $"Explicit LegalEntityId '{request.LegalEntityId.Value}' conflicts with facility issuing LegalEntity '{facilityDefaultLegalId.Value}'.",
                        "FACILITY_LEGAL_ENTITY_MISMATCH");
                }

                targetLegalEntityId = request.LegalEntityId ?? facilityDefaultLegalId;

                var distinctActivityCategories = group
                    .Select(a => a.ActivityType.ToString().ToUpperInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToList();

                var resolvedFacilityId = group.Key.FacilityId
                    ?? (groupFacilityIds.Count == 1 ? groupFacilityIds[0] : request.FacilityId);

                foreach (var actCat in distinctActivityCategories)
                {
                    var resolved = await _financialResolver.ResolveAsync(
                        new FinancialResolutionRequest(
                            ClientId: request.ClientId,
                            FacilityId: resolvedFacilityId,
                            LegalEntityId: targetLegalEntityId,
                            TaxJurisdictionId: request.TaxJurisdictionId,
                            ActivityCategory: actCat,
                            EffectiveAtUtc: now,
                            TransactionCurrencyCode: group.Key.Currency,
                            RequireTaxRule: true),
                        cancellationToken);
                    var candidate = resolved.EffectiveValue!;
                    if (resolvedCfg == null)
                    {
                        resolvedCfg = candidate;
                    }
                    else if (resolvedCfg.TaxRateRuleId != candidate.TaxRateRuleId ||
                             resolvedCfg.TaxJurisdictionId != candidate.TaxJurisdictionId ||
                             resolvedCfg.TaxType != candidate.TaxType ||
                             resolvedCfg.TaxCalculationBasis != candidate.TaxCalculationBasis ||
                             resolvedCfg.TaxExemptionTreatment != candidate.TaxExemptionTreatment ||
                             resolvedCfg.TaxRatePercentage != candidate.TaxRatePercentage)
                    {
                        throw new DomainException(
                            $"Mixed activity types in billing group resolve to incompatible tax configurations ('{resolvedCfg.TaxRateRuleCode}' vs '{candidate.TaxRateRuleCode}').",
                            "INCOMPATIBLE_MIXED_ACTIVITY_TAX_GROUP");
                    }
                }
            }
            else if (!targetLegalEntityId.HasValue && facLegalIds.Count == 1)
            {
                targetLegalEntityId = facLegalIds[0];
            }

            var authoritativeLeId = resolvedCfg?.LegalEntityId ?? targetLegalEntityId;
            string? authoritativeCountry = resolvedCfg?.SellerCountryCode;
            if (string.IsNullOrWhiteSpace(authoritativeCountry) && authoritativeLeId.HasValue)
            {
                authoritativeCountry = await _dbContext.LegalEntities
                    .AsNoTracking()
                    .Where(le => le.Id == authoritativeLeId.Value)
                    .Select(le => le.CountryCode)
                    .FirstOrDefaultAsync(cancellationToken);
            }
            if (string.IsNullOrWhiteSpace(authoritativeCountry))
            {
                var facCountries = facMetaList
                    .Select(f => f.CountryCode)
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (facCountries.Count == 1)
                {
                    authoritativeCountry = facCountries[0];
                }
            }

            string? timeZoneId = null;
            if (string.IsNullOrWhiteSpace(authoritativeCountry) && facMetaList.Count == 1)
            {
                timeZoneId = facMetaList[0].Timezone;
            }

            var fiscalScope = await InvoiceSequenceFiscalResolver.ResolveAsync(
                _dbContext, authoritativeCountry, authoritativeLeId, now, cancellationToken,
                timeZoneId: timeZoneId, allowLegacyEmptyCalendarFallback: _allowLegacyEmptyNepalCalendarFallback);

            preparedGroups.Add((group.Key.Currency, group.Key.FacilityId, group.ToList(), resolvedCfg, fiscalScope));
        }

        IAsyncDisposable? seqLockHandle = null;
        if (!request.DryRun)
        {
            var scopesToLock = preparedGroups
                .Select(p => new SequenceLockScope(
                    request.ClientId,
                    p.FiscalScope.LegalEntityId,
                    p.FiscalScope.CountryCode,
                    p.FiscalScope.FiscalYear,
                    "INV"))
                .ToList();
            seqLockHandle = await _dbContext.AcquireInvoiceSequenceLocksAsync(scopesToLock, cancellationToken);
        }

        var createdInvoices = new List<Invoice>(preparedGroups.Count);
        var summaries = new List<InvoiceSummaryDto>(preparedGroups.Count);

        try
        {
            var previewOffsets = new Dictionary<(int FiscalYear, string? CountryCode, Guid? LegalEntityId), int>();

            foreach (var prep in preparedGroups)
            {
                var fs = prep.FiscalScope;
                string invoiceNumber;
                if (request.DryRun)
                {
                    var previewKey = (fs.FiscalYear, fs.CountryCode, fs.LegalEntityId);
                    previewOffsets.TryGetValue(previewKey, out var offset);
                    var previewBatch = await InvoiceSequenceAllocator.PreviewNumbersAsync(
                        _dbContext, request.ClientId, fs.FiscalYear, "INV", clientCode, offset + 1, cancellationToken,
                        fs.FiscalYearLabel, fs.CountryCode, fs.LegalEntityId);
                    invoiceNumber = previewBatch[offset];
                    previewOffsets[previewKey] = offset + 1;
                }
                else
                {
                    var allocated = await InvoiceSequenceAllocator.AllocateNumbersAsync(
                        _dbContext, request.ClientId, fs.FiscalYear, "INV", clientCode, 1, cancellationToken,
                        fs.FiscalYearLabel, fs.CountryCode, fs.LegalEntityId);
                    invoiceNumber = allocated[0];
                }

                var resolvedCfg = prep.ResolvedCfg;
                var invoiceCurrency = resolvedCfg?.TransactionCurrencyCode ?? prep.Currency ?? "USD";
                var invoice = Invoice.Create(
                    clientId: request.ClientId,
                    billingPeriodId: period.Id,
                    invoiceNumber: invoiceNumber,
                    invoiceDate: fs.AuthoritativeDate,
                    paymentTermsDays: request.PaymentTermsDays,
                    currency: invoiceCurrency,
                    facilityId: prep.FacilityId,
                    taxRate: _financialResolver != null ? 0m : request.TaxRate,
                    notes: $"Billing run for period {period.PeriodCode} ({period.StartDateUtc:yyyy-MM-dd} to {period.EndDateUtc:yyyy-MM-dd})");

                int lineNumber = 1;
                foreach (var act in prep.Activities)
                {
                    var chargeCategory = ResolveChargeCategory(act.ActivityType);
                    var unitPrice = act.UnitPrice ?? 0m;
                    var totalAmount = act.TotalAmount ?? 0m;

                    var line = InvoiceLine.Create(
                        lineNumber: lineNumber++,
                        category: chargeCategory,
                        description: string.IsNullOrWhiteSpace(act.Description) ? $"{act.ActivityType} ({act.SourceReference})" : act.Description,
                        quantity: act.Quantity,
                        unitOfMeasure: act.UnitOfMeasure,
                        unitPrice: unitPrice,
                        totalAmount: totalAmount,
                        billableActivityId: act.Id,
                        activityType: act.ActivityType,
                        facilityId: act.FacilityId,
                        metadataJson: act.MetadataJson);

                    invoice.AddLine(line);

                    if (!request.DryRun)
                    {
                        if (act.BillingPeriodId == null)
                        {
                            act.AssignBillingPeriod(period.Id);
                        }
                        act.MarkInvoiced(invoice.Id, line.Id, now);
                    }
                }

                if (resolvedCfg != null)
                {
                    invoice.ApplyFinancialSnapshot(
                        legalEntityId: resolvedCfg.LegalEntityId,
                        sellerLegalCode: resolvedCfg.LegalCode,
                        sellerLegalName: resolvedCfg.LegalName,
                        sellerTaxIdentifierType: resolvedCfg.SellerTaxIdentifierType,
                        sellerTaxRegistrationNumber: resolvedCfg.SellerTaxRegistrationNumber,
                        sellerCountryCode: resolvedCfg.SellerCountryCode,
                        sellerAddressSnapshot: resolvedCfg.SellerAddressSnapshot,
                        isCbmsMandated: resolvedCfg.IsCbmsMandated,
                        legalEntityConfigRevision: resolvedCfg.LegalEntityConfigRevision,
                        buyerTaxProfileId: resolvedCfg.ClientTaxProfileId,
                        buyerTaxProfileConfigRevision: resolvedCfg.ClientTaxProfileConfigRevision,
                        buyerLegalNameSnapshot: resolvedCfg.BuyerLegalNameSnapshot,
                        buyerAddressSnapshot: resolvedCfg.BuyerAddressSnapshot,
                        buyerTaxIdentifierType: resolvedCfg.BuyerTaxIdentifierType,
                        buyerTaxRegistrationNumber: resolvedCfg.BuyerTaxRegistrationNumber,
                        buyerExemptionStatus: resolvedCfg.BuyerExemptionStatus,
                        buyerExemptionCertificateNumber: resolvedCfg.BuyerExemptionCertificateNumber,
                        taxJurisdictionId: resolvedCfg.TaxJurisdictionId,
                        taxJurisdictionCode: resolvedCfg.TaxJurisdictionCode,
                        taxJurisdictionConfigRevision: resolvedCfg.TaxJurisdictionConfigRevision,
                        taxRateRuleId: resolvedCfg.TaxRateRuleId,
                        taxRateRuleCode: resolvedCfg.TaxRateRuleCode,
                        taxRateRuleConfigRevision: resolvedCfg.TaxRateRuleConfigRevision,
                        taxCalculationBasis: resolvedCfg.TaxCalculationBasis,
                        resolvedTaxRatePercentage: resolvedCfg.TaxRatePercentage,
                        configScopeEpochSnapshot: resolvedCfg.CountryEpoch,
                        reportingCurrencyCode: resolvedCfg.ReportingCurrencyCode,
                        exchangeRate: resolvedCfg.ExchangeRate,
                        fxRateRecordId: resolvedCfg.FxRateRecordId,
                        fxSourceAuthority: resolvedCfg.FxSourceAuthority,
                        fxEffectiveDateUtc: resolvedCfg.FxEffectiveDateUtc,
                        capturedAtUtc: now);
                }

                createdInvoices.Add(invoice);
                summaries.Add(new InvoiceSummaryDto(
                    InvoiceId: invoice.Id,
                    InvoiceNumber: invoice.InvoiceNumber,
                    Currency: invoice.Currency,
                    FacilityId: invoice.FacilityId,
                    SubtotalAmount: invoice.SubtotalAmount,
                    TaxAmount: invoice.TaxAmount,
                    TotalAmount: invoice.TotalAmount,
                    LinesCount: invoice.Lines.Count));
            }

            // 4. Commit state atomically while holding sequence locks (if not dry-run)
            if (!request.DryRun)
            {
                if (period.Status == BillingPeriodStatus.Open)
                {
                    period.Lock(now);
                }
                period.Close(now);
                period.MarkInvoiced(now);

                await _dbContext.Invoices.AddRangeAsync(createdInvoices, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
        }
        finally
        {
            if (seqLockHandle != null)
            {
                await seqLockHandle.DisposeAsync();
            }
        }

        var totalInvoiced = summaries.Sum(s => s.TotalAmount);
        var totalActivities = eligibleActivities.Count;

        _logger.LogInformation(
            "Commercial billing run completed. Invoices: {Count}, Activities: {Activities}, Total: {Total} (DryRun: {DryRun})",
            createdInvoices.Count, totalActivities, totalInvoiced, request.DryRun);

        return new BillingRunResult(
            BillingPeriodId: period.Id,
            ClientId: request.ClientId,
            IsSuccess: true,
            DryRun: request.DryRun,
            InvoicesCreatedCount: createdInvoices.Count,
            TotalActivitiesInvoicedCount: totalActivities,
            TotalInvoicedAmount: totalInvoiced,
            InvoiceSummaries: summaries);
    }

    private static InvoiceChargeCategory ResolveChargeCategory(BillableActivityType type)
    {
        return type switch
        {
            BillableActivityType.StoragePalletDay or
            BillableActivityType.StorageCartonDay or
            BillableActivityType.StorageCbmDay => InvoiceChargeCategory.Storage,

            BillableActivityType.InboundReceiving or
            BillableActivityType.InboundInspection or
            BillableActivityType.Putaway or
            BillableActivityType.CrossDock or
            BillableActivityType.OrderProcessing or
            BillableActivityType.PickLine or
            BillableActivityType.PickUnit or
            BillableActivityType.PackingCarton or
            BillableActivityType.PackagingMaterial or
            BillableActivityType.ShippingHandling or
            BillableActivityType.ReturnProcessing or
            BillableActivityType.ReturnInspection or
            BillableActivityType.Restocking => InvoiceChargeCategory.Handling,

            BillableActivityType.CarrierFreight => InvoiceChargeCategory.Freight,

            BillableActivityType.SpecialHandling or
            BillableActivityType.KittingAndAssembly or
            BillableActivityType.CustomVas => InvoiceChargeCategory.Vas,

            _ => InvoiceChargeCategory.Handling
        };
    }
}
