using System.Text.Json;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2: Provider-agnostic connector registry resolving exact (Category, ProviderCode) adapters
/// before falling back to generic category HTTP adapters.
/// </summary>
public sealed class ExternalConnectorRegistry : IExternalConnectorRegistry
{
    private readonly IReadOnlyList<IExternalIntegrationConnector> _connectors;

    public ExternalConnectorRegistry(IEnumerable<IExternalIntegrationConnector> connectors)
    {
        _connectors = connectors.ToList();
    }

    public IReadOnlyList<ExternalConnectorDescriptorDto> GetDescriptors()
        => _connectors.Select(c => new ExternalConnectorDescriptorDto(
            c.Category,
            c.ProviderCode,
            c.DisplayName,
            c.GateCode,
            c.IsLiveProductionEnabled(),
            c.SupportsOutboundDispatch,
            c.SupportsInboundPolling,
            c.SafeguardSummary)).ToList();

    public IExternalIntegrationConnector? ResolveConnector(IntegrationConnection connection)
    {
        var exact = _connectors.FirstOrDefault(c =>
            c.ProviderCode != "*" && c.CanHandle(connection));
        if (exact != null) return exact;

        return _connectors.FirstOrDefault(c =>
            c.ProviderCode == "*" && c.CanHandle(connection));
    }
}

/// <summary>
/// MDM-5.2 (F01 + F02 hardened): Production-aware outbox event dispatcher routing eligible connections
/// through authoritative statutory revalidation (F01), shared endpoint security validation (F02),
/// D4 Credential Vault resolution, and IExternalConnectorRegistry while preserving MDM-5.1 D2/D5
/// fail-closed Production gates and deterministic Sandbox simulation compatibility.
/// </summary>
public sealed class ExternalConnectorEventDispatcher : IIntegrationEventDispatcher
{
    private readonly IExternalConnectorRegistry _registry;
    private readonly ICredentialVaultService _vault;
    private readonly SandboxIntegrationEventDispatcher _sandboxFallback;
    private readonly ExternalConnectorOptions _options;
    private readonly StatutoryDispatchValidator? _statutoryValidator;

    public ExternalConnectorEventDispatcher(
        IExternalConnectorRegistry registry,
        ICredentialVaultService vault,
        SandboxIntegrationEventDispatcher sandboxFallback,
        IOptions<ExternalConnectorOptions> options,
        StatutoryDispatchValidator? statutoryValidator = null)
    {
        _registry = registry;
        _vault = vault;
        _sandboxFallback = sandboxFallback;
        _options = options.Value;
        _statutoryValidator = statutoryValidator;
    }

    public async Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (connection.IsDeleted || !connection.IsActive || connection.Status != IntegrationConnectionStatus.Active)
        {
            return new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: true,
                ErrorCode: "CONNECTION_INACTIVE",
                RedactedMessage: $"Integration connection '{connection.ConnectionCode}' is not Active (status: '{connection.Status}').",
                IsSimulated: true,
                OutcomeMode: "RejectedInactive");
        }

        var connector = _registry.ResolveConnector(connection);

        // Production path: STRICT fail-closed D2/D5 gate — NEVER fall back to Sandbox simulation in Production!
        if (connection.Environment == IntegrationEnvironment.Production)
        {
            if (connector == null || !connector.SupportsOutboundDispatch || !connector.IsLiveProductionEnabled())
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: "MDM_5_2_CONNECTOR_GATED",
                    RedactedMessage: $"Production outbound delivery for '{connection.Category}' ({connection.ProviderCode}) is gated until external partner/statutory approval ({connector?.GateCode ?? "D2/D5"}) is enabled.",
                    IsSimulated: true,
                    OutcomeMode: "GatedProduction");
            }

            // F01-R01: Authoritative pre-transmission statutory validation is MANDATORY (fail-closed if validator missing!)
            if (StatutoryDispatchValidator.IsStatutoryOutboundCategory(connection.Category))
            {
                if (_statutoryValidator == null)
                {
                    return new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: "STATUTORY_VALIDATOR_REQUIRED",
                        RedactedMessage: "Mandatory authoritative statutory validator is not configured; refusing external statutory transmission.",
                        IsSimulated: false,
                        OutcomeMode: "RejectedStatutoryValidation");
                }

                var statCheck = await _statutoryValidator.ValidateStatutoryOutboxEventAsync(
                    connection, outboxEvent.EventType, outboxEvent.IdempotencyKey, outboxEvent.PayloadJson, outboxEvent.Id, cancellationToken);
                if (!statCheck.IsValid)
                {
                    return new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: statCheck.ErrorCode ?? "STATUTORY_VALIDATION_FAILED",
                        RedactedMessage: statCheck.ErrorMessage ?? "Authoritative statutory pre-dispatch validation failed.",
                        IsSimulated: false,
                        OutcomeMode: "RejectedStatutoryValidation");
                }
            }

            // F02: Validate external endpoint BEFORE resolving vaulted credentials!
            var prodEp = await ExternalEndpointSecurityPolicy.ValidateAsync(connection, _options, cancellationToken);
            if (!prodEp.IsAllowed)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: prodEp.ErrorCode ?? "ENDPOINT_BLOCKED",
                    RedactedMessage: prodEp.ErrorMessage ?? "External endpoint rejected by security policy.",
                    IsSimulated: false,
                    OutcomeMode: "RejectedEndpoint");
            }

            var prodSecrets = await ResolveVaultSecretsForDispatchAsync(connection, cancellationToken);
            return await connector.DispatchAsync(connection, outboxEvent, prodSecrets, cancellationToken);
        }

        // Sandbox / Staging path:
        // 1. Preserve deterministic simulateOutcome payloads and endpoint-less connections via SandboxIntegrationEventDispatcher
        //    (never allow statutory connections to bypass F01 via simulateOutcome if statutory payload validation applies!)
        if (!StatutoryDispatchValidator.IsStatutoryOutboundCategory(connection.Category) &&
            (HasSimulationDirective(outboxEvent.PayloadJson) ||
             string.IsNullOrWhiteSpace(connection.BaseEndpointUrl) ||
             IsPlaceholderExampleHost(connection.BaseEndpointUrl)))
        {
            return await _sandboxFallback.DispatchAsync(connection, outboxEvent, cancellationToken);
        }

        // F01-R01: Authoritative pre-transmission statutory validation is MANDATORY for Sandbox contract-test CBMS/VCTS too
        if (StatutoryDispatchValidator.IsStatutoryOutboundCategory(connection.Category))
        {
            if (_statutoryValidator == null)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: "STATUTORY_VALIDATOR_REQUIRED",
                    RedactedMessage: "Mandatory authoritative statutory validator is not configured; refusing statutory transmission.",
                    IsSimulated: true,
                    OutcomeMode: "RejectedStatutoryValidation");
            }

            var statCheck = await _statutoryValidator.ValidateStatutoryOutboxEventAsync(
                connection, outboxEvent.EventType, outboxEvent.IdempotencyKey, outboxEvent.PayloadJson, outboxEvent.Id, cancellationToken);
            if (!statCheck.IsValid)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: statCheck.ErrorCode ?? "STATUTORY_VALIDATION_FAILED",
                    RedactedMessage: statCheck.ErrorMessage ?? "Authoritative statutory pre-dispatch validation failed.",
                    IsSimulated: true,
                    OutcomeMode: "RejectedStatutoryValidation");
            }

            if (HasSimulationDirective(outboxEvent.PayloadJson) ||
                string.IsNullOrWhiteSpace(connection.BaseEndpointUrl) ||
                IsPlaceholderExampleHost(connection.BaseEndpointUrl))
            {
                return await _sandboxFallback.DispatchAsync(connection, outboxEvent, cancellationToken);
            }
        }

        // 2. Real Sandbox / Contract-Test HTTP dispatch via registered connector + Credential Vault
        if (connector == null || !connector.SupportsOutboundDispatch)
        {
            return await _sandboxFallback.DispatchAsync(connection, outboxEvent, cancellationToken);
        }

        // F02: Shared endpoint security validation BEFORE resolving vaulted credentials!
        var sandboxEp = await ExternalEndpointSecurityPolicy.ValidateAsync(connection, _options, cancellationToken);
        if (!sandboxEp.IsAllowed)
        {
            return new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: false,
                ErrorCode: sandboxEp.ErrorCode ?? "ENDPOINT_BLOCKED",
                RedactedMessage: sandboxEp.ErrorMessage ?? "External endpoint rejected by security policy.",
                IsSimulated: true,
                OutcomeMode: "RejectedEndpoint");
        }

        var sandboxSecrets = await ResolveVaultSecretsForDispatchAsync(connection, cancellationToken);
        return await connector.DispatchAsync(connection, outboxEvent, sandboxSecrets, cancellationToken);
    }

    private async Task<IReadOnlyList<ResolvedActiveSecret>> ResolveVaultSecretsForDispatchAsync(
        IntegrationConnection connection,
        CancellationToken cancellationToken)
    {
        if (connection.AuthType == IntegrationAuthType.None)
        {
            return [];
        }

        var credName = ResolveCredentialName(connection);
        var scope = IntegrationExecutionScope.ForAuthorizedConnections(
            [connection.Id],
            expectedClientId: connection.ClientId,
            expectedFacilityId: connection.FacilityId,
            validateClientScope: true,
            validateFacilityScope: true);

        return await _vault.ResolveActiveSecretsForExecutionAsync(
            connection.Id,
            credName,
            expectedClientId: connection.ClientId,
            cancellationToken: cancellationToken,
            expectedFacilityId: connection.FacilityId,
            validateFacilityScope: true,
            executionScope: scope);
    }

    public static string ResolveCredentialName(IntegrationConnection connection)
    {
        if (!string.IsNullOrWhiteSpace(connection.ConfigurationJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(connection.ConfigurationJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("credentialName", out var cn) &&
                    cn.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(cn.GetString()))
                {
                    return cn.GetString()!.Trim().ToUpperInvariant();
                }
            }
            catch (JsonException) { }
        }

        return connection.AuthType switch
        {
            IntegrationAuthType.HmacSharedSecret => "WEBHOOK_HMAC_SECRET",
            IntegrationAuthType.BearerToken => "BEARER_TOKEN",
            IntegrationAuthType.BasicAuth => "BASIC_CREDENTIALS",
            IntegrationAuthType.OAuth2ClientCredentials => "OAUTH2_TOKEN",
            _ => "API_KEY"
        };
    }

    private static bool HasSimulationDirective(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson) || !payloadJson.Contains("simulateOutcome", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("simulateOutcome", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsPlaceholderExampleHost(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Host.EndsWith(".example.test", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".example.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);
    }
}
