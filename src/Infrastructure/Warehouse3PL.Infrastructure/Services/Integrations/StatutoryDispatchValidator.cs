using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2 (F01 + F03): Shared authoritative statutory validator invoked at:
/// 1. Connector enqueue (ExternalConnectorService),
/// 2. Generic outbox enqueue & manual replay (IntegrationHubService — closes bypass routes),
/// 3. Pre-transmission dispatch (ExternalConnectorEventDispatcher — catches source mutations after enqueue).
/// Always reloads authoritative database state for CBMS queue entries + source invoices/credit notes
/// and VCTS shipments + facilities + legal entities + fleet + driver profiles.
/// </summary>
public sealed class StatutoryDispatchValidator
{
    public const string CbmsEventType = "CbmsStatutorySubmission";
    public const string VctsEventType = "VctsConsignmentSubmission";
    public const string AmbiguousOutcomeErrorCode = "STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED";

    private readonly IApplicationDbContext _db;

    public StatutoryDispatchValidator(IApplicationDbContext db)
    {
        _db = db;
    }

    public sealed record StatutoryValidationResult(
        bool IsValid,
        string? ErrorCode,
        string? ErrorMessage,
        Guid? SourceObligationId = null);

    public sealed record ValidatedCbmsContext(
        CbmsStatutoryQueueEntry Entry,
        string IdempotencyKey,
        string AuthoritativePayloadJson);

    public sealed record ValidatedVctsContext(
        Shipment Shipment,
        string ConsignorPan,
        string VehicleRegistration,
        string DriverLicense,
        string IdempotencyKey,
        string AuthoritativePayloadJson);

    public static bool IsStatutoryOutboundCategory(IntegrationCategory category)
        => category is IntegrationCategory.StatutoryCbms or IntegrationCategory.StatutoryVcts;

    public async Task<ValidatedCbmsContext> ValidateCbmsForEnqueueAsync(
        IntegrationConnection conn,
        Guid cbmsQueueEntryId,
        string? correlationId,
        CancellationToken ct)
    {
        if (conn.Category != IntegrationCategory.StatutoryCbms)
            throw new ValidationException(nameof(conn.Id), "Target integration connection must have category StatutoryCbms.");
        if (!conn.IsActive || conn.Status != IntegrationConnectionStatus.Active)
            throw new InvalidDomainStateException($"StatutoryCbms connection '{conn.ConnectionCode}' must be Active.");

        var entry = await _db.CbmsStatutoryQueueEntries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == cbmsQueueEntryId, ct)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), cbmsQueueEntryId);

        var check = await ValidateCbmsEntryCoreAsync(conn, entry, currentOutboxEventId: null, ct);
        if (!check.IsValid)
        {
            ThrowForFailure(check);
        }

        var idempotencyKey = BuildCbmsIdempotencyKey(entry);
        var payloadJson = BuildCbmsAuthoritativePayload(entry, correlationId);
        return new ValidatedCbmsContext(entry, idempotencyKey, payloadJson);
    }

    public async Task<ValidatedVctsContext> ValidateVctsForEnqueueAsync(
        IntegrationConnection conn,
        Guid shipmentId,
        string? correlationId,
        CancellationToken ct)
    {
        if (conn.Category != IntegrationCategory.StatutoryVcts)
            throw new ValidationException(nameof(conn.Id), "Target integration connection must have category StatutoryVcts.");
        if (!conn.IsActive || conn.Status != IntegrationConnectionStatus.Active)
            throw new InvalidDomainStateException($"StatutoryVcts connection '{conn.ConnectionCode}' must be Active.");

        var shipment = await _db.Shipments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(Shipment), shipmentId);

        var (check, consignorPan, vehicleReg, driverLic) = await ValidateVctsShipmentCoreAsync(conn, shipment, currentOutboxEventId: null, ct);
        if (!check.IsValid)
        {
            ThrowForFailure(check);
        }

        var idempotencyKey = BuildVctsIdempotencyKey(shipment);
        var payloadJson = BuildVctsAuthoritativePayload(shipment, consignorPan!, vehicleReg!, driverLic!, correlationId);
        return new ValidatedVctsContext(shipment, consignorPan!, vehicleReg!, driverLic!, idempotencyKey, payloadJson);
    }

    /// <summary>
    /// Validates a statutory outbox event payload against authoritative database state.
    /// Enforced at generic outbox enqueue, manual replay, and immediately prior to external transmission.
    /// </summary>
    public async Task<StatutoryValidationResult> ValidateStatutoryOutboxEventAsync(
        IntegrationConnection conn,
        string eventType,
        string idempotencyKey,
        string payloadJson,
        Guid? currentOutboxEventId,
        CancellationToken ct)
    {
        if (conn.Category == IntegrationCategory.StatutoryCbms)
        {
            if (!string.Equals(eventType, CbmsEventType, StringComparison.Ordinal))
            {
                return new StatutoryValidationResult(false, "CBMS_UNSUPPORTED_EVENT_TYPE",
                    $"StatutoryCbms connection accepts only '{CbmsEventType}' events (received '{eventType}').");
            }

            if (!TryParseJsonObject(payloadJson, out var root))
                return new StatutoryValidationResult(false, "INVALID_PAYLOAD_JSON", "CBMS payload must be a JSON object.");

            if (!root.TryGetProperty("queueEntryId", out var qIdEl) || !Guid.TryParse(qIdEl.GetString(), out var queueEntryId))
                return new StatutoryValidationResult(false, "CBMS_PAYLOAD_CONTRACT_INVALID", "CBMS payload missing valid queueEntryId.");

            var entry = await _db.CbmsStatutoryQueueEntries
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == queueEntryId, ct);
            if (entry == null)
                return new StatutoryValidationResult(false, "CBMS_QUEUE_ENTRY_NOT_FOUND", $"Authoritative CBMS queue entry '{queueEntryId}' does not exist.");

            var core = await ValidateCbmsEntryCoreAsync(conn, entry, currentOutboxEventId, ct);
            if (!core.IsValid) return core;

            var expectedPrefix = $"cbms:{entry.Id:N}:";
            if (!idempotencyKey.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "CBMS_IDEMPOTENCY_KEY_MISMATCH",
                    $"CBMS idempotency key must bind to authoritative queue entry prefix '{expectedPrefix}'.");
            }

            // Bind outbound payload fields strictly to authoritative CBMS queue entry content
            if (!MatchesString(root, "documentNumber", entry.DocumentNumber, ignoreCase: true) ||
                !MatchesGuid(root, "documentId", entry.DocumentId) ||
                !MatchesString(root, "sellerPan", entry.SellerPanSnapshot, ignoreCase: false) ||
                !MatchesString(root, "payloadHashSha256", entry.PayloadHashSha256, ignoreCase: true) ||
                !MatchesBool(root, "isTaxBreakdownResolved", true) ||
                !MatchesDecimal(root, "totalAmount", entry.TotalAmount))
            {
                return new StatutoryValidationResult(false, "CBMS_PAYLOAD_SOURCE_MISMATCH",
                    "CBMS outbound payload does not match authoritative CbmsStatutoryQueueEntry fields or immutable hash.", entry.Id);
            }

            return new StatutoryValidationResult(true, null, null, entry.Id);
        }

        if (conn.Category == IntegrationCategory.StatutoryVcts)
        {
            if (!string.Equals(eventType, VctsEventType, StringComparison.Ordinal))
            {
                return new StatutoryValidationResult(false, "VCTS_UNSUPPORTED_EVENT_TYPE",
                    $"StatutoryVcts connection accepts only '{VctsEventType}' events (received '{eventType}').");
            }

            if (!TryParseJsonObject(payloadJson, out var root))
                return new StatutoryValidationResult(false, "INVALID_PAYLOAD_JSON", "VCTS payload must be a JSON object.");

            if (!root.TryGetProperty("shipmentId", out var sIdEl) || !Guid.TryParse(sIdEl.GetString(), out var shipmentId))
                return new StatutoryValidationResult(false, "VCTS_PAYLOAD_CONTRACT_INVALID", "VCTS payload missing valid shipmentId.");

            var shipment = await _db.Shipments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, ct);
            if (shipment == null)
                return new StatutoryValidationResult(false, "VCTS_SHIPMENT_NOT_FOUND", $"Authoritative shipment '{shipmentId}' does not exist or is deleted.");

            var (core, consignorPan, vehicleReg, driverLic) = await ValidateVctsShipmentCoreAsync(conn, shipment, currentOutboxEventId, ct);
            if (!core.IsValid) return core;

            var expectedPrefix = $"vcts:{shipment.Id:N}:";
            if (!idempotencyKey.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "VCTS_IDEMPOTENCY_KEY_MISMATCH",
                    $"VCTS idempotency key must bind to authoritative shipment prefix '{expectedPrefix}'.");
            }

            if (!MatchesString(root, "billOfLadingNumber", shipment.BillOfLadingNumber!, ignoreCase: true) ||
                !MatchesString(root, "vehicleRegistration", vehicleReg!, ignoreCase: true) ||
                !MatchesString(root, "driverLicense", driverLic!, ignoreCase: true) ||
                !MatchesString(root, "consignorPan", consignorPan!, ignoreCase: false) ||
                !MatchesGuid(root, "issuingLegalEntityId", shipment.IssuingLegalEntityId!.Value) ||
                !MatchesDecimal(root, "totalWeightKg", shipment.TotalWeightKg))
            {
                return new StatutoryValidationResult(false, "VCTS_PAYLOAD_SOURCE_MISMATCH",
                    "VCTS outbound payload is stale or mismatched against authoritative shipment, legal entity, vehicle, or driver state.", shipment.Id);
            }

            return new StatutoryValidationResult(true, null, null, shipment.Id);
        }

        return new StatutoryValidationResult(true, null, null);
    }

    private async Task<StatutoryValidationResult> ValidateCbmsEntryCoreAsync(
        IntegrationConnection conn,
        CbmsStatutoryQueueEntry entry,
        Guid? currentOutboxEventId,
        CancellationToken ct)
    {
        if (entry.Status != CbmsQueueStatus.ReadyForDispatch)
        {
            return new StatutoryValidationResult(false, "CBMS_NOT_READY_FOR_DISPATCH",
                $"CBMS queue entry '{entry.DocumentNumber}' must be in ReadyForDispatch status (current: '{entry.Status}').", entry.Id);
        }

        if (!entry.IsTaxBreakdownResolved || string.IsNullOrWhiteSpace(entry.SellerPanSnapshot))
        {
            return new StatutoryValidationResult(false, "CBMS_READINESS_INCOMPLETE",
                $"CBMS queue entry '{entry.DocumentNumber}' lacks resolved tax breakdown or Seller PAN snapshot.", entry.Id);
        }

        var computedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.CanonicalPayloadJson ?? string.Empty))).ToLowerInvariant();
        if (!string.Equals(computedHash, entry.PayloadHashSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new StatutoryValidationResult(false, "CBMS_PAYLOAD_HASH_MISMATCH",
                $"CBMS queue entry '{entry.DocumentNumber}' failed immutable SHA-256 payload hash verification.", entry.Id);
        }

        // Reload authoritative source Invoice or CreditNote and reject Draft / Voided / mismatched documents!
        if (entry.DocumentType == CbmsDocumentType.Invoice)
        {
            var inv = await _db.Invoices
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == entry.DocumentId, ct);
            if (inv == null)
            {
                return new StatutoryValidationResult(false, "CBMS_SOURCE_DOCUMENT_NOT_FOUND",
                    $"Authoritative source Invoice '{entry.DocumentId}' for CBMS entry '{entry.DocumentNumber}' was not found.", entry.Id);
            }
            if (inv.Status is InvoiceStatus.Draft or InvoiceStatus.Voided)
            {
                return new StatutoryValidationResult(false, "CBMS_SOURCE_DOCUMENT_INELIGIBLE",
                    $"Source Invoice '{inv.InvoiceNumber}' is in ineligible status '{inv.Status}' (Draft and Voided documents cannot be transmitted to CBMS).", entry.Id);
            }
            if (inv.ClientId != entry.ClientId || !string.Equals(inv.InvoiceNumber, entry.DocumentNumber, StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "CBMS_SOURCE_DOCUMENT_MISMATCH",
                    $"Source Invoice '{inv.InvoiceNumber}' does not match CBMS queue entry client or document number.", entry.Id);
            }
        }
        else if (entry.DocumentType == CbmsDocumentType.CreditNote)
        {
            var cn = await _db.CreditNotes
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == entry.DocumentId, ct);
            if (cn == null)
            {
                return new StatutoryValidationResult(false, "CBMS_SOURCE_DOCUMENT_NOT_FOUND",
                    $"Authoritative source CreditNote '{entry.DocumentId}' for CBMS entry '{entry.DocumentNumber}' was not found.", entry.Id);
            }
            if (cn.Status is CreditNoteStatus.Draft or CreditNoteStatus.Voided)
            {
                return new StatutoryValidationResult(false, "CBMS_SOURCE_DOCUMENT_INELIGIBLE",
                    $"Source CreditNote '{cn.CreditNoteNumber}' is in ineligible status '{cn.Status}' (Draft and Voided documents cannot be transmitted to CBMS).", entry.Id);
            }
            if (cn.ClientId != entry.ClientId || !string.Equals(cn.CreditNoteNumber, entry.DocumentNumber, StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "CBMS_SOURCE_DOCUMENT_MISMATCH",
                    $"Source CreditNote '{cn.CreditNoteNumber}' does not match CBMS queue entry client or document number.", entry.Id);
            }
        }
        else
        {
            return new StatutoryValidationResult(false, "CBMS_UNSUPPORTED_DOCUMENT_TYPE",
                $"Unsupported CBMS document type '{entry.DocumentType}'.", entry.Id);
        }

        // Strict nullable scope compatibility between connection and statutory document
        if (conn.ClientId.HasValue && conn.ClientId.Value != entry.ClientId)
            return new StatutoryValidationResult(false, "CBMS_SCOPE_MISMATCH", "CBMS queue entry ClientId does not match target StatutoryCbms connection scope.", entry.Id);
        if (conn.FacilityId.HasValue && (!entry.FacilityId.HasValue || conn.FacilityId.Value != entry.FacilityId.Value))
            return new StatutoryValidationResult(false, "CBMS_SCOPE_MISMATCH", "CBMS queue entry FacilityId does not match target StatutoryCbms connection scope.", entry.Id);

        // Cross-connection duplicate & already-acknowledged guard (F03)
        var dupCheck = await CheckDuplicateStatutorySubmissionAsync($"cbms:{entry.Id:N}:", conn.Environment, currentOutboxEventId, ct);
        if (!dupCheck.IsValid) return dupCheck;

        return new StatutoryValidationResult(true, null, null, entry.Id);
    }

    private async Task<(StatutoryValidationResult Result, string? ConsignorPan, string? VehicleReg, string? DriverLic)> ValidateVctsShipmentCoreAsync(
        IntegrationConnection conn,
        Shipment shipment,
        Guid? currentOutboxEventId,
        CancellationToken ct)
    {
        if (shipment.Status == ShipmentStatus.Cancelled)
        {
            return (new StatutoryValidationResult(false, "VCTS_SHIPMENT_CANCELLED",
                $"Shipment '{shipment.ShipmentNumber}' is Cancelled and cannot be submitted to VCTS.", shipment.Id), null, null, null);
        }

        if (shipment.VctsReadinessStatus != VctsReadinessStatus.ReadyPendingConnector)
        {
            return (new StatutoryValidationResult(false, "VCTS_NOT_READY",
                $"Shipment '{shipment.ShipmentNumber}' must be in VctsReadinessStatus.ReadyPendingConnector (current: '{shipment.VctsReadinessStatus?.ToString() ?? "NotEvaluated"}').", shipment.Id), null, null, null);
        }

        if (string.IsNullOrWhiteSpace(shipment.BillOfLadingNumber) || shipment.TotalWeightKg <= 0)
        {
            return (new StatutoryValidationResult(false, "VCTS_READINESS_INCOMPLETE",
                $"Shipment '{shipment.ShipmentNumber}' lacks mandatory BOL number or positive weight for VCTS submission.", shipment.Id), null, null, null);
        }

        // Verify conditional Nepal VCTS obligation on authoritative origin facility
        var facility = await _db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == shipment.FacilityId && !f.IsDeleted && f.IsActive, ct);
        if (facility == null || !string.Equals(facility.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
        {
            return (new StatutoryValidationResult(false, "VCTS_NOT_APPLICABLE_FOR_FACILITY",
                $"Shipment '{shipment.ShipmentNumber}' does not originate from an active Nepal (NP) facility subject to DRI VCTS.", shipment.Id), null, null, null);
        }

        // Verify authoritative issuing legal entity & Nepal PAN
        if (!shipment.IssuingLegalEntityId.HasValue)
        {
            return (new StatutoryValidationResult(false, "VCTS_LEGAL_ENTITY_MISSING",
                $"Shipment '{shipment.ShipmentNumber}' lacks an authoritative IssuingLegalEntityId required for VCTS.", shipment.Id), null, null, null);
        }

        var legalEntity = await _db.LegalEntities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(le => le.Id == shipment.IssuingLegalEntityId.Value && !le.IsDeleted && le.IsActive, ct);
        if (legalEntity == null ||
            !string.Equals(legalEntity.CountryCode, "NP", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(legalEntity.TaxRegistrationNumber))
        {
            return (new StatutoryValidationResult(false, "VCTS_LEGAL_ENTITY_INVALID",
                $"Shipment '{shipment.ShipmentNumber}' issuing legal entity is inactive, non-Nepal, or missing a registered PAN.", shipment.Id), null, null, null);
        }

        // Verify active VehicleFleet & DriverProfile
        var vehicle = shipment.VehicleFleetId.HasValue
            ? await _db.VehicleFleets.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(v => v.Id == shipment.VehicleFleetId.Value && !v.IsDeleted, ct)
            : null;
        var driver = shipment.DriverProfileId.HasValue
            ? await _db.DriverProfiles.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == shipment.DriverProfileId.Value && !d.IsDeleted, ct)
            : null;

        if (vehicle == null || vehicle.Status != VehicleFleetStatus.Active || string.IsNullOrWhiteSpace(vehicle.RegistrationNumber) ||
            driver == null || driver.Status != DriverProfileStatus.Active || string.IsNullOrWhiteSpace(driver.LicenseNumber))
        {
            return (new StatutoryValidationResult(false, "VCTS_FLEET_DATA_MISSING",
                $"Shipment '{shipment.ShipmentNumber}' lacks an active VehicleFleet registration or active DriverProfile license required for VCTS.", shipment.Id), null, null, null);
        }

        if (conn.ClientId.HasValue && conn.ClientId.Value != shipment.ClientId)
            return (new StatutoryValidationResult(false, "VCTS_SCOPE_MISMATCH", "Shipment ClientId does not match target StatutoryVcts connection scope.", shipment.Id), null, null, null);
        if (conn.FacilityId.HasValue && conn.FacilityId.Value != shipment.FacilityId)
            return (new StatutoryValidationResult(false, "VCTS_SCOPE_MISMATCH", "Shipment FacilityId does not match target StatutoryVcts connection scope.", shipment.Id), null, null, null);

        var dupCheck = await CheckDuplicateStatutorySubmissionAsync($"vcts:{shipment.Id:N}:", conn.Environment, currentOutboxEventId, ct);
        if (!dupCheck.IsValid) return (dupCheck, null, null, null);

        return (new StatutoryValidationResult(true, null, null, shipment.Id),
            legalEntity.TaxRegistrationNumber.Trim(), vehicle.RegistrationNumber.Trim(), driver.LicenseNumber.Trim());
    }

    private async Task<StatutoryValidationResult> CheckDuplicateStatutorySubmissionAsync(
        string obligationPrefix,
        IntegrationEnvironment targetEnv,
        Guid? currentOutboxEventId,
        CancellationToken ct)
    {
        var related = await _db.IntegrationOutboxEvents
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(e => e.IntegrationConnection)
            .Where(e => e.IdempotencyKey.StartsWith(obligationPrefix) &&
                        (!currentOutboxEventId.HasValue || e.Id != currentOutboxEventId.Value))
            .Select(e => new
            {
                e.Id,
                e.Status,
                e.LastErrorCode,
                Env = e.IntegrationConnection.Environment
            })
            .ToListAsync(ct);

        // Any live Production Succeeded submission permanently prevents duplicate statutory transmission across all connections!
        if (related.Any(r => r.Env == IntegrationEnvironment.Production && r.Status == IntegrationOutboxStatus.Succeeded))
        {
            return new StatutoryValidationResult(false, "STATUTORY_ALREADY_ACKNOWLEDGED",
                "This statutory obligation already has a confirmed live Production external acknowledgement and cannot be re-submitted.");
        }

        // Prevent concurrent/duplicate submissions across connections within the same environment
        if (related.Any(r => r.Env == targetEnv &&
                             (r.Status == IntegrationOutboxStatus.Pending ||
                              r.Status == IntegrationOutboxStatus.Processing ||
                              r.Status == IntegrationOutboxStatus.Succeeded)))
        {
            return new StatutoryValidationResult(false, "STATUTORY_DUPLICATE_SUBMISSION_BLOCKED",
                $"An active or completed statutory submission already exists for this obligation in environment '{targetEnv}'.");
        }

        // Prevent cross-connection bypass while an ambiguous submission is awaiting reconciliation
        if (related.Any(r => r.Env == targetEnv &&
                             r.Status == IntegrationOutboxStatus.DeadLettered &&
                             string.Equals(r.LastErrorCode, AmbiguousOutcomeErrorCode, StringComparison.Ordinal)))
        {
            return new StatutoryValidationResult(false, AmbiguousOutcomeErrorCode,
                "A prior statutory submission had an ambiguous transport/timeout outcome and requires explicit operator reconciliation before any new submission.");
        }

        return new StatutoryValidationResult(true, null, null);
    }

    public static string BuildCbmsIdempotencyKey(CbmsStatutoryQueueEntry entry)
        => $"cbms:{entry.Id:N}:{entry.PayloadHashSha256[..Math.Min(16, entry.PayloadHashSha256.Length)]}";

    public static string BuildVctsIdempotencyKey(Shipment shipment)
        => $"vcts:{shipment.Id:N}:{shipment.BillOfLadingNumber!.Trim().ToUpperInvariant()}";

    public static string BuildCbmsAuthoritativePayload(CbmsStatutoryQueueEntry entry, string? correlationId)
        => JsonSerializer.Serialize(new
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
            canonicalPayloadJson = entry.CanonicalPayloadJson,
            correlationId = string.IsNullOrWhiteSpace(correlationId) ? $"cbms-{entry.Id:N}" : correlationId.Trim()
        });

    public static string BuildVctsAuthoritativePayload(
        Shipment shipment,
        string consignorPan,
        string vehicleReg,
        string driverLic,
        string? correlationId)
        => JsonSerializer.Serialize(new
        {
            shipmentId = shipment.Id,
            shipmentNumber = shipment.ShipmentNumber,
            originCountryCode = "NP",
            issuingLegalEntityId = shipment.IssuingLegalEntityId,
            issuingLegalName = shipment.IssuingLegalName,
            consignorPan,
            billOfLadingNumber = shipment.BillOfLadingNumber,
            vehicleRegistration = vehicleReg,
            driverLicense = driverLic,
            totalWeightKg = shipment.TotalWeightKg,
            vctsReferenceCode = shipment.VctsReferenceCode,
            correlationId = string.IsNullOrWhiteSpace(correlationId) ? $"vcts-{shipment.Id:N}" : correlationId.Trim()
        });

    private static void ThrowForFailure(StatutoryValidationResult check)
    {
        if (check.ErrorCode is "CBMS_SCOPE_MISMATCH" or "VCTS_SCOPE_MISMATCH")
            throw new ForbiddenException(check.ErrorMessage ?? "Statutory resource scope mismatch.");
        if (check.ErrorCode is "CBMS_NOT_READY_FOR_DISPATCH" or "VCTS_NOT_READY" or "VCTS_SHIPMENT_CANCELLED")
            throw new InvalidDomainStateException(check.ErrorMessage ?? "Statutory resource is not in an eligible state.");
        throw new DomainException(check.ErrorMessage ?? "Statutory validation failed.", check.ErrorCode ?? "STATUTORY_VALIDATION_FAILED");
    }

    private static bool TryParseJsonObject(string json, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool MatchesString(JsonElement root, string prop, string expected, bool ignoreCase)
        => root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String &&
           string.Equals(el.GetString()?.Trim(), expected.Trim(), ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool MatchesGuid(JsonElement root, string prop, Guid expected)
        => root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String &&
           Guid.TryParse(el.GetString(), out var g) && g == expected;

    private static bool MatchesBool(JsonElement root, string prop, bool expected)
        => root.TryGetProperty(prop, out var el) &&
           ((expected && el.ValueKind == JsonValueKind.True) || (!expected && el.ValueKind == JsonValueKind.False));

    private static bool MatchesDecimal(JsonElement root, string prop, decimal expected)
        => root.TryGetProperty(prop, out var el) && el.TryGetDecimal(out var actual) && actual == expected;
}
