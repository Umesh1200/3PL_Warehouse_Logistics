using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Features.Schemas;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;

internal static class Mdm26PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.6] Running Live PostgreSQL 16 Verification (PG-112 to PG-113)...");

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"nexus_mdm26_pg_{Guid.NewGuid():N}"[..26];
        var targetBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($@"CREATE DATABASE ""{dbName}""", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        var targetConn = targetBuilder.ConnectionString;
        try
        {
            await RunCoreAsync(targetConn);
        }
        catch (Exception ex)
        {
            var msg = $"{ex.GetType().Name}: {ex.Message} | Inner: {ex.InnerException?.Message} | Stack: {ex.StackTrace}"
                .Replace("\r", " ").Replace("\n", " ");
            Console.WriteLine($"::error title=Mdm26PostgresCheck Failure::{msg}");
            throw;
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using (var term = new NpgsqlCommand($@"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", adminConn))
            {
                await term.ExecuteNonQueryAsync();
            }
            await using (var drop = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{dbName}"";", adminConn))
            {
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var adminId = Guid.NewGuid();
        var facNpId = Guid.NewGuid();
        var facUsId = Guid.NewGuid();
        var clientId = Guid.NewGuid();

        await using (var db = CreateDbContext(targetConn, adminId, facNpId))
        {
            await db.Database.MigrateAsync();

            db.Facilities.AddRange(
                new Facility { Id = facNpId, FacilityCode = "FAC-KTM1", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true },
                new Facility { Id = facUsId, FacilityCode = "FAC-ORD1", Name = "Chicago Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true });
            db.Clients.Add(new Client { Id = clientId, AccountCode = "APEX-001", NormalizedAccountCode = "APEX-001", CompanyName = "Apex", Currency = "USD", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientId, FacilityId = facNpId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientId, FacilityId = facUsId, Status = FacilityAccessStatus.Active });
            db.Users.Add(new User { Id = adminId, Email = "pg26admin@nexus.local", FirstName = "Admin", LastName = "26", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facNpId, Status = UserStatus.Active });

            var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
            db.Roles.Add(superRole);
            await db.SaveChangesAsync();

            foreach (var p in Permissions.GetAllPermissions())
            {
                db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = p, AccessLevel = AccessLevel.Admin });
            }
            db.UserRoles.Add(new UserRole { UserId = adminId, RoleId = superRole.Id });
            await db.SaveChangesAsync();
        }

        // PG-112: Shipped 34 schemas + overlays resolve cleanly on PostgreSQL and ETag rotates on MDM-1.5 Facility epoch increment
        using var memCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 200 });
        string initialEtag;
        await using (var db1 = CreateDbContext(targetConn, adminId, facNpId))
        {
            var userCtx = new FakeUserCtx { UserId = adminId, FacilityId = facNpId, UserType = UserType.Staff, IsSuperAdmin = true };
            var consistency = new ConfigurationConsistencyService(db1, new NoopCache(), new FakeClock(), NullLogger<ConfigurationConsistencyService>.Instance);
            var engine = new SchemaEngineService(userCtx, db1, memCache, consistency);

            var validated = engine.ValidateAllShippedSchemasAndOverlays();
            if (validated.Count != SchemaSecurityCatalog.CanonicalSchemaKeys.Count)
                throw new InvalidOperationException($"PG-112 failed: expected {SchemaSecurityCatalog.CanonicalSchemaKeys.Count} schemas, got {validated.Count}.");

            var envNp = await engine.ResolveEffectiveSchemaAsync("Facility", facNpId, null, CancellationToken.None);
            initialEtag = envNp.ETag;
            var stateLabel = envNp.Schema.Fields.Single(f => f.Name == "stateOrProvince").Label;
            if (stateLabel != "Province / District")
                throw new InvalidOperationException($"PG-112 failed: NP Country overlay did not apply (label='{stateLabel}').");

            // Mutate Facility in PostgreSQL -> ConfigurationScopeMapper automatically increments Facility epoch!
            var fac = await db1.Facilities.SingleAsync(f => f.Id == facNpId);
            fac.Name = "Kathmandu Hub Updated";
            await db1.SaveChangesAsync();
        }

        await using (var db2 = CreateDbContext(targetConn, adminId, facNpId))
        {
            var userCtx = new FakeUserCtx { UserId = adminId, FacilityId = facNpId, UserType = UserType.Staff, IsSuperAdmin = true };
            var consistency = new ConfigurationConsistencyService(db2, new NoopCache(), new FakeClock(), NullLogger<ConfigurationConsistencyService>.Instance);
            var engine = new SchemaEngineService(userCtx, db2, memCache, consistency);

            var envAfter = await engine.ResolveEffectiveSchemaAsync("Facility", facNpId, null, CancellationToken.None);
            if (envAfter.ETag == initialEtag)
                throw new InvalidOperationException("PG-112 failed: ETag did not invalidate after PostgreSQL facility epoch mutation.");

            var envUs = await engine.ResolveEffectiveSchemaAsync("Facility", facUsId, null, CancellationToken.None);
            if (envUs.Schema.Fields.Single(f => f.Name == "stateOrProvince").Label != "State (USPS)")
                throw new InvalidOperationException("PG-112 failed: US Country overlay did not apply.");
        }
        Console.WriteLine("  [PASS] PG-112: Live PostgreSQL 16 schema engine overlay resolution & MDM-1.5 epoch ETag invalidation verified");

        // PG-113: Live PostgreSQL DB role permission revocation fails closed immediately on subsequent schema resolution
        var staffUserId = Guid.NewGuid();
        int staffRoleId;
        await using (var db = CreateDbContext(targetConn, adminId, facNpId))
        {
            var r = new Role { RoleName = "PG26LimitedStaff", IsSystemRole = false };
            db.Roles.Add(r);
            db.Users.Add(new User { Id = staffUserId, Email = "pg26staff@nexus.local", FirstName = "St", LastName = "26", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facNpId, Status = UserStatus.Active });
            await db.SaveChangesAsync();
            staffRoleId = r.Id;

            db.RolePermissions.Add(new RolePermission { RoleId = r.Id, PermissionKey = Permissions.Facilities.LocationsView, AccessLevel = AccessLevel.Read });
            db.UserRoles.Add(new UserRole { UserId = staffUserId, RoleId = r.Id });
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext(targetConn, staffUserId, facNpId))
        {
            var staffCtx = new FakeUserCtx
            {
                UserId = staffUserId,
                FacilityId = facNpId,
                UserType = UserType.Staff,
                IsSuperAdmin = false,
                CustomPermissions = [Permissions.Facilities.LocationsView]
            };
            var consistency = new ConfigurationConsistencyService(db, new NoopCache(), new FakeClock(), NullLogger<ConfigurationConsistencyService>.Instance);
            var engine = new SchemaEngineService(staffCtx, db, memCache, consistency);

            var reg = await engine.ResolveAuthorizedRegistryAsync(facNpId, null, CancellationToken.None);
            if (!reg.Entries.Any(e => e.EntityName == "Location") || reg.Entries.Any(e => e.EntityName == "FxRate"))
                throw new InvalidOperationException("PG-113 failed: limited staff registry scope mismatch.");

            // Revoke DB RolePermission even while JWT claim list still carries it -> must fail closed!
            var rp = await db.RolePermissions.SingleAsync(x => x.RoleId == staffRoleId && x.PermissionKey == Permissions.Facilities.LocationsView);
            db.RolePermissions.Remove(rp);
            await db.SaveChangesAsync();

            var blocked = false;
            try { await engine.ResolveEffectiveSchemaAsync("Location", facNpId, null, CancellationToken.None); }
            catch (ForbiddenException) { blocked = true; }
            if (!blocked)
                throw new InvalidOperationException("PG-113 failed: revoked DB permission still allowed schema access.");
        }
        Console.WriteLine("  [PASS] PG-113: Live PostgreSQL 16 DB permission revocation immediately blocks schema access");

        // PG-114: Unassigned non-SuperAdmin Staff cannot access facility-scoped schemas or spoof token facility claim on PostgreSQL 16
        var unassignedUserId = Guid.NewGuid();
        await using (var db = CreateDbContext(targetConn, adminId, facNpId))
        {
            var r = new Role { RoleName = "PG26GlobalOnlyStaff", IsSystemRole = false };
            db.Roles.Add(r);
            db.Users.Add(new User { Id = unassignedUserId, Email = "pg26global@nexus.local", FirstName = "Gl", LastName = "26", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = null, Status = UserStatus.Active });
            await db.SaveChangesAsync();
            db.RolePermissions.AddRange(
                new RolePermission { RoleId = r.Id, PermissionKey = Permissions.Global.ReferenceView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = r.Id, PermissionKey = Permissions.Facilities.LocationsView, AccessLevel = AccessLevel.Read });
            db.UserRoles.Add(new UserRole { UserId = unassignedUserId, RoleId = r.Id });
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext(targetConn, unassignedUserId, facNpId))
        {
            var globalCtx = new FakeUserCtx
            {
                UserId = unassignedUserId,
                FacilityId = null,
                UserType = UserType.Staff,
                IsSuperAdmin = false,
                CustomPermissions = [Permissions.Global.ReferenceView, Permissions.Facilities.LocationsView]
            };
            var consistency = new ConfigurationConsistencyService(db, new NoopCache(), new FakeClock(), NullLogger<ConfigurationConsistencyService>.Instance);
            var engine = new SchemaEngineService(globalCtx, db, memCache, consistency);

            var globalSchema = await engine.ResolveEffectiveSchemaAsync("CountryProfile", null, null, CancellationToken.None);
            if (globalSchema.Schema.Name != "CountryProfile")
                throw new InvalidOperationException("PG-114 failed: unassigned staff should access global reference schema.");

            var locBlocked = false;
            try { await engine.ResolveEffectiveSchemaAsync("Location", null, null, CancellationToken.None); }
            catch (ForbiddenException) { locBlocked = true; }
            if (!locBlocked)
                throw new InvalidOperationException("PG-114 failed: unassigned non-SuperAdmin staff accessed facility-scoped Location schema.");
        }
        Console.WriteLine("  [PASS] PG-114: Live PostgreSQL 16 unassigned non-SuperAdmin staff restricted to global reference schemas");
    }

    private static ApplicationDbContext CreateDbContext(string connectionString, Guid userId, Guid facilityId)
    {
        var t = new FakeTenant { BypassTenantFilter = true };
        var u = new FakeUserCtx { UserId = userId, FacilityId = facilityId, UserType = UserType.Staff, IsSuperAdmin = true };
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        return new ApplicationDbContext(opts, t, u, new AuditableEntityInterceptor(u, new FakeClock()));
    }

    private sealed class NoopCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? slidingExpiration = null, TimeSpan? absoluteExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefixKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefixKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoopTransport : IConfigurationInvalidationTransport
    {
        public Task PublishInvalidationAsync(ConfigurationInvalidationEvent evt, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeTenant : ITenantProvider
    {
        public Guid? TenantId { get; set; }
        public bool HasTenant => TenantId.HasValue;
        public bool BypassTenantFilter { get; set; }
        public void SetTenantId(Guid tenantId) => TenantId = tenantId;
    }

    private sealed class FakeUserCtx : ICurrentUserContext
    {
        public Guid? UserId { get; set; }
        public Guid? TenantId { get; set; }
        public Guid? FacilityId { get; set; }
        public Guid? RequestedFacilityId => null;
        public string? Email => "pg26@nexus.local";
        public UserType? UserType { get; set; }
        public bool IsAuthenticated => UserId.HasValue;
        public bool IsSuperAdmin { get; set; }
        public bool IsStaff => UserType == Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> CustomPermissions { get; set; } = Warehouse3PL.Domain.Constants.Permissions.GetAllPermissions().ToList();
        public IReadOnlyList<string> Roles => IsSuperAdmin ? [SystemRoles.SuperAdmin] : [];
        public IReadOnlyList<string> Permissions => CustomPermissions;
        public bool HasPermission(string permission) => IsSuperAdmin || Permissions.Contains(permission);
        public bool IsInRole(string role) => Roles.Contains(role);
    }

    private sealed class FakeClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
