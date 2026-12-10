using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

/// <summary>
/// MDM-5.2 (F05 hardened): External Integration Connectors controller enforcing DB-authoritative
/// dual-resource authorization across BOTH the target IntegrationConnection AND the underlying
/// statutory document (CbmsStatutoryQueueEntry) or Shipment, including active ClientFacilityAccess,
/// facility assignment, legal entity compatibility, nullable scope compatibility, and header consistency.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/integrations/connectors")]
public sealed class ExternalConnectorsController : ControllerBase
{
    private static readonly string[] ViewPerms = [Permissions.Integrations.View, Permissions.Integrations.Manage];
    private static readonly string[] ManagePerms = [Permissions.Integrations.Manage];

    private readonly IExternalConnectorService _connectors;
    private readonly IIntegrationHubService _hub;
    private readonly IntegrationHubAuthorization _auth;
    private readonly IApplicationDbContext _db;

    public ExternalConnectorsController(
        IExternalConnectorService connectors,
        IIntegrationHubService hub,
        IntegrationHubAuthorization auth,
        IApplicationDbContext db)
    {
        _connectors = connectors;
        _hub = hub;
        _auth = auth;
        _db = db;
    }

    [HttpGet("catalog")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<ExternalConnectorDescriptorDto>>> GetCatalog(CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var includePlatform = caller.UserType == UserType.Staff;
        return Ok(_connectors.GetConnectorCatalog(includePlatform));
    }

    [HttpPost("cbms/enqueue/{cbmsQueueEntryId:guid}")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> EnqueueCbms(
        [FromRoute] Guid cbmsQueueEntryId,
        [FromBody] EnqueueCbmsSubmissionRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Only authorized Staff may enqueue statutory CBMS submissions.");

        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "CBMS statutory connector");

        // F05: Dual-resource authorization — authorize the underlying CBMS queue entry & scope compatibility
        var entry = await _db.CbmsStatutoryQueueEntries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.Id == cbmsQueueEntryId)
            .Select(e => new { e.Id, e.ClientId, e.FacilityId, e.LegalEntityId, e.SellerPanSnapshot })
            .FirstOrDefaultAsync(ct);
        if (entry == null) return NotFound();

        AuthorizeUnderlyingStatutoryResource(
            caller,
            resourceName: "CBMS queue entry",
            resourceClientId: entry.ClientId,
            resourceFacilityId: entry.FacilityId,
            connectionClientId: conn.ClientId,
            connectionFacilityId: conn.FacilityId);

        // F05-R01: Fail-closed mandatory active Nepal legal entity & facility-to-legal-entity compatibility
        var legalEntity = await _db.LegalEntities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(le => le.Id == entry.LegalEntityId && !le.IsDeleted && le.IsActive)
            .Select(le => new { le.CountryCode, le.TaxRegistrationNumber })
            .FirstOrDefaultAsync(ct);
        if (legalEntity == null ||
            !string.Equals(legalEntity.CountryCode, "NP", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(legalEntity.TaxRegistrationNumber, entry.SellerPanSnapshot, StringComparison.Ordinal))
        {
            throw new ForbiddenException("CBMS queue entry issuing legal entity is missing, inactive, non-Nepal, or does not match authoritative PAN configuration.");
        }

        if (entry.FacilityId.HasValue)
        {
            var facility = await _db.Facilities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(f => f.Id == entry.FacilityId.Value && !f.IsDeleted && f.IsActive)
                .Select(f => new { f.CountryCode, f.DefaultLegalEntityId })
                .FirstOrDefaultAsync(ct);
            if (facility == null || !string.Equals(facility.CountryCode, "NP", StringComparison.OrdinalIgnoreCase) ||
                (facility.DefaultLegalEntityId.HasValue && facility.DefaultLegalEntityId.Value != entry.LegalEntityId))
            {
                throw new ForbiddenException("CBMS queue entry facility is inactive, non-Nepal, or incompatible with the issuing legal entity.");
            }
        }

        var ev = await _connectors.EnqueueCbmsQueueEntryAsync(cbmsQueueEntryId, request, ct);
        return StatusCode(StatusCodes.Status201Created, ev);
    }

    [HttpPost("vcts/enqueue/{shipmentId:guid}")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> EnqueueVcts(
        [FromRoute] Guid shipmentId,
        [FromBody] EnqueueVctsSubmissionRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Only authorized Staff may enqueue statutory VCTS submissions.");

        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "VCTS statutory connector");

        // F05: Dual-resource authorization — authorize the underlying Shipment & scope compatibility
        var shipment = await _db.Shipments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.Id == shipmentId && !s.IsDeleted)
            .Select(s => new { s.Id, s.ClientId, s.FacilityId, s.IssuingLegalEntityId })
            .FirstOrDefaultAsync(ct);
        if (shipment == null) return NotFound();

        AuthorizeUnderlyingStatutoryResource(
            caller,
            resourceName: "VCTS shipment",
            resourceClientId: shipment.ClientId,
            resourceFacilityId: shipment.FacilityId,
            connectionClientId: conn.ClientId,
            connectionFacilityId: conn.FacilityId);

        // F05-R01: Fail-closed mandatory active Nepal legal entity & facility compatibility for VCTS
        if (!shipment.IssuingLegalEntityId.HasValue)
            throw new ForbiddenException("Shipment lacks a mandatory authoritative Nepal issuing legal entity.");

        var leOk = await _db.LegalEntities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(le => le.Id == shipment.IssuingLegalEntityId.Value &&
                            !le.IsDeleted && le.IsActive &&
                            le.CountryCode == "NP" &&
                            !string.IsNullOrWhiteSpace(le.TaxRegistrationNumber), ct);
        if (!leOk)
            throw new ForbiddenException("Shipment issuing legal entity is missing, inactive, non-Nepal, or lacks a registered PAN.");

        var facCompat = await _db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(f => f.Id == shipment.FacilityId && !f.IsDeleted && f.IsActive)
            .Select(f => new { f.CountryCode, f.DefaultLegalEntityId })
            .FirstOrDefaultAsync(ct);
        if (facCompat == null || !string.Equals(facCompat.CountryCode, "NP", StringComparison.OrdinalIgnoreCase) ||
            (facCompat.DefaultLegalEntityId.HasValue && facCompat.DefaultLegalEntityId.Value != shipment.IssuingLegalEntityId.Value))
        {
            throw new ForbiddenException("Shipment facility is inactive, non-Nepal, or incompatible with the issuing legal entity.");
        }

        var ev = await _connectors.EnqueueVctsShipmentAsync(shipmentId, request, ct);
        return StatusCode(StatusCodes.Status201Created, ev);
    }

    [HttpPost("nrb-fx/poll")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<PollNrbFxRatesResultDto>> PollNrbFx(
        [FromBody] PollNrbFxRatesRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Only authorized Staff may trigger NRB daily FX polling.");

        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "NRB FX polling connector");

        if (caller.HeaderFacilityId.HasValue && conn.FacilityId.HasValue && caller.HeaderFacilityId.Value != conn.FacilityId.Value)
            throw new ForbiddenException("X-Facility-Id header conflicts with target NRB FX connection facility scope.");
        if (caller.HeaderClientId.HasValue && conn.ClientId.HasValue && caller.HeaderClientId.Value != conn.ClientId.Value)
            throw new ForbiddenException("X-Tenant-Id/X-Client-Id header conflicts with target NRB FX connection client scope.");

        return Ok(await _connectors.PollNrbFxRatesAsync(request, ct));
    }

    private static void AuthorizeUnderlyingStatutoryResource(
        IntegrationHubAuthorization.VerifiedCaller caller,
        string resourceName,
        Guid resourceClientId,
        Guid? resourceFacilityId,
        Guid? connectionClientId,
        Guid? connectionFacilityId)
    {
        // 1. Connection-to-resource nullable scope compatibility (applies to ALL callers including SuperAdmin)
        if (connectionClientId.HasValue && connectionClientId.Value != resourceClientId)
        {
            throw new ForbiddenException($"{resourceName} ClientId does not match target integration connection client scope.");
        }

        if (connectionFacilityId.HasValue && (!resourceFacilityId.HasValue || connectionFacilityId.Value != resourceFacilityId.Value))
        {
            throw new ForbiddenException($"{resourceName} FacilityId does not match target integration connection facility scope.");
        }

        // 2. Request header consistency with target underlying resource
        if (caller.HeaderClientId.HasValue && caller.HeaderClientId.Value != resourceClientId)
        {
            throw new ForbiddenException($"X-Tenant-Id/X-Client-Id header does not match target {resourceName} client.");
        }

        if (caller.HeaderFacilityId.HasValue && (!resourceFacilityId.HasValue || caller.HeaderFacilityId.Value != resourceFacilityId.Value))
        {
            throw new ForbiddenException($"X-Facility-Id header does not match target {resourceName} facility.");
        }

        if (caller.IsSuperAdmin) return;

        // 3. Facility-scoped Staff confinement & active ClientFacilityAccess validation
        //    Prevents cross-client or cross-facility transmission even through a broader/global statutory connection!
        if (!caller.AssignedFacilityId.HasValue)
        {
            throw new ForbiddenException($"Staff caller has no authoritative facility assignment to transmit {resourceName}.");
        }

        if (!resourceFacilityId.HasValue || resourceFacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException($"Staff caller is not authorized to transmit {resourceName} outside their assigned facility.");
        }

        if (!caller.AllowedClientIdsForStaffFacility.Contains(resourceClientId))
        {
            throw new ForbiddenException($"Staff caller lacks active ClientFacilityAccess for target {resourceName} client.");
        }
    }
}
