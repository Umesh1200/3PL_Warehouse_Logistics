using System.Text.Json;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.1D / R04: Deterministic sandbox/local event dispatcher.
/// Enforces strict MDM-5.2 boundaries: NEVER marks ANY Production integration event as delivered
/// across ALL integration categories (Carrier, StatutoryCbms, StatutoryVcts, StatutoryFx, Storage,
/// Erp, Ecommerce, Webhook, Custom). Clearly labels sandbox outcomes as Simulated.
/// </summary>
public sealed class SandboxIntegrationEventDispatcher : IIntegrationEventDispatcher
{
    public static string RedactDiagnosticError(string? message, IEnumerable<string>? knownSecrets = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Dispatch failed.";
        return IntegrationSecretRedactor.Redact(message, knownSecrets, maxLength: 500);
    }

    public Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (connection.IsDeleted || !connection.IsActive || connection.Status != IntegrationConnectionStatus.Active)
        {
            return Task.FromResult(new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: true,
                ErrorCode: "CONNECTION_INACTIVE",
                RedactedMessage: $"Integration connection '{connection.ConnectionCode}' is not Active (status: '{connection.Status}').",
                IsSimulated: true,
                OutcomeMode: "RejectedInactive"));
        }

        // R04: Sandbox/mock dispatcher MUST NEVER mark ANY Production integration event as delivered.
        if (connection.Environment == IntegrationEnvironment.Production)
        {
            return Task.FromResult(new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: false,
                ErrorCode: "MDM_5_2_CONNECTOR_GATED",
                RedactedMessage: $"Production outbound delivery for category '{connection.Category}' is gated until MDM-5.2 approved live connector binding.",
                IsSimulated: true,
                OutcomeMode: "GatedProduction"));
        }

        try
        {
            using var doc = JsonDocument.Parse(outboxEvent.PayloadJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("simulateOutcome", out var outcomeEl))
            {
                var mode = outcomeEl.GetString()?.Trim().ToLowerInvariant();
                var customMsg = doc.RootElement.TryGetProperty("simulateMessage", out var msgEl)
                    ? msgEl.GetString()
                    : null;

                if (mode == "transient_failure")
                {
                    return Task.FromResult(new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: true,
                        ErrorCode: "SIMULATED_TRANSIENT_TIMEOUT",
                        RedactedMessage: RedactDiagnosticError(customMsg ?? "Simulated transient upstream 503 timeout."),
                        IsSimulated: true,
                        OutcomeMode: "Simulated"));
                }

                if (mode == "permanent_failure")
                {
                    return Task.FromResult(new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: "SIMULATED_PERMANENT_SCHEMA_ERROR",
                        RedactedMessage: RedactDiagnosticError(customMsg ?? "Simulated permanent 400 payload rejection."),
                        IsSimulated: true,
                        OutcomeMode: "Simulated"));
                }

                if (mode == "fail_until_replay" && outboxEvent.ReplayCount == 0)
                {
                    return Task.FromResult(new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: "SIMULATED_DLQ_UNTIL_REPLAY",
                        RedactedMessage: RedactDiagnosticError(customMsg ?? "Simulated permanent failure requiring operator DLQ replay."),
                        IsSimulated: true,
                        OutcomeMode: "Simulated"));
                }
            }
        }
        catch (JsonException)
        {
            return Task.FromResult(new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: false,
                ErrorCode: "INVALID_PAYLOAD_JSON",
                RedactedMessage: "Outbox payload is not valid JSON.",
                IsSimulated: true,
                OutcomeMode: "Simulated"));
        }

        return Task.FromResult(new IntegrationDispatchResult(
            IsSuccess: true,
            IsTransientFailure: false,
            RedactedMessage: "Simulated sandbox delivery accepted (non-production).",
            IsSimulated: true,
            OutcomeMode: "Simulated"));
    }
}
