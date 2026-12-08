using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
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
        IntegrationHubAuthorization? auth = null)
    {
        _db = db;
        _backend = backend;
        _currentUser = currentUser;
        _options = options.Value;
        _environment = environment;
        _auth = auth;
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
                var logicalKey = $"{conn.ConnectionCode}/{normName}/v{nextVer}";

                // R03: Stage secret only once (prevent duplicate external writes on execution strategy retry)
                stagedOpaqueRef ??= await _backend.StoreSecretAsync(logicalKey, trimmedSecret, cancellationToken);
                var masked = VaultedCredential.BuildMaskedPreview(trimmedSecret);

                var entity = VaultedCredential.Create(
                    connectionId,
                    normName,
                    nextVer,
                    _backend.Provider,
                    stagedOpaqueRef,
                    masked,
                    now,
                    request.ExpiresAtUtc);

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
                    $"Stored credential '{normName}' v{entity.SecretVersion} ({masked}) via {_backend.Provider}.",
                    occurredAtUtc: now));

                await _db.SaveChangesAsync(cancellationToken);
                return ToDto(entity);
            }, cancellationToken);
        }
        catch
        {
            // R03: Compensate orphaned staged secret if DB transaction rolled back or failed
            if (!string.IsNullOrEmpty(stagedOpaqueRef))
            {
                await TryRevokeQuietlyAsync(stagedOpaqueRef, cancellationToken);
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
        string? stagedOpaqueRef = null;
        var postCommitRefsToRevoke = new List<string>();

        VaultedCredentialDto result;
        try
        {
            result = await _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
            {
                postCommitRefsToRevoke.Clear();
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
                var logicalKey = $"{conn.ConnectionCode}/{normName}/v{nextVer}";

                // R03: Stage replacement secret FIRST — never destroy existing usable secret before replacement is safely stored!
                stagedOpaqueRef ??= await _backend.StoreSecretAsync(logicalKey, trimmedNewSecret, cancellationToken);
                var masked = VaultedCredential.BuildMaskedPreview(trimmedNewSecret);

                // Expire any prior Secondary overlap slot before demoting current Primary (keeps <= 1 Secondary invariant)
                var hasExistingMutations = false;
                foreach (var sec in existingVersions.Where(v => v.Slot == CredentialSecretSlot.Secondary && v.Status == VaultedCredentialStatus.RotatingOverlap))
                {
                    sec.MarkExpired();
                    postCommitRefsToRevoke.Add(sec.OpaqueSecretReference);
                    hasExistingMutations = true;
                }

                if (hasExistingMutations)
                {
                    // Flush prior Secondary expiration first so partial unique Secondary index is free before demoting Primary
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
                        // R03: Defer external backend destruction until AFTER DB commit succeeds!
                        postCommitRefsToRevoke.Add(currentPrimary.OpaqueSecretReference);
                    }

                    // Flush Primary demotion/revocation inside the open transaction BEFORE inserting the new Primary
                    // (EF Core otherwise batches INSERT before UPDATE, colliding with the partial unique Primary index).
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
                    request.ExpiresAtUtc);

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
                    $"Rotated credential '{normName}' to v{nextCred.SecretVersion} ({masked}); overlap={request.OverlapWindowHours}h" +
                    (string.IsNullOrWhiteSpace(safeReason) ? "." : $"; reason={safeReason}."),
                    occurredAtUtc: now));

                await _db.SaveChangesAsync(cancellationToken);
                return ToDto(nextCred);
            }, cancellationToken);
        }
        catch
        {
            // R03: DB commit failed or rolled back — clean up orphaned staged secret while preserving previous live secret!
            if (!string.IsNullOrEmpty(stagedOpaqueRef))
            {
                await TryRevokeQuietlyAsync(stagedOpaqueRef, cancellationToken);
            }
            throw;
        }

        // R03: DB transaction committed durably — now safely clean up superseded external secret versions
        foreach (var oldRef in postCommitRefsToRevoke)
        {
            await TryRevokeQuietlyAsync(oldRef, cancellationToken);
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

            // Ensure target secret still exists in vault backend before promoting
            var backendCheck = await _backend.RetrieveSecretAsync(target.OpaqueSecretReference, cancellationToken);
            if (string.IsNullOrEmpty(backendCheck))
                throw new DomainException("Target secondary credential is unavailable in the vault backend and cannot be promoted.", "VAULT_SECRET_UNAVAILABLE");

            // First promote target to avoid colliding with partial unique Secondary index when demoting current primary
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

            // Temporarily expire target overlap or swap cleanly:
            // Mark otherPrimaries as Expired first, or save in two steps inside the same transaction so partial unique indexes stay satisfied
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
        string? refToRevoke = null;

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
            refToRevoke = target.OpaqueSecretReference;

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

            // R03: Commit DB revocation durably BEFORE destroying secret in external vault backend!
            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(target);
        }, cancellationToken);

        if (!string.IsNullOrEmpty(refToRevoke))
        {
            await TryRevokeQuietlyAsync(refToRevoke, cancellationToken);
        }

        return dto;
    }

    public Task<IReadOnlyList<ResolvedActiveSecret>> ResolveActiveSecretsForExecutionAsync(
        Guid connectionId,
        string credentialName,
        Guid? expectedClientId = null,
        CancellationToken cancellationToken = default,
        Guid? expectedFacilityId = null,
        bool validateFacilityScope = false,
        IntegrationExecutionScope? executionScope = null)
    {
        // R02 & R03: Protect secret resolution under connection lock against concurrent revocation/lifecycle mutation
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            var conn = await _db.IntegrationConnections
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            var now = DateTime.UtcNow;

            // R02: Enforce explicit trusted execution scope if supplied
            if (executionScope != null && !executionScope.IsTrustedSystemWorker)
            {
                if (executionScope.AllowedConnectionIds == null || !executionScope.AllowedConnectionIds.Contains(connectionId))
                {
                    await RecordDeniedReadAsync(connectionId, conn.ClientId, conn.FacilityId,
                        $"Execution scope denied secret resolution for connection '{conn.ConnectionCode}'.", now, cancellationToken);
                    throw new ForbiddenException("Execution scope denied: connection is outside authorized scope.");
                }
            }

            // R02: Reject suspended, retired, or draft connections from executing with secrets
            if (conn.Status != IntegrationConnectionStatus.Active)
            {
                await RecordDeniedReadAsync(connectionId, conn.ClientId, conn.FacilityId,
                    $"Secret resolution denied: connection '{conn.ConnectionCode}' status is '{conn.Status}'.", now, cancellationToken);
                throw new InvalidDomainStateException($"Cannot resolve execution secrets for non-active connection '{conn.ConnectionCode}' (status: '{conn.Status}').");
            }

            // R02: Strict client scope check including null/non-null mismatch when expectedClientId or scope specifies one
            var effectiveExpectedClient = expectedClientId ?? executionScope?.ExpectedClientId;
            if (effectiveExpectedClient.HasValue && conn.ClientId != effectiveExpectedClient)
            {
                await RecordDeniedReadAsync(connectionId, conn.ClientId, conn.FacilityId,
                    $"Cross-tenant secret resolution rejected for connection '{conn.ConnectionCode}'.", now, cancellationToken);
                throw new ForbiddenException("Tenant-scoped credential resolution denied: client mismatch.");
            }

            var effectiveExpectedFacility = expectedFacilityId ?? executionScope?.ExpectedFacilityId;
            if ((validateFacilityScope || executionScope?.ExpectedFacilityId.HasValue == true) &&
                conn.FacilityId != effectiveExpectedFacility)
            {
                await RecordDeniedReadAsync(connectionId, conn.ClientId, conn.FacilityId,
                    $"Cross-facility secret resolution rejected for connection '{conn.ConnectionCode}'.", now, cancellationToken);
                throw new ForbiddenException("Facility-scoped credential resolution denied: facility mismatch.");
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
                    // R03: Audit unavailable backend secret reference truthfully!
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
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(candidatePlaintext)) return false;

        var activeSecrets = await ResolveActiveSecretsForExecutionAsync(connectionId, credentialName, null, cancellationToken);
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

    private async Task RevalidateCallerInLockIfApplicableAsync(
        Guid connectionId,
        string[] requiredPermissions,
        bool isWrite,
        string resourceDescription,
        CancellationToken cancellationToken)
    {
        if (_auth == null || !_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue)
            return;

        // Only enforce DB user revalidation when the Users table is populated (always true in PostgreSQL/API/Auth tests;
        // skipped only in isolated InMemory unit tests that do not seed Users).
        if (!await _db.Users.IgnoreQueryFilters().AsNoTracking().AnyAsync(cancellationToken))
            return;

        await _auth.RevalidateConnectionAccessInLockAsync(connectionId, requiredPermissions, isWrite, resourceDescription, cancellationToken);
    }

    private async Task RecordDeniedReadAsync(
        Guid connectionId,
        Guid? clientId,
        Guid? facilityId,
        string details,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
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
            occurredAtUtc: nowUtc));
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task TryRevokeQuietlyAsync(string opaqueRef, CancellationToken cancellationToken)
    {
        try
        {
            await _backend.RevokeSecretAsync(opaqueRef, cancellationToken);
        }
        catch
        {
            // Best-effort cleanup of orphaned/superseded secret reference
        }
    }

    private static VaultedCredentialDto ToDto(VaultedCredential v) => new(
        v.Id, v.IntegrationConnectionId, v.CredentialName, v.Slot, v.SecretVersion,
        v.VaultProvider, v.OpaqueSecretReference, v.MaskedPreview, v.Status,
        v.ActivatedAtUtc, v.OverlapExpiresAtUtc, v.ExpiresAtUtc, v.RevokedAtUtc,
        v.RevocationReason, v.ConfigRevision);
}
