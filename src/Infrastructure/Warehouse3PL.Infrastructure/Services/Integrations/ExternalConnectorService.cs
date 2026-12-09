using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2: Orchestration service connecting MDM-3.5 CBMS queue entries, MDM-4.2 conditional VCTS
/// shipments, and MDM-1.2 NRB FX rate drafts to the accepted MDM-5.1 Integration Hub, Vault, and Outbox.
/// Never fabricates government acknowledgements or bypasses statutory readiness invariants.
/// </summary>
public sealed class ExternalConnectorService : IExternalConnectorService
{
    private readonly IApplicationDbContext _db;
    private readonly IIntegrationHubService _hub;
    private readonly ICredentialVaultService _vault;
    private readonly IExternalConnectorRegistry _registry;
    private readonly NrbFxPollingConnector _nrbConnector;
    private readonly ExternalConnectorOptions _options;

    public ExternalConnectorService(
        IApplicationDbContext db,
        IIntegrationHubService hub,
        ICredentialVaultService vault,
        IExternalConnectorRegistry registry,
        NrbFxPollingConnector nrbConnector,
        IOptions<ExternalConnectorOptions> options)
    {
        _db = db;
        _hub = hub;
        _vault = vault;
        _registry = registry;
        _nrbConnector = nrbConnector;
        _options = options.Value;
    }

    public IReadOnlyList<ExternalConnectorDescriptorDto> GetConnectorCatalog(bool includePlatformRestricted)
    {
        var all = _registry.GetDescriptors();
        return includePlatformRestricted
            ? all
            : all.Where(d => !IntegrationConnection.IsPlatformRestrictedCategory(d.Category)).ToList();
    }

    public async Task<IntegrationOutboxEventDto> EnqueueCbmsQueueEntryAsync(
        Guid cbmsQueueEntryId,
        EnqueueCbmsSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        var conn = await _db.IntegrationConnections
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

        if (conn.Category != IntegrationCategory.StatutoryCbms)
            throw new ValidationException(nameof(request.IntegrationConnectionId), "Target integration connection must have category StatutoryCbms.");
        if (!conn.IsActive || conn.Status != IntegrationConnectionStatus.Active)
            throw new InvalidDomainStateException($"StatutoryCbms connection '{conn.ConnectionCode}' must be Active.");

        var entry = await _db.CbmsStatutoryQueueEntries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == cbmsQueueEntryId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), cbmsQueueEntryId);

        // Enforce MDM-3.5 statutory readiness invariants before enqueueing!
        if (entry.Status != CbmsQueueStatus.ReadyForDispatch)
        {
            throw new InvalidDomainStateException(
                $"CBMS queue entry '{entry.DocumentNumber}' must be in ReadyForDispatch status before connector enqueue (current: '{entry.Status}').");
        }

        if (!entry.IsTaxBreakdownResolved || string.IsNullOrWhiteSpace(entry.SellerPanSnapshot))
        {
            throw new DomainException(
                $"CBMS queue entry '{entry.DocumentNumber}' lacks resolved tax breakdown or Seller PAN snapshot.",
                "CBMS_READINESS_INCOMPLETE");
        }

        // Verify immutable MDM-3.5 SHA-256 payload hash before enqueueing
        var computedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.CanonicalPayloadJson ?? string.Empty))).ToLowerInvariant();
        if (!string.Equals(computedHash, entry.PayloadHashSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(
                $"CBMS queue entry '{entry.DocumentNumber}' failed immutable SHA-256 payload hash verification.",
                "CBMS_PAYLOAD_HASH_MISMATCH");
        }

        // Tenant & facility scope compatibility between connection and statutory document
        if (conn.ClientId.HasValue && conn.ClientId.Value != entry.ClientId)
            throw new ForbiddenException("CBMS queue entry ClientId does not match target StatutoryCbms connection scope.");
        if (conn.FacilityId.HasValue && entry.FacilityId.HasValue && conn.FacilityId.Value != entry.FacilityId.Value)
            throw new ForbiddenException("CBMS queue entry FacilityId does not match target StatutoryCbms connection scope.");

        var outboundPayload = JsonSerializer.Serialize(new
        {
            queueEntryId = entry.Id,
            documentType = entry.DocumentType.ToString(),
            documentId = entry.DocumentId,
            documentNumber = entry.DocumentNumber,
            fiscalYearLabel = entry.FiscalYearLabel,
            sellerPan = entry.SellerPanSnapshot,
            iroSoftwarePermitRef = entry.IroSoftwarePermitRefSnapshot,
            buyerName = entry.BuyerNameSnapshot,
            buyerTaxNumber = entry.BuyerTaxNumberSnapshot,
            currency = entry.Currency,
            subtotalAmount = entry.SubtotalAmount,
            taxAmount = entry.TaxAmount,
            totalAmount = entry.TotalAmount,
            isTaxBreakdownResolved = entry.IsTaxBreakdownResolved,
            taxBreakdownStatus = entry.TaxBreakdownStatus,
            payloadHashSha256 = entry.PayloadHashSha256,
            correlationId = request.CorrelationId ?? $"cbms-{entry.Id:N}"
        });

        var idempotencyKey = $"cbms:{entry.Id:N}:{entry.PayloadHashSha256[..Math.Min(16, entry.PayloadHashSha256.Length)]}";
        return await _hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            IntegrationConnectionId: conn.Id,
            EventType: "CbmsStatutorySubmission",
            IdempotencyKey: idempotencyKey,
            PayloadJson: outboundPayload,
            PayloadVersion: 1), cancellationToken);
    }

    public async Task<IntegrationOutboxEventDto> EnqueueVctsShipmentAsync(
        Guid shipmentId,
        EnqueueVctsSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        var conn = await _db.IntegrationConnections
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

        if (conn.Category != IntegrationCategory.StatutoryVcts)
            throw new ValidationException(nameof(request.IntegrationConnectionId), "Target integration connection must have category StatutoryVcts.");
        if (!conn.IsActive || conn.Status != IntegrationConnectionStatus.Active)
            throw new InvalidDomainStateException($"StatutoryVcts connection '{conn.ConnectionCode}' must be Active.");

        var shipment = await _db.Shipments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Shipment), shipmentId);

        // Enforce MDM-4.2 conditional VCTS readiness invariant!
        if (shipment.VctsReadinessStatus != VctsReadinessStatus.ReadyPendingConnector)
        {
            throw new InvalidDomainStateException(
                $"Shipment '{shipment.ShipmentNumber}' must be in VctsReadinessStatus.ReadyPendingConnector before connector enqueue (current: '{shipment.VctsReadinessStatus?.ToString() ?? "NotEvaluated"}').");
        }

        if (string.IsNullOrWhiteSpace(shipment.BillOfLadingNumber) || shipment.TotalWeightKg <= 0)
        {
            throw new DomainException(
                $"Shipment '{shipment.ShipmentNumber}' lacks mandatory BOL number or positive weight for VCTS submission.",
                "VCTS_READINESS_INCOMPLETE");
        }

        var vehicleReg = shipment.VehicleFleetId.HasValue
            ? await _db.VehicleFleets.IgnoreQueryFilters().AsNoTracking()
                .Where(v => v.Id == shipment.VehicleFleetId.Value)
                .Select(v => v.RegistrationNumber)
                .FirstOrDefaultAsync(cancellationToken)
            : null;
        var driverLic = shipment.DriverProfileId.HasValue
            ? await _db.DriverProfiles.IgnoreQueryFilters().AsNoTracking()
                .Where(d => d.Id == shipment.DriverProfileId.Value)
                .Select(d => d.LicenseNumber)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        if (string.IsNullOrWhiteSpace(vehicleReg) || string.IsNullOrWhiteSpace(driverLic))
        {
            throw new DomainException(
                $"Shipment '{shipment.ShipmentNumber}' lacks assigned vehicle registration or driver license required for VCTS.",
                "VCTS_FLEET_DATA_MISSING");
        }

        if (conn.FacilityId.HasValue && conn.FacilityId.Value != shipment.FacilityId)
            throw new ForbiddenException("Shipment FacilityId does not match target StatutoryVcts connection scope.");

        var outboundPayload = JsonSerializer.Serialize(new
        {
            shipmentId = shipment.Id,
            shipmentNumber = shipment.ShipmentNumber,
            originCountryCode = shipment.OriginFacilityCountryCode ?? "NP",
            issuingLegalEntityId = shipment.IssuingLegalEntityId,
            issuingLegalName = shipment.IssuingLegalName,
            billOfLadingNumber = shipment.BillOfLadingNumber,
            vehicleRegistration = vehicleReg,
            driverLicense = driverLic,
            totalWeightKg = shipment.TotalWeightKg,
            vctsReferenceCode = shipment.VctsReferenceCode,
            correlationId = request.CorrelationId ?? $"vcts-{shipment.Id:N}"
        });

        var idempotencyKey = $"vcts:{shipment.Id:N}:{shipment.BillOfLadingNumber.Trim().ToUpperInvariant()}";
        return await _hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            IntegrationConnectionId: conn.Id,
            EventType: "VctsConsignmentSubmission",
            IdempotencyKey: idempotencyKey,
            PayloadJson: outboundPayload,
            PayloadVersion: 1), cancellationToken);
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
        if (!conn.IsActive || conn.Status != IntegrationConnectionStatus.Active)
            throw new InvalidDomainStateException($"StatutoryFx connection '{conn.ConnectionCode}' must be Active.");

        var isLiveProd = conn.Environment == IntegrationEnvironment.Production;
        if (isLiveProd && !_options.EnableLiveNrbFxPolling)
        {
            throw new DomainException(
                "Production NRB daily FX polling is gated until ExternalConnectors:EnableLiveNrbFxPolling=true (D2).",
                "MDM_5_2_CONNECTOR_GATED");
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

        var createdIds = new List<Guid>();
        int skipped = 0;

        // Persist fetched NRB rates strictly as MDM-1.2 Drafts (never bypassing FX approval governance!)
        foreach (var q in bulletin.Quotes)
        {
            var alreadyExists = await _db.FxRateRecords
                .AsNoTracking()
                .AnyAsync(r => r.BaseCurrencyCode == q.BaseCurrencyCode &&
                               r.QuoteCurrencyCode == "NPR" &&
                               r.SourceAuthority == FxRateSourceAuthority.NRB &&
                               r.BulletinVersion == bulletin.BulletinVersion,
                    cancellationToken);

            if (alreadyExists)
            {
                skipped++;
                continue;
            }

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
                transformationTrace: $"Ingested via MDM-5.2 NrbFxPollingConnector ({(isLiveProd ? "LiveExternal" : "ContractTestHttp")})");

            _db.FxRateRecords.Add(draft);
            createdIds.Add(draft.Id);
        }

        if (createdIds.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        var mode = isLiveProd ? "LiveExternal" : "ContractTestHttp";
        return new PollNrbFxRatesResultDto(
            IntegrationConnectionId: conn.Id,
            ProviderCode: conn.ProviderCode,
            OutcomeMode: mode,
            IsSimulated: !isLiveProd,
            BulletinVersion: bulletin.BulletinVersion,
            RatesFetchedCount: bulletin.Quotes.Count,
            DraftRatesCreatedCount: createdIds.Count,
            DuplicateRatesSkippedCount: skipped,
            CreatedDraftRateIds: createdIds,
            SummaryMessage: $"Fetched {bulletin.Quotes.Count} NRB FX quote(s) ({bulletin.BulletinVersion}); created {createdIds.Count} MDM-1.2 Draft record(s), skipped {skipped} duplicate(s).");
    }
}
