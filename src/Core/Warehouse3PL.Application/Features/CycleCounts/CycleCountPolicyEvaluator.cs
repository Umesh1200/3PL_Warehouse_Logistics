using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Features.CycleCounts;

public static class CycleCountPolicyEvaluator
{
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
        var absVariance = Math.Abs(countedQty - expectedQty);
        if (absVariance == 0m)
        {
            return true;
        }

        if (policy == null)
        {
            return false;
        }

        var absWithin = absVariance <= policy.AbsoluteQtyTolerance;

        // When expected quantity is zero, percentage variance is undefined (division by zero).
        // Percentage tolerance cannot approve a non-zero variance against zero expected quantity.
        if (expectedQty <= 0m)
        {
            return policy.ToleranceCombinationMode == CycleCountToleranceMode.EitherWithinTolerance && absWithin;
        }

        var pctVariance = (absVariance / expectedQty) * 100m;
        var pctWithin = pctVariance <= policy.PercentageTolerance;

        return policy.ToleranceCombinationMode switch
        {
            CycleCountToleranceMode.BothWithinTolerance => absWithin && pctWithin,
            _ => absWithin || pctWithin
        };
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
