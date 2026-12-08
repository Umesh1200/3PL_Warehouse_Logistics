using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/integrations")]
public sealed class IntegrationCredentialsController : ControllerBase
{
    private static readonly string[] CredViewPerms = [Permissions.Integrations.CredentialsView, Permissions.Integrations.CredentialsManage, Permissions.Integrations.CredentialsRotate, Permissions.Integrations.View, Permissions.Integrations.Manage];
    private static readonly string[] CredManagePerms = [Permissions.Integrations.CredentialsManage, Permissions.Integrations.Manage];
    private static readonly string[] CredRotatePerms = [Permissions.Integrations.CredentialsRotate, Permissions.Integrations.CredentialsManage, Permissions.Integrations.Manage];

    private readonly ICredentialVaultService _vault;
    private readonly IIntegrationHubService _hub;
    private readonly IntegrationHubAuthorization _auth;

    public IntegrationCredentialsController(
        ICredentialVaultService vault,
        IIntegrationHubService hub,
        IntegrationHubAuthorization auth)
    {
        _vault = vault;
        _hub = hub;
        _auth = auth;
    }

    [HttpGet("vault/status")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.CredentialsView, Permissions.Integrations.CredentialsManage, Permissions.Integrations.CredentialsRotate, Permissions.Integrations.Manage)]
    public async Task<ActionResult<VaultHealthStatusDto>> GetVaultStatus(CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredViewPerms, ct);
        if (caller.UserType != Warehouse3PL.Domain.Enums.UserType.Staff ||
            (!caller.IsSuperAdmin && !caller.AssignedFacilityId.HasValue))
        {
            throw new Warehouse3PL.Domain.Exceptions.ForbiddenException("Only authorized Staff accounts may inspect platform credential vault status.");
        }
        return Ok(await _vault.GetVaultHealthStatusAsync(ct));
    }

    [HttpPost("connections/{connectionId:guid}/credentials/health")]
    [HasAnyPermission(Permissions.Integrations.CredentialsView, Permissions.Integrations.CredentialsManage, Permissions.Integrations.CredentialsRotate, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<CredentialHealthCheckResultDto>>> CheckCredentialsHealth(
        [FromRoute] Guid connectionId,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "vaulted credentials health");
        return Ok(await _vault.CheckConnectionCredentialsHealthAsync(connectionId, ct));
    }

    [HttpGet("connections/{connectionId:guid}/credentials")]
    [HasAnyPermission(Permissions.Integrations.CredentialsView, Permissions.Integrations.CredentialsManage, Permissions.Integrations.CredentialsRotate, Permissions.Integrations.View)]
    public async Task<ActionResult<IReadOnlyList<VaultedCredentialDto>>> ListCredentials([FromRoute] Guid connectionId, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "vaulted credentials");
        return Ok(await _vault.GetCredentialsAsync(connectionId, ct));
    }

    [HttpPost("connections/{connectionId:guid}/credentials")]
    [HasAnyPermission(Permissions.Integrations.CredentialsManage, Permissions.Integrations.Manage)]
    public async Task<ActionResult<VaultedCredentialDto>> StoreCredential(
        [FromRoute] Guid connectionId,
        [FromBody] StoreVaultedCredentialRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredManagePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "vaulted credential");
        var created = await _vault.StoreCredentialAsync(connectionId, request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPost("connections/{connectionId:guid}/credentials/rotate")]
    [HasAnyPermission(Permissions.Integrations.CredentialsRotate, Permissions.Integrations.CredentialsManage)]
    public async Task<ActionResult<VaultedCredentialDto>> RotateCredential(
        [FromRoute] Guid connectionId,
        [FromBody] RotateVaultedCredentialRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredRotatePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "vaulted credential rotation");
        return Ok(await _vault.RotateCredentialAsync(connectionId, request, ct));
    }

    [HttpPost("connections/{connectionId:guid}/credentials/{credentialId:guid}/promote")]
    [HasAnyPermission(Permissions.Integrations.CredentialsRotate, Permissions.Integrations.CredentialsManage)]
    public async Task<ActionResult<VaultedCredentialDto>> PromoteCredential(
        [FromRoute] Guid connectionId,
        [FromRoute] Guid credentialId,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredRotatePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "vaulted credential promotion");
        return Ok(await _vault.PromoteSecondaryToPrimaryAsync(connectionId, credentialId, ct));
    }

    [HttpPost("connections/{connectionId:guid}/credentials/{credentialId:guid}/revoke")]
    [HasAnyPermission(Permissions.Integrations.CredentialsManage, Permissions.Integrations.CredentialsRotate)]
    public async Task<ActionResult<VaultedCredentialDto>> RevokeCredential(
        [FromRoute] Guid connectionId,
        [FromRoute] Guid credentialId,
        [FromBody] RevokeVaultedCredentialRequest? request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(CredRotatePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "vaulted credential revocation");
        return Ok(await _vault.RevokeCredentialAsync(connectionId, credentialId, request?.Reason, ct));
    }

    [HttpGet("connections/{connectionId:guid}/credentials/audit-logs")]
    [HasAnyPermission(Permissions.Integrations.CredentialsView, Permissions.Integrations.CredentialsManage, Permissions.Integrations.CredentialsRotate, Permissions.Integrations.View)]
    public async Task<ActionResult<IReadOnlyList<SecretAccessAuditLogDto>>> GetAuditLogs(
        [FromRoute] Guid connectionId,
        [FromQuery] Guid? credentialId,
        [FromQuery] int limit = 100,
        CancellationToken ct = default)
    {
        var caller = await _auth.VerifyCallerAsync(CredViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "secret access audit logs");
        return Ok(await _vault.GetAuditLogsAsync(connectionId, credentialId, limit, ct));
    }
}
