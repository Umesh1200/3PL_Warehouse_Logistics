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
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;

namespace Warehouse3PL.UnitTests.Integrations;

/// <summary>
/// MDM-5.2 External Integration Connectors contract, safeguard, vault, and RBAC regression suite.
/// Covers IRD CBMS (MDM-3.5), DRI VCTS (MDM-4.2), NRB Daily FX (MDM-1.2), HMAC-signed Webhook/Carrier
/// connectors, D2/D5 Production fail-closed gating, secret redaction, and Client/Driver isolation.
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

    private sealed class ContractHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(Uri Uri, Dictionary<string, string> Headers, string Body)> CapturedRequests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
            CapturedRequests.Add((request.RequestUri!, headers, body));
            return responder(request, body);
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

    [Fact]
    public async Task Mdm52_CbmsConnector_EnforcesMdm35ReadinessHashVaultAuthAckAndD2Gate()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_Cbms_{Guid.NewGuid():N}");

        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-NP1", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLINP1", CompanyName = "Nepal Retail", Currency = "NPR", Status = ClientStatus.Active };
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        var canonicalJson = "{\"invoiceNumber\":\"INV-NP-001\",\"total\":1130.00}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson))).ToLowerInvariant();
        var cbmsEntry = CbmsStatutoryQueueEntry.Create(
            clientId: cli.Id, facilityId: fac.Id, legalEntityId: Guid.NewGuid(),
            documentType: CbmsDocumentType.Invoice, documentId: Guid.NewGuid(),
            documentNumber: "INV-NP-001", fiscalYearLabel: "2082/83",
            sellerPanSnapshot: "601234567", iroSoftwarePermitRefSnapshot: "IRD-SW-2026",
            buyerNameSnapshot: "Buyer Pvt Ltd", buyerTaxNumberSnapshot: "609999999",
            currency: "NPR", subtotalAmount: 1000m, taxAmount: 130m, totalAmount: 1130m,
            isTaxBreakdownResolved: true, taxBreakdownStatus: "RESOLVED_INVOICE",
            payloadHashSha256: hash, canonicalPayloadJson: canonicalJson,
            actorUserId: user.UserId!.Value, nowUtc: DateTime.UtcNow);
        db.CbmsStatutoryQueueEntries.Add(cbmsEntry);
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
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts);
        var hub = new IntegrationHubService(db, user, dispatcher);
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-SBX", "IRD CBMS Sandbox", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "NP", fac.Id, cli.Id,
            BaseEndpointUrl: "https://cbms-sandbox.ird.gov.np.local/api/v1/submit"));
        await hub.ActivateConnectionAsync(conn.Id);
        await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "ird-vaulted-api-key-9999"));

        // 1. Entry still QueuedPendingConnector (not ReadyForDispatch) -> REJECTED!
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            svc.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(conn.Id)));

        // 2. Mark ReadyForDispatch -> enqueue succeeds -> contract HTTP dispatch succeeds with vaulted X-Api-Key!
        cbmsEntry.MarkReadyForDispatch(user.UserId!.Value, "Verified ready", DateTime.UtcNow);
        await db.SaveChangesAsync();

        var ev = await svc.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(conn.Id, "corr-cbms-1"));
        var sweep = await hub.ProcessPendingBatchAsync("cbms-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sweep.SucceededCount);
        Assert.Single(handler.CapturedRequests);
        Assert.Equal("ird-vaulted-api-key-9999", handler.CapturedRequests[0].Headers["X-Api-Key"]);
        Assert.Equal(ev.IdempotencyKey, handler.CapturedRequests[0].Headers["Idempotency-Key"]);

        // 3. Missing acknowledgementCode from upstream -> DeadLettered (CBMS_MISSING_AUTHORITY_ACK), never fabricated!
        returnValidAck = false;
        var evNoAck = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            conn.Id, "CbmsStatutorySubmission", "cbms-no-ack-1",
            "{\"queueEntryId\":\"1\",\"sellerPan\":\"601234567\",\"payloadHashSha256\":\"abc\",\"isTaxBreakdownResolved\":true}", MaxAttempts: 1));
        await hub.ProcessPendingBatchAsync("cbms-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        var afterNoAck = await hub.GetOutboxEventByIdAsync(evNoAck.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, afterNoAck!.Status);
        Assert.Equal("CBMS_MISSING_AUTHORITY_ACK", afterNoAck.LastErrorCode);

        // 4. Production CBMS with EnableLiveStatutoryCbms=false -> fail closed MDM_5_2_CONNECTOR_GATED (zero HTTP calls!)
        var prodConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-PROD", "IRD CBMS Prod", IntegrationCategory.StatutoryCbms, "IRD-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.ApiKey, "NP",
            BaseEndpointUrl: "https://cbms.ird.gov.np/api/v1/submit"));
        await hub.ActivateConnectionAsync(prodConn.Id);
        var prodEv = await svc.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(prodConn.Id));
        var callsBefore = handler.CapturedRequests.Count;
        await hub.ProcessPendingBatchAsync("cbms-prod-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(callsBefore, handler.CapturedRequests.Count); // Zero external calls when D2 gated!
        var prodAfter = await hub.GetOutboxEventByIdAsync(prodEv.Id);
        Assert.Equal("MDM_5_2_CONNECTOR_GATED", prodAfter!.LastErrorCode);
    }

    [Fact]
    public async Task Mdm52_NrbFxPollingConnector_IngestsMultiUnitDraftsIdempotentlyAndEnforcesD2Gate()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm52_Nrb_{Guid.NewGuid():N}");

        var nrbJson = """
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
            Content = new StringContent(nrbJson, Encoding.UTF8, "application/json")
        });

        var extOpts = Options.Create(new ExternalConnectorOptions { EnableLiveNrbFxPolling = false });
        var vaultOpts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var vault = new CredentialVaultService(db, new LocalEncryptedCredentialVaultBackend(vaultOpts, devEnv), user, vaultOpts, devEnv);
        var (registry, nrb) = BuildRegistry(new HttpClient(handler), extOpts);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts);

        var sbxConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "NRB-FX-SBX", "NRB FX Sandbox", IntegrationCategory.StatutoryFx, "NRB-NP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP",
            BaseEndpointUrl: "https://www.nrb.org.np.local/api/forex/v1/rates"));
        await hub.ActivateConnectionAsync(sbxConn.Id);

        // Poll 1 -> creates 2 Draft FxRateRecords (never auto-approved!)
        var poll1 = await svc.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(sbxConn.Id, new DateOnly(2026, 12, 9)));
        Assert.True(poll1.IsSimulated);
        Assert.Equal("ContractTestHttp", poll1.OutcomeMode);
        Assert.Equal(2, poll1.DraftRatesCreatedCount);
        Assert.Equal(0, poll1.DuplicateRatesSkippedCount);

        var inrDraft = await db.FxRateRecords.AsNoTracking().SingleAsync(r => r.BaseCurrencyCode == "INR");
        Assert.Equal(100, inrDraft.UnitMultiplier);
        Assert.Equal(FxRateApprovalStatus.Draft, inrDraft.ApprovalStatus);
        Assert.False(inrDraft.IsActive);
        Assert.Equal(FxRateSourceAuthority.NRB, inrDraft.SourceAuthority);
        Assert.NotEmpty(inrDraft.IntegrityHash!);

        // Poll 2 (same bulletin) -> idempotently skips duplicates!
        var poll2 = await svc.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(sbxConn.Id, new DateOnly(2026, 12, 9)));
        Assert.Equal(0, poll2.DraftRatesCreatedCount);
        Assert.Equal(2, poll2.DuplicateRatesSkippedCount);

        // Production NRB FX with EnableLiveNrbFxPolling=false -> fail closed MDM_5_2_CONNECTOR_GATED!
        var prodConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "NRB-FX-PROD", "NRB FX Prod", IntegrationCategory.StatutoryFx, "NRB-NP",
            IntegrationEnvironment.Production, IntegrationAuthType.None, "NP",
            BaseEndpointUrl: "https://www.nrb.org.np/api/forex/v1/rates"));
        await hub.ActivateConnectionAsync(prodConn.Id);

        var gateEx = await Assert.ThrowsAsync<DomainException>(() =>
            svc.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(prodConn.Id)));
        Assert.Equal("MDM_5_2_CONNECTOR_GATED", gateEx.Code);
    }

    [Fact]
    public async Task Mdm52_HmacWebhookConnector_SignsWithVaultedSecret_RedactsErrors_AndEnforcesClientDriverRbac()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var superId = Guid.NewGuid();
        var superCtx = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, superCtx, $"Mdm52_Hmac_{Guid.NewGuid():N}");

        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-WH1", Name = "WH1", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIWH1", CompanyName = "Webhook Client", Currency = "USD", Status = ClientStatus.Active };
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

        var intRole = new Role { RoleName = "IntUser", Description = "Int" };
        intRole.RolePermissions.Add(new RolePermission { Role = intRole, PermissionKey = Permissions.Integrations.View });
        intRole.RolePermissions.Add(new RolePermission { Role = intRole, PermissionKey = Permissions.Integrations.Manage });
        var cliUser = new User { Email = "cli@wh.local", PasswordHash = "x", FirstName = "C", LastName = "U", UserType = UserType.Client, ClientId = cli.Id, Status = UserStatus.Active };
        var drvUser = new User { Email = "drv@wh.local", PasswordHash = "x", FirstName = "D", LastName = "U", UserType = UserType.Driver, Status = UserStatus.Active };
        db.Roles.Add(intRole);
        db.Users.AddRange(cliUser, drvUser);
        db.UserRoles.AddRange(new UserRole { User = cliUser, Role = intRole }, new UserRole { User = drvUser, Role = intRole });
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
        var dispatcher = new ExternalConnectorEventDispatcher(registry, vault, new SandboxIntegrationEventDispatcher(), extOpts);
        var hub = new IntegrationHubService(db, superCtx, dispatcher);
        var svc = new ExternalConnectorService(db, hub, vault, registry, nrb, extOpts);

        var whConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "WH-CLI1", "Client Webhook", IntegrationCategory.Webhook, "CUSTOM",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.HmacSharedSecret, "US", fac.Id, cli.Id,
            BaseEndpointUrl: "https://webhooks.partner.local/events"));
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

        // 2. Transient 503 failure redacts vaulted secret from LastErrorMessage!
        mode = "503";
        var ev503 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(whConn.Id, "ShipmentDispatched", "wh-k2", payload, MaxAttempts: 3));
        var s2 = await hub.ProcessPendingBatchAsync("wh-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, s2.RetryScheduledCount);
        var after503 = await hub.GetOutboxEventByIdAsync(ev503.Id);
        Assert.Equal(IntegrationOutboxStatus.FailedRetryable, after503!.Status);
        Assert.DoesNotContain(hmacSecret, after503.LastErrorMessage ?? string.Empty);

        // 3. RBAC: Client sees only non-platform connectors & is denied CBMS/VCTS/NRB endpoints; Driver strictly denied!
        var cliCtx = new TestCurrentUserContext { UserId = cliUser.Id, UserType = UserType.Client, TenantId = cli.Id };
        var cliCtrl = new ExternalConnectorsController(svc, hub, new IntegrationHubAuthorization(db, cliCtx));
        var catRes = await cliCtrl.GetCatalog(default);
        var catItems = Assert.IsAssignableFrom<IReadOnlyList<ExternalConnectorDescriptorDto>>(Assert.IsType<OkObjectResult>(catRes.Result).Value);
        Assert.DoesNotContain(catItems, c => IntegrationConnection.IsPlatformRestrictedCategory(c.Category));
        await Assert.ThrowsAsync<ForbiddenException>(() => cliCtrl.PollNrbFx(new PollNrbFxRatesRequest(whConn.Id), default));

        var drvCtx = new TestCurrentUserContext { UserId = drvUser.Id, UserType = UserType.Driver };
        var drvCtrl = new ExternalConnectorsController(svc, hub, new IntegrationHubAuthorization(db, drvCtx));
        await Assert.ThrowsAsync<ForbiddenException>(() => drvCtrl.GetCatalog(default));
    }
}
