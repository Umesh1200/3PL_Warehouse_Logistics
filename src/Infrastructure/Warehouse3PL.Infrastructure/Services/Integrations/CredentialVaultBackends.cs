using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.1B (D4): Development-only AES-256-GCM envelope-encrypted secret backend.
/// Explicitly rejected in non-Development environments; never equated with a production KMS/Secrets Manager.
/// </summary>
public sealed class LocalEncryptedCredentialVaultBackend : ISecretVaultBackend
{
    private readonly byte[] _masterKey;
    private readonly bool _isDevelopment;
    private static readonly ConcurrentDictionary<string, EncryptedEnvelope> Store = new(StringComparer.Ordinal);

    private sealed record EncryptedEnvelope(byte[] Nonce, byte[] Ciphertext, byte[] Tag);

    public LocalEncryptedCredentialVaultBackend(
        IOptions<CredentialVaultOptions> options,
        IHostEnvironment environment)
    {
        _isDevelopment = environment.IsDevelopment();
        if (!_isDevelopment)
        {
            throw new InvalidOperationException(
                "LocalEncryptedCredentialVaultBackend cannot be instantiated outside Development.");
        }

        var rawKey = options.Value.LocalDevMasterKeyBase64;
        if (!string.IsNullOrWhiteSpace(rawKey))
        {
            var decoded = Convert.FromBase64String(rawKey.Trim());
            _masterKey = decoded.Length == 32 ? decoded : SHA256.HashData(decoded);
        }
        else
        {
            _masterKey = SHA256.HashData(Encoding.UTF8.GetBytes($"nexus3pl-local-dev-vault-{Environment.MachineName}"));
        }
    }

    public CredentialVaultProvider Provider => CredentialVaultProvider.LocalEncryptedDev;
    public bool IsProductionCompliant => false;

    public Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
    {
        if (!_isDevelopment)
            throw new InvalidOperationException("LocalEncryptedCredentialVaultBackend is disabled outside Development.");

        var plainBytes = Encoding.UTF8.GetBytes(plaintextSecret);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plainBytes.Length];
        var tag = new byte[16];

        using (var aes = new AesGcm(_masterKey, 16))
        {
            aes.Encrypt(nonce, plainBytes, ciphertext, tag);
        }

        var opaqueRef = $"vault://local-dev/{logicalKey}/{Guid.NewGuid():N}";
        Store[opaqueRef] = new EncryptedEnvelope(nonce, ciphertext, tag);
        return Task.FromResult(opaqueRef);
    }

    public Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        if (!Store.TryGetValue(opaqueSecretReference, out var env))
        {
            return Task.FromResult<string?>(null);
        }

        var plainBytes = new byte[env.Ciphertext.Length];
        using (var aes = new AesGcm(_masterKey, 16))
        {
            aes.Decrypt(env.Nonce, env.Ciphertext, env.Tag, plainBytes);
        }

        return Task.FromResult<string?>(Encoding.UTF8.GetString(plainBytes));
    }

    public Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        Store.TryRemove(opaqueSecretReference, out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// MDM-5.1B (D4): Production-capable external KMS / Secrets Manager adapter boundary
/// (AWS Secrets Manager / Azure Key Vault / HashiCorp Vault).
/// Validates provider configuration strictly and fails closed when cloud KMS transport is unprovisioned.
/// Cloud account provisioning and live KMS key cutover remain Phase 8 responsibilities.
/// </summary>
public sealed class ExternalKmsCredentialVaultBackend : ISecretVaultBackend
{
    private readonly CredentialVaultOptions _options;

    public ExternalKmsCredentialVaultBackend(IOptions<CredentialVaultOptions> options)
    {
        _options = options.Value;
        var (isValid, error) = _options.ValidateForEnvironment(isDevelopment: false);
        if (!isValid)
        {
            throw new InvalidOperationException(error ?? "Invalid external KMS vault configuration.");
        }
    }

    public CredentialVaultProvider Provider => _options.Provider;
    public bool IsProductionCompliant => true;

    public Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
    {
        throw new DomainException(
            $"External KMS vault provider '{_options.Provider}' at '{_options.ExternalVaultEndpoint}' requires Phase 8 cloud IAM/KMS runtime provisioning before live secret writes.",
            "EXTERNAL_KMS_PROVISIONING_REQUIRED");
    }

    public Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        throw new DomainException(
            $"External KMS vault provider '{_options.Provider}' at '{_options.ExternalVaultEndpoint}' requires Phase 8 cloud IAM/KMS runtime provisioning before live secret reads.",
            "EXTERNAL_KMS_PROVISIONING_REQUIRED");
    }

    public Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        throw new DomainException(
            $"External KMS vault provider '{_options.Provider}' at '{_options.ExternalVaultEndpoint}' requires Phase 8 cloud IAM/KMS runtime provisioning before live secret revocation.",
            "EXTERNAL_KMS_PROVISIONING_REQUIRED");
    }
}
