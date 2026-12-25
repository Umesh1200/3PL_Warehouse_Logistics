using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// MDM-5.2: Provider-specific external connector contract executed through the accepted
/// MDM-5.1 Integration Hub, Credential Vault, and transactional Outbox/Fencing pipeline.
/// </summary>
public interface IExternalIntegrationConnector
{
    IntegrationCategory Category { get; }
    string ProviderCode { get; }
    string DisplayName { get; }
    string GateCode { get; }
    bool SupportsOutboundDispatch { get; }
    bool SupportsInboundPolling { get; }
    string SafeguardSummary { get; }

    bool CanHandle(IntegrationConnection connection);
    bool IsLiveProductionEnabled();

    Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// MDM-5.2: Registry resolving provider-specific connectors without hardcoding country
/// or vendor integrations into core warehouse services.
/// </summary>
public interface IExternalConnectorRegistry
{
    IReadOnlyList<ExternalConnectorDescriptorDto> GetDescriptors();
    IExternalIntegrationConnector? ResolveConnector(IntegrationConnection connection);
}

/// <summary>
/// MDM-5.2: Orchestration service bridging MDM-3.5 CBMS queue, MDM-4.2 conditional VCTS,
/// and MDM-1.2 NRB FX polling onto the accepted MDM-5.1 Integration Hub &amp; Outbox pipeline.
/// </summary>
public interface IExternalConnectorService
{
    IReadOnlyList<ExternalConnectorDescriptorDto> GetConnectorCatalog(bool includePlatformRestricted);

    Task<IntegrationOutboxEventDto> EnqueueCbmsQueueEntryAsync(
        Guid cbmsQueueEntryId,
        EnqueueCbmsSubmissionRequest request,
        CancellationToken cancellationToken = default);

    Task<IntegrationOutboxEventDto> EnqueueVctsShipmentAsync(
        Guid shipmentId,
        EnqueueVctsSubmissionRequest request,
        CancellationToken cancellationToken = default);

    Task<PollNrbFxRatesResultDto> PollNrbFxRatesAsync(
        PollNrbFxRatesRequest request,
        CancellationToken cancellationToken = default);
}
