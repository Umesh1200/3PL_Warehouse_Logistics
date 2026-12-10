using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;

namespace Warehouse3PL.UnitTests.Integrations;

/// <summary>
/// MDM-5.2 External Integration Connectors contract, safeguard, vault, endpoint security,
/// statutory reconciliation, NRB FX integrity, and dual-resource RBAC regression suite (F01-F06).
/// </summary>
public sealed class Mdm52ExternalConnectorsTests
{
    private sealed class FakeHostEnv(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "Warehouse3PL.UnitTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class ContractHttpHandler(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public ContractHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> syncResponder)
            : this((req, body, _) => Task.FromResult(syncResponder(req, body))) { }

        public List<(Uri Uri, Dictionary<string, string> Headers, string Body)> CapturedRequests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
            CapturedRequests.Add((request.RequestUri!, headers, body));
            return await responder(request, body, cancellationToken);
        }
    }

    private static (IExternalConnectorRegistry Registry, NrbFxPollingConnector Nrb) BuildRegistry(
        HttpClient http, IOptions<ExternalConnectorOptions> opts)
    {
        var cbms = new IrdCbmsConnector(http, opts);
        var vcts = new DriVctsConnector(http, opts);
        var nrb = new NrbFxPollingConnector(http, opts);
        var registry = new ExternalConnectorRegistry([
            cbms, vcts, nrb,
            new GenericHttpExternalConnector(http, opts, IntegrationCategory.Carrier),
            new GenericHttpExternalConnector(http, opts, IntegrationCategory.Erp),
            new GenericHttpExternalConnector(http, opts, IntegrationCategory.Ecommerce),
            new GenericHttpExternalConnector(http, opts, IntegrationCategory.Webhook),
            new GenericHttpExternalConnector(http, opts, IntegrationCategory.Custom)
        ]);
        return (registry, nrb);
    }

    private static LegalEntity CreateNepalLegalEntity(string pan = "601234567") => new()
    {
        Id = Guid.NewGuid(),
        LegalCode = $"LE-NP-{Guid.NewGuid():N}"[..16],
        LegalName = "Nepal Logistics Pvt Ltd",
        CountryCode = "NP",
        TaxIdentifierType = TaxIdentifierType.PAN,
        TaxRegistrationNumber = pan,
        RegisteredAddressLine1 = "Durbar Marg",
        RegisteredCity = "Kathmandu",
        IsCbmsMandated = true,
        IroSoftwarePermitRef = "IRD-SW-2026",
        DefaultCurrencyCode = "NPR",
        IsActive = true
    };

    private static Invoice CreateIssuedInvoice(Guid clientId, string invoiceNumber, decimal total)
    {
        var inv = new Invoice
        {
            Id = Guid.NewGuid(),
            ClientId = clientId,
            BillingPeriodId = Guid.NewGuid(),
            InvoiceNumber = invoiceNumber,
            InvoiceDate = DateTime.UtcNow,
            DueDate = DateTime.UtcNow.AddDays(30),
            Currency = "NPR",
            SubtotalAmount = total,
            TaxAmount = 0m,
            TotalAmount = total,
            Status = InvoiceStatus.Issued
        };
        return inv;
    }

    [Fact]
    public async Task Mdm52_CbmsConnector_EnforcesMdm35ReadinessHashVaultAuthAckAndD2Gate()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_Cbms_{Guid.NewGuid():N}");

        var le = CreateNepalLegalEntity("601234567");
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NP1", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLINP1", CompanyName = "Nepal Retail", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.Add(le);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        var inv1 = CreateIssuedInvoice(cli.Id, "INV-NP-001", 1130m);
        var inv2 = CreateIssuedInvoice(cli.Id, "INV-NP-002", 2260m);
        db.Invoices.AddRange(inv1, inv2);

        var canonicalJson1 = "{\"invoiceNumber\":\"INV-NP-001\",\"total\":1130.00}";
        var hash1 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson1))).ToLowerInvariant();
        var cbmsEntry = CbmsStatutoryQueueEntry.Create(
            clientId: cli.Id, facilityId: fac.Id, legalEntityId: le.Id,
            documentType: CbmsDocumentType.Invoice, documentId: inv1.Id,
            documentNumber: "INV-NP-001", fiscalYearLabel: "2082/83",
            sellerPanSnapshot: "601234567", iroSoftwarePermitRefSnapshot: "IRD-SW-2026",
            buyerNameSnapshot: "Buyer Pvt Ltd", buyerTaxNumberSnapshot: "609999999",
            currency: "NPR", subtotalAmount: 1000m, taxAmount: 130m, totalAmount: 1130m,
            isTaxBreakdownResolved: true, taxBreakdownStatus: "RESOLVED_INVOICE",
            payloadHashSha256: hash1, canonicalPayloadJson: canonicalJson1,
            actorUserId: user.UserId!.Value, nowUtc: DateTime.UtcNow);

        var canonicalJson2 = "{\"invoiceNumber\":\"INV-NP-002\",\"total\":2260.00}";
        var hash2 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson2))).ToLowerInvariant();
        var cbmsEntry2 = CbmsStatutoryQueueEntry.Create(
            clientId: cli.Id, facilityId: fac.Id, legalEntityId: le.Id,
            documentType: CbmsDocumentType.Invoice, documentId: inv2.Id,
            documentNumber: "INV-NP-002", fiscalYearLabel: "2082/83",
            sellerPanSnapshot: "601234567", iroSoftwarePermitRefSnapshot: "IRD-SW-2026",
            buyerNameSnapshot: "Buyer Pvt Ltd", buyerTaxNumberSnapshot: "609999999",
            currency: "NPR", subtotalAmount: 2000m, taxAmount: 260m, totalAmount: 2260m,
            isTaxBreakdownResolved: true, taxBreakdownStatus: "RESOLVED_INVOICE",
            payloadHashSha256: hash2, canonicalPayloadJson: canonicalJson2,
            actorUserId: user.UserId!.Value, nowUtc: DateTime.UtcNow);
        cbmsEntry2.MarkReadyForDispatch(user.UserId!.Value, "Ready 2", DateTime.UtcNow);

        db.CbmsStatutoryQueueEntries.AddRange(cbmsEntry, cbmsEntry2);
        await db.SaveChangesAsync();

        var returnValidAck = true;
        var handler = new ContractHttpHandler((_, _) => returnValidAck
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"acknowledgementCode\":\"IRD-ACK-2083-0001\"}", Encoding.UTF8, "application/json")
            }
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"status\":\"ok_no_ack\"}", Encoding.UTF8, "application/json")
            });

        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveStatutoryCbms = false });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (registry, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, user, dispatcher, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts, validator);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-SBX", "IRD CBMS Sandbox", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-sandbox.ird.gov.np/api/v1/submit"));
        await hub.ActivateConnectionAsync(conn.Id);
        await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "ird-vaulted-api-key-9999"));

        // 1. Entry still QueuedPendingConnector (not ReadyForDispatch) -> REJECTED!
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            svc.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(conn.Id)));

        // 2. Mark ReadyForDispatch -> enqueue succeeds -> contract HTTP dispatch succeeds with vaulted X-Api-Key + Correlation ID!
        cbmsEntry.MarkReadyForDispatch(user.UserId!.Value, "Verified ready", DateTime.UtcNow);
        await db.SaveChangesAsync();

        var ev = await svc.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(conn.Id, "corr-cbms-1"));
        var sweep = await hub.ProcessPendingBatchAsync("cbms-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sweep.SucceededCount);
        Assert.Single(handler.CapturedRequests);
        Assert.Equal("ird-vaulted-api-key-9999", handler.CapturedRequests[0].Headers["X-Api-Key"]);
        Assert.Equal(ev.IdempotencyKey, handler.CapturedRequests[0].Headers["Idempotency-Key"]);
        Assert.Equal("corr-cbms-1", handler.CapturedRequests[0].Headers["X-Correlation-Id"]);

        // F03: Sandbox acknowledgement must NOT write ExternalAcknowledgementRecorded to CbmsStatutoryQueueAuditLogs!
        var statutoryAckAudits = await db.CbmsStatutoryQueueAuditLogs.AsNoTracking()
            .CountAsync(a => a.QueueEntryId == cbmsEntry.Id && a.Action == "ExternalAcknowledgementRecorded");
        Assert.Equal(0, statutoryAckAudits);

        // 3. T01: Missing acknowledgementCode from upstream -> DeadLettered as ambiguous (STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED), never fabricated!
        returnValidAck = false;
        var evNoAck = await svc.EnqueueCbmsQueueEntryAsync(cbmsEntry2.Id, new EnqueueCbmsSubmissionRequest(conn.Id));
        await hub.ProcessPendingBatchAsync("cbms-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var afterNoAck = await hub.GetOutboxEventByIdAsync(evNoAck.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, afterNoAck!.Status);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, afterNoAck.LastErrorCode);
        Assert.Contains("CBMS_MISSING_AUTHORITY_ACK", afterNoAck.LastErrorMessage ?? string.Empty);

        // 4. Production CBMS with EnableLiveStatutoryCbms=false -> fail closed MDM_5_2_CONNECTOR_GATED (zero HTTP calls!)
        var prodConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-PROD", "IRD CBMS Prod", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.ApiKey, "NP",
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/v1/submit"));
        await hub.ActivateConnectionAsync(prodConn.Id);
        var prodEv = await svc.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        var callsBefore = handler.CapturedRequests.Count;
        await hub.ProcessPendingBatchAsync("cbms-prod-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(callsBefore, handler.CapturedRequests.Count);
        var prodAfter = await hub.GetOutboxEventByIdAsync(prodEv.Id);
        Assert.Equal("MDM_5_2_CONNECTOR_GATED", prodAfter!.LastErrorCode);
    }

    [Fact]
    public async Task F01_StatutoryValidation_RejectsDraftVoidedForgedAndMutatedSourceBeforeTransmission()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_F01_{Guid.NewGuid():N}");

        var le = CreateNepalLegalEntity("601234567");
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F01", Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIF01", CompanyName = "NP Client", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.Add(le);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        var draftInv = CreateIssuedInvoice(cli.Id, "INV-DRAFT-1", 500m);
        draftInv.Status = InvoiceStatus.Draft;
        var issuedInv = CreateIssuedInvoice(cli.Id, "INV-VOID-AFTER", 1000m);
        db.Invoices.AddRange(draftInv, issuedInv);

        var jsonDraft = "{\"invoice\":\"INV-DRAFT-1\"}";
        var entryDraft = CbmsStatutoryQueueEntry.Create(
            cli.Id, fac.Id, le.Id, CbmsDocumentType.Invoice, draftInv.Id, "INV-DRAFT-1", "2082/83",
            "601234567", "IRD-PERMIT", "Buyer", "609999999", "NPR", 500m, 0m, 500m,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(jsonDraft))).ToLowerInvariant(), jsonDraft, user.UserId!.Value);
        entryDraft.MarkReadyForDispatch(user.UserId!.Value);

        var jsonIssued = "{\"invoice\":\"INV-VOID-AFTER\"}";
        var entryIssued = CbmsStatutoryQueueEntry.Create(
            cli.Id, fac.Id, le.Id, CbmsDocumentType.Invoice, issuedInv.Id, "INV-VOID-AFTER", "2082/83",
            "601234567", "IRD-PERMIT", "Buyer", "609999999", "NPR", 1000m, 0m, 1000m,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(jsonIssued))).ToLowerInvariant(), jsonIssued, user.UserId!.Value);
        entryIssued.MarkReadyForDispatch(user.UserId!.Value);

        db.CbmsStatutoryQueueEntries.AddRange(entryDraft, entryIssued);
        await db.SaveChangesAsync();

        var handler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"acknowledgementCode\":\"ACK-1\"}", Encoding.UTF8, "application/json")
        });

        var extOpts = Options.Create(new ExternalConnectorOptions());
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (registry, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, user, dispatcher, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts, validator);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-F01", "CBMS F01", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-sandbox.ird.gov.np/api/submit"));
        await hub.ActivateConnectionAsync(conn.Id);

        // 1. Draft source invoice rejected at enqueue
        var draftEx = await Assert.ThrowsAsync<DomainException>(() =>
            svc.EnqueueCbmsQueueEntryAsync(entryDraft.Id, new EnqueueCbmsSubmissionRequest(conn.Id)));
        Assert.Equal("CBMS_SOURCE_DOCUMENT_INELIGIBLE", draftEx.Code);

        // 2. Forged generic outbox enqueue onto StatutoryCbms connection rejected
        var forgeEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                conn.Id, "CbmsStatutorySubmission", "forged-key-1", "{\"queueEntryId\":\"00000000-0000-0000-0000-000000000001\"}")));
        Assert.Equal("CBMS_QUEUE_ENTRY_NOT_FOUND", forgeEx.Code);

        // 3. Valid enqueue -> source invoice is Voided BEFORE worker dispatches -> blocked pre-transmission with 0 HTTP calls!
        var ev = await svc.EnqueueCbmsQueueEntryAsync(entryIssued.Id, new EnqueueCbmsSubmissionRequest(conn.Id));
        issuedInv.Status = InvoiceStatus.Voided;
        await db.SaveChangesAsync();

        var sweep = await hub.ProcessPendingBatchAsync("f01-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sweep.DeadLetteredCount);
        Assert.Empty(handler.CapturedRequests); // Zero external HTTP calls!
        var evAfter = await hub.GetOutboxEventByIdAsync(ev.Id);
        Assert.Equal("CBMS_SOURCE_DOCUMENT_INELIGIBLE", evAfter!.LastErrorCode);

        // 4. Generic manual replay of voided statutory event is also rejected!
        var replayEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.ReplayOutboxEventAsync(ev.Id, new ReplayOutboxEventRequest("replay-void-1", Reason: "Trying replay")));
        Assert.Equal("CBMS_SOURCE_DOCUMENT_INELIGIBLE", replayEx.Code);
    }

    [Fact]
    public async Task F02_EndpointSecurityPolicy_BlocksHttpPrivateDnsRebindRedirectsAndOAuth2BeforeVaultRead()
    {
        var prodOpts = new ExternalConnectorOptions { AllowLoopbackTestEndpoints = true };
        var prodHttpConn = IntegrationConnection.Create("P1", "P1", IntegrationCategory.Webhook, "X", IntegrationEnvironment.Production, IntegrationAuthType.ApiKey, baseEndpointUrl: "http://partner.example.org/hook");
        var r1 = await ExternalEndpointSecurityPolicy.ValidateAsync(prodHttpConn, prodOpts);
        Assert.False(r1.IsAllowed);
        Assert.Equal("HTTPS_REQUIRED_IN_PRODUCTION", r1.ErrorCode);

        var prodLoopback = IntegrationConnection.Create("P2", "P2", IntegrationCategory.Webhook, "X", IntegrationEnvironment.Production, IntegrationAuthType.ApiKey, baseEndpointUrl: "https://127.0.0.1/hook");
        var r2 = await ExternalEndpointSecurityPolicy.ValidateAsync(prodLoopback, prodOpts);
        Assert.False(r2.IsAllowed);
        Assert.Equal("LOOPBACK_PROHIBITED_IN_PRODUCTION", r2.ErrorCode);

        var metaConn = IntegrationConnection.Create("P3", "P3", IntegrationCategory.Webhook, "X", IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, baseEndpointUrl: "https://169.254.169.254/latest/meta-data");
        var r3 = await ExternalEndpointSecurityPolicy.ValidateAsync(metaConn, prodOpts);
        Assert.False(r3.IsAllowed);
        Assert.Equal("ENDPOINT_PRIVATE_IP_BLOCKED", r3.ErrorCode);

        var internalHost = IntegrationConnection.Create("P4", "P4", IntegrationCategory.Webhook, "X", IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, baseEndpointUrl: "https://billing.internal/hook");
        var r4 = await ExternalEndpointSecurityPolicy.ValidateAsync(internalHost, prodOpts);
        Assert.False(r4.IsAllowed);
        Assert.Equal("ENDPOINT_INTERNAL_HOST_BLOCKED", r4.ErrorCode);

        // DNS rebinding defense: external hostname resolving to private RFC1918 IP blocked
        var rebindConn = IntegrationConnection.Create("P5", "P5", IntegrationCategory.Webhook, "X", IntegrationEnvironment.Production, IntegrationAuthType.ApiKey, baseEndpointUrl: "https://rebind.attacker.org/hook");
        var r5 = await ExternalEndpointSecurityPolicy.ValidateAsync(rebindConn, prodOpts, dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("10.0.0.42") }));
        Assert.False(r5.IsAllowed);
        Assert.Equal("ENDPOINT_DNS_PRIVATE_IP_BLOCKED", r5.ErrorCode);

        // F06: OAuth2ClientCredentials explicitly rejected rather than silently sent as raw Bearer
        var oauthConn = IntegrationConnection.Create("O1", "O1", IntegrationCategory.Webhook, "X", IntegrationEnvironment.Sandbox, IntegrationAuthType.OAuth2ClientCredentials, baseEndpointUrl: "https://partner.org/hook");
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://partner.org/hook");
        var authRes = ExternalConnectorAuthHelper.ApplyOutboundHeaders(req, oauthConn, "{}", "k1", "c1",
            [new ResolvedActiveSecret(Guid.NewGuid(), "OAUTH2_TOKEN", CredentialSecretSlot.Primary, 1, "raw-secret", null)]);
        Assert.False(authRes.IsOk);
        Assert.Equal("OAUTH2_TOKEN_EXCHANGE_NOT_IMPLEMENTED", authRes.ErrorCode);

        // Redirect (302) blocked non-transiently + blocked private IP triggers ZERO vault reads!
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_F02_{Guid.NewGuid():N}");

        var redirectHandler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Redirect));
        var extOpts = Options.Create(new ExternalConnectorOptions());
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (registry, _) = BuildRegistry(new HttpClient(redirectHandler), extOpts);
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts);
        var hub = new IntegrationHubService(db, user, dispatcher);

        var privConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "WH-PRIV", "Private", IntegrationCategory.Webhook, "CUSTOM", IntegrationEnvironment.Sandbox,
            IntegrationAuthType.ApiKey, BaseEndpointUrl: "https://10.10.10.5/events"));
        await hub.ActivateConnectionAsync(privConn.Id);
        await vault.StoreCredentialAsync(privConn.Id, new StoreVaultedCredentialRequest("API_KEY", "secret-never-read-1234"));
        var evPriv = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(privConn.Id, "Evt", "k-priv", "{\"a\":1}"));
        await hub.ProcessPendingBatchAsync("w1", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var afterPriv = await hub.GetOutboxEventByIdAsync(evPriv.Id);
        Assert.Equal("ENDPOINT_PRIVATE_IP_BLOCKED", afterPriv!.LastErrorCode);
        Assert.Equal(0, await db.SecretAccessAuditLogs.CountAsync(a => a.IntegrationConnectionId == privConn.Id && a.Action == SecretAccessAction.Read));

        var redirConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "WH-REDIR", "Redir", IntegrationCategory.Webhook, "CUSTOM", IntegrationEnvironment.Sandbox,
            IntegrationAuthType.None, BaseEndpointUrl: "https://partner.org/redirect"));
        await hub.ActivateConnectionAsync(redirConn.Id);
        var evRedir = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(redirConn.Id, "Evt", "k-redir", "{\"a\":1}"));
        await hub.ProcessPendingBatchAsync("w1", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var afterRedir = await hub.GetOutboxEventByIdAsync(evRedir.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, afterRedir!.Status);
        Assert.Equal("UPSTREAM_REDIRECT_BLOCKED", afterRedir.LastErrorCode);
    }

    [Fact]
    public async Task F03_StatutoryAmbiguousTimeout_HaltsBlindRetryRequiresReconciliation_AndLiveAckBlocksCrossConnDuplicate()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_F03_{Guid.NewGuid():N}");

        var le = CreateNepalLegalEntity("601234567");
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F03", Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIF03", CompanyName = "NP Client", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.Add(le);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });
        var inv = CreateIssuedInvoice(cli.Id, "INV-F03-1", 1130m);
        db.Invoices.Add(inv);

        var cJson = "{\"invoice\":\"INV-F03-1\"}";
        var entry = CbmsStatutoryQueueEntry.Create(
            cli.Id, fac.Id, le.Id, CbmsDocumentType.Invoice, inv.Id, "INV-F03-1", "2082/83",
            "601234567", "IRD-PERMIT", "Buyer", "609999999", "NPR", 1000m, 130m, 1130m,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cJson))).ToLowerInvariant(), cJson, user.UserId!.Value);
        entry.MarkReadyForDispatch(user.UserId!.Value);
        db.CbmsStatutoryQueueEntries.Add(entry);
        await db.SaveChangesAsync();

        var simulateTimeout = true;
        var handler = new ContractHttpHandler((_, _, _) =>
        {
            if (simulateTimeout) throw new HttpRequestException("Connection reset after send");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"acknowledgementCode\":\"IRD-LIVE-ACK-999\"}", Encoding.UTF8, "application/json")
            });
        });

        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveStatutoryCbms = true });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (registry, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, user, dispatcher, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts, validator);

        var prodConn1 = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-P1", "CBMS Prod 1", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/submit"));
        var prodConn2 = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-P2", "CBMS Prod 2", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-dr.ird.gov.np/api/submit"));
        await hub.ActivateConnectionAsync(prodConn1.Id);
        await hub.ActivateConnectionAsync(prodConn2.Id);

        // 1. Ambiguous transport error -> DeadLettered immediately (NO automatic blind retry!)
        var ev = await svc.EnqueueCbmsQueueEntryAsync(entry.Id, new EnqueueCbmsSubmissionRequest(prodConn1.Id));
        var s1 = await hub.ProcessPendingBatchAsync("w-f03", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, s1.DeadLetteredCount);
        Assert.Equal(0, s1.RetryScheduledCount);
        var afterAmbig = await hub.GetOutboxEventByIdAsync(ev.Id);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, afterAmbig!.LastErrorCode);

        // 2. F03-R01: Free-text "reconciled:" string WITHOUT structured Reconciliation evidence -> REJECTED!
        var blindEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.ReplayOutboxEventAsync(ev.Id, new ReplayOutboxEventRequest("rep-1", Reason: "reconciled: misleading free text")));
        Assert.Equal("STATUTORY_STRUCTURED_RECONCILIATION_REQUIRED", blindEx.Code);

        // 2b. Unresolved decision -> REJECTED!
        var unresEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.ReplayOutboxEventAsync(ev.Id, new ReplayOutboxEventRequest("rep-unres",
                Reconciliation: new StatutoryReconciliationEvidence(StatutoryReconciliationDecision.Unresolved, EvidenceSummary: "Still checking"))));
        Assert.Equal("STATUTORY_RECONCILIATION_UNRESOLVED", unresEx.Code);

        // 3. Structured ConfirmedNotAccepted reconciliation -> succeeds & records durable ExternalAcknowledgementRecorded!
        simulateTimeout = false;
        await hub.ReplayOutboxEventAsync(ev.Id, new ReplayOutboxEventRequest("rep-2",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedNotAccepted,
                EvidenceSummary: "IRD portal inquiry verified invoice absent",
                VerifiedAtUtc: DateTime.UtcNow)));
        var s2 = await hub.ProcessPendingBatchAsync("w-f03", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, s2.SucceededCount);

        var ackLogs = await db.CbmsStatutoryQueueAuditLogs.AsNoTracking()
            .Where(a => a.QueueEntryId == entry.Id && a.Action == "ExternalAcknowledgementRecorded")
            .ToListAsync();
        Assert.Single(ackLogs);
        Assert.Contains("IRD-LIVE-ACK-999", ackLogs[0].Reason);

        // 4. Cross-connection duplicate submission for already-acknowledged obligation -> BLOCKED!
        var dupEx = await Assert.ThrowsAsync<DomainException>(() =>
            svc.EnqueueCbmsQueueEntryAsync(entry.Id, new EnqueueCbmsSubmissionRequest(prodConn2.Id)));
        Assert.Equal("STATUTORY_ALREADY_ACKNOWLEDGED", dupEx.Code);
    }

    [Fact]
    public async Task Mdm52_NrbFxPollingConnector_F04_SeparatesSandboxDryRunValidatesDateAndDetectsHashConflict()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_Nrb_{Guid.NewGuid():N}");

        var currentJson = """
        {
          "data": {
            "payload": [
              {
                "date": "2026-12-09",
                "rates": [
                  { "currency": { "iso3": "USD", "unit": 1 }, "buy": "134.10", "sell": "134.70" },
                  { "currency": { "iso3": "INR", "unit": 100 }, "buy": "160.00", "sell": "160.15" }
                ]
              }
            ]
          }
        }
        """;

        var handler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(currentJson, Encoding.UTF8, "application/json")
        });

        var extOptsGated = Options.Create(new ExternalConnectorOptions { EnableLiveNrbFxPolling = false });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (registryGated, nrbGated) = BuildRegistry(new HttpClient(handler), extOptsGated);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var svcGated = new ExternalConnectorService(db, hub, vault, registryGated, nrbGated, extOptsGated);

        var sbxConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "NRB-FX-SBX", "NRB FX Sandbox", IntegrationCategory.StatutoryFx, "NRB-NP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP",
            BaseEndpointUrl: "https://www.nrb.org.np/api/forex/v1/rates"));
        await hub.ActivateConnectionAsync(sbxConn.Id);

        // 1. F04: Sandbox poll runs ContractTestDryRun and writes ZERO rows to authoritative fx_rates!
        var dryRun = await svcGated.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(sbxConn.Id, new DateOnly(2026, 12, 9)));
        Assert.True(dryRun.IsSimulated);
        Assert.Equal("ContractTestDryRun", dryRun.OutcomeMode);
        Assert.Equal(2, dryRun.RatesFetchedCount);
        Assert.Equal(0, dryRun.DraftRatesCreatedCount);
        Assert.Equal(0, await db.FxRateRecords.CountAsync());

        // 2. F04: Mismatched bulletin date rejected!
        var dateEx = await Assert.ThrowsAsync<DomainException>(() =>
            svcGated.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(sbxConn.Id, new DateOnly(2026, 12, 10))));
        Assert.Equal("NRB_FX_BULLETIN_DATE_MISMATCH", dateEx.Code);

        // 3. Production NRB FX with EnableLiveNrbFxPolling=false -> fail closed MDM_5_2_CONNECTOR_GATED!
        var prodConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "NRB-FX-PROD", "NRB FX Prod", IntegrationCategory.StatutoryFx, "NRB-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP",
            BaseEndpointUrl: "https://www.nrb.org.np/api/forex/v1/rates"));
        await hub.ActivateConnectionAsync(prodConn.Id);

        var gateEx = await Assert.ThrowsAsync<DomainException>(() =>
            svcGated.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(prodConn.Id, new DateOnly(2026, 12, 9))));
        Assert.Equal("MDM_5_2_CONNECTOR_GATED", gateEx.Code);

        // 4. Authoritative Production NRB poll (EnableLiveNrbFxPolling=true) persists multi-unit Drafts,
        //    idempotently skips identical re-poll, and rejects conflicting SHA-256 bulletin hash!
        var extOptsLive = Options.Create(new ExternalConnectorOptions { EnableLiveNrbFxPolling = true });
        var (registryLive, nrbLive) = BuildRegistry(new HttpClient(handler), extOptsLive);
        var svcLive = new ExternalConnectorService(db, hub, vault, registryLive, nrbLive, extOptsLive);

        var poll1 = await svcLive.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(prodConn.Id, new DateOnly(2026, 12, 9)));
        Assert.False(poll1.IsSimulated);
        Assert.Equal("LiveExternal", poll1.OutcomeMode);
        Assert.Equal(2, poll1.DraftRatesCreatedCount);

        var inrDraft = await db.FxRateRecords.AsNoTracking().SingleAsync(r => r.BaseCurrencyCode == "INR");
        Assert.Equal(100, inrDraft.UnitMultiplier);
        Assert.Equal(FxRateApprovalStatus.Draft, inrDraft.ApprovalStatus);
        Assert.False(inrDraft.IsActive);

        var poll2 = await svcLive.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(prodConn.Id, new DateOnly(2026, 12, 9)));
        Assert.Equal(0, poll2.DraftRatesCreatedCount);
        Assert.Equal(2, poll2.DuplicateRatesSkippedCount);

        // Mutated bulletin content with same date/version -> NRB_FX_BULLETIN_HASH_CONFLICT!
        currentJson = currentJson.Replace("160.15", "161.99");
        var conflictEx = await Assert.ThrowsAsync<DomainException>(() =>
            svcLive.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(prodConn.Id, new DateOnly(2026, 12, 9))));
        Assert.Equal("NRB_FX_BULLETIN_HASH_CONFLICT", conflictEx.Code);
    }

    [Fact]
    public async Task Mdm52_HmacWebhookAndF05DualResourceAuth_EnforcesIsolationRedactionAndRbac()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var superId = Guid.NewGuid();
        var superCtx = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, superCtx, $"Mdm52_HmacF05_{Guid.NewGuid():N}");

        var facA = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-A", Name = "NP Hub A", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true };
        var facB = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-B", Name = "NP Hub B", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true };
        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "CLIA", CompanyName = "Client A", Currency = "NPR", Status = ClientStatus.Active };
        var cliB = new Client { Id = Guid.NewGuid(), AccountCode = "CLIB", CompanyName = "Client B", Currency = "NPR", Status = ClientStatus.Active };
        db.Facilities.AddRange(facA, facB);
        db.Clients.AddRange(cliA, cliB);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = facA.Id, Status = FacilityAccessStatus.Active });
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cliB.Id, FacilityId = facB.Id, Status = FacilityAccessStatus.Active });

        var intRole = new Role { RoleName = "IntUser", Description = "Int" };
        intRole.RolePermissions.Add(new RolePermission { Role = intRole, PermissionKey = Permissions.Integrations.View });
        intRole.RolePermissions.Add(new RolePermission { Role = intRole, PermissionKey = Permissions.Integrations.Manage });
        var staffA = new User { Email = "staffa@wh.local", PasswordHash = "x", FirstName = "S", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facA.Id, Status = UserStatus.Active };
        var cliUser = new User { Email = "cli@wh.local", PasswordHash = "x", FirstName = "C", LastName = "U", UserType = UserType.Client, ClientId = cliA.Id, Status = UserStatus.Active };
        var drvUser = new User { Email = "drv@wh.local", PasswordHash = "x", FirstName = "D", LastName = "U", UserType = UserType.Driver, Status = UserStatus.Active };
        db.Roles.Add(intRole);
        db.Users.AddRange(staffA, cliUser, drvUser);
        db.UserRoles.AddRange(
            new UserRole { User = staffA, Role = intRole },
            new UserRole { User = cliUser, Role = intRole },
            new UserRole { User = drvUser, Role = intRole });

        var invB = CreateIssuedInvoice(cliB.Id, "INV-B-1", 500m);
        db.Invoices.Add(invB);
        var jsonB = "{\"invoice\":\"INV-B-1\"}";
        var cbmsB = CbmsStatutoryQueueEntry.Create(
            cliB.Id, facB.Id, Guid.NewGuid(), CbmsDocumentType.Invoice, invB.Id, "INV-B-1", "2082/83",
            "601234567", "IRD-PERMIT", "Buyer B", "609999999", "NPR", 500m, 0m, 500m,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(jsonB))).ToLowerInvariant(), jsonB, superId);
        cbmsB.MarkReadyForDispatch(superId);
        db.CbmsStatutoryQueueEntries.Add(cbmsB);
        await db.SaveChangesAsync();

        const string hmacSecret = "super-vaulted-hmac-secret-7788";
        var mode = "ok";
        var handler = new ContractHttpHandler((_, _) => mode switch
        {
            "503" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent($"Upstream error echoing {hmacSecret}") },
            _ => new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("{\"received\":true}") }
        });

        var extOpts = Options.Create(new ExternalConnectorOptions());
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), superCtx, vaultOpts, devEnv);
        var (registry, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, superCtx, dispatcher, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts, validator);

        var whConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "WH-CLI1", "Client Webhook", IntegrationCategory.Webhook, "CUSTOM",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.HmacSharedSecret, "NP", facA.Id, cliA.Id,
            BaseEndpointUrl: "https://webhooks.partner.org/events"));
        await hub.ActivateConnectionAsync(whConn.Id);
        await vault.StoreCredentialAsync(whConn.Id, new StoreVaultedCredentialRequest("WEBHOOK_HMAC_SECRET", hmacSecret));

        // 1. Valid HMAC-SHA256 signature verification
        var payload = "{\"event\":\"ShipmentDispatched\",\"shipment\":\"SHP-1\"}";
        await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(whConn.Id, "ShipmentDispatched", "wh-k1", payload));
        var s1 = await hub.ProcessPendingBatchAsync("wh-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, s1.SucceededCount);

        var captured = Assert.Single(handler.CapturedRequests);
        var ts = captured.Headers["X-Webhook-Timestamp"];
        var nonce = captured.Headers["X-Webhook-Nonce"];
        var sig = captured.Headers["X-Webhook-Signature"];
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(hmacSecret));
        var expectedSig = "sha256=" + Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{ts}.{nonce}.{payload}"))).ToLowerInvariant();
        Assert.Equal(expectedSig, sig);

        // 2. Transient 503 failure redacts raw upstream body & vaulted secret from LastErrorMessage (F06)!
        mode = "503";
        var ev503 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(whConn.Id, "ShipmentDispatched", "wh-k2", payload, MaxAttempts: 3));
        var s2 = await hub.ProcessPendingBatchAsync("wh-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, s2.RetryScheduledCount);
        var after503 = await hub.GetOutboxEventByIdAsync(ev503.Id);
        Assert.Equal(IntegrationOutboxStatus.FailedRetryable, after503!.Status);
        Assert.DoesNotContain(hmacSecret, after503.LastErrorMessage ?? string.Empty);
        Assert.Contains("response body redacted", after503.LastErrorMessage ?? string.Empty);

        // 3. F05: Facility A Staff CANNOT transmit Facility B / Client B CBMS entry even through a broader/global CBMS connection!
        var facACbmsConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-FACA", "CBMS Fac A", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", facA.Id, null,
            BaseEndpointUrl: "https://cbms-sandbox.ird.gov.np/api/submit"));
        await hub.ActivateConnectionAsync(facACbmsConn.Id);

        var staffACtx = new TestCurrentUserContext { UserId = staffA.Id, UserType = UserType.Staff };
        var staffACtrl = new ExternalConnectorsController(svc, hub, new IntegrationHubAuthorization(db, staffACtx), db);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            staffACtrl.EnqueueCbms(cbmsB.Id, new EnqueueCbmsSubmissionRequest(facACbmsConn.Id), default));

        // 4. Client & Driver RBAC boundaries preserved
        var cliCtx = new TestCurrentUserContext { UserId = cliUser.Id, UserType = UserType.Client, TenantId = cliA.Id };
        var cliCtrl = new ExternalConnectorsController(svc, hub, new IntegrationHubAuthorization(db, cliCtx), db);
        var catRes = await cliCtrl.GetCatalog(default);
        var catItems = Assert.IsAssignableFrom<IReadOnlyList<ExternalConnectorDescriptorDto>>(Assert.IsType<OkObjectResult>(catRes.Result).Value);
        Assert.DoesNotContain(catItems, c => IntegrationConnection.IsPlatformRestrictedCategory(c.Category));
        await Assert.ThrowsAsync<ForbiddenException>(() => cliCtrl.PollNrbFx(new PollNrbFxRatesRequest(whConn.Id), default));

        var drvCtx = new TestCurrentUserContext { UserId = drvUser.Id, UserType = UserType.Driver };
        var drvCtrl = new ExternalConnectorsController(svc, hub, new IntegrationHubAuthorization(db, drvCtx), db);
        await Assert.ThrowsAsync<ForbiddenException>(() => drvCtrl.GetCatalog(default));
    }

    [Fact]
    public async Task Residuals_F01R01_F02R01_F03R01_F03R02_F04R01_F05R01_ComprehensiveVerification()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_Res_{Guid.NewGuid():N}");

        var leActive = CreateNepalLegalEntity("601234567");
        var leInactive = CreateNepalLegalEntity("609876543");
        leInactive.IsActive = false;
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-RES", Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = leActive.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIRES", CompanyName = "NP Client", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.AddRange(leActive, leInactive);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        var invOk = CreateIssuedInvoice(cli.Id, "INV-RES-1", 1130m);
        var invInactiveLe = CreateIssuedInvoice(cli.Id, "INV-RES-2", 1130m);
        db.Invoices.AddRange(invOk, invInactiveLe);

        var cJson1 = "{\"invoice\":\"INV-RES-1\"}";
        var h1 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cJson1))).ToLowerInvariant();
        var entryOk = CbmsStatutoryQueueEntry.Create(
            cli.Id, fac.Id, leActive.Id, CbmsDocumentType.Invoice, invOk.Id, "INV-RES-1", "2082/83",
            "601234567", "IRD-SW-2026", "Buyer Corp", "609999999", "NPR", 1000m, 130m, 1130m,
            h1, cJson1, user.UserId!.Value);
        entryOk.MarkReadyForDispatch(user.UserId!.Value);

        var cJson2 = "{\"invoice\":\"INV-RES-2\"}";
        var h2 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cJson2))).ToLowerInvariant();
        var entryInactiveLe = CbmsStatutoryQueueEntry.Create(
            cli.Id, fac.Id, leInactive.Id, CbmsDocumentType.Invoice, invInactiveLe.Id, "INV-RES-2", "2082/83",
            "609876543", "IRD-SW-2026", "Buyer Corp", "609999999", "NPR", 1000m, 130m, 1130m,
            h2, cJson2, user.UserId!.Value);
        entryInactiveLe.MarkReadyForDispatch(user.UserId!.Value);

        db.CbmsStatutoryQueueEntries.AddRange(entryOk, entryInactiveLe);
        await db.SaveChangesAsync();

        var validator = new StatutoryDispatchValidator(db);
        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveStatutoryCbms = true, EnableLiveNrbFxPolling = true, AllowLoopbackTestEndpoints = true });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);

        // 1. F01-R01: Complete payload binding (non-canonical idempotency key, tampered buyerName, duplicate/unauthorized property, missing validator)
        var sbxConn = IntegrationConnection.Create("CBMS-R1", "CBMS R1", IntegrationCategory.StatutoryCbms, "IRD-NP", IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", fac.Id, cli.Id, "https://cbms-sandbox.ird.gov.np/api");
        sbxConn.Activate();
        var canonicalPayload = StatutoryDispatchValidator.BuildCbmsAuthoritativePayload(entryOk, "corr-1");
        var canonicalKey = StatutoryDispatchValidator.BuildCbmsIdempotencyKey(entryOk);

        var badKeyRes = await validator.ValidateStatutoryOutboxEventAsync(sbxConn, StatutoryDispatchValidator.CbmsEventType, $"cbms:{entryOk.Id:N}:wrong", canonicalPayload, null, default);
        Assert.False(badKeyRes.IsValid);
        Assert.Equal("CBMS_IDEMPOTENCY_KEY_MISMATCH", badKeyRes.ErrorCode);

        var tamperedBuyer = canonicalPayload.Replace("Buyer Corp", "Tampered Corp");
        var tamperedRes = await validator.ValidateStatutoryOutboxEventAsync(sbxConn, StatutoryDispatchValidator.CbmsEventType, canonicalKey, tamperedBuyer, null, default);
        Assert.False(tamperedRes.IsValid);
        Assert.Equal("CBMS_PAYLOAD_SOURCE_MISMATCH", tamperedRes.ErrorCode);

        var dupPropPayload = "{\"queueEntryId\":\"" + entryOk.Id + "\",\"queueEntryId\":\"" + entryOk.Id + "\"}";
        var dupPropRes = await validator.ValidateStatutoryOutboxEventAsync(sbxConn, StatutoryDispatchValidator.CbmsEventType, canonicalKey, dupPropPayload, null, default);
        Assert.False(dupPropRes.IsValid);
        Assert.Equal("STATUTORY_PAYLOAD_DUPLICATE_PROPERTY", dupPropRes.ErrorCode);

        var extraPropPayload = canonicalPayload[..^1] + ",\"injectedField\":\"evil\"}";
        var extraPropRes = await validator.ValidateStatutoryOutboxEventAsync(sbxConn, StatutoryDispatchValidator.CbmsEventType, canonicalKey, extraPropPayload, null, default);
        Assert.False(extraPropRes.IsValid);
        Assert.Equal("STATUTORY_PAYLOAD_UNAUTHORIZED_PROPERTY", extraPropRes.ErrorCode);

        // Missing mandatory StatutoryDispatchValidator -> fails closed (STATUTORY_VALIDATOR_REQUIRED)
        var dummyHandler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK));
        var (regNoVal, _) = BuildRegistry(new HttpClient(dummyHandler), extOpts);
        var dispNoVal = new ExternalConnectorEventDispatcher(regNoVal, vault, new SandboxIntegrationEventDispatcher(), extOpts, statutoryValidator: null);
        var fakeEv = IntegrationOutboxEvent.Create(sbxConn.Id, cli.Id, fac.Id, StatutoryDispatchValidator.CbmsEventType, canonicalKey, canonicalPayload);
        var missingValRes = await dispNoVal.DispatchAsync(sbxConn, fakeEv);
        Assert.False(missingValRes.IsSuccess);
        Assert.Equal("STATUTORY_VALIDATOR_REQUIRED", missingValRes.ErrorCode);

        // 2. F02-R01: Environment-isolated socket factory blocks loopback in Production even when AllowLoopbackTestEndpoints=true!
        using var envFactory = new ExternalConnectorHttpClientFactory(new ExternalConnectorOptions { AllowLoopbackTestEndpoints = true });
        var prodHttp = envFactory.GetClient(IntegrationEnvironment.Production);
        var sbxHttp = envFactory.GetClient(IntegrationEnvironment.Sandbox);
        Assert.NotSame(prodHttp, sbxHttp);
        var sockEx = await Assert.ThrowsAsync<HttpRequestException>(() => prodHttp.GetAsync("http://127.0.0.1:1/rebind-test"));
        Assert.Contains("IP security policy", sockEx.Message);

        // 3. F05-R01: Inactive legal entity rejected fail-closed!
        var inactiveLeEx = await Assert.ThrowsAsync<DomainException>(() =>
            validator.ValidateCbmsForEnqueueAsync(sbxConn, entryInactiveLe.Id, null, default));
        Assert.Equal("CBMS_LEGAL_ENTITY_INELIGIBLE", inactiveLeEx.Code);

        // 4. F03-R01: Abandoned statutory lease halts auto-retransmission; ConfirmedAcceptedExternally resolves without retransmission!
        var okHandler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"acknowledgementCode\":\"IRD-ACK-NEVER-CALLED\"}", Encoding.UTF8, "application/json")
        });
        var (regLive, nrbLive) = BuildRegistry(new HttpClient(okHandler), extOpts);
        var dispLive = new ExternalConnectorEventDispatcher(regLive, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, user, dispLive, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, regLive, nrbLive, extOpts, validator);

        var prodCbms = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-R3-PROD", "CBMS Prod", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/submit"));
        await hub.ActivateConnectionAsync(prodCbms.Id);

        var evDto = await svc.EnqueueCbmsQueueEntryAsync(entryOk.Id, new EnqueueCbmsSubmissionRequest(prodCbms.Id));
        // Simulate worker crash after claiming lease (expired Processing lease)
        var trackedEv = await db.IntegrationOutboxEvents.SingleAsync(e => e.Id == evDto.Id);
        trackedEv.Claim("crashed-worker", DateTime.UtcNow.AddMinutes(-10), TimeSpan.FromMinutes(1), Guid.NewGuid());
        await db.SaveChangesAsync();

        var recoverySweep = await hub.ProcessPendingBatchAsync("recovery-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(0, recoverySweep.SucceededCount);
        Assert.Equal(1, recoverySweep.DeadLetteredCount);
        Assert.Empty(okHandler.CapturedRequests); // Zero automatic retransmission!
        var afterHalt = await hub.GetOutboxEventByIdAsync(evDto.Id);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, afterHalt!.LastErrorCode);

        // Reconcile as ConfirmedAcceptedExternally -> marks Succeeded + records live CBMS ack with ZERO HTTP retransmission!
        var reconciled = await hub.ReplayOutboxEventAsync(evDto.Id, new ReplayOutboxEventRequest(
            "recon-ext-ack-1",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedAcceptedExternally,
                ExternalReference: "IRD-PORTAL-ACK-777",
                EvidenceSummary: "Verified accepted in IRD portal")));
        Assert.Equal(IntegrationOutboxStatus.Succeeded, reconciled.Status);
        Assert.Empty(okHandler.CapturedRequests);
        Assert.Equal(1, await db.CbmsStatutoryQueueAuditLogs.CountAsync(a => a.QueueEntryId == entryOk.Id && a.Action == "ExternalAcknowledgementRecorded"));

        // 5. F04-R01: Duplicate currency in one NRB bulletin rejected atomically (0 rows written!)
        var dupNrbJson = """
        {
          "data": {
            "payload": [
              {
                "date": "2026-12-09",
                "rates": [
                  { "currency": { "iso3": "USD", "unit": 1 }, "buy": "134.10", "sell": "134.70" },
                  { "currency": { "iso3": "USD", "unit": 1 }, "buy": "134.20", "sell": "134.80" }
                ]
              }
            ]
          }
        }
        """;
        var dupNrbHandler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(dupNrbJson, Encoding.UTF8, "application/json")
        });
        var (dupReg, dupNrb) = BuildRegistry(new HttpClient(dupNrbHandler), extOpts);
        var dupSvc = new ExternalConnectorService(db, hub, vault, dupReg, dupNrb, extOpts, validator);
        var nrbProd = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "NRB-R4-PROD", "NRB Prod", IntegrationCategory.StatutoryFx, "NRB-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP",
            BaseEndpointUrl: "https://www.nrb.org.np/api/forex/v1/rates"));
        await hub.ActivateConnectionAsync(nrbProd.Id);

        var dupCurrEx = await Assert.ThrowsAsync<DomainException>(() =>
            dupSvc.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(nrbProd.Id, new DateOnly(2026, 12, 9))));
        Assert.Equal("NRB_FX_DUPLICATE_CURRENCY_IN_BULLETIN", dupCurrEx.Code);
        Assert.Equal(0, await db.FxRateRecords.CountAsync());
    }

    private sealed class ThrowingBodyHttpContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync() => throw new IOException("Simulated mid-body stream reset");
    }

    private sealed class ThrowingDispatcher : IIntegrationEventDispatcher
    {
        public Task<IntegrationDispatchResult> DispatchAsync(IntegrationConnection connection, IntegrationOutboxEvent outboxEvent, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated unexpected dispatcher fault after transmission boundary");
    }

    [Fact]
    public async Task Terminal_T01_T02_StatutoryOutcomeClassificationAndExhaustiveReconciliation_AllPathsVerified()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_T01T02_{Guid.NewGuid():N}");

        var le = CreateNepalLegalEntity("601234567");
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-T01", Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIT01", CompanyName = "NP Client", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.Add(le);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        CbmsStatutoryQueueEntry MakeCbms(string num)
        {
            var inv = CreateIssuedInvoice(cli.Id, num, 1130m);
            db.Invoices.Add(inv);
            var json = $"{{\"invoice\":\"{num}\"}}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            var e = CbmsStatutoryQueueEntry.Create(
                cli.Id, fac.Id, le.Id, CbmsDocumentType.Invoice, inv.Id, num, "2082/83",
                "601234567", "IRD-SW-2026", "Buyer Corp", "609999999", "NPR", 1000m, 130m, 1130m,
                hash, json, user.UserId!.Value);
            e.MarkReadyForDispatch(user.UserId!.Value);
            db.CbmsStatutoryQueueEntries.Add(e);
            return e;
        }

        var e500 = MakeCbms("INV-T01-500");
        var eMalformed = MakeCbms("INV-T01-MAL");
        var eBodyIo = MakeCbms("INV-T01-IO");
        var eDispEx = MakeCbms("INV-T01-EX");
        var eSuspend = MakeCbms("INV-T01-SUSP");
        await db.SaveChangesAsync();

        var mode = "500";
        Guid? connToSuspendDuringSend = null;
        var handler = new ContractHttpHandler(async (_, _, _) =>
        {
            if (mode == "suspend-after-ok" && connToSuspendDuringSend.HasValue)
            {
                var c = await db.IntegrationConnections.SingleAsync(x => x.Id == connToSuspendDuringSend.Value);
                c.Suspend();
                await db.SaveChangesAsync();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"acknowledgementCode\":\"IRD-ACK-SURVIVED-SUSPEND\"}", Encoding.UTF8, "application/json")
                };
            }

            return mode switch
            {
                "500" => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{\"error\":\"db timeout after commit\"}") },
                "malformed" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("NOT-JSON{{{", Encoding.UTF8, "application/json") },
                "body-io" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ThrowingBodyHttpContent() },
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"acknowledgementCode\":\"IRD-ACK-OK\"}", Encoding.UTF8, "application/json") }
            };
        });

        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveStatutoryCbms = true });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (reg, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(reg, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, user, dispatcher, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, reg, nrb, extOpts, validator);

        var prodConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-T01-P1", "CBMS Prod T01", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/submit"));
        await hub.ActivateConnectionAsync(prodConn.Id);

        // 1. Statutory HTTP 500 -> Ambiguous DeadLettered (no blind retry!)
        mode = "500";
        var ev500 = await svc.EnqueueCbmsQueueEntryAsync(e500.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        var s500 = await hub.ProcessPendingBatchAsync("w-t01", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, s500.DeadLetteredCount);
        Assert.Equal(0, s500.RetryScheduledCount);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, (await hub.GetOutboxEventByIdAsync(ev500.Id))!.LastErrorCode);

        // 2. T02: Undefined numeric enum (999) rejected unconditionally at service boundary!
        await Assert.ThrowsAsync<ValidationException>(() => hub.ReplayOutboxEventAsync(ev500.Id, new ReplayOutboxEventRequest(
            "t02-undef", Reconciliation: new StatutoryReconciliationEvidence((StatutoryReconciliationDecision)999, EvidenceSummary: "bad"))));

        // 3. T02: ConfirmedNotAccepted without EvidenceSummary rejected!
        await Assert.ThrowsAsync<ValidationException>(() => hub.ReplayOutboxEventAsync(ev500.Id, new ReplayOutboxEventRequest(
            "t02-no-ev", Reconciliation: new StatutoryReconciliationEvidence(StatutoryReconciliationDecision.ConfirmedNotAccepted, EvidenceSummary: "   "))));

        // 4. HTTP 200 with malformed/non-JSON acknowledgement -> Ambiguous DeadLettered!
        mode = "malformed";
        var evMal = await svc.EnqueueCbmsQueueEntryAsync(eMalformed.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        await hub.ProcessPendingBatchAsync("w-t01", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var afterMal = await hub.GetOutboxEventByIdAsync(evMal.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, afterMal!.Status);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, afterMal.LastErrorCode);

        // 5. Response-body IOException after HTTP 200 -> Ambiguous DeadLettered!
        mode = "body-io";
        var evIo = await svc.EnqueueCbmsQueueEntryAsync(eBodyIo.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        await hub.ProcessPendingBatchAsync("w-t01", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var afterIo = await hub.GetOutboxEventByIdAsync(evIo.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, afterIo!.Status);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, afterIo.LastErrorCode);

        // 6. Unexpected dispatcher exception AFTER durable TransmissionAttemptStarted -> Ambiguous DeadLettered (NOT DISPATCH_EXCEPTION)!
        var throwingHub = new IntegrationHubService(db, user, new ThrowingDispatcher(), statutoryValidator: validator);
        var throwingSvc = new ExternalConnectorService(db, throwingHub, vault, reg, nrb, extOpts, validator);
        var evEx = await throwingSvc.EnqueueCbmsQueueEntryAsync(eDispEx.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        var sEx = await throwingHub.ProcessPendingBatchAsync("w-throw", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sEx.DeadLetteredCount);
        Assert.Equal(0, sEx.RetryScheduledCount);
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, (await throwingHub.GetOutboxEventByIdAsync(evEx.Id))!.LastErrorCode);

        // 7. Connection suspended DURING in-flight transmission AFTER remote 200 ack -> preserves Succeeded + live ack!
        var evSusp = await svc.EnqueueCbmsQueueEntryAsync(eSuspend.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        mode = "suspend-after-ok";
        connToSuspendDuringSend = prodConn.Id;
        var sSusp = await hub.ProcessPendingBatchAsync("w-susp", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sSusp.SucceededCount);
        var afterSusp = await hub.GetOutboxEventByIdAsync(evSusp.Id);
        Assert.Equal(IntegrationOutboxStatus.Succeeded, afterSusp!.Status);
        var survAudits = await db.CbmsStatutoryQueueAuditLogs.AsNoTracking()
            .Where(a => a.QueueEntryId == eSuspend.Id && a.Action == "ExternalAcknowledgementRecorded")
            .ToListAsync();
        Assert.Single(survAudits);
        Assert.Contains("IRD-ACK-SURVIVED-SUSPEND", survAudits[0].Reason);
    }

    [Fact]
    public async Task TerminalResiduals_T01R01_T02R01_StatutoryCancellationAndInactiveConnectionReconciliation()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_T01R01_{Guid.NewGuid():N}");

        var le = CreateNepalLegalEntity("601234567");
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-TR", Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLITR", CompanyName = "NP Client", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.Add(le);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        CbmsStatutoryQueueEntry MakeCbms(string num)
        {
            var inv = CreateIssuedInvoice(cli.Id, num, 1130m);
            db.Invoices.Add(inv);
            var json = $"{{\"invoice\":\"{num}\"}}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            var e = CbmsStatutoryQueueEntry.Create(
                cli.Id, fac.Id, le.Id, CbmsDocumentType.Invoice, inv.Id, num, "2082/83",
                "601234567", "IRD-SW-2026", "Buyer Corp", "609999999", "NPR", 1000m, 130m, 1130m,
                hash, json, user.UserId!.Value);
            e.MarkReadyForDispatch(user.UserId!.Value);
            db.CbmsStatutoryQueueEntries.Add(e);
            return e;
        }

        var eCancelSafe = MakeCbms("INV-TR-SAFE");
        var eInFlight = MakeCbms("INV-TR-FLIGHT");
        var eSuspAck = MakeCbms("INV-TR-SUSP");
        var eRetAck = MakeCbms("INV-TR-RET-ACK");
        var eRetNotAcc = MakeCbms("INV-TR-RET-NA");
        await db.SaveChangesAsync();

        var return500 = true;
        var handler = new ContractHttpHandler((_, _) => return500
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"acknowledgementCode\":\"IRD-ACK-REPLACEMENT\"}", Encoding.UTF8, "application/json")
            });

        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveStatutoryCbms = true });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (reg, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(reg, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, user, dispatcher, statutoryValidator: validator);
        var svc = new ExternalConnectorService(db, hub, vault, reg, nrb, extOpts, validator);

        var conn1 = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-TR-1", "CBMS 1", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/v1/submit"));
        var conn2 = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-TR-2", "CBMS 2", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-dr.ird.gov.np/api/v1/submit"));
        var conn3 = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-TR-3", "CBMS 3 Replacement", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-rep.ird.gov.np/api/v1/submit"));
        await hub.ActivateConnectionAsync(conn1.Id);
        await hub.ActivateConnectionAsync(conn2.Id);
        await hub.ActivateConnectionAsync(conn3.Id);

        // 1. Safe pre-transmission statutory cancellation (Pending, 0 attempts) succeeds!
        var evSafe = await svc.EnqueueCbmsQueueEntryAsync(eCancelSafe.Id, new EnqueueCbmsSubmissionRequest(conn1.Id));
        var cancelledSafe = await hub.CancelOutboxEventAsync(evSafe.Id, "Operator cancelled before dispatch");
        Assert.Equal(IntegrationOutboxStatus.Cancelled, cancelledSafe.Status);

        // 2. Cancellation during in-flight statutory Processing rejected & cannot release reservation!
        var evFlight = await svc.EnqueueCbmsQueueEntryAsync(eInFlight.Id, new EnqueueCbmsSubmissionRequest(conn1.Id));
        var trackedFlight = await db.IntegrationOutboxEvents.SingleAsync(e => e.Id == evFlight.Id);
        trackedFlight.Claim("w-flight", DateTime.UtcNow, TimeSpan.FromMinutes(5), Guid.NewGuid());
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidDomainStateException>(() => hub.CancelOutboxEventAsync(evFlight.Id, "Trying cancel in flight"));
        var dupFlight = await Assert.ThrowsAsync<DomainException>(() => svc.EnqueueCbmsQueueEntryAsync(eInFlight.Id, new EnqueueCbmsSubmissionRequest(conn3.Id)));
        Assert.Equal("STATUTORY_DUPLICATE_SUBMISSION_BLOCKED", dupFlight.Code);

        // 3. Ambiguous statutory event on conn1 -> Cancel rejected AND cross-connection enqueue rejected!
        var evSusp = await svc.EnqueueCbmsQueueEntryAsync(eSuspAck.Id, new EnqueueCbmsSubmissionRequest(conn1.Id));
        await hub.ProcessPendingBatchAsync("w-tr", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var ambigCancelEx = await Assert.ThrowsAsync<DomainException>(() => hub.CancelOutboxEventAsync(evSusp.Id, "Trying cancel ambiguous"));
        Assert.Equal("STATUTORY_AMBIGUOUS_CANCELLATION_PROHIBITED", ambigCancelEx.Code);
        var crossAfterCancelEx = await Assert.ThrowsAsync<DomainException>(() => svc.EnqueueCbmsQueueEntryAsync(eSuspAck.Id, new EnqueueCbmsSubmissionRequest(conn3.Id)));
        Assert.Equal(StatutoryDispatchValidator.AmbiguousOutcomeErrorCode, crossAfterCancelEx.Code);

        // 4. T02-R01: Suspend conn1 -> ConfirmedAcceptedExternally reconciliation succeeds with 0 HTTP calls & conn1 remains Suspended!
        await hub.SuspendConnectionAsync(conn1.Id);
        var callsBeforeSuspRecon = handler.CapturedRequests.Count;
        var suspReconciled = await hub.ReplayOutboxEventAsync(evSusp.Id, new ReplayOutboxEventRequest(
            "tr-susp-ack-1",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedAcceptedExternally,
                ExternalReference: "IRD-SUSP-ACK-1",
                EvidenceSummary: "Verified in IRD portal while conn1 suspended")));
        Assert.Equal(IntegrationOutboxStatus.Succeeded, suspReconciled.Status);
        Assert.Equal(callsBeforeSuspRecon, handler.CapturedRequests.Count);
        Assert.Equal(IntegrationConnectionStatus.Suspended, (await hub.GetConnectionByIdAsync(conn1.Id))!.Status);
        Assert.Equal(1, await db.CbmsStatutoryQueueAuditLogs.CountAsync(a => a.QueueEntryId == eSuspAck.Id && a.Action == "ExternalAcknowledgementRecorded"));

        // 5. T02-R01: Ambiguous events on conn2 -> Retire conn2!
        var evRetAck = await svc.EnqueueCbmsQueueEntryAsync(eRetAck.Id, new EnqueueCbmsSubmissionRequest(conn2.Id));
        var evRetNA = await svc.EnqueueCbmsQueueEntryAsync(eRetNotAcc.Id, new EnqueueCbmsSubmissionRequest(conn2.Id));
        await hub.ProcessPendingBatchAsync("w-tr", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        await hub.RetireConnectionAsync(conn2.Id);

        // 5a. ConfirmedAcceptedExternally on Retired conn2 -> succeeds with 0 HTTP calls & conn2 remains Retired!
        var callsBeforeRetAck = handler.CapturedRequests.Count;
        var retAckRes = await hub.ReplayOutboxEventAsync(evRetAck.Id, new ReplayOutboxEventRequest(
            "tr-ret-ack-1",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedAcceptedExternally,
                ExternalReference: "IRD-RET-ACK-2",
                EvidenceSummary: "Verified accepted after conn2 retired")));
        Assert.Equal(IntegrationOutboxStatus.Succeeded, retAckRes.Status);
        Assert.Equal(callsBeforeRetAck, handler.CapturedRequests.Count);
        Assert.Equal(IntegrationConnectionStatus.Retired, (await hub.GetConnectionByIdAsync(conn2.Id))!.Status);

        // 5b. ConfirmedNotAccepted on Retired conn2 -> resolves to Cancelled (STATUTORY_RECONCILED_NOT_ACCEPTED),
        //     does NOT transmit through conn2, does NOT reactivate conn2, and atomically permits replacement conn3!
        var callsBeforeRetNA = handler.CapturedRequests.Count;
        var retNaRes = await hub.ReplayOutboxEventAsync(evRetNA.Id, new ReplayOutboxEventRequest(
            "tr-ret-na-1",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedNotAccepted,
                EvidenceSummary: "Verified absent in IRD portal; moving to replacement conn3")));
        Assert.Equal(IntegrationOutboxStatus.Cancelled, retNaRes.Status);
        Assert.Equal("STATUTORY_RECONCILED_NOT_ACCEPTED", retNaRes.LastErrorCode);
        Assert.Equal(callsBeforeRetNA, handler.CapturedRequests.Count);
        Assert.Equal(IntegrationConnectionStatus.Retired, (await hub.GetConnectionByIdAsync(conn2.Id))!.Status);

        // Replacement Active conn3 can now submit eRetNotAcc!
        return500 = false;
        var evRep = await svc.EnqueueCbmsQueueEntryAsync(eRetNotAcc.Id, new EnqueueCbmsSubmissionRequest(conn3.Id));
        var sweepRep = await hub.ProcessPendingBatchAsync("w-rep", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sweepRep.SucceededCount);
        Assert.Equal(IntegrationOutboxStatus.Succeeded, (await hub.GetOutboxEventByIdAsync(evRep.Id))!.Status);

        // 6. Ordinary non-statutory (Webhook) cancellation & inactive-connection replay prohibition preserved!
        var whConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "WH-TR-1", "WH TR", IntegrationCategory.Webhook, "CUSTOM",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://webhooks.partner.org/events"));
        await hub.ActivateConnectionAsync(whConn.Id);
        var whEv = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(whConn.Id, "OrderShipped", "wh-tr-1", "{\"ok\":true}"));
        var whCancelled = await hub.CancelOutboxEventAsync(whEv.Id, "Cancel ordinary webhook");
        Assert.Equal(IntegrationOutboxStatus.Cancelled, whCancelled.Status);
        await hub.SuspendConnectionAsync(whConn.Id);
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            hub.ReplayOutboxEventAsync(whEv.Id, new ReplayOutboxEventRequest("wh-rep-inactive", Reason: "Should fail")));
    }

    [Fact]
    public async Task Mdm52_FinalClosure_IntegrationOutboxController_InactiveConnectionReconciliationAndAuth()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var superId = Guid.NewGuid();
        var superCtx = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, superCtx, $"Mdm52_HttpClose_{Guid.NewGuid():N}");

        var le = CreateNepalLegalEntity("601234567");
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-HC", Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIHC", CompanyName = "NP Client", Currency = "NPR", Status = ClientStatus.Active };
        db.LegalEntities.Add(le);
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin" };
        superRole.RolePermissions.Add(new RolePermission { Role = superRole, PermissionKey = Permissions.Integrations.Manage });
        superRole.RolePermissions.Add(new RolePermission { Role = superRole, PermissionKey = Permissions.Integrations.OutboxReplay });
        var viewOnlyRole = new Role { RoleName = "IntViewOnly", Description = "ViewOnly" };
        viewOnlyRole.RolePermissions.Add(new RolePermission { Role = viewOnlyRole, PermissionKey = Permissions.Integrations.View });

        var superUser = new User { Id = superId, Email = "sa@hc.local", PasswordHash = "x", FirstName = "S", LastName = "A", UserType = UserType.Staff, Status = UserStatus.Active };
        var unauthStaff = new User { Email = "view@hc.local", PasswordHash = "x", FirstName = "V", LastName = "S", UserType = UserType.Staff, AssignedFacilityId = fac.Id, Status = UserStatus.Active };
        var drvUser = new User { Email = "drv@hc.local", PasswordHash = "x", FirstName = "D", LastName = "U", UserType = UserType.Driver, Status = UserStatus.Active };
        db.Roles.AddRange(superRole, viewOnlyRole);
        db.Users.AddRange(superUser, unauthStaff, drvUser);
        db.UserRoles.AddRange(
            new UserRole { User = superUser, Role = superRole },
            new UserRole { User = unauthStaff, Role = viewOnlyRole },
            new UserRole { User = drvUser, Role = viewOnlyRole });

        CbmsStatutoryQueueEntry MakeCbms(string num)
        {
            var inv = CreateIssuedInvoice(cli.Id, num, 1130m);
            db.Invoices.Add(inv);
            var json = $"{{\"invoice\":\"{num}\"}}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            var e = CbmsStatutoryQueueEntry.Create(
                cli.Id, fac.Id, le.Id, CbmsDocumentType.Invoice, inv.Id, num, "2082/83",
                "601234567", "IRD-SW-2026", "Buyer Corp", "609999999", "NPR", 1000m, 130m, 1130m,
                hash, json, superId);
            e.MarkReadyForDispatch(superId);
            db.CbmsStatutoryQueueEntries.Add(e);
            return e;
        }

        var eSusp = MakeCbms("INV-HC-SUSP");
        var eRet = MakeCbms("INV-HC-RET");
        await db.SaveChangesAsync();

        var handler = new ContractHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveStatutoryCbms = true });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), superCtx, vaultOpts, devEnv);
        var (reg, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var validator = new StatutoryDispatchValidator(db);
        var dispatcher = new ExternalConnectorEventDispatcher(reg, vault, new SandboxIntegrationEventDispatcher(), extOpts, validator);
        var hub = new IntegrationHubService(db, superCtx, dispatcher, new IntegrationHubAuthorization(db, superCtx), validator);
        var svc = new ExternalConnectorService(db, hub, vault, reg, nrb, extOpts, validator);

        var connSusp = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-HC-S", "CBMS Susp", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/submit"));
        var connRet = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-HC-R", "CBMS Ret", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-dr.ird.gov.np/api/submit"));
        await hub.ActivateConnectionAsync(connSusp.Id);
        await hub.ActivateConnectionAsync(connRet.Id);

        var evSusp = await svc.EnqueueCbmsQueueEntryAsync(eSusp.Id, new EnqueueCbmsSubmissionRequest(connSusp.Id));
        var evRet = await svc.EnqueueCbmsQueueEntryAsync(eRet.Id, new EnqueueCbmsSubmissionRequest(connRet.Id));
        await hub.ProcessPendingBatchAsync("w-hc", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        await hub.SuspendConnectionAsync(connSusp.Id);
        await hub.RetireConnectionAsync(connRet.Id);

        var callsBefore = handler.CapturedRequests.Count;
        var saCtrl = new IntegrationOutboxController(hub, new IntegrationHubAuthorization(db, superCtx));

        // 1. HTTP ConfirmedAcceptedExternally on Suspended connection succeeds without HTTP transmission
        var r1 = await saCtrl.Replay(evSusp.Id, new ReplayOutboxEventRequest(
            "hc-ack-1",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedAcceptedExternally,
                ExternalReference: "IRD-HC-ACK-1",
                EvidenceSummary: "Verified via HTTP API")), default);
        var dto1 = Assert.IsType<IntegrationOutboxEventDto>(Assert.IsType<OkObjectResult>(r1.Result).Value);
        Assert.Equal(IntegrationOutboxStatus.Succeeded, dto1.Status);
        Assert.Equal(callsBefore, handler.CapturedRequests.Count);

        // 2. HTTP ConfirmedNotAccepted on Retired connection resolves & releases reservation without reactivating or transmitting
        var r2 = await saCtrl.Replay(evRet.Id, new ReplayOutboxEventRequest(
            "hc-na-1",
            Reconciliation: new StatutoryReconciliationEvidence(
                StatutoryReconciliationDecision.ConfirmedNotAccepted,
                EvidenceSummary: "Verified absent via HTTP API")), default);
        var dto2 = Assert.IsType<IntegrationOutboxEventDto>(Assert.IsType<OkObjectResult>(r2.Result).Value);
        Assert.Equal(IntegrationOutboxStatus.Cancelled, dto2.Status);
        Assert.Equal("STATUTORY_RECONCILED_NOT_ACCEPTED", dto2.LastErrorCode);
        Assert.Equal(callsBefore, handler.CapturedRequests.Count);
        Assert.Equal(IntegrationConnectionStatus.Retired, (await hub.GetConnectionByIdAsync(connRet.Id))!.Status);

        // 3. Unauthorized callers (view-only Staff & Driver) strictly prohibited (403 Forbidden)
        var unauthCtrl = new IntegrationOutboxController(hub, new IntegrationHubAuthorization(db, new TestCurrentUserContext { UserId = unauthStaff.Id, UserType = UserType.Staff }));
        await Assert.ThrowsAsync<ForbiddenException>(() => unauthCtrl.Replay(evRet.Id, new ReplayOutboxEventRequest("hc-u1"), default));

        var drvCtrl = new IntegrationOutboxController(hub, new IntegrationHubAuthorization(db, new TestCurrentUserContext { UserId = drvUser.Id, UserType = UserType.Driver }));
        await Assert.ThrowsAsync<ForbiddenException>(() => drvCtrl.Replay(evRet.Id, new ReplayOutboxEventRequest("hc-d1"), default));

        // 4. Ordinary inactive-connection replay remains strictly prohibited
        var whConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "WH-HC-1", "WH HC", IntegrationCategory.Webhook, "CUSTOM",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://webhooks.partner.org/events"));
        await hub.ActivateConnectionAsync(whConn.Id);
        var whEv = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(whConn.Id, "Evt", "wh-hc-1", "{\"ok\":true}"));
        await hub.SuspendConnectionAsync(whConn.Id);
        await Assert.ThrowsAsync<InvalidDomainStateException>(() => saCtrl.Replay(whEv.Id, new ReplayOutboxEventRequest("hc-wh-1", Reason: "ordinary"), default));
    }
}
