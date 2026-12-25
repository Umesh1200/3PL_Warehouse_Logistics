using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.WebApi.Models;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize, Route("api/v1/analytics/monitoring")]
public sealed class MonitoringController(
    IMonitoringService monitoring,
    TransportationAnalyticsAuthorization authorization) : BaseApiController
{
    [HttpGet("overview"), HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> Overview(
        [FromQuery] TransportationScopeQuery query,
        [FromQuery] int windowDays = 30,
        CancellationToken ct = default)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.MonitoringView);
        return Ok(await monitoring.GetOverviewAsync(scope.ClientId, scope.FacilityId, windowDays, ct));
    }

    [HttpGet("rules"), HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> Rules([FromQuery] TransportationScopeQuery query, CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.MonitoringView);
        return Ok(await monitoring.GetRulesAsync(scope.ClientId, scope.FacilityId, ct));
    }

    [HttpPost("rules"), HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Create(MonitoringRuleRequest request, CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(request.ClientId, request.FacilityId, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        var scopedRequest = request with
        {
            ClientId = scope.ClientId ?? request.ClientId,
            FacilityId = scope.FacilityId ?? request.FacilityId
        };
        return Ok(await monitoring.CreateRuleAsync(scopedRequest, ct));
    }

    [HttpPut("rules/{id:guid}"), HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Update(Guid id, MonitoringRuleRequest request, CancellationToken ct)
    {
        // Authorize BOTH current persisted rule ownership and proposed updated scope
        await authorization.RequireMonitoringRuleAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        var scope = await authorization.ResolveAsync(request.ClientId, request.FacilityId, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        var scopedRequest = request with
        {
            ClientId = scope.ClientId ?? request.ClientId,
            FacilityId = scope.FacilityId ?? request.FacilityId
        };
        return Ok(await monitoring.UpdateRuleAsync(id, scopedRequest, ct));
    }

    [HttpPut("rules/{id:guid}/enabled"), HasPermission(Permissions.Analytics.MonitoringManage)]
    public async Task<IActionResult> Enabled(Guid id, [FromBody] bool enabled, CancellationToken ct)
    {
        await authorization.RequireMonitoringRuleAsync(id, ct, Permissions.Analytics.MonitoringManage, isMutation: true);
        return Ok(await monitoring.SetEnabledAsync(id, enabled, ct));
    }

    [HttpPost("rules/{id:guid}/evaluate")]
    public async Task<IActionResult> Evaluate(Guid id, CancellationToken ct)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        AnalyticsAuthorization.EnsureAnyPermission(caller, Permissions.Analytics.MonitoringEvaluate, Permissions.Analytics.MonitoringManage);
        await authorization.RequireMonitoringRuleAsync(id, ct, isMutation: true);
        return Ok(await monitoring.EvaluateAsync(id, ct));
    }

    [HttpPost("evaluate-scope")]
    public async Task<IActionResult> EvaluateScope([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] EvaluateScopeRequest? request = null, CancellationToken ct = default)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        AnalyticsAuthorization.EnsureAnyPermission(caller, Permissions.Analytics.MonitoringEvaluate, Permissions.Analytics.MonitoringManage);
        var scope = await authorization.ResolveAsync(request?.ClientId, request?.FacilityId, ct, isMutation: true);
        return Ok(await monitoring.EvaluateScopeAsync(scope.ClientId, scope.FacilityId, ct));
    }

    [HttpGet("alerts"), HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> Alerts(
        [FromQuery] TransportationScopeQuery query,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        [FromQuery] MonitoringAlertStatus? status = null,
        [FromQuery] MonitoringSeverity? severity = null,
        [FromQuery] string? category = null,
        [FromQuery] Guid? ruleId = null,
        [FromQuery] MonitoringMetric? metric = null,
        CancellationToken ct = default)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.MonitoringView);
        return Ok(await monitoring.GetAlertsAsync(scope.ClientId, scope.FacilityId, page, size, ct, status, severity, category, ruleId, metric));
    }

    [HttpGet("alerts/{id:guid}"), HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> AlertDetail(Guid id, CancellationToken ct)
    {
        await authorization.RequireMonitoringAlertAsync(id, ct, Permissions.Analytics.MonitoringView, isMutation: false);
        return Ok(await monitoring.GetAlertDetailAsync(id, ct));
    }

    [HttpPost("alerts/{id:guid}/acknowledge")]
    public async Task<IActionResult> Acknowledge(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] AcknowledgeRequest? request = null, CancellationToken ct = default)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        AnalyticsAuthorization.EnsureAnyPermission(caller, Permissions.Analytics.MonitoringAlertsManage, Permissions.Analytics.MonitoringManage);
        await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        return Ok(await monitoring.TransitionAsync(id, false, request?.Notes ?? "", ct));
    }

    [HttpPost("alerts/{id:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid id, [FromBody] ResolutionRequest request, CancellationToken ct)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        AnalyticsAuthorization.EnsureAnyPermission(caller, Permissions.Analytics.MonitoringAlertsManage, Permissions.Analytics.MonitoringManage);
        await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        return Ok(await monitoring.TransitionAsync(id, true, request.Notes ?? "", ct));
    }

    [HttpPost("alerts/{id:guid}/reopen")]
    public async Task<IActionResult> Reopen(Guid id, [FromBody] ReasonRequest request, CancellationToken ct)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        AnalyticsAuthorization.EnsureAnyPermission(caller, Permissions.Analytics.MonitoringAlertsManage, Permissions.Analytics.MonitoringManage);
        await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        return Ok(await monitoring.ReopenAlertAsync(id, request.Reason ?? "", ct));
    }

    [HttpPost("alerts/{id:guid}/dismiss")]
    public async Task<IActionResult> Dismiss(Guid id, [FromBody] ReasonRequest request, CancellationToken ct)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        AnalyticsAuthorization.EnsureAnyPermission(caller, Permissions.Analytics.MonitoringAlertsManage, Permissions.Analytics.MonitoringManage);
        await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        return Ok(await monitoring.DismissAlertAsync(id, request.Reason ?? "", ct));
    }

    [HttpGet("evaluations"), HasPermission(Permissions.Analytics.MonitoringView)]
    public async Task<IActionResult> Evaluations(
        [FromQuery] TransportationScopeQuery query,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        [FromQuery] Guid? ruleId = null,
        [FromQuery] string? outcome = null,
        CancellationToken ct = default)
    {
        var scope = await authorization.ResolveAsync(query.ClientId, query.FacilityId, ct, Permissions.Analytics.MonitoringView);
        return Ok(await monitoring.GetEvaluationHistoryAsync(scope.ClientId, scope.FacilityId, page, size, ruleId, outcome, ct));
    }

    public sealed record ResolutionRequest(string? Notes);
    public sealed record AcknowledgeRequest(string? Notes);
    public sealed record ReasonRequest(string? Reason);
    public sealed record EvaluateScopeRequest(Guid? ClientId, Guid? FacilityId);
}
