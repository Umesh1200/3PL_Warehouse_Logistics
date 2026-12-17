using System.Net;
namespace Warehouse3PL.UnitTests.Analytics;
public class DecisionIntelligenceApiTests(TransportationApiFixture fixture) : IClassFixture<TransportationApiFixture>
{
    [Fact]
    public async Task CarrierAdviceRequiresIndependentGrantAndConstrainedScope()
    {
        const string path="/api/v1/analytics/decisions/carriers?carrierCodes=FEDEX&startDateUtc=2026-11-01&endDateUtc=2026-11-30";
        var before=await fixture.Fingerprint();
        using var anonymous=await fixture.Get(path,null);Assert.Equal(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        using var operational=await fixture.Get(path,"client");Assert.Equal(HttpStatusCode.Forbidden,operational.StatusCode);
        using var result=await fixture.Get(path,"client-decisions");Assert.Equal(HttpStatusCode.OK,result.StatusCode);
        Assert.Equal(TransportationApiFixture.ClientA,(await result.Content.ReadFromJson()).GetProperty("clientId").GetGuid());
        using var foreign=await fixture.Get(path+$"&clientId={TransportationApiFixture.ClientB}","client-decisions");Assert.Equal(HttpStatusCode.Forbidden,foreign.StatusCode);
        using var inactive=await fixture.Get(path+$"&facilityId={TransportationApiFixture.Facility3}","client-decisions");Assert.Equal(HttpStatusCode.Forbidden,inactive.StatusCode);
        using var invalid=await fixture.Get(path+"&serviceLevel=999","client-decisions");Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
        using var noCandidates=await fixture.Get("/api/v1/analytics/decisions/carriers?startDateUtc=2026-11-01&endDateUtc=2026-11-30","client-decisions");Assert.Equal(HttpStatusCode.BadRequest,noCandidates.StatusCode);
        Assert.Equal(before,await fixture.Fingerprint());
    }
    [Fact]
    public async Task LaborAdviceRestrictsFacilityAndStaffAndKeepsEmptyForecastUnknown()
    {
        var path=$"/api/v1/analytics/decisions/facilities/{TransportationApiFixture.Facility1}/labor?startDateUtc=2026-11-01&endDateUtc=2026-11-30";
        using var client=await fixture.Get(path,"client-decisions");Assert.Equal(HttpStatusCode.Forbidden,client.StatusCode);
        using var staff=await fixture.Get(path,"staff-decisions");Assert.Equal(HttpStatusCode.OK,staff.StatusCode);
        var json=await staff.Content.ReadFromJson();Assert.Equal(TransportationApiFixture.Facility1,json.GetProperty("facilityId").GetGuid());
        using var foreign=await fixture.Get(path.Replace(TransportationApiFixture.Facility1.ToString(),TransportationApiFixture.Facility2.ToString()),"staff-decisions");Assert.Equal(HttpStatusCode.Forbidden,foreign.StatusCode);
        using var conflicting=await fixture.Get(path+$"&facilityId={TransportationApiFixture.Facility2}","staff-decisions");Assert.Equal(HttpStatusCode.BadRequest,conflicting.StatusCode);
    }

    [Fact]
    public async Task ConsolidatedOverviewEnforcesRbacDomainConfidentialityAndAdvisoryReadOnly()
    {
        var start = DateTime.UtcNow.AddDays(-7).ToString("yyyy-MM-dd");
        var end = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var path = $"/api/v1/analytics/decisions/overview?startDateUtc={start}&endDateUtc={end}";
        var before = await fixture.Fingerprint();

        using var anon = await fixture.Get(path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        using var noPerm = await fixture.Get(path, "client");
        Assert.Equal(HttpStatusCode.Forbidden, noPerm.StatusCode);

        using var foreignClient = await fixture.Get($"{path}&clientId={TransportationApiFixture.ClientB}", "client-decisions");
        Assert.Equal(HttpStatusCode.Forbidden, foreignClient.StatusCode);

        using var inactiveFac = await fixture.Get($"{path}&facilityId={TransportationApiFixture.Facility3}", "client-decisions");
        Assert.Equal(HttpStatusCode.Forbidden, inactiveFac.StatusCode);

        // Client with DecisionTransportationView gets scoped response with Staff-only domains strictly blocked
        using var clientOk = await fixture.Get(path, "client-decisions");
        Assert.Equal(HttpStatusCode.OK, clientOk.StatusCode);
        var clientJson = await clientOk.Content.ReadFromJson();
        Assert.True(clientJson.GetProperty("isAdvisoryOnly").GetBoolean());
        Assert.Equal(TransportationApiFixture.ClientA, clientJson.GetProperty("clientId").GetGuid());
        Assert.False(clientJson.TryGetProperty("laborPreview", out var lp) && lp.ValueKind != System.Text.Json.JsonValueKind.Null);

        var domains = clientJson.GetProperty("domainStatuses").EnumerateArray()
            .ToDictionary(d => d.GetProperty("domain").GetString()!, d => d.GetProperty("accessStatus").GetString()!);
        Assert.Equal("StaffOnlyRestricted", domains["Workforce"]);
        Assert.Equal("StaffOnlyRestricted", domains["SpaceAndSlotting"]);
        Assert.Equal("StaffOnlyRestricted", domains["Profitability"]);

        // Staff with DecisionLaborView and Facility1 receives LaborPreview when scoped to Facility1
        using var staffOk = await fixture.Get($"{path}&facilityId={TransportationApiFixture.Facility1}", "staff-decisions");
        Assert.Equal(HttpStatusCode.OK, staffOk.StatusCode);
        var staffJson = await staffOk.Content.ReadFromJson();
        Assert.True(staffJson.TryGetProperty("laborPreview", out var staffLabor) && staffLabor.ValueKind == System.Text.Json.JsonValueKind.Object);
        Assert.Equal(TransportationApiFixture.Facility1, staffLabor.GetProperty("facilityId").GetGuid());
        Assert.Equal(before, await fixture.Fingerprint());
    }
}
