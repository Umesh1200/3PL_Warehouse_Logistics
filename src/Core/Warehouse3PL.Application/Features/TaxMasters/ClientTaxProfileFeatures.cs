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

public sealed class GetClientTaxProfilesQueryHandler : IRequestHandler<GetClientTaxProfilesQuery, IReadOnlyList<ClientTaxProfileDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly ITenantProvider _tenantProvider;

    public GetClientTaxProfilesQueryHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        ITenantProvider tenantProvider)
    {
        _db = db;
        _currentUser = currentUser;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<ClientTaxProfileDto>> Handle(GetClientTaxProfilesQuery request, CancellationToken cancellationToken)
    {
        var query = _db.ClientTaxProfiles.AsNoTracking().AsQueryable();

        if (_currentUser.UserType != UserType.Staff)
        {
            if (!_tenantProvider.TenantId.HasValue || _tenantProvider.TenantId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Tenant context is required to read client tax profiles.");
            }

            if (request.ClientId.HasValue && request.ClientId.Value != _tenantProvider.TenantId.Value)
            {
                throw new ForbiddenException("Cross-tenant access to ClientTaxProfiles is forbidden.");
            }

            var scopedTenant = _tenantProvider.TenantId.Value;
            query = query.Where(p => p.ClientId == scopedTenant);
        }
        else if (request.ClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == request.ClientId.Value);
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
    private readonly ITenantProvider _tenantProvider;

    public GetClientTaxProfileByIdQueryHandler(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        ITenantProvider tenantProvider)
    {
        _db = db;
        _currentUser = currentUser;
        _tenantProvider = tenantProvider;
    }

    public async Task<ClientTaxProfileDto?> Handle(GetClientTaxProfileByIdQuery request, CancellationToken cancellationToken)
    {
        var entity = await _db.ClientTaxProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);

        if (entity == null) return null;

        if (_currentUser.UserType != UserType.Staff &&
            (!_tenantProvider.TenantId.HasValue || entity.ClientId != _tenantProvider.TenantId.Value))
        {
            throw new ForbiddenException("Cross-tenant access to ClientTaxProfile is forbidden.");
        }

        return entity.ToDto();
    }
}

public sealed class CreateClientTaxProfileCommandHandler : IRequestHandler<CreateClientTaxProfileCommand, ClientTaxProfileDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public CreateClientTaxProfileCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<ClientTaxProfileDto> Handle(CreateClientTaxProfileCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Billing.ManageRates,
            Permissions.Clients.Edit,
            Permissions.Global.ComplianceManage);

        return await _db.ExecuteInTransactionAsync(async () =>
        {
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
        }, cancellationToken);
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
    private readonly CompliancePlatformAuthorization _auth;

    public UpdateClientTaxProfileCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<ClientTaxProfileDto> Handle(UpdateClientTaxProfileCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Billing.ManageRates,
            Permissions.Clients.Edit,
            Permissions.Global.ComplianceManage);

        return await _db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await _db.ClientTaxProfiles
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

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
        }, cancellationToken);
    }
}

public sealed class UpdateClientTaxProfileStatusCommandHandler : IRequestHandler<UpdateClientTaxProfileStatusCommand, ClientTaxProfileDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public UpdateClientTaxProfileStatusCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<ClientTaxProfileDto> Handle(UpdateClientTaxProfileStatusCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Billing.ManageRates,
            Permissions.Clients.Edit,
            Permissions.Global.ComplianceManage);

        var entity = await _db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

        if (request.IsActive && !entity.IsActive)
        {
            await CreateClientTaxProfileCommandHandler.EnsureNoActiveOverlapAsync(_db, entity, excludeProfileId: entity.Id, cancellationToken);
        }

        entity.SetActive(request.IsActive);
        await _db.SaveChangesAsync(cancellationToken);
        return entity.ToDto();
    }
}

public sealed class DeleteClientTaxProfileCommandHandler : IRequestHandler<DeleteClientTaxProfileCommand, Unit>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public DeleteClientTaxProfileCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeleteClientTaxProfileCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Billing.ManageRates,
            Permissions.Clients.Edit,
            Permissions.Global.ComplianceManage);

        var entity = await _db.ClientTaxProfiles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => !p.IsDeleted && p.Id == request.Id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ClientTaxProfile), request.Id);

        _db.ClientTaxProfiles.Remove(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
