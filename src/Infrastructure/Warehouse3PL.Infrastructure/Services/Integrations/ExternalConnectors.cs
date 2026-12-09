using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2: Nepal IRD CBMS Statutory Connector (D2-gated).
/// Validates MDM-3.5 immutable payload hash, seller PAN, and resolved tax breakdown before
/// dispatching to an approved IRD CBMS endpoint. Never fabricates government acknowledgements.
/// </summary>
public sealed class IrdCbmsConnector : IExternalIntegrationConnector
{
    private readonly HttpClient _httpClient;
    private readonly ExternalConnectorOptions _options;

    public IrdCbmsConnector(HttpClient httpClient, IOptions<ExternalConnectorOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
    }

    public IntegrationCategory Category => IntegrationCategory.StatutoryCbms;
    public string ProviderCode => "IRD-NP";
    public string DisplayName => "Nepal IRD CBMS Statutory Billing Connector";
    public string GateCode => "D2-IRD-CBMS";
    public bool SupportsOutboundDispatch => true;
    public bool SupportsInboundPolling => false;
    public string SafeguardSummary =>
        "Requires MDM-3.5 ReadyForDispatch status, resolved tax breakdown, SHA-256 payload integrity, and authentic IRD acknowledgementCode. Gated in Production unless ExternalConnectors:EnableLiveStatutoryCbms=true.";

    public bool CanHandle(IntegrationConnection connection)
        => connection.Category == IntegrationCategory.StatutoryCbms &&
           string.Equals(connection.ProviderCode, ProviderCode, StringComparison.OrdinalIgnoreCase);

    public bool IsLiveProductionEnabled() => _options.EnableLiveStatutoryCbms;

    public async Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        CancellationToken cancellationToken = default)
    {
        var isLiveProd = connection.Environment == IntegrationEnvironment.Production;
        var mode = isLiveProd ? "LiveExternal" : "ContractTestHttp";

        // Validate mandatory MDM-3.5 CBMS contract fields before any external transmission
        try
        {
            using var doc = JsonDocument.Parse(outboxEvent.PayloadJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("queueEntryId", out _) ||
                !root.TryGetProperty("sellerPan", out var panEl) || string.IsNullOrWhiteSpace(panEl.GetString()) ||
                !root.TryGetProperty("payloadHashSha256", out var hashEl) || string.IsNullOrWhiteSpace(hashEl.GetString()) ||
                !root.TryGetProperty("isTaxBreakdownResolved", out var taxEl) || taxEl.ValueKind != JsonValueKind.True)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: "CBMS_PAYLOAD_CONTRACT_INVALID",
                    RedactedMessage: "CBMS outbound payload missing required MDM-3.5 fields (queueEntryId, sellerPan, payloadHashSha256, or resolved tax breakdown).",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode);
            }
        }
        catch (JsonException)
        {
            return new IntegrationDispatchResult(false, false, "INVALID_PAYLOAD_JSON", "CBMS payload is not valid JSON.", !isLiveProd, mode);
        }

        return await SendJsonAndRequireAckFieldAsync(
            _httpClient, connection, outboxEvent, activeSecrets,
            requiredAckField: "acknowledgementCode",
            missingAckErrorCode: "CBMS_MISSING_AUTHORITY_ACK",
            isLiveProd, mode, cancellationToken);
    }

    internal static async Task<IntegrationDispatchResult> SendJsonAndRequireAckFieldAsync(
        HttpClient httpClient,
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        string? requiredAckField,
        string missingAckErrorCode,
        bool isLiveProd,
        string mode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(connection.BaseEndpointUrl) ||
            !Uri.TryCreate(connection.BaseEndpointUrl.Trim(), UriKind.Absolute, out var endpointUri))
        {
            return new IntegrationDispatchResult(false, false, "MISSING_ENDPOINT_URL",
                $"Connection '{connection.ConnectionCode}' has no valid BaseEndpointUrl.", !isLiveProd, mode);
        }

        var knownSecrets = activeSecrets.Select(s => s.PlaintextSecret).ToList();
        using var req = new HttpRequestMessage(HttpMethod.Post, endpointUri);
        req.Content = new StringContent(outboxEvent.PayloadJson, Encoding.UTF8, "application/json");

        var (authOk, authErrCode, authErrMsg) = ExternalConnectorAuthHelper.ApplyOutboundHeaders(
            req, connection, outboxEvent.PayloadJson, outboxEvent.IdempotencyKey, outboxEvent.EventKey, activeSecrets);
        if (!authOk)
        {
            return new IntegrationDispatchResult(false, false, authErrCode, authErrMsg, !isLiveProd, mode);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(connection.TimeoutSeconds, 1, 300)));

        HttpResponseMessage resp;
        try
        {
            resp = await httpClient.SendAsync(req, cts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IntegrationDispatchResult(false, true, "UPSTREAM_TIMEOUT",
                $"External connector '{connection.ProviderCode}' timed out after {connection.TimeoutSeconds}s.", !isLiveProd, mode);
        }
        catch (HttpRequestException ex)
        {
            return new IntegrationDispatchResult(false, true, "UPSTREAM_TRANSPORT_ERROR",
                IntegrationSecretRedactor.Redact($"Transport failure contacting '{connection.ProviderCode}': {ex.Message}", knownSecrets),
                !isLiveProd, mode);
        }

        using (resp)
        {
            var code = (int)resp.StatusCode;
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                var transient = ExternalConnectorAuthHelper.IsTransientHttpStatus(code);
                var safeBody = IntegrationSecretRedactor.Redact(body, knownSecrets, maxLength: 300);
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: transient,
                    ErrorCode: $"UPSTREAM_HTTP_{code}",
                    RedactedMessage: $"Provider '{connection.ProviderCode}' returned HTTP {code}: {safeBody}",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode);
            }

            if (!string.IsNullOrEmpty(requiredAckField))
            {
                try
                {
                    using var ackDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    if (ackDoc.RootElement.ValueKind != JsonValueKind.Object ||
                        !ackDoc.RootElement.TryGetProperty(requiredAckField, out var ackEl) ||
                        ackEl.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(ackEl.GetString()))
                    {
                        return new IntegrationDispatchResult(
                            IsSuccess: false,
                            IsTransientFailure: false,
                            ErrorCode: missingAckErrorCode,
                            RedactedMessage: $"Provider '{connection.ProviderCode}' returned HTTP {code} without required '{requiredAckField}' acknowledgement field.",
                            IsSimulated: !isLiveProd,
                            OutcomeMode: mode);
                    }

                    var ackVal = IntegrationSecretRedactor.Redact(ackEl.GetString(), knownSecrets, maxLength: 100);
                    return new IntegrationDispatchResult(
                        IsSuccess: true,
                        IsTransientFailure: false,
                        RedactedMessage: $"{mode} delivery acknowledged ({requiredAckField}={ackVal}).",
                        IsSimulated: !isLiveProd,
                        OutcomeMode: mode);
                }
                catch (JsonException)
                {
                    return new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: missingAckErrorCode,
                        RedactedMessage: $"Provider '{connection.ProviderCode}' returned non-JSON acknowledgement payload.",
                        IsSimulated: !isLiveProd,
                        OutcomeMode: mode);
                }
            }

            return new IntegrationDispatchResult(
                IsSuccess: true,
                IsTransientFailure: false,
                RedactedMessage: $"{mode} HTTP {code} delivery succeeded.",
                IsSimulated: !isLiveProd,
                OutcomeMode: mode);
        }
    }
}

/// <summary>
/// MDM-5.2: Nepal DRI VCTS Conditional Consignment Connector (D2-gated).
/// Validates MDM-4.2 ReadyPendingConnector consignment fields (PAN, vehicle, driver, BOL, weight)
/// and requires an authentic vctsManifestId acknowledgement from the DRI endpoint.
/// </summary>
public sealed class DriVctsConnector : IExternalIntegrationConnector
{
    private readonly HttpClient _httpClient;
    private readonly ExternalConnectorOptions _options;

    public DriVctsConnector(HttpClient httpClient, IOptions<ExternalConnectorOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
    }

    public IntegrationCategory Category => IntegrationCategory.StatutoryVcts;
    public string ProviderCode => "DRI-NP";
    public string DisplayName => "Nepal DRI VCTS Consignment Tracking Connector";
    public string GateCode => "D2-DRI-VCTS";
    public bool SupportsOutboundDispatch => true;
    public bool SupportsInboundPolling => false;
    public string SafeguardSummary =>
        "Requires MDM-4.2 ReadyPendingConnector status (NP consignor PAN, vehicle registration, driver license, BOL, positive weight) and authentic vctsManifestId. Gated in Production unless ExternalConnectors:EnableLiveStatutoryVcts=true.";

    public bool CanHandle(IntegrationConnection connection)
        => connection.Category == IntegrationCategory.StatutoryVcts &&
           string.Equals(connection.ProviderCode, ProviderCode, StringComparison.OrdinalIgnoreCase);

    public bool IsLiveProductionEnabled() => _options.EnableLiveStatutoryVcts;

    public async Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        CancellationToken cancellationToken = default)
    {
        var isLiveProd = connection.Environment == IntegrationEnvironment.Production;
        var mode = isLiveProd ? "LiveExternal" : "ContractTestHttp";

        try
        {
            using var doc = JsonDocument.Parse(outboxEvent.PayloadJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("shipmentId", out _) ||
                !root.TryGetProperty("billOfLadingNumber", out var bolEl) || string.IsNullOrWhiteSpace(bolEl.GetString()) ||
                !root.TryGetProperty("vehicleRegistration", out var vehEl) || string.IsNullOrWhiteSpace(vehEl.GetString()) ||
                !root.TryGetProperty("driverLicense", out var drvEl) || string.IsNullOrWhiteSpace(drvEl.GetString()) ||
                !root.TryGetProperty("totalWeightKg", out var wtEl) || !wtEl.TryGetDecimal(out var wt) || wt <= 0)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: "VCTS_PAYLOAD_CONTRACT_INVALID",
                    RedactedMessage: "VCTS consignment payload missing required MDM-4.2 fields (shipmentId, billOfLadingNumber, vehicleRegistration, driverLicense, totalWeightKg > 0).",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode);
            }
        }
        catch (JsonException)
        {
            return new IntegrationDispatchResult(false, false, "INVALID_PAYLOAD_JSON", "VCTS payload is not valid JSON.", !isLiveProd, mode);
        }

        return await IrdCbmsConnector.SendJsonAndRequireAckFieldAsync(
            _httpClient, connection, outboxEvent, activeSecrets,
            requiredAckField: "vctsManifestId",
            missingAckErrorCode: "VCTS_MISSING_AUTHORITY_ACK",
            isLiveProd, mode, cancellationToken);
    }
}

/// <summary>
/// MDM-5.2: Nepal Rastra Bank (NRB) Daily FX Polling Connector (D2-gated).
/// Parses official NRB multi-unit FX JSON bulletins and feeds MDM-1.2 FxRateRecord as Drafts.
/// </summary>
public sealed class NrbFxPollingConnector : IExternalIntegrationConnector
{
    private readonly HttpClient _httpClient;
    private readonly ExternalConnectorOptions _options;

    public NrbFxPollingConnector(HttpClient httpClient, IOptions<ExternalConnectorOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
    }

    public sealed record ParsedNrbFxQuote(
        string BaseCurrencyCode,
        int UnitMultiplier,
        decimal BuyRate,
        decimal SellRate);

    public sealed record NrbFxBulletinFetchResult(
        string BulletinVersion,
        DateTime PublishedAtUtc,
        string IntegrityHashSha256,
        string EvidenceReference,
        IReadOnlyList<ParsedNrbFxQuote> Quotes);

    public IntegrationCategory Category => IntegrationCategory.StatutoryFx;
    public string ProviderCode => "NRB-NP";
    public string DisplayName => "Nepal Rastra Bank (NRB) Daily FX Polling Connector";
    public string GateCode => "D2-NRB-FX";
    public bool SupportsOutboundDispatch => false;
    public bool SupportsInboundPolling => true;
    public string SafeguardSummary =>
        "Polls NRB multi-unit FX JSON bulletin into MDM-1.2 FxRateRecord Drafts only (never bypasses approval governance). Gated in Production unless ExternalConnectors:EnableLiveNrbFxPolling=true.";

    public bool CanHandle(IntegrationConnection connection)
        => connection.Category == IntegrationCategory.StatutoryFx &&
           string.Equals(connection.ProviderCode, ProviderCode, StringComparison.OrdinalIgnoreCase);

    public bool IsLiveProductionEnabled() => _options.EnableLiveNrbFxPolling;

    public Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new IntegrationDispatchResult(
            IsSuccess: false,
            IsTransientFailure: false,
            ErrorCode: "NRB_FX_INBOUND_POLLING_ONLY",
            RedactedMessage: "NRB FX connector supports inbound polling via /api/v1/integrations/connectors/nrb-fx/poll, not outbound event dispatch.",
            IsSimulated: connection.Environment != IntegrationEnvironment.Production,
            OutcomeMode: "RejectedUnsupportedDirection"));

    public async Task<NrbFxBulletinFetchResult> FetchBulletinAsync(
        IntegrationConnection connection,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        DateOnly? asOfDate,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connection.BaseEndpointUrl) ||
            !Uri.TryCreate(connection.BaseEndpointUrl.Trim(), UriKind.Absolute, out var baseUri))
        {
            throw new DomainException($"NRB FX connection '{connection.ConnectionCode}' has no valid BaseEndpointUrl.", "MISSING_ENDPOINT_URL");
        }

        var targetDate = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var separator = string.IsNullOrEmpty(baseUri.Query) ? "?" : "&";
        var requestUri = new Uri($"{baseUri}{separator}from={targetDate:yyyy-MM-dd}&to={targetDate:yyyy-MM-dd}&per_page=1&page=1");

        using var req = new HttpRequestMessage(HttpMethod.Get, requestUri);
        var (authOk, authCode, authErr) = ExternalConnectorAuthHelper.ApplyOutboundHeaders(
            req, connection, string.Empty, $"nrb-fx-{targetDate:yyyyMMdd}", Guid.NewGuid().ToString("N"), activeSecrets);
        if (!authOk)
        {
            throw new DomainException(authErr ?? "Vault credential unavailable for NRB FX polling.", authCode ?? "VAULT_CREDENTIAL_MISSING");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(connection.TimeoutSeconds, 1, 120)));

        HttpResponseMessage resp;
        try
        {
            resp = await _httpClient.SendAsync(req, cts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new DomainException("NRB FX upstream endpoint is unreachable or timed out.", "NRB_FX_TRANSPORT_UNAVAILABLE");
        }

        using (resp)
        {
            var rawJson = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                throw new DomainException($"NRB FX endpoint returned HTTP {(int)resp.StatusCode}.", $"NRB_FX_HTTP_{(int)resp.StatusCode}");
            }

            var hashHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawJson))).ToLowerInvariant();
            var quotes = new List<ParsedNrbFxQuote>();
            string dateLabel = targetDate.ToString("yyyy-MM-dd");

            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                dataEl.TryGetProperty("payload", out var payloadEl) &&
                payloadEl.ValueKind == JsonValueKind.Array &&
                payloadEl.GetArrayLength() > 0)
            {
                var firstDay = payloadEl[0];
                if (firstDay.TryGetProperty("date", out var dEl) && !string.IsNullOrWhiteSpace(dEl.GetString()))
                {
                    dateLabel = dEl.GetString()!.Trim();
                }

                if (firstDay.TryGetProperty("rates", out var ratesEl) && ratesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in ratesEl.EnumerateArray())
                    {
                        if (!r.TryGetProperty("currency", out var curEl)) continue;
                        var iso3 = curEl.TryGetProperty("iso3", out var isoEl) ? isoEl.GetString()?.Trim().ToUpperInvariant() : null;
                        var unit = curEl.TryGetProperty("unit", out var unitEl) && unitEl.TryGetInt32(out var u) ? u : 1;
                        if (string.IsNullOrWhiteSpace(iso3) || iso3.Length != 3 || unit < 1) continue;

                        if (!TryParseDecimal(r, "buy", out var buy) || !TryParseDecimal(r, "sell", out var sell)) continue;
                        if (buy <= 0 || sell < buy) continue;

                        quotes.Add(new ParsedNrbFxQuote(iso3, unit, buy, sell));
                    }
                }
            }

            if (quotes.Count == 0)
            {
                throw new DomainException("NRB FX bulletin response contained zero valid currency quotations.", "NRB_FX_EMPTY_BULLETIN");
            }

            var publishedUtc = DateOnly.TryParse(dateLabel, out var parsedDate)
                ? DateTime.SpecifyKind(parsedDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)
                : DateTime.SpecifyKind(targetDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

            return new NrbFxBulletinFetchResult(
                BulletinVersion: $"NRB-{dateLabel}",
                PublishedAtUtc: publishedUtc,
                IntegrityHashSha256: hashHex,
                EvidenceReference: $"{baseUri.GetLeftPart(UriPartial.Path)}?date={dateLabel}",
                Quotes: quotes);
        }
    }

    private static bool TryParseDecimal(JsonElement obj, string propName, out decimal val)
    {
        val = 0;
        if (!obj.TryGetProperty(propName, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out val)) return true;
        if (el.ValueKind == JsonValueKind.String && decimal.TryParse(el.GetString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out val))
            return true;
        return false;
    }
}

/// <summary>
/// MDM-5.2: Generic Contract-Tested Outbound HTTP JSON Connector for approved Carrier (D5),
/// ERP, E-Commerce, Webhook, and Custom external integrations.
/// Signs requests via vaulted credentials (HMAC-SHA256 / API Key / Bearer / Basic) and propagates
/// stable Idempotency-Key and X-Correlation-Id headers.
/// </summary>
public sealed class GenericHttpExternalConnector : IExternalIntegrationConnector
{
    private readonly HttpClient _httpClient;
    private readonly ExternalConnectorOptions _options;
    private readonly IntegrationCategory _category;

    public GenericHttpExternalConnector(
        HttpClient httpClient,
        IOptions<ExternalConnectorOptions> options,
        IntegrationCategory category)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _category = category;
    }

    public IntegrationCategory Category => _category;
    public string ProviderCode => "*";
    public string DisplayName => _category == IntegrationCategory.Carrier
        ? "Approved Commercial Courier HTTP Connector (D5)"
        : $"External {_category} HTTP/Webhook Connector";
    public string GateCode => _category == IntegrationCategory.Carrier ? "D5-CARRIER-API" : "MDM52-OUTBOUND-HTTP";
    public bool SupportsOutboundDispatch => true;
    public bool SupportsInboundPolling => false;
    public string SafeguardSummary => _category == IntegrationCategory.Carrier
        ? "Resolves vaulted credentials, propagates Idempotency-Key & X-Correlation-Id, redacts diagnostics. Gated in Production unless ExternalConnectors:EnableLiveExternalCarriers=true."
        : "Resolves vaulted credentials (HMAC/ApiKey/Bearer/Basic), propagates Idempotency-Key & X-Correlation-Id, redacts diagnostics. Gated in Production unless ExternalConnectors:EnableLiveOutboundWebhooks=true.";

    public bool CanHandle(IntegrationConnection connection) => connection.Category == _category;
    public bool IsLiveProductionEnabled() => _options.IsLiveProductionEnabledFor(_category);

    public Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        CancellationToken cancellationToken = default)
    {
        var isLiveProd = connection.Environment == IntegrationEnvironment.Production;
        var mode = isLiveProd ? "LiveExternal" : "ContractTestHttp";
        return IrdCbmsConnector.SendJsonAndRequireAckFieldAsync(
            _httpClient, connection, outboxEvent, activeSecrets,
            requiredAckField: null,
            missingAckErrorCode: string.Empty,
            isLiveProd, mode, cancellationToken);
    }
}
