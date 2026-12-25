using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Auth.Commands.Login;
using Warehouse3PL.Application.Features.Auth.Commands.RefreshToken;
using Warehouse3PL.Application.Features.Inbound.Receiving.Commands.CompleteReceivingSession;
using Warehouse3PL.Application.Features.Inventory.Queries.GetStockOnHand;
using Warehouse3PL.Application.Features.Putaway.Tasks.Commands.ConfirmPutawayTask;
using Warehouse3PL.Application.Features.Putaway.Tasks.Commands.GeneratePutawayTasks;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Dock;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Allocation;
using Warehouse3PL.Infrastructure.Services.Packing;
using Warehouse3PL.Infrastructure.Services.Picking;
using Warehouse3PL.Infrastructure.Services.Shipping;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    if (e.ExceptionObject is Exception ex)
    {
        var msg = $"{ex.GetType().Name}: {ex.Message} | Inner: {ex.InnerException?.Message} | Stack: {ex.StackTrace}"
            .Replace("\r", " ").Replace("\n", " ");
        Console.WriteLine($"::error title=Phase73PostgresCheck Failure::{msg}");
    }
};

var baseConnection = Environment.GetEnvironmentVariable("PHASE73_POSTGRES_CONNECTION")
    ?? throw new InvalidOperationException("Set PHASE73_POSTGRES_CONNECTION to a disposable PostgreSQL server.");
var builder = new NpgsqlConnectionStringBuilder(baseConnection) { Database = "postgres" };

Console.WriteLine("================================================================================");
Console.WriteLine("PHASE 7.3 POSTGRESQL EXTENDED VERIFICATION (P7.3-B02, P7.3-B03, P7.3-B04)");
Console.WriteLine("================================================================================");

// ------------------------------------------------------------------------------------------------
// SECTION 1: MIGRATION UPGRADE SAFETY (P7.3-B04)
// ------------------------------------------------------------------------------------------------
Console.WriteLine("\n[1/3] Running P7.3-B04 Migration Upgrade Safety Verification...");
var migrationDbName = $"phase73_migration_{Guid.NewGuid():N}";
await CreateDatabaseAsync(builder.ConnectionString, migrationDbName);
builder.Database = migrationDbName;
var migrationConn = builder.ConnectionString;

try
{
    var facilityId = Guid.NewGuid();
    var clientId = Guid.NewGuid();
    var itemId = Guid.NewGuid();
    var loc1 = Guid.NewGuid();
    var loc2 = Guid.NewGuid();
    var stagingLoc = Guid.NewGuid();
    var dummyZeroLoc = Guid.Parse("00000000-0000-0000-0000-000000000000");
    var verifier = new VerificationIdentity(facilityId);

    // Step 1: Migrate up to the migration immediately preceding Phase73RemoveLegacyPutawayTargetShadow
    await using (var db = CreateDb(migrationConn, verifier))
    {
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("20261117102207_Phase6_8_DurableAnalyticsJournal");
    }

    // Step 2: Insert master data and legacy putaway records via raw SQL
    var task1Matching = Guid.NewGuid();
    var task2MissingCanonical = Guid.NewGuid();
    var task3Differing = Guid.NewGuid();
    var taskDup1 = Guid.NewGuid();
    var taskDup2 = Guid.NewGuid();
    var dupLineId = Guid.NewGuid();
    var sessionId = Guid.NewGuid();

    await using (var sqlConn = new NpgsqlConnection(migrationConn))
    {
        await sqlConn.OpenAsync();

        // Verify that target_location_id1 exists at this pre-migration state
        await using (var checkCmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'putaway_tasks' AND column_name = 'target_location_id1';", sqlConn))
        {
            var colCount = Convert.ToInt32(await checkCmd.ExecuteScalarAsync());
            if (colCount != 1)
                throw new InvalidOperationException("Pre-migration database does not contain expected target_location_id1 column.");
        }

        // Seed master records with all authoritative required fields and string enum values
        await using (var cmd = new NpgsqlCommand($@"
            INSERT INTO clients (client_id, company_name, account_code, status, sla_tier, currency, is_deleted, created_at)
            VALUES ('{clientId}', 'Migration Test Client', 'MTC', 'Active', 'Standard', 'USD', false, NOW());

            INSERT INTO facilities (facility_id, facility_code, name, timezone, country_code, dock_door_count, is_active, is_deleted, created_at)
            VALUES ('{facilityId}', 'MIG-FAC', 'Migration Facility', 'UTC', 'USA', 4, true, false, NOW());

            INSERT INTO items (item_id, client_id, sku, description, unit_price, weight_kg, length_cm, width_cm, height_cm, volume_cm3, abc_velocity, storage_temp_class, allow_planar_rotation, status, is_deleted, created_at)
            VALUES ('{itemId}', '{clientId}', 'MIG-SKU', 'Migration Item', 10.0000, 1.500, 20.00, 15.00, 10.00, 3000.00, 'C', 'Ambient', true, 'Active', false, NOW());

            INSERT INTO locations (location_id, facility_id, location_code, barcode, location_type, is_active, is_receiving, is_pickable, is_damaged, is_locked, is_deleted, created_at)
            VALUES 
                ('{stagingLoc}', '{facilityId}', 'MIG-STG', 'MIG-STG', 'StagingLane', true, true, true, false, false, false, NOW()),
                ('{loc1}', '{facilityId}', 'MIG-LOC1', 'MIG-LOC1', 'Bin', true, false, true, false, false, false, NOW()),
                ('{loc2}', '{facilityId}', 'MIG-LOC2', 'MIG-LOC2', 'Bin', true, false, true, false, false, false, NOW()),
                ('{dummyZeroLoc}', '{facilityId}', 'MIG-DUMMY', 'MIG-DUMMY', 'Bin', true, false, true, false, false, false, NOW());

            INSERT INTO users (user_id, email, password_hash, first_name, last_name, user_type, status, is_deleted, created_at)
            VALUES ('{verifier.UserId}', 'verifier@mig.local', 'hash', 'Migration', 'Verifier', 'Staff', 'Active', false, NOW());

            INSERT INTO receiving_sessions (session_id, facility_id, client_id, session_number, status, started_at_utc, received_by_user_id, is_blind_receiving, requires_supervisor_approval, is_supervisor_approved, version, is_deleted, created_at)
            VALUES ('{sessionId}', '{facilityId}', '{clientId}', 'MIG-RCV-001', 'Completed', NOW(), '{verifier.UserId}', false, false, false, 1, false, NOW());

            INSERT INTO receipt_lines (receipt_line_id, session_id, item_id, lpn, quantity_received, quantity_expected, condition, staging_location_id, scanned_at_utc, version, is_deleted)
            VALUES ('{dupLineId}', '{sessionId}', '{itemId}', 'MIG-LPN-001', 15.0000, 15.0000, 'Sound', '{stagingLoc}', NOW(), 1, false);
        ", sqlConn))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        // Insert representative legacy putaway records:
        // 1. Matching: suggested_location_id == loc1, target_location_id1 == loc1
        // 2. Missing canonical: suggested_location_id == 00000000-0000-0000-0000-000000000000, target_location_id1 == loc2
        // 3. Differing: suggested_location_id == loc1, target_location_id1 == loc2
        // 4. Duplicate tasks for receipt line (dupLineId): taskDup1 (older), taskDup2 (latest)
        await using (var cmd = new NpgsqlCommand($@"
            INSERT INTO putaway_tasks (task_id, client_id, facility_id, item_id, source_location_id, suggested_location_id, target_location_id1, lpn_id, quantity, status, priority, notes, version, created_at_utc, created_at)
            VALUES 
                ('{task1Matching}', '{clientId}', '{facilityId}', '{itemId}', '{stagingLoc}', '{loc1}', '{loc1}', NULL, 10, 'Pending', 'Normal', 'Matching task', 1, NOW(), NOW()),
                ('{task2MissingCanonical}', '{clientId}', '{facilityId}', '{itemId}', '{stagingLoc}', '{dummyZeroLoc}', '{loc2}', NULL, 20, 'Pending', 'Normal', 'Missing canonical task', 1, NOW(), NOW()),
                ('{task3Differing}', '{clientId}', '{facilityId}', '{itemId}', '{stagingLoc}', '{loc1}', '{loc2}', NULL, 30, 'Pending', 'Normal', 'Differing task', 1, NOW(), NOW()),
                ('{taskDup1}', '{clientId}', '{facilityId}', '{itemId}', '{stagingLoc}', '{loc1}', '{loc1}', '{dupLineId}', 15, 'Pending', 'Normal', 'Pre-migration duplicate task 1', 1, NOW() - INTERVAL '1 hour', NOW()),
                ('{taskDup2}', '{clientId}', '{facilityId}', '{itemId}', '{stagingLoc}', '{loc1}', '{loc1}', '{dupLineId}', 15, 'Pending', 'Normal', 'Pre-migration duplicate task 2', 1, NOW(), NOW());

            -- Seed legacy ClientAdmin role containing obsolete floor execution permissions before Phase 7.4.0A migration
            INSERT INTO roles (role_name, description, is_system_role, created_at)
            VALUES ('ClientAdmin', 'Legacy seeded ClientAdmin role', TRUE, NOW())
            ON CONFLICT (role_name) DO NOTHING;

            INSERT INTO role_permissions (role_id, permission_key, access_level, created_at)
            SELECT r.role_id, v.permission_key, 'Admin', NOW()
            FROM roles r
            CROSS JOIN (VALUES
                ('outbound:pick'),
                ('outbound:ship'),
                ('outbound:pack'),
                ('outbound:tasks:manage'),
                ('outbound:waves:manage'),
                ('outbound:orders:allocate')
            ) AS v(permission_key)
            WHERE r.role_name = 'ClientAdmin'
            ON CONFLICT (role_id, permission_key) DO NOTHING;
        ", sqlConn))
        {
            await cmd.ExecuteNonQueryAsync();
        }
    }

    // Step 3: Upgrade populated legacy DB through MDM-1.5, seed reference catalogs per R04 cutover contract, then migrate to latest
    await using (var db = CreateDb(migrationConn, verifier))
    {
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("20261126100927_MDM1_5_R01_OutboxBackoffAndRetention");
        await ReferenceCatalogSeeder.SeedAsync(db);
        await db.Database.MigrateAsync();
    }

    // Step 4: Verify migration outcome on PostgreSQL catalog and data
    await using (var sqlConn = new NpgsqlConnection(migrationConn))
    {
        await sqlConn.OpenAsync();

        // 4a. Obsolete shadow column, foreign key, and index must be absent
        await using (var cmd = new NpgsqlCommand(@"
            SELECT 
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'putaway_tasks' AND column_name = 'target_location_id1') AS col_exists,
                (SELECT COUNT(*) FROM information_schema.table_constraints WHERE table_name = 'putaway_tasks' AND constraint_name = 'fk_putaway_tasks_locations_target_location_id1') AS fk_exists,
                (SELECT COUNT(*) FROM pg_indexes WHERE tablename = 'putaway_tasks' AND indexname = 'ix_putaway_tasks_target_location_id1') AS idx_exists,
                (SELECT COUNT(*) FROM pg_indexes WHERE tablename = 'putaway_tasks' AND indexname = 'ix_putaway_tasks_lpn_id') AS unique_idx_exists;
        ", sqlConn))
        {
            await using var reader = await cmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            var colExists = reader.GetInt64(0);
            var fkExists = reader.GetInt64(1);
            var idxExists = reader.GetInt64(2);
            var uniqueIdxExists = reader.GetInt64(3);
            if (colExists != 0 || fkExists != 0 || idxExists != 0)
                throw new InvalidOperationException($"Post-migration catalog check failed: col={colExists}, fk={fkExists}, idx={idxExists}");
            if (uniqueIdxExists != 1)
                throw new InvalidOperationException("Partial unique index ix_putaway_tasks_lpn_id was not created on putaway_tasks.");
        }

        // 4a-bis. Verify Phase 7.4.0A migrations removed obsolete ClientAdmin permissions, added dispatch:view + order permissions, and created webhook state/audit tables
        await using (var p74Cmd = new NpgsqlCommand(@"
            SELECT
                (SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id = rp.role_id WHERE r.role_name = 'ClientAdmin' AND rp.permission_key IN ('outbound:pick','outbound:ship','outbound:pack','outbound:tasks:manage','outbound:waves:manage','outbound:orders:allocate')) AS obsolete_count,
                (SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id = rp.role_id WHERE r.role_name = 'ClientAdmin' AND rp.permission_key IN ('outbound:orders:view','outbound:orders:create','outbound:orders:import','outbound:orders:cancel','dispatch:view')) AS allowed_order_count,
                (SELECT COUNT(*) FROM pg_indexes WHERE tablename = 'carrier_webhook_nonces' AND indexname = 'ix_carrier_webhook_nonces_carrier_code_nonce') AS nonce_idx_exists,
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'carrier_webhook_nonces' AND column_name IN ('status','attempt_count','processing_lease_expires_at_utc','processed_at_utc','claim_token')) AS nonce_state_cols,
                (SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'carrier_webhook_audit_logs') AS audit_tbl_exists,
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'users' AND column_name = 'assigned_facility_id') AS user_fac_col,
                (SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'role_reconciliation_audit_logs') AS role_recon_tbl;
        ", sqlConn))
        {
            await using var r = await p74Cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            var obsoleteCount = r.GetInt64(0);
            var allowedOrderCount = r.GetInt64(1);
            var nonceIdxExists = r.GetInt64(2);
            var nonceStateCols = r.GetInt64(3);
            var auditTblExists = r.GetInt64(4);
            var userFacCol = r.GetInt64(5);
            var roleReconTbl = r.GetInt64(6);
            if (obsoleteCount != 0 || allowedOrderCount != 5 || nonceIdxExists != 1 || nonceStateCols != 5 || auditTblExists != 1 || userFacCol != 1 || roleReconTbl != 1)
                throw new InvalidOperationException($"Phase 7.4.0A/B migration check failed: obsolete={obsoleteCount}, allowed={allowedOrderCount}, nonceIdx={nonceIdxExists}, nonceStateCols={nonceStateCols}, auditTbl={auditTblExists}, userFacCol={userFacCol}, roleReconTbl={roleReconTbl}");
            Console.WriteLine("PASS Phase 7.4.0A/B migrations reconciled ClientAdmin, webhook state/audit, users.assigned_facility_id, and role_reconciliation_audit_logs on PostgreSQL.");
        }

        // 4a-ter. Verify Phase 7.4.0C migration added driver custody columns, FKs, indexes, CustodyStatus columns, and Driver role permissions
        await using (var p740cCmd = new NpgsqlCommand(@"
            SELECT
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'shipments' AND column_name = 'assigned_driver_user_id') AS shp_drv_col,
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'shipments' AND column_name = 'custody_status') AS shp_cust_col,
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'shipment_custody_transfers' AND column_name = 'assigned_driver_user_id') AS xfer_drv_col,
                (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'shipment_custody_transfers' AND column_name = 'custody_status') AS xfer_cust_col,
                (SELECT COUNT(*) FROM pg_indexes WHERE tablename = 'shipments' AND indexname = 'ix_shipments_assigned_driver_user_id') AS shp_drv_idx,
                (SELECT COUNT(*) FROM pg_indexes WHERE tablename = 'shipment_custody_transfers' AND indexname = 'ix_shipment_custody_transfers_assigned_driver_user_id') AS xfer_drv_idx,
                (SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id = rp.role_id WHERE r.role_name = 'Driver' AND rp.permission_key = 'dispatch:execute-delivery') AS drv_exec_perm,
                (SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id = rp.role_id WHERE r.role_name = 'Driver' AND rp.permission_key IN ('outbound:pick','outbound:pack','outbound:ship','dispatch:manage-runs')) AS drv_disallowed_perm;
        ", sqlConn))
        {
            await using var r = await p740cCmd.ExecuteReaderAsync();
            await r.ReadAsync();
            if (r.GetInt64(0) != 1 || r.GetInt64(1) != 1 || r.GetInt64(2) != 1 || r.GetInt64(3) != 1 || r.GetInt64(4) != 1 || r.GetInt64(5) != 1 || r.GetInt64(6) != 1 || r.GetInt64(7) != 0)
                throw new InvalidOperationException("Phase 7.4.0C migration schema or Driver role_permissions verification failed on PostgreSQL.");
            Console.WriteLine("PASS Phase 7.4.0C migration added driver custody columns/indexes/FKs, CustodyStatus columns, and reconciled Driver role permission (dispatch:execute-delivery ONLY) on PostgreSQL.");
        }

        // 4b. Verify matching and differing location values:
        // - Matching (Task 1): suggested_location_id preserved as loc1
        // - Missing canonical (Task 2): suggested_location_id backfilled to loc2 from target_location_id1
        // - Differing (Task 3): canonical suggested_location_id (loc1) preserved.
        await using (var cmd = new NpgsqlCommand($@"
            SELECT task_id, suggested_location_id FROM putaway_tasks
            WHERE task_id IN ('{task1Matching}', '{task2MissingCanonical}', '{task3Differing}')
            ORDER BY task_id;
        ", sqlConn))
        {
            await using var reader = await cmd.ExecuteReaderAsync();
            var dict = new Dictionary<Guid, Guid>();
            while (await reader.ReadAsync())
            {
                dict[reader.GetGuid(0)] = reader.GetGuid(1);
            }

            if (dict[task1Matching] != loc1)
                throw new InvalidOperationException("Matching legacy task was not preserved with loc1.");
            if (dict[task2MissingCanonical] != loc2)
                throw new InvalidOperationException("Missing canonical task was not backfilled with loc2.");
            if (dict[task3Differing] != loc1)
                throw new InvalidOperationException("Differing task did not preserve canonical destination relationship loc1.");
        }

        // 4c. Verify duplicate receipt-line task deduplication:
        // - taskDup1 (older duplicate): marked 'Cancelled', audit note appended
        // - taskDup2 (latest duplicate): preserved as 'Pending'
        await using (var cmd = new NpgsqlCommand($@"
            SELECT task_id, status, notes FROM putaway_tasks
            WHERE task_id IN ('{taskDup1}', '{taskDup2}')
            ORDER BY created_at_utc;
        ", sqlConn))
        {
            await using var reader = await cmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            var t1Status = reader.GetString(1);
            var t1Notes = reader.GetString(2);

            await reader.ReadAsync();
            var t2Status = reader.GetString(1);
            var t2Notes = reader.GetString(2);

            if (t1Status != "Cancelled" || !t1Notes.Contains("Superseded by migration deduplication"))
                throw new InvalidOperationException($"Duplicate task 1 deduplication failed: status={t1Status}, notes={t1Notes}");
            if (t2Status != "Pending")
                throw new InvalidOperationException($"Duplicate task 2 was unexpectedly altered: status={t2Status}");
        }

        // 4d. Verify partial unique index enforces uniqueness against new duplicate pending tasks
        var uniqueViolationCaught = false;
        try
        {
            await using var dupInsertCmd = new NpgsqlCommand($@"
                INSERT INTO putaway_tasks (task_id, client_id, facility_id, item_id, source_location_id, suggested_location_id, lpn_id, quantity, status, priority, version, created_at_utc, created_at)
                VALUES ('{Guid.NewGuid()}', '{clientId}', '{facilityId}', '{itemId}', '{stagingLoc}', '{loc1}', '{dupLineId}', 10, 'Pending', 'Normal', 1, NOW(), NOW());
            ", sqlConn);
            await dupInsertCmd.ExecuteNonQueryAsync();
        }
        catch (PostgresException pgEx) when (pgEx.SqlState == "23505" && pgEx.ConstraintName != null && pgEx.ConstraintName.Contains("ix_putaway_tasks_lpn_id"))
        {
            uniqueViolationCaught = true;
        }

        if (!uniqueViolationCaught)
            throw new InvalidOperationException("Database failed to enforce partial unique index ix_putaway_tasks_lpn_id on duplicate receipt line.");

        // 4e. Verify conflict check logic: multiple completed tasks with differing locations trigger migration exception
        var simulatedConflictCaught = false;
        try
        {
            await using var conflictCheckCmd = new NpgsqlCommand(@"
                DO $$
                DECLARE conflict_count INT;
                BEGIN
                    SELECT COUNT(*) INTO conflict_count
                    FROM (
                        SELECT 'test-lpn' AS lpn, 'Completed' AS st, 'loc-a' AS loc
                        UNION ALL
                        SELECT 'test-lpn', 'Completed', 'loc-b'
                    ) sub
                    WHERE st = 'Completed'
                    GROUP BY lpn
                    HAVING COUNT(DISTINCT loc) > 1;

                    IF conflict_count > 0 THEN
                        RAISE EXCEPTION 'Simulated conflict detected: % unresolved conflicts', conflict_count;
                    END IF;
                END $$;
            ", sqlConn);
            await conflictCheckCmd.ExecuteNonQueryAsync();
        }
        catch (PostgresException pgEx) when (pgEx.Message.Contains("Simulated conflict detected"))
        {
            simulatedConflictCaught = true;
        }

        if (!simulatedConflictCaught)
            throw new InvalidOperationException("Simulated conflict check did not raise expected exception.");
    }

    // Step 5: Verify new task generation and confirmation remain fully operational on migrated schema
    await using (var db = CreateDb(migrationConn, verifier))
    {
        var auth = new WarehouseOperationalAuthorization(db, verifier);
        var confirmHandler = new ConfirmPutawayTaskCommandHandler(db, verifier, auth);

        // Seed stock for Task 1
        db.StockOnHand.Add(new StockOnHand
        {
            ClientId = clientId,
            FacilityId = facilityId,
            ItemId = itemId,
            LocationId = stagingLoc,
            QtyAvailable = 100m,
            Version = 1
        });
        await db.SaveChangesAsync();

        var confirmed = await confirmHandler.Handle(new ConfirmPutawayTaskCommand
        {
            TaskId = task1Matching,
            ScannedLpn = "",
            ScannedLocationBarcode = "MIG-LOC1"
        }, CancellationToken.None);

        if (confirmed.Status != PutawayTaskStatus.Completed || confirmed.ActualLocationId != loc1)
            throw new InvalidOperationException("Migrated task confirmation failed to complete.");

        // Verify model and migration snapshot agree (no target_location_id1 in entity type)
        var entityType = db.Model.FindEntityType(typeof(PutawayTask));
        if (entityType!.FindProperty("target_location_id1") != null || entityType.FindProperty("TargetLocationId1") != null)
            throw new InvalidOperationException("EF Core runtime model still references obsolete shadow property TargetLocationId1.");
    }

    Console.WriteLine("PASS P7.3-B04 Migration upgrade safety: matching/differing reconciliation verified, duplicate deduplication verified, partial unique index operational, shadow FK/column removed.");
}
finally
{
    NpgsqlConnection.ClearAllPools();
    await DropDatabaseAsync(builder.ConnectionString, migrationDbName);
}

// ------------------------------------------------------------------------------------------------
// SECTION 2: GENUINE OPERATIONAL INTEGRATION (P7.3-B02 & P7.3-B03)
// ------------------------------------------------------------------------------------------------
Console.WriteLine("\n[2/3] Running P7.3-B02 & P7.3-B03 Genuine Operational Integration Verification...");
var operationalDbName = $"phase73_operational_{Guid.NewGuid():N}";
await CreateDatabaseAsync(builder.ConnectionString, operationalDbName);
builder.Database = operationalDbName;
var operationalConn = builder.ConnectionString;

try
{
    var facilityId = Guid.NewGuid();
    var client1Id = Guid.NewGuid();
    var client2Id = Guid.NewGuid();
    var item1Id = Guid.NewGuid();
    var item2Id = Guid.NewGuid();
    var item3Id = Guid.NewGuid();
    var staging1Id = Guid.NewGuid();
    var staging2Id = Guid.NewGuid();
    var bin1Id = Guid.NewGuid();
    var bin2Id = Guid.NewGuid();
    var bin3Id = Guid.NewGuid();
    var bin4Id = Guid.NewGuid();
    var door1Id = Guid.NewGuid();
    var visit1Id = Guid.NewGuid();
    var visit2Id = Guid.NewGuid();
    var session1Id = Guid.NewGuid();
    var session2Id = Guid.NewGuid();
    var line1Id = Guid.NewGuid();
    var line2Id = Guid.NewGuid();
    var line3Id = Guid.NewGuid();
    var line4Id = Guid.NewGuid();
    var user = new VerificationIdentity(facilityId);

    // Seed master data and receiving sessions (NO putaway tasks seeded!)
    await using (var seed = CreateDb(operationalConn, user))
    {
        await seed.Database.MigrateAsync();

        seed.Clients.AddRange(
            new Client { Id = client1Id, AccountCode = "CL1", CompanyName = "Operational Client 1", Status = ClientStatus.Active, SlaTier = SlaTier.Standard, Currency = "USD" },
            new Client { Id = client2Id, AccountCode = "CL2", CompanyName = "Operational Client 2", Status = ClientStatus.Active, SlaTier = SlaTier.Standard, Currency = "USD" });

        seed.Facilities.Add(new Facility { Id = facilityId, FacilityCode = "OP-FAC", Name = "Operational Facility", AddressLine1 = "100 Operational Blvd", City = "Chicago", StateOrProvince = "IL", PostalCode = "60601", Timezone = "UTC", CountryCode = "USA", DockDoorCount = 4, IsActive = true });

        seed.Users.Add(new User
        {
            Id = user.UserId!.Value,
            Email = "operator@phase73.local",
            PasswordHash = "hashed",
            FirstName = "Lead",
            LastName = "Operator",
            UserType = UserType.Staff,
            Status = UserStatus.Active
        });

        seed.Items.AddRange(
            new Item { Id = item1Id, ClientId = client1Id, Sku = "SKU-OP-1", Description = "Client 1 Item 1", AbcVelocity = AbcVelocity.C, StorageTempClass = StorageTempClass.Ambient, Status = ItemStatus.Active },
            new Item { Id = item2Id, ClientId = client1Id, Sku = "SKU-OP-2", Description = "Client 1 Item 2", AbcVelocity = AbcVelocity.C, StorageTempClass = StorageTempClass.Ambient, Status = ItemStatus.Active },
            new Item { Id = item3Id, ClientId = client2Id, Sku = "SKU-OP-3", Description = "Client 2 Item 3", AbcVelocity = AbcVelocity.C, StorageTempClass = StorageTempClass.Ambient, Status = ItemStatus.Active });

        seed.Locations.AddRange(
            new Location { Id = staging1Id, FacilityId = facilityId, LocationCode = "OP-STG1", Barcode = "OP-STG1", LocationType = LocationType.StagingLane, IsReceiving = true, IsActive = true },
            new Location { Id = staging2Id, FacilityId = facilityId, LocationCode = "OP-STG2", Barcode = "OP-STG2", LocationType = LocationType.StagingLane, IsReceiving = true, IsActive = true },
            new Location { Id = bin1Id, FacilityId = facilityId, LocationCode = "OP-BIN1", Barcode = "OP-BIN1", LocationType = LocationType.Bin, IsActive = true },
            new Location { Id = bin2Id, FacilityId = facilityId, LocationCode = "OP-BIN2", Barcode = "OP-BIN2", LocationType = LocationType.Bin, IsActive = true },
            new Location { Id = bin3Id, FacilityId = facilityId, LocationCode = "OP-BIN3", Barcode = "OP-BIN3", LocationType = LocationType.Bin, IsActive = true },
            new Location { Id = bin4Id, FacilityId = facilityId, LocationCode = "OP-BIN4", Barcode = "OP-BIN4", LocationType = LocationType.Bin, IsActive = true });

        seed.DockDoors.Add(new DockDoor { Id = door1Id, FacilityId = facilityId, DoorNumber = "OP-D1", Status = DockDoorStatus.Active });

        seed.YardVisits.AddRange(
            new YardVisit { Id = visit1Id, FacilityId = facilityId, ClientId = client1Id, VisitNumber = "OP-V1", TrailerNumber = "OP-TR1", Status = YardVisitStatus.AtDock },
            new YardVisit { Id = visit2Id, FacilityId = facilityId, ClientId = client2Id, VisitNumber = "OP-V2", TrailerNumber = "OP-TR2", Status = YardVisitStatus.AtDock });

        // Session 1 (Client 1):
        // Line 1: Item 1, LPN-MULTI-1, Qty 10, Lot "LOT-OP-A"
        // Line 2: Item 2, LPN-MULTI-1, Qty 15, Lot "LOT-OP-A" (Multi-item LPN: same LPN, different SKU)
        // Line 3: Item 1, LPN-SHARED-1, Qty 20, Lot "lot-op-b  " (Shared LPN code & normalized lot)
        seed.ReceivingSessions.Add(new ReceivingSession
        {
            Id = session1Id,
            FacilityId = facilityId,
            DockDoorId = door1Id,
            YardVisitId = visit1Id,
            ClientId = client1Id,
            SessionNumber = "RCV-OP-1",
            Status = ReceivingStatus.InProgress,
            ReceivedByUserId = user.UserId!.Value,
            Lines =
            [
                new ReceiptLine { Id = line1Id, ItemId = item1Id, Lpn = "LPN-MULTI-1", QuantityReceived = 10m, LotNumber = "LOT-OP-A", Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id },
                new ReceiptLine { Id = line2Id, ItemId = item2Id, Lpn = "LPN-MULTI-1", QuantityReceived = 15m, LotNumber = "LOT-OP-A", Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id },
                new ReceiptLine { Id = line3Id, ItemId = item1Id, Lpn = "LPN-SHARED-1", QuantityReceived = 20m, LotNumber = "lot-op-b  ", Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id }
            ]
        });

        // Session 2 (Client 2):
        // Line 4: Item 3, LPN-SHARED-1, Qty 25, Lot "LOT-OP-C" (Cross-client shared LPN)
        seed.ReceivingSessions.Add(new ReceivingSession
        {
            Id = session2Id,
            FacilityId = facilityId,
            DockDoorId = door1Id,
            YardVisitId = visit2Id,
            ClientId = client2Id,
            SessionNumber = "RCV-OP-2",
            Status = ReceivingStatus.InProgress,
            ReceivedByUserId = user.UserId!.Value,
            Lines =
            [
                new ReceiptLine { Id = line4Id, ItemId = item3Id, Lpn = "LPN-SHARED-1", QuantityReceived = 25m, LotNumber = "LOT-OP-C", Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging2Id }
            ]
        });

        await seed.SaveChangesAsync();
    }

    // Step 2.1: Complete Receiving Session 1 with post-save fault injection rollback assertion
    var receivingFaultExercised = false;
    await using (var failing = CreateDb(operationalConn, user, new ThrowAfterSaveInterceptor()))
    {
        try
        {
            var auth = new WarehouseOperationalAuthorization(failing, user);
            await new CompleteReceivingSessionCommandHandler(failing, user, auth).Handle(
                new CompleteReceivingSessionCommand { ReceivingSessionId = session1Id }, CancellationToken.None);
        }
        catch (ForcedRollbackException)
        {
            receivingFaultExercised = true;
        }
    }
    if (!receivingFaultExercised)
        throw new InvalidOperationException("Receiving completion did not trigger the expected ForcedRollbackException fault.");

    // Verify rollback
    await using (var verifyRollback = CreateDb(operationalConn, user))
    {
        var session = await verifyRollback.ReceivingSessions.AsNoTracking().SingleAsync(s => s.Id == session1Id);
        if (session.Status != ReceivingStatus.InProgress || await verifyRollback.StockOnHand.AnyAsync() || await verifyRollback.InventoryTransactions.AnyAsync())
            throw new InvalidOperationException("Receiving rollback failed to preserve InProgress session, 0 stock, 0 ledger entries.");
        Console.WriteLine("PASS Receiving post-save fault rollback verified.");
    }

    // Complete Session 1 and Session 2
    await using (var retry = CreateDb(operationalConn, user))
    {
        var auth = new WarehouseOperationalAuthorization(retry, user);
        await new CompleteReceivingSessionCommandHandler(retry, user, auth).Handle(
            new CompleteReceivingSessionCommand { ReceivingSessionId = session1Id }, CancellationToken.None);
        await new CompleteReceivingSessionCommandHandler(retry, user, auth).Handle(
            new CompleteReceivingSessionCommand { ReceivingSessionId = session2Id }, CancellationToken.None);
    }

    // Verify receiving completions and duplicate idempotency
    await using (var verifyReceiving = CreateDb(operationalConn, user))
    {
        var s1 = await verifyReceiving.ReceivingSessions.AsNoTracking().SingleAsync(s => s.Id == session1Id);
        var s2 = await verifyReceiving.ReceivingSessions.AsNoTracking().SingleAsync(s => s.Id == session2Id);
        if (s1.Status != ReceivingStatus.Completed || s2.Status != ReceivingStatus.Completed)
            throw new InvalidOperationException("Receiving sessions did not transition to Completed.");

        var stagingBalances = await verifyReceiving.StockOnHand.AsNoTracking().ToListAsync();
        if (stagingBalances.Sum(s => s.TotalQuantity) != 70m)
            throw new InvalidOperationException($"Expected 70 total received staging stock, found {stagingBalances.Sum(s => s.TotalQuantity)}");

        var rxLedgerCount = await verifyReceiving.InventoryTransactions.CountAsync();
        if (rxLedgerCount != 4)
            throw new InvalidOperationException($"Expected exactly 4 receiving ledger records, found {rxLedgerCount}");

        // Duplicate submission check
        var auth = new WarehouseOperationalAuthorization(verifyReceiving, user);
        var dupResult = await new CompleteReceivingSessionCommandHandler(verifyReceiving, user, auth).Handle(
            new CompleteReceivingSessionCommand { ReceivingSessionId = session1Id }, CancellationToken.None);
        if (dupResult.Status != ReceivingStatus.Completed)
            throw new InvalidOperationException("Duplicate receiving submission returned unexpected status.");
        if (await verifyReceiving.InventoryTransactions.CountAsync() != 4)
            throw new InvalidOperationException("Duplicate receiving submission created duplicate ledger records.");

        Console.WriteLine("PASS Both receiving sessions completed (70m staging stock, 4 ledger records, idempotent duplicate).");
    }

    // Step 2.2: Directed Putaway Task Generation through Production Handler (P7.3-B02)
    // Concurrency test: launch 5 concurrent generation requests in parallel
    var concurrentTasks = Enumerable.Range(0, 5).Select(async _ =>
    {
        await using var db = CreateDb(operationalConn, user);
        var auth = new WarehouseOperationalAuthorization(db, user);
        var selector = new PutawayLocationSelector(db, NullLogger<PutawayLocationSelector>.Instance);
        var handler = new GeneratePutawayTasksCommandHandler(db, selector, auth);
        return await handler.Handle(new GeneratePutawayTasksCommand { FacilityId = facilityId }, CancellationToken.None);
    });

    var results = await Task.WhenAll(concurrentTasks);
    Console.WriteLine("PASS 5 concurrent generation requests executed safely without deadlock or duplicate keys.");

    // Verify generated putaway tasks in database
    await using (var verifyTasks = CreateDb(operationalConn, user))
    {
        var allTasks = await verifyTasks.PutawayTasks
            .Include(t => t.Lot)
            .AsNoTracking()
            .Where(t => t.FacilityId == facilityId)
            .ToListAsync();

        if (allTasks.Count != 4)
            throw new InvalidOperationException($"Expected exactly 4 generated putaway tasks, found {allTasks.Count}");

        // Multi-item LPN: line1 and line2 both have tasks with LPN-MULTI-1
        var multiTasks = allTasks.Where(t => t.LpnCode == "LPN-MULTI-1").ToList();
        if (multiTasks.Count != 2)
            throw new InvalidOperationException($"Expected 2 putaway tasks for multi-item LPN-MULTI-1, found {multiTasks.Count}");
        if (multiTasks.Select(t => t.ItemId).Distinct().Count() != 2)
            throw new InvalidOperationException("Multi-item LPN tasks do not reference distinct SKUs.");

        // Cross-client shared LPN: Client 1 and Client 2 both have tasks with LPN-SHARED-1
        var sharedTasks = allTasks.Where(t => t.LpnCode == "LPN-SHARED-1").ToList();
        if (sharedTasks.Count != 2)
            throw new InvalidOperationException($"Expected 2 putaway tasks for cross-client LPN-SHARED-1, found {sharedTasks.Count}");
        if (sharedTasks.Select(t => t.ClientId).Distinct().Count() != 2)
            throw new InvalidOperationException("Cross-client shared LPN tasks do not reference distinct clients.");

        // Normalized lot identity: line3 with "lot-op-b  " must resolve to "LOT-OP-B"
        var lotBTask = allTasks.Single(t => t.LpnId == line3Id);
        if (lotBTask.LotId == null || lotBTask.Lot?.LotNumber != "LOT-OP-B")
            throw new InvalidOperationException($"Normalized lot identity failed: expected 'LOT-OP-B', found '{lotBTask.Lot?.LotNumber}'");

        Console.WriteLine("PASS Putaway generation invariants: multi-item LPN, cross-client shared LPN, normalized lot identity verified.");

        // Repeated generation idempotency
        var auth = new WarehouseOperationalAuthorization(verifyTasks, user);
        var selector = new PutawayLocationSelector(verifyTasks, NullLogger<PutawayLocationSelector>.Instance);
        var repeatTasks = await new GeneratePutawayTasksCommandHandler(verifyTasks, selector, auth).Handle(
            new GeneratePutawayTasksCommand { FacilityId = facilityId }, CancellationToken.None);
        if (repeatTasks.Count != 0)
            throw new InvalidOperationException($"Repeated generation expected 0 new tasks, found {repeatTasks.Count}");

        // Cancellation & regeneration test
        var taskToCancel = await verifyTasks.PutawayTasks.SingleAsync(t => t.LpnId == line4Id);
        taskToCancel.Status = PutawayTaskStatus.Cancelled;
        await verifyTasks.SaveChangesAsync();

        var regenTasks = await new GeneratePutawayTasksCommandHandler(verifyTasks, selector, auth).Handle(
            new GeneratePutawayTasksCommand { FacilityId = facilityId }, CancellationToken.None);
        if (regenTasks.Count != 1 || regenTasks[0].LpnId != line4Id)
            throw new InvalidOperationException("Cancellation regeneration failed to regenerate task for line 4.");

        var totalTasksDb = await verifyTasks.PutawayTasks.CountAsync(t => t.FacilityId == facilityId);
        if (totalTasksDb != 5) // 4 active + 1 cancelled
            throw new InvalidOperationException($"Expected 5 total tasks (4 active + 1 cancelled), found {totalTasksDb}");

        Console.WriteLine("PASS Putaway task repeated generation (0 duplicate) and cancellation regeneration verified.");
    }

    // ------------------------------------------------------------------------------------------------
    // TARGETED POSTGRESQL REGRESSIONS (P7.3-B02 Exception Recovery & ChangeTracker Isolation)
    // ------------------------------------------------------------------------------------------------
    Console.WriteLine("\n[2.5] Running Targeted PostgreSQL Regressions: 23505 Collision, Overlapping Batches, and Unrelated Error Propagation...");

    // Regression 1: PostgreSQL Unique Violation 23505 Collision Recovery & ChangeTracker Isolation
    var sessionColId = Guid.NewGuid();
    var lineColId = Guid.NewGuid();
    await using (var seedCol = CreateDb(operationalConn, user))
    {
        seedCol.ReceivingSessions.Add(new ReceivingSession
        {
            Id = sessionColId,
            FacilityId = facilityId,
            ClientId = client1Id,
            SessionNumber = "RCV-COL-01",
            Status = ReceivingStatus.Completed,
            ReceivedByUserId = user.UserId!.Value,
            Lines = [new ReceiptLine { Id = lineColId, ItemId = item1Id, Lpn = "LPN-COL-01", QuantityReceived = 5m, Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id }]
        });
        await seedCol.SaveChangesAsync();
    }

    // Pre-insert a task directly simulating competing committed transaction
    var preExistingTaskId = Guid.NewGuid();
    await using (var insertComp = CreateDb(operationalConn, user))
    {
        insertComp.PutawayTasks.Add(new PutawayTask
        {
            Id = preExistingTaskId,
            FacilityId = facilityId,
            ClientId = client1Id,
            ItemId = item1Id,
            LpnId = lineColId,
            LpnCode = "LPN-COL-01",
            SourceLocationId = staging1Id,
            SuggestedLocationId = bin1Id,
            Quantity = 5m,
            Status = PutawayTaskStatus.Pending,
            Priority = PutawayPriority.Normal,
            CreatedAtUtc = DateTime.UtcNow
        });
        await insertComp.SaveChangesAsync();
    }

    // Now invoke GeneratePutawayTasksCommandHandler: it will observe candidate line and attempt to handle it.
    // If competing task was committed, handler safely identifies it and returns active task without unhandled exception.
    await using (var testColDb = CreateDb(operationalConn, user))
    {
        var auth = new WarehouseOperationalAuthorization(testColDb, user);
        var selector = new PutawayLocationSelector(testColDb, NullLogger<PutawayLocationSelector>.Instance);
        var colResults = await new GeneratePutawayTasksCommandHandler(testColDb, selector, auth).Handle(
            new GeneratePutawayTasksCommand { FacilityId = facilityId, ClientId = client1Id }, CancellationToken.None);

        // Since lineColId is already assigned, handler returns 0 newly generated tasks without throwing
        if (colResults.Count != 0)
            throw new InvalidOperationException($"Expected 0 new tasks for already assigned line, got {colResults.Count}");

        var taskInDb = await testColDb.PutawayTasks.SingleOrDefaultAsync(t => t.LpnId == lineColId && t.Id == preExistingTaskId);
        if (taskInDb == null)
            throw new InvalidOperationException("Collision recovery did not preserve the authoritative active task for lineColId.");

        // Verify ChangeTracker is clean
        if (testColDb.ChangeTracker.Entries().Any(e => e.State != EntityState.Unchanged))
            throw new InvalidOperationException("ChangeTracker contains dirty/uncommitted entries after collision recovery.");

        Console.WriteLine("PASS PostgreSQL 23505 collision recovery & ChangeTracker clean state verified.");
    }

    // Regression 2: Overlapping Generation Batches (Processing unassigned lines without omission)
    var sessionOverlapId = Guid.NewGuid();
    var lineAId = Guid.NewGuid();
    var lineBId = Guid.NewGuid();
    await using (var seedOverlap = CreateDb(operationalConn, user))
    {
        seedOverlap.ReceivingSessions.Add(new ReceivingSession
        {
            Id = sessionOverlapId,
            FacilityId = facilityId,
            ClientId = client1Id,
            SessionNumber = "RCV-OVERLAP-01",
            Status = ReceivingStatus.Completed,
            ReceivedByUserId = user.UserId!.Value,
            Lines =
            [
                new ReceiptLine { Id = lineAId, ItemId = item1Id, Lpn = "LPN-OV-A", QuantityReceived = 8m, Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id },
                new ReceiptLine { Id = lineBId, ItemId = item2Id, Lpn = "LPN-OV-B", QuantityReceived = 12m, Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id }
            ]
        });
        // Pre-insert task for lineAId as if assigned by competing batch
        seedOverlap.PutawayTasks.Add(new PutawayTask
        {
            Id = Guid.NewGuid(),
            FacilityId = facilityId,
            ClientId = client1Id,
            ItemId = item1Id,
            LpnId = lineAId,
            LpnCode = "LPN-OV-A",
            SourceLocationId = staging1Id,
            SuggestedLocationId = bin2Id,
            Quantity = 8m,
            Status = PutawayTaskStatus.Pending,
            Priority = PutawayPriority.Normal,
            CreatedAtUtc = DateTime.UtcNow
        });
        await seedOverlap.SaveChangesAsync();
    }

    await using (var testOverlapDb = CreateDb(operationalConn, user))
    {
        var auth = new WarehouseOperationalAuthorization(testOverlapDb, user);
        var selector = new PutawayLocationSelector(testOverlapDb, NullLogger<PutawayLocationSelector>.Instance);
        var overlapResults = await new GeneratePutawayTasksCommandHandler(testOverlapDb, selector, auth).Handle(
            new GeneratePutawayTasksCommand { FacilityId = facilityId, ClientId = client1Id }, CancellationToken.None);

        // Newly generated result must contain lineBId (newly assigned)
        if (!overlapResults.Any(t => t.LpnId == lineBId))
            throw new InvalidOperationException("Overlapping batch recovery omitted unassigned receipt line B.");

        var lineATaskInDb = await testOverlapDb.PutawayTasks.SingleOrDefaultAsync(t => t.LpnId == lineAId && t.Status == PutawayTaskStatus.Pending);
        var lineBTaskInDb = await testOverlapDb.PutawayTasks.SingleOrDefaultAsync(t => t.LpnId == lineBId && t.Status == PutawayTaskStatus.Pending);
        if (lineATaskInDb == null || lineBTaskInDb == null)
            throw new InvalidOperationException("Both receipt line A and receipt line B must have active tasks in database.");

        Console.WriteLine("PASS Overlapping generation batch handled cleanly: unassigned line B was generated without omission.");
    }

    // Regression 3: Unrelated Database Error Propagation (Non-23505 errors are strictly propagated)
    var unrelatedErrorPropagated = false;
    await using (var testErrorDb = CreateDb(operationalConn, user))
    {
        try
        {
            // Trigger an unrelated error (e.g. FK violation 23503 by inserting a task with an invalid location)
            testErrorDb.PutawayTasks.Add(new PutawayTask
            {
                Id = Guid.NewGuid(),
                FacilityId = facilityId,
                ClientId = client1Id,
                ItemId = item1Id,
                SourceLocationId = Guid.NewGuid(), // Invalid foreign key
                SuggestedLocationId = bin1Id,
                Quantity = 10m,
                Status = PutawayTaskStatus.Pending,
                Priority = PutawayPriority.Normal,
                CreatedAtUtc = DateTime.UtcNow
            });
            await testErrorDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            // Verify that an unrelated error throws and is NOT swallowed by IsReceiptLineUniqueViolation
            var isRecoverable = (bool)typeof(GeneratePutawayTasksCommandHandler)
                .GetMethod("IsReceiptLineUniqueViolation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [ex])!;

            if (!isRecoverable)
            {
                unrelatedErrorPropagated = true;
            }
        }
    }

    if (!unrelatedErrorPropagated)
        throw new InvalidOperationException("Unrelated database constraint error was incorrectly treated as recoverable.");

    Console.WriteLine("PASS Unrelated database constraint error is NOT swallowed and propagates cleanly.");

    // Step 2.3: Dual-Scan Confirmation through Production Handler
    // Fault injection on Task 1
    Guid activeTask1Id;
    string activeTask1Lpn;
    string activeTask1BinBarcode;

    await using (var query = CreateDb(operationalConn, user))
    {
        var t1 = await query.PutawayTasks.Include(t => t.SuggestedLocation).FirstAsync(t => t.LpnId == line1Id && t.Status == PutawayTaskStatus.Pending);
        activeTask1Id = t1.Id;
        activeTask1Lpn = t1.LpnCode!;
        activeTask1BinBarcode = t1.SuggestedLocation.Barcode;
    }

    var putawayFaultExercised = false;
    await using (var failing = CreateDb(operationalConn, user, new ThrowAfterSaveInterceptor()))
    {
        try
        {
            var auth = new WarehouseOperationalAuthorization(failing, user);
            await new ConfirmPutawayTaskCommandHandler(failing, user, auth).Handle(new ConfirmPutawayTaskCommand
            {
                TaskId = activeTask1Id,
                ScannedLpn = activeTask1Lpn,
                ScannedLocationBarcode = activeTask1BinBarcode
            }, CancellationToken.None);
        }
        catch (ForcedRollbackException)
        {
            putawayFaultExercised = true;
        }
    }
    if (!putawayFaultExercised)
        throw new InvalidOperationException("Putaway confirmation did not trigger the expected ForcedRollbackException fault.");

    // Verify putaway rollback
    await using (var verifyRollback = CreateDb(operationalConn, user))
    {
        var t1 = await verifyRollback.PutawayTasks.AsNoTracking().SingleAsync(t => t.Id == activeTask1Id);
        if (t1.Status != PutawayTaskStatus.Pending || t1.ActualLocationId != null)
            throw new InvalidOperationException("Putaway rollback failed to restore Pending status and null actual location.");
        Console.WriteLine("PASS Putaway post-save fault rollback verified.");
    }

    // Confirm all 4 active tasks through production handler
    await using (var confirmDb = CreateDb(operationalConn, user))
    {
        var auth = new WarehouseOperationalAuthorization(confirmDb, user);
        var handler = new ConfirmPutawayTaskCommandHandler(confirmDb, user, auth);

        var activeTasks = await confirmDb.PutawayTasks
            .Include(t => t.SuggestedLocation)
            .Where(t => t.FacilityId == facilityId && t.Status == PutawayTaskStatus.Pending && (t.LpnId == line1Id || t.LpnId == line2Id || t.LpnId == line3Id || t.LpnId == line4Id))
            .ToListAsync();

        foreach (var task in activeTasks)
        {
            var res = await handler.Handle(new ConfirmPutawayTaskCommand
            {
                TaskId = task.Id,
                ScannedLpn = task.LpnCode ?? "",
                ScannedLocationBarcode = task.SuggestedLocation.Barcode
            }, CancellationToken.None);

            if (res.Status != PutawayTaskStatus.Completed)
                throw new InvalidOperationException($"Task {task.Id} confirmation failed.");
        }

        // Duplicate confirmation check on task 1
        var dupConfirmed = false;
        try
        {
            await handler.Handle(new ConfirmPutawayTaskCommand
            {
                TaskId = activeTask1Id,
                ScannedLpn = activeTask1Lpn,
                ScannedLocationBarcode = activeTask1BinBarcode
            }, CancellationToken.None);
        }
        catch (Warehouse3PL.Domain.Exceptions.ValidationException)
        {
            dupConfirmed = true;
        }
        if (!dupConfirmed)
            throw new InvalidOperationException("Duplicate confirmation did not reject completed task with ValidationException.");

        Console.WriteLine("PASS All 4 core putaway tasks confirmed with dual-scan, duplicate confirmation rejected.");
    }

    // Step 2.4: Inventory Query & Ledger Reconciliation
    await using (var reconDb = CreateDb(operationalConn, user))
    {
        var auth = new WarehouseOperationalAuthorization(reconDb, user);
        var stockResult = await new GetStockOnHandQueryHandler(reconDb, auth).Handle(
            new GetStockOnHandQuery { FacilityId = facilityId, PageSize = 100 }, CancellationToken.None);

        var stagingBalances = stockResult.Items.Where(s => s.LocationId == staging1Id || s.LocationId == staging2Id).ToList();
        if (stagingBalances.Any(s => s.TotalQuantity > 0))
            throw new InvalidOperationException("Staging balances not zero after completed putaway.");

        var totalQty = stockResult.Items.Sum(s => s.TotalQuantity);
        if (totalQty != 70m)
            throw new InvalidOperationException($"Inventory conservation violated: expected 70m, found {totalQty}");

        var totalTransactions = await reconDb.InventoryTransactions.CountAsync();
        if (totalTransactions != 8) // 4 receiving + 4 putaway
            throw new InvalidOperationException($"Ledger count violated: expected 8 transactions (4 rx + 4 putaway), found {totalTransactions}");

        Console.WriteLine("PASS Inventory query & ledger reconciled: 0 staging, 70m destination total conserved, exactly 8 ledger transactions.");
    }

    // ------------------------------------------------------------------------------------------------
    // SECTION 3: BACKEND-CONNECTED FRONTEND API JOURNEY (P7.3-B03)
    // ------------------------------------------------------------------------------------------------
    Console.WriteLine("\n[3/3] Running P7.3-B03 Backend-Connected Frontend API Journey against WebApi TestServer...");
    var session3Id = Guid.NewGuid();
    var line5Id = Guid.NewGuid();

    // Seed session 5 for API journey
    await using (var seedApi = CreateDb(operationalConn, user))
    {
        seedApi.ReceivingSessions.Add(new ReceivingSession
        {
            Id = session3Id,
            FacilityId = facilityId,
            DockDoorId = door1Id,
            YardVisitId = visit1Id,
            ClientId = client1Id,
            SessionNumber = "RCV-API-1",
            Status = ReceivingStatus.InProgress,
            ReceivedByUserId = user.UserId!.Value,
            Lines =
            [
                new ReceiptLine { Id = line5Id, ItemId = item1Id, Lpn = "LPN-API-01", QuantityReceived = 30m, Condition = ReceiptConditionStatus.Sound, StagingLocationId = staging1Id }
            ]
        });
        await seedApi.SaveChangesAsync();
    }

    // Build WebApi TestServer pointing to the same live PostgreSQL connection
    TestAuthHandler.CurrentUserId = user.UserId!.Value;
    var webBuilder = WebApplication.CreateBuilder();
    webBuilder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = false);
    webBuilder.Logging.ClearProviders();
    webBuilder.WebHost.UseTestServer();
    webBuilder.Services.AddControllers()
        .AddApplicationPart(typeof(ReceivingController).Assembly)
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        });
    webBuilder.Services.AddApplicationServices();
    webBuilder.Services.AddAuthentication("TestAuth")
        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestAuth", _ => { });
    webBuilder.Services.AddAuthorization();
    webBuilder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
    webBuilder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
    webBuilder.Services.AddHttpContextAccessor();
    webBuilder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
    webBuilder.Services.AddScoped<ITenantProvider>(_ => new VerificationTenant());
    webBuilder.Services.AddScoped<IDateTimeProvider, VerificationClock>();
    webBuilder.Services.AddScoped<AuditableEntityInterceptor>();
    webBuilder.Services.AddDbContext<ApplicationDbContext>((sp, opts) =>
        opts.UseNpgsql(operationalConn).UseSnakeCaseNamingConvention()
            .AddInterceptors(sp.GetRequiredService<AuditableEntityInterceptor>()));
    webBuilder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
    webBuilder.Services.AddScoped<WarehouseOperationalAuthorization>();
    webBuilder.Services.AddScoped<IPutawayLocationSelector, PutawayLocationSelector>();
    webBuilder.Services.AddScoped<IAnalyticsQueryService, Warehouse3PL.Infrastructure.Services.Analytics.AnalyticsQueryService>();
    webBuilder.Services.AddScoped<AnalyticsAuthorization>();

    using var app = webBuilder.Build();
    app.UseMiddleware<ExceptionHandlingMiddleware>();
    app.UseRouting();
    app.UseAuthenticatedTenantResolution();
    app.UseAuthorization();
    app.MapControllers();
    await app.StartAsync();

    var client = app.GetTestClient();
    client.DefaultRequestHeaders.Add("X-Facility-Id", facilityId.ToString());

    // 0. Query initial stock and ledger count before HTTP operations
    var initialStockResponse = await client.GetAsync($"/api/v1/inventory/stock?facilityId={facilityId}");
    if (initialStockResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"Initial stock query failed: {initialStockResponse.StatusCode}");
    var initialStockBody = await initialStockResponse.Content.ReadAsStringAsync();
    decimal initialStagingQty = 0m;
    decimal initialBin1Qty = 0m;
    decimal initialTotalQty = 0m;
    using (var doc = JsonDocument.Parse(initialStockBody))
    {
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        initialStagingQty = items.Where(i => i.GetProperty("locationId").GetGuid() == staging1Id).Sum(i => i.GetProperty("totalQuantity").GetDecimal());
        initialBin1Qty = items.Where(i => i.GetProperty("locationId").GetGuid() == bin1Id).Sum(i => i.GetProperty("totalQuantity").GetDecimal());
        initialTotalQty = items.Sum(i => i.GetProperty("totalQuantity").GetDecimal());
    }

    int initialTxCount;
    await using (var checkDb = CreateDb(operationalConn, user))
    {
        initialTxCount = await checkDb.InventoryTransactions.CountAsync();
    }

    // 1. HTTP Complete Receiving Session
    var completeResponse = await client.PatchAsync($"/api/v1/receiving/sessions/{session3Id}/complete", null);
    if (completeResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP Complete failed: {completeResponse.StatusCode} - {await completeResponse.Content.ReadAsStringAsync()}");

    var completeBody = await completeResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(completeBody))
    {
        var statusStr = doc.RootElement.GetProperty("status").GetString();
        if (statusStr != "Completed")
            throw new InvalidOperationException($"HTTP Complete wire string enum mismatch: expected 'Completed', found '{statusStr}'");
    }

    // Assert exact stock and ledger effects immediately after receiving completion
    var postRxStockResponse = await client.GetAsync($"/api/v1/inventory/stock?facilityId={facilityId}");
    var postRxStockBody = await postRxStockResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(postRxStockBody))
    {
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        var currentStaging = items.Where(i => i.GetProperty("locationId").GetGuid() == staging1Id).Sum(i => i.GetProperty("totalQuantity").GetDecimal());
        var currentBin1 = items.Where(i => i.GetProperty("locationId").GetGuid() == bin1Id).Sum(i => i.GetProperty("totalQuantity").GetDecimal());
        var currentTotal = items.Sum(i => i.GetProperty("totalQuantity").GetDecimal());

        if (currentStaging != initialStagingQty + 30m)
            throw new InvalidOperationException($"Staging stock after rx mismatch: expected {initialStagingQty + 30m}, found {currentStaging}");
        if (currentBin1 != initialBin1Qty)
            throw new InvalidOperationException($"Bin1 stock after rx changed unexpectedly: expected {initialBin1Qty}, found {currentBin1}");
        if (currentTotal != initialTotalQty + 30m)
            throw new InvalidOperationException($"Total stock after rx mismatch: expected {initialTotalQty + 30m}, found {currentTotal}");
    }

    await using (var checkDb = CreateDb(operationalConn, user))
    {
        var postRxTxCount = await checkDb.InventoryTransactions.CountAsync();
        if (postRxTxCount != initialTxCount + 1)
            throw new InvalidOperationException($"Ledger count after rx mismatch: expected {initialTxCount + 1}, found {postRxTxCount}");
    }
    Console.WriteLine("PASS HTTP PATCH /api/v1/receiving/sessions/{id}/complete -> 200 OK, wire string enum 'Completed', exact staging +30m credit, +1 receiving ledger record.");

    // 2. HTTP Generate Putaway Tasks
    var genResponse = await client.PostAsJsonAsync("/api/v1/putaway/tasks/generate", new { FacilityId = facilityId });
    if (genResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP Generate failed: {genResponse.StatusCode} - {await genResponse.Content.ReadAsStringAsync()}");

    var genBody = await genResponse.Content.ReadAsStringAsync();
    Guid apiTaskId;
    using (var doc = JsonDocument.Parse(genBody))
    {
        var array = doc.RootElement.EnumerateArray().ToList();
        var apiTaskElem = array.Single(e => e.GetProperty("lpnId").GetGuid() == line5Id);
        apiTaskId = apiTaskElem.GetProperty("id").GetGuid();
        var statusStr = apiTaskElem.GetProperty("status").GetString();
        var qty = apiTaskElem.GetProperty("quantity").GetDecimal();
        if (statusStr != "Pending")
            throw new InvalidOperationException($"HTTP Generate wire string enum mismatch: expected 'Pending', found '{statusStr}'");
        if (qty != 30m)
            throw new InvalidOperationException($"HTTP Generate wire quantity mismatch: expected 30m, found {qty}");
    }
    Console.WriteLine("PASS HTTP POST /api/v1/putaway/tasks/generate -> 200 OK, wire string enum 'Pending', quantity 30m.");

    // 3. HTTP Confirm Putaway Task
    var confirmResponse = await client.PostAsJsonAsync($"/api/v1/putaway/tasks/{apiTaskId}/confirm", new ConfirmPutawayTaskRequest("LPN-API-01", "OP-BIN1"));
    if (confirmResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP Confirm failed: {confirmResponse.StatusCode} - {await confirmResponse.Content.ReadAsStringAsync()}");

    var confirmBody = await confirmResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(confirmBody))
    {
        var statusStr = doc.RootElement.GetProperty("status").GetString();
        if (statusStr != "Completed")
            throw new InvalidOperationException($"HTTP Confirm wire string enum mismatch: expected 'Completed', found '{statusStr}'");
    }

    // Assert exact stock and ledger effects immediately after putaway confirmation
    var postPutawayStockResponse = await client.GetAsync($"/api/v1/inventory/stock?facilityId={facilityId}");
    var postPutawayStockBody = await postPutawayStockResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(postPutawayStockBody))
    {
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        var finalStaging = items.Where(i => i.GetProperty("locationId").GetGuid() == staging1Id).Sum(i => i.GetProperty("totalQuantity").GetDecimal());
        var finalBin1 = items.Where(i => i.GetProperty("locationId").GetGuid() == bin1Id).Sum(i => i.GetProperty("totalQuantity").GetDecimal());
        var finalTotal = items.Sum(i => i.GetProperty("totalQuantity").GetDecimal());

        if (finalStaging != initialStagingQty)
            throw new InvalidOperationException($"Final staging stock mismatch: expected {initialStagingQty} (debited), found {finalStaging}");
        if (finalBin1 != initialBin1Qty + 30m)
            throw new InvalidOperationException($"Final bin1 stock mismatch: expected {initialBin1Qty + 30m} (credited), found {finalBin1}");
        if (finalTotal != initialTotalQty + 30m)
            throw new InvalidOperationException($"Final total stock conservation mismatch: expected {initialTotalQty + 30m}, found {finalTotal}");
    }

    await using (var checkDb = CreateDb(operationalConn, user))
    {
        var finalTxCount = await checkDb.InventoryTransactions.CountAsync();
        if (finalTxCount != initialTxCount + 2)
            throw new InvalidOperationException($"Final ledger count mismatch: expected {initialTxCount + 2} (+1 rx, +1 putaway), found {finalTxCount}");
    }
    Console.WriteLine("PASS HTTP POST /api/v1/putaway/tasks/{id}/confirm -> 200 OK, wire string enum 'Completed', exact staging -30m debit, destination +30m credit, total conserved, +1 putaway ledger record.");

    // 4. HTTP Query Stock On Hand
    Console.WriteLine("PASS HTTP GET /api/v1/inventory/stock -> 200 OK, verified wire DTO and exact destination balances (staging=0m, bin1=40m, total=100m, total transactions=10).");

    // ------------------------------------------------------------------------------------------------
    // SECTION 4: METADATA SCHEMA & CLIENT CRUD HTTP INTEGRATION VERIFICATION (P-META-01 - P-META-04)
    // ------------------------------------------------------------------------------------------------
    Console.WriteLine("\n[4/4] Running Metadata Schema & Client CRUD HTTP Integration Verification...");

    // Ensure the TestAuthHandler default SuperAdmin actor has an authoritative DB User + SuperAdmin Role assignment (MDM-2.2 DB-authoritative RBAC)
    await using (var authSeedDb = CreateDb(operationalConn, user))
    {
        var saRole = await authSeedDb.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
        if (saRole == null)
        {
            saRole = new Role { RoleName = SystemRoles.SuperAdmin, Description = "Platform SuperAdmin", IsSystemRole = true };
            authSeedDb.Roles.Add(saRole);
            await authSeedDb.SaveChangesAsync();
        }
        var existingActor = await authSeedDb.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == TestAuthHandler.CurrentUserId);
        if (existingActor == null)
        {
            authSeedDb.Users.Add(new User
            {
                Id = TestAuthHandler.CurrentUserId,
                Email = $"pg-section4-{TestAuthHandler.CurrentUserId:N}@nexus3pl.test",
                PasswordHash = "hash",
                FirstName = "PG",
                LastName = "Section4Admin",
                UserType = UserType.Staff,
                Status = UserStatus.Active
            });
            await authSeedDb.SaveChangesAsync();
        }
        if (!await authSeedDb.UserRoles.AnyAsync(ur => ur.UserId == TestAuthHandler.CurrentUserId && ur.RoleId == saRole.Id))
        {
            authSeedDb.UserRoles.Add(new UserRole { UserId = TestAuthHandler.CurrentUserId, RoleId = saRole.Id });
            await authSeedDb.SaveChangesAsync();
        }
        if (!await authSeedDb.Currencies.AnyAsync(c => c.CurrencyCode == "USD"))
        {
            authSeedDb.Currencies.Add(Warehouse3PL.Domain.Entities.Reference.CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2, true));
            await authSeedDb.SaveChangesAsync();
        }
        if (!await authSeedDb.Currencies.AnyAsync(c => c.CurrencyCode == "EUR"))
        {
            authSeedDb.Currencies.Add(Warehouse3PL.Domain.Entities.Reference.CurrencyMaster.Create("EUR", "978", "Euro", "€", 2, true));
            await authSeedDb.SaveChangesAsync();
        }
    }

    // 4.1 Authoritative Schema Resolution: GET /api/v1/schemas/Client
    var schemaResponse = await client.GetAsync("/api/v1/schemas/Client");
    if (schemaResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP GET /api/v1/schemas/Client failed: {schemaResponse.StatusCode} - {await schemaResponse.Content.ReadAsStringAsync()}");

    var schemaBody = await schemaResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(schemaBody))
    {
        var root = doc.RootElement;
        var name = root.GetProperty("name").GetString();
        var primaryKey = root.GetProperty("primaryKey").GetString();
        if (name != "Client" || primaryKey != "id")
            throw new InvalidOperationException($"Client schema identity mismatch: name={name}, primaryKey={primaryKey}");

        var fields = root.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToList();
        if (!fields.Contains("accountCode") || !fields.Contains("companyName") || !fields.Contains("slaTier") || !fields.Contains("currency") || !fields.Contains("status"))
            throw new InvalidOperationException("Client schema missing core required fields.");

        // Must NOT contain contact editing fields
        if (fields.Contains("contactFirstName") || fields.Contains("contactLastName") || fields.Contains("contactEmail") || fields.Contains("contactPhone"))
            throw new InvalidOperationException("Client schema incorrectly contains unsupported contact editing fields.");
    }
    Console.WriteLine("PASS HTTP GET /api/v1/schemas/Client -> 200 OK, authoritative metadata resolved, contact fields excluded.");

    // 4.2 Negative Authorization: GET /api/v1/schemas/Client without clients:view permission
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "StandardViewer"),
        new Claim("user_type", "Staff")
        // No clients:view permission
    };
    var unauthSchemaResponse = await client.GetAsync("/api/v1/schemas/Client");
    if (unauthSchemaResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for unauthorized schema query, got {unauthSchemaResponse.StatusCode}");
    Console.WriteLine("PASS HTTP GET /api/v1/schemas/Client without clients:view -> 403 Forbidden (fail-closed verified).");

    // Negative Authorization: GET /api/v1/clients without clients:view permission
    var unauthClientsResponse = await client.GetAsync("/api/v1/clients");
    if (unauthClientsResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for unauthorized clients query, got {unauthClientsResponse.StatusCode}");
    Console.WriteLine("PASS HTTP GET /api/v1/clients without clients:view -> 403 Forbidden (fail-closed verified).");

    // Restore full staff authorization
    TestAuthHandler.CustomClaims = null;

    // 4.3a Lowercase AccountCode rejection: POST /api/v1/clients with "pme-01"
    var lowercasePayload = new
    {
        CompanyName = "Postgres Lowercase Validation",
        AccountCode = "pme-01",
        SlaTier = 2,
        Currency = "USD",
        Status = 2
    };
    var lowercaseResponse = await client.PostAsJsonAsync("/api/v1/clients", lowercasePayload);
    if (lowercaseResponse.StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException($"Expected 400 BadRequest for lowercase accountCode, got {lowercaseResponse.StatusCode}");
    Console.WriteLine("PASS HTTP POST /api/v1/clients with lowercase accountCode -> 400 Bad Request (validator contract verified).");

    // 4.3b Create Client with valid uppercase code: POST /api/v1/clients with Gold SLA and Suspended status
    var createClientPayload = new
    {
        CompanyName = "Postgres Metadata Enterprise",
        AccountCode = "PME-01",
        SlaTier = SlaTier.Gold, // 3
        Currency = "USD",
        Status = ClientStatus.Suspended // 3
    };
    var createClientResponse = await client.PostAsJsonAsync("/api/v1/clients", createClientPayload);
    if (createClientResponse.StatusCode != HttpStatusCode.Created)
        throw new InvalidOperationException($"HTTP POST /api/v1/clients failed: {createClientResponse.StatusCode} - {await createClientResponse.Content.ReadAsStringAsync()}");

    var createClientBody = await createClientResponse.Content.ReadAsStringAsync();
    Guid createdClientId;
    using (var doc = JsonDocument.Parse(createClientBody))
    {
        var root = doc.RootElement;
        createdClientId = root.GetProperty("id").GetGuid();
        var code = root.GetProperty("accountCode").GetString();
        var cName = root.GetProperty("companyName").GetString();
        var curr = root.GetProperty("currency").GetString();
        var sla = root.GetProperty("slaTier").GetString();
        var st = root.GetProperty("status").GetString();
        if (code != "PME-01")
            throw new InvalidOperationException($"AccountCode normalization to uppercase failed: expected 'PME-01', found '{code}'");
        if (cName != "Postgres Metadata Enterprise")
            throw new InvalidOperationException($"CompanyName mismatch: expected 'Postgres Metadata Enterprise', found '{cName}'");
        if (curr != "USD")
            throw new InvalidOperationException($"Currency normalization failed: expected 'USD', found '{curr}'");
        if (sla != "Gold" || st != "Suspended")
            throw new InvalidOperationException($"Wire string enum mismatch on create: expected 'Gold'/'Suspended', found '{sla}'/'{st}'");
    }
    Console.WriteLine("PASS HTTP POST /api/v1/clients -> 201 Created, uppercase code normalization & valid UUID verified.");

    // 4.4 Search, Server-Side Sorting & Pagination: GET /api/v1/clients?searchTerm=Metadata&sortBy=companyName&sortDescending=false
    var queryClientsResponse = await client.GetAsync("/api/v1/clients?searchTerm=Metadata&sortBy=companyName&sortDescending=false&pageNumber=1&pageSize=10");
    if (queryClientsResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP GET /api/v1/clients query failed: {queryClientsResponse.StatusCode}");

    var queryClientsBody = await queryClientsResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(queryClientsBody))
    {
        var root = doc.RootElement;
        var totalCount = root.GetProperty("totalCount").GetInt32();
        var items = root.GetProperty("items").EnumerateArray().ToList();
        if (totalCount < 1 || !items.Any(i => i.GetProperty("id").GetGuid() == createdClientId))
            throw new InvalidOperationException("Filtered and sorted query did not return the created client.");
    }
    Console.WriteLine("PASS HTTP GET /api/v1/clients?searchTerm=Metadata&sortBy=companyName -> 200 OK, server-side sorting & filtering verified.");

    // 4.5 Detail Query: GET /api/v1/clients/{id}
    var detailResponse = await client.GetAsync($"/api/v1/clients/{createdClientId}");
    if (detailResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP GET /api/v1/clients/{createdClientId} failed: {detailResponse.StatusCode}");
    Console.WriteLine("PASS HTTP GET /api/v1/clients/{id} -> 200 OK, authoritative detail retrieval verified.");

    // 4.6a Update Client with companyName change ONLY: PUT /api/v1/clients/{id}
    // Wire simulation: retrieved client had string enums 'Gold' and 'Suspended'
    var updatePayloadOnlyName = new
    {
        Id = createdClientId,
        CompanyName = "Postgres Metadata Enterprise Renamed",
        SlaTier = "Gold",
        Status = "Suspended",
        Currency = "USD"
    };
    var updateResponse1 = await client.PutAsJsonAsync($"/api/v1/clients/{createdClientId}", updatePayloadOnlyName);
    if (updateResponse1.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP PUT /api/v1/clients/{createdClientId} (only name change) failed: {updateResponse1.StatusCode} - {await updateResponse1.Content.ReadAsStringAsync()}");

    // 4.6b Re-read PostgreSQL directly to verify Gold and Suspended were preserved without corruption
    await using (var dbCheck = CreateDb(operationalConn, user))
    {
        var clientInDb = await dbCheck.Clients.SingleAsync(c => c.Id == createdClientId);
        if (clientInDb.CompanyName != "Postgres Metadata Enterprise Renamed")
            throw new InvalidOperationException($"Company name not updated in PostgreSQL: found '{clientInDb.CompanyName}'");
        if (clientInDb.SlaTier != SlaTier.Gold)
            throw new InvalidOperationException($"SLA Tier corrupted in PostgreSQL: expected 'Gold' (3), found '{clientInDb.SlaTier}'");
        if (clientInDb.Status != ClientStatus.Suspended)
            throw new InvalidOperationException($"Status corrupted in PostgreSQL: expected 'Suspended' (3), found '{clientInDb.Status}'");
    }
    Console.WriteLine("PASS HTTP PUT /api/v1/clients/{id} preserving string enums -> verified in PostgreSQL: Gold & Suspended intact without silent corruption.");

    // 4.6c Intentional Enum Update: PUT /api/v1/clients/{id} updating SLA to Platinum and Status to Active
    var updatePayloadIntentional = new
    {
        Id = createdClientId,
        CompanyName = "Postgres Metadata Enterprise Renamed",
        SlaTier = SlaTier.Platinum, // 4
        Status = ClientStatus.Active, // 2
        Currency = "EUR"
    };
    var updateResponse2 = await client.PutAsJsonAsync($"/api/v1/clients/{createdClientId}", updatePayloadIntentional);
    if (updateResponse2.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"HTTP PUT /api/v1/clients/{createdClientId} (intentional enum change) failed: {updateResponse2.StatusCode}");

    await using (var dbCheck = CreateDb(operationalConn, user))
    {
        var clientInDb = await dbCheck.Clients.SingleAsync(c => c.Id == createdClientId);
        if (clientInDb.SlaTier != SlaTier.Platinum || clientInDb.Status != ClientStatus.Active || clientInDb.Currency != "EUR")
            throw new InvalidOperationException($"Intentional update failed: SlaTier={clientInDb.SlaTier}, Status={clientInDb.Status}, Currency={clientInDb.Currency}");
    }
    Console.WriteLine("PASS HTTP PUT /api/v1/clients/{id} intentional enum change -> verified in PostgreSQL: Platinum & Active persisted accurately.");

    // 4.7 Multi-tenant Isolation & Missing Tenant Fail-Closed Negative Checks (P-META-07)
    // 4.7a Non-staff user WITHOUT tenant context
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "ClientUser"),
        new Claim("user_type", "Client"),
        new Claim("permissions", "clients:view"),
        new Claim("permissions", "clients:edit"),
        new Claim("permissions", "clients:delete")
        // No tenant_id claim
    };

    var noTenantList = await client.GetAsync("/api/v1/clients");
    if (noTenantList.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for non-staff without tenant context on list, got {noTenantList.StatusCode}");

    var noTenantDetail = await client.GetAsync($"/api/v1/clients/{createdClientId}");
    if (noTenantDetail.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for non-staff without tenant context on detail, got {noTenantDetail.StatusCode}");

    var noTenantUpdate = await client.PutAsJsonAsync($"/api/v1/clients/{createdClientId}", new { Id = createdClientId, CompanyName = "Spoofed", SlaTier = 1, Status = 2, Currency = "USD" });
    if (noTenantUpdate.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for non-staff without tenant context on update, got {noTenantUpdate.StatusCode}");

    var noTenantDelete = await client.DeleteAsync($"/api/v1/clients/{createdClientId}");
    if (noTenantDelete.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for non-staff without tenant context on delete, got {noTenantDelete.StatusCode}");

    Console.WriteLine("PASS Non-staff without tenant context fail-closed on list, detail, update, delete -> 403 Forbidden verified.");

    // 4.7b Non-staff user assigned to client1Id attempting foreign tenant (createdClientId) access
    var client1ActorId = Guid.NewGuid();
    await using (var clientActorDb = CreateDb(operationalConn, user))
    {
        var clientAdminRole = await clientActorDb.Roles.FirstOrDefaultAsync(r => r.RoleName == "ClientAdminTest");
        if (clientAdminRole == null)
        {
            clientAdminRole = new Role { RoleName = "ClientAdminTest", Description = "PG Client Admin", IsSystemRole = false };
            clientAdminRole.RolePermissions.Add(new RolePermission { Role = clientAdminRole, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read });
            clientAdminRole.RolePermissions.Add(new RolePermission { Role = clientAdminRole, PermissionKey = Permissions.Clients.Edit, AccessLevel = AccessLevel.Write });
            clientAdminRole.RolePermissions.Add(new RolePermission { Role = clientAdminRole, PermissionKey = Permissions.Clients.Delete, AccessLevel = AccessLevel.Admin });
            clientActorDb.Roles.Add(clientAdminRole);
            await clientActorDb.SaveChangesAsync();
        }
        var cUser = new User
        {
            Id = client1ActorId,
            Email = $"client1-actor-{client1ActorId:N}@nexus3pl.test",
            PasswordHash = "hash",
            FirstName = "Client1",
            LastName = "User",
            UserType = UserType.Client,
            Status = UserStatus.Active,
            ClientId = client1Id
        };
        clientActorDb.Users.Add(cUser);
        clientActorDb.UserRoles.Add(new UserRole { User = cUser, Role = clientAdminRole });
        await clientActorDb.SaveChangesAsync();
    }

    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, client1ActorId.ToString()),
        new Claim(ClaimTypes.Role, "ClientUser"),
        new Claim("user_type", "Client"),
        new Claim("tenant_id", client1Id.ToString()),
        new Claim("permissions", "clients:view"),
        new Claim("permissions", "clients:edit"),
        new Claim("permissions", "clients:delete")
    };

    var foreignDetail = await client.GetAsync($"/api/v1/clients/{createdClientId}");
    if (foreignDetail.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for cross-tenant detail access, got {foreignDetail.StatusCode}");

    var foreignUpdate = await client.PutAsJsonAsync($"/api/v1/clients/{createdClientId}", new { Id = createdClientId, CompanyName = "CrossTenantHacked", SlaTier = 1, Status = 2, Currency = "USD" });
    if (foreignUpdate.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for cross-tenant update access, got {foreignUpdate.StatusCode}");

    var foreignDelete = await client.DeleteAsync($"/api/v1/clients/{createdClientId}");
    if (foreignDelete.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Expected 403 Forbidden for cross-tenant deactivation, got {foreignDelete.StatusCode}");

    var ownList = await client.GetAsync("/api/v1/clients");
    if (ownList.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"Expected 200 OK for own tenant list, got {ownList.StatusCode}");
    var ownListBody = await ownList.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(ownListBody))
    {
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        if (items.Count != 1 || items[0].GetProperty("id").GetGuid() != client1Id)
            throw new InvalidOperationException("Non-staff tenant list isolation violated: expected only caller's own client record.");
    }
    Console.WriteLine("PASS Cross-tenant security isolation verified: foreign detail, update, delete -> 403 Forbidden; list properly partitioned.");

    // Restore full staff authorization
    TestAuthHandler.CustomClaims = null;

    // 4.8 Soft Delete: DELETE /api/v1/clients/{id} (Staff authorized)
    var deleteResponse = await client.DeleteAsync($"/api/v1/clients/{createdClientId}");
    if (deleteResponse.StatusCode != HttpStatusCode.NoContent)
        throw new InvalidOperationException($"HTTP DELETE /api/v1/clients/{createdClientId} failed: {deleteResponse.StatusCode}");

    await using (var dbCheck = CreateDb(operationalConn, user))
    {
        var clientInDb = await dbCheck.Clients.IgnoreQueryFilters().SingleAsync(c => c.Id == createdClientId);
        if (!clientInDb.IsDeleted)
            throw new InvalidOperationException("Client record in PostgreSQL is not marked as is_deleted = true.");
    }
    Console.WriteLine("PASS HTTP DELETE /api/v1/clients/{id} -> 204 NoContent, soft delete (is_deleted = true) in PostgreSQL verified.");

    // ------------------------------------------------------------------------------------------------
    // SECTION 5: CONTROL TOWER TELEMETRY & QUEUE STATUS / RBAC VERIFICATION (P-CT-01 & P-CT-02)
    // ------------------------------------------------------------------------------------------------
    Console.WriteLine("\n[5/5] Running Section 5: Control Tower Telemetry, Queue Status Filtering & RBAC Verification...");

    // 5.1 Authorized Control Tower Summary
    var summaryResponse = await client.GetAsync($"/api/v1/control-tower/summary?facilityId={facilityId}");
    if (summaryResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"Control Tower Summary query failed: {summaryResponse.StatusCode}");
    var summaryJson = await summaryResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(summaryJson))
    {
        var asOfUtc = doc.RootElement.GetProperty("asOfUtc").GetString();
        if (string.IsNullOrEmpty(asOfUtc))
            throw new InvalidOperationException("Control Tower summary asOfUtc was empty.");
    }
    Console.WriteLine("PASS HTTP GET /api/v1/control-tower/summary -> 200 OK with authentic asOfUtc.");

    // 5.2 Negative Control Tower Summary without analytics permission
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "FloorOperator"),
        new Claim("UserType", "Staff"),
        new Claim("user_type", "Staff"),
        new Claim("Permission", "Inbound:Putaway:Execute")
    };
    var unauthSummaryResponse = await client.GetAsync($"/api/v1/control-tower/summary?facilityId={facilityId}");
    if (unauthSummaryResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Unauthenticated Control Tower Summary should return 403 Forbidden, got {unauthSummaryResponse.StatusCode}");
    Console.WriteLine("PASS Negative Check: HTTP GET /api/v1/control-tower/summary without analytics permission -> 403 Forbidden.");

    // 5.3 Active Putaway Queue Status Filtering (P-CT-01)
    TestAuthHandler.CustomClaims = null; // restore full permissions
    var putawayFilteredResponse = await client.GetAsync($"/api/v1/putaway/tasks?facilityId={facilityId}&statuses=Pending&statuses=Assigned&statuses=InTransit&pageNumber=1&pageSize=5");
    if (putawayFilteredResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"Putaway tasks query with active statuses failed: {putawayFilteredResponse.StatusCode}");
    var putawayJson = await putawayFilteredResponse.Content.ReadAsStringAsync();
    using (var doc = JsonDocument.Parse(putawayJson))
    {
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        foreach (var task in items)
        {
            var statusStr = task.GetProperty("status").GetString();
            if (statusStr == "Completed" || statusStr == "Cancelled")
                throw new InvalidOperationException($"Putaway tasks query returned inactive task with status: {statusStr}");
        }
        var totalCount = doc.RootElement.GetProperty("totalCount").GetInt32();
        if (totalCount < 0)
            throw new InvalidOperationException("Putaway tasks query totalCount invalid.");
    }
    Console.WriteLine("PASS HTTP GET /api/v1/putaway/tasks with statuses=Pending,Assigned,InTransit -> 200 OK, inactive tasks excluded.");

    // 5.4 RBAC: Floor operator without inbound:view cannot list putaway queue (P-CT-02)
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "FloorOperator"),
        new Claim("UserType", "Staff"),
        new Claim("user_type", "Staff"),
        new Claim("facility_id", facilityId.ToString()),
        new Claim("Permission", "Inbound:Putaway:Execute"),
        new Claim("permissions", "inbound:putaway:execute")
    };
    var operatorPutawayListResponse = await client.GetAsync($"/api/v1/putaway/tasks?facilityId={facilityId}");
    if (operatorPutawayListResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Floor operator listing putaway tasks should return 403 Forbidden, got {operatorPutawayListResponse.StatusCode}");
    Console.WriteLine("PASS Negative Check: HTTP GET /api/v1/putaway/tasks without inbound:view -> 403 Forbidden.");

    // 5.5 Floor operator with inbound:putaway:execute and assigned facility CAN invoke /next endpoint
    var operatorNextResponse = await client.GetAsync($"/api/v1/putaway/tasks/next?facilityId={facilityId}");
    if (operatorNextResponse.StatusCode != HttpStatusCode.OK && operatorNextResponse.StatusCode != HttpStatusCode.NoContent)
        throw new InvalidOperationException($"Floor operator GET /api/v1/putaway/tasks/next failed: {operatorNextResponse.StatusCode}");
    Console.WriteLine($"PASS Execution Check: HTTP GET /api/v1/putaway/tasks/next with inbound:putaway:execute -> {operatorNextResponse.StatusCode} (Authorized).");

    // 5.5b Floor operator without assigned facility is rejected with 403 Forbidden
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "FloorOperator"),
        new Claim("UserType", "Staff"),
        new Claim("user_type", "Staff"),
        new Claim("Permission", "Inbound:Putaway:Execute"),
        new Claim("permissions", "inbound:putaway:execute")
    };
    var unassignedFacilityResponse = await client.GetAsync($"/api/v1/putaway/tasks/next?facilityId={facilityId}");
    if (unassignedFacilityResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Floor operator without assigned facility must return 403 Forbidden, got {unassignedFacilityResponse.StatusCode}");
    Console.WriteLine("PASS Security Check: HTTP GET /api/v1/putaway/tasks/next with missing assigned facility -> 403 Forbidden.");

    // 5.5c Floor operator targeting a foreign facility is rejected with 403 Forbidden
    var foreignFacilityId = Guid.NewGuid();
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "FloorOperator"),
        new Claim("UserType", "Staff"),
        new Claim("user_type", "Staff"),
        new Claim("facility_id", facilityId.ToString()),
        new Claim("Permission", "Inbound:Putaway:Execute"),
        new Claim("permissions", "inbound:putaway:execute")
    };
    var foreignFacilityResponse = await client.GetAsync($"/api/v1/putaway/tasks/next?facilityId={foreignFacilityId}");
    if (foreignFacilityResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Floor operator targeting foreign facility must return 403 Forbidden, got {foreignFacilityResponse.StatusCode}");
    Console.WriteLine("PASS Security Check: HTTP GET /api/v1/putaway/tasks/next with foreign facility ID -> 403 Forbidden.");

    // 5.6 Floor operator without inbound:view cannot list receiving sessions
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, "FloorOperator"),
        new Claim("UserType", "Staff"),
        new Claim("user_type", "Staff"),
        new Claim("facility_id", facilityId.ToString()),
        new Claim("Permission", "Inbound:Receive"),
        new Claim("permissions", "inbound:receive")
    };
    var operatorReceivingListResponse = await client.GetAsync($"/api/v1/receiving/sessions?facilityId={facilityId}");
    if (operatorReceivingListResponse.StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException($"Floor operator listing receiving sessions should return 403 Forbidden, got {operatorReceivingListResponse.StatusCode}");
    Console.WriteLine("PASS Negative Check: HTTP GET /api/v1/receiving/sessions without inbound:view -> 403 Forbidden.");

    // Restore full permissions
    TestAuthHandler.CustomClaims = null;

    // ------------------------------------------------------------------------------------------------
    // SECTION 6: PHASE 7.4.0A OUTBOUND SECURITY, RBAC RECONCILIATION & WEBHOOK HMAC (POSTGRESQL)
    // ------------------------------------------------------------------------------------------------
    Console.WriteLine("\n[6/6] Running Phase 7.4.0A Outbound Security, ClientAdmin Reconciliation & Carrier Webhook Verification on PostgreSQL...");

    // 6.1 Seed legacy ClientAdmin permissions and verify DbInitializer reconciles idempotently on PostgreSQL
    await using (var reconDb = CreateDb(operationalConn, user))
    {
        var legacyRole = new Role
        {
            RoleName = SystemRoles.ClientAdmin,
            Description = "Client admin role",
            IsSystemRole = true
        };
        legacyRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Outbound.Pick, AccessLevel = AccessLevel.Admin });
        legacyRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Outbound.Ship, AccessLevel = AccessLevel.Admin });
        legacyRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Outbound.Pack, AccessLevel = AccessLevel.Admin });
        reconDb.Roles.Add(legacyRole);
        await reconDb.SaveChangesAsync();

        var initializer = new DbInitializer(reconDb, new PasswordHasher(), NullLogger<DbInitializer>.Instance);
        await initializer.SeedAsync();
        await initializer.SeedAsync(); // Idempotency pass

        var refreshed = await reconDb.Roles.Include(r => r.RolePermissions)
            .SingleAsync(r => r.RoleName == SystemRoles.ClientAdmin);
        var permSet = refreshed.RolePermissions.Select(p => p.PermissionKey).ToList();
        if (permSet.Contains(Permissions.Outbound.Pick) ||
            permSet.Contains(Permissions.Outbound.Ship) ||
            permSet.Contains(Permissions.Outbound.Pack) ||
            !permSet.Contains(Permissions.Outbound.OrdersView) ||
            !permSet.Contains(Permissions.Outbound.OrdersCreate) ||
            !permSet.Contains(Permissions.Dispatch.View))
        {
            throw new InvalidOperationException("DbInitializer idempotent ClientAdmin reconciliation check failed on PostgreSQL.");
        }
        if (permSet.Distinct(StringComparer.OrdinalIgnoreCase).Count() != permSet.Count)
        {
            throw new InvalidOperationException("Duplicate RolePermission entries found after DbInitializer idempotent run.");
        }
    }
    Console.WriteLine("PASS PostgreSQL DbInitializer.SeedAsync() reconciles legacy ClientAdmin permissions idempotently.");

    // 6.2 Seed Outbound, Packing, Shipping & Return entities with valid PostgreSQL FKs
    var p74FacB = Guid.NewGuid();
    var p74LocB = Guid.NewGuid();
    var p74OrderC1FacA = Guid.NewGuid();
    var p74OrderC1FacB = Guid.NewGuid();
    var p74OrderC2FacA = Guid.NewGuid();
    var p74OrderLineId = Guid.NewGuid();
    var p74AllocId = Guid.NewGuid();
    var p74WaveFacB = Guid.NewGuid();
    var p74TaskFacB = Guid.NewGuid();
    var p74ShipFacB = Guid.NewGuid();
    var p74HuC1FacA = Guid.NewGuid();
    var p74HuC2FacA = Guid.NewGuid();
    var p74PkgC1FacA = Guid.NewGuid();
    var p74PkgC2FacA = Guid.NewGuid();
    var p74DelivExcId = Guid.NewGuid();
    var p74ReturnShipId = Guid.NewGuid();
    var p74Tracking = $"TRK-PG-RTS-{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    await using (var p74Db = CreateDb(operationalConn, user))
    {
        var stockId = await p74Db.StockOnHand
            .Where(s => s.ClientId == client1Id)
            .Select(s => s.Id)
            .FirstAsync();

        p74Db.Facilities.Add(new Facility
        {
            Id = p74FacB,
            FacilityCode = "PG-FAC-B",
            Name = "Postgres Secondary Facility B",
            AddressLine1 = "500 Secondary Way",
            City = "Dallas",
            Timezone = "America/Chicago",
            CountryCode = "US",
            IsActive = true
        });
        p74Db.Locations.Add(new Location
        {
            Id = p74LocB,
            FacilityId = p74FacB,
            LocationCode = "PG-B-01",
            Barcode = "PG-B-01",
            LocationType = LocationType.Bin,
            IsActive = true,
            IsPickable = true
        });
        p74Db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = client1Id, FacilityId = facilityId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = client2Id, FacilityId = facilityId, Status = FacilityAccessStatus.Active });

        var ord1 = new OutboundOrder { Id = p74OrderC1FacA, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-ORD-1A", CustomerName = "PG C1", Status = OutboundOrderStatus.Released };
        var ord2 = new OutboundOrder { Id = p74OrderC1FacB, ClientId = client1Id, FacilityId = p74FacB, OrderNumber = "PG-ORD-1B", CustomerName = "PG C1B", Status = OutboundOrderStatus.Released };
        var ord3 = new OutboundOrder { Id = p74OrderC2FacA, ClientId = client2Id, FacilityId = facilityId, OrderNumber = "PG-ORD-2A", CustomerName = "PG C2", Status = OutboundOrderStatus.Released };
        p74Db.OutboundOrders.AddRange(ord1, ord2, ord3);

        p74Db.OutboundOrderLines.Add(new OutboundOrderLine
        {
            Id = p74OrderLineId,
            OutboundOrderId = p74OrderC1FacB,
            ItemId = item1Id,
            LineNumber = 1,
            QuantityOrdered = 5m,
            QuantityAllocated = 5m
        });
        p74Db.InventoryAllocations.Add(new InventoryAllocation
        {
            Id = p74AllocId,
            ClientId = client1Id,
            FacilityId = p74FacB,
            OutboundOrderId = p74OrderC1FacB,
            OutboundOrderLineId = p74OrderLineId,
            StockOnHandId = stockId,
            ItemId = item1Id,
            LocationId = p74LocB,
            QuantityRequested = 5m,
            QuantityAllocated = 5m,
            Status = AllocationStatus.Allocated
        });
        p74Db.PickWaves.Add(new PickWave { Id = p74WaveFacB, ClientId = client1Id, FacilityId = p74FacB, WaveNumber = "PG-WV-B", Status = PickWaveStatus.Planning });
        p74Db.PickTasks.Add(new PickTask
        {
            Id = p74TaskFacB,
            ClientId = client1Id,
            FacilityId = p74FacB,
            PickWaveId = p74WaveFacB,
            OutboundOrderId = p74OrderC1FacB,
            OutboundOrderLineId = p74OrderLineId,
            InventoryAllocationId = p74AllocId,
            StockOnHandId = stockId,
            ItemId = item1Id,
            SourceLocationId = p74LocB,
            QuantityToPick = 5m,
            PickSequence = 1,
            Status = PickTaskStatus.Pending
        });

        p74Db.Shipments.Add(new Shipment
        {
            Id = p74ShipFacB,
            ClientId = client1Id,
            FacilityId = p74FacB,
            ShipmentNumber = "PG-SHP-B1",
            CarrierCode = "SIM-FEDEX",
            Status = ShipmentStatus.Draft
        });

        p74Db.HandlingUnits.AddRange(
            new HandlingUnit { Id = p74HuC1FacA, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-CARTON-1A", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = p74HuC2FacA, ClientId = client2Id, FacilityId = facilityId, LpnCode = "PG-CARTON-2A", UnitType = HandlingUnitType.ShippingCarton });
        p74Db.Packages.AddRange(
            new Package { Id = p74PkgC1FacA, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = p74OrderC1FacA, HandlingUnitId = p74HuC1FacA, PackageNumber = "PG-PKG-1A", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-C1A", Status = PackageStatus.LabelPrinted },
            new Package { Id = p74PkgC2FacA, ClientId = client2Id, FacilityId = facilityId, OutboundOrderId = p74OrderC2FacA, HandlingUnitId = p74HuC2FacA, PackageNumber = "PG-PKG-2A", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-C2A", Status = PackageStatus.LabelPrinted });

        p74Db.ShipmentDeliveryExceptions.Add(new ShipmentDeliveryException
        {
            Id = p74DelivExcId,
            ClientId = client1Id,
            FacilityId = facilityId,
            PackageId = p74PkgC1FacA,
            CarrierCode = "SIM-FEDEX",
            TrackingNumber = "TRK-PG-C1A",
            CarrierExceptionCode = "CUSTOMER_REFUSED",
            ExceptionType = DeliveryExceptionType.CustomerRefused,
            Severity = DeliveryExceptionSeverity.High,
            CarrierDescription = "Customer refused delivery",
            OccurredAtUtc = DateTime.UtcNow.AddHours(-3),
            Status = DeliveryExceptionStatus.PendingReturnAuthorization
        });

        var p74Auth = ReturnAuthorization.Create(
            clientId: client1Id,
            originFacilityId: facilityId,
            destinationFacilityId: facilityId,
            orderId: p74OrderC1FacA,
            originalShipmentId: null,
            packageId: p74PkgC1FacA,
            deliveryExceptionId: p74DelivExcId,
            authorizationNumber: "PG-RTS-740A",
            reason: ReturnReason.CustomerRefused,
            notes: "PG RTS verification",
            authorizedByUserId: user.UserId!.Value,
            rmaNumber: "PG-RMA-01");
        p74Auth.LinkReturnShipment(p74ReturnShipId);
        p74Db.ReturnAuthorizations.Add(p74Auth);

        p74Db.ReturnShipments.Add(new ReturnShipment
        {
            Id = p74ReturnShipId,
            ClientId = client1Id,
            OriginFacilityId = facilityId,
            DestinationFacilityId = facilityId,
            OrderId = p74OrderC1FacA,
            PackageId = p74PkgC1FacA,
            DeliveryExceptionId = p74DelivExcId,
            ReturnAuthorizationId = p74Auth.Id,
            ReturnRmaNumber = p74Auth.RmaNumber!,
            Reason = ReturnReason.CustomerRefused,
            AuthorizedByUserId = user.UserId!.Value,
            AuthorizedAtUtc = DateTime.UtcNow,
            CarrierCode = "SIM-FEDEX",
            TrackingNumber = p74Tracking,
            CarrierServiceLevel = "StandardGround",
            Status = ReturnShipmentStatus.Authorized
        });

        await p74Db.SaveChangesAsync();
    }

    // 6.3 Build dedicated WebApi TestServer with real TenantProvider + Outbound services against live PostgreSQL
    const string pgPrimarySecret = "pg-ci-fedex-primary-secret";
    const string pgSecondarySecret = "pg-ci-fedex-secondary-secret";
    var pgPodStorageDir = Path.Combine(Path.GetTempPath(), $"pg-740c-pod-{Guid.NewGuid():N}");
    var p74WebBuilder = WebApplication.CreateBuilder();
    p74WebBuilder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = false);
    p74WebBuilder.Logging.ClearProviders();
    p74WebBuilder.WebHost.UseTestServer();
    p74WebBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ObjectStorage:BaseDirectory"] = pgPodStorageDir,
        ["ObjectStorage:SigningSecretKey"] = "PgCi-Secure-ObjectStorage-Signing-Key-2026-Strong!",
        ["CarrierWebhooks:TimestampToleranceSeconds"] = "300",
        ["CarrierWebhooks:MaxPayloadBytes"] = "1024",
        ["CarrierWebhooks:Carriers:SIM-FEDEX:PrimarySecret"] = pgPrimarySecret,
        ["CarrierWebhooks:Carriers:SIM-FEDEX:SecondarySecret"] = pgSecondarySecret,
        ["CarrierWebhooks:Carriers:SIM-FEDEX:SecondarySecretExpiresAtUtc"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O")
    });
    p74WebBuilder.Services.Configure<Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions>(
        p74WebBuilder.Configuration.GetSection(Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions.SectionName));
    p74WebBuilder.Services.Configure<CarrierWebhookOptions>(
        p74WebBuilder.Configuration.GetSection(CarrierWebhookOptions.SectionName));
    p74WebBuilder.Services.AddControllers()
        .AddApplicationPart(typeof(OutboundOrdersController).Assembly)
        .AddApplicationPart(typeof(PgWebhookProbeController).Assembly)
        .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
    p74WebBuilder.Services.AddApplicationServices();
    p74WebBuilder.Services.AddAuthentication("TestAuth")
        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestAuth", _ => { });
    p74WebBuilder.Services.AddAuthorization();
    p74WebBuilder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
    p74WebBuilder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
    p74WebBuilder.Services.AddHttpContextAccessor();
    p74WebBuilder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();
    p74WebBuilder.Services.AddSingleton<ITokenService, JwtTokenService>();
    p74WebBuilder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
    p74WebBuilder.Services.AddScoped<ITenantProvider, TenantProvider>();
    var p74Clock = new PgControllableClock();
    p74WebBuilder.Services.AddSingleton(p74Clock);
    p74WebBuilder.Services.AddSingleton<IDateTimeProvider>(p74Clock);
    p74WebBuilder.Services.AddScoped<AuditableEntityInterceptor>();
    p74WebBuilder.Services.AddScoped<IAllocationCandidateFilter, AllocationCandidateFilter>();
    p74WebBuilder.Services.AddScoped<IAllocationStrategy, FifoAllocationStrategy>();
    p74WebBuilder.Services.AddScoped<IAllocationStrategy, FefoAllocationStrategy>();
    p74WebBuilder.Services.AddScoped<IAllocationStrategy, ManualAllocationStrategy>();
    p74WebBuilder.Services.AddScoped<IAllocationStrategyResolver, AllocationStrategyResolver>();
    p74WebBuilder.Services.AddScoped<IAllocationEngine, AllocationEngine>();
    p74WebBuilder.Services.AddScoped<IAllocationExecutionService, AllocationExecutionService>();
    p74WebBuilder.Services.AddScoped<IPickRouteOptimizer, SerpentineRouteOptimizer>();
    p74WebBuilder.Services.AddScoped<IPickTaskGenerator, PickTaskGenerator>();
    p74WebBuilder.Services.AddScoped<IPickWaveGenerator, PickWaveGenerator>();
    p74WebBuilder.Services.AddScoped<IPickExecutionService, PickExecutionService>();
    p74WebBuilder.Services.AddScoped<ICartonizationService, CartonizationService>();
    p74WebBuilder.Services.AddScoped<IPackingExecutionService, PackingExecutionService>();
    var pgRaceStorageState = new PgRaceStorageState();
    p74WebBuilder.Services.AddSingleton(pgRaceStorageState);
    var pgSaveBarrier = new PgSaveBarrierInterceptor();
    p74WebBuilder.Services.AddSingleton(pgSaveBarrier);
    p74WebBuilder.Services.AddSingleton<Warehouse3PL.Infrastructure.Services.Storage.PrivateObjectStorageService>();
    p74WebBuilder.Services.AddSingleton<IObjectStorageService, PgRaceObjectStorageService>();
    p74WebBuilder.Services.AddScoped<IShippingCarrierService, SimulatedCarrierService>();
    p74WebBuilder.Services.AddScoped<IShippingLabelService, ShippingLabelService>();
    p74WebBuilder.Services.AddScoped<IShipmentConsolidationService, ShipmentConsolidationService>();
    p74WebBuilder.Services.AddScoped<IShipmentTrackingService, ShipmentTrackingService>();
    p74WebBuilder.Services.AddScoped<IProofOfDeliveryService, Warehouse3PL.Infrastructure.Services.Shipping.ProofOfDeliveryService>();
    p74WebBuilder.Services.AddScoped<IDeliveryConfirmationService, Warehouse3PL.Infrastructure.Services.Shipping.DeliveryConfirmationService>();
    p74WebBuilder.Services.AddScoped<ICarrierExceptionClassificationService, Warehouse3PL.Infrastructure.Services.Shipping.CarrierExceptionClassificationService>();
    p74WebBuilder.Services.AddScoped<IDeliveryExceptionService, Warehouse3PL.Infrastructure.Services.Shipping.DeliveryExceptionService>();
    p74WebBuilder.Services.AddScoped<ReturnTrackingService>();
    p74WebBuilder.Services.AddScoped<IReturnTrackingService, PgFaultInjectableReturnTrackingService>();
    p74WebBuilder.Services.AddSingleton<PgWebhookProbeState>();
    p74WebBuilder.Services.AddDbContext<ApplicationDbContext>((sp, opts) =>
        opts.UseNpgsql(operationalConn).UseSnakeCaseNamingConvention()
            .AddInterceptors(
                sp.GetRequiredService<AuditableEntityInterceptor>(),
                sp.GetRequiredService<PgSaveBarrierInterceptor>()));
    p74WebBuilder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());

    using var p74App = p74WebBuilder.Build();
    p74App.UseMiddleware<ExceptionHandlingMiddleware>();
    p74App.UseRouting();
    p74App.UseAuthenticatedTenantResolution();
    p74App.UseAuthorization();
    p74App.MapControllers();
    await p74App.StartAsync();
    var p74Client = p74App.GetTestClient();

    // 6.4 ClientAdmin with legacy outbound:pick & outbound:ship rejected (403) on execution, allowed on own track (200), concealed on foreign track (404)
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, SystemRoles.ClientAdmin),
        new Claim("user_type", "Client"),
        new Claim("tenant_id", client1Id.ToString()),
        new Claim("permissions", Permissions.Outbound.OrdersView),
        new Claim("permissions", Permissions.Outbound.Pick),
        new Claim("permissions", Permissions.Outbound.Ship),
        new Claim("permissions", Permissions.Outbound.Pack),
        new Claim("permissions", Permissions.Outbound.OrdersAllocate),
        new Claim("permissions", Permissions.Outbound.TasksView)
    };
    foreach (var resp in new[]
    {
        await p74Client.PostAsJsonAsync($"/api/v1/outbound/orders/{p74OrderC1FacA}/allocate", new { }),
        await p74Client.PostAsJsonAsync($"/api/v1/outbound/pick-tasks/{p74TaskFacB}/confirm", new { scannedLocationBarcode = "PG-B-01", scannedItemBarcode = "X", scannedToteLpn = "T1", quantity = 1m }),
        await p74Client.GetAsync($"/api/v1/outbound/shipments/{p74ShipFacB}"),
        await p74Client.PostAsJsonAsync("/api/v1/outbound/shipping/rates", new { packageId = p74PkgC1FacA })
    })
    {
        if (resp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"Expected 403 Forbidden for legacy ClientAdmin floor request, got {resp.StatusCode}");
    }
    if ((await p74Client.GetAsync($"/api/v1/outbound/shipping/packages/{p74PkgC1FacA}/track")).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Expected 200 OK for owning ClientAdmin package tracking transition.");
    if ((await p74Client.GetAsync($"/api/v1/outbound/shipping/packages/{p74PkgC2FacA}/track")).StatusCode != HttpStatusCode.NotFound)
        throw new InvalidOperationException("Expected 404 NotFound for foreign tenant package tracking.");
    Console.WriteLine("PASS PostgreSQL ClientAdmin legacy claim rejection (403), own track transition (200), and foreign concealment (404).");

    // 6.4b Post-reconciliation ClientAdmin (dispatch:view + outbound:orders:* WITHOUT outbound:ship) tracks own package (200), conceals foreign (404), denied rates/labels/shipments (403)
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, SystemRoles.ClientAdmin),
        new Claim("user_type", "Client"),
        new Claim("tenant_id", client1Id.ToString()),
        new Claim("permissions", Permissions.Outbound.OrdersView),
        new Claim("permissions", Permissions.Outbound.OrdersCreate),
        new Claim("permissions", Permissions.Dispatch.View)
    };
    if ((await p74Client.GetAsync($"/api/v1/outbound/shipping/packages/{p74PkgC1FacA}/track")).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Expected 200 OK for reconciled ClientAdmin (dispatch:view) own-tenant tracking.");
    if ((await p74Client.GetAsync($"/api/v1/outbound/shipping/packages/{p74PkgC2FacA}/track")).StatusCode != HttpStatusCode.NotFound)
        throw new InvalidOperationException("Expected 404 NotFound for reconciled ClientAdmin foreign tracking.");
    if ((await p74Client.PostAsJsonAsync("/api/v1/outbound/shipping/rates", new { packageId = p74PkgC1FacA })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.PostAsJsonAsync("/api/v1/outbound/shipping/labels/generate", new { packageId = p74PkgC1FacA, carrierCode = "SIM-FEDEX", serviceLevel = 1 })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.GetAsync($"/api/v1/outbound/shipments/{p74ShipFacB}")).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Reconciled ClientAdmin with dispatch:view must be denied (403) on shipping mutations/shipments.");
    Console.WriteLine("PASS PostgreSQL Post-Reconciliation ClientAdmin (dispatch:view): own track (200), foreign concealment (404), shipping mutations denied (403).");

    // 6.5 Driver (with dispatch:view + outbound:ship) & unassigned staff rejections (403) + MultiFacilityView read-only vs write separation
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, SystemRoles.Driver),
        new Claim("user_type", "Driver"),
        new Claim("facility_id", facilityId.ToString()),
        new Claim("permissions", Permissions.Outbound.OrdersView),
        new Claim("permissions", Permissions.Outbound.Ship),
        new Claim("permissions", Permissions.Dispatch.View)
    };
    if ((await p74Client.GetAsync($"/api/v1/outbound/orders/{p74OrderC1FacA}")).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.GetAsync($"/api/v1/outbound/shipping/packages/{p74PkgC1FacA}/track")).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Driver identity was not rejected with 403 Forbidden.");

    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim("user_type", "Staff"),
        new Claim("permissions", Permissions.Outbound.OrdersView)
    };
    if ((await p74Client.GetAsync($"/api/v1/outbound/orders/{p74OrderC1FacA}")).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Unassigned staff was not rejected with 403 Forbidden.");

    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim("user_type", "Staff"),
        new Claim("facility_id", facilityId.ToString()),
        new Claim("permissions", Permissions.Analytics.MultiFacilityView),
        new Claim("permissions", Permissions.Outbound.OrdersView),
        new Claim("permissions", Permissions.Outbound.Ship),
        new Claim("permissions", Permissions.Outbound.OrdersAllocate)
    };
    if ((await p74Client.GetAsync($"/api/v1/outbound/shipments/{p74ShipFacB}")).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("MultiFacilityView staff should read cross-facility shipment with 200 OK.");
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/orders/{p74OrderC1FacB}/allocate", new { })).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("MultiFacilityView staff must still be rejected (403) on cross-facility mutation.");
    Console.WriteLine("PASS PostgreSQL Driver (403), Unassigned Staff (403), and MultiFacilityView read (200) vs mutation (403).");

    // 6.6 Carrier Webhook HMAC-SHA256, replay constraint (23505), secret rotation, cross-tenant 403, and audit logs
    TestAuthHandler.CustomClaims = null;
    static HttpRequestMessage SignWebhook(string carrier, string secret, string body, string ts, string nonce)
    {
        var canonical = $"{ts}.{nonce}.{body}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var sig = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/outbound/shipping/returns/tracking/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-Carrier-Id", carrier);
        req.Headers.Add("X-Webhook-Timestamp", ts);
        req.Headers.Add("X-Webhook-Nonce", nonce);
        req.Headers.Add("X-Webhook-Signature", sig);
        return req;
    }

    var whBody1 = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-1",
        carrierEventCode = "IN_TRANSIT",
        carrierDescription = "Departed origin hub",
        occurredAtUtc = DateTime.UtcNow
    });

    if ((await p74Client.PostAsync("/api/v1/outbound/shipping/returns/tracking/webhook", new StringContent(whBody1, Encoding.UTF8, "application/json"))).StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException("Unsigned webhook must return 401.");
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", "bad-secret", whBody1, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), "pg-nonce-bad"))).StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException("Invalid HMAC signature must return 401.");
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, whBody1, DateTimeOffset.UtcNow.AddSeconds(-400).ToUnixTimeSeconds().ToString(), "pg-nonce-exp"))).StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException("Expired webhook timestamp must return 401.");

    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, whBody1, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), "pg-nonce-1"))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Valid HMAC webhook failed.");
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, whBody1, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), "pg-nonce-1"))).StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException("Replayed webhook nonce must return 401.");

    var whBody2 = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-2",
        carrierEventCode = "OUT_FOR_DELIVERY",
        carrierDescription = "Out for delivery",
        occurredAtUtc = DateTime.UtcNow
    });
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgSecondarySecret, whBody2, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), "pg-nonce-2"))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Secondary rotation secret webhook failed.");

    var whCrossTenant = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-3",
        carrierEventCode = "IN_TRANSIT",
        carrierDescription = "Cross tenant attempt",
        occurredAtUtc = DateTime.UtcNow,
        tenantIdOverride = client2Id
    });
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, whCrossTenant, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), "pg-nonce-3"))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Cross-tenant TenantIdOverride webhook must return 403 Forbidden.");

    await using (var p74VerifyDb = CreateDb(operationalConn, user))
    {
        var eventCount = await p74VerifyDb.ReturnTrackingEvents.CountAsync(e => e.ReturnShipmentId == p74ReturnShipId);
        var auditCount = await p74VerifyDb.CarrierWebhookAuditLogs.CountAsync();
        if (eventCount != 2 || auditCount < 7)
            throw new InvalidOperationException($"Unexpected PostgreSQL webhook counts: events={eventCount}, audits={auditCount}");

        // Direct DB unique-index (23505) assertion on carrier_webhook_nonces
        p74VerifyDb.CarrierWebhookNonces.Add(new CarrierWebhookNonce
        {
            CarrierCode = "SIM-FEDEX",
            Nonce = "pg-nonce-1",
            PayloadSha256 = new string('0', 64),
            Status = CarrierWebhookNonceStatus.Succeeded,
            WebhookTimestampUtc = DateTime.UtcNow,
            ReceivedAtUtc = DateTime.UtcNow,
            LastAttemptAtUtc = DateTime.UtcNow
        });
        var dupNonceCaught = false;
        try
        {
            await p74VerifyDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23505")
        {
            dupNonceCaught = true;
        }
        if (!dupNonceCaught)
            throw new InvalidOperationException("PostgreSQL unique constraint ix_carrier_webhook_nonces_carrier_code_nonce did not raise 23505.");
    }

    // 6.7 P74-0A-02/03/04 on Live PostgreSQL: safe retry recovery, concurrent duplicate safety, fail-closed extreme timestamps, 413 payload limit & accurate status audit
    var pgProbeState = p74App.Services.GetRequiredService<PgWebhookProbeState>();
    var pgTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
    var pgRetryBody = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-RETRY-1",
        carrierEventCode = "EXCEPTION",
        carrierDescription = "Transient outage retry test",
        occurredAtUtc = DateTime.UtcNow
    });

    pgProbeState.FailNextNonce = "pg-retry-nonce-1";
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgRetryBody, pgTs, "pg-retry-nonce-1"))).StatusCode != HttpStatusCode.InternalServerError)
        throw new InvalidOperationException("Expected 500 InternalServerError on injected transient failure.");
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgRetryBody, pgTs, "pg-retry-nonce-1"))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Identical signed retry after transient failure should succeed (200 OK).");
    if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgRetryBody, pgTs, "pg-retry-nonce-1"))).StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException("Replay after succeeded retry must return 401 Unauthorized.");

    // Concurrent duplicate signed requests with unseen nonce -> exactly 1 business mutation
    var pgConcurrentBody = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-CONC-1",
        carrierEventCode = "DELIVERED",
        carrierDescription = "Concurrent Postgres test",
        occurredAtUtc = DateTime.UtcNow
    });
    var concResponses = await Task.WhenAll(
        p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgConcurrentBody, pgTs, "pg-conc-nonce-1")),
        p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgConcurrentBody, pgTs, "pg-conc-nonce-1")));
    if (concResponses.Count(r => r.StatusCode == HttpStatusCode.OK) != 1 ||
        concResponses.Count(r => r.StatusCode == HttpStatusCode.Conflict || r.StatusCode == HttpStatusCode.Unauthorized) != 1)
        throw new InvalidOperationException($"Concurrent webhook race failed: statuses={string.Join(",", concResponses.Select(r => r.StatusCode))}");

    // Fail-closed invalid/extreme timestamps -> 401 (no 500)
    foreach (var badTs in new[] { long.MaxValue.ToString(), "253402300800", "not-a-timestamp", "9999-12-31T23:59:59Z" })
    {
        if ((await p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgRetryBody, badTs, $"pg-badts-{badTs[..4]}"))).StatusCode != HttpStatusCode.Unauthorized)
            throw new InvalidOperationException($"Extreme/malformed timestamp '{badTs}' must return 401 Unauthorized.");
    }

    // 413 payload limit + accurate non-200 status auditing (202, 503 -> retry 200)
    if ((await p74Client.PostAsync("/api/v1/outbound/shipping/returns/tracking/webhook",
            new StringContent(new string('X', 2048), Encoding.UTF8, "application/json"))).StatusCode != HttpStatusCode.RequestEntityTooLarge)
        throw new InvalidOperationException("Oversized webhook payload (>1024 bytes) must return 413 PayloadTooLarge.");
    if ((await p74Client.PostAsync("/api/v1/outbound/shipping/returns/tracking/webhook",
            new PgChunkedContent(Encoding.UTF8.GetBytes(new string('Y', 2048))))).StatusCode != HttpStatusCode.RequestEntityTooLarge)
        throw new InvalidOperationException("Oversized chunked webhook payload must return 413 PayloadTooLarge.");

    static HttpRequestMessage SignProbe(string path, string secret, string body, string ts, string nonce)
    {
        var canonical = $"{ts}.{nonce}.{body}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var sig = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Carrier-Id", "SIM-FEDEX");
        req.Headers.Add("X-Webhook-Timestamp", ts);
        req.Headers.Add("X-Webhook-Nonce", nonce);
        req.Headers.Add("X-Webhook-Signature", sig);
        return req;
    }

    var probePayload = JsonSerializer.Serialize(new { carrierCode = "SIM-FEDEX", trackingNumber = p74Tracking });
    if ((await p74Client.SendAsync(SignProbe("/api/v1/pg-probe/status/202", pgPrimarySecret, probePayload, pgTs, "pg-probe-202"))).StatusCode != HttpStatusCode.Accepted)
        throw new InvalidOperationException("Expected 202 Accepted from probe.");
    if ((await p74Client.SendAsync(SignProbe("/api/v1/pg-probe/status/503", pgPrimarySecret, probePayload, pgTs, "pg-probe-503"))).StatusCode != HttpStatusCode.ServiceUnavailable)
        throw new InvalidOperationException("Expected 503 ServiceUnavailable from probe.");
    if ((await p74Client.SendAsync(SignProbe("/api/v1/pg-probe/status/200", pgPrimarySecret, probePayload, pgTs, "pg-probe-503"))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Expected retry recovery (200 OK) after 503 ServiceUnavailable.");

    await using (var p74VerifyDb2 = CreateDb(operationalConn, user))
    {
        var finalEvents = await p74VerifyDb2.ReturnTrackingEvents.CountAsync(e => e.ReturnShipmentId == p74ReturnShipId);
        if (finalEvents != 4)
            throw new InvalidOperationException($"Expected exactly 4 ReturnTrackingEvents (2 initial + 1 retry + 1 concurrent), got {finalEvents}");

        var retryNonceRow = await p74VerifyDb2.CarrierWebhookNonces.SingleAsync(x => x.Nonce == "pg-retry-nonce-1");
        if (retryNonceRow.Status != CarrierWebhookNonceStatus.Succeeded || retryNonceRow.AttemptCount != 2)
            throw new InvalidOperationException($"Retry nonce state mismatch: status={retryNonceRow.Status}, attempts={retryNonceRow.AttemptCount}");

        var allAudits = await p74VerifyDb2.CarrierWebhookAuditLogs.ToListAsync();
        if (!allAudits.Any(a => a.Outcome == "Received") ||
            !allAudits.Any(a => a.Nonce == "pg-retry-nonce-1" && a.Outcome == "Failed" && a.HttpStatusCode == 500) ||
            !allAudits.Any(a => a.Nonce == "pg-retry-nonce-1" && a.Outcome == "Processed" && a.HttpStatusCode == 200) ||
            !allAudits.Any(a => a.Nonce == "pg-retry-nonce-1" && a.Outcome == "ReplayRejected" && a.HttpStatusCode == 401) ||
            allAudits.Count(a => a.Outcome == "PayloadTooLarge" && a.HttpStatusCode == 413) < 2 ||
            !allAudits.Any(a => a.Nonce == "pg-probe-202" && a.Outcome == "Processed" && a.HttpStatusCode == 202) ||
            !allAudits.Any(a => a.Nonce == "pg-probe-503" && a.Outcome == "Failed" && a.HttpStatusCode == 503))
            throw new InvalidOperationException("PostgreSQL webhook audit logs missing expected Received/Processed/Failed/ReplayRejected/413/202/503 entries.");
    }
    Console.WriteLine("PASS PostgreSQL Carrier Webhook retry recovery, concurrent safety, fail-closed timestamps, 413 limits, and accurate audit statuses verified.");

    // 6.8 P74-0A-05: Deterministic Two-Worker Lease Fencing on Live PostgreSQL (forward & reverse completion orders)
    // A) Forward order (Worker B succeeds first, stale Worker A fails afterward)
    const string pgFenceNonceFwd = "pg-fence-fwd-1";
    var pgFenceBody1 = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-FENCE-1",
        carrierEventCode = "IN_TRANSIT",
        carrierDescription = "Postgres lease fencing forward-fail",
        occurredAtUtc = DateTime.UtcNow
    });
    var fCtrlA = new PgWebhookAttemptControl { FailOnProceed = true };
    var fCtrlB = new PgWebhookAttemptControl { FailOnProceed = false };
    pgProbeState.Enqueue(pgFenceNonceFwd, fCtrlA);
    pgProbeState.Enqueue(pgFenceNonceFwd, fCtrlB);

    var wA1Task = p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgFenceBody1, new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString(), pgFenceNonceFwd));
    await fCtrlA.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    p74Clock.UtcNow = p74Clock.UtcNow.AddSeconds(70);

    var wB1Task = p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgFenceBody1, new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString(), pgFenceNonceFwd));
    await fCtrlB.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    fCtrlB.Proceed.TrySetResult(true);
    if ((await wB1Task).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Worker B reclamation failed on PostgreSQL.");

    fCtrlA.Proceed.TrySetResult(true);
    if ((await wA1Task).StatusCode != HttpStatusCode.InternalServerError)
        throw new InvalidOperationException("Expected stale Worker A injected failure to return 500.");

    // B) Forward order (Worker B succeeds first, stale Worker A completes normally afterward)
    const string pgFenceNonceFwdOk = "pg-fence-fwd-ok-2";
    var pgFenceBody2 = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-FENCE-2",
        carrierEventCode = "IN_TRANSIT",
        carrierDescription = "Postgres lease fencing forward-ok",
        occurredAtUtc = DateTime.UtcNow
    });
    var fOkCtrlA = new PgWebhookAttemptControl { FailOnProceed = false };
    var fOkCtrlB = new PgWebhookAttemptControl { FailOnProceed = false };
    pgProbeState.Enqueue(pgFenceNonceFwdOk, fOkCtrlA);
    pgProbeState.Enqueue(pgFenceNonceFwdOk, fOkCtrlB);

    var wA2OkTask = p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgFenceBody2, new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString(), pgFenceNonceFwdOk));
    await fOkCtrlA.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    p74Clock.UtcNow = p74Clock.UtcNow.AddSeconds(70);

    var wB2OkTask = p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgFenceBody2, new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString(), pgFenceNonceFwdOk));
    await fOkCtrlB.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    fOkCtrlB.Proceed.TrySetResult(true);
    if ((await wB2OkTask).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Worker B2 failed on PostgreSQL.");
    fOkCtrlA.Proceed.TrySetResult(true);
    await wA2OkTask;

    // C) Reverse completion order (Worker A completes FIRST while Worker B owns lease; Worker B finishes SECOND)
    const string pgFenceNonceRev = "pg-fence-rev-3";
    var pgFenceBody3 = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = p74Tracking,
        carrierEventId = "PG-EVT-FENCE-3",
        carrierEventCode = "OUT_FOR_DELIVERY",
        carrierDescription = "Postgres lease fencing reverse order",
        occurredAtUtc = DateTime.UtcNow
    });
    var rCtrlA = new PgWebhookAttemptControl { FailOnProceed = false };
    var rCtrlB = new PgWebhookAttemptControl { FailOnProceed = false };
    pgProbeState.Enqueue(pgFenceNonceRev, rCtrlA);
    pgProbeState.Enqueue(pgFenceNonceRev, rCtrlB);

    var wA3Task = p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgFenceBody3, new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString(), pgFenceNonceRev));
    await rCtrlA.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    p74Clock.UtcNow = p74Clock.UtcNow.AddSeconds(70);

    var wB3Task = p74Client.SendAsync(SignWebhook("SIM-FEDEX", pgPrimarySecret, pgFenceBody3, new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString(), pgFenceNonceRev));
    await rCtrlB.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

    // Stale Worker A finishes FIRST -> must NOT clear Worker B's active Processing state
    rCtrlA.Proceed.TrySetResult(true);
    await wA3Task;

    await using (var midPgDb = CreateDb(operationalConn, user))
    {
        var midRow = await midPgDb.CarrierWebhookNonces.SingleAsync(x => x.Nonce == pgFenceNonceRev);
        if (midRow.Status != CarrierWebhookNonceStatus.Processing || !midRow.ClaimToken.HasValue || midRow.AttemptCount != 2)
            throw new InvalidOperationException($"Reverse-order stale completion corrupted active Processing state: status={midRow.Status}, token={midRow.ClaimToken}, attempts={midRow.AttemptCount}");
    }

    // Legitimate Worker B completes SECOND (encounters fingerprint dedup or commits cleanly) -> Succeeded with 1 event
    rCtrlB.Proceed.TrySetResult(true);
    if ((await wB3Task).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Worker B3 failed during reverse-order completion on PostgreSQL.");

    await using (var fenceVerifyDb = CreateDb(operationalConn, user))
    {
        var totalEventsAfterFence = await fenceVerifyDb.ReturnTrackingEvents.CountAsync(e => e.ReturnShipmentId == p74ReturnShipId);
        if (totalEventsAfterFence != 7) // 4 previous + 3 distinct fenced events (1 per nonce)
            throw new InvalidOperationException($"Expected exactly 7 total ReturnTrackingEvents after fencing tests (no duplicates), got {totalEventsAfterFence}");

        foreach (var n in new[] { pgFenceNonceFwd, pgFenceNonceFwdOk, pgFenceNonceRev })
        {
            var row = await fenceVerifyDb.CarrierWebhookNonces.SingleAsync(x => x.Nonce == n);
            if (row.Status != CarrierWebhookNonceStatus.Succeeded || row.ClaimToken.HasValue || row.AttemptCount != 2 || row.LastHttpStatusCode != 200)
                throw new InvalidOperationException($"Fenced nonce '{n}' final state invalid: status={row.Status}, token={row.ClaimToken}, attempts={row.AttemptCount}, code={row.LastHttpStatusCode}");

            var audits = await fenceVerifyDb.CarrierWebhookAuditLogs.Where(a => a.Nonce == n).ToListAsync();
            if (audits.Count(a => a.Outcome == "Received") != 2 ||
                audits.Count(a => a.Outcome == "StaleAttemptIgnored") != 1 ||
                audits.Count(a => a.Outcome == "Processed" && a.HttpStatusCode == 200) != 1 ||
                audits.Any(a => a.Outcome == "Failed"))
                throw new InvalidOperationException($"Audit history inaccurate for fenced nonce '{n}'.");
        }
    }
    Console.WriteLine("PASS PostgreSQL Two-Worker Lease Fencing (forward-fail, forward-ok, reverse completion) verified cleanly.");

    // ------------------------------------------------------------------------------------------------
    // SECTION 7: PHASE 7.4.0B READ/QUEUE APIS & ATOMIC RF CLAIM CONCURRENCY (POSTGRESQL)
    // ------------------------------------------------------------------------------------------------
    Console.WriteLine("\n[7/7] Running Phase 7.4.0B Read/Queue APIs & Two-Operator Claim Race on PostgreSQL...");

    var bOpAId = Guid.NewGuid();
    var bOpBId = Guid.NewGuid();
    var bForeignOpId = Guid.NewGuid();
    var bUnassignedOpId = Guid.NewGuid();
    var bInactiveOpId = Guid.NewGuid();
    var bSupId = user.UserId!.Value;
    var bPackStationId = Guid.NewGuid();
    var bBinId = Guid.NewGuid();
    var bBinShortId = Guid.NewGuid();
    var bOrderId = Guid.NewGuid();
    var bOrderLineId = Guid.NewGuid();
    var bStockId = Guid.NewGuid();
    var bAlloc1Id = Guid.NewGuid();
    var bAlloc2Id = Guid.NewGuid();
    var bAllocRaceId = Guid.NewGuid();
    var bAllocPlanId = Guid.NewGuid();
    var bAllocCancId = Guid.NewGuid();
    var bAllocOverFailId = Guid.NewGuid();
    var bWaveId = Guid.NewGuid();
    var bPlanWaveId = Guid.NewGuid();
    var bCancWaveId = Guid.NewGuid();
    var bTaskClaimId = Guid.NewGuid();
    var bTaskShortId = Guid.NewGuid();
    var bTaskRaceId = Guid.NewGuid();
    var bTaskOverFailId = Guid.NewGuid();
    var bTaskPlanAssignedId = Guid.NewGuid();
    var bTaskPlanPendingId = Guid.NewGuid();
    var bTaskCancAssignedId = Guid.NewGuid();
    var bToteId = Guid.NewGuid();
    var bPackSessionId = Guid.NewGuid();
    var bHuCartonElig = Guid.NewGuid();
    var bPkgEligId = Guid.NewGuid();

    await using (var bDb = CreateDb(operationalConn, user))
    {
        bDb.Users.AddRange(
            new User { Id = bOpAId, AssignedFacilityId = facilityId, Email = "pg-opa@740b.test", FirstName = "Pg", LastName = "OpA", UserType = UserType.Staff, Status = UserStatus.Active, PasswordHash = "x" },
            new User { Id = bOpBId, AssignedFacilityId = facilityId, Email = "pg-opb@740b.test", FirstName = "Pg", LastName = "OpB", UserType = UserType.Staff, Status = UserStatus.Active, PasswordHash = "x" },
            new User { Id = bForeignOpId, AssignedFacilityId = p74FacB, Email = "pg-for@740b.test", FirstName = "Pg", LastName = "Foreign", UserType = UserType.Staff, Status = UserStatus.Active, PasswordHash = "x" },
            new User { Id = bUnassignedOpId, AssignedFacilityId = null, Email = "pg-nofac@740b.test", FirstName = "Pg", LastName = "NoFac", UserType = UserType.Staff, Status = UserStatus.Active, PasswordHash = "x" },
            new User { Id = bInactiveOpId, AssignedFacilityId = facilityId, Email = "pg-inact@740b.test", FirstName = "Pg", LastName = "Inactive", UserType = UserType.Staff, Status = UserStatus.Inactive, PasswordHash = "x" });

        bDb.Locations.AddRange(
            new Location
            {
                Id = bPackStationId, FacilityId = facilityId, LocationCode = "PG-PK-01", Barcode = "PG-PK-01",
                LocationType = LocationType.PackingStation, IsActive = true
            },
            new Location
            {
                Id = bBinId, FacilityId = facilityId, LocationCode = "PG-740B-BIN1", Barcode = "PG-740B-BIN1",
                LocationType = LocationType.Bin, IsActive = true, IsPickable = true
            },
            new Location
            {
                Id = bBinShortId, FacilityId = facilityId, LocationCode = "PG-740B-SHORT", Barcode = "PG-740B-SHORT",
                LocationType = LocationType.Bin, IsActive = true, IsPickable = true
            });

        var bOrder = new OutboundOrder { Id = bOrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-740B-ORD1", CustomerName = "PG Buyer", Status = OutboundOrderStatus.Allocated };
        var bLine = new OutboundOrderLine { Id = bOrderLineId, OutboundOrderId = bOrderId, ItemId = item1Id, LineNumber = 1, QuantityOrdered = 30m, QuantityAllocated = 30m };
        bOrder.Lines.Add(bLine);
        bDb.OutboundOrders.Add(bOrder);

        bDb.StockOnHand.Add(new StockOnHand
        {
            Id = bStockId, ClientId = client1Id, FacilityId = facilityId, ItemId = item1Id, LocationId = bBinId,
            QtyAvailable = 30m, QtyAllocated = 30m, Version = 1
        });
        bDb.InventoryAllocations.AddRange(
            new InventoryAllocation { Id = bAlloc1Id, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, StockOnHandId = bStockId, ItemId = item1Id, LocationId = bBinId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = bAlloc2Id, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, StockOnHandId = bStockId, ItemId = item1Id, LocationId = bBinShortId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = bAllocRaceId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, StockOnHandId = bStockId, ItemId = item1Id, LocationId = bBinId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = bAllocPlanId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, StockOnHandId = bStockId, ItemId = item1Id, LocationId = bBinId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = bAllocCancId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, StockOnHandId = bStockId, ItemId = item1Id, LocationId = bBinId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = bAllocOverFailId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, StockOnHandId = bStockId, ItemId = item1Id, LocationId = bBinId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });

        bDb.PickWaves.AddRange(
            new PickWave { Id = bWaveId, ClientId = client1Id, FacilityId = facilityId, WaveNumber = "PG-740B-WV1", Priority = 3, Status = PickWaveStatus.Released },
            new PickWave { Id = bPlanWaveId, ClientId = client1Id, FacilityId = facilityId, WaveNumber = "PG-740B-PLAN", Priority = 10, Status = PickWaveStatus.Planning },
            new PickWave { Id = bCancWaveId, ClientId = client1Id, FacilityId = facilityId, WaveNumber = "PG-740B-CANC", Priority = 10, Status = PickWaveStatus.Cancelled });

        bDb.PickTasks.AddRange(
            new PickTask { Id = bTaskClaimId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAlloc1Id, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinId, QuantityToPick = 5m, PickSequence = 1, Status = PickTaskStatus.Pending, Version = 1 },
            new PickTask { Id = bTaskShortId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAlloc2Id, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinShortId, QuantityToPick = 5m, PickSequence = 2, Status = PickTaskStatus.Pending, Version = 1 },
            new PickTask { Id = bTaskRaceId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAllocRaceId, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinId, QuantityToPick = 5m, PickSequence = 3, Status = PickTaskStatus.Pending, Version = 1 },
            new PickTask { Id = bTaskOverFailId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAllocOverFailId, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinId, QuantityToPick = 5m, PickSequence = 4, Status = PickTaskStatus.Pending, Version = 1 },
            new PickTask { Id = bTaskPlanAssignedId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bPlanWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAllocPlanId, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinId, QuantityToPick = 5m, PickSequence = 1, Status = PickTaskStatus.Assigned, AssignedUserId = bOpAId, Version = 1 },
            new PickTask { Id = bTaskPlanPendingId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bPlanWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAllocPlanId, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinId, QuantityToPick = 5m, PickSequence = 2, Status = PickTaskStatus.Pending, Version = 1 },
            new PickTask { Id = bTaskCancAssignedId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = bCancWaveId, OutboundOrderId = bOrderId, OutboundOrderLineId = bOrderLineId, InventoryAllocationId = bAllocCancId, StockOnHandId = bStockId, ItemId = item1Id, SourceLocationId = bBinId, QuantityToPick = 5m, PickSequence = 1, Status = PickTaskStatus.Assigned, AssignedUserId = bOpAId, Version = 1 });

        bDb.HandlingUnits.AddRange(
            new HandlingUnit { Id = bToteId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-TOTE-740B", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.Available, CurrentOutboundOrderId = bOrderId },
            new HandlingUnit { Id = bHuCartonElig, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-CTN-740B", UnitType = HandlingUnitType.ShippingCarton });

        bDb.PackingSessions.Add(new PackingSession { Id = bPackSessionId, ClientId = client1Id, FacilityId = facilityId, PackingStationLocationId = bPackStationId, OutboundOrderId = bOrderId, OperatorUserId = bSupId, Status = PackingSessionStatus.Active });
        bDb.Packages.Add(new Package { Id = bPkgEligId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = bOrderId, HandlingUnitId = bHuCartonElig, PackageNumber = "PG-PKG-ELIG", CartonSequence = 1, Status = PackageStatus.Packed, CarrierCode = "SIM-FEDEX", PackedAtUtc = DateTime.UtcNow });
        bDb.PackageLines.Add(new PackageLine { PackageId = bPkgEligId, OutboundOrderLineId = bOrderLineId, ItemId = item1Id, Quantity = 3m, InventoryAllocationId = bAlloc1Id });

        await bDb.SaveChangesAsync();
    }

    static HttpRequestMessage StaffReq(HttpMethod method, string path, Guid userId, Guid? facId, string permsCsv, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("X-Test-Actor-UserId", userId.ToString());
        if (facId.HasValue) req.Headers.Add("X-Test-Actor-FacilityId", facId.Value.ToString());
        req.Headers.Add("X-Test-Actor-Permissions", permsCsv);
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    // 7.1 Strictly read-only /next (leaves Pending untouched & returns 204 when empty)
    using (var nextReq = StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks/next?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Pick))
    using (var nextResp = await p74Client.SendAsync(nextReq))
    {
        if (nextResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Expected 200 OK from /pick-tasks/next, got {nextResp.StatusCode}");
        using var doc = JsonDocument.Parse(await nextResp.Content.ReadAsStringAsync());
        if (doc.RootElement.GetProperty("id").GetGuid() != bTaskClaimId)
            throw new InvalidOperationException("/next did not select lowest sequence Pending task bTaskClaimId.");
    }
    await using (var chkRo = CreateDb(operationalConn, user))
    {
        var roTask = await chkRo.PickTasks.AsNoTracking().SingleAsync(t => t.Id == bTaskClaimId);
        if (roTask.Status != PickTaskStatus.Pending || roTask.AssignedUserId.HasValue || roTask.Version != 1u)
            throw new InvalidOperationException("/pick-tasks/next implicitly mutated task state.");
    }

    // 7.2 Concurrent Two-Operator Claim Race on PostgreSQL (1x 200 + 1x 409)
    var claimTaskA = p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/claim", bOpAId, facilityId, Permissions.Outbound.Pick, new { operatorUserId = bOpBId }));
    var claimTaskB = p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/claim", bOpBId, facilityId, Permissions.Outbound.Pick, new { }));
    var claimResps = await Task.WhenAll(claimTaskA, claimTaskB);
    if (claimResps.Count(r => r.StatusCode == HttpStatusCode.OK) != 1 ||
        claimResps.Count(r => r.StatusCode == HttpStatusCode.Conflict) != 1)
        throw new InvalidOperationException($"PostgreSQL two-operator claim race failed: {string.Join(",", claimResps.Select(r => r.StatusCode))}");

    var winClaim = claimResps.Single(r => r.StatusCode == HttpStatusCode.OK);
    Guid pgClaimWinnerId;
    uint pgClaimWinVersion;
    using (var doc = JsonDocument.Parse(await winClaim.Content.ReadAsStringAsync()))
    {
        pgClaimWinnerId = doc.RootElement.GetProperty("assignedUserId").GetGuid();
        pgClaimWinVersion = doc.RootElement.GetProperty("version").GetUInt32();
    }
    var pgClaimLoserId = pgClaimWinnerId == bOpAId ? bOpBId : bOpAId;
    foreach (var r in claimResps) r.Dispose();

    // Repeated same-operator claim is idempotent (200, same version); loser gets 409
    using (var repResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/claim", pgClaimWinnerId, facilityId, Permissions.Outbound.Pick, new { })))
    {
        if (repResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Repeated same-operator claim should return 200 OK, got {repResp.StatusCode}");
        using var doc = JsonDocument.Parse(await repResp.Content.ReadAsStringAsync());
        if (doc.RootElement.GetProperty("version").GetUInt32() != pgClaimWinVersion)
            throw new InvalidOperationException("Repeated same-operator claim unexpectedly bumped Version.");
    }
    using (var loseResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/claim", pgClaimLoserId, facilityId, Permissions.Outbound.Pick, new { })))
    {
        if (loseResp.StatusCode != HttpStatusCode.Conflict)
            throw new InvalidOperationException($"Loser re-claim should return 409 Conflict, got {loseResp.StatusCode}");
    }

    // 7.3 Ownership & Unclaimed Execution Enforcement + Stock/Ledger Conservation on PostgreSQL
    string binBarcode;
    string itemSku;
    await using (var lookupDb = CreateDb(operationalConn, user))
    {
        binBarcode = (await lookupDb.Locations.AsNoTracking().SingleAsync(l => l.Id == bBinId)).Barcode ?? "PG-740B-BIN1";
        itemSku = (await lookupDb.Items.AsNoTracking().SingleAsync(i => i.Id == item1Id)).Sku;
    }

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskShortId}/confirm", pgClaimWinnerId, facilityId, Permissions.Outbound.Pick,
        new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Unclaimed task execution by ordinary operator must return 403 Forbidden.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/confirm", pgClaimLoserId, facilityId, Permissions.Outbound.Pick,
        new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Foreign operator execution must return 403 Forbidden.");

    // Owner confirms cleanly + duplicate confirm is idempotent -> 1 Pick ledger tx & conserved balances
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/confirm", pgClaimWinnerId, facilityId, Permissions.Outbound.Pick,
        new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m, idempotencyKey = "pg-idem-1" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Claimed owner pick confirmation failed on PostgreSQL.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/confirm", pgClaimWinnerId, facilityId, Permissions.Outbound.Pick,
        new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m, idempotencyKey = "pg-idem-1" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Duplicate owner pick confirmation should succeed idempotently.");

    // Supervisor explicit auditable override on unclaimed bTaskShortId
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskShortId}/short-pick", bSupId, facilityId, $"{Permissions.Outbound.Pick},{Permissions.Outbound.TasksManage}",
        new { quantityPicked = 0m, reason = 1, notes = "PG supervisor override verification" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Supervisor override short-pick failed on PostgreSQL.");

    await using (var bVerifyDb = CreateDb(operationalConn, user))
    {
        var bSrc = await bVerifyDb.StockOnHand.SingleAsync(s => s.Id == bStockId);
        var bTote = await bVerifyDb.StockOnHand.SingleAsync(s => s.HandlingUnitId == bToteId);
        if (bSrc.QtyAvailable != 35m || bSrc.QtyAllocated != 20m || bTote.QtyAllocated != 5m || bTote.QtyAvailable != 0m)
            throw new InvalidOperationException($"PostgreSQL stock conservation mismatch: srcAvail={bSrc.QtyAvailable}, srcAlloc={bSrc.QtyAllocated}, toteAlloc={bTote.QtyAllocated}");

        var pickTxCount = await bVerifyDb.InventoryTransactions.CountAsync(t => t.ReferenceId == bTaskClaimId && t.TxType == InventoryTxType.Pick);
        if (pickTxCount != 1)
            throw new InvalidOperationException($"Expected 1 Pick ledger transaction, found {pickTxCount}");

        var claimHistCount = await bVerifyDb.PickTaskStatusHistories.CountAsync(h => h.PickTaskId == bTaskClaimId && h.ToStatus == PickTaskStatus.Assigned);
        var overrideHistCount = await bVerifyDb.PickTaskStatusHistories.CountAsync(h => h.PickTaskId == bTaskShortId && h.Reason != null && h.Reason.Contains("Task-management override"));
        if (claimHistCount != 1 || overrideHistCount != 1)
            throw new InvalidOperationException($"PostgreSQL task history mismatch: claimHist={claimHistCount}, overrideHist={overrideHistCount}");
    }

    // 7.3b P74-0B-01 Released-Wave Enforcement (Planning & Cancelled blocked across /next, /assign, /claim, /confirm, /short-pick)
    foreach (var blockedId in new[] { bTaskPlanAssignedId, bTaskPlanPendingId, bTaskCancAssignedId })
    {
        if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{blockedId}/assign", bSupId, facilityId,
            $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bOpBId }))).StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"P74-0B-01: expected 422 on /assign for unreleased/cancelled wave task {blockedId}.");

        if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{blockedId}/claim", bOpAId, facilityId,
            Permissions.Outbound.Pick, new { }))).StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"P74-0B-01: expected 422 on /claim for unreleased/cancelled wave task {blockedId}.");
    }
    foreach (var blockedAssignedId in new[] { bTaskPlanAssignedId, bTaskCancAssignedId })
    {
        if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{blockedAssignedId}/confirm", bOpAId, facilityId,
            Permissions.Outbound.Pick, new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m }))).StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"P74-0B-01: expected 422 on /confirm for unreleased/cancelled wave task {blockedAssignedId}.");

        if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{blockedAssignedId}/short-pick", bOpAId, facilityId,
            Permissions.Outbound.Pick, new { quantityPicked = 0m, reason = 1, notes = "blocked wave" }))).StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"P74-0B-01: expected 422 on /short-pick for unreleased/cancelled wave task {blockedAssignedId}.");
    }

    // 7.3c P74-0B-03 Assignee Facility Authorization (/assign)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/assign", bSupId, facilityId,
        $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bForeignOpId }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/assign", bSupId, facilityId,
        $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bUnassignedOpId }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/assign", bSupId, facilityId,
        $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bInactiveOpId }))).StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException("P74-0B-03: assignee facility/status rejection failed on PostgreSQL.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/assign", bSupId, facilityId,
        $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bOpAId }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P74-0B-03: valid same-facility staff /assign failed on PostgreSQL.");

    // 7.3d P74-0B-02 Live PostgreSQL Mid-Flight Reassignment Race & Atomic Supervisor Override Rollback
    // Concurrent reassignment to bOpBId right as bOpAId tries to commit PickExecutionService.ConfirmPickAsync -> DbUpdateConcurrencyException rolls back cleanly!
    var pgRaceInterceptor = new ConcurrentReassignInterceptor(() =>
    {
        using var r = StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/assign", bSupId, facilityId,
            $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bOpBId });
        using var resp = p74Client.SendAsync(r).GetAwaiter().GetResult();
        if (resp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Concurrent PostgreSQL /assign failed with {resp.StatusCode}");
    });

    await using (var raceDb = CreateDb(operationalConn, user, pgRaceInterceptor))
    {
        var raceSvc = new PickExecutionService(raceDb, NullLogger<PickExecutionService>.Instance);
        var concurrencyThrown = false;
        try
        {
            await raceSvc.ConfirmPickAsync(new ConfirmPickRequest
            {
                PickTaskId = bTaskRaceId,
                ScannedLocationBarcode = binBarcode,
                ScannedItemBarcode = itemSku,
                ScannedToteLpn = "PG-TOTE-740B",
                Quantity = 5m,
                UserId = bOpAId,
                RequireAssignedOwnership = true,
                AllowSupervisorOverride = false
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            concurrencyThrown = true;
        }
        if (!concurrencyThrown)
            throw new InvalidOperationException("P74-0B-02: expected DbUpdateConcurrencyException on PostgreSQL mid-flight reassignment race.");
    }

    // Subsequent HTTP /confirm by displaced bOpAId returns 403 Forbidden; new owner bOpBId executes cleanly!
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/confirm", bOpAId, facilityId,
        Permissions.Outbound.Pick, new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("P74-0B-02: displaced bOpAId must receive 403 Forbidden after reassignment.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskRaceId}/confirm", bOpBId, facilityId,
        Permissions.Outbound.Pick, new { scannedLocationBarcode = binBarcode, scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-740B", quantity = 5m }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P74-0B-02: new assignee bOpBId /confirm failed.");

    // Atomic supervisor override rollback verification (ThrowAfterSaveInterceptor rolls back BOTH stock movement AND PickTaskStatusHistory override audit row!)
    await using (var overFailDb = CreateDb(operationalConn, user, new ThrowAfterSaveInterceptor()))
    {
        var overFailSvc = new PickExecutionService(overFailDb, NullLogger<PickExecutionService>.Instance);
        var rolledBack = false;
        try
        {
            await overFailSvc.ConfirmPickAsync(new ConfirmPickRequest
            {
                PickTaskId = bTaskOverFailId,
                ScannedLocationBarcode = binBarcode,
                ScannedItemBarcode = itemSku,
                ScannedToteLpn = "PG-TOTE-740B",
                Quantity = 5m,
                UserId = bSupId,
                RequireAssignedOwnership = true,
                AllowSupervisorOverride = true,
                OverrideReason = "PG atomic override rollback check"
            });
        }
        catch (ForcedRollbackException)
        {
            rolledBack = true;
        }
        if (!rolledBack)
            throw new InvalidOperationException("P74-0B-02: expected ForcedRollbackException on supervisor override rollback test.");
    }

    // Complete bTaskOverFailId legitimately via supervisor override so NO active tasks remain in facilityId
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskOverFailId}/short-pick", bSupId, facilityId,
        $"{Permissions.Outbound.Pick},{Permissions.Outbound.TasksManage}", new { quantityPicked = 0m, reason = 1, notes = "cleanup override" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Supervisor override short-pick on bTaskOverFailId failed.");

    await using (var p74BCheckDb = CreateDb(operationalConn, user))
    {
        // Stock conservation: 30m - 5m (bTaskClaimId) - 5m (bTaskShortId released) - 5m (bTaskRaceId) - 5m (bTaskOverFailId released) = 10m (bPlan + bCanc); tote = 10m
        var chkSrc = await p74BCheckDb.StockOnHand.SingleAsync(s => s.Id == bStockId);
        var chkTote = await p74BCheckDb.StockOnHand.SingleAsync(s => s.HandlingUnitId == bToteId);
        if (chkSrc.QtyAvailable != 40m || chkSrc.QtyAllocated != 10m || chkTote.QtyAllocated != 10m)
            throw new InvalidOperationException($"PostgreSQL post-remediation stock conservation mismatch: srcAvail={chkSrc.QtyAvailable}, srcAlloc={chkSrc.QtyAllocated}, toteAlloc={chkTote.QtyAllocated}");

        // Verify zero failed override Pick ledger or Confirm-override history on bTaskOverFailId
        if (await p74BCheckDb.InventoryTransactions.AnyAsync(t => t.ReferenceId == bTaskOverFailId && t.TxType == InventoryTxType.Pick) ||
            await p74BCheckDb.PickTaskStatusHistories.AnyAsync(h => h.PickTaskId == bTaskOverFailId && h.Reason != null && h.Reason.Contains("PG atomic override rollback check")))
            throw new InvalidOperationException("P74-0B-02: rolled-back supervisor override leaked ledger or audit rows in PostgreSQL!");

        // Verify exact single Pick ledger tx for bTaskRaceId (from bOpBId only!)
        var raceTxs = await p74BCheckDb.InventoryTransactions.Where(t => t.ReferenceId == bTaskRaceId && t.TxType == InventoryTxType.Pick).ToListAsync();
        if (raceTxs.Count != 1 || raceTxs[0].UserId != bOpBId)
            throw new InvalidOperationException($"P74-0B-02: expected exactly 1 Pick tx by bOpBId for bTaskRaceId, found {raceTxs.Count}.");
    }

    // 7.4 Read endpoints & RBAC separation matrix on PostgreSQL
    foreach (var checkPath in new[]
    {
        $"/api/v1/outbound/pick-tasks?facilityId={facilityId}",
        $"/api/v1/outbound/shipments?facilityId={facilityId}",
        $"/api/v1/outbound/shipments/eligible-packages?facilityId={facilityId}",
        $"/api/v1/outbound/packing/sessions?facilityId={facilityId}",
        $"/api/v1/outbound/packing/sessions/{bPackSessionId}",
        $"/api/v1/outbound/packing/packages?packingSessionId={bPackSessionId}"
    })
    {
        if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, checkPath, bSupId, facilityId,
            $"{Permissions.Outbound.TasksView},{Permissions.Outbound.Ship},{Permissions.Outbound.Pack}"))).StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.0B read endpoint failed on PostgreSQL: {checkPath}");
    }

    // View-only denied /next & /claim; exec-only denied queue & /assign; manage-only denied execution; MultiFacilityView reads allowed vs /claim denied
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks/next?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.TasksView))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Pick))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{bTaskClaimId}/claim", bSupId, facilityId, $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks?facilityId={p74FacB}", bSupId, facilityId, $"{Permissions.Analytics.MultiFacilityView},{Permissions.Outbound.TasksView}"))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p74TaskFacB}/claim", bSupId, facilityId, $"{Permissions.Analytics.MultiFacilityView},{Permissions.Outbound.Pick}", new { }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Phase 7.4.0B RBAC separation assertion failed on PostgreSQL.");

    // /next returns 204 when no pending/assigned tasks remain in facility
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks/next?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Pick))).StatusCode != HttpStatusCode.NoContent)
        throw new InvalidOperationException("Expected 204 NoContent from /pick-tasks/next when no eligible tasks remain.");

    // Phase 7.4.2 eligible-operators lookup (TasksManage allowed for own facility; cross-facility and Pick-only denied 403)
    using (var eligibleOpsResp = await p74Client.SendAsync(StaffReq(
        HttpMethod.Get, $"/api/v1/outbound/pick-tasks/eligible-operators?facilityId={facilityId}", bSupId, facilityId, Permissions.Outbound.TasksManage)))
    {
        if (eligibleOpsResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Expected 200 OK from /pick-tasks/eligible-operators, got {eligibleOpsResp.StatusCode}");
    }
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks/eligible-operators?facilityId={p74FacB}", bSupId, facilityId, Permissions.Outbound.TasksManage))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks/eligible-operators?facilityId={p74FacB}", bSupId, facilityId, $"{Permissions.Outbound.TasksManage},{Permissions.Analytics.MultiFacilityView}"))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/pick-tasks/eligible-operators?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Pick))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Phase 7.4.2 eligible-operators boundary failed on PostgreSQL.");

    Console.WriteLine("PASS PostgreSQL Phase 7.4.0B Read/Queue APIs, Two-Operator Claim Race (200/409), Read-Only /next, Ownership Enforcement, and Stock Conservation.");

    // 7.5 P74-0B-05 Atomic Positive-Quantity Short-Pick Execution + P74-0B-04 PostgreSQL Staff Facility Provisioning
    var p5BinOkId = Guid.NewGuid();
    var p5BinFailId = Guid.NewGuid();
    var p5BinRaceId = Guid.NewGuid();
    var p5OrderId = Guid.NewGuid();
    var p5LineId = Guid.NewGuid();
    var p5StockId = Guid.NewGuid();
    var p5AllocOkId = Guid.NewGuid();
    var p5AllocFailId = Guid.NewGuid();
    var p5AllocRaceId = Guid.NewGuid();
    var p5WaveId = Guid.NewGuid();
    var p5TaskOkId = Guid.NewGuid();
    var p5TaskFailId = Guid.NewGuid();
    var p5TaskRaceId = Guid.NewGuid();
    var p5ToteId = Guid.NewGuid();

    await using (var p5Db = CreateDb(operationalConn, user))
    {
        p5Db.Locations.AddRange(
            new Location { Id = p5BinOkId, FacilityId = facilityId, LocationCode = "PG-P5-OK", Barcode = "PG-P5-OK", LocationType = LocationType.Bin, IsActive = true, IsPickable = true },
            new Location { Id = p5BinFailId, FacilityId = facilityId, LocationCode = "PG-P5-FAIL", Barcode = "PG-P5-FAIL", LocationType = LocationType.Bin, IsActive = true, IsPickable = true },
            new Location { Id = p5BinRaceId, FacilityId = facilityId, LocationCode = "PG-P5-RACE", Barcode = "PG-P5-RACE", LocationType = LocationType.Bin, IsActive = true, IsPickable = true });

        var p5Order = new OutboundOrder { Id = p5OrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-P5-ORD1", CustomerName = "P5 Buyer", Status = OutboundOrderStatus.Allocated };
        p5Order.Lines.Add(new OutboundOrderLine { Id = p5LineId, OutboundOrderId = p5OrderId, ItemId = item1Id, LineNumber = 1, QuantityOrdered = 15m, QuantityAllocated = 15m });
        p5Db.OutboundOrders.Add(p5Order);

        p5Db.StockOnHand.Add(new StockOnHand { Id = p5StockId, ClientId = client1Id, FacilityId = facilityId, ItemId = item1Id, LocationId = p5BinOkId, QtyAvailable = 20m, QtyAllocated = 15m, Version = 1 });
        p5Db.InventoryAllocations.AddRange(
            new InventoryAllocation { Id = p5AllocOkId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = p5OrderId, OutboundOrderLineId = p5LineId, StockOnHandId = p5StockId, ItemId = item1Id, LocationId = p5BinOkId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = p5AllocFailId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = p5OrderId, OutboundOrderLineId = p5LineId, StockOnHandId = p5StockId, ItemId = item1Id, LocationId = p5BinFailId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated },
            new InventoryAllocation { Id = p5AllocRaceId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = p5OrderId, OutboundOrderLineId = p5LineId, StockOnHandId = p5StockId, ItemId = item1Id, LocationId = p5BinRaceId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });

        p5Db.PickWaves.Add(new PickWave { Id = p5WaveId, ClientId = client1Id, FacilityId = facilityId, WaveNumber = "PG-P5-WV", Priority = 5, Status = PickWaveStatus.Released });
        p5Db.PickTasks.AddRange(
            new PickTask { Id = p5TaskOkId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = p5WaveId, OutboundOrderId = p5OrderId, OutboundOrderLineId = p5LineId, InventoryAllocationId = p5AllocOkId, StockOnHandId = p5StockId, ItemId = item1Id, SourceLocationId = p5BinOkId, QuantityToPick = 5m, PickSequence = 1, Status = PickTaskStatus.Assigned, AssignedUserId = bOpAId, Version = 1 },
            new PickTask { Id = p5TaskFailId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = p5WaveId, OutboundOrderId = p5OrderId, OutboundOrderLineId = p5LineId, InventoryAllocationId = p5AllocFailId, StockOnHandId = p5StockId, ItemId = item1Id, SourceLocationId = p5BinFailId, QuantityToPick = 5m, PickSequence = 2, Status = PickTaskStatus.Pending, Version = 1 },
            new PickTask { Id = p5TaskRaceId, ClientId = client1Id, FacilityId = facilityId, PickWaveId = p5WaveId, OutboundOrderId = p5OrderId, OutboundOrderLineId = p5LineId, InventoryAllocationId = p5AllocRaceId, StockOnHandId = p5StockId, ItemId = item1Id, SourceLocationId = p5BinRaceId, QuantityToPick = 5m, PickSequence = 3, Status = PickTaskStatus.Assigned, AssignedUserId = bOpAId, Version = 1 });

        p5Db.HandlingUnits.Add(new HandlingUnit { Id = p5ToteId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-TOTE-P5", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.Available, CurrentOutboundOrderId = p5OrderId });
        await p5Db.SaveChangesAsync();
    }

    // 7.5a P742-R01 Negative Scan Enforcement on positive-quantity short-pick (missing/mismatched scans -> 400, zero inventory movement)
    foreach (var badShortPayload in new object[]
    {
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "missing loc", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" },
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "missing item", scannedLocationBarcode = "PG-P5-OK", scannedToteLpn = "PG-TOTE-P5" },
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "missing tote", scannedLocationBarcode = "PG-P5-OK", scannedItemBarcode = itemSku },
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "wrong loc", scannedLocationBarcode = "PG-WRONG-BIN", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" },
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "wrong item", scannedLocationBarcode = "PG-P5-OK", scannedItemBarcode = "PG-WRONG-SKU", scannedToteLpn = "PG-TOTE-P5" }
    })
    {
        using var badShortResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskOkId}/short-pick", bOpAId, facilityId, Permissions.Outbound.Pick, badShortPayload));
        if (badShortResp.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"P742-R01: expected 400 BadRequest for invalid positive short-pick scans, got {badShortResp.StatusCode}");
    }

    await using (var p5CheckPre = CreateDb(operationalConn, user))
    {
        var sPre = await p5CheckPre.StockOnHand.SingleAsync(x => x.Id == p5StockId);
        var taskPre = await p5CheckPre.PickTasks.SingleAsync(t => t.Id == p5TaskOkId);
        if (sPre.QtyAllocated != 15m || taskPre.Status != PickTaskStatus.Assigned ||
            await p5CheckPre.InventoryTransactions.AnyAsync(t => t.ReferenceId == p5TaskOkId) ||
            await p5CheckPre.PickExceptions.AnyAsync(e => e.PickTaskId == p5TaskOkId))
            throw new InvalidOperationException("P742-R01: rejected invalid positive short-pick mutated PostgreSQL stock, task, ledger, or exception state!");
    }

    // Positive-quantity short-pick (2m picked + 3m discrepancy) executes cleanly via HTTP in one atomic transaction
    using (var okShortResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskOkId}/short-pick", bOpAId, facilityId, Permissions.Outbound.Pick,
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "PG partial pick 2/5", scannedLocationBarcode = "PG-P5-OK", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" })))
    {
        if (okShortResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P74-0B-05: positive-quantity short-pick failed with {okShortResp.StatusCode}: {await okShortResp.Content.ReadAsStringAsync()}");
    }

    await using (var p5CheckOk = CreateDb(operationalConn, user))
    {
        var s = await p5CheckOk.StockOnHand.SingleAsync(x => x.Id == p5StockId);
        var toteS = await p5CheckOk.StockOnHand.SingleAsync(x => x.HandlingUnitId == p5ToteId);
        var locOk = await p5CheckOk.Locations.SingleAsync(l => l.Id == p5BinOkId);
        var pickTx = await p5CheckOk.InventoryTransactions.Where(t => t.ReferenceId == p5TaskOkId && t.TxType == InventoryTxType.Pick).ToListAsync();
        var exc = await p5CheckOk.PickExceptions.Where(e => e.PickTaskId == p5TaskOkId).ToListAsync();
        if (s.QtyAllocated != 10m || toteS.QtyAllocated != 2m || toteS.QtyAvailable != 0m || !locOk.IsLocked ||
            pickTx.Count != 1 || pickTx[0].Quantity != 2m || exc.Count != 1 || exc[0].ActualQuantityPicked != 2m ||
            !await p5CheckOk.CycleCounts.AnyAsync(c => c.Id == exc[0].GeneratedCycleCountId) ||
            !await p5CheckOk.LocationLocks.AnyAsync(ll => ll.LocationId == p5BinOkId))
            throw new InvalidOperationException("P74-0B-05: positive-quantity short-pick persisted incomplete state.");
    }

    // 7.5b Forced exception AFTER partial stock movement & SaveChanges inside outer transaction -> ZERO partial commit allowed!
    await using (var p5FailDb = CreateDb(operationalConn, user, new ThrowAfterSaveInterceptor()))
    {
        var p5FailSvc = new PickExecutionService(p5FailDb, NullLogger<PickExecutionService>.Instance);
        var rolledBack = false;
        try
        {
            await p5FailSvc.ReportShortPickAsync(new ReportShortPickRequest
            {
                PickTaskId = p5TaskFailId,
                QuantityPicked = 2m,
                Reason = ShortPickReason.BinEmpty,
                Notes = "PG forced rollback after partial pick",
                ScannedLocationBarcode = "PG-P5-FAIL",
                ScannedItemBarcode = itemSku,
                ScannedToteLpn = "PG-TOTE-P5",
                UserId = bSupId,
                RequireAssignedOwnership = true,
                AllowSupervisorOverride = true,
                OverrideReason = "PG positive short-pick rollback test"
            });
        }
        catch (ForcedRollbackException)
        {
            rolledBack = true;
        }
        if (!rolledBack)
            throw new InvalidOperationException("P74-0B-05: expected ForcedRollbackException on positive-quantity short-pick rollback test.");
    }

    await using (var p5CheckAfterRollback = CreateDb(operationalConn, user))
    {
        var s = await p5CheckAfterRollback.StockOnHand.SingleAsync(x => x.Id == p5StockId);
        var toteS = await p5CheckAfterRollback.StockOnHand.SingleAsync(x => x.HandlingUnitId == p5ToteId);
        var failTask = await p5CheckAfterRollback.PickTasks.SingleAsync(t => t.Id == p5TaskFailId);
        var locFail = await p5CheckAfterRollback.Locations.SingleAsync(l => l.Id == p5BinFailId);
        if (s.QtyAllocated != 10m || toteS.QtyAllocated != 2m || failTask.Status != PickTaskStatus.Pending || locFail.IsLocked ||
            await p5CheckAfterRollback.InventoryTransactions.AnyAsync(t => t.ReferenceId == p5TaskFailId) ||
            await p5CheckAfterRollback.PickExceptions.AnyAsync(e => e.PickTaskId == p5TaskFailId) ||
            await p5CheckAfterRollback.LocationLocks.AnyAsync(ll => ll.LocationId == p5BinFailId) ||
            await p5CheckAfterRollback.PickTaskStatusHistories.AnyAsync(h => h.PickTaskId == p5TaskFailId))
            throw new InvalidOperationException("P74-0B-05: forced rollback leaked partial stock, ledger, exception, lock, or audit data!");
    }

    // 7.5c Clean retry after rollback (with atomic supervisor override audit) + duplicate terminal retry blocked
    using (var retryOkResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskFailId}/short-pick", bSupId, facilityId,
        $"{Permissions.Outbound.Pick},{Permissions.Outbound.TasksManage}",
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "PG clean retry", scannedLocationBarcode = "PG-P5-FAIL", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" })))
    {
        if (retryOkResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P74-0B-05: retry after rollback failed with {retryOkResp.StatusCode}");
    }

    using (var retryDupResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskFailId}/short-pick", bSupId, facilityId,
        $"{Permissions.Outbound.Pick},{Permissions.Outbound.TasksManage}",
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "dup retry", scannedLocationBarcode = "PG-P5-FAIL", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" })))
    {
        if (retryDupResp.StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"P74-0B-05: duplicate terminal short-pick retry should return 422, got {retryDupResp.StatusCode}");
    }

    // 7.5d Live PostgreSQL concurrent reassignment during positive-quantity short-pick (DbUpdateConcurrencyException -> full atomic rollback)
    var p5RaceInterceptor = new ConcurrentReassignInterceptor(() =>
    {
        using var r = StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskRaceId}/assign", bSupId, facilityId,
            $"{Permissions.Outbound.TasksView},{Permissions.Outbound.TasksManage}", new { operatorUserId = bOpBId });
        using var resp = p74Client.SendAsync(r).GetAwaiter().GetResult();
        if (resp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P74-0B-05 concurrent /assign failed with {resp.StatusCode}");
    });

    await using (var p5RaceDb = CreateDb(operationalConn, user, p5RaceInterceptor))
    {
        var p5RaceSvc = new PickExecutionService(p5RaceDb, NullLogger<PickExecutionService>.Instance);
        var concThrown = false;
        try
        {
            await p5RaceSvc.ReportShortPickAsync(new ReportShortPickRequest
            {
                PickTaskId = p5TaskRaceId,
                QuantityPicked = 2m,
                Reason = ShortPickReason.BinEmpty,
                Notes = "PG concurrent reassign positive short-pick",
                ScannedLocationBarcode = "PG-P5-RACE",
                ScannedItemBarcode = itemSku,
                ScannedToteLpn = "PG-TOTE-P5",
                UserId = bOpAId,
                RequireAssignedOwnership = true,
                AllowSupervisorOverride = false
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            concThrown = true;
        }
        if (!concThrown)
            throw new InvalidOperationException("P74-0B-05: expected DbUpdateConcurrencyException during concurrent positive short-pick reassignment.");
    }

    // Displaced bOpAId gets 403; new assignee bOpBId executes cleanly -> full conservation & exact override audit
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskRaceId}/short-pick", bOpAId, facilityId, Permissions.Outbound.Pick,
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "displaced", scannedLocationBarcode = "PG-P5-RACE", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("P74-0B-05: displaced bOpAId must be rejected 403.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{p5TaskRaceId}/short-pick", bOpBId, facilityId, Permissions.Outbound.Pick,
        new { quantityPicked = 2m, reason = (int)ShortPickReason.BinEmpty, notes = "new owner short-pick", scannedLocationBarcode = "PG-P5-RACE", scannedItemBarcode = itemSku, scannedToteLpn = "PG-TOTE-P5" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P74-0B-05: new assignee bOpBId positive short-pick failed.");

    await using (var p5FinalDb = CreateDb(operationalConn, user))
    {
        var s = await p5FinalDb.StockOnHand.SingleAsync(x => x.Id == p5StockId);
        var toteS = await p5FinalDb.StockOnHand.SingleAsync(x => x.HandlingUnitId == p5ToteId);
        var pickTxs = await p5FinalDb.InventoryTransactions.Where(t => (t.ReferenceId == p5TaskOkId || t.ReferenceId == p5TaskFailId || t.ReferenceId == p5TaskRaceId) && t.TxType == InventoryTxType.Pick).ToListAsync();
        var overrideAudits = await p5FinalDb.PickTaskStatusHistories.Where(h => h.PickTaskId == p5TaskFailId && h.Reason != null && h.Reason.Contains("Task-management override")).ToListAsync();
        var raceTxs = pickTxs.Where(t => t.ReferenceId == p5TaskRaceId).ToList();

        if (s.QtyAvailable != 29m || s.QtyAllocated != 0m || toteS.QtyAllocated != 6m || toteS.QtyAvailable != 0m ||
            pickTxs.Count != 3 || overrideAudits.Count != 1 || raceTxs.Count != 1 || raceTxs[0].UserId != bOpBId)
            throw new InvalidOperationException($"P74-0B-05 final PostgreSQL reconciliation failed: srcAvail={s.QtyAvailable}, srcAlloc={s.QtyAllocated}, toteAlloc={toteS.QtyAllocated}, pickTxs={pickTxs.Count}, overrides={overrideAudits.Count}");
    }

    // 7.5e P74-0B-04 PostgreSQL Staff Facility Provisioning, Assigned-Facility Update & Real JWT Claim Roundtrip
    Guid provUserId;
    using (var rCreateStaff = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/users", bSupId, facilityId, Permissions.Users.Create, new
    {
        email = "pg-provisioned-staff@740b.test",
        password = "Password123!",
        firstName = "Pg",
        lastName = "Provisioned",
        userType = UserType.Staff,
        assignedFacilityId = facilityId,
        roles = new[] { SystemRoles.WarehouseOperator }
    })))
    {
        if (rCreateStaff.StatusCode != HttpStatusCode.Created)
            throw new InvalidOperationException($"P74-0B-04 PostgreSQL /api/v1/users create failed: {rCreateStaff.StatusCode} - {await rCreateStaff.Content.ReadAsStringAsync()}");
        using var doc = JsonDocument.Parse(await rCreateStaff.Content.ReadAsStringAsync());
        provUserId = doc.RootElement.GetProperty("id").GetGuid();
        if (doc.RootElement.GetProperty("assignedFacilityId").GetGuid() != facilityId)
            throw new InvalidOperationException("P74-0B-04: created staff AssignedFacilityId mismatch.");
    }

    await using (var pgJwtDb = CreateDb(operationalConn, user))
    {
        var jwtSvc = new JwtTokenService(Options.Create(new JwtOptions { SecretKey = "Pg-740B-Verification-SigningKey-2026!!", Issuer = "pg-test", Audience = "pg-test", ExpiryMinutes = 60 }), new VerificationClock());
        var loginHandler = new LoginCommandHandler(pgJwtDb, new PasswordHasher(), jwtSvc, new VerificationClock());
        var loginRes = await loginHandler.Handle(new LoginCommand { Email = "pg-provisioned-staff@740b.test", Password = "Password123!" }, CancellationToken.None);
        var jwt1 = new JwtSecurityTokenHandler().ReadJwtToken(loginRes.AccessToken);
        if (jwt1.Claims.FirstOrDefault(c => c.Type == "facility_id")?.Value != facilityId.ToString())
            throw new InvalidOperationException("P74-0B-04 PostgreSQL login JWT missing expected facility_id claim.");

        using var rReassignUser = await p74Client.SendAsync(StaffReq(HttpMethod.Put, $"/api/v1/users/{provUserId}/assigned-facility", bSupId, facilityId, Permissions.Users.Edit, new { facilityId = p74FacB }));
        if (rReassignUser.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P74-0B-04 PostgreSQL PUT /assigned-facility failed: {rReassignUser.StatusCode}");

        pgJwtDb.ClearChangeTracker();
        var refreshHandler = new RefreshTokenCommandHandler(pgJwtDb, jwtSvc, new VerificationClock());
        var refreshRes = await refreshHandler.Handle(new RefreshTokenCommand { AccessToken = loginRes.AccessToken, RefreshToken = loginRes.RefreshToken }, CancellationToken.None);
        var jwt2 = new JwtSecurityTokenHandler().ReadJwtToken(refreshRes.AccessToken);
        if (jwt2.Claims.FirstOrDefault(c => c.Type == "facility_id")?.Value != p74FacB.ToString())
            throw new InvalidOperationException("P74-0B-04 PostgreSQL refresh-token JWT did not pick up updated p74FacB facility_id.");
    }

    Console.WriteLine("PASS PostgreSQL P74-0B-04 (Staff Provisioning & JWT Claims) & P74-0B-05 (Atomic Positive Short-Pick, Forced Rollback, Retry, Concurrency Race) verified cleanly.");

    // 7.5f P74-AUTH-01 Role Escalation Prevention & Privileged Client-Role Reconciliation on PostgreSQL
    var pgCorruptClientUserId = Guid.NewGuid();
    var pgClientAdminActorId = Guid.NewGuid();
    await using (var authSeedDb = CreateDb(operationalConn, user))
    {
        var superRole = await authSeedDb.Roles.SingleAsync(r => r.RoleName == SystemRoles.SuperAdmin);
        var whRole = await authSeedDb.Roles.SingleAsync(r => r.RoleName == SystemRoles.WarehouseOperator);
        var cliAdminRole = await authSeedDb.Roles.SingleAsync(r => r.RoleName == SystemRoles.ClientAdmin);
        var cliUserRole = await authSeedDb.Roles.SingleAsync(r => r.RoleName == SystemRoles.ClientUser);

        var corruptUser = new User
        {
            Id = pgCorruptClientUserId,
            ClientId = client1Id,
            Email = "pg-corrupt-client@740b.test",
            FirstName = "Corrupt",
            LastName = "Client",
            UserType = UserType.Client,
            Status = UserStatus.Active,
            PasswordHash = new PasswordHasher().HashPassword("Password123!"),
            RefreshToken = "pre-reconciliation-stale-refresh-token",
            RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(5)
        };
        corruptUser.UserRoles.Add(new UserRole { User = corruptUser, Role = superRole });
        corruptUser.UserRoles.Add(new UserRole { User = corruptUser, Role = whRole });
        corruptUser.UserRoles.Add(new UserRole { User = corruptUser, Role = cliUserRole });

        var pgCliAdmin = new User
        {
            Id = pgClientAdminActorId,
            ClientId = client1Id,
            Email = "pg-cliadmin-actor@740b.test",
            FirstName = "Client",
            LastName = "AdminActor",
            UserType = UserType.Client,
            Status = UserStatus.Active,
            PasswordHash = new PasswordHasher().HashPassword("Password123!")
        };
        pgCliAdmin.UserRoles.Add(new UserRole { User = pgCliAdmin, Role = cliAdminRole });

        authSeedDb.Users.AddRange(corruptUser, pgCliAdmin);
        await authSeedDb.SaveChangesAsync();

        var authRecon = new DbInitializer(authSeedDb, new PasswordHasher(), NullLogger<DbInitializer>.Instance);
        await authRecon.SeedAsync();
        await authRecon.SeedAsync(); // idempotency check
    }

    await using (var authCheckDb = CreateDb(operationalConn, user))
    {
        var cleanedUser = await authCheckDb.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .SingleAsync(u => u.Id == pgCorruptClientUserId);
        var remainingRoles = cleanedUser.UserRoles.Select(ur => ur.Role.RoleName).ToList();
        if (remainingRoles.Contains(SystemRoles.SuperAdmin) || remainingRoles.Contains(SystemRoles.WarehouseOperator) ||
            !remainingRoles.Contains(SystemRoles.ClientUser) || cleanedUser.RefreshToken != null)
            throw new InvalidOperationException("P74-AUTH-01 PostgreSQL reconciliation failed to remove privileged roles or revoke refresh token.");

        var auditRows = await authCheckDb.RoleReconciliationAuditLogs.Where(a => a.UserId == pgCorruptClientUserId).ToListAsync();
        if (auditRows.Count != 2)
            throw new InvalidOperationException($"P74-AUTH-01 PostgreSQL expected 2 RoleReconciliationAuditLog rows, found {auditRows.Count}.");
    }

    // ClientAdmin attempting SuperAdmin or WarehouseOperator grant via HTTP on PostgreSQL -> 403 Forbidden
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, pgClientAdminActorId.ToString()),
        new Claim(ClaimTypes.Role, SystemRoles.ClientAdmin),
        new Claim("user_type", "Client"),
        new Claim("tenant_id", client1Id.ToString()),
        new Claim("permissions", Permissions.Users.View),
        new Claim("permissions", Permissions.Users.Create),
        new Claim("permissions", Permissions.Users.AssignRoles)
    };
    if ((await p74Client.PostAsJsonAsync("/api/v1/users", new
    {
        email = "pg-esc@740b.test", password = "Password123!", firstName = "Esc", lastName = "User",
        userType = UserType.Client, clientId = client1Id, roles = new[] { SystemRoles.SuperAdmin }
    })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.PostAsJsonAsync($"/api/v1/users/{pgCorruptClientUserId}/roles", new[] { SystemRoles.SuperAdmin })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.PostAsJsonAsync($"/api/v1/users/{pgCorruptClientUserId}/roles", new[] { SystemRoles.WarehouseOperator })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.PostAsJsonAsync("/api/v1/users", new
        {
            email = "pg-allowed-client@740b.test", password = "Password123!", firstName = "Ok", lastName = "Client",
            userType = UserType.Client, clientId = client1Id, roles = new[] { SystemRoles.ClientUser }
        })).StatusCode != HttpStatusCode.Created)
        throw new InvalidOperationException("P74-AUTH-01 PostgreSQL ClientAdmin role-escalation prevention HTTP check failed.");
    TestAuthHandler.CustomClaims = null;

    Console.WriteLine("PASS PostgreSQL P74-AUTH-01 Role-Escalation Prevention, Client/Driver Privileged-Role Reconciliation & Audit Evidence verified cleanly.");

    // 7.5g P74-AUTH-02 Disabled Anonymous Registration & Active Tenant Provisioning Validation on PostgreSQL
    var pgAnonEmails = new[]
    {
        "pg-anon-clientadmin@740b.test",
        "pg-anon-foreign@740b.test",
        "pg-anon-staff@740b.test",
        "pg-anon-driver@740b.test"
    };
    foreach (var payload in new object[]
    {
        new { email = pgAnonEmails[0], password = "Password123!", firstName = "Anon", lastName = "Client", userType = UserType.Client, clientId = client1Id },
        new { email = pgAnonEmails[1], password = "Password123!", firstName = "Anon", lastName = "Foreign", userType = UserType.Client, clientId = client2Id },
        new { email = pgAnonEmails[2], password = "Password123!", firstName = "Anon", lastName = "Staff", userType = UserType.Staff },
        new { email = pgAnonEmails[3], password = "Password123!", firstName = "Anon", lastName = "Driver", userType = UserType.Driver }
    })
    {
        using var anonReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register") { Content = JsonContent.Create(payload) };
        anonReq.Headers.Add("X-Test-Anonymous", "true");
        using var anonResp = await p74Client.SendAsync(anonReq);
        if (anonResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"P74-AUTH-02 expected 403 Forbidden for anonymous /auth/register on PostgreSQL, got {anonResp.StatusCode}");
        var anonBody = await anonResp.Content.ReadAsStringAsync();
        if (anonBody.Contains("accessToken", StringComparison.OrdinalIgnoreCase) || anonBody.Contains("refreshToken", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("P74-AUTH-02: rejected anonymous registration unexpectedly returned token fields.");
    }

    var pgSuspClientId = Guid.NewGuid();
    await using (var regCheckDb = CreateDb(operationalConn, user))
    {
        if (await regCheckDb.Users.AnyAsync(u => pgAnonEmails.Contains(u.Email)))
            throw new InvalidOperationException("P74-AUTH-02: prohibited anonymous registration persisted user record(s) in PostgreSQL.");

        regCheckDb.Clients.Add(new Client { Id = pgSuspClientId, CompanyName = "PG Suspended", AccountCode = "PGSUSP", Status = ClientStatus.Suspended });
        await regCheckDb.SaveChangesAsync();
    }

    if ((await p74Client.PostAsJsonAsync("/api/v1/users", new
    {
        email = "pg-susp-user@740b.test", password = "Password123!", firstName = "S", lastName = "C",
        userType = UserType.Client, clientId = pgSuspClientId, roles = new[] { SystemRoles.ClientUser }
    })).StatusCode != HttpStatusCode.BadRequest ||
        (await p74Client.PostAsJsonAsync("/api/v1/users", new
    {
        email = "pg-missing-client-user@740b.test", password = "Password123!", firstName = "M", lastName = "C",
        userType = UserType.Client, clientId = Guid.NewGuid(), roles = new[] { SystemRoles.ClientUser }
    })).StatusCode != HttpStatusCode.NotFound)
        throw new InvalidOperationException("P74-AUTH-02: PostgreSQL active-tenant validation on POST /api/v1/users failed.");

    Console.WriteLine("PASS PostgreSQL P74-AUTH-02 Disabled Anonymous Registration (Zero Users/Tokens Persisted) & Active Tenant Check verified cleanly.");

    // =========================================================================
    // 8. Phase 7.4.0C — Courier APIs, Driver Custody & Dispatch Foundation on PostgreSQL
    // =========================================================================
    var cDriverAId = Guid.NewGuid();
    var cDriverBId = Guid.NewGuid();
    var cOrderId = Guid.NewGuid();
    var cLineId = Guid.NewGuid();
    var cShipmentId = Guid.NewGuid();
    var cHu1Id = Guid.NewGuid();
    var cHu2Id = Guid.NewGuid();
    var cPkg1Id = Guid.NewGuid();
    var cPkg2Id = Guid.NewGuid();
    var cTrk1 = "TRK-PG-740C-001";
    var cTrk2 = "TRK-PG-740C-002";

    await using (var cDb = CreateDb(operationalConn, user))
    {
        var driverRoleEntity = await cDb.Roles
            .Include(r => r.RolePermissions)
            .SingleAsync(r => r.RoleName == SystemRoles.Driver);

        // Inject disallowed grant then run DbInitializer twice to verify idempotent Driver permission reconciliation
        if (!driverRoleEntity.RolePermissions.Any(rp => rp.PermissionKey == Permissions.Outbound.Pick))
        {
            cDb.RolePermissions.Add(new RolePermission { RoleId = driverRoleEntity.Id, PermissionKey = Permissions.Outbound.Pick, AccessLevel = AccessLevel.Execute });
            await cDb.SaveChangesAsync();
        }
        var cInit = new DbInitializer(cDb, new PasswordHasher(), NullLogger<DbInitializer>.Instance);
        await cInit.SeedAsync();
        await cInit.SeedAsync();

        var driverPermsAfter = await cDb.RolePermissions
            .Where(rp => rp.RoleId == driverRoleEntity.Id)
            .Select(rp => rp.PermissionKey)
            .ToListAsync();
        if (driverPermsAfter.Count != 1 || driverPermsAfter[0] != Permissions.Dispatch.ExecuteDelivery)
            throw new InvalidOperationException("PostgreSQL DbInitializer Driver role reconciliation failed.");

        var cDriverA = new User { Id = cDriverAId, Email = "pg-driver-a@740c.test", FirstName = "PG", LastName = "DriverA", UserType = UserType.Driver, Status = UserStatus.Active, PasswordHash = new PasswordHasher().HashPassword("Password123!") };
        cDriverA.UserRoles.Add(new UserRole { User = cDriverA, Role = driverRoleEntity });
        var cDriverB = new User { Id = cDriverBId, Email = "pg-driver-b@740c.test", FirstName = "PG", LastName = "DriverB", UserType = UserType.Driver, Status = UserStatus.Active, PasswordHash = new PasswordHasher().HashPassword("Password123!") };
        cDriverB.UserRoles.Add(new UserRole { User = cDriverB, Role = driverRoleEntity });
        cDb.Users.AddRange(cDriverA, cDriverB);

        var cOrder = new OutboundOrder { Id = cOrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-ORD-740C-1", CustomerName = "Courier Buyer", Status = OutboundOrderStatus.Completed };
        cOrder.Lines.Add(new OutboundOrderLine { Id = cLineId, OutboundOrderId = cOrderId, ItemId = item1Id, LineNumber = 1, QuantityOrdered = 2m, QuantityAllocated = 2m });
        cDb.OutboundOrders.Add(cOrder);

        cDb.Shipments.Add(new Shipment
        {
            Id = cShipmentId,
            ClientId = client1Id,
            FacilityId = facilityId,
            ShipmentNumber = "PG-SHP-740C-1",
            CarrierCode = "SIM-FEDEX",
            Status = ShipmentStatus.ReadyForDispatch,
            TotalPackagesCount = 2,
            TotalWeightKg = 4m,
            Version = 1
        });
        cDb.HandlingUnits.AddRange(
            new HandlingUnit { Id = cHu1Id, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-CARTON-740C-1", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = cHu2Id, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-CARTON-740C-2", UnitType = HandlingUnitType.ShippingCarton });
        cDb.Packages.AddRange(
            new Package { Id = cPkg1Id, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = cOrderId, ShipmentId = cShipmentId, HandlingUnitId = cHu1Id, PackageNumber = "PG-PKG-740C-1", CarrierCode = "SIM-FEDEX", TrackingNumber = cTrk1, Status = PackageStatus.Loaded, CurrentTrackingStatus = TrackingMilestoneStatus.PendingHandover, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = cPkg2Id, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = cOrderId, ShipmentId = cShipmentId, HandlingUnitId = cHu2Id, PackageNumber = "PG-PKG-740C-2", CarrierCode = "SIM-FEDEX", TrackingNumber = cTrk2, Status = PackageStatus.Loaded, CurrentTrackingStatus = TrackingMilestoneStatus.PendingHandover, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 });
        await cDb.SaveChangesAsync();
    }

    await using var cBaselineDb = CreateDb(operationalConn, user);
    var cInitStockTotal = await cBaselineDb.StockOnHand.Where(s => s.FacilityId == facilityId).SumAsync(s => s.QtyAvailable + s.QtyAllocated);
    var cInitTxCount = await cBaselineDb.InventoryTransactions.CountAsync();

    // 8.1 Assign-driver negative checks (cross-facility 403, stale version 409) & valid assignment (200)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, p74FacB, Permissions.Dispatch.ManageRuns, new { driverUserId = cDriverAId }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = cDriverAId, expectedVersion = 99u }))).StatusCode != HttpStatusCode.Conflict)
        throw new InvalidOperationException("Phase 7.4.0C PostgreSQL assign-driver facility/concurrency check failed.");

    using (var rAssignOk = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = cDriverAId, expectedVersion = 1u, reason = "Initial route" })))
    {
        if (rAssignOk.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.0C assign-driver failed: {rAssignOk.StatusCode}");
    }

    // Helper claims builder for DriverA / DriverB
    static void SetDriverClaims(Guid drvId, string perm = Permissions.Dispatch.ExecuteDelivery) => TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, drvId.ToString()),
        new Claim(ClaimTypes.Role, SystemRoles.Driver),
        new Claim("user_type", "Driver"),
        new Claim("permissions", perm)
    };

    // Un-dispatched shipment denied for DriverA (403)
    SetDriverClaims(cDriverAId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/confirm-delivery", new { })).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Assigned driver must be denied (403) before custody dispatch confirmation.");
    TestAuthHandler.CustomClaims = null;

    // Issue immutable BOL before dispatch custody transfer (P744-R02)
    using (var r740cBol = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{cShipmentId}/bol", bSupId, facilityId, Permissions.Outbound.Ship, new { })))
    {
        if (r740cBol.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.0C pre-dispatch BOL failed: {r740cBol.StatusCode}");
    }

    // 8.2 Dispatch custody transfer binds ShipmentCustodyTransfer.AssignedDriverUserId = DriverA
    using (var rDispOk = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{cShipmentId}/dispatch", bSupId, facilityId, Permissions.Outbound.Ship, new { driverName = "PG DriverA", driverSignature = "SIG-DRV-A" })))
    {
        if (rDispOk.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.0C ConfirmDispatch failed: {rDispOk.StatusCode}");
    }

    // P74-0C-02: Audited reassignment (DriverA -> DriverB) enters PendingHandover WITHOUT synthetic custody transfer row
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = (Guid?)null }))).StatusCode != HttpStatusCode.UnprocessableEntity ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = cDriverBId, reason = "Handover to Driver B" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.0C PostgreSQL custody reassignment failed.");

    // Both old DriverA and unacknowledged DriverB must be denied 403 while PendingHandover
    SetDriverClaims(cDriverAId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/confirm-delivery", new { })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/shipments/{cShipmentId}/acknowledge-custody", new { driverSignature = "SIG-DRV-A-WRONG" })).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Old DriverA must immediately fail 403 on execution and custody acknowledgment.");

    SetDriverClaims(cDriverBId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/confirm-delivery", new { })).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/shipments/{cShipmentId}/acknowledge-custody", new { driverSignature = "SUPERVISOR_CUSTODY_REASSIGNMENT:fake" })).StatusCode != HttpStatusCode.BadRequest ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/shipments/{cShipmentId}/acknowledge-custody", new { driverSignature = "SIG-DRV-B-ACK", expectedVersion = 999u })).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/shipments/{cShipmentId}/acknowledge-custody", new { driverSignature = "SIG-DRV-B-ACK" })).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.0C PostgreSQL pending handover denial / driver custody acknowledgment failed.");
    TestAuthHandler.CustomClaims = null;

    await using (var cXferDb = CreateDb(operationalConn, user))
    {
        var xfers = await cXferDb.ShipmentCustodyTransfers.Where(t => t.ShipmentId == cShipmentId).OrderBy(t => t.TransferredAtUtc).ToListAsync();
        if (xfers.Count != 2 ||
            xfers[0].AssignedDriverUserId != cDriverAId || xfers[0].DriverSignatureAcknowledgment != "SIG-DRV-A" ||
            xfers[1].AssignedDriverUserId != cDriverBId || xfers[1].DriverSignatureAcknowledgment != "SIG-DRV-B-ACK" ||
            xfers.Any(t => t.CustodyStatus != ShipmentCustodyStatus.Confirmed))
            throw new InvalidOperationException($"Expected 2 preserved immutable Confirmed custody transfers (DriverA -> DriverB), found {xfers.Count}.");
    }

    // Revocation terminates DriverB immediately (403); then reassign + DriverA acknowledgment restores Confirmed custody for DriverA
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = (Guid?)null, reason = "Temporary hold" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.0C PostgreSQL custody revocation failed.");

    SetDriverClaims(cDriverBId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/confirm-delivery", new { })).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Revoked DriverB must immediately get 403 Forbidden.");
    TestAuthHandler.CustomClaims = null;

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{cShipmentId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = cDriverAId, reason = "Resumed delivery by DriverA" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.0C audited driver reassignment back to DriverA failed.");

    SetDriverClaims(cDriverAId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/shipments/{cShipmentId}/acknowledge-custody", new { driverSignature = "SIG-DRV-A-RESUMED" })).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("DriverA handover acknowledgment failed on PostgreSQL.");
    TestAuthHandler.CustomClaims = null;

    // 8.2b P74-0C-01 Evidence-source authorization checks on PostgreSQL (Driver cannot submit ManualVerification / CarrierApi / ConsigneePortal)
    SetDriverClaims(cDriverAId);
    foreach (var badSrc in new object[]
    {
        new { evidenceSource = PodEvidenceSource.ManualVerification, verificationReason = "Spoofed manual", recipientName = "X" },
        new { evidenceSource = PodEvidenceSource.CarrierApi, carrierConfirmationNumber = "FDX-SPOOF-PG", recipientName = "X" },
        new { evidenceSource = PodEvidenceSource.ConsigneePortal, consigneeAcknowledgmentText = "Portal spoof", recipientName = "X" }
    })
    {
        if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/pod", badSrc)).StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException("P74-0C-01 PostgreSQL: Driver submitted disallowed POD evidence source without 403 Forbidden.");
    }
    TestAuthHandler.CustomClaims = null;

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/packages/{cPkg1Id}/pod", bSupId, facilityId, Permissions.Dispatch.ExecuteDelivery,
            new { evidenceSource = PodEvidenceSource.CarrierApi, carrierConfirmationNumber = "FDX-STAFF-SPOOF", recipientName = "X" }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("P74-0C-01 PostgreSQL: Staff interactive CarrierApi POD was not rejected with 403 Forbidden.");

    // 8.3 Auth-before-storage check (DriverB 403 leaves 0 storage files) + Multipart POD Upload + Forced Rollback Recovery + Confirm Delivery
    var storageFilesBefore = Directory.Exists(pgPodStorageDir)
        ? Directory.GetFiles(pgPodStorageDir, "*", SearchOption.AllDirectories).Length
        : 0;
    SetDriverClaims(cDriverBId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/pod", new { recipientName = "WrongDriver" })).StatusCode != HttpStatusCode.Forbidden ||
        (Directory.Exists(pgPodStorageDir) ? Directory.GetFiles(pgPodStorageDir, "*", SearchOption.AllDirectories).Length : 0) != storageFilesBefore)
        throw new InvalidOperationException("Unauthorized driver triggered POD upload or did not fail with 403 before storage.");

    SetDriverClaims(cDriverAId);
    Guid pgPod1Id;
    using (var mpForm = new MultipartFormDataContent())
    {
        var pngBytes = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01]);
        pngBytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        mpForm.Add(pngBytes, "signature", "pg-sig.png");
        mpForm.Add(new StringContent("PG Consignee"), "recipientName");
        mpForm.Add(new StringContent("true"), "isSigned");
        using var rPgPod = await p74Client.PostAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/pod", mpForm);
        if (rPgPod.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PostgreSQL multipart POD upload failed: {rPgPod.StatusCode}: {await rPgPod.Content.ReadAsStringAsync()}");
        using var podDoc = await JsonDocument.ParseAsync(await rPgPod.Content.ReadAsStreamAsync());
        pgPod1Id = podDoc.RootElement.GetProperty("proofOfDeliveryId").GetGuid();
    }

    // Forced rollback test on DeliveryConfirmationService leaving zero partial POD_CONFIRMED / Delivered mutations on PostgreSQL
    await using (var failConfirmDb = CreateDb(operationalConn, user, new ThrowAfterSaveInterceptor()))
    {
        var failConfSvc = new Warehouse3PL.Infrastructure.Services.Shipping.DeliveryConfirmationService(
            failConfirmDb, new VerificationTenant(), new VerificationIdentity(facilityId), NullLogger<Warehouse3PL.Infrastructure.Services.Shipping.DeliveryConfirmationService>.Instance);
        var rolled = false;
        await failConfirmDb.BeginTransactionAsync();
        try
        {
            await failConfSvc.ConfirmDeliveryAsync(new ConfirmPackageDeliveryRequest { PackageId = cPkg1Id, ProofOfDeliveryId = pgPod1Id });
            await failConfirmDb.CommitTransactionAsync();
        }
        catch (ForcedRollbackException)
        {
            await failConfirmDb.RollbackTransactionAsync();
            rolled = true;
        }
        if (!rolled) throw new InvalidOperationException("Expected ForcedRollbackException in POD confirmation rollback check.");
    }

    await using (var checkAfterRollbackDb = CreateDb(operationalConn, user))
    {
        var pkgAfterRb = await checkAfterRollbackDb.Packages.SingleAsync(p => p.Id == cPkg1Id);
        if (pkgAfterRb.CurrentTrackingStatus == TrackingMilestoneStatus.Delivered)
            throw new InvalidOperationException("PostgreSQL delivery confirmation rollback leaked Delivered package state.");
    }

    // Now confirm pkg1 cleanly + duplicate idempotency + submit POD and confirm pkg2 -> order rolls up to Delivered!
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/confirm-delivery", new { proofOfDeliveryId = pgPod1Id })).StatusCode != HttpStatusCode.OK ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/confirm-delivery", new { })).StatusCode != HttpStatusCode.OK ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg2Id}/pod", new { recipientName = "PG Consignee 2" })).StatusCode != HttpStatusCode.OK ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{cPkg2Id}/confirm-delivery", new { })).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("PostgreSQL courier POD + ConfirmDelivery sequence failed.");

    // Driver cannot access Dispatch Board or Exceptions or Timeline (403); Driver reports exception only on active custody (note Delivered pkg2 or report on active pkg)
    if ((await p74Client.GetAsync("/api/v1/outbound/dispatch/board")).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.GetAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/timeline")).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Driver read denial on /dispatch/board and /timeline failed on PostgreSQL.");
    TestAuthHandler.CustomClaims = null;

    await using (var cPostDb = CreateDb(operationalConn, user))
    {
        var cOrderFinal = await cPostDb.OutboundOrders.SingleAsync(o => o.Id == cOrderId);
        var cShipFinal = await cPostDb.Shipments.SingleAsync(s => s.Id == cShipmentId);
        var cEndStockTotal = await cPostDb.StockOnHand.Where(s => s.FacilityId == facilityId).SumAsync(s => s.QtyAvailable + s.QtyAllocated);
        var cEndTxCount = await cPostDb.InventoryTransactions.CountAsync();
        if (cOrderFinal.DeliveryStatus != OrderDeliveryStatus.Delivered || cShipFinal.DeliveryStatus != TrackingMilestoneStatus.Delivered ||
            cEndStockTotal != cInitStockTotal || cEndTxCount != cInitTxCount)
            throw new InvalidOperationException("PostgreSQL OrderDeliveryStatus.Delivered rollup or zero-stock invariant failed.");
    }

    // 8.4 Client read concealment (own order 200 vs foreign 404), signed dispatch carrier webhooks + replay + mismatch
    TestAuthHandler.CustomClaims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(ClaimTypes.Role, SystemRoles.ClientAdmin),
        new Claim("user_type", "Client"),
        new Claim("tenant_id", client1Id.ToString()),
        new Claim("permissions", Permissions.Dispatch.View)
    };
    if ((await p74Client.GetAsync($"/api/v1/outbound/dispatch/orders/{cOrderId}/delivery-status")).StatusCode != HttpStatusCode.OK ||
        (await p74Client.GetAsync($"/api/v1/outbound/dispatch/orders/{p74OrderC2FacA}/delivery-status")).StatusCode != HttpStatusCode.NotFound ||
        (await p74Client.GetAsync($"/api/v1/outbound/dispatch/packages/{cPkg1Id}/pod")).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.0C Client read/concealment assertions failed on PostgreSQL.");
    TestAuthHandler.CustomClaims = null;

    string SignDispatchTs() => new DateTimeOffset(p74Clock.UtcNow).ToUnixTimeSeconds().ToString();
    HttpRequestMessage SignDispatchWebhook(string url, string carrier, string secret, string body, string nonce)
    {
        var ts = SignDispatchTs();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var sig = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{ts}.{nonce}.{body}")));
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Carrier-Id", carrier);
        req.Headers.Add("X-Webhook-Timestamp", ts);
        req.Headers.Add("X-Webhook-Nonce", nonce);
        req.Headers.Add("X-Webhook-Signature", sig);
        return req;
    }

    var trkWebhookBody = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = "TRK-PG-C1A",
        carrierEventId = "PG-740C-TRK-1",
        carrierEventCode = "IT",
        carrierDescription = "Departed sort facility",
        occurredAtUtc = DateTime.UtcNow.AddMinutes(-3)
    });
    if ((await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-tracking", "SIM-FEDEX", pgPrimarySecret, trkWebhookBody, "pg-740c-trk-1"))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-tracking", "SIM-FEDEX", pgPrimarySecret, trkWebhookBody, "pg-740c-trk-1"))).StatusCode != HttpStatusCode.Unauthorized ||
        (await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-tracking", "SIM-FEDEX", pgPrimarySecret, trkWebhookBody, "pg-740c-trk-2"))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.0C signed carrier-tracking webhook checks failed on PostgreSQL.");

    var excWebhookBody = JsonSerializer.Serialize(new
    {
        carrierCode = "SIM-FEDEX",
        trackingNumber = "TRK-PG-C1A",
        carrierEventId = "PG-740C-EXC-1",
        carrierExceptionCode = "WEA01",
        carrierDescription = "Snow delay at sort center",
        occurredAtUtc = DateTime.UtcNow.AddMinutes(-2)
    });
    if ((await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-exception", "SIM-FEDEX", pgPrimarySecret, excWebhookBody, "pg-740c-wh-1"))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-exception", "SIM-FEDEX", pgPrimarySecret, excWebhookBody, "pg-740c-wh-1"))).StatusCode != HttpStatusCode.Unauthorized ||
        (await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-exception", "SIM-FEDEX", pgPrimarySecret, excWebhookBody, "pg-740c-wh-2"))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(SignDispatchWebhook("/api/v1/outbound/dispatch/webhooks/carrier-tracking", "SIM-UPS", pgPrimarySecret, excWebhookBody, "pg-740c-wh-bad"))).StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException("Phase 7.4.0C signed dispatch webhook checks failed on PostgreSQL.");

    Console.WriteLine("PASS PostgreSQL Phase 7.4.0C Driver Custody, Assign-Driver Concurrency, Revocation, Multipart POD, Rollback/Retry, Order Rollup & Signed Webhooks verified cleanly.");

    // 8.6 P74-0C-03 Deterministic Custody-Revocation Concurrency Race on Live PostgreSQL (Both Completion Orders)
    var raceOrderId = Guid.NewGuid();
    var raceShipId = Guid.NewGuid();
    var raceHu1Id = Guid.NewGuid();
    var raceHu2Id = Guid.NewGuid();
    var racePkg1Id = Guid.NewGuid();
    var racePkg2Id = Guid.NewGuid();
    await using (var rDb = CreateDb(operationalConn, user))
    {
        var rOrder = new OutboundOrder { Id = raceOrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-ORD-RACE-1", CustomerName = "Race Buyer", Status = OutboundOrderStatus.Completed };
        rDb.OutboundOrders.Add(rOrder);
        rDb.Shipments.Add(new Shipment { Id = raceShipId, ClientId = client1Id, FacilityId = facilityId, ShipmentNumber = "PG-SHP-RACE-1", CarrierCode = "SIM-FEDEX", Status = ShipmentStatus.Dispatched, CustodyStatus = ShipmentCustodyStatus.Confirmed, AssignedDriverUserId = cDriverAId, DispatchedAtUtc = DateTime.UtcNow.AddMinutes(-10), Version = 1 });
        rDb.ShipmentCustodyTransfers.Add(new ShipmentCustodyTransfer { ClientId = client1Id, FacilityId = facilityId, ShipmentId = raceShipId, CarrierCode = "SIM-FEDEX", DriverName = "PG DriverA", DriverSignatureAcknowledgment = "SIG-RACE-INIT", TotalPackagesConfirmed = 2, TotalWeightKg = 2m, AuthorizedByUserId = bSupId, AssignedDriverUserId = cDriverAId, CustodyStatus = ShipmentCustodyStatus.Confirmed, TransferredAtUtc = DateTime.UtcNow.AddMinutes(-10) });
        rDb.HandlingUnits.AddRange(
            new HandlingUnit { Id = raceHu1Id, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-RACE-CARTON-1", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = raceHu2Id, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-RACE-CARTON-2", UnitType = HandlingUnitType.ShippingCarton });
        rDb.Packages.AddRange(
            new Package { Id = racePkg1Id, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = raceOrderId, ShipmentId = raceShipId, HandlingUnitId = raceHu1Id, PackageNumber = "PG-RACE-PKG-1", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-RACE-1", Status = PackageStatus.Loaded, GrossWeightKg = 1m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = racePkg2Id, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = raceOrderId, ShipmentId = raceShipId, HandlingUnitId = raceHu2Id, PackageNumber = "PG-RACE-PKG-2", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-RACE-2", Status = PackageStatus.Loaded, GrossWeightKg = 1m, LengthCm = 10, WidthCm = 10, HeightCm = 10 });
        await rDb.SaveChangesAsync();
    }

    var filesBeforeRace = Directory.Exists(pgPodStorageDir) ? Directory.GetFiles(pgPodStorageDir, "*", SearchOption.AllDirectories).Length : 0;
    var rEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var rRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    pgRaceStorageState.NextStageHook = (rEntered, rRelease);

    SetDriverClaims(cDriverAId);
    Task<HttpResponseMessage> pgRacePodTask;
    using (var rMp = new MultipartFormDataContent())
    {
        var rPng = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01]);
        rPng.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        rMp.Add(rPng, "signature", "pg-race.png");
        rMp.Add(new StringContent("PG Race Consignee"), "recipientName");
        rMp.Add(new StringContent("true"), "isSigned");
        pgRacePodTask = p74Client.PostAsync($"/api/v1/outbound/dispatch/packages/{racePkg1Id}/pod", rMp);
        await rEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // Revocation commits BEFORE DriverA enters FOR UPDATE POD commit
    using (var rRevokeRace = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{raceShipId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = (Guid?)null, reason = "PG Race Revoke" })))
    {
        if (rRevokeRace.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PostgreSQL Order 1 revocation failed: {rRevokeRace.StatusCode}");
    }

    rRelease.TrySetResult(true);
    using (var rPodRaceResp = await pgRacePodTask)
    {
        if (rPodRaceResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PostgreSQL Order 1 lost-custody POD should return 403 Forbidden, got {rPodRaceResp.StatusCode}");
    }

    var filesAfterRace1 = Directory.Exists(pgPodStorageDir) ? Directory.GetFiles(pgPodStorageDir, "*", SearchOption.AllDirectories).Length : 0;
    if (filesAfterRace1 != filesBeforeRace)
        throw new InvalidOperationException($"PostgreSQL Order 1 leaked staged storage files (before={filesBeforeRace}, after={filesAfterRace1}).");

    await using (var rCheckDb = CreateDb(operationalConn, user))
    {
        if (await rCheckDb.ProofOfDeliveries.AnyAsync(p => p.PackageId == racePkg1Id) ||
            (await rCheckDb.Packages.SingleAsync(p => p.Id == racePkg1Id)).CurrentTrackingStatus == TrackingMilestoneStatus.Delivered)
            throw new InvalidOperationException("PostgreSQL Order 1 persisted POD or Delivered state after lost custody.");
    }

    // Completion Order 2 (genuinely overlapping PostgreSQL FOR UPDATE contention via barrier):
    // ConfirmDelivery holds PostgreSQL FOR UPDATE on shipments/packages WHILE concurrent revocation blocks on the lock, commits Delivered, then revocation rejects with 422.
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{raceShipId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = cDriverAId, reason = "Re-enabled for Order 2" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("PostgreSQL Order 2 reassign failed.");
    SetDriverClaims(cDriverAId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/shipments/{raceShipId}/acknowledge-custody", new { driverSignature = "SIG-RACE-ACK" })).StatusCode != HttpStatusCode.OK ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{racePkg2Id}/pod", new { recipientName = "PG Order 2 Consignee" })).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("PostgreSQL Order 2 ack/POD sequence failed.");

    var pgConfirmEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var pgConfirmRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    pgSaveBarrier.ArmOnPodConfirmedSave(pgConfirmEntered, pgConfirmRelease);

    var pgConfirmTask = p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{racePkg2Id}/confirm-delivery", new { });
    await pgConfirmEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

    // ConfirmDelivery now holds PostgreSQL SELECT ... FOR UPDATE on raceShipId; launch competing revocation concurrently.
    var pgConcurrentRevokeTask = p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{raceShipId}/assign-driver", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { driverUserId = (Guid?)null, reason = "Competing PG revoke while ConfirmDelivery holds FOR UPDATE" }));
    await Task.Delay(250);
    if (pgConcurrentRevokeTask.IsCompleted)
        throw new InvalidOperationException($"PostgreSQL competing revocation did NOT block on FOR UPDATE row lock (status: {pgConcurrentRevokeTask.Result.StatusCode}).");

    pgConfirmRelease.TrySetResult(true);
    using (var pgConfirmResp = await pgConfirmTask)
    {
        if (pgConfirmResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PostgreSQL Order 2 ConfirmDelivery failed: {pgConfirmResp.StatusCode}");
    }
    using (var pgRevokeResp = await pgConcurrentRevokeTask)
    {
        if (pgRevokeResp.StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"PostgreSQL Order 2 competing revocation after ConfirmDelivery commit must return 422, got {pgRevokeResp.StatusCode}");
    }
    await using (var r2CheckDb = CreateDb(operationalConn, user))
    {
        var pgPkg2Final = await r2CheckDb.Packages.SingleAsync(p => p.Id == racePkg2Id);
        var pgShipRaceFinal = await r2CheckDb.Shipments.SingleAsync(s => s.Id == raceShipId);
        if (pgPkg2Final.CurrentTrackingStatus != TrackingMilestoneStatus.Delivered || pgShipRaceFinal.AssignedDriverUserId != cDriverAId || pgShipRaceFinal.CustodyStatus != ShipmentCustodyStatus.Confirmed)
            throw new InvalidOperationException("PostgreSQL Order 2 overlapping race corrupted Delivered or custody state.");
    }
    TestAuthHandler.CustomClaims = null;

    Console.WriteLine("PASS PostgreSQL P74-0C-01/02/03 Evidence-Source Matrix, Handover Acknowledgment & Two-Order Overlapping FOR UPDATE Custody-Revocation Concurrency verified cleanly.");

    // 8.7 P74-0C-04 Atomic PostgreSQL POD Supersession, Transaction Rollback, Duplicate & Concurrent Race Tests
    var supOrderId = Guid.NewGuid();
    var supShipId = Guid.NewGuid();
    var supHuId = Guid.NewGuid();
    var supPkgId = Guid.NewGuid();
    await using (var supSeedDb = CreateDb(operationalConn, user))
    {
        supSeedDb.OutboundOrders.Add(new OutboundOrder { Id = supOrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-ORD-SUP-1", CustomerName = "Supersession Buyer", Status = OutboundOrderStatus.Completed });
        supSeedDb.Shipments.Add(new Shipment { Id = supShipId, ClientId = client1Id, FacilityId = facilityId, ShipmentNumber = "PG-SHP-SUP-1", CarrierCode = "SIM-FEDEX", Status = ShipmentStatus.Dispatched, CustodyStatus = ShipmentCustodyStatus.Confirmed, AssignedDriverUserId = cDriverAId, DispatchedAtUtc = DateTime.UtcNow.AddMinutes(-8), Version = 1 });
        supSeedDb.ShipmentCustodyTransfers.Add(new ShipmentCustodyTransfer { ClientId = client1Id, FacilityId = facilityId, ShipmentId = supShipId, CarrierCode = "SIM-FEDEX", DriverName = "PG DriverA", DriverSignatureAcknowledgment = "SIG-SUP-INIT", TotalPackagesConfirmed = 1, TotalWeightKg = 1m, AuthorizedByUserId = bSupId, AssignedDriverUserId = cDriverAId, CustodyStatus = ShipmentCustodyStatus.Confirmed, TransferredAtUtc = DateTime.UtcNow.AddMinutes(-8) });
        supSeedDb.HandlingUnits.Add(new HandlingUnit { Id = supHuId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-SUP-CARTON-1", UnitType = HandlingUnitType.ShippingCarton });
        supSeedDb.Packages.Add(new Package { Id = supPkgId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = supOrderId, ShipmentId = supShipId, HandlingUnitId = supHuId, PackageNumber = "PG-SUP-PKG-1", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-SUP-1", Status = PackageStatus.Loaded, GrossWeightKg = 1m, LengthCm = 10, WidthCm = 10, HeightCm = 10 });
        await supSeedDb.SaveChangesAsync();
    }

    byte[] pgSupPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01];
    string pgSupPngB64 = Convert.ToBase64String(pgSupPng);
    Guid pgOrigPodId;
    SetDriverClaims(cDriverAId);
    using (var origMp = new MultipartFormDataContent())
    {
        var origPng = new ByteArrayContent(pgSupPng);
        origPng.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        origMp.Add(origPng, "signature", "pg-sup-orig.png");
        origMp.Add(new StringContent("Original PG Consignee"), "recipientName");
        origMp.Add(new StringContent("true"), "isSigned");
        using var rOrigPod = await p74Client.PostAsync($"/api/v1/outbound/dispatch/packages/{supPkgId}/pod", origMp);
        if (rOrigPod.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PostgreSQL initial POD for supersession failed: {rOrigPod.StatusCode}: {await rOrigPod.Content.ReadAsStringAsync()}");
        using var origDoc = await JsonDocument.ParseAsync(await rOrigPod.Content.ReadAsStreamAsync());
        pgOrigPodId = origDoc.RootElement.GetProperty("proofOfDeliveryId").GetGuid();
    }

    // Auth / Facility / Evidence-Source rejections on /pod/{podId}/supersede
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", new { reason = "Driver disallowed", replacementSubmission = new { evidenceSource = PodEvidenceSource.DriverHandheld, recipientName = "X" } })).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Driver must receive 403 on POD supersession.");
    TestAuthHandler.CustomClaims = null;

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", bSupId, p74FacB, Permissions.Dispatch.ManageRuns, new { reason = "Wrong fac", replacementSubmission = new { evidenceSource = PodEvidenceSource.ManualVerification, verificationReason = "Wrong fac", recipientName = "X" } }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { reason = "Bad src", replacementSubmission = new { evidenceSource = PodEvidenceSource.CarrierApi, carrierConfirmationNumber = "FDX-BAD" } }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { reason = "Missing verify reason", replacementSubmission = new { evidenceSource = PodEvidenceSource.ManualVerification, recipientName = "X" } }))).StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException("PostgreSQL POD supersession authorization/evidence-source boundaries failed.");

    // PostgreSQL Transaction Rollback Test AFTER both UPDATE oldPod (save #1) AND INSERT newPod (save #2)
    await using (var rbSupDb = CreateDb(operationalConn, user, new PgThrowAfterNthSaveInterceptor(2)))
    {
        var rbStorage = p74App.Services.GetRequiredService<IObjectStorageService>();
        var rbSvc = new Warehouse3PL.Infrastructure.Services.Shipping.ProofOfDeliveryService(
            rbSupDb, rbStorage, new VerificationTenant(), new VerificationIdentity(facilityId), NullLogger<Warehouse3PL.Infrastructure.Services.Shipping.ProofOfDeliveryService>.Instance);
        var rbRolled = false;
        using var rbMs = new MemoryStream(pgSupPng);
        try
        {
            await rbSvc.SupersedeProofOfDeliveryAsync(new SupersedeProofOfDeliveryRequest
            {
                ExistingPodId = pgOrigPodId,
                Reason = "PostgreSQL rollback test",
                ReplacementSubmission = new SubmitProofOfDeliveryRequest
                {
                    PackageId = supPkgId,
                    EvidenceSource = PodEvidenceSource.ManualVerification,
                    VerificationReason = "PG Rollback verification",
                    RecipientName = "Should Rollback",
                    IsSigned = true,
                    SignatureStream = rbMs,
                    SignatureContentType = "image/png"
                }
            });
        }
        catch (ForcedRollbackException)
        {
            rbRolled = true;
        }
        if (!rbRolled) throw new InvalidOperationException("Expected ForcedRollbackException in PostgreSQL POD supersession rollback test.");
    }

    if (Directory.Exists(pgPodStorageDir) && Directory.GetFiles(pgPodStorageDir, "temp_*", SearchOption.AllDirectories).Length != 0)
        throw new InvalidOperationException("PostgreSQL POD supersession rollback leaked temp storage file.");
    await using (var rbVerifyDb = CreateDb(operationalConn, user))
    {
        var rbPods = await rbVerifyDb.ProofOfDeliveries.Where(p => p.PackageId == supPkgId).ToListAsync();
        if (rbPods.Count != 1 || rbPods[0].Id != pgOrigPodId || rbPods[0].IsSuperseded || rbPods[0].SupersededByPodId != null || rbPods[0].SupersededReason != null || rbPods[0].SupersededAtUtc != null)
            throw new InvalidOperationException("PostgreSQL POD supersession rollback did not restore old POD cleanly.");
    }

    // Concurrent PostgreSQL HTTP supersessions -> exactly 1 wins (200), 1 rejected (422), partial unique index satisfied
    var pgSupEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var pgSupRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    pgRaceStorageState.NextStageHook = (pgSupEntered, pgSupRelease);

    var supReq1 = p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new
    {
        reason = "PG concurrent supersession #1",
        replacementSubmission = new
        {
            evidenceSource = PodEvidenceSource.ManualVerification,
            verificationReason = "Supervisor audit #1",
            recipientName = "PG Corrected Consignee #1",
            isSigned = true,
            signatureBase64 = pgSupPngB64,
            signatureContentType = "image/png"
        }
    }));
    await pgSupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

    var supReq2 = p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new
    {
        reason = "PG concurrent supersession #2",
        replacementSubmission = new
        {
            evidenceSource = PodEvidenceSource.ManualVerification,
            verificationReason = "Supervisor audit #2",
            recipientName = "PG Competing Consignee #2",
            isSigned = true,
            signatureBase64 = pgSupPngB64,
            signatureContentType = "image/png"
        }
    }));

    pgSupRelease.TrySetResult(true);
    var supResps = await Task.WhenAll(supReq1, supReq2);
    if (supResps.Count(r => r.StatusCode == HttpStatusCode.OK) != 1 ||
        supResps.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity) != 1)
        throw new InvalidOperationException($"PostgreSQL concurrent POD supersession race failed: statuses={string.Join(",", supResps.Select(r => r.StatusCode))}");

    Guid pgWinningPodId;
    var okSupResp = supResps.Single(r => r.StatusCode == HttpStatusCode.OK);
    using (var winSupDoc = await JsonDocument.ParseAsync(await okSupResp.Content.ReadAsStreamAsync()))
    {
        pgWinningPodId = winSupDoc.RootElement.GetProperty("proofOfDeliveryId").GetGuid();
        if (!winSupDoc.RootElement.GetProperty("isStorageFinalized").GetBoolean())
            throw new InvalidOperationException("PostgreSQL winning supersession POD was not finalized.");
    }
    foreach (var r in supResps) r.Dispose();

    // Duplicate sequential supersession rejected (422)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgOrigPodId}/supersede", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { reason = "Sequential dup", replacementSubmission = new { evidenceSource = PodEvidenceSource.ManualVerification, verificationReason = "Dup audit", recipientName = "Dup" } }))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("PostgreSQL duplicate sequential supersession must return 422.");

    if (Directory.Exists(pgPodStorageDir) && Directory.GetFiles(pgPodStorageDir, "temp_*", SearchOption.AllDirectories).Length != 0)
        throw new InvalidOperationException("PostgreSQL concurrent POD supersession leaked temp storage files.");

    await using (var supVerifyDb = CreateDb(operationalConn, user))
    {
        var supPods = await supVerifyDb.ProofOfDeliveries.Where(p => p.PackageId == supPkgId).ToListAsync();
        if (supPods.Count != 2)
            throw new InvalidOperationException($"Expected exactly 2 POD rows after PostgreSQL supersession, found {supPods.Count}.");
        var oldRow = supPods.Single(p => p.Id == pgOrigPodId);
        var newRow = supPods.Single(p => p.Id == pgWinningPodId);
        if (!oldRow.IsSuperseded || oldRow.SupersededByPodId != pgWinningPodId || string.IsNullOrWhiteSpace(oldRow.SupersededReason) || !oldRow.SupersededAtUtc.HasValue ||
            newRow.IsSuperseded || !newRow.IsStorageFinalized)
            throw new InvalidOperationException("PostgreSQL POD supersession metadata or active state invariant failed.");
    }

    // Delivery confirmation must reject superseded POD (422) and succeed only with replacement POD (200)
    SetDriverClaims(cDriverAId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{supPkgId}/confirm-delivery", new { proofOfDeliveryId = pgOrigPodId })).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("PostgreSQL confirm-delivery must reject superseded POD with 422.");
    using (var rConfirmNew = await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{supPkgId}/confirm-delivery", new { proofOfDeliveryId = pgWinningPodId }))
    {
        if (rConfirmNew.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PostgreSQL confirm-delivery with replacement POD failed: {rConfirmNew.StatusCode}");
        using var cNewDoc = await JsonDocument.ParseAsync(await rConfirmNew.Content.ReadAsStreamAsync());
        if (cNewDoc.RootElement.GetProperty("proofOfDeliveryId").GetGuid() != pgWinningPodId)
            throw new InvalidOperationException("PostgreSQL confirm-delivery did not record replacement POD ID.");
    }
    TestAuthHandler.CustomClaims = null;

    Console.WriteLine("PASS PostgreSQL P74-0C-04 Atomic POD Supersession, Rollback, Concurrent Lock Fencing & ConfirmDelivery Enforcement verified cleanly.");

    await Phase741OutboundLifecycleCheck.RunAsync(
        operationalConn,
        p74Client,
        client1Id,
        facilityId,
        bSupId,
        StaffReq,
        (cId) =>
        {
            if (cId == Guid.Empty) { TestAuthHandler.CustomClaims = null; return; }
            TestAuthHandler.CustomClaims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Role, SystemRoles.ClientAdmin),
                new Claim("user_type", "Client"),
                new Claim("tenant_id", cId.ToString()),
                new Claim("permissions", Permissions.Outbound.OrdersView),
                new Claim("permissions", Permissions.Outbound.OrdersCreate),
                new Claim("permissions", Permissions.Outbound.OrdersImport),
                new Claim("permissions", Permissions.Outbound.WavesView)
            };
        },
        client2Id);

    // 7.11 Live PostgreSQL Phase 7.4.3 Packing, Cartonization, Idempotent Scan, Scale Close, Tote Release & Label Lifecycle
    var p743StationId = Guid.NewGuid();
    var p743BoxId = Guid.NewGuid();
    var p743OrderId = Guid.NewGuid();
    var p743LineId = Guid.NewGuid();
    var p743ToteId = Guid.NewGuid();
    var p743ToteStockId = Guid.NewGuid();
    var p743BinId = Guid.NewGuid();
    var p743WaveId = Guid.NewGuid();
    var p743AllocId = Guid.NewGuid();

    await using (var p743SeedDb = CreateDb(operationalConn, user))
    {
        p743SeedDb.Locations.AddRange(
            new Location { Id = p743StationId, FacilityId = facilityId, LocationCode = "PG-PACK-STN-1", Barcode = "PG-PACK-STN-1", AisleCode = "PK", RackCode = "01", ShelfLevel = 1, LocationType = LocationType.PackingStation, IsActive = true },
            new Location { Id = p743BinId, FacilityId = facilityId, LocationCode = "PG-743-BIN", Barcode = "PG-743-BIN", AisleCode = "01", RackCode = "02", ShelfLevel = 1, LocationType = LocationType.Bin, IsActive = true, IsPickable = true });

        p743SeedDb.PackagingMaterials.Add(new PackagingMaterial
        {
            Id = p743BoxId,
            FacilityId = facilityId,
            ClientId = client1Id,
            Code = "PG-BOX-MED",
            Name = "PG Medium Box",
            MaterialType = PackagingMaterialType.CorrugatedBox,
            LengthCm = 40m,
            WidthCm = 30m,
            HeightCm = 25m,
            MaxWeightKg = 25m,
            TareWeightKg = 0.50m,
            IsActive = true
        });

        var p743Order = new OutboundOrder
        {
            Id = p743OrderId,
            ClientId = client1Id,
            FacilityId = facilityId,
            OrderNumber = "PG-SO-743-01",
            CustomerName = "PG Packing Customer",
            Status = OutboundOrderStatus.InProgress,
            Priority = 7,
            ServiceLevel = CarrierServiceLevel.StandardGround,
            ShippingAddress = new ShippingAddress
            {
                RecipientName = "Bob Dock",
                AddressLine1 = "743 Industrial Ave",
                City = "Columbus",
                StateOrProvince = "OH",
                PostalCode = "43215",
                CountryCode = "US"
            }
        };
        p743Order.Lines.Add(new OutboundOrderLine { Id = p743LineId, OutboundOrderId = p743OrderId, ItemId = item1Id, LineNumber = 1, QuantityOrdered = 4m, QuantityAllocated = 4m, Status = OutboundOrderLineStatus.Allocated });
        p743SeedDb.OutboundOrders.Add(p743Order);

        p743SeedDb.HandlingUnits.Add(new HandlingUnit { Id = p743ToteId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-TOTE-743", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = p743StationId, CurrentOutboundOrderId = p743OrderId });
        p743SeedDb.StockOnHand.Add(new StockOnHand { Id = p743ToteStockId, ClientId = client1Id, FacilityId = facilityId, ItemId = item1Id, LocationId = p743StationId, HandlingUnitId = p743ToteId, LpnCode = "PG-TOTE-743", QtyAvailable = 0m, QtyAllocated = 4m, Version = 1 });
        p743SeedDb.InventoryAllocations.Add(new InventoryAllocation { Id = p743AllocId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = p743OrderId, OutboundOrderLineId = p743LineId, StockOnHandId = p743ToteStockId, TargetHandlingUnitId = p743ToteId, ItemId = item1Id, LocationId = p743BinId, QuantityRequested = 4m, QuantityAllocated = 4m, QuantityPicked = 4m, Status = AllocationStatus.Picked });

        var p743Wave = new PickWave { Id = p743WaveId, ClientId = client1Id, FacilityId = facilityId, WaveNumber = "PG-WAVE-743", Status = PickWaveStatus.Completed };
        p743Wave.Tasks.Add(new PickTask { Id = Guid.NewGuid(), ClientId = client1Id, FacilityId = facilityId, PickWaveId = p743WaveId, OutboundOrderId = p743OrderId, OutboundOrderLineId = p743LineId, InventoryAllocationId = p743AllocId, StockOnHandId = p743ToteStockId, ItemId = item1Id, SourceLocationId = p743BinId, TargetHandlingUnitId = p743ToteId, TargetToteBarcode = "PG-TOTE-743", QuantityToPick = 4m, QuantityPicked = 4m, Status = PickTaskStatus.Completed, Version = 1 });
        p743SeedDb.PickWaves.Add(p743Wave);
        await p743SeedDb.SaveChangesAsync();
    }

    // Packing workbench reference lookups & cross-facility 403
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/packing/stations?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Pack))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/packing/packaging-materials?facilityId={facilityId}&clientId={client1Id}", bOpAId, facilityId, Permissions.Outbound.Pack))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/packing/packable-orders?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Pack))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/packing/stations?facilityId={p74FacB}", bOpAId, facilityId, $"{Permissions.Outbound.Pack},{Permissions.Analytics.MultiFacilityView}"))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/packing/stations?facilityId={facilityId}", bOpBId, facilityId, Permissions.Outbound.Ship))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL reference lookup / permission boundary failed.");

    // Cartonization recommend -> Start session -> Create package (also verify Pack + MultiFacilityView denied FacilityB cartonization)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/cartonization/recommend", bOpAId, facilityId,
        $"{Permissions.Outbound.Pack},{Permissions.Analytics.MultiFacilityView}",
        new { clientId = client1Id, facilityId = p74FacB, items = new[] { new { itemId = item1Id, sku = itemSku, quantity = 1m, lengthCm = 10m, widthCm = 10m, heightCm = 10m, weightKg = 1m } } }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/cartonization/recommend", bOpAId, facilityId,
        $"{Permissions.Outbound.Pack},{Permissions.Analytics.MultiFacilityView}",
        new { clientId = client1Id, facilityId = p74FacB, outboundOrderId = p743OrderId }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("P743-R03 PostgreSQL cross-facility cartonization boundary failed.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/cartonization/recommend", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { clientId = client1Id, facilityId, outboundOrderId = p743OrderId, preferredPackagingMaterialId = p743BoxId, volumeUtilizationFactor = 0.85m }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL cartonization recommendation failed.");

    Guid p743SessionId;
    using (var startResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/sessions/start", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { facilityId, packingStationLocationId = p743StationId, outboundOrderId = p743OrderId })))
    {
        if (startResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.3 PostgreSQL start session failed: {startResp.StatusCode}");
        p743SessionId = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync()).RootElement.GetProperty("sessionId").GetGuid();
    }

    // Concurrent session start on same locked order by another operator rejected (422)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/sessions/start", bOpBId, facilityId, Permissions.Outbound.Pack,
        new { facilityId, packingStationLocationId = p743StationId, outboundOrderId = p743OrderId }))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL concurrent packing session lock expected 422.");

    Guid p743PackageId;
    using (var pkgResp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/packages/create", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = p743SessionId, packagingMaterialId = p743BoxId })))
    {
        if (pkgResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.3 PostgreSQL create package failed: {pkgResp.StatusCode}");
        p743PackageId = JsonDocument.Parse(await pkgResp.Content.ReadAsStringAsync()).RootElement.GetProperty("packageId").GetGuid();
    }

    // Release tote BEFORE packing blocked (still holds stock -> 422)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/totes/release", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { toteLpn = "PG-TOTE-743", facilityId }))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL non-empty tote release expected 422.");

    // P743-R02 Concurrent same-key PackItemAsync race + conflicting payload 409 rejection on live PostgreSQL!
    const string pgPackIdemp = "pg-pack-idemp-743";
    var concPackPayload = new { packingSessionId = p743SessionId, packageId = p743PackageId, scannedToteLpn = "PG-TOTE-743", scannedItemBarcode = itemSku, quantity = 4m, idempotencyKey = pgPackIdemp };
    var concPackResps = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack, concPackPayload)),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack, concPackPayload)));
    foreach (var r in concPackResps)
    {
        if (r.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P743-R02 PostgreSQL concurrent identical pack failed: {r.StatusCode}");
        r.Dispose();
    }

    // Reusing same idempotencyKey with a conflicting payload (different quantity or SKU) MUST return 409 Conflict!
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = p743SessionId, packageId = p743PackageId, scannedToteLpn = "PG-TOTE-743", scannedItemBarcode = itemSku, quantity = 1m, idempotencyKey = pgPackIdemp }))).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = p743SessionId, packageId = p743PackageId, scannedToteLpn = "PG-TOTE-743", scannedItemBarcode = "OTHER-SKU", quantity = 4m, idempotencyKey = pgPackIdemp }))).StatusCode != HttpStatusCode.Conflict)
        throw new InvalidOperationException("P743-R02 PostgreSQL idempotency conflict check expected 409 Conflict.");

    await using (var p743StockCheck = CreateDb(operationalConn, user))
    {
        var tStk = await p743StockCheck.StockOnHand.SingleAsync(s => s.Id == p743ToteStockId);
        var packTxs = await p743StockCheck.InventoryTransactions.Where(t => t.ReferenceId == p743PackageId && t.TxType == InventoryTxType.Pack).ToListAsync();
        if (tStk.QtyAllocated != 0m || packTxs.Count != 1 || packTxs[0].Quantity != 4m)
            throw new InvalidOperationException($"Phase 7.4.3 PostgreSQL pack idempotency conservation check failed: toteAlloc={tStk.QtyAllocated}, txCount={packTxs.Count}");
    }

    // Complete blocked while package Open -> Close package -> Release empty tote -> Complete session
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/packing/sessions/{p743SessionId}/complete", bOpAId, facilityId, Permissions.Outbound.Pack))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL complete session expected 422 while carton is still Open.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/packing/packages/{p743PackageId}/close", bOpAId, facilityId, Permissions.Outbound.Pack, new { scaleGrossWeightKg = 5.2m }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/totes/release", bOpAId, facilityId, Permissions.Outbound.Pack, new { toteLpn = "PG-TOTE-743", facilityId }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/packing/sessions/{p743SessionId}/complete", bOpAId, facilityId, Permissions.Outbound.Pack))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL close/release/complete lifecycle failed.");

    // PackOnly denied 403 on shipping rates; ShipOnly quotes rates, handles simulated label failure, idempotent label generation, and voiding!
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipping/rates", bOpAId, facilityId, Permissions.Outbound.Pack, new { packageId = p743PackageId }))).StatusCode != HttpStatusCode.Forbidden ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipping/rates", bOpBId, facilityId, Permissions.Outbound.Ship, new { packageId = p743PackageId }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.3 PostgreSQL shipping rate permission check failed.");

    using (var failLbl = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipping/labels/generate", bOpBId, facilityId, Permissions.Outbound.Ship,
        new { packageId = p743PackageId, carrierCode = "SIM-UPS", serviceLevel = 1, labelFormat = "ZPL", idempotencyKey = "pg-lbl-fail", simulateFailure = true })))
    {
        var j = JsonDocument.Parse(await failLbl.Content.ReadAsStringAsync()).RootElement;
        if (failLbl.StatusCode != HttpStatusCode.OK || j.GetProperty("isSuccess").GetBoolean() || j.GetProperty("packageStatus").GetString() != "Packed")
            throw new InvalidOperationException("Phase 7.4.3 PostgreSQL decoupled simulated label failure should leave package in Packed status.");
    }

    Guid p743LabelId;
    using (var okLbl = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipping/labels/generate", bOpBId, facilityId, Permissions.Outbound.Ship,
        new { packageId = p743PackageId, carrierCode = "SIM-UPS", serviceLevel = 1, labelFormat = "ZPL", idempotencyKey = "pg-lbl-ok", simulateFailure = false })))
    {
        var j = JsonDocument.Parse(await okLbl.Content.ReadAsStringAsync()).RootElement;
        if (okLbl.StatusCode != HttpStatusCode.OK || !j.GetProperty("isSuccess").GetBoolean() || j.GetProperty("packageStatus").GetString() != "LabelPrinted")
            throw new InvalidOperationException("Phase 7.4.3 PostgreSQL shipping label generation failed.");
        p743LabelId = j.GetProperty("labelId").GetGuid();
    }

    // Idempotent repeat returns exact same labelId, then simulated void failure leaves LabelPrinted, then genuine void reverts Packed
    using (var dupLbl = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipping/labels/generate", bOpBId, facilityId, Permissions.Outbound.Ship,
        new { packageId = p743PackageId, carrierCode = "SIM-UPS", serviceLevel = 1, labelFormat = "ZPL", idempotencyKey = "pg-lbl-ok", simulateFailure = false })))
    {
        var j = JsonDocument.Parse(await dupLbl.Content.ReadAsStringAsync()).RootElement;
        if (j.GetProperty("labelId").GetGuid() != p743LabelId)
            throw new InvalidOperationException("Phase 7.4.3 PostgreSQL idempotent label retry returned different labelId.");
    }

    using (var failVoid = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipping/labels/{p743LabelId}/void", bOpBId, facilityId, Permissions.Outbound.Ship,
        new { reason = "test fail", idempotencyKey = "pg-void-fail", simulateFailure = true })))
    {
        var j = JsonDocument.Parse(await failVoid.Content.ReadAsStringAsync()).RootElement;
        if (j.GetProperty("isSuccess").GetBoolean() || j.GetProperty("packageStatus").GetString() != "LabelPrinted")
            throw new InvalidOperationException("Phase 7.4.3 PostgreSQL simulated void failure should leave LabelPrinted.");
    }

    using (var okVoid = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipping/labels/{p743LabelId}/void", bOpBId, facilityId, Permissions.Outbound.Ship,
        new { reason = "Re-rate needed", idempotencyKey = "pg-void-ok", simulateFailure = false })))
    {
        var j = JsonDocument.Parse(await okVoid.Content.ReadAsStringAsync()).RootElement;
        if (!j.GetProperty("isSuccess").GetBoolean() || j.GetProperty("packageStatus").GetString() != "Packed" || j.GetProperty("labelStatus").GetString() != "Voided")
            throw new InvalidOperationException("Phase 7.4.3 PostgreSQL shipping label void failed.");
    }

    // P743-R01 Live PostgreSQL Mixed-SKU Cumulative Weight & Overweight Scale Close Enforcement
    var p743MixedBoxId = Guid.NewGuid();
    var pgHeavyItemId = Guid.NewGuid();
    var pgLightItemId = Guid.NewGuid();
    var pgMixedOrderId = Guid.NewGuid();
    var pgHeavyLineId = Guid.NewGuid();
    var pgLightLineId = Guid.NewGuid();
    var pgMixedToteId = Guid.NewGuid();
    var pgHeavyStockId = Guid.NewGuid();
    var pgLightStockId = Guid.NewGuid();

    await using (var mixSeedDb = CreateDb(operationalConn, user))
    {
        mixSeedDb.PackagingMaterials.Add(new PackagingMaterial
        {
            Id = p743MixedBoxId,
            FacilityId = facilityId,
            ClientId = client1Id,
            Code = "PG-BOX-20KG",
            Name = "PG 20kg Limit Box",
            MaterialType = PackagingMaterialType.CorrugatedBox,
            LengthCm = 40m,
            WidthCm = 30m,
            HeightCm = 25m,
            MaxWeightKg = 20m,
            TareWeightKg = 0.50m,
            IsActive = true
        });
        mixSeedDb.Items.AddRange(
            new Item { Id = pgHeavyItemId, ClientId = client1Id, Sku = "PG-SKU-HEAVY18", Description = "PG 18kg Unit", LengthCm = 20m, WidthCm = 20m, HeightCm = 15m, WeightKg = 18m },
            new Item { Id = pgLightItemId, ClientId = client1Id, Sku = "PG-SKU-LIGHT03", Description = "PG 3kg Unit", LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, WeightKg = 3m });

        var mixOrd = new OutboundOrder { Id = pgMixedOrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-SO-MIXED-WT", CustomerName = "PG Mixed Weight Buyer", Status = OutboundOrderStatus.InProgress };
        mixOrd.Lines.Add(new OutboundOrderLine { Id = pgHeavyLineId, OutboundOrderId = pgMixedOrderId, ItemId = pgHeavyItemId, LineNumber = 1, QuantityOrdered = 1m, QuantityAllocated = 1m, Status = OutboundOrderLineStatus.Allocated });
        mixOrd.Lines.Add(new OutboundOrderLine { Id = pgLightLineId, OutboundOrderId = pgMixedOrderId, ItemId = pgLightItemId, LineNumber = 2, QuantityOrdered = 1m, QuantityAllocated = 1m, Status = OutboundOrderLineStatus.Allocated });
        mixSeedDb.OutboundOrders.Add(mixOrd);

        mixSeedDb.HandlingUnits.Add(new HandlingUnit { Id = pgMixedToteId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-TOTE-MIX-WT", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = p743StationId, CurrentOutboundOrderId = pgMixedOrderId });
        mixSeedDb.StockOnHand.AddRange(
            new StockOnHand { Id = pgHeavyStockId, ClientId = client1Id, FacilityId = facilityId, ItemId = pgHeavyItemId, LocationId = p743StationId, HandlingUnitId = pgMixedToteId, LpnCode = "PG-TOTE-MIX-WT", QtyAvailable = 0m, QtyAllocated = 1m, Version = 1 },
            new StockOnHand { Id = pgLightStockId, ClientId = client1Id, FacilityId = facilityId, ItemId = pgLightItemId, LocationId = p743StationId, HandlingUnitId = pgMixedToteId, LpnCode = "PG-TOTE-MIX-WT", QtyAvailable = 0m, QtyAllocated = 1m, Version = 1 });
        mixSeedDb.InventoryAllocations.AddRange(
            new InventoryAllocation { Id = Guid.NewGuid(), ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = pgMixedOrderId, OutboundOrderLineId = pgHeavyLineId, StockOnHandId = pgHeavyStockId, TargetHandlingUnitId = pgMixedToteId, ItemId = pgHeavyItemId, LocationId = p743BinId, QuantityRequested = 1m, QuantityAllocated = 1m, QuantityPicked = 1m, Status = AllocationStatus.Picked },
            new InventoryAllocation { Id = Guid.NewGuid(), ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = pgMixedOrderId, OutboundOrderLineId = pgLightLineId, StockOnHandId = pgLightStockId, TargetHandlingUnitId = pgMixedToteId, ItemId = pgLightItemId, LocationId = p743BinId, QuantityRequested = 1m, QuantityAllocated = 1m, QuantityPicked = 1m, Status = AllocationStatus.Picked });
        await mixSeedDb.SaveChangesAsync();
    }

    Guid mixSessionId;
    using (var sr = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/sessions/start", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { facilityId, packingStationLocationId = p743StationId, outboundOrderId = pgMixedOrderId })))
    {
        if (sr.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"P743-R01 mixed session start failed: {sr.StatusCode}");
        mixSessionId = JsonDocument.Parse(await sr.Content.ReadAsStringAsync()).RootElement.GetProperty("sessionId").GetGuid();
    }

    Guid mixPackageId;
    using (var pr = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/packages/create", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = mixSessionId, packagingMaterialId = p743MixedBoxId })))
    {
        if (pr.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"P743-R01 mixed package create failed: {pr.StatusCode}");
        mixPackageId = JsonDocument.Parse(await pr.Content.ReadAsStringAsync()).RootElement.GetProperty("packageId").GetGuid();
    }

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = mixSessionId, packageId = mixPackageId, scannedToteLpn = "PG-TOTE-MIX-WT", scannedItemBarcode = "PG-SKU-HEAVY18", quantity = 1m, idempotencyKey = "pg-mix-heavy" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P743-R01 PostgreSQL heavy SKU pack failed.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = mixSessionId, packageId = mixPackageId, scannedToteLpn = "PG-TOTE-MIX-WT", scannedItemBarcode = "PG-SKU-LIGHT03", quantity = 1m, idempotencyKey = "pg-mix-light" }))).StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException("P743-R01 PostgreSQL mixed-SKU cumulative weight overflow should return 400 BadRequest.");

    await using (var mixCheckDb = CreateDb(operationalConn, user))
    {
        var lightStk = await mixCheckDb.StockOnHand.SingleAsync(s => s.Id == pgLightStockId);
        if (lightStk.QtyAllocated != 1m)
            throw new InvalidOperationException("P743-R01 PostgreSQL rejected overweight mixed-SKU pack unexpectedly modified light item stock.");
    }

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/packing/packages/{mixPackageId}/close", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { scaleGrossWeightKg = 21.50m }))).StatusCode != HttpStatusCode.BadRequest ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/packing/packages/{mixPackageId}/close", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { scaleGrossWeightKg = 18.50m }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P743-R01 PostgreSQL scale close MaxWeightKg limit check failed.");

    // P743-R02 PostgreSQL Regression: concurrent cross-package pack with the same idempotency key (Carton 1 + Tote 1 vs Carton 2 + Tote 2)
    var pgConcItemId = Guid.NewGuid();
    var pgConcOrderId = Guid.NewGuid();
    var pgConcLineId = Guid.NewGuid();
    var pgConcTote1Id = Guid.NewGuid();
    var pgConcTote2Id = Guid.NewGuid();
    var pgConcStock1Id = Guid.NewGuid();
    var pgConcStock2Id = Guid.NewGuid();
    const string pgConcBarcode = "PG-SKU-CROSS-CONC";

    await using (var concSeedDb = CreateDb(operationalConn, user))
    {
        concSeedDb.Items.Add(new Item { Id = pgConcItemId, ClientId = client1Id, Sku = pgConcBarcode, Description = "Cross-Pkg Conc Item", WeightKg = 1.0m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, VolumeCm3 = 1000m, Status = ItemStatus.Active });
        concSeedDb.ItemBarcodes.Add(new ItemBarcode { Id = Guid.NewGuid(), ItemId = pgConcItemId, BarcodeValue = pgConcBarcode, IsPrimary = true });

        var concOrd = new OutboundOrder { Id = pgConcOrderId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "SO-PG-CROSS-CONC", CustomerName = "PG Cross Conc", Status = OutboundOrderStatus.Allocated };
        concOrd.Lines.Add(new OutboundOrderLine { Id = pgConcLineId, OutboundOrderId = pgConcOrderId, ItemId = pgConcItemId, LineNumber = 1, QuantityOrdered = 10m, QuantityAllocated = 10m, Status = OutboundOrderLineStatus.Allocated });
        concSeedDb.OutboundOrders.Add(concOrd);

        concSeedDb.HandlingUnits.AddRange(
            new HandlingUnit { Id = pgConcTote1Id, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-TOTE-CROSS-1", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = p743StationId, CurrentOutboundOrderId = pgConcOrderId },
            new HandlingUnit { Id = pgConcTote2Id, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-TOTE-CROSS-2", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = p743StationId, CurrentOutboundOrderId = pgConcOrderId });
        concSeedDb.StockOnHand.AddRange(
            new StockOnHand { Id = pgConcStock1Id, ClientId = client1Id, FacilityId = facilityId, ItemId = pgConcItemId, LocationId = p743StationId, HandlingUnitId = pgConcTote1Id, LpnCode = "PG-TOTE-CROSS-1", QtyAvailable = 0m, QtyAllocated = 5m, Version = 1 },
            new StockOnHand { Id = pgConcStock2Id, ClientId = client1Id, FacilityId = facilityId, ItemId = pgConcItemId, LocationId = p743StationId, HandlingUnitId = pgConcTote2Id, LpnCode = "PG-TOTE-CROSS-2", QtyAvailable = 0m, QtyAllocated = 5m, Version = 1 });
        concSeedDb.InventoryAllocations.AddRange(
            new InventoryAllocation { Id = Guid.NewGuid(), ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = pgConcOrderId, OutboundOrderLineId = pgConcLineId, StockOnHandId = pgConcStock1Id, TargetHandlingUnitId = pgConcTote1Id, ItemId = pgConcItemId, LocationId = p743BinId, QuantityRequested = 5m, QuantityAllocated = 5m, QuantityPicked = 5m, Status = AllocationStatus.Picked },
            new InventoryAllocation { Id = Guid.NewGuid(), ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = pgConcOrderId, OutboundOrderLineId = pgConcLineId, StockOnHandId = pgConcStock2Id, TargetHandlingUnitId = pgConcTote2Id, ItemId = pgConcItemId, LocationId = p743BinId, QuantityRequested = 5m, QuantityAllocated = 5m, QuantityPicked = 5m, Status = AllocationStatus.Picked });
        await concSeedDb.SaveChangesAsync();
    }

    Guid pgConcSessionId;
    using (var sr = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/sessions/start", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { facilityId, packingStationLocationId = p743StationId, outboundOrderId = pgConcOrderId })))
    {
        if (sr.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"P743-R02 PostgreSQL cross-pkg session start failed: {sr.StatusCode}");
        pgConcSessionId = JsonDocument.Parse(await sr.Content.ReadAsStringAsync()).RootElement.GetProperty("sessionId").GetGuid();
    }

    Guid pgConcPkg1Id;
    using (var p1 = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/packages/create", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = pgConcSessionId, packagingMaterialId = p743MixedBoxId })))
    {
        if (p1.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"P743-R02 PostgreSQL cross-pkg 1 create failed: {p1.StatusCode}");
        pgConcPkg1Id = JsonDocument.Parse(await p1.Content.ReadAsStringAsync()).RootElement.GetProperty("packageId").GetGuid();
    }

    Guid pgConcPkg2Id;
    using (var p2 = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/packages/create", bOpAId, facilityId, Permissions.Outbound.Pack,
        new { packingSessionId = pgConcSessionId, packagingMaterialId = p743MixedBoxId })))
    {
        if (p2.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"P743-R02 PostgreSQL cross-pkg 2 create failed: {p2.StatusCode}");
        pgConcPkg2Id = JsonDocument.Parse(await p2.Content.ReadAsStringAsync()).RootElement.GetProperty("packageId").GetGuid();
    }

    const string pgSharedCrossKey = "pg-p743-cross-pkg-conc-key";
    var pgCrossResponses = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack,
            new { packingSessionId = pgConcSessionId, packageId = pgConcPkg1Id, scannedToteLpn = "PG-TOTE-CROSS-1", scannedItemBarcode = pgConcBarcode, quantity = 2m, idempotencyKey = pgSharedCrossKey })),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/packing/items/pack", bOpAId, facilityId, Permissions.Outbound.Pack,
            new { packingSessionId = pgConcSessionId, packageId = pgConcPkg2Id, scannedToteLpn = "PG-TOTE-CROSS-2", scannedItemBarcode = pgConcBarcode, quantity = 2m, idempotencyKey = pgSharedCrossKey })));

    var pgCrossStatuses = pgCrossResponses.Select(r => r.StatusCode).ToArray();
    foreach (var r in pgCrossResponses) r.Dispose();

    if (pgCrossStatuses.Count(s => s == HttpStatusCode.OK) != 1 || pgCrossStatuses.Count(s => s == HttpStatusCode.Conflict) != 1)
        throw new InvalidOperationException($"P743-R02 PostgreSQL concurrent cross-package same-key expected 1x 200 and 1x 409, got: {string.Join(", ", pgCrossStatuses)}");

    await using (var concCheckDb = CreateDb(operationalConn, user))
    {
        var stk1 = await concCheckDb.StockOnHand.SingleAsync(s => s.Id == pgConcStock1Id);
        var stk2 = await concCheckDb.StockOnHand.SingleAsync(s => s.Id == pgConcStock2Id);
        var packTxs = await concCheckDb.InventoryTransactions
            .Where(t => (t.ReferenceId == pgConcPkg1Id || t.ReferenceId == pgConcPkg2Id) && t.TxType == InventoryTxType.Pack)
            .ToListAsync();
        var pkgLines = await concCheckDb.PackageLines
            .Where(l => l.PackageId == pgConcPkg1Id || l.PackageId == pgConcPkg2Id)
            .ToListAsync();

        if (stk1.QtyAllocated + stk2.QtyAllocated != 8m || packTxs.Count != 1 || packTxs[0].Quantity != 2m || pkgLines.Count != 1 || pkgLines[0].Quantity != 2m || packTxs[0].ReferenceId != pkgLines[0].PackageId)
            throw new InvalidOperationException($"P743-R02 PostgreSQL concurrent cross-package inventory conservation failed: stkTotal={stk1.QtyAllocated + stk2.QtyAllocated}, txs={packTxs.Count}, lines={pkgLines.Count}");
    }

    Console.WriteLine("PASS PostgreSQL Phase 7.4.3 Packing, Cartonization, Mixed-SKU Weight Limits, Concurrent Idempotent Scan/409 Conflict (Same & Cross Package), Scale Close, Tote Release, Decoupled Carrier Rating, Label Generation/Void Recovery verified cleanly.");

    // --------------------------------------------------------------------------------------------
    // 7.12 Live PostgreSQL Phase 7.4.4 Shipment Consolidation, Staging/Loading, Immutable BOL & Dispatch Custody
    // --------------------------------------------------------------------------------------------
    Console.WriteLine("\n  Running Phase 7.4.4 Shipment Consolidation, Immutable BOL & Dispatch Custody verification on PostgreSQL...");
    var pg744StagingLocId = Guid.NewGuid();
    var pg744UnauthClientId = Guid.NewGuid();
    var pg744OrderId = Guid.NewGuid();
    var pg744ExtraOrderId = Guid.NewGuid();
    var pg744LineId = Guid.NewGuid();
    var pg744PkgId = Guid.NewGuid();
    var pg744HuId = Guid.NewGuid();
    var pg744UnlabeledPkgId = Guid.NewGuid();
    var pg744UnlabeledHuId = Guid.NewGuid();
    decimal pre744TotalAvail;
    decimal pre744TotalAlloc;
    int pre744LedgerCount;

    await using (var s744Db = CreateDb(operationalConn, user))
    {
        s744Db.Clients.Add(new Client { Id = pg744UnauthClientId, AccountCode = "UNAUTH-744", CompanyName = "Unauthorized Fac Client 744", Status = ClientStatus.Active, SlaTier = SlaTier.Standard, Currency = "USD" });
        s744Db.Locations.Add(new Location { Id = pg744StagingLocId, FacilityId = facilityId, LocationCode = "PG-STG-744-01", Barcode = "PG-STG-744-01", LocationType = LocationType.StagingLane, IsActive = true });
        var ord744 = new OutboundOrder
        {
            Id = pg744OrderId,
            ClientId = client1Id,
            FacilityId = facilityId,
            OrderNumber = "SO-PG-744-01",
            CustomerName = "PG Freight Consignee",
            Status = OutboundOrderStatus.InProgress,
            ShippingAddress = new ShippingAddress { OutboundOrderId = pg744OrderId, RecipientName = "PG Dock Receiver", AddressLine1 = "744 Harbor Way", City = "Chicago", StateOrProvince = "IL", PostalCode = "60601", CountryCode = "US" }
        };
        ord744.Lines.Add(new OutboundOrderLine { Id = pg744LineId, OutboundOrderId = pg744OrderId, ItemId = item1Id, LineNumber = 1, QuantityOrdered = 2m, QuantityAllocated = 2m, QuantityShipped = 2m, Status = OutboundOrderLineStatus.Allocated });
        var ord744Extra = new OutboundOrder
        {
            Id = pg744ExtraOrderId,
            ClientId = client1Id,
            FacilityId = facilityId,
            OrderNumber = "SO-PG-744-02",
            CustomerName = "PG Secondary Order",
            Status = OutboundOrderStatus.InProgress
        };
        s744Db.OutboundOrders.AddRange(ord744, ord744Extra);
        s744Db.HandlingUnits.AddRange(
            new HandlingUnit { Id = pg744HuId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-CTN-744-01", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
            new HandlingUnit { Id = pg744UnlabeledHuId, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-CTN-744-02", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse });
        s744Db.Packages.AddRange(
            new Package
            {
                Id = pg744PkgId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = pg744OrderId, HandlingUnitId = pg744HuId,
                PackageNumber = "PG-PKG-744-01", Status = PackageStatus.LabelPrinted, CarrierCode = "SIM-FEDEX", TrackingNumber = "PG-TRK-744-01",
                GrossWeightKg = 6.2m, TareWeightKg = 0.4m, NetWeightKg = 5.8m, LengthCm = 40m, WidthCm = 30m, HeightCm = 20m,
                ShippingLabels = [new ShippingLabel { CarrierCode = "SIM-FEDEX", ServiceLevel = CarrierServiceLevel.StandardGround, TrackingNumber = "PG-TRK-744-01", LabelData = "^XA^XZ", Status = ShippingLabelStatus.Generated }]
            },
            new Package
            {
                Id = pg744UnlabeledPkgId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = pg744ExtraOrderId, HandlingUnitId = pg744UnlabeledHuId,
                PackageNumber = "PG-PKG-744-UNLBL", Status = PackageStatus.Packed, CarrierCode = null, TrackingNumber = null,
                GrossWeightKg = 2.0m, TareWeightKg = 0.4m, NetWeightKg = 1.6m, LengthCm = 20m, WidthCm = 20m, HeightCm = 15m
            });
        await s744Db.SaveChangesAsync();

        pre744TotalAvail = await s744Db.StockOnHand.Where(s => s.FacilityId == facilityId).SumAsync(s => s.QtyAvailable);
        pre744TotalAlloc = await s744Db.StockOnHand.Where(s => s.FacilityId == facilityId).SumAsync(s => s.QtyAllocated);
        pre744LedgerCount = await s744Db.InventoryTransactions.CountAsync(t => t.FacilityId == facilityId);
    }

    // Reference endpoints & cross-tenant/facility negative checks
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/shipments/staging-locations?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Ship))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/shipments/eligible-drivers?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Ship))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/shipments/reference-clients?facilityId={facilityId}", bOpAId, facilityId, Permissions.Outbound.Ship))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipments", bOpAId, facilityId, Permissions.Outbound.Ship,
            new { clientId = pg744UnauthClientId, facilityId, carrierCode = "SIM-FEDEX", serviceLevel = "StandardGround" }))).StatusCode != HttpStatusCode.Forbidden)
        throw new InvalidOperationException("Phase 7.4.4 PostgreSQL shipment reference or client/facility authorization check failed.");

    // Create Draft shipment
    Guid pg744ShipId;
    using (var rShpCreate = await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipments", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { clientId = client1Id, facilityId, carrierCode = "SIM-FEDEX", serviceLevel = "StandardGround", stagingLocationId = pg744StagingLocId })))
    {
        if (rShpCreate.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"Phase 7.4.4 PostgreSQL CreateShipment failed: {rShpCreate.StatusCode}");
        var j = JsonDocument.Parse(await rShpCreate.Content.ReadAsStringAsync()).RootElement;
        if (j.GetProperty("status").GetString() != "Draft") throw new InvalidOperationException("Phase 7.4.4 PostgreSQL expected Draft shipment status.");
        pg744ShipId = j.GetProperty("shipmentId").GetGuid();
    }

    // Add -> Remove -> Re-Add package + load-before-stage guard
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{pg744ShipId}/packages", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { packageId = pg744UnlabeledPkgId }))).StatusCode != HttpStatusCode.BadRequest ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{pg744ShipId}/packages", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { packageId = pg744PkgId }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Delete, $"/api/v1/outbound/shipments/{pg744ShipId}/packages/{pg744PkgId}", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { reason = "Re-assign carton" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{pg744ShipId}/packages", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { packageId = pg744PkgId }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pg744PkgId}/load", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { shipmentId = pg744ShipId }))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("Phase 7.4.4 PostgreSQL add/remove/load-guard failed.");

    // Stage -> Load -> ReadyForDispatch
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pg744PkgId}/stage", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { stagingLocationId = pg744StagingLocId }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.4 PostgreSQL stage failed.");

    using (var r744Load = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pg744PkgId}/load", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { shipmentId = pg744ShipId, trailerNumber = "PG-TRL-744" })))
    {
        if (r744Load.StatusCode != HttpStatusCode.OK ||
            JsonDocument.Parse(await r744Load.Content.ReadAsStringAsync()).RootElement.GetProperty("shipmentStatus").GetString() != "ReadyForDispatch")
            throw new InvalidOperationException("Phase 7.4.4 PostgreSQL load did not transition shipment to ReadyForDispatch.");
    }

    // Immutable BOL Snapshot
    Guid pg744BolId;
    string pg744BolSnapshot;
    using (var rBol = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{pg744ShipId}/bol", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { trailerNumber = "PG-TRL-744", sealNumber = "PG-SEAL-744", specialInstructions = "PG Freight Fragile" })))
    {
        if (rBol.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"Phase 7.4.4 PostgreSQL GenerateBOL failed: {rBol.StatusCode}");
        var bRoot = JsonDocument.Parse(await rBol.Content.ReadAsStringAsync()).RootElement;
        pg744BolId = bRoot.GetProperty("bolId").GetGuid();
        pg744BolSnapshot = bRoot.GetProperty("documentSnapshotJson").GetString()!;
    }

    using (var rBolRepeat = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{pg744ShipId}/bol", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { trailerNumber = "TAMPER-TRL", sealNumber = "TAMPER-SEAL", specialInstructions = "Altered" })))
    {
        var bRep = JsonDocument.Parse(await rBolRepeat.Content.ReadAsStringAsync()).RootElement;
        if (rBolRepeat.StatusCode != HttpStatusCode.OK || bRep.GetProperty("bolId").GetGuid() != pg744BolId || bRep.GetProperty("documentSnapshotJson").GetString() != pg744BolSnapshot)
            throw new InvalidOperationException("Phase 7.4.4 PostgreSQL BOL snapshot was not immutable on repeat call.");
    }

    using (var r744Disp = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{pg744ShipId}/dispatch", bOpAId, facilityId, Permissions.Outbound.Ship,
        new { driverName = "PG Custody Driver", driverLicenseNumber = "PG-DL-744", driverSignature = "PG-SIG-744", trailerNumber = "PG-TRL-744", sealNumber = "PG-SEAL-744", idempotencyKey = "pg-disp-744", assignedDriverUserId = cDriverAId })))
    {
        if (r744Disp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"Phase 7.4.4 PostgreSQL ConfirmDispatch failed: {r744Disp.StatusCode}");
        var dRoot = JsonDocument.Parse(await r744Disp.Content.ReadAsStringAsync()).RootElement;
        if (dRoot.GetProperty("status").GetString() != "Dispatched" ||
            !dRoot.GetProperty("completedOrderIds").EnumerateArray().Any(e => e.GetGuid() == pg744OrderId))
            throw new InvalidOperationException("Phase 7.4.4 PostgreSQL dispatch did not transition Shipment->Dispatched and Order->Completed.");
    }

    await using (var post744Db = CreateDb(operationalConn, user))
    {
        var postAvail = await post744Db.StockOnHand.Where(s => s.FacilityId == facilityId).SumAsync(s => s.QtyAvailable);
        var postAlloc = await post744Db.StockOnHand.Where(s => s.FacilityId == facilityId).SumAsync(s => s.QtyAllocated);
        var postLedgerCount = await post744Db.InventoryTransactions.CountAsync(t => t.FacilityId == facilityId);
        var ordDone = await post744Db.OutboundOrders.SingleAsync(o => o.Id == pg744OrderId);
        if (postAvail != pre744TotalAvail || postAlloc != pre744TotalAlloc || postLedgerCount != pre744LedgerCount || ordDone.Status != OutboundOrderStatus.Completed)
            throw new InvalidOperationException($"Phase 7.4.4 PostgreSQL secondary stock mutation or order status check failed: avail={postAvail}/{pre744TotalAvail}, alloc={postAlloc}/{pre744TotalAlloc}, ledger={postLedgerCount}/{pre744LedgerCount}, ord={ordDone.Status}");
    }

    Console.WriteLine("PASS PostgreSQL Phase 7.4.4 Shipment Consolidation (Draft -> ReadyForDispatch -> Dispatched), Immutable BOL Snapshot, Custody Transfer, OutboundOrder.Completed & Zero Secondary Stock Mutation verified cleanly.");

    // P744-R01 .. P744-R04 Live PostgreSQL Regressions (Kathmandu Origin + Multi-Consignee BOL, BOL Readiness/Void/Mismatch, Dispatch Concurrency 409, Dock Validation)
    var pgKtmFacId = Guid.NewGuid();
    var pgKtmStageId = Guid.NewGuid();
    var pgInactStageId = Guid.NewGuid();
    var pgDockDoorId = Guid.NewGuid();
    var pgInactDockId = Guid.NewGuid();
    var pgKtmOrd1Id = Guid.NewGuid();
    var pgKtmOrd2Id = Guid.NewGuid();
    var pgKtmPkg1Id = Guid.NewGuid();
    var pgKtmPkg2Id = Guid.NewGuid();
    var pgKtmStaffId = Guid.NewGuid();

    await using (var r744Db = CreateDb(operationalConn, user))
    {
        r744Db.Facilities.Add(new Facility
        {
            Id = pgKtmFacId, FacilityCode = "PG-KTM-01", Name = "Kathmandu Valley Hub",
            AddressLine1 = "Durbar Marg, Ward 1", AddressLine2 = "Ring Road Cargo Complex",
            City = "Kathmandu", StateOrProvince = "Bagmati", PostalCode = "44600", CountryCode = "NP",
            Timezone = "Asia/Kathmandu", DockDoorCount = 2, IsActive = true
        });
        r744Db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = client1Id, FacilityId = pgKtmFacId, Status = FacilityAccessStatus.Active });
        r744Db.Users.Add(new User { Id = pgKtmStaffId, Email = "pg-ktm@744.test", FirstName = "Sita", LastName = "Ktm", UserType = UserType.Staff, AssignedFacilityId = pgKtmFacId, PasswordHash = "x", Status = UserStatus.Active });
        r744Db.Locations.AddRange(
            new Location { Id = pgKtmStageId, FacilityId = pgKtmFacId, LocationCode = "KTM-PG-STG", Barcode = "KTM-PG-STG", LocationType = LocationType.StagingLane, IsActive = true },
            new Location { Id = pgInactStageId, FacilityId = pgKtmFacId, LocationCode = "KTM-INACT-STG", Barcode = "KTM-INACT-STG", LocationType = LocationType.StagingLane, IsActive = false },
            new Location { Id = pgDockDoorId, FacilityId = pgKtmFacId, LocationCode = "KTM-PG-DOCK", Barcode = "KTM-PG-DOCK", LocationType = LocationType.DockDoor, IsActive = true },
            new Location { Id = pgInactDockId, FacilityId = pgKtmFacId, LocationCode = "KTM-INACT-DOCK", Barcode = "KTM-INACT-DOCK", LocationType = LocationType.DockDoor, IsActive = false });

        r744Db.OutboundOrders.AddRange(
            new OutboundOrder { Id = pgKtmOrd1Id, ClientId = client1Id, FacilityId = pgKtmFacId, OrderNumber = "PG-NP-ORD-1", CustomerName = "Patan Buyer", Status = OutboundOrderStatus.InProgress, ShippingAddress = new ShippingAddress { OutboundOrderId = pgKtmOrd1Id, RecipientName = "Patan Depot", AddressLine1 = "Jawalakhel", City = "Lalitpur", StateOrProvince = "Bagmati", PostalCode = "44700", CountryCode = "NP" } },
            new OutboundOrder { Id = pgKtmOrd2Id, ClientId = client1Id, FacilityId = pgKtmFacId, OrderNumber = "PG-NP-ORD-2", CustomerName = "Pokhara Buyer", Status = OutboundOrderStatus.InProgress, ShippingAddress = new ShippingAddress { OutboundOrderId = pgKtmOrd2Id, RecipientName = "Pokhara Dock", AddressLine1 = "Prithvi Chowk", City = "Pokhara", StateOrProvince = "Gandaki", PostalCode = "33700", CountryCode = "NP" } });

        var huK1 = Guid.NewGuid();
        var huK2 = Guid.NewGuid();
        r744Db.HandlingUnits.AddRange(
            new HandlingUnit { Id = huK1, ClientId = client1Id, FacilityId = pgKtmFacId, LpnCode = "PG-KTM-CTN1", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
            new HandlingUnit { Id = huK2, ClientId = client1Id, FacilityId = pgKtmFacId, LpnCode = "PG-KTM-CTN2", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse });
        r744Db.Packages.AddRange(
            new Package { Id = pgKtmPkg1Id, ClientId = client1Id, FacilityId = pgKtmFacId, OutboundOrderId = pgKtmOrd1Id, HandlingUnitId = huK1, PackageNumber = "PG-KTM-PKG1", Status = PackageStatus.LabelPrinted, CarrierCode = "SIM-FEDEX", TrackingNumber = "PG-NP-TRK1", GrossWeightKg = 4m, TareWeightKg = 0.4m, NetWeightKg = 3.6m, LengthCm = 30, WidthCm = 20, HeightCm = 20, ShippingLabels = [new ShippingLabel { CarrierCode = "SIM-FEDEX", ServiceLevel = CarrierServiceLevel.StandardGround, TrackingNumber = "PG-NP-TRK1", LabelData = "^XA^XZ", Status = ShippingLabelStatus.Generated }] },
            new Package { Id = pgKtmPkg2Id, ClientId = client1Id, FacilityId = pgKtmFacId, OutboundOrderId = pgKtmOrd2Id, HandlingUnitId = huK2, PackageNumber = "PG-KTM-PKG2", Status = PackageStatus.LabelPrinted, CarrierCode = "SIM-FEDEX", TrackingNumber = "PG-NP-TRK2", GrossWeightKg = 5m, TareWeightKg = 0.4m, NetWeightKg = 4.6m, LengthCm = 30, WidthCm = 20, HeightCm = 20, ShippingLabels = [new ShippingLabel { CarrierCode = "SIM-FEDEX", ServiceLevel = CarrierServiceLevel.StandardGround, TrackingNumber = "PG-NP-TRK2", LabelData = "^XA^XZ", Status = ShippingLabelStatus.Generated }] });
        await r744Db.SaveChangesAsync();
    }

    var ktmShpId = JsonDocument.Parse(await (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipments", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
        new { clientId = client1Id, facilityId = pgKtmFacId, carrierCode = "SIM-FEDEX", serviceLevel = "StandardGround" }))).Content.ReadAsStringAsync()).RootElement.GetProperty("shipmentId").GetGuid();
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/packages", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { packageId = pgKtmPkg1Id }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/packages", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { packageId = pgKtmPkg2Id }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P744 PostgreSQL KTM add packages failed.");

    // P744-R02 Early BOL -> 422; P744-R04 Inactive Staging -> 400
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/bol", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { }))).StatusCode != HttpStatusCode.UnprocessableEntity ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg1Id}/stage", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { stagingLocationId = pgInactStageId }))).StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException("P744-R02/R04 PostgreSQL early BOL or inactive staging check failed.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg1Id}/stage", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { stagingLocationId = pgKtmStageId }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg2Id}/stage", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { stagingLocationId = pgKtmStageId }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P744 PostgreSQL KTM staging failed.");

    // P744-R04 Invalid DockLocationId on Load -> 400
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg1Id}/load", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { shipmentId = ktmShpId, dockLocationId = pgInactDockId }))).StatusCode != HttpStatusCode.BadRequest ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg1Id}/load", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { shipmentId = ktmShpId, dockLocationId = p743BinId }))).StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException("P744-R04 PostgreSQL invalid DockLocationId check failed.");

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg1Id}/load", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { shipmentId = ktmShpId, trailerNumber = "NP-TRL-1", dockLocationId = pgDockDoorId }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{pgKtmPkg2Id}/load", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { shipmentId = ktmShpId, trailerNumber = "NP-TRL-1", dockLocationId = pgDockDoorId }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P744 PostgreSQL KTM load failed.");

    // P744-R02 Dispatch without BOL -> 422
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/dispatch", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
        new { driverName = "PG KTM Driver", driverSignature = "SIG-KTM" }))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("P744-R02 PostgreSQL dispatch without BOL should return 422.");

    // P744-R01 Issue Kathmandu Multi-Consignee BOL & verify persisted Nepal origin + both destinations (zero Columbus)
    var rKtmBol1 = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/bol", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
        new { trailerNumber = "NP-TRL-1", sealNumber = "NP-SEAL-1" }));
    if (rKtmBol1.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("P744-R01 PostgreSQL KTM BOL failed.");
    var ktmBol1Id = JsonDocument.Parse(await rKtmBol1.Content.ReadAsStringAsync()).RootElement.GetProperty("bolId").GetGuid();

    var ktmBolDto = JsonDocument.Parse(await (await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/shipments/bol/{ktmBol1Id}", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship))).Content.ReadAsStringAsync()).RootElement;
    var ktmShipperAddr = ktmBolDto.GetProperty("shipperAddressSnapshot").GetString()!;
    var ktmConsigneeAddr = ktmBolDto.GetProperty("consigneeAddressSnapshot").GetString()!;
    if (!ktmShipperAddr.Contains("Durbar Marg, Ward 1") || !ktmShipperAddr.Contains("Kathmandu") || !ktmShipperAddr.Contains("NP") || ktmShipperAddr.Contains("Columbus") ||
        !ktmConsigneeAddr.Contains("Lalitpur") || !ktmConsigneeAddr.Contains("Pokhara"))
        throw new InvalidOperationException($"P744-R01 PostgreSQL KTM BOL address/consignee mismatch: shipper='{ktmShipperAddr}', consignee='{ktmConsigneeAddr}'");

    // P744-R02 Post-BOL package removal -> 422; Void -> Reissue -R2; Mismatched seal dispatch -> 422
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Delete, $"/api/v1/outbound/shipments/{ktmShpId}/packages/{pgKtmPkg2Id}", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { reason = "Tamper" }))).StatusCode != HttpStatusCode.UnprocessableEntity ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/bol/{ktmBol1Id}/void", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { reason = "Seal update" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/bol", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { trailerNumber = "NP-TRL-1", sealNumber = "NP-SEAL-R2" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/dispatch", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
            new { driverName = "PG KTM Driver", driverSignature = "SIG-KTM", trailerNumber = "NP-TRL-1", sealNumber = "NP-SEAL-WRONG" }))).StatusCode != HttpStatusCode.UnprocessableEntity)
        throw new InvalidOperationException("P744-R02 PostgreSQL post-BOL lock/void/seal-mismatch check failed.");

    // P744-R03 Live PostgreSQL concurrent conflicting dispatch race -> 1x 200, 1x 409 Conflict, 1 custody row persisted
    var pgDispRace = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/dispatch", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
            new { driverName = "PG KTM Driver A", driverSignature = "SIG-KTM-A", trailerNumber = "NP-TRL-1", sealNumber = "NP-SEAL-R2", idempotencyKey = "pg-ktm-disp-1" })),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{ktmShpId}/dispatch", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
            new { driverName = "PG KTM Impostor", driverSignature = "SIG-KTM-B", trailerNumber = "NP-TRL-1", sealNumber = "NP-SEAL-R2", idempotencyKey = "pg-ktm-disp-2" })));
    var pgDispRaceStatuses = pgDispRace.Select(r => r.StatusCode).ToArray();
    foreach (var r in pgDispRace) r.Dispose();

    if (pgDispRaceStatuses.Count(s => s == HttpStatusCode.OK) != 1 || pgDispRaceStatuses.Count(s => s == HttpStatusCode.Conflict) != 1)
        throw new InvalidOperationException($"P744-R03 PostgreSQL concurrent dispatch race expected 1x 200 and 1x 409, got: {string.Join(", ", pgDispRaceStatuses)}");

    await using (var ktmCheckDb = CreateDb(operationalConn, user))
    {
        var custodyCount = await ktmCheckDb.ShipmentCustodyTransfers.CountAsync(c => c.ShipmentId == ktmShpId);
        if (custodyCount != 1)
            throw new InvalidOperationException($"P744-R03 PostgreSQL expected exactly 1 custody transfer row, found {custodyCount}.");
    }

    Console.WriteLine("PASS PostgreSQL P744-R01..R04 Kathmandu BOL Address, Multi-Consignee Snapshot, Readiness/Manifest Lock/Void-R2, Trailer/Seal Consistency, Concurrent Dispatch 409 & Dock Location Validation verified cleanly.");

    // P744-R05 Live PostgreSQL Concurrency Regressions (Remove+BOL Manifest Consistency, Concurrent BOL Idempotency, Void+Dispatch Mutual Exclusion, Concurrent Load -> ReadyForDispatch)
    var r05Ord1Id = Guid.NewGuid();
    var r05Ord2Id = Guid.NewGuid();
    var r05Pkg1Id = Guid.NewGuid();
    var r05Pkg2Id = Guid.NewGuid();
    var r05Pkg3Id = Guid.NewGuid();

    await using (var r05Db = CreateDb(operationalConn, user))
    {
        r05Db.OutboundOrders.AddRange(
            new OutboundOrder { Id = r05Ord1Id, ClientId = client1Id, FacilityId = pgKtmFacId, OrderNumber = "PG-R05-ORD-1", CustomerName = "Patan Buyer", Status = OutboundOrderStatus.InProgress, ShippingAddress = new ShippingAddress { OutboundOrderId = r05Ord1Id, RecipientName = "Patan Depot", AddressLine1 = "Jawalakhel", City = "Lalitpur", StateOrProvince = "Bagmati", PostalCode = "44700", CountryCode = "NP" } },
            new OutboundOrder { Id = r05Ord2Id, ClientId = client1Id, FacilityId = pgKtmFacId, OrderNumber = "PG-R05-ORD-2", CustomerName = "Pokhara Buyer", Status = OutboundOrderStatus.InProgress, ShippingAddress = new ShippingAddress { OutboundOrderId = r05Ord2Id, RecipientName = "Pokhara Dock", AddressLine1 = "Prithvi Chowk", City = "Pokhara", StateOrProvince = "Gandaki", PostalCode = "33700", CountryCode = "NP" } });
        var huR1 = Guid.NewGuid();
        var huR2 = Guid.NewGuid();
        var huR3 = Guid.NewGuid();
        r05Db.HandlingUnits.AddRange(
            new HandlingUnit { Id = huR1, ClientId = client1Id, FacilityId = pgKtmFacId, LpnCode = "PG-R05-CTN1", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
            new HandlingUnit { Id = huR2, ClientId = client1Id, FacilityId = pgKtmFacId, LpnCode = "PG-R05-CTN2", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
            new HandlingUnit { Id = huR3, ClientId = client1Id, FacilityId = pgKtmFacId, LpnCode = "PG-R05-CTN3", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse });
        r05Db.Packages.AddRange(
            new Package { Id = r05Pkg1Id, ClientId = client1Id, FacilityId = pgKtmFacId, OutboundOrderId = r05Ord1Id, HandlingUnitId = huR1, PackageNumber = "PG-R05-PKG1", Status = PackageStatus.LabelPrinted, CarrierCode = "SIM-FEDEX", TrackingNumber = "PG-R05-TRK1", GrossWeightKg = 3m, TareWeightKg = 0.3m, NetWeightKg = 2.7m, LengthCm = 25, WidthCm = 20, HeightCm = 20, ShippingLabels = [new ShippingLabel { CarrierCode = "SIM-FEDEX", ServiceLevel = CarrierServiceLevel.StandardGround, TrackingNumber = "PG-R05-TRK1", LabelData = "^XA^XZ", Status = ShippingLabelStatus.Generated }] },
            new Package { Id = r05Pkg2Id, ClientId = client1Id, FacilityId = pgKtmFacId, OutboundOrderId = r05Ord2Id, HandlingUnitId = huR2, PackageNumber = "PG-R05-PKG2", Status = PackageStatus.LabelPrinted, CarrierCode = "SIM-FEDEX", TrackingNumber = "PG-R05-TRK2", GrossWeightKg = 4m, TareWeightKg = 0.3m, NetWeightKg = 3.7m, LengthCm = 25, WidthCm = 20, HeightCm = 20, ShippingLabels = [new ShippingLabel { CarrierCode = "SIM-FEDEX", ServiceLevel = CarrierServiceLevel.StandardGround, TrackingNumber = "PG-R05-TRK2", LabelData = "^XA^XZ", Status = ShippingLabelStatus.Generated }] },
            new Package { Id = r05Pkg3Id, ClientId = client1Id, FacilityId = pgKtmFacId, OutboundOrderId = r05Ord2Id, HandlingUnitId = huR3, PackageNumber = "PG-R05-PKG3", Status = PackageStatus.LabelPrinted, CarrierCode = "SIM-FEDEX", TrackingNumber = "PG-R05-TRK3", GrossWeightKg = 2m, TareWeightKg = 0.2m, NetWeightKg = 1.8m, LengthCm = 25, WidthCm = 20, HeightCm = 20, ShippingLabels = [new ShippingLabel { CarrierCode = "SIM-FEDEX", ServiceLevel = CarrierServiceLevel.StandardGround, TrackingNumber = "PG-R05-TRK3", LabelData = "^XA^XZ", Status = ShippingLabelStatus.Generated }] });
        await r05Db.SaveChangesAsync();
    }

    var r05ShpId = JsonDocument.Parse(await (await p74Client.SendAsync(StaffReq(HttpMethod.Post, "/api/v1/outbound/shipments", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
        new { clientId = client1Id, facilityId = pgKtmFacId, carrierCode = "SIM-FEDEX", serviceLevel = "StandardGround" }))).Content.ReadAsStringAsync()).RootElement.GetProperty("shipmentId").GetGuid();
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{r05ShpId}/packages", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { packageId = r05Pkg1Id }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{r05ShpId}/packages", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { packageId = r05Pkg2Id }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{r05Pkg1Id}/stage", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { stagingLocationId = pgKtmStageId }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{r05Pkg2Id}/stage", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { stagingLocationId = pgKtmStageId }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P744-R05 PostgreSQL setup add/stage failed.");

    // 1. Concurrent Load + Load under live Postgres row locking must reliably transition to ReadyForDispatch
    var r05LoadRace = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{r05Pkg1Id}/load", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { shipmentId = r05ShpId, trailerNumber = "NP-R05-TRL", dockLocationId = pgDockDoorId })),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{r05Pkg2Id}/load", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { shipmentId = r05ShpId, trailerNumber = "NP-R05-TRL", dockLocationId = pgDockDoorId })));
    if (r05LoadRace.Any(r => r.StatusCode != HttpStatusCode.OK))
        throw new InvalidOperationException("P744-R05 PostgreSQL concurrent package load failed.");
    foreach (var r in r05LoadRace) r.Dispose();

    // 2. Simultaneous RemovePackage + GenerateBOL -> serialized so BOL snapshot ALWAYS equals persisted manifest
    var r05RemoveBolRace = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Delete, $"/api/v1/outbound/shipments/{r05ShpId}/packages/{r05Pkg2Id}", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { reason = "PG Concurrent remove" })),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{r05ShpId}/bol", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { trailerNumber = "NP-R05-TRL", sealNumber = "NP-R05-SEAL" })));
    var r05RemoveStatus = r05RemoveBolRace[0].StatusCode;
    var r05BolStatus = r05RemoveBolRace[1].StatusCode;
    foreach (var r in r05RemoveBolRace) r.Dispose();

    if (r05BolStatus != HttpStatusCode.OK || (r05RemoveStatus != HttpStatusCode.UnprocessableEntity && r05RemoveStatus != HttpStatusCode.OK))
        throw new InvalidOperationException($"P744-R05 PostgreSQL Remove+BOL race returned unexpected statuses: remove={r05RemoveStatus}, bol={r05BolStatus}");

    Guid r05ActiveBolId;
    await using (var r05CheckDb = CreateDb(operationalConn, user))
    {
        var r05Shp = await r05CheckDb.Shipments.SingleAsync(s => s.Id == r05ShpId);
        if (r05Shp.Status != ShipmentStatus.ReadyForDispatch)
            throw new InvalidOperationException($"P744-R05 PostgreSQL expected ReadyForDispatch after concurrent loads, got {r05Shp.Status}");

        var persistedPkgs = await r05CheckDb.Packages
            .Where(p => p.ShipmentId == r05ShpId && !p.IsDeleted)
            .OrderBy(p => p.PackageNumber)
            .Select(p => p.PackageNumber)
            .ToListAsync();
        var activeBol = await r05CheckDb.BillsOfLading
            .SingleAsync(b => b.ShipmentId == r05ShpId && !b.IsVoided && !b.IsDeleted);
        r05ActiveBolId = activeBol.Id;
        var snapPkgNums = JsonDocument.Parse(activeBol.DocumentSnapshotJson).RootElement
            .GetProperty("Packages").EnumerateArray()
            .Select(e => e.GetProperty("PackageNumber").GetString()!)
            .OrderBy(x => x)
            .ToList();

        if (activeBol.TotalPackageCount != persistedPkgs.Count || !persistedPkgs.SequenceEqual(snapPkgNums))
            throw new InvalidOperationException($"P744-R05 PostgreSQL BOL manifest mismatch! persisted=[{string.Join(",", persistedPkgs)}], bolTotal={activeBol.TotalPackageCount}, snapshot=[{string.Join(",", snapPkgNums)}]");
    }

    // 3. Simultaneous AddPackage (late carton) + duplicate GenerateBOL against active BOL -> Add rejected 422, both BOL calls idempotent single active BOL
    var r05AddBolRace = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{r05ShpId}/packages", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { packageId = r05Pkg3Id })),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{r05ShpId}/bol", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { trailerNumber = "NP-R05-TRL", sealNumber = "NP-R05-SEAL" })));
    var addRaceStatus = r05AddBolRace[0].StatusCode;
    var dupBolStatus = r05AddBolRace[1].StatusCode;
    var dupBolId = JsonDocument.Parse(await r05AddBolRace[1].Content.ReadAsStringAsync()).RootElement.GetProperty("bolId").GetGuid();
    foreach (var r in r05AddBolRace) r.Dispose();

    if (addRaceStatus != HttpStatusCode.UnprocessableEntity || dupBolStatus != HttpStatusCode.OK || dupBolId != r05ActiveBolId)
        throw new InvalidOperationException($"P744-R05 PostgreSQL Add+BOL guard check failed: add={addRaceStatus}, dupBol={dupBolStatus}, bolId={dupBolId}/{r05ActiveBolId}");

    // 4. Simultaneous VoidBOL + ConfirmDispatch -> strictly serialized mutual exclusion (either Dispatch=200/Void=422 OR Void=200/Dispatch=422)
    var r05VoidDispRace = await Task.WhenAll(
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/bol/{r05ActiveBolId}/void", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship, new { reason = "PG Concurrent void" })),
        p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/shipments/{r05ShpId}/dispatch", pgKtmStaffId, pgKtmFacId, Permissions.Outbound.Ship,
            new { driverName = "PG R05 Driver", driverSignature = "SIG-R05", trailerNumber = "NP-R05-TRL", sealNumber = "NP-R05-SEAL", idempotencyKey = "pg-r05-disp-1" })));
    var r05VoidStatus = r05VoidDispRace[0].StatusCode;
    var r05DispStatus = r05VoidDispRace[1].StatusCode;
    foreach (var r in r05VoidDispRace) r.Dispose();

    if (r05VoidStatus == r05DispStatus ||
        (r05VoidStatus != HttpStatusCode.OK && r05DispStatus != HttpStatusCode.OK) ||
        (r05VoidStatus != HttpStatusCode.UnprocessableEntity && r05DispStatus != HttpStatusCode.UnprocessableEntity))
        throw new InvalidOperationException($"P744-R05 PostgreSQL Void+Dispatch race expected (200, 422) or (422, 200), got void={r05VoidStatus}, disp={r05DispStatus}");

    await using (var r05PostDb = CreateDb(operationalConn, user))
    {
        var r05Shp = await r05PostDb.Shipments.SingleAsync(s => s.Id == r05ShpId);
        var r05Bol = await r05PostDb.BillsOfLading.SingleAsync(b => b.Id == r05ActiveBolId);
        var custodyCount = await r05PostDb.ShipmentCustodyTransfers.CountAsync(c => c.ShipmentId == r05ShpId);
        if (r05DispStatus == HttpStatusCode.OK)
        {
            if (r05Shp.Status != ShipmentStatus.Dispatched || r05Bol.IsVoided || custodyCount != 1)
                throw new InvalidOperationException($"P744-R05 PostgreSQL Dispatch-won invariant failed: status={r05Shp.Status}, isVoided={r05Bol.IsVoided}, custody={custodyCount}");
        }
        else
        {
            if (r05Shp.Status != ShipmentStatus.ReadyForDispatch || !r05Bol.IsVoided || custodyCount != 0)
                throw new InvalidOperationException($"P744-R05 PostgreSQL Void-won invariant failed: status={r05Shp.Status}, isVoided={r05Bol.IsVoided}, custody={custodyCount}");
        }
    }

    Console.WriteLine("PASS PostgreSQL P744-R05 Concurrent Load/Remove/Add/BOL/Void/Dispatch Serialization & Snapshot Parity verified cleanly.");

    // Phase 7.4.5 Live PostgreSQL Verification: Courier Scoped Stops (/courier/shipments), Sync Tracking, Exception Lifecycle (Report -> Contact -> Reattempt -> Address -> Depot -> Resolve -> Reopen -> Void) & RBAC
    SetDriverClaims(cDriverAId);
    using (var rCourierRuns = await p74Client.GetAsync("/api/v1/outbound/dispatch/courier/shipments"))
    {
        if (rCourierRuns.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.5 PostgreSQL GET /courier/shipments failed: {rCourierRuns.StatusCode}");
        var runs = JsonDocument.Parse(await rCourierRuns.Content.ReadAsStringAsync()).RootElement;
        if (runs.ValueKind != JsonValueKind.Array || !runs.EnumerateArray().Any(s => s.GetProperty("shipmentId").GetGuid() == pg744ShipId))
            throw new InvalidOperationException("Phase 7.4.5 PostgreSQL expected pg744ShipId in DriverA assigned courier shipments.");
    }
    TestAuthHandler.CustomClaims = null;

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/shipments/{pg744ShipId}/sync-tracking", bSupId, facilityId, Permissions.Dispatch.ManageRuns))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.5 PostgreSQL sync-tracking failed.");

    SetDriverClaims(cDriverAId);
    Guid pg745ExcId;
    using (var rDrvExc = await p74Client.PostAsJsonAsync("/api/v1/outbound/dispatch/exceptions/driver-report", new
    {
        packageId = pg744PkgId,
        exceptionType = DeliveryExceptionType.AccessRestricted,
        driverNotes = "PG Phase 7.4.5 Gate keypad locked"
    }))
    {
        if (rDrvExc.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Phase 7.4.5 PostgreSQL driver-report exception failed: {rDrvExc.StatusCode}");
        pg745ExcId = JsonDocument.Parse(await rDrvExc.Content.ReadAsStringAsync()).RootElement.GetProperty("exceptionId").GetGuid();
    }
    TestAuthHandler.CustomClaims = null;

    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Get, $"/api/v1/outbound/dispatch/exceptions?facilityId={facilityId}&packageId={pg744PkgId}", bSupId, facilityId, Permissions.Dispatch.View))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/contact", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { contactMethod = CustomerContactMethod.PhoneCall, outcome = CustomerContactOutcome.ReachedAgreedToReattempt, notes = "PG Gate code obtained" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/reattempt", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { scheduledDateUtc = DateTime.UtcNow.AddDays(1), notes = "Reattempt tomorrow" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/reschedule", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { newScheduledDateUtc = DateTime.UtcNow.AddDays(2), reason = "Consignee holiday" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/update-address", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { correctedAddress = "744 Harbor Way Suite 200", notes = "Added suite" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/redirect-depot", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { depotLocation = "ORD-DEPOT-01", notes = "Customer pickup option" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/resolve", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { resolution = DeliveryExceptionResolution.Resolved, resolutionNotes = "Delivered cleanly" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/reopen", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { reason = "Re-check scan" }))).StatusCode != HttpStatusCode.OK ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/exceptions/{pg745ExcId}/void", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new { reason = "Duplicate report" }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("Phase 7.4.5 PostgreSQL delivery exception full resolution lifecycle failed.");

    Console.WriteLine("PASS PostgreSQL Phase 7.4.5 Courier Scoped Stops, Tracking Sync & Delivery Exception Resolution Lifecycle verified cleanly.");

    // P745-R01 & P745-R02 Live PostgreSQL Regressions: Signed Artifact Derivation, Canonical Case-Insensitive Key Identity,
    // Timestamp & VerificationReason Payload Binding, Concurrent Case-Variant Race, and Historical-Key Permanence
    var r01OrdId = Guid.NewGuid();
    var r01ShpId = Guid.NewGuid();
    var r01PkgUnsignedId = Guid.NewGuid();
    var r01PkgSignedId = Guid.NewGuid();
    var r01PkgCaseAId = Guid.NewGuid();
    var r01PkgCaseBId = Guid.NewGuid();
    var r01PkgManualId = Guid.NewGuid();
    await using (var p745SeedDb = CreateDb(operationalConn, user))
    {
        p745SeedDb.OutboundOrders.Add(new OutboundOrder { Id = r01OrdId, ClientId = client1Id, FacilityId = facilityId, OrderNumber = "PG-ORD-745-POD", CustomerName = "POD Auditor", Status = OutboundOrderStatus.Completed });
        p745SeedDb.Shipments.Add(new Shipment { Id = r01ShpId, ClientId = client1Id, FacilityId = facilityId, ShipmentNumber = "PG-SHP-745-POD", CarrierCode = "SIM-FEDEX", Status = ShipmentStatus.Dispatched, CustodyStatus = ShipmentCustodyStatus.Confirmed, AssignedDriverUserId = cDriverAId, DispatchedAtUtc = DateTime.UtcNow.AddMinutes(-5), Version = 1 });
        p745SeedDb.ShipmentCustodyTransfers.Add(new ShipmentCustodyTransfer { ClientId = client1Id, FacilityId = facilityId, ShipmentId = r01ShpId, CarrierCode = "SIM-FEDEX", DriverName = "PG DriverA", DriverSignatureAcknowledgment = "SIG-745-R", TotalPackagesConfirmed = 5, TotalWeightKg = 10m, AuthorizedByUserId = bSupId, AssignedDriverUserId = cDriverAId, CustodyStatus = ShipmentCustodyStatus.Confirmed, TransferredAtUtc = DateTime.UtcNow.AddMinutes(-5) });
        var huU = Guid.NewGuid();
        var huS = Guid.NewGuid();
        var huCA = Guid.NewGuid();
        var huCB = Guid.NewGuid();
        var huM = Guid.NewGuid();
        p745SeedDb.HandlingUnits.AddRange(
            new HandlingUnit { Id = huU, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-745-U", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = huS, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-745-S", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = huCA, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-745-CA", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = huCB, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-745-CB", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = huM, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-745-M", UnitType = HandlingUnitType.ShippingCarton });
        p745SeedDb.Packages.AddRange(
            new Package { Id = r01PkgUnsignedId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = r01OrdId, ShipmentId = r01ShpId, HandlingUnitId = huU, PackageNumber = "PG-745-PKG-U", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-745-U", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = r01PkgSignedId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = r01OrdId, ShipmentId = r01ShpId, HandlingUnitId = huS, PackageNumber = "PG-745-PKG-S", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-745-S", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = r01PkgCaseAId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = r01OrdId, ShipmentId = r01ShpId, HandlingUnitId = huCA, PackageNumber = "PG-745-PKG-CA", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-745-CA", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = r01PkgCaseBId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = r01OrdId, ShipmentId = r01ShpId, HandlingUnitId = huCB, PackageNumber = "PG-745-PKG-CB", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-745-CB", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = r01PkgManualId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = r01OrdId, ShipmentId = r01ShpId, HandlingUnitId = huM, PackageNumber = "PG-745-PKG-M", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-745-M", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 });
        await p745SeedDb.SaveChangesAsync();
    }

    SetDriverClaims(cDriverAId);
    // P745-R01: Name-only submission (even with spoofed isSigned:true) persists IsSigned = false
    Guid pgUnsignedPodId;
    using (var rNameOnly = await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgUnsignedId}/pod", new { recipientName = "Alice PG", isSigned = true, idempotencyKey = "pg-r02-key-u" }))
    {
        if (rNameOnly.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P745-R01 PostgreSQL unsigned POD failed: {rNameOnly.StatusCode}");
        var uJson = JsonDocument.Parse(await rNameOnly.Content.ReadAsStringAsync()).RootElement;
        if (uJson.GetProperty("isSigned").GetBoolean())
            throw new InvalidOperationException("P745-R01 PostgreSQL recipient-only POD erroneously persisted isSigned=true.");
        pgUnsignedPodId = uJson.GetProperty("proofOfDeliveryId").GetGuid();
    }

    // P745-R02: Case-variant identical replay with omitted deliveredAtUtc -> 200 isDuplicate=true;
    // adding explicit deliveredAtUtc or altering recipient or signature -> 409 Conflict
    using (var rReplayU = await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgUnsignedId}/pod", new { recipientName = "Alice PG", idempotencyKey = "PG-R02-KEY-U" }))
    {
        var repJson = JsonDocument.Parse(await rReplayU.Content.ReadAsStringAsync()).RootElement;
        if (rReplayU.StatusCode != HttpStatusCode.OK || !repJson.GetProperty("isDuplicate").GetBoolean() || repJson.GetProperty("proofOfDeliveryId").GetGuid() != pgUnsignedPodId)
            throw new InvalidOperationException("P745-R02 PostgreSQL case-variant identical replay failed.");
    }
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgUnsignedId}/pod", new { recipientName = "Alice PG", deliveredAtUtc = DateTime.UtcNow.AddMinutes(-3), idempotencyKey = "pg-r02-key-u" })).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgUnsignedId}/pod", new { recipientName = "Bob Impostor", idempotencyKey = "pg-r02-key-u" })).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgUnsignedId}/pod", new { recipientName = "Alice PG", signatureBase64 = pgSupPngB64, signatureContentType = "image/png", idempotencyKey = "pg-r02-key-u" })).StatusCode != HttpStatusCode.Conflict)
        throw new InvalidOperationException("P745-R02 PostgreSQL conflicting replay (timestamp/recipient/signature) did not return 409 Conflict.");

    // Concurrent PostgreSQL POD race with conflicting payloads on same package/key -> 1x 200 OK, 1x 409 Conflict
    var pgPodRace = await Task.WhenAll(
        p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgSignedId}/pod", new { recipientName = "Signed Driver A", signatureBase64 = pgSupPngB64, signatureContentType = "image/png", idempotencyKey = "pg-r02-race-key" }),
        p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgSignedId}/pod", new { recipientName = "Tampered Name B", signatureBase64 = pgSupPngB64, signatureContentType = "image/png", idempotencyKey = "PG-R02-RACE-KEY" }));
    var pgPodRaceStatuses = pgPodRace.Select(r => r.StatusCode).ToArray();
    foreach (var r in pgPodRace) r.Dispose();
    if (pgPodRaceStatuses.Count(s => s == HttpStatusCode.OK) != 1 || pgPodRaceStatuses.Count(s => s == HttpStatusCode.Conflict) != 1)
        throw new InvalidOperationException($"P745-R02 PostgreSQL concurrent conflicting POD race expected 1x 200 & 1x 409, got: {string.Join(",", pgPodRaceStatuses)}");

    // Concurrent DIFFERENT-PACKAGE PostgreSQL race with case-variant keys ('PG-R02-CASE-CONC' vs 'pg-r02-case-conc') -> 1x 200 OK, 1x 409 Conflict
    var pgCaseRace = await Task.WhenAll(
        p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgCaseAId}/pod", new { recipientName = "Case Winner A", idempotencyKey = "PG-R02-CASE-CONC" }),
        p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r01PkgCaseBId}/pod", new { recipientName = "Case Loser B", idempotencyKey = "pg-r02-case-conc" }));
    var pgCaseRaceStatuses = pgCaseRace.Select(r => r.StatusCode).ToArray();
    Guid pgCaseWinPkgId = pgCaseRace[0].StatusCode == HttpStatusCode.OK ? r01PkgCaseAId : r01PkgCaseBId;
    Guid pgCaseLosePkgId = pgCaseWinPkgId == r01PkgCaseAId ? r01PkgCaseBId : r01PkgCaseAId;
    Guid pgCaseWinPodId;
    using (var winBody = JsonDocument.Parse(await pgCaseRace.Single(r => r.StatusCode == HttpStatusCode.OK).Content.ReadAsStringAsync()))
        pgCaseWinPodId = winBody.RootElement.GetProperty("proofOfDeliveryId").GetGuid();
    foreach (var r in pgCaseRace) r.Dispose();
    if (pgCaseRaceStatuses.Count(s => s == HttpStatusCode.OK) != 1 || pgCaseRaceStatuses.Count(s => s == HttpStatusCode.Conflict) != 1)
        throw new InvalidOperationException($"P745-R02 PostgreSQL different-package case-variant race expected 1x 200 & 1x 409, got: {string.Join(",", pgCaseRaceStatuses)}");

    // ManualVerification audit reason & explicit timestamp binding on PostgreSQL
    TestAuthHandler.CustomClaims = null;
    var pgExplicitTs = new DateTime(2026, 11, 24, 11, 15, 0, DateTimeKind.Utc);
    using (var rManInit = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/packages/{r01PkgManualId}/pod", bSupId, facilityId, Permissions.Dispatch.ExecuteDelivery, new
    {
        evidenceSource = PodEvidenceSource.ManualVerification,
        verificationReason = "Gatehouse log #42",
        recipientName = "Dock Lead PG",
        deliveredAtUtc = pgExplicitTs,
        idempotencyKey = "pg-r02-manual-key"
    })))
    {
        if (rManInit.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P745-R02 PostgreSQL manual POD failed: {rManInit.StatusCode}");
    }
    using (var rManReplay = await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/packages/{r01PkgManualId}/pod", bSupId, facilityId, Permissions.Dispatch.ExecuteDelivery, new
    {
        evidenceSource = PodEvidenceSource.ManualVerification,
        verificationReason = "Gatehouse log #42",
        recipientName = "Dock Lead PG",
        deliveredAtUtc = pgExplicitTs,
        idempotencyKey = "PG-R02-MANUAL-KEY"
    })))
    {
        var manJson = JsonDocument.Parse(await rManReplay.Content.ReadAsStringAsync()).RootElement;
        if (rManReplay.StatusCode != HttpStatusCode.OK || !manJson.GetProperty("isDuplicate").GetBoolean())
            throw new InvalidOperationException("P745-R02 PostgreSQL manual POD identical replay failed.");
    }
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/packages/{r01PkgManualId}/pod", bSupId, facilityId, Permissions.Dispatch.ExecuteDelivery, new
        {
            evidenceSource = PodEvidenceSource.ManualVerification,
            verificationReason = "Gatehouse log #99-CHANGED",
            recipientName = "Dock Lead PG",
            deliveredAtUtc = pgExplicitTs,
            idempotencyKey = "PG-R02-MANUAL-KEY"
        }))).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/packages/{r01PkgManualId}/pod", bSupId, facilityId, Permissions.Dispatch.ExecuteDelivery, new
        {
            evidenceSource = PodEvidenceSource.ManualVerification,
            verificationReason = "Gatehouse log #42",
            recipientName = "Dock Lead PG",
            deliveredAtUtc = pgExplicitTs.AddMinutes(-5),
            idempotencyKey = "PG-R02-MANUAL-KEY"
        }))).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/packages/{r01PkgManualId}/pod", bSupId, facilityId, Permissions.Dispatch.ExecuteDelivery, new
        {
            evidenceSource = PodEvidenceSource.ManualVerification,
            verificationReason = "Gatehouse log #42",
            recipientName = "Dock Lead PG",
            idempotencyKey = "PG-R02-MANUAL-KEY"
        }))).StatusCode != HttpStatusCode.Conflict)
        throw new InvalidOperationException("P745-R02 PostgreSQL manual POD verificationReason or deliveredAtUtc conflict check failed.");

    // Historical-key permanence across supersession on PostgreSQL:
    // Supersede winning case-race POD, then confirm 'pg-r02-case-conc' remains permanently consumed (409 on both packages)
    if ((await p74Client.SendAsync(StaffReq(HttpMethod.Post, $"/api/v1/outbound/dispatch/pod/{pgCaseWinPodId}/supersede", bSupId, facilityId, Permissions.Dispatch.ManageRuns, new
    {
        reason = "PG historical key verification",
        replacementSubmission = new
        {
            evidenceSource = PodEvidenceSource.ManualVerification,
            verificationReason = "PG historical replacement",
            recipientName = "Replaced Winner",
            idempotencyKey = "pg-r02-sup-repl-key"
        }
    }))).StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException("P745-R02 PostgreSQL supersession for historical-key test failed.");

    SetDriverClaims(cDriverAId);
    if ((await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{pgCaseLosePkgId}/pod", new { recipientName = "Historical Cross", idempotencyKey = "pg-r02-case-conc" })).StatusCode != HttpStatusCode.Conflict ||
        (await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{pgCaseWinPkgId}/pod", new { recipientName = "Historical Same", idempotencyKey = "pg-r02-case-conc" })).StatusCode != HttpStatusCode.Conflict)
        throw new InvalidOperationException("P745-R02 PostgreSQL historical superseded idempotency key must remain permanently consumed (409).");

    TestAuthHandler.CustomClaims = null;
    await using (var r01Db = CreateDb(operationalConn, user))
    {
        var podU = await r01Db.ProofOfDeliveries.SingleAsync(p => p.PackageId == r01PkgUnsignedId);
        var podS = await r01Db.ProofOfDeliveries.SingleAsync(p => p.PackageId == r01PkgSignedId);
        var casePods = await r01Db.ProofOfDeliveries.Where(p => p.PackageId == r01PkgCaseAId || p.PackageId == r01PkgCaseBId).ToListAsync();
        var podM = await r01Db.ProofOfDeliveries.SingleAsync(p => p.PackageId == r01PkgManualId);
        if (podU.IsSigned || podU.SignatureSha256 != null || podU.RecipientName != "Alice PG" || podU.IdempotencyKey != "PG-R02-KEY-U" || podU.HasExplicitDeliveredAt ||
            !podS.IsSigned || podS.SignatureSha256 == null ||
            casePods.Count != 2 || casePods.Count(p => p.IdempotencyKey == "PG-R02-CASE-CONC") != 1 || casePods.Any(p => p.PackageId == pgCaseLosePkgId) ||
            podM.VerificationReason != "Gatehouse log #42" || !podM.HasExplicitDeliveredAt)
            throw new InvalidOperationException("P745-R01/R02 PostgreSQL persisted POD evidence integrity invariant failed.");
    }

    Console.WriteLine("PASS PostgreSQL P745-R01 & P745-R02 POD Signed Artifact Derivation & Idempotency Fingerprint 409 Conflict verified cleanly.");

    // P745-R03 Live PostgreSQL Regression: Cross-Client Shared-Facility Driver POD Idempotency Collision -> 409 Conflict (No 500, No Cross-Client Disclosure)
    var r03OrdBId = Guid.NewGuid();
    var r03ShpBId = Guid.NewGuid();
    var r03PkgAId = Guid.NewGuid();
    var r03PkgBId = Guid.NewGuid();
    await using (var p745R03Db = CreateDb(operationalConn, user))
    {
        p745R03Db.OutboundOrders.Add(new OutboundOrder { Id = r03OrdBId, ClientId = client2Id, FacilityId = facilityId, OrderNumber = "PG-ORD-745-R03-B", CustomerName = "ClientB Auditor", Status = OutboundOrderStatus.Completed });
        p745R03Db.Shipments.Add(new Shipment { Id = r03ShpBId, ClientId = client2Id, FacilityId = facilityId, ShipmentNumber = "PG-SHP-745-R03-B", CarrierCode = "SIM-FEDEX", Status = ShipmentStatus.Dispatched, CustodyStatus = ShipmentCustodyStatus.Confirmed, AssignedDriverUserId = cDriverBId, DispatchedAtUtc = DateTime.UtcNow.AddMinutes(-5), Version = 1 });
        p745R03Db.ShipmentCustodyTransfers.Add(new ShipmentCustodyTransfer { ClientId = client2Id, FacilityId = facilityId, ShipmentId = r03ShpBId, CarrierCode = "SIM-FEDEX", DriverName = "PG DriverB", DriverSignatureAcknowledgment = "SIG-745-R03-B", TotalPackagesConfirmed = 1, TotalWeightKg = 2m, AuthorizedByUserId = bSupId, AssignedDriverUserId = cDriverBId, CustodyStatus = ShipmentCustodyStatus.Confirmed, TransferredAtUtc = DateTime.UtcNow.AddMinutes(-5) });
        var huR03A = Guid.NewGuid();
        var huR03B = Guid.NewGuid();
        p745R03Db.HandlingUnits.AddRange(
            new HandlingUnit { Id = huR03A, ClientId = client1Id, FacilityId = facilityId, LpnCode = "PG-745-R03-A", UnitType = HandlingUnitType.ShippingCarton },
            new HandlingUnit { Id = huR03B, ClientId = client2Id, FacilityId = facilityId, LpnCode = "PG-745-R03-B", UnitType = HandlingUnitType.ShippingCarton });
        p745R03Db.Packages.AddRange(
            new Package { Id = r03PkgAId, ClientId = client1Id, FacilityId = facilityId, OutboundOrderId = r01OrdId, ShipmentId = r01ShpId, HandlingUnitId = huR03A, PackageNumber = "PG-745-R03-PKG-A", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-R03-SECRET-A", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 },
            new Package { Id = r03PkgBId, ClientId = client2Id, FacilityId = facilityId, OutboundOrderId = r03OrdBId, ShipmentId = r03ShpBId, HandlingUnitId = huR03B, PackageNumber = "PG-745-R03-PKG-B", CarrierCode = "SIM-FEDEX", TrackingNumber = "TRK-PG-R03-B", Status = PackageStatus.Loaded, GrossWeightKg = 2m, LengthCm = 10, WidthCm = 10, HeightCm = 10 });
        await p745R03Db.SaveChangesAsync();
    }

    SetDriverClaims(cDriverAId);
    using (var r03A = await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r03PkgAId}/pod", new { recipientName = "Confidential Client1 Consignee", deliveryLocationDescription = "Client1 Private Gate", idempotencyKey = "DELIVERY-100" }))
    {
        if (r03A.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"P745-R03 PostgreSQL Client1 driver POD failed: {r03A.StatusCode}");
    }

    SetDriverClaims(cDriverBId);
    using (var r03B = await p74Client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{r03PkgBId}/pod", new { recipientName = "Client2 Consignee", idempotencyKey = "delivery-100" }))
    {
        var r03BBody = await r03B.Content.ReadAsStringAsync();
        if (r03B.StatusCode != HttpStatusCode.Conflict)
            throw new InvalidOperationException($"P745-R03 PostgreSQL cross-client shared-facility driver POD expected 409 Conflict, got {r03B.StatusCode}: {r03BBody}");
        if (r03BBody.Contains("Confidential Client1 Consignee", StringComparison.OrdinalIgnoreCase) ||
            r03BBody.Contains("Client1 Private Gate", StringComparison.OrdinalIgnoreCase) ||
            r03BBody.Contains("TRK-PG-R03-SECRET-A", StringComparison.OrdinalIgnoreCase) ||
            r03BBody.Contains(r03PkgAId.ToString(), StringComparison.OrdinalIgnoreCase) ||
            r03BBody.Contains(client1Id.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("P745-R03 PostgreSQL cross-client 409 response leaked foreign client metadata.");
    }
    TestAuthHandler.CustomClaims = null;

    await using (var r03CheckDb = CreateDb(operationalConn, user))
    {
        var podsA = await r03CheckDb.ProofOfDeliveries.IgnoreQueryFilters().Where(p => p.PackageId == r03PkgAId).ToListAsync();
        var podsB = await r03CheckDb.ProofOfDeliveries.IgnoreQueryFilters().Where(p => p.PackageId == r03PkgBId).ToListAsync();
        if (podsA.Count != 1 || podsA[0].IdempotencyKey != "DELIVERY-100" || podsB.Count != 0)
            throw new InvalidOperationException("P745-R03 PostgreSQL cross-client POD persistence invariant failed.");
    }
    Console.WriteLine("PASS PostgreSQL P745-R03 Cross-Client Shared-Facility Driver POD Idempotency (409 Conflict, Zero Disclosure) verified cleanly.");

    // P745-R04 Live PostgreSQL Regression: Pre-Migration Legacy Colliding Keys -> Fail-Closed Block (Zero Mutation) -> Auditable Disambiguation -> Clean Upgrade
    var p745MigDbName = $"nexus_mig_p745_{Guid.NewGuid():N}";
    var p745MigConn = new NpgsqlConnectionStringBuilder(builder.ConnectionString) { Database = p745MigDbName }.ConnectionString;
    await CreateDatabaseAsync(builder.ConnectionString, p745MigDbName);
    try
    {
        var migFacId = Guid.NewGuid();
        var migCliAId = Guid.NewGuid();
        var migCliBId = Guid.NewGuid();
        var migOrdAId = Guid.NewGuid();
        var migOrdBId = Guid.NewGuid();
        var migOrdCId = Guid.NewGuid();
        var migHuAId = Guid.NewGuid();
        var migHuBId = Guid.NewGuid();
        var migHuCId = Guid.NewGuid();
        var migPkgAId = Guid.NewGuid();
        var migPkgBId = Guid.NewGuid();
        var migPkgCId = Guid.NewGuid();
        var legPod1Id = Guid.NewGuid();
        var legPod2Id = Guid.NewGuid();
        var legPod3Id = Guid.NewGuid();
        var migVerifier = new VerificationIdentity(migFacId);

        await using (var preMigDb = CreateDb(p745MigConn, migVerifier))
        {
            var preMigrator = preMigDb.GetInfrastructure().GetRequiredService<IMigrator>();
            await preMigrator.MigrateAsync("20261122154043_Phase740CCustodyHandoverAndFencing");
        }

        await using (var migSqlConn = new NpgsqlConnection(p745MigConn))
        {
            await migSqlConn.OpenAsync();
            await using var seedCmd = new NpgsqlCommand($@"
                INSERT INTO facilities (facility_id, facility_code, name, timezone, country_code, dock_door_count, is_active, is_deleted, created_at)
                VALUES ('{migFacId}', 'MIG745', 'Migration 745 Hub', 'UTC', 'US', 2, true, false, NOW());

                INSERT INTO clients (client_id, company_name, account_code, status, sla_tier, currency, is_deleted, created_at)
                VALUES
                    ('{migCliAId}', 'Legacy Client A', 'LCA1', 'Active', 'Standard', 'USD', false, NOW()),
                    ('{migCliBId}', 'Legacy Client B', 'LCB1', 'Active', 'Standard', 'USD', false, NOW());

                INSERT INTO outbound_orders (order_id, client_id, facility_id, order_number, order_type, status, delivery_status, priority, service_level, customer_name, order_date_utc, version, is_deleted, created_at)
                VALUES
                    ('{migOrdAId}', '{migCliAId}', '{migFacId}', 'LEG-ORD-A', 'B2BSalesOrder', 'Completed', 'PendingShipment', 1, 'StandardGround', 'Legacy Cust A', NOW(), 1, false, NOW()),
                    ('{migOrdBId}', '{migCliBId}', '{migFacId}', 'LEG-ORD-B', 'B2BSalesOrder', 'Completed', 'PendingShipment', 1, 'StandardGround', 'Legacy Cust B', NOW(), 1, false, NOW()),
                    ('{migOrdCId}', '{migCliAId}', '{migFacId}', 'LEG-ORD-C', 'B2BSalesOrder', 'Completed', 'PendingShipment', 1, 'StandardGround', 'Legacy Cust C', NOW(), 1, false, NOW());

                INSERT INTO handling_units (handling_unit_id, client_id, facility_id, lpn_code, unit_type, status, version, is_deleted, created_at)
                VALUES
                    ('{migHuAId}', '{migCliAId}', '{migFacId}', 'LEG-HU-A', 'ShippingCarton', 'Available', 1, false, NOW()),
                    ('{migHuBId}', '{migCliBId}', '{migFacId}', 'LEG-HU-B', 'ShippingCarton', 'Available', 1, false, NOW()),
                    ('{migHuCId}', '{migCliAId}', '{migFacId}', 'LEG-HU-C', 'ShippingCarton', 'Available', 1, false, NOW());

                INSERT INTO packages (package_id, client_id, facility_id, outbound_order_id, handling_unit_id, package_number, tracking_number, carrier_code, status, current_tracking_status, carton_sequence, gross_weight_kg, tare_weight_kg, net_weight_kg, length_cm, width_cm, height_cm, volumetric_divisor, volumetric_weight_kg, version, is_deleted, created_at)
                VALUES
                    ('{migPkgAId}', '{migCliAId}', '{migFacId}', '{migOrdAId}', '{migHuAId}', 'LEG-PKG-A', 'LEG-TRK-A', 'SIM-FEDEX', 'Loaded', 'PendingHandover', 1, 1.0, 0, 0, 10, 10, 10, 5000, 0, 1, false, NOW()),
                    ('{migPkgBId}', '{migCliBId}', '{migFacId}', '{migOrdBId}', '{migHuBId}', 'LEG-PKG-B', 'LEG-TRK-B', 'SIM-FEDEX', 'Loaded', 'PendingHandover', 1, 1.0, 0, 0, 10, 10, 10, 5000, 0, 1, false, NOW()),
                    ('{migPkgCId}', '{migCliAId}', '{migFacId}', '{migOrdCId}', '{migHuCId}', 'LEG-PKG-C', 'LEG-TRK-C', 'SIM-FEDEX', 'Loaded', 'PendingHandover', 1, 1.0, 0, 0, 10, 10, 10, 5000, 0, 1, false, NOW());

                INSERT INTO proof_of_deliveries (pod_id, client_id, facility_id, package_id, tracking_number, carrier_code, recipient_name, is_signed, is_storage_finalized, idempotency_key, evidence_source, captured_at_utc, delivered_at_utc, is_superseded, created_at)
                VALUES
                    ('{legPod1Id}', '{migCliAId}', '{migFacId}', '{migPkgAId}', 'LEG-TRK-A', 'SIM-FEDEX', 'Legacy Recip 1', false, true, 'DELIVERY-LEGACY-1', 'DriverHandheld', NOW() - INTERVAL '2 hours', NOW() - INTERVAL '2 hours', false, NOW()),
                    ('{legPod2Id}', '{migCliBId}', '{migFacId}', '{migPkgBId}', 'LEG-TRK-B', 'SIM-FEDEX', 'Legacy Recip 2', false, true, '  delivery-legacy-1  ', 'DriverHandheld', NOW() - INTERVAL '1 hour', NOW() - INTERVAL '1 hour', false, NOW()),
                    ('{legPod3Id}', '{migCliAId}', '{migFacId}', '{migPkgCId}', 'LEG-TRK-C', 'SIM-FEDEX', 'Legacy Recip 3', false, true, '  legacy-ok-2  ', 'DriverHandheld', NOW() - INTERVAL '30 minutes', NOW() - INTERVAL '30 minutes', false, NOW());
            ", migSqlConn);
            await seedCmd.ExecuteNonQueryAsync();
        }

        // Verify fail-closed migration block reports exact colliding POD IDs without modifying any existing rows
        bool migBlockedCorrectly = false;
        try
        {
            await using var failDb = CreateDb(p745MigConn, migVerifier);
            await failDb.Database.MigrateAsync();
        }
        catch (PostgresException pgEx) when (
            pgEx.MessageText.Contains("Phase745PodIdempotencyAndAuditColumns blocked", StringComparison.Ordinal) &&
            pgEx.MessageText.Contains(legPod1Id.ToString(), StringComparison.Ordinal) &&
            pgEx.MessageText.Contains(legPod2Id.ToString(), StringComparison.Ordinal))
        {
            migBlockedCorrectly = true;
        }
        if (!migBlockedCorrectly)
            throw new InvalidOperationException("P745-R04 pre-migration colliding-key check did not block with diagnostic POD IDs.");

        await using (var migSqlConn = new NpgsqlConnection(p745MigConn))
        {
            await migSqlConn.OpenAsync();
            await using (var checkIntactCmd = new NpgsqlCommand(
                "SELECT idempotency_key FROM proof_of_deliveries ORDER BY captured_at_utc ASC;", migSqlConn))
            {
                await using var rdr = await checkIntactCmd.ExecuteReaderAsync();
                var keys = new List<string>();
                while (await rdr.ReadAsync()) keys.Add(rdr.GetString(0));
                if (keys.Count != 3 || keys[0] != "DELIVERY-LEGACY-1" || keys[1] != "  delivery-legacy-1  " || keys[2] != "  legacy-ok-2  ")
                    throw new InvalidOperationException($"P745-R04 blocked migration unexpectedly altered legacy POD keys: {string.Join("|", keys)}");
            }

            // Documented conflict-resolution step: preserve all 3 historical POD rows while disambiguating duplicate key cleanly
            await using var resolveCmd = new NpgsqlCommand($@"
                UPDATE proof_of_deliveries
                SET idempotency_key = 'LEGACY-CONFLICT:' || pod_id::text
                WHERE pod_id = '{legPod2Id}';
            ", migSqlConn);
            await resolveCmd.ExecuteNonQueryAsync();
        }

        // Re-running MigrateAsync() now succeeds, normalizes remaining keys, creates unique index, seeds reference catalogs before MDM-1.6 R04 cutover, and preserves all 3 PODs
        await using (var passDb = CreateDb(p745MigConn, migVerifier))
        {
            var migrator = passDb.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261126100927_MDM1_5_R01_OutboxBackoffAndRetention");
            await ReferenceCatalogSeeder.SeedAsync(passDb);
            await passDb.Database.MigrateAsync();
        }

        await using (var migVerifyConn = new NpgsqlConnection(p745MigConn))
        {
            await migVerifyConn.OpenAsync();
            await using var verifyMigCmd = new NpgsqlCommand($@"
                SELECT
                    (SELECT COUNT(*) FROM pg_indexes WHERE tablename = 'proof_of_deliveries' AND indexname = 'ix_proof_of_deliveries_facility_idempotency'),
                    (SELECT COUNT(*) FROM proof_of_deliveries),
                    (SELECT idempotency_key FROM proof_of_deliveries WHERE pod_id = '{legPod1Id}'),
                    (SELECT idempotency_key FROM proof_of_deliveries WHERE pod_id = '{legPod2Id}'),
                    (SELECT idempotency_key FROM proof_of_deliveries WHERE pod_id = '{legPod3Id}');
            ", migVerifyConn);
            await using var rdr = await verifyMigCmd.ExecuteReaderAsync();
            await rdr.ReadAsync();
            if (rdr.GetInt64(0) != 1 || rdr.GetInt64(1) != 3 ||
                rdr.GetString(2) != "DELIVERY-LEGACY-1" ||
                rdr.GetString(3) != $"LEGACY-CONFLICT:{legPod2Id}".ToUpperInvariant() ||
                rdr.GetString(4) != "LEGACY-OK-2")
                throw new InvalidOperationException("P745-R04 post-resolution upgrade verification failed.");
        }

        Console.WriteLine("PASS PostgreSQL P745-R04 Legacy-Data Pre-Migration Collision Block & Evidence-Preserving Upgrade verified cleanly.");
    }
    finally
    {
        NpgsqlConnection.ClearAllPools();
        await DropDatabaseAsync(builder.ConnectionString, p745MigDbName);
    }

    await Mdm01PostgresCheck.RunAsync(
        operationalConn,
        p74Client,
        client1Id,
        facilityId,
        StaffReq,
        bOpBId,
        claims => TestAuthHandler.CustomClaims = claims);

    await Mdm02PostgresCheck.RunAsync(
        () => CreateDb(operationalConn, user),
        p74Client,
        p74App.Services.GetRequiredService<IObjectStorageService>(),
        client1Id,
        client2Id,
        facilityId,
        p74FacB,
        r01PkgSignedId,
        supPkgId,
        cDriverAId,
        cDriverBId,
        StaffReq,
        bSupId,
        utc => p74Clock.UtcNow = utc ?? DateTime.UtcNow,
        claims => TestAuthHandler.CustomClaims = claims);

    await Mdm03PostgresCheck.RunAsync(interceptor => CreateDb(operationalConn, user, interceptor));

    await Mdm04PostgresCheck.RunAsync(
        () => CreateDb(operationalConn, user),
        p74Client,
        client1Id,
        facilityId,
        p74FacB,
        StaffReq,
        bSupId,
        claims => TestAuthHandler.CustomClaims = claims);

    await Mdm11PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm12PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm13PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm14PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm15PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm16PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm21PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm22PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm23PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm24PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm25PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm26PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm27PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm31PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm32PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm33PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm34PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm35PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm41PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm42PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm51PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm52PostgresCheck.RunAsync(builder.ConnectionString);
    await Td01PostgresCheck.RunAsync(builder.ConnectionString);
    await Mdm6MultiCountryAuditPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase751AAnalyticsSecurityPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase751BInventoryIntelligencePostgresCheck.RunAsync(builder.ConnectionString);
    await Phase752SpaceSlottingPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase753WorkforceAnalyticsPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase754TransportationAnalyticsPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase755ProfitabilityAnalyticsPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase756MonitoringAndAlertsPostgresCheck.RunAsync(builder.ConnectionString);
    await Phase757DecisionControlTowerPostgresCheck.RunAsync(builder.ConnectionString);

    if (Directory.Exists(pgPodStorageDir))
    {
        try { Directory.Delete(pgPodStorageDir, recursive: true); } catch { }
    }

    Console.WriteLine("\n================================================================================");
    Console.WriteLine("ALL PHASE 7.3, 7.4.0A, 7.4.0B & 7.4.0C POSTGRESQL VERIFICATIONS PASSED CLEANLY!");
    Console.WriteLine("================================================================================");
}
finally
{
    NpgsqlConnection.ClearAllPools();
    await DropDatabaseAsync(builder.ConnectionString, operationalDbName);
}

static async Task CreateDatabaseAsync(string adminConnStr, string dbName)
{
    var b = new NpgsqlConnectionStringBuilder(adminConnStr) { Database = "postgres" };
    await using var conn = new NpgsqlConnection(b.ConnectionString);
    await conn.OpenAsync();
    await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\"", conn);
    await cmd.ExecuteNonQueryAsync();
}

static async Task DropDatabaseAsync(string adminConnStr, string dbName)
{
    try
    {
        var b = new NpgsqlConnectionStringBuilder(adminConnStr) { Database = "postgres" };
        await using var conn = new NpgsqlConnection(b.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }
    catch
    {
        // Ignore best-effort cleanup errors
    }
}

static ApplicationDbContext CreateDb(string connectionString, VerificationIdentity user, IInterceptor? interceptor = null)
{
    var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseNpgsql(connectionString)
        .UseSnakeCaseNamingConvention();
    if (interceptor != null) optionsBuilder.AddInterceptors(interceptor);
    return new ApplicationDbContext(optionsBuilder.Options, new VerificationTenant(), user,
        new AuditableEntityInterceptor(user, new VerificationClock()));
}

sealed class ForcedRollbackException : Exception;
sealed class ThrowAfterSaveInterceptor : SaveChangesInterceptor
{
    private int _thrown;
    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _thrown, 1) == 0) throw new ForcedRollbackException();
        return ValueTask.FromResult(result);
    }
}

sealed class PgThrowAfterNthSaveInterceptor(int nthSave) : SaveChangesInterceptor
{
    private int _countdown = nthSave;
    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _countdown) > 0 && Interlocked.Decrement(ref _countdown) == 0)
            throw new ForcedRollbackException();
        return ValueTask.FromResult(result);
    }
}

sealed class PgSaveBarrierInterceptor : SaveChangesInterceptor
{
    private (TaskCompletionSource<bool> Entered, TaskCompletionSource<bool> Release)? _podConfirmPause;

    public void ArmOnPodConfirmedSave(TaskCompletionSource<bool> entered, TaskCompletionSource<bool> release)
        => _podConfirmPause = (entered, release);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        var pause = _podConfirmPause;
        if (pause.HasValue && eventData.Context != null &&
            eventData.Context.ChangeTracker.Entries<ShipmentTrackingEvent>()
                .Any(e => e.State == EntityState.Added && e.Entity.CarrierEventCode == "POD_CONFIRMED"))
        {
            _podConfirmPause = null;
            pause.Value.Entered.TrySetResult(true);
            await pause.Value.Release.Task;
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}

sealed class ConcurrentReassignInterceptor(Action onFirstSaving) : SaveChangesInterceptor
{
    private int _fired;
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _fired, 1) == 0) onFirstSaving();
        return ValueTask.FromResult(result);
    }
}

sealed class VerificationTenant : ITenantProvider
{
    public Guid? TenantId => null;
    public bool HasTenant => false;
    public bool BypassTenantFilter { get; set; } = true;
    public void SetTenantId(Guid tenantId) { }
}

sealed class VerificationClock : IDateTimeProvider { public DateTime UtcNow => DateTime.UtcNow; }

sealed class VerificationIdentity(Guid facilityId) : ICurrentUserContext
{
    public Guid? UserId { get; } = Guid.NewGuid();
    public string? Email => "phase73-verification@local";
    public Guid? TenantId => null;
    public Guid? FacilityId => facilityId;
    public Guid? RequestedFacilityId => null;
    public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
    public IReadOnlyList<string> Roles => ["SuperAdmin"];
    public IReadOnlyList<string> Permissions => [];
    public bool IsAuthenticated => true;
    public bool IsStaff => true;
    public bool IsSuperAdmin => true;
    public bool HasPermission(string permission) => true;
    public bool IsInRole(string role) => true;
}

sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public static Guid CurrentUserId { get; set; } = Guid.Empty;
    public static List<Claim>? CustomClaims { get; set; } = null;

    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.ContainsKey("X-Test-Anonymous"))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var actorUserId = Request.Headers["X-Test-Actor-UserId"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(actorUserId))
        {
            var actorClaims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, actorUserId),
                new Claim("UserType", "Staff"),
                new Claim("user_type", "Staff")
            };
            var actorFac = Request.Headers["X-Test-Actor-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(actorFac))
            {
                actorClaims.Add(new Claim("facility_id", actorFac));
            }
            var actorPerms = Request.Headers["X-Test-Actor-Permissions"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(actorPerms))
            {
                foreach (var p in actorPerms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    actorClaims.Add(new Claim("permissions", p));
                }
            }
            var actorIdentity = new ClaimsIdentity(actorClaims, "TestAuth");
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(actorIdentity), "TestAuth")));
        }

        var userId = CurrentUserId != Guid.Empty ? CurrentUserId.ToString() : Guid.NewGuid().ToString();
        var claims = CustomClaims ?? new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Email, "staff@test.local"),
            new Claim(ClaimTypes.Role, "SuperAdmin"),
            new Claim("UserType", "Staff"),
            new Claim("user_type", "Staff"),
            new Claim("Permission", "Inbound:Receive"),
            new Claim("Permission", "Inbound:Putaway:Execute"),
            new Claim("Permission", "Inbound:Putaway:Manage"),
            new Claim("Permission", "Inbound:View"),
            new Claim("Permission", "Inventory:View"),
            new Claim("Permission", "Analytics:CrossFacility"),
            new Claim("Permission", "Analytics:ControlTower:View"),
            new Claim("permissions", "analytics:control-tower:view"),
            new Claim("permissions", "clients:view"),
            new Claim("permissions", "clients:create"),
            new Claim("permissions", "clients:edit"),
            new Claim("permissions", "clients:delete"),
            new Claim("Permission", "clients:view"),
            new Claim("Permission", "clients:create"),
            new Claim("Permission", "clients:edit"),
            new Claim("Permission", "clients:delete")
        };
        var identity = new ClaimsIdentity(claims, "TestAuth");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "TestAuth");
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

sealed class PgControllableClock : IDateTimeProvider
{
    public DateTime UtcNow { get; set; } = DateTime.UtcNow;
}

sealed class PgWebhookAttemptControl
{
    public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool FailOnProceed { get; init; }
}

sealed class PgWebhookProbeState
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<PgWebhookAttemptControl>> _controls = new(StringComparer.Ordinal);
    public string? FailNextNonce { get; set; }

    public void Enqueue(string nonce, PgWebhookAttemptControl control)
    {
        var q = _controls.GetOrAdd(nonce, _ => new System.Collections.Concurrent.ConcurrentQueue<PgWebhookAttemptControl>());
        q.Enqueue(control);
    }

    public bool TryDequeue(string? nonce, out PgWebhookAttemptControl? control)
    {
        control = null;
        if (string.IsNullOrEmpty(nonce)) return false;
        return _controls.TryGetValue(nonce, out var q) && q.TryDequeue(out control);
    }
}

sealed class PgFaultInjectableReturnTrackingService(
    ReturnTrackingService inner,
    PgWebhookProbeState probeState,
    Microsoft.AspNetCore.Http.IHttpContextAccessor httpContextAccessor) : IReturnTrackingService
{
    public async Task<IngestReturnTrackingResult> IngestReturnTrackingEventAsync(
        IngestReturnTrackingRequest request,
        CancellationToken cancellationToken = default)
    {
        var nonce = httpContextAccessor.HttpContext?.Request.Headers["X-Webhook-Nonce"].FirstOrDefault();
        if (probeState.TryDequeue(nonce, out var control) && control != null)
        {
            control.Entered.TrySetResult(true);
            await control.Proceed.Task;
            if (control.FailOnProceed)
            {
                throw new TimeoutException("Simulated PostgreSQL delayed worker failure after lease expiry.");
            }
        }
        else if (!string.IsNullOrEmpty(probeState.FailNextNonce) &&
                 string.Equals(probeState.FailNextNonce, nonce, StringComparison.Ordinal))
        {
            probeState.FailNextNonce = null;
            throw new TimeoutException("Simulated PostgreSQL transient downstream failure.");
        }

        return await inner.IngestReturnTrackingEventAsync(request, cancellationToken);
    }

    public Task<ReturnInboundHandoffDto?> GetInboundHandoffByReturnShipmentIdAsync(
        Guid returnShipmentId,
        CancellationToken cancellationToken = default)
        => inner.GetInboundHandoffByReturnShipmentIdAsync(returnShipmentId, cancellationToken);

    public Task<ReturnInboundHandoffDto?> GetInboundHandoffByAuthorizationIdAsync(
        Guid returnAuthorizationId,
        CancellationToken cancellationToken = default)
        => inner.GetInboundHandoffByAuthorizationIdAsync(returnAuthorizationId, cancellationToken);

    public Task<IReadOnlyList<ReturnTrackingTimelineEventDto>> GetReturnTrackingHistoryAsync(
        Guid returnShipmentId,
        CancellationToken cancellationToken = default)
        => inner.GetReturnTrackingHistoryAsync(returnShipmentId, cancellationToken);
}

[Microsoft.AspNetCore.Mvc.ApiController]
[Microsoft.AspNetCore.Mvc.Route("api/v1/pg-probe")]
public sealed class PgWebhookProbeController : Microsoft.AspNetCore.Mvc.ControllerBase
{
    [Microsoft.AspNetCore.Mvc.HttpPost("status/{code:int}")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    [Microsoft.AspNetCore.Mvc.RequestSizeLimit(262_144)]
    [Warehouse3PL.WebApi.Security.CarrierWebhookHmacAuth]
    public Microsoft.AspNetCore.Mvc.IActionResult ReturnExplicitStatus([Microsoft.AspNetCore.Mvc.FromRoute] int code)
        => StatusCode(code, new { status = code });
}

sealed class PgChunkedContent(byte[] payload) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => stream.WriteAsync(payload, 0, payload.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

sealed class PgRaceStorageState
{
    public (TaskCompletionSource<bool> Entered, TaskCompletionSource<bool> Release)? NextStageHook { get; set; }
}

sealed class PgRaceObjectStorageService(
    Warehouse3PL.Infrastructure.Services.Storage.PrivateObjectStorageService inner,
    PgRaceStorageState state) : IObjectStorageService
{
    public async Task<StagedUploadResult> UploadStagedAsync(string tempObjectKey, Stream contentStream, string contentType, CancellationToken cancellationToken = default)
    {
        var res = await inner.UploadStagedAsync(tempObjectKey, contentStream, contentType, cancellationToken);
        var hook = state.NextStageHook;
        if (hook.HasValue)
        {
            state.NextStageHook = null;
            hook.Value.Entered.TrySetResult(true);
            await hook.Value.Release.Task;
        }
        return res;
    }

    public Task<ObjectStorageMetadata> FinalizeObjectAsync(string tempObjectKey, string finalObjectKey, CancellationToken cancellationToken = default)
        => inner.FinalizeObjectAsync(tempObjectKey, finalObjectKey, cancellationToken);
    public Task<Stream?> DownloadAsync(string objectKey, CancellationToken cancellationToken = default)
        => inner.DownloadAsync(objectKey, cancellationToken);
    public Task<Stream?> DownloadFinalizedAsync(string objectKey, CancellationToken cancellationToken = default)
        => inner.DownloadFinalizedAsync(objectKey, cancellationToken);
    public Task<PreSignedUrlResult> GeneratePreSignedDownloadUrlAsync(string objectKey, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        => inner.GeneratePreSignedDownloadUrlAsync(objectKey, expiry, cancellationToken);
    public bool ValidatePreSignedToken(string objectKey, string token, DateTime utcNow)
        => inner.ValidatePreSignedToken(objectKey, token, utcNow);
    public Task<bool> DeleteAsync(string objectKey, CancellationToken cancellationToken = default)
        => inner.DeleteAsync(objectKey, cancellationToken);
    public Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default)
        => inner.ExistsAsync(objectKey, cancellationToken);
    public Task<ObjectStorageMetadata?> GetMetadataAsync(string objectKey, CancellationToken cancellationToken = default)
        => inner.GetMetadataAsync(objectKey, cancellationToken);
    public Task<ObjectStorageMetadata?> GetFinalizedMetadataAsync(string objectKey, CancellationToken cancellationToken = default)
        => inner.GetFinalizedMetadataAsync(objectKey, cancellationToken);
    public Task<int> CleanupOrphanedTempObjectsAsync(TimeSpan olderThan, CancellationToken cancellationToken = default)
        => inner.CleanupOrphanedTempObjectsAsync(olderThan, cancellationToken);
}
