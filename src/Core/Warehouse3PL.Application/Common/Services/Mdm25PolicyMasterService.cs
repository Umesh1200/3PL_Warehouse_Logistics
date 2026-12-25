using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Services;

/// <summary>
/// MDM-2.5 policy master service for WavePolicy, ReplenishmentPolicy, and CycleCountPolicy.
/// Enforces DB-authoritative authorization, deterministic lock ordering, in-lock reference
/// revalidation, and ConfigurationScopeMapper epoch/outbox tracking.
/// </summary>
public sealed class Mdm25PolicyMasterService : IMdm25PolicyMasterService
{
    private readonly IApplicationDbContext _context;
    private readonly PolicyMasterAuthorization _auth;

    public Mdm25PolicyMasterService(IApplicationDbContext context, PolicyMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 1. WavePolicy (MDM25-W01)
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<WavePolicyDto>> ListWavePoliciesAsync(Guid? facilityId, Guid? clientId, bool? isActive, CancellationToken ct)
    {
        var (isStaff, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Outbound.WavesView, ct);

        var query = _context.WavePolicies.AsNoTracking().Where(p => !p.IsDeleted);
        if (scopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == scopedFacilityId.Value);
        }

        if (isStaff)
        {
            if (clientId.HasValue)
            {
                query = query.Where(p => p.ClientId == clientId.Value || p.ClientId == null);
            }
        }
        else if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        if (isActive.HasValue)
        {
            query = query.Where(p => p.IsActive == isActive.Value);
        }

        var rows = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return rows.Select(MapWaveDto).ToList();
    }

    public async Task<WavePolicyDto> GetWavePolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var policy = await _context.WavePolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Outbound.WavesView, ct);
        return MapWaveDto(policy);
    }

    public async Task<WavePolicyDto?> ResolveEffectiveWavePolicyAsync(Guid facilityId, Guid? clientId, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));

        var (_, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Outbound.WavesView, ct);

        var targetFacilityId = scopedFacilityId ?? facilityId;
        var targetClientId = scopedClientId ?? clientId;
        var now = DateTime.UtcNow;

        var candidates = await _context.WavePolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == targetFacilityId &&
                        !p.IsDeleted &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= now &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= now) &&
                        (targetClientId.HasValue ? (p.ClientId == targetClientId.Value || p.ClientId == null) : p.ClientId == null))
            .ToListAsync(ct);

        var winner = candidates
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        return winner == null ? null : MapWaveDto(winner);
    }

    public async Task<WavePolicyDto> CreateWavePolicyAsync(CreateWavePolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        ValidateWaveFields(
            request.Name,
            request.DefaultWaveType,
            request.AllowedWaveType,
            request.MaxOrdersPerWave,
            request.MaxOrderLinesPerWave,
            request.MaxUnitsPerWave,
            request.GroupingCriteria,
            request.PickingMethod,
            request.EffectiveFromUtc,
            request.EffectiveToUtc);

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Outbound.WavesManage, ct);

        return await ExecuteWithPolicyLockAsync(request.ClientId, request.FacilityId, [], false, [], async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Outbound.WavesManage, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "WAVE_POLICY",
                request.FacilityId,
                request.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var duplicate = await _context.WavePolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == request.ClientId &&
                               !p.IsDeleted &&
                               p.IsActive, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active wave policy already exists for this scope.");
            }

            var entity = new WavePolicy
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                Name = request.Name.Trim(),
                DefaultWaveType = request.DefaultWaveType,
                AllowedWaveType = request.AllowedWaveType,
                MaxOrdersPerWave = request.MaxOrdersPerWave,
                MaxOrderLinesPerWave = request.MaxOrderLinesPerWave,
                MaxUnitsPerWave = request.MaxUnitsPerWave,
                GroupingCriteria = request.GroupingCriteria,
                AllowPartialAllocatedOrders = request.AllowPartialAllocatedOrders,
                AutoReleaseOnCreate = request.AutoReleaseOnCreate,
                ShippingCutoffTimeUtc = request.ShippingCutoffTimeUtc,
                PickingMethod = request.PickingMethod,
                Priority = request.Priority,
                EffectiveFromUtc = request.EffectiveFromUtc ?? DateTime.UtcNow,
                EffectiveToUtc = request.EffectiveToUtc,
                ConfigRevision = 1,
                IsActive = true
            };

            _context.WavePolicies.Add(entity);
            await _context.SaveChangesAsync(ct);
            return MapWaveDto(entity);
        }, ct);
    }

    public async Task<WavePolicyDto> UpdateWavePolicyAsync(Guid id, UpdateWavePolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        ValidateWaveFields(
            request.Name,
            request.DefaultWaveType,
            request.AllowedWaveType,
            request.MaxOrdersPerWave,
            request.MaxOrderLinesPerWave,
            request.MaxUnitsPerWave,
            request.GroupingCriteria,
            request.PickingMethod,
            request.EffectiveFromUtc,
            request.EffectiveToUtc);

        var scopeInfo = await _context.WavePolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.WavesManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, [], false, [], async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.WavesManage, ct);

            var existing = await _context.WavePolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

            existing.Name = request.Name.Trim();
            existing.DefaultWaveType = request.DefaultWaveType;
            existing.AllowedWaveType = request.AllowedWaveType;
            existing.MaxOrdersPerWave = request.MaxOrdersPerWave;
            existing.MaxOrderLinesPerWave = request.MaxOrderLinesPerWave;
            existing.MaxUnitsPerWave = request.MaxUnitsPerWave;
            existing.GroupingCriteria = request.GroupingCriteria;
            existing.AllowPartialAllocatedOrders = request.AllowPartialAllocatedOrders;
            existing.AutoReleaseOnCreate = request.AutoReleaseOnCreate;
            existing.ShippingCutoffTimeUtc = request.ShippingCutoffTimeUtc;
            existing.PickingMethod = request.PickingMethod;
            existing.Priority = request.Priority;
            existing.EffectiveFromUtc = request.EffectiveFromUtc;
            existing.EffectiveToUtc = request.EffectiveToUtc;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapWaveDto(existing);
        }, ct);
    }

    public async Task<WavePolicyDto> SetWavePolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.WavePolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.WavesManage, ct);

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, [], false, [], async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.WavesManage, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "WAVE_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.WavePolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

            if (isActive && !existing.IsActive)
            {
                var duplicate = await _context.WavePolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   !p.IsDeleted &&
                                   p.IsActive, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("Another active wave policy already exists for this scope.");
                }
            }

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapWaveDto(existing);
        }, ct);
    }

    public async Task DeleteWavePolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.WavePolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.WavesManage, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, [], false, [], async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Outbound.WavesManage, ct);

            var existing = await _context.WavePolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(WavePolicy), id);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 2. ReplenishmentPolicy (MDM25-R01)
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<ReplenishmentPolicyDto>> ListReplenishmentPoliciesAsync(
        Guid? facilityId, Guid? clientId, int? itemCategoryId, Guid? itemId, bool? isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));
        var (isStaff, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Inventory.View, ct);

        var query = _context.ReplenishmentPolicies.AsNoTracking().Where(p => !p.IsDeleted);
        if (scopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == scopedFacilityId.Value);
        }

        if (isStaff)
        {
            if (clientId.HasValue)
            {
                query = query.Where(p => p.ClientId == clientId.Value || p.ClientId == null);
            }
        }
        else if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        if (itemCategoryId.HasValue)
        {
            query = query.Where(p => p.ItemCategoryId == itemCategoryId.Value);
        }

        if (itemId.HasValue)
        {
            query = query.Where(p => p.ItemId == itemId.Value);
        }

        if (isActive.HasValue)
        {
            query = query.Where(p => p.IsActive == isActive.Value);
        }

        var rows = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return rows.Select(MapReplenishmentDto).ToList();
    }

    public async Task<ReplenishmentPolicyDto> GetReplenishmentPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var policy = await _context.ReplenishmentPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Inventory.View, ct);
        return MapReplenishmentDto(policy);
    }

    public async Task<ReplenishmentPolicyDto?> ResolveEffectiveReplenishmentPolicyAsync(Guid facilityId, Guid clientId, Guid itemId, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));

        await _auth.AuthorizeReadAsync(clientId, facilityId, Permissions.Inventory.View, ct);

        var categoryIds = await _context.ItemCategoryMappings
            .AsNoTracking()
            .Where(m => m.ItemId == itemId && m.Category.IsActive)
            .Select(m => m.CategoryId)
            .Distinct()
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var candidates = await _context.ReplenishmentPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        !p.IsDeleted &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= now &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= now) &&
                        (p.ClientId == clientId || p.ClientId == null) &&
                        (p.ItemId == itemId || p.ItemId == null) &&
                        (!p.ItemCategoryId.HasValue || categoryIds.Contains(p.ItemCategoryId.Value)))
            .ToListAsync(ct);

        var winner = candidates
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.ItemId.HasValue ? 0 : (p.ItemCategoryId.HasValue ? 1 : 2))
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        return winner == null ? null : MapReplenishmentDto(winner);
    }

    public async Task<ReplenishmentPolicyDto> CreateReplenishmentPolicyAsync(CreateReplenishmentPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ItemId, nameof(request.ItemId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.SourceZoneId, nameof(request.SourceZoneId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.DestinationZoneId, nameof(request.DestinationZoneId));

        ValidateReplenishmentFields(
            request.Name,
            request.MinForwardPickQty,
            request.MaxForwardPickQty,
            request.TriggerThresholdQty,
            request.ReplenishmentQty,
            request.RoundingStrategy,
            request.ExecutionMode,
            request.EffectiveFromUtc,
            request.EffectiveToUtc);

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inventory.Transfer, ct);

        var zones = new[] { request.SourceZoneId, request.DestinationZoneId }.Where(z => z.HasValue).Select(z => z!.Value).ToList();
        var items = request.ItemId.HasValue ? new[] { request.ItemId.Value } : Array.Empty<Guid>();

        return await ExecuteWithPolicyLockAsync(request.ClientId, request.FacilityId, zones, request.ItemCategoryId.HasValue, items, async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inventory.Transfer, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);
            await ValidateItemExistsAsync(request.ItemId, request.ClientId, ct);
            await ValidateZoneExistsAsync(request.FacilityId, request.SourceZoneId, request.ClientId, ct);
            await ValidateZoneExistsAsync(request.FacilityId, request.DestinationZoneId, request.ClientId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "REPLENISHMENT_POLICY",
                request.FacilityId,
                request.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var duplicate = await _context.ReplenishmentPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == request.ClientId &&
                               p.ItemCategoryId == request.ItemCategoryId &&
                               p.ItemId == request.ItemId &&
                               !p.IsDeleted &&
                               p.IsActive, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active replenishment policy already exists for this scope.");
            }

            var entity = new ReplenishmentPolicy
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                ItemCategoryId = request.ItemCategoryId,
                ItemId = request.ItemId,
                SourceZoneId = request.SourceZoneId,
                DestinationZoneId = request.DestinationZoneId,
                Name = request.Name.Trim(),
                MinForwardPickQty = request.MinForwardPickQty,
                MaxForwardPickQty = request.MaxForwardPickQty,
                TriggerThresholdQty = request.TriggerThresholdQty,
                ReplenishmentQty = request.ReplenishmentQty,
                RoundingStrategy = request.RoundingStrategy,
                ExecutionMode = request.ExecutionMode,
                Priority = request.Priority,
                EffectiveFromUtc = request.EffectiveFromUtc ?? DateTime.UtcNow,
                EffectiveToUtc = request.EffectiveToUtc,
                ConfigRevision = 1,
                IsActive = true
            };

            _context.ReplenishmentPolicies.Add(entity);
            await _context.SaveChangesAsync(ct);
            return MapReplenishmentDto(entity);
        }, ct);
    }

    public async Task<ReplenishmentPolicyDto> UpdateReplenishmentPolicyAsync(Guid id, UpdateReplenishmentPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ItemId, nameof(request.ItemId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.SourceZoneId, nameof(request.SourceZoneId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.DestinationZoneId, nameof(request.DestinationZoneId));

        ValidateReplenishmentFields(
            request.Name,
            request.MinForwardPickQty,
            request.MaxForwardPickQty,
            request.TriggerThresholdQty,
            request.ReplenishmentQty,
            request.RoundingStrategy,
            request.ExecutionMode,
            request.EffectiveFromUtc,
            request.EffectiveToUtc);

        var scopeInfo = await _context.ReplenishmentPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId, p.ItemId, p.SourceZoneId, p.DestinationZoneId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Transfer, ct);

        var zones = new[] { scopeInfo.SourceZoneId, scopeInfo.DestinationZoneId, request.SourceZoneId, request.DestinationZoneId }
            .Where(z => z.HasValue).Select(z => z!.Value).ToList();
        var items = new[] { scopeInfo.ItemId, request.ItemId }
            .Where(i => i.HasValue).Select(i => i!.Value).ToList();

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, zones, true, items, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Transfer, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);
            await ValidateItemExistsAsync(request.ItemId, scopeInfo.ClientId, ct);
            await ValidateZoneExistsAsync(scopeInfo.FacilityId, request.SourceZoneId, scopeInfo.ClientId, ct);
            await ValidateZoneExistsAsync(scopeInfo.FacilityId, request.DestinationZoneId, scopeInfo.ClientId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "REPLENISHMENT_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.ReplenishmentPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

            if (existing.IsActive)
            {
                var duplicate = await _context.ReplenishmentPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ItemCategoryId == request.ItemCategoryId &&
                                   p.ItemId == request.ItemId &&
                                   !p.IsDeleted &&
                                   p.IsActive, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("Another active replenishment policy already exists for this scope.");
                }
            }

            existing.ItemCategoryId = request.ItemCategoryId;
            existing.ItemId = request.ItemId;
            existing.SourceZoneId = request.SourceZoneId;
            existing.DestinationZoneId = request.DestinationZoneId;
            existing.Name = request.Name.Trim();
            existing.MinForwardPickQty = request.MinForwardPickQty;
            existing.MaxForwardPickQty = request.MaxForwardPickQty;
            existing.TriggerThresholdQty = request.TriggerThresholdQty;
            existing.ReplenishmentQty = request.ReplenishmentQty;
            existing.RoundingStrategy = request.RoundingStrategy;
            existing.ExecutionMode = request.ExecutionMode;
            existing.Priority = request.Priority;
            existing.EffectiveFromUtc = request.EffectiveFromUtc;
            existing.EffectiveToUtc = request.EffectiveToUtc;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapReplenishmentDto(existing);
        }, ct);
    }

    public async Task<ReplenishmentPolicyDto> SetReplenishmentPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.ReplenishmentPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId, p.ItemId, p.SourceZoneId, p.DestinationZoneId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Transfer, ct);

        var zones = new[] { scopeInfo.SourceZoneId, scopeInfo.DestinationZoneId }.Where(z => z.HasValue).Select(z => z!.Value).ToList();
        var items = scopeInfo.ItemId.HasValue ? new[] { scopeInfo.ItemId.Value } : Array.Empty<Guid>();

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, zones, true, items, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Transfer, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "REPLENISHMENT_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.ReplenishmentPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

            if (isActive && !existing.IsActive)
            {
                async Task<ReplenishmentPolicyDto> ActivateAsync()
                {
                    await ValidateCategoryExistsAsync(existing.ItemCategoryId, ct);
                    await ValidateItemExistsAsync(existing.ItemId, existing.ClientId, ct);
                    await ValidateZoneExistsAsync(existing.FacilityId, existing.SourceZoneId, existing.ClientId, ct);
                    await ValidateZoneExistsAsync(existing.FacilityId, existing.DestinationZoneId, existing.ClientId, ct);

                    var duplicate = await _context.ReplenishmentPolicies
                        .AsNoTracking()
                        .AnyAsync(p => p.Id != existing.Id &&
                                       p.FacilityId == existing.FacilityId &&
                                       p.ClientId == existing.ClientId &&
                                       p.ItemCategoryId == existing.ItemCategoryId &&
                                       p.ItemId == existing.ItemId &&
                                       !p.IsDeleted &&
                                       p.IsActive, ct);
                    if (duplicate)
                    {
                        throw new InvalidDomainStateException("Another active replenishment policy already exists for this scope.");
                    }

                    existing.IsActive = true;
                    existing.ConfigRevision++;
                    existing.Version++;
                    await _context.SaveChangesAsync(ct);
                    return MapReplenishmentDto(existing);
                }

                if (existing.ItemId.HasValue && existing.ItemId != scopeInfo.ItemId)
                {
                    await _context.AcquireSharedItemLifecycleLocksAsync([existing.ItemId.Value], ct);
                }

                return await ActivateAsync();
            }

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;
            await _context.SaveChangesAsync(ct);
            return MapReplenishmentDto(existing);
        }, ct);
    }

    public async Task DeleteReplenishmentPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.ReplenishmentPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Transfer, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, [], false, [], async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Transfer, ct);
            var existing = await _context.ReplenishmentPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(ReplenishmentPolicy), id);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.ConfigRevision++;
            existing.Version++;
            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 3. CycleCountPolicy (MDM25-C01)
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<CycleCountPolicyDto>> ListCycleCountPoliciesAsync(
        Guid? facilityId, Guid? clientId, Guid? zoneId, int? itemCategoryId, Guid? itemId, bool? isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(zoneId, nameof(zoneId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));

        var (isStaff, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Inventory.View, ct);

        var query = _context.CycleCountPolicies.AsNoTracking().Where(p => !p.IsDeleted);
        if (scopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == scopedFacilityId.Value);
        }

        if (isStaff)
        {
            if (clientId.HasValue)
            {
                query = query.Where(p => p.ClientId == clientId.Value || p.ClientId == null);
            }
        }
        else if (scopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scopedClientId.Value || p.ClientId == null);
        }

        if (zoneId.HasValue) query = query.Where(p => p.ZoneId == zoneId.Value);
        if (itemCategoryId.HasValue) query = query.Where(p => p.ItemCategoryId == itemCategoryId.Value);
        if (itemId.HasValue) query = query.Where(p => p.ItemId == itemId.Value);
        if (isActive.HasValue) query = query.Where(p => p.IsActive == isActive.Value);

        var rows = await query
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return rows.Select(MapCycleCountDto).ToList();
    }

    public async Task<CycleCountPolicyDto> GetCycleCountPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var policy = await _context.CycleCountPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

        await _auth.AuthorizeReadAsync(policy.ClientId, policy.FacilityId, Permissions.Inventory.View, ct);
        return MapCycleCountDto(policy);
    }

    public async Task<CycleCountPolicyDto?> ResolveEffectiveCycleCountPolicyAsync(
        Guid facilityId, Guid? clientId, Guid? zoneId, Guid? itemId, CancellationToken ct, CycleCountType? countType = null)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(zoneId, nameof(zoneId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(itemId, nameof(itemId));

        var (_, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Inventory.View, ct);

        var targetFacilityId = scopedFacilityId ?? facilityId;
        var targetClientId = scopedClientId ?? clientId;
        var categoryIds = itemId.HasValue
            ? await _context.ItemCategoryMappings
                .AsNoTracking()
                .Where(m => m.ItemId == itemId.Value && m.Category.IsActive)
                .Select(m => m.CategoryId)
                .Distinct()
                .ToListAsync(ct)
            : new List<int>();

        var now = DateTime.UtcNow;
        var candidates = await _context.CycleCountPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == targetFacilityId &&
                        !p.IsDeleted &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= now &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= now) &&
                        (targetClientId.HasValue ? (p.ClientId == targetClientId.Value || p.ClientId == null) : p.ClientId == null) &&
                        (!p.ZoneId.HasValue || p.ZoneId == zoneId) &&
                        (!p.ItemId.HasValue || p.ItemId == itemId) &&
                        (!p.ItemCategoryId.HasValue || categoryIds.Contains(p.ItemCategoryId.Value)) &&
                        (!p.CountType.HasValue || !countType.HasValue || p.CountType == countType))
            .ToListAsync(ct);

        var winner = candidates
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.ItemId.HasValue ? 0 : 1)
            .ThenBy(p => p.ItemCategoryId.HasValue ? 0 : 1)
            .ThenBy(p => p.ZoneId.HasValue ? 0 : 1)
            .ThenBy(p => countType.HasValue && p.CountType == countType ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        return winner == null ? null : MapCycleCountDto(winner);
    }

    public async Task<CycleCountPolicyDto> CreateCycleCountPolicyAsync(CreateCycleCountPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ZoneId, nameof(request.ZoneId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ItemId, nameof(request.ItemId));

        ValidateCycleCountFields(
            request.Name,
            request.CountType,
            request.AbcClassACountIntervalDays,
            request.AbcClassBCountIntervalDays,
            request.AbcClassCCountIntervalDays,
            request.AbsoluteQtyTolerance,
            request.PercentageTolerance,
            request.ToleranceCombinationMode,
            request.RecountThresholdQty,
            request.MaxRecountAttempts,
            request.RequireSupervisorApproval,
            request.AllowAutoReconcileWithinTolerance,
            request.EffectiveFromUtc,
            request.EffectiveToUtc);

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inventory.Adjust, ct);

        var zones = request.ZoneId.HasValue ? new[] { request.ZoneId.Value } : Array.Empty<Guid>();
        var items = request.ItemId.HasValue ? new[] { request.ItemId.Value } : Array.Empty<Guid>();

        return await ExecuteWithPolicyLockAsync(request.ClientId, request.FacilityId, zones, request.ItemCategoryId.HasValue, items, async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inventory.Adjust, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);
            await ValidateItemExistsAsync(request.ItemId, request.ClientId, ct);
            await ValidateZoneExistsAsync(request.FacilityId, request.ZoneId, request.ClientId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "CYCLE_COUNT_POLICY",
                request.FacilityId,
                request.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var duplicate = await _context.CycleCountPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               p.ClientId == request.ClientId &&
                               p.ZoneId == request.ZoneId &&
                               p.ItemCategoryId == request.ItemCategoryId &&
                               p.ItemId == request.ItemId &&
                               !p.IsDeleted &&
                               p.IsActive, ct);
            if (duplicate)
            {
                throw new InvalidDomainStateException("An active cycle-count policy already exists for this scope.");
            }

            var entity = new CycleCountPolicy
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                ZoneId = request.ZoneId,
                ItemCategoryId = request.ItemCategoryId,
                ItemId = request.ItemId,
                Name = request.Name.Trim(),
                CountType = request.CountType,
                AbcClassACountIntervalDays = request.AbcClassACountIntervalDays,
                AbcClassBCountIntervalDays = request.AbcClassBCountIntervalDays,
                AbcClassCCountIntervalDays = request.AbcClassCCountIntervalDays,
                RequireBlindCount = request.RequireBlindCount,
                AbsoluteQtyTolerance = request.AbsoluteQtyTolerance,
                PercentageTolerance = request.PercentageTolerance,
                ToleranceCombinationMode = request.ToleranceCombinationMode,
                RecountThresholdQty = request.RecountThresholdQty,
                MaxRecountAttempts = request.MaxRecountAttempts,
                RequireSupervisorApproval = request.RequireSupervisorApproval,
                AllowAutoReconcileWithinTolerance = request.AllowAutoReconcileWithinTolerance,
                Priority = request.Priority,
                EffectiveFromUtc = request.EffectiveFromUtc ?? DateTime.UtcNow,
                EffectiveToUtc = request.EffectiveToUtc,
                ConfigRevision = 1,
                IsActive = true
            };

            _context.CycleCountPolicies.Add(entity);
            await _context.SaveChangesAsync(ct);
            return MapCycleCountDto(entity);
        }, ct);
    }

    public async Task<CycleCountPolicyDto> UpdateCycleCountPolicyAsync(Guid id, UpdateCycleCountPolicyRequest request, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ZoneId, nameof(request.ZoneId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ItemId, nameof(request.ItemId));

        ValidateCycleCountFields(
            request.Name,
            request.CountType,
            request.AbcClassACountIntervalDays,
            request.AbcClassBCountIntervalDays,
            request.AbcClassCCountIntervalDays,
            request.AbsoluteQtyTolerance,
            request.PercentageTolerance,
            request.ToleranceCombinationMode,
            request.RecountThresholdQty,
            request.MaxRecountAttempts,
            request.RequireSupervisorApproval,
            request.AllowAutoReconcileWithinTolerance,
            request.EffectiveFromUtc,
            request.EffectiveToUtc);

        var scopeInfo = await _context.CycleCountPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId, p.ZoneId, p.ItemId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Adjust, ct);

        var zones = new[] { scopeInfo.ZoneId, request.ZoneId }.Where(z => z.HasValue).Select(z => z!.Value).ToList();
        var items = new[] { scopeInfo.ItemId, request.ItemId }.Where(i => i.HasValue).Select(i => i!.Value).ToList();

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, zones, true, items, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Adjust, ct);
            await ValidateCategoryExistsAsync(request.ItemCategoryId, ct);
            await ValidateItemExistsAsync(request.ItemId, scopeInfo.ClientId, ct);
            await ValidateZoneExistsAsync(scopeInfo.FacilityId, request.ZoneId, scopeInfo.ClientId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "CYCLE_COUNT_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.CycleCountPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

            if (existing.IsActive)
            {
                var duplicate = await _context.CycleCountPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ZoneId == request.ZoneId &&
                                   p.ItemCategoryId == request.ItemCategoryId &&
                                   p.ItemId == request.ItemId &&
                                   !p.IsDeleted &&
                                   p.IsActive, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("Another active cycle-count policy already exists for this scope.");
                }
            }

            existing.ZoneId = request.ZoneId;
            existing.ItemCategoryId = request.ItemCategoryId;
            existing.ItemId = request.ItemId;
            existing.Name = request.Name.Trim();
            existing.CountType = request.CountType;
            existing.AbcClassACountIntervalDays = request.AbcClassACountIntervalDays;
            existing.AbcClassBCountIntervalDays = request.AbcClassBCountIntervalDays;
            existing.AbcClassCCountIntervalDays = request.AbcClassCCountIntervalDays;
            existing.RequireBlindCount = request.RequireBlindCount;
            existing.AbsoluteQtyTolerance = request.AbsoluteQtyTolerance;
            existing.PercentageTolerance = request.PercentageTolerance;
            existing.ToleranceCombinationMode = request.ToleranceCombinationMode;
            existing.RecountThresholdQty = request.RecountThresholdQty;
            existing.MaxRecountAttempts = request.MaxRecountAttempts;
            existing.RequireSupervisorApproval = request.RequireSupervisorApproval;
            existing.AllowAutoReconcileWithinTolerance = request.AllowAutoReconcileWithinTolerance;
            existing.Priority = request.Priority;
            existing.EffectiveFromUtc = request.EffectiveFromUtc;
            existing.EffectiveToUtc = request.EffectiveToUtc;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapCycleCountDto(existing);
        }, ct);
    }

    public async Task<CycleCountPolicyDto> SetCycleCountPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.CycleCountPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId, p.ZoneId, p.ItemId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Adjust, ct);

        var zones = scopeInfo.ZoneId.HasValue ? new[] { scopeInfo.ZoneId.Value } : Array.Empty<Guid>();
        var items = scopeInfo.ItemId.HasValue ? new[] { scopeInfo.ItemId.Value } : Array.Empty<Guid>();

        return await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, zones, true, items, async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Adjust, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "CYCLE_COUNT_POLICY",
                scopeInfo.FacilityId,
                scopeInfo.ClientId?.ToString("N") ?? "DEFAULT",
                ct);

            var existing = await _context.CycleCountPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

            if (isActive && !existing.IsActive)
            {
                if (existing.ItemId.HasValue && existing.ItemId != scopeInfo.ItemId)
                {
                    await _context.AcquireSharedItemLifecycleLocksAsync([existing.ItemId.Value], ct);
                }

                await ValidateCategoryExistsAsync(existing.ItemCategoryId, ct);
                await ValidateItemExistsAsync(existing.ItemId, existing.ClientId, ct);
                await ValidateZoneExistsAsync(existing.FacilityId, existing.ZoneId, existing.ClientId, ct);

                var duplicate = await _context.CycleCountPolicies
                    .AsNoTracking()
                    .AnyAsync(p => p.Id != existing.Id &&
                                   p.FacilityId == existing.FacilityId &&
                                   p.ClientId == existing.ClientId &&
                                   p.ZoneId == existing.ZoneId &&
                                   p.ItemCategoryId == existing.ItemCategoryId &&
                                   p.ItemId == existing.ItemId &&
                                   !p.IsDeleted &&
                                   p.IsActive, ct);
                if (duplicate)
                {
                    throw new InvalidDomainStateException("Another active cycle-count policy already exists for this scope.");
                }
            }

            existing.IsActive = isActive;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return MapCycleCountDto(existing);
        }, ct);
    }

    public async Task DeleteCycleCountPolicyAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));

        var scopeInfo = await _context.CycleCountPolicies
            .AsNoTracking()
            .Where(p => p.Id == id && !p.IsDeleted)
            .Select(p => new { p.ClientId, p.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

        await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Adjust, ct);

        await ExecuteWithPolicyLockAsync(scopeInfo.ClientId, scopeInfo.FacilityId, [], false, [], async () =>
        {
            await _auth.AuthorizeWriteAsync(scopeInfo.ClientId, scopeInfo.FacilityId, Permissions.Inventory.Adjust, ct);

            var existing = await _context.CycleCountPolicies.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(CycleCountPolicy), id);

            existing.IsActive = false;
            existing.IsDeleted = true;
            existing.DeletedAt = DateTime.UtcNow;
            existing.ConfigRevision++;
            existing.Version++;

            await _context.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Lock Ordering & Validation Helpers
    // ──────────────────────────────────────────────────────────────────────────

    private async Task<T> ExecuteWithPolicyLockAsync<T>(
        Guid? clientId,
        Guid facilityId,
        IReadOnlyCollection<Guid> zoneIds,
        bool lockCategoryHierarchy,
        IReadOnlyCollection<Guid> itemIds,
        Func<Task<T>> action,
        CancellationToken ct)
    {
        var distinctZones = zoneIds.Distinct().OrderBy(z => z).ToList();
        var distinctItems = itemIds.Distinct().OrderBy(i => i).ToList();

        async Task<T> ExecuteItemAndActionAsync()
        {
            if (distinctItems.Count > 0)
            {
                await _context.AcquireSharedItemLifecycleLocksAsync(distinctItems, ct);
            }
            return await action();
        }

        async Task<T> ExecuteZonesRecursiveAsync(int index)
        {
            if (index >= distinctZones.Count)
            {
                return await ExecuteItemAndActionAsync();
            }

            return await _context.ExecuteWithZoneLifecycleLockAsync(
                facilityId,
                distinctZones[index],
                () => ExecuteZonesRecursiveAsync(index + 1),
                ct);
        }

        async Task<T> ExecuteFacilityOrClientAsync()
        {
            if (clientId.HasValue)
            {
                return await _context.ExecuteWithOperationalCommitmentLockAsync(
                    clientId.Value,
                    [facilityId],
                    () => ExecuteZonesRecursiveAsync(0),
                    ct);
            }

            return await _context.ExecuteWithFacilityHierarchyLockAsync(
                facilityId,
                () => ExecuteZonesRecursiveAsync(0),
                ct);
        }

        if (lockCategoryHierarchy)
        {
            return await _context.ExecuteWithGlobalHierarchyLockAsync(ExecuteFacilityOrClientAsync, ct);
        }

        return await ExecuteFacilityOrClientAsync();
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

    private async Task ValidateItemExistsAsync(Guid? itemId, Guid? policyClientId, CancellationToken ct)
    {
        if (!itemId.HasValue) return;
        if (!policyClientId.HasValue)
        {
            throw new ValidationException(nameof(itemId), "FacilityDefault policies cannot reference a client-owned ItemId. Specify ClientId for ClientOverride scope.");
        }

        var item = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == itemId.Value && !i.IsDeleted && i.Status == ItemStatus.Active, ct)
            ?? throw new EntityNotFoundException(nameof(Item), itemId.Value);

        if (item.ClientId != policyClientId.Value)
        {
            throw new ForbiddenException($"Item '{item.Sku}' does not belong to client '{policyClientId.Value}'.");
        }
    }

    private async Task ValidateZoneExistsAsync(Guid facilityId, Guid? zoneId, Guid? policyClientId, CancellationToken ct)
    {
        if (!zoneId.HasValue) return;
        var zone = await _context.WarehouseZones
            .AsNoTracking()
            .FirstOrDefaultAsync(z => z.Id == zoneId.Value && z.FacilityId == facilityId && !z.IsDeleted && z.IsActive, ct)
            ?? throw new EntityNotFoundException(nameof(WarehouseZone), zoneId.Value);

        if (policyClientId.HasValue && zone.DedicatedClientId.HasValue && zone.DedicatedClientId.Value != policyClientId.Value)
        {
            throw new DomainException(
                $"Zone '{zone.ZoneCode}' is dedicated to another client and cannot be referenced by client '{policyClientId.Value}'.",
                "ZONE_CLIENT_DEDICATION_CONFLICT");
        }
    }

    private static void ValidateEffectiveWindow(DateTime? from, DateTime? to)
    {
        if (from.HasValue && to.HasValue && to.Value < from.Value)
        {
            throw new ValidationException(nameof(to), "EffectiveToUtc must be greater than or equal to EffectiveFromUtc.");
        }
    }

    private static void ValidateWaveFields(
        string name,
        PickWaveType defaultWaveType,
        PickWaveType? allowedWaveType,
        int maxOrdersPerWave,
        int? maxOrderLinesPerWave,
        decimal? maxUnitsPerWave,
        WaveGroupingCriteria groupingCriteria,
        PickingMethod pickingMethod,
        DateTime? effectiveFrom,
        DateTime? effectiveTo)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Policy name is required.");
        if (!Enum.IsDefined(typeof(PickWaveType), defaultWaveType))
            throw new ValidationException(nameof(defaultWaveType), $"Invalid PickWaveType '{defaultWaveType}'.");
        if (allowedWaveType.HasValue && !Enum.IsDefined(typeof(PickWaveType), allowedWaveType.Value))
            throw new ValidationException(nameof(allowedWaveType), $"Invalid AllowedWaveType '{allowedWaveType.Value}'.");
        if (allowedWaveType.HasValue && allowedWaveType.Value != defaultWaveType)
            throw new ValidationException(nameof(defaultWaveType), $"DefaultWaveType '{defaultWaveType}' must match AllowedWaveType '{allowedWaveType.Value}' when restricted.");
        if (maxOrdersPerWave <= 0)
            throw new ValidationException(nameof(maxOrdersPerWave), "MaxOrdersPerWave must be greater than zero.");
        if (maxOrderLinesPerWave.HasValue && maxOrderLinesPerWave.Value <= 0)
            throw new ValidationException(nameof(maxOrderLinesPerWave), "MaxOrderLinesPerWave must be greater than zero.");
        if (maxUnitsPerWave.HasValue && maxUnitsPerWave.Value <= 0m)
            throw new ValidationException(nameof(maxUnitsPerWave), "MaxUnitsPerWave must be greater than zero.");
        if (!Enum.IsDefined(typeof(WaveGroupingCriteria), groupingCriteria))
            throw new ValidationException(nameof(groupingCriteria), $"Invalid WaveGroupingCriteria '{groupingCriteria}'.");
        if (pickingMethod != PickingMethod.Discrete)
            throw new ValidationException(nameof(pickingMethod), $"PickingMethod '{pickingMethod}' is not supported; wave execution supports Discrete picking only.");
        ValidateEffectiveWindow(effectiveFrom, effectiveTo);
    }

    private static void ValidateReplenishmentFields(
        string name,
        decimal minQty,
        decimal maxQty,
        decimal triggerQty,
        decimal? replenishQty,
        ReplenishmentRoundingStrategy roundingStrategy,
        ReplenishmentExecutionMode executionMode,
        DateTime? effectiveFrom,
        DateTime? effectiveTo)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Policy name is required.");
        if (minQty < 0m)
            throw new ValidationException(nameof(minQty), "MinForwardPickQty cannot be negative.");
        if (maxQty <= 0m || maxQty < minQty)
            throw new ValidationException(nameof(maxQty), "MaxForwardPickQty must be > 0 and >= MinForwardPickQty.");
        if (triggerQty < minQty || triggerQty > maxQty)
            throw new ValidationException(nameof(triggerQty), "TriggerThresholdQty must be between MinForwardPickQty and MaxForwardPickQty.");
        if (replenishQty.HasValue && replenishQty.Value <= 0m)
            throw new ValidationException(nameof(replenishQty), "ReplenishmentQty must be greater than zero.");
        if (roundingStrategy == ReplenishmentRoundingStrategy.FixedQty && (!replenishQty.HasValue || replenishQty.Value <= 0m))
            throw new ValidationException(nameof(replenishQty), "ReplenishmentQty is required when RoundingStrategy is FixedQty.");
        if (roundingStrategy == ReplenishmentRoundingStrategy.FixedQty && replenishQty!.Value > maxQty)
            throw new ValidationException(nameof(replenishQty), "Fixed ReplenishmentQty cannot exceed MaxForwardPickQty.");
        if (roundingStrategy == ReplenishmentRoundingStrategy.RoundUpToMultiple && (!replenishQty.HasValue || replenishQty.Value <= 0m))
            throw new ValidationException(nameof(replenishQty), "ReplenishmentQty (rounding multiple) must be greater than zero when RoundingStrategy is RoundUpToMultiple.");
        if (roundingStrategy == ReplenishmentRoundingStrategy.RoundUpToMultiple && replenishQty!.Value > maxQty)
            throw new ValidationException(nameof(replenishQty), "Rounding multiple cannot exceed MaxForwardPickQty.");
        if (!Enum.IsDefined(typeof(ReplenishmentRoundingStrategy), roundingStrategy))
            throw new ValidationException(nameof(roundingStrategy), $"Invalid ReplenishmentRoundingStrategy '{roundingStrategy}'.");
        if (!Enum.IsDefined(typeof(ReplenishmentExecutionMode), executionMode))
            throw new ValidationException(nameof(executionMode), $"Invalid ReplenishmentExecutionMode '{executionMode}'.");
        ValidateEffectiveWindow(effectiveFrom, effectiveTo);
    }

    private static void ValidateCycleCountFields(
        string name,
        CycleCountType? countType,
        int abcA,
        int abcB,
        int abcC,
        decimal absTol,
        decimal pctTol,
        CycleCountToleranceMode tolMode,
        decimal? recountThreshold,
        int maxRecounts,
        bool requireSupervisorApproval,
        bool allowAutoReconcileWithinTolerance,
        DateTime? effectiveFrom,
        DateTime? effectiveTo)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Policy name is required.");
        if (countType.HasValue && !Enum.IsDefined(typeof(CycleCountType), countType.Value))
            throw new ValidationException(nameof(countType), $"Invalid CycleCountType '{countType.Value}'.");
        if (abcA <= 0 || abcB <= 0 || abcC <= 0)
            throw new ValidationException(nameof(abcA), "ABC count interval days must be greater than zero.");
        if (absTol < 0m)
            throw new ValidationException(nameof(absTol), "AbsoluteQtyTolerance cannot be negative.");
        if (pctTol < 0m || pctTol > 100m)
            throw new ValidationException(nameof(pctTol), "PercentageTolerance must be between 0 and 100.");
        if (!Enum.IsDefined(typeof(CycleCountToleranceMode), tolMode))
            throw new ValidationException(nameof(tolMode), $"Invalid CycleCountToleranceMode '{tolMode}'.");
        if (recountThreshold.HasValue && recountThreshold.Value < 0m)
            throw new ValidationException(nameof(recountThreshold), "RecountThresholdQty cannot be negative.");
        if (maxRecounts < 0)
            throw new ValidationException(nameof(maxRecounts), "MaxRecountAttempts cannot be negative.");
        if (requireSupervisorApproval && allowAutoReconcileWithinTolerance)
            throw new ValidationException(nameof(allowAutoReconcileWithinTolerance), "AllowAutoReconcileWithinTolerance cannot be enabled when RequireSupervisorApproval is true.");
        ValidateEffectiveWindow(effectiveFrom, effectiveTo);
    }

    private static WavePolicyDto MapWaveDto(WavePolicy p) => new(
        p.Id, p.ClientId, p.PolicyScope, p.FacilityId, p.Name,
        p.DefaultWaveType, p.AllowedWaveType, p.MaxOrdersPerWave, p.MaxOrderLinesPerWave,
        p.MaxUnitsPerWave, p.GroupingCriteria, p.AllowPartialAllocatedOrders,
        p.AutoReleaseOnCreate, p.ShippingCutoffTimeUtc, p.PickingMethod,
        p.Priority, p.EffectiveFromUtc, p.EffectiveToUtc, p.ConfigRevision, p.IsActive, p.Version);

    private static ReplenishmentPolicyDto MapReplenishmentDto(ReplenishmentPolicy p) => new(
        p.Id, p.ClientId, p.PolicyScope, p.FacilityId, p.ItemCategoryId, p.ItemId,
        p.SourceZoneId, p.DestinationZoneId, p.Name, p.MinForwardPickQty, p.MaxForwardPickQty,
        p.TriggerThresholdQty, p.ReplenishmentQty, p.RoundingStrategy, p.ExecutionMode,
        p.Priority, p.EffectiveFromUtc, p.EffectiveToUtc, p.ConfigRevision, p.IsActive, p.Version);

    private static CycleCountPolicyDto MapCycleCountDto(CycleCountPolicy p) => new(
        p.Id, p.ClientId, p.PolicyScope, p.FacilityId, p.ZoneId, p.ItemCategoryId, p.ItemId,
        p.Name, p.CountType, p.AbcClassACountIntervalDays, p.AbcClassBCountIntervalDays,
        p.AbcClassCCountIntervalDays, p.RequireBlindCount, p.AbsoluteQtyTolerance,
        p.PercentageTolerance, p.ToleranceCombinationMode, p.RecountThresholdQty,
        p.MaxRecountAttempts, p.RequireSupervisorApproval, p.AllowAutoReconcileWithinTolerance,
        p.Priority, p.EffectiveFromUtc, p.EffectiveToUtc, p.ConfigRevision, p.IsActive, p.Version);
}
