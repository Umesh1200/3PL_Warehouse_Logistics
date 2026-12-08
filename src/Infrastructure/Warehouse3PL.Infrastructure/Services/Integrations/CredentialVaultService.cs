using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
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

    public CredentialVaultService(
        IApplicationDbContext db,
        ISecretVaultBackend backend,
        ICurrentUserContext currentUser,
        IOptions<CredentialVaultOptions> options,
        IHostEnvironment environment)
    {
        _db = db;
        _backend = backend;
        _currentUser = currentUser;
        _options = options.Value;
        _environment = environment;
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
                    ? $"Production KMS provider '{_backend.Provider}' configured."
                    : "Development-only AES-256-GCM local vault active (prohibited in Production).")
                : (err ?? "Credential vault misconfigured."));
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

    public Task<VaultedCredentialDto> StoreCredentialAsync(
        Guid connectionId,
        StoreVaultedCredentialRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CredentialName))
            throw new ValidationException(nameof(request.CredentialName), "CredentialName is required.");
        if (string.IsNullOrWhiteSpace(request.PlaintextSecret) || request.PlaintextSecret.Trim().Length < 8)
            throw new ValidationException(nameof(request.PlaintextSecret), "Secret value must be at least 8 characters.");

        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            var conn = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            if (conn.Status == IntegrationConnectionStatus.Retired)
                throw new InvalidDomainStateException($"Cannot store credentials on retired connection '{conn.ConnectionCode}'.");

            var normName = request.CredentialName.Trim().ToUpperInvariant();
            var existingActive = await _db.VaultedCredentials
                .AnyAsync(v => v.IntegrationConnectionId == connectionId &&
                               v.CredentialName == normName &&
                               !v.IsDeleted &&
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
            var opaqueRef = await _backend.StoreSecretAsync(logicalKey, request.PlaintextSecret.Trim(), cancellationToken);
            var masked = VaultedCredential.BuildMaskedPreview(request.PlaintextSecret);
            var now = DateTime.UtcNow;

            var entity = VaultedCredential.Create(
                connectionId,
                normName,
                nextVer,
                _backend.Provider,
                opaqueRef,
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

    public Task<VaultedCredentialDto> RotateCredentialAsync(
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

        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            var conn = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            if (conn.Status == IntegrationConnectionStatus.Retired)
                throw new InvalidDomainStateException($"Cannot rotate credentials on retired connection '{conn.ConnectionCode}'.");

            var normName = request.CredentialName.Trim().ToUpperInvariant();
            var now = DateTime.UtcNow;

            var existingVersions = await _db.VaultedCredentials
                .Where(v => v.IntegrationConnectionId == connectionId &&
                            v.CredentialName == normName &&
                            !v.IsDeleted)
                .OrderByDescending(v => v.SecretVersion)
                .ToListAsync(cancellationToken);

            // Expire any prior Secondary overlap slot before demoting current Primary
            foreach (var sec in existingVersions.Where(v => v.Slot == CredentialSecretSlot.Secondary && v.Status == VaultedCredentialStatus.RotatingOverlap))
            {
                sec.MarkExpired();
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
                    await _backend.RevokeSecretAsync(currentPrimary.OpaqueSecretReference, cancellationToken);
                }
            }

            var nextVer = (existingVersions.FirstOrDefault()?.SecretVersion ?? 0) + 1;
            var logicalKey = $"{conn.ConnectionCode}/{normName}/v{nextVer}";
            var opaqueRef = await _backend.StoreSecretAsync(logicalKey, request.NewPlaintextSecret.Trim(), cancellationToken);
            var masked = VaultedCredential.BuildMaskedPreview(request.NewPlaintextSecret);

            var nextCred = VaultedCredential.Create(
                connectionId,
                normName,
                nextVer,
                _backend.Provider,
                opaqueRef,
                masked,
                now,
                request.ExpiresAtUtc);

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
                (string.IsNullOrWhiteSpace(request.Reason) ? "." : $"; reason={request.Reason.Trim()}."),
                occurredAtUtc: now));

            await _db.SaveChangesAsync(cancellationToken);
            return ToDto(nextCred);
        }, cancellationToken);
    }

    public Task<VaultedCredentialDto> PromoteSecondaryToPrimaryAsync(
        Guid connectionId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            var conn = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            var target = await _db.VaultedCredentials
                .FirstOrDefaultAsync(v => v.Id == credentialId && v.IntegrationConnectionId == connectionId && !v.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VaultedCredential), credentialId);

            var now = DateTime.UtcNow;
            var otherPrimaries = await _db.VaultedCredentials
                .Where(v => v.IntegrationConnectionId == connectionId &&
                            v.CredentialName == target.CredentialName &&
                            v.Id != target.Id &&
                            v.Slot == CredentialSecretSlot.Primary &&
                            v.Status == VaultedCredentialStatus.Active &&
                            !v.IsDeleted)
                .ToListAsync(cancellationToken);

            foreach (var p in otherPrimaries)
            {
                p.DemoteToSecondaryOverlap(now.AddHours(_options.DefaultOverlapWindowHours));
            }

            target.PromoteToPrimary(now);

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

    public Task<VaultedCredentialDto> RevokeCredentialAsync(
        Guid connectionId,
        Guid credentialId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        return _db.ExecuteWithIntegrationConnectionLockAsync(connectionId, async () =>
        {
            var conn = await _db.IntegrationConnections
                .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

            var target = await _db.VaultedCredentials
                .FirstOrDefaultAsync(v => v.Id == credentialId && v.IntegrationConnectionId == connectionId && !v.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(VaultedCredential), credentialId);

            var now = DateTime.UtcNow;
            target.Revoke(now, reason);
            await _backend.RevokeSecretAsync(target.OpaqueSecretReference, cancellationToken);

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
    }

    public async Task<IReadOnlyList<ResolvedActiveSecret>> ResolveActiveSecretsForExecutionAsync(
        Guid connectionId,
        string credentialName,
        Guid? expectedClientId = null,
        CancellationToken cancellationToken = default)
    {
        var conn = await _db.IntegrationConnections
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == connectionId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(IntegrationConnection), connectionId);

        var now = DateTime.UtcNow;
        if (expectedClientId.HasValue && conn.ClientId.HasValue && conn.ClientId.Value != expectedClientId.Value)
        {
            _db.SecretAccessAuditLogs.Add(SecretAccessAuditLog.Create(
                connectionId,
                null,
                conn.ClientId,
                conn.FacilityId,
                SecretAccessAction.AccessDenied,
                null,
                _currentUser.UserId,
                _currentUser.UserType?.ToString(),
                "Denied",
                $"Cross-tenant secret resolution rejected for connection '{conn.ConnectionCode}'.",
                occurredAtUtc: now));
            await _db.SaveChangesAsync(cancellationToken);
            throw new ForbiddenException("Tenant-scoped credential resolution denied: client mismatch.");
        }

        var normName = credentialName.Trim().ToUpperInvariant();
        var candidates = await _db.VaultedCredentials
            .AsNoTracking()
            .Where(v => v.IntegrationConnectionId == connectionId &&
                        v.CredentialName == normName &&
                        !v.IsDeleted &&
                        (v.Status == VaultedCredentialStatus.Active || v.Status == VaultedCredentialStatus.RotatingOverlap))
            .OrderBy(v => v.Slot == CredentialSecretSlot.Primary ? 0 : 1)
            .ThenByDescending(v => v.SecretVersion)
            .ToListAsync(cancellationToken);

        var resolved = new List<ResolvedActiveSecret>();
        foreach (var cred in candidates.Where(c => c.IsUsableForAuthentication(now)))
        {
            var plaintext = await _backend.RetrieveSecretAsync(cred.OpaqueSecretReference, cancellationToken);
            if (plaintext == null) continue;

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
        }

        if (resolved.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        return resolved;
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

    private static VaultedCredentialDto ToDto(VaultedCredential v) => new(
        v.Id, v.IntegrationConnectionId, v.CredentialName, v.Slot, v.SecretVersion,
        v.VaultProvider, v.OpaqueSecretReference, v.MaskedPreview, v.Status,
        v.ActivatedAtUtc, v.OverlapExpiresAtUtc, v.ExpiresAtUtc, v.RevokedAtUtc,
        v.RevocationReason, v.ConfigRevision);
}
