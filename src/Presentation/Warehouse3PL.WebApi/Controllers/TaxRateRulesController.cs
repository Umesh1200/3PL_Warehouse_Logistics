using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Features.TaxMasters;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/tax-rate-rules")]
[Tags("Tax Rate Rules")]
public sealed class TaxRateRulesController : BaseApiController
{
    public sealed record CreateTaxRateRuleRequest(
        Guid TaxJurisdictionId,
        Guid? LegalEntityId,
        string RuleCode,
        string RuleName,
        TaxType TaxType,
        TaxExemptionStatus ExemptionTreatment,
        TaxCalculationBasis CalculationBasis,
        decimal RatePercentage,
        string? ApplicableActivityCategory,
        DateTime EffectiveFromUtc,
        DateTime? EffectiveToUtc,
        string? StatutoryReference);

    public sealed record UpdateTaxRateRuleRequest(
        Guid TaxJurisdictionId,
        Guid? LegalEntityId,
        string RuleCode,
        string RuleName,
        TaxType TaxType,
        TaxExemptionStatus ExemptionTreatment,
        TaxCalculationBasis CalculationBasis,
        decimal RatePercentage,
        string? ApplicableActivityCategory,
        DateTime EffectiveFromUtc,
        DateTime? EffectiveToUtc,
        string? StatutoryReference,
        long? ExpectedConfigRevision = null);

    public sealed record UpdateTaxRateRuleStatusRequest(bool IsActive);

    [HttpGet]
    [HasAnyPermission(
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage,
        Permissions.Global.ViewLegalEntities,
        Permissions.Global.ManageLegalEntities,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates)]
    public async Task<ActionResult<IReadOnlyList<TaxRateRuleDto>>> GetAll(
        [FromQuery] Guid? taxJurisdictionId = null,
        [FromQuery] Guid? legalEntityId = null,
        [FromQuery] TaxType? taxType = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] DateTime? effectiveAtUtc = null,
        CancellationToken cancellationToken = default)
        => Ok(await Mediator.Send(new GetTaxRateRulesQuery(taxJurisdictionId, legalEntityId, taxType, isActive, effectiveAtUtc), cancellationToken));

    [HttpGet("{id:guid}")]
    [HasAnyPermission(
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage,
        Permissions.Global.ViewLegalEntities,
        Permissions.Global.ManageLegalEntities,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxRateRuleDto>> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await Mediator.Send(new GetTaxRateRuleByIdQuery(id), cancellationToken);
        return result == null ? NotFound(new { message = $"TaxRateRule '{id}' not found." }) : Ok(result);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxRateRuleDto>> Create(
        [FromBody] CreateTaxRateRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        var created = await Mediator.Send(new CreateTaxRateRuleCommand(
            request.TaxJurisdictionId,
            request.LegalEntityId,
            request.RuleCode,
            request.RuleName,
            request.TaxType,
            request.ExemptionTreatment,
            request.CalculationBasis,
            request.RatePercentage,
            request.ApplicableActivityCategory,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.StatutoryReference), cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxRateRuleDto>> Update(
        Guid id,
        [FromBody] UpdateTaxRateRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        var updated = await Mediator.Send(new UpdateTaxRateRuleCommand(
            id,
            request.TaxJurisdictionId,
            request.LegalEntityId,
            request.RuleCode,
            request.RuleName,
            request.TaxType,
            request.ExemptionTreatment,
            request.CalculationBasis,
            request.RatePercentage,
            request.ApplicableActivityCategory,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.StatutoryReference,
            request.ExpectedConfigRevision), cancellationToken);

        return Ok(updated);
    }

    [HttpPatch("{id:guid}/status")]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxRateRuleDto>> UpdateStatus(
        Guid id,
        [FromBody] UpdateTaxRateRuleStatusRequest request,
        CancellationToken cancellationToken = default)
        => Ok(await Mediator.Send(new UpdateTaxRateRuleStatusCommand(id, request.IsActive), cancellationToken));

    [HttpDelete("{id:guid}")]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        await Mediator.Send(new DeleteTaxRateRuleCommand(id), cancellationToken);
        return NoContent();
    }
}
