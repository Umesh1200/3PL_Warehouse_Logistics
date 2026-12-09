using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

public sealed class CredentialVaultService : ICredentialVaultService
{
    private readonly IApplicationDbContext _db;
    private readonly ISecretVaultBackend _backend;
    private readonly ICurrentUserContext _currentUser;
    private readonly CredentialVaultOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly IntegrationHubAuthorization? _auth;
    private readonly IServiceScopeFactory? _scopeFactory;

    private static readonly string[] CredManagePerms =
    [
        Permissions.Integrations.CredentialsManage,
        Permissions.Integrations.Manage
    ];

    private static readonly string[] CredRotatePerms =
    [
        Permissions.Integrations.CredentialsRotate,
        Permissions.Integrations.CredentialsManage,
        Permissions.Integrations.Manage
    ];

    public CredentialVaultService(
        IApplicationDbContext db,
        ISecretVaultBackend backend,
        ICurrentUserContext currentUser,
        IOptions<CredentialVaultOptions> options,
        IHostEnvironment environment,
        IntegrationHubAuthorization? auth = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _db = db;
        _backend = backend;
        _currentUser = currentUser;
        _options = options.Value;
        _environment = environment;
        _auth = auth;
        _scopeFactory = scopeFactory;
    }

    public VaultHealthStatusDto GetVaultHealthStatus()
    {
        var (isValid, err) = _options.ValidateForEnvironment(_environment.IsDevelopment());
        var isExternal = _backend.Provider != CredentialVaultProvider.LocalEncryptedDev;
        return new VaultHealthStatusDto(
            ActiveProvider: _backend.Provider,
            EnvironmentName: _environment.EnvironmentName,
            IsProductionCompliant: _backend.IsProductionCompliant && isValid,
            IsExternalKmsConfigured: isExternal && isValid,
            StatusMessage: isValid
                ? (_backend.IsProductionCompliant
                    ? $"Production KMS provider '{_backend.Provider}' configured (call async health check to probe live reachability)."
                    : "Development-only AES-256-GCM local vault active (prohibited in Production).")
                : (err ?? "Credential vault misconfigured."),
            IsOperationallyAvailable: !_backend.IsProductionCompliant && isValid,
            SupportedProductionProviders: CredentialVaultOptions.SupportedProductionProviders);
    }

    public async Task<VaultHealthStatusDto> GetVaultHealthStatusAsync(CancellationToken cancellationToken = default)
    {
        var (isValid, err) = _options.ValidateForEnvironment(_environment.IsDevelopment());
        var isExternal = _backend.Provider != CredentialVaultProvider.LocalEncryptedDev;
        var (isAvailable, probeMessage) = isValid
            ? await _backend.CheckHealthAsync(cancellationToken)
            : (false, err ?? "Credential vault misconfigured.");

        return new VaultHealthStatusDto(
            ActiveProvider: _backend.Provider,
            EnvironmentName: _environment.EnvironmentName,
            IsProductionCompliant: _backend.IsProductionCompliant && isValid,
            IsExternalKmsConfigured: isExternal && isValid,
            StatusMessage: probeMessage,
            IsOperationallyAvailable: isValid && isAvailable,
            SupportedProductionProviders: CredentialVaultOptions.SupportedProductionProviders);
    }

    public async Task<IReadOnlyList<CredentialHealthCheckResultDto>> CheckConnectionCredentialsHealthAsync(
        Guid connectionId,
        CancellationToken cancellationToken = default)
    {
        var conn = await _db.IntegrationConnections
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

        var creds = await _db.VaultedCredentials
            .AsNoTracking()
            .Where(v => v.IntegrationConnectionId == connectionId &&
                        !v.IsDeleted &&
                        (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap))
            .OrderBy(v => v.CredentialName)
            .ThenByDescending(v => v.SecretVersion)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var results = new List<CredentialHealthCheckResultDto>(creds.Count);

        foreach (var cred in creds)
        {
            var isExpired = cred.IsExpired(now);
            bool backendAvailable = false;
            string diagCode;

            if (isExpired)
            {
                diagCode = "CREDENTIAL_EXPIRED";
            }
            else
            {
                try
                {
                    var plaintext = await _backend.RetrieveSecretAsync(cred.OpaqueSecretReference, cancellationToken);
                    backendAvailable = !string.IsNullOrEmpty(plaintext);
                    diagCode = backendAvailable ? "HEALTHY" : "VAULT_SECRET_UNAVAILABLE";
                }
                catch (Exception)
                {
                    backendAvailable = false;
                    diagCode = "VAULT_BACKEND_ERROR";
                }
            }

            results.Add(new CredentialHealthCheckResultDto(
                cred.Id,
                cred.CredentialName,
                cred.Slot,
                cred.SecretVersion,
                cred.Status,
                backendAvailable,
                isExpired,
                diagCode));

            _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                connectionId,
                cred.Id,
                conn.ClientId,
                conn.FacilityId,
                SecretAccessAction.HealthCheck,
                cred.SecretVersion,
                _currentUser.UserId,
                _currentUser.UserType?.ToString(),
                backendAvailable && !isExpired ? "Success" : "Failed",
                $"Credential health check for '{cred.CredentialName}' v{cred.SecretVersion}: {diagCode}.",
                occurredAtUtc: now));
        }

        if (creds.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        return results;
    }

    public async Task<IReadOnlyList<VaultedCredentialDto>> GetCredentialsAsync(
        Guid connectionId,
        CancellationToken cancellationToken = default)
    {
        var items = await _db.VaultedCredentials
            .AsNoTracking()
            .Where(v => v.IntegrationConnectionId == connectionId && !v.IsDeleted)
            .OrderBy(v => v.CredentialName)
            .ThenByDescending(v => v.SecretVersion)
            .ToListAsync(cancellationToken);

        return items.Select(ToDto).ToList();
    }

    public async Task<VaultedCredentialDto?> GetCredentialByIdAsync(
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        var item = await _db.VaultedCredentials
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == credentialId && !v.IsDeleted, cancellationToken);
        return item == null ? null : ToDto(item);
    }

    public async Task<VaultedCredentialDto> StoreCredentialAsync(
        Guid connectionId,
        StoreVaultedCredentialRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CredentialName))
            throw new ValidationException(nameof(request.CredentialName), "CredentialName is required.");
        if (string.IsNullOrWhiteSpace(request.PlaintextSecret) || request.PlaintextSecret.Trim().Length < 8)
            throw new ValidationException(nameof(request.PlaintextSecret), "Secret value must be at least 8 characters.");

        var trimmedSecret = request.PlaintextSecret.Trim();
        var normName = request.CredentialName.Trim().ToUpperInvariant();
        var operationId = Guid.NewGuid();
        var callerOwnedOuterTx = _db.HasActiveTransaction;
        string? stagedOpaqueRef = null;

        try
        {
            return await _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
            {
                await RevalidateCallerInLockIfApplicableAsync(connectionId, CredManagePerms, isWrite: true, "vaulted credential", cancellationToken);

                var conn = await _db.IntegrationConnections
                    .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

                if (conn.Status == IntegrationConnectionStatus.Retired)
                    throw new InvalidDomainStateException($"Cannot store credentials on retired connection '{conn.ConnectionCode}'.");

                var now = DateTime.UtcNow;
                if (request.ExpiresAtUtc.HasValue && request.ExpiresAtUtc.Value <= now)
                    throw new ValidationException(nameof(request.ExpiresAtUtc), "ExpiresAtUtc must be in the future.");

                var existingActive = await _db.VaultedCredentials
                    .AnyAsync(v => v.IntegrationConnectionId == connectionId &&
                                   v.CredentialName == normName &&
                                   !v.IsDeleted &&
                                   v.Slot == CredentialSecretSlot.Primary &&
                                   v.Status == VaultedCredentialStatus.Active,
                        cancellationToken);

                if (existingActive)
                    throw new ConcurrencyException($"An active primary credential '{normName}' already exists on connection '{conn.ConnectionCode}'. Use Rotate instead.");

                var maxVer = await _db.VaultedCredentials
                    .Where(v => v.IntegrationConnectionId == connectionId && v.CredentialName == normName)
                    .Select(v => (int?)v.SecretVersion)
                    .MaxAsync(cancellationToken) ?? 0;

                var nextVer = maxVer + 1;
                // C01 #8 & C01-R01: Collision-resistant immutable vault path + durable pre-write staging intent
                var logicalKey = $"conn/{conn.Id:N}/{normName}/v{nextVer}/{operationId:N}";
                if (stagedOpaqueRef == null)
                {
                    var predictedRef = _backend.PredictOpaqueReference(logicalKey);
                    if (!string.IsNullOrWhiteSpace(predictedRef))
                    {
                        await PersistCleanupObligationIndependentAsync(
                            operationId, connectionId, null, predictedRef,
                            "Pre-write staged secret intent (in-flight grace window)",
                            now.AddSeconds(Math.Max(5, _options.StagingReconciliationGraceSeconds)),
                            cancellationToken);
                    }

                    stagedOpaqueRef = await _backend.StoreSecretAsync(logicalKey, trimmedSecret, cancellationToken);

                    if (!string.Equals(stagedOpaqueRef, predictedRef, StringComparison.Ordinal))
                    {
                        await PersistCleanupObligationIndependentAsync(
                            operationId, connectionId, null, stagedOpaqueRef,
                            "Staged secret pending commit (in-flight grace window)",
                            now.AddSeconds(Math.Max(5, _options.StagingReconciliationGraceSeconds)),
                            cancellationToken);
                    }
                }
                var masked = VaultedCredential.BuildMaskedPreview(trimmedSecret);

                var entity = VaultedCredential.Create(
                    connectionId,
                    normName,
                    nextVer,
                    _backend.Provider,
                    stagedOpaqueRef,
                    masked,
                    now,
                    request.ExpiresAtUtc,
                    operationId);

                _db.VaultedCredentials.Add(entity);
                _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                    connectionId,
                    entity.Id,
                    conn.ClientId,
                    conn.FacilityId,
                    SecretAccessAction.Created,
                    entity.SecretVersion,
                    _currentUser.UserId,
                    _currentUser.UserType?.ToString(),
                    "Success",
                    $"Stored credential '{normName}' v{entity.SecretVersion} ({masked}) via {_backend.Provider} (op={operationId:N}).",
                    occurredAtUtc: now));

                await _db.SaveChangesAsync(cancellationToken);
                return ToDto(entity);
            }, cancellationToken);
        }
        catch
        {
            // C01 #2 & #3: Reconcile ambiguous commit outcome with independent DB read before cleaning up staged secret!
            if (!string.IsNullOrEmpty(stagedOpaqueRef))
            {
                await ReconcileFailedStagingAsync(connectionId, operationId, stagedOpaqueRef, callerOwnedOuterTx, cancellationToken);
            }
            throw;
        }
    }

    public async Task<VaultedCredentialDto> RotateCredentialAsync(
        Guid connectionId,
        RotateVaultedCredentialRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CredentialName))
            throw new ValidationException(nameof(request.CredentialName), "CredentialName is required.");
        if (string.IsNullOrWhiteSpace(request.NewPlaintextSecret) || request.NewPlaintextSecret.Trim().Length < 8)
            throw new ValidationException(nameof(request.NewPlaintextSecret), "New secret value must be at least 8 characters.");
        if (request.OverlapWindowHours is < 0 or > 168)
            throw new ValidationException(nameof(request.OverlapWindowHours), "OverlapWindowHours must be between 0 and 168.");

        var trimmedNewSecret = request.NewPlaintextSecret.Trim();
        var normName = request.CredentialName.Trim().ToUpperInvariant();
        var operationId = Guid.NewGuid();
        var callerOwnedOuterTx = _db.HasActiveTransaction;
        string? stagedOpaqueRef = null;
        var hasCleanupObligations = false;

        VaultedCredentialDto result;
        try
        {
            result = await _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
            {
                hasCleanupObligations = false;
                await RevalidateCallerInLockIfApplicableAsync(connectionId, CredRotatePerms, isWrite: true, "vaulted credential rotation", cancellationToken);

                var conn = await _db.IntegrationConnections
                    .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

                if (conn.Status == IntegrationConnectionStatus.Retired)
                    throw new InvalidDomainStateException($"Cannot rotate credentials on retired connection '{conn.ConnectionCode}'.");

                var now = DateTime.UtcNow;
                if (request.ExpiresAtUtc.HasValue && request.ExpiresAtUtc.Value <= now)
                    throw new ValidationException(nameof(request.ExpiresAtUtc), "ExpiresAtUtc must be in the future.");

                var existingVersions = await _db.VaultedCredentials
                    .Where(v => v.IntegrationConnectionId == connectionId &&
                                v.CredentialName == normName &&
                                !v.IsDeleted)
                    .OrderByDescending(v => v.SecretVersion)
                    .ToListAsync(cancellationToken);

                var nextVer = (existingVersions.FirstOrDefault()?.SecretVersion ?? 0) + 1;
                // C01 #8 & C01-R01: Collision-resistant immutable vault path + durable pre-write staging intent
                var logicalKey = $"conn/{conn.Id:N}/{normName}/v{nextVer}/{operationId:N}";

                // C01/R03: Stage replacement secret FIRST — never destroy existing usable secret before replacement is safely stored!
                if (stagedOpaqueRef == null)
                {
                    var predictedRef = _backend.PredictOpaqueReference(logicalKey);
                    if (!string.IsNullOrWhiteSpace(predictedRef))
                    {
                        await PersistCleanupObligationIndependentAsync(
                            operationId, connectionId, null, predictedRef,
                            "Pre-write staged rotation secret intent (in-flight grace window)",
                            now.AddSeconds(Math.Max(5, _options.StagingReconciliationGraceSeconds)),
                            cancellationToken);
                    }

                    stagedOpaqueRef = await _backend.StoreSecretAsync(logicalKey, trimmedNewSecret, cancellationToken);

                    if (!string.Equals(stagedOpaqueRef, predictedRef, StringComparison.Ordinal))
                    {
                        await PersistCleanupObligationIndependentAsync(
                            operationId, connectionId, null, stagedOpaqueRef,
                            "Staged rotation secret pending commit (in-flight grace window)",
                            now.AddSeconds(Math.Max(5, _options.StagingReconciliationGraceSeconds)),
                            cancellationToken);
                    }
                }
                var masked = VaultedCredential.BuildMaskedPreview(trimmedNewSecret);

                // Expire any prior Secondary overlap slot before demoting current Primary (keeps <= 1 Secondary invariant)
                var hasExistingMutations = false;
                foreach (var sec in existingVersions.Where(v => v.Slot == CredentialSecretSlot.Secondary && v.Status == VaultedCredentialStatus.RotatingOverlap))
                {
                    sec.MarkExpired();
                    _db.VaultSecretCleanupObligations.Add(VaultSecretCleanupObligation.Create(
                        operationId, connectionId, sec.Id, sec.OpaqueSecretReference,
                        $"Superseded secondary overlap v{sec.SecretVersion} expired during rotation", now));
                    hasCleanupObligations = true;
                    hasExistingMutations = true;
                }

                if (hasExistingMutations)
                {
                    await _db.SaveChangesAsync(cancellationToken);
                }

                var currentPrimary = existingVersions.FirstOrDefault(v => v.Slot == CredentialSecretSlot.Primary && v.Status == VaultedCredentialStatus.Active);
                if (currentPrimary != null)
                {
                    if (request.OverlapWindowHours > 0)
                    {
                        currentPrimary.DemoteToSecondaryOverlap(now.AddHours(request.OverlapWindowHours));
                    }
                    else
                    {
                        currentPrimary.Revoke(now, "Replaced with zero-overlap rotation");
                        // C01 #4 & #5: Persist durable cleanup obligation inside the same DB transaction!
                        _db.VaultSecretCleanupObligations.Add(VaultSecretCleanupObligation.Create(
                            operationId, connectionId, currentPrimary.Id, currentPrimary.OpaqueSecretReference,
                            $"Zero-overlap rotation replaced v{currentPrimary.SecretVersion}", now));
                        hasCleanupObligations = true;
                    }

                    // Flush Primary demotion/revocation inside the open transaction BEFORE inserting the new Primary
                    await _db.SaveChangesAsync(cancellationToken);
                }

                var nextCred = VaultedCredential.Create(
                    connectionId,
                    normName,
                    nextVer,
                    _backend.Provider,
                    stagedOpaqueRef,
                    masked,
                    now,
                    request.ExpiresAtUtc,
                    operationId);

                var safeReason = IntegrationSecretRedactor.Redact(request.Reason, [trimmedNewSecret], maxLength: 200);

                _db.VaultedCredentials.Add(nextCred);
                _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                    connectionId,
                    nextCred.Id,
                    conn.ClientId,
                    conn.FacilityId,
                    SecretAccessAction.Rotated,
                    nextCred.SecretVersion,
                    _currentUser.UserId,
                    _currentUser.UserType?.ToString(),
                    "Success",
                    $"Rotated credential '{normName}' to v{nextCred.SecretVersion} ({masked}); overlap={request.OverlapWindowHours}h (op={operationId:N})" +
                    (string.IsNullOrWhiteSpace(safeReason) ? "." : $"; reason={safeReason}."),
                    occurredAtUtc: now));

                await _db.SaveChangesAsync(cancellationToken);
                return ToDto(nextCred);
            }, cancellationToken);
        }
        catch
        {
            // C01 #2 & #3: Reconcile ambiguous commit outcome with independent DB read before cleaning up staged secret!
            if (!string.IsNullOrEmpty(stagedOpaqueRef))
            {
                await ReconcileFailedStagingAsync(connectionId, operationId, stagedOpaqueRef, callerOwnedOuterTx, cancellationToken);
            }
            throw;
        }

        // C01 #4: ONLY drain durable cleanup obligations immediately when we owned & committed the transaction!
        // If caller owns an uncommitted outer transaction, obligations wait until the outer transaction commits.
        if (hasCleanupObligations && !callerOwnedOuterTx)
        {
            await TryDrainCleanupObligationsQuietlyAsync(cancellationToken);
        }

        return result;
    }

    public Task<VaultedCredentialDto> PromoteSecondaryToPrimaryAsync(
        Guid connectionId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(connectionId, CredRotatePerms, isWrite: true, "vaulted credential promotion", cancellationToken);

            var conn = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            if (conn.Status == IntegrationConnectionStatus.Retired)
                throw new InvalidDomainStateException($"Cannot promote credentials on retired connection '{conn.ConnectionCode}'.");

            var target = await _db.VaultedCredentials
                .FirstOrDefaultAsync(v => v.Id == credentialId && v.IntegrationConnectionId == connectionId && !v.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VaultedCredential), credentialId);

            var now = DateTime.UtcNow;
            if (target.Status == VaultedCredentialStatus.Revoked || target.IsExpired(now))
                throw new InvalidDomainStateException($"Revoked or expired credential '{target.CredentialName}' v{target.SecretVersion} cannot be promoted.");

            if (target.Slot != CredentialSecretSlot.Secondary || target.Status != VaultedCredentialStatus.RotatingOverlap)
                throw new InvalidDomainStateException($"Only an active RotatingOverlap Secondary credential can be promoted (current slot={target.Slot}, status={target.Status}).");

            var backendCheck = await _backend.RetrieveSecretAsync(target.OpaqueSecretReference, cancellationToken);
            if (string.IsNullOrEmpty(backendCheck))
                throw new DomainException("Target secondary credential is unavailable in the vault backend and cannot be promoted.", "VAULT_SECRET_UNAVAILABLE");

            var otherPrimaries = await _db.VaultedCredentials
                .Where(v => v.IntegrationConnectionId == connectionId &&
                            v.CredentialName == target.CredentialName &&
                            v.Id != target.Id &&
                            v.Slot == CredentialSecretSlot.Primary &&
                            v.Status == VaultedCredentialStatus.Active &&
                            !v.IsDeleted)
                .ToListAsync(cancellationToken);

            var otherSecondaries = await _db.VaultedCredentials
                .Where(v => v.IntegrationConnectionId == connectionId &&
                            v.CredentialName == target.CredentialName &&
                            v.Id != target.Id &&
                            v.Slot == CredentialSecretSlot.Secondary &&
                            v.Status == VaultedCredentialStatus.RotatingOverlap &&
                            !v.IsDeleted)
                .ToListAsync(cancellationToken);

            foreach (var s in otherSecondaries)
            {
                s.MarkExpired();
            }

            foreach (var p in otherPrimaries)
            {
                p.MarkExpired();
            }
            await _db.SaveChangesAsync(cancellationToken);

            target.PromoteToPrimary(now);
            foreach (var p in otherPrimaries)
            {
                p.DemoteToSecondaryOverlap(now.AddHours(_options.DefaultOverlapWindowHours));
            }

            _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                connectionId,
                target.Id,
                conn.ClientId,
                conn.FacilityId,
                SecretAccessAction.Promoted,
                target.SecretVersion,
                _currentUser.UserId,
                _currentUser.UserType?.ToString(),
                "Success",
                $"Promoted credential '{target.CredentialName}' v{target.SecretVersion} to Primary.",
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(target);
        }, cancellationToken);
    }

    public async Task<VaultedCredentialDto> RevokeCredentialAsync(
        Guid connectionId,
        Guid credentialId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid();
        var callerOwnedOuterTx = _db.HasActiveTransaction;

        var dto = await _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            await RevalidateCallerInLockIfApplicableAsync(connectionId, CredManagePerms, isWrite: true, "vaulted credential revocation", cancellationToken);

            var conn = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            var target = await _db.VaultedCredentials
                .FirstOrDefaultAsync(v => v.Id == credentialId && v.IntegrationConnectionId == connectionId && !v.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VaultedCredential), credentialId);

            var now = DateTime.UtcNow;
            var safeReason = IntegrationSecretRedactor.Redact(reason, maxLength: 300);
            target.Revoke(now, string.IsNullOrWhiteSpace(safeReason) ? "Revoked by administrator" : safeReason);

            // C01 #4 & #5: Persist durable cleanup obligation inside the same DB transaction
            _db.VaultSecretCleanupObligations.Add(VaultSecretCleanupObligation.Create(
                operationId, connectionId, target.Id, target.OpaqueSecretReference,
                string.IsNullOrWhiteSpace(safeReason) ? "Revoked by administrator" : safeReason, now));

            _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                connectionId,
                target.Id,
                conn.ClientId,
                conn.FacilityId,
                SecretAccessAction.Revoked,
                target.SecretVersion,
                _currentUser.UserId,
                _currentUser.UserType?.ToString(),
                "Success",
                $"Revoked credential '{target.CredentialName}' v{target.SecretVersion} ({target.MaskedPreview}).",
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(target);
        }, cancellationToken);

        // C01 #4: Only execute external vault destruction immediately if our transaction committed (not nested inside caller-owned outer tx)
        if (!callerOwnedOuterTx)
        {
            await TryDrainCleanupObligationsQuietlyAsync(cancellationToken);
        }

        return dto;
    }

    public async Task<VaultCleanupSweepResult> ProcessPendingCleanupObligationsAsync(
        int batchSize = 50,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var limit = Math.Clamp(batchSize, 1, 200);

        // T01 & T01-R01: Recover historical superseded/revoked obligations (VaultedCredentialId != null) that were
        // previously skipped solely due to shared OperationId. Exclude currently protected exact references BEFORE
        // applying Take(limit) so protected entries never starve later stale obligations, with stable Id tie-breaker.
        var candidateSkippedIds = await _db.VaultSecretCleanupObligations
            .AsNoTracking()
            .Where(o => o.Status == VaultCleanupStatus.SkippedCommittedReference &&
                        o.VaultedCredentialId != null &&
                        !_db.VaultedCredentials.Any(v =>
                            !v.IsDeleted &&
                            v.OpaqueSecretReference == o.OpaqueSecretReference &&
                            (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap)))
            .OrderBy(o => o.IntegrationConnectionId)
            .ThenBy(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .Take(limit)
            .Select(o => new { o.Id, o.IntegrationConnectionId, o.OpaqueSecretReference })
            .ToListAsync(cancellationToken);

        foreach (var sk in candidateSkippedIds)
        {
            await _db.ExecuteWithIntegrationConnectionLockAsync(sk.IntegrationConnectionId, async () =>
            {
                if (_db is DbContext efDb) efDb.ChangeTracker.Clear();
                var ob = await _db.VaultSecretCleanupObligations.FirstOrDefaultAsync(o => o.Id == sk.Id, cancellationToken);
                if (ob == null || ob.Status != VaultCleanupStatus.SkippedCommittedReference || !ob.VaultedCredentialId.HasValue)
                    return 0;

                var exactRefActive = await _db.VaultedCredentials.AsNoTracking()
                    .AnyAsync(v => !v.IsDeleted &&
                                   v.OpaqueSecretReference == ob.OpaqueSecretReference &&
                                   (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap),
                        cancellationToken);
                if (!exactRefActive)
                {
                    ob.RequeueForExactReferenceVerification(now);
                    await _db.SaveChangesAsync(cancellationToken);
                }
                return 0;
            }, cancellationToken);
        }

        // T02: Fetch candidate obligations ordered deterministically by IntegrationConnectionId to prevent lock-order deadlocks
        var candidates = await _db.VaultSecretCleanupObligations
            .AsNoTracking()
            .Where(o => (o.Status == VaultCleanupStatus.Pending || o.Status == VaultCleanupStatus.FailedRetryable)
                        && o.NextAttemptAtUtc <= now)
            .OrderBy(o => o.IntegrationConnectionId)
            .ThenBy(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .Take(limit)
            .Select(o => new { o.Id, o.IntegrationConnectionId })
            .ToListAsync(cancellationToken);

        int processed = 0, completed = 0, skippedCommitted = 0, failedRetryable = 0;

        foreach (var cand in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // T02: Coordinate cleanup through the SAME authoritative integration-connection lock used by
            // StoreCredentialAsync and RotateCredentialAsync! An open caller-owned outer transaction holds
            // this PostgreSQL lock until COMMIT/ROLLBACK (or crash), so cleanup NEVER treats uncommitted
            // invisible metadata as a failed staging operation and concurrent cleanup workers are serialized.
            var outcome = await _db.ExecuteWithIntegrationConnectionLockAsync(cand.IntegrationConnectionId, async () =>
            {
                if (_db is DbContext efDb)
                {
                    efDb.ChangeTracker.Clear();
                }

                var ob = await _db.VaultSecretCleanupObligations
                    .FirstOrDefaultAsync(o => o.Id == cand.Id, cancellationToken);

                var stepNow = DateTime.UtcNow;
                if (ob == null ||
                    (ob.Status != VaultCleanupStatus.Pending && ob.Status != VaultCleanupStatus.FailedRetryable) ||
                    ob.NextAttemptAtUtc > stepNow)
                {
                    return (VaultCleanupStatus?)null;
                }

                // T01: Exact-reference protection rule:
                // 1) For known revoked/expired/superseded credentials (VaultedCredentialId != null):
                //    protect ONLY by exact OpaqueSecretReference match (NEVER skip merely because a replacement shares OperationId!).
                // 2) For pre-write staged-secret reconciliation (VaultedCredentialId == null):
                //    protect if the exact OpaqueSecretReference is active/overlap OR if the staging OperationId committed
                //    under an actual returned reference (predicted ref differed from returned ref and was never written).
                var exactRefActive = await _db.VaultedCredentials
                    .AsNoTracking()
                    .AnyAsync(v => !v.IsDeleted &&
                                   v.OpaqueSecretReference == ob.OpaqueSecretReference &&
                                   (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap),
                        cancellationToken);

                var committedUnderDifferentActualRef = false;
                if (!exactRefActive && !ob.VaultedCredentialId.HasValue)
                {
                    committedUnderDifferentActualRef = await _db.VaultedCredentials
                        .AsNoTracking()
                        .AnyAsync(v => !v.IsDeleted &&
                                       v.OperationId == ob.OperationId &&
                                       v.OpaqueSecretReference != ob.OpaqueSecretReference &&
                                       (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap),
                            cancellationToken);
                }

                if (exactRefActive || committedUnderDifferentActualRef)
                {
                    var skipReason = exactRefActive
                        ? "Exact reference is still required by active/overlap committed credential metadata."
                        : "Staged operation committed under a distinct actual vault reference; predicted reference skipped.";
                    ob.MarkSkippedCommittedReference(stepNow, skipReason);
                    _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                        ob.IntegrationConnectionId,
                        ob.VaultedCredentialId,
                        null,
                        null,
                        SecretAccessAction.CleanupSkipped,
                        null,
                        _currentUser.UserId,
                        _currentUser.UserType?.ToString(),
                        "Skipped",
                        $"Skipped cleanup for op={ob.OperationId:N}: {skipReason}",
                        occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    return VaultCleanupStatus.SkippedCommittedReference;
                }

                try
                {
                    await _backend.RevokeSecretAsync(ob.OpaqueSecretReference, cancellationToken);
                    ob.MarkCompleted(stepNow);
                    _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                        ob.IntegrationConnectionId,
                        ob.VaultedCredentialId,
                        null,
                        null,
                        SecretAccessAction.CleanupCompleted,
                        null,
                        _currentUser.UserId,
                        _currentUser.UserType?.ToString(),
                        "Success",
                        $"Completed durable vault cleanup for op={ob.OperationId:N} (attempt={ob.AttemptCount}).",
                        occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    return VaultCleanupStatus.Completed;
                }
                catch (Exception ex)
                {
                    var errMsg = $"Vault cleanup failed with {ex.GetType().Name}.";
                    ob.RecordFailure(stepNow, errMsg);
                    _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                        ob.IntegrationConnectionId,
                        ob.VaultedCredentialId,
                        null,
                        null,
                        SecretAccessAction.CleanupFailed,
                        null,
                        _currentUser.UserId,
                        _currentUser.UserType?.ToString(),
                        "Failed",
                        $"Vault cleanup retry scheduled for op={ob.OperationId:N} (attempt={ob.AttemptCount}): {errMsg}",
                        occurredAtUtc: stepNow));
                    await _db.SaveChangesAsync(cancellationToken);
                    return VaultCleanupStatus.FailedRetryable;
                }
            }, cancellationToken);

            if (outcome == null) continue;
            processed++;
            if (outcome == VaultCleanupStatus.Completed) completed++;
            else if (outcome == VaultCleanupStatus.SkippedCommittedReference) skippedCommitted++;
            else if (outcome == VaultCleanupStatus.FailedRetryable) failedRetryable++;
        }

        return new VaultCleanupSweepResult(processed, completed, skippedCommitted, failedRetryable);
    }

    public async Task<IReadOnlyList<ResolvedActiveSecret>> ResolveActiveSecretsForExecutionAsync(
        Guid connectionId,
        string credentialName,
        Guid? expectedClientId = null,
        CancellationToken cancellationToken = default,
        Guid? expectedFacilityId = null,
        bool validateFacilityScope = false,
        IntegrationExecutionScope? executionScope = null)
    {
        var now = DateTime.UtcNow;

        // C02 #1 & #2: Missing execution scope MUST NEVER implicitly grant trusted system access!
        if (executionScope == null)
        {
            await RecordDeniedReadIndependentAsync(connectionId, null, null,
                "Secret resolution rejected: missing explicit IntegrationExecutionScope.", now, cancellationToken);
            throw new ForbiddenException("Explicit IntegrationExecutionScope is required for secret resolution.");
        }

        // C02 & R03: Protect secret resolution under connection lock against concurrent revocation/lifecycle mutation
        return await _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            var conn = await _db.IntegrationConnections
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken);

            if (conn == null)
            {
                await RecordDeniedReadIndependentAsync(connectionId, null, null,
                    $"Secret resolution rejected: connection '{connectionId}' not found or deleted.", now, cancellationToken);
                throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);
            }

            // C02 #2: Enforce explicit authorized execution scope
            if (!executionScope.IsTrustedSystemWorker)
            {
                if (executionScope.AllowedConnectionIds == null || !executionScope.AllowedConnectionIds.Contains(connectionId))
                {
                    await RecordDeniedReadIndependentAsync(connectionId, conn.ClientId, conn.FacilityId,
                        $"Execution scope denied secret resolution for connection '{conn.ConnectionCode}'.", now, cancellationToken);
                    throw new ForbiddenException("Execution scope denied: connection is outside authorized scope.");
                }
            }

            // C02 #6: Reject suspended, retired, or draft connections from executing with secrets
            if (conn.Status != IntegrationConnectionStatus.Active || !conn.IsActive)
            {
                await RecordDeniedReadIndependentAsync(connectionId, conn.ClientId, conn.FacilityId,
                    $"Secret resolution denied: connection '{conn.ConnectionCode}' status is '{conn.Status}'.", now, cancellationToken);
                throw new InvalidDomainStateException($"Cannot resolve execution secrets for non-active connection '{conn.ConnectionCode}' (status: '{conn.Status}').");
            }

            // C02 #4: Exact nullable ClientId check (catches null vs non-null mismatches in BOTH directions!)
            var checkClientScope = expectedClientId.HasValue || executionScope.ExpectedClientId.HasValue || executionScope.ValidateClientScope;
            var effectiveExpectedClient = expectedClientId ?? executionScope.ExpectedClientId;
            if (checkClientScope && conn.ClientId != effectiveExpectedClient)
            {
                await RecordDeniedReadIndependentAsync(connectionId, conn.ClientId, conn.FacilityId,
                    $"Cross-tenant secret resolution rejected for connection '{conn.ConnectionCode}' (client scope mismatch).", now, cancellationToken);
                throw new ForbiddenException("Tenant-scoped credential resolution denied: client scope mismatch.");
            }

            // C02 #4: Exact nullable FacilityId check (catches null vs non-null mismatches in BOTH directions!)
            var checkFacilityScope = validateFacilityScope || expectedFacilityId.HasValue || executionScope.ExpectedFacilityId.HasValue || executionScope.ValidateFacilityScope;
            var effectiveExpectedFacility = expectedFacilityId ?? executionScope.ExpectedFacilityId;
            if (checkFacilityScope && conn.FacilityId != effectiveExpectedFacility)
            {
                await RecordDeniedReadIndependentAsync(connectionId, conn.ClientId, conn.FacilityId,
                    $"Cross-facility secret resolution rejected for connection '{conn.ConnectionCode}' (facility scope mismatch).", now, cancellationToken);
                throw new ForbiddenException("Facility-scoped credential resolution denied: facility scope mismatch.");
            }

            var normName = credentialName.Trim().ToUpperInvariant();
            var candidates = await _db.VaultedCredentials
                .Where(v => v.IntegrationConnectionId == connectionId &&
                            v.CredentialName == normName &&
                            !v.IsDeleted &&
                            (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap))
                .OrderBy(v => v.Slot == CredentialSecretSlot.Primary ? 0 : 1)
                .ThenByDescending(v => v.SecretVersion)
                .ToListAsync(cancellationToken);

            var resolved = new List<ResolvedActiveSecret>();
            var auditAdded = false;

            foreach (var cred in candidates)
            {
                if (!cred.IsUsableForAuthentication(now))
                {
                    if (cred.IsExpired(now) && cred.Status != VaultedCredentialStatus.Expired)
                    {
                        cred.MarkExpired();
                    }

                    _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                        connectionId,
                        cred.Id,
                        conn.ClientId,
                        conn.FacilityId,
                        SecretAccessAction.Read,
                        cred.SecretVersion,
                        _currentUser.UserId,
                        _currentUser.UserType?.ToString(),
                        "Failed",
                        $"Skipped expired/ineligible {cred.Slot} secret '{cred.CredentialName}' v{cred.SecretVersion}.",
                        occurredAtUtc: now));
                    auditAdded = true;
                    continue;
                }

                string? plaintext;
                try
                {
                    plaintext = await _backend.RetrieveSecretAsync(cred.OpaqueSecretReference, cancellationToken);
                }
                catch (Exception)
                {
                    _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                        connectionId,
                        cred.Id,
                        conn.ClientId,
                        conn.FacilityId,
                        SecretAccessAction.Read,
                        cred.SecretVersion,
                        _currentUser.UserId,
                        _currentUser.UserType?.ToString(),
                        "Failed",
                        $"Vault backend read error for {cred.Slot} secret '{cred.CredentialName}' v{cred.SecretVersion}.",
                        occurredAtUtc: now));
                    auditAdded = true;
                    continue;
                }

                if (string.IsNullOrEmpty(plaintext))
                {
                    _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                        connectionId,
                        cred.Id,
                        conn.ClientId,
                        conn.FacilityId,
                        SecretAccessAction.Read,
                        cred.SecretVersion,
                        _currentUser.UserId,
                        _currentUser.UserType?.ToString(),
                        "Failed",
                        $"VAULT_SECRET_UNAVAILABLE: Backend secret missing for {cred.Slot} '{cred.CredentialName}' v{cred.SecretVersion}.",
                        occurredAtUtc: now));
                    auditAdded = true;
                    continue;
                }

                resolved.Add(new ResolvedActiveSecret(
                    cred.Id,
                    cred.CredentialName,
                    cred.Slot,
                    cred.SecretVersion,
                    plaintext,
                    cred.ExpiresAtUtc));

                _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                    connectionId,
                    cred.Id,
                    conn.ClientId,
                    conn.FacilityId,
                    SecretAccessAction.Read,
                    cred.SecretVersion,
                    _currentUser.UserId,
                    _currentUser.UserType?.ToString(),
                    "Success",
                    $"Resolved active {cred.Slot} secret '{cred.CredentialName}' v{cred.SecretVersion} ({cred.MaskedPreview}).",
                    occurredAtUtc: now));
                auditAdded = true;
            }

            if (auditAdded)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }

            return (IReadOnlyList<ResolvedActiveSecret>)resolved;
        }, cancellationToken);
    }

    public async Task<bool> VerifySecretAsync(
        Guid connectionId,
        string credentialName,
        string candidatePlaintext,
        CancellationToken cancellationToken = default,
        IntegrationExecutionScope? executionScope = null)
    {
        if (executionScope == null)
        {
            await RecordDeniedReadIndependentAsync(connectionId, null, null,
                "Secret verification rejected: missing explicit IntegrationExecutionScope.", DateTime.UtcNow, cancellationToken);
            throw new ForbiddenException("Explicit IntegrationExecutionScope is required for secret verification.");
        }

        if (string.IsNullOrEmpty(candidatePlaintext)) return false;

        var activeSecrets = await ResolveActiveSecretsForExecutionAsync(
            connectionId, credentialName, null, cancellationToken, executionScope: executionScope);
        var candidateBytes = Encoding.UTF8.GetBytes(candidatePlaintext.Trim());
        var matched = activeSecrets.FirstOrDefault(s =>
        {
            var targetBytes = Encoding.UTF8.GetBytes(s.PlaintextSecret);
            return targetBytes.Length == candidateBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(targetBytes, candidateBytes);
        });

        var conn = await _db.IntegrationConnections.AsNoTracking()
            .Where(c => c.Id == connectionId)
            .Select(c => new { c.ClientId, c.FacilityId })
            .FirstOrDefaultAsync(cancellationToken);

        _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
            connectionId,
            matched?.VaultedCredentialId,
            conn?.ClientId,
            conn?.FacilityId,
            matched != null ? SecretAccessAction.VerificationSucceeded : SecretAccessAction.VerificationFailed,
            matched?.SecretVersion,
            _currentUser.UserId,
            _currentUser.UserType?.ToString(),
            matched != null ? "Success" : "Failed",
            matched != null
                ? $"Constant-time verification succeeded against {matched.Slot} v{matched.SecretVersion}."
                : $"Constant-time verification failed for credential '{credentialName.Trim().ToUpperInvariant()}'.",
            occurredAtUtc: DateTime.UtcNow));

        await _db.SaveChangesAsync(cancellationToken);
        return matched != null;
    }

    public async Task<IReadOnlyList<SecretAccessAuditLogDto>> GetAuditLogsAsync(
        Guid? connectionId = null,
        Guid? credentialId = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var query = _db.SecretAccessAuditLogs.AsNoTracking().AsQueryable();
        if (connectionId.HasValue) query = query.Where(a => a.IntegrationConnectionId == connectionId.Value);
        if (credentialId.HasValue) query = query.Where(a => a.VaultedCredentialId == credentialId.Value);

        var rows = await query
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(cancellationToken);

        return rows.Select(a => new SecretAccessAuditLogDto(
            a.Id, a.VaultedCredentialId, a.IntegrationConnectionId, a.ClientId, a.FacilityId,
            a.Action, a.SecretVersion, a.ActorUserId, a.ActorUserType, a.CorrelationId,
            a.Outcome, a.Details, a.OccurredAtUtc)).ToList();
    }

    // =========================================================================
    // C01 & C02 Independent Transaction Reconciliation & Durable Audit Helpers
    // =========================================================================

    private async Task ReconcileFailedStagingAsync(
        Guid connectionId,
        Guid operationId,
        string stagedOpaqueRef,
        bool callerOwnedOuterTx,
        CancellationToken cancellationToken)
    {
        try
        {
            // C01 #2 & #3: Authoritative independent DB read to distinguish true rollback from ambiguous lost-ack commit!
            var committedAndActive = await IsReferenceCommittedAndActiveIndependentAsync(stagedOpaqueRef, operationId, cancellationToken);
            if (committedAndActive)
            {
                // Commit actually succeeded — NEVER destroy the committed active secret!
                return;
            }

            // Transaction did NOT commit: record or expedite durable cleanup obligation in an independent transaction
            var now = DateTime.UtcNow;
            await PersistCleanupObligationIndependentAsync(
                operationId, connectionId, null, stagedOpaqueRef,
                "Rolled-back credential staging cleanup obligation",
                expediteToUtc: callerOwnedOuterTx ? now.AddSeconds(Math.Max(5, _options.StagingReconciliationGraceSeconds)) : now,
                cancellationToken);

            // If we are not nested in an outer transaction, attempt immediate durable cleanup now
            if (!callerOwnedOuterTx)
            {
                await TryDrainCleanupObligationsQuietlyAsync(cancellationToken);
            }
        }
        catch
        {
            // Best-effort reconciliation; never mask original exception
        }
    }

    private async Task<bool> IsReferenceCommittedAndActiveIndependentAsync(
        string opaqueSecretReference,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        if (_scopeFactory != null)
        {
            using var scope = _scopeFactory.CreateScope();
            var freshDb = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            return await freshDb.VaultedCredentials
                .AsNoTracking()
                .AnyAsync(v => !v.IsDeleted &&
                               (v.OpaqueSecretReference == opaqueSecretReference || v.OperationId == operationId) &&
                               (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap),
                    cancellationToken);
        }

        return await _db.VaultedCredentials
            .AsNoTracking()
            .AnyAsync(v => !v.IsDeleted &&
                           (v.OpaqueSecretReference == opaqueSecretReference || v.OperationId == operationId) &&
                           (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap),
                cancellationToken);
    }

    private async Task PersistCleanupObligationIndependentAsync(
        Guid operationId,
        Guid connectionId,
        Guid? credentialId,
        string opaqueSecretReference,
        string reason,
        DateTime? expediteToUtc,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var nextAt = expediteToUtc ?? now;
        if (_scopeFactory != null)
        {
            using var scope = _scopeFactory.CreateScope();
            var freshDb = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var existing = await freshDb.VaultSecretCleanupObligations
                .FirstOrDefaultAsync(o => o.OpaqueSecretReference == opaqueSecretReference && o.OperationId == operationId, cancellationToken);
            if (existing == null)
            {
                freshDb.VaultSecretCleanupObligations.Add(VaultSecretCleanupObligation.Create(
                    operationId, connectionId, credentialId, opaqueSecretReference, reason, now, nextAt));
                await freshDb.SaveChangesAsync(cancellationToken);
            }
            else if (nextAt < existing.NextAttemptAtUtc)
            {
                existing.Expedite(nextAt);
                await freshDb.SaveChangesAsync(cancellationToken);
            }
            return;
        }

        var localExisting = await _db.VaultSecretCleanupObligations
            .FirstOrDefaultAsync(o => o.OpaqueSecretReference == opaqueSecretReference && o.OperationId == operationId, cancellationToken);
        if (localExisting == null)
        {
            _db.VaultSecretCleanupObligations.Add(VaultSecretCleanupObligation.Create(
                operationId, connectionId, credentialId, opaqueSecretReference, reason, now, nextAt));
            await _db.SaveChangesAsync(cancellationToken);
        }
        else if (nextAt < localExisting.NextAttemptAtUtc)
        {
            localExisting.Expedite(nextAt);
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task TryDrainCleanupObligationsQuietlyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_scopeFactory != null)
            {
                using var scope = _scopeFactory.CreateScope();
                var freshVault = scope.ServiceProvider.GetRequiredService<ICredentialVaultService>();
                await freshVault.ProcessPendingCleanupObligationsAsync(50, cancellationToken);
            }
            else
            {
                await ProcessPendingCleanupObligationsAsync(50, cancellationToken);
            }
        }
        catch
        {
            // Durable obligations remain persisted in FailedRetryable/Pending for next retry/restart
        }
    }

    private async Task RecordDeniedReadIndependentAsync(
        Guid connectionId,
        Guid? clientId,
        Guid? facilityId,
        string details,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        // C02 #7: Persist denial audit in an independent DB scope/transaction so rollback of the rejected
        // business transaction NEVER erases the denied-access audit record!
        var audit = SecretAccessAuditLog.Create(
            connectionId,
            null,
            clientId,
            facilityId,
            SecretAccessAction.AccessDenied,
            null,
            _currentUser.UserId,
            _currentUser.UserType?.ToString(),
            "Denied",
            details,
            occurredAtUtc: nowUtc);

        if (_scopeFactory != null)
        {
            using var scope = _scopeFactory.CreateScope();
            var freshDb = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            freshDb.SecretAccessAuditLogs.Add(audit);
            await freshDb.SaveChangesAsync(cancellationToken);
            return;
        }

        _db.SecretAccessAuditLogs.Add(audit);
        await _db.SaveChangesAsync(cancellationToken);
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

    private static VaultedCredentialDto ToDto(VaultedCredential v) => new(
        v.Id, v.IntegrationConnectionId, v.CredentialName, v.Slot, v.SecretVersion,
        v.VaultProvider, v.OpaqueSecretReference, v.MaskedPreview, v.Status,
        v.ActivatedAtUtc, v.OverlapExpiresAtUtc, v.ExpiresAtUtc, v.RevokedAtUtc,
        v.RevocationReason, v.ConfigRevision);
}
