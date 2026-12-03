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

public sealed record GetTaxJurisdictionsQuery(string? CountryCode = null, bool? IsActive = null)
    : IRequest<IReadOnlyList<TaxJurisdictionDto>>;

public sealed record GetTaxJurisdictionByIdQuery(Guid Id) : IRequest<TaxJurisdictionDto?>;

public sealed record CreateTaxJurisdictionCommand(
    string JurisdictionCode,
    string Name,
    string CountryCode,
    Guid? AdministrativeDivisionId,
    TaxJurisdictionLevel JurisdictionLevel,
    string? TaxAuthorityName,
    string DefaultCurrencyCode) : IRequest<TaxJurisdictionDto>;

public sealed record UpdateTaxJurisdictionCommand(
    Guid Id,
    string JurisdictionCode,
    string Name,
    string CountryCode,
    Guid? AdministrativeDivisionId,
    TaxJurisdictionLevel JurisdictionLevel,
    string? TaxAuthorityName,
    string DefaultCurrencyCode,
    long? ExpectedConfigRevision = null) : IRequest<TaxJurisdictionDto>;

public sealed record UpdateTaxJurisdictionStatusCommand(Guid Id, bool IsActive) : IRequest<TaxJurisdictionDto>;

public sealed record DeleteTaxJurisdictionCommand(Guid Id) : IRequest<Unit>;

public sealed class CreateTaxJurisdictionCommandValidator : AbstractValidator<CreateTaxJurisdictionCommand>
{
    public CreateTaxJurisdictionCommandValidator()
    {
        RuleFor(x => x.JurisdictionCode).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.CountryCode).NotEmpty().Length(2).Matches("^[A-Za-z]{2}$");
        RuleFor(x => x.DefaultCurrencyCode).NotEmpty().Length(3).Matches("^[A-Za-z]{3}$");
        RuleFor(x => x.TaxAuthorityName).MaximumLength(150);
    }
}

public sealed class UpdateTaxJurisdictionCommandValidator : AbstractValidator<UpdateTaxJurisdictionCommand>
{
    public UpdateTaxJurisdictionCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.JurisdictionCode).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.CountryCode).NotEmpty().Length(2).Matches("^[A-Za-z]{2}$");
        RuleFor(x => x.DefaultCurrencyCode).NotEmpty().Length(3).Matches("^[A-Za-z]{3}$");
        RuleFor(x => x.TaxAuthorityName).MaximumLength(150);
    }
}

public sealed class GetTaxJurisdictionsQueryHandler : IRequestHandler<GetTaxJurisdictionsQuery, IReadOnlyList<TaxJurisdictionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public GetTaxJurisdictionsQueryHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<IReadOnlyList<TaxJurisdictionDto>> Handle(GetTaxJurisdictionsQuery request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceView,
            Permissions.Global.ComplianceManage,
            Permissions.Global.ViewLegalEntities,
            Permissions.Global.ManageLegalEntities,
            Permissions.Billing.View,
            Permissions.Billing.ManageRates);

        var query = _db.TaxJurisdictions.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.CountryCode))
        {
            var cc = request.CountryCode.Trim().ToUpperInvariant();
            query = query.Where(j => j.CountryCode == cc);
        }

        if (request.IsActive.HasValue)
        {
            query = query.Where(j => j.IsActive == request.IsActive.Value);
        }

        return await query
            .OrderBy(j => j.CountryCode)
            .ThenBy(j => j.JurisdictionCode)
            .Select(j => j.ToDto())
            .ToListAsync(cancellationToken);
    }
}

public sealed class GetTaxJurisdictionByIdQueryHandler : IRequestHandler<GetTaxJurisdictionByIdQuery, TaxJurisdictionDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public GetTaxJurisdictionByIdQueryHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxJurisdictionDto?> Handle(GetTaxJurisdictionByIdQuery request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceView,
            Permissions.Global.ComplianceManage,
            Permissions.Global.ViewLegalEntities,
            Permissions.Global.ManageLegalEntities,
            Permissions.Billing.View,
            Permissions.Billing.ManageRates);

        var entity = await _db.TaxJurisdictions
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == request.Id, cancellationToken);

        return entity?.ToDto();
    }
}

public sealed class CreateTaxJurisdictionCommandHandler : IRequestHandler<CreateTaxJurisdictionCommand, TaxJurisdictionDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public CreateTaxJurisdictionCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxJurisdictionDto> Handle(CreateTaxJurisdictionCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        var normCode = request.JurisdictionCode.Trim().ToUpperInvariant();
        var normCountry = request.CountryCode.Trim().ToUpperInvariant();
        var normCurrency = request.DefaultCurrencyCode.Trim().ToUpperInvariant();

        await ValidateReferenceIntegrityAsync(_db, normCountry, normCurrency, request.AdministrativeDivisionId, cancellationToken);

        var dup = await _db.TaxJurisdictions
            .AsNoTracking()
            .AnyAsync(j => j.JurisdictionCode == normCode, cancellationToken);
        if (dup)
        {
            throw new ConcurrencyException($"TaxJurisdiction with code '{normCode}' already exists.");
        }

        var entity = TaxJurisdiction.Create(
            normCode,
            request.Name,
            normCountry,
            request.AdministrativeDivisionId,
            request.JurisdictionLevel,
            request.TaxAuthorityName,
            normCurrency);

        _db.TaxJurisdictions.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return entity.ToDto();
    }

    internal static async Task ValidateReferenceIntegrityAsync(
        IApplicationDbContext db,
        string normCountry,
        string normCurrency,
        Guid? administrativeDivisionId,
        CancellationToken ct)
    {
        var countryExists = await db.CountryProfiles
            .AsNoTracking()
            .AnyAsync(c => c.CountryCode == normCountry && c.IsActive, ct);
        if (!countryExists)
        {
            throw new DomainException("TAX_JURISDICTION_UNKNOWN_COUNTRY", $"CountryCode '{normCountry}' is not an active registered CountryProfile.");
        }

        var currencyExists = await db.Currencies
            .AsNoTracking()
            .AnyAsync(c => c.CurrencyCode == normCurrency && c.IsActive, ct);
        if (!currencyExists)
        {
            throw new DomainException("TAX_JURISDICTION_UNKNOWN_CURRENCY", $"DefaultCurrencyCode '{normCurrency}' is not an active registered CurrencyMaster.");
        }

        if (administrativeDivisionId.HasValue && administrativeDivisionId.Value != Guid.Empty)
        {
            var div = await db.AdministrativeDivisions
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == administrativeDivisionId.Value && d.IsActive, ct)
                ?? throw new DomainException("TAX_JURISDICTION_UNKNOWN_DIVISION", $"AdministrativeDivision '{administrativeDivisionId.Value}' was not found or is inactive.");

            if (!string.Equals(div.CountryCode, normCountry, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException("TAX_JURISDICTION_DIVISION_COUNTRY_MISMATCH", $"AdministrativeDivision '{div.Code}' belongs to '{div.CountryCode}', not '{normCountry}'.");
            }
        }
    }
}

public sealed class UpdateTaxJurisdictionCommandHandler : IRequestHandler<UpdateTaxJurisdictionCommand, TaxJurisdictionDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public UpdateTaxJurisdictionCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxJurisdictionDto> Handle(UpdateTaxJurisdictionCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        return await _db.ExecuteInTransactionAsync(async () =>
        {
            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                request.Id,
                "LOCK",
                cancellationToken);

            var entity = await _db.TaxJurisdictions
                .FirstOrDefaultAsync(j => j.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(TaxJurisdiction), request.Id);

            if (request.ExpectedConfigRevision.HasValue && entity.ConfigRevision != request.ExpectedConfigRevision.Value)
            {
                throw new ConcurrencyException($"TaxJurisdiction '{entity.JurisdictionCode}' was modified concurrently (expected revision {request.ExpectedConfigRevision.Value}, actual {entity.ConfigRevision}).");
            }

            var normCode = request.JurisdictionCode.Trim().ToUpperInvariant();
            var normCountry = request.CountryCode.Trim().ToUpperInvariant();
            var normCurrency = request.DefaultCurrencyCode.Trim().ToUpperInvariant();

            if (!string.Equals(entity.CountryCode, normCountry, StringComparison.OrdinalIgnoreCase))
            {
                var hasRules = await _db.TaxRateRules.AsNoTracking()
                    .AnyAsync(r => r.TaxJurisdictionId == entity.Id, cancellationToken);
                var hasProfiles = await _db.ClientTaxProfiles.AsNoTracking()
                    .IgnoreQueryFilters()
                    .AnyAsync(p => p.TaxJurisdictionId == entity.Id && !p.IsDeleted, cancellationToken);
                if (hasRules || hasProfiles)
                {
                    throw new InvalidDomainStateException($"Cannot change CountryCode of TaxJurisdiction '{entity.JurisdictionCode}' while dependent TaxRateRules or ClientTaxProfiles exist.");
                }
            }

            await CreateTaxJurisdictionCommandHandler.ValidateReferenceIntegrityAsync(_db, normCountry, normCurrency, request.AdministrativeDivisionId, cancellationToken);

            var dup = await _db.TaxJurisdictions
                .AsNoTracking()
                .AnyAsync(j => j.Id != entity.Id && j.JurisdictionCode == normCode, cancellationToken);
            if (dup)
            {
                throw new ConcurrencyException($"TaxJurisdiction with code '{normCode}' already exists.");
            }

            entity.UpdateDetails(
                normCode,
                request.Name,
                normCountry,
                request.AdministrativeDivisionId,
                request.JurisdictionLevel,
                request.TaxAuthorityName,
                normCurrency);

            await _db.SaveChangesAsync(cancellationToken);
            return entity.ToDto();
        }, cancellationToken);
    }
}

public sealed class UpdateTaxJurisdictionStatusCommandHandler : IRequestHandler<UpdateTaxJurisdictionStatusCommand, TaxJurisdictionDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public UpdateTaxJurisdictionStatusCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxJurisdictionDto> Handle(UpdateTaxJurisdictionStatusCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        return await _db.ExecuteInTransactionAsync(async () =>
        {
            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                request.Id,
                "LOCK",
                cancellationToken);

            var entity = await _db.TaxJurisdictions
                .FirstOrDefaultAsync(j => j.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(TaxJurisdiction), request.Id);

            if (!request.IsActive)
            {
                var hasActiveRules = await _db.TaxRateRules.AsNoTracking()
                    .AnyAsync(r => r.TaxJurisdictionId == entity.Id && r.IsActive, cancellationToken);
                var hasActiveProfiles = await _db.ClientTaxProfiles.AsNoTracking()
                    .IgnoreQueryFilters()
                    .AnyAsync(p => p.TaxJurisdictionId == entity.Id && !p.IsDeleted && p.IsActive, cancellationToken);

                if (hasActiveRules || hasActiveProfiles)
                {
                    throw new InvalidDomainStateException($"Cannot deactivate TaxJurisdiction '{entity.JurisdictionCode}' while active TaxRateRules or ClientTaxProfiles reference it.");
                }
            }
            else if (!entity.IsActive)
            {
                await CreateTaxJurisdictionCommandHandler.ValidateReferenceIntegrityAsync(
                    _db, entity.CountryCode, entity.DefaultCurrencyCode, entity.AdministrativeDivisionId, cancellationToken);
            }

            entity.SetActive(request.IsActive);
            await _db.SaveChangesAsync(cancellationToken);
            return entity.ToDto();
        }, cancellationToken);
    }
}

public sealed class DeleteTaxJurisdictionCommandHandler : IRequestHandler<DeleteTaxJurisdictionCommand, Unit>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public DeleteTaxJurisdictionCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeleteTaxJurisdictionCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        return await _db.ExecuteInTransactionAsync(async () =>
        {
            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                request.Id,
                "LOCK",
                cancellationToken);

            var entity = await _db.TaxJurisdictions
                .FirstOrDefaultAsync(j => j.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(TaxJurisdiction), request.Id);

            var hasRules = await _db.TaxRateRules.AsNoTracking()
                .AnyAsync(r => r.TaxJurisdictionId == entity.Id, cancellationToken);
            var hasProfiles = await _db.ClientTaxProfiles.AsNoTracking()
                .IgnoreQueryFilters()
                .AnyAsync(p => p.TaxJurisdictionId == entity.Id && !p.IsDeleted, cancellationToken);

            if (hasRules || hasProfiles)
            {
                throw new InvalidDomainStateException($"Cannot delete TaxJurisdiction '{entity.JurisdictionCode}' because TaxRateRules or ClientTaxProfiles reference it. Deactivate child records first.");
            }

            _db.TaxJurisdictions.Remove(entity);
            await _db.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken);
    }
}
