using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Putaway;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Services;

/// <summary>
/// Unified MDM-2.4 policy master service covering AllocationPolicy, PutawayStrategyRule,
/// PickingPolicy, ProductAffinityPolicy, and SlottingPolicy CRUD, lifecycle status, and
/// deterministic effective policy resolution.
/// </summary>
public sealed class PolicyMasterService : IPolicyMasterService
{
    private readonly IApplicationDbContext _context;
    private readonly PolicyMasterAuthorization _auth;
    private readonly ICurrentUserContext _currentUser;

    public PolicyMasterService(
        IApplicationDbContext context,
        PolicyMasterAuthorization auth,
        ICurrentUserContext currentUser)
    {
        _context = context;
        _auth = auth;
        _currentUser = currentUser;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Allocation Policies
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<List<AllocationPolicyDto>> ListAllocationPoliciesAsync(
        Guid facilityId,
        Guid? clientId,
        bool includeInactive,
        CancellationToken ct)
    {
        var (_, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Outbound.OrdersView, ct);

        var targetFacilityId = scopedFacilityId ?? facilityId;
        var query = _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == targetFacilityId);

        if (!includeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        var items = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return items.Select(MapAllocationDto).ToList();
    }

    public async Task<AllocationPolicyDto> GetAllocationPolicyAsync(Guid id, CancellationToken ct)
    {
        var policy = await _context.AllocationPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Outbound.OrdersView, ct);
        return MapAllocationDto(policy);
    }

    public async Task<AllocationPolicyDto> ResolveEffectiveAllocationPolicyAsync(
        Guid facilityId,
        Guid clientId,
        Guid? itemId,
        CancellationToken ct)
    {
        await _auth.AuthorizeReadAsync(clientId, facilityId, Permissions.Outbound.OrdersView, ct);

        int? itemCategoryId = null;
        if (itemId.HasValue)
        {
            itemCategoryId = await _context.ItemCategories
                .AsNoTracking()
                .Where(c => c.CategoryMappings.Any(m => m.ItemId == itemId.Value))
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync(ct);
        }

        var nowUtc = DateTime.UtcNow;
        var candidates = await _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        (p.ClientId == clientId || p.ClientId == null) &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                        (!p.ItemCategoryId.HasValue || (itemCategoryId.HasValue && p.ItemCategoryId.Value == itemCategoryId.Value)))
            .ToListAsync(ct);

        var effective = candidates
            .OrderBy(p => p.ClientId == clientId ? 0 : 1)
            .ThenBy(p => p.ItemCategoryId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        if (effective == null)
        {
            throw new EntityNotFoundException(nameof(AllocationPolicy), facilityId);
        }

        return MapAllocationDto(effective);
    }

    public async Task<AllocationPolicyDto> CreateAllocationPolicyAsync(CreateAllocationPolicyRequest request, CancellationToken ct)
    {
        var clientId = NormalizeOptionalGuid(request.ClientId);
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        if (!Enum.IsDefined(typeof(AllocationStrategyType), request.DefaultStrategy))
        {
            throw new ValidationException(nameof(request.DefaultStrategy), "Invalid allocation strategy.");
        }
        if (request.MinDaysBeforeExpiry < 0)
        {
            throw new ValidationException(nameof(request.MinDaysBeforeExpiry), "MinDaysBeforeExpiry cannot be negative.");
        }

        await _auth.AuthorizeWriteAsync(clientId, request.FacilityId, Permissions.Outbound.OrdersManage, ct);
        await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

        await _context.BeginTransactionAsync(ct);
        try
        {
            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "ALLOCATION_POLICY",
                request.FacilityId,
                clientId?.ToString("N") ?? "DEFAULT",
                ct);

            await _auth.AuthorizeWriteAsync(clientId, request.FacilityId, Permissions.Outbound.OrdersManage, ct);

            var duplicate = await _context.AllocationPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == clientId &&
                               p.ItemCategoryId == request.ItemCategoryId &&
                               p.IsActive, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active allocation policy already exists for this facility, client scope, and category.");
            }

            var entity = new AllocationPolicy
            {
                ClientId = clientId,
                PolicyScope = clientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                ItemCategoryId = request.ItemCategoryId,
                DefaultStrategy = request.DefaultStrategy,
                AllowPartialAllocation = request.AllowPartialAllocation,
                AllowMixedLots = request.AllowMixedLots,
                MinDaysBeforeExpiry = request.MinDaysBeforeExpiry,
                Priority = request.Priority,
                EffectiveFromUtc = request.EffectiveFromUtc ?? DateTime.UtcNow,
                EffectiveToUtc = request.EffectiveToUtc,
                ConfigRevision = 1,
                IsActive = true
            };

            _context.AllocationPolicies.Add(entity);
            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapAllocationDto(entity);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<AllocationPolicyDto> UpdateAllocationPolicyAsync(Guid id, UpdateAllocationPolicyRequest request, CancellationToken ct)
    {
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        if (!Enum.IsDefined(typeof(AllocationStrategyType), request.DefaultStrategy))
        {
            throw new ValidationException(nameof(request.DefaultStrategy), "Invalid allocation strategy.");
        }
        if (request.MinDaysBeforeExpiry < 0)
        {
            throw new ValidationException(nameof(request.MinDaysBeforeExpiry), "MinDaysBeforeExpiry cannot be negative.");
        }

        await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.AllocationPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.OrdersManage, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "ALLOCATION_POLICY",
                existing.FacilityId,
                existing.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.OrdersManage, ct);

            if (existing.IsActive && existing.ItemCategoryId != request.ItemCategoryId)
            {
                var duplicate = await _context.AllocationPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ItemCategoryId == request.ItemCategoryId &&
                                   p.IsActive, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("An active allocation policy already exists for this facility, client scope, and category.");
                }
            }

            existing.ItemCategoryId = request.ItemCategoryId;
            existing.DefaultStrategy = request.DefaultStrategy;
            existing.AllowPartialAllocation = request.AllowPartialAllocation;
            existing.AllowMixedLots = request.AllowMixedLots;
            existing.MinDaysBeforeExpiry = request.MinDaysBeforeExpiry;
            existing.Priority = request.Priority;
            existing.EffectiveFromUtc = request.EffectiveFromUtc;
            existing.EffectiveToUtc = request.EffectiveToUtc;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapAllocationDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<AllocationPolicyDto> SetAllocationPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.AllocationPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.OrdersManage, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "ALLOCATION_POLICY",
                existing.FacilityId,
                existing.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.OrdersManage, ct);

            if (isActive && !existing.IsActive)
            {
                var duplicate = await _context.AllocationPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ItemCategoryId == existing.ItemCategoryId &&
                                   p.IsActive, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("Another active allocation policy already exists for this scope.");
                }
            }

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapAllocationDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task DeleteAllocationPolicyAsync(Guid id, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.AllocationPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.OrdersManage, ct);

            existing.IsActive = false;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Putaway Strategy Rules (extensions)
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<PutawayStrategyRuleDto> GetPutawayStrategyAsync(Guid id, CancellationToken ct)
    {
        var rule = await _context.PutawayStrategyRules
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

        await _auth.AuthorizeReadAsync(rule.ClientId, rule.FacilityId, Permissions.Inbound.PutawayRules, ct);
        return MapPutawayDto(rule);
    }

    public async Task<PutawayStrategyRuleDto?> ResolveEffectivePutawayStrategyAsync(
        Guid facilityId,
        Guid clientId,
        Guid itemId,
        CancellationToken ct)
    {
        await _auth.AuthorizeReadAsync(clientId, facilityId, Permissions.Inbound.PutawayRules, ct);

        var item = await _context.Items
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == itemId && !i.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(Item), itemId);

        var resolved = await PutawaySafetyValidator.ResolveEffectiveRuleAsync(_context, clientId, facilityId, item, ct);
        return resolved == null ? null : MapPutawayDto(resolved);
    }

    public async Task<PutawayStrategyRuleDto> UpdatePutawayStrategyAsync(Guid id, UpdatePutawayStrategyRequest request, CancellationToken ct)
    {
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        if (string.IsNullOrWhiteSpace(request.RuleName))
        {
            throw new ValidationException(nameof(request.RuleName), "RuleName is required.");
        }
        if (request.Sequence <= 0)
        {
            throw new ValidationException(nameof(request.Sequence), "Sequence must be greater than zero.");
        }

        await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.PutawayStrategyRules
                .FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Inbound.PutawayRules, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "PUTAWAY_RULE",
                existing.FacilityId,
                existing.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Inbound.PutawayRules, ct);

            if (request.PreferredZoneId.HasValue)
            {
                var zoneExists = await _context.WarehouseZones
                    .AsNoTracking()
                    .AnyAsync(z => z.Id == request.PreferredZoneId.Value &&
                                   z.FacilityId == existing.FacilityId &&
                                   !z.IsDeleted &&
                                   z.IsActive, ct);
                if (!zoneExists)
                {
                    throw new EntityNotFoundException(nameof(WarehouseZone), request.PreferredZoneId.Value);
                }
            }

            existing.ItemCategoryId = request.ItemCategoryId;
            existing.PreferredZoneId = request.PreferredZoneId;
            existing.PreferredLocationType = request.PreferredLocationType;
            existing.Sequence = request.Sequence;
            existing.RuleName = request.RuleName.Trim();
            existing.TempClassRequirement = request.TempClassRequirement;
            existing.TargetVelocity = request.TargetVelocity;
            existing.PreferConsolidation = request.PreferConsolidation;
            existing.AllowDynamicOverflow = request.AllowDynamicOverflow;
            existing.EffectiveFromUtc = request.EffectiveFromUtc ?? existing.EffectiveFromUtc;
            existing.EffectiveToUtc = request.EffectiveToUtc;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapPutawayDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<PutawayStrategyRuleDto> SetPutawayStrategyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.PutawayStrategyRules
                .FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Inbound.PutawayRules, ct);

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapPutawayDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task DeletePutawayStrategyAsync(Guid id, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.PutawayStrategyRules
                .FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Inbound.PutawayRules, ct);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.DeletedBy = _currentUser.UserId;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Picking Policies
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<List<PickingPolicyDto>> ListPickingPoliciesAsync(
        Guid facilityId,
        Guid? clientId,
        bool includeInactive,
        CancellationToken ct)
    {
        var (_, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Outbound.TasksView, ct);

        var targetFacilityId = scopedFacilityId ?? facilityId;
        var query = _context.PickingPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == targetFacilityId && !p.IsDeleted);

        if (!includeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        var items = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return items.Select(MapPickingDto).ToList();
    }

    public async Task<PickingPolicyDto> GetPickingPolicyAsync(Guid id, CancellationToken ct)
    {
        var policy = await _context.PickingPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Outbound.TasksView, ct);
        return MapPickingDto(policy);
    }

    public async Task<PickingPolicy> ResolveEffectivePickingPolicyEntityAsync(
        Guid facilityId,
        Guid clientId,
        Guid? itemId,
        CancellationToken ct)
    {
        int? itemCategoryId = null;
        if (itemId.HasValue)
        {
            itemCategoryId = await _context.ItemCategories
                .AsNoTracking()
                .Where(c => c.CategoryMappings.Any(m => m.ItemId == itemId.Value))
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync(ct);
        }

        var nowUtc = DateTime.UtcNow;
        var candidates = await _context.PickingPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        (p.ClientId == clientId || p.ClientId == null) &&
                        p.IsActive &&
                        !p.IsDeleted &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                        (!p.ItemCategoryId.HasValue || (itemCategoryId.HasValue && p.ItemCategoryId.Value == itemCategoryId.Value)))
            .ToListAsync(ct);

        return candidates
            .OrderBy(p => p.ClientId == clientId ? 0 : 1)
            .ThenBy(p => p.ItemCategoryId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .FirstOrDefault()
            ?? new PickingPolicy
            {
                ClientId = null,
                PolicyScope = PolicyScope.FacilityDefault,
                FacilityId = facilityId,
                Name = "Default Facility Picking Policy",
                RouteMode = PickRouteMode.Serpentine,
                PickingMethod = PickingMethod.Discrete,
                RequireItemScanVerification = true,
                RequireLocationScanVerification = true,
                RequireLotScanVerification = true,
                EnforceFefoForExpiringLots = true,
                AllowShortPick = true,
                Priority = 100,
                IsActive = true
            };
    }

    public async Task<PickingPolicyDto> ResolveEffectivePickingPolicyAsync(
        Guid facilityId,
        Guid clientId,
        Guid? itemId,
        CancellationToken ct)
    {
        await _auth.AuthorizeReadAsync(clientId, facilityId, Permissions.Outbound.TasksView, ct);
        var entity = await ResolveEffectivePickingPolicyEntityAsync(facilityId, clientId, itemId, ct);
        return MapPickingDto(entity);
    }

    public async Task<PickingPolicyDto> CreatePickingPolicyAsync(CreatePickingPolicyRequest request, CancellationToken ct)
    {
        var clientId = NormalizeOptionalGuid(request.ClientId);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        if (request.ShortPickAutoLockThreshold < 0m)
        {
            throw new ValidationException(nameof(request.ShortPickAutoLockThreshold), "ShortPickAutoLockThreshold cannot be negative.");
        }
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);

        await _auth.AuthorizeWriteAsync(clientId, request.FacilityId, Permissions.Outbound.TasksManage, ct);
        await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

        await _context.BeginTransactionAsync(ct);
        try
        {
            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "PICKING_POLICY",
                request.FacilityId,
                clientId?.ToString("N") ?? "DEFAULT",
                ct);

            await _auth.AuthorizeWriteAsync(clientId, request.FacilityId, Permissions.Outbound.TasksManage, ct);

            var duplicate = await _context.PickingPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == clientId &&
                               p.ItemCategoryId == request.ItemCategoryId &&
                               p.IsActive &&
                               !p.IsDeleted, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active picking policy already exists for this facility, client scope, and category.");
            }

            var entity = new PickingPolicy
            {
                ClientId = clientId,
                PolicyScope = clientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                ItemCategoryId = request.ItemCategoryId,
                Name = request.Name.Trim(),
                RouteMode = request.RouteMode,
                PickingMethod = request.PickingMethod,
                RequireItemScanVerification = request.RequireItemScanVerification,
                RequireLocationScanVerification = request.RequireLocationScanVerification,
                RequireLotScanVerification = request.RequireLotScanVerification,
                EnforceFefoForExpiringLots = request.EnforceFefoForExpiringLots,
                AllowShortPick = request.AllowShortPick,
                ShortPickAutoLockThreshold = request.ShortPickAutoLockThreshold,
                AllowSupervisorOverride = request.AllowSupervisorOverride,
                RequireSupervisorOverrideReason = request.RequireSupervisorOverrideReason,
                Priority = request.Priority,
                EffectiveFromUtc = request.EffectiveFromUtc ?? DateTime.UtcNow,
                EffectiveToUtc = request.EffectiveToUtc,
                ConfigRevision = 1,
                IsActive = true
            };

            _context.PickingPolicies.Add(entity);
            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapPickingDto(entity);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<PickingPolicyDto> UpdatePickingPolicyAsync(Guid id, UpdatePickingPolicyRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.PickingPolicies
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.TasksManage, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "PICKING_POLICY",
                existing.FacilityId,
                existing.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.TasksManage, ct);

            if (existing.IsActive && existing.ItemCategoryId != request.ItemCategoryId)
            {
                var duplicate = await _context.PickingPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ItemCategoryId == request.ItemCategoryId &&
                                   p.IsActive &&
                                   !p.IsDeleted, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("An active picking policy already exists for this scope.");
                }
            }

            existing.ItemCategoryId = request.ItemCategoryId;
            existing.Name = request.Name.Trim();
            existing.RouteMode = request.RouteMode;
            existing.PickingMethod = request.PickingMethod;
            existing.RequireItemScanVerification = request.RequireItemScanVerification;
            existing.RequireLocationScanVerification = request.RequireLocationScanVerification;
            existing.RequireLotScanVerification = request.RequireLotScanVerification;
            existing.EnforceFefoForExpiringLots = request.EnforceFefoForExpiringLots;
            existing.AllowShortPick = request.AllowShortPick;
            existing.ShortPickAutoLockThreshold = request.ShortPickAutoLockThreshold;
            existing.AllowSupervisorOverride = request.AllowSupervisorOverride;
            existing.RequireSupervisorOverrideReason = request.RequireSupervisorOverrideReason;
            existing.Priority = request.Priority;
            existing.EffectiveFromUtc = request.EffectiveFromUtc;
            existing.EffectiveToUtc = request.EffectiveToUtc;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapPickingDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<PickingPolicyDto> SetPickingPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.PickingPolicies
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.TasksManage, ct);

            if (isActive && !existing.IsActive)
            {
                var duplicate = await _context.PickingPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ItemCategoryId == existing.ItemCategoryId &&
                                   p.IsActive &&
                                   !p.IsDeleted, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("Another active picking policy already exists for this scope.");
                }
            }

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapPickingDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task DeletePickingPolicyAsync(Guid id, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.PickingPolicies
                .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Outbound.TasksManage, ct);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.DeletedBy = _currentUser.UserId;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Product Affinity Policies
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<List<ProductAffinityPolicySummaryDto>> ListProductAffinityPoliciesAsync(
        Guid? facilityId,
        Guid? clientId,
        bool includeInactive,
        CancellationToken ct)
    {
        var (_, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Analytics.SlottingView, ct);

        var query = _context.ProductAffinityPolicies.AsNoTracking().AsQueryable();

        if (scopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == scopedFacilityId.Value || p.FacilityId == null);
        }

        if (!includeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        var items = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenByDescending(p => p.Version)
            .ToListAsync(ct);

        return items.Select(MapAffinityDto).ToList();
    }

    public async Task<ProductAffinityPolicySummaryDto> GetProductAffinityPolicyAsync(Guid id, CancellationToken ct)
    {
        var policy = await _context.ProductAffinityPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Analytics.SlottingView, ct);
        return MapAffinityDto(policy);
    }

    public async Task<ProductAffinityPolicySummaryDto> CreateProductAffinityPolicyAsync(CreateProductAffinityPolicyRequest request, CancellationToken ct)
    {
        var clientId = NormalizeOptionalGuid(request.ClientId);
        var facilityId = NormalizeOptionalGuid(request.FacilityId);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        ValidateEffectiveWindow(request.SeasonalStartDateUtc, request.SeasonalEndDateUtc);

        await _auth.AuthorizeWriteAsync(clientId, facilityId, Permissions.Analytics.SlottingManage, ct);

        await _context.BeginTransactionAsync(ct);
        try
        {
            var entity = new ProductAffinityPolicy
            {
                ClientId = clientId,
                PolicyScope = clientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = facilityId,
                Name = request.Name.Trim(),
                AnalysisWindowDays = request.AnalysisWindowDays,
                MinOrderCount = request.MinOrderCount,
                MinCoOccurrenceCount = request.MinCoOccurrenceCount,
                MinSupport = request.MinSupport,
                MinConfidence = request.MinConfidence,
                MinLift = request.MinLift,
                MinClusterLift = request.MinClusterLift,
                MaxClusterSize = request.MaxClusterSize,
                WeightProductAffinity = request.WeightProductAffinity,
                IncludeUnassignedFacilityOrders = request.IncludeUnassignedFacilityOrders,
                SeasonalStartDateUtc = request.SeasonalStartDateUtc,
                SeasonalEndDateUtc = request.SeasonalEndDateUtc,
                IsActive = true,
                Version = 1
            };

            _context.ProductAffinityPolicies.Add(entity);
            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapAffinityDto(entity);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<ProductAffinityPolicySummaryDto> UpdateProductAffinityPolicyAsync(Guid id, UpdateProductAffinityPolicyRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        ValidateEffectiveWindow(request.SeasonalStartDateUtc, request.SeasonalEndDateUtc);

        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.ProductAffinityPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Analytics.SlottingManage, ct);

            existing.Name = request.Name.Trim();
            existing.AnalysisWindowDays = request.AnalysisWindowDays;
            existing.MinOrderCount = request.MinOrderCount;
            existing.MinCoOccurrenceCount = request.MinCoOccurrenceCount;
            existing.MinSupport = request.MinSupport;
            existing.MinConfidence = request.MinConfidence;
            existing.MinLift = request.MinLift;
            existing.MinClusterLift = request.MinClusterLift;
            existing.MaxClusterSize = request.MaxClusterSize;
            existing.WeightProductAffinity = request.WeightProductAffinity;
            existing.IncludeUnassignedFacilityOrders = request.IncludeUnassignedFacilityOrders;
            existing.SeasonalStartDateUtc = request.SeasonalStartDateUtc;
            existing.SeasonalEndDateUtc = request.SeasonalEndDateUtc;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapAffinityDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<ProductAffinityPolicySummaryDto> SetProductAffinityPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.ProductAffinityPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Analytics.SlottingManage, ct);

            existing.IsActive = isActive;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapAffinityDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task DeleteProductAffinityPolicyAsync(Guid id, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.ProductAffinityPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Analytics.SlottingManage, ct);

            existing.IsActive = false;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Slotting Policy Extensions
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<List<SlottingPolicyDto>> ListSlottingPoliciesAsync(
        Guid? facilityId,
        Guid? clientId,
        bool includeInactive,
        CancellationToken ct)
    {
        var (_, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Analytics.SlottingView, ct);

        var query = _context.SlottingPolicies.AsNoTracking().AsQueryable();

        if (scopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == scopedFacilityId.Value || p.FacilityId == null);
        }

        if (!includeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        var items = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenByDescending(p => p.Version)
            .ToListAsync(ct);

        return items.Select(MapSlottingDto).ToList();
    }

    public async Task<SlottingPolicyDto> UpdateSlottingPolicyAsync(Guid id, UpdateSlottingPolicyRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        if (request.GoldenZoneMinZMeters < 0m || request.GoldenZoneMaxZMeters <= request.GoldenZoneMinZMeters)
        {
            throw new ValidationException(nameof(request.GoldenZoneMinZMeters), "Golden zone boundaries must be valid.");
        }
        if (request.MaxRelocationsPerBatch <= 0 || request.MaxRelocationsPerBatch > 500)
        {
            throw new ValidationException(nameof(request.MaxRelocationsPerBatch), "MaxRelocationsPerBatch must be between 1 and 500.");
        }

        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.SlottingPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Analytics.SlottingManage, ct);

            existing.Name = request.Name.Trim();
            existing.Description = request.Description;
            existing.GoldenZoneMinZMeters = request.GoldenZoneMinZMeters;
            existing.GoldenZoneMaxZMeters = request.GoldenZoneMaxZMeters;
            existing.ProtectDeadStockFromUnnecessaryRelocation = request.ProtectDeadStockFromUnnecessaryRelocation;
            existing.MaxRelocationsPerBatch = request.MaxRelocationsPerBatch;
            existing.MinLaborSavingsUsd = request.MinLaborSavingsUsd;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapSlottingDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<SlottingPolicyDto> SetSlottingPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.SlottingPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Analytics.SlottingManage, ct);

            existing.IsActive = isActive;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);

            return MapSlottingDto(existing);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task DeleteSlottingPolicyAsync(Guid id, CancellationToken ct)
    {
        await _context.BeginTransactionAsync(ct);
        try
        {
            var existing = await _context.SlottingPolicies
                .FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

            await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, Permissions.Analytics.SlottingManage, ct);

            existing.IsActive = false;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            await _context.CommitTransactionAsync(ct);
        }
        catch
        {
            await _context.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Helpers & Mappers
    // ──────────────────────────────────────────────────────────────────────────

    private static Guid? NormalizeOptionalGuid(Guid? value) =>
        value.HasValue && value.Value != Guid.Empty ? value.Value : null;

    private static void ValidateEffectiveWindow(DateTime? from, DateTime? to)
    {
        if (from.HasValue && to.HasValue && from.Value > to.Value)
        {
            throw new ValidationException("EffectiveToUtc", "EffectiveToUtc must be greater than or equal to EffectiveFromUtc.");
        }
    }

    private async Task ValidateCategoryExistsAsync(int? categoryId, CancellationToken ct)
    {
        if (!categoryId.HasValue) return;
        var exists = await _context.ItemCategories
            .AsNoTracking()
            .AnyAsync(c => c.Id == categoryId.Value && c.IsActive, ct);
        if (!exists)
        {
            throw new EntityNotFoundException(nameof(ItemCategory), categoryId.Value);
        }
    }

    private static AllocationPolicyDto MapAllocationDto(AllocationPolicy p) => new(
        p.Id,
        p.ClientId,
        p.PolicyScope,
        p.FacilityId,
        p.ItemCategoryId,
        p.DefaultStrategy,
        p.AllowPartialAllocation,
        p.AllowMixedLots,
        p.MinDaysBeforeExpiry,
        p.Priority,
        p.EffectiveFromUtc,
        p.EffectiveToUtc,
        p.ConfigRevision,
        p.IsActive,
        p.Version);

    private static PutawayStrategyRuleDto MapPutawayDto(PutawayStrategyRule r) => new()
    {
        Id = r.Id,
        ClientId = r.ClientId,
        PolicyScope = r.PolicyScope,
        FacilityId = r.FacilityId,
        ItemCategoryId = r.ItemCategoryId,
        PreferredZoneId = r.PreferredZoneId,
        PreferredLocationType = r.PreferredLocationType,
        Sequence = r.Sequence,
        RuleName = r.RuleName,
        TempClassRequirement = r.TempClassRequirement,
        TargetVelocity = r.TargetVelocity,
        PreferConsolidation = r.PreferConsolidation,
        AllowDynamicOverflow = r.AllowDynamicOverflow,
        EffectiveFromUtc = r.EffectiveFromUtc,
        EffectiveToUtc = r.EffectiveToUtc,
        ConfigRevision = r.ConfigRevision,
        IsActive = r.IsActive,
        Version = r.Version
    };

    private static PickingPolicyDto MapPickingDto(PickingPolicy p) => new(
        p.Id,
        p.ClientId,
        p.PolicyScope,
        p.FacilityId,
        p.ItemCategoryId,
        p.Name,
        p.RouteMode,
        p.PickingMethod,
        p.RequireItemScanVerification,
        p.RequireLocationScanVerification,
        p.RequireLotScanVerification,
        p.EnforceFefoForExpiringLots,
        p.AllowShortPick,
        p.ShortPickAutoLockThreshold,
        p.AllowSupervisorOverride,
        p.RequireSupervisorOverrideReason,
        p.Priority,
        p.EffectiveFromUtc,
        p.EffectiveToUtc,
        p.ConfigRevision,
        p.IsActive,
        p.Version);

    private static ProductAffinityPolicySummaryDto MapAffinityDto(ProductAffinityPolicy p) => new(
        p.Id,
        p.ClientId,
        p.PolicyScope,
        p.FacilityId,
        p.Name,
        p.AnalysisWindowDays,
        p.MinOrderCount,
        p.MinCoOccurrenceCount,
        p.MinSupport,
        p.MinConfidence,
        p.MinLift,
        p.MinClusterLift,
        p.MaxClusterSize,
        p.WeightProductAffinity,
        p.IncludeUnassignedFacilityOrders,
        p.SeasonalStartDateUtc,
        p.SeasonalEndDateUtc,
        p.IsActive,
        p.Version);

    private static SlottingPolicyDto MapSlottingDto(SlottingPolicy p) => new()
    {
        Id = p.Id,
        FacilityId = p.FacilityId,
        ClientId = p.ClientId,
        ZoneId = p.ZoneId,
        Name = p.Name,
        Description = p.Description,
        PrimaryGoal = p.PrimaryGoal,
        SecondaryGoal = p.SecondaryGoal,
        GoldenZoneMinZMeters = p.GoldenZoneMinZMeters,
        GoldenZoneMaxZMeters = p.GoldenZoneMaxZMeters,
        GoldenZoneShelfLevels = p.GoldenZoneShelfLevels,
        TargetClassAPickFace = p.TargetClassAPickFace,
        TargetClassBIntermediate = p.TargetClassBIntermediate,
        TargetClassCReserve = p.TargetClassCReserve,
        ProtectDeadStockFromUnnecessaryRelocation = p.ProtectDeadStockFromUnnecessaryRelocation,
        MaxRelocationsPerBatch = p.MaxRelocationsPerBatch,
        MinLaborSavingsUsd = p.MinLaborSavingsUsd,
        EstimatedRelocationLaborMinutes = p.EstimatedRelocationLaborMinutes,
        LaborHourlyRateUsd = p.LaborHourlyRateUsd,
        DisruptionPenaltyWeight = p.DisruptionPenaltyWeight,
        WeightTravelDistance = p.WeightTravelDistance,
        WeightErgonomics = p.WeightErgonomics,
        WeightPickDensity = p.WeightPickDensity,
        WeightAbcAffinity = p.WeightAbcAffinity,
        WeightVelocityAffinity = p.WeightVelocityAffinity,
        WeightCubeFill = p.WeightCubeFill,
        WeightProductAffinity = p.WeightProductAffinity,
        WeightFinancialBenefit = p.WeightFinancialBenefit,
        WeightOperationalUrgency = p.WeightOperationalUrgency,
        WeightPlacementSuitability = p.WeightPlacementSuitability,
        WeightDisruptionPenalty = p.WeightDisruptionPenalty,
        MaxProjectionAgeDays = p.MaxProjectionAgeDays,
        IsActive = p.IsActive,
        Version = p.Version,
        EffectiveFromUtc = p.EffectiveFromUtc
    };
}
