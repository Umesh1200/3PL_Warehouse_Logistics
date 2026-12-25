using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.TaxMasters;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.Infrastructure.Services.Billing;
using Warehouse3PL.Infrastructure.Services.Reference;

public static class Mdm32PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-3.2] Running Financial Configuration Resolution & Immutable Snapshots Verification (PG-119)...");

        var adminCsb = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"wh3pl_mdm32_{Guid.NewGuid():N}"[..32];
        var targetCsb = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await CreateDbAsync(adminCsb.ConnectionString, dbName);
        try
        {
            await RunCoreAsync(targetCsb.ConnectionString);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDbAsync(adminCsb.ConnectionString, dbName);
        }
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var sharedCache = new SharedStaleCache();
        await using var spA = BuildServices(targetConn, sharedCache).BuildServiceProvider();
        await using var spB = BuildServices(targetConn, sharedCache).BuildServiceProvider();

        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid staffId, leId, facId, clientId, jurId, ruleId, periodId, legacyInvoiceId, newInvoiceId;

        using (var initScope = spA.CreateScope())
        {
            var db = initScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();

            if (!await db.CountryProfiles.AnyAsync(c => c.CountryCode == "NP"))
                db.CountryProfiles.Add(CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == "NPR"))
                db.Currencies.Add(new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true });

            var le = LegalEntity.Create("LE-NP-32", "Himalayan 3PL PG", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Rd", null, "KTM", "Bagmati", "44600", true, null, "NPR");
            db.LegalEntities.Add(le);
            leId = le.Id;

            var fac = new Facility { FacilityCode = "FAC-PG32", Name = "PG32 Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.Add(fac);
            facId = fac.Id;

            var cli = new Client { AccountCode = "CLI-PG32", NormalizedAccountCode = "CLI-PG32", CompanyName = "PG32 Client", Currency = "NPR", Status = ClientStatus.Active };
            db.Clients.Add(cli);
            clientId = cli.Id;

            var jur = TaxJurisdiction.Create("NP-PG32", "Nepal PG32", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            db.TaxJurisdictions.Add(jur);
            jurId = jur.Id;

            var rule = TaxRateRule.Create(jur.Id, le.Id, "PG32-VAT", "PG32 Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 11.0m, null, t1, null, "Ref");
            db.TaxRateRules.Add(rule);
            ruleId = rule.Id;

            var period = BillingPeriod.Create(cli.Id, "2026-PG32", "PG32 Period", t1, t1.AddMonths(1));
            db.BillingPeriods.Add(period);
            periodId = period.Id;

            var act = BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.StoragePalletDay, "DailyInventorySnapshot", Guid.NewGuid(), "PG32-STR-1", 5m, "PALLET", t1.AddDays(1), "KEY-PG32-1", "Storage", period.Id);
            act.Rate(100m, 500m, "NPR");
            db.BillableActivities.Add(act);

            var legacyInv = Invoice.Create(cli.Id, period.Id, "INV-PG32-LEGACY", t1.AddDays(2), 30, "NPR", fac.Id, 0.05m);
            legacyInv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "Legacy", 1m, "UNIT", 100m, 100m));
            legacyInv.MarkAsLegacyPreMdm32();
            db.Invoices.Add(legacyInv);
            legacyInvoiceId = legacyInv.Id;

            staffId = Guid.NewGuid();
            db.Users.Add(new User { Id = staffId, Email = "pg32@3pl.test", FirstName = "PG32", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active });
            var role = new Role { RoleName = $"Pg32TaxAdmin-{Guid.NewGuid():N}"[..24] };
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = staffId, RoleId = role.Id });
            db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = Permissions.Billing.ManageRates, AccessLevel = AccessLevel.Admin });
            await db.SaveChangesAsync();
        }

        // Context B warms shared cache with 11.0m
        using (var b1 = spB.CreateScope())
        {
            var r1 = await b1.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>()
                .ResolveAsync(new FinancialResolutionRequest(clientId, facId, leId, jurId, null, t1.AddDays(1)));
            if (r1.EffectiveValue!.TaxRatePercentage != 11.0m) throw new Exception($"Expected 11.0m initial rate, got {r1.EffectiveValue.TaxRatePercentage}");
        }

        // Context A updates TaxRateRule to 16.5m in PostgreSQL without clearing sharedCache
        using (var a1 = spA.CreateScope())
        {
            var dbA = a1.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var handler = new UpdateTaxRateRuleCommandHandler(dbA, new CompliancePlatformAuthorization(dbA, new Pg32User(staffId)));
            await handler.Handle(
                new UpdateTaxRateRuleCommand(ruleId, jurId, leId, "PG32-VAT", "PG32 Updated", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 16.5m, null, t1, null, "Ref", null),
                CancellationToken.None);
        }

        // Context B resolves again: authoritative PostgreSQL epoch detects stale cache -> returns 16.5m
        using (var b2 = spB.CreateScope())
        {
            var r2 = await b2.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>()
                .ResolveAsync(new FinancialResolutionRequest(clientId, facId, leId, jurId, null, t1.AddDays(1)));
            if (r2.EffectiveValue!.TaxRatePercentage != 16.5m || !r2.EffectiveValue.StaleCacheEvicted)
                throw new Exception($"Expected 16.5m with StaleCacheEvicted=true, got {r2.EffectiveValue.TaxRatePercentage}, evicted={r2.EffectiveValue.StaleCacheEvicted}");
        }

        // Capture & finalize Invoice snapshot, verify used TaxRateRule protection, and verify legacy invoice
        using (var billScope = spA.CreateScope())
        {
            var db = billScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var resolver = billScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
            var billingRun = new BillingRunService(db, NullLogger<BillingRunService>.Instance, resolver, allowLegacyEmptyNepalCalendarFallback: true);
            try
            {
                await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, periodId, staffId, facId, TaxRate: 0.05m));
                throw new Exception("Expected REQUEST_TAX_RATE_OVERRIDE_PROHIBITED rejection.");
            }
            catch (DomainException ex) when (ex.Code == "REQUEST_TAX_RATE_OVERRIDE_PROHIBITED") { }

            var res = await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, periodId, staffId, facId, LegalEntityId: leId, TaxJurisdictionId: jurId));
            newInvoiceId = res.InvoiceSummaries.Single().InvoiceId;

            var invSvc = new InvoiceService(db, NullLogger<InvoiceService>.Instance, resolver);
            await invSvc.ApproveInvoiceAsync(newInvoiceId, staffId);
            await invSvc.IssueInvoiceAsync(newInvoiceId, staffId);
            await invSvc.ApproveInvoiceAsync(legacyInvoiceId, staffId);
            await invSvc.IssueInvoiceAsync(legacyInvoiceId, staffId);

            var unSnapInv = Invoice.Create(clientId, periodId, "INV-PG32-UNSNAP", t1.AddDays(3), 30, "NPR", null, 0m);
            unSnapInv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "No snap", 1m, "UNIT", 100m, 100m));
            db.Invoices.Add(unSnapInv);
            await db.SaveChangesAsync();
            try
            {
                await invSvc.ApproveInvoiceAsync(unSnapInv.Id, staffId);
                throw new Exception("Expected FINANCIAL_SNAPSHOT_REQUIRED_FOR_APPROVAL rejection.");
            }
            catch (DomainException ex) when (ex.Code == "FINANCIAL_SNAPSHOT_REQUIRED_FOR_APPROVAL") { }

            var auth = new CompliancePlatformAuthorization(db, new Pg32User(staffId));
            try
            {
                await new UpdateTaxRateRuleCommandHandler(db, auth).Handle(
                    new UpdateTaxRateRuleCommand(ruleId, jurId, leId, "PG32-VAT", "Retro", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 20.0m, null, t1, null, "Ref", null),
                    CancellationToken.None);
                throw new Exception("Expected TAX_RULE_USED_BY_FINALIZED_INVOICE rejection.");
            }
            catch (DomainException ex) when (ex.Code == "TAX_RULE_USED_BY_FINALIZED_INVOICE") { }

            var inv = await db.Invoices.AsNoTracking().FirstAsync(x => x.Id == newInvoiceId);
            if (!inv.IsFinancialSnapshotLocked || inv.TaxRate != 0.165m || inv.TaxRateRuleId != ruleId || string.IsNullOrWhiteSpace(inv.SellerAddressSnapshot) || inv.BuyerLegalNameSnapshot != "PG32 Client")
                throw new Exception("Finalized invoice snapshot mismatch in PostgreSQL.");
        }

        // Genuine concurrent invoice approval vs tax-rule mutation race against PostgreSQL 16 advisory locks
        Guid concJurId, concRuleId, concInvoiceId;
        using (var setupScope = spA.CreateScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var concJur = TaxJurisdiction.Create("NP-PG32-CONC", "Nepal PG32 Conc", "NP", null, TaxJurisdictionLevel.Local, "IRD", "NPR");
            db.TaxJurisdictions.Add(concJur);
            concJurId = concJur.Id;

            var concRule = TaxRateRule.Create(concJur.Id, leId, "PG32-CONC-VAT", "PG32 Conc Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 12.0m, null, t1, null, "Ref");
            db.TaxRateRules.Add(concRule);
            concRuleId = concRule.Id;

            var concPeriod = BillingPeriod.Create(clientId, "2026-PG32-CONC", "PG32 Conc Period", t1.AddMonths(1), t1.AddMonths(2));
            db.BillingPeriods.Add(concPeriod);

            var concAct = BillableActivity.Create(clientId, facId, BillableActivityType.StoragePalletDay, "DailyInventorySnapshot", Guid.NewGuid(), "PG32-CONC-1", 2m, "PALLET", t1.AddMonths(1).AddDays(1), "KEY-PG32-CONC-1", "Storage", concPeriod.Id);
            concAct.Rate(100m, 200m, "NPR");
            db.BillableActivities.Add(concAct);
            await db.SaveChangesAsync();

            var resolver = setupScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
            var billingRun = new BillingRunService(db, NullLogger<BillingRunService>.Instance, resolver, allowLegacyEmptyNepalCalendarFallback: true);
            var concRes = await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, concPeriod.Id, staffId, facId, LegalEntityId: leId, TaxJurisdictionId: concJurId));
            concInvoiceId = concRes.InvoiceSummaries.Single().InvoiceId;
        }

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? approveEx = null;
        Exception? updateEx = null;
        var approveTask = Task.Run(async () =>
        {
            await startGate.Task;
            try
            {
                using var scopeA = spA.CreateScope();
                var dbA = scopeA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var resolverA = scopeA.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
                await new InvoiceService(dbA, NullLogger<InvoiceService>.Instance, resolverA).ApproveInvoiceAsync(concInvoiceId, staffId);
            }
            catch (Exception ex)
            {
                approveEx = ex;
            }
        });

        var updateTask = Task.Run(async () =>
        {
            await startGate.Task;
            try
            {
                using var scopeB = spB.CreateScope();
                var dbB = scopeB.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var authB = new CompliancePlatformAuthorization(dbB, new Pg32User(staffId));
                await new UpdateTaxRateRuleCommandHandler(dbB, authB).Handle(
                    new UpdateTaxRateRuleCommand(concRuleId, concJurId, leId, "PG32-CONC-VAT", "PG32 Conc Updated", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 18.0m, null, t1, null, "Ref", null),
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                updateEx = ex;
            }
        });

        startGate.SetResult();
        await Task.WhenAll(approveTask, updateTask);

        var approveWon = approveEx == null;
        var updateWon = updateEx == null;
        if (approveWon == updateWon)
            throw new Exception($"Expected mutually exclusive concurrent outcome; approveEx={approveEx?.GetType().Name}:{approveEx?.Message}, updateEx={updateEx?.GetType().Name}:{updateEx?.Message}");

        using (var verifyScope = spA.CreateScope())
        {
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persistedInv = await verifyDb.Invoices.AsNoTracking().FirstAsync(x => x.Id == concInvoiceId);
            var persistedRule = await verifyDb.TaxRateRules.AsNoTracking().FirstAsync(x => x.Id == concRuleId);

            if (approveWon)
            {
                if (updateEx is not DomainException dex || dex.Code != "TAX_RULE_USED_BY_FINALIZED_INVOICE")
                    throw new Exception($"Expected TAX_RULE_USED_BY_FINALIZED_INVOICE when approval won, got {updateEx}");
                if (persistedInv.Status != InvoiceStatus.Approved || !persistedInv.IsFinancialSnapshotLocked || persistedInv.TaxRate != 0.12m)
                    throw new Exception("Persisted approved invoice state inconsistent after concurrent race.");
                if (persistedRule.RatePercentage != 12.0m)
                    throw new Exception($"Expected unmutated TaxRateRule 12.0m when approval won, got {persistedRule.RatePercentage}");
            }
            else
            {
                if (approveEx is not ConcurrencyException)
                    throw new Exception($"Expected ConcurrencyException when rule update won, got {approveEx}");
                if (persistedInv.Status != InvoiceStatus.Draft || persistedInv.IsFinancialSnapshotLocked || persistedInv.TaxRate != 0.12m)
                    throw new Exception("Persisted draft invoice state inconsistent after concurrent rule update.");
                if (persistedRule.RatePercentage != 18.0m || persistedRule.ConfigRevision <= 1)
                    throw new Exception($"Expected updated TaxRateRule 18.0m with incremented ConfigRevision, got rate={persistedRule.RatePercentage}, rev={persistedRule.ConfigRevision}");
            }
        }

        Console.WriteLine("  [PASS] PG-119: MDM-3.2 Financial configuration resolution, epoch-verified cache eviction, immutable snapshots, used-rule protection, legacy compatibility, and concurrent approval vs rule mutation passed.");
    }

    private static ServiceCollection BuildServices(string conn, ICacheService cache)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = conn,
                ["Cache:EnableDistributedCache"] = "false",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplicationServices();
        services.AddInfrastructureServices(config);
        services.AddSingleton(cache);
        services.AddScoped<ICurrentUserContext>(_ => new Pg32User(Guid.NewGuid()));
        return services;
    }

    private static async Task CreateDbAsync(string adminConn, string dbName)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE \"{dbName}\"";
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DropDbAsync(string adminConn, string dbName)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var term = conn.CreateCommand();
        term.CommandText = $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();";
        await term.ExecuteNonQueryAsync();
        await using var drop = conn.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{dbName}\"";
        await drop.ExecuteNonQueryAsync();
    }

    private sealed class Pg32Clock : IDateTimeProvider { public DateTime UtcNow => DateTime.UtcNow; }

    private sealed class SharedStaleCache : ICacheService
    {
        private readonly ConcurrentDictionary<string, string> _store = new();
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
            => Task.FromResult(_store.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json) : default);
        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, TimeSpan? localExpiration = null, CancellationToken cancellationToken = default)
        {
            _store[key] = JsonSerializer.Serialize(value);
            return Task.CompletedTask;
        }
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) { _store.TryRemove(key, out _); return Task.CompletedTask; }
        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Pg32User(Guid userId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "pg32@3pl.test";
        public Guid? TenantId => null;
        public Guid? FacilityId => null;
        public Guid? RequestedFacilityId => null;
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => Array.Empty<string>();
        public IReadOnlyList<string> Permissions => [Warehouse3PL.Domain.Constants.Permissions.Billing.ManageRates];
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => false;
        public bool HasPermission(string permission) => Permissions.Contains(permission);
        public bool IsInRole(string role) => false;
    }
}
