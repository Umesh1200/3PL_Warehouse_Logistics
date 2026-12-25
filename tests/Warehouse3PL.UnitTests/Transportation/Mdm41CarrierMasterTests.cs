using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.Infrastructure.Services.Shipping;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Transportation;

public class Mdm41CarrierMasterTests
{
    private static ApplicationDbContext CreateDb()
        => TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = ["SuperAdmin"] },
            $"mdm41-tests-{Guid.NewGuid()}");

    [Fact]
    public async Task ExternalConnector_IsGatedUnderMdm52_OnActivateAndAdapterResolution()
    {
        await using var db = CreateDb();
        await ReferenceCatalogSeeder.SeedAsync(db);

        var service = new CarrierMasterService(db);
        var factory = new CarrierAdapterFactory(db, service, NullLogger<SimulatedCarrierService>.Instance);

        var created = await service.CreateCarrierAsync(new CreateCarrierMasterRequest(
            CarrierCode: "NP-DHL-EXT",
            Name: "DHL Express External",
            Mode: CarrierMode.Courier,
            IntegrationMode: CarrierIntegrationMode.ExternalConnector,
            DefaultCurrencyCode: "NPR",
            CountryCode: "NP"));

        var actEx = await Assert.ThrowsAsync<DomainException>(() => service.ActivateCarrierAsync(created.Id));
        Assert.Equal("EXTERNAL_CARRIER_CONNECTOR_DEFERRED", actEx.Code);

        var entity = await db.CarrierMasters.FirstAsync(c => c.Id == created.Id);
        var adapterEx = Assert.Throws<DomainException>(() => factory.GetAdapter(entity));
        Assert.Equal("EXTERNAL_CARRIER_CONNECTOR_DEFERRED", adapterEx.Code);
    }

    [Fact]
    public async Task DynamicCarrier_ZoneAndRateAgreement_ResolvesDeterministically()
    {
        await using var db = CreateDb();
        await ReferenceCatalogSeeder.SeedAsync(db);
        var facility = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-KTM1",
            Name = "Kathmandu Hub",
            CountryCode = "NP",
            Timezone = "Asia/Kathmandu",
            IsActive = true
        };
        var client = new Client
        {
            Id = Guid.NewGuid(),
            AccountCode = "CLI-NP",
            CompanyName = "Himalayan Retail",
            Currency = "NPR",
            Status = ClientStatus.Active
        };
        db.Facilities.Add(facility);
        db.Clients.Add(client);
        await db.SaveChangesAsync();

        var service = new CarrierMasterService(db);
        var factory = new CarrierAdapterFactory(db, service, NullLogger<SimulatedCarrierService>.Instance);

        var carrier = await service.CreateCarrierAsync(new CreateCarrierMasterRequest(
            CarrierCode: "NP-PATHAO",
            Name: "Pathao Parcel NP",
            Mode: CarrierMode.Courier,
            IntegrationMode: CarrierIntegrationMode.Simulated,
            DefaultCurrencyCode: "NPR",
            CountryCode: "NP",
            FacilityId: facility.Id,
            ClientId: client.Id));
        await service.ActivateCarrierAsync(carrier.Id);

        var svc = await service.AddServiceAsync(carrier.Id, new UpsertCarrierServiceRequest(
            ServiceCode: "KTM-EXP",
            ServiceName: "Kathmandu Express",
            ServiceLevel: CarrierServiceLevel.NextDayAir,
            TransitDaysMin: 1,
            TransitDaysMax: 1,
            IsGuaranteed: true));

        var zone = await service.CreateZoneAsync(new CreateShippingZoneRequest(
            ZoneCode: "NP-KTM-METRO",
            Name: "Kathmandu Valley Metro",
            CountryCode: "NP",
            ZoneType: ShippingZoneType.Metro,
            CarrierMasterId: carrier.Id,
            OriginFacilityId: facility.Id,
            DefaultTransitDays: 1));

        await service.AddZoneRuleAsync(zone.Id, new CreateShippingZoneRuleRequest(
            DestinationCountryCode: "NP",
            DestinationStateOrProvince: "Bagmati",
            PostalCodePrefix: "446",
            DestinationCity: "Kathmandu",
            Priority: 10));

        await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            CarrierCode: carrier.CarrierCode,
            AgreementCode: "AGR-NP-01",
            Name: "Pathao KTM Metro Agreement",
            BaseRate: 120m,
            Currency: "NPR",
            UnitOfMeasure: "KG",
            RateModel: RateModelType.PerUnit,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            CarrierServiceLevel: CarrierServiceLevel.NextDayAir,
            CarrierMasterId: carrier.Id,
            CarrierServiceId: svc.Id,
            ShippingZoneId: zone.Id,
            FacilityId: facility.Id,
            ClientId: client.Id,
            MinimumCharge: 300m,
            DimensionalWeightDivisor: 5000m,
            WeightRoundingIncrement: 0.5m));

        var resolution = await factory.ResolveCarrierAndRateAsync(new CarrierRateResolutionRequest(
            CarrierCode: "NP-PATHAO",
            FacilityId: facility.Id,
            ClientId: client.Id,
            DestinationCountryCode: "NP",
            DestinationStateOrProvince: "Bagmati",
            DestinationPostalCode: "44600",
            DestinationCity: "Kathmandu",
            WeightKg: 2.2m,
            LengthCm: 20m,
            WidthCm: 20m,
            HeightCm: 20m));

        Assert.NotNull(resolution.ResolvedZone);
        Assert.Equal("NP-KTM-METRO", resolution.ResolvedZone!.ZoneCode);
        var quote = Assert.Single(resolution.Quotes);
        Assert.Equal("NPR", quote.Currency);
        Assert.Equal("AGR-NP-01", quote.AgreementCode);
        Assert.False(quote.IsSimulatedFallback);
        // 2.2kg rounded up to 0.5kg step -> 2.5kg * 120 = 300 NPR
        Assert.Equal(300m, quote.TotalAmount);

        // Also verify IShippingCarrierService adapter resolves dynamically
        var adapter = await factory.GetAdapterAsync("NP-PATHAO", facility.Id, client.Id);
        var quotes = await adapter.GetRatesAsync(new CarrierRateRequest
        {
            ClientId = client.Id,
            FacilityId = facility.Id,
            DestinationAddress = new CarrierAddress { CountryCode = "NP", StateOrProvince = "Bagmati", PostalCode = "44600", City = "Kathmandu" },
            Parcel = new CarrierParcel { PackageNumber = "PKG-1", WeightKg = 4.0m },
            PreferredCarrierCode = "NP-PATHAO"
        });
        var liveQuote = Assert.Single(quotes);
        Assert.Equal(480m, liveQuote.TotalAmount);
        Assert.Equal("NPR", liveQuote.Currency);
    }

    [Fact]
    public async Task ResolveCarrierAndRateAsync_ExcludesMismatchedServiceLevelAgreement_AndMatchesAllServicesOrExact()
    {
        await using var db = CreateDb();
        await ReferenceCatalogSeeder.SeedAsync(db);
        var facility = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-US1",
            Name = "Chicago Hub",
            CountryCode = "US",
            Timezone = "America/Chicago",
            IsActive = true
        };
        var client = new Client
        {
            Id = Guid.NewGuid(),
            AccountCode = "CLI-US",
            CompanyName = "Midwest Retail",
            Currency = "USD",
            Status = ClientStatus.Active
        };
        db.Facilities.Add(facility);
        db.Clients.Add(client);
        await db.SaveChangesAsync();

        var service = new CarrierMasterService(db);
        var factory = new CarrierAdapterFactory(db, service, NullLogger<SimulatedCarrierService>.Instance);

        var carrier = await service.CreateCarrierAsync(new CreateCarrierMasterRequest(
            CarrierCode: "SL-TEST",
            Name: "Service Level Carrier",
            Mode: CarrierMode.Parcel,
            IntegrationMode: CarrierIntegrationMode.Simulated,
            DefaultCurrencyCode: "USD"));
        await service.ActivateCarrierAsync(carrier.Id);

        await service.AddServiceAsync(carrier.Id, new UpsertCarrierServiceRequest(
            ServiceCode: "EXP",
            ServiceName: "Express Air",
            ServiceLevel: CarrierServiceLevel.NextDayAir,
            TransitDaysMin: 1,
            TransitDaysMax: 1,
            IsGuaranteed: true));

        // 1. Agreement scoped to StandardGround (1) must NOT match NextDayAir (2) service
        await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            CarrierCode: carrier.CarrierCode,
            AgreementCode: "AGR-GROUND-ONLY",
            Name: "Ground Only",
            BaseRate: 15m,
            Currency: "USD",
            UnitOfMeasure: "KG",
            RateModel: RateModelType.PerUnit,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            CarrierServiceLevel: CarrierServiceLevel.StandardGround,
            CarrierMasterId: carrier.Id,
            FacilityId: facility.Id));

        var mismatchResolution = await factory.ResolveCarrierAndRateAsync(new CarrierRateResolutionRequest(
            CarrierCode: "SL-TEST",
            FacilityId: facility.Id,
            ClientId: client.Id,
            DestinationCountryCode: "US",
            DestinationStateOrProvince: null,
            DestinationPostalCode: "60601",
            DestinationCity: null,
            WeightKg: 4m));

        var fallbackQuote = Assert.Single(mismatchResolution.Quotes);
        Assert.True(fallbackQuote.IsSimulatedFallback);
        Assert.Null(fallbackQuote.AgreementId);
        Assert.Null(fallbackQuote.AgreementCode);

        // 2. All-services agreement (CarrierServiceLevel = null) matches NextDayAir service
        await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            CarrierCode: carrier.CarrierCode,
            AgreementCode: "AGR-ALL-SVC",
            Name: "All Services",
            BaseRate: 25m,
            Currency: "USD",
            UnitOfMeasure: "KG",
            RateModel: RateModelType.PerUnit,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            CarrierServiceLevel: null,
            CarrierMasterId: carrier.Id,
            FacilityId: facility.Id));

        var allSvcResolution = await factory.ResolveCarrierAndRateAsync(new CarrierRateResolutionRequest(
            CarrierCode: "SL-TEST",
            FacilityId: facility.Id,
            ClientId: client.Id,
            DestinationCountryCode: "US",
            DestinationStateOrProvince: null,
            DestinationPostalCode: "60601",
            DestinationCity: null,
            WeightKg: 4m));

        var matchedAllQuote = Assert.Single(allSvcResolution.Quotes);
        Assert.False(matchedAllQuote.IsSimulatedFallback);
        Assert.Equal("AGR-ALL-SVC", matchedAllQuote.AgreementCode);
        Assert.Equal(100m, matchedAllQuote.TotalAmount);
    }
}
