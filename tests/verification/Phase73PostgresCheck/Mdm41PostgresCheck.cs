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
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;

public static class Mdm41PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-4.1] Running Carrier, Service, Zone & Rate Masters Verification (PG-128)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm41_pg_{Guid.NewGuid():N}"[..24];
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
                ["Jwt:SecretKey"] = "PgCheckSecretKeyForMdm41CarrierMasters_1234567890!",
                ["Jwt:Issuer"] = "Warehouse3PL.PgCheck41",
                ["Jwt:Audience"] = "Warehouse3PL.PgCheck41",
                ["Jwt:UseKeycloak"] = "false",
                ["ObjectStorage:SigningSecretKey"] = "PgCheckObjectStorageSigningSecretKey_12345678901234567890!",
                ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm41-obj-storage")
            });

            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            await using var app = builder.Build();
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            await ReferenceCatalogSeeder.SeedAsync(db);

            // 1. Verify default simulated carriers were seeded dynamically in PostgreSQL
            var seededSimFedEx = await db.CarrierMasters
                .Include(c => c.Services)
                .FirstOrDefaultAsync(c => c.CarrierCode == "SIM-FEDEX");
            if (seededSimFedEx == null || !seededSimFedEx.IsActive || seededSimFedEx.Services.Count == 0)
            {
                throw new InvalidOperationException("PG-128 failed: default SIM-FEDEX CarrierMaster or services were not seeded.");
            }

            // 2. Seed NP facility + client for cross-country dynamic carrier, zone, rate agreement & adapter resolution
            var fac = new Facility
            {
                Id = Guid.NewGuid(),
                FacilityCode = "FAC-KTM-PG41",
                Name = "Kathmandu PG41",
                CountryCode = "NP",
                Timezone = "Asia/Kathmandu",
                IsActive = true
            };
            var cli = new Client
            {
                Id = Guid.NewGuid(),
                AccountCode = "CLI-PG41",
                CompanyName = "PG41 Nepal Client",
                Currency = "NPR",
                Status = ClientStatus.Active
            };
            db.Facilities.Add(fac);
            db.Clients.Add(cli);
            await db.SaveChangesAsync();

            var service = scope.ServiceProvider.GetRequiredService<ICarrierMasterService>();
            var factory = scope.ServiceProvider.GetRequiredService<ICarrierAdapterFactory>();

            var carrier = await service.CreateCarrierAsync(new CreateCarrierMasterRequest(
                CarrierCode: "NP-PATHAO-PG",
                Name: "Pathao PG",
                Mode: CarrierMode.Courier,
                IntegrationMode: CarrierIntegrationMode.Simulated,
                DefaultCurrencyCode: "NPR",
                CountryCode: "NP",
                FacilityId: fac.Id,
                ClientId: cli.Id));
            await service.ActivateCarrierAsync(carrier.Id);

            var svc = await service.AddServiceAsync(carrier.Id, new UpsertCarrierServiceRequest(
                "KTM-EXP", "Kathmandu Express", CarrierServiceLevel.NextDayAir, 1, 1, true));

            var zone = await service.CreateZoneAsync(new CreateShippingZoneRequest(
                "NP-KTM-PG", "Kathmandu Metro PG", "NP", ShippingZoneType.Metro, carrier.Id, fac.Id, 1));
            await service.AddZoneRuleAsync(zone.Id, new CreateShippingZoneRuleRequest(
                "NP", "Bagmati", "446", null, null, "Kathmandu", 10));

            await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
                CarrierCode: carrier.CarrierCode,
                AgreementCode: "AGR-PG41",
                Name: "PG41 Agreement",
                BaseRate: 150m,
                Currency: "NPR",
                UnitOfMeasure: "KG",
                EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
                CarrierServiceLevel: CarrierServiceLevel.NextDayAir,
                CarrierMasterId: carrier.Id,
                CarrierServiceId: svc.Id,
                ShippingZoneId: zone.Id,
                FacilityId: fac.Id,
                ClientId: cli.Id,
                MinimumCharge: 250m));

            var resolved = await factory.ResolveCarrierAndRateAsync(new CarrierRateResolutionRequest(
                CarrierCode: "NP-PATHAO-PG",
                FacilityId: fac.Id,
                ClientId: cli.Id,
                DestinationCountryCode: "NP",
                DestinationStateOrProvince: "Bagmati",
                DestinationPostalCode: "44600",
                DestinationCity: "Kathmandu",
                WeightKg: 3m));

            if (resolved.ResolvedZone?.ZoneCode != "NP-KTM-PG" || resolved.Quotes.Count != 1 || resolved.Quotes[0].TotalAmount != 450m)
            {
                throw new InvalidOperationException($"PG-128 failed: expected NP-KTM-PG / 450 NPR, got {resolved.ResolvedZone?.ZoneCode} / {resolved.Quotes.FirstOrDefault()?.TotalAmount}.");
            }

            // 3. Verify ExternalConnector remains gated under MDM-5.2
            var ext = await service.CreateCarrierAsync(new CreateCarrierMasterRequest(
                "NP-EXT-PG", "External PG", CarrierMode.Parcel, CarrierIntegrationMode.ExternalConnector, "NPR", "NP"));
            try
            {
                await service.ActivateCarrierAsync(ext.Id);
                throw new InvalidOperationException("PG-128 failed: ExternalConnector activation should have been blocked.");
            }
            catch (DomainException ex) when (ex.Code == "EXTERNAL_CARRIER_CONNECTOR_DEFERRED")
            {
                // Expected
            }

            // 4. Verify F01-F03 PostgreSQL isolation (inactive ClientFacilityAccess without RevokedAtUtc, zone parent filtering, indirect service/zone agreement rejection)
            var cliSusp = new Client
            {
                Id = Guid.NewGuid(),
                AccountCode = "CLI-PG41-SUSP",
                CompanyName = "PG41 Suspended Access Client",
                Currency = "NPR",
                Status = ClientStatus.Active
            };
            db.Clients.Add(cliSusp);
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = cliSusp.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Pending, RevokedAtUtc = null });

            var pgRole = new Role { RoleName = "PgMdm41Staff" };
            var pgStaffId = Guid.NewGuid();
            db.Roles.Add(pgRole);
            db.Users.Add(new User
            {
                Id = pgStaffId,
                Email = "pg41staff@test.local",
                PasswordHash = "x",
                FirstName = "PG",
                LastName = "Staff",
                UserType = UserType.Staff,
                AssignedFacilityId = fac.Id,
                Status = UserStatus.Active
            });
            await db.SaveChangesAsync();
            db.RolePermissions.AddRange(
                new RolePermission { RoleId = pgRole.Id, PermissionKey = Warehouse3PL.Domain.Constants.Permissions.Dispatch.View },
                new RolePermission { RoleId = pgRole.Id, PermissionKey = Warehouse3PL.Domain.Constants.Permissions.Billing.ManageRates });
            db.UserRoles.Add(new UserRole { UserId = pgStaffId, RoleId = pgRole.Id });
            await db.SaveChangesAsync();

            var suspCarrier = await service.CreateCarrierAsync(new CreateCarrierMasterRequest(
                "NP-SUSP-PG", "Susp PG", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "NPR", "NP", fac.Id, cliSusp.Id));
            var suspZone = await service.CreateZoneAsync(new CreateShippingZoneRequest(
                "ZN-SUSP-PG", "Susp Zone PG", "NP", ShippingZoneType.Metro, suspCarrier.Id, fac.Id, 1));
            var glbSharedZone = await service.CreateZoneAsync(new CreateShippingZoneRequest(
                "ZN-GLB-PG", "Global Shared PG", "NP", ShippingZoneType.Domestic, null, null, 3));

            var pgCurrentUser = new Pg41StaffUserContext(pgStaffId, fac.Id);
            var pgAuth = new Warehouse3PL.Application.Common.Security.CarrierMasterAuthorization(db, pgCurrentUser);
            var pgScope = await pgAuth.AuthorizeReadAsync(null, fac.Id, CancellationToken.None);
            if (pgScope.AllowedClientIdsForStaffFacility.Contains(cliSusp.Id))
            {
                throw new InvalidOperationException("PG-128 F01 failed: Suspended ClientFacilityAccess without RevokedAtUtc was admitted.");
            }

            var allZones = await service.GetZonesAsync("NP", null, fac.Id, null);
            var filteredZones = await pgAuth.FilterAuthorizedZonesAsync(pgScope, allZones, CancellationToken.None);
            if (filteredZones.Any(z => z.Id == suspZone.Id) || !filteredZones.Any(z => z.Id == glbSharedZone.Id))
            {
                throw new InvalidOperationException("PG-128 F02 failed: Zone parent ownership filtering did not isolate inaccessible client zone or preserve shared global zone.");
            }

            try
            {
                await pgAuth.AuthorizeRateAgreementWriteReferencesAsync(new CreateCarrierRateAgreementRequest(
                    "NP-SUSP-PG", "AGR-PG-IND", "Indirect PG", 100m, CarrierMasterId: null, ShippingZoneId: suspZone.Id, FacilityId: fac.Id, ClientId: cli.Id),
                    CancellationToken.None);
                throw new InvalidOperationException("PG-128 F03 failed: Indirect ShippingZoneId reference should have been rejected.");
            }
            catch (ForbiddenException)
            {
                // Expected
            }

            Console.WriteLine("  [PASS] PG-128: CarrierMaster, CarrierService, ShippingZone/Rule, CarrierRateAgreement, F01-F03 & ICarrierAdapterFactory verified on PostgreSQL.");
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

    private sealed class Pg41StaffUserContext(Guid userId, Guid facilityId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "pg41staff@test.local";
        public string? FullName => "PG Staff";
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public bool IsStaff => true;
        public bool IsSuperAdmin => false;
        public Guid? TenantId => null;
        public Guid? RequestedTenantId => null;
        public Guid? FacilityId => facilityId;
        public Guid? RequestedFacilityId => facilityId;
        public IReadOnlyList<string> Roles => ["PgMdm41Staff"];
        public IReadOnlyList<string> Permissions => [Warehouse3PL.Domain.Constants.Permissions.Dispatch.View, Warehouse3PL.Domain.Constants.Permissions.Billing.ManageRates];
        public bool IsAuthenticated => true;
        public bool IsInRole(string role) => Roles.Contains(role, StringComparer.OrdinalIgnoreCase);
        public bool HasPermission(string permission) => Permissions.Contains(permission, StringComparer.OrdinalIgnoreCase);
    }
}
