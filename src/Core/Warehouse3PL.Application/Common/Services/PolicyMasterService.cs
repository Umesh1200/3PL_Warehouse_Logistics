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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));

        var (_, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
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
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return items.Select(MapAllocationDto).ToList();
    }

    public async Task<AllocationPolicyDto> GetAllocationPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        await _auth.AuthorizeReadAsync(null, null, Permissions.Outbound.OrdersView, ct);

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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));

        await _auth.AuthorizeReadAsync(clientId, facilityId, Permissions.Outbound.OrdersView, ct);

        var itemCategoryIds = itemId.HasValue
            ? await _context.ItemCategories
                .AsNoTracking()
                .Where(c => c.IsActive && c.CategoryMappings.Any(m => m.ItemId == itemId.Value))
                .Select(c => c.Id)
                .ToListAsync(ct)
            : [];

        var nowUtc = DateTime.UtcNow;
        var candidates = await _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        (p.ClientId == clientId || p.ClientId == null) &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                        (!p.ItemCategoryId.HasValue || itemCategoryIds.Contains(p.ItemCategoryId.Value)))
            .ToListAsync(ct);

        var effective = candidates
            .OrderBy(p => p.ClientId == clientId ? 0 : 1)
            .ThenBy(p => p.ItemCategoryId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
            .ThenBy(p => p.Id)
            .FirstOrDefault()
            ?? throw new EntityNotFoundException(nameof(AllocationPolicy), facilityId);

        return MapAllocationDto(effective);
    }

    public async Task<AllocationPolicyDto> CreateAllocationPolicyAsync(CreateAllocationPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        if (!Enum.IsDefined(typeof(AllocationStrategyType), request.DefaultStrategy))
        {
            throw new ValidationException(nameof(request.DefaultStrategy), "Invalid allocation strategy.");
        }
        if (request.MinDaysBeforeExpiry < 0)
        {
            throw new ValidationException(nameof(request.MinDaysBeforeExpiry), "MinDaysBeforeExpiry cannot be negative.");
        }

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Outbound.OrdersManage, ct);

        return await ExecuteWithPolicyLockAsync(request.ClientId, request.FacilityId, null, request.ItemCategoryId, async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Outbound.OrdersManage, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "ALLOCATION_POLICY",
                request.FacilityId,
                request.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var duplicate = await _context.AllocationPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == request.ClientId &&
                               p.ItemCategoryId == request.ItemCategoryId &&
                               p.IsActive, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active allocation policy already exists for this facility, client scope, and category.");
            }

            var entity = new AllocationPolicy
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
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
            return MapAllocationDto(entity);
        }, ct);
    }

    public async Task<AllocationPolicyDto> UpdateAllocationPolicyAsync(Guid id, UpdateAllocationPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        if (!Enum.IsDefined(typeof(AllocationStrategyType), request.DefaultStrategy))
        {
            throw new ValidationException(nameof(request.DefaultStrategy), "Invalid allocation strategy.");
        }
        if (request.MinDaysBeforeExpiry < 0)
        {
            throw new ValidationException(nameof(request.MinDaysBeforeExpiry), "MinDaysBeforeExpiry cannot be negative.");
        }

        var scopeInfo = await _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId, p.ItemCategoryId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.OrdersManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, lockCategoryHierarchy: true, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.OrdersManage, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "ALLOCATION_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.AllocationPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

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
            return MapAllocationDto(existing);
        }, ct);
    }

    public async Task<AllocationPolicyDto> SetAllocationPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId, p.ItemCategoryId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.OrdersManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, lockCategoryHierarchy: true, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.OrdersManage, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "ALLOCATION_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.AllocationPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

            if (isActive && !existing.IsActive)
            {
                await ValidateCategoryExistsAsync(existing.ItemCategoryId, ct);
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
            return MapAllocationDto(existing);
        }, ct);
    }

    public async Task DeleteAllocationPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.OrdersManage, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.OrdersManage, ct);
            var existing = await _context.AllocationPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(AllocationPolicy), id);

            existing.IsActive = false;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Putaway Strategy Rules (extensions)
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<PutawayStrategyRuleDto> GetPutawayStrategyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        await _auth.AuthorizeReadAsync(null, null, Permissions.Inbound.PutawayRules, ct);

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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));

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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.PreferredZoneId, nameof(request.PreferredZoneId));
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);
        if (string.IsNullOrWhiteSpace(request.RuleName))
        {
            throw new ValidationException(nameof(request.RuleName), "RuleName is required.");
        }
        if (request.Sequence <= 0)
        {
            throw new ValidationException(nameof(request.Sequence), "Sequence must be greater than zero.");
        }

        var scopeInfo = await _context.PutawayStrategyRules
            .AsNoTracking()
            .Where(r => r.Id == id && !r.IsDeleted)
            .Select(r => new { r.ClientId, r.FacilityId, r.ItemCategoryId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inbound.PutawayRules, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, request.PreferredZoneId, lockCategoryHierarchy: true, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inbound.PutawayRules, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);
            await ValidateZoneExistsAsync(scopeInfo.FacilityId, request.PreferredZoneId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "PUTAWAY_RULE",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.PutawayStrategyRules.FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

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
            return MapPutawayDto(existing);
        }, ct);
    }

    public async Task<PutawayStrategyRuleDto> SetPutawayStrategyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.PutawayStrategyRules
            .AsNoTracking()
            .Where(r => r.Id == id && !r.IsDeleted)
            .Select(r => new { r.ClientId, r.FacilityId, r.PreferredZoneId, r.ItemCategoryId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inbound.PutawayRules, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, scopeInfo.PreferredZoneId, lockCategoryHierarchy: true, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inbound.PutawayRules, ct);
            var existing = await _context.PutawayStrategyRules.FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

            if (isActive && !existing.IsActive)
            {
                async Task<PutawayStrategyRuleDto> ActivateRuleAsync()
                {
                    await ValidateCategoryExistsAsync(existing.ItemCategoryId, ct);
                    await ValidateZoneExistsAsync(existing.FacilityId, existing.PreferredZoneId, ct);

                    existing.IsActive = true;
                    existing.ConfigRevision++;
                    existing.Version++;

                    await _context.SaveChangesAsync(ct);
                    return MapPutawayDto(existing);
                }

                if (existing.PreferredZoneId.HasValue && existing.PreferredZoneId != scopeInfo.PreferredZoneId)
                {
                    return await _context.ExecuteWithZoneLifecycleLockAsync(existing.FacilityId, existing.PreferredZoneId.Value, ActivateRuleAsync, ct);
                }

                return await ActivateRuleAsync();
            }

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapPutawayDto(existing);
        }, ct);
    }

    public async Task DeletePutawayStrategyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.PutawayStrategyRules
            .AsNoTracking()
            .Where(r => r.Id == id && !r.IsDeleted)
            .Select(r => new { r.ClientId, r.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inbound.PutawayRules, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inbound.PutawayRules, ct);
            var existing = await _context.PutawayStrategyRules.FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PutawayStrategyRule), id);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.DeletedBy = _currentUser.UserId;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));

        var (_, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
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
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return items.Select(MapPickingDto).ToList();
    }

    public async Task<PickingPolicyDto> GetPickingPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        await _auth.AuthorizeReadAsync(null, null, Permissions.Outbound.TasksView, ct);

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
        var itemCategoryIds = itemId.HasValue
            ? await _context.ItemCategories
                .AsNoTracking()
                .Where(c => c.IsActive && c.CategoryMappings.Any(m => m.ItemId == itemId.Value))
                .Select(c => c.Id)
                .ToListAsync(ct)
            : [];

        var nowUtc = DateTime.UtcNow;
        var candidates = await _context.PickingPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        (p.ClientId == clientId || p.ClientId == null) &&
                        p.IsActive &&
                        !p.IsDeleted &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                        (!p.ItemCategoryId.HasValue || itemCategoryIds.Contains(p.ItemCategoryId.Value)))
            .ToListAsync(ct);

        return candidates
            .OrderBy(p => p.ClientId == clientId ? 0 : 1)
            .ThenBy(p => p.ItemCategoryId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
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
                ShortPickAutoLockThreshold = 10m,
                AllowSupervisorOverride = true,
                RequireSupervisorOverrideReason = true,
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));

        await _auth.AuthorizeReadAsync(clientId, facilityId, Permissions.Outbound.TasksView, ct);
        var entity = await ResolveEffectivePickingPolicyEntityAsync(facilityId, clientId, itemId, ct);
        return MapPickingDto(entity);
    }

    public async Task<PickingPolicyDto> CreatePickingPolicyAsync(CreatePickingPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        if (request.ShortPickAutoLockThreshold < 0m)
        {
            throw new ValidationException(nameof(request.ShortPickAutoLockThreshold), "ShortPickAutoLockThreshold cannot be negative.");
        }
        ValidateSupportedPickingOptions(request.RouteMode, request.PickingMethod);
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Outbound.TasksManage, ct);

        return await ExecuteWithPolicyLockAsync(request.ClientId, request.FacilityId, null, request.ItemCategoryId, async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Outbound.TasksManage, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "PICKING_POLICY",
                request.FacilityId,
                request.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var duplicate = await _context.PickingPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == request.ClientId &&
                               p.ItemCategoryId == request.ItemCategoryId &&
                               p.IsActive &&
                               !p.IsDeleted, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active picking policy already exists for this facility, client scope, and category.");
            }

            var entity = new PickingPolicy
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                ItemCategoryId = request.ItemCategoryId,
                Name = request.Name.Trim(),
                RouteMode = request.RouteMode,
                PickingMethod = request.PickingMethod,
                RequireItemScanVerification = true,
                RequireLocationScanVerification = true,
                RequireLotScanVerification = true,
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
            return MapPickingDto(entity);
        }, ct);
    }

    public async Task<PickingPolicyDto> UpdatePickingPolicyAsync(Guid id, UpdatePickingPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        if (request.ShortPickAutoLockThreshold < 0m)
        {
            throw new ValidationException(nameof(request.ShortPickAutoLockThreshold), "ShortPickAutoLockThreshold cannot be negative.");
        }
        ValidateSupportedPickingOptions(request.RouteMode, request.PickingMethod);
        ValidateEffectiveWindow(request.EffectiveFromUtc, request.EffectiveToUtc);

        var scopeInfo = await _context.PickingPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId, p.ItemCategoryId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.TasksManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, lockCategoryHierarchy: true, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.TasksManage, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "PICKING_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.PickingPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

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
            existing.RequireItemScanVerification = true;
            existing.RequireLocationScanVerification = true;
            existing.RequireLotScanVerification = true;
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
            return MapPickingDto(existing);
        }, ct);
    }

    public async Task<PickingPolicyDto> SetPickingPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.PickingPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId, p.ItemCategoryId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.TasksManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, lockCategoryHierarchy: true, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.TasksManage, ct);
            var existing = await _context.PickingPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

            if (isActive && !existing.IsActive)
            {
                await ValidateCategoryExistsAsync(existing.ItemCategoryId, ct);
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
            return MapPickingDto(existing);
        }, ct);
    }

    public async Task DeletePickingPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.PickingPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.TasksManage, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.TasksManage, ct);
            var existing = await _context.PickingPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(PickingPolicy), id);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.DeletedBy = _currentUser.UserId;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));

        var (_, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        await _auth.AuthorizeReadAsync(null, null, Permissions.Analytics.SlottingView, ct);

        var policy = await _context.ProductAffinityPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Analytics.SlottingView, ct);
        return MapAffinityDto(policy);
    }

    public async Task<ProductAffinityPolicySummaryDto> CreateProductAffinityPolicyAsync(CreateProductAffinityPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        ValidateEffectiveWindow(request.SeasonalStartDateUtc, request.SeasonalEndDateUtc);

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Analytics.SlottingManage, ct);

        return await ExecuteWithPolicyLockAsync(request.ClientId, request.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Analytics.SlottingManage, ct);

            var entity = new ProductAffinityPolicy
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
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
            return MapAffinityDto(entity);
        }, ct);
    }

    public async Task<ProductAffinityPolicySummaryDto> UpdateProductAffinityPolicyAsync(Guid id, UpdateProductAffinityPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationException(nameof(request.Name), "Name is required.");
        }
        ValidateEffectiveWindow(request.SeasonalStartDateUtc, request.SeasonalEndDateUtc);

        var scopeInfo = await _context.ProductAffinityPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);
            var existing = await _context.ProductAffinityPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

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
            return MapAffinityDto(existing);
        }, ct);
    }

    public async Task<ProductAffinityPolicySummaryDto> SetProductAffinityPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.ProductAffinityPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);
            var existing = await _context.ProductAffinityPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

            existing.IsActive = isActive;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapAffinityDto(existing);
        }, ct);
    }

    public async Task DeleteProductAffinityPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.ProductAffinityPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, null, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);
            var existing = await _context.ProductAffinityPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(ProductAffinityPolicy), id);

            existing.IsActive = false;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));

        var (_, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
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
        if (request.MinLaborSavingsUsd < 0m)
            throw new ValidationException(nameof(request.MinLaborSavingsUsd), "MinLaborSavingsUsd cannot be negative.");
        if (request.LaborHourlyRateUsd.HasValue && request.LaborHourlyRateUsd.Value <= 0m)
            throw new ValidationException(nameof(request.LaborHourlyRateUsd), "LaborHourlyRateUsd must be greater than zero when supplied.");
        if (request.HandlingCostPerUnitUsd.HasValue && request.HandlingCostPerUnitUsd.Value < 0m)
            throw new ValidationException(nameof(request.HandlingCostPerUnitUsd), "HandlingCostPerUnitUsd cannot be negative.");
        if (request.HeavyHandlingSurchargePerTierUsd.HasValue && request.HeavyHandlingSurchargePerTierUsd.Value < 0m)
            throw new ValidationException(nameof(request.HeavyHandlingSurchargePerTierUsd), "HeavyHandlingSurchargePerTierUsd cannot be negative.");
        if (request.BaseDisruptionCostUsd.HasValue && request.BaseDisruptionCostUsd.Value < 0m)
            throw new ValidationException(nameof(request.BaseDisruptionCostUsd), "BaseDisruptionCostUsd cannot be negative.");
        if (request.GoldenZoneOpportunityGainUsd.HasValue && request.GoldenZoneOpportunityGainUsd.Value < 0m)
            throw new ValidationException(nameof(request.GoldenZoneOpportunityGainUsd), "GoldenZoneOpportunityGainUsd cannot be negative.");
        if (request.TargetMonthlySavingsUsd.HasValue && request.TargetMonthlySavingsUsd.Value <= 0m)
            throw new ValidationException(nameof(request.TargetMonthlySavingsUsd), "TargetMonthlySavingsUsd must be greater than zero when supplied.");
        if (request.MaxAcceptableRelocationCostUsd.HasValue && request.MaxAcceptableRelocationCostUsd.Value <= 0m)
            throw new ValidationException(nameof(request.MaxAcceptableRelocationCostUsd), "MaxAcceptableRelocationCostUsd must be greater than zero when supplied.");
        if (request.MaxAcceptableDisruptionCostUsd.HasValue && request.MaxAcceptableDisruptionCostUsd.Value <= 0m)
            throw new ValidationException(nameof(request.MaxAcceptableDisruptionCostUsd), "MaxAcceptableDisruptionCostUsd must be greater than zero when supplied.");
        if (request.AmortizationMonths.HasValue && request.AmortizationMonths.Value <= 0m)
            throw new ValidationException(nameof(request.AmortizationMonths), "AmortizationMonths must be greater than zero when supplied.");

        string? normalizedCurrency = null;
        if (!string.IsNullOrWhiteSpace(request.CurrencyCode))
        {
            normalizedCurrency = request.CurrencyCode.Trim().ToUpperInvariant();
            bool validIso = normalizedCurrency.Length == 3 && normalizedCurrency.All(char.IsAsciiLetterUpper);
            bool activeInMaster = validIso && await _context.Currencies
                .AsNoTracking()
                .AnyAsync(c => c.CurrencyCode == normalizedCurrency && c.IsActive, ct);
            if (!activeInMaster)
            {
                throw new ValidationException(nameof(request.CurrencyCode),
                    $"Currency '{normalizedCurrency}' is not an active currency in the authoritative Currency reference master.");
            }
        }

        var scopeInfo = await _context.SlottingPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId, p.ZoneId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, scopeInfo.ZoneId, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);
            var existing = await _context.SlottingPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

            existing.Name = request.Name.Trim();
            existing.Description = request.Description;
            existing.GoldenZoneMinZMeters = request.GoldenZoneMinZMeters;
            existing.GoldenZoneMaxZMeters = request.GoldenZoneMaxZMeters;
            existing.ProtectDeadStockFromUnnecessaryRelocation = request.ProtectDeadStockFromUnnecessaryRelocation;
            existing.MaxRelocationsPerBatch = request.MaxRelocationsPerBatch;
            existing.MinLaborSavingsUsd = request.MinLaborSavingsUsd;

            // P752-F02-R01: Policy version edits MUST NOT silently restore unavailable default economics.
            bool anyEconomicFieldProvided =
                !string.IsNullOrWhiteSpace(normalizedCurrency) ||
                !string.IsNullOrWhiteSpace(request.EconomicCostBasis) ||
                request.LaborHourlyRateUsd.HasValue ||
                request.HandlingCostPerUnitUsd.HasValue ||
                request.HeavyHandlingSurchargePerTierUsd.HasValue ||
                request.BaseDisruptionCostUsd.HasValue ||
                request.GoldenZoneOpportunityGainUsd.HasValue ||
                request.TargetMonthlySavingsUsd.HasValue ||
                request.MaxAcceptableRelocationCostUsd.HasValue ||
                request.MaxAcceptableDisruptionCostUsd.HasValue;

            if (anyEconomicFieldProvided)
            {
                bool isExplicitUnavailable = string.Equals(request.EconomicCostBasis, "Unavailable", StringComparison.OrdinalIgnoreCase);
                bool hasCompleteExplicitUpdate =
                    !isExplicitUnavailable &&
                    !string.IsNullOrWhiteSpace(normalizedCurrency) &&
                    request.LaborHourlyRateUsd.HasValue && request.LaborHourlyRateUsd.Value > 0m &&
                    request.HandlingCostPerUnitUsd.HasValue &&
                    request.HeavyHandlingSurchargePerTierUsd.HasValue &&
                    request.BaseDisruptionCostUsd.HasValue &&
                    request.GoldenZoneOpportunityGainUsd.HasValue &&
                    request.TargetMonthlySavingsUsd.HasValue && request.TargetMonthlySavingsUsd.Value > 0m &&
                    request.MaxAcceptableRelocationCostUsd.HasValue && request.MaxAcceptableRelocationCostUsd.Value > 0m &&
                    request.MaxAcceptableDisruptionCostUsd.HasValue && request.MaxAcceptableDisruptionCostUsd.Value > 0m;

                if (normalizedCurrency != null) existing.CurrencyCode = normalizedCurrency;

                if (hasCompleteExplicitUpdate)
                {
                    existing.LaborHourlyRateUsd = request.LaborHourlyRateUsd!.Value;
                    existing.HandlingCostPerUnitUsd = request.HandlingCostPerUnitUsd!.Value;
                    existing.HeavyHandlingSurchargePerTierUsd = request.HeavyHandlingSurchargePerTierUsd!.Value;
                    existing.BaseDisruptionCostUsd = request.BaseDisruptionCostUsd!.Value;
                    existing.GoldenZoneOpportunityGainUsd = request.GoldenZoneOpportunityGainUsd!.Value;
                    existing.TargetMonthlySavingsUsd = request.TargetMonthlySavingsUsd!.Value;
                    existing.MaxAcceptableRelocationCostUsd = request.MaxAcceptableRelocationCostUsd!.Value;
                    existing.MaxAcceptableDisruptionCostUsd = request.MaxAcceptableDisruptionCostUsd!.Value;
                    if (request.AmortizationMonths.HasValue) existing.AmortizationMonths = request.AmortizationMonths.Value;
                    existing.HasExplicitEconomicRates = true;
                    existing.EconomicCostBasis = string.IsNullOrWhiteSpace(request.EconomicCostBasis) ? "PolicyExplicit" : request.EconomicCostBasis.Trim();
                }
                else
                {
                    // Partial or explicit Unavailable economic update fails closed without fabricating missing rates
                    if (request.LaborHourlyRateUsd.HasValue) existing.LaborHourlyRateUsd = request.LaborHourlyRateUsd.Value;
                    if (request.HandlingCostPerUnitUsd.HasValue) existing.HandlingCostPerUnitUsd = request.HandlingCostPerUnitUsd.Value;
                    if (request.HeavyHandlingSurchargePerTierUsd.HasValue) existing.HeavyHandlingSurchargePerTierUsd = request.HeavyHandlingSurchargePerTierUsd.Value;
                    if (request.BaseDisruptionCostUsd.HasValue) existing.BaseDisruptionCostUsd = request.BaseDisruptionCostUsd.Value;
                    if (request.GoldenZoneOpportunityGainUsd.HasValue) existing.GoldenZoneOpportunityGainUsd = request.GoldenZoneOpportunityGainUsd.Value;
                    if (request.TargetMonthlySavingsUsd.HasValue) existing.TargetMonthlySavingsUsd = request.TargetMonthlySavingsUsd.Value;
                    if (request.MaxAcceptableRelocationCostUsd.HasValue) existing.MaxAcceptableRelocationCostUsd = request.MaxAcceptableRelocationCostUsd.Value;
                    if (request.MaxAcceptableDisruptionCostUsd.HasValue) existing.MaxAcceptableDisruptionCostUsd = request.MaxAcceptableDisruptionCostUsd.Value;
                    if (request.AmortizationMonths.HasValue) existing.AmortizationMonths = request.AmortizationMonths.Value;
                    existing.HasExplicitEconomicRates = false;
                    existing.EconomicCostBasis = isExplicitUnavailable ? "Unavailable" : "UnavailableIncompleteEconomicRates";
                }
            }

            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapSlottingDto(existing);
        }, ct);
    }

    public async Task<SlottingPolicyDto> SetSlottingPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.SlottingPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId, p.ZoneId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, scopeInfo.ZoneId, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);
            var existing = await _context.SlottingPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

            if (isActive && !existing.IsActive && existing.FacilityId.HasValue)
            {
                async Task<SlottingPolicyDto> ActivateSlottingAsync()
                {
                    await ValidateZoneExistsAsync(existing.FacilityId.Value, existing.ZoneId, ct);
                    existing.IsActive = true;
                    existing.Version++;
                    await _context.SaveChangesAsync(ct);
                    return MapSlottingDto(existing);
                }

                if (existing.ZoneId.HasValue && existing.ZoneId != scopeInfo.ZoneId)
                {
                    return await _context.ExecuteWithZoneLifecycleLockAsync(existing.FacilityId.Value, existing.ZoneId.Value, ActivateSlottingAsync, ct);
                }

                return await ActivateSlottingAsync();
            }

            existing.IsActive = isActive;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapSlottingDto(existing);
        }, ct);
    }

    public async Task DeleteSlottingPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.SlottingPolicies
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new { p.ClientId, p.FacilityId, p.ZoneId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, scopeInfo.ZoneId, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Analytics.SlottingManage, ct);
            var existing = await _context.SlottingPolicies.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new EntityNotFoundException(nameof(SlottingPolicy), id);

            existing.IsActive = false;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Helpers & Mappers
    // ──────────────────────────────────────────────────────────────────────────

    private Task<T> ExecuteWithPolicyLockAsync<T>(
        Guid? clientId,
        Guid? facilityId,
        Guid? zoneId,
        Func<Task<T>> action,
        CancellationToken ct)
        => ExecuteWithPolicyLockAsync(clientId, facilityId, zoneId, false, action, ct);

    private Task<T> ExecuteWithPolicyLockAsync<T>(
        Guid? clientId,
        Guid? facilityId,
        Guid? zoneId,
        int? categoryId,
        Func<Task<T>> action,
        CancellationToken ct)
        => ExecuteWithPolicyLockAsync(clientId, facilityId, zoneId, categoryId.HasValue, action, ct);

    private async Task<T> ExecuteWithPolicyLockAsync<T>(
        Guid? clientId,
        Guid? facilityId,
        Guid? zoneId,
        bool lockCategoryHierarchy,
        Func<Task<T>> action,
        CancellationToken ct)
    {
        async Task<T> ExecuteInnerLocksAsync()
        {
            if (facilityId.HasValue && zoneId.HasValue)
            {
                Func<Task<T>> lockedWithZone = () =>
                    _context.ExecuteWithZoneLifecycleLockAsync(facilityId.Value, zoneId.Value, action, ct);

                return clientId.HasValue
                    ? await _context.ExecuteWithOperationalCommitmentLockAsync(clientId.Value, [facilityId.Value], lockedWithZone, ct)
                    : await _context.ExecuteWithFacilityHierarchyLockAsync(facilityId.Value, lockedWithZone, ct);
            }

            if (clientId.HasValue && facilityId.HasValue)
            {
                return await _context.ExecuteWithOperationalCommitmentLockAsync(clientId.Value, [facilityId.Value], action, ct);
            }

            if (facilityId.HasValue)
            {
                return await _context.ExecuteWithFacilityHierarchyLockAsync(facilityId.Value, action, ct);
            }

            if (clientId.HasValue)
            {
                return await _context.ExecuteWithClientLifecycleLockAsync(clientId.Value, action, ct);
            }

            return await _context.ExecuteWithGlobalHierarchyLockAsync(action, ct);
        }

        if (lockCategoryHierarchy && (clientId.HasValue || facilityId.HasValue))
        {
            return await _context.ExecuteWithGlobalHierarchyLockAsync(ExecuteInnerLocksAsync, ct);
        }

        return await ExecuteInnerLocksAsync();
    }

    private static void ValidateSupportedPickingOptions(PickRouteMode routeMode, PickingMethod pickingMethod)
    {
        if (routeMode is not (PickRouteMode.Serpentine or PickRouteMode.ZoneSequential))
        {
            throw new ValidationException(nameof(routeMode), $"PickRouteMode '{routeMode}' is not supported in MDM-2.4.");
        }

        if (pickingMethod != PickingMethod.Discrete)
        {
            throw new ValidationException(nameof(pickingMethod), $"PickingMethod '{pickingMethod}' is not supported in MDM-2.4 (Discrete only; Wave/Batch picking policies are deferred to MDM-2.5).");
        }
    }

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

    private async Task ValidateZoneExistsAsync(Guid? facilityId, Guid? zoneId, CancellationToken ct)
    {
        if (!zoneId.HasValue) return;
        var exists = await _context.WarehouseZones
            .AsNoTracking()
            .AnyAsync(z => z.Id == zoneId.Value &&
                           (!facilityId.HasValue || z.FacilityId == facilityId.Value) &&
                           !z.IsDeleted &&
                           z.IsActive, ct);
        if (!exists)
        {
            throw new EntityNotFoundException(nameof(WarehouseZone), zoneId.Value);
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
        TargetMonthlySavingsUsd = p.TargetMonthlySavingsUsd,
        MaxAcceptableRelocationCostUsd = p.MaxAcceptableRelocationCostUsd,
        MaxAcceptableDisruptionCostUsd = p.MaxAcceptableDisruptionCostUsd,
        UseTotalRelocationCostForDisruptionPenalty = p.UseTotalRelocationCostForDisruptionPenalty,
        HandlingCostPerUnitUsd = p.HandlingCostPerUnitUsd,
        HeavyHandlingSurchargePerTierUsd = p.HeavyHandlingSurchargePerTierUsd,
        BaseDisruptionCostUsd = p.BaseDisruptionCostUsd,
        GoldenZoneOpportunityGainUsd = p.GoldenZoneOpportunityGainUsd,
        AmortizationMonths = p.AmortizationMonths,
        MaxProjectionAgeDays = p.MaxProjectionAgeDays,
        IsActive = p.IsActive,
        Version = p.Version,
        EffectiveFromUtc = p.EffectiveFromUtc,
        CurrencyCode = p.CurrencyCode,
        EconomicCostBasis = p.EconomicCostBasis,
        HasExplicitEconomicRates = p.HasExplicitEconomicRates
    };
}
