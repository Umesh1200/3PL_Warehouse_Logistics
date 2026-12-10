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
/// MDM-5.2 (F01-R01 + F03-R02 + F05-R01 hardened): Shared authoritative statutory validator invoked at:
/// 1. Connector enqueue (ExternalConnectorService),
/// 2. Generic outbox enqueue &amp; manual replay (IntegrationHubService),
/// 3. Pre-transmission dispatch (ExternalConnectorEventDispatcher — mandatory, fail-closed if absent).
/// Validates exact canonical idempotency keys, complete authoritative business payloads (rejecting
/// duplicate JSON keys, malformed field types, and unauthorized properties), fail-closed active
/// Nepal LegalEntity + Facility compatibility, and immutable cross-connection reservation/acknowledgement evidence.
/// </summary>
public sealed class StatutoryDispatchValidator
{
    public const string CbmsEventType = "CbmsStatutorySubmission";
    public const string VctsEventType = "VctsConsignmentSubmission";
    public const string AmbiguousOutcomeErrorCode = "STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED";

    private static readonly HashSet<string> AllowedCbmsPayloadProps = new(StringComparer.Ordinal)
    {
        "queueEntryId", "documentType", "documentId", "documentNumber", "fiscalYearLabel",
        "sellerPan", "iroSoftwarePermitRef", "buyerName", "buyerTaxNumber", "currency",
        "subtotalAmount", "taxAmount", "totalAmount", "isTaxBreakdownResolved",
        "taxBreakdownStatus", "payloadHashSha256", "canonicalPayloadJson", "correlationId"
    };

    private static readonly HashSet<string> AllowedVctsPayloadProps = new(StringComparer.Ordinal)
    {
        "shipmentId", "shipmentNumber", "originCountryCode", "issuingLegalEntityId",
        "issuingLegalName", "consignorPan", "billOfLadingNumber", "vehicleRegistration",
        "driverLicense", "totalWeightKg", "vctsReferenceCode", "correlationId"
    };

    private readonly IApplicationDbContext _db;

    public StatutoryDispatchValidator(IApplicationDbContext db)
    {
        _db = db;
    }

    public sealed record StatutoryValidationResult(
        bool IsValid,
        string? ErrorCode,
        string? ErrorMessage,
        Guid? SourceObligationId = null,
        string? ObligationReservationKey = null,
        string? AuthoritativePayloadJson = null);

    public sealed record ValidatedCbmsContext(
        CbmsStatutoryQueueEntry Entry,
        string ObligationReservationKey,
        string IdempotencyKey,
        string AuthoritativePayloadJson);

    public sealed record ValidatedVctsContext(
        Shipment Shipment,
        string ConsignorPan,
        string VehicleRegistration,
        string DriverLicense,
        string ObligationReservationKey,
        string IdempotencyKey,
        string AuthoritativePayloadJson);

    public static bool IsStatutoryOutboundCategory(IntegrationCategory category)
        => category is IntegrationCategory.StatutoryCbms or IntegrationCategory.StatutoryVcts;

    public static bool IsStatutoryEventType(string? eventType)
        => string.Equals(eventType, CbmsEventType, StringComparison.Ordinal) ||
           string.Equals(eventType, VctsEventType, StringComparison.Ordinal);

    public static string BuildCbmsReservationKey(Guid queueEntryId) => $"STATUTORY_OBLIGATION:cbms:{queueEntryId:N}";
    public static string BuildVctsReservationKey(Guid shipmentId) => $"STATUTORY_OBLIGATION:vcts:{shipmentId:N}";

    public static bool TryExtractObligationReservationKey(IntegrationCategory category, string payloadJson, out string reservationKey)
    {
        reservationKey = string.Empty;
        if (!IsStatutoryOutboundCategory(category) || string.IsNullOrWhiteSpace(payloadJson))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (category == IntegrationCategory.StatutoryCbms &&
                doc.RootElement.TryGetProperty("queueEntryId", out var qEl) &&
                Guid.TryParse(qEl.GetString(), out var qId) && qId != Guid.Empty)
            {
                reservationKey = BuildCbmsReservationKey(qId);
                return true;
            }
            if (category == IntegrationCategory.StatutoryVcts &&
                doc.RootElement.TryGetProperty("shipmentId", out var sEl) &&
                Guid.TryParse(sEl.GetString(), out var sId) && sId != Guid.Empty)
            {
                reservationKey = BuildVctsReservationKey(sId);
                return true;
            }
        }
        catch (JsonException) { }

        return false;
    }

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
        return new ValidatedCbmsContext(entry, BuildCbmsReservationKey(entry.Id), idempotencyKey, payloadJson);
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
        return new ValidatedVctsContext(shipment, consignorPan!, vehicleReg!, driverLic!, BuildVctsReservationKey(shipment.Id), idempotencyKey, payloadJson);
    }

    /// <summary>
    /// Validates a statutory outbox event payload completely against authoritative database state,
    /// requiring exact canonical idempotency key, zero duplicate/unknown JSON properties,
    /// complete business-field equality, and fail-closed legal entity + cross-connection checks.
    /// Returns freshly reconstructed AuthoritativePayloadJson for transmission.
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

            var strict = ParseStrictJsonObject(payloadJson, AllowedCbmsPayloadProps);
            if (!strict.IsValid)
                return new StatutoryValidationResult(false, strict.ErrorCode, strict.ErrorMessage);
            var root = strict.Root;

            if (!root.TryGetProperty("queueEntryId", out var qIdEl) || qIdEl.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(qIdEl.GetString(), out var queueEntryId))
                return new StatutoryValidationResult(false, "CBMS_PAYLOAD_CONTRACT_INVALID", "CBMS payload missing valid queueEntryId.");

            var entry = await _db.CbmsStatutoryQueueEntries
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == queueEntryId, ct);
            if (entry == null)
                return new StatutoryValidationResult(false, "CBMS_QUEUE_ENTRY_NOT_FOUND", $"Authoritative CBMS queue entry '{queueEntryId}' does not exist.");

            var core = await ValidateCbmsEntryCoreAsync(conn, entry, currentOutboxEventId, ct);
            if (!core.IsValid) return core;

            // F01-R01: Require EXACT canonical idempotency key (never merely prefix)
            var expectedIdempotencyKey = BuildCbmsIdempotencyKey(entry);
            if (!string.Equals(idempotencyKey?.Trim(), expectedIdempotencyKey, StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "CBMS_IDEMPOTENCY_KEY_MISMATCH",
                    $"CBMS idempotency key must exactly match canonical key '{expectedIdempotencyKey}'.", entry.Id);
            }

            // F01-R01: Validate EVERY authoritative CBMS business field
            if (!MatchesString(root, "documentType", entry.DocumentType.ToString(), ignoreCase: false) ||
                !MatchesGuid(root, "documentId", entry.DocumentId) ||
                !MatchesString(root, "documentNumber", entry.DocumentNumber, ignoreCase: true) ||
                !MatchesString(root, "fiscalYearLabel", entry.FiscalYearLabel, ignoreCase: false) ||
                !MatchesString(root, "sellerPan", entry.SellerPanSnapshot, ignoreCase: false) ||
                !MatchesString(root, "iroSoftwarePermitRef", entry.IroSoftwarePermitRefSnapshot, ignoreCase: false) ||
                !MatchesString(root, "buyerName", entry.BuyerNameSnapshot, ignoreCase: false) ||
                !MatchesNullableString(root, "buyerTaxNumber", entry.BuyerTaxNumberSnapshot, ignoreCase: false) ||
                !MatchesString(root, "currency", entry.Currency, ignoreCase: true) ||
                !MatchesNullableDecimal(root, "subtotalAmount", entry.SubtotalAmount) ||
                !MatchesNullableDecimal(root, "taxAmount", entry.TaxAmount) ||
                !MatchesDecimal(root, "totalAmount", entry.TotalAmount) ||
                !MatchesBool(root, "isTaxBreakdownResolved", true) ||
                !MatchesString(root, "taxBreakdownStatus", entry.TaxBreakdownStatus, ignoreCase: false) ||
                !MatchesString(root, "payloadHashSha256", entry.PayloadHashSha256, ignoreCase: true) ||
                !MatchesString(root, "canonicalPayloadJson", entry.CanonicalPayloadJson, ignoreCase: false))
            {
                return new StatutoryValidationResult(false, "CBMS_PAYLOAD_SOURCE_MISMATCH",
                    "CBMS outbound payload does not match complete authoritative CbmsStatutoryQueueEntry business fields or canonical JSON.", entry.Id);
            }

            var correlationId = root.TryGetProperty("correlationId", out var corrEl) && corrEl.ValueKind == JsonValueKind.String
                ? corrEl.GetString()
                : null;
            var authoritativePayload = BuildCbmsAuthoritativePayload(entry, correlationId);
            return new StatutoryValidationResult(true, null, null, entry.Id, BuildCbmsReservationKey(entry.Id), authoritativePayload);
        }

        if (conn.Category == IntegrationCategory.StatutoryVcts)
        {
            if (!string.Equals(eventType, VctsEventType, StringComparison.Ordinal))
            {
                return new StatutoryValidationResult(false, "VCTS_UNSUPPORTED_EVENT_TYPE",
                    $"StatutoryVcts connection accepts only '{VctsEventType}' events (received '{eventType}').");
            }

            var strict = ParseStrictJsonObject(payloadJson, AllowedVctsPayloadProps);
            if (!strict.IsValid)
                return new StatutoryValidationResult(false, strict.ErrorCode, strict.ErrorMessage);
            var root = strict.Root;

            if (!root.TryGetProperty("shipmentId", out var sIdEl) || sIdEl.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(sIdEl.GetString(), out var shipmentId))
                return new StatutoryValidationResult(false, "VCTS_PAYLOAD_CONTRACT_INVALID", "VCTS payload missing valid shipmentId.");

            var shipment = await _db.Shipments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, ct);
            if (shipment == null)
                return new StatutoryValidationResult(false, "VCTS_SHIPMENT_NOT_FOUND", $"Authoritative shipment '{shipmentId}' does not exist or is deleted.");

            var (core, consignorPan, vehicleReg, driverLic) = await ValidateVctsShipmentCoreAsync(conn, shipment, currentOutboxEventId, ct);
            if (!core.IsValid) return core;

            // F01-R01: Require EXACT canonical VCTS idempotency key
            var expectedIdempotencyKey = BuildVctsIdempotencyKey(shipment);
            if (!string.Equals(idempotencyKey?.Trim(), expectedIdempotencyKey, StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "VCTS_IDEMPOTENCY_KEY_MISMATCH",
                    $"VCTS idempotency key must exactly match canonical key '{expectedIdempotencyKey}'.", shipment.Id);
            }

            // F01-R01: Validate EVERY authoritative VCTS business field
            if (!MatchesString(root, "shipmentNumber", shipment.ShipmentNumber, ignoreCase: true) ||
                !MatchesString(root, "originCountryCode", "NP", ignoreCase: true) ||
                !MatchesGuid(root, "issuingLegalEntityId", shipment.IssuingLegalEntityId!.Value) ||
                !MatchesNullableString(root, "issuingLegalName", shipment.IssuingLegalName, ignoreCase: false) ||
                !MatchesString(root, "consignorPan", consignorPan!, ignoreCase: false) ||
                !MatchesString(root, "billOfLadingNumber", shipment.BillOfLadingNumber!, ignoreCase: true) ||
                !MatchesString(root, "vehicleRegistration", vehicleReg!, ignoreCase: true) ||
                !MatchesString(root, "driverLicense", driverLic!, ignoreCase: true) ||
                !MatchesDecimal(root, "totalWeightKg", shipment.TotalWeightKg) ||
                !MatchesNullableString(root, "vctsReferenceCode", shipment.VctsReferenceCode, ignoreCase: false))
            {
                return new StatutoryValidationResult(false, "VCTS_PAYLOAD_SOURCE_MISMATCH",
                    "VCTS outbound payload is stale or mismatched against complete authoritative shipment, legal entity, vehicle, or driver state.", shipment.Id);
            }

            var correlationId = root.TryGetProperty("correlationId", out var corrEl) && corrEl.ValueKind == JsonValueKind.String
                ? corrEl.GetString()
                : null;
            var authoritativePayload = BuildVctsAuthoritativePayload(shipment, consignorPan!, vehicleReg!, driverLic!, correlationId);
            return new StatutoryValidationResult(true, null, null, shipment.Id, BuildVctsReservationKey(shipment.Id), authoritativePayload);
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

        // F05-R01: Fail-closed mandatory active Nepal LegalEntity & Facility-to-LegalEntity compatibility check
        var legalEntity = await _db.LegalEntities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(le => le.Id == entry.LegalEntityId && !le.IsDeleted && le.IsActive, ct);
        if (legalEntity == null ||
            !string.Equals(legalEntity.CountryCode, "NP", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(legalEntity.TaxRegistrationNumber, entry.SellerPanSnapshot, StringComparison.Ordinal))
        {
            return new StatutoryValidationResult(false, "CBMS_LEGAL_ENTITY_INELIGIBLE",
                $"Issuing legal entity '{entry.LegalEntityId}' is missing, deleted, inactive, non-Nepal, or inconsistent with CBMS Seller PAN snapshot.", entry.Id);
        }

        if (entry.FacilityId.HasValue)
        {
            var facility = await _db.Facilities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == entry.FacilityId.Value && !f.IsDeleted && f.IsActive, ct);
            if (facility == null || !string.Equals(facility.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
            {
                return new StatutoryValidationResult(false, "CBMS_FACILITY_INELIGIBLE",
                    $"Facility '{entry.FacilityId.Value}' is missing, inactive, or not a Nepal (NP) facility.", entry.Id);
            }
            if (facility.DefaultLegalEntityId.HasValue && facility.DefaultLegalEntityId.Value != entry.LegalEntityId)
            {
                return new StatutoryValidationResult(false, "CBMS_FACILITY_LEGAL_ENTITY_MISMATCH",
                    $"Facility '{facility.FacilityCode}' default legal entity does not match CBMS entry issuing legal entity.", entry.Id);
            }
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

        if (conn.ClientId.HasValue && conn.ClientId.Value != entry.ClientId)
            return new StatutoryValidationResult(false, "CBMS_SCOPE_MISMATCH", "CBMS queue entry ClientId does not match target StatutoryCbms connection scope.", entry.Id);
        if (conn.FacilityId.HasValue && (!entry.FacilityId.HasValue || conn.FacilityId.Value != entry.FacilityId.Value))
            return new StatutoryValidationResult(false, "CBMS_SCOPE_MISMATCH", "CBMS queue entry FacilityId does not match target StatutoryCbms connection scope.", entry.Id);

        var dupCheck = await CheckDuplicateStatutorySubmissionAsync($"cbms:{entry.Id:N}:", conn.Environment, currentOutboxEventId, ct);
        if (!dupCheck.IsValid) return dupCheck;

        return new StatutoryValidationResult(true, null, null, entry.Id, BuildCbmsReservationKey(entry.Id));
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

        var facility = await _db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == shipment.FacilityId && !f.IsDeleted && f.IsActive, ct);
        if (facility == null || !string.Equals(facility.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
        {
            return (new StatutoryValidationResult(false, "VCTS_NOT_APPLICABLE_FOR_FACILITY",
                $"Shipment '{shipment.ShipmentNumber}' does not originate from an active Nepal (NP) facility subject to DRI VCTS.", shipment.Id), null, null, null);
        }

        if (!shipment.IssuingLegalEntityId.HasValue)
        {
            return (new StatutoryValidationResult(false, "VCTS_LEGAL_ENTITY_MISSING",
                $"Shipment '{shipment.ShipmentNumber}' lacks an authoritative IssuingLegalEntityId required for VCTS.", shipment.Id), null, null, null);
        }

        // F05-R01: Fail-closed active Nepal LegalEntity + Facility compatibility
        var legalEntity = await _db.LegalEntities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(le => le.Id == shipment.IssuingLegalEntityId.Value && !le.IsDeleted && le.IsActive, ct);
        if (legalEntity == null ||
            !string.Equals(legalEntity.CountryCode, "NP", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(legalEntity.TaxRegistrationNumber))
        {
            return (new StatutoryValidationResult(false, "VCTS_LEGAL_ENTITY_INVALID",
                $"Shipment '{shipment.ShipmentNumber}' issuing legal entity is missing, deleted, inactive, non-Nepal, or missing a registered PAN.", shipment.Id), null, null, null);
        }

        if (facility.DefaultLegalEntityId.HasValue && facility.DefaultLegalEntityId.Value != shipment.IssuingLegalEntityId.Value)
        {
            return (new StatutoryValidationResult(false, "VCTS_FACILITY_LEGAL_ENTITY_MISMATCH",
                $"Facility '{facility.FacilityCode}' default legal entity does not match shipment issuing legal entity.", shipment.Id), null, null, null);
        }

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

        return (new StatutoryValidationResult(true, null, null, shipment.Id, BuildVctsReservationKey(shipment.Id)),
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
                CurrentConnEnv = e.IntegrationConnection.Environment
            })
            .ToListAsync(ct);

        if (related.Count == 0)
            return new StatutoryValidationResult(true, null, null);

        // F03-R02: Check IMMUTABLE append-only Succeeded audit logs for live Production acknowledgement evidence
        // (never rely solely on the connection's mutable current Environment column!)
        var succeededIds = related.Where(r => r.Status == IntegrationOutboxStatus.Succeeded).Select(r => r.Id).ToList();
        if (succeededIds.Count > 0)
        {
            var succeededAudits = await _db.IntegrationOutboxAuditLogs
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(a => succeededIds.Contains(a.OutboxEventId) && a.Action == IntegrationOutboxAuditAction.Succeeded)
                .Select(a => a.Details)
                .ToListAsync(ct);

            if (succeededAudits.Any(IsImmutableLiveProductionAcknowledgement))
            {
                return new StatutoryValidationResult(false, "STATUTORY_ALREADY_ACKNOWLEDGED",
                    "This statutory obligation already has an immutable live Production external acknowledgement and cannot be re-submitted.");
            }
        }

        // Fallback guard if a Production succeeded event exists
        if (related.Any(r => r.CurrentConnEnv == IntegrationEnvironment.Production && r.Status == IntegrationOutboxStatus.Succeeded))
        {
            return new StatutoryValidationResult(false, "STATUTORY_ALREADY_ACKNOWLEDGED",
                "This statutory obligation already has a confirmed live Production external acknowledgement and cannot be re-submitted.");
        }

        // T01 + F03-R02: Prevent concurrent/duplicate reservations across connections within the same environment,
        // including Pending, Processing, FailedRetryable, and Succeeded states!
        if (related.Any(r => r.CurrentConnEnv == targetEnv &&
                             (r.Status == IntegrationOutboxStatus.Pending ||
                              r.Status == IntegrationOutboxStatus.Processing ||
                              r.Status == IntegrationOutboxStatus.FailedRetryable ||
                              r.Status == IntegrationOutboxStatus.Succeeded)))
        {
            return new StatutoryValidationResult(false, "STATUTORY_DUPLICATE_SUBMISSION_BLOCKED",
                $"An active, retryable, or completed statutory submission reservation already exists for this obligation in environment '{targetEnv}'.");
        }

        // Prevent cross-connection bypass while an ambiguous submission is awaiting structured reconciliation
        if (related.Any(r => r.CurrentConnEnv == targetEnv &&
                             r.Status == IntegrationOutboxStatus.DeadLettered &&
                             string.Equals(r.LastErrorCode, AmbiguousOutcomeErrorCode, StringComparison.Ordinal)))
        {
            return new StatutoryValidationResult(false, AmbiguousOutcomeErrorCode,
                "A prior statutory submission had an ambiguous transport/timeout/lease outcome and requires structured operator reconciliation before any new submission.");
        }

        // T01-R01 defense-in-depth: A Cancelled statutory event that was NOT reconciled as ConfirmedNotAccepted
        // must still block cross-connection submission if a durable TransmissionAttemptStarted audit exists!
        var unreconciledCancelledIds = related
            .Where(r => r.CurrentConnEnv == targetEnv &&
                        r.Status == IntegrationOutboxStatus.Cancelled &&
                        !string.Equals(r.LastErrorCode, "STATUTORY_RECONCILED_NOT_ACCEPTED", StringComparison.Ordinal))
            .Select(r => r.Id)
            .ToList();
        if (unreconciledCancelledIds.Count > 0)
        {
            var attemptedCancelled = await _db.IntegrationOutboxAuditLogs
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(a => unreconciledCancelledIds.Contains(a.OutboxEventId) &&
                               a.Details != null &&
                               a.Details.Contains("TransmissionAttemptStarted"), ct);
            if (attemptedCancelled)
            {
                return new StatutoryValidationResult(false, AmbiguousOutcomeErrorCode,
                    "A prior cancelled statutory event has an unresolved TransmissionAttemptStarted audit and requires structured reconciliation.");
            }
        }

        return new StatutoryValidationResult(true, null, null);
    }

    public static bool IsImmutableLiveProductionAcknowledgement(string? auditDetails)
    {
        if (string.IsNullOrWhiteSpace(auditDetails) || !auditDetails.TrimStart().StartsWith('{'))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(auditDetails);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var isNotSimulated = root.TryGetProperty("isSimulated", out var simEl) && simEl.ValueKind == JsonValueKind.False;
            var isProdEnv = root.TryGetProperty("environment", out var envEl) &&
                            string.Equals(envEl.GetString(), nameof(IntegrationEnvironment.Production), StringComparison.OrdinalIgnoreCase);
            var hasAck = root.TryGetProperty("providerAckId", out var ackEl) &&
                         ackEl.ValueKind == JsonValueKind.String &&
                         !string.IsNullOrWhiteSpace(ackEl.GetString());
            return isNotSimulated && isProdEnv && hasAck;
        }
        catch (JsonException)
        {
            return false;
        }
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

    private sealed record StrictJsonParseResult(bool IsValid, JsonElement Root, string? ErrorCode, string? ErrorMessage);

    private static StrictJsonParseResult ParseStrictJsonObject(string json, HashSet<string> allowedProperties)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new StrictJsonParseResult(false, default, "INVALID_PAYLOAD_JSON", "Statutory payload is empty.");

        try
        {
            // Strict single-pass token validation: reject duplicate top-level property names and unauthorized fields!
            var bytes = Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return new StrictJsonParseResult(false, default, "INVALID_PAYLOAD_JSON", "Statutory payload must be a JSON object.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) break;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    return new StrictJsonParseResult(false, default, "INVALID_PAYLOAD_JSON", "Malformed JSON object structure.");

                var propName = reader.GetString() ?? string.Empty;
                if (!seen.Add(propName))
                    return new StrictJsonParseResult(false, default, "STATUTORY_PAYLOAD_DUPLICATE_PROPERTY", $"Duplicate JSON property '{propName}' is prohibited in statutory payloads.");

                if (!allowedProperties.Contains(propName))
                    return new StrictJsonParseResult(false, default, "STATUTORY_PAYLOAD_UNAUTHORIZED_PROPERTY", $"Unauthorized property '{propName}' is prohibited in statutory payloads.");

                if (!reader.Read())
                    return new StrictJsonParseResult(false, default, "INVALID_PAYLOAD_JSON", "Unexpected end of JSON payload.");

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }

            using var doc = JsonDocument.Parse(json);
            return new StrictJsonParseResult(true, doc.RootElement.Clone(), null, null);
        }
        catch (JsonException)
        {
            return new StrictJsonParseResult(false, default, "INVALID_PAYLOAD_JSON", "Statutory payload is not valid JSON.");
        }
    }

    private static bool MatchesString(JsonElement root, string prop, string expected, bool ignoreCase)
        => root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String &&
           string.Equals(el.GetString()?.Trim(), expected.Trim(), ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool MatchesNullableString(JsonElement root, string prop, string? expected, bool ignoreCase)
    {
        if (!root.TryGetProperty(prop, out var el))
            return string.IsNullOrWhiteSpace(expected);
        if (el.ValueKind == JsonValueKind.Null)
            return string.IsNullOrWhiteSpace(expected);
        if (el.ValueKind != JsonValueKind.String)
            return false;
        return string.Equals(el.GetString()?.Trim(), (expected ?? string.Empty).Trim(), ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool MatchesGuid(JsonElement root, string prop, Guid expected)
        => root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String &&
           Guid.TryParse(el.GetString(), out var g) && g == expected;

    private static bool MatchesBool(JsonElement root, string prop, bool expected)
        => root.TryGetProperty(prop, out var el) &&
           ((expected && el.ValueKind == JsonValueKind.True) || (!expected && el.ValueKind == JsonValueKind.False));

    private static bool MatchesDecimal(JsonElement root, string prop, decimal expected)
        => root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number &&
           el.TryGetDecimal(out var actual) && actual == expected;

    private static bool MatchesNullableDecimal(JsonElement root, string prop, decimal? expected)
    {
        if (!root.TryGetProperty(prop, out var el))
            return !expected.HasValue;
        if (el.ValueKind == JsonValueKind.Null)
            return !expected.HasValue;
        return expected.HasValue && el.ValueKind == JsonValueKind.Number &&
               el.TryGetDecimal(out var actual) && actual == expected.Value;
    }
}
