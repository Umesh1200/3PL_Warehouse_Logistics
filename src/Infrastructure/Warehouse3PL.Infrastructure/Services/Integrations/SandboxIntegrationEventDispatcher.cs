using System.Text.Json;
using System.Text.RegularExpressions;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.1D: Deterministic sandbox/local event dispatcher.
/// Enforces strict MDM-5.2 boundaries: never submits live CBMS, VCTS, NRB FX, or commercial courier payloads.
/// Supports deterministic simulation directives in payload JSON for automated outbox/DLQ verification.
/// </summary>
public sealed class SandboxIntegrationEventDispatcher : IIntegrationEventDispatcher
{
    private static readonly Regex SecretRedactionRegex = new(
        @"(?i)(Bearer\s+[A-Za-z0-9._\-]+|sk_[A-Za-z0-9_\-]+|secret[=:]\s*[^\s,;""']+|password[=:]\s*[^\s,;""']+|api[_-]?key[=:]\s*[^\s,;""']+)",
        RegexOptions.Compiled);

    public static string RedactDiagnosticError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Dispatch failed.";
        return SecretRedactionRegex.Replace(message.Trim(), "[REDACTED]");
    }

    public Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        CancellationToken cancellationToken = default)
    {
        if (!connection.IsActive || connection.Status != IntegrationConnectionStatus.Active)
        {
            return Task.FromResult(new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: true,
                ErrorCode: "CONNECTION_INACTIVE",
                RedactedMessage: $"Integration connection '{connection.ConnectionCode}' is not Active (status: '{connection.Status}')."));
        }

        // Strict MDM-5.2 statutory/external connector boundary: never fabricate live statutory submissions
        if (connection.Category is IntegrationCategory.StatutoryCbms
            or IntegrationCategory.StatutoryVcts
            or IntegrationCategory.StatutoryFx
            && connection.Environment == IntegrationEnvironment.Production)
        {
            return Task.FromResult(new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: false,
                ErrorCode: "MDM_5_2_CONNECTOR_GATED",
                RedactedMessage: $"Live statutory submission for '{connection.Category}' is gated until MDM-5.2 provider approval (D2)."));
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
                        RedactedMessage: RedactDiagnosticError(customMsg ?? "Simulated transient upstream 503 timeout.")));
                }

                if (mode == "permanent_failure")
                {
                    return Task.FromResult(new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: "SIMULATED_PERMANENT_SCHEMA_ERROR",
                        RedactedMessage: RedactDiagnosticError(customMsg ?? "Simulated permanent 400 payload rejection.")));
                }

                if (mode == "fail_until_replay" && outboxEvent.ReplayCount == 0)
                {
                    return Task.FromResult(new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: "SIMULATED_DLQ_UNTIL_REPLAY",
                        RedactedMessage: RedactDiagnosticError(customMsg ?? "Simulated permanent failure requiring operator DLQ replay.")));
                }
            }
        }
        catch (JsonException)
        {
            return Task.FromResult(new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: false,
                ErrorCode: "INVALID_PAYLOAD_JSON",
                RedactedMessage: "Outbox payload is not valid JSON."));
        }

        return Task.FromResult(new IntegrationDispatchResult(
            IsSuccess: true,
            IsTransientFailure: false));
    }
}
