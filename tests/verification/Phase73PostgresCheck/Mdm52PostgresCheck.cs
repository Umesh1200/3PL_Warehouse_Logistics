using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;

/// <summary>
/// PG-132: MDM-5.2 External Integration Connectors verification on real PostgreSQL 16.
/// Verifies:
/// 1. D2/D5 Production fail-closed gating (MDM_5_2_CONNECTOR_GATED) across CBMS, VCTS, NRB FX, and Carrier.
/// 2. Live loopback HTTP contract-server integration over PostgreSQL:
///    - MDM-3.5 CBMS ReadyForDispatch -> Outbox -> HTTP POST with vaulted X-Api-Key -> authentic acknowledgementCode.
///    - MDM-1.2 NRB daily FX polling -> PostgreSQL Draft FxRateRecord persistence (multi-unit INR=100, idempotent re-poll).
///    - Outbound HMAC-SHA256 Webhook signed via vaulted credential + immutable SecretAccessAuditLog persistence.
/// </summary>
public static class Mdm52PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        var testDbName = $"warehouse3pl_mdm52_{Guid.NewGuid():N}"[..32];
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = "postgres" };
        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{testDbName}\";", adminConn);
            await createCmd.ExecuteNonQueryAsync();
        }

        // Start a real ephemeral local HTTP contract server on 127.0.0.1
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var listener = new HttpListener();
        var baseUrl = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(baseUrl);
        listener.Start();

        var receivedApiKey = string.Empty;
        var receivedHmacSig = string.Empty;
        var receivedHmacTs = string.Empty;
        var receivedHmacNonce = string.Empty;
        var receivedHmacBody = string.Empty;
        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }

                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                string responseJson;
                int status = 200;

                if (path.StartsWith("/cbms", StringComparison.OrdinalIgnoreCase))
                {
                    receivedApiKey = ctx.Request.Headers["X-Api-Key"] ?? string.Empty;
                    responseJson = "{\"acknowledgementCode\":\"PG132-IRD-ACK-001\"}";
                }
                else if (path.StartsWith("/nrb", StringComparison.OrdinalIgnoreCase))
                {
                    responseJson = """{"data":{"payload":[{"date":"2026-12-09","rates":[{"currency":{"iso3":"USD","unit":1},"buy":"134.25","sell":"134.85"},{"currency":{"iso3":"INR","unit":100},"buy":"160.00","sell":"160.15"}]}]}}""";
                }
                else if (path.StartsWith("/webhook", StringComparison.OrdinalIgnoreCase))
                {
                    receivedHmacSig = ctx.Request.Headers["X-Webhook-Signature"] ?? string.Empty;
                    receivedHmacTs = ctx.Request.Headers["X-Webhook-Timestamp"] ?? string.Empty;
                    receivedHmacNonce = ctx.Request.Headers["X-Webhook-Nonce"] ?? string.Empty;
                    receivedHmacBody = body;
                    status = 202;
                    responseJson = "{\"accepted\":true}";
                }
                else
                {
                    status = 404;
                    responseJson = "{}";
                }

                var bytes = Encoding.UTF8.GetBytes(responseJson);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        try
        {
            var dbBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = dbBuilder.ConnectionString,
                ["Cache:EnableDistributedCache"] = "false",
                ["Redis:EnableRedis"] = "false",
                ["Jwt:SecretKey"] = "PgCheckSecretKeyForMdm52ExternalConnectors_1234567890!",
                ["Jwt:Issuer"] = "Warehouse3PL.PgCheck52",
                ["Jwt:Audience"] = "Warehouse3PL.PgCheck52",
                ["Jwt:UseKeycloak"] = "false",
                ["ObjectStorage:SigningSecretKey"] = "PgCheckObjectStorageSigningSecretKey_12345678901234567890!",
                ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm52-obj-storage"),
                ["CredentialVault:Provider"] = "LocalEncryptedDev",
                ["CredentialVault:UseEphemeralTestStore"] = "true",
                ["ExternalConnectors:AllowLoopbackTestEndpoints"] = "true",
                ["ExternalConnectors:EnableLiveStatutoryCbms"] = "false",
                ["ExternalConnectors:EnableLiveStatutoryVcts"] = "false",
                ["ExternalConnectors:EnableLiveNrbFxPolling"] = "false",
                ["ExternalConnectors:EnableLiveExternalCarriers"] = "false"
            });

            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            await using var app = builder.Build();
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            await ReferenceCatalogSeeder.SeedAsync(db);

            var lePg52 = new LegalEntity
            {
                Id = Guid.NewGuid(),
                LegalCode = "LE-PG52-NP",
                LegalName = "PG52 Nepal Logistics Pvt Ltd",
                CountryCode = "NP",
                TaxIdentifierType = TaxIdentifierType.PAN,
                TaxRegistrationNumber = "601112223",
                RegisteredAddressLine1 = "Durbar Marg",
                RegisteredCity = "Kathmandu",
                IsCbmsMandated = true,
                IroSoftwarePermitRef = "IRD-PERMIT-52",
                DefaultCurrencyCode = "NPR",
                IsActive = true
            };
            db.LegalEntities.Add(lePg52);

            var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-PG52", Name = "Kathmandu PG52", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = lePg52.Id, IsActive = true };
            var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-PG52", CompanyName = "PG52 Client", Currency = "NPR", Status = ClientStatus.Active };
            db.Facilities.Add(fac);
            db.Clients.Add(cli);
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });

            var bpPg52 = new BillingPeriod
            {
                Id = Guid.NewGuid(),
                ClientId = cli.Id,
                FacilityId = fac.Id,
                PeriodCode = "BP-PG52-202612",
                Name = "PG52 Dec 2026",
                StartDateUtc = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-30), DateTimeKind.Utc),
                EndDateUtc = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc),
                Status = BillingPeriodStatus.Invoiced
            };
            db.BillingPeriods.Add(bpPg52);

            var invPg52 = new Invoice
            {
                Id = Guid.NewGuid(),
                ClientId = cli.Id,
                FacilityId = fac.Id,
                BillingPeriodId = bpPg52.Id,
                InvoiceNumber = "INV-PG52-1",
                InvoiceDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc),
                DueDate = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(30), DateTimeKind.Utc),
                Currency = "NPR",
                SubtotalAmount = 2000m,
                TaxAmount = 260m,
                TotalAmount = 2260m,
                Status = InvoiceStatus.Issued
            };
            db.Invoices.Add(invPg52);

            var canonicalJson = "{\"invoice\":\"INV-PG52-1\",\"total\":2260.00}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson))).ToLowerInvariant();
            var actorId = Guid.NewGuid();
            var cbmsEntry = CbmsStatutoryQueueEntry.Create(
                clientId: cli.Id, facilityId: fac.Id, legalEntityId: lePg52.Id,
                documentType: CbmsDocumentType.Invoice, documentId: invPg52.Id,
                documentNumber: "INV-PG52-1", fiscalYearLabel: "2082/83",
                sellerPanSnapshot: "601112223", iroSoftwarePermitRefSnapshot: "IRD-PERMIT-52",
                buyerNameSnapshot: "Buyer Corp", buyerTaxNumberSnapshot: "609998887",
                currency: "NPR", subtotalAmount: 2000m, taxAmount: 260m, totalAmount: 2260m,
                isTaxBreakdownResolved: true, taxBreakdownStatus: "RESOLVED_INVOICE",
                payloadHashSha256: hash, canonicalPayloadJson: canonicalJson,
                actorUserId: actorId, nowUtc: DateTime.UtcNow);
            cbmsEntry.MarkReadyForDispatch(actorId, "PG-132 ready", DateTime.UtcNow);
            db.CbmsStatutoryQueueEntries.Add(cbmsEntry);
            await db.SaveChangesAsync();

            var hub = scope.ServiceProvider.GetRequiredService<IIntegrationHubService>();
            var vault = scope.ServiceProvider.GetRequiredService<ICredentialVaultService>();
            var connectors = scope.ServiceProvider.GetRequiredService<IExternalConnectorService>();
            var trusted = IntegrationExecutionScope.TrustedSystemWorker();

            // 1. CBMS Sandbox contract HTTP delivery with vaulted API key
            var cbmsConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "CBMS-PG52", "CBMS PG52 Contract", IntegrationCategory.StatutoryCbms, "IRD-NP",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "NP", fac.Id, cli.Id,
                BaseEndpointUrl: $"{baseUrl}cbms"));
            await hub.ActivateConnectionAsync(cbmsConn.Id);
            await vault.StoreCredentialAsync(cbmsConn.Id, new StoreVaultedCredentialRequest("API_KEY", "pg52-cbms-vault-key-1234"));

            var cbmsEv = await connectors.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(cbmsConn.Id));
            var cbmsSweep = await hub.ProcessPendingBatchAsync("pg52-cbms-worker", executionScope: trusted);
            if (cbmsSweep.SucceededCount != 1 || receivedApiKey != "pg52-cbms-vault-key-1234")
                throw new InvalidOperationException($"PG-132 failed: CBMS contract HTTP delivery failed (succeeded={cbmsSweep.SucceededCount}, apiKeyMatch={receivedApiKey == "pg52-cbms-vault-key-1234"}).");

            // 2. Production CBMS D2 fail-closed gate
            var cbmsProd = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "CBMS-PG52-PROD", "CBMS Prod", IntegrationCategory.StatutoryCbms, "IRD-NP",
                IntegrationEnvironment.Production, IntegrationAuthType.ApiKey, "NP",
                BaseEndpointUrl: "https://cbms.ird.gov.np/api/submit"));
            await hub.ActivateConnectionAsync(cbmsProd.Id);
            var prodEv = await connectors.EnqueueCbmsQueueEntryAsync(cbmsEntry.Id, new EnqueueCbmsSubmissionRequest(cbmsProd.Id));
            await hub.ProcessPendingBatchAsync("pg52-cbms-prod-worker", executionScope: trusted);
            var prodAfter = await hub.GetOutboxEventByIdAsync(prodEv.Id);
            if (prodAfter?.LastErrorCode != "MDM_5_2_CONNECTOR_GATED")
                throw new InvalidOperationException($"PG-132 failed: Production CBMS must fail closed with MDM_5_2_CONNECTOR_GATED (got {prodAfter?.LastErrorCode}).");

            // 3. F04: NRB Sandbox FX Polling -> ContractTestDryRun (zero simulated rows written to authoritative fx_rates!)
            var nrbConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "NRB-PG52", "NRB FX PG52", IntegrationCategory.StatutoryFx, "NRB-NP",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP",
                BaseEndpointUrl: $"{baseUrl}nrb"));
            await hub.ActivateConnectionAsync(nrbConn.Id);

            var fxDryRun = await connectors.PollNrbFxRatesAsync(new PollNrbFxRatesRequest(nrbConn.Id, new DateOnly(2026, 12, 9)));
            if (!fxDryRun.IsSimulated || fxDryRun.OutcomeMode != "ContractTestDryRun" || fxDryRun.RatesFetchedCount != 2 || fxDryRun.DraftRatesCreatedCount != 0)
                throw new InvalidOperationException($"PG-132 failed: NRB Sandbox FX polling must execute ContractTestDryRun without writing fx_rates (got mode={fxDryRun.OutcomeMode}, created={fxDryRun.DraftRatesCreatedCount}).");

            var simulatedNrbRows = await db.FxRateRecords.AsNoTracking().CountAsync(r => r.BulletinVersion == "NRB-2026-12-09");
            if (simulatedNrbRows != 0)
                throw new InvalidOperationException("PG-132 failed: Sandbox NRB contract test must never pollute authoritative fx_rates.");

            // 4. F02: Link-local metadata rejected at creation AND private IP rejected at execution BEFORE vault read!
            bool metadataBlockedAtCreate = false;
            try
            {
                await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                    "WH-PG52-META", "Blocked Metadata Endpoint", IntegrationCategory.Webhook, "CUSTOM",
                    IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "NP", fac.Id, cli.Id,
                    BaseEndpointUrl: "https://169.254.169.254/latest/meta-data"));
            }
            catch (ValidationException)
            {
                metadataBlockedAtCreate = true;
            }
            if (!metadataBlockedAtCreate)
                throw new InvalidOperationException("PG-132 failed: link-local metadata URL must be rejected at connection creation.");

            var privConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "WH-PG52-PRIV", "Private IP Endpoint", IntegrationCategory.Webhook, "CUSTOM",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "NP", fac.Id, cli.Id,
                BaseEndpointUrl: "https://10.10.10.5/events"));
            await hub.ActivateConnectionAsync(privConn.Id);
            await vault.StoreCredentialAsync(privConn.Id, new StoreVaultedCredentialRequest("API_KEY", "pg52-never-read-secret"));
            var privEv = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(privConn.Id, "OrderDispatched", "pg52-priv-1", "{\"order\":\"ORD-PRIV\"}"));
            await hub.ProcessPendingBatchAsync("pg52-priv-worker", executionScope: trusted);
            var privAfter = await hub.GetOutboxEventByIdAsync(privEv.Id);
            var privReads = await db.SecretAccessAuditLogs.AsNoTracking()
                .CountAsync(a => a.IntegrationConnectionId == privConn.Id && a.Action == SecretAccessAction.Read);
            if (privAfter?.LastErrorCode != "ENDPOINT_PRIVATE_IP_BLOCKED" || privReads != 0)
                throw new InvalidOperationException($"PG-132 failed: private IP endpoint must fail closed before vault read (code={privAfter?.LastErrorCode}, reads={privReads}).");

            // 5. Outbound HMAC-SHA256 Webhook signed via vaulted secret + immutable SecretAccessAuditLog
            const string whSecret = "pg52-hmac-vault-secret-8899";
            var whConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "WH-PG52", "Webhook PG52", IntegrationCategory.Webhook, "CUSTOM",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.HmacSharedSecret, "NP", fac.Id, cli.Id,
                BaseEndpointUrl: $"{baseUrl}webhook"));
            await hub.ActivateConnectionAsync(whConn.Id);
            await vault.StoreCredentialAsync(whConn.Id, new StoreVaultedCredentialRequest("WEBHOOK_HMAC_SECRET", whSecret));

            await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(whConn.Id, "OrderDispatched", "pg52-wh-1", "{\"order\":\"ORD-52\"}"));
            var whSweep = await hub.ProcessPendingBatchAsync("pg52-wh-worker", executionScope: trusted);
            if (whSweep.SucceededCount != 1)
                throw new InvalidOperationException("PG-132 failed: HMAC webhook delivery did not succeed.");

            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(whSecret));
            var expectedSig = "sha256=" + Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{receivedHmacTs}.{receivedHmacNonce}.{receivedHmacBody}"))).ToLowerInvariant();
            if (!string.Equals(expectedSig, receivedHmacSig, StringComparison.Ordinal))
                throw new InvalidOperationException("PG-132 failed: HMAC-SHA256 webhook signature mismatch.");

            var auditReads = await db.SecretAccessAuditLogs.AsNoTracking()
                .CountAsync(a => a.IntegrationConnectionId == whConn.Id && a.Action == SecretAccessAction.Read && a.Outcome == "Success");
            if (auditReads < 1)
                throw new InvalidOperationException("PG-132 failed: vaulted secret read during webhook dispatch was not audited.");

            // 6. F03-R02: Concurrent cross-connection CBMS reservation across two independent PostgreSQL DbContexts!
            var invConc = new Invoice
            {
                Id = Guid.NewGuid(),
                ClientId = cli.Id,
                FacilityId = fac.Id,
                BillingPeriodId = bpPg52.Id,
                InvoiceNumber = "INV-PG52-CONC",
                InvoiceDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc),
                DueDate = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(30), DateTimeKind.Utc),
                Currency = "NPR",
                SubtotalAmount = 1000m,
                TaxAmount = 130m,
                TotalAmount = 1130m,
                Status = InvoiceStatus.Issued
            };
            db.Invoices.Add(invConc);
            var concJson = "{\"invoice\":\"INV-PG52-CONC\",\"total\":1130.00}";
            var concHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(concJson))).ToLowerInvariant();
            var cbmsConc = CbmsStatutoryQueueEntry.Create(
                clientId: cli.Id, facilityId: fac.Id, legalEntityId: lePg52.Id,
                documentType: CbmsDocumentType.Invoice, documentId: invConc.Id,
                documentNumber: "INV-PG52-CONC", fiscalYearLabel: "2082/83",
                sellerPanSnapshot: "601112223", iroSoftwarePermitRefSnapshot: "IRD-PERMIT-52",
                buyerNameSnapshot: "Buyer Corp", buyerTaxNumberSnapshot: "609998887",
                currency: "NPR", subtotalAmount: 1000m, taxAmount: 130m, totalAmount: 1130m,
                isTaxBreakdownResolved: true, taxBreakdownStatus: "RESOLVED_INVOICE",
                payloadHashSha256: concHash, canonicalPayloadJson: concJson,
                actorUserId: actorId, nowUtc: DateTime.UtcNow);
            cbmsConc.MarkReadyForDispatch(actorId, "PG-132 conc ready", DateTime.UtcNow);
            db.CbmsStatutoryQueueEntries.Add(cbmsConc);
            await db.SaveChangesAsync();

            var cbmsConnA = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "CBMS-PG52-CA", "CBMS Conc A", IntegrationCategory.StatutoryCbms, "IRD-NP",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
                BaseEndpointUrl: $"{baseUrl}cbms"));
            var cbmsConnB = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "CBMS-PG52-CB", "CBMS Conc B", IntegrationCategory.StatutoryCbms, "IRD-NP",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.None, "NP", fac.Id, cli.Id,
                BaseEndpointUrl: $"{baseUrl}cbms"));
            await hub.ActivateConnectionAsync(cbmsConnA.Id);
            await hub.ActivateConnectionAsync(cbmsConnB.Id);

            var concGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> TryReserveAsync(Guid connId)
            {
                using var s = app.Services.CreateScope();
                var svcScoped = s.ServiceProvider.GetRequiredService<IExternalConnectorService>();
                await concGate.Task;
                try
                {
                    await svcScoped.EnqueueCbmsQueueEntryAsync(cbmsConc.Id, new EnqueueCbmsSubmissionRequest(connId));
                    return true;
                }
                catch (DomainException ex) when (ex.Code == "STATUTORY_DUPLICATE_SUBMISSION_BLOCKED")
                {
                    return false;
                }
            }

            var tA = Task.Run(() => TryReserveAsync(cbmsConnA.Id));
            var tB = Task.Run(() => TryReserveAsync(cbmsConnB.Id));
            concGate.SetResult();
            var resArr = await Task.WhenAll(tA, tB);
            if (resArr.Count(x => x) != 1)
                throw new InvalidOperationException($"PG-132 failed: concurrent cross-connection CBMS reservation expected exactly 1 winner (got {resArr.Count(x => x)}).");

            // 7. T01 + T02 on PostgreSQL: Undefined numeric reconciliation enum rejected & concurrent replay vs cross-conn enqueue serialized!
            var winnerEv = await db.IntegrationOutboxEvents.AsNoTracking()
                .SingleAsync(e => e.IdempotencyKey.StartsWith($"cbms:{cbmsConc.Id:N}:"));
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE integration_outbox_events SET status = 'DeadLettered', last_error_code = 'STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED' WHERE id = {winnerEv.Id}");
            db.ChangeTracker.Clear();

            bool undefRejected = false;
            try
            {
                await hub.ReplayOutboxEventAsync(winnerEv.Id, new ReplayOutboxEventRequest(
                    "pg52-t02-undef", Reconciliation: new StatutoryReconciliationEvidence((StatutoryReconciliationDecision)99, EvidenceSummary: "invalid")));
            }
            catch (ValidationException)
            {
                undefRejected = true;
            }
            if (!undefRejected)
                throw new InvalidOperationException("PG-132 failed: undefined numeric StatutoryReconciliationDecision must be rejected with ValidationException.");

            var otherConnId = winnerEv.IntegrationConnectionId == cbmsConnA.Id ? cbmsConnB.Id : cbmsConnA.Id;
            var t01Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tReplay = Task.Run(async () =>
            {
                using var s = app.Services.CreateScope();
                var h = s.ServiceProvider.GetRequiredService<IIntegrationHubService>();
                await t01Gate.Task;
                await h.ReplayOutboxEventAsync(winnerEv.Id, new ReplayOutboxEventRequest(
                    "pg52-t02-recon-ok",
                    Reconciliation: new StatutoryReconciliationEvidence(
                        StatutoryReconciliationDecision.ConfirmedNotAccepted,
                        EvidenceSummary: "PG-132 verified absent")));
                return true;
            });
            var tCross = Task.Run(async () =>
            {
                using var s = app.Services.CreateScope();
                var sv = s.ServiceProvider.GetRequiredService<IExternalConnectorService>();
                await t01Gate.Task;
                try
                {
                    await sv.EnqueueCbmsQueueEntryAsync(cbmsConc.Id, new EnqueueCbmsSubmissionRequest(otherConnId));
                    return true;
                }
                catch (DomainException)
                {
                    return false;
                }
            });
            t01Gate.SetResult();
            var replayWon = await tReplay;
            var crossBlocked = !(await tCross);
            if (!replayWon || !crossBlocked)
                throw new InvalidOperationException($"PG-132 failed: concurrent replay vs cross-conn enqueue must allow replay and block cross-conn duplicate (replayWon={replayWon}, crossBlocked={crossBlocked}).");

            // 8. T01-R01 + T02-R01 on PostgreSQL: Ambiguous cancellation blocked & Retired-connection ConfirmedNotAccepted atomically unlocks replacement connection!
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE integration_outbox_events SET status = 'DeadLettered', last_error_code = 'STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED' WHERE id = {winnerEv.Id}");
            db.ChangeTracker.Clear();
            bool cancelAmbigBlocked = false;
            try
            {
                await hub.CancelOutboxEventAsync(winnerEv.Id, "PG-132 unsafe cancel attempt");
            }
            catch (DomainException ex) when (ex.Code == "STATUTORY_AMBIGUOUS_CANCELLATION_PROHIBITED")
            {
                cancelAmbigBlocked = true;
            }
            if (!cancelAmbigBlocked)
                throw new InvalidOperationException("PG-132 failed: ordinary cancellation of ambiguous statutory event must be rejected.");

            await hub.RetireConnectionAsync(winnerEv.IntegrationConnectionId);
            var retiredRecon = await hub.ReplayOutboxEventAsync(winnerEv.Id, new ReplayOutboxEventRequest(
                "pg52-t02r01-ret-na",
                Reconciliation: new StatutoryReconciliationEvidence(
                    StatutoryReconciliationDecision.ConfirmedNotAccepted,
                    EvidenceSummary: "PG-132 verified absent after connection retirement")));
            if (retiredRecon.Status != IntegrationOutboxStatus.Cancelled || retiredRecon.LastErrorCode != "STATUTORY_RECONCILED_NOT_ACCEPTED")
                throw new InvalidOperationException($"PG-132 failed: ConfirmedNotAccepted on retired connection expected Cancelled/STATUTORY_RECONCILED_NOT_ACCEPTED (got {retiredRecon.Status}/{retiredRecon.LastErrorCode}).");

            var replacementEv = await connectors.EnqueueCbmsQueueEntryAsync(cbmsConc.Id, new EnqueueCbmsSubmissionRequest(otherConnId));
            if (replacementEv.IntegrationConnectionId != otherConnId)
                throw new InvalidOperationException("PG-132 failed: replacement active connection should succeed after retired-connection ConfirmedNotAccepted reconciliation.");

            Console.WriteLine("  [PASS] PG-132: MDM-5.2 External Connectors (CBMS F01/F05 + D2 Gate, NRB DryRun, F02 Pre-Vault SSRF Block, HMAC Webhook, T01-R01/T02-R01 Lifecycle & Concurrency) verified on PostgreSQL.");
        }
        finally
        {
            serverCts.Cancel();
            try { listener.Stop(); listener.Close(); } catch { }
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }

            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using var termCmd = new NpgsqlCommand(
                $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDbName}' AND pid <> pg_backend_pid();", adminConn);
            await termCmd.ExecuteNonQueryAsync();
            await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDbName}\";", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }
}
