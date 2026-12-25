using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Features.TaxMasters;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/tax-jurisdictions")]
[Tags("Tax Jurisdictions")]
public sealed class TaxJurisdictionsController : BaseApiController
{
    public sealed record CreateTaxJurisdictionRequest(
        string JurisdictionCode,
        string Name,
        string CountryCode,
        Guid? AdministrativeDivisionId,
        TaxJurisdictionLevel JurisdictionLevel,
        string? TaxAuthorityName,
        string DefaultCurrencyCode);

    public sealed record UpdateTaxJurisdictionRequest(
        string JurisdictionCode,
        string Name,
        string CountryCode,
        Guid? AdministrativeDivisionId,
        TaxJurisdictionLevel JurisdictionLevel,
        string? TaxAuthorityName,
        string DefaultCurrencyCode,
        long? ExpectedConfigRevision = null);

    public sealed record UpdateTaxJurisdictionStatusRequest(bool IsActive);

    [HttpGet]
    [HasAnyPermission(
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage,
        Permissions.Global.ViewLegalEntities,
        Permissions.Global.ManageLegalEntities,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates)]
    public async Task<ActionResult<IReadOnlyList<TaxJurisdictionDto>>> GetAll(
        [FromQuery] string? countryCode = null,
        [FromQuery] bool? isActive = null,
        CancellationToken cancellationToken = default)
        => Ok(await Mediator.Send(new GetTaxJurisdictionsQuery(countryCode, isActive), cancellationToken));

    [HttpGet("{id:guid}")]
    [HasAnyPermission(
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage,
        Permissions.Global.ViewLegalEntities,
        Permissions.Global.ManageLegalEntities,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxJurisdictionDto>> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await Mediator.Send(new GetTaxJurisdictionByIdQuery(id), cancellationToken);
        return result == null ? NotFound(new { message = $"TaxJurisdiction '{id}' not found." }) : Ok(result);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxJurisdictionDto>> Create(
        [FromBody] CreateTaxJurisdictionRequest request,
        CancellationToken cancellationToken = default)
    {
        var created = await Mediator.Send(new CreateTaxJurisdictionCommand(
            request.JurisdictionCode,
            request.Name,
            request.CountryCode,
            request.AdministrativeDivisionId,
            request.JurisdictionLevel,
            request.TaxAuthorityName,
            request.DefaultCurrencyCode), cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxJurisdictionDto>> Update(
        Guid id,
        [FromBody] UpdateTaxJurisdictionRequest request,
        CancellationToken cancellationToken = default)
    {
        var updated = await Mediator.Send(new UpdateTaxJurisdictionCommand(
            id,
            request.JurisdictionCode,
            request.Name,
            request.CountryCode,
            request.AdministrativeDivisionId,
            request.JurisdictionLevel,
            request.TaxAuthorityName,
            request.DefaultCurrencyCode,
            request.ExpectedConfigRevision), cancellationToken);

        return Ok(updated);
    }

    [HttpPatch("{id:guid}/status")]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<ActionResult<TaxJurisdictionDto>> UpdateStatus(
        Guid id,
        [FromBody] UpdateTaxJurisdictionStatusRequest request,
        CancellationToken cancellationToken = default)
        => Ok(await Mediator.Send(new UpdateTaxJurisdictionStatusCommand(id, request.IsActive), cancellationToken));

    [HttpDelete("{id:guid}")]
    [HasAnyPermission(Permissions.Global.ComplianceManage, Permissions.Billing.ManageRates)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        await Mediator.Send(new DeleteTaxJurisdictionCommand(id), cancellationToken);
        return NoContent();
    }
}
