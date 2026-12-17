using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.WebApi.Models;
namespace Warehouse3PL.WebApi.Controllers;
[Authorize,Route("api/v1/analytics/decisions")]
public sealed class DecisionIntelligenceController(IDecisionIntelligenceService decisions, TransportationAnalyticsAuthorization authorization) : BaseApiController
{
    [HttpGet("facilities/{facilityId:guid}/labor"),HasPermission(Permissions.Analytics.DecisionLaborView)]
    public async Task<IActionResult> Labor(Guid facilityId,[FromQuery] TransportationAnalyticsQuery query,CancellationToken ct)
    {
        if(query.ClientId.HasValue || query.FacilityId.HasValue && query.FacilityId!=facilityId)
            throw new ValidationException("scope","Labor advice is facility-wide and staff-only; omit clientId and use a matching facility filter.");
        var scope = await authorization.ResolveAsync(null, facilityId, ct, Permissions.Analytics.DecisionLaborView, allowClient: false);
        return Ok(await decisions.GetLaborAdviceAsync(scope.FacilityId ?? facilityId,query.Start,query.End,ct));
    }
    [HttpGet("carriers"),HasPermission(Permissions.Analytics.DecisionTransportationView)]
    public async Task<IActionResult> Carriers([FromQuery] CarrierDecisionQuery query,CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.DecisionTransportationView);
        return Ok(await decisions.GetCarrierAdviceAsync(query.CarrierCodes,query.Start,query.End,scope.ClientId,scope.FacilityId,query.ServiceLevel,ct));
    }
    [HttpGet("overview")]
    public async Task<IActionResult> Overview([FromQuery] CarrierDecisionQuery query, CancellationToken ct)
    {
        var scope = await authorization.ResolveAnyAsync(
            query.ClientId,
            query.FacilityId,
            ct,
            isMutation: false,
            allowClient: true,
            Permissions.Analytics.DecisionLaborView,
            Permissions.Analytics.DecisionTransportationView);
        return Ok(await decisions.GetConsolidatedOverviewAsync(
            scope.FacilityId,
            scope.ClientId,
            query.Start,
            query.End,
            query.ServiceLevel,
            query.CarrierCodes,
            ct));
    }

    public sealed class CarrierDecisionQuery : TransportationAnalyticsQuery
    {
        public string[] CarrierCodes {get;set;}=[];
        public CarrierServiceLevel? ServiceLevel {get;set;}
    }
}
