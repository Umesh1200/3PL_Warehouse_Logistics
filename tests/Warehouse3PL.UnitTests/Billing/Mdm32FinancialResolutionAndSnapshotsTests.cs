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
using Warehouse3PL.Infrastructure.Services.Shipping;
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

            var policyBilling = CountryCompliancePolicy.CreateDraft("NP", "NP-CBMS-POL", 1, "Nepal CBMS Policy", "IRD-2082", "Notice-1", "{\"obligation\":\"BILLING\"}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            policyBilling.Approve(Guid.NewGuid(), t1, "Verified");
            var policyTransport = CountryCompliancePolicy.CreateDraft("NP", "NP-VCTS-POL", 5, "Nepal VCTS Policy", "DRI-2082", "Notice-2", "{\"obligation\":\"TRANSPORT\"}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            policyTransport.Approve(Guid.NewGuid(), t1, "Verified");
            db.CountryCompliancePolicies.AddRange(policyBilling, policyTransport);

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

        // 9. R03: Non-tax transportation selects TRANSPORT policy (even if higher version) and is not blocked by expired tax exemption cert
        var transportRes = await resolver.ResolveAsync(new FinancialResolutionRequest(clientExpiredExemptId, facKtmId, null, null, null, t1.AddDays(20), RequireTaxRule: false));
        Assert.Equal("NP-VCTS-POL", transportRes.EffectiveValue!.CompliancePolicyCode);
        Assert.Equal(5, transportRes.EffectiveValue.CompliancePolicyVersion);

        // 10. R01: Unsupported TaxCalculationBasis (PerUnit) and TaxExemptionStatus (ReverseCharge) rejected
        using (var unsupScope = sp.CreateScope())
        {
            var udb = unsupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var uJur = TaxJurisdiction.Create("NP-UNSUP", "Nepal Unsup", "NP", null, TaxJurisdictionLevel.Local, "Local", "NPR");
            udb.TaxJurisdictions.Add(uJur);
            udb.TaxRateRules.AddRange(
                TaxRateRule.Create(uJur.Id, npLeId, "PER-UNIT", "Per Unit", TaxType.Excise, TaxExemptionStatus.Taxable, TaxCalculationBasis.PerUnit, 5.0m, null, t1, null, "Ref"),
                TaxRateRule.Create(uJur.Id, npLeId, "REV-CHG", "Reverse Charge", TaxType.VAT, TaxExemptionStatus.ReverseCharge, TaxCalculationBasis.NetAmount, 13.0m, null, t1, null, "Ref"));
            await udb.SaveChangesAsync();

            var uRes = unsupScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
            var exBasis = await Assert.ThrowsAsync<DomainException>(() =>
                uRes.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, npLeId, uJur.Id, null, t1.AddDays(1))));
            Assert.Equal("UNSUPPORTED_TAX_CALCULATION_BASIS", exBasis.Code);

            // 11. C01-C: Combined compliance predicate + explicit policy-code applicability validation + unsupported predicate rejection
            var combinedPol = CountryCompliancePolicy.CreateDraft("NP", "NP-COMB-STR", 1, "Combined Storage Billing", "IRD-COMB", "Notice-Comb", "{\"obligation\":\"BILLING\",\"activityCategory\":\"STORAGE\"}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            combinedPol.Approve(Guid.NewGuid(), t1, "Verified");
            var badPredPol = CountryCompliancePolicy.CreateDraft("NP", "NP-BAD-PRED", 1, "Unsupported Predicate", "IRD-BAD", "Notice-Bad", "{\"unknownDimension\":123}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            badPredPol.Approve(Guid.NewGuid(), t1, "Verified");
            var orderCatPol = CountryCompliancePolicy.CreateDraft("NP", "NP-ORD-CAT", 1, "Order Category Predicate", "IRD-ORD", "Notice-Ord", "{\"obligation\":\"BILLING\",\"requiredOrderCategories\":[\"CommercialWholesaleDispatch\"]}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            orderCatPol.Approve(Guid.NewGuid(), t1, "Verified");
            var exemptOrderCatPol = CountryCompliancePolicy.CreateDraft("NP", "NP-EX-ORD", 1, "Exempt Order Category Predicate", "IRD-EXORD", "Notice-ExOrd", "{\"obligation\":\"BILLING\",\"exemptOrderCategories\":[\"Sample\"]}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            exemptOrderCatPol.Approve(Guid.NewGuid(), t1, "Verified");
            var mandatePol = CountryCompliancePolicy.CreateDraft("NP", "NP-MANDATE", 1, "Taxpayer Mandate Predicate", "IRD-MND", "Notice-Mnd", "{\"obligation\":\"BILLING\",\"requiresTaxpayerMandateFlag\":true}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            mandatePol.Approve(Guid.NewGuid(), t1, "Verified");
            var combTransportPol = CountryCompliancePolicy.CreateDraft("NP", "NP-COMB-TRN", 1, "Combined Storage Transport", "DRI-COMB", "Notice-Trn", "{\"obligation\":\"TRANSPORT\",\"activityCategory\":\"STORAGE\"}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            combTransportPol.Approve(Guid.NewGuid(), t1, "Verified");
            var combUnknownPol = CountryCompliancePolicy.CreateDraft("NP", "NP-COMB-UNK", 1, "Combined Unknown Predicate", "IRD-UNK", "Notice-Unk", "{\"obligation\":\"TRANSPORT\",\"unknownExtra\":\"x\"}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            combUnknownPol.Approve(Guid.NewGuid(), t1, "Verified");
            udb.CountryCompliancePolicies.AddRange(combinedPol, badPredPol, orderCatPol, exemptOrderCatPol, mandatePol, combTransportPol, combUnknownPol);
            await udb.SaveChangesAsync();

            var combOk = await uRes.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, npLeId, npJurId, "STORAGE", t1.AddDays(1), CompliancePolicyCode: "NP-COMB-STR"));
            Assert.Equal("NP-COMB-STR", combOk.EffectiveValue!.CompliancePolicyCode);

            var exIncompatExplicit = await Assert.ThrowsAsync<DomainException>(() =>
                uRes.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, npLeId, npJurId, "HANDLING", t1.AddDays(1), CompliancePolicyCode: "NP-COMB-STR")));
            Assert.Equal("INCOMPATIBLE_COMPLIANCE_POLICY_APPLICABILITY", exIncompatExplicit.Code);

            var exIncompatTransport = await Assert.ThrowsAsync<DomainException>(() =>
                uRes.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, npLeId, npJurId, "STORAGE", t1.AddDays(1), CompliancePolicyCode: "NP-COMB-TRN")));
            Assert.Equal("INCOMPATIBLE_COMPLIANCE_POLICY_APPLICABILITY", exIncompatTransport.Code);

            foreach (var unsupCode in new[] { "NP-BAD-PRED", "NP-ORD-CAT", "NP-EX-ORD", "NP-MANDATE", "NP-COMB-UNK" })
            {
                var exUnsupPred = await Assert.ThrowsAsync<DomainException>(() =>
                    uRes.ResolveAsync(new FinancialResolutionRequest(clientTaxableId, facKtmId, npLeId, npJurId, "STORAGE", t1.AddDays(1), CompliancePolicyCode: unsupCode)));
                Assert.Equal("UNSUPPORTED_COMPLIANCE_PREDICATE", exUnsupPred.Code);
            }
        }
    }

    [Fact]
    public async Task BillingRun_And_Approval_EnforceMandatoryConfigMixedActivityRejectionAndLockCoordination()
    {
        var dbName = $"mdm32-r01r02-{Guid.NewGuid():N}";
        await using var sp = BuildServices(dbName, new NoopCacheService()).BuildServiceProvider();
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid staffId, leId, jurId, strRuleId, facId, clientId, mixedPeriodId, cleanPeriodId;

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

            var strRule = TaxRateRule.Create(jur.Id, le.Id, "STR-VAT", "Storage Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 13.0m, "STORAGEPALLETDAY", t1, null, "Ref");
            var pickRule = TaxRateRule.Create(jur.Id, le.Id, "PICK-SVC", "Pick Rate", TaxType.ServiceTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 5.0m, "PICKUNIT", t1, null, "Ref");
            db.TaxRateRules.AddRange(strRule, pickRule);
            strRuleId = strRule.Id;

            var pMixed = BillingPeriod.Create(cli.Id, "2026-MIX", "Mixed Period", t1, t1.AddMonths(1));
            var pClean = BillingPeriod.Create(cli.Id, "2026-CLN", "Clean Period", t1.AddMonths(1), t1.AddMonths(2));
            db.BillingPeriods.AddRange(pMixed, pClean);
            mixedPeriodId = pMixed.Id;
            cleanPeriodId = pClean.Id;

            var a1 = BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.StoragePalletDay, "Snap", Guid.NewGuid(), "S-1", 10m, "PALLET", t1.AddDays(1), "K-MIX-1", "Storage", pMixed.Id);
            a1.Rate(100m, 1000m, "NPR");
            var a2 = BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.PickUnit, "Pick", Guid.NewGuid(), "P-1", 10m, "UNIT", t1.AddDays(2), "K-MIX-2", "Pick", pMixed.Id);
            a2.Rate(10m, 100m, "NPR");
            var aClean = BillableActivity.Create(cli.Id, fac.Id, BillableActivityType.StoragePalletDay, "Snap", Guid.NewGuid(), "S-2", 5m, "PALLET", t1.AddMonths(1).AddDays(1), "K-CLN-1", "Storage", pClean.Id);
            aClean.Rate(100m, 500m, "NPR");
            db.BillableActivities.AddRange(a1, a2, aClean);

            staffId = Guid.NewGuid();
            db.Users.Add(new User { Id = staffId, Email = "admin@3pl.test", FirstName = "Admin", LastName = "User", UserType = UserType.Staff, Status = UserStatus.Active });
            var role = new Role { Id = 1, RoleName = "TaxAdmin" };
            db.Roles.Add(role);
            db.UserRoles.Add(new UserRole { UserId = staffId, RoleId = role.Id });
            db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = Permissions.Billing.ManageRates, AccessLevel = AccessLevel.Admin });
            await db.SaveChangesAsync();
        }

        using var runScope = sp.CreateScope();
        var dbRun = runScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var resolver = runScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
        var billingRun = new BillingRunService(dbRun, NullLogger<BillingRunService>.Instance, resolver, allowLegacyEmptyNepalCalendarFallback: true);

        // Request-supplied TaxRate cannot override mandatory configuration
        var exOverride = await Assert.ThrowsAsync<DomainException>(() =>
            billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, cleanPeriodId, staffId, facId, TaxRate: 0.05m)));
        Assert.Equal("REQUEST_TAX_RATE_OVERRIDE_PROHIBITED", exOverride.Code);

        // C01-A: Explicit LegalEntityId mismatch against facility DefaultLegalEntityId rejected (even on DryRun)
        var otherLe = LegalEntity.Create("LE-US-2", "Other LE", null, "US", TaxIdentifierType.EIN, "99-9999999", "100 St", null, "NYC", "NY", "10001", false, null, "USD");
        dbRun.LegalEntities.Add(otherLe);
        var fac2 = new Facility { FacilityCode = "FAC-2", Name = "F2", CountryCode = "US", Timezone = "America/New_York", DefaultLegalEntityId = otherLe.Id, DefaultCurrencyCode = "USD", IsActive = true };
        dbRun.Facilities.Add(fac2);
        var pMixedLe = BillingPeriod.Create(clientId, "2026-MLE", "Mixed LE Period", t1.AddMonths(2), t1.AddMonths(3));
        dbRun.BillingPeriods.Add(pMixedLe);
        var aLe1 = BillableActivity.Create(clientId, facId, BillableActivityType.StoragePalletDay, "Snap", Guid.NewGuid(), "S-L1", 1m, "PALLET", t1.AddMonths(2).AddDays(1), "K-MLE-1", "S1", pMixedLe.Id);
        aLe1.Rate(10m, 10m, "NPR");
        var aLe2 = BillableActivity.Create(clientId, fac2.Id, BillableActivityType.StoragePalletDay, "Snap", Guid.NewGuid(), "S-L2", 1m, "PALLET", t1.AddMonths(2).AddDays(2), "K-MLE-2", "S2", pMixedLe.Id);
        aLe2.Rate(10m, 10m, "NPR");
        dbRun.BillableActivities.AddRange(aLe1, aLe2);
        await dbRun.SaveChangesAsync();

        var exLeMismatch = await Assert.ThrowsAsync<DomainException>(() =>
            billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, cleanPeriodId, staffId, facId, DryRun: true, LegalEntityId: otherLe.Id)));
        Assert.Equal("FACILITY_LEGAL_ENTITY_MISMATCH", exLeMismatch.Code);

        var exMixedLeConsolidated = await Assert.ThrowsAsync<DomainException>(() =>
            billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, pMixedLe.Id, staffId, ConsolidateByFacility: true, LegalEntityId: leId)));
        Assert.Equal("MIXED_LEGAL_ENTITY_BILLING_GROUP", exMixedLeConsolidated.Code);

        // Mixed-activity group resolving to incompatible rules is rejected
        var exMixed = await Assert.ThrowsAsync<DomainException>(() =>
            billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, mixedPeriodId, staffId, facId)));
        Assert.Equal("INCOMPATIBLE_MIXED_ACTIVITY_TAX_GROUP", exMixed.Code);

        // DryRun matches committed billing totals
        var dryRes = await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, cleanPeriodId, staffId, facId, DryRun: true));
        var realRes = await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, cleanPeriodId, staffId, facId, DryRun: false));
        Assert.Equal(dryRes.TotalInvoicedAmount, realRes.TotalInvoicedAmount);
        var invId = realRes.InvoiceSummaries.Single().InvoiceId;

        // Un-snapshotted draft invoice (even with FacilityId = null) cannot be approved unless marked IsLegacyPreMdm32
        var unSnapInv = Invoice.Create(clientId, cleanPeriodId, "INV-UNSNAP-1", t1.AddMonths(1).AddDays(2), 30, "NPR", null, 0m);
        unSnapInv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "No snap", 1m, "UNIT", 100m, 100m));
        dbRun.Invoices.Add(unSnapInv);
        await dbRun.SaveChangesAsync();

        var invSvc = new InvoiceService(dbRun, NullLogger<InvoiceService>.Instance, resolver);
        var exNoSnap = await Assert.ThrowsAsync<DomainException>(() => invSvc.ApproveInvoiceAsync(unSnapInv.Id, staffId));
        Assert.Equal("FINANCIAL_SNAPSHOT_REQUIRED_FOR_APPROVAL", exNoSnap.Code);

        // Concurrent rule change before approval is rejected with ConcurrencyException
        var rule = await dbRun.TaxRateRules.FirstAsync(r => r.Id == strRuleId);
        rule.UpdateDetails(jurId, leId, "STR-VAT", "Changed Before Approval", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 14.0m, "STORAGEPALLETDAY", t1, null, "Ref");
        await dbRun.SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyException>(() => invSvc.ApproveInvoiceAsync(invId, staffId));
    }

    [Fact]
    public async Task Transportation_BolAndPartialDispatch_CaptureOnlyDispatchedLines()
    {
        var dbName = $"mdm32-r03-disp-{Guid.NewGuid():N}";
        await using var sp = BuildServices(dbName, new NoopCacheService()).BuildServiceProvider();
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid clientId, facId, driverId, staffId, shipmentId, line1Id, line2Id;

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CountryProfiles.Add(CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            db.Currencies.Add(new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true });
            var le = LegalEntity.Create("LE-NP", "Himalayan 3PL", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Rd", null, "KTM", "Bagmati", "44600", true, null, "NPR");
            db.LegalEntities.Add(le);
            var fac = new Facility { FacilityCode = "FAC-1", Name = "F1", CountryCode = "NP", Timezone = "Asia/Kathmandu", AddressLine1 = "Ring Rd", City = "KTM", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.Add(fac);
            facId = fac.Id;
            var cli = new Client { AccountCode = "CLI-1", NormalizedAccountCode = "CLI-1", CompanyName = "Client 1", Currency = "NPR", Status = ClientStatus.Active };
            db.Clients.Add(cli);
            clientId = cli.Id;

            var vctsPol = CountryCompliancePolicy.CreateDraft("NP", "NP-VCTS-POL", 2, "Nepal VCTS", "DRI-VCTS-2082", "Official-Notice-2082", "{\"obligation\":\"TRANSPORT\"}", ComplianceEnforcementMode.MandatoryFailClosed, t1, null, Guid.NewGuid());
            vctsPol.Approve(Guid.NewGuid(), t1, "Verified");
            db.CountryCompliancePolicies.Add(vctsPol);

            var item = new Item { ClientId = cli.Id, Sku = "SKU-1", NormalizedSku = "SKU-1", Status = ItemStatus.Active };
            db.Items.Add(item);
            var order = new OutboundOrder { ClientId = cli.Id, FacilityId = fac.Id, OrderNumber = "ORD-PART-1", Status = OutboundOrderStatus.InProgress };
            var l1 = new OutboundOrderLine { OutboundOrderId = order.Id, ItemId = item.Id, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, QuantityShipped = 5m, Status = OutboundOrderLineStatus.Allocated };
            var l2 = new OutboundOrderLine { OutboundOrderId = order.Id, ItemId = item.Id, LineNumber = 2, QuantityOrdered = 5m, QuantityAllocated = 5m, QuantityShipped = 0m, Status = OutboundOrderLineStatus.Allocated };
            order.Lines.Add(l1);
            order.Lines.Add(l2);
            db.OutboundOrders.Add(order);
            line1Id = l1.Id;
            line2Id = l2.Id;

            var shp = new Shipment { ClientId = cli.Id, FacilityId = fac.Id, ShipmentNumber = "SHP-PART-1", CarrierCode = "LOCAL", Status = ShipmentStatus.ReadyForDispatch, CustodyStatus = ShipmentCustodyStatus.PendingHandover };
            db.Shipments.Add(shp);
            shipmentId = shp.Id;

            var hu = new HandlingUnit { ClientId = cli.Id, FacilityId = fac.Id, LpnCode = "HU-PART-1", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse };
            db.HandlingUnits.Add(hu);
            var pkg = new Package { ClientId = cli.Id, FacilityId = fac.Id, OutboundOrderId = order.Id, ShipmentId = shp.Id, HandlingUnitId = hu.Id, PackageNumber = "PKG-PART-1", Status = PackageStatus.Loaded, GrossWeightKg = 5m };
            pkg.Lines.Add(new PackageLine { PackageId = pkg.Id, OutboundOrderLineId = l1.Id, ItemId = item.Id, Quantity = 5m });
            db.Packages.Add(pkg);

            driverId = Guid.NewGuid();
            staffId = Guid.NewGuid();
            db.Users.AddRange(
                new User { Id = driverId, Email = "drv@3pl.test", FirstName = "D", LastName = "R", UserType = UserType.Driver, AssignedFacilityId = fac.Id, Status = UserStatus.Active },
                new User { Id = staffId, Email = "stf@3pl.test", FirstName = "S", LastName = "T", UserType = UserType.Staff, Status = UserStatus.Active });
            var driverRole = new Role { Id = 2, RoleName = "Driver" };
            db.Roles.Add(driverRole);
            db.UserRoles.Add(new UserRole { UserId = driverId, RoleId = driverRole.Id });
            shp.AssignedDriverUserId = driverId;
            await db.SaveChangesAsync();
        }

        using var execScope = sp.CreateScope();
        var execDb = execScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var resolver = execScope.ServiceProvider.GetRequiredService<IFinancialConfigurationResolver>();
        var svc = new ShipmentConsolidationService(execDb, NullLogger<ShipmentConsolidationService>.Instance, resolver);

        var bolRes = await svc.GenerateBillOfLadingAsync(new GenerateBolRequest { ShipmentId = shipmentId, UserId = staffId, TrailerNumber = "TR-1", SealNumber = "SL-1" });
        Assert.NotNull(bolRes);
        var dispRes = await svc.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest { ShipmentId = shipmentId, AuthorizedUserId = staffId, DriverName = "Driver One", DriverLicenseNumber = "DL-123", DriverSignature = "Signed", TrailerNumber = "TR-1", SealNumber = "SL-1", AssignedDriverUserId = driverId, IdempotencyKey = "Idemp-1" });
        Assert.NotNull(dispRes);

        var bol = await execDb.BillsOfLading.AsNoTracking().SingleAsync(b => b.ShipmentId == shipmentId);
        Assert.Equal("LE-NP", bol.IssuingLegalCode);
        Assert.Equal("NP-VCTS-POL", bol.CompliancePolicyCode);

        var shpRow = await execDb.Shipments.AsNoTracking().SingleAsync(s => s.Id == shipmentId);
        Assert.Equal("LE-NP", shpRow.IssuingLegalCode);
        Assert.Equal("NP-VCTS-POL", shpRow.CompliancePolicyCode);

        var persistedL1 = await execDb.OutboundOrderLines.AsNoTracking().SingleAsync(l => l.Id == line1Id);
        var persistedL2 = await execDb.OutboundOrderLines.AsNoTracking().SingleAsync(l => l.Id == line2Id);
        Assert.NotNull(persistedL1.SnapshotCapturedAtUtc);
        Assert.Equal("LE-NP", persistedL1.IssuingLegalCode);
        Assert.Null(persistedL2.SnapshotCapturedAtUtc);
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
            db.Currencies.AddRange(
                new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true },
                new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
            var fxRec = FxRateRecord.CreateDraft("USD", "NPR", t1, t1.AddYears(2), 1, 134.5m, 136.5m, 135.5m, FxRateSourceAuthority.NRB, "NRB-2026-01", t1, "USD-NPR", "SHA256:" + new string('a', 64), FxRateDirection.QuotePerUnitBase, evidenceReference: "NRB-BULLETIN-2026-01");
            fxRec.Approve(Guid.NewGuid(), t1, "Approved");
            db.FxRateRecords.Add(fxRec);
            var le = LegalEntity.Create("LE-NP", "Himalayan 3PL", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Rd", null, "KTM", "Bagmati", "44600", true, null, "NPR");
            db.LegalEntities.Add(le);
            leId = le.Id;
            var fac = new Facility { FacilityCode = "FAC-1", Name = "F1", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.Add(fac);
            facId = fac.Id;
            var cli = new Client { AccountCode = "CLI-1", NormalizedAccountCode = "CLI-1", CompanyName = "Client 1", Currency = "NPR", Status = ClientStatus.Active, BillingAddressLine1 = "Durbar Marg", BillingCity = "KTM", BillingPostalCode = "44600", BillingCountryCode = "NP" };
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
            act.Rate(100m, 1000m, "USD");
            db.BillableActivities.Add(act);

            // Genuine pre-MDM-3.2 legacy invoice with null snapshot fields
            var legacyInv = Invoice.Create(cli.Id, period.Id, "INV-LEGACY-001", t1.AddDays(5), 30, "NPR", fac.Id, 0.05m);
            legacyInv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "Legacy Storage", 1m, "UNIT", 500m, 500m));
            legacyInv.MarkAsLegacyPreMdm32();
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
            var billingRun = new BillingRunService(db, NullLogger<BillingRunService>.Instance, resolver, allowLegacyEmptyNepalCalendarFallback: true);
            var result = await billingRun.ExecuteBillingRunAsync(new BillingRunRequest(clientId, periodId, staffId, facId, LegalEntityId: leId, TaxJurisdictionId: jurId));
            Assert.True(result.IsSuccess);
            newInvoiceId = result.InvoiceSummaries.Single().InvoiceId;

            var invService = new InvoiceService(db, NullLogger<InvoiceService>.Instance, resolver);
            await invService.ApproveInvoiceAsync(newInvoiceId, staffId);
            await invService.IssueInvoiceAsync(newInvoiceId, staffId);

            // Genuine legacy invoice remains operable without fabricating tax/legal snapshot columns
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
            Assert.False(finalizedInv.IsLegacyPreMdm32);
            Assert.Equal("Himalayan 3PL", finalizedInv.SellerLegalName);
            Assert.Equal("Ring Rd, KTM, Bagmati, 44600, NP", finalizedInv.SellerAddressSnapshot);
            Assert.Equal("Client 1", finalizedInv.BuyerLegalNameSnapshot);
            Assert.Equal("Durbar Marg, KTM, 44600, NP", finalizedInv.BuyerAddressSnapshot);
            Assert.NotNull(finalizedInv.FxRateRecordId);
            Assert.Equal("NRB", finalizedInv.FxSourceAuthority);
            Assert.Equal(135.5m, finalizedInv.ExchangeRate);
            Assert.Equal(0.12m, finalizedInv.TaxRate);
            Assert.Equal(ruleId, finalizedInv.TaxRateRuleId);

            var legacyInv = await db.Invoices.AsNoTracking().FirstAsync(x => x.Id == legacyInvoiceId);
            Assert.Equal(InvoiceStatus.Issued, legacyInv.Status);
            Assert.True(legacyInv.IsLegacyPreMdm32);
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
