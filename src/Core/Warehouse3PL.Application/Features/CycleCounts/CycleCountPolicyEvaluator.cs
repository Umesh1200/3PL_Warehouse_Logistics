using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.CycleCounts;

public sealed record EffectiveCycleCountItemRules(
    bool RequireBlindCount,
    decimal AbsoluteQtyTolerance,
    decimal PercentageTolerance,
    CycleCountToleranceMode ToleranceCombinationMode,
    decimal? RecountThresholdQty,
    int MaxRecountAttempts,
    bool RequireSupervisorApproval,
    bool AllowAutoReconcileWithinTolerance);

public static class CycleCountPolicyEvaluator
{
    public static async Task<(bool IsSuperAdmin, Guid? ScopedFacilityId)> AuthorizeStaffCycleCountAsync(
        IApplicationDbContext context,
        ICurrentUserContext? currentUser,
        PolicyMasterAuthorization? policyAuth,
        Guid? requestedFacilityId,
        string requiredPermission,
        bool isWrite,
        CancellationToken ct)
    {
        if (currentUser == null || !currentUser.IsAuthenticated || !currentUser.UserId.HasValue || currentUser.UserId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Authenticated staff identity is required for cycle count operations.");
        }

        if (currentUser.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Cycle count administration and execution are restricted to authorized warehouse staff.");
        }

        var auth = policyAuth ?? new PolicyMasterAuthorization(context, currentUser);
        if (isWrite)
        {
            if (!requestedFacilityId.HasValue || requestedFacilityId.Value == Guid.Empty)
            {
                throw new ValidationException(nameof(requestedFacilityId), "FacilityId must be a valid non-empty GUID.");
            }

            await auth.AuthorizeWriteAsync(
                clientId: null,
                facilityId: requestedFacilityId,
                requiredPermission: requiredPermission,
                cancellationToken: ct);
            return (currentUser.IsSuperAdmin, requestedFacilityId);
        }
        else
        {
            var (isStaff, isSuperAdmin, _, scopedFacilityId) = await auth.AuthorizeReadAsync(
                requestedClientId: null,
                requestedFacilityId: requestedFacilityId,
                requiredPermission: requiredPermission,
                cancellationToken: ct);
            if (!isStaff)
            {
                throw new ForbiddenException("Cycle count access is restricted to authorized warehouse staff.");
            }
            return (isSuperAdmin, scopedFacilityId);
        }
    }

    /// <summary>
    /// Resolves effective rules for a cycle-count item.
    /// - New counts with <see cref="CycleCountItem.HasPolicySnapshot"/> use their immutable snapshot.
    /// - Legacy open counts that reference a policy (<see cref="CycleCountItem.AppliedPolicyId"/> or
    ///   <see cref="CycleCount.AppliedPolicyId"/>) without a trustworthy snapshot FAIL CLOSED:
    ///   they never reconstruct historical approval/tolerance rules from mutable current policy rows,
    ///   instead enforcing mandatory supervisor approval, zero tolerance, and no auto-reconciliation.
    /// - Counts opened with no governing policy preserve default un-policied behavior.
    /// </summary>
    public static EffectiveCycleCountItemRules GetEffectiveRules(CycleCountItem item, CycleCount count)
    {
        if (item.HasPolicySnapshot)
        {
            return new EffectiveCycleCountItemRules(
                item.SnapshotRequireBlindCount,
                item.SnapshotAbsoluteQtyTolerance,
                item.SnapshotPercentageTolerance,
                item.SnapshotToleranceCombinationMode,
                item.SnapshotRecountThresholdQty,
                item.SnapshotMaxRecountAttempts,
                item.SnapshotRequireSupervisorApproval,
                AllowAutoReconcileWithinTolerance: !item.SnapshotRequireSupervisorApproval && item.SnapshotAllowAutoReconcileWithinTolerance);
        }

        if (item.AppliedPolicyId.HasValue || count.AppliedPolicyId.HasValue)
        {
            // Fail-closed legacy strategy: never read mutable current CycleCountPolicy rows.
            return new EffectiveCycleCountItemRules(
                RequireBlindCount: count.IsBlindCount,
                AbsoluteQtyTolerance: 0m,
                PercentageTolerance: 0m,
                ToleranceCombinationMode: CycleCountToleranceMode.BothWithinTolerance,
                RecountThresholdQty: null,
                MaxRecountAttempts: 0,
                RequireSupervisorApproval: true,
                AllowAutoReconcileWithinTolerance: false);
        }

        return new EffectiveCycleCountItemRules(
            RequireBlindCount: count.IsBlindCount,
            AbsoluteQtyTolerance: 0m,
            PercentageTolerance: 0m,
            ToleranceCombinationMode: CycleCountToleranceMode.EitherWithinTolerance,
            RecountThresholdQty: null,
            MaxRecountAttempts: 2,
            RequireSupervisorApproval: false,
            AllowAutoReconcileWithinTolerance: false);
    }

    public static bool CanSeeExpectedQty(bool isBlindCount, ICurrentUserContext currentUser)
    {
        if (!isBlindCount)
        {
            return true;
        }

        return currentUser.IsSuperAdmin || currentUser.HasPermission(Permissions.Inventory.Adjust);
    }

    public static bool IsWithinTolerance(decimal expectedQty, decimal countedQty, CycleCountPolicy? policy)
    {
        if (policy == null)
        {
            return Math.Abs(countedQty - expectedQty) == 0m;
        }

        return IsWithinTolerance(
            expectedQty,
            countedQty,
            policy.AbsoluteQtyTolerance,
            policy.PercentageTolerance,
            policy.ToleranceCombinationMode);
    }

    public static bool IsWithinTolerance(decimal expectedQty, decimal countedQty, EffectiveCycleCountItemRules rules) =>
        IsWithinTolerance(
            expectedQty,
            countedQty,
            rules.AbsoluteQtyTolerance,
            rules.PercentageTolerance,
            rules.ToleranceCombinationMode);

    private static bool IsWithinTolerance(
        decimal expectedQty,
        decimal countedQty,
        decimal absoluteQtyTolerance,
        decimal percentageTolerance,
        CycleCountToleranceMode toleranceMode)
    {
        var absVariance = Math.Abs(countedQty - expectedQty);
        if (absVariance == 0m)
        {
            return true;
        }

        var absWithin = absVariance <= absoluteQtyTolerance;

        if (expectedQty <= 0m)
        {
            return toleranceMode == CycleCountToleranceMode.EitherWithinTolerance && absWithin;
        }

        var pctVariance = (absVariance / expectedQty) * 100m;
        var pctWithin = pctVariance <= percentageTolerance;

        return toleranceMode switch
        {
            CycleCountToleranceMode.BothWithinTolerance => absWithin && pctWithin,
            _ => absWithin || pctWithin
        };
    }

    public static bool RequiresRecountForObservation(decimal expectedQty, decimal countedQty, EffectiveCycleCountItemRules rules)
    {
        if (!rules.RecountThresholdQty.HasValue)
        {
            return false;
        }

        var absVariance = Math.Abs(countedQty - expectedQty);
        return absVariance > 0m && absVariance >= rules.RecountThresholdQty.Value;
    }

    public static bool RequiresRecountForObservation(decimal expectedQty, decimal countedQty, CycleCountPolicy? policy)
    {
        if (policy == null || !policy.RecountThresholdQty.HasValue)
        {
            return false;
        }

        var absVariance = Math.Abs(countedQty - expectedQty);
        return absVariance > 0m && absVariance >= policy.RecountThresholdQty.Value;
    }

    public static CycleCountDto MapToDto(CycleCount count, ICurrentUserContext currentUser)
    {
        var canSeeExpected = CanSeeExpectedQty(count.IsBlindCount, currentUser);

        return new CycleCountDto
        {
            Id = count.Id,
            FacilityId = count.FacilityId,
            ZoneId = count.ZoneId,
            CountNumber = count.CountNumber,
            CountType = count.CountType,
            Status = count.Status,
            IsBlindCount = count.IsBlindCount,
            AppliedPolicyId = count.AppliedPolicyId,
            ScheduledDate = count.ScheduledDate,
            StartedAt = count.StartedAt,
            CompletedAt = count.CompletedAt,
            Notes = count.Notes,
            TotalItemsCount = count.Items.Count,
            DiscrepancyCount = canSeeExpected
                ? count.Items.Count(i => i.CountedQty.HasValue && i.CountedQty.Value != i.ExpectedQty)
                : 0,
            Items = count.Items.Select(i => new CycleCountItemDto
            {
                Id = i.Id,
                LocationId = i.LocationId,
                LocationCode = i.Location?.LocationCode ?? string.Empty,
                ItemId = i.ItemId,
                Sku = i.Item?.Sku ?? string.Empty,
                LotId = i.LotId,
                LotNumber = i.Lot?.LotNumber,
                ExpectedQty = canSeeExpected ? i.ExpectedQty : null,
                CountedQty = i.CountedQty,
                VarianceQty = canSeeExpected ? i.VarianceQty : null,
                IsReconciled = i.IsReconciled,
                RecountCount = i.RecountCount,
                RequiresRecount = i.RequiresRecount,
                AppliedPolicyId = i.AppliedPolicyId,
                CountedAt = i.CountedAt
            }).ToList()
        };
    }
}
