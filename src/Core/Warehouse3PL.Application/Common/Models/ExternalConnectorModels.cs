using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Models;

/// <summary>
/// MDM-5.2: Public descriptor for a registered external integration connector,
/// honestly reporting partner/statutory gate state (D2/D5) and capabilities.
/// </summary>
public sealed record ExternalConnectorDescriptorDto(
    IntegrationCategory Category,
    string ProviderCode,
    string DisplayName,
    string GateCode,
    bool IsLiveProductionGateEnabled,
    bool SupportsOutboundDispatch,
    bool SupportsInboundPolling,
    string SafeguardSummary);

public sealed record EnqueueCbmsSubmissionRequest(
    Guid IntegrationConnectionId,
    string? CorrelationId = null);

public sealed record EnqueueVctsSubmissionRequest(
    Guid IntegrationConnectionId,
    string? CorrelationId = null);

public sealed record PollNrbFxRatesRequest(
    Guid IntegrationConnectionId,
    DateOnly? AsOfDate = null);

public sealed record PollNrbFxRatesResultDto(
    Guid IntegrationConnectionId,
    string ProviderCode,
    string OutcomeMode,
    bool IsSimulated,
    string? BulletinVersion,
    int RatesFetchedCount,
    int DraftRatesCreatedCount,
    int DuplicateRatesSkippedCount,
    IReadOnlyList<Guid> CreatedDraftRateIds,
    string SummaryMessage);
