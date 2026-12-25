using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1A: Authoritative Integration Connection Master.
/// Provider-agnostic connection metadata scoped by (Country?, Facility?, Client?, Environment).
/// Never stores plaintext credentials; secrets live in VaultedCredential via ICredentialVaultService.
/// </summary>
public class IntegrationConnection : AuditableEntity<Guid>, ISoftDeletable
{
    public string ConnectionCode { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public IntegrationCategory Category { get; private set; }
    public string ProviderCode { get; private set; } = string.Empty;
    public IntegrationEnvironment Environment { get; private set; } = IntegrationEnvironment.Sandbox;
    public IntegrationAuthType AuthType { get; private set; } = IntegrationAuthType.ApiKey;

    public string? CountryCode { get; private set; }
    public Guid? FacilityId { get; private set; }
    public Guid? ClientId { get; private set; }

    public string? BaseEndpointUrl { get; private set; }
    public string? CapabilitiesJson { get; private set; }
    public string? ConfigurationJson { get; private set; }
    public int TimeoutSeconds { get; private set; } = 30;
    public int MaxRetryAttempts { get; private set; } = 5;
    public int BaseBackoffSeconds { get; private set; } = 30;

    public IntegrationConnectionStatus Status { get; private set; } = IntegrationConnectionStatus.Draft;
    public bool IsActive { get; private set; }
    public int ConfigRevision { get; private set; } = 1;
    public string? Notes { get; private set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public virtual Facility? Facility { get; private set; }
    public virtual Client? Client { get; private set; }
    public virtual ICollection<VaultedCredential> Credentials { get; private set; } = new List<VaultedCredential>();
    public virtual ICollection<ExternalCodeMapping> CodeMappings { get; private set; } = new List<ExternalCodeMapping>();

    private IntegrationConnection() { }

    public static bool IsPlatformRestrictedCategory(IntegrationCategory category)
        => category is IntegrationCategory.Carrier
            or IntegrationCategory.StatutoryCbms
            or IntegrationCategory.StatutoryVcts
            or IntegrationCategory.StatutoryFx
            or IntegrationCategory.Storage;

    public static IntegrationConnection Create(
        string connectionCode,
        string name,
        IntegrationCategory category,
        string providerCode,
        IntegrationEnvironment environment,
        IntegrationAuthType authType,
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? baseEndpointUrl = null,
        string? capabilitiesJson = null,
        string? configurationJson = null,
        int timeoutSeconds = 30,
        int maxRetryAttempts = 5,
        int baseBackoffSeconds = 30,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(connectionCode))
            throw new ValidationException(nameof(connectionCode), "ConnectionCode is required.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Name is required.");
        if (string.IsNullOrWhiteSpace(providerCode))
            throw new ValidationException(nameof(providerCode), "ProviderCode is required.");

        ValidateTimingParameters(timeoutSeconds, maxRetryAttempts, baseBackoffSeconds);
        ValidateEndpointUrl(baseEndpointUrl);

        return new IntegrationConnection
        {
            Id = Guid.NewGuid(),
            ConnectionCode = connectionCode.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Category = category,
            ProviderCode = providerCode.Trim().ToUpperInvariant(),
            Environment = environment,
            AuthType = authType,
            CountryCode = NormalizeCountry(countryCode),
            FacilityId = facilityId,
            ClientId = clientId,
            BaseEndpointUrl = string.IsNullOrWhiteSpace(baseEndpointUrl) ? null : baseEndpointUrl.Trim(),
            CapabilitiesJson = string.IsNullOrWhiteSpace(capabilitiesJson) ? null : capabilitiesJson.Trim(),
            ConfigurationJson = string.IsNullOrWhiteSpace(configurationJson) ? null : configurationJson.Trim(),
            TimeoutSeconds = timeoutSeconds,
            MaxRetryAttempts = maxRetryAttempts,
            BaseBackoffSeconds = baseBackoffSeconds,
            Status = IntegrationConnectionStatus.Draft,
            IsActive = false,
            ConfigRevision = 1,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        };
    }

    public void Update(
        string name,
        string providerCode,
        IntegrationAuthType authType,
        string? countryCode,
        Guid? facilityId,
        Guid? clientId,
        string? baseEndpointUrl,
        string? capabilitiesJson,
        string? configurationJson,
        int timeoutSeconds,
        int maxRetryAttempts,
        int baseBackoffSeconds,
        string? notes)
    {
        if (Status == IntegrationConnectionStatus.Retired)
            throw new InvalidDomainStateException($"Retired integration connection '{ConnectionCode}' cannot be modified.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Name is required.");
        if (string.IsNullOrWhiteSpace(providerCode))
            throw new ValidationException(nameof(providerCode), "ProviderCode is required.");

        ValidateTimingParameters(timeoutSeconds, maxRetryAttempts, baseBackoffSeconds);
        ValidateEndpointUrl(baseEndpointUrl);

        Name = name.Trim();
        ProviderCode = providerCode.Trim().ToUpperInvariant();
        AuthType = authType;
        CountryCode = NormalizeCountry(countryCode);
        FacilityId = facilityId;
        ClientId = clientId;
        BaseEndpointUrl = string.IsNullOrWhiteSpace(baseEndpointUrl) ? null : baseEndpointUrl.Trim();
        CapabilitiesJson = string.IsNullOrWhiteSpace(capabilitiesJson) ? null : capabilitiesJson.Trim();
        ConfigurationJson = string.IsNullOrWhiteSpace(configurationJson) ? null : configurationJson.Trim();
        TimeoutSeconds = timeoutSeconds;
        MaxRetryAttempts = maxRetryAttempts;
        BaseBackoffSeconds = baseBackoffSeconds;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ConfigRevision++;
    }

    public void Activate()
    {
        if (Status == IntegrationConnectionStatus.Retired)
            throw new InvalidDomainStateException($"Retired integration connection '{ConnectionCode}' cannot be activated.");
        Status = IntegrationConnectionStatus.Active;
        IsActive = true;
        ConfigRevision++;
    }

    public void Suspend(string? reason = null)
    {
        if (Status == IntegrationConnectionStatus.Retired)
            throw new InvalidDomainStateException($"Retired integration connection '{ConnectionCode}' cannot be suspended.");
        Status = IntegrationConnectionStatus.Suspended;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    public void Retire(string? reason = null)
    {
        Status = IntegrationConnectionStatus.Retired;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    private static string? NormalizeCountry(string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode)) return null;
        var norm = countryCode.Trim().ToUpperInvariant();
        if (norm.Length != 2)
            throw new ValidationException(nameof(countryCode), "CountryCode must be a 2-letter ISO-3166 alpha-2 code.");
        return norm;
    }

    private static void ValidateEndpointUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ValidationException(nameof(url), "BaseEndpointUrl must be a valid absolute HTTP(S) URI.");
        }
    }

    private static void ValidateTimingParameters(int timeoutSeconds, int maxRetryAttempts, int baseBackoffSeconds)
    {
        if (timeoutSeconds is < 1 or > 300)
            throw new ValidationException(nameof(timeoutSeconds), "TimeoutSeconds must be between 1 and 300.");
        if (maxRetryAttempts is < 1 or > 20)
            throw new ValidationException(nameof(maxRetryAttempts), "MaxRetryAttempts must be between 1 and 20.");
        if (baseBackoffSeconds is < 1 or > 3600)
            throw new ValidationException(nameof(baseBackoffSeconds), "BaseBackoffSeconds must be between 1 and 3600.");
    }
}
