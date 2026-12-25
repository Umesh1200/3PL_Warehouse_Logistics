using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;

public static class Mdm51PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-5.1] Running Integration Hub, D4 Credential Vault & Outbox/DLQ Concurrency Verification (PG-131)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm51_pg_{Guid.NewGuid():N}"[..24];
        adminBuilder.Database = "postgres";

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDbName}\";", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            // 1. Verify fail-closed Production vault validation
            var prodCheck = new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev }
                .ValidateForEnvironment(isDevelopment: false);
            if (prodCheck.IsValid)
                throw new InvalidOperationException("PG-131 failed: LocalEncryptedDev must be rejected in Production.");

            var dbBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = dbBuilder.ConnectionString,
                ["Cache:EnableDistributedCache"] = "false",
                ["Redis:EnableRedis"] = "false",
                ["Jwt:SecretKey"] = "PgCheckSecretKeyForMdm51IntegrationHubVaultOutbox_1234567890!",
                ["Jwt:Issuer"] = "Warehouse3PL.PgCheck51",
                ["Jwt:Audience"] = "Warehouse3PL.PgCheck51",
                ["Jwt:UseKeycloak"] = "false",
                ["ObjectStorage:SigningSecretKey"] = "PgCheckObjectStorageSigningSecretKey_12345678901234567890!",
                ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm51-obj-storage"),
                ["CredentialVault:Provider"] = "LocalEncryptedDev"
            });

            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            await using var app = builder.Build();
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            await ReferenceCatalogSeeder.SeedAsync(db);

            var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-PG51", Name = "PG51 Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
            var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-PG51", CompanyName = "PG51 Client", Currency = "USD", Status = ClientStatus.Active };
            db.Facilities.Add(fac);
            db.Clients.Add(cli);
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });
            await db.SaveChangesAsync();

            var hub = scope.ServiceProvider.GetRequiredService<IIntegrationHubService>();
            var vault = scope.ServiceProvider.GetRequiredService<ICredentialVaultService>();

            var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "ERP-PG51", "PG51 ERP Sandbox", IntegrationCategory.Erp, "SAP",
                IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "US", fac.Id, cli.Id));
            await hub.ActivateConnectionAsync(conn.Id);

            // 2. Concurrent Credential Rotation across independent DbContexts
            await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "pg51-initial-secret-0001"));
            var rotBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var r1 = Task.Run(async () =>
            {
                await rotBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<ICredentialVaultService>()
                    .RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "pg51-rotated-secret-0002", 24, Reason: "Concurrent R1"));
            });
            var r2 = Task.Run(async () =>
            {
                await rotBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<ICredentialVaultService>()
                    .RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "pg51-rotated-secret-0003", 24, Reason: "Concurrent R2"));
            });
            rotBarrier.SetResult();
            var rotResults = await Task.WhenAll(r1, r2);
            var versions = rotResults.Select(x => x.SecretVersion).OrderBy(x => x).ToArray();
            if (versions[0] != 2 || versions[1] != 3)
                throw new InvalidOperationException($"PG-131 failed: expected serialized credential versions [2,3], got [{string.Join(",", versions)}].");

            // 3. Transaction rollback leaves zero orphaned outbox events
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "RollbackEvent", "idemp-rollback-1", "{\"ok\":true}"));
                await db.RollbackTransactionAsync();
            });
            if (await db.IntegrationOutboxEvents.AsNoTracking().AnyAsync(e => e.IdempotencyKey == "idemp-rollback-1"))
                throw new InvalidOperationException("PG-131 failed: rolled-back transaction left an orphaned outbox event.");

            // 4. Concurrent worker event claiming (FOR UPDATE SKIP LOCKED) across 2 independent scopes
            var evA = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "OrderSync", "idemp-conc-a", "{\"order\":1}"));
            var evB = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "OrderSync", "idemp-conc-b", "{\"order\":2}"));
            var trustedWorker = IntegrationExecutionScope.TrustedSystemWorker();
            var wBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var w1 = Task.Run(async () =>
            {
                await wBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-worker-1", batchSize: 1, executionScope: trustedWorker);
            });
            var w2 = Task.Run(async () =>
            {
                await wBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-worker-2", batchSize: 1, executionScope: trustedWorker);
            });
            wBarrier.SetResult();
            var wRes = await Task.WhenAll(w1, w2);
            if (wRes.Sum(x => x.ClaimedCount) != 2 || wRes.Sum(x => x.SucceededCount) != 2)
                throw new InvalidOperationException($"PG-131 failed: expected 2 distinct claims/successes across workers, got claimed={wRes.Sum(x => x.ClaimedCount)}, succeeded={wRes.Sum(x => x.SucceededCount)}.");

            // 5. Abandoned lease recovery
            var evLease = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "LeaseTest", "idemp-lease-1", "{\"ok\":true}"));
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE integration_outbox_events SET status = 'Processing', lease_owner = 'crashed-worker', lease_expires_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE id = {evLease.Id}");
            db.ChangeTracker.Clear();
            using (var sLease = app.Services.CreateScope())
            {
                var leaseSweep = await sLease.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .ProcessPendingBatchAsync("pg51-recovery-worker", batchSize: 10, executionScope: trustedWorker);
                if (leaseSweep.LeasesRecoveredCount != 1 || leaseSweep.SucceededCount != 1)
                    throw new InvalidOperationException($"PG-131 failed: expected 1 recovered lease and 1 success, got recovered={leaseSweep.LeasesRecoveredCount}, succeeded={leaseSweep.SucceededCount}.");
            }

            // 6. Retry exhaustion -> DLQ -> Concurrent idempotent manual replay
            var evDlq = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                conn.Id, "DlqReplayTest", "idemp-dlq-1", "{\"simulateOutcome\":\"fail_until_replay\"}", MaxAttempts: 1));
            var dlqSweep = await hub.ProcessPendingBatchAsync("pg51-dlq-worker", batchSize: 10, executionScope: trustedWorker);
            if (dlqSweep.DeadLetteredCount != 1)
                throw new InvalidOperationException("PG-131 failed: expected event to transition to DeadLettered.");

            var repBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rep1 = Task.Run(async () =>
            {
                await repBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .ReplayOutboxEventAsync(evDlq.Id, new ReplayOutboxEventRequest("same-replay-key-1", 2, "Operator replay"));
            });
            var rep2 = Task.Run(async () =>
            {
                await repBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .ReplayOutboxEventAsync(evDlq.Id, new ReplayOutboxEventRequest("same-replay-key-1", 2, "Operator replay"));
            });
            repBarrier.SetResult();
            await Task.WhenAll(rep1, rep2);
            db.ChangeTracker.Clear();
            using (var sReplay = app.Services.CreateScope())
            {
                var replayHub = sReplay.ServiceProvider.GetRequiredService<IIntegrationHubService>();
                var replayedEv = await replayHub.GetOutboxEventByIdAsync(evDlq.Id);
                if (replayedEv == null || replayedEv.ReplayCount != 1 || replayedEv.Status != IntegrationOutboxStatus.Pending)
                    throw new InvalidOperationException($"PG-131 failed: concurrent idempotent replay expected ReplayCount=1 & Pending, got ReplayCount={replayedEv?.ReplayCount}, Status={replayedEv?.Status}.");

                var afterReplaySweep = await replayHub.ProcessPendingBatchAsync("pg51-replay-worker", batchSize: 10, executionScope: trustedWorker);
                if (afterReplaySweep.SucceededCount != 1)
                    throw new InvalidOperationException("PG-131 failed: replayed event did not succeed.");
            }

            // 7. Payload integrity verification (tampered payload -> immediate DeadLettered)
            var evTamper = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "IntegrityTest", "idemp-tamper-1", "{\"amount\":100}"));
            var tamperedPayload = "{\"amount\":999999}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE integration_outbox_events SET payload_json = {tamperedPayload} WHERE id = {evTamper.Id}");
            db.ChangeTracker.Clear();
            using (var sTamper = app.Services.CreateScope())
            {
                var tamperHub = sTamper.ServiceProvider.GetRequiredService<IIntegrationHubService>();
                var tamperSweep = await tamperHub.ProcessPendingBatchAsync("pg51-integrity-worker", batchSize: 10, executionScope: trustedWorker);
                var tamperAfter = await tamperHub.GetOutboxEventByIdAsync(evTamper.Id);
                if (tamperSweep.DeadLetteredCount != 1 || tamperAfter?.LastErrorCode != "PAYLOAD_INTEGRITY_MISMATCH")
                    throw new InvalidOperationException($"PG-131 failed: tampered payload must dead-letter with PAYLOAD_INTEGRITY_MISMATCH (got {tamperAfter?.LastErrorCode}).");
            }

            // 8. R05: Concurrent identical enqueue requests return the exact same event ID; conflicting payload throws IDEMPOTENCY_KEY_CONFLICT
            var enqBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var e1 = Task.Run(async () =>
            {
                await enqBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "ConcIdemp", "idemp-r05-conc-1", "{\"v\":42}"));
            });
            var e2 = Task.Run(async () =>
            {
                await enqBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "ConcIdemp", "idemp-r05-conc-1", "{\"v\":42}"));
            });
            enqBarrier.SetResult();
            var enqRes = await Task.WhenAll(e1, e2);
            if (enqRes[0].Id != enqRes[1].Id)
                throw new InvalidOperationException("PG-131 failed: concurrent identical enqueues must return the exact same outbox event ID.");

            var conflictThrown = false;
            try
            {
                await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "ConcIdemp", "idemp-r05-conc-1", "{\"v\":999}"));
            }
            catch (DomainException dex) when (dex.Code == "IDEMPOTENCY_KEY_CONFLICT")
            {
                conflictThrown = true;
            }
            if (!conflictThrown)
                throw new InvalidOperationException("PG-131 failed: conflicting payload with same idempotency key must throw IDEMPOTENCY_KEY_CONFLICT.");

            // Drain idemp-r05-conc-1 so queue is clean
            using (var sDrain = app.Services.CreateScope())
                await sDrain.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-drain-worker", batchSize: 10, executionScope: trustedWorker);

            // 9. R05: Durable historical replay key reuse rejection across DLQ cycles
            var evHist = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                conn.Id, "HistReplayTest", "idemp-r05-hist-1", "{\"simulateOutcome\":\"permanent_failure\"}", MaxAttempts: 1));
            using (var sH1 = app.Services.CreateScope())
                await sH1.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-hist-1", batchSize: 10, executionScope: trustedWorker);
            db.ChangeTracker.Clear();
            using (var sHR1 = app.Services.CreateScope())
                await sHR1.ServiceProvider.GetRequiredService<IIntegrationHubService>().ReplayOutboxEventAsync(evHist.Id, new ReplayOutboxEventRequest("pg-hist-replay-key-1", 1, "Cycle 1 replay"));
            using (var sH2 = app.Services.CreateScope())
                await sH2.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-hist-2", batchSize: 10, executionScope: trustedWorker);

            var histReusedRejected = false;
            try
            {
                using var sHR2 = app.Services.CreateScope();
                await sHR2.ServiceProvider.GetRequiredService<IIntegrationHubService>().ReplayOutboxEventAsync(evHist.Id, new ReplayOutboxEventRequest("pg-hist-replay-key-1", 1, "Reusing old key"));
            }
            catch (DomainException dex) when (dex.Code == "HISTORICAL_REPLAY_KEY_REUSED")
            {
                histReusedRejected = true;
            }
            if (!histReusedRejected)
                throw new InvalidOperationException("PG-131 failed: historical replay key reuse must throw HISTORICAL_REPLAY_KEY_REUSED.");

            // 10. R04: Abandoned lease at MaxAttempts dead-letters cleanly without exceeding retry budget
            var evBudget = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                conn.Id, "BudgetTest", "idemp-r04-budget-1", "{\"ok\":true}", MaxAttempts: 1));
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE integration_outbox_events SET status = 'Processing', attempt_count = 1, lease_owner = 'crashed-budget', lease_expires_at_utc = {DateTime.UtcNow.AddMinutes(-5)}, lease_fencing_token = {Guid.NewGuid()} WHERE id = {evBudget.Id}");
            db.ChangeTracker.Clear();
            using (var sBudget = app.Services.CreateScope())
            {
                var bHub = sBudget.ServiceProvider.GetRequiredService<IIntegrationHubService>();
                var bSweep = await bHub.ProcessPendingBatchAsync("pg51-budget-worker", batchSize: 10, executionScope: trustedWorker);
                var bAfter = await bHub.GetOutboxEventByIdAsync(evBudget.Id);
                if (bSweep.DeadLetteredCount != 1 || bAfter?.LastErrorCode != "LEASE_ABANDONED_MAX_ATTEMPTS_EXCEEDED" || bAfter.AttemptCount != 1)
                    throw new InvalidOperationException($"PG-131 failed: abandoned lease at MaxAttempts must dead-letter without exceeding budget (got status={bAfter?.Status}, code={bAfter?.LastErrorCode}, attempts={bAfter?.AttemptCount}).");
            }

            // 11. R02/R05: Connection scope reassignment blocked when dependent records exist
            var scopeLocked = false;
            try
            {
                await hub.UpdateConnectionAsync(conn.Id, new UpdateIntegrationConnectionRequest(
                    "PG51 ERP Sandbox", "SAP", IntegrationAuthType.ApiKey, "US", null, null));
            }
            catch (DomainException dex) when (dex.Code == "CONNECTION_SCOPE_LOCKED_BY_HISTORY")
            {
                scopeLocked = true;
            }
            if (!scopeLocked)
                throw new InvalidOperationException("PG-131 failed: reassigning scope on connection with history must throw CONNECTION_SCOPE_LOCKED_BY_HISTORY.");

            // 12. R03: Append-only SecretAccessAuditLog immutability enforced on PostgreSQL
            var immutBlocked = false;
            using (var sImmut = app.Services.CreateScope())
            {
                var immutDb = sImmut.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var anyAudit = await immutDb.SecretAccessAuditLogs.FirstAsync();
                immutDb.SecretAccessAuditLogs.Remove(anyAudit);
                try
                {
                    await immutDb.SaveChangesAsync();
                }
                catch (InvalidOperationException)
                {
                    immutBlocked = true;
                }
            }
            if (!immutBlocked)
                throw new InvalidOperationException("PG-131 failed: SecretAccessAuditLog deletion must be blocked by append-only immutability guard.");

            // 13. C01: Caller-owned outer transaction rollback MUST NOT destroy live secret; commit + durable cleanup recovery
            var outerSecret = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("OUTER_TX_KEY", "pg-outer-tx-secret-7777"));
            var vaultBackend = scope.ServiceProvider.GetRequiredService<ISecretVaultBackend>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                await vault.RevokeCredentialAsync(conn.Id, outerSecret.Id, "Rolled-back outer tx revoke");
                await db.RollbackTransactionAsync();
            });
            db.ChangeTracker.Clear();
            var liveAfterOuterRollback = await vaultBackend.RetrieveSecretAsync(outerSecret.OpaqueSecretReference);
            if (liveAfterOuterRollback != "pg-outer-tx-secret-7777")
                throw new InvalidOperationException("PG-131 C01 failed: caller-owned outer transaction rollback destroyed the live vault secret!");

            // Commit outer transaction -> durable VaultSecretCleanupObligation commits & drains cleanly
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                await vault.RevokeCredentialAsync(conn.Id, outerSecret.Id, "Committed outer tx revoke");
                await db.CommitTransactionAsync();
            });
            using (var sDrainCleanup = app.Services.CreateScope())
            {
                var cleanVault = sDrainCleanup.ServiceProvider.GetRequiredService<ICredentialVaultService>();
                var cleanRes = await cleanVault.ProcessPendingCleanupObligationsAsync();
                if (cleanRes.CompletedCount < 1)
                    throw new InvalidOperationException($"PG-131 C01 failed: expected >= 1 completed cleanup obligation after outer tx commit, got {cleanRes.CompletedCount}.");
            }
            if (await vaultBackend.RetrieveSecretAsync(outerSecret.OpaqueSecretReference) != null)
                throw new InvalidOperationException("PG-131 C01 failed: revoked secret still retrievable after durable cleanup completed.");

            // 14. C02: Missing execution scope rejected & denied secret resolution audit persists across rolled-back PostgreSQL transaction!
            var missingScopeRejected = false;
            try { await hub.ProcessPendingBatchAsync("no-scope-pg", executionScope: null); }
            catch (ForbiddenException) { missingScopeRejected = true; }
            if (!missingScopeRejected)
                throw new InvalidOperationException("PG-131 C02 failed: missing executionScope must be rejected on ProcessPendingBatchAsync.");

            var missingVaultScopeRejected = false;
            try { await vault.ResolveActiveSecretsForExecutionAsync(conn.Id, "API_KEY", executionScope: null); }
            catch (ForbiddenException) { missingVaultScopeRejected = true; }
            if (!missingVaultScopeRejected)
                throw new InvalidOperationException("PG-131 C02 failed: missing executionScope must be rejected on ResolveActiveSecretsForExecutionAsync.");

            var foreignClientId = Guid.NewGuid();
            var beforeDeniedCount = await db.SecretAccessAuditLogs.AsNoTracking()
                .CountAsync(a => a.IntegrationConnectionId == conn.Id && a.Action == SecretAccessAction.AccessDenied);
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                try
                {
                    await vault.ResolveActiveSecretsForExecutionAsync(conn.Id, "API_KEY", expectedClientId: foreignClientId, executionScope: trustedWorker);
                    throw new InvalidOperationException("PG-131 C02 failed: foreign client secret resolution should have thrown ForbiddenException.");
                }
                catch (ForbiddenException)
                {
                    await db.RollbackTransactionAsync();
                }
            });
            using (var sAuditCheck = app.Services.CreateScope())
            {
                var afterDeniedCount = await sAuditCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>()
                    .SecretAccessAuditLogs.AsNoTracking()
                    .CountAsync(a => a.IntegrationConnectionId == conn.Id && a.Action == SecretAccessAction.AccessDenied);
                if (afterDeniedCount <= beforeDeniedCount)
                    throw new InvalidOperationException("PG-131 C02 failed: denied secret access audit record was lost when outer PostgreSQL transaction rolled back!");
            }

            // 15. C03: Deterministic PostgreSQL stale-worker lease fencing across independent DbContexts
            var evFence1 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "FenceTest", "pg-c03-fence-1", "{\"item\":1}"));
            var evFence2 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "FenceTest", "pg-c03-fence-2", "{\"item\":2}"));
            var fenceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fenceRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var workerATask = Task.Run(async () =>
            {
                using var sA = app.Services.CreateScope();
                var dbA = sA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var userA = sA.ServiceProvider.GetRequiredService<ICurrentUserContext>();
                var hubA = new Warehouse3PL.Infrastructure.Services.Integrations.IntegrationHubService(
                    dbA, userA, new PgC03PausingDispatcher(evFence1.Id, fenceEntered, fenceRelease));
                return await hubA.ProcessPendingBatchAsync("pg-c03-worker-A", batchSize: 2, leaseDuration: TimeSpan.FromMinutes(2), executionScope: trustedWorker);
            });

            await fenceEntered.Task;

            // Deterministically expire evFence1's lease in PostgreSQL and let Worker B recover on an independent DbContext
            using (var sExpire = app.Services.CreateScope())
            {
                var expDb = sExpire.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await expDb.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE integration_outbox_events SET lease_expires_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE id = {evFence1.Id}");
            }

            using (var sB = app.Services.CreateScope())
            {
                var bRes = await sB.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .ProcessPendingBatchAsync("pg-c03-worker-B", batchSize: 10, executionScope: trustedWorker);
                if (bRes.LeasesRecoveredCount != 1 || bRes.SucceededCount != 1)
                    throw new InvalidOperationException($"PG-131 C03 failed: Worker B expected 1 recovered & 1 succeeded, got recovered={bRes.LeasesRecoveredCount}, succeeded={bRes.SucceededCount}.");
            }

            // Release Worker A -> must reject evFence1 as stale on its original DbContext AND still complete evFence2!
            fenceRelease.SetResult();
            var aRes = await workerATask;
            if (aRes.StaleLeaseRejectedCount != 1 || aRes.SucceededCount != 1)
                throw new InvalidOperationException($"PG-131 C03 failed: Worker A expected StaleLeaseRejected=1 & Succeeded=1 (for evFence2), got stale={aRes.StaleLeaseRejectedCount}, succeeded={aRes.SucceededCount}.");

            using (var sFenceVerify = app.Services.CreateScope())
            {
                var vHub = sFenceVerify.ServiceProvider.GetRequiredService<IIntegrationHubService>();
                var f1 = await vHub.GetOutboxEventByIdAsync(evFence1.Id);
                var f2 = await vHub.GetOutboxEventByIdAsync(evFence2.Id);
                var f1Audits = await vHub.GetOutboxAuditLogsAsync(evFence1.Id);
                if (f1?.Status != IntegrationOutboxStatus.Succeeded || f2?.Status != IntegrationOutboxStatus.Succeeded)
                    throw new InvalidOperationException("PG-131 C03 failed: final statuses for evFence1/evFence2 must both be Succeeded.");
                if (!f1Audits.Any(a => a.Action == IntegrationOutboxAuditAction.StaleLeaseRejected && a.WorkerId == "pg-c03-worker-A"))
                    throw new InvalidOperationException("PG-131 C03 failed: StaleLeaseRejected audit for pg-c03-worker-A was not persisted.");
                if (!f1Audits.Any(a => a.Action == IntegrationOutboxAuditAction.Succeeded && a.WorkerId == "pg-c03-worker-B"))
                    throw new InvalidOperationException("PG-131 C03 failed: Worker B Succeeded audit was not preserved.");
            }

            // 16. C01-R01: Outer transaction rollback AFTER successful StoreCredentialAsync & RotateCredentialAsync
            string rolledBackStoreRef = string.Empty;
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                var staged = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("OUTER_STORE_RB", "pg-outer-store-rb-1111"));
                rolledBackStoreRef = staged.OpaqueSecretReference;
                await db.RollbackTransactionAsync();
            });
            db.ChangeTracker.Clear();
            // Advance grace window on the pre-write staging obligation that survived outer rollback, then drain
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE vault_secret_cleanup_obligations SET next_attempt_at_utc = {DateTime.UtcNow.AddMinutes(-1)} WHERE opaque_secret_reference = {rolledBackStoreRef}");
            using (var sRbStore = app.Services.CreateScope())
            {
                var res = await sRbStore.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync();
                if (res.CompletedCount < 1)
                    throw new InvalidOperationException("PG-131 C01-R01 failed: rolled-back StoreCredentialAsync staged secret was not cleaned up.");
            }
            if (await vaultBackend.RetrieveSecretAsync(rolledBackStoreRef) != null)
                throw new InvalidOperationException("PG-131 C01-R01 failed: rolled-back StoreCredentialAsync secret still exists in vault backend.");

            // RotateCredentialAsync followed by outer transaction rollback: preserves v1 AND cleans up orphaned v2!
            var rotV1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("OUTER_ROT_RB", "pg-outer-rot-v1-1111"));
            string rolledBackRotV2Ref = string.Empty;
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                var stagedV2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("OUTER_ROT_RB", "pg-outer-rot-v2-2222", OverlapWindowHours: 24));
                rolledBackRotV2Ref = stagedV2.OpaqueSecretReference;
                await db.RollbackTransactionAsync();
            });
            db.ChangeTracker.Clear();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE vault_secret_cleanup_obligations SET next_attempt_at_utc = {DateTime.UtcNow.AddMinutes(-1)} WHERE opaque_secret_reference = {rolledBackRotV2Ref}");
            using (var sRbRot = app.Services.CreateScope())
            {
                await sRbRot.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync();
            }
            if (await vaultBackend.RetrieveSecretAsync(rolledBackRotV2Ref) != null)
                throw new InvalidOperationException("PG-131 C01-R01 failed: rolled-back RotateCredentialAsync v2 secret was not cleaned up.");
            if (await vaultBackend.RetrieveSecretAsync(rotV1.OpaqueSecretReference) != "pg-outer-rot-v1-1111")
                throw new InvalidOperationException("PG-131 C01-R01 failed: previous primary v1 was damaged during rolled-back rotation cleanup!");

            // 17. C02-R01: Mid-batch Staff authorization revocation blocks dispatch of 2nd event & releases lease safely
            var staffRole = new Role { RoleName = "PgC02R01StaffRole", Description = "C02-R01 Scoped Staff" };
            staffRole.RolePermissions.Add(new RolePermission { Role = staffRole, PermissionKey = Warehouse3PL.Domain.Constants.Permissions.Integrations.OutboxReplay });
            var staffUser = new User
            {
                Email = "pg-c02r01-staff@test.local", PasswordHash = "x", FirstName = "C02", LastName = "Staff",
                UserType = UserType.Staff, AssignedFacilityId = fac.Id, Status = UserStatus.Active
            };
            db.Roles.Add(staffRole);
            db.Users.Add(staffUser);
            db.UserRoles.Add(new UserRole { User = staffUser, Role = staffRole });
            await db.SaveChangesAsync();

            var evAuth1 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "C02R01Test", "pg-c02r01-ev-1", "{\"seq\":1}"));
            var evAuth2 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "C02R01Test", "pg-c02r01-ev-2", "{\"seq\":2}"));
            var authPauseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var authPauseRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var dispatchedByStaff = new System.Collections.Concurrent.ConcurrentBag<Guid>();

            var staffScope = IntegrationExecutionScope.ForAuthorizedConnections([conn.Id], cli.Id, fac.Id, validateClientScope: true, validateFacilityScope: true);
            var staffBatchTask = Task.Run(async () =>
            {
                using var sStaff = app.Services.CreateScope();
                var dbStaff = sStaff.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var staffCtx = new PgC02R01StaffContext(staffUser.Id, fac.Id);
                var staffAuth = new Warehouse3PL.Application.Common.Security.IntegrationHubAuthorization(dbStaff, staffCtx);
                var staffHub = new Warehouse3PL.Infrastructure.Services.Integrations.IntegrationHubService(
                    dbStaff, staffCtx, new PgC03PausingDispatcher(evAuth1.Id, authPauseEntered, authPauseRelease, dispatchedByStaff), staffAuth);
                return await staffHub.ProcessPendingBatchAsync("pg-c02r01-staff-worker", batchSize: 2, executionScope: staffScope);
            });

            await authPauseEntered.Task;

            // Revoke Staff's ClientFacilityAccess on an independent DbContext while evAuth1 is paused!
            using (var sRevoke = app.Services.CreateScope())
            {
                var revDb = sRevoke.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var cfa = await revDb.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(a => a.ClientId == cli.Id && a.FacilityId == fac.Id);
                cfa.Status = FacilityAccessStatus.Revoked;
                cfa.RevokedAtUtc = DateTime.UtcNow;
                await revDb.SaveChangesAsync();
            }

            // Resume evAuth1 -> evAuth1 finishes, evAuth2 MUST NOT be dispatched by revoked Staff!
            authPauseRelease.SetResult();
            var staffSweepRes = await staffBatchTask;
            if (dispatchedByStaff.Contains(evAuth2.Id))
                throw new InvalidOperationException("PG-131 C02-R01 failed: evAuth2 was dispatched under a revoked Staff context!");
            if (staffSweepRes.SucceededCount != 1 || staffSweepRes.RetryScheduledCount != 1)
                throw new InvalidOperationException($"PG-131 C02-R01 failed: expected Succeeded=1 (evAuth1) & RetryScheduled=1 (evAuth2 released), got succeeded={staffSweepRes.SucceededCount}, retry={staffSweepRes.RetryScheduledCount}.");

            using (var sCheckEv2 = app.Services.CreateScope())
            {
                var ev2State = await sCheckEv2.ServiceProvider.GetRequiredService<IIntegrationHubService>().GetOutboxEventByIdAsync(evAuth2.Id);
                if (ev2State?.Status != IntegrationOutboxStatus.FailedRetryable || ev2State.LastErrorCode != "CALLER_AUTHORIZATION_REVOKED")
                    throw new InvalidOperationException($"PG-131 C02-R01 failed: evAuth2 should be FailedRetryable with CALLER_AUTHORIZATION_REVOKED (got status={ev2State?.Status}, code={ev2State?.LastErrorCode}).");

                // Independent TrustedSystemWorker still processes evAuth2 cleanly!
                var bgSweep = await sCheckEv2.ServiceProvider.GetRequiredService<IIntegrationHubService>()
                    .ProcessPendingBatchAsync("pg-c02r01-bg-worker", batchSize: 10, executionScope: trustedWorker);
                if (bgSweep.SucceededCount != 1)
                    throw new InvalidOperationException("PG-131 C02-R01 failed: independent TrustedSystemWorker could not complete released evAuth2.");
            }

            // Restore ClientFacilityAccess for subsequent T01-T03 steps
            using (var sRestoreCfa = app.Services.CreateScope())
            {
                var rDb = sRestoreCfa.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var cfa = await rDb.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(a => a.ClientId == cli.Id && a.FacilityId == fac.Id);
                cfa.Status = FacilityAccessStatus.Active;
                cfa.RevokedAtUtc = null;
                await rDb.SaveChangesAsync();
            }

            // 18. T01: Exact-reference cleanup protection on PostgreSQL (zero-overlap & successive overlap rotations)
            var t01ZeroV1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("PG_T01_ZERO", "pg-t01-zero-v1-1111"));
            var t01ZeroV2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("PG_T01_ZERO", "pg-t01-zero-v2-2222", OverlapWindowHours: 0));
            if (await vaultBackend.RetrieveSecretAsync(t01ZeroV1.OpaqueSecretReference) != null)
                throw new InvalidOperationException("PG-131 T01 failed: zero-overlap rotation did not destroy old v1 external secret!");
            if (await vaultBackend.RetrieveSecretAsync(t01ZeroV2.OpaqueSecretReference) != "pg-t01-zero-v2-2222")
                throw new InvalidOperationException("PG-131 T01 failed: zero-overlap rotation damaged replacement v2!");

            var t01OvlpV1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("PG_T01_OVLP", "pg-t01-ovlp-v1-1111"));
            var t01OvlpV2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("PG_T01_OVLP", "pg-t01-ovlp-v2-2222", OverlapWindowHours: 24));
            var t01OvlpV3 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("PG_T01_OVLP", "pg-t01-ovlp-v3-3333", OverlapWindowHours: 24));
            if (await vaultBackend.RetrieveSecretAsync(t01OvlpV1.OpaqueSecretReference) != null)
                throw new InvalidOperationException("PG-131 T01 failed: successive overlap rotation did not destroy superseded v1!");
            if (await vaultBackend.RetrieveSecretAsync(t01OvlpV2.OpaqueSecretReference) != "pg-t01-ovlp-v2-2222" ||
                await vaultBackend.RetrieveSecretAsync(t01OvlpV3.OpaqueSecretReference) != "pg-t01-ovlp-v3-3333")
                throw new InvalidOperationException("PG-131 T01 failed: successive overlap rotation damaged active v3 or valid overlap v2!");

            // 19. T02 & T02-R01: Deterministic PostgreSQL open-transaction staging vs concurrent cleanup lock-contention verification
            // Helper proves via PostgreSQL pg_locks that the independent cleanup session genuinely reached
            // pg_advisory_xact_lock and is BLOCKED by the open caller-owned transaction before release!
            async Task AssertAdvisoryLockContentionAsync(Task cleanupTask, string stagedRef, string scenarioLabel)
            {
                var deadline = DateTime.UtcNow.AddSeconds(10);
                var blockedObserved = false;
                while (DateTime.UtcNow < deadline)
                {
                    if (cleanupTask.IsCompleted)
                        throw new InvalidOperationException($"PG-131 T02-R01 ({scenarioLabel}) failed: cleanup task completed prematurely before originating transaction released its lock!");

                    await using var probeConn = new NpgsqlConnection(dbBuilder.ConnectionString);
                    await probeConn.OpenAsync();
                    await using var probeCmd = new NpgsqlCommand(
                        "SELECT COUNT(*) FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid WHERE a.datname = current_database() AND l.locktype = 'advisory' AND NOT l.granted;",
                        probeConn);
                    var waitingCount = Convert.ToInt64(await probeCmd.ExecuteScalarAsync());
                    if (waitingCount >= 1)
                    {
                        blockedObserved = true;
                        break;
                    }
                    await Task.Delay(25);
                }

                if (!blockedObserved)
                    throw new InvalidOperationException($"PG-131 T02-R01 ({scenarioLabel}) failed: did not observe PostgreSQL advisory lock contention in pg_locks within 10s.");
                if (cleanupTask.IsCompleted)
                    throw new InvalidOperationException($"PG-131 T02-R01 ({scenarioLabel}) failed: cleanup task did not remain blocked while outer transaction was open.");
                if (await vaultBackend.RetrieveSecretAsync(stagedRef) == null)
                    throw new InvalidOperationException($"PG-131 T02-R01 ({scenarioLabel}) failed: external secret was destroyed prematurely while outer transaction was still open!");
            }

            // 19a. Store commit: open tx holds lock beyond cleanup eligibility -> cleanup blocks in pg_locks -> commit -> SkippedCommittedReference & secret retrievable
            var t02CommitStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02CommitRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02StoreCommitTask = Task.Run(async () =>
            {
                using var sOpen = app.Services.CreateScope();
                var openDb = sOpen.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var openVault = sOpen.ServiceProvider.GetRequiredService<ICredentialVaultService>();
                await openDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await openDb.BeginTransactionAsync();
                    var staged = await openVault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("PG_T02_OPEN_COMMIT", "pg-t02-open-commit-1111"));
                    t02CommitStarted.TrySetResult(staged.OpaqueSecretReference);
                    await t02CommitRelease.Task;
                    await openDb.CommitTransactionAsync();
                });
            });
            Task<VaultCleanupSweepResult>? t02CleanupDuringOpenCommit = null;
            string t02CommitRef;
            try
            {
                t02CommitRef = await t02CommitStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using (var sElig = app.Services.CreateScope())
                {
                    await sElig.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE vault_secret_cleanup_obligations SET next_attempt_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE opaque_secret_reference = {t02CommitRef}");
                }
                t02CleanupDuringOpenCommit = Task.Run(async () =>
                {
                    using var sCln = app.Services.CreateScope();
                    return await sCln.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync();
                });
                await AssertAdvisoryLockContentionAsync(t02CleanupDuringOpenCommit, t02CommitRef, "StoreCommit");
            }
            finally
            {
                t02CommitRelease.TrySetResult();
            }
            await t02StoreCommitTask.WaitAsync(TimeSpan.FromSeconds(15));
            await t02CleanupDuringOpenCommit!.WaitAsync(TimeSpan.FromSeconds(15));
            using (var sVerA = app.Services.CreateScope())
            {
                var vDb = sVerA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var obA = await vDb.VaultSecretCleanupObligations.AsNoTracking().FirstAsync(o => o.OpaqueSecretReference == t02CommitRef);
                var credA = await vDb.VaultedCredentials.AsNoTracking().FirstOrDefaultAsync(v => v.OpaqueSecretReference == t02CommitRef && v.Status == VaultedCredentialStatus.Active);
                if (obA.Status != VaultCleanupStatus.SkippedCommittedReference || credA == null || await vaultBackend.RetrieveSecretAsync(t02CommitRef) != "pg-t02-open-commit-1111")
                    throw new InvalidOperationException($"PG-131 T02-R01 (StoreCommit) failed: expected SkippedCommittedReference + Active cred + retrievable secret (got ob={obA.Status}, credNull={credA == null}).");
            }

            // 19b. Store rollback: open tx holds lock beyond eligibility -> cleanup blocks in pg_locks -> rollback -> Completed & orphan destroyed
            var t02RbStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02RbRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02StoreRbTask = Task.Run(async () =>
            {
                using var sOpen = app.Services.CreateScope();
                var openDb = sOpen.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var openVault = sOpen.ServiceProvider.GetRequiredService<ICredentialVaultService>();
                await openDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await openDb.BeginTransactionAsync();
                    var staged = await openVault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("PG_T02_OPEN_RB", "pg-t02-open-rb-2222"));
                    t02RbStarted.TrySetResult(staged.OpaqueSecretReference);
                    await t02RbRelease.Task;
                    await openDb.RollbackTransactionAsync();
                });
            });
            Task<VaultCleanupSweepResult>? t02CleanupDuringOpenRb = null;
            string t02RbRef;
            try
            {
                t02RbRef = await t02RbStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using (var sElig2 = app.Services.CreateScope())
                {
                    await sElig2.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE vault_secret_cleanup_obligations SET next_attempt_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE opaque_secret_reference = {t02RbRef}");
                }
                t02CleanupDuringOpenRb = Task.Run(async () =>
                {
                    using var sCln = app.Services.CreateScope();
                    return await sCln.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync();
                });
                await AssertAdvisoryLockContentionAsync(t02CleanupDuringOpenRb, t02RbRef, "StoreRollback");
            }
            finally
            {
                t02RbRelease.TrySetResult();
            }
            await t02StoreRbTask.WaitAsync(TimeSpan.FromSeconds(15));
            await t02CleanupDuringOpenRb!.WaitAsync(TimeSpan.FromSeconds(15));
            using (var sVerB = app.Services.CreateScope())
            {
                var vDb = sVerB.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var obB = await vDb.VaultSecretCleanupObligations.AsNoTracking().FirstAsync(o => o.OpaqueSecretReference == t02RbRef);
                var credB = await vDb.VaultedCredentials.AsNoTracking().AnyAsync(v => v.OpaqueSecretReference == t02RbRef);
                if (obB.Status != VaultCleanupStatus.Completed || credB || await vaultBackend.RetrieveSecretAsync(t02RbRef) != null)
                    throw new InvalidOperationException($"PG-131 T02-R01 (StoreRollback) failed: expected Completed + no cred + destroyed orphan (got ob={obB.Status}, credExists={credB}).");
            }

            // 19c. Rotate commit: open rotation tx holds lock -> cleanup blocks in pg_locks -> commit -> SkippedCommittedReference & new primary v2 usable
            await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("PG_T02_ROT_COMMIT", "pg-t02-rot-v1-1111"));
            var t02RotStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02RotRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02RotCommitTask = Task.Run(async () =>
            {
                using var sOpen = app.Services.CreateScope();
                var openDb = sOpen.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var openVault = sOpen.ServiceProvider.GetRequiredService<ICredentialVaultService>();
                await openDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await openDb.BeginTransactionAsync();
                    var v2 = await openVault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("PG_T02_ROT_COMMIT", "pg-t02-rot-v2-2222", OverlapWindowHours: 24));
                    t02RotStarted.TrySetResult(v2.OpaqueSecretReference);
                    await t02RotRelease.Task;
                    await openDb.CommitTransactionAsync();
                });
            });
            Task<VaultCleanupSweepResult>? t02CleanupDuringRot = null;
            string t02RotV2Ref;
            try
            {
                t02RotV2Ref = await t02RotStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using (var sElig3 = app.Services.CreateScope())
                {
                    await sElig3.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE vault_secret_cleanup_obligations SET next_attempt_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE opaque_secret_reference = {t02RotV2Ref}");
                }
                t02CleanupDuringRot = Task.Run(async () =>
                {
                    using var sCln = app.Services.CreateScope();
                    return await sCln.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync();
                });
                await AssertAdvisoryLockContentionAsync(t02CleanupDuringRot, t02RotV2Ref, "RotateCommit");
            }
            finally
            {
                t02RotRelease.TrySetResult();
            }
            await t02RotCommitTask.WaitAsync(TimeSpan.FromSeconds(15));
            await t02CleanupDuringRot!.WaitAsync(TimeSpan.FromSeconds(15));
            using (var sVerC = app.Services.CreateScope())
            {
                var vDb = sVerC.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var obC = await vDb.VaultSecretCleanupObligations.AsNoTracking().FirstAsync(o => o.OpaqueSecretReference == t02RotV2Ref);
                var credC = await vDb.VaultedCredentials.AsNoTracking().FirstOrDefaultAsync(v => v.OpaqueSecretReference == t02RotV2Ref && v.Status == VaultedCredentialStatus.Active);
                if (obC.Status != VaultCleanupStatus.SkippedCommittedReference || credC == null || await vaultBackend.RetrieveSecretAsync(t02RotV2Ref) != "pg-t02-rot-v2-2222")
                    throw new InvalidOperationException($"PG-131 T02-R01 (RotateCommit) failed: expected SkippedCommittedReference + Active v2 + retrievable secret (got ob={obC.Status}).");
            }

            // 19d. Rotate rollback: open rotation tx holds lock -> cleanup blocks in pg_locks -> rollback -> original v1 remains Active & retrievable, orphaned v2 destroyed!
            var t02RotRbV1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("PG_T02_ROT_RB", "pg-t02-rotrb-v1-1111"));
            var t02RotRbStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02RotRbRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t02RotRbTask = Task.Run(async () =>
            {
                using var sOpen = app.Services.CreateScope();
                var openDb = sOpen.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var openVault = sOpen.ServiceProvider.GetRequiredService<ICredentialVaultService>();
                await openDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await openDb.BeginTransactionAsync();
                    var v2 = await openVault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("PG_T02_ROT_RB", "pg-t02-rotrb-v2-2222", OverlapWindowHours: 0));
                    t02RotRbStarted.TrySetResult(v2.OpaqueSecretReference);
                    await t02RotRbRelease.Task;
                    await openDb.RollbackTransactionAsync();
                });
            });
            Task<VaultCleanupSweepResult>? t02CleanupDuringRotRb = null;
            string t02RotRbV2Ref;
            try
            {
                t02RotRbV2Ref = await t02RotRbStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using (var sElig4 = app.Services.CreateScope())
                {
                    await sElig4.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE vault_secret_cleanup_obligations SET next_attempt_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE opaque_secret_reference = {t02RotRbV2Ref}");
                }
                t02CleanupDuringRotRb = Task.Run(async () =>
                {
                    using var sCln = app.Services.CreateScope();
                    return await sCln.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync();
                });
                await AssertAdvisoryLockContentionAsync(t02CleanupDuringRotRb, t02RotRbV2Ref, "RotateRollback");
            }
            finally
            {
                t02RotRbRelease.TrySetResult();
            }
            await t02RotRbTask.WaitAsync(TimeSpan.FromSeconds(15));
            await t02CleanupDuringRotRb!.WaitAsync(TimeSpan.FromSeconds(15));
            using (var sVerD = app.Services.CreateScope())
            {
                var vDb = sVerD.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var obD = await vDb.VaultSecretCleanupObligations.AsNoTracking().FirstAsync(o => o.OpaqueSecretReference == t02RotRbV2Ref);
                var v1StillActive = await vDb.VaultedCredentials.AsNoTracking().AnyAsync(v => v.Id == t02RotRbV1.Id && v.Slot == CredentialSecretSlot.Primary && v.Status == VaultedCredentialStatus.Active);
                var v2Committed = await vDb.VaultedCredentials.AsNoTracking().AnyAsync(v => v.OpaqueSecretReference == t02RotRbV2Ref);
                if (obD.Status != VaultCleanupStatus.Completed || !v1StillActive || v2Committed ||
                    await vaultBackend.RetrieveSecretAsync(t02RotRbV1.OpaqueSecretReference) != "pg-t02-rotrb-v1-1111" ||
                    await vaultBackend.RetrieveSecretAsync(t02RotRbV2Ref) != null)
                    throw new InvalidOperationException($"PG-131 T02-R01 (RotateRollback) failed: expected Completed + v1 Active/retrievable + v2 destroyed (got ob={obD.Status}, v1Active={v1StillActive}, v2Exists={v2Committed}).");
            }

            // 19e. Concurrent cleanup workers racing on a single eligible obligation -> exactly 1 completes cleanly!
            var orphanRaceRef = await vaultBackend.StoreSecretAsync($"conn/{conn.Id:N}/RACE_ORPHAN/v1/{Guid.NewGuid():N}", "pg-t02-race-orphan-9999");
            using (var sSeedRace = app.Services.CreateScope())
            {
                var srDb = sSeedRace.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                srDb.VaultSecretCleanupObligations.Add(Warehouse3PL.Domain.Entities.Integrations.VaultSecretCleanupObligation.Create(
                    Guid.NewGuid(), conn.Id, null, orphanRaceRef, "Concurrent cleanup race", DateTime.UtcNow.AddMinutes(-5)));
                await srDb.SaveChangesAsync();
            }
            var clnBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var clnW1 = Task.Run(async () => { await clnBarrier.Task; using var s = app.Services.CreateScope(); return await s.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync(); });
            var clnW2 = Task.Run(async () => { await clnBarrier.Task; using var s = app.Services.CreateScope(); return await s.ServiceProvider.GetRequiredService<ICredentialVaultService>().ProcessPendingCleanupObligationsAsync(); });
            clnBarrier.SetResult();
            var clnRaceRes = await Task.WhenAll(clnW1, clnW2).WaitAsync(TimeSpan.FromSeconds(15));
            if (clnRaceRes.Sum(x => x.CompletedCount) != 1 || await vaultBackend.RetrieveSecretAsync(orphanRaceRef) != null)
                throw new InvalidOperationException($"PG-131 T02-R01 failed: concurrent cleanup workers expected exactly 1 completion, got {clnRaceRes.Sum(x => x.CompletedCount)}.");

            // 20. T03: Fail-closed scoped batch authorization with missing auth dependency on PostgreSQL
            var t03NoAuthBlocked = false;
            try
            {
                using var sNoAuth = app.Services.CreateScope();
                var noAuthHub = new Warehouse3PL.Infrastructure.Services.Integrations.IntegrationHubService(
                    sNoAuth.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
                    sNoAuth.ServiceProvider.GetRequiredService<ICurrentUserContext>(),
                    sNoAuth.ServiceProvider.GetRequiredService<IIntegrationEventDispatcher>(),
                    auth: null);
                await noAuthHub.ProcessPendingBatchAsync("pg-t03-no-auth", executionScope: staffScope);
            }
            catch (ForbiddenException) { t03NoAuthBlocked = true; }
            if (!t03NoAuthBlocked)
                throw new InvalidOperationException("PG-131 T03 failed: non-trusted scoped batch with null auth dependency must fail closed!");

            Console.WriteLine("  [PASS] PG-131: Integration Hub, D4 KMS Vault Concurrency, T01 Exact-Reference Cleanup, T02 Open-Tx Staged Reconciliation Races, T03 Fail-Closed Scoped Batch Auth, C03 Stale-Worker Fencing & Replay Ledger verified on PostgreSQL.");
        }
        finally
        {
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

    private sealed class PgC03PausingDispatcher(
        Guid targetEventId,
        TaskCompletionSource enteredTcs,
        TaskCompletionSource releaseTcs,
        System.Collections.Concurrent.ConcurrentBag<Guid>? dispatchedIds = null) : IIntegrationEventDispatcher
    {
        public async Task<IntegrationDispatchResult> DispatchAsync(
            Warehouse3PL.Domain.Entities.Integrations.IntegrationConnection connection,
            Warehouse3PL.Domain.Entities.Integrations.IntegrationOutboxEvent outboxEvent,
            CancellationToken cancellationToken = default)
        {
            dispatchedIds?.Add(outboxEvent.Id);
            if (outboxEvent.Id == targetEventId)
            {
                enteredTcs.TrySetResult();
                await releaseTcs.Task;
            }
            return new IntegrationDispatchResult(true, false, RedactedMessage: "Simulated PG C03 ok", IsSimulated: true, OutcomeMode: "Simulated");
        }
    }

    private sealed class PgC02R01StaffContext(Guid userId, Guid facilityId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "pg-c02r01-staff@test.local";
        public Guid? TenantId => null;
        public Guid? FacilityId => facilityId;
        public Guid? RequestedFacilityId => facilityId;
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => ["PgC02R01StaffRole"];
        public IReadOnlyList<string> Permissions => [Warehouse3PL.Domain.Constants.Permissions.Integrations.OutboxReplay];
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => false;
        public bool HasPermission(string permission) => Permissions.Contains(permission, StringComparer.OrdinalIgnoreCase);
        public bool IsInRole(string role) => Roles.Contains(role, StringComparer.OrdinalIgnoreCase);
    }
}
