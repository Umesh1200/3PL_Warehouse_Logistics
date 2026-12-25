namespace Warehouse3PL.Domain.Enums;

public enum IntegrationCategory
{
    Carrier = 1,
    StatutoryCbms = 2,
    StatutoryVcts = 3,
    StatutoryFx = 4,
    Erp = 5,
    Ecommerce = 6,
    Webhook = 7,
    Storage = 8,
    Custom = 9
}

public enum IntegrationEnvironment
{
    Sandbox = 1,
    Staging = 2,
    Production = 3
}

public enum IntegrationConnectionStatus
{
    Draft = 1,
    Active = 2,
    Suspended = 3,
    Retired = 4
}

public enum IntegrationAuthType
{
    ApiKey = 1,
    HmacSharedSecret = 2,
    OAuth2ClientCredentials = 3,
    MutualTls = 4,
    BearerToken = 5,
    BasicAuth = 6,
    None = 7
}

public enum CredentialVaultProvider
{
    LocalEncryptedDev = 1,
    AwsSecretsManager = 2,
    AzureKeyVault = 3,
    HashiCorpVault = 4
}

public enum CredentialSecretSlot
{
    Primary = 1,
    Secondary = 2
}

public enum VaultedCredentialStatus
{
    Active = 1,
    RotatingOverlap = 2,
    Expired = 3,
    Revoked = 4
}

public enum SecretAccessAction
{
    Created = 1,
    Read = 2,
    Rotated = 3,
    Promoted = 4,
    Revoked = 5,
    VerificationSucceeded = 6,
    VerificationFailed = 7,
    AccessDenied = 8,
    HealthCheck = 9,
    CleanupCompleted = 10,
    CleanupFailed = 11,
    CleanupSkipped = 12
}

public enum VaultCleanupStatus
{
    Pending = 1,
    Completed = 2,
    SkippedCommittedReference = 3,
    FailedRetryable = 4
}

public enum ExternalMappingNamespace
{
    CarrierService = 1,
    WarehouseCode = 2,
    SkuCode = 3,
    StatusCode = 4,
    TaxCode = 5,
    FacilityCode = 6,
    OrderType = 7,
    Custom = 8
}

public enum MappingDirection
{
    Inbound = 1,
    Outbound = 2,
    Bidirectional = 3
}

public enum ExternalMappingStatus
{
    Active = 1,
    Inactive = 2,
    Deprecated = 3
}

public enum IntegrationOutboxStatus
{
    Pending = 1,
    Processing = 2,
    Succeeded = 3,
    FailedRetryable = 4,
    DeadLettered = 5,
    Cancelled = 6
}

public enum IntegrationOutboxAuditAction
{
    Enqueued = 1,
    Claimed = 2,
    Succeeded = 3,
    FailedRetryable = 4,
    DeadLettered = 5,
    LeaseRecovered = 6,
    Replayed = 7,
    Cancelled = 8,
    IntegrityMismatch = 9,
    StaleLeaseRejected = 10
}
