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
/// dispatching to an approved IRD CBMS endpoint. Never fabricates government acknowledgements
/// and halts blind retries on ambiguous transport/timeout outcomes (F03).
/// </summary>
public sealed class IrdCbmsConnector : IExternalIntegrationConnector
{
    private readonly IExternalConnectorHttpClientFactory _httpFactory;
    private readonly ExternalConnectorOptions _options;

    public IrdCbmsConnector(IExternalConnectorHttpClientFactory httpFactory, IOptions<ExternalConnectorOptions> options)
    {
        _httpFactory = httpFactory;
        _options = options.Value;
    }

    public IrdCbmsConnector(HttpClient httpClient, IOptions<ExternalConnectorOptions> options)
        : this(new ExternalConnectorHttpClientFactory(httpClient), options) { }

    public IntegrationCategory Category => IntegrationCategory.StatutoryCbms;
    public string ProviderCode => "IRD-NP";
    public string DisplayName => "Nepal IRD CBMS Statutory Billing Connector";
    public string GateCode => "D2-IRD-CBMS";
    public bool SupportsOutboundDispatch => true;
    public bool SupportsInboundPolling => false;
    public string SafeguardSummary =>
        "Requires MDM-3.5 ReadyForDispatch status, eligible non-Draft/non-Voided source document, resolved tax breakdown, SHA-256 payload integrity, HTTPS/SSRF policy, and authentic IRD acknowledgementCode. Gated in Production unless ExternalConnectors:EnableLiveStatutoryCbms=true.";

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
            _httpFactory.GetClient(connection.Environment), _options, connection, outboxEvent, activeSecrets,
            requiredAckField: "acknowledgementCode",
            missingAckErrorCode: "CBMS_MISSING_AUTHORITY_ACK",
            isStatutory: true,
            isLiveProd, mode, cancellationToken);
    }

    internal static string ResolveCorrelationId(IntegrationOutboxEvent outboxEvent)
    {
        try
        {
            using var doc = JsonDocument.Parse(outboxEvent.PayloadJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("correlationId", out var el) &&
                el.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(el.GetString()))
            {
                return el.GetString()!.Trim();
            }
        }
        catch (JsonException) { }

        return outboxEvent.EventKey;
    }

    internal static async Task<IntegrationDispatchResult> SendJsonAndRequireAckFieldAsync(
        HttpClient httpClient,
        ExternalConnectorOptions options,
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        IReadOnlyList<ResolvedActiveSecret> activeSecrets,
        string? requiredAckField,
        string missingAckErrorCode,
        bool isStatutory,
        bool isLiveProd,
        string mode,
        CancellationToken cancellationToken)
    {
        var epCheck = await ExternalEndpointSecurityPolicy.ValidateAsync(connection, options, cancellationToken);
        if (!epCheck.IsAllowed || epCheck.ValidatedUri == null)
        {
            return new IntegrationDispatchResult(
                IsSuccess: false,
                IsTransientFailure: false,
                ErrorCode: epCheck.ErrorCode ?? "ENDPOINT_BLOCKED",
                RedactedMessage: epCheck.ErrorMessage ?? "External endpoint rejected by security policy.",
                IsSimulated: !isLiveProd,
                OutcomeMode: "RejectedEndpoint");
        }

        var knownSecrets = activeSecrets.Select(s => s.PlaintextSecret).ToList();
        var correlationId = ResolveCorrelationId(outboxEvent);
        using var req = new HttpRequestMessage(HttpMethod.Post, epCheck.ValidatedUri);
        req.Content = new StringContent(outboxEvent.PayloadJson, Encoding.UTF8, "application/json");

        var (authOk, authErrCode, authErrMsg) = ExternalConnectorAuthHelper.ApplyOutboundHeaders(
            req, connection, outboxEvent.PayloadJson, outboxEvent.IdempotencyKey, correlationId, activeSecrets);
        if (!authOk)
        {
            return new IntegrationDispatchResult(false, false, authErrCode, authErrMsg, !isLiveProd, mode);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(connection.TimeoutSeconds, 1, 300)));

        HttpResponseMessage resp;
        try
        {
            resp = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (isStatutory)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                    RedactedMessage: $"Statutory connector '{connection.ProviderCode}' timed out after {connection.TimeoutSeconds}s; remote acceptance is ambiguous and automatic retry is halted pending reconciliation.",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode,
                    IsAmbiguousOutcome: true);
            }

            return new IntegrationDispatchResult(false, true, "UPSTREAM_TIMEOUT",
                $"External connector '{connection.ProviderCode}' timed out after {connection.TimeoutSeconds}s.", !isLiveProd, mode);
        }
        catch (HttpRequestException)
        {
            if (isStatutory)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                    RedactedMessage: $"Statutory connector '{connection.ProviderCode}' encountered a transport failure after send; remote acceptance is ambiguous and automatic retry is halted pending reconciliation.",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode,
                    IsAmbiguousOutcome: true);
            }

            return new IntegrationDispatchResult(false, true, "UPSTREAM_TRANSPORT_ERROR",
                $"Transport failure contacting external connector '{connection.ProviderCode}'.", !isLiveProd, mode);
        }

        using (resp)
        {
            var code = (int)resp.StatusCode;

            // F02: Strictly block 3xx redirects so redirects can never bypass SSRF validation or forward vaulted headers
            if (ExternalEndpointSecurityPolicy.IsRedirectStatus(code))
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: "UPSTREAM_REDIRECT_BLOCKED",
                    RedactedMessage: $"Provider '{connection.ProviderCode}' returned HTTP {code} redirect, which is blocked by endpoint security policy.",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode);
            }

            string body;
            try
            {
                body = await ExternalEndpointSecurityPolicy.ReadBoundedResponseBodyAsync(
                    resp.Content, ExternalEndpointSecurityPolicy.DefaultMaxResponseBytes, cts.Token);
            }
            catch (Exception ex) when ((ex is OperationCanceledException or IOException or HttpRequestException) && !cancellationToken.IsCancellationRequested)
            {
                if (isStatutory)
                {
                    return new IntegrationDispatchResult(false, false, StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                        $"Statutory connector '{connection.ProviderCode}' failed reading acknowledgement body ({ex.GetType().Name}); remote acceptance is ambiguous and reconciliation is required.",
                        !isLiveProd, mode, IsAmbiguousOutcome: true);
                }
                return new IntegrationDispatchResult(false, true, "UPSTREAM_RESPONSE_TIMEOUT",
                    $"External connector '{connection.ProviderCode}' failed reading response body ({ex.GetType().Name}).", !isLiveProd, mode);
            }

            if (!resp.IsSuccessStatusCode)
            {
                var transient = ExternalConnectorAuthHelper.IsTransientHttpStatus(code);
                // T01: Statutory HTTP 408 / 429 / 5xx responses are classified conservatively as ambiguous
                // unless an approved provider contract guarantees definitive non-acceptance!
                if (isStatutory && transient)
                {
                    return new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: StatutoryDispatchValidator.AmbiguousOutcomeErrorCode,
                        RedactedMessage: $"Statutory provider '{connection.ProviderCode}' returned HTTP {code} (response body redacted); remote acceptance is ambiguous and automatic retry is halted pending reconciliation.",
                        IsSimulated: !isLiveProd,
                        OutcomeMode: mode,
                        IsAmbiguousOutcome: true);
                }

                // F06: Data minimization & diagnostic redaction — do not echo raw upstream response bodies into persisted diagnostics
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: transient,
                    ErrorCode: $"UPSTREAM_HTTP_{code}",
                    RedactedMessage: $"Provider '{connection.ProviderCode}' rejected request with HTTP {code} (response body redacted).",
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
                        // T01: HTTP 2xx with missing acknowledgement on a statutory endpoint is ambiguous (remote may have accepted!)
                        return new IntegrationDispatchResult(
                            IsSuccess: false,
                            IsTransientFailure: false,
                            ErrorCode: isStatutory ? StatutoryDispatchValidator.AmbiguousOutcomeErrorCode : missingAckErrorCode,
                            RedactedMessage: $"Provider '{connection.ProviderCode}' returned HTTP {code} without required '{requiredAckField}' acknowledgement field ({missingAckErrorCode}); reconciliation required.",
                            IsSimulated: !isLiveProd,
                            OutcomeMode: mode,
                            IsAmbiguousOutcome: isStatutory);
                    }

                    var ackVal = IntegrationSecretRedactor.Redact(ackEl.GetString(), knownSecrets, maxLength: 100);
                    return new IntegrationDispatchResult(
                        IsSuccess: true,
                        IsTransientFailure: false,
                        RedactedMessage: $"{mode} delivery acknowledged ({requiredAckField}={ackVal}).",
                        IsSimulated: !isLiveProd,
                        OutcomeMode: mode,
                        ProviderAcknowledgementId: ackVal);
                }
                catch (JsonException)
                {
                    // T01: HTTP 2xx with malformed/non-JSON acknowledgement on a statutory endpoint is ambiguous!
                    return new IntegrationDispatchResult(
                        IsSuccess: false,
                        IsTransientFailure: false,
                        ErrorCode: isStatutory ? StatutoryDispatchValidator.AmbiguousOutcomeErrorCode : missingAckErrorCode,
                        RedactedMessage: $"Provider '{connection.ProviderCode}' returned HTTP {code} with malformed/non-JSON acknowledgement payload ({missingAckErrorCode}); reconciliation required.",
                        IsSimulated: !isLiveProd,
                        OutcomeMode: mode,
                        IsAmbiguousOutcome: isStatutory);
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
/// Validates MDM-4.2 ReadyPendingConnector consignment fields (NP facility, legal entity PAN,
/// active vehicle, active driver, BOL, positive weight) and requires an authentic vctsManifestId
/// acknowledgement from the DRI endpoint. Halts blind retries on ambiguous outcomes (F03).
/// </summary>
public sealed class DriVctsConnector : IExternalIntegrationConnector
{
    private readonly IExternalConnectorHttpClientFactory _httpFactory;
    private readonly ExternalConnectorOptions _options;

    public DriVctsConnector(IExternalConnectorHttpClientFactory httpFactory, IOptions<ExternalConnectorOptions> options)
    {
        _httpFactory = httpFactory;
        _options = options.Value;
    }

    public DriVctsConnector(HttpClient httpClient, IOptions<ExternalConnectorOptions> options)
        : this(new ExternalConnectorHttpClientFactory(httpClient), options) { }

    public IntegrationCategory Category => IntegrationCategory.StatutoryVcts;
    public string ProviderCode => "DRI-NP";
    public string DisplayName => "Nepal DRI VCTS Consignment Tracking Connector";
    public string GateCode => "D2-DRI-VCTS";
    public bool SupportsOutboundDispatch => true;
    public bool SupportsInboundPolling => false;
    public string SafeguardSummary =>
        "Requires MDM-4.2 ReadyPendingConnector status (active NP facility, issuing legal entity PAN, active vehicle registration, active driver license, BOL, positive weight), HTTPS/SSRF policy, and authentic vctsManifestId. Gated in Production unless ExternalConnectors:EnableLiveStatutoryVcts=true.";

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
                !root.TryGetProperty("consignorPan", out var panEl) || string.IsNullOrWhiteSpace(panEl.GetString()) ||
                !root.TryGetProperty("billOfLadingNumber", out var bolEl) || string.IsNullOrWhiteSpace(bolEl.GetString()) ||
                !root.TryGetProperty("vehicleRegistration", out var vehEl) || string.IsNullOrWhiteSpace(vehEl.GetString()) ||
                !root.TryGetProperty("driverLicense", out var drvEl) || string.IsNullOrWhiteSpace(drvEl.GetString()) ||
                !root.TryGetProperty("totalWeightKg", out var wtEl) || !wtEl.TryGetDecimal(out var wt) || wt <= 0)
            {
                return new IntegrationDispatchResult(
                    IsSuccess: false,
                    IsTransientFailure: false,
                    ErrorCode: "VCTS_PAYLOAD_CONTRACT_INVALID",
                    RedactedMessage: "VCTS consignment payload missing required MDM-4.2 fields (shipmentId, consignorPan, billOfLadingNumber, vehicleRegistration, driverLicense, totalWeightKg > 0).",
                    IsSimulated: !isLiveProd,
                    OutcomeMode: mode);
            }
        }
        catch (JsonException)
        {
            return new IntegrationDispatchResult(false, false, "INVALID_PAYLOAD_JSON", "VCTS payload is not valid JSON.", !isLiveProd, mode);
        }

        return await IrdCbmsConnector.SendJsonAndRequireAckFieldAsync(
            _httpFactory.GetClient(connection.Environment), _options, connection, outboxEvent, activeSecrets,
            requiredAckField: "vctsManifestId",
            missingAckErrorCode: "VCTS_MISSING_AUTHORITY_ACK",
            isStatutory: true,
            isLiveProd, mode, cancellationToken);
    }
}

/// <summary>
/// MDM-5.2: Nepal Rastra Bank (NRB) Daily FX Polling Connector (D2-gated).
/// Parses official NRB multi-unit FX JSON bulletins, validates exact requested bulletin date,
/// enforces endpoint security policy, and feeds MDM-1.2 FxRateRecord Drafts only in Production.
/// </summary>
public sealed class NrbFxPollingConnector : IExternalIntegrationConnector
{
    private readonly IExternalConnectorHttpClientFactory _httpFactory;
    private readonly ExternalConnectorOptions _options;

    public NrbFxPollingConnector(IExternalConnectorHttpClientFactory httpFactory, IOptions<ExternalConnectorOptions> options)
    {
        _httpFactory = httpFactory;
        _options = options.Value;
    }

    public NrbFxPollingConnector(HttpClient httpClient, IOptions<ExternalConnectorOptions> options)
        : this(new ExternalConnectorHttpClientFactory(httpClient), options) { }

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
        "Polls NRB multi-unit FX JSON bulletin with HTTPS/SSRF validation, date verification, and SHA-256 hash conflict detection. Sandbox runs dry-run validation without mutating authoritative fx_rates; Production writes MDM-1.2 Drafts only (never auto-approved) when ExternalConnectors:EnableLiveNrbFxPolling=true.";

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
        var epCheck = await ExternalEndpointSecurityPolicy.ValidateAsync(connection, _options, cancellationToken);
        if (!epCheck.IsAllowed || epCheck.ValidatedUri == null)
        {
            throw new DomainException(
                epCheck.ErrorMessage ?? $"NRB FX connection '{connection.ConnectionCode}' endpoint blocked by security policy.",
                epCheck.ErrorCode ?? "ENDPOINT_BLOCKED");
        }

        var baseUri = epCheck.ValidatedUri;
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
            var client = _httpFactory.GetClient(connection.Environment);
            resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new DomainException("NRB FX upstream endpoint is unreachable or timed out.", "NRB_FX_TRANSPORT_UNAVAILABLE");
        }

        using (resp)
        {
            var code = (int)resp.StatusCode;
            if (ExternalEndpointSecurityPolicy.IsRedirectStatus(code))
            {
                throw new DomainException($"NRB FX endpoint returned blocked HTTP {code} redirect.", "UPSTREAM_REDIRECT_BLOCKED");
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw new DomainException($"NRB FX endpoint returned HTTP {code}.", $"NRB_FX_HTTP_{code}");
            }

            var rawJson = await ExternalEndpointSecurityPolicy.ReadBoundedResponseBodyAsync(
                resp.Content, ExternalEndpointSecurityPolicy.NrbMaxResponseBytes, cts.Token);

            var hashHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawJson))).ToLowerInvariant();
            var quotes = new List<ParsedNrbFxQuote>();
            string? returnedDateLabel = null;

            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                dataEl.TryGetProperty("payload", out var payloadEl) &&
                payloadEl.ValueKind == JsonValueKind.Array &&
                payloadEl.GetArrayLength() > 0)
            {
                var firstDay = payloadEl[0];
                if (firstDay.TryGetProperty("date", out var dEl) && !string.IsNullOrWhiteSpace(dEl.GetString()))
                {
                    returnedDateLabel = dEl.GetString()!.Trim();
                }

                if (firstDay.TryGetProperty("rates", out var ratesEl) && ratesEl.ValueKind == JsonValueKind.Array)
                {
                    var seenCurrencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var r in ratesEl.EnumerateArray())
                    {
                        if (!r.TryGetProperty("currency", out var curEl)) continue;
                        var iso3 = curEl.TryGetProperty("iso3", out var isoEl) ? isoEl.GetString()?.Trim().ToUpperInvariant() : null;
                        var unit = curEl.TryGetProperty("unit", out var unitEl) && unitEl.TryGetInt32(out var u) ? u : 1;
                        if (string.IsNullOrWhiteSpace(iso3) || iso3.Length != 3 || unit < 1) continue;

                        if (!seenCurrencies.Add(iso3))
                        {
                            throw new DomainException(
                                $"NRB FX bulletin contains duplicate quotations for currency '{iso3}'.",
                                "NRB_FX_DUPLICATE_CURRENCY_IN_BULLETIN");
                        }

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

            // F04: Validate exact returned bulletin date against requested date
            if (string.IsNullOrWhiteSpace(returnedDateLabel) || !DateOnly.TryParse(returnedDateLabel, out var parsedDate))
            {
                throw new DomainException("NRB FX bulletin response is missing a valid ISO publication date.", "NRB_FX_BULLETIN_DATE_INVALID");
            }

            if (asOfDate.HasValue && parsedDate != asOfDate.Value)
            {
                throw new DomainException(
                    $"NRB FX bulletin date '{parsedDate:yyyy-MM-dd}' does not match requested asOfDate '{asOfDate.Value:yyyy-MM-dd}'.",
                    "NRB_FX_BULLETIN_DATE_MISMATCH");
            }

            var dateLabel = parsedDate.ToString("yyyy-MM-dd");
            var publishedUtc = DateTime.SpecifyKind(parsedDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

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
/// MDM-5.2: Generic Outbound HTTP JSON Connector for approved Carrier (D5),
/// ERP, E-Commerce, Webhook, and Custom external integrations.
/// Enforces shared endpoint security policy (HTTPS/SSRF/no-redirect), resolves vaulted credentials
/// (HMAC-SHA256 / ApiKey / BearerToken / BasicAuth; OAuth2 token exchange explicitly deferred),
/// propagates Idempotency-Key &amp; X-Correlation-Id, and redacts response bodies from diagnostics.
/// </summary>
public sealed class GenericHttpExternalConnector : IExternalIntegrationConnector
{
    private readonly IExternalConnectorHttpClientFactory _httpFactory;
    private readonly ExternalConnectorOptions _options;
    private readonly IntegrationCategory _category;

    public GenericHttpExternalConnector(
        IExternalConnectorHttpClientFactory httpFactory,
        IOptions<ExternalConnectorOptions> options,
        IntegrationCategory category)
    {
        _httpFactory = httpFactory;
        _options = options.Value;
        _category = category;
    }

    public GenericHttpExternalConnector(
        HttpClient httpClient,
        IOptions<ExternalConnectorOptions> options,
        IntegrationCategory category)
        : this(new ExternalConnectorHttpClientFactory(httpClient), options, category) { }

    public IntegrationCategory Category => _category;
    public string ProviderCode => "*";
    public string DisplayName => _category == IntegrationCategory.Carrier
        ? "Approved Commercial Courier HTTP Connector (D5)"
        : $"External {_category} HTTP/Webhook Connector";
    public string GateCode => _category == IntegrationCategory.Carrier ? "D5-CARRIER-API" : "MDM52-OUTBOUND-HTTP";
    public bool SupportsOutboundDispatch => true;
    public bool SupportsInboundPolling => false;
    public string SafeguardSummary => _category == IntegrationCategory.Carrier
        ? "Enforces HTTPS/SSRF policy, vaulted credentials, Idempotency-Key & X-Correlation-Id, redacted diagnostics; verifies HTTP 2xx without fabricating carrier bookings/tracking. Gated in Production unless ExternalConnectors:EnableLiveExternalCarriers=true."
        : "Enforces HTTPS/SSRF policy, vaulted credentials (HMAC-SHA256/ApiKey/BearerToken/BasicAuth), Idempotency-Key & X-Correlation-Id, and redacted diagnostics. Gated in Production unless ExternalConnectors:EnableLiveOutboundWebhooks=true.";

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
            _httpFactory.GetClient(connection.Environment), _options, connection, outboxEvent, activeSecrets,
            requiredAckField: null,
            missingAckErrorCode: string.Empty,
            isStatutory: false,
            isLiveProd, mode, cancellationToken);
    }
}
