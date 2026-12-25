using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;

namespace Warehouse3PL.WebApi.Controllers;

[AllowAnonymous]
[EnableRateLimiting("PublicTrackingPolicy")]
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
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        Response.Headers.Pragma = "no-cache";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";

        var view = await _fleetService.ResolvePublicTrackingByTokenAsync(token, cancellationToken);
        return view == null ? NotFound() : Ok(view);
    }
}
