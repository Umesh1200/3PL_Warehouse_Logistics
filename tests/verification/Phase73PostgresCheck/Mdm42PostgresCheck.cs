using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;

public static class Mdm42PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-4.2] Running Fleet, Driver, DispatchPolicy, Conditional VCTS & PublicTracking Verification (PG-129)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm42_pg_{Guid.NewGuid():N}"[..24];
        adminBuilder.Database = "postgres";

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDbName}\"", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var dbBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
            builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = dbBuilder.ConnectionString,
                ["Cache:EnableDistributedCache"] = "false",
                ["Redis:EnableRedis"] = "false",
                ["Jwt:SecretKey"] = "PgCheckSecretKeyForMdm42FleetDispatchPolicies_1234567890!",
                ["Jwt:Issuer"] = "Warehouse3PL.PgCheck42",
                ["Jwt:Audience"] = "Warehouse3PL.PgCheck42",
                ["Jwt:UseKeycloak"] = "false",
                ["ObjectStorage:SigningSecretKey"] = "PgCheckObjectStorageSigningSecretKey_12345678901234567890!",
                ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm42-obj-storage")
            });

            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            await using var app = builder.Build();
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            await ReferenceCatalogSeeder.SeedAsync(db);

            var fac = new Facility
            {
                Id = Guid.NewGuid(),
                FacilityCode = "FAC-NP-PG42",
                Name = "Kathmandu PG42",
                CountryCode = "NP",
                Timezone = "Asia/Kathmandu",
                IsActive = true
            };
            var cli = new Client
            {
                Id = Guid.NewGuid(),
                AccountCode = "CLI-PG42",
                CompanyName = "PG42 Nepal Wholesale",
                Currency = "NPR",
                Status = ClientStatus.Active
            };
            var orderId = Guid.NewGuid();
            var pkgId = Guid.NewGuid();
            var shpId = Guid.NewGuid();
            var le = LegalEntity.Create(
                "LE-PG42", "PG42 Nepal 3PL", null, "NP", TaxIdentifierType.PAN, "609998887",
                "Ring Road", null, "Kathmandu", "Bagmati", "44600", true, "IRO-VCTS-PG42", "NPR");
            fac.DefaultLegalEntityId = le.Id;
            db.Facilities.Add(fac);
            db.Clients.Add(cli);
            db.LegalEntities.Add(le);
            db.OutboundOrders.Add(new OutboundOrder
            {
                Id = orderId,
                ClientId = cli.Id,
                FacilityId = fac.Id,
                OrderNumber = "ORD-PG42",
                Status = OutboundOrderStatus.InProgress,
                ShippingAddress = new ShippingAddress
                {
                    OutboundOrderId = orderId,
                    RecipientName = "Sita Lama",
                    AddressLine1 = "Ring Road",
                    City = "Kathmandu",
                    StateOrProvince = "Bagmati",
                    PostalCode = "44600",
                    CountryCode = "NP"
                }
            });
            db.Shipments.Add(new Shipment
            {
                Id = shpId,
                ClientId = cli.Id,
                FacilityId = fac.Id,
                ShipmentNumber = "SHP-PG42",
                CarrierCode = "SIM-FEDEX",
                CarrierServiceLevel = CarrierServiceLevel.StandardGround,
                Status = ShipmentStatus.ReadyForDispatch,
                TotalPackagesCount = 1,
                TotalWeightKg = 25m,
                TotalVolumeCm3 = 50000m,
                OriginFacilityCountryCode = "NP",
                BillOfLadingNumber = "BOL-PG42"
            });
            var huId = Guid.NewGuid();
            db.HandlingUnits.Add(new HandlingUnit
            {
                Id = huId,
                ClientId = cli.Id,
                FacilityId = fac.Id,
                LpnCode = "LPN-PG42-1"
            });
            db.Packages.Add(new Package
            {
                Id = pkgId,
                ClientId = cli.Id,
                FacilityId = fac.Id,
                OutboundOrderId = orderId,
                ShipmentId = shpId,
                HandlingUnitId = huId,
                PackageNumber = "PKG-PG42",
                TrackingNumber = "SIM-PG42-TRK",
                CarrierCode = "SIM-FEDEX",
                Status = PackageStatus.Loaded,
                GrossWeightKg = 25m
            });
            await db.SaveChangesAsync();

            var fleetSvc = scope.ServiceProvider.GetRequiredService<IFleetDispatchService>();

            var drv = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
                "DRV-PG42", "Hari Bahadur", "NP-LIC-42", DateTime.UtcNow.AddYears(1), "NP", FacilityId: fac.Id, ClientId: cli.Id));
            await fleetSvc.ActivateDriverAsync(drv.Id);

            var veh = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
                "VEH-PG42", "BA-1-KHA-4242", VehicleType.BoxTruck, 500m, 2_000_000m, 20, FacilityId: fac.Id));
            await fleetSvc.ActivateVehicleAsync(veh.Id);

            var pol = await fleetSvc.CreateDispatchPolicyAsync(new CreateDispatchPolicyRequest(
                "POL-PG42", "PG42 NP Policy", "NP", fac.Id, cli.Id,
                RequireDriverProfile: true, RequireVehicleAssignment: true, EnforceVehicleCapacity: true,
                EnableConditionalVcts: true, BlockDispatchOnMissingVctsData: true));
            await fleetSvc.ActivateDispatchPolicyAsync(pol.Id);

            var assignRes = await fleetSvc.AssignFleetToShipmentAsync(shpId, new AssignShipmentFleetRequest(drv.Id, veh.Id));
            if (!assignRes.IsSuccess || assignRes.VehicleCode != "VEH-PG42")
                throw new InvalidOperationException("PG-129 failed: fleet assignment did not persist.");

            var vcts = await fleetSvc.EvaluateVctsReadinessAsync(shpId);
            if (vcts.Status != VctsReadinessStatus.ReadyPendingConnector || vcts.ExternalSubmissionPerformed)
                throw new InvalidOperationException($"PG-129 failed: unexpected VCTS status {vcts.Status}.");

            var share = await fleetSvc.CreatePublicTrackingShareAsync(pkgId, new CreatePublicTrackingShareRequest(24, 5));
            var pubView = await fleetSvc.ResolvePublicTrackingByTokenAsync(share.PublicToken);
            if (pubView == null || pubView.MaskedRecipientName != "S*** L***")
                throw new InvalidOperationException("PG-129 failed: public tracking share masking or resolution failed.");

            await fleetSvc.RevokePublicTrackingShareAsync(share.Id);
            var afterRevoke = await fleetSvc.ResolvePublicTrackingByTokenAsync(share.PublicToken);
            if (afterRevoke != null)
                throw new InvalidOperationException("PG-129 failed: revoked public tracking token must fail closed (null / 404).");

            // R04 Concurrency Race Test: MaxAccessCount = 1 with 2 concurrent PostgreSQL requests -> exactly 1 succeeds, 1 returns null
            var raceShare = await fleetSvc.CreatePublicTrackingShareAsync(pkgId, new CreatePublicTrackingShareRequest(24, 1));
            var t1 = Task.Run(async () =>
            {
                using var s1 = app.Services.CreateScope();
                return await s1.ServiceProvider.GetRequiredService<IFleetDispatchService>()
                    .ResolvePublicTrackingByTokenAsync(raceShare.PublicToken);
            });
            var t2 = Task.Run(async () =>
            {
                using var s2 = app.Services.CreateScope();
                return await s2.ServiceProvider.GetRequiredService<IFleetDispatchService>()
                    .ResolvePublicTrackingByTokenAsync(raceShare.PublicToken);
            });
            var raceResults = await Task.WhenAll(t1, t2);
            var successCount = raceResults.Count(r => r != null);
            if (successCount != 1)
                throw new InvalidOperationException($"PG-129 race test failed: expected exactly 1 access for MaxAccessCount=1, got {successCount}.");

            // R02 Concurrency Test: Stale ExpectedVersion on AssignFleetToShipmentAsync -> ConcurrencyException
            try
            {
                await fleetSvc.AssignFleetToShipmentAsync(shpId, new AssignShipmentFleetRequest(drv.Id, veh.Id, ExpectedVersion: 999));
                throw new InvalidOperationException("PG-129 failed: stale ExpectedVersion should throw ConcurrencyException.");
            }
            catch (ConcurrencyException)
            {
                // Expected
            }

            // R02 Lifecycle vs Assignment: Suspending driver causes ConfirmDispatchAsync revalidation to reject
            await fleetSvc.SuspendDriverAsync(drv.Id, "Safety audit hold");
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
            var consolidator = scope.ServiceProvider.GetRequiredService<IShipmentConsolidationService>();
            try
            {
                await consolidator.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
                {
                    ShipmentId = shpId,
                    AuthorizedUserId = Guid.NewGuid(),
                    DriverName = "Hari Bahadur",
                    DriverSignature = "SIG-HARI"
                });
                throw new InvalidOperationException("PG-129 failed: suspended driver should block dispatch confirmation.");
            }
            catch (InvalidDomainStateException)
            {
                // Expected
            }

            // R04 Deleted Package fails closed
            var pkgEntity = await db.Packages.IgnoreQueryFilters().FirstAsync(p => p.Id == pkgId);
            pkgEntity.IsDeleted = true;
            await db.SaveChangesAsync();
            var delShare = await fleetSvc.CreatePublicTrackingShareAsync(pkgId, new CreatePublicTrackingShareRequest(24, 5))
                .ContinueWith<PublicTrackingShareDto?>(t => t.IsCompletedSuccessfully ? t.Result : null);
            if (delShare != null)
                throw new InvalidOperationException("PG-129 failed: creating share on deleted package should be rejected.");

            Console.WriteLine("  [PASS] PG-129: DriverProfile, VehicleFleet, DispatchPolicy, Conditional VCTS, PublicTrackingShare & PG Concurrency Races verified on PostgreSQL.");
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
