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
            var wBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var w1 = Task.Run(async () =>
            {
                await wBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-worker-1", batchSize: 1);
            });
            var w2 = Task.Run(async () =>
            {
                await wBarrier.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IIntegrationHubService>().ProcessPendingBatchAsync("pg51-worker-2", batchSize: 1);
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
                    .ProcessPendingBatchAsync("pg51-recovery-worker", batchSize: 10);
                if (leaseSweep.LeasesRecoveredCount != 1 || leaseSweep.SucceededCount != 1)
                    throw new InvalidOperationException($"PG-131 failed: expected 1 recovered lease and 1 success, got recovered={leaseSweep.LeasesRecoveredCount}, succeeded={leaseSweep.SucceededCount}.");
            }

            // 6. Retry exhaustion -> DLQ -> Concurrent idempotent manual replay
            var evDlq = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                conn.Id, "DlqReplayTest", "idemp-dlq-1", "{\"simulateOutcome\":\"fail_until_replay\"}", MaxAttempts: 1));
            var dlqSweep = await hub.ProcessPendingBatchAsync("pg51-dlq-worker", batchSize: 10);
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

                var afterReplaySweep = await replayHub.ProcessPendingBatchAsync("pg51-replay-worker", batchSize: 10);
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
                var tamperSweep = await tamperHub.ProcessPendingBatchAsync("pg51-integrity-worker", batchSize: 10);
                var tamperAfter = await tamperHub.GetOutboxEventByIdAsync(evTamper.Id);
                if (tamperSweep.DeadLetteredCount != 1 || tamperAfter?.LastErrorCode != "PAYLOAD_INTEGRITY_MISMATCH")
                    throw new InvalidOperationException($"PG-131 failed: tampered payload must dead-letter with PAYLOAD_INTEGRITY_MISMATCH (got {tamperAfter?.LastErrorCode}).");
            }

            Console.WriteLine("  [PASS] PG-131: Integration Hub, D4 KMS Vault Concurrency, Rollback Atomicity, FOR UPDATE SKIP LOCKED Workers, Lease Recovery, Idempotent DLQ Replay & Payload Integrity verified on PostgreSQL.");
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
}
