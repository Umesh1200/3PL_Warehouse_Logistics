using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

public sealed class IntegrationHubService : IIntegrationHubService
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly IIntegrationEventDispatcher _dispatcher;

    public IntegrationHubService(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        IIntegrationEventDispatcher dispatcher)
    {
        _db = db;
        _currentUser = currentUser;
        _dispatcher = dispatcher;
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
        await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, cancellationToken);

        var normCode = request.ConnectionCode.Trim().ToUpperInvariant();
        var duplicate = await _db.IntegrationConnections.AsNoTracking()
            .AnyAsync(c => !c.IsDeleted &&
                           c.ConnectionCode == normCode &&
                           c.Environment == request.Environment &&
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
            request.CountryCode,
            request.FacilityId,
            request.ClientId,
            request.BaseEndpointUrl,
            request.CapabilitiesJson,
            request.ConfigurationJson,
            request.TimeoutSeconds,
            request.MaxRetryAttempts,
            request.BaseBackoffSeconds,
            request.Notes);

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
            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != entity.ConfigRevision)
                throw new ConcurrencyException($"IntegrationConnection '{entity.ConnectionCode}' was modified concurrently (expected rev {request.ExpectedConfigRevision.Value}, current {entity.ConfigRevision}).");

            await ValidateScopeReferencesAsync(request.CountryCode, request.FacilityId, request.ClientId, cancellationToken);

            entity.Update(
                request.Name,
                request.ProviderCode,
                request.AuthType,
                request.CountryCode,
                request.FacilityId,
                request.ClientId,
                request.BaseEndpointUrl,
                request.CapabilitiesJson,
                request.ConfigurationJson,
                request.TimeoutSeconds,
                request.MaxRetryAttempts,
                request.BaseBackoffSeconds,
                request.Notes);

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<IntegrationConnectionDto> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(id, async () =>
        {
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
            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);
            entity.Suspend(reason);
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(entity);
        }, cancellationToken);
    }

    public Task<IntegrationConnectionDto> RetireConnectionAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(id, async () =>
        {
            var entity = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), id);
            entity.Retire(reason);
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
                request.Notes);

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
                request.Notes);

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
            var entity = await _db.ExternalCodeMappings
                .FirstOrDefaultAsync(m => m.Id == mappingId && m.IntegrationConnectionId == connectionId && !m.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ExternalCodeMapping), mappingId);

            switch (status)
            {
                case ExternalMappingStatus.Active:
                    await EnsureNoAmbiguousActiveMappingAsync(
                        connectionId, entity.Namespace, entity.InternalCode, entity.ExternalCode,
                        entity.Direction, entity.EffectiveFromUtc, entity.EffectiveToUtc, excludeMappingId: entity.Id, cancellationToken);
                    entity.Activate();
                    break;
                case ExternalMappingStatus.Inactive:
                    entity.Deactivate(notes);
                    break;
                case ExternalMappingStatus.Deprecated:
                    entity.Deprecate(notes);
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
    // 3. Integration Outbox, Retry & DLQ (MDM-5.1D)
    // =========================================================================

    public async Task<IntegrationOutboxEventDto> EnqueueOutboxEventAsync(
        EnqueueIntegrationOutboxRequest request,
        CancellationToken cancellationToken = default)
    {
        var conn = await _db.IntegrationConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.IntegrationConnectionId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(IntegrationConnection), request.IntegrationConnectionId);

        if (conn.Status == IntegrationConnectionStatus.Retired)
            throw new InvalidDomainStateException($"Cannot enqueue outbox events for retired connection '{conn.ConnectionCode}'.");

        var normIdemp = request.IdempotencyKey.Trim();
        var existing = await _db.IntegrationOutboxEvents.AsNoTracking()
            .FirstOrDefaultAsync(e => e.IntegrationConnectionId == conn.Id && e.IdempotencyKey == normIdemp, cancellationToken);
        if (existing != null)
        {
            return ToDto(existing, conn.ConnectionCode);
        }

        var now = DateTime.UtcNow;
        var ev = IntegrationOutboxEvent.Create(
            conn.Id,
            conn.ClientId,
            conn.FacilityId,
            request.EventType,
            normIdemp,
            request.PayloadJson,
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
    }

    public async Task<IReadOnlyList<IntegrationOutboxEventDto>> GetOutboxEventsAsync(
        Guid? connectionId = null,
        IntegrationOutboxStatus? status = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var query = _db.IntegrationOutboxEvents.AsNoTracking()
            .Include(e => e.IntegrationConnection)
            .AsQueryable();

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

    public Task<IntegrationOutboxEventDto> ReplayOutboxEventAsync(
        Guid outboxEventId,
        ReplayOutboxEventRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ReplayIdempotencyKey))
            throw new ValidationException(nameof(request.ReplayIdempotencyKey), "ReplayIdempotencyKey is required.");

        return _db.ExecuteWithOutboxEventLockAsync(outboxEventId, async () =>
        {
            var ev = await _db.IntegrationOutboxEvents
                .Include(e => e.IntegrationConnection)
                .FirstOrDefaultAsync(e => e.Id == outboxEventId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationOutboxEvent), outboxEventId);

            var normReplayKey = request.ReplayIdempotencyKey.Trim();
            if (string.Equals(ev.LastReplayIdempotencyKey, normReplayKey, StringComparison.Ordinal))
            {
                return ToDto(ev, ev.IntegrationConnection?.ConnectionCode);
            }

            if (!ev.VerifyPayloadIntegrity())
                throw new DomainException("Cannot replay outbox event: SHA-256 payload integrity verification failed.", "PAYLOAD_INTEGRITY_MISMATCH");

            var now = DateTime.UtcNow;
            ev.PrepareManualReplay(now, normReplayKey, request.AdditionalAttempts);

            _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                ev.Id,
                ev.IntegrationConnectionId,
                IntegrationOutboxAuditAction.Replayed,
                ev.AttemptCount,
                actorUserId: _currentUser.UserId,
                details: $"Manual replay queued (replayKey={normReplayKey}, additionalAttempts={request.AdditionalAttempts})" +
                         (string.IsNullOrWhiteSpace(request.Reason) ? "." : $"; reason={request.Reason.Trim()}."),
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(ev, ev.IntegrationConnection?.ConnectionCode);
        }, cancellationToken);
    }

    public Task<IntegrationOutboxEventDto> CancelOutboxEventAsync(
        Guid outboxEventId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithOutboxEventLockAsync(outboxEventId, async () =>
        {
            var ev = await _db.IntegrationOutboxEvents
                .Include(e => e.IntegrationConnection)
                .FirstOrDefaultAsync(e => e.Id == outboxEventId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationOutboxEvent), outboxEventId);

            var now = DateTime.UtcNow;
            var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Cancelled by operator" : reason.Trim();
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
        CancellationToken cancellationToken = default)
    {
        var query = _db.IntegrationOutboxEvents.AsNoTracking().AsQueryable();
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
        CancellationToken cancellationToken = default)
    {
        var lease = leaseDuration ?? TimeSpan.FromMinutes(2);
        var limit = Math.Clamp(batchSize, 1, 100);
        var now = DateTime.UtcNow;

        // Phase 1: Atomically claim eligible events (and recover expired Processing leases) under FOR UPDATE SKIP LOCKED
        var claimed = await _db.ExecuteInTransactionAsync(async () =>
        {
            List<IntegrationOutboxEvent> rows;
            if (_db is DbContext efDb && efDb.Database.IsRelational())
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
            else
            {
                rows = await _db.IntegrationOutboxEvents
                    .Where(e => ((e.Status == IntegrationOutboxStatus.Pending || e.Status == IntegrationOutboxStatus.FailedRetryable) && e.NextAttemptAtUtc <= now)
                             || (e.Status == IntegrationOutboxStatus.Processing && e.LeaseExpiresAtUtc.HasValue && e.LeaseExpiresAtUtc.Value <= now))
                    .OrderBy(e => e.NextAttemptAtUtc)
                    .Take(limit)
                    .ToListAsync(cancellationToken);
            }

            var claimedList = new List<(Guid EventId, bool RecoveredLease)>(rows.Count);
            foreach (var row in rows)
            {
                var wasLeaseExpired = row.Status == IntegrationOutboxStatus.Processing;
                row.Claim(workerId, now, lease);
                _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                    row.Id,
                    row.IntegrationConnectionId,
                    wasLeaseExpired ? IntegrationOutboxAuditAction.LeaseRecovered : IntegrationOutboxAuditAction.Claimed,
                    row.AttemptCount,
                    workerId: workerId,
                    details: wasLeaseExpired
                        ? $"Recovered abandoned lease on attempt {row.AttemptCount}."
                        : $"Claimed by worker '{workerId}' for attempt {row.AttemptCount}.",
                    occurredAtUtc: now));
                claimedList.Add((row.Id, wasLeaseExpired));
            }

            if (rows.Count > 0)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }

            return claimedList;
        }, cancellationToken);

        int succeeded = 0, retryScheduled = 0, deadLettered = 0;
        int leasesRecovered = claimed.Count(x => x.RecoveredLease);

        // Phase 2: Process each claimed event with payload integrity check & tenant-isolated connection lookup
        foreach (var (eventId, _) in claimed)
        {
            var outcome = await _db.ExecuteWithOutboxEventLockAsync(eventId, async () =>
            {
                var ev = await _db.IntegrationOutboxEvents
                    .Include(e => e.IntegrationConnection)
                    .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
                if (ev == null || ev.Status != IntegrationOutboxStatus.Processing || ev.LeaseOwner != workerId)
                    return IntegrationOutboxStatus.Processing;

                var stepNow = DateTime.UtcNow;

                // Integrity verification before dispatch
                if (!ev.VerifyPayloadIntegrity())
                {
                    ev.MarkDeadLettered(stepNow, "PAYLOAD_INTEGRITY_MISMATCH", "Stored payload JSON failed SHA-256 integrity verification.");
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.IntegrityMismatch,
                        ev.AttemptCount, workerId: workerId, errorCode: "PAYLOAD_INTEGRITY_MISMATCH",
                        details: "SHA-256 mismatch detected prior to dispatch; transitioned to DeadLettered.",
                        occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    return IntegrationOutboxStatus.DeadLettered;
                }

                // Tenant isolation invariant during background processing
                if (ev.IntegrationConnection == null ||
                    (ev.ClientId.HasValue && ev.IntegrationConnection.ClientId.HasValue && ev.ClientId.Value != ev.IntegrationConnection.ClientId.Value))
                {
                    ev.MarkDeadLettered(stepNow, "TENANT_SCOPE_MISMATCH", "Outbox event tenant scope does not match integration connection.");
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.DeadLettered,
                        ev.AttemptCount, workerId: workerId, errorCode: "TENANT_SCOPE_MISMATCH",
                        details: "Background worker rejected cross-tenant connection mismatch.",
                        occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    return IntegrationOutboxStatus.DeadLettered;
                }

                IntegrationDispatchResult dispatchResult;
                try
                {
                    dispatchResult = await _dispatcher.DispatchAsync(ev.IntegrationConnection, ev, cancellationToken);
                }
                catch (Exception ex)
                {
                    dispatchResult = new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: true,
                        ErrorCode: "DISPATCH_EXCEPTION",
                        RedactedMessage: SandboxIntegrationEventDispatcher.RedactDiagnosticError(ex.Message));
                }

                if (dispatchResult.IsSuccess)
                {
                    ev.MarkSucceeded(stepNow);
                    _db.IntegrationOutboxAuditLogs.Add(IntegrationOutboxAuditLog.Create(
                        ev.Id, ev.IntegrationConnectionId, IntegrationOutboxAuditAction.Succeeded,
                        ev.AttemptCount, workerId: workerId, details: "Dispatched successfully.", occurredAtUtc: stepNow));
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
                return ev.Status;
            }, cancellationToken);

            if (outcome == IntegrationOutboxStatus.Succeeded) succeeded++;
            else if (outcome == IntegrationOutboxStatus.FailedRetryable) retryScheduled++;
            else if (outcome == IntegrationOutboxStatus.DeadLettered) deadLettered++;
        }

        return new IntegrationOutboxSweepResult(claimed.Count, succeeded, retryScheduled, deadLettered, leasesRecovered);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private async Task ValidateScopeReferencesAsync(
        string? countryCode,
        Guid? facilityId,
        Guid? clientId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var norm = countryCode.Trim().ToUpperInvariant();
            if (norm.Length != 2)
                throw new ValidationException(nameof(countryCode), "CountryCode must be a 2-letter ISO-3166 alpha-2 code.");
        }

        if (facilityId.HasValue)
        {
            var facExists = await _db.Facilities.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(f => f.Id == facilityId.Value && !f.IsDeleted, cancellationToken);
            if (!facExists)
                throw new EntityNotFoundException("Facility", facilityId.Value);
        }

        if (clientId.HasValue)
        {
            var cliExists = await _db.Clients.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(c => c.Id == clientId.Value && !c.IsDeleted, cancellationToken);
            if (!cliExists)
                throw new EntityNotFoundException("Client", clientId.Value);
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
                    $"Active external code mapping conflict in namespace '{@namespace}' for internal='{internalCode}' / external='{externalCode}' during overlapping effective window.",
                    "EXTERNAL_MAPPING_AMBIGUOUS");
            }
        }
    }

    private static IntegrationConnectionDto ToDto(IntegrationConnection c) => new(
        c.Id, c.ConnectionCode, c.Name, c.Category, c.ProviderCode, c.Environment, c.AuthType,
        c.CountryCode, c.FacilityId, c.ClientId, c.BaseEndpointUrl, c.CapabilitiesJson,
        c.ConfigurationJson, c.TimeoutSeconds, c.MaxRetryAttempts, c.BaseBackoffSeconds,
        c.Status, c.IsActive, c.ConfigRevision, c.Notes, c.CreatedAt, c.UpdatedAt);

    private static ExternalCodeMappingDto ToDto(ExternalCodeMapping m) => new(
        m.Id, m.IntegrationConnectionId, m.Namespace, m.InternalEntityType, m.InternalCode,
        m.ExternalCode, m.Direction, m.EffectiveFromUtc, m.EffectiveToUtc, m.Status,
        m.IsActive, m.ConfigRevision, m.Notes);

    private static IntegrationOutboxEventDto ToDto(IntegrationOutboxEvent e, string? connCode) => new(
        e.Id, e.IntegrationConnectionId, connCode, e.ClientId, e.FacilityId, e.EventKey,
        e.IdempotencyKey, e.EventType, e.PayloadVersion, e.PayloadHashSha256, e.Status,
        e.AttemptCount, e.MaxAttempts, e.NextAttemptAtUtc, e.LeaseOwner, e.LeaseExpiresAtUtc,
        e.LastErrorCode, e.LastErrorMessage, e.ProcessedAtUtc, e.DeadLetteredAtUtc,
        e.ReplayCount, e.LastReplayIdempotencyKey, e.ConfigRevision, e.CreatedAt);
}
