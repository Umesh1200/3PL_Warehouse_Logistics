using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// MDM-5.1 R03: Structured non-secret configuration validation, safe endpoint validation,
/// and multi-layer secret redaction (structural JSON + known secret values + auth patterns).
/// </summary>
public static class IntegrationSecretRedactor
{
    private static readonly string[] ForbiddenSecretKeyTokens =
    [
        "password", "passwd", "pwd", "secret", "apikey", "api_key", "token",
        "privatekey", "private_key", "clientsecret", "client_secret", "authorization",
        "bearer", "accesskey", "access_key", "passphrase", "credential", "signingkey",
        "signing_key", "sharedkey", "shared_key", "hmac"
    ];

    private static readonly Regex JsonSecretPairRegex = new(
        @"""([^""]*(?:secret|password|passwd|token|apikey|api_key|private_?key|client_?secret|authorization|access_?key|passphrase|credential)[^""]*)""\s*:\s*""([^""\\]*(?:\\.[^""\\]*)*)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex KeyValueSecretRegex = new(
        @"\b(secret|password|passwd|token|api[_-]?key|client[_-]?secret|access[_-]?key|x-api-key|authorization|passphrase)\b\s*[:=]\s*([^\s,;""'&}]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AuthSchemeRegex = new(
        @"\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex JwtRegex = new(
        @"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b",
        RegexOptions.Compiled);

    public static void ValidateSafeEndpointUrl(string? baseEndpointUrl, IntegrationEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(baseEndpointUrl))
            return;

        var trimmed = baseEndpointUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            throw new ValidationException("BaseEndpointUrl", "BaseEndpointUrl must be a valid absolute URL.");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ValidationException("BaseEndpointUrl", "BaseEndpointUrl must not embed username/password credentials.");

        if (uri.Scheme is not ("https" or "http"))
            throw new ValidationException("BaseEndpointUrl", "BaseEndpointUrl must use http or https scheme.");

        if (environment == IntegrationEnvironment.Production && uri.Scheme != Uri.UriSchemeHttps)
            throw new ValidationException("BaseEndpointUrl", "Production integration connections must use HTTPS BaseEndpointUrl.");

        // Block cloud metadata service IPs (SSRF protection) in all environments, and loopback in Production
        if (IPAddress.TryParse(uri.Host, out var ip))
        {
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254)
                throw new ValidationException("BaseEndpointUrl", "Link-local / cloud metadata endpoints are prohibited.");

            if (environment == IntegrationEnvironment.Production && IPAddress.IsLoopback(ip))
                throw new ValidationException("BaseEndpointUrl", "Loopback BaseEndpointUrl is prohibited for Production connections.");
        }
        else if (environment == IntegrationEnvironment.Production &&
                 uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("BaseEndpointUrl", "Localhost BaseEndpointUrl is prohibited for Production connections.");
        }
    }

    public static void ValidateNonSecretJsonDocument(string? json, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new ValidationException(fieldName, $"{fieldName} must be valid JSON.");
        }

        using (doc)
        {
            InspectElementForSecrets(doc.RootElement, fieldName);
        }
    }

    private static void InspectElementForSecrets(JsonElement element, string fieldName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    var normalizedName = prop.Name.Trim().ToLowerInvariant().Replace("-", string.Empty);
                    if (ForbiddenSecretKeyTokens.Any(tok => normalizedName.Contains(tok, StringComparison.Ordinal)))
                    {
                        throw new ValidationException(
                            fieldName,
                            $"{fieldName} must not contain secret or credential fields ('{prop.Name}'). Store secrets exclusively in the D4 Credential Vault.");
                    }
                    InspectElementForSecrets(prop.Value, fieldName);
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    InspectElementForSecrets(item, fieldName);
                }
                break;

            case JsonValueKind.String:
                var val = element.GetString();
                if (!string.IsNullOrEmpty(val) &&
                    (AuthSchemeRegex.IsMatch(val) || JwtRegex.IsMatch(val)))
                {
                    throw new ValidationException(
                        fieldName,
                        $"{fieldName} must not contain embedded bearer/basic tokens or JWT credentials. Store secrets exclusively in the D4 Credential Vault.");
                }
                break;
        }
    }

    public static string Redact(string? input, IEnumerable<string>? knownSecrets = null, int maxLength = 500)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var result = input.Trim();

        if (knownSecrets != null)
        {
            foreach (var secret in knownSecrets)
            {
                if (!string.IsNullOrEmpty(secret) && secret.Length >= 4)
                {
                    result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
                }
            }
        }

        result = JsonSecretPairRegex.Replace(result, "\"$1\":\"[REDACTED]\"");
        result = AuthSchemeRegex.Replace(result, "$1 [REDACTED]");
        result = JwtRegex.Replace(result, "[REDACTED_JWT]");
        result = KeyValueSecretRegex.Replace(result, "$1=[REDACTED]");

        return result.Length <= maxLength ? result : result[..maxLength];
    }
}
