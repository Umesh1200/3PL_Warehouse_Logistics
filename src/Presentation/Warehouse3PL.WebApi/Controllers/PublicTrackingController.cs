using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;

namespace Warehouse3PL.WebApi.Controllers;

[AllowAnonymous]
[Route("api/v1/public-tracking")]
[Tags("Public Tracking (MDM-4.2)")]
public sealed class PublicTrackingController : BaseApiController
{
    private readonly IFleetDispatchService _fleetService;

    public PublicTrackingController(IFleetDispatchService fleetService)
    {
        _fleetService = fleetService;
    }

    [HttpGet("{token}")]
    [ProducesResponseType(typeof(PublicTrackingViewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PublicTrackingViewDto>> GetByToken(string token, CancellationToken cancellationToken = default)
    {
        var view = await _fleetService.ResolvePublicTrackingByTokenAsync(token, cancellationToken);
        return view == null ? NotFound() : Ok(view);
    }
}
