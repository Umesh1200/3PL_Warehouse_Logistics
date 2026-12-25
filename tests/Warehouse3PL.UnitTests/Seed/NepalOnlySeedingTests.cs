using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Seed;

public sealed class NepalOnlySeedingTests
{
    [Fact]
    public async Task DbInitializer_NepalOnlyProfile_SeedsOnlyNepalAndNprData()
    {
        var dbName = $"nepal-only-{Guid.NewGuid()}";
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            dbName);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seeding:RegionProfile"] = "NepalOnly"
            })
            .Build();

        var initializer = new DbInitializer(context, new PasswordHasher(), NullLogger<DbInitializer>.Instance, config);
        await initializer.SeedAsync();
        await initializer.SeedAsync(); // Idempotency check

        var countries = await context.CountryProfiles.AsNoTracking().Select(c => c.CountryCode).ToListAsync();
        Assert.Equal(["NP"], countries);

        var currencies = await context.Currencies.AsNoTracking().Select(c => c.CurrencyCode).ToListAsync();
        Assert.Equal(["NPR"], currencies);

        var timeZones = await context.TimeZoneProfiles.AsNoTracking().Select(t => t.TimeZoneId).ToListAsync();
        Assert.Contains("UTC", timeZones);
        Assert.Contains("Asia/Kathmandu", timeZones);
        Assert.DoesNotContain(timeZones, t => t.StartsWith("America/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(timeZones, t => t.StartsWith("Pacific/", StringComparison.OrdinalIgnoreCase));

        var divisions = await context.AdministrativeDivisions.AsNoTracking().ToListAsync();
        Assert.NotEmpty(divisions);
        Assert.All(divisions, d => Assert.Equal("NP", d.CountryCode));

        var holidays = await context.HolidayCalendars.AsNoTracking().ToListAsync();
        Assert.NotEmpty(holidays);
        Assert.All(holidays, h => Assert.Equal("NP", h.CountryCode));

        var aliases = await context.CountryNormalizationAliases.AsNoTracking().ToListAsync();
        Assert.NotEmpty(aliases);
        Assert.All(aliases, a => Assert.Equal("NP", a.CountryCode));

        var carriers = await context.CarrierMasters.AsNoTracking().ToListAsync();
        Assert.Equal(4, carriers.Count);
        Assert.All(carriers, c => Assert.Equal("NPR", c.DefaultCurrencyCode));
        var carrierCodes = carriers.Select(c => c.CarrierCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("SIM-NCM", carrierCodes);
        Assert.Contains("SIM-UPAYA", carrierCodes);
        Assert.Contains("SIM-HIMAL", carrierCodes);
        Assert.Contains("SIM-NP-FREIGHT", carrierCodes);

        var facilities = await context.Facilities.AsNoTracking().OrderBy(f => f.FacilityCode).ToListAsync();
        Assert.Equal(["FAC-KTM1", "FAC-PKR1"], facilities.Select(f => f.FacilityCode).ToArray());
        Assert.All(facilities, f =>
        {
            Assert.Equal("NP", f.CountryCode);
            Assert.Equal("Asia/Kathmandu", f.Timezone);
            Assert.DoesNotContain("Chicago", f.City, StringComparison.OrdinalIgnoreCase);
        });

        var client = await context.Clients.AsNoTracking().SingleAsync(c => c.AccountCode == "APEX-001");
        Assert.Equal("NPR", client.Currency);

        var users = await context.Users.AsNoTracking().Select(u => u.Email).ToListAsync();
        Assert.Contains("admin@3pllogistics.com", users);
        Assert.Contains("client.admin@apexretail.com", users);
        var phoneNumbers = await context.Users.AsNoTracking().Select(u => u.PhoneNumber).ToListAsync();
        Assert.All(phoneNumbers, p => Assert.StartsWith("+977-", p));

        var purchaseOrders = await context.PurchaseOrders.AsNoTracking().Include(p => p.Lines).ToListAsync();
        Assert.All(purchaseOrders, po =>
        {
            Assert.Equal("NPR", po.Currency);
            Assert.All(po.Lines, l => Assert.Equal("NPR", l.Currency));
        });

        var customers = await context.Customers.AsNoTracking().ToListAsync();
        Assert.All(customers, c => Assert.Equal("NP", c.DefaultCountryCode));

        var outboundOrders = await context.OutboundOrders.AsNoTracking().Include(o => o.ShippingAddress).ToListAsync();
        Assert.All(outboundOrders, o =>
        {
            Assert.Equal("SIM-NCM", o.CarrierCode);
            Assert.NotNull(o.ShippingAddress);
            Assert.Equal("NP", o.ShippingAddress!.CountryCode);
        });
    }

    [Fact]
    public async Task DbInitializer_DefaultProfile_PreservesMultiCountrySeeding()
    {
        var dbName = $"multi-country-{Guid.NewGuid()}";
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            dbName);

        var initializer = new DbInitializer(context, new PasswordHasher(), NullLogger<DbInitializer>.Instance);
        await initializer.SeedAsync();

        var countries = await context.CountryProfiles.AsNoTracking().Select(c => c.CountryCode).ToListAsync();
        Assert.Contains("NP", countries);
        Assert.Contains("US", countries);

        var facilities = await context.Facilities.AsNoTracking().Select(f => f.FacilityCode).ToListAsync();
        Assert.Contains("FAC-ORD1", facilities);

        var currencies = await context.Currencies.AsNoTracking().Select(c => c.CurrencyCode).ToListAsync();
        Assert.Contains("USD", currencies);
        Assert.Contains("NPR", currencies);

        var carrierCodes = await context.CarrierMasters.AsNoTracking().Select(c => c.CarrierCode).ToListAsync();
        Assert.Contains("SIM-FEDEX", carrierCodes);
        Assert.Contains("SIM-UPS", carrierCodes);
    }

    [Fact]
    public async Task DbInitializer_SwitchingRegionProfiles_DoesNotCreateDuplicateActivePrimaryFacilityAccess()
    {
        var dbName = $"profile-switch-{Guid.NewGuid()}";
        using var context = TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff },
            dbName);

        var nepalConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seeding:RegionProfile"] = "NepalOnly"
            })
            .Build();

        var nepalInitializer = new DbInitializer(context, new PasswordHasher(), NullLogger<DbInitializer>.Instance, nepalConfig);
        await nepalInitializer.SeedAsync();

        var multiCountryInitializer = new DbInitializer(context, new PasswordHasher(), NullLogger<DbInitializer>.Instance);
        await multiCountryInitializer.SeedAsync();

        var client = await context.Clients.AsNoTracking().SingleAsync(c => c.AccountCode == "APEX-001");
        var accesses = await context.ClientFacilityAccesses
            .AsNoTracking()
            .Where(a => a.ClientId == client.Id && a.Status == FacilityAccessStatus.Active)
            .ToListAsync();

        Assert.Equal(2, accesses.Count);
        Assert.Single(accesses, a => a.PrimaryOperatingFacility);
    }
}
