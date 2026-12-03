using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Features.TaxMasters;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/client-tax-profiles")]
[Tags("Client Tax Profiles")]
public sealed class ClientTaxProfilesController : BaseApiController
{
    public sealed record CreateClientTaxProfileRequest(
        Guid ClientId,
        Guid TaxJurisdictionId,
        string CountryCode,
        TaxIdentifierType TaxIdentifierType,
        string? TaxRegistrationNumber,
        TaxExemptionStatus ExemptionStatus,
        string? ExemptionCertificateNumber,
        DateTime? ExemptionCertificateExpiresAtUtc,
        DateTime EffectiveFromUtc,
        DateTime? EffectiveToUtc,
        bool IsDefaultForJurisdiction = true);

    public sealed record UpdateClientTaxProfileRequest(
        Guid TaxJurisdictionId,
        string CountryCode,
        TaxIdentifierType TaxIdentifierType,
        string? TaxRegistrationNumber,
        TaxExemptionStatus ExemptionStatus,
        string? ExemptionCertificateNumber,
        DateTime? ExemptionCertificateExpiresAtUtc,
        DateTime EffectiveFromUtc,
        DateTime? EffectiveToUtc,
        bool IsDefaultForJurisdiction,
        long? ExpectedConfigRevision = null);

    public sealed record UpdateClientTaxProfileStatusRequest(bool IsActive);

    [HttpGet]
    [HasAnyPermission(
        Permissions.Clients.View,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates,
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<IReadOnlyList<ClientTaxProfileDto>>> GetAll(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? taxJurisdictionId = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] DateTime? effectiveAtUtc = null,
        CancellationToken cancellationToken = default)
        => Ok(await Mediator.Send(new GetClientTaxProfilesQuery(clientId, taxJurisdictionId, isActive, effectiveAtUtc), cancellationToken));

    [HttpGet("{id:guid}")]
    [HasAnyPermission(
        Permissions.Clients.View,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates,
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<ClientTaxProfileDto>> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await Mediator.Send(new GetClientTaxProfileByIdQuery(id), cancellationToken);
        return result == null ? NotFound(new { message = $"ClientTaxProfile '{id}' not found." }) : Ok(result);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Clients.Edit, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<ClientTaxProfileDto>> Create(
        [FromBody] CreateClientTaxProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        var created = await Mediator.Send(new CreateClientTaxProfileCommand(
            request.ClientId,
            request.TaxJurisdictionId,
            request.CountryCode,
            request.TaxIdentifierType,
            request.TaxRegistrationNumber,
            request.ExemptionStatus,
            request.ExemptionCertificateNumber,
            request.ExemptionCertificateExpiresAtUtc,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.IsDefaultForJurisdiction), cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Clients.Edit, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<ClientTaxProfileDto>> Update(
        Guid id,
        [FromBody] UpdateClientTaxProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        var updated = await Mediator.Send(new UpdateClientTaxProfileCommand(
            id,
            request.TaxJurisdictionId,
            request.CountryCode,
            request.TaxIdentifierType,
            request.TaxRegistrationNumber,
            request.ExemptionStatus,
            request.ExemptionCertificateNumber,
            request.ExemptionCertificateExpiresAtUtc,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.IsDefaultForJurisdiction,
            request.ExpectedConfigRevision), cancellationToken);

        return Ok(updated);
    }

    [HttpPatch("{id:guid}/status")]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Clients.Edit, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<ClientTaxProfileDto>> UpdateStatus(
        Guid id,
        [FromBody] UpdateClientTaxProfileStatusRequest request,
        CancellationToken cancellationToken = default)
        => Ok(await Mediator.Send(new UpdateClientTaxProfileStatusCommand(id, request.IsActive), cancellationToken));

    [HttpDelete("{id:guid}")]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Clients.Edit, Permissions.Global.ComplianceManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        await Mediator.Send(new DeleteClientTaxProfileCommand(id), cancellationToken);
        return NoContent();
    }
}
