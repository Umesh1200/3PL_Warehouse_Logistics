using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Configuration;

/// <summary>
/// MDM-5.1B (D4): Credential Vault configuration with fail-closed non-Development validation.
/// LocalEncryptedDev is strictly permitted ONLY in Development; Staging/Production require an
/// approved external KMS/Secrets Manager provider with configured endpoint and key identifier.
/// </summary>
public sealed class CredentialVaultOptions
{
    public const string SectionName = "CredentialVault";

    public CredentialVaultProvider Provider { get; set; } = CredentialVaultProvider.LocalEncryptedDev;
    public string? ExternalVaultEndpoint { get; set; }
    public string? KmsKeyIdentifier { get; set; }
    public string? LocalDevMasterKeyBase64 { get; set; }
    public int DefaultOverlapWindowHours { get; set; } = 24;

    public (bool IsValid, string? ErrorMessage) ValidateForEnvironment(bool isDevelopment)
    {
        if (DefaultOverlapWindowHours is < 1 or > 168)
        {
            return (false, "CredentialVault:DefaultOverlapWindowHours must be between 1 and 168.");
        }

        if (Provider == CredentialVaultProvider.LocalEncryptedDev)
        {
            if (!isDevelopment)
            {
                return (false,
                    "CredentialVault:Provider 'LocalEncryptedDev' is prohibited outside Development. Configure AwsSecretsManager, AzureKeyVault, or HashiCorpVault with an external KMS endpoint and key identifier.");
            }
            return (true, null);
        }

        // Production KMS/Secrets Manager providers require valid HTTPS endpoint and KMS key identifier.
        if (string.IsNullOrWhiteSpace(ExternalVaultEndpoint) ||
            !Uri.TryCreate(ExternalVaultEndpoint.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            return (false,
                $"CredentialVault:ExternalVaultEndpoint must be a valid HTTPS URI when Provider is '{Provider}'.");
        }

        if (string.IsNullOrWhiteSpace(KmsKeyIdentifier) || KmsKeyIdentifier.Trim().Length < 8)
        {
            return (false,
                $"CredentialVault:KmsKeyIdentifier is required when Provider is '{Provider}'.");
        }

        return (true, null);
    }
}
