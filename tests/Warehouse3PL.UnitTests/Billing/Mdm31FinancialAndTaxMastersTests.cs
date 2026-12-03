using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;

namespace Warehouse3PL.UnitTests.Billing;

public sealed class Mdm31FinancialAndTaxMastersTests
{
    private const string JwtSecret = "Nexus3PL-Mdm31-Tax-Masters-Test-Key-12345!";
    private const string JwtIssuer = "nexus3pl-mdm31";

    [Fact]
    public void DomainConstraints_EnforceEffectiveWindowsRateBoundsAndCountryTaxIds()
    {
        var now = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);

        // TaxJurisdiction constraints
        Assert.Throws<DomainException>(() =>
            TaxJurisdiction.Create("NP-NAT", "Nepal National", "N", null, TaxJurisdictionLevel.National, "IRD", "NPR"));
        Assert.Throws<DomainException>(() =>
            TaxJurisdiction.Create("NP-NAT", "Nepal National", "NP", null, TaxJurisdictionLevel.National, "IRD", "NP"));
        Assert.Throws<DomainException>(() =>
            TaxJurisdiction.Create("NP-NAT", "Nepal National", "NP", Guid.NewGuid(), TaxJurisdictionLevel.National, "IRD", "NPR"));

        var jur = TaxJurisdiction.Create("np-vat", "Nepal VAT", "np", null, TaxJurisdictionLevel.National, "IRD", "npr");
        Assert.Equal("NP-VAT", jur.JurisdictionCode);
        Assert.Equal("NP", jur.CountryCode);
        Assert.Equal("NPR", jur.DefaultCurrencyCode);

        // TaxRateRule constraints
        Assert.Throws<DomainException>(() =>
            TaxRateRule.Create(jur.Id, null, "R1", "Bad Window", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 13m, null, now, now, null));
        Assert.Throws<DomainException>(() =>
            TaxRateRule.Create(jur.Id, null, "R2", "Negative Rate", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, -1m, null, now, null, null));
        Assert.Throws<DomainException>(() =>
            TaxRateRule.Create(jur.Id, null, "R3", "Over 100", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 101m, null, now, null, null));
        Assert.Throws<DomainException>(() =>
            TaxRateRule.Create(jur.Id, null, "R4", "Exempt NonZero", TaxType.VAT, TaxExemptionStatus.ZeroRated, TaxCalculationBasis.NetAmount, 5m, null, now, null, null));

        var zeroRule = TaxRateRule.Create(jur.Id, null, "np-zero", "Zero Rated Export", TaxType.VAT, TaxExemptionStatus.ZeroRated, TaxCalculationBasis.NetAmount, 0m, "export", now, null, "VAT Act");
        Assert.Equal("NP-ZERO", zeroRule.RuleCode);
        Assert.Equal("EXPORT", zeroRule.ApplicableActivityCategory);
        Assert.True(zeroRule.IsEffectiveAt(now));
        Assert.False(zeroRule.IsEffectiveAt(now.AddSeconds(-1)));

        // ClientTaxProfile country-specific registration constraints
        Assert.Throws<DomainException>(() =>
            ClientTaxProfile.Create(Guid.NewGuid(), jur.Id, "NP", TaxIdentifierType.PAN, "12345", TaxExemptionStatus.Taxable, null, null, now, null));
        Assert.Throws<DomainException>(() =>
            ClientTaxProfile.Create(Guid.NewGuid(), jur.Id, "NP", TaxIdentifierType.PAN, null, TaxExemptionStatus.Taxable, null, null, now, null));

        var exemptProfile = ClientTaxProfile.Create(Guid.NewGuid(), jur.Id, "NP", TaxIdentifierType.PAN, null, TaxExemptionStatus.Exempt, "EX-2083-01", now.AddYears(1), now, null);
        Assert.Null(exemptProfile.TaxRegistrationNumber);
        Assert.Equal("EX-2083-01", exemptProfile.ExemptionCertificateNumber);

        var usProfile = ClientTaxProfile.Create(Guid.NewGuid(), jur.Id, "US", TaxIdentifierType.EIN, "12-3456789", TaxExemptionStatus.Taxable, null, null, now, null);
        Assert.Equal("12-3456789", usProfile.TaxRegistrationNumber);
    }

    [Fact]
    public async Task RealHttp_TaxMasters_LifecycleOverlapIsolationAndConfigSync()
    {
        var dbName = $"mdm31-tax-{Guid.NewGuid():N}";
        var facKtmId = Guid.NewGuid();
        var facOrdId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        var facStaffUserId = Guid.NewGuid();
        var revokedStaffUserId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();
        var npDivId = Guid.NewGuid();
        var npLeId = Guid.NewGuid();
        var usLeId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider, TenantProvider>();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, Mdm31Clock>();
        builder.Services.AddSingleton<ICacheService, Mdm31NoopCacheService>();
        builder.Services.AddScoped<AuditableEntityInterceptor>();
        builder.Services.AddScoped<IConfigurationConsistencyService, ConfigurationConsistencyService>();
        builder.Services.AddScoped<CompliancePlatformAuthorization>();
        builder.Services.AddScoped<PartnerMasterAuthorization>();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(opt =>
            {
                opt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtIssuer,
                    ValidateAudience = false,
                    ValidateLifetime = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
            });

        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(TaxJurisdictionsController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();

        await app.StartAsync();
        var http = app.GetTestClient();

        using (var seedScope = app.Services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CountryProfiles.AddRange(
                CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4),
                CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1));
            db.Currencies.AddRange(
                new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "Rs.", MinorUnits = 2, IsActive = true },
                new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
            db.LegalEntities.AddRange(
                LegalEntity.Create("LE-NP", "Himalayan 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "601234567", "Ring Road", null, "Kathmandu", "Bagmati", "44600", true, null, "NPR", npLeId),
                LegalEntity.Create("LE-US", "Nexus 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD", usLeId));
            db.Facilities.AddRange(
                new Facility { Id = facKtmId, FacilityCode = "FAC-KTM", Name = "KTM", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true },
                new Facility { Id = facOrdId, FacilityCode = "FAC-ORD", Name = "ORD", CountryCode = "US", Timezone = "America/Chicago", IsActive = true });
            db.Clients.AddRange(
                new Client { Id = clientAId, AccountCode = "CLI-A", NormalizedAccountCode = "CLI-A", CompanyName = "Client A", Currency = "NPR", Status = ClientStatus.Active },
                new Client { Id = clientBId, AccountCode = "CLI-B", NormalizedAccountCode = "CLI-B", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = facKtmId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = facOrdId, Status = FacilityAccessStatus.Active });
            db.Users.AddRange(
                new User { Id = staffUserId, Email = "staff@3pl.test", FirstName = "Staff", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                new User { Id = facStaffUserId, Email = "facstaff@3pl.test", FirstName = "Fac", LastName = "Staff", UserType = UserType.Staff, AssignedFacilityId = facKtmId, Status = UserStatus.Active },
                new User { Id = revokedStaffUserId, Email = "revoked@3pl.test", FirstName = "Revoked", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, IsDeleted = true },
                new User { Id = clientAUserId, Email = "clienta@3pl.test", FirstName = "Client", LastName = "A", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active },
                new User { Id = driverUserId, Email = "driver@3pl.test", FirstName = "Driver", LastName = "User", UserType = UserType.Driver, Status = UserStatus.Active });

            var staffRole = new Role { Id = 1, RoleName = "TaxAdmin" };
            var superAdminRole = new Role { Id = 3, RoleName = "SuperAdmin" };
            db.Roles.AddRange(staffRole, superAdminRole);
            db.UserRoles.AddRange(
                new UserRole { UserId = staffUserId, RoleId = staffRole.Id },
                new UserRole { UserId = staffUserId, RoleId = superAdminRole.Id },
                new UserRole { UserId = facStaffUserId, RoleId = staffRole.Id },
                new UserRole { UserId = revokedStaffUserId, RoleId = staffRole.Id });
            foreach (var perm in new[]
            {
                Permissions.Global.ComplianceView,
                Permissions.Global.ComplianceManage,
                Permissions.Billing.View,
                Permissions.Billing.ManageRates,
                Permissions.Clients.View,
                Permissions.Clients.Edit,
                Permissions.Clients.Delete,
                Permissions.Global.ManageLegalEntities
            })
            {
                db.RolePermissions.Add(new RolePermission { RoleId = staffRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
            }
            var clientRole = new Role { Id = 2, RoleName = "ClientViewer" };
            db.Roles.Add(clientRole);
            db.UserRoles.Add(new UserRole { UserId = clientAUserId, RoleId = clientRole.Id });
            db.RolePermissions.AddRange(
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read });
            await db.SaveChangesAsync();
        }

        var staffJwt = IssueJwt(staffUserId, UserType.Staff, null,
            [Permissions.Global.ComplianceView, Permissions.Global.ComplianceManage, Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Clients.View, Permissions.Clients.Edit, Permissions.Clients.Delete, Permissions.Global.ManageLegalEntities]);
        var facStaffJwt = IssueJwt(facStaffUserId, UserType.Staff, null,
            [Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Clients.View, Permissions.Clients.Edit]);
        var revokedStaffJwt = IssueJwt(revokedStaffUserId, UserType.Staff, null,
            [Permissions.Global.ComplianceView, Permissions.Global.ComplianceManage, Permissions.Billing.View, Permissions.Billing.ManageRates]);
        var clientAJwt = IssueJwt(clientAUserId, UserType.Client, clientAId,
            [Permissions.Billing.View, Permissions.Clients.View]);
        var driverJwt = IssueJwt(driverUserId, UserType.Driver, null,
            [Permissions.Dispatch.View]);

        // 1. Create TaxJurisdiction (NP & US)
        var npJurResp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-jurisdictions", staffJwt, new
        {
            jurisdictionCode = "NP-NAT",
            name = "Nepal National VAT",
            countryCode = "NP",
            administrativeDivisionId = (Guid?)null,
            jurisdictionLevel = TaxJurisdictionLevel.National,
            taxAuthorityName = "Inland Revenue Department",
            defaultCurrencyCode = "NPR",
        });
        Assert.Equal(HttpStatusCode.Created, npJurResp.StatusCode);
        var npJurId = JsonDocument.Parse(await npJurResp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        var usJurResp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-jurisdictions", staffJwt, new
        {
            jurisdictionCode = "US-IL",
            name = "Illinois State Tax",
            countryCode = "US",
            administrativeDivisionId = (Guid?)null,
            jurisdictionLevel = TaxJurisdictionLevel.StateOrProvince,
            taxAuthorityName = "Illinois Dept of Revenue",
            defaultCurrencyCode = "USD",
        });
        Assert.Equal(HttpStatusCode.Created, usJurResp.StatusCode);
        var usJurId = JsonDocument.Parse(await usJurResp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        // 2. Effective-dated TaxRateRules & overlap rejection
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var rule1Resp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", staffJwt, new
        {
            taxJurisdictionId = npJurId,
            legalEntityId = npLeId,
            ruleCode = "NP-VAT-H1",
            ruleName = "Nepal Standard VAT H1",
            taxType = TaxType.VAT,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 13.0m,
            applicableActivityCategory = "STORAGE",
            effectiveFromUtc = t1,
            effectiveToUtc = t2,
            statutoryReference = "VAT Act 2052",
        });
        Assert.Equal(HttpStatusCode.Created, rule1Resp.StatusCode);
        var rule1Id = JsonDocument.Parse(await rule1Resp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        // Overlapping rule -> 409 Conflict
        var overlapRuleResp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", staffJwt, new
        {
            taxJurisdictionId = npJurId,
            legalEntityId = npLeId,
            ruleCode = "NP-VAT-OVERLAP",
            ruleName = "Overlapping VAT",
            taxType = TaxType.VAT,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 15.0m,
            applicableActivityCategory = "STORAGE",
            effectiveFromUtc = t1.AddMonths(3),
            effectiveToUtc = t2.AddMonths(3),
            statutoryReference = "Conflict",
        });
        Assert.Equal(HttpStatusCode.Conflict, overlapRuleResp.StatusCode);

        // Sequential non-overlapping window -> 201 Created
        var rule2Resp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", staffJwt, new
        {
            taxJurisdictionId = npJurId,
            legalEntityId = npLeId,
            ruleCode = "NP-VAT-H2",
            ruleName = "Nepal Standard VAT H2",
            taxType = TaxType.VAT,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 12.5m,
            applicableActivityCategory = "STORAGE",
            effectiveFromUtc = t2,
            effectiveToUtc = (DateTime?)null,
            statutoryReference = "Finance Act",
        });
        Assert.Equal(HttpStatusCode.Created, rule2Resp.StatusCode);

        // Query by effectiveAtUtc returns exact applicable rule
        var effectiveH2 = await SendAsync(http, HttpMethod.Get, $"/api/v1/tax-rate-rules?taxJurisdictionId={npJurId}&effectiveAtUtc=2026-08-01T00:00:00Z", staffJwt);
        Assert.Equal(HttpStatusCode.OK, effectiveH2.StatusCode);
        var effectiveArr = JsonDocument.Parse(await effectiveH2.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, effectiveArr.GetArrayLength());
        Assert.Equal("NP-VAT-H2", effectiveArr[0].GetProperty("ruleCode").GetString());

        // 3. ClientTaxProfile CRUD, overlap rejection & cross-tenant isolation
        var profAResp = await SendAsync(http, HttpMethod.Post, "/api/v1/client-tax-profiles", staffJwt, new
        {
            clientId = clientAId,
            taxJurisdictionId = npJurId,
            countryCode = "NP",
            taxIdentifierType = TaxIdentifierType.PAN,
            taxRegistrationNumber = "609876543",
            exemptionStatus = TaxExemptionStatus.Taxable,
            exemptionCertificateNumber = (string?)null,
            exemptionCertificateExpiresAtUtc = (DateTime?)null,
            effectiveFromUtc = t1,
            effectiveToUtc = (DateTime?)null,
            isDefaultForJurisdiction = true,
        });
        Assert.Equal(HttpStatusCode.Created, profAResp.StatusCode);
        var profAId = JsonDocument.Parse(await profAResp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        // Overlapping profile for same client & jurisdiction -> 409 Conflict
        var overlapProfResp = await SendAsync(http, HttpMethod.Post, "/api/v1/client-tax-profiles", staffJwt, new
        {
            clientId = clientAId,
            taxJurisdictionId = npJurId,
            countryCode = "NP",
            taxIdentifierType = TaxIdentifierType.VAT,
            taxRegistrationNumber = "609876544",
            exemptionStatus = TaxExemptionStatus.Taxable,
            exemptionCertificateNumber = (string?)null,
            exemptionCertificateExpiresAtUtc = (DateTime?)null,
            effectiveFromUtc = t2,
            effectiveToUtc = (DateTime?)null,
            isDefaultForJurisdiction = false,
        });
        Assert.Equal(HttpStatusCode.Conflict, overlapProfResp.StatusCode);

        var profBResp = await SendAsync(http, HttpMethod.Post, "/api/v1/client-tax-profiles", staffJwt, new
        {
            clientId = clientBId,
            taxJurisdictionId = usJurId,
            countryCode = "US",
            taxIdentifierType = TaxIdentifierType.EIN,
            taxRegistrationNumber = "98-7654321",
            exemptionStatus = TaxExemptionStatus.Taxable,
            exemptionCertificateNumber = (string?)null,
            exemptionCertificateExpiresAtUtc = (DateTime?)null,
            effectiveFromUtc = t1,
            effectiveToUtc = (DateTime?)null,
            isDefaultForJurisdiction = true,
        });
        Assert.Equal(HttpStatusCode.Created, profBResp.StatusCode);
        var profBId = JsonDocument.Parse(await profBResp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        // ClientA sees own profile, blocked on ClientB (403), Driver blocked on all (403)
        var clientARead = await SendAsync(http, HttpMethod.Get, "/api/v1/client-tax-profiles", clientAJwt);
        Assert.Equal(HttpStatusCode.OK, clientARead.StatusCode);
        Assert.Equal(1, JsonDocument.Parse(await clientARead.Content.ReadAsStringAsync()).RootElement.GetArrayLength());

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, $"/api/v1/client-tax-profiles?clientId={clientBId}", clientAJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, $"/api/v1/client-tax-profiles/{profBId}", clientAJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Post, "/api/v1/tax-jurisdictions", clientAJwt, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", driverJwt, new { })).StatusCode);

        // 4. Lifecycle & historical reference protection on TaxJurisdiction
        var deactivateBlocked = await SendAsync(http, HttpMethod.Patch, $"/api/v1/tax-jurisdictions/{npJurId}/status", staffJwt, new { isActive = false });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, deactivateBlocked.StatusCode);

        var deleteBlocked = await SendAsync(http, HttpMethod.Delete, $"/api/v1/tax-jurisdictions/{npJurId}", staffJwt);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, deleteBlocked.StatusCode);

        // Rule1 soft-delete works
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(http, HttpMethod.Delete, $"/api/v1/tax-rate-rules/{rule1Id}", staffJwt)).StatusCode);

        // 5. R01: Revoked Staff, facility-scoped Staff cross-client rejection, rejected cross-client mutations, and conflicting scope headers
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, "/api/v1/client-tax-profiles", revokedStaffJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, HttpMethod.Get, $"/api/v1/client-tax-profiles?clientId={clientAId}", facStaffJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, $"/api/v1/client-tax-profiles?clientId={clientBId}", facStaffJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Post, "/api/v1/client-tax-profiles", facStaffJwt, new
        {
            clientId = clientBId,
            taxJurisdictionId = usJurId,
            countryCode = "US",
            taxIdentifierType = TaxIdentifierType.EIN,
            taxRegistrationNumber = "98-0000001",
            exemptionStatus = TaxExemptionStatus.Taxable,
            exemptionCertificateNumber = (string?)null,
            exemptionCertificateExpiresAtUtc = (DateTime?)null,
            effectiveFromUtc = t2.AddYears(1),
            effectiveToUtc = (DateTime?)null,
            isDefaultForJurisdiction = false,
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Put, $"/api/v1/client-tax-profiles/{profBId}", facStaffJwt, new
        {
            taxJurisdictionId = usJurId,
            countryCode = "US",
            taxIdentifierType = TaxIdentifierType.EIN,
            taxRegistrationNumber = "98-0000002",
            exemptionStatus = TaxExemptionStatus.Taxable,
            exemptionCertificateNumber = (string?)null,
            exemptionCertificateExpiresAtUtc = (DateTime?)null,
            effectiveFromUtc = t1,
            effectiveToUtc = (DateTime?)null,
            isDefaultForJurisdiction = true,
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/client-tax-profiles/{profBId}/status", facStaffJwt, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Delete, $"/api/v1/client-tax-profiles/{profBId}", facStaffJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Post, "/api/v1/client-tax-profiles", clientAJwt, new { clientId = clientAId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Put, $"/api/v1/client-tax-profiles/{profAId}", clientAJwt, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/client-tax-profiles/{profAId}/status", clientAJwt, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Delete, $"/api/v1/client-tax-profiles/{profAId}", clientAJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(http, HttpMethod.Get, $"/api/v1/client-tax-profiles?clientId={clientAId}", facStaffJwt, null, headerTenantId: clientBId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(http, HttpMethod.Get, $"/api/v1/client-tax-profiles?clientId={clientAId}", facStaffJwt, null, headerFacilityId: facOrdId)).StatusCode);

        // 6. R02 & R03: Jurisdiction country change blocked while dependents exist; stale ConfigRevision -> 409; jurisdiction move invalidates both countries
        var badCountryChange = await SendAsync(http, HttpMethod.Put, $"/api/v1/tax-jurisdictions/{npJurId}", staffJwt, new
        {
            jurisdictionCode = "NP-NAT",
            name = "Nepal National VAT",
            countryCode = "US",
            administrativeDivisionId = (Guid?)null,
            jurisdictionLevel = TaxJurisdictionLevel.National,
            taxAuthorityName = "IRD",
            defaultCurrencyCode = "USD",
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badCountryChange.StatusCode);

        var staleJurUpdate = await SendAsync(http, HttpMethod.Put, $"/api/v1/tax-jurisdictions/{npJurId}", staffJwt, new
        {
            jurisdictionCode = "NP-NAT",
            name = "Stale",
            countryCode = "NP",
            administrativeDivisionId = (Guid?)null,
            jurisdictionLevel = TaxJurisdictionLevel.National,
            taxAuthorityName = "IRD",
            defaultCurrencyCode = "NPR",
            expectedConfigRevision = 999L,
        });
        Assert.Equal(HttpStatusCode.Conflict, staleJurUpdate.StatusCode);

        // Move a standalone rule from NP to US -> both NP and US Country scopes invalidated
        var moveRuleResp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", staffJwt, new
        {
            taxJurisdictionId = npJurId,
            legalEntityId = (Guid?)null,
            ruleCode = "MOVE-RULE",
            ruleName = "Movable Rule",
            taxType = TaxType.ServiceTax,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 5.0m,
            applicableActivityCategory = (string?)null,
            effectiveFromUtc = t1,
            effectiveToUtc = (DateTime?)null,
            statutoryReference = "Move Test",
        });
        Assert.Equal(HttpStatusCode.Created, moveRuleResp.StatusCode);
        var moveRuleJson = JsonDocument.Parse(await moveRuleResp.Content.ReadAsStringAsync()).RootElement;
        var moveRuleId = moveRuleJson.GetProperty("id").GetGuid();
        var moveRev = moveRuleJson.GetProperty("configRevision").GetInt64();

        // Capture NP and US ConfigurationScopeEpoch before moving MOVE-RULE
        long beforeNpEpoch;
        long beforeUsEpoch;
        using (var preMoveScope = app.Services.CreateScope())
        {
            var preDb = preMoveScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            beforeNpEpoch = await preDb.ConfigurationScopeEpochs.AsNoTracking()
                .Where(e => e.ScopeType == ConfigurationScopeType.Country && e.ScopeKey == "NP")
                .Select(e => e.CurrentEpoch)
                .FirstAsync();
            beforeUsEpoch = await preDb.ConfigurationScopeEpochs.AsNoTracking()
                .Where(e => e.ScopeType == ConfigurationScopeType.Country && e.ScopeKey == "US")
                .Select(e => e.CurrentEpoch)
                .FirstAsync();
        }

        var movedResp = await SendAsync(http, HttpMethod.Put, $"/api/v1/tax-rate-rules/{moveRuleId}", staffJwt, new
        {
            taxJurisdictionId = usJurId,
            legalEntityId = (Guid?)null,
            ruleCode = "MOVE-RULE",
            ruleName = "Moved To US",
            taxType = TaxType.ServiceTax,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 6.0m,
            applicableActivityCategory = (string?)null,
            effectiveFromUtc = t1,
            effectiveToUtc = (DateTime?)null,
            statutoryReference = "Move Test",
            expectedConfigRevision = moveRev,
        });
        Assert.Equal(HttpStatusCode.OK, movedResp.StatusCode);

        // 6b. C01: LegalEntity & Client parent lifecycle protection against dependent tax records + child reactivation blocks
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/legal-entities/{npLeId}/status", staffJwt, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(http, HttpMethod.Delete, $"/api/v1/legal-entities/{npLeId}", staffJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(http, HttpMethod.Put, $"/api/v1/legal-entities/{npLeId}", staffJwt, new
        {
            legalCode = "LE-NP",
            legalName = "Himalayan 3PL Pvt Ltd",
            registrationNumber = (string?)null,
            countryCode = "US",
            taxIdentifierType = TaxIdentifierType.PAN,
            taxRegistrationNumber = "601234567",
            registeredAddressLine1 = "Ring Road",
            registeredAddressLine2 = (string?)null,
            registeredCity = "Kathmandu",
            registeredStateOrProvince = "Bagmati",
            registeredPostalCode = "44600",
            isCbmsMandated = true,
            iroSoftwarePermitRef = (string?)null,
            defaultCurrencyCode = "NPR",
        })).StatusCode);

        // Client deactivation blocked specifically by active ClientTaxProfile (after clearing facility access)
        using (var cleanupScope = app.Services.CreateScope())
        {
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var accesses = await cleanupDb.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .Where(a => a.ClientId == clientBId)
                .ToListAsync();
            cleanupDb.ClientFacilityAccesses.RemoveRange(accesses);
            await cleanupDb.SaveChangesAsync();
        }
        var clientBDeactivateBlocked = await SendAsync(http, HttpMethod.Delete, $"/api/v1/clients/{clientBId}", staffJwt);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, clientBDeactivateBlocked.StatusCode);
        Assert.Contains("ClientTaxProfiles", await clientBDeactivateBlocked.Content.ReadAsStringAsync());

        // Child reactivation blocked when parent TaxJurisdiction or Client is inactive
        var tempJurResp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-jurisdictions", staffJwt, new
        {
            jurisdictionCode = "US-TEMP",
            name = "US Temp Tax",
            countryCode = "US",
            administrativeDivisionId = (Guid?)null,
            jurisdictionLevel = TaxJurisdictionLevel.StateOrProvince,
            taxAuthorityName = "State Revenue",
            defaultCurrencyCode = "USD",
        });
        Assert.Equal(HttpStatusCode.Created, tempJurResp.StatusCode);
        var tempJurId = JsonDocument.Parse(await tempJurResp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        var tempRuleResp = await SendAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", staffJwt, new
        {
            taxJurisdictionId = tempJurId,
            legalEntityId = usLeId,
            ruleCode = "TEMP-RULE",
            ruleName = "Temp Rule",
            taxType = TaxType.SalesTax,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 7.0m,
            applicableActivityCategory = (string?)null,
            effectiveFromUtc = t1,
            effectiveToUtc = (DateTime?)null,
            statutoryReference = "Temp",
        });
        Assert.Equal(HttpStatusCode.Created, tempRuleResp.StatusCode);
        var tempRuleId = JsonDocument.Parse(await tempRuleResp.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/tax-rate-rules/{tempRuleId}/status", staffJwt, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/tax-jurisdictions/{tempJurId}/status", staffJwt, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/tax-rate-rules/{tempRuleId}/status", staffJwt, new { isActive = true })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/client-tax-profiles/{profBId}/status", staffJwt, new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(http, HttpMethod.Delete, $"/api/v1/clients/{clientBId}", staffJwt)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(http, HttpMethod.Patch, $"/api/v1/client-tax-profiles/{profBId}/status", staffJwt, new { isActive = true })).StatusCode);

        // 7. ConfigurationScopeEpoch & ConfigurationInvalidationEvent emitted & incremented for Country (NP & US), LegalEntity, Client, Global
        using var verifyScope = app.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var epochs = await verifyDb.ConfigurationScopeEpochs.AsNoTracking().ToListAsync();
        var afterNpEpoch = epochs.Single(e => e.ScopeType == ConfigurationScopeType.Country && e.ScopeKey == "NP").CurrentEpoch;
        var afterUsEpoch = epochs.Single(e => e.ScopeType == ConfigurationScopeType.Country && e.ScopeKey == "US").CurrentEpoch;
        Assert.True(afterNpEpoch > beforeNpEpoch, $"Expected NP epoch to increment ({beforeNpEpoch} -> {afterNpEpoch}).");
        Assert.True(afterUsEpoch > beforeUsEpoch, $"Expected US epoch to increment ({beforeUsEpoch} -> {afterUsEpoch}).");
        Assert.Contains(epochs, e => e.ScopeType == ConfigurationScopeType.LegalEntity && e.ScopeKey == npLeId.ToString("D").ToUpperInvariant());
        Assert.Contains(epochs, e => e.ScopeType == ConfigurationScopeType.Client && e.ScopeKey == clientAId.ToString("D").ToUpperInvariant());
        Assert.Contains(epochs, e => e.ScopeType == ConfigurationScopeType.Global && e.ScopeKey == "GLOBAL");

        var outbox = await verifyDb.ConfigurationInvalidationEvents.AsNoTracking().ToListAsync();
        Assert.Contains(outbox, e => e.EntityType == nameof(TaxJurisdiction));
        Assert.Contains(outbox, e => e.EntityType == nameof(TaxRateRule));
        Assert.Contains(outbox, e => e.EntityType == nameof(ClientTaxProfile));
    }

    private static string IssueJwt(Guid userId, UserType userType, Guid? tenantId, string[] permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("user_type", userType.ToString()),
        };
        if (tenantId.HasValue) claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        foreach (var p in permissions) claims.Add(new Claim("permission", p));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, null, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient http,
        HttpMethod method,
        string url,
        string jwt,
        object? body = null,
        Guid? headerTenantId = null,
        Guid? headerFacilityId = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (headerTenantId.HasValue) req.Headers.Add("X-Tenant-Id", headerTenantId.Value.ToString());
        if (headerFacilityId.HasValue) req.Headers.Add("X-Facility-Id", headerFacilityId.Value.ToString());
        if (body != null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        return await http.SendAsync(req);
    }

    private sealed class Mdm31Clock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class Mdm31NoopCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, TimeSpan? localExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
