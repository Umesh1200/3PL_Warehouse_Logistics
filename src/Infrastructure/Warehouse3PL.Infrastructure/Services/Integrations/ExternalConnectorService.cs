using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2 (F01 + F02 + F04 hardened): Orchestration service connecting MDM-3.5 CBMS queue entries,
/// MDM-4.2 conditional VCTS shipments, and MDM-1.2 NRB FX rate drafts to the accepted MDM-5.1
/// Integration Hub, D4 Credential Vault, and Outbox.
/// - Enforces shared authoritative statutory validation (F01).
/// - Enforces shared endpoint security BEFORE vault credential resolution (F02).
/// - Separates Sandbox/contract-test NRB FX dry-run from authoritative Production fx_rates ingestion,
///   with atomic lock-serialized duplicate handling and SHA-256 hash conflict detection (F04).
/// </summary>
public sealed class ExternalConnectorService : IExternalConnectorService
{
    private readonly IApplicationDbContext _db;
    private readonly IIntegrationHubService _hub;
    private readonly ICredentialVaultService _vault;
    private readonly IExternalConnectorRegistry _registry;
    private readonly NrbFxPollingConnector _nrbConnector;
    private readonly ExternalConnectorOptions _options;
    private readonly StatutoryDispatchValidator _statutoryValidator;

    public ExternalConnectorService(
        IApplicationDbContext db,
        IIntegrationHubService hub,
        ICredentialVaultService vault,
        IExternalConnectorRegistry registry,
        NrbFxPollingConnector nrbConnector,
        IOptions<ExternalConnectorOptions> options,
        StatutoryDispatchValidator? statutoryValidator = null)
    {
        _db = db;
        _hub = hub;
        _vault = vault;
        _registry = registry;
        _nrbConnector = nrbConnector;
        _options = options.Value;
        _statutoryValidator = statutoryValidator ?? new StatutoryDispatchValidator(db);
    }

    public IReadOnlyList<ExternalConnectorDescriptorDto> GetConnectorCatalog(bool includePlatformRestricted)
    {
        var all = _registry.GetDescriptors();
        return includePlatformRestricted
            ? all
            : all.Where(d => !IntegrationConnection.IsPlatformRestrictedCategory(d.Category)).ToList();
    }

    public Task<IntegrationOutboxEventDto> EnqueueCbmsQueueEntryAsync(
        Guid cbmsQueueEntryId,
        EnqueueCbmsSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        // F03-R02: Serialize cross-connection reservation on the single authoritative statutory obligation key!
        var reservationKey = StatutoryDispatchValidator.BuildCbmsReservationKey(cbmsQueueEntryId);
        return _db.ExecuteWithNamedAdvisoryLockAsync(reservationKey, async () =>
        {
            var conn = await _db.IntegrationConnections
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

            var validated = await _statutoryValidator.ValidateCbmsForEnqueueAsync(
                conn, cbmsQueueEntryId, request.CorrelationId, cancellationToken);

            return await _hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                IntegrationConnectionId: conn.Id,
                EventType: StatutoryDispatchValidator.CbmsEventType,
                IdempotencyKey: validated.IdempotencyKey,
                PayloadJson: validated.AuthoritativePayloadJson,
                PayloadVersion: 1), cancellationToken);
        }, cancellationToken);
    }

    public Task<IntegrationOutboxEventDto> EnqueueVctsShipmentAsync(
        Guid shipmentId,
        EnqueueVctsSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        // F03-R02: Serialize cross-connection reservation on the single authoritative statutory obligation key!
        var reservationKey = StatutoryDispatchValidator.BuildVctsReservationKey(shipmentId);
        return _db.ExecuteWithNamedAdvisoryLockAsync(reservationKey, async () =>
        {
            var conn = await _db.IntegrationConnections
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

            var validated = await _statutoryValidator.ValidateVctsForEnqueueAsync(
                conn, shipmentId, request.CorrelationId, cancellationToken);

            return await _hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                IntegrationConnectionId: conn.Id,
                EventType: StatutoryDispatchValidator.VctsEventType,
                IdempotencyKey: validated.IdempotencyKey,
                PayloadJson: validated.AuthoritativePayloadJson,
                PayloadVersion: 1), cancellationToken);
        }, cancellationToken);
    }

    public async Task<PollNrbFxRatesResultDto> PollNrbFxRatesAsync(
        PollNrbFxRatesRequest request,
        CancellationToken cancellationToken = default)
    {
        var conn = await _db.IntegrationConnections
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

        if (conn.Category != IntegrationCategory.StatutoryFx)
            throw new ValidationException(nameof(request.IntegrationConnectionId), "Target integration connection must have category StatutoryFx.");
        if (!string.Equals(conn.ProviderCode, "NRB-NP", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException(nameof(request.IntegrationConnectionId), "NRB daily FX polling requires an authoritative NRB-NP provider connection.");
        if (!conn.IsActive || conn.Status != IntegrationConnectionStatus.Active)
            throw new InvalidDomainStateException($"StatutoryFx connection '{conn.ConnectionCode}' must be Active.");

        var isLiveProd = conn.Environment == IntegrationEnvironment.Production;
        if (isLiveProd && !_options.EnableLiveNrbFxPolling)
        {
            throw new DomainException(
                "Production NRB daily FX polling is gated until ExternalConnectors:EnableLiveNrbFxPolling=true (D2).",
                "MDM_5_2_CONNECTOR_GATED");
        }

        // F02: Validate destination endpoint BEFORE resolving any vaulted credentials!
        var epCheck = await ExternalEndpointSecurityPolicy.ValidateAsync(conn, _options, cancellationToken);
        if (!epCheck.IsAllowed)
        {
            throw new DomainException(
                epCheck.ErrorMessage ?? "NRB FX endpoint rejected by security policy.",
                epCheck.ErrorCode ?? "ENDPOINT_BLOCKED");
        }

        IReadOnlyList<ResolvedActiveSecret> secrets = [];
        if (conn.AuthType != IntegrationAuthType.None)
        {
            var credName = ExternalConnectorEventDispatcher.ResolveCredentialName(conn);
            var scope = IntegrationExecutionScope.ForAuthorizedConnections(
                [conn.Id], conn.ClientId, conn.FacilityId, validateClientScope: true, validateFacilityScope: true);
            secrets = await _vault.ResolveActiveSecretsForExecutionAsync(
                conn.Id, credName, conn.ClientId, cancellationToken, conn.FacilityId, validateFacilityScope: true, executionScope: scope);
        }

        var bulletin = await _nrbConnector.FetchBulletinAsync(conn, secrets, request.AsOfDate, cancellationToken);

        // F04: Strictly separate Sandbox/Staging contract-test bulletin validation from authoritative
        // NRB financial master data! Simulated/contract-test polls NEVER insert Draft rows into fx_rates.
        if (!isLiveProd)
        {
            return new PollNrbFxRatesResultDto(
                IntegrationConnectionId: conn.Id,
                ProviderCode: conn.ProviderCode,
                OutcomeMode: "ContractTestDryRun",
                IsSimulated: true,
                BulletinVersion: bulletin.BulletinVersion,
                RatesFetchedCount: bulletin.Quotes.Count,
                DraftRatesCreatedCount: 0,
                DuplicateRatesSkippedCount: 0,
                CreatedDraftRateIds: [],
                SummaryMessage: $"Contract-test dry-run validated {bulletin.Quotes.Count} NRB FX quote(s) ({bulletin.BulletinVersion}, sha256={bulletin.IntegrityHashSha256[..12]}...); zero simulated rows written to authoritative fx_rates.");
        }

        // F04-R01: Serialize authoritative Production NRB ingestion on a GLOBAL NRB bulletin advisory lock
        // across ALL NRB connections, and validate ALL quotes for hash conflicts BEFORE inserting any row!
        var globalBulletinLockKey = $"NRB_FX_BULLETIN:{bulletin.BulletinVersion}";
        return await _db.ExecuteWithNamedAdvisoryLockAsync(globalBulletinLockKey, async () =>
        {
            var toCreate = new List<NrbFxPollingConnector.ParsedNrbFxQuote>();
            int skipped = 0;

            foreach (var q in bulletin.Quotes)
            {
                var existing = await _db.FxRateRecords
                    .AsNoTracking()
                    .FirstOrDefaultAsync(r => r.BaseCurrencyCode == q.BaseCurrencyCode &&
                                              r.QuoteCurrencyCode == "NPR" &&
                                              r.SourceAuthority == FxRateSourceAuthority.NRB &&
                                              r.BulletinVersion == bulletin.BulletinVersion,
                        cancellationToken);

                if (existing != null)
                {
                    if (!string.IsNullOrWhiteSpace(existing.IntegrityHash) &&
                        !string.Equals(existing.IntegrityHash, bulletin.IntegrityHashSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new DomainException(
                            $"NRB FX bulletin '{bulletin.BulletinVersion}' for {q.BaseCurrencyCode}/NPR conflicts with existing persisted SHA-256 integrity hash.",
                            "NRB_FX_BULLETIN_HASH_CONFLICT");
                    }

                    skipped++;
                    continue;
                }

                toCreate.Add(q);
            }

            var createdIds = new List<Guid>(toCreate.Count);
            foreach (var q in toCreate)
            {
                var mid = Math.Round((q.BuyRate + q.SellRate) / 2m, 6, MidpointRounding.AwayFromZero);
                var draft = FxRateRecord.CreateDraft(
                    baseCurrencyCode: q.BaseCurrencyCode,
                    quoteCurrencyCode: "NPR",
                    effectiveFromUtc: bulletin.PublishedAtUtc,
                    effectiveToUtc: bulletin.PublishedAtUtc.AddDays(1),
                    unitMultiplier: q.UnitMultiplier,
                    buyRate: q.BuyRate,
                    sellRate: q.SellRate,
                    midRate: mid,
                    sourceAuthority: FxRateSourceAuthority.NRB,
                    bulletinVersion: bulletin.BulletinVersion,
                    publishedAtUtc: bulletin.PublishedAtUtc,
                    benchmarkSeriesId: $"NRB-{q.BaseCurrencyCode}-NPR",
                    integrityHash: bulletin.IntegrityHashSha256,
                    evidenceReference: bulletin.EvidenceReference,
                    transformationTrace: "Ingested via MDM-5.2 NrbFxPollingConnector (LiveExternal)");

                _db.FxRateRecords.Add(draft);
                createdIds.Add(draft.Id);
            }

            if (createdIds.Count > 0)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }

            return new PollNrbFxRatesResultDto(
                IntegrationConnectionId: conn.Id,
                ProviderCode: conn.ProviderCode,
                OutcomeMode: "LiveExternal",
                IsSimulated: false,
                BulletinVersion: bulletin.BulletinVersion,
                RatesFetchedCount: bulletin.Quotes.Count,
                DraftRatesCreatedCount: createdIds.Count,
                DuplicateRatesSkippedCount: skipped,
                CreatedDraftRateIds: createdIds,
                SummaryMessage: $"Fetched {bulletin.Quotes.Count} authoritative NRB FX quote(s) ({bulletin.BulletinVersion}); created {createdIds.Count} MDM-1.2 Draft record(s) pending maker-checker approval, skipped {skipped} duplicate(s).");
        }, cancellationToken);
    }
}
