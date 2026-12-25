using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.TaxMasters;

public sealed record GetClientTaxProfilesQuery(
    Guid? ClientId = null,
    Guid? TaxJurisdictionId = null,
    bool? IsActive = null,
    DateTime? EffectiveAtUtc = null) : IRequest<IReadOnlyList<ClientTaxProfileDto>>;

public sealed record GetClientTaxProfileByIdQuery(Guid Id) : IRequest<ClientTaxProfileDto?>;

public sealed record CreateClientTaxProfileCommand(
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
    bool IsDefaultForJurisdiction = true) : IRequest<ClientTaxProfileDto>;

public sealed record UpdateClientTaxProfileCommand(
    Guid Id,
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
    long? ExpectedConfigRevision = null) : IRequest<ClientTaxProfileDto>;

public sealed record UpdateClientTaxProfileStatusCommand(Guid Id, bool IsActive) : IRequest<ClientTaxProfileDto>;

public sealed record DeleteClientTaxProfileCommand(Guid Id) : IRequest<Unit>;

public sealed class CreateClientTaxProfileCommandValidator : AbstractValidator<CreateClientTaxProfileCommand>
{
    public CreateClientTaxProfileCommandValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.TaxJurisdictionId).NotEmpty();
        RuleFor(x => x.CountryCode).NotEmpty().Length(2).Matches("^[A-Za-z]{2}$");
        RuleFor(x => x.TaxRegistrationNumber).MaximumLength(50);
        RuleFor(x => x.ExemptionCertificateNumber).MaximumLength(80);
    }
}

public sealed class UpdateClientTaxProfileCommandValidator : AbstractValidator<UpdateClientTaxProfileCommand>
{
    public UpdateClientTaxProfileCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.TaxJurisdictionId).NotEmpty();
        RuleFor(x => x.CountryCode).NotEmpty().Length(2).Matches("^[A-Za-z]{2}$");
        RuleFor(x => x.TaxRegistrationNumber).MaximumLength(50);
        RuleFor(x => x.ExemptionCertificateNumber).MaximumLength(80);
    }
}

internal static class ClientTaxProfileAuthorizationHelper
{
    private static readonly string[] PlatformFinancialReadPerms =
    [
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates
    ];

    private static readonly string[] PlatformFinancialMutatePerms =
    [
        Permissions.Global.ComplianceManage,
        Permissions.Billing.ManageRates
    ];

    private static readonly string[] StaffReadPerms =
    [
        Permissions.Clients.View,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates,
        Permissions.Global.ComplianceView,
        Permissions.Global.ComplianceManage
    ];

    private static readonly string[] StaffMutatePerms =
    [
        Permissions.Billing.ManageRates,
        Permissions.Clients.Edit,
        Permissions.Global.ComplianceManage
    ];

    private static readonly string[] ClientReadPerms =
    [
        Permissions.Billing.View,
        Permissions.Clients.View
    ];

    public static async Task<PartnerMasterAuthorization.AuthorizedRecordScope> AuthorizeReadAsync(
        PartnerMasterAuthorization partnerAuth,
        ICurrentUserContext currentUser,
        Guid? requestedClientId,
        CancellationToken cancellationToken)
    {
        var caller = await partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);
        partnerAuth.EnsureNoConflictingTenantHeader(requestedClientId);

        if (caller.UserType == UserType.Client)
        {
            return await partnerAuth.AuthorizeRecordAccessAsync(
                requestedClientId,
                allowClientSelf: true,
                PartnerAccessMode.Read,
                StaffReadPerms,
                ClientReadPerms,
                cancellationToken);
        }

        EnsureStaffHasAnyPermission(caller, currentUser, StaffReadPerms);

        if (caller.IsSuperAdmin)
        {
            return new PartnerMasterAuthorization.AuthorizedRecordScope(
                caller,
                requestedClientId is { } rc && rc != Guid.Empty ? rc : currentUser.RequestedTenantId,
                null);
        }

        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            // Preserve explicitly authorized platform-wide financial administration without a facility assignment.
            if (HasAnyDbBackedPermission(caller, currentUser, PlatformFinancialReadPerms))
            {
                return new PartnerMasterAuthorization.AuthorizedRecordScope(
                    caller,
                    requestedClientId is { } rc && rc != Guid.Empty ? rc : currentUser.RequestedTenantId,
                    null);
            }

            throw new ForbiddenException("Non-SuperAdmin Staff user lacks assigned facility scope or platform-wide financial permission.");
        }

        return await partnerAuth.AuthorizeRecordAccessAsync(
            requestedClientId,
            allowClientSelf: false,
            PartnerAccessMode.Read,
            StaffReadPerms,
            ClientReadPerms,
            cancellationToken);
    }

    public static async Task<Guid> AuthorizeMutateAsync(
        PartnerMasterAuthorization partnerAuth,
        ICurrentUserContext currentUser,
        Guid targetClientId,
        CancellationToken cancellationToken)
    {
        var caller = await partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);
        partnerAuth.EnsureNoConflictingTenantHeader(targetClientId);

        if (caller.UserType == UserType.Client)
        {
            throw new ForbiddenException("Client accounts are not permitted to mutate ClientTaxProfiles.");
        }

        EnsureStaffHasAnyPermission(caller, currentUser, StaffMutatePerms);

        if (caller.IsSuperAdmin)
        {
            return targetClientId;
        }

        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            if (HasAnyDbBackedPermission(caller, currentUser, PlatformFinancialMutatePerms))
            {
                return targetClientId;
            }

            throw new ForbiddenException("Non-SuperAdmin Staff user lacks assigned facility scope or platform-wide financial administration permission.");
        }

        var (_, resolvedClientId) = await partnerAuth.ResolveAuthorizedClientScopeAsync(
            targetClientId,
            allowClientSelf: false,
            cancellationToken,
            StaffMutatePerms,
            null,
            PartnerAccessMode.Mutate);

        return resolvedClientId;
    }

    private static void EnsureStaffHasAnyPermission(
        PartnerMasterAuthorization.VerifiedCaller caller,
        ICurrentUserContext currentUser,
        string[] allowedPermissions)
    {
        if (caller.IsSuperAdmin) return;
        if (!HasAnyDbBackedPermission(caller, currentUser, allowedPermissions))
        {
            throw new ForbiddenException(
                $"Active Staff user lacks required database-verified permission ({string.Join(" or ", allowedPermissions)}).");
        }
    }

    private static bool HasAnyDbBackedPermission(
        PartnerMasterAuthorization.VerifiedCaller caller,
        ICurrentUserContext currentUser,
        string[] allowedPermissions)
        => allowedPermissions.Any(p => caller.Permissions.Contains(p) && currentUser.HasPermission(p));
}

public sealed class GetClientTaxProfilesQueryHandler : IRequestHandler<GetClientTaxProfilesQuery, IReadOnlyList<ClientTaxProfileDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public GetClientTaxProfilesQueryHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<IReadOnlyList<ClientTaxProfileDto>> Handle(GetClientTaxProfilesQuery request, CancellationToken cancellationToken)
    {
        var scope = await ClientTaxProfileAuthorizationHelper.AuthorizeReadAsync(
            _partnerAuth, _currentUser, request.ClientId, cancellationToken);

        var query = _db.ClientTaxProfiles.IgnoreQueryFilters().AsNoTracking().Where(p => !p.IsDeleted);

        if (scope.ScopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scope.ScopedClientId.Value);
        }
        else if (scope.AllowedClientIdsQuery != null)
        {
            query = query.Where(p => scope.AllowedClientIdsQuery.Contains(p.ClientId));
        }

        if (request.TaxJurisdictionId.HasValue)
            query = query.Where(p => p.TaxJurisdictionId == request.TaxJurisdictionId.Value);

        if (request.IsActive.HasValue)
            query = query.Where(p => p.IsActive == request.IsActive.Value);

        if (request.EffectiveAtUtc.HasValue)
        {
            var asOf = TaxRateRule.NormalizeUtc(request.EffectiveAtUtc.Value);
            query = query.Where(p => p.EffectiveFromUtc <= asOf && (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value > asOf));
        }

        return await query
            .OrderBy(p => p.ClientId)
            .ThenBy(p => p.TaxJurisdictionId)
            .ThenBy(p => p.EffectiveFromUtc)
            .Select(p => p.ToDto())
            .ToListAsync(cancellationToken);
    }
}

public sealed class GetClientTaxProfileByIdQueryHandler : IRequestHandler<GetClientTaxProfileByIdQuery, ClientTaxProfileDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public GetClientTaxProfileByIdQueryHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<ClientTaxProfileDto?> Handle(GetClientTaxProfileByIdQuery request, CancellationToken cancellationToken)
    {
        var entity = await _db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken);

        if (entity == null)
        {
            await ClientTaxProfileAuthorizationHelper.AuthorizeReadAsync(_partnerAuth, _currentUser, null, cancellationToken);
            return null;
        }

        await ClientTaxProfileAuthorizationHelper.AuthorizeReadAsync(_partnerAuth, _currentUser, entity.ClientId, cancellationToken);
        return entity.ToDto();
    }
}

public sealed class CreateClientTaxProfileCommandHandler : IRequestHandler<CreateClientTaxProfileCommand, ClientTaxProfileDto>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public CreateClientTaxProfileCommandHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<ClientTaxProfileDto> Handle(CreateClientTaxProfileCommand request, CancellationToken cancellationToken)
    {
        await ClientTaxProfileAuthorizationHelper.AuthorizeMutateAsync(
            _partnerAuth, _currentUser, request.ClientId, cancellationToken);

        return await _db.ExecuteWithClientLifecycleLockAsync(request.ClientId, () => _db.ExecuteInTransactionAsync(async () =>
        {
            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                request.TaxJurisdictionId,
                "LOCK",
                cancellationToken);

            await ValidateReferencesAsync(_db, request.ClientId, request.TaxJurisdictionId, request.CountryCode, cancellationToken);

            var entity = ClientTaxProfile.Create(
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
                request.IsDefaultForJurisdiction);

            await EnsureNoActiveOverlapAsync(_db, entity, excludeProfileId: null, cancellationToken);

            _db.ClientTaxProfiles.Add(entity);
            await _db.SaveChangesAsync(cancellationToken);
            return entity.ToDto();
        }, cancellationToken), cancellationToken);
    }

    internal static async Task ValidateReferencesAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid jurisdictionId,
        string countryCode,
        CancellationToken ct)
    {
        var clientExists = await db.Clients.AsNoTracking()
            .AnyAsync(c => c.Id == clientId && c.Status == ClientStatus.Active, ct);
        if (!clientExists)
        {
            throw new DomainException("CLIENT_TAX_UNKNOWN_CLIENT", $"Client '{clientId}' was not found or is inactive.");
        }

        var jur = await db.TaxJurisdictions.AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jurisdictionId && j.IsActive, ct)
            ?? throw new DomainException("CLIENT_TAX_UNKNOWN_JURISDICTION", $"TaxJurisdiction '{jurisdictionId}' was not found or is inactive.");

        var normCountry = TaxJurisdiction.NormalizeCountry(countryCode);
        if (!string.Equals(jur.CountryCode, normCountry, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException("CLIENT_TAX_COUNTRY_MISMATCH", $"CountryCode '{normCountry}' does not match TaxJurisdiction '{jur.JurisdictionCode}' ({jur.CountryCode}).");
        }
    }

    internal static async Task EnsureNoActiveOverlapAsync(
        IApplicationDbContext db,
        ClientTaxProfile candidate,
        Guid? excludeProfileId,
        CancellationToken ct)
    {
        var existing = await db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => !p.IsDeleted
                        && p.IsActive
                        && p.ClientId == candidate.ClientId
                        && p.TaxJurisdictionId == candidate.TaxJurisdictionId
                        && (!excludeProfileId.HasValue || p.Id != excludeProfileId.Value))
            .ToListAsync(ct);

        var conflict = existing.FirstOrDefault(p => p.Overlaps(candidate.EffectiveFromUtc, candidate.EffectiveToUtc));
        if (conflict != null)
        {
            throw new ConcurrencyException(
                $"ClientTaxProfile for Client '{candidate.ClientId}' and TaxJurisdiction '{candidate.TaxJurisdictionId}' overlaps with active profile '{conflict.Id}'.");
        }
    }
}

public sealed class UpdateClientTaxProfileCommandHandler : IRequestHandler<UpdateClientTaxProfileCommand, ClientTaxProfileDto>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public UpdateClientTaxProfileCommandHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<ClientTaxProfileDto> Handle(UpdateClientTaxProfileCommand request, CancellationToken cancellationToken)
    {
        var targetClientId = await _db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => !p.IsDeleted && p.Id == request.Id)
            .Select(p => (Guid?)p.ClientId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

        await ClientTaxProfileAuthorizationHelper.AuthorizeMutateAsync(
            _partnerAuth, _currentUser, targetClientId, cancellationToken);

        return await _db.ExecuteWithClientLifecycleLockAsync(targetClientId, () => _db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await _db.ClientTaxProfiles
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

            var lockIds = new[] { entity.TaxJurisdictionId, request.TaxJurisdictionId }
                .Distinct()
                .OrderBy(id => id)
                .ToArray();
            var heldLocks = new List<IAsyncDisposable>(lockIds.Length);
            try
            {
                foreach (var lid in lockIds)
                {
                    heldLocks.Add(await _db.AcquireScopedIdempotencyLockAsync("TAX_JURISDICTION_LIFECYCLE", lid, "LOCK", cancellationToken));
                }

                if (request.ExpectedConfigRevision.HasValue && entity.ConfigRevision != request.ExpectedConfigRevision.Value)
                {
                    throw new ConcurrencyException($"ClientTaxProfile '{entity.Id}' was modified concurrently (expected revision {request.ExpectedConfigRevision.Value}, actual {entity.ConfigRevision}).");
                }

                await CreateClientTaxProfileCommandHandler.ValidateReferencesAsync(_db, entity.ClientId, request.TaxJurisdictionId, request.CountryCode, cancellationToken);

                entity.UpdateDetails(
                    entity.ClientId,
                    request.TaxJurisdictionId,
                    request.CountryCode,
                    request.TaxIdentifierType,
                    request.TaxRegistrationNumber,
                    request.ExemptionStatus,
                    request.ExemptionCertificateNumber,
                    request.ExemptionCertificateExpiresAtUtc,
                    request.EffectiveFromUtc,
                    request.EffectiveToUtc,
                    request.IsDefaultForJurisdiction);

                if (entity.IsActive)
                {
                    await CreateClientTaxProfileCommandHandler.EnsureNoActiveOverlapAsync(_db, entity, excludeProfileId: entity.Id, cancellationToken);
                }

                await _db.SaveChangesAsync(cancellationToken);
                return entity.ToDto();
            }
            finally
            {
                foreach (var l in heldLocks) await l.DisposeAsync();
            }
        }, cancellationToken), cancellationToken);
    }
}

public sealed class UpdateClientTaxProfileStatusCommandHandler : IRequestHandler<UpdateClientTaxProfileStatusCommand, ClientTaxProfileDto>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public UpdateClientTaxProfileStatusCommandHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<ClientTaxProfileDto> Handle(UpdateClientTaxProfileStatusCommand request, CancellationToken cancellationToken)
    {
        var targetClientId = await _db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => !p.IsDeleted && p.Id == request.Id)
            .Select(p => (Guid?)p.ClientId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

        await ClientTaxProfileAuthorizationHelper.AuthorizeMutateAsync(
            _partnerAuth, _currentUser, targetClientId, cancellationToken);

        return await _db.ExecuteWithClientLifecycleLockAsync(targetClientId, () => _db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await _db.ClientTaxProfiles
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                entity.TaxJurisdictionId,
                "LOCK",
                cancellationToken);

            if (request.IsActive && !entity.IsActive)
            {
                await CreateClientTaxProfileCommandHandler.ValidateReferencesAsync(
                    _db, entity.ClientId, entity.TaxJurisdictionId, entity.CountryCode, cancellationToken);
                await CreateClientTaxProfileCommandHandler.EnsureNoActiveOverlapAsync(_db, entity, excludeProfileId: entity.Id, cancellationToken);
            }

            entity.SetActive(request.IsActive);
            await _db.SaveChangesAsync(cancellationToken);
            return entity.ToDto();
        }, cancellationToken), cancellationToken);
    }
}

public sealed class DeleteClientTaxProfileCommandHandler : IRequestHandler<DeleteClientTaxProfileCommand, Unit>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public DeleteClientTaxProfileCommandHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<Unit> Handle(DeleteClientTaxProfileCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

        await ClientTaxProfileAuthorizationHelper.AuthorizeMutateAsync(
            _partnerAuth, _currentUser, entity.ClientId, cancellationToken);

        _db.ClientTaxProfiles.Remove(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
