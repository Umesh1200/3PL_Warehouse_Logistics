using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2: Applies vaulted credentials (resolved exclusively via ICredentialVaultService)
/// and idempotency/correlation headers to outbound external connector HTTP requests.
/// Never reads secrets from appsettings.json or logs plaintext secrets.
/// </summary>
public static class ExternalConnectorAuthHelper
{
    public static (bool IsOk, string? ErrorCode, string? ErrorMessage) ApplyOutboundHeaders(
        HttpRequestMessage request,
        IntegrationConnection connection,
        string rawBody,
        string idempotencyKey,
        string correlationId,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlationId);
        request.Headers.TryAddWithoutValidation("X-Integration-Connection", connection.ConnectionCode);

        if (connection.AuthType == IntegrationAuthType.None)
        {
            return (true, null, null);
        }

        var primary = activeSecrets.FirstOrDefault(s => s.Slot == CredentialSecretSlot.Primary)
                      ?? activeSecrets.FirstOrDefault();
        if (primary == null || string.IsNullOrWhiteSpace(primary.PlaintextSecret))
        {
            return (false, "VAULT_CREDENTIAL_MISSING",
                $"No active vaulted credential is available for connection '{connection.ConnectionCode}' (authType={connection.AuthType}).");
        }

        var secret = primary.PlaintextSecret;
        switch (connection.AuthType)
        {
            case IntegrationAuthType.ApiKey:
                request.Headers.TryAddWithoutValidation("X-Api-Key", secret);
                break;

            case IntegrationAuthType.BearerToken:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                break;

            case IntegrationAuthType.OAuth2ClientCredentials:
                return (false, "OAUTH2_TOKEN_EXCHANGE_NOT_IMPLEMENTED",
                    "OAuth2 client-credentials token exchange is deferred until an approved partner specification requires it; use BearerToken for pre-provisioned vaulted bearer tokens.");

            case IntegrationAuthType.BasicAuth:
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", b64);
                break;

            case IntegrationAuthType.HmacSharedSecret:
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                var nonce = Guid.NewGuid().ToString("N");
                var canonical = $"{timestamp}.{nonce}.{rawBody}";
                using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
                {
                    var sigBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical));
                    var sigHex = Convert.ToHexString(sigBytes).ToLowerInvariant();
                    request.Headers.TryAddWithoutValidation("X-Webhook-Timestamp", timestamp);
                    request.Headers.TryAddWithoutValidation("X-Webhook-Nonce", nonce);
                    request.Headers.TryAddWithoutValidation("X-Webhook-Signature", $"sha256={sigHex}");
                }
                break;

            default:
                return (false, "UNSUPPORTED_AUTH_TYPE", $"AuthType '{connection.AuthType}' is not supported by this HTTP connector.");
        }

        return (true, null, null);
    }

    public static bool IsTransientHttpStatus(int statusCode)
        => statusCode == 408 || statusCode == 429 || statusCode >= 500;
}
