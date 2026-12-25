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

public sealed record GetTaxRateRulesQuery(
    Guid? TaxJurisdictionId = null,
    Guid? LegalEntityId = null,
    TaxType? TaxType = null,
    bool? IsActive = null,
    DateTime? EffectiveAtUtc = null) : IRequest<IReadOnlyList<TaxRateRuleDto>>;

public sealed record GetTaxRateRuleByIdQuery(Guid Id) : IRequest<TaxRateRuleDto?>;

public sealed record CreateTaxRateRuleCommand(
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
    string? StatutoryReference) : IRequest<TaxRateRuleDto>;

public sealed record UpdateTaxRateRuleCommand(
    Guid Id,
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
    long? ExpectedConfigRevision = null) : IRequest<TaxRateRuleDto>;

public sealed record UpdateTaxRateRuleStatusCommand(Guid Id, bool IsActive) : IRequest<TaxRateRuleDto>;

public sealed record DeleteTaxRateRuleCommand(Guid Id) : IRequest<Unit>;

public sealed class CreateTaxRateRuleCommandValidator : AbstractValidator<CreateTaxRateRuleCommand>
{
    public CreateTaxRateRuleCommandValidator()
    {
        RuleFor(x => x.TaxJurisdictionId).NotEmpty();
        RuleFor(x => x.RuleCode).NotEmpty().MaximumLength(50);
        RuleFor(x => x.RuleName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.RatePercentage).InclusiveBetween(0m, 100m);
        RuleFor(x => x.ApplicableActivityCategory).MaximumLength(60);
        RuleFor(x => x.StatutoryReference).MaximumLength(200);
    }
}

public sealed class UpdateTaxRateRuleCommandValidator : AbstractValidator<UpdateTaxRateRuleCommand>
{
    public UpdateTaxRateRuleCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.TaxJurisdictionId).NotEmpty();
        RuleFor(x => x.RuleCode).NotEmpty().MaximumLength(50);
        RuleFor(x => x.RuleName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.RatePercentage).InclusiveBetween(0m, 100m);
        RuleFor(x => x.ApplicableActivityCategory).MaximumLength(60);
        RuleFor(x => x.StatutoryReference).MaximumLength(200);
    }
}

public sealed class GetTaxRateRulesQueryHandler : IRequestHandler<GetTaxRateRulesQuery, IReadOnlyList<TaxRateRuleDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public GetTaxRateRulesQueryHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<IReadOnlyList<TaxRateRuleDto>> Handle(GetTaxRateRulesQuery request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceView,
            Permissions.Global.ComplianceManage,
            Permissions.Global.ViewLegalEntities,
            Permissions.Global.ManageLegalEntities,
            Permissions.Billing.View,
            Permissions.Billing.ManageRates);

        var query = _db.TaxRateRules.AsNoTracking().AsQueryable();

        if (request.TaxJurisdictionId.HasValue)
            query = query.Where(r => r.TaxJurisdictionId == request.TaxJurisdictionId.Value);

        if (request.LegalEntityId.HasValue)
            query = query.Where(r => r.LegalEntityId == request.LegalEntityId.Value);

        if (request.TaxType.HasValue)
            query = query.Where(r => r.TaxType == request.TaxType.Value);

        if (request.IsActive.HasValue)
            query = query.Where(r => r.IsActive == request.IsActive.Value);

        if (request.EffectiveAtUtc.HasValue)
        {
            var asOf = TaxRateRule.NormalizeUtc(request.EffectiveAtUtc.Value);
            query = query.Where(r => r.EffectiveFromUtc <= asOf && (!r.EffectiveToUtc.HasValue || r.EffectiveToUtc.Value > asOf));
        }

        return await query
            .OrderBy(r => r.TaxJurisdictionId)
            .ThenBy(r => r.TaxType)
            .ThenBy(r => r.EffectiveFromUtc)
            .Select(r => r.ToDto())
            .ToListAsync(cancellationToken);
    }
}

public sealed class GetTaxRateRuleByIdQueryHandler : IRequestHandler<GetTaxRateRuleByIdQuery, TaxRateRuleDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public GetTaxRateRuleByIdQueryHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxRateRuleDto?> Handle(GetTaxRateRuleByIdQuery request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceView,
            Permissions.Global.ComplianceManage,
            Permissions.Global.ViewLegalEntities,
            Permissions.Global.ManageLegalEntities,
            Permissions.Billing.View,
            Permissions.Billing.ManageRates);

        var entity = await _db.TaxRateRules
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken);

        return entity?.ToDto();
    }
}

public sealed class CreateTaxRateRuleCommandHandler : IRequestHandler<CreateTaxRateRuleCommand, TaxRateRuleDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public CreateTaxRateRuleCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxRateRuleDto> Handle(CreateTaxRateRuleCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        var lockLegalIds = request.LegalEntityId.HasValue && request.LegalEntityId.Value != Guid.Empty
            ? new[] { request.LegalEntityId.Value }
            : Array.Empty<Guid>();

        Task<TaxRateRuleDto> ExecuteCoreAsync() => _db.ExecuteInTransactionAsync(async () =>
        {
            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                request.TaxJurisdictionId,
                "LOCK",
                cancellationToken);

            await ValidateReferencesAsync(_db, request.TaxJurisdictionId, request.LegalEntityId, cancellationToken);

            var entity = TaxRateRule.Create(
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
                request.StatutoryReference);

            var dupCode = await _db.TaxRateRules.AsNoTracking()
                .AnyAsync(r => r.TaxJurisdictionId == entity.TaxJurisdictionId && r.RuleCode == entity.RuleCode, cancellationToken);
            if (dupCode)
            {
                throw new ConcurrencyException($"TaxRateRule '{entity.RuleCode}' already exists in TaxJurisdiction '{entity.TaxJurisdictionId}'.");
            }

            await EnsureNoActiveOverlapAsync(_db, entity, excludeRuleId: null, cancellationToken);

            _db.TaxRateRules.Add(entity);
            await _db.SaveChangesAsync(cancellationToken);
            return entity.ToDto();
        }, cancellationToken);

        return lockLegalIds.Length > 0
            ? await _db.ExecuteWithLegalEntityLocksAsync(lockLegalIds, ExecuteCoreAsync, cancellationToken)
            : await ExecuteCoreAsync();
    }

    internal static async Task ValidateReferencesAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        Guid? legalEntityId,
        CancellationToken ct)
    {
        var jur = await db.TaxJurisdictions.AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jurisdictionId && j.IsActive, ct)
            ?? throw new DomainException("TAX_RULE_UNKNOWN_JURISDICTION", $"TaxJurisdiction '{jurisdictionId}' was not found or is inactive.");

        if (legalEntityId.HasValue && legalEntityId.Value != Guid.Empty)
        {
            var le = await db.LegalEntities.AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == legalEntityId.Value && l.IsActive, ct)
                ?? throw new DomainException("TAX_RULE_UNKNOWN_LEGAL_ENTITY", $"LegalEntity '{legalEntityId.Value}' was not found or is inactive.");

            if (!string.Equals(le.CountryCode, jur.CountryCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException("TAX_RULE_LEGAL_ENTITY_COUNTRY_MISMATCH", $"LegalEntity '{le.LegalCode}' ({le.CountryCode}) does not match TaxJurisdiction '{jur.JurisdictionCode}' ({jur.CountryCode}).");
            }
        }
    }

    internal static async Task EnsureNoActiveOverlapAsync(
        IApplicationDbContext db,
        TaxRateRule candidate,
        Guid? excludeRuleId,
        CancellationToken ct)
    {
        var existing = await db.TaxRateRules
            .AsNoTracking()
            .Where(r => r.IsActive
                        && r.TaxJurisdictionId == candidate.TaxJurisdictionId
                        && r.LegalEntityId == candidate.LegalEntityId
                        && r.TaxType == candidate.TaxType
                        && r.ApplicableActivityCategory == candidate.ApplicableActivityCategory
                        && (!excludeRuleId.HasValue || r.Id != excludeRuleId.Value))
            .ToListAsync(ct);

        var conflict = existing.FirstOrDefault(r => r.Overlaps(candidate.EffectiveFromUtc, candidate.EffectiveToUtc));
        if (conflict != null)
        {
            throw new ConcurrencyException(
                $"TaxRateRule '{candidate.RuleCode}' overlaps with active rule '{conflict.RuleCode}' ({conflict.EffectiveFromUtc:O} - {(conflict.EffectiveToUtc?.ToString("O") ?? "open")}) for the same jurisdiction, legal entity, tax type, and activity category.");
        }
    }
}

public sealed class UpdateTaxRateRuleCommandHandler : IRequestHandler<UpdateTaxRateRuleCommand, TaxRateRuleDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public UpdateTaxRateRuleCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxRateRuleDto> Handle(UpdateTaxRateRuleCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        var existingMeta = await _db.TaxRateRules
            .AsNoTracking()
            .Where(r => r.Id == request.Id)
            .Select(r => new { r.TaxJurisdictionId, r.LegalEntityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(TaxRateRule), request.Id);

        var lockLegalIds = new[] { existingMeta.LegalEntityId, request.LegalEntityId }
            .Where(id => id.HasValue && id.Value != Guid.Empty)
            .Select(id => id!.Value)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        Task<TaxRateRuleDto> ExecuteCoreAsync() => _db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await _db.TaxRateRules
                .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(TaxRateRule), request.Id);

            if (entity.LegalEntityId != existingMeta.LegalEntityId)
            {
                throw new ConcurrencyException($"TaxRateRule '{entity.RuleCode}' legal-entity lock scope changed concurrently.");
            }

            var lockIds = new[] { existingMeta.TaxJurisdictionId, entity.TaxJurisdictionId, request.TaxJurisdictionId }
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
                    throw new ConcurrencyException($"TaxRateRule '{entity.RuleCode}' was modified concurrently (expected revision {request.ExpectedConfigRevision.Value}, actual {entity.ConfigRevision}).");
                }

                var normReqFrom = TaxRateRule.NormalizeUtc(request.EffectiveFromUtc);
                var normReqTo = request.EffectiveToUtc.HasValue ? TaxRateRule.NormalizeUtc(request.EffectiveToUtc.Value) : (DateTime?)null;
                var normReqRate = decimal.Round(request.RatePercentage, 4, MidpointRounding.AwayFromZero);
                var normReqActivity = string.IsNullOrWhiteSpace(request.ApplicableActivityCategory)
                    ? null
                    : request.ApplicableActivityCategory.Trim().ToUpperInvariant();

                var windowOrScopeChanged =
                    entity.EffectiveFromUtc != normReqFrom ||
                    entity.EffectiveToUtc != normReqTo ||
                    entity.RatePercentage != normReqRate ||
                    entity.TaxType != request.TaxType ||
                    entity.ExemptionTreatment != request.ExemptionTreatment ||
                    entity.CalculationBasis != request.CalculationBasis ||
                    entity.TaxJurisdictionId != request.TaxJurisdictionId ||
                    entity.LegalEntityId != request.LegalEntityId ||
                    !string.Equals(entity.ApplicableActivityCategory, normReqActivity, StringComparison.Ordinal);

                if (windowOrScopeChanged)
                {
                    var usedByFinalizedInvoice = await _db.Invoices
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(i => i.TaxRateRuleId == entity.Id && (i.Status != InvoiceStatus.Draft || i.IsFinancialSnapshotLocked), cancellationToken);
                    if (usedByFinalizedInvoice)
                    {
                        throw new DomainException(
                            $"TaxRateRule '{entity.RuleCode}' is referenced by finalized invoice snapshots; its effective window, rate, and scope cannot be modified retroactively.",
                            "TAX_RULE_USED_BY_FINALIZED_INVOICE");
                    }
                }

                await CreateTaxRateRuleCommandHandler.ValidateReferencesAsync(_db, request.TaxJurisdictionId, request.LegalEntityId, cancellationToken);

                entity.UpdateDetails(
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
                    request.StatutoryReference);

                var dupCode = await _db.TaxRateRules.AsNoTracking()
                    .AnyAsync(r => r.Id != entity.Id && r.TaxJurisdictionId == entity.TaxJurisdictionId && r.RuleCode == entity.RuleCode, cancellationToken);
                if (dupCode)
                {
                    throw new ConcurrencyException($"TaxRateRule '{entity.RuleCode}' already exists in TaxJurisdiction '{entity.TaxJurisdictionId}'.");
                }

                if (entity.IsActive)
                {
                    await CreateTaxRateRuleCommandHandler.EnsureNoActiveOverlapAsync(_db, entity, excludeRuleId: entity.Id, cancellationToken);
                }

                await _db.SaveChangesAsync(cancellationToken);
                return entity.ToDto();
            }
            finally
            {
                foreach (var l in heldLocks) await l.DisposeAsync();
            }
        }, cancellationToken);

        return lockLegalIds.Length > 0
            ? await _db.ExecuteWithLegalEntityLocksAsync(lockLegalIds, ExecuteCoreAsync, cancellationToken)
            : await ExecuteCoreAsync();
    }
}

public sealed class UpdateTaxRateRuleStatusCommandHandler : IRequestHandler<UpdateTaxRateRuleStatusCommand, TaxRateRuleDto>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public UpdateTaxRateRuleStatusCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<TaxRateRuleDto> Handle(UpdateTaxRateRuleStatusCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        var existingMeta = await _db.TaxRateRules
            .AsNoTracking()
            .Where(r => r.Id == request.Id)
            .Select(r => new { r.LegalEntityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(TaxRateRule), request.Id);

        var lockLegalIds = existingMeta.LegalEntityId.HasValue && existingMeta.LegalEntityId.Value != Guid.Empty
            ? new[] { existingMeta.LegalEntityId.Value }
            : Array.Empty<Guid>();

        Task<TaxRateRuleDto> ExecuteCoreAsync() => _db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await _db.TaxRateRules
                .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(TaxRateRule), request.Id);

            if (entity.LegalEntityId != existingMeta.LegalEntityId)
            {
                throw new ConcurrencyException($"TaxRateRule '{entity.RuleCode}' legal-entity lock scope changed concurrently.");
            }

            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                entity.TaxJurisdictionId,
                "LOCK",
                cancellationToken);

            if (request.IsActive && !entity.IsActive)
            {
                await CreateTaxRateRuleCommandHandler.ValidateReferencesAsync(_db, entity.TaxJurisdictionId, entity.LegalEntityId, cancellationToken);
                await CreateTaxRateRuleCommandHandler.EnsureNoActiveOverlapAsync(_db, entity, excludeRuleId: entity.Id, cancellationToken);
            }

            entity.SetActive(request.IsActive);
            await _db.SaveChangesAsync(cancellationToken);
            return entity.ToDto();
        }, cancellationToken);

        return lockLegalIds.Length > 0
            ? await _db.ExecuteWithLegalEntityLocksAsync(lockLegalIds, ExecuteCoreAsync, cancellationToken)
            : await ExecuteCoreAsync();
    }
}

public sealed class DeleteTaxRateRuleCommandHandler : IRequestHandler<DeleteTaxRateRuleCommand, Unit>
{
    private readonly IApplicationDbContext _db;
    private readonly CompliancePlatformAuthorization _auth;

    public DeleteTaxRateRuleCommandHandler(IApplicationDbContext db, CompliancePlatformAuthorization auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeleteTaxRateRuleCommand request, CancellationToken cancellationToken)
    {
        await _auth.RequireVerifiedStaffPermissionAsync(
            cancellationToken,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.ManageRates);

        var meta = await _db.TaxRateRules
            .AsNoTracking()
            .Where(r => r.Id == request.Id)
            .Select(r => new { r.Id, r.TaxJurisdictionId, r.LegalEntityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(TaxRateRule), request.Id);

        Task<Unit> ExecuteCoreAsync() => _db.ExecuteInTransactionAsync(async () =>
        {
            await using var jurLock = await _db.AcquireScopedIdempotencyLockAsync(
                "TAX_JURISDICTION_LIFECYCLE",
                meta.TaxJurisdictionId,
                "LOCK",
                cancellationToken);

            var entity = await _db.TaxRateRules
                .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(TaxRateRule), request.Id);

            if (entity.LegalEntityId != meta.LegalEntityId)
            {
                throw new ConcurrencyException($"TaxRateRule '{entity.RuleCode}' legal-entity lock scope changed concurrently.");
            }

            var referencedByInvoice = await _db.Invoices
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(i => i.TaxRateRuleId == entity.Id, cancellationToken);
            if (referencedByInvoice)
            {
                throw new DomainException(
                    $"TaxRateRule '{entity.RuleCode}' is referenced by invoice snapshots and cannot be deleted; deactivate it instead.",
                    "TAX_RULE_REFERENCED_BY_INVOICE");
            }

            _db.TaxRateRules.Remove(entity);
            await _db.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken);

        return meta.LegalEntityId.HasValue && meta.LegalEntityId.Value != Guid.Empty
            ? await _db.ExecuteWithLegalEntityLocksAsync(new[] { meta.LegalEntityId.Value }, ExecuteCoreAsync, cancellationToken)
            : await ExecuteCoreAsync();
    }
}
