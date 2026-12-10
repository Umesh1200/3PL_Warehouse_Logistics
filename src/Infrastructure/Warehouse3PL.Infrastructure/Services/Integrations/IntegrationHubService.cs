using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

public sealed class IntegrationHubService : IIntegrationHubService
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly IIntegrationEventDispatcher _dispatcher;
    private readonly IntegrationHubAuthorization? _auth;
    private readonly StatutoryDispatchValidator? _statutoryValidator;

    private static readonly string[] ManagePerms = [Permissions.Integrations.Manage];
    private static readonly string[] OutboxReplayPerms = [Permissions.Integrations.OutboxReplay, Permissions.Integrations.Manage];

    public IntegrationHubService(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        IIntegrationEventDispatcher dispatcher,
        IntegrationHubAuthorization? auth = null,
        StatutoryDispatchValidator? statutoryValidator = null)
    {
        _db = db;
        _currentUser = currentUser;
        _dispatcher = dispatcher;
        _auth = auth;
        _statutoryValidator = statutoryValidator;
    }

    // =========================================================================
    // 1. Integration Connections (MDM-5.1A)
    // =========================================================================

    public async Task<IReadOnlyList<IntegrationConnectionDto>> GetConnectionsAsync(
        IntegrationCategory? category = null,
        IntegrationEnvironment? environment = null,
        IntegrationConnectionStatus? status = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.IntegrationConnections.AsNoTracking().Where(c => !c.IsDeleted);
        if (category.HasValue) query = query.Where(c => c.Category == category.Value);
        if (environment.HasValue) query = query.Where(c => c.Environment == environment.Value);
        if (status.HasValue) query = query.Where(c => c.Status == status.Value);
        if (facilityId.HasValue) query = query.Where(c => c.FacilityId == null || c.FacilityId == facilityId.Value);
        if (clientId.HasValue) query = query.Where(c => c.ClientId == null || c.ClientId == clientId.Value);

        var items = await query
            .OrderBy(c => c.ConnectionCode)
            .ThenBy(c => c.Environment)
            .ToListAsync(cancellationToken);

        return items.Select(ToDto).ToList();
    }

    public async Task<IntegrationConnectionDto?> GetConnectionByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await _db.IntegrationConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken);
        return entity == null ? null : ToDto(entity);
    }

    public async Task<IntegrationConnectionDto> CreateConnectionAsync(
        CreateIntegrationConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        IntegrationSecretRedactor.ValidateSafeEndpointUrl(request.BaseEndpointUrl, request.Environment);
        IntegrationSecretRedactor.ValidateNonSecretJsonDocument(request.CapabilitiesJson, nameof(request.CapabilitiesJson));
        IntegrationSecretRedactor.ValidateNonSecretJsonDocument(request.ConfigurationJson, nameof(request.ConfigurationJson));
        await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, cancellationToken);

        var normCode = request.ConnectionCode.Trim().ToUpperInvariant();
        var normCountry = string.IsNullOrWhiteSpace(request.CountryCode) ? null : request.CountryCode.Trim().ToUpperInvariant();
        var duplicate = await _db.IntegrationConnections.AsNoTracking()
            .AnyAsync(c => !c.IsDeleted &&
                           c.ConnectionCode == normCode &&
                           c.Environment == request.Environment &&
                           c.CountryCode == normCountry &&
                           c.FacilityId == request.FacilityId &&
                           c.ClientId == request.ClientId, cancellationToken);
        if (duplicate)
            throw new ConcurrencyException($"IntegrationConnection '{normCode}' already exists in environment '{request.Environment}' for the specified scope.");

        var entity = IntegrationConnection.Create(
            request.ConnectionCode,
            request.Name,
            request.Category,
            request.ProviderCode,
            request.Environment,
            request.AuthType,
            normCountry,
            request.FacilityId,
            request.ClientId,
            request.BaseEndpointUrl,
            request.CapabilitiesJson,
            request.ConfigurationJson,
            request.TimeoutSeconds,
            request.MaxRetryAttempts,
            request.BaseBackoffSeconds,
            IntegrationSecretRedactor.Redact(request.Notes, maxLength: 1000));

        _db.IntegrationConnections.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public Task<IntegrationConnectionDto> UpdateConnectionAsync(
        Guid id,
        UpdateIntegrationConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(id, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(id, ManagePerms, isWrite: true, "integration connection", cancellationToken);

            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != entity.ConfigRevision)
                throw new ConcurrencyException($"IntegrationConnection '{entity.ConnectionCode}' was modified concurrently (expected rev {request.ExpectedConfigRevision.Value}, current {entity.ConfigRevision}).");

            IntegrationSecretRedactor.ValidateSafeEndpointUrl(request.BaseEndpointUrl, entity.Environment);
            IntegrationSecretRedactor.ValidateNonSecretJsonDocument(request.CapabilitiesJson, nameof(request.CapabilitiesJson));
            IntegrationSecretRedactor.ValidateNonSecretJsonDocument(request.ConfigurationJson, nameof(request.ConfigurationJson));
            await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, cancellationToken);

            var normCountry = string.IsNullOrWhiteSpace(request.CountryCode) ? null : request.CountryCode.Trim().ToUpperInvariant();
            var normProvider = request.ProviderCode.Trim().ToUpperInvariant();

            // R02 & R05: Prevent tenant/scope/provider reassignment when dependent credentials, mappings, audit history, or outbox events exist
            var scopeOrProviderChanged =
                entity.ClientId != request.ClientId ||
                entity.FacilityId != request.FacilityId ||
                !string.Equals(entity.CountryCode, normCountry, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entity.ProviderCode, normProvider, StringComparison.OrdinalIgnoreCase);

            if (scopeOrProviderChanged)
            {
                var hasDependents =
                    await _db.VaultedCredentials.IgnoreQueryFilters().AsNoTracking().AnyAsync(v => v.IntegrationConnectionId == id, cancellationToken) ||
                    await _db.ExternalCodeMappings.IgnoreQueryFilters().AsNoTracking().AnyAsync(m => m.IntegrationConnectionId == id, cancellationToken) ||
                    await _db.SecretAccessAuditLogs.AsNoTracking().AnyAsync(a => a.IntegrationConnectionId == id, cancellationToken) ||
                    await _db.IntegrationOutboxEvents.AsNoTracking().AnyAsync(e => e.IntegrationConnectionId == id, cancellationToken);

                if (hasDependents)
                {
                    throw new DomainException(
                        $"Cannot change tenant/facility/country scope or provider on connection '{entity.ConnectionCode}' because dependent credentials, mappings, audit logs, or outbox events already exist.",
                        "CONNECTION_SCOPE_LOCKED_BY_HISTORY");
                }
            }

            var duplicate = await _db.IntegrationConnections.AsNoTracking()
                .AnyAsync(c => c.Id != id &&
                               !c.IsDeleted &&
                               c.ConnectionCode == entity.ConnectionCode &&
                               c.Environment == entity.Environment &&
                               c.CountryCode == normCountry &&
                               c.FacilityId == request.FacilityId &&
                               c.ClientId == request.ClientId, cancellationToken);
            if (duplicate)
                throw new ConcurrencyException($"Another active IntegrationConnection '{entity.ConnectionCode}' already exists for the target scope.");

            entity.Update(
                request.Name,
                request.ProviderCode,
                request.AuthType,
                normCountry,
                request.FacilityId,
                request.ClientId,
                request.BaseEndpointUrl,
                request.CapabilitiesJson,
                request.ConfigurationJson,
                request.TimeoutSeconds,
                request.MaxRetryAttempts,
                request.BaseBackoffSeconds,
                IntegrationSecretRedactor.Redact(request.Notes, maxLength: 1000));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<IntegrationConnectionDto> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(id, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(id, ManagePerms, isWrite: true, "integration connection", cancellationToken);

            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);
            entity.Activate();
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<IntegrationConnectionDto> SuspendConnectionAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(id, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(id, ManagePerms, isWrite: true, "integration connection", cancellationToken);

            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);
            entity.Suspend(IntegrationSecretRedactor.Redact(reason, maxLength: 500));
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<IntegrationConnectionDto> RetireConnectionAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(id, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(id, ManagePerms, isWrite: true, "integration connection", cancellationToken);

            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);
            entity.Retire(IntegrationSecretRedactor.Redact(reason, maxLength: 500));
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public async Task<IntegrationConnectionDto?> ResolveEffectiveConnectionAsync(
        IntegrationCategory category,
        IntegrationEnvironment environment,
        string? providerCode = null,
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var normProvider = string.IsNullOrWhiteSpace(providerCode) ? null : providerCode.Trim().ToUpperInvariant();
        var normCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();

        if (normCountry == null && facilityId.HasValue)
        {
            normCountry = await _db.Facilities.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.Id == facilityId.Value && !f.IsDeleted)
                .Select(f => f.CountryCode)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var query = _db.IntegrationConnections.AsNoTracking()
            .Where(c => !c.IsDeleted &&
                        c.IsActive &&
                        c.Status == IntegrationConnectionStatus.Active &&
                        c.Category == category &&
                        c.Environment == environment &&
                        (c.FacilityId == null || (facilityId.HasValue && c.FacilityId == facilityId.Value)) &&
                        (c.ClientId == null || (clientId.HasValue && c.ClientId == clientId.Value)) &&
                        (c.CountryCode == null || (normCountry != null && c.CountryCode == normCountry)));

        if (normProvider != null)
            query = query.Where(c => c.ProviderCode == normProvider);

        var candidates = await query.ToListAsync(cancellationToken);
        if (candidates.Count == 0) return null;

        int Score(IntegrationConnection c) =>
            (clientId.HasValue && c.ClientId == clientId.Value ? 8 : 0) +
            (facilityId.HasValue && c.FacilityId == facilityId.Value ? 4 : 0) +
            (normCountry != null && string.Equals(c.CountryCode, normCountry, StringComparison.OrdinalIgnoreCase) ? 2 : 0);

        var scored = candidates
            .Select(c => new { Connection = c, Score = Score(c) })
            .OrderByDescending(x => x.Score)
            .ToList();

        var topScore = scored[0].Score;
        var topTies = scored.Where(x => x.Score == topScore).ToList();
        if (topTies.Count > 1)
        {
            var codes = string.Join(", ", topTies.Select(x => x.Connection.ConnectionCode));
            throw new DomainException(
                $"Ambiguous active integration connections matched for category '{category}' ({environment}) at specificity score {topScore}: {codes}.",
                "INTEGRATION_CONNECTION_AMBIGUOUS");
        }

        return ToDto(topTies[0].Connection);
    }

    // =========================================================================
    // 2. External Code Mappings (MDM-5.1C)
    // =========================================================================

    public async Task<IReadOnlyList<ExternalCodeMappingDto>> GetCodeMappingsAsync(
        Guid connectionId,
        ExternalMappingNamespace? @namespace = null,
        ExternalMappingStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.ExternalCodeMappings.AsNoTracking()
            .Where(m => m.IntegrationConnectionId == connectionId && !m.IsDeleted);
        if (@namespace.HasValue) query = query.Where(m => m.Namespace == @namespace.Value);
        if (status.HasValue) query = query.Where(m => m.Status == status.Value);

        var list = await query
            .OrderBy(m => m.Namespace)
            .ThenBy(m => m.InternalCode)
            .ToListAsync(cancellationToken);

        return list.Select(ToDto).ToList();
    }

    public Task<ExternalCodeMappingDto> CreateCodeMappingAsync(
        Guid connectionId,
        CreateExternalCodeMappingRequest request,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(connectionId, ManagePerms, isWrite: true, "external code mapping", cancellationToken);

            var conn = await _db.IntegrationConnections.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            if (conn.Status == IntegrationConnectionStatus.Retired)
                throw new InvalidDomainStateException($"Cannot add mappings to retired connection '{conn.ConnectionCode}'.");

            var entity = ExternalCodeMapping.Create(
                connectionId,
                request.Namespace,
                request.InternalEntityType,
                request.InternalCode,
                request.ExternalCode,
                request.Direction,
                request.EffectiveFromUtc,
                request.EffectiveToUtc,
                IntegrationSecretRedactor.Redact(request.Notes, maxLength: 500));

            await EnsureNoAmbiguousActiveMappingAsync(
                connectionId, entity.Namespace, entity.InternalCode, entity.ExternalCode,
                entity.Direction, entity.EffectiveFromUtc, entity.EffectiveToUtc, excludeMappingId: null, cancellationToken);

            _db.ExternalCodeMappings.Add(entity);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<ExternalCodeMappingDto> UpdateCodeMappingAsync(
        Guid connectionId,
        Guid mappingId,
        UpdateExternalCodeMappingRequest request,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(connectionId, ManagePerms, isWrite: true, "external code mapping", cancellationToken);

            var entity = await _db.ExternalCodeMappings
                .FirstOrDefaultAsync(m => m.Id == mappingId && m.IntegrationConnectionId == connectionId && !m.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ExternalCodeMapping), mappingId);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != entity.ConfigRevision)
                throw new ConcurrencyException($"ExternalCodeMapping '{mappingId}' was modified concurrently.");

            entity.Update(
                request.InternalCode,
                request.ExternalCode,
                request.Direction,
                request.EffectiveFromUtc,
                request.EffectiveToUtc,
                IntegrationSecretRedactor.Redact(request.Notes, maxLength: 500));

            if (entity.IsActive && entity.Status == ExternalMappingStatus.Active)
            {
                await EnsureNoAmbiguousActiveMappingAsync(
                    connectionId, entity.Namespace, entity.InternalCode, entity.ExternalCode,
                    entity.Direction, entity.EffectiveFromUtc, entity.EffectiveToUtc, excludeMappingId: entity.Id, cancellationToken);
            }

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<ExternalCodeMappingDto> SetCodeMappingStatusAsync(
        Guid connectionId,
        Guid mappingId,
        ExternalMappingStatus status,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(connectionId, ManagePerms, isWrite: true, "external code mapping", cancellationToken);

            var entity = await _db.ExternalCodeMappings
                .FirstOrDefaultAsync(m => m.Id == mappingId && m.IntegrationConnectionId == connectionId && !m.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ExternalCodeMapping), mappingId);

            var safeNotes = IntegrationSecretRedactor.Redact(notes, maxLength: 500);
            switch (status)
            {
                case ExternalMappingStatus.Active:
                    await EnsureNoAmbiguousActiveMappingAsync(
                        connectionId, entity.Namespace, entity.InternalCode, entity.ExternalCode,
                        entity.Direction, entity.EffectiveFromUtc, entity.EffectiveToUtc, excludeMappingId: entity.Id, cancellationToken);
                    entity.Activate();
                    break;
                case ExternalMappingStatus.Inactive:
                    entity.Deactivate(safeNotes);
                    break;
                case ExternalMappingStatus.Deprecated:
                    entity.Deprecate(safeNotes);
                    break;
            }

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public async Task<string?> ResolveExternalCodeAsync(
        Guid connectionId,
        ExternalMappingNamespace @namespace,
        string internalCode,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = asOfUtc ?? DateTime.UtcNow;
        var norm = internalCode.Trim();
        var matches = await _db.ExternalCodeMappings.AsNoTracking()
            .Where(m => m.IntegrationConnectionId == connectionId &&
                        m.Namespace == @namespace &&
                        m.InternalCode == norm &&
                        !m.IsDeleted &&
                        m.IsActive &&
                        m.Status == ExternalMappingStatus.Active &&
                        (m.Direction == MappingDirection.Outbound || m.Direction == MappingDirection.Bidirectional) &&
                        m.EffectiveFromUtc <= now &&
                        (!m.EffectiveToUtc.HasValue || m.EffectiveToUtc.Value > now))
            .ToListAsync(cancellationToken);

        if (matches.Count > 1)
            throw new DomainException($"Ambiguous active outbound mappings for '{@namespace}:{norm}'.", "EXTERNAL_MAPPING_AMBIGUOUS");

        return matches.FirstOrDefault()?.ExternalCode;
    }

    public async Task<string?> ResolveInternalCodeAsync(
        Guid connectionId,
        ExternalMappingNamespace @namespace,
        string externalCode,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = asOfUtc ?? DateTime.UtcNow;
        var norm = externalCode.Trim();
        var matches = await _db.ExternalCodeMappings.AsNoTracking()
            .Where(m => m.IntegrationConnectionId == connectionId &&
                        m.Namespace == @namespace &&
                        m.ExternalCode == norm &&
                        !m.IsDeleted &&
                        m.IsActive &&
                        m.Status == ExternalMappingStatus.Active &&
                        (m.Direction == MappingDirection.Inbound || m.Direction == MappingDirection.Bidirectional) &&
                        m.EffectiveFromUtc <= now &&
                        (!m.EffectiveToUtc.HasValue || m.EffectiveToUtc.Value > now))
            .ToListAsync(cancellationToken);

        if (matches.Count > 1)
            throw new DomainException($"Ambiguous active inbound mappings for '{@namespace}:{norm}'.", "EXTERNAL_MAPPING_AMBIGUOUS");

        return matches.FirstOrDefault()?.InternalCode;
    }

    // =========================================================================
    // 3. Integration Outbox, Retry & DLQ (MDM-5.1D / R04 & R05)
    // =========================================================================

    public Task<IntegrationOutboxEventDto> EnqueueOutboxEventAsync(
        EnqueueIntegrationOutboxRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ValidationException(nameof(request.IdempotencyKey), "IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(request.EventType))
            throw new ValidationException(nameof(request.EventType), "EventType is required.");
        if (string.IsNullOrWhiteSpace(request.PayloadJson))
            throw new ValidationException(nameof(request.PayloadJson), "PayloadJson is required.");

        // R05: Validate PayloadJson is syntactically valid JSON at enqueue time
        try
        {
            using var _ = JsonDocument.Parse(request.PayloadJson);
        }
        catch (JsonException)
        {
            throw new ValidationException(nameof(request.PayloadJson), "PayloadJson must be valid JSON.");
        }

        var normIdemp = request.IdempotencyKey.Trim();
        var normEventType = request.EventType.Trim();
        var trimmedPayload = request.PayloadJson.Trim();
        var incomingHash = IntegrationOutboxEvent.ComputePayloadSha256(trimmedPayload);

        // R05 + F03-R02: Serialize concurrent identical enqueue requests under connection lock
        // (for statutory obligations, acquire global STATUTORY_OBLIGATION lock FIRST for canonical cross-connection lock ordering!)
        if (_statutoryValidator != null && StatutoryDispatchValidator.IsStatutoryEventType(normEventType))
        {
            var cat = string.Equals(normEventType, StatutoryDispatchValidator.CbmsEventType, StringComparison.Ordinal)
                ? IntegrationCategory.StatutoryCbms
                : IntegrationCategory.StatutoryVcts;
            if (StatutoryDispatchValidator.TryExtractObligationReservationKey(cat, trimmedPayload, out var obligationKey))
            {
                return _db.ExecuteWithNamedAdvisoryLockAsync(obligationKey, () =>
                    EnqueueOutboxEventCoreAsync(request, normIdemp, normEventType, trimmedPayload, incomingHash, cancellationToken),
                    cancellationToken);
            }
        }

        return EnqueueOutboxEventCoreAsync(request, normIdemp, normEventType, trimmedPayload, incomingHash, cancellationToken);
    }

    private Task<IntegrationOutboxEventDto> EnqueueOutboxEventCoreAsync(
        EnqueueIntegrationOutboxRequest request,
        string normIdemp,
        string normEventType,
        string trimmedPayload,
        string incomingHash,
        CancellationToken cancellationToken)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(request.IntegrationConnectionId, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(
                request.IntegrationConnectionId, ManagePerms, isWrite: true, "integration outbox enqueue", cancellationToken);

            var conn = await _db.IntegrationConnections.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

            // R02/R05: Only Active connections may accept new outbox events
            if (conn.Status != IntegrationConnectionStatus.Active || !conn.IsActive)
                throw new InvalidDomainStateException($"Cannot enqueue outbox events for non-active connection '{conn.ConnectionCode}' (status: '{conn.Status}').");

            var existing = await _db.IntegrationOutboxEvents.AsNoTracking()
                .FirstOrDefaultAsync(e => e.IntegrationConnectionId == conn.Id && e.IdempotencyKey == normIdemp, cancellationToken);
            if (existing != null)
            {
                // R05: Bind idempotency key to connection + event type + payload version + payload SHA-256 fingerprint
                var sameFingerprint =
                    string.Equals(existing.EventType, normEventType, StringComparison.Ordinal) &&
                    existing.PayloadVersion == request.PayloadVersion &&
                    string.Equals(existing.PayloadHashSha256, incomingHash, StringComparison.OrdinalIgnoreCase);

                if (!sameFingerprint)
                {
                    throw new DomainException(
                        $"IdempotencyKey '{normIdemp}' on connection '{conn.ConnectionCode}' was already used with a conflicting event type, payload version, or payload content.",
                        "IDEMPOTENCY_KEY_CONFLICT");
                }

                return ToDto(existing, conn.ConnectionCode);
            }

            // MDM-5.2 (F01 + F03): Enforce authoritative statutory validation & cross-connection duplicate guard at enqueue
            if (_statutoryValidator != null && StatutoryDispatchValidator.IsStatutoryOutboundCategory(conn.Category))
            {
                var statCheck = await _statutoryValidator.ValidateStatutoryOutboxEventAsync(
                    conn, normEventType, normIdemp, trimmedPayload, currentOutboxEventId: null, cancellationToken);
                if (!statCheck.IsValid)
                {
                    if (statCheck.ErrorCode is "CBMS_SCOPE_MISMATCH" or "VCTS_SCOPE_MISMATCH")
                        throw new ForbiddenException(statCheck.ErrorMessage ?? "Statutory resource scope mismatch.");
                    throw new DomainException(statCheck.ErrorMessage ?? "Statutory outbox validation failed.", statCheck.ErrorCode ?? "STATUTORY_VALIDATION_FAILED");
                }
            }

            var now = DateTime.UtcNow;
            var ev = IntegrationOutboxEvent.Create(
                conn.Id,
                conn.ClientId,
                conn.FacilityId,
                normEventType,
                normIdemp,
                trimmedPayload,
                request.PayloadVersion,
                request.MaxAttempts ?? conn.MaxRetryAttempts,
                request.EventKey,
                now);

            _db.IntegrationOutboxEvents.Add(ev);
            _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                ev.Id,
                conn.Id,
                IntegrationOutboxAuditAction.Enqueued,
                0,
                actorUserId: _currentUser.UserId,
                details: $"Enqueued '{ev.EventType}' v{ev.PayloadVersion} (idempotency={ev.IdempotencyKey}).",
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(ev, conn.ConnectionCode);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<IntegrationOutboxEventDto>> GetOutboxEventsAsync(
        Guid? connectionId = null,
        IntegrationOutboxStatus? status = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        int limit = 100,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? allowedConnectionIds = null)
    {
        if (allowedConnectionIds != null && allowedConnectionIds.Count == 0)
            return [];

        var query = _db.IntegrationOutboxEvents.AsNoTracking()
            .Include(e => e.IntegrationConnection)
            .AsQueryable();

        if (allowedConnectionIds != null)
            query = query.Where(e => allowedConnectionIds.Contains(e.IntegrationConnectionId));
        if (connectionId.HasValue) query = query.Where(e => e.IntegrationConnectionId == connectionId.Value);
        if (status.HasValue) query = query.Where(e => e.Status == status.Value);
        if (facilityId.HasValue) query = query.Where(e => e.FacilityId == facilityId.Value);
        if (clientId.HasValue) query = query.Where(e => e.ClientId == clientId.Value);

        var rows = await query
            .OrderByDescending(e => e.CreatedAt)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(cancellationToken);

        return rows.Select(e => ToDto(e, e.IntegrationConnection?.ConnectionCode)).ToList();
    }

    public async Task<IntegrationOutboxEventDto?> GetOutboxEventByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var ev = await _db.IntegrationOutboxEvents.AsNoTracking()
            .Include(e => e.IntegrationConnection)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        return ev == null ? null : ToDto(ev, ev.IntegrationConnection?.ConnectionCode);
    }

    public async Task<IReadOnlyList<IntegrationOutboxAuditLogDto>> GetOutboxAuditLogsAsync(
        Guid outboxEventId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.IntegrationOutboxAuditLogs.AsNoTracking()
            .Where(a => a.OutboxEventId == outboxEventId)
            .OrderByDescending(a => a.OccurredAtUtc)
            .ToListAsync(cancellationToken);

        return rows.Select(a => new IntegrationOutboxAuditLogDto(
            a.Id, a.OutboxEventId, a.IntegrationConnectionId, a.Action, a.AttemptNumber,
            a.ActorUserId, a.WorkerId, a.ErrorCode, a.Details, a.OccurredAtUtc)).ToList();
    }

    public async Task<IntegrationOutboxEventDto> ReplayOutboxEventAsync(
        Guid outboxEventId,
        ReplayOutboxEventRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ReplayIdempotencyKey))
            throw new ValidationException(nameof(request.ReplayIdempotencyKey), "ReplayIdempotencyKey is required.");

        // T01 + F03-R02: Peek statutory obligation key so we acquire the global STATUTORY_OBLIGATION lock
        // BEFORE the outbox event lock (canonical lock ordering) to serialize concurrent replay vs cross-connection enqueue!
        var peek = await _db.IntegrationOutboxEvents
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.Id == outboxEventId)
            .Select(e => new { e.EventType, e.PayloadJson, e.IntegrationConnection.Category })
            .FirstOrDefaultAsync(cancellationToken);

        if (peek != null &&
            StatutoryDispatchValidator.IsStatutoryOutboundCategory(peek.Category) &&
            StatutoryDispatchValidator.TryExtractObligationReservationKey(peek.Category, peek.PayloadJson, out var obligationKey))
        {
            return await _db.ExecuteWithNamedAdvisoryLockAsync(obligationKey, () =>
                ReplayOutboxEventCoreAsync(outboxEventId, request, cancellationToken), cancellationToken);
        }

        return await ReplayOutboxEventCoreAsync(outboxEventId, request, cancellationToken);
    }

    private Task<IntegrationOutboxEventDto> ReplayOutboxEventCoreAsync(
        Guid outboxEventId,
        ReplayOutboxEventRequest request,
        CancellationToken cancellationToken)
    {
        return _db.ExecuteWithOutboxEventLockAsync(outboxEventId, async () =>
        {
            var ev = await _db.IntegrationOutboxEvents
                .Include(e => e.IntegrationConnection)
                .FirstOrDefaultAsync(e => e.Id == outboxEventId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationOutboxEvent), outboxEventId);

            await RevalidateCallerInLockIfApplicableAsync(
                ev.IntegrationConnectionId, OutboxReplayPerms, isWrite: true, "integration outbox replay", cancellationToken);

            // R02/R05 + T02-R01: Distinguish ordinary retransmission (requires Active connection)
            // from non-transmitting structured reconciliation of ambiguous statutory obligations on Suspended/Retired connections!
            var isConnectionActive =
                ev.IntegrationConnection != null &&
                !ev.IntegrationConnection.IsDeleted &&
                ev.IntegrationConnection.Status == IntegrationConnectionStatus.Active &&
                ev.IntegrationConnection.IsActive;

            var isStatutoryAmbiguousEvent =
                ev.IntegrationConnection != null &&
                !ev.IntegrationConnection.IsDeleted &&
                StatutoryDispatchValidator.IsStatutoryOutboundCategory(ev.IntegrationConnection.Category) &&
                string.Equals(ev.LastErrorCode, StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, StringComparison.Ordinal);

            if (!isConnectionActive && !isStatutoryAmbiguousEvent)
            {
                throw new InvalidDomainStateException("Cannot replay outbox event: parent integration connection is not Active.");
            }

            var normReplayKey = request.ReplayIdempotencyKey.Trim();

            // R05 + T02-R01: Check durable historical replay ledger (idempotent for matching current replay/reconciliation)
            var ledgerExists = await _db.IntegrationOutboxReplayLedgers.AsNoTracking()
                .AnyAsync(r => r.OutboxEventId == ev.Id && r.ReplayIdempotencyKey == normReplayKey, cancellationToken);

            if (ledgerExists)
            {
                if (string.Equals(ev.LastReplayIdempotencyKey, normReplayKey, StringComparison.Ordinal) &&
                    (ev.Status == IntegrationOutboxStatus.Pending ||
                     ev.Status == IntegrationOutboxStatus.Succeeded ||
                     (ev.Status == IntegrationOutboxStatus.Cancelled &&
                      string.Equals(ev.LastErrorCode, "STATUTORY_RECONCILED_NOT_ACCEPTED", StringComparison.Ordinal))))
                {
                    return ToDto(ev, ev.IntegrationConnection!.ConnectionCode);
                }

                throw new DomainException(
                    $"ReplayIdempotencyKey '{normReplayKey}' was already used in a historical replay of event '{ev.EventKey}' and cannot be reused.",
                    "HISTORICAL_REPLAY_KEY_REUSED");
            }

            if (!ev.VerifyPayloadIntegrity())
                throw new DomainException("Cannot replay outbox event: SHA-256 payload integrity verification failed.", "PAYLOAD_INTEGRITY_MISMATCH");

            // MDM-5.2 (T02 + F01-R01 + F03-R01 + F03-R02): Exhaustive fail-closed structured reconciliation
            string? structuredReconciliationAudit = null;
            if (StatutoryDispatchValidator.IsStatutoryOutboundCategory(ev.IntegrationConnection.Category))
            {
                if (string.Equals(ev.LastErrorCode, StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, StringComparison.Ordinal))
                {
                    var recon = request.Reconciliation;
                    if (recon == null)
                    {
                        throw new DomainException(
                            "Structured StatutoryReconciliationEvidence is required to reconcile an ambiguous statutory submission; free-text reasons are not sufficient.",
                            "STATUTORY_STRUCTURED_RECONCILIATION_REQUIRED");
                    }

                    if (!Enum.IsDefined(typeof(StatutoryReconciliationDecision), recon.Decision))
                    {
                        throw new ValidationException(
                            nameof(request.Reconciliation),
                            $"Unsupported or undefined StatutoryReconciliationDecision value '{(int)recon.Decision}'.");
                    }

                    var verifiedAtUtc = DateTime.SpecifyKind(recon.VerifiedAtUtc ?? DateTime.UtcNow, DateTimeKind.Utc);
                    switch (recon.Decision)
                    {
                        case StatutoryReconciliationDecision.Unresolved:
                            throw new DomainException(
                                "Ambiguous statutory submission remains Unresolved; retransmission is prohibited until remote non-acceptance is confirmed.",
                                "STATUTORY_RECONCILIATION_UNRESOLVED");

                        case StatutoryReconciliationDecision.ConfirmedAcceptedExternally:
                        {
                            if (ev.Status != IntegrationOutboxStatus.DeadLettered && ev.Status != IntegrationOutboxStatus.FailedRetryable)
                            {
                                throw new InvalidDomainStateException(
                                    $"Cannot reconcile event '{ev.EventKey}' as ConfirmedAcceptedExternally from status '{ev.Status}'.");
                            }

                            if (string.IsNullOrWhiteSpace(recon.ExternalReference))
                            {
                                throw new ValidationException(nameof(request.Reconciliation), "ExternalReference is required when Decision is ConfirmedAcceptedExternally.");
                            }

                            var ackNow = DateTime.UtcNow;
                            var safeAckRef = IntegrationSecretRedactor.Redact(recon.ExternalReference.Trim(), maxLength: 100);
                            var safeSummary = IntegrationSecretRedactor.Redact(recon.EvidenceSummary ?? request.Reason, maxLength: 300);
                            var isSim = ev.IntegrationConnection.Environment != IntegrationEnvironment.Production;
                            var ackJson = JsonSerializer.Serialize(new
                            {
                                decision = recon.Decision.ToString(),
                                operatorUserId = _currentUser.UserId,
                                verifiedAtUtc,
                                originalEventId = ev.Id,
                                providerAckId = safeAckRef,
                                environment = ev.IntegrationConnection.Environment.ToString(),
                                providerCode = ev.IntegrationConnection.ProviderCode,
                                outcomeMode = isSim ? "ContractTestReconciledExternalAck" : "LiveExternalReconciledAck",
                                isSimulated = isSim,
                                reconciledExternally = true,
                                evidenceSummary = safeSummary,
                                idempotencyKey = ev.IdempotencyKey,
                                eventKey = ev.EventKey
                            });

                            ev.MarkSucceeded(ackNow);
                            _db.IntegrationOutboxReplayLedgers.Add(IntegrationOutboxReplayLedger.Create(
                                ev.Id, ev.IntegrationConnectionId, normReplayKey, ev.ReplayCount + 1,
                                _currentUser.UserId, $"ConfirmedAcceptedExternally:{safeAckRef}", ackNow));
                            _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                                ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.Succeeded,
                                ev.AttemptCount, actorUserId: _currentUser.UserId, details: ackJson, occurredAtUtc: ackNow));

                            if (!isSim && ev.IntegrationConnection.Category == IntegrationCategory.StatutoryCbms)
                            {
                                await AppendLiveCbmsExternalAckAuditAsync(ev, safeAckRef, ackNow, cancellationToken);
                            }

                            await _db.SaveChangesAsync(cancellationToken);
                            return ToDto(ev, ev.IntegrationConnection.ConnectionCode);
                        }

                        case StatutoryReconciliationDecision.ConfirmedNotAccepted:
                            if (string.IsNullOrWhiteSpace(recon.EvidenceSummary))
                            {
                                throw new ValidationException(nameof(request.Reconciliation), "EvidenceSummary is required when Decision is ConfirmedNotAccepted.");
                            }
                            structuredReconciliationAudit = JsonSerializer.Serialize(new
                            {
                                decision = recon.Decision.ToString(),
                                operatorUserId = _currentUser.UserId,
                                originalEventId = ev.Id,
                                environment = ev.IntegrationConnection.Environment.ToString(),
                                providerCode = ev.IntegrationConnection.ProviderCode,
                                idempotencyKey = ev.IdempotencyKey,
                                evidenceSummary = IntegrationSecretRedactor.Redact(recon.EvidenceSummary.Trim(), maxLength: 300),
                                verifiedAtUtc,
                                connectionWasInactive = !isConnectionActive
                            });

                            // T02-R01: If the parent connection is Suspended or Retired, durably resolve the ambiguity
                            // WITHOUT scheduling retransmission through the inactive connection and WITHOUT reactivating it!
                            // This atomically releases the statutory reservation so a replacement Active connection may submit.
                            if (!isConnectionActive)
                            {
                                var reconNow = DateTime.UtcNow;
                                ev.ResolveAmbiguityAsReconciledNotAccepted(reconNow, normReplayKey, structuredReconciliationAudit);
                                _db.IntegrationOutboxReplayLedgers.Add(IntegrationOutboxReplayLedger.Create(
                                    ev.Id, ev.IntegrationConnectionId, normReplayKey, ev.ReplayCount,
                                    _currentUser.UserId, $"ConfirmedNotAcceptedOnInactiveConnection:{IntegrationSecretRedactor.Redact(recon.EvidenceSummary.Trim(), maxLength: 200)}", reconNow));
                                _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                                    ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.Cancelled,
                                    ev.AttemptCount, actorUserId: _currentUser.UserId,
                                    errorCode: "STATUTORY_RECONCILED_NOT_ACCEPTED",
                                    details: structuredReconciliationAudit, occurredAtUtc: reconNow));
                                await _db.SaveChangesAsync(cancellationToken);
                                return ToDto(ev, ev.IntegrationConnection.ConnectionCode);
                            }
                            break;

                        default:
                            throw new ValidationException(
                                nameof(request.Reconciliation),
                                $"Unsupported StatutoryReconciliationDecision value '{(int)recon.Decision}'.");
                    }
                }

                if (_statutoryValidator != null)
                {
                    var statCheck = await _statutoryValidator.ValidateStatutoryOutboxEventAsync(
                        ev.IntegrationConnection, ev.EventType, ev.IdempotencyKey, ev.PayloadJson, ev.Id, cancellationToken);
                    if (!statCheck.IsValid)
                    {
                        throw new DomainException(
                            statCheck.ErrorMessage ?? "Cannot replay statutory outbox event: authoritative source is no longer eligible.",
                            statCheck.ErrorCode ?? "STATUTORY_VALIDATION_FAILED");
                    }
                }
            }

            var now = DateTime.UtcNow;
            var safeReason = structuredReconciliationAudit ?? IntegrationSecretRedactor.Redact(request.Reason, maxLength: 300);
            ev.PrepareManualReplay(now, normReplayKey, request.AdditionalAttempts);

            _db.IntegrationOutboxReplayLedgers.Add(IntegrationOutboxReplayLedger.Create(
                ev.Id,
                ev.IntegrationConnectionId,
                normReplayKey,
                ev.ReplayCount,
                _currentUser.UserId,
                safeReason,
                now));

            _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                ev.Id,
                ev.IntegrationConnectionId,
                IntegrationOutboxAuditAction.Replayed,
                ev.AttemptCount,
                actorUserId: _currentUser.UserId,
                details: $"Manual replay queued (replayKey={normReplayKey}, additionalAttempts={request.AdditionalAttempts})" +
                         (string.IsNullOrWhiteSpace(safeReason) ? "." : $"; reason={safeReason}."),
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(ev, ev.IntegrationConnection.ConnectionCode);
        }, cancellationToken);
    }

    public async Task<IntegrationOutboxEventDto> CancelOutboxEventAsync(
        Guid outboxEventId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        // T01-R01: Coordinate statutory cancellation with enqueue & replay through the global STATUTORY_OBLIGATION lock
        // using canonical lock ordering (obligation lock -> outbox event lock)!
        var peek = await _db.IntegrationOutboxEvents
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.Id == outboxEventId)
            .Select(e => new { e.PayloadJson, e.IntegrationConnection.Category })
            .FirstOrDefaultAsync(cancellationToken);

        if (peek != null &&
            StatutoryDispatchValidator.IsStatutoryOutboundCategory(peek.Category) &&
            StatutoryDispatchValidator.TryExtractObligationReservationKey(peek.Category, peek.PayloadJson, out var obligationKey))
        {
            return await _db.ExecuteWithNamedAdvisoryLockAsync(obligationKey, () =>
                CancelOutboxEventCoreAsync(outboxEventId, reason, cancellationToken), cancellationToken);
        }

        return await CancelOutboxEventCoreAsync(outboxEventId, reason, cancellationToken);
    }

    private Task<IntegrationOutboxEventDto> CancelOutboxEventCoreAsync(
        Guid outboxEventId,
        string reason,
        CancellationToken cancellationToken)
    {
        return _db.ExecuteWithOutboxEventLockAsync(outboxEventId, async () =>
        {
            var ev = await _db.IntegrationOutboxEvents
                .Include(e => e.IntegrationConnection)
                .FirstOrDefaultAsync(e => e.Id == outboxEventId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationOutboxEvent), outboxEventId);

            await RevalidateCallerInLockIfApplicableAsync(
                ev.IntegrationConnectionId, OutboxReplayPerms, isWrite: true, "integration outbox cancellation", cancellationToken);

            // T01-R01: Protect statutory reservations from unsafe ordinary cancellation!
            // Only genuinely undispatched statutory events (Pending, AttemptCount == 0, no TransmissionAttemptStarted)
            // may be cancelled; in-flight, ambiguous, or previously attempted statutory events require structured reconciliation!
            if (ev.IntegrationConnection != null &&
                StatutoryDispatchValidator.IsStatutoryOutboundCategory(ev.IntegrationConnection.Category))
            {
                if (ev.Status == IntegrationOutboxStatus.Processing)
                {
                    throw new InvalidDomainStateException(
                        $"Cannot cancel in-flight statutory outbox event '{ev.EventKey}' while Processing; wait for completion or lease recovery and structured reconciliation.");
                }

                if (string.Equals(ev.LastErrorCode, StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, StringComparison.Ordinal))
                {
                    throw new DomainException(
                        $"Cannot cancel ambiguous statutory outbox event '{ev.EventKey}'; unresolved external acceptance requires structured reconciliation.",
                        "STATUTORY_AMBIGUOUS_CANCELLATION_PROHIBITED");
                }

                var hasTransmissionAttempt = ev.AttemptCount > 0 || await _db.IntegrationOutboxAuditLogs
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.OutboxEventId == ev.Id &&
                                   a.Details != null &&
                                   a.Details.Contains("TransmissionAttemptStarted"), cancellationToken);

                if (hasTransmissionAttempt)
                {
                    throw new DomainException(
                        $"Cannot cancel statutory outbox event '{ev.EventKey}' after a transmission attempt has occurred; use structured reconciliation.",
                        "STATUTORY_ATTEMPTED_CANCELLATION_PROHIBITED");
                }
            }

            var now = DateTime.UtcNow;
            var cleanReason = IntegrationSecretRedactor.Redact(string.IsNullOrWhiteSpace(reason) ? "Cancelled by operator" : reason, maxLength: 500);
            ev.Cancel(cleanReason);

            _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                ev.Id,
                ev.IntegrationConnectionId,
                IntegrationOutboxAuditAction.Cancelled,
                ev.AttemptCount,
                actorUserId: _currentUser.UserId,
                details: cleanReason,
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(ev, ev.IntegrationConnection?.ConnectionCode);
        }, cancellationToken);
    }

    public async Task<IntegrationOutboxMetricsDto> GetOutboxMetricsAsync(
        Guid? connectionId = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? allowedConnectionIds = null)
    {
        if (allowedConnectionIds != null && allowedConnectionIds.Count == 0)
        {
            return new IntegrationOutboxMetricsDto(0, 0, 0, 0, 0, 0, 0, 0);
        }

        var query = _db.IntegrationOutboxEvents.AsNoTracking().AsQueryable();
        if (allowedConnectionIds != null)
            query = query.Where(e => allowedConnectionIds.Contains(e.IntegrationConnectionId));
        if (connectionId.HasValue) query = query.Where(e => e.IntegrationConnectionId == connectionId.Value);
        if (facilityId.HasValue) query = query.Where(e => e.FacilityId == facilityId.Value);
        if (clientId.HasValue) query = query.Where(e => e.ClientId == clientId.Value);

        var items = await query
            .Select(e => new { e.Status, e.CreatedAt, e.AttemptCount })
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var oldestPending = items
            .Where(x => x.Status is IntegrationOutboxStatus.Pending or IntegrationOutboxStatus.FailedRetryable)
            .Select(x => (DateTime?)x.CreatedAt)
            .Min();

        return new IntegrationOutboxMetricsDto(
            PendingCount: items.Count(x => x.Status == IntegrationOutboxStatus.Pending),
            ProcessingCount: items.Count(x => x.Status == IntegrationOutboxStatus.Processing),
            FailedRetryableCount: items.Count(x => x.Status == IntegrationOutboxStatus.FailedRetryable),
            DeadLetteredCount: items.Count(x => x.Status == IntegrationOutboxStatus.DeadLettered),
            SucceededCount: items.Count(x => x.Status == IntegrationOutboxStatus.Succeeded),
            CancelledCount: items.Count(x => x.Status == IntegrationOutboxStatus.Cancelled),
            OldestPendingLagSeconds: oldestPending.HasValue ? Math.Max(0, (now - oldestPending.Value).TotalSeconds) : 0,
            TotalRetriesObserved: items.Sum(x => Math.Max(0, x.AttemptCount - 1)));
    }

    public async Task<IntegrationOutboxSweepResult> ProcessPendingBatchAsync(
        string workerId,
        int batchSize = 20,
        TimeSpan? leaseDuration = null,
        CancellationToken cancellationToken = default,
        IntegrationExecutionScope? executionScope = null)
    {
        // C02 #1 & #2: Missing execution scope MUST NEVER implicitly grant trusted system access!
        if (executionScope == null)
        {
            throw new ForbiddenException("Explicit IntegrationExecutionScope is required for outbox batch processing.");
        }

        var lease = leaseDuration ?? TimeSpan.FromMinutes(2);
        var limit = Math.Clamp(batchSize, 1, 100);
        var now = DateTime.UtcNow;

        // C02 #2, #5 & T03: Unconditional fail-closed authorization for every non-trusted execution
        Guid[]? scopedConnectionIds = null;
        if (!executionScope.IsTrustedSystemWorker)
        {
            if (executionScope.AllowedConnectionIds == null || executionScope.AllowedConnectionIds.Count == 0)
            {
                return new IntegrationOutboxSweepResult(0, 0, 0, 0, 0, 0);
            }
            scopedConnectionIds = executionScope.AllowedConnectionIds.Distinct().ToArray();
            await RevalidateScopedBatchAuthorizationAsync(scopedConnectionIds, executionScope, cancellationToken);
        }

        int abandonedExhaustedDeadLettered = 0;

        // Phase 1: Atomically claim eligible events (and recover expired Processing leases) under FOR UPDATE SKIP LOCKED
        // Short DB transaction — NO external I/O occurs inside this lock!
        var claimed = await _db.ExecuteInTransactionAsync(async () =>
        {
            abandonedExhaustedDeadLettered = 0;
            List<IntegrationOutboxEvent> rows;
            if (_db is DbContext efDb && efDb.Database.IsRelational())
            {
                if (scopedConnectionIds != null)
                {
                    rows = await _db.IntegrationOutboxEvents
                        .FromSqlInterpolated($@"
                            SELECT * FROM integration_outbox_events
                            WHERE integration_connection_id = ANY({scopedConnectionIds})
                              AND (
                                  (status IN ('Pending', 'FailedRetryable') AND next_attempt_at_utc <= {now})
                               OR (status = 'Processing' AND lease_expires_at_utc IS NOT NULL AND lease_expires_at_utc <= {now})
                              )
                            ORDER BY next_attempt_at_utc ASC
                            FOR UPDATE SKIP LOCKED
                            LIMIT {limit}")
                        .ToListAsync(cancellationToken);
                }
                else
                {
                    rows = await _db.IntegrationOutboxEvents
                        .FromSqlInterpolated($@"
                            SELECT * FROM integration_outbox_events
                            WHERE (status IN ('Pending', 'FailedRetryable') AND next_attempt_at_utc <= {now})
                               OR (status = 'Processing' AND lease_expires_at_utc IS NOT NULL AND lease_expires_at_utc <= {now})
                            ORDER BY next_attempt_at_utc ASC
                            FOR UPDATE SKIP LOCKED
                            LIMIT {limit}")
                        .ToListAsync(cancellationToken);
                }
            }
            else
            {
                var q = _db.IntegrationOutboxEvents
                    .Where(e => ((e.Status == IntegrationOutboxStatus.Pending || e.Status == IntegrationOutboxStatus.FailedRetryable) && e.NextAttemptAtUtc <= now)
                             || (e.Status == IntegrationOutboxStatus.Processing && e.LeaseExpiresAtUtc.HasValue && e.LeaseExpiresAtUtc.Value <= now));
                if (scopedConnectionIds != null)
                    q = q.Where(e => scopedConnectionIds.Contains(e.IntegrationConnectionId));

                rows = await q
                    .OrderBy(e => e.NextAttemptAtUtc)
                    .Take(limit)
                    .ToListAsync(cancellationToken);
            }

            var claimedList = new List<(Guid EventId, Guid FencingToken, bool RecoveredLease)>(rows.Count);
            foreach (var row in rows)
            {
                var wasLeaseExpired = row.Status == IntegrationOutboxStatus.Processing;

                // F03-R01: Conservative abandoned-lease handling for statutory obligations!
                // If a previous worker crashed, timed out, or failed completion persistence while holding a lease
                // on a statutory submission, NEVER automatically retransmit — mark ambiguous pending structured reconciliation!
                if (wasLeaseExpired && StatutoryDispatchValidator.IsStatutoryEventType(row.EventType))
                {
                    row.MarkDeadLettered(
                        now,
                        StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                        "Abandoned statutory processing lease detected; remote acceptance is ambiguous and automatic retransmission is halted pending structured reconciliation.");
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        row.Id,
                        row.IntegrationConnectionId,
                        IntegrationOutboxAuditAction.DeadLettered,
                        row.AttemptCount,
                        workerId: workerId,
                        errorCode: StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                        details: "Abandoned statutory lease halted automatic retransmission; structured operator reconciliation required.",
                        occurredAtUtc: now));
                    abandonedExhaustedDeadLettered++;
                    claimedList.Add((row.Id, Guid.Empty, true));
                    continue;
                }

                // R04: Respect bounded retry budget during abandoned-lease recovery (prevent infinite poison-pill loops)
                if (row.AttemptCount >= row.MaxAttempts)
                {
                    row.MarkDeadLettered(
                        now,
                        "LEASE_ABANDONED_MAX_ATTEMPTS_EXCEEDED",
                        $"Abandoned lease exhausted bounded retry budget ({row.AttemptCount}/{row.MaxAttempts}).");
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        row.Id,
                        row.IntegrationConnectionId,
                        IntegrationOutboxAuditAction.DeadLettered,
                        row.AttemptCount,
                        workerId: workerId,
                        errorCode: "LEASE_ABANDONED_MAX_ATTEMPTS_EXCEEDED",
                        details: $"Abandoned lease dead-lettered after exhausting {row.MaxAttempts} attempts.",
                        occurredAtUtc: now));
                    abandonedExhaustedDeadLettered++;
                    if (wasLeaseExpired)
                    {
                        claimedList.Add((row.Id, Guid.Empty, true));
                    }
                    continue;
                }

                var fencingToken = Guid.NewGuid();
                row.Claim(workerId, now, lease, fencingToken);
                _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                    row.Id,
                    row.IntegrationConnectionId,
                    wasLeaseExpired ? IntegrationOutboxAuditAction.LeaseRecovered : IntegrationOutboxAuditAction.Claimed,
                    row.AttemptCount,
                    workerId: workerId,
                    details: wasLeaseExpired
                        ? $"Recovered abandoned lease on attempt {row.AttemptCount} (fence={fencingToken:N})."
                        : $"Claimed by worker '{workerId}' for attempt {row.AttemptCount} (fence={fencingToken:N}).",
                    occurredAtUtc: now));
                claimedList.Add((row.Id, fencingToken, wasLeaseExpired));
            }

            if (rows.Count > 0)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }

            return claimedList;
        }, cancellationToken);

        // C03 #1 & #2: Clear Phase 1 tracked entities so Phase 3 NEVER reads stale cached outbox/connection state!
        if (_db is DbContext efDbAfterClaim)
        {
            efDbAfterClaim.ChangeTracker.Clear();
        }

        int succeeded = 0, retryScheduled = 0, deadLettered = abandonedExhaustedDeadLettered, staleLeaseRejected = 0;
        int leasesRecovered = claimed.Count(x => x.RecoveredLease);
        var dispatchable = claimed.Where(x => x.FencingToken != Guid.Empty).ToList();

        // Phase 2 (External dispatch OUTSIDE DB lock) + Phase 3 (Fenced completion inside short DB lock)
        for (int idx = 0; idx < dispatchable.Count; idx++)
        {
            var (eventId, fencingToken, _) = dispatchable[idx];
            cancellationToken.ThrowIfCancellationRequested();

            // Fresh read before dispatch (outside DB transaction/lock)
            var snapshot = await _db.IntegrationOutboxEvents
                .AsNoTracking()
                .Include(e => e.IntegrationConnection)
                .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);

            var preDispatchNow = DateTime.UtcNow;
            if (snapshot == null || !snapshot.HasValidLease(workerId, fencingToken, preDispatchNow))
            {
                staleLeaseRejected++;
                continue;
            }

            // C02-R01 & T03: Unconditional fail-closed pre-dispatch authorization revalidation for every non-trusted event
            if (!executionScope.IsTrustedSystemWorker)
            {
                bool authRevoked = false;
                try
                {
                    await RevalidateScopedBatchAuthorizationAsync([snapshot.IntegrationConnectionId], executionScope, cancellationToken);
                }
                catch (Exception ex) when (ex is ForbiddenException or UnauthorizedException)
                {
                    authRevoked = true;
                }

                if (authRevoked)
                {
                    for (int remIdx = idx; remIdx < dispatchable.Count; remIdx++)
                    {
                        var (remEventId, remFence, _) = dispatchable[remIdx];
                        var released = await ReleaseClaimedEventOnAuthRevocationAsync(remEventId, workerId, remFence, cancellationToken);
                        if (released == IntegrationOutboxStatus.FailedRetryable) retryScheduled++;
                        else if (released == null) staleLeaseRejected++;
                    }
                    break;
                }
            }

            IntegrationDispatchResult? dispatchResult = null;
            string? preCheckErrorCode = null;
            string? preCheckErrorMessage = null;
            bool preCheckIntegrityMismatch = false;
            bool statutoryTransmissionAttempted = false;
            var originalConnEnv = snapshot.IntegrationConnection?.Environment;
            var originalConnProvider = snapshot.IntegrationConnection?.ProviderCode;
            var originalConnCategory = snapshot.IntegrationConnection?.Category;

            if (!snapshot.VerifyPayloadIntegrity())
            {
                preCheckIntegrityMismatch = true;
                preCheckErrorCode = "PAYLOAD_INTEGRITY_MISMATCH";
                preCheckErrorMessage = "Stored payload JSON failed SHA-256 integrity verification.";
            }
            else if (snapshot.IntegrationConnection == null ||
                     snapshot.IntegrationConnection.IsDeleted ||
                     snapshot.ClientId != snapshot.IntegrationConnection.ClientId ||
                     snapshot.FacilityId != snapshot.IntegrationConnection.FacilityId)
            {
                // R02: Strict exact nullable ClientId and FacilityId match
                preCheckErrorCode = "TENANT_SCOPE_MISMATCH";
                preCheckErrorMessage = "Outbox event tenant/facility scope does not match authoritative integration connection.";
            }
            else if (!snapshot.IntegrationConnection.IsActive ||
                     snapshot.IntegrationConnection.Status != IntegrationConnectionStatus.Active)
            {
                dispatchResult = new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: true,
                    ErrorCode: "CONNECTION_INACTIVE",
                    RedactedMessage: $"Integration connection '{snapshot.IntegrationConnection.ConnectionCode}' is not Active (status: '{snapshot.IntegrationConnection.Status}').");
            }
            else
            {
                // R04 + F03-R01: Persist durable pre-send transmission boundary for statutory obligations BEFORE external I/O,
                // then execute external dispatch OUTSIDE any DB transaction/lock so execution-strategy retries
                // NEVER repeat externally visible side effects and DB locks are never held across network I/O!
                if (StatutoryDispatchValidator.IsStatutoryOutboundCategory(snapshot.IntegrationConnection.Category))
                {
                    var attemptBoundary = JsonSerializer.Serialize(new
                    {
                        phase = "TransmissionAttemptStarted",
                        originalEventId = snapshot.Id,
                        environment = snapshot.IntegrationConnection.Environment.ToString(),
                        providerCode = snapshot.IntegrationConnection.ProviderCode,
                        fencingToken = fencingToken.ToString("N"),
                        idempotencyKey = snapshot.IdempotencyKey
                    });
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        snapshot.Id,
                        snapshot.IntegrationConnectionId,
                        IntegrationOutboxAuditAction.Claimed,
                        snapshot.AttemptCount,
                        workerId: workerId,
                        details: attemptBoundary,
                        occurredAtUtc: DateTime.UtcNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    statutoryTransmissionAttempted = true;
                }

                try
                {
                    dispatchResult = await _dispatcher.DispatchAsync(snapshot.IntegrationConnection, snapshot, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // T01: Unexpected exception after durable statutory transmission boundary MUST NOT become
                    // an ordinary retryable DISPATCH_EXCEPTION — classify conservatively as ambiguous!
                    if (statutoryTransmissionAttempted)
                    {
                        dispatchResult = new IntegrationDispatchResult(
                            IsSuccess: false,
                            IsTransientFailure: false,
                            ErrorCode: StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                            RedactedMessage: $"Unexpected {ex.GetType().Name} after statutory transmission attempt boundary; automatic retry halted pending structured reconciliation.",
                            IsSimulated: originalConnEnv != IntegrationEnvironment.Production,
                            OutcomeMode: "AmbiguousPostSendException",
                            IsAmbiguousOutcome: true);
                    }
                    else
                    {
                        dispatchResult = new IntegrationDispatchResult(
                            IsSuccess: false,
                            IsTransientFailure: true,
                            ErrorCode: "DISPATCH_EXCEPTION",
                            RedactedMessage: $"External dispatch failed with {ex.GetType().Name}.");
                    }
                }
            }

            // Phase 3: Fenced completion inside short DB lock with authoritative fresh post-lock reads
            var outcome = await _db.ExecuteWithOutboxEventLockAsync(eventId, async () =>
            {
                // C03 #1 & #2: Detach any previously tracked entities AFTER acquiring the row lock so EF Core
                // materializes the 100% authoritative post-lock PostgreSQL state for both event and connection!
                if (_db is DbContext efDbPhase3)
                {
                    efDbPhase3.ChangeTracker.Clear();
                }

                var ev = await _db.IntegrationOutboxEvents
                    .Include(e => e.IntegrationConnection)
                    .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
                var stepNow = DateTime.UtcNow;

                // R04: Reject stale/expired/superseded lease ownership before writing completion!
                if (ev == null || !ev.HasValidLease(workerId, fencingToken, stepNow))
                {
                    if (ev != null)
                    {
                        _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                            ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.StaleLeaseRejected,
                            ev.AttemptCount, workerId: workerId, errorCode: "STALE_LEASE_FENCE_MISMATCH",
                            details: $"Rejected stale worker '{workerId}' completion (fence={fencingToken:N}).",
                            occurredAtUtc: stepNow));
                        await _db.SaveChangesAsync(cancellationToken);
                    }
                    return (Status: (IntegrationOutboxStatus?)null, StaleRejected: true);
                }

                if (preCheckErrorCode != null)
                {
                    ev.MarkDeadLettered(stepNow, preCheckErrorCode, preCheckErrorMessage!);
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId,
                        preCheckIntegrityMismatch ? IntegrationOutboxAuditAction.IntegrityMismatch : IntegrationOutboxAuditAction.DeadLettered,
                        ev.AttemptCount, workerId: workerId, errorCode: preCheckErrorCode,
                        details: preCheckErrorMessage, occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    return (Status: (IntegrationOutboxStatus?)ev.Status, StaleRejected: false);
                }

                // T01: Preserve confirmed statutory external acknowledgement OR ambiguous statutory reservation
                // even if the connection was suspended/retired while the external transmission was in flight!
                var preserveStatutoryOutcomeDespiteConnState =
                    statutoryTransmissionAttempted &&
                    dispatchResult != null &&
                    (dispatchResult.IsSuccess || dispatchResult.IsAmbiguousOutcome);

                // Re-verify connection eligibility post-lock (guards against suspension/retirement racing with dispatch)
                if (!preserveStatutoryOutcomeDespiteConnState &&
                    (ev.IntegrationConnection == null ||
                     ev.IntegrationConnection.IsDeleted ||
                     !ev.IntegrationConnection.IsActive ||
                     ev.IntegrationConnection.Status != IntegrationConnectionStatus.Active))
                {
                    if (ev.IntegrationConnection?.Status == IntegrationConnectionStatus.Retired || ev.IntegrationConnection?.IsDeleted == true)
                    {
                        ev.MarkDeadLettered(stepNow, "CONNECTION_RETIRED_DURING_DISPATCH", "Parent integration connection was retired during processing.");
                        _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                            ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.DeadLettered,
                            ev.AttemptCount, workerId: workerId, errorCode: "CONNECTION_RETIRED_DURING_DISPATCH",
                            details: "Connection retired during dispatch; transitioned to DeadLettered.", occurredAtUtc: stepNow));
                    }
                    else
                    {
                        ev.RecordTransientFailure(stepNow, ev.IntegrationConnection?.BaseBackoffSeconds ?? 30,
                            "CONNECTION_INACTIVE_DURING_DISPATCH", "Parent integration connection became inactive during processing.");
                        _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                            ev.Id, ev.IntegrationConnectionId,
                            ev.Status == IntegrationOutboxStatus.DeadLettered ? IntegrationOutboxAuditAction.DeadLettered : IntegrationOutboxAuditAction.FailedRetryable,
                            ev.AttemptCount, workerId: workerId, errorCode: ev.LastErrorCode,
                            details: ev.LastErrorMessage, occurredAtUtc: stepNow));
                    }

                    await _db.SaveChangesAsync(cancellationToken);
                    return (Status: (IntegrationOutboxStatus?)ev.Status, StaleRejected: false);
                }

                if (dispatchResult!.IsSuccess)
                {
                    ev.MarkSucceeded(stepNow);
                    string auditDetails;
                    if (!string.IsNullOrWhiteSpace(dispatchResult.ProviderAcknowledgementId))
                    {
                        var effEnv = originalConnEnv ?? ev.IntegrationConnection?.Environment ?? IntegrationEnvironment.Sandbox;
                        var effProv = originalConnProvider ?? ev.IntegrationConnection?.ProviderCode ?? string.Empty;
                        var effCat = originalConnCategory ?? ev.IntegrationConnection?.Category ?? IntegrationCategory.Custom;

                        // F03 + F03-R02 + T01: Persist immutable structured provider acknowledgement evidence
                        // bound to original transmission identity (environment, providerCode, originalEventId)
                        auditDetails = JsonSerializer.Serialize(new
                        {
                            originalEventId = ev.Id,
                            providerAckId = dispatchResult.ProviderAcknowledgementId,
                            environment = effEnv.ToString(),
                            providerCode = effProv,
                            outcomeMode = dispatchResult.OutcomeMode,
                            isSimulated = dispatchResult.IsSimulated,
                            idempotencyKey = ev.IdempotencyKey,
                            eventKey = ev.EventKey
                        });

                        // Only genuine LIVE Production CBMS acknowledgements link back to CbmsStatutoryQueueAuditLog;
                        // simulated/contract-test acknowledgements NEVER become statutory submissions!
                        if (!dispatchResult.IsSimulated &&
                            effEnv == IntegrationEnvironment.Production &&
                            effCat == IntegrationCategory.StatutoryCbms)
                        {
                            await AppendLiveCbmsExternalAckAuditAsync(ev, dispatchResult.ProviderAcknowledgementId, stepNow, cancellationToken);
                        }
                    }
                    else
                    {
                        auditDetails = dispatchResult.IsSimulated ? $"[{dispatchResult.OutcomeMode}] Dispatched (sandbox simulation)." : "Dispatched successfully.";
                    }

                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.Succeeded,
                        ev.AttemptCount, workerId: workerId, details: auditDetails, occurredAtUtc: stepNow));
                }
                else if (dispatchResult.IsTransientFailure)
                {
                    var redacted = SandboxIntegrationEventDispatcher.RedactDiagnosticError(dispatchResult.RedactedMessage);
                    ev.RecordTransientFailure(stepNow, ev.IntegrationConnection.BaseBackoffSeconds, dispatchResult.ErrorCode ?? "TRANSIENT_ERROR", redacted);
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId,
                        ev.Status == IntegrationOutboxStatus.DeadLettered ? IntegrationOutboxAuditAction.DeadLettered : IntegrationOutboxAuditAction.FailedRetryable,
                        ev.AttemptCount, workerId: workerId, errorCode: ev.LastErrorCode,
                        details: redacted, occurredAtUtc: stepNow));
                }
                else
                {
                    var redacted = SandboxIntegrationEventDispatcher.RedactDiagnosticError(dispatchResult.RedactedMessage);
                    ev.MarkDeadLettered(stepNow, dispatchResult.ErrorCode ?? "PERMANENT_ERROR", redacted);
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.DeadLettered,
                        ev.AttemptCount, workerId: workerId, errorCode: ev.LastErrorCode,
                        details: redacted, occurredAtUtc: stepNow));
                }

                await _db.SaveChangesAsync(cancellationToken);
                return (Status: (IntegrationOutboxStatus?)ev.Status, StaleRejected: false);
            }, cancellationToken);

            if (outcome.StaleRejected) staleLeaseRejected++;
            else if (outcome.Status == IntegrationOutboxStatus.Succeeded) succeeded++;
            else if (outcome.Status == IntegrationOutboxStatus.FailedRetryable) retryScheduled++;
            else if (outcome.Status == IntegrationOutboxStatus.DeadLettered) deadLettered++;
        }

        return new IntegrationOutboxSweepResult(
            dispatchable.Count,
            succeeded,
            retryScheduled,
            deadLettered,
            leasesRecovered,
            staleLeaseRejected);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private async Task RevalidateScopedBatchAuthorizationAsync(
        Guid[] targetConnectionIds,
        IntegrationExecutionScope executionScope,
        CancellationToken cancellationToken)
    {
        // T03: Fail closed when authorization dependency or authenticated caller identity is missing
        if (_auth == null)
        {
            throw new ForbiddenException("Scoped outbox batch processing requires authoritative IntegrationHubAuthorization.");
        }

        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Scoped outbox batch processing requires an authenticated Staff caller.");
        }

        var freshCaller = await _auth.VerifyCallerAsync(OutboxReplayPerms, cancellationToken);
        if (freshCaller.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Only authorized Staff may execute scoped outbox batch processing.");
        }

        var targetConns = await _db.IntegrationConnections
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => targetConnectionIds.Contains(c.Id) && !c.IsDeleted)
            .Select(c => new { c.Id, c.Category, c.FacilityId, c.ClientId })
            .ToListAsync(cancellationToken);

        if (targetConns.Count != targetConnectionIds.Length)
        {
            throw new ForbiddenException("Scoped outbox batch contains an unknown or deleted integration connection.");
        }

        foreach (var tc in targetConns)
        {
            _auth.EnsureConnectionAccess(freshCaller, tc.Category, tc.FacilityId, tc.ClientId, isWrite: true, "scoped outbox batch processing");

            if (executionScope.AllowedConnectionIds != null && !executionScope.AllowedConnectionIds.Contains(tc.Id))
                throw new ForbiddenException("Target connection is outside the authorized execution scope.");
            if ((executionScope.ExpectedClientId.HasValue || executionScope.ValidateClientScope) && tc.ClientId != executionScope.ExpectedClientId)
                throw new ForbiddenException("Target connection client scope no longer matches execution scope.");
            if ((executionScope.ExpectedFacilityId.HasValue || executionScope.ValidateFacilityScope) && tc.FacilityId != executionScope.ExpectedFacilityId)
                throw new ForbiddenException("Target connection facility scope no longer matches execution scope.");
        }
    }

    private async Task<IntegrationOutboxStatus?> ReleaseClaimedEventOnAuthRevocationAsync(
        Guid eventId,
        string workerId,
        Guid fencingToken,
        CancellationToken cancellationToken)
    {
        return await _db.ExecuteWithOutboxEventLockAsync(eventId, async () =>
        {
            if (_db is DbContext efDb)
                efDb.ChangeTracker.Clear();

            var ev = await _db.IntegrationOutboxEvents
                .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
            var stepNow = DateTime.UtcNow;

            if (ev == null || !ev.HasValidLease(workerId, fencingToken, stepNow))
            {
                if (ev != null)
                {
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.StaleLeaseRejected,
                        ev.AttemptCount, workerId: workerId, errorCode: "STALE_LEASE_FENCE_MISMATCH",
                        details: $"Stale worker '{workerId}' skipped release after auth revocation (fence={fencingToken:N}).",
                        occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                }
                return (IntegrationOutboxStatus?)null;
            }

            ev.ReleaseLeaseAfterAuthorizationRevoked(
                stepNow,
                "CALLER_AUTHORIZATION_REVOKED",
                "Initiating Staff authorization was revoked prior to dispatch; lease released safely for authorized retry.");

            _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.FailedRetryable,
                ev.AttemptCount, actorUserId: _currentUser.UserId, workerId: workerId,
                errorCode: "CALLER_AUTHORIZATION_REVOKED",
                details: "Pre-dispatch authorization revalidation failed; lease released without external dispatch.",
                occurredAtUtc: stepNow));

            await _db.SaveChangesAsync(cancellationToken);
            return (IntegrationOutboxStatus?)ev.Status;
        }, cancellationToken);
    }

    private async Task RevalidateCallerInLockIfApplicableAsync(
        Guid connectionId,
        string[] requiredPermissions,
        bool isWrite,
        string resourceDescription,
        CancellationToken cancellationToken)
    {
        if (_auth == null || !_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue)
            return;

        if (!await _db.Users.IgnoreQueryFilters().AsNoTracking().AnyAsync(cancellationToken))
            return;

        await _auth.RevalidateConnectionAccessInLockAsync(connectionId, requiredPermissions, isWrite, resourceDescription, cancellationToken);
    }

    private async Task ValidateScopeReferencesAsync(
        string? countryCode,
        Guid? facilityId,
        Guid? clientId,
        CancellationToken cancellationToken)
    {
        string? normCountry = null;
        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            normCountry = countryCode.Trim().ToUpperInvariant();
            if (normCountry.Length != 2)
                throw new ValidationException(nameof(countryCode), "CountryCode must be a 2-letter ISO-3166 alpha-2 code.");

            if (await _db.CountryProfiles.AsNoTracking().AnyAsync(cancellationToken))
            {
                var countryActive = await _db.CountryProfiles.AsNoTracking()
                    .AnyAsync(c => c.CountryCode == normCountry && c.IsActive, cancellationToken);
                if (!countryActive)
                    throw new ValidationException(nameof(countryCode), $"CountryCode '{normCountry}' is not an active registered country.");
            }
        }

        string? facCountry = null;
        if (facilityId.HasValue)
        {
            var fac = await _db.Facilities.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.Id == facilityId.Value && !f.IsDeleted)
                .Select(f => new { f.Id, f.IsActive, f.CountryCode })
                .FirstOrDefaultAsync(cancellationToken);
            if (fac == null)
                throw new EntityNotFoundException("Facility", facilityId.Value);
            if (!fac.IsActive)
                throw new ValidationException(nameof(facilityId), "Target Facility must be active.");
            facCountry = fac.CountryCode;

            if (normCountry != null && !string.IsNullOrWhiteSpace(facCountry) &&
                !string.Equals(normCountry, facCountry, StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException(nameof(countryCode),
                    $"CountryCode '{normCountry}' conflicts with target Facility country '{facCountry}'.");
            }
        }

        if (clientId.HasValue)
        {
            var cli = await _db.Clients.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.Id == clientId.Value && !c.IsDeleted)
                .Select(c => new { c.Id, c.Status })
                .FirstOrDefaultAsync(cancellationToken);
            if (cli == null)
                throw new EntityNotFoundException("Client", clientId.Value);
            if (cli.Status != ClientStatus.Active)
                throw new ValidationException(nameof(clientId), "Target Client must be active.");
        }

        if (facilityId.HasValue && clientId.HasValue)
        {
            var hasAccess = await _db.ClientFacilityAccesses.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(a => a.FacilityId == facilityId.Value &&
                               a.ClientId == clientId.Value &&
                               a.Status == FacilityAccessStatus.Active &&
                               !a.RevokedAtUtc.HasValue, cancellationToken);
            if (!hasAccess)
            {
                throw new ValidationException(nameof(clientId),
                    "Target Client does not have an active ClientFacilityAccess assignment for the specified Facility.");
            }
        }
    }

    private async Task EnsureNoAmbiguousActiveMappingAsync(
        Guid connectionId,
        ExternalMappingNamespace @namespace,
        string internalCode,
        string externalCode,
        MappingDirection direction,
        DateTime effFrom,
        DateTime? effTo,
        Guid? excludeMappingId,
        CancellationToken cancellationToken)
    {
        var existingActive = await _db.ExternalCodeMappings.AsNoTracking()
            .Where(m => m.IntegrationConnectionId == connectionId &&
                        m.Namespace == @namespace &&
                        !m.IsDeleted &&
                        m.IsActive &&
                        m.Status == ExternalMappingStatus.Active &&
                        (!excludeMappingId.HasValue || m.Id != excludeMappingId.Value))
            .ToListAsync(cancellationToken);

        bool WindowsOverlap(DateTime aStart, DateTime? aEnd, DateTime bStart, DateTime? bEnd)
            => (!aEnd.HasValue || aEnd.Value > bStart) && (!bEnd.HasValue || bEnd.Value > aStart);

        foreach (var ex in existingActive)
        {
            if (!WindowsOverlap(effFrom, effTo, ex.EffectiveFromUtc, ex.EffectiveToUtc)) continue;

            var outboundConflict =
                (direction is MappingDirection.Outbound or MappingDirection.Bidirectional) &&
                (ex.Direction is MappingDirection.Outbound or MappingDirection.Bidirectional) &&
                string.Equals(ex.InternalCode, internalCode, StringComparison.OrdinalIgnoreCase);

            var inboundConflict =
                (direction is MappingDirection.Inbound or MappingDirection.Bidirectional) &&
                (ex.Direction is MappingDirection.Inbound or MappingDirection.Bidirectional) &&
                string.Equals(ex.ExternalCode, externalCode, StringComparison.OrdinalIgnoreCase);

            if (outboundConflict || inboundConflict)
            {
                throw new DomainException(
                    $"Ambiguous overlapping active mapping in namespace '{@namespace}' for '{internalCode}' <-> '{externalCode}'.",
                    "EXTERNAL_MAPPING_AMBIGUOUS");
            }
        }
    }

    private async Task AppendLiveCbmsExternalAckAuditAsync(
        IntegrationOutboxEvent ev,
        string providerAckId,
        DateTime occurredAtUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            using var pDoc = JsonDocument.Parse(ev.PayloadJson);
            if (pDoc.RootElement.TryGetProperty("queueEntryId", out var qEl) &&
                Guid.TryParse(qEl.GetString(), out var cbmsEntryId))
            {
                var cbmsEntry = await _db.CbmsStatutoryQueueEntries
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == cbmsEntryId, cancellationToken);
                if (cbmsEntry != null)
                {
                    _db.CbmsStatutoryQueueAuditLogs.Add(
                        Warehouse3PL.Domain.Entities.Billing.CbmsStatutoryQueueAuditLog.Create(
                            cbmsEntry.Id,
                            cbmsEntry.ClientId,
                            cbmsEntry.Status,
                            cbmsEntry.Status,
                            action: "ExternalAcknowledgementRecorded",
                            reason: $"ProviderAck={providerAckId}; OutboxEvent={ev.Id:N}; Idempotency={ev.IdempotencyKey}",
                            actorUserId: Warehouse3PL.Domain.Entities.Billing.CbmsStatutoryQueueEntry.SystemBillingActorId,
                            occurredAtUtc: occurredAtUtc));
                }
            }
        }
        catch (JsonException) { }
    }

    private static IntegrationConnectionDto ToDto(IntegrationConnection c) => new(
        c.Id, c.ConnectionCode, c.Name, c.Category, c.ProviderCode, c.Environment, c.AuthType,
        c.CountryCode, c.FacilityId, c.ClientId, c.BaseEndpointUrl, c.CapabilitiesJson, c.ConfigurationJson,
        c.TimeoutSeconds, c.MaxRetryAttempts, c.BaseBackoffSeconds, c.Status, c.IsActive, c.ConfigRevision,
        c.Notes, c.CreatedAt, c.UpdatedAt);

    private static ExternalCodeMappingDto ToDto(ExternalCodeMapping m) => new(
        m.Id, m.IntegrationConnectionId, m.Namespace, m.InternalEntityType, m.InternalCode, m.ExternalCode,
        m.Direction, m.EffectiveFromUtc, m.EffectiveToUtc, m.Status, m.IsActive, m.ConfigRevision, m.Notes);

    private static IntegrationOutboxEventDto ToDto(IntegrationOutboxEvent e, string? connectionCode) => new(
        e.Id, e.IntegrationConnectionId, connectionCode, e.ClientId, e.FacilityId, e.EventKey, e.IdempotencyKey,
        e.EventType, e.PayloadVersion, e.PayloadHashSha256, e.Status, e.AttemptCount, e.MaxAttempts,
        e.NextAttemptAtUtc, e.LeaseOwner, e.LeaseExpiresAtUtc, e.LastErrorCode, e.LastErrorMessage,
        e.ProcessedAtUtc, e.DeadLetteredAtUtc, e.ReplayCount, e.LastReplayIdempotencyKey, e.ConfigRevision, e.CreatedAt);
}
