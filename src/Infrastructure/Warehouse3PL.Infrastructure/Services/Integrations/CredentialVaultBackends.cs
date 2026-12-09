using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.1B (D4) / R01 &amp; R03: Development-only AES-256-GCM envelope-encrypted secret backend.
/// Persists encrypted envelopes durably to disk in Development so stored credential metadata
/// survives process restarts, or operates in explicit isolated ephemeral mode for disposable tests.
/// Strictly rejected outside Development; never equated with a production KMS/Secrets Manager.
/// </summary>
public sealed class LocalEncryptedCredentialVaultBackend : ISecretVaultBackend
{
    private readonly byte[] _masterKey;
    private readonly bool _isDevelopment;
    private readonly bool _useEphemeral;
    private readonly string _storeFilePath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly ConcurrentDictionary<string, EncryptedEnvelope> _ephemeralStore = new(StringComparer.Ordinal);

    private sealed record EncryptedEnvelope(string NonceBase64, string CiphertextBase64, string TagBase64);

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

        var opts = options.Value;
        _useEphemeral = opts.UseEphemeralTestStore;

        var rawKey = opts.LocalDevMasterKeyBase64;
        if (!string.IsNullOrWhiteSpace(rawKey))
        {
            var decoded = Convert.FromBase64String(rawKey.Trim());
            _masterKey = decoded.Length == 32 ? decoded : SHA256.HashData(decoded);
        }
        else
        {
            _masterKey = SHA256.HashData(Encoding.UTF8.GetBytes($"nexus3pl-local-dev-vault-{Environment.MachineName}"));
        }

        _storeFilePath = !string.IsNullOrWhiteSpace(opts.LocalDevVaultStorePath)
            ? Path.GetFullPath(opts.LocalDevVaultStorePath.Trim())
            : Path.Combine(Path.GetTempPath(), "nexus3pl-dev-vault", "vault-envelopes.enc.json");
    }

    public CredentialVaultProvider Provider => CredentialVaultProvider.LocalEncryptedDev;
    public bool IsProductionCompliant => false;

    public string PredictOpaqueReference(string logicalKey)
    {
        var sanitizedKey = Regex.Replace(logicalKey.Trim(), @"[^a-zA-Z0-9/_-]", "_");
        return $"vault://local-dev/{sanitizedKey}";
    }

    public async Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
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

        var envelope = new EncryptedEnvelope(
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(ciphertext),
            Convert.ToBase64String(tag));

        var opaqueRef = PredictOpaqueReference(logicalKey);

        if (_useEphemeral)
        {
            _ephemeralStore[opaqueRef] = envelope;
            return opaqueRef;
        }

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            var map = await LoadDiskStoreAsync(cancellationToken);
            map[opaqueRef] = envelope;
            await SaveDiskStoreAtomicAsync(map, cancellationToken);
        }
        finally
        {
            _ioLock.Release();
        }

        return opaqueRef;
    }

    public async Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        EncryptedEnvelope? env;
        if (_useEphemeral)
        {
            _ephemeralStore.TryGetValue(opaqueSecretReference, out env);
        }
        else
        {
            await _ioLock.WaitAsync(cancellationToken);
            try
            {
                var map = await LoadDiskStoreAsync(cancellationToken);
                map.TryGetValue(opaqueSecretReference, out env);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        if (env == null)
        {
            return null;
        }

        var nonce = Convert.FromBase64String(env.NonceBase64);
        var ciphertext = Convert.FromBase64String(env.CiphertextBase64);
        var tag = Convert.FromBase64String(env.TagBase64);
        var plainBytes = new byte[ciphertext.Length];

        using (var aes = new AesGcm(_masterKey, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plainBytes);
        }

        return Encoding.UTF8.GetString(plainBytes);
    }

    public async Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        if (_useEphemeral)
        {
            _ephemeralStore.TryRemove(opaqueSecretReference, out _);
            return;
        }

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            var map = await LoadDiskStoreAsync(cancellationToken);
            if (map.Remove(opaqueSecretReference))
            {
                await SaveDiskStoreAtomicAsync(map, cancellationToken);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public Task<(bool IsAvailable, string StatusMessage)> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        if (!_isDevelopment)
            return Task.FromResult((false, "LocalEncryptedDev backend is disabled outside Development."));

        if (_useEphemeral)
            return Task.FromResult((true, "Isolated ephemeral AES-256-GCM test vault operational (NOT production compliant)."));

        try
        {
            var dir = Path.GetDirectoryName(_storeFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            return Task.FromResult((true, "Durable local AES-256-GCM development vault operational (NOT production compliant)."));
        }
        catch (Exception)
        {
            return Task.FromResult((false, "Local AES-256-GCM development vault storage path is not accessible."));
        }
    }

    private async Task<Dictionary<string, EncryptedEnvelope>> LoadDiskStoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_storeFilePath))
        {
            return new Dictionary<string, EncryptedEnvelope>(StringComparer.Ordinal);
        }

        var json = await File.ReadAllTextAsync(_storeFilePath, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, EncryptedEnvelope>(StringComparer.Ordinal);
        }

        return JsonSerializer.Deserialize<Dictionary<string, EncryptedEnvelope>>(json)
               ?? new Dictionary<string, EncryptedEnvelope>(StringComparer.Ordinal);
    }

    private async Task SaveDiskStoreAtomicAsync(
        Dictionary<string, EncryptedEnvelope> map,
        CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(_storeFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempFile = $"{_storeFilePath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(map);
        await File.WriteAllTextAsync(tempFile, json, Encoding.UTF8, cancellationToken);
        File.Move(tempFile, _storeFilePath, overwrite: true);
    }
}

/// <summary>
/// MDM-5.1B (D4) / R01: Functional production-capable HashiCorp Vault KV v2 HTTPS REST backend.
/// Implements secure workload identity / AppRole / environment-token authentication, versioned secret writes,
/// version-specific retrieval, permanent version destruction on revocation, and /v1/sys/health probing.
/// Real production cluster/IAM/KMS account provisioning remains a Phase 8 deployment responsibility.
/// </summary>
public sealed class HashiCorpVaultCredentialVaultBackend : ISecretVaultBackend
{
    private const string RefPrefix = "hcv://";
    private readonly CredentialVaultOptions _options;
    private readonly HttpClient _httpClient;
    private readonly Func<string, string?> _envReader;
    private readonly Func<string, CancellationToken, Task<string>> _fileReader;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private string? _cachedToken;
    private DateTime _cachedTokenExpiresAtUtc = DateTime.MinValue;

    public HashiCorpVaultCredentialVaultBackend(
        IOptions<CredentialVaultOptions> options,
        HttpClient httpClient,
        Func<string, string?>? envReader = null,
        Func<string, CancellationToken, Task<string>>? fileReader = null)
    {
        _options = options.Value;
        var (isValid, error) = _options.ValidateForEnvironment(isDevelopment: false);
        if (!isValid || _options.Provider != CredentialVaultProvider.HashiCorpVault)
        {
            throw new InvalidOperationException(error ?? "Invalid HashiCorp Vault configuration.");
        }

        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (_httpClient.BaseAddress == null)
        {
            _httpClient.BaseAddress = new Uri(_options.ExternalVaultEndpoint!.TrimEnd('/') + "/");
        }
        _httpClient.Timeout = TimeSpan.FromSeconds(_options.HttpTimeoutSeconds);
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
        _fileReader = fileReader ?? ((path, ct) => File.ReadAllTextAsync(path, ct));
    }

    public CredentialVaultProvider Provider => CredentialVaultProvider.HashiCorpVault;
    public bool IsProductionCompliant => true;

    public string PredictOpaqueReference(string logicalKey)
    {
        var mount = _options.VaultMountPath.Trim('/');
        var secretPath = SanitizeVaultPath(logicalKey);
        return $"{RefPrefix}{mount}/{secretPath}#v1";
    }

    public async Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(logicalKey))
            throw new DomainException("Logical secret key is required.", "VAULT_INVALID_KEY");

        var token = await ResolveAuthTokenAsync(cancellationToken);
        var mount = _options.VaultMountPath.Trim('/');
        var secretPath = SanitizeVaultPath(logicalKey);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"v1/{mount}/data/{secretPath}");
        ApplyVaultHeaders(req, token);
        var body = JsonSerializer.Serialize(new
        {
            data = new
            {
                value = plaintextSecret,
                kms_key_id = _options.KmsKeyIdentifier!.Trim()
            }
        });
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await _httpClient.SendAsync(req, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DomainException(
                "HashiCorp Vault transport error while storing secret. Verify runtime vault reachability.",
                "VAULT_TRANSPORT_UNAVAILABLE");
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                throw new DomainException(
                    $"HashiCorp Vault rejected secret write with HTTP {(int)resp.StatusCode}.",
                    "VAULT_WRITE_FAILED");
            }

            var payload = await resp.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("data", out var dataElem) ||
                !dataElem.TryGetProperty("version", out var versionElem) ||
                !versionElem.TryGetInt32(out var version) ||
                version < 1)
            {
                throw new DomainException(
                    "HashiCorp Vault KV v2 response did not include a valid secret version.",
                    "VAULT_INVALID_RESPONSE");
            }

            return $"{RefPrefix}{mount}/{secretPath}#v{version}";
        }
    }

    public async Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        if (!TryParseOpaqueReference(opaqueSecretReference, out var mount, out var secretPath, out var version))
        {
            return null;
        }

        var token = await ResolveAuthTokenAsync(cancellationToken);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"v1/{mount}/data/{secretPath}?version={version}");
        ApplyVaultHeaders(req, token);

        HttpResponseMessage resp;
        try
        {
            resp = await _httpClient.SendAsync(req, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DomainException(
                "HashiCorp Vault transport error while retrieving secret.",
                "VAULT_TRANSPORT_UNAVAILABLE");
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw new DomainException(
                    $"HashiCorp Vault rejected secret read with HTTP {(int)resp.StatusCode}.",
                    "VAULT_READ_FAILED");
            }

            var payload = await resp.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("data", out var outerData))
            {
                return null;
            }

            if (outerData.TryGetProperty("metadata", out var metadata))
            {
                if (metadata.TryGetProperty("destroyed", out var destroyed) &&
                    destroyed.ValueKind == JsonValueKind.True)
                {
                    return null;
                }

                if (metadata.TryGetProperty("deletion_time", out var delTime) &&
                    delTime.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(delTime.GetString()))
                {
                    return null;
                }
            }

            if (outerData.TryGetProperty("data", out var innerData) &&
                innerData.ValueKind == JsonValueKind.Object &&
                innerData.TryGetProperty("value", out var valueElem) &&
                valueElem.ValueKind == JsonValueKind.String)
            {
                return valueElem.GetString();
            }

            return null;
        }
    }

    public async Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
    {
        if (!TryParseOpaqueReference(opaqueSecretReference, out var mount, out var secretPath, out var version))
        {
            return;
        }

        var token = await ResolveAuthTokenAsync(cancellationToken);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"v1/{mount}/destroy/{secretPath}");
        ApplyVaultHeaders(req, token);
        req.Content = new StringContent(
            JsonSerializer.Serialize(new { versions = new[] { version } }),
            Encoding.UTF8,
            "application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await _httpClient.SendAsync(req, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DomainException(
                "HashiCorp Vault transport error while destroying secret version.",
                "VAULT_TRANSPORT_UNAVAILABLE");
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw new DomainException(
                    $"HashiCorp Vault rejected secret destruction with HTTP {(int)resp.StatusCode}.",
                    "VAULT_REVOKE_FAILED");
            }
        }
    }

    public async Task<(bool IsAvailable, string StatusMessage)> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "v1/sys/health");
            if (!string.IsNullOrWhiteSpace(_options.VaultNamespace))
            {
                req.Headers.TryAddWithoutValidation("X-Vault-Namespace", _options.VaultNamespace.Trim());
            }

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            var code = (int)resp.StatusCode;
            // Vault /v1/sys/health returns 200 (initialized, unsealed, active) or 429 (unsealed, standby)
            if (code is 200 or 429)
            {
                return (true, "HashiCorp Vault KV v2 is reachable and unsealed.");
            }

            return (false, $"HashiCorp Vault health probe returned HTTP {code} (sealed, standby, or uninitialized).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "HashiCorp Vault endpoint is currently unreachable (verify Phase 8 cluster/network provisioning).");
        }
    }

    private async Task<string> ResolveAuthTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_cachedToken) && DateTime.UtcNow < _cachedTokenExpiresAtUtc)
        {
            return _cachedToken;
        }

        await _authLock.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrEmpty(_cachedToken) && DateTime.UtcNow < _cachedTokenExpiresAtUtc)
            {
                return _cachedToken;
            }

            switch (_options.VaultAuthMode)
            {
                case HashiCorpVaultAuthMode.TokenEnvVar:
                {
                    var envToken = _envReader(_options.VaultTokenEnvVar);
                    if (string.IsNullOrWhiteSpace(envToken))
                    {
                        throw new DomainException(
                            $"HashiCorp Vault auth token environment variable '{_options.VaultTokenEnvVar}' is not set.",
                            "VAULT_AUTH_UNAVAILABLE");
                    }
                    _cachedToken = envToken.Trim();
                    _cachedTokenExpiresAtUtc = DateTime.UtcNow.AddMinutes(5);
                    return _cachedToken;
                }

                case HashiCorpVaultAuthMode.KubernetesServiceAccount:
                {
                    string jwt;
                    try
                    {
                        jwt = (await _fileReader(_options.KubernetesTokenPath, cancellationToken)).Trim();
                    }
                    catch (Exception)
                    {
                        throw new DomainException(
                            "Kubernetes projected service account token could not be read for HashiCorp Vault authentication.",
                            "VAULT_AUTH_UNAVAILABLE");
                    }

                    if (string.IsNullOrWhiteSpace(jwt))
                    {
                        throw new DomainException(
                            "Kubernetes projected service account token is empty.",
                            "VAULT_AUTH_UNAVAILABLE");
                    }

                    var loginPath = $"v1/auth/{_options.KubernetesAuthMountPath.Trim('/')}/login";
                    var (clientToken, ttl) = await ExchangeVaultAuthTokenAsync(
                        loginPath,
                        new { role = _options.KubernetesRole!.Trim(), jwt },
                        cancellationToken);
                    _cachedToken = clientToken;
                    _cachedTokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(30, ttl - 30));
                    return _cachedToken;
                }

                case HashiCorpVaultAuthMode.AppRole:
                {
                    var secretId = _envReader(_options.AppRoleSecretIdEnvVar);
                    if (string.IsNullOrWhiteSpace(secretId))
                    {
                        throw new DomainException(
                            $"HashiCorp Vault AppRole secret ID environment variable '{_options.AppRoleSecretIdEnvVar}' is not set.",
                            "VAULT_AUTH_UNAVAILABLE");
                    }

                    var loginPath = $"v1/auth/{_options.AppRoleAuthMountPath.Trim('/')}/login";
                    var (clientToken, ttl) = await ExchangeVaultAuthTokenAsync(
                        loginPath,
                        new { role_id = _options.AppRoleRoleId!.Trim(), secret_id = secretId.Trim() },
                        cancellationToken);
                    _cachedToken = clientToken;
                    _cachedTokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(30, ttl - 30));
                    return _cachedToken;
                }

                default:
                    throw new DomainException("Unsupported HashiCorp Vault authentication mode.", "VAULT_AUTH_UNAVAILABLE");
            }
        }
        finally
        {
            _authLock.Release();
        }
    }

    private async Task<(string ClientToken, int LeaseDurationSeconds)> ExchangeVaultAuthTokenAsync(
        string loginPath,
        object payload,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, loginPath);
        if (!string.IsNullOrWhiteSpace(_options.VaultNamespace))
        {
            req.Headers.TryAddWithoutValidation("X-Vault-Namespace", _options.VaultNamespace.Trim());
        }
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await _httpClient.SendAsync(req, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DomainException(
                "HashiCorp Vault authentication endpoint unreachable.",
                "VAULT_TRANSPORT_UNAVAILABLE");
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                throw new DomainException(
                    $"HashiCorp Vault authentication failed with HTTP {(int)resp.StatusCode}.",
                    "VAULT_AUTH_FAILED");
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("auth", out var authElem) ||
                !authElem.TryGetProperty("client_token", out var tokenElem) ||
                tokenElem.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tokenElem.GetString()))
            {
                throw new DomainException(
                    "HashiCorp Vault authentication response did not return a client token.",
                    "VAULT_AUTH_FAILED");
            }

            var leaseDuration = authElem.TryGetProperty("lease_duration", out var leaseElem) &&
                                leaseElem.TryGetInt32(out var secs) && secs > 0
                ? secs
                : 300;
            return (tokenElem.GetString()!, leaseDuration);
        }
    }

    private void ApplyVaultHeaders(HttpRequestMessage req, string token)
    {
        req.Headers.TryAddWithoutValidation("X-Vault-Token", token);
        if (!string.IsNullOrWhiteSpace(_options.VaultNamespace))
        {
            req.Headers.TryAddWithoutValidation("X-Vault-Namespace", _options.VaultNamespace.Trim());
        }
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    private static string SanitizeVaultPath(string logicalKey)
    {
        var segments = logicalKey.Trim().Trim('/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Regex.Replace(s, @"[^a-zA-Z0-9._-]", "_"))
            .Where(s => s is not "." and not "..")
            .ToArray();
        if (segments.Length == 0)
            throw new DomainException("Logical secret key must contain at least one valid path segment.", "VAULT_INVALID_KEY");
        return string.Join('/', segments);
    }

    public static bool TryParseOpaqueReference(
        string opaqueSecretReference,
        out string mount,
        out string secretPath,
        out int version)
    {
        mount = string.Empty;
        secretPath = string.Empty;
        version = 0;

        if (string.IsNullOrWhiteSpace(opaqueSecretReference) ||
            !opaqueSecretReference.StartsWith(RefPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var remainder = opaqueSecretReference[RefPrefix.Length..];
        var hashIdx = remainder.LastIndexOf("#v", StringComparison.Ordinal);
        if (hashIdx <= 0)
            return false;

        if (!int.TryParse(remainder[(hashIdx + 2)..], out version) || version < 1)
            return false;

        var fullPath = remainder[..hashIdx];
        var slashIdx = fullPath.IndexOf('/');
        if (slashIdx <= 0 || slashIdx >= fullPath.Length - 1)
            return false;

        mount = fullPath[..slashIdx];
        secretPath = fullPath[(slashIdx + 1)..];
        return !mount.Contains("..", StringComparison.Ordinal) &&
               !secretPath.Contains("..", StringComparison.Ordinal);
    }
}
