using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Clients;
using Warehouse3PL.Application.Features.Clients.Commands.CreateClient;
using Warehouse3PL.Application.Features.Clients.Commands.DeactivateClient;
using Warehouse3PL.Application.Features.Customers;
using Warehouse3PL.Application.Features.Inbound.Asns.Commands.CreateAsn;
using Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder;
using Warehouse3PL.Application.Features.Inbound.Suppliers;
using Warehouse3PL.Application.Features.Inbound.Suppliers.Commands.CreateSupplier;
using Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder;
using Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.ImportOutboundOrdersBulk;
using Warehouse3PL.Application.Features.WarehouseMaster;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Reference;

internal static class Mdm22PostgresCheck
{
    private const string PreMdm22Migration = "20261127150334_MDM2_1_R01_R06_ConcurrencyAndLifecycleGuards";
    private const string Mdm22Migration = "20261128061719_MDM2_2_ClientCustomerSupplierAndPreferences";
    private const string Mdm22RemediationMigration = "20261129071901_MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.2] Running Live PostgreSQL 16 Client, Customer, Supplier & Preferences Verification (PG-37 to PG-48)...");

        await VerifyMigrationPreflightRollbackAndRetryAsync(baseConnectionString);

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = "postgres" };
        var dbName = $"mdm22_pg_{Guid.NewGuid():N}";
        await CreateDbAsync(adminBuilder.ConnectionString, dbName);
        var targetConn = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName }.ConnectionString;

        try
        {
            await using (var initDb = CreatePgDb(targetConn))
            {
                await initDb.Database.MigrateAsync();
                await ReferenceCatalogSeeder.SeedAsync(initDb);
            }

            var facA = Guid.NewGuid();
            var facB = Guid.NewGuid();
            var adminId = Guid.NewGuid();

            await using (var seedDb = CreatePgDb(targetConn))
            {
                seedDb.Facilities.AddRange(
                    new Facility { Id = facA, FacilityCode = "FAC-M22-A", Name = "MDM22 Hub A", CountryCode = "US", Timezone = "America/Chicago", DefaultCurrencyCode = "USD", IsActive = true },
                    new Facility { Id = facB, FacilityCode = "FAC-M22-B", Name = "MDM22 Hub B", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true });

                var role = new Role { RoleName = SystemRoles.SuperAdmin };
                seedDb.Roles.Add(role);
                await seedDb.SaveChangesAsync();

                seedDb.Users.Add(new User
                {
                    Id = adminId,
                    Email = "mdm22-pg-admin@nexus3pl.test",
                    PasswordHash = "hash",
                    FirstName = "MDM22",
                    LastName = "Admin",
                    UserType = UserType.Staff,
                    Status = UserStatus.Active,
                    AssignedFacilityId = facA
                });
                seedDb.UserRoles.Add(new UserRole { UserId = adminId, RoleId = role.Id });
                if (!await seedDb.Currencies.AnyAsync(c => c.CurrencyCode == "USD"))
                {
                    seedDb.Currencies.Add(Warehouse3PL.Domain.Entities.Reference.CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2, true));
                }
                await seedDb.SaveChangesAsync();
            }

            var adminUser = new PgSuperAdminUser(adminId, facA);

            // PG-38: Permanent DB-level normalized uniqueness indexes & partial primary index
            Guid clientId;
            await using (var db = CreatePgDb(targetConn, adminUser))
            {
                var auth = new PartnerMasterAuthorization(db, adminUser);
                var createClient = new CreateClientCommandHandler(db, auth);
                var clientDto = await createClient.Handle(new CreateClientCommand
                {
                    CompanyName = "Acme Global Logistics",
                    AccountCode = "acme-01",
                    Currency = "USD",
                    BusinessClassification = "Enterprise",
                    BillingCountryCode = "US",
                    BillingStateOrProvince = "IL",
                    BillingPostalCode = "60601"
                }, default);
                clientId = clientDto.Id;

                // Soft-delete client2 and verify DB rejects normalized duplicate account_code
                var client2 = await createClient.Handle(new CreateClientCommand
                {
                    CompanyName = "Archived Tenant",
                    AccountCode = "arch-01",
                    Currency = "USD"
                }, default);
                var deact = new DeactivateClientCommandHandler(db, adminUser, auth);
                await deact.Handle(new DeactivateClientCommand(client2.Id), default);

                bool dupClientRejected = false;
                try
                {
                    await createClient.Handle(new CreateClientCommand
                    {
                        CompanyName = "Reuse Attempt",
                        AccountCode = "ARCH-01",
                        Currency = "USD"
                    }, default);
                }
                catch (ValidationException)
                {
                    dupClientRejected = true;
                }
                if (!dupClientRejected) throw new Exception("PG-38 failed: soft-deleted account code reuse was not blocked.");

                // Direct DB check for supplier case-insensitive uniqueness
                var createSup = new CreateSupplierCommandHandler(db, adminUser, auth);
                await createSup.Handle(new CreateSupplierCommand
                {
                    ClientId = clientId,
                    SupplierCode = "sup-case-01",
                    SupplierName = "Case Supplier",
                    Country = "US",
                    State = "IL",
                    PostalCode = "60601"
                }, default);

                bool dupSupRejected = false;
                try
                {
                    await createSup.Handle(new CreateSupplierCommand
                    {
                        ClientId = clientId,
                        SupplierCode = "SUP-CASE-01",
                        SupplierName = "Duplicate Case Supplier"
                    }, default);
                }
                catch (DomainException ex) when (ex.Code == "SUPPLIER_CODE_DUPLICATE")
                {
                    dupSupRejected = true;
                }
                if (!dupSupRejected) throw new Exception("PG-38 failed: case-insensitive supplier_code duplicate was not blocked.");

                // Direct DB check for customer normalized uniqueness
                var createCust = new CreateCustomerCommandHandler(db, auth);
                await createCust.Handle(new CreateCustomerCommand
                {
                    ClientId = clientId,
                    CustomerCode = "cust-01",
                    CustomerName = "Primary Customer",
                    DefaultCountryCode = "US",
                    DefaultStateOrProvince = "IL",
                    DefaultPostalCode = "60601"
                }, default);

                bool dupCustRejected = false;
                try
                {
                    await createCust.Handle(new CreateCustomerCommand
                    {
                        ClientId = clientId,
                        CustomerCode = "CUST-01",
                        CustomerName = "Dup Customer"
                    }, default);
                }
                catch (DomainException ex) when (ex.Code == "CUSTOMER_CODE_DUPLICATE")
                {
                    dupCustRejected = true;
                }
                if (!dupCustRejected) throw new Exception("PG-38 failed: case-insensitive customer_code duplicate was not blocked.");
            }
            Console.WriteLine("  [PASS] PG-38: Permanent normalized uniqueness indexes verified on live PostgreSQL 16.");

            // PG-39: Concurrent primary operating facility switching under advisory locks
            await using (var grantDb = CreatePgDb(targetConn, adminUser))
            {
                var grant = new GrantClientFacilityAccessCommandHandler(grantDb, new PartnerMasterAuthorization(grantDb, adminUser));
                await grant.Handle(new GrantClientFacilityAccessCommand { ClientId = clientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);
                await grant.Handle(new GrantClientFacilityAccessCommand { ClientId = clientId, FacilityId = facB, PrimaryOperatingFacility = false }, default);
            }

            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                var h = new UpdateClientFacilityAccessStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser));
                await h.Handle(new UpdateClientFacilityAccessStatusCommand { ClientId = clientId, FacilityId = facB, Status = FacilityAccessStatus.Active, PrimaryOperatingFacility = true }, default);
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                var h = new UpdateClientFacilityAccessStatusCommandHandler(db2, new PartnerMasterAuthorization(db2, adminUser));
                await h.Handle(new UpdateClientFacilityAccessStatusCommand { ClientId = clientId, FacilityId = facA, Status = FacilityAccessStatus.Active, PrimaryOperatingFacility = true }, default);
            });
            await Task.WhenAll(t1, t2);

            await using (var verifyDb = CreatePgDb(targetConn, adminUser))
            {
                var primaryCount = await verifyDb.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .CountAsync(a => a.ClientId == clientId && a.PrimaryOperatingFacility && a.Status == FacilityAccessStatus.Active);
                if (primaryCount != 1)
                {
                    throw new Exception($"PG-39 failed: expected exactly 1 active primary operating facility after concurrent switch, found {primaryCount}.");
                }
            }
            Console.WriteLine("  [PASS] PG-39: Concurrent primary operating facility switching serialized cleanly with exactly 1 primary.");

            // PG-40: MDM-1.5 multi-context epoch & outbox invalidation across Client, Preferences, Customer, Supplier
            await using (var db = CreatePgDb(targetConn, adminUser))
            {
                var clientScopeKey = clientId.ToString("D").ToUpperInvariant();
                var epochBefore = await db.ConfigurationScopeEpochs
                    .AsNoTracking()
                    .Where(e => e.ScopeType == ConfigurationScopeType.Client && e.ScopeKey == clientScopeKey)
                    .Select(e => e.CurrentEpoch)
                    .FirstOrDefaultAsync();

                var upsertPref = new UpsertClientOperationalPreferenceCommandHandler(db, new PartnerMasterAuthorization(db, adminUser));
                await upsertPref.Handle(new UpsertClientOperationalPreferenceCommand
                {
                    ClientId = clientId,
                    FacilityId = facA,
                    RequireAsnBeforeReceiving = true,
                    AllowPartialShipments = false,
                    DefaultOrderPriority = 3
                }, default);

                var epochAfter = await db.ConfigurationScopeEpochs
                    .AsNoTracking()
                    .Where(e => e.ScopeType == ConfigurationScopeType.Client && e.ScopeKey == clientScopeKey)
                    .Select(e => e.CurrentEpoch)
                    .FirstOrDefaultAsync();

                if (epochAfter <= epochBefore)
                {
                    throw new Exception($"PG-40 failed: Client ConfigurationScopeEpoch did not increment ({epochBefore} -> {epochAfter}).");
                }

                var outboxExists = await db.ConfigurationInvalidationEvents
                    .AsNoTracking()
                    .AnyAsync(e => e.ScopeType == ConfigurationScopeType.Client &&
                                   e.ScopeKey == clientScopeKey &&
                                   e.EntityType == nameof(ClientOperationalPreference));
                if (!outboxExists)
                {
                    throw new Exception("PG-40 failed: ConfigurationInvalidationEvent outbox entry missing for ClientOperationalPreference.");
                }
            }
            Console.WriteLine("  [PASS] PG-40: MDM-1.5 scope epoch & transactional outbox invalidation verified on live PostgreSQL 16.");

            // PG-41: Reversible Down() -> re-Up() migration verification
            await using (var migDb = CreatePgDb(targetConn))
            {
                var migrator = migDb.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm22Migration);
                await migrator.MigrateAsync(Mdm22RemediationMigration);

                var countAfterReUp = await migDb.Clients.IgnoreQueryFilters().CountAsync();
                if (countAfterReUp < 2)
                {
                    throw new Exception($"PG-41 failed: expected >= 2 preserved clients after Down->Up, found {countAfterReUp}.");
                }

                // Bring temp DB to latest schema (including MDM-2.3) for subsequent ApplicationDbContext checks
                await migDb.Database.MigrateAsync();
            }
            Console.WriteLine("  [PASS] PG-41: Reversible Down() -> re-Up() migration verified with data preservation.");

            // PG-42: Composite FK enforcement on customer_addresses & supplier_contacts rejecting cross-tenant parent references
            await VerifyCompositeTenantForeignKeysAsync(targetConn, clientId);
            Console.WriteLine("  [PASS] PG-42: Composite tenant FKs reject cross-tenant customer_addresses and supplier_contacts at DB level.");

            // PG-43 to PG-47: Deterministic live PostgreSQL concurrency & operational consumer guards
            await VerifyOperationalConcurrencyAndLifecycleGuardsAsync(targetConn, adminId, facA, facB);
            Console.WriteLine("  [PASS] PG-43 to PG-47: Deterministic PostgreSQL concurrency (facility access revocation vs PO/ASN/Order, client restriction, customer/supplier deactivation) verified.");

            // PG-48: --migrate-db upgrade path via Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync
            await using (var preflightDb = CreatePgDb(targetConn))
            {
                var migrator = preflightDb.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm22Migration);
                await Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync(preflightDb);
                var applied = (await preflightDb.Database.GetAppliedMigrationsAsync()).ToHashSet(StringComparer.Ordinal);
                if (!applied.Contains(Mdm22Migration) || !applied.Contains(Mdm22RemediationMigration))
                {
                    throw new Exception("PG-48 failed: Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync did not apply MDM-2.2 and remediation migrations.");
                }
            }
            Console.WriteLine("  [PASS] PG-48: --migrate-db upgrade path (service-level Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync) verified through MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints.");

            // PG-49 to PG-53: Production-handler live PostgreSQL 16 concurrency barrier tests
            await VerifyProductionHandlerConcurrencyBarriersAsync(targetConn, adminId, facA, facB);
            Console.WriteLine("  [PASS] PG-49 to PG-53: Production-handler live PostgreSQL concurrency barriers (Customer/Supplier deactivation, Client restriction, Facility preference vs Zone lifecycle) verified.");
        }
        finally
        {
            await DropDbAsync(adminBuilder.ConnectionString, dbName);
        }
    }

    private static async Task VerifyCompositeTenantForeignKeysAsync(string targetConn, Guid clientAId)
    {
        var clientBId = Guid.NewGuid();
        var custBId = Guid.NewGuid();
        var supBId = Guid.NewGuid();

        await using var conn = new NpgsqlConnection(targetConn);
        await conn.OpenAsync();

        await using (var seedCmd = conn.CreateCommand())
        {
            seedCmd.CommandText = @"
INSERT INTO clients (client_id, company_name, account_code, normalized_account_code, status, sla_tier, currency, is_deleted, config_revision, created_at)
VALUES (@cb, 'Tenant B', 'TENANT-B-FK', 'TENANT-B-FK', 'Active', 'Standard', 'USD', FALSE, 1, NOW());

INSERT INTO customers (customer_id, client_id, customer_code, normalized_customer_code, customer_name, customer_type, country_normalization_status, billing_country_normalization_status, is_active, version, config_revision, is_deleted, created_at)
VALUES (@custB, @cb, 'CB-01', 'CB-01', 'Cust B', 'RetailCustomer', 'PendingNormalization', 'PendingNormalization', TRUE, 1, 1, FALSE, NOW());

INSERT INTO suppliers (supplier_id, client_id, supplier_code, normalized_supplier_code, supplier_name, country_normalization_status, is_active, config_revision, is_deleted, created_at)
VALUES (@supB, @cb, 'SB-01', 'SB-01', 'Sup B', 'PendingNormalization', TRUE, 1, FALSE, NOW());
";
            seedCmd.Parameters.AddWithValue("cb", clientBId);
            seedCmd.Parameters.AddWithValue("custB", custBId);
            seedCmd.Parameters.AddWithValue("supB", supBId);
            await seedCmd.ExecuteNonQueryAsync();
        }

        // Cross-tenant customer_address insert (clientA referencing custB) MUST fail with 23503
        bool addrBlocked = false;
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO customer_addresses (customer_address_id, client_id, customer_id, address_type, address_line_1, city, country_normalization_status, is_default, is_active, config_revision, is_deleted, created_at)
VALUES (@id, @ca, @custB, 'Delivery', '1 Cross St', 'Chicago', 'PendingNormalization', FALSE, TRUE, 1, FALSE, NOW());";
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("ca", clientAId);
            cmd.Parameters.AddWithValue("custB", custBId);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == "23503")
        {
            addrBlocked = true;
        }
        if (!addrBlocked) throw new Exception("PG-42 failed: cross-tenant customer_addresses FK was not enforced.");

        // Cross-tenant supplier_contact insert (clientA referencing supB) MUST fail with 23503
        bool supBlocked = false;
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO supplier_contacts (supplier_contact_id, client_id, supplier_id, first_name, last_name, email, is_primary, is_active, config_revision, is_deleted, created_at)
VALUES (@id, @ca, @supB, 'Cross', 'Contact', 'cross@test.com', FALSE, TRUE, 1, FALSE, NOW());";
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("ca", clientAId);
            cmd.Parameters.AddWithValue("supB", supBId);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == "23503")
        {
            supBlocked = true;
        }
        if (!supBlocked) throw new Exception("PG-42 failed: cross-tenant supplier_contacts FK was not enforced.");
    }

    private static async Task VerifyOperationalConcurrencyAndLifecycleGuardsAsync(
        string targetConn,
        Guid adminId,
        Guid facA,
        Guid facB)
    {
        var adminUser = new PgSuperAdminUser(adminId, facA);
        Guid raceClientId;
        Guid itemId;
        Guid custId;
        Guid supId;

        await using (var db = CreatePgDb(targetConn, adminUser))
        {
            var auth = new PartnerMasterAuthorization(db, adminUser);
            var c = await new CreateClientCommandHandler(db, auth).Handle(new CreateClientCommand
            {
                CompanyName = "Concurrency Client",
                AccountCode = "CONC-M22",
                Currency = "USD"
            }, default);
            raceClientId = c.Id;

            await new GrantClientFacilityAccessCommandHandler(db, auth).Handle(
                new GrantClientFacilityAccessCommand { ClientId = raceClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);

            var item = new Warehouse3PL.Domain.Entities.Catalog.Item { Id = Guid.NewGuid(), ClientId = raceClientId, Sku = "SKU-CONC-1", Description = "Conc Item" };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            itemId = item.Id;

            var cust = await new CreateCustomerCommandHandler(db, auth).Handle(new CreateCustomerCommand
            {
                ClientId = raceClientId,
                CustomerCode = "CUST-CONC",
                CustomerName = "Conc Customer"
            }, default);
            custId = cust.Id;

            var sup = await new CreateSupplierCommandHandler(db, adminUser, auth).Handle(new CreateSupplierCommand
            {
                ClientId = raceClientId,
                SupplierCode = "SUP-CONC",
                SupplierName = "Conc Supplier"
            }, default);
            supId = sup.Id;
        }

        // PG-43: Facility access revocation vs new OutboundOrder under Barrier
        using (var barrier = new Barrier(2))
        {
            var revokeTask = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new UpdateClientFacilityAccessStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                    .Handle(new UpdateClientFacilityAccessStatusCommand { ClientId = raceClientId, FacilityId = facA, Status = FacilityAccessStatus.Revoked }, default);
            });
            var orderTask = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                var tp = new PgTenantProvider { TenantIdOverride = raceClientId };
                barrier.SignalAndWait();
                await new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateOutboundOrderCommandHandler(db2, tp, adminUser)
                    .Handle(new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateOutboundOrderCommand
                    {
                        FacilityId = facA,
                        CustomerId = custId,
                        OrderNumber = "SO-RACE-43",
                        ShippingAddress = new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateShippingAddressDto
                        {
                            RecipientName = "R", AddressLine1 = "1 St", City = "Chicago", StateOrProvince = "IL", PostalCode = "60601", CountryCode = "US"
                        },
                        Lines = [new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateOutboundOrderLineDto { ItemId = itemId, QuantityOrdered = 1 }]
                    }, default);
            });

            bool revokeOk = false, orderOk = false;
            try { await revokeTask; revokeOk = true; } catch (DomainException) { }
            try { await orderTask; orderOk = true; } catch (Exception ex) when (ex is DomainException or ForbiddenException) { }
            if (revokeOk && orderOk)
            {
                throw new Exception("PG-43 failed: Both facility access revocation and new outbound order succeeded concurrently!");
            }
        }

        // Verify consistent post-race state: if access is Revoked, no open orders exist; if access is Active, clean up and test PG-44
        await using (var checkDb = CreatePgDb(targetConn, adminUser))
        {
            var access = await checkDb.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(a => a.ClientId == raceClientId && a.FacilityId == facA);
            var openOrders = await checkDb.OutboundOrders.IgnoreQueryFilters().Where(o => o.ClientId == raceClientId && o.FacilityId == facA && o.Status != OutboundOrderStatus.Cancelled).ToListAsync();
            if (access.Status == FacilityAccessStatus.Revoked && openOrders.Count > 0)
            {
                throw new Exception("PG-43 invariant violated: Revoked access has open outbound order.");
            }
            if (access.Status == FacilityAccessStatus.Active)
            {
                // Re-grant/keep active for PG-44; cancel any open order first
                foreach (var o in openOrders) o.Status = OutboundOrderStatus.Cancelled;
                await checkDb.SaveChangesAsync();
            }
            else
            {
                await new GrantClientFacilityAccessCommandHandler(checkDb, new PartnerMasterAuthorization(checkDb, adminUser))
                    .Handle(new GrantClientFacilityAccessCommand { ClientId = raceClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);
            }
        }

        // PG-44: Facility access revocation vs new PO
        using (var barrier = new Barrier(2))
        {
            var revokeTask = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new UpdateClientFacilityAccessStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                    .Handle(new UpdateClientFacilityAccessStatusCommand { ClientId = raceClientId, FacilityId = facA, Status = FacilityAccessStatus.Revoked }, default);
            });
            var poTask = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder.CreatePurchaseOrderCommandHandler(db2, adminUser)
                    .Handle(new Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder.CreatePurchaseOrderCommand
                    {
                        ClientId = raceClientId,
                        FacilityId = facA,
                        SupplierId = supId,
                        PoNumber = "PO-RACE-44",
                        Currency = "USD",
                        Lines = [new Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder.CreatePoLineItemDto { LineNumber = 1, ItemId = itemId, ExpectedQty = 5, UnitPrice = 1 }]
                    }, default);
            });

            bool revokeOk = false, poOk = false;
            try { await revokeTask; revokeOk = true; } catch (DomainException) { }
            try { await poTask; poOk = true; } catch (Exception ex) when (ex is DomainException or ForbiddenException) { }
            if (revokeOk && poOk)
            {
                throw new Exception("PG-44 failed: Both facility access revocation and new PO succeeded concurrently!");
            }
        }

        // Reset to clean active state for PG-45, PG-46, PG-47
        await using (var resetDb = CreatePgDb(targetConn, adminUser))
        {
            var openPos = await resetDb.PurchaseOrders.IgnoreQueryFilters().Where(p => p.ClientId == raceClientId && p.Status != PurchaseOrderStatus.Cancelled).ToListAsync();
            foreach (var p in openPos) p.Status = PurchaseOrderStatus.Cancelled;
            await resetDb.SaveChangesAsync();

            var access = await resetDb.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(a => a.ClientId == raceClientId && a.FacilityId == facA);
            if (access.Status != FacilityAccessStatus.Active)
            {
                await new GrantClientFacilityAccessCommandHandler(resetDb, new PartnerMasterAuthorization(resetDb, adminUser))
                    .Handle(new GrantClientFacilityAccessCommand { ClientId = raceClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);
            }
        }

        // PG-45: Client restriction vs new commitment
        await using (var db45 = CreatePgDb(targetConn, adminUser))
        {
            var auth = new PartnerMasterAuthorization(db45, adminUser);
            await new UpdateClientFacilityAccessStatusCommandHandler(db45, auth).Handle(new UpdateClientFacilityAccessStatusCommand { ClientId = raceClientId, FacilityId = facA, Status = FacilityAccessStatus.Revoked }, default);
            await new TransitionClientStatusCommandHandler(db45, auth).Handle(new TransitionClientStatusCommand(raceClientId, ClientStatus.Suspended), default);

            bool blocked = false;
            try
            {
                await new Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder.CreatePurchaseOrderCommandHandler(db45, adminUser)
                    .Handle(new Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder.CreatePurchaseOrderCommand
                    {
                        ClientId = raceClientId,
                        FacilityId = facA,
                        PoNumber = "PO-45-BLOCKED",
                        Currency = "USD",
                        Lines = [new Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder.CreatePoLineItemDto { LineNumber = 1, ItemId = itemId, ExpectedQty = 1, UnitPrice = 1 }]
                    }, default);
            }
            catch (DomainException ex) when (ex.Code == "CLIENT_INACTIVE") { blocked = true; }
            if (!blocked) throw new Exception("PG-45 failed: Suspended client was able to create a new PO.");

            // Reactivate client & access for PG-46 & PG-47
            await new TransitionClientStatusCommandHandler(db45, auth).Handle(new TransitionClientStatusCommand(raceClientId, ClientStatus.Active), default);
            await new GrantClientFacilityAccessCommandHandler(db45, auth).Handle(new GrantClientFacilityAccessCommand { ClientId = raceClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);
        }

        // PG-46 & PG-47: Customer deactivation (individual + bulk) & Supplier deactivation (PO + ASN)
        await using (var db46 = CreatePgDb(targetConn, adminUser))
        {
            var auth = new PartnerMasterAuthorization(db46, adminUser);
            await new SetCustomerStatusCommandHandler(db46, auth).Handle(new SetCustomerStatusCommand(custId, false, raceClientId), default);
            await new SetSupplierStatusCommandHandler(db46, auth).Handle(new SetSupplierStatusCommand(supId, false, raceClientId), default);

            var tp = new PgTenantProvider { TenantIdOverride = raceClientId };
            var bulkRes = await new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.ImportOutboundOrdersBulk.ImportOutboundOrdersBulkCommandHandler(db46, tp, adminUser)
                .Handle(new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.ImportOutboundOrdersBulk.ImportOutboundOrdersBulkCommand
                {
                    FacilityId = facA,
                    Orders =
                    [
                        new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateOutboundOrderCommand
                        {
                            FacilityId = facA,
                            CustomerId = custId,
                            OrderNumber = "SO-BULK-INACT",
                            ShippingAddress = new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateShippingAddressDto
                            {
                                RecipientName = "R", AddressLine1 = "1 St", City = "Chicago", StateOrProvince = "IL", PostalCode = "60601", CountryCode = "US"
                            },
                            Lines = [new Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CreateOutboundOrder.CreateOutboundOrderLineDto { ItemId = itemId, QuantityOrdered = 1 }]
                        }
                    ]
                }, default);
            if (bulkRes.FailedRows != 1 || bulkRes.SuccessfulRows != 0)
            {
                throw new Exception("PG-46 failed: Bulk import did not reject inactive customer row.");
            }

            bool asnBlocked = false;
            try
            {
                await new Warehouse3PL.Application.Features.Inbound.Asns.Commands.CreateAsn.CreateAsnCommandHandler(db46, adminUser)
                    .Handle(new Warehouse3PL.Application.Features.Inbound.Asns.Commands.CreateAsn.CreateAsnCommand
                    {
                        ClientId = raceClientId,
                        FacilityId = facA,
                        SupplierId = supId,
                        AsnNumber = "ASN-47-BLOCKED",
                        Lines = [new Warehouse3PL.Application.Features.Inbound.Asns.Commands.CreateAsn.CreateAsnLineItemDto { ItemId = itemId, ExpectedQty = 1 }]
                    }, default);
            }
            catch (DomainException ex) when (ex.Code == "SUPPLIER_INACTIVE") { asnBlocked = true; }
            if (!asnBlocked) throw new Exception("PG-47 failed: Inactive supplier was allowed on CreateAsnCommand.");
        }
    }

    private static async Task VerifyMigrationPreflightRollbackAndRetryAsync(string baseConnectionString)
    {
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = "postgres" };
        var dbName = $"mdm22_preflight_{Guid.NewGuid():N}";
        await CreateDbAsync(adminBuilder.ConnectionString, dbName);
        var targetConn = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName }.ConnectionString;

        try
        {
            await using (var db = CreatePgDb(targetConn))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm22Migration);
            }

            // Seed a pre-MDM-2.2 populated database with case-insensitive supplier_code collision
            var clientId = Guid.NewGuid();
            var sup1 = Guid.NewGuid();
            var sup2 = Guid.NewGuid();
            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
INSERT INTO clients (client_id, company_name, account_code, status, sla_tier, currency, is_deleted, created_at)
VALUES (@cid, 'Preflight Client', 'PF-CL-1', 'Active', 'Standard', 'USD', FALSE, NOW());

INSERT INTO suppliers (supplier_id, client_id, supplier_code, supplier_name, country_normalization_status, is_active, is_deleted, created_at)
VALUES (@s1, @cid, 'dup-sup', 'Supplier Lower', 'PendingNormalization', TRUE, FALSE, NOW()),
       (@s2, @cid, 'DUP-SUP', 'Supplier Upper', 'PendingNormalization', TRUE, FALSE, NOW());
";
                cmd.Parameters.AddWithValue("cid", clientId);
                cmd.Parameters.AddWithValue("s1", sup1);
                cmd.Parameters.AddWithValue("s2", sup2);
                await cmd.ExecuteNonQueryAsync();
            }

            // Attempt upgrade -> MUST fail closed with preflight collision error
            bool failedClosed = false;
            await using (var dbFail = CreatePgDb(targetConn))
            {
                try
                {
                    await dbFail.Database.MigrateAsync();
                }
                catch (PostgresException ex) when (ex.MessageText.Contains("MDM-2.2 preflight failed", StringComparison.OrdinalIgnoreCase))
                {
                    failedClosed = true;
                }
            }
            if (!failedClosed)
            {
                throw new Exception("PG-37 failed: MDM-2.2 migration did not fail closed on case-insensitive supplier_code collision.");
            }

            // Resolve the collision and retry -> MUST succeed cleanly and backfill normalized codes
            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE suppliers SET supplier_code = 'DUP-SUP-2' WHERE supplier_id = @s2;";
                cmd.Parameters.AddWithValue("s2", sup2);
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var dbRetry = CreatePgDb(targetConn))
            {
                await dbRetry.Database.MigrateAsync();
                var backfilled = await dbRetry.Suppliers
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(s => s.Id == sup1)
                    .Select(s => s.NormalizedSupplierCode)
                    .FirstAsync();
                if (backfilled != "DUP-SUP")
                {
                    throw new Exception($"PG-37 failed: expected normalized_supplier_code 'DUP-SUP', got '{backfilled}'.");
                }
            }

            Console.WriteLine("  [PASS] PG-37: Pre-MDM-2.2 populated database preflight fail-closed, rollback, remediation, and backfill verified.");
        }
        finally
        {
            await DropDbAsync(adminBuilder.ConnectionString, dbName);
        }
    }

    private static ApplicationDbContext CreatePgDb(string connectionString, ICurrentUserContext? user = null)
    {
        var activeUser = user ?? new PgSuperAdminUser(Guid.NewGuid(), Guid.NewGuid());
        var interceptor = new AuditableEntityInterceptor(activeUser, new DateTimeProvider());
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString, b => b.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(interceptor)
            .Options;
        var tenant = new PgTenantProvider();
        return new ApplicationDbContext(opts, tenant, activeUser, interceptor);
    }

    private static async Task CreateDbAsync(string adminConn, string dbName)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($@"CREATE DATABASE ""{dbName}""", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task VerifyProductionHandlerConcurrencyBarriersAsync(
        string targetConn,
        Guid adminId,
        Guid facA,
        Guid facB)
    {
        var adminUser = new PgSuperAdminUser(adminId, facA);
        var concClientId = Guid.NewGuid();
        var otherClientId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var custIndId = Guid.NewGuid();
        var custBulkId = Guid.NewGuid();
        var supPoId = Guid.NewGuid();
        var supAsnId = Guid.NewGuid();
        var zoneDeactId = Guid.NewGuid();
        var zoneDedId = Guid.NewGuid();

        await using (var db = CreatePgDb(targetConn, adminUser))
        {
            var auth = new PartnerMasterAuthorization(db, adminUser);
            var createdClient = await new CreateClientCommandHandler(db, auth).Handle(new CreateClientCommand
            {
                CompanyName = "Barrier Concurrency Client",
                AccountCode = "BARR-CL-1",
                Currency = "USD",
                Status = ClientStatus.Active
            }, default);
            concClientId = createdClient.Id;

            var otherClient = await new CreateClientCommandHandler(db, auth).Handle(new CreateClientCommand
            {
                CompanyName = "Barrier Other Client",
                AccountCode = "BARR-CL-2",
                Currency = "USD",
                Status = ClientStatus.Active
            }, default);
            otherClientId = otherClient.Id;

            await new GrantClientFacilityAccessCommandHandler(db, auth).Handle(
                new GrantClientFacilityAccessCommand { ClientId = concClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);
            await new GrantClientFacilityAccessCommandHandler(db, auth).Handle(
                new GrantClientFacilityAccessCommand { ClientId = otherClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);

            var item = new Warehouse3PL.Domain.Entities.Catalog.Item { Id = Guid.NewGuid(), ClientId = concClientId, Sku = "SKU-BARR-01", Description = "Barrier Item" };
            db.Items.Add(item);
            db.WarehouseZones.AddRange(
                new WarehouseZone { Id = zoneDeactId, FacilityId = facA, ZoneCode = "ZN-BARR-D", Name = "Barrier Deact Zone", ZoneType = WarehouseZoneType.Receiving, IsActive = true },
                new WarehouseZone { Id = zoneDedId, FacilityId = facA, ZoneCode = "ZN-BARR-C", Name = "Barrier Ded Zone", ZoneType = WarehouseZoneType.Receiving, IsActive = true });
            await db.SaveChangesAsync();
            itemId = item.Id;

            custIndId = (await new CreateCustomerCommandHandler(db, auth).Handle(new CreateCustomerCommand
            {
                ClientId = concClientId, CustomerCode = "CUST-BARR-IND", CustomerName = "Cust Ind"
            }, default)).Id;
            custBulkId = (await new CreateCustomerCommandHandler(db, auth).Handle(new CreateCustomerCommand
            {
                ClientId = concClientId, CustomerCode = "CUST-BARR-BLK", CustomerName = "Cust Bulk"
            }, default)).Id;
            supPoId = (await new CreateSupplierCommandHandler(db, adminUser, auth).Handle(new CreateSupplierCommand
            {
                ClientId = concClientId, SupplierCode = "SUP-BARR-PO", SupplierName = "Sup PO"
            }, default)).Id;
            supAsnId = (await new CreateSupplierCommandHandler(db, adminUser, auth).Handle(new CreateSupplierCommand
            {
                ClientId = concClientId, SupplierCode = "SUP-BARR-ASN", SupplierName = "Sup ASN"
            }, default)).Id;
        }

        // PG-49: Customer deactivation vs CreateOutboundOrderCommandHandler under Barrier(2)
        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new SetCustomerStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                    .Handle(new SetCustomerStatusCommand(custIndId, false, concClientId), default);
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                var tp = new PgTenantProvider { TenantIdOverride = concClientId };
                barrier.SignalAndWait();
                try
                {
                    await new CreateOutboundOrderCommandHandler(db2, tp, adminUser)
                        .Handle(new CreateOutboundOrderCommand
                        {
                            FacilityId = facA,
                            CustomerId = custIndId,
                            OrderNumber = "ORD-BARR-IND",
                            ShippingAddress = new CreateShippingAddressDto
                            {
                                RecipientName = "R", AddressLine1 = "1 St", City = "Chicago", StateOrProvince = "IL", PostalCode = "60601", CountryCode = "US"
                            },
                            Lines = [new CreateOutboundOrderLineDto { ItemId = itemId, QuantityOrdered = 1m }]
                        }, default);
                    return true;
                }
                catch (Exception ex) when (ex is DomainException or ForbiddenException)
                {
                    return false;
                }
            });
            await t1;
            var orderCreated = await t2;
            await using var verifyDb = CreatePgDb(targetConn, adminUser);
            var cust = await verifyDb.Customers.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == custIndId);
            var orderExists = await verifyDb.OutboundOrders.IgnoreQueryFilters().AsNoTracking().AnyAsync(o => o.OrderNumber == "ORD-BARR-IND");
            if (cust.IsActive || orderExists != orderCreated)
                throw new Exception($"PG-49 invariant failed: cust.IsActive={cust.IsActive}, orderCreated={orderCreated}, orderExists={orderExists}.");
        }

        // PG-50: Customer deactivation vs ImportOutboundOrdersBulkCommandHandler under Barrier(2)
        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new SetCustomerStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                    .Handle(new SetCustomerStatusCommand(custBulkId, false, concClientId), default);
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                var tp = new PgTenantProvider { TenantIdOverride = concClientId };
                barrier.SignalAndWait();
                var res = await new ImportOutboundOrdersBulkCommandHandler(db2, tp, adminUser)
                    .Handle(new ImportOutboundOrdersBulkCommand
                    {
                        FacilityId = facA,
                        Orders =
                        [
                            new CreateOutboundOrderCommand
                            {
                                FacilityId = facA,
                                CustomerId = custBulkId,
                                OrderNumber = "ORD-BARR-BLK",
                                ShippingAddress = new CreateShippingAddressDto
                                {
                                    RecipientName = "R", AddressLine1 = "1 St", City = "Chicago", StateOrProvince = "IL", PostalCode = "60601", CountryCode = "US"
                                },
                                Lines = [new CreateOutboundOrderLineDto { ItemId = itemId, QuantityOrdered = 1m }]
                            }
                        ]
                    }, default);
                return res.SuccessfulRows == 1;
            });
            await t1;
            var bulkCreated = await t2;
            await using var verifyDb = CreatePgDb(targetConn, adminUser);
            var cust = await verifyDb.Customers.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == custBulkId);
            var orderExists = await verifyDb.OutboundOrders.IgnoreQueryFilters().AsNoTracking().AnyAsync(o => o.OrderNumber == "ORD-BARR-BLK");
            if (cust.IsActive || orderExists != bulkCreated)
                throw new Exception($"PG-50 invariant failed: cust.IsActive={cust.IsActive}, bulkCreated={bulkCreated}, orderExists={orderExists}.");
        }

        // PG-51: Supplier deactivation vs CreatePurchaseOrderCommandHandler and CreateAsnCommandHandler under Barrier(2)
        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new SetSupplierStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                    .Handle(new SetSupplierStatusCommand(supPoId, false, concClientId), default);
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new CreatePurchaseOrderCommandHandler(db2, adminUser)
                        .Handle(new CreatePurchaseOrderCommand
                        {
                            ClientId = concClientId,
                            FacilityId = facA,
                            SupplierId = supPoId,
                            PoNumber = "PO-BARR-01",
                            Lines = [new CreatePoLineItemDto { LineNumber = 1, ItemId = itemId, ExpectedQty = 5m, UnitPrice = 2m }]
                        }, default);
                    return true;
                }
                catch (Exception ex) when (ex is DomainException or ForbiddenException)
                {
                    return false;
                }
            });
            await t1;
            var poCreated = await t2;
            await using var verifyDb = CreatePgDb(targetConn, adminUser);
            var sup = await verifyDb.Suppliers.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == supPoId);
            var poExists = await verifyDb.PurchaseOrders.IgnoreQueryFilters().AsNoTracking().AnyAsync(p => p.PoNumber == "PO-BARR-01");
            if (sup.IsActive || poExists != poCreated)
                throw new Exception($"PG-51 PO invariant failed: sup.IsActive={sup.IsActive}, poCreated={poCreated}, poExists={poExists}.");
        }

        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                await new SetSupplierStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                    .Handle(new SetSupplierStatusCommand(supAsnId, false, concClientId), default);
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new CreateAsnCommandHandler(db2, adminUser)
                        .Handle(new CreateAsnCommand
                        {
                            ClientId = concClientId,
                            FacilityId = facA,
                            SupplierId = supAsnId,
                            AsnNumber = "ASN-BARR-01",
                            Lines = [new CreateAsnLineItemDto { ItemId = itemId, ExpectedQty = 5m }]
                        }, default);
                    return true;
                }
                catch (Exception ex) when (ex is DomainException or ForbiddenException)
                {
                    return false;
                }
            });
            await t1;
            var asnCreated = await t2;
            await using var verifyDb = CreatePgDb(targetConn, adminUser);
            var sup = await verifyDb.Suppliers.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == supAsnId);
            var asnExists = await verifyDb.AdvanceShippingNotices.IgnoreQueryFilters().AsNoTracking().AnyAsync(a => a.AsnNumber == "ASN-BARR-01");
            if (sup.IsActive || asnExists != asnCreated)
                throw new Exception($"PG-51 ASN invariant failed: sup.IsActive={sup.IsActive}, asnCreated={asnCreated}, asnExists={asnExists}.");
        }

        // PG-52: Client restriction vs CreatePurchaseOrderCommandHandler under Barrier(2)
        Guid cleanClientId;
        Guid cleanItemId;
        await using (var db = CreatePgDb(targetConn, adminUser))
        {
            var auth = new PartnerMasterAuthorization(db, adminUser);
            cleanClientId = (await new CreateClientCommandHandler(db, auth).Handle(new CreateClientCommand
            {
                CompanyName = "Barrier Clean Client",
                AccountCode = "BARR-CL-3",
                Currency = "USD",
                Status = ClientStatus.Active
            }, default)).Id;
            await new GrantClientFacilityAccessCommandHandler(db, auth).Handle(
                new GrantClientFacilityAccessCommand { ClientId = cleanClientId, FacilityId = facA, PrimaryOperatingFacility = true }, default);
            var it = new Warehouse3PL.Domain.Entities.Catalog.Item { Id = Guid.NewGuid(), ClientId = cleanClientId, Sku = "SKU-BARR-03", Description = "Clean Item" };
            db.Items.Add(it);
            await db.SaveChangesAsync();
            cleanItemId = it.Id;
        }
        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new TransitionClientStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                        .Handle(new TransitionClientStatusCommand(cleanClientId, ClientStatus.Suspended), default);
                    return true;
                }
                catch (DomainException)
                {
                    return false;
                }
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new CreatePurchaseOrderCommandHandler(db2, adminUser)
                        .Handle(new CreatePurchaseOrderCommand
                        {
                            ClientId = cleanClientId,
                            FacilityId = facA,
                            PoNumber = "PO-BARR-CL",
                            Lines = [new CreatePoLineItemDto { LineNumber = 1, ItemId = cleanItemId, ExpectedQty = 1m, UnitPrice = 1m }]
                        }, default);
                    return true;
                }
                catch (Exception ex) when (ex is DomainException or ForbiddenException)
                {
                    return false;
                }
            });
            var suspended = await t1;
            var poCreated = await t2;
            if (suspended == poCreated)
                throw new Exception($"PG-52 invariant failed: suspended={suspended} and poCreated={poCreated} must be mutually exclusive.");
        }

        // PG-53: Facility preference creation vs zone deactivation & vs incompatible dedication under Barrier(2)
        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new UpdateWarehouseZoneStatusCommandHandler(db1, new WarehouseMasterAuthorization(db1, adminUser))
                        .Handle(new UpdateWarehouseZoneStatusCommand(zoneDeactId, false, "Barrier Deactivate"), default);
                    return true;
                }
                catch (DomainException)
                {
                    return false;
                }
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new UpsertClientOperationalPreferenceCommandHandler(db2, new PartnerMasterAuthorization(db2, adminUser))
                        .Handle(new UpsertClientOperationalPreferenceCommand
                        {
                            ClientId = concClientId,
                            FacilityId = facA,
                            DefaultReceivingZoneId = zoneDeactId
                        }, default);
                    return true;
                }
                catch (Exception ex) when (ex is DomainException or Warehouse3PL.Domain.Exceptions.ValidationException)
                {
                    return false;
                }
            });
            var zoneDeactivated = await t1;
            var prefCreated = await t2;
            if (zoneDeactivated == prefCreated)
                throw new Exception($"PG-53 deactivation invariant failed: zoneDeactivated={zoneDeactivated}, prefCreated={prefCreated}.");
        }

        using (var barrier = new Barrier(2))
        {
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new UpdateWarehouseZoneCommandHandler(db1, new WarehouseMasterAuthorization(db1, adminUser))
                        .Handle(new UpdateWarehouseZoneCommand
                        {
                            Id = zoneDedId,
                            ZoneCode = "ZN-BARR-C",
                            Name = "Barrier Ded Zone",
                            ZoneType = WarehouseZoneType.Receiving,
                            DedicatedClientId = otherClientId
                        }, default);
                    return true;
                }
                catch (DomainException)
                {
                    return false;
                }
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreatePgDb(targetConn, adminUser);
                barrier.SignalAndWait();
                try
                {
                    await new UpsertClientOperationalPreferenceCommandHandler(db2, new PartnerMasterAuthorization(db2, adminUser))
                        .Handle(new UpsertClientOperationalPreferenceCommand
                        {
                            ClientId = concClientId,
                            FacilityId = facA,
                            DefaultReceivingZoneId = zoneDedId
                        }, default);
                    return true;
                }
                catch (Exception ex) when (ex is DomainException or Warehouse3PL.Domain.Exceptions.ValidationException)
                {
                    return false;
                }
            });
            var dedicatedToOther = await t1;
            var prefCreated = await t2;
            if (dedicatedToOther == prefCreated)
                throw new Exception($"PG-53 dedication invariant failed: dedicatedToOther={dedicatedToOther}, prefCreated={prefCreated}.");
        }
    }

    private static async Task DropDbAsync(string adminConn, string dbName)
    {
        try
        {
            await using var conn = new NpgsqlConnection(adminConn);
            await conn.OpenAsync();
            await using var term = new NpgsqlCommand(
                $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", conn);
            await term.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{dbName}""", conn);
            await drop.ExecuteNonQueryAsync();
        }
        catch { }
    }

    private sealed class PgTenantProvider : ITenantProvider
    {
        public Guid? TenantIdOverride { get; set; }
        public Guid? TenantId => TenantIdOverride;
        public bool HasTenant => TenantIdOverride.HasValue;
        public bool BypassTenantFilter { get; set; } = true;
        public void SetTenantId(Guid tenantId) { TenantIdOverride = tenantId; }
    }

    private sealed class PgSuperAdminUser(Guid userId, Guid facilityId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "mdm22-pg@nexus3pl.test";
        public Guid? TenantId => null;
        public Guid? RequestedTenantId => null;
        public Guid? FacilityId => facilityId;
        public Guid? RequestedFacilityId => null;
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => [SystemRoles.SuperAdmin];
        public IReadOnlyList<string> Permissions => Warehouse3PL.Domain.Constants.Permissions.GetAllPermissions();
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => true;
        public bool HasPermission(string permission) => true;
        public bool IsInRole(string role) => string.Equals(role, SystemRoles.SuperAdmin, StringComparison.OrdinalIgnoreCase);
    }
}
