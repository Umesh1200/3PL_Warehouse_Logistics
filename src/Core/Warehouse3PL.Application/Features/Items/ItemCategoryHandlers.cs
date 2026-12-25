using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Items;

public record ItemCategoryDto(
    int Id,
    int? ParentCategoryId,
    string CategoryCode,
    string CategoryName,
    string? Description,
    string? TaxCode,
    bool StorageAttributeFlag,
    bool IsActive,
    int ConfigRevision);

public record GetItemCategoriesQuery(bool IncludeInactive = false) : IRequest<List<ItemCategoryDto>>;
public record GetItemCategoryByIdQuery(int Id) : IRequest<ItemCategoryDto>;

public record CreateItemCategoryCommand(
    string CategoryCode,
    string CategoryName,
    int? ParentCategoryId = null,
    string? Description = null,
    string? TaxCode = null,
    bool StorageAttributeFlag = false) : IRequest<ItemCategoryDto>;

public record UpdateItemCategoryCommand(
    int Id,
    string CategoryCode,
    string CategoryName,
    int? ParentCategoryId = null,
    string? Description = null,
    string? TaxCode = null,
    bool StorageAttributeFlag = false,
    int? ExpectedConfigRevision = null) : IRequest<ItemCategoryDto>;

public record SetItemCategoryStatusCommand(int Id, bool IsActive) : IRequest<ItemCategoryDto>;
public record DeleteItemCategoryCommand(int Id) : IRequest<Unit>;

public record AssignItemCategoryCommand(Guid ItemId, int CategoryId, Guid? ClientId = null) : IRequest<Unit>;
public record RemoveItemCategoryCommand(Guid ItemId, int CategoryId, Guid? ClientId = null) : IRequest<Unit>;

public class GetItemCategoriesQueryHandler : IRequestHandler<GetItemCategoriesQuery, List<ItemCategoryDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetItemCategoriesQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<List<ItemCategoryDto>> Handle(GetItemCategoriesQuery request, CancellationToken cancellationToken)
    {
        var caller = await _auth.VerifyAuthenticatedCallerAsync(cancellationToken);
        if (caller.UserType == UserType.Driver || (!caller.IsSuperAdmin && !caller.Permissions.Contains(Permissions.Items.View)))
        {
            throw new ForbiddenException("Caller is not authorized to view item categories.");
        }

        var query = _context.ItemCategories.AsNoTracking();
        if (!request.IncludeInactive)
        {
            query = query.Where(c => c.IsActive);
        }

        return await query
            .OrderBy(c => c.ParentCategoryId)
            .ThenBy(c => c.CategoryName)
            .Select(c => new ItemCategoryDto(
                c.Id, c.ParentCategoryId, c.CategoryCode, c.CategoryName, c.Description,
                c.TaxCode, c.StorageAttributeFlag, c.IsActive, c.ConfigRevision))
            .ToListAsync(cancellationToken);
    }
}

public class GetItemCategoryByIdQueryHandler : IRequestHandler<GetItemCategoryByIdQuery, ItemCategoryDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetItemCategoryByIdQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemCategoryDto> Handle(GetItemCategoryByIdQuery request, CancellationToken cancellationToken)
    {
        var caller = await _auth.VerifyAuthenticatedCallerAsync(cancellationToken);
        if (caller.UserType == UserType.Driver || (!caller.IsSuperAdmin && !caller.Permissions.Contains(Permissions.Items.View)))
        {
            throw new ForbiddenException("Caller is not authorized to view item categories.");
        }

        var cat = await _context.ItemCategories
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ItemCategory), request.Id);

        return new ItemCategoryDto(
            cat.Id, cat.ParentCategoryId, cat.CategoryCode, cat.CategoryName, cat.Description,
            cat.TaxCode, cat.StorageAttributeFlag, cat.IsActive, cat.ConfigRevision);
    }
}

public class CreateItemCategoryCommandHandler : IRequestHandler<CreateItemCategoryCommand, ItemCategoryDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public CreateItemCategoryCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemCategoryDto> Handle(CreateItemCategoryCommand request, CancellationToken cancellationToken)
    {
        var caller = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit, Permissions.Items.Create);
        if (!caller.IsSuperAdmin)
        {
            throw new ForbiddenException("Platform-managed ItemCategory mutations require SuperAdmin authority.");
        }

        if (string.IsNullOrWhiteSpace(request.CategoryCode) || request.CategoryCode.Trim().Length > 50)
        {
            throw new ValidationException(nameof(request.CategoryCode), "CategoryCode must be 1 to 50 characters.");
        }
        if (string.IsNullOrWhiteSpace(request.CategoryName) || request.CategoryName.Trim().Length > 150)
        {
            throw new ValidationException(nameof(request.CategoryName), "CategoryName must be 1 to 150 characters.");
        }

        return await _context.ExecuteWithGlobalHierarchyLockAsync(async () =>
        {
            var recheck = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit, Permissions.Items.Create);
            if (!recheck.IsSuperAdmin)
            {
                throw new ForbiddenException("Platform-managed ItemCategory mutations require SuperAdmin authority.");
            }

            var normCode = ItemCategory.NormalizeCode(request.CategoryCode);
            var normName = ItemCategory.NormalizeCode(request.CategoryName);

            if (await _context.ItemCategories.AsNoTracking().AnyAsync(c => c.NormalizedCategoryCode == normCode, cancellationToken))
            {
                throw new ValidationException(nameof(request.CategoryCode), $"CategoryCode '{normCode}' already exists.");
            }

            if (request.ParentCategoryId.HasValue)
            {
                var parent = await _context.ItemCategories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.ParentCategoryId.Value, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(ItemCategory), request.ParentCategoryId.Value);

                if (!parent.IsActive)
                {
                    throw new DomainException($"Parent category '{parent.CategoryCode}' is inactive.", "CATEGORY_PARENT_INACTIVE");
                }
            }

            var siblingDup = await _context.ItemCategories
                .AsNoTracking()
                .AnyAsync(c => c.ParentCategoryId == request.ParentCategoryId && c.NormalizedCategoryName == normName, cancellationToken);
            if (siblingDup)
            {
                throw new ValidationException(nameof(request.CategoryName), $"A sibling category named '{request.CategoryName.Trim()}' already exists.");
            }

            var entity = new ItemCategory
            {
                ParentCategoryId = request.ParentCategoryId,
                CategoryCode = normCode,
                NormalizedCategoryCode = normCode,
                CategoryName = request.CategoryName.Trim(),
                NormalizedCategoryName = normName,
                Description = request.Description?.Trim(),
                TaxCode = request.TaxCode?.Trim(),
                StorageAttributeFlag = request.StorageAttributeFlag,
                IsActive = true,
                ConfigRevision = 1
            };

            _context.ItemCategories.Add(entity);
            await _context.SaveChangesAsync(cancellationToken);

            return new ItemCategoryDto(
                entity.Id, entity.ParentCategoryId, entity.CategoryCode, entity.CategoryName,
                entity.Description, entity.TaxCode, entity.StorageAttributeFlag, entity.IsActive, entity.ConfigRevision);
        }, cancellationToken);
    }
}

public class UpdateItemCategoryCommandHandler : IRequestHandler<UpdateItemCategoryCommand, ItemCategoryDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public UpdateItemCategoryCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemCategoryDto> Handle(UpdateItemCategoryCommand request, CancellationToken cancellationToken)
    {
        var caller = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit);
        if (!caller.IsSuperAdmin)
        {
            throw new ForbiddenException("Platform-managed ItemCategory mutations require SuperAdmin authority.");
        }

        if (string.IsNullOrWhiteSpace(request.CategoryCode) || request.CategoryCode.Trim().Length > 50)
        {
            throw new ValidationException(nameof(request.CategoryCode), "CategoryCode must be 1 to 50 characters.");
        }
        if (string.IsNullOrWhiteSpace(request.CategoryName) || request.CategoryName.Trim().Length > 150)
        {
            throw new ValidationException(nameof(request.CategoryName), "CategoryName must be 1 to 150 characters.");
        }

        return await _context.ExecuteWithGlobalHierarchyLockAsync(async () =>
        {
            var recheck = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit);
            if (!recheck.IsSuperAdmin)
            {
                throw new ForbiddenException("Platform-managed ItemCategory mutations require SuperAdmin authority.");
            }

            var cat = await _context.ItemCategories
                .FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ItemCategory), request.Id);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != cat.ConfigRevision)
            {
                throw new ConcurrencyException("CATEGORY_CONCURRENCY_CONFLICT", $"Category '{cat.CategoryCode}' was modified concurrently.");
            }

            var normCode = ItemCategory.NormalizeCode(request.CategoryCode);
            var normName = ItemCategory.NormalizeCode(request.CategoryName);

            if (await _context.ItemCategories.AsNoTracking().AnyAsync(c => c.Id != cat.Id && c.NormalizedCategoryCode == normCode, cancellationToken))
            {
                throw new ValidationException(nameof(request.CategoryCode), $"CategoryCode '{normCode}' already exists.");
            }

            if (request.ParentCategoryId.HasValue)
            {
                if (request.ParentCategoryId.Value == cat.Id)
                {
                    throw new DomainException("Category cannot be its own parent.", "CATEGORY_CYCLE_DETECTED");
                }

                var allParents = await _context.ItemCategories
                    .AsNoTracking()
                    .Select(c => new { c.Id, c.ParentCategoryId, c.IsActive, c.CategoryCode })
                    .ToDictionaryAsync(c => c.Id, cancellationToken);

                if (!allParents.TryGetValue(request.ParentCategoryId.Value, out var parent))
                {
                    throw new EntityNotFoundException(nameof(ItemCategory), request.ParentCategoryId.Value);
                }
                if (!parent.IsActive)
                {
                    throw new DomainException($"Parent category '{parent.CategoryCode}' is inactive.", "CATEGORY_PARENT_INACTIVE");
                }

                int? cursor = request.ParentCategoryId;
                int hops = 0;
                while (cursor.HasValue)
                {
                    if (cursor.Value == cat.Id)
                    {
                        throw new DomainException("Reparenting would introduce a cycle in the category hierarchy.", "CATEGORY_CYCLE_DETECTED");
                    }
                    if (++hops > 64)
                    {
                        throw new DomainException("Category hierarchy depth limit exceeded.", "CATEGORY_DEPTH_EXCEEDED");
                    }
                    cursor = allParents.TryGetValue(cursor.Value, out var node) ? node.ParentCategoryId : null;
                }
            }

            var siblingDup = await _context.ItemCategories
                .AsNoTracking()
                .AnyAsync(c => c.Id != cat.Id && c.ParentCategoryId == request.ParentCategoryId && c.NormalizedCategoryName == normName, cancellationToken);
            if (siblingDup)
            {
                throw new ValidationException(nameof(request.CategoryName), $"A sibling category named '{request.CategoryName.Trim()}' already exists.");
            }

            cat.ParentCategoryId = request.ParentCategoryId;
            cat.CategoryCode = normCode;
            cat.NormalizedCategoryCode = normCode;
            cat.CategoryName = request.CategoryName.Trim();
            cat.NormalizedCategoryName = normName;
            cat.Description = request.Description?.Trim();
            cat.TaxCode = request.TaxCode?.Trim();
            cat.StorageAttributeFlag = request.StorageAttributeFlag;
            cat.ConfigRevision++;

            await _context.SaveChangesAsync(cancellationToken);

            return new ItemCategoryDto(
                cat.Id, cat.ParentCategoryId, cat.CategoryCode, cat.CategoryName,
                cat.Description, cat.TaxCode, cat.StorageAttributeFlag, cat.IsActive, cat.ConfigRevision);
        }, cancellationToken);
    }
}

public class SetItemCategoryStatusCommandHandler : IRequestHandler<SetItemCategoryStatusCommand, ItemCategoryDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public SetItemCategoryStatusCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemCategoryDto> Handle(SetItemCategoryStatusCommand request, CancellationToken cancellationToken)
    {
        var caller = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit);
        if (!caller.IsSuperAdmin)
        {
            throw new ForbiddenException("Platform-managed ItemCategory status mutations require SuperAdmin authority.");
        }

        return await _context.ExecuteWithGlobalHierarchyLockAsync(async () =>
        {
            var recheck = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit);
            if (!recheck.IsSuperAdmin)
            {
                throw new ForbiddenException("Platform-managed ItemCategory mutations require SuperAdmin authority.");
            }

            var cat = await _context.ItemCategories
                .FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ItemCategory), request.Id);

            if (!request.IsActive && cat.IsActive)
            {
                await ItemMasterDependencyGuard.EnsureCategoryCanBeDeactivatedOrDeletedAsync(_context, cat.Id, cat.CategoryCode, cancellationToken);
            }

            cat.IsActive = request.IsActive;
            cat.ConfigRevision++;
            await _context.SaveChangesAsync(cancellationToken);

            return new ItemCategoryDto(
                cat.Id, cat.ParentCategoryId, cat.CategoryCode, cat.CategoryName,
                cat.Description, cat.TaxCode, cat.StorageAttributeFlag, cat.IsActive, cat.ConfigRevision);
        }, cancellationToken);
    }
}

public class DeleteItemCategoryCommandHandler : IRequestHandler<DeleteItemCategoryCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public DeleteItemCategoryCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeleteItemCategoryCommand request, CancellationToken cancellationToken)
    {
        var caller = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Delete, Permissions.Items.Edit);
        if (!caller.IsSuperAdmin)
        {
            throw new ForbiddenException("Platform-managed ItemCategory deletion requires SuperAdmin authority.");
        }

        return await _context.ExecuteWithGlobalHierarchyLockAsync(async () =>
        {
            var recheck = await _auth.RequireStaffPermissionAsync(cancellationToken, Permissions.Items.Edit);
            if (!recheck.IsSuperAdmin)
            {
                throw new ForbiddenException("Platform-managed ItemCategory mutations require SuperAdmin authority.");
            }

            var cat = await _context.ItemCategories
                .FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ItemCategory), request.Id);

            await ItemMasterDependencyGuard.EnsureCategoryCanBeDeactivatedOrDeletedAsync(_context, cat.Id, cat.CategoryCode, cancellationToken);

            _context.ItemCategories.Remove(cat);
            await _context.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken);
    }
}

public class AssignItemCategoryCommandHandler : IRequestHandler<AssignItemCategoryCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public AssignItemCategoryCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(AssignItemCategoryCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync(
            _context,
            _auth,
            request.ItemId,
            request.ClientId,
            PartnerAccessMode.Mutate,
            [Permissions.Items.Edit],
            [Permissions.Items.Edit],
            cancellationToken);

        return await _context.ExecuteWithGlobalHierarchyLockAsync(() =>
            _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.ItemId, async () =>
        {
            await _auth.ResolveAuthorizedClientScopeAsync(
                itemClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Items.Edit],
                allowedClientPermissions: [Permissions.Items.Edit],
                accessMode: PartnerAccessMode.Mutate);

            var cat = await _context.ItemCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.CategoryId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ItemCategory), request.CategoryId);

            if (!cat.IsActive)
            {
                throw new DomainException($"Category '{cat.CategoryCode}' is inactive and cannot be assigned.", "CATEGORY_INACTIVE");
            }

            var exists = await _context.ItemCategoryMappings
                .AnyAsync(m => m.ItemId == request.ItemId && m.CategoryId == request.CategoryId, cancellationToken);
            if (!exists)
            {
                _context.ItemCategoryMappings.Add(new ItemCategoryMapping
                {
                    ItemId = request.ItemId,
                    CategoryId = request.CategoryId,
                    CreatedAt = DateTime.UtcNow
                });
                await _context.SaveChangesAsync(cancellationToken);
            }

            return Unit.Value;
        }, cancellationToken), cancellationToken);
    }
}

public class RemoveItemCategoryCommandHandler : IRequestHandler<RemoveItemCategoryCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public RemoveItemCategoryCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(RemoveItemCategoryCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync(
            _context,
            _auth,
            request.ItemId,
            request.ClientId,
            PartnerAccessMode.Mutate,
            [Permissions.Items.Edit],
            [Permissions.Items.Edit],
            cancellationToken);

        return await _context.ExecuteWithGlobalHierarchyLockAsync(() =>
            _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.ItemId, async () =>
        {
            await _auth.ResolveAuthorizedClientScopeAsync(
                itemClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Items.Edit],
                allowedClientPermissions: [Permissions.Items.Edit],
                accessMode: PartnerAccessMode.Mutate);

            var mapping = await _context.ItemCategoryMappings
                .FirstOrDefaultAsync(m => m.ItemId == request.ItemId && m.CategoryId == request.CategoryId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ItemCategoryMapping), request.CategoryId);

            _context.ItemCategoryMappings.Remove(mapping);
            await _context.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken), cancellationToken);
    }
}
