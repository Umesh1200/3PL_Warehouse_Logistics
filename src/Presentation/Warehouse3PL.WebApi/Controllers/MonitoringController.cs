using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.WebApi.Models;
namespace Warehouse3PL.WebApi.Controllers;
[Authorize,Route("api/v1/analytics/monitoring")]
public sealed class MonitoringController(IMonitoringService monitoring, TransportationAnalyticsAuthorization authorization) : BaseApiController
{
    [HttpGet("rules"),HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> Rules([FromQuery] TransportationScopeQuery query,CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.MonitoringView);
        return Ok(await monitoring.GetRulesAsync(scope.ClientId,scope.FacilityId,ct));
    }
    [HttpPost("rules"),HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Create(MonitoringRuleRequest request,CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(request.ClientId, request.FacilityId, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        var scopedRequest = request with
        {
            ClientId = scope.ClientId ?? request.ClientId,
            FacilityId = scope.FacilityId ?? request.FacilityId
        };
        return Ok(await monitoring.CreateRuleAsync(scopedRequest,ct));
    }
    [HttpPut("rules/{id:guid}"),HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Update(Guid id,MonitoringRuleRequest request,CancellationToken ct)
    {
        // Authorize BOTH current persisted rule ownership and proposed updated scope
        await authorization.RequireMonitoringRuleAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        var scope = await authorization.ResolveAsync(request.ClientId, request.FacilityId, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        var scopedRequest = request with
        {
            ClientId = scope.ClientId ?? request.ClientId,
            FacilityId = scope.FacilityId ?? request.FacilityId
        };
        return Ok(await monitoring.UpdateRuleAsync(id,scopedRequest,ct));
    }
    [HttpPut("rules/{id:guid}/enabled"),HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Enabled(Guid id,[FromBody] bool enabled,CancellationToken ct)
    {
        await authorization.RequireMonitoringRuleAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        return Ok(await monitoring.SetEnabledAsync(id,enabled,ct));
    }
    [HttpPost("rules/{id:guid}/evaluate"),HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Evaluate(Guid id,CancellationToken ct)
    {
        await authorization.RequireMonitoringRuleAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        return Ok(await monitoring.EvaluateAsync(id,ct));
    }
    [HttpGet("alerts"),HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> Alerts([FromQuery] TransportationScopeQuery query,int page=1,int size=50,CancellationToken ct=default)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.MonitoringView);
        return Ok(await monitoring.GetAlertsAsync(scope.ClientId,scope.FacilityId,page,size,ct));
    }
    [HttpPost("alerts/{id:guid}/acknowledge"),HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Acknowledge(Guid id,CancellationToken ct)
    {
        await authorization.RequireMonitoringAlertAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        return Ok(await monitoring.TransitionAsync(id,false,"",ct));
    }
    [HttpPost("alerts/{id:guid}/resolve"),HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Resolve(Guid id,[FromBody] ResolutionRequest request,CancellationToken ct)
    {
        await authorization.RequireMonitoringAlertAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        return Ok(await monitoring.TransitionAsync(id,true,request.Notes??"",ct));
    }
    public sealed record ResolutionRequest(string? Notes);
}
