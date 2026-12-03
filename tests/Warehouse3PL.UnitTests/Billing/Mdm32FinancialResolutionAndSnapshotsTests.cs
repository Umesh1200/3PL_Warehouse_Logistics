using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.TaxMasters;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.Infrastructure.Services.Billing;
using Warehouse3PL.Infrastructure.Services.Reference;
using Xunit;

namespace Warehouse3PL.UnitTests.Billing;

public sealed class Mdm32FinancialResolutionAndSnapshotsTests
{
    [Fact]
    public async Task Resolver_EnforcesPrecedenceBoundariesExemptionsAndRejectsInvalidConfig()
    {
        var dbName = $"mdm32-res-{Guid.NewGuid():N}";
        var services = BuildServices(dbName, new NoopCacheService());
        await using var sp = services.BuildServiceProvider();

        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);

        Guid facKtmId, facOrdId, npLeId, usLeId, clientTaxableId, clientExemptId, clientExpiredExemptId;
        Guid npJurId, usJurId;

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CountryProfiles.AddRange(
                CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4),
                CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1));
            db.Currencies.AddRange(
                new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true },
                new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });

            var npLe = LegalEntity.Create("LE-NP", "Himalayan 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Rd", null, "Kathmandu", "Bagmati", "44600", true, null, "NPR");
            var usLe = LegalEntity.Create("LE-US", "Nexus 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main", null, "Chicago", "IL", "60601", false, null, "USD");
            db.LegalEntities.AddRange(npLe, usLe);
            npLeId = npLe.Id;
            usLeId = usLe.Id;

            var facKtm = new Facility { FacilityCode = "FAC-KTM", Name = "KTM Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = npLe.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            var facOrd = new Facility { FacilityCode = "FAC-ORD", Name = "ORD Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = usLe.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.AddRange(facKtm, facOrd);
            facKtmId = facKtm.Id;
            facOrdId = facOrd.Id;

            var c1 = new Client { AccountCode = "CLI-TAX", NormalizedAccountCode = "CLI-TAX", CompanyName = "Taxable Client", Currency = "NPR", Status = ClientStatus.Active };
            var c2 = new Client { AccountCode = "CLI-EXM", NormalizedAccountCode = "CLI-EXM", CompanyName = "Exempt Client", Currency = "NPR", Status = ClientStatus.Active };
            var c3 = new Client { AccountCode = "CLI-EXP", NormalizedAccountCode = "CLI-EXP", CompanyName = "Expired Exempt Client", Currency = "NPR", Status = ClientStatus.Active };
            db.Clients.AddRange(c1, c2, c3);
            clientTaxableId = c1.Id;
            clientExemptId = c2.Id;
            clientExpiredExemptId = c3.Id;

            var npJur = TaxJurisdiction.Create("NP-NAT", "Nepal National", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            var usJur = TaxJurisdiction.Create("US-FED", "US Federal/State", "US", null, TaxJurisdictionLevel.National, "IRS", "USD");
            db.TaxJurisdictions.AddRange(npJur, usJur);
            npJurId = npJur.Id;
            usJurId = usJur.Id;

            // Synthetic 4-tier rules for NP (no hardcoded statutory assumptions)
            db.TaxRateRules.AddRange(
                TaxRateRule.Create(npJur.Id, null, "NP-GEN", "General Rule", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 10.0m, null, t1, t2, "Ref-1"),
                TaxRateRule.Create(npJur.Id, null, "NP-GEN-STR", "General Storage", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 11.5m, "STORAGE", t1, t2, "Ref-2"),
                TaxRateRule.Create(npJur.Id, npLe.Id, "NP-LE-GEN", "LE General", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 12.25m, null, t1, t2, "Ref-3"),
                TaxRateRule.Create(npJur.Id, npLe.Id, "NP-LE-STR", "LE Storage", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 14.0m, "STORAGE", t1, t2, "Ref-4"),
                TaxRateRule.Create(npJur.Id, npLe.Id, "NP-LE-H2", "LE H2", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 15.5m, null, t2, null, "Ref-5"),
                TaxRateRule.Create(npJur.Id, null, "NP-EXEMPT", "Exempt 0%", TaxType.VAT, TaxExemptionStatus.Exempt, TaxCalculationBasis.NetAmount, 0.0m, null, t1, null, "Ref-Ex"),
                TaxRateRule.Create(usJur.Id, usLe.Id, "US-STD", "US Synthetic Rate", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 7.25m, null, t1, null, "Ref-US"));

            db.ClientTaxProfiles.AddRange(
                ClientTaxProfile.Create(c1.Id, npJur.Id, "NP", TaxIdentifierType.PAN, "609998887", TaxExemptionStatus.Taxable, null, null, t1, null, true),
                ClientTaxProfile.Create(c2.Id, npJur.Id, "NP", TaxIdentifierType.PAN, null, TaxExemptionStatus.Exempt, "EX-2026-01", t2, t1, null, true),
                ClientTaxProfile.Create(c3.Id, npJur.Id, "NP", TaxIdentifierType.PAN, null, TaxExemptionStatus.Exempt, "EX-OLD", t1.AddDays(10), t1, null, true));

            var policy = CountryCompliancePolicy.CreateDraft("NP", "NP-CBMS-POL", 1, "Nepal CBMS Policy", "IRD-2082", "Notice-1", "{}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            policy.Approve(Guid.NewGuid(), t1, "Verified");
            db.CountryCompliancePolicies.Add(policy);

            await db.SaveChangesAsync();
        }

        using var evalScope = sp.CreateScope();
        var resolver = evalScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();

        // 1. Tier 4: Entity + Activity specific (14.0m) + Facility vs LegalEntity separation
        var t4 = await resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, null, null, "STORAGE", t1.AddDays(5)));
        Assert.Equal(14.0m, t4.EffectiveValue!.TaxRatePercentage);
        Assert.Equal("ENTITY_AND_ACTIVITY", t4.EffectiveValue.TaxRuleMatchTier);
        Assert.Equal(facKtmId, t4.EffectiveValue.FacilityId);
        Assert.Equal("FAC-KTM", t4.EffectiveValue.FacilityCode);
        Assert.Equal(npLeId, t4.EffectiveValue.LegalEntityId);
        Assert.Equal("LE-NP", t4.EffectiveValue.LegalCode);
        Assert.Equal("NP-CBMS-POL", t4.EffectiveValue.CompliancePolicyCode);

        // 2. Tier 3: Entity + General activity (12.25m for unmatched activity)
        var t3 = await resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, null, null, "HANDLING", t1.AddDays(5)));
        Assert.Equal(12.25m, t3.EffectiveValue!.TaxRatePercentage);
        Assert.Equal("ENTITY_GENERAL_ACTIVITY", t3.EffectiveValue.TaxRuleMatchTier);

        // 3. Effective-date boundary: exactly at t2 picks H2 (15.5m)
        var h2 = await resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, null, null, "STORAGE", t2));
        Assert.Equal(15.5m, h2.EffectiveValue!.TaxRatePercentage);

        // 4. US fixture resolution (7.25m)
        var usRes = await resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facOrdId, usLeId, usJurId, null, t1.AddDays(5)));
        Assert.Equal(7.25m, usRes.EffectiveValue!.TaxRatePercentage);
        Assert.Equal("USD", usRes.EffectiveValue.ReportingCurrencyCode);

        // 5. Valid exemption vs expired exemption rejection
        var validEx = await resolver.ResolveAsync(new FinancialResolutionRequest(clientExemptId, facKtmId, null, null, "STORAGE", t1.AddDays(5)));
        Assert.Equal(0.0m, validEx.EffectiveValue!.TaxRatePercentage);
        Assert.Equal(TaxExemptionStatus.Exempt, validEx.EffectiveValue.BuyerExemptionStatus);

        var expiredEx = await Assert.ThrowsAsync<DomainException>(() =>
            resolver.ResolveAsync(new FinancialResolutionRequest(clientExpiredExemptId, facKtmId, null, null, "STORAGE", t1.AddDays(20))));
        Assert.Equal("INVALID_TAX_EXEMPTION_CERTIFICATE", expiredEx.Code);

        // 6. Country mismatch rejection (NP LegalEntity with US TaxJurisdiction)
        var mismatch = await Assert.ThrowsAsync<DomainException>(() =>
            resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, npLeId, usJurId, null, t1.AddDays(5))));
        Assert.Equal("TAX_JURISDICTION_COUNTRY_MISMATCH", mismatch.Code);

        // 7. Missing LegalEntity rejection
        var missingLe = await Assert.ThrowsAsync<DomainException>(() =>
            resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, null, null, null, null, t1.AddDays(5))));
        Assert.Equal("MISSING_LEGAL_ENTITY", missingLe.Code);

        // 8. Inactive currency rejection
        var badCurrency = await Assert.ThrowsAsync<DomainException>(() =>
            resolver.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, null, null, null, t1.AddDays(5), "EUR")));
        Assert.Equal("INACTIVE_OR_UNKNOWN_CURRENCY", badCurrency.Code);
    }

    [Fact]
    public async Task TwoContexts_DetectsMissedRedisInvalidationViaAuthoritativeDbEpoch()
    {
        var dbName = $"mdm32-epoch-{Guid.NewGuid():N}";
        var sharedCache = new SharedStaleCacheService();
        var spA = BuildServices(dbName, sharedCache).BuildServiceProvider();
        var spB = BuildServices(dbName, sharedCache).BuildServiceProvider();

        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid facId, leId, jurId, ruleId, clientId, staffId;

        using (var seedScope = spA.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CountryProfiles.Add(CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            db.Currencies.Add(new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true });
            var le = LegalEntity.Create("LE-NP", "Himalayan 3PL", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Rd", null, "KTM", "Bagmati", "44600", true, null, "NPR");
            db.LegalEntities.Add(le);
            leId = le.Id;
            var fac = new Facility { FacilityCode = "FAC-1", Name = "F1", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.Add(fac);
            facId = fac.Id;
            var cli = new Client { AccountCode = "CLI-1", NormalizedAccountCode = "CLI-1", CompanyName = "Client 1", Currency = "NPR", Status = ClientStatus.Active };
            db.Clients.Add(cli);
            clientId = cli.Id;
            var jur = TaxJurisdiction.Create("NP-NAT", "Nepal National", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            db.TaxJurisdictions.Add(jur);
            jurId = jur.Id;
            var rule = TaxRateRule.Create(jur.Id, le.Id, "NP-RATE", "Initial Synthetic Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 11.0m, null, t1, null, "Ref");
            db.TaxRateRules.Add(rule);
            ruleId = rule.Id;

            staffId = Guid.NewGuid();
            db.Users.Add(new User { Id = staffId, Email = "admin@3pl.test", FirstName = "Admin", LastName = "User", UserType = UserType.Staff, Status = UserStatus.Active });
            var role = new Role { Id = 1, RoleName = "TaxAdmin" };
            db.Roles.Add(role);
            db.UserRoles.Add(new UserRole { UserId = staffId, RoleId = role.Id });
            db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = Permissions.Billing.ManageRates, AccessLevel = AccessLevel.Admin });
            await db.SaveChangesAsync();
        }

        // Context B warms shared cache with 11.0m
        using (var scopeB1 = spB.CreateScope())
        {
            var resB1 = await scopeB1.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>()
                .ResolveAsync(new FinancialResolutionRequest(clientId, facId, leId, jurId, null, t1.AddDays(1)));
            Assert.Equal(11.0m, resB1.EffectiveValue!.TaxRatePercentage);
        }

        // Context A updates TaxRateRule to 16.5m (increments Country epoch in DB; sharedCache NOT cleared!)
        using (var scopeA = spA.CreateScope())
        {
            var dbA = scopeA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var handler = new UpdateTaxRateRuleCommandHandler(dbA, new CompliancePlatformAuthorization(dbA, new StaleTestUser(staffId)));
            await handler.Handle(
                new UpdateTaxRateRuleCommand(ruleId, jurId, leId, "NP-RATE", "Updated Synthetic Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 16.5m, null, t1, null, "Ref", null),
                CancellationToken.None);
        }

        // Context B resolves again: authoritative DB epoch mismatch forces fresh DB read -> 16.5m
        using (var scopeB2 = spB.CreateScope())
        {
            var resB2 = await scopeB2.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>()
                .ResolveAsync(new FinancialResolutionRequest(clientId, facId, leId, jurId, null, t1.AddDays(1)));
            Assert.Equal(16.5m, resB2.EffectiveValue!.TaxRatePercentage);
            Assert.True(resB2.EffectiveValue.StaleCacheEvicted);
        }
    }

    [Fact]
    public async Task Snapshots_AreImmutableAfterMasterMutations_AndLegacyRowsRemainOperational()
    {
        var dbName = $"mdm32-snap-{Guid.NewGuid():N}";
        await using var sp = BuildServices(dbName, new NoopCacheService()).BuildServiceProvider();
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Guid staffId, leId, jurId, ruleId, clientId, facId, periodId, legacyInvoiceId, newInvoiceId;
        Guid orderLineId, shipmentId, bolId;

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CountryProfiles.Add(CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            db.Currencies.Add(new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true });
            var le = LegalEntity.Create("LE-NP", "Himalayan 3PL", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Rd", null, "KTM", "Bagmati", "44600", true, null, "NPR");
            db.LegalEntities.Add(le);
            leId = le.Id;
            var fac = new Facility { FacilityCode = "FAC-1", Name = "F1", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.Add(fac);
            facId = fac.Id;
            var cli = new Client { AccountCode = "CLI-1", NormalizedAccountCode = "CLI-1", CompanyName = "Client 1", Currency = "NPR", Status = ClientStatus.Active };
            db.Clients.Add(cli);
            clientId = cli.Id;
            var jur = TaxJurisdiction.Create("NP-NAT", "Nepal National", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            db.TaxJurisdictions.Add(jur);
            jurId = jur.Id;
            var rule = TaxRateRule.Create(jur.Id, le.Id, "NP-SNAP", "Snapshot Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 12.0m, null, t1, null, "Ref");
            db.TaxRateRules.Add(rule);
            ruleId = rule.Id;

            var period = BillingPeriod.Create(cli.Id, "2026-01", "Jan 2026", t1, t1.AddMonths(1));
            db.BillingPeriods.Add(period);
            periodId = period.Id;

            var act = BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.StoragePalletDay, "DailyInventorySnapshot", Guid.NewGuid(), "STR-001", 10m, "PALLET", t1.AddDays(1), "KEY-SNAP-1", "Storage", period.Id);
            act.Rate(100m, 1000m, "NPR");
            db.BillableActivities.Add(act);

            // Legacy invoice with null MDM-3.2 snapshot fields
            var legacyInv = Invoice.Create(cli.Id, period.Id, "INV-LEGACY-001", t1.AddDays(5), 30, "NPR", fac.Id, 0.05m);
            legacyInv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "Legacy Storage", 1m, "UNIT", 500m, 500m));
            db.Invoices.Add(legacyInv);
            legacyInvoiceId = legacyInv.Id;

            // Operational entities for warehouse/transport snapshots
            var item = new Item { ClientId = cli.Id, Sku = "SKU-1", NormalizedSku = "SKU-1", Status = ItemStatus.Active };
            db.Items.Add(item);
            var order = new OutboundOrder { ClientId = cli.Id, FacilityId = fac.Id, OrderNumber = "ORD-1" };
            var ol = new OutboundOrderLine { OutboundOrderId = order.Id, ItemId = item.Id, LineNumber = 1, QuantityOrdered = 5m };
            order.Lines.Add(ol);
            db.OutboundOrders.Add(order);
            orderLineId = ol.Id;

            var shipment = new Shipment { ClientId = cli.Id, FacilityId = fac.Id, ShipmentNumber = "SHP-1", CarrierCode = "LOCAL" };
            db.Shipments.Add(shipment);
            shipmentId = shipment.Id;

            var bol = new BillOfLading { ClientId = cli.Id, FacilityId = fac.Id, ShipmentId = shipment.Id, BolNumber = "BOL-1", CarrierCode = "LOCAL", CarrierName = "Local", ServiceLevel = "GROUND", ShipperName = "F1", ShipperAddressSnapshot = "KTM", ConsigneeName = "Buyer", ConsigneeAddressSnapshot = "KTM", DocumentSnapshotJson = "{}" };
            db.BillsOfLading.Add(bol);
            bolId = bol.Id;

            staffId = Guid.NewGuid();
            db.Users.Add(new User { Id = staffId, Email = "admin@3pl.test", FirstName = "Admin", LastName = "User", UserType = UserType.Staff, Status = UserStatus.Active });
            var role = new Role { Id = 1, RoleName = "TaxAdmin" };
            db.Roles.Add(role);
            db.UserRoles.Add(new UserRole { UserId = staffId, RoleId = role.Id });
            db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = Permissions.Billing.ManageRates, AccessLevel = AccessLevel.Admin });

            await db.SaveChangesAsync();
        }

        // Capture & finalize Invoice via BillingRunService + InvoiceService; capture Shipment, OutboundOrderLine, BillOfLading snapshots
        using (var runScope = sp.CreateScope())
        {
            var db = runScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var resolver = runScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
            var billingRun = new BillingRunService(db, NullLogger<BillingRunService>.Instance, resolver);
            var result = await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, periodId, staffId, facId, LegalEntityId: leId, TaxJurisdictionId: jurId));
            Assert.True(result.IsSuccess);
            newInvoiceId = result.InvoiceSummaries.Single().InvoiceId;

            var invService = new InvoiceService(db, NullLogger<InvoiceService>.Instance);
            await invService.ApproveInvoiceAsync(newInvoiceId, staffId);
            await invService.IssueInvoiceAsync(newInvoiceId, staffId);

            // Legacy invoice remains operable without fabricating tax/legal snapshot columns
            await invService.ApproveInvoiceAsync(legacyInvoiceId, staffId);
            await invService.IssueInvoiceAsync(legacyInvoiceId, staffId);

            var cfg = (await resolver.ResolveAsync(new FinancialResolutionRequest(clientId, facId, leId, RequireTaxRule: false, EffectiveAtUtc: t1.AddDays(2)))).EffectiveValue!;
            var ol = await db.OutboundOrderLines.FirstAsync(x => x.Id == orderLineId);
            ol.CaptureFulfillmentSnapshotIfUnset(cfg.LegalEntityId, cfg.LegalCode, cfg.SellerCountryCode, cfg.LegalEntityConfigRevision, cfg.TransactionCurrencyCode, cfg.BuyerExemptionStatus, cfg.ClientTaxProfileId, cfg.ClientTaxProfileConfigRevision);
            var shp = await db.Shipments.FirstAsync(x => x.Id == shipmentId);
            shp.CaptureDispatchSnapshot(cfg.LegalEntityId, cfg.LegalCode, cfg.LegalName, cfg.SellerCountryCode, cfg.LegalEntityConfigRevision, "NP", cfg.TransactionCurrencyCode, cfg.CompliancePolicyId, cfg.CompliancePolicyCode, cfg.CompliancePolicyVersion);
            var bol = await db.BillsOfLading.FirstAsync(x => x.Id == bolId);
            bol.CaptureIssuanceSnapshot(cfg.LegalEntityId, cfg.LegalCode, cfg.LegalName, cfg.SellerTaxRegistrationNumber, cfg.SellerCountryCode, cfg.LegalEntityConfigRevision, cfg.BuyerTaxRegistrationNumber, cfg.TransactionCurrencyCode, cfg.CompliancePolicyId, cfg.CompliancePolicyCode, cfg.CompliancePolicyVersion);
            await db.SaveChangesAsync();
        }

        // Used TaxRateRule effective window/rate modification & deletion are blocked; deactivation for supersession is allowed
        using (var guardScope = sp.CreateScope())
        {
            var db = guardScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var auth = new CompliancePlatformAuthorization(db, new StaleTestUser(staffId));
            var updateHandler = new UpdateTaxRateRuleCommandHandler(db, auth);
            var exUpdate = await Assert.ThrowsAsync<DomainException>(() => updateHandler.Handle(
                new UpdateTaxRateRuleCommand(ruleId, jurId, leId, "NP-SNAP", "Mutated", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 99.0m, null, t1, null, "Ref", null),
                CancellationToken.None));
            Assert.Equal("TAX_RULE_USED_BY_FINALIZED_INVOICE", exUpdate.Code);

            var deleteHandler = new DeleteTaxRateRuleCommandHandler(db, auth);
            var exDel = await Assert.ThrowsAsync<DomainException>(() => deleteHandler.Handle(new DeleteTaxRateRuleCommand(ruleId), CancellationToken.None));
            Assert.Equal("TAX_RULE_REFERENCED_BY_INVOICE", exDel.Code);

            // Deactivate old rule and supersede LegalEntity name
            var statusHandler = new UpdateTaxRateRuleStatusCommandHandler(db, auth);
            await statusHandler.Handle(new UpdateTaxRateRuleStatusCommand(ruleId, false), CancellationToken.None);

            var le = await db.LegalEntities.FirstAsync(x => x.Id == leId);
            le.UpdateDetails("Renamed Entity Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "609999999", "New Addr", null, "KTM", "Bagmati", "44600", false, null, "NPR");
            await db.SaveChangesAsync();
        }

        // Verify all finalized snapshots preserved original LegalEntity & TaxRateRule values, and legacy invoice remains readable with null snapshot
        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var finalizedInv = await db.Invoices.AsNoTracking().FirstAsync(x => x.Id == newInvoiceId);
            Assert.True(finalizedInv.IsFinancialSnapshotLocked);
            Assert.Equal("Himalayan 3PL", finalizedInv.SellerLegalName);
            Assert.Equal(0.12m, finalizedInv.TaxRate);
            Assert.Equal(ruleId, finalizedInv.TaxRateRuleId);

            var legacyInv = await db.Invoices.AsNoTracking().FirstAsync(x => x.Id == legacyInvoiceId);
            Assert.Equal(InvoiceStatus.Issued, legacyInv.Status);
            Assert.Null(legacyInv.LegalEntityId);
            Assert.Null(legacyInv.TaxRateRuleId);

            var ol = await db.OutboundOrderLines.AsNoTracking().FirstAsync(x => x.Id == orderLineId);
            Assert.Equal("LE-NP", ol.IssuingLegalCode);
            var shp = await db.Shipments.AsNoTracking().FirstAsync(x => x.Id == shipmentId);
            Assert.Equal("Himalayan 3PL", shp.IssuingLegalName);
            var bol = await db.BillsOfLading.AsNoTracking().FirstAsync(x => x.Id == bolId);
            Assert.Equal("601234567", bol.IssuingTaxRegistrationNumber);
        }
    }

    private static ServiceCollection BuildServices(string dbName, ICacheService cacheService)
    {
        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddLogging();
        services.AddSingleton<IDateTimeProvider, Clock>();
        services.AddSingleton(cacheService);
        services.AddScoped<ITenantProvider, TenantProvider>();
        services.AddScoped<ICurrentUserContext>(_ => new StaleTestUser(Guid.NewGuid()));
        services.AddScoped<AuditableEntityInterceptor>();
        services.AddScoped<IConfigurationConsistencyService, ConfigurationConsistencyService>();
        services.AddScoped<IFxRateProvider, FxRateProvider>();
        services.AddScoped<IFxConversionService, FxConversionService>();
        services.AddScoped<IFinancialConfigurationResolver, FinancialConfigurationResolver>();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        return services;
    }

    private sealed class Clock : IDateTimeProvider { public DateTime UtcNow => DateTime.UtcNow; }

    private sealed class NoopCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, TimeSpan? localExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SharedStaleCacheService : ICacheService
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

    private sealed class StaleTestUser(Guid userId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "admin@3pl.test";
        public Guid? TenantId => null;
        public Guid? FacilityId => null;
        public Guid? RequestedFacilityId => null;
        public UserType? UserType => Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => Array.Empty<string>();
        public IReadOnlyList<string> Permissions => [Domain.Constants.Permissions.Billing.ManageRates];
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => false;
        public bool HasPermission(string permission) => Permissions.Contains(permission);
        public bool IsInRole(string role) => false;
    }
}
