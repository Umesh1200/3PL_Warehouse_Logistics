using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Configuration;

/// <summary>
/// Approved authentication modes for the production HashiCorp Vault KV v2 backend.
/// Never accepts inline plaintext secrets in appsettings.json; tokens/secret-IDs are resolved
/// exclusively from workload identity files or runtime environment variables.
/// </summary>
public enum HashiCorpVaultAuthMode
{
    TokenEnvVar = 1,
    KubernetesServiceAccount = 2,
    AppRole = 3
}

/// <summary>
/// MDM-5.1B (D4): Credential Vault configuration with unconditional fail-closed non-Development validation.
/// Supported production backend in MDM-5.1: HashiCorpVault (KV v2 HTTPS REST API with workload identity / AppRole / TokenEnvVar).
/// LocalEncryptedDev is strictly permitted ONLY in Development.
/// AWS Secrets Manager and Azure Key Vault adapters remain deferred to Phase 8 and are explicitly rejected
/// if configured rather than falsely claiming production compliance.
/// </summary>
public sealed class CredentialVaultOptions
{
    public const string SectionName = "CredentialVault";

    public static readonly IReadOnlyList<string> SupportedProductionProviders = ["HashiCorpVault"];

    public CredentialVaultProvider Provider { get; set; } = CredentialVaultProvider.LocalEncryptedDev;
    public string? ExternalVaultEndpoint { get; set; }
    public string? KmsKeyIdentifier { get; set; }
    public string? LocalDevMasterKeyBase64 { get; set; }
    public string? LocalDevVaultStorePath { get; set; }
    public bool UseEphemeralTestStore { get; set; }
    public int DefaultOverlapWindowHours { get; set; } = 24;
    public int HttpTimeoutSeconds { get; set; } = 15;
    public int StagingReconciliationGraceSeconds { get; set; } = 120;

    // HashiCorp Vault KV v2 settings (production provider)
    public string VaultMountPath { get; set; } = "secret";
    public string? VaultNamespace { get; set; }
    public HashiCorpVaultAuthMode VaultAuthMode { get; set; } = HashiCorpVaultAuthMode.KubernetesServiceAccount;
    public string VaultTokenEnvVar { get; set; } = "VAULT_TOKEN";
    public string KubernetesAuthMountPath { get; set; } = "kubernetes";
    public string? KubernetesRole { get; set; }
    public string KubernetesTokenPath { get; set; } = "/var/run/secrets/kubernetes.io/serviceaccount/token";
    public string AppRoleAuthMountPath { get; set; } = "approle";
    public string? AppRoleRoleId { get; set; }
    public string AppRoleSecretIdEnvVar { get; set; } = "VAULT_APPROLE_SECRET_ID";

    public (bool IsValid, string? ErrorMessage) ValidateForEnvironment(bool isDevelopment)
    {
        if (!Enum.IsDefined(typeof(CredentialVaultProvider), Provider))
        {
            return (false, $"CredentialVault:Provider '{(int)Provider}' is not a defined provider value.");
        }

        if (DefaultOverlapWindowHours is < 1 or > 168)
        {
            return (false, "CredentialVault:DefaultOverlapWindowHours must be between 1 and 168.");
        }

        if (HttpTimeoutSeconds is < 1 or > 120)
        {
            return (false, "CredentialVault:HttpTimeoutSeconds must be between 1 and 120.");
        }

        if (Provider == CredentialVaultProvider.LocalEncryptedDev)
        {
            if (!isDevelopment)
            {
                return (false,
                    "CredentialVault:Provider 'LocalEncryptedDev' is prohibited outside Development. Configure 'HashiCorpVault' with an HTTPS ExternalVaultEndpoint, KmsKeyIdentifier, and approved workload identity auth mode.");
            }
            return (true, null);
        }

        if (Provider != CredentialVaultProvider.HashiCorpVault)
        {
            return (false,
                $"CredentialVault:Provider '{Provider}' is not implemented in MDM-5.1 (deferred to Phase 8). Supported production provider: HashiCorpVault.");
        }

        if (string.IsNullOrWhiteSpace(ExternalVaultEndpoint) ||
            !Uri.TryCreate(ExternalVaultEndpoint.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return (false,
                "CredentialVault:ExternalVaultEndpoint must be a valid HTTPS URI without embedded credentials when Provider is 'HashiCorpVault'.");
        }

        if (string.IsNullOrWhiteSpace(KmsKeyIdentifier) || KmsKeyIdentifier.Trim().Length < 8)
        {
            return (false,
                "CredentialVault:KmsKeyIdentifier (minimum 8 characters) is required when Provider is 'HashiCorpVault'.");
        }

        if (string.IsNullOrWhiteSpace(VaultMountPath) ||
            VaultMountPath.Contains("..", StringComparison.Ordinal) ||
            VaultMountPath.Trim('/').Length == 0)
        {
            return (false, "CredentialVault:VaultMountPath must be a valid non-empty KV v2 mount path.");
        }

        if (!Enum.IsDefined(typeof(HashiCorpVaultAuthMode), VaultAuthMode))
        {
            return (false, $"CredentialVault:VaultAuthMode '{(int)VaultAuthMode}' is not a defined authentication mode.");
        }

        switch (VaultAuthMode)
        {
            case HashiCorpVaultAuthMode.TokenEnvVar:
                if (string.IsNullOrWhiteSpace(VaultTokenEnvVar))
                    return (false, "CredentialVault:VaultTokenEnvVar is required when VaultAuthMode is 'TokenEnvVar'.");
                break;
            case HashiCorpVaultAuthMode.KubernetesServiceAccount:
                if (string.IsNullOrWhiteSpace(KubernetesRole) || string.IsNullOrWhiteSpace(KubernetesTokenPath))
                    return (false, "CredentialVault:KubernetesRole and KubernetesTokenPath are required when VaultAuthMode is 'KubernetesServiceAccount'.");
                break;
            case HashiCorpVaultAuthMode.AppRole:
                if (string.IsNullOrWhiteSpace(AppRoleRoleId) || string.IsNullOrWhiteSpace(AppRoleSecretIdEnvVar))
                    return (false, "CredentialVault:AppRoleRoleId and AppRoleSecretIdEnvVar are required when VaultAuthMode is 'AppRole'.");
                break;
        }

        return (true, null);
    }
}
