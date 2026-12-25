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

            // R04 Deleted Package fails closed for share creation
            var pkgEntity = await db.Packages.IgnoreQueryFilters().FirstAsync(p => p.Id == pkgId);
            pkgEntity.IsDeleted = true;
            await db.SaveChangesAsync();
            var delShare = await fleetSvc.CreatePublicTrackingShareAsync(pkgId, new CreatePublicTrackingShareRequest(24, 5))
                .ContinueWith<PublicTrackingShareDto?>(t => t.IsCompletedSuccessfully ? t.Result : null);
            if (delShare != null)
                throw new InvalidOperationException("PG-129 failed: creating share on deleted package should be rejected.");

            Console.WriteLine("  [PASS] PG-129: DriverProfile, VehicleFleet, DispatchPolicy, Conditional VCTS, PublicTrackingShare & PG Concurrency Races verified on PostgreSQL.");

            // =========================================================================
            // PG-130: F01 Transactional Fleet Lifecycle Concurrency & PublicTracking Races
            // =========================================================================
            Console.WriteLine("  [MDM-4.2] Running PG-130 Genuine Concurrent PostgreSQL Fleet Lifecycle & PublicTracking Races...");

            // Seed a clean active package + ReadyForDispatch shipment with issued BOL for concurrent PG tests
            var ord130Id = Guid.NewGuid();
            var ord130 = new OutboundOrder
            {
                Id = ord130Id,
                ClientId = cli.Id,
                FacilityId = fac.Id,
                OrderNumber = "ORD-PG130",
                Status = OutboundOrderStatus.InProgress,
                ShippingAddress = new ShippingAddress
                {
                    OutboundOrderId = ord130Id,
                    RecipientName = "Sita Lama",
                    AddressLine1 = "10 Durbar Marg",
                    City = "Kathmandu",
                    StateOrProvince = "Bagmati",
                    PostalCode = "44600",
                    CountryCode = "NP"
                }
            };
            db.OutboundOrders.Add(ord130);
            var shp130 = new Shipment
            {
                ClientId = cli.Id, FacilityId = fac.Id, ShipmentNumber = "SHP-PG130",
                CarrierCode = "SIM-UPS", Status = ShipmentStatus.ReadyForDispatch,
                TotalPackagesCount = 1, TotalWeightKg = 25m, TotalVolumeCm3 = 10000m,
                TrailerNumber = "TRL-130", SealNumber = "SEAL-130", BillOfLadingNumber = "BOL-PG130"
            };
            db.Shipments.Add(shp130);
            var hu130 = new HandlingUnit { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, LpnCode = "LPN-PG130" };
            db.HandlingUnits.Add(hu130);
            var pkg130 = new Package
            {
                ClientId = cli.Id, FacilityId = fac.Id, OutboundOrderId = ord130.Id, HandlingUnitId = hu130.Id,
                ShipmentId = shp130.Id, PackageNumber = "PKG-PG130", TrackingNumber = "TRK-PG130",
                CarrierCode = "SIM-UPS", GrossWeightKg = 25m, LengthCm = 20m, WidthCm = 20m, HeightCm = 25m,
                Status = PackageStatus.Loaded
            };
            db.Packages.Add(pkg130);
            var bolActor = Guid.NewGuid();
            var bol130 = new BillOfLading
            {
                ClientId = cli.Id, FacilityId = fac.Id, ShipmentId = shp130.Id,
                BolNumber = "BOL-PG130", CarrierCode = "SIM-UPS",
                TrailerNumber = "TRL-130", SealNumber = "SEAL-130",
                IssuedAtUtc = DateTime.UtcNow, PreparedByUserId = bolActor, AuthorizedByUserId = bolActor,
                TotalPackageCount = 1, TotalGrossWeightKg = 25m
            };
            db.BillsOfLading.Add(bol130);
            await db.SaveChangesAsync();

            // 130-A: Genuine concurrent barrier race: AssignFleetToShipmentAsync vs SuspendDriverAsync
            var drvRaceA = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
                "DRV-RACE-A", "Race Driver A", "NP-DL-RA", DateTime.UtcNow.AddYears(2), "NP", FacilityId: fac.Id, ClientId: cli.Id));
            await fleetSvc.ActivateDriverAsync(drvRaceA.Id);
            var vehRaceA = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
                "VEH-RACE-A", "BA-RACE-A", VehicleType.Van, 1000m, 5_000_000m, 50, FacilityId: fac.Id));
            await fleetSvc.ActivateVehicleAsync(vehRaceA.Id);

            var barrierA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var assignTaskA = Task.Run(async () =>
            {
                await barrierA.Task;
                using var s = app.Services.CreateScope();
                s.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                try
                {
                    await s.ServiceProvider.GetRequiredService<IFleetDispatchService>()
                        .AssignFleetToShipmentAsync(shp130.Id, new AssignShipmentFleetRequest(drvRaceA.Id, vehRaceA.Id));
                    return "Assigned";
                }
                catch (InvalidDomainStateException)
                {
                    return "RejectedSuspended";
                }
            });
            var suspendTaskA = Task.Run(async () =>
            {
                await barrierA.Task;
                using var s = app.Services.CreateScope();
                await s.ServiceProvider.GetRequiredService<IFleetDispatchService>()
                    .SuspendDriverAsync(drvRaceA.Id, "Concurrent PG-130A suspension");
                return "Suspended";
            });
            barrierA.SetResult();
            var raceAResults = await Task.WhenAll(assignTaskA, suspendTaskA);
            if (raceAResults[1] != "Suspended")
                throw new InvalidOperationException($"PG-130A failed: SuspendDriverAsync returned {raceAResults[1]}.");

            // Regardless of which won the race, ConfirmDispatchAsync MUST now reject because drvRaceA is Suspended
            if (raceAResults[0] == "Assigned")
            {
                try
                {
                    await consolidator.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
                    {
                        ShipmentId = shp130.Id, AuthorizedUserId = Guid.NewGuid(), DriverName = "Race Driver A", DriverSignature = "SIG-RA"
                    });
                    throw new InvalidOperationException("PG-130A failed: dispatch succeeded after concurrent driver suspension.");
                }
                catch (InvalidDomainStateException) { }
            }

            // 130-B: Deterministic PostgreSQL Lock Serialization: ConfirmDispatchAsync blocks on in-flight SuspendDriverAsync and sees fresh Suspended state
            var drvRaceB = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
                "DRV-RACE-B", "Race Driver B", "NP-DL-RB", DateTime.UtcNow.AddYears(2), "NP", FacilityId: fac.Id, ClientId: cli.Id));
            await fleetSvc.ActivateDriverAsync(drvRaceB.Id);
            await fleetSvc.AssignFleetToShipmentAsync(shp130.Id, new AssignShipmentFleetRequest(drvRaceB.Id, vehRaceA.Id));

            var lockAcquiredB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var suspendHoldTaskB = Task.Run(async () =>
            {
                using var s = app.Services.CreateScope();
                var lockDb = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await lockDb.ExecuteWithFleetLifecycleLockAsync(drvRaceB.Id, null, exclusive: true, async () =>
                {
                    var d = await lockDb.DriverProfiles.FirstAsync(x => x.Id == drvRaceB.Id);
                    d.Suspend("In-flight transaction hold");
                    await lockDb.SaveChangesAsync();
                    lockAcquiredB.SetResult();
                    await Task.Delay(200);
                    return true;
                });
            });

            await lockAcquiredB.Task;
            var swB = System.Diagnostics.Stopwatch.StartNew();
            var confirmBlockedB = false;
            try
            {
                using var sConfirm = app.Services.CreateScope();
                sConfirm.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                await sConfirm.ServiceProvider.GetRequiredService<IShipmentConsolidationService>().ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
                {
                    ShipmentId = shp130.Id, AuthorizedUserId = Guid.NewGuid(), DriverName = "Race Driver B", DriverSignature = "SIG-RB"
                });
            }
            catch (InvalidDomainStateException)
            {
                confirmBlockedB = true;
            }
            swB.Stop();
            await suspendHoldTaskB;
            if (!confirmBlockedB || swB.ElapsedMilliseconds < 120)
                throw new InvalidOperationException($"PG-130B failed: ConfirmDispatchAsync did not serialize behind in-flight driver suspension (blocked={confirmBlockedB}, elapsed={swB.ElapsedMilliseconds}ms).");

            // 130-C: Deterministic PostgreSQL Lock Serialization: ConfirmDispatchAsync blocks on in-flight UpdateVehicleAsync reducing capacity below shipment weight
            var drvRaceC = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
                "DRV-RACE-C", "Race Driver C", "NP-DL-RC", DateTime.UtcNow.AddYears(2), "NP", FacilityId: fac.Id, ClientId: cli.Id));
            await fleetSvc.ActivateDriverAsync(drvRaceC.Id);
            await fleetSvc.AssignFleetToShipmentAsync(shp130.Id, new AssignShipmentFleetRequest(drvRaceC.Id, vehRaceA.Id));

            var lockAcquiredC = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var updateVehHoldTaskC = Task.Run(async () =>
            {
                using var s = app.Services.CreateScope();
                var lockDb = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await lockDb.ExecuteWithFleetLifecycleLockAsync(null, vehRaceA.Id, exclusive: true, async () =>
                {
                    var v = await lockDb.VehicleFleets.FirstAsync(x => x.Id == vehRaceA.Id);
                    v.Update(v.RegistrationNumber, v.VehicleType, 10m, v.MaxVolumeCapacityCm3, v.MaxPackageCount,
                        v.MakeModel, v.FacilityId, v.CarrierMasterId, v.DefaultDriverProfileId,
                        v.RegistrationExpiryUtc, v.InsuranceExpiryUtc, "Capacity downgraded in-flight");
                    await lockDb.SaveChangesAsync();
                    lockAcquiredC.SetResult();
                    await Task.Delay(200);
                    return true;
                });
            });

            await lockAcquiredC.Task;
            var swC = System.Diagnostics.Stopwatch.StartNew();
            var capacityRejectedC = false;
            try
            {
                using var sConfirm = app.Services.CreateScope();
                sConfirm.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                await sConfirm.ServiceProvider.GetRequiredService<IShipmentConsolidationService>().ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
                {
                    ShipmentId = shp130.Id, AuthorizedUserId = Guid.NewGuid(), DriverName = "Race Driver C", DriverSignature = "SIG-RC"
                });
            }
            catch (DomainException ex) when (ex.Code == "VEHICLE_WEIGHT_CAPACITY_EXCEEDED")
            {
                capacityRejectedC = true;
            }
            swC.Stop();
            await updateVehHoldTaskC;
            if (!capacityRejectedC || swC.ElapsedMilliseconds < 120)
                throw new InvalidOperationException($"PG-130C failed: ConfirmDispatchAsync did not serialize behind in-flight vehicle capacity mutation (rejected={capacityRejectedC}, elapsed={swC.ElapsedMilliseconds}ms).");

            // 130-D: Concurrent RetireVehicleAsync vs AssignFleetToShipmentAsync barrier race
            var vehRetire = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
                "VEH-RET-130", "BA-RET-130", VehicleType.BoxTruck, 2000m, 10_000_000m, 50, FacilityId: fac.Id));
            await fleetSvc.ActivateVehicleAsync(vehRetire.Id);
            var barrierD = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var assignRetTask = Task.Run(async () =>
            {
                await barrierD.Task;
                using var s = app.Services.CreateScope();
                s.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                try
                {
                    await s.ServiceProvider.GetRequiredService<IFleetDispatchService>()
                        .AssignFleetToShipmentAsync(shp130.Id, new AssignShipmentFleetRequest(drvRaceC.Id, vehRetire.Id));
                    return "Assigned";
                }
                catch (InvalidDomainStateException)
                {
                    return "RejectedRetired";
                }
            });
            var retireTask = Task.Run(async () =>
            {
                await barrierD.Task;
                using var s = app.Services.CreateScope();
                await s.ServiceProvider.GetRequiredService<IFleetDispatchService>()
                    .RetireVehicleAsync(vehRetire.Id, "Concurrent retirement");
                return "Retired";
            });
            barrierD.SetResult();
            await Task.WhenAll(assignRetTask, retireTask);

            // 130-E: Public Tracking Races: Revoke vs Access, Expired Share, and Existing Share After Package Deletion
            var revRaceShare = await fleetSvc.CreatePublicTrackingShareAsync(pkg130.Id, new CreatePublicTrackingShareRequest(24, 10));
            var barrierE = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var revTask = Task.Run(async () =>
            {
                await barrierE.Task;
                using var s = app.Services.CreateScope();
                s.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                await s.ServiceProvider.GetRequiredService<IFleetDispatchService>().RevokePublicTrackingShareAsync(revRaceShare.Id);
            });
            var accessTask = Task.Run(async () =>
            {
                await barrierE.Task;
                using var s = app.Services.CreateScope();
                return await s.ServiceProvider.GetRequiredService<IFleetDispatchService>().ResolvePublicTrackingByTokenAsync(revRaceShare.PublicToken);
            });
            barrierE.SetResult();
            await Task.WhenAll(revTask, accessTask);
            var afterConcurrentRevoke = await fleetSvc.ResolvePublicTrackingByTokenAsync(revRaceShare.PublicToken);
            if (afterConcurrentRevoke != null)
                throw new InvalidOperationException("PG-130E failed: share remained accessible after concurrent revoke.");

            var expShare = await fleetSvc.CreatePublicTrackingShareAsync(pkg130.Id, new CreatePublicTrackingShareRequest(24, 5));
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE public_tracking_shares SET expires_at_utc = {DateTime.UtcNow.AddMinutes(-5)} WHERE share_id = {expShare.Id}");
            if (await fleetSvc.ResolvePublicTrackingByTokenAsync(expShare.PublicToken) != null)
                throw new InvalidOperationException("PG-130E failed: expired public tracking share must fail closed.");

            var existShareBeforeDel = await fleetSvc.CreatePublicTrackingShareAsync(pkg130.Id, new CreatePublicTrackingShareRequest(24, 5));
            if (await fleetSvc.ResolvePublicTrackingByTokenAsync(existShareBeforeDel.PublicToken) == null)
                throw new InvalidOperationException("PG-130E failed: newly created share should resolve before package deletion.");

            var pkg130Entity = await db.Packages.IgnoreQueryFilters().FirstAsync(p => p.Id == pkg130.Id);
            pkg130Entity.IsDeleted = true;
            await db.SaveChangesAsync();
            if (await fleetSvc.ResolvePublicTrackingByTokenAsync(existShareBeforeDel.PublicToken) != null)
                throw new InvalidOperationException("PG-130E failed: existing share must fail closed after package deletion.");

            Console.WriteLine("  [PASS] PG-130: Concurrent PostgreSQL Fleet Lifecycle Locks & PublicTracking Revoke/Expiry/Deleted-Package Races verified.");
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
