using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Allocation;

/// <summary>
/// Shared candidate eligibility component enforcing multi-tenancy, location locks, temperature integrity,
/// lot requirements, expiration horizons, and quality inspection statuses across all allocation strategies.
/// DB-SPEC-3PL-2026 Phase 4.2 Allocation Engine.
/// </summary>
public class AllocationCandidateFilter : IAllocationCandidateFilter
{
    public CandidateEligibilityResult Evaluate(StockOnHand stock, AllocationRequest request)
    {
        // 1. Tenant and facility ownership
        if (stock.ClientId != request.ClientId || stock.FacilityId != request.FacilityId || stock.ItemId != request.ItemId)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.InsufficientStock,
                "Tenant, facility, or item mismatch.");
        }

        // 2. Positive available quantity
        if (stock.QtyAvailable <= 0)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.InsufficientStock,
                "Zero or negative available inventory quantity.");
        }

        // 3. Location validity & pickability
        if (stock.Location == null)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.LocationLocked,
                "Storage location reference is missing or null.");
        }

        if (!stock.Location.IsActive || stock.Location.Status != LocationStatus.Active || stock.Location.IsDeleted || stock.Location.IsDamaged)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.LocationLocked,
                $"Location '{stock.Location.LocationCode}' is inactive, deleted, or damaged.");
        }

        if (!stock.Location.IsStorable)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.InsufficientStock,
                $"Location '{stock.Location.LocationCode}' is marked as non-storable and excluded from standard allocation.");
        }

        if (!stock.Location.IsPickable)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.LocationLocked,
                $"Location '{stock.Location.LocationCode}' is marked as non-pickable.");
        }

        // 4. Location locks (Cycle Count, Maintenance, Quarantine)
        if (stock.Location.IsLocked || (stock.Location.Locks != null && stock.Location.Locks.Any(l => l.IsActive)))
        {
            var activeLock = stock.Location.Locks?.FirstOrDefault(l => l.IsActive);
            var reason = activeLock?.ReasonCode ?? "Maintenance / Operational Lock";
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.LocationLocked,
                $"Location '{stock.Location.LocationCode}' is locked ({reason}).");
        }

        // 5. Exclude Transient Staging and Dock Doors
        if (stock.Location.LocationType == LocationType.StagingLane || stock.Location.LocationType == LocationType.DockDoor)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.InsufficientStock,
                $"Location '{stock.Location.LocationCode}' type '{stock.Location.LocationType}' is excluded from standard outbound allocation.");
        }

        // 6. Valid Item Status & Inventory Quality Status (QA inspection clearance)
        if (stock.Item != null && (stock.Item.IsDeleted || stock.Item.Status != ItemStatus.Active))
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.InsufficientStock,
                $"Item '{stock.Item.Sku}' is '{stock.Item.Status}' and ineligible for new allocations.");
        }

        if (stock.Item != null && stock.Item.IsLotTracked && stock.Lot == null)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.NoValidLotsAvailable,
                $"Item '{stock.Item.Sku}' is lot-tracked; unlotted stock is ineligible.");
        }

        if (stock.Lot != null && stock.Lot.QaStatus != LotQaStatus.Released)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.NoValidLotsAvailable,
                $"Lot '{stock.Lot.LotNumber}' has QA status '{stock.Lot.QaStatus}' (requires Released).");
        }

        // 7. Order-Specific Lot Restriction
        if (!string.IsNullOrWhiteSpace(request.RequiredLotNumber))
        {
            if (stock.Lot == null || !string.Equals(stock.Lot.LotNumber, request.RequiredLotNumber, StringComparison.OrdinalIgnoreCase))
            {
                return CandidateEligibilityResult.Ineligible(
                    ShortageReason.LotRestrictionUnmet,
                    $"Demand requires specific lot '{request.RequiredLotNumber}', but candidate lot is '{stock.Lot?.LotNumber ?? "None"}'.");
            }
        }

        // 8. Expiry and Shelf-Life Horizons
        if (stock.Lot != null && stock.Lot.ExpirationDate.HasValue)
        {
            var expDate = stock.Lot.ExpirationDate.Value;
            var now = DateTime.UtcNow;

            if (expDate <= now)
            {
                return CandidateEligibilityResult.Ineligible(
                    ShortageReason.ExpiredLotsOnly,
                    $"Lot '{stock.Lot.LotNumber}' expired on {expDate:yyyy-MM-dd}.");
            }

            if (request.MinExpiryDateUtc.HasValue && expDate < request.MinExpiryDateUtc.Value)
            {
                return CandidateEligibilityResult.Ineligible(
                    ShortageReason.ExpiredLotsOnly,
                    $"Lot '{stock.Lot.LotNumber}' expires on {expDate:yyyy-MM-dd}, failing requested cutoff {request.MinExpiryDateUtc.Value:yyyy-MM-dd}.");
            }

            if (request.Policy != null && request.Policy.MinDaysBeforeExpiry > 0)
            {
                var minDate = now.AddDays(request.Policy.MinDaysBeforeExpiry);
                if (expDate < minDate)
                {
                    return CandidateEligibilityResult.Ineligible(
                        ShortageReason.ExpiredLotsOnly,
                        $"Lot '{stock.Lot.LotNumber}' expires on {expDate:yyyy-MM-dd}, violating minimum policy horizon of {request.Policy.MinDaysBeforeExpiry} days.");
                }
            }

            if (stock.Item != null && stock.Item.MinShippingShelfLifeDays > 0)
            {
                var itemMinDate = now.AddDays(stock.Item.MinShippingShelfLifeDays);
                if (expDate < itemMinDate)
                {
                    return CandidateEligibilityResult.Ineligible(
                        ShortageReason.ExpiredLotsOnly,
                        $"Lot '{stock.Lot.LotNumber}' expires on {expDate:yyyy-MM-dd}, violating item MinShippingShelfLifeDays of {stock.Item.MinShippingShelfLifeDays} days.");
                }
            }
        }
        else if (stock.Item != null && stock.Item.RequiresExpiryDate)
        {
            return CandidateEligibilityResult.Ineligible(
                ShortageReason.NoValidLotsAvailable,
                $"Item '{stock.Item.Sku}' requires lot expiration date, but none is recorded.");
        }

        // 9. Temperature Integrity & Hazmat Safety Floor (MDM24-D02)
        if (stock.Item != null)
        {
            var zone = stock.Location.Zone;
            var thermal = OperationalSafetyFloorValidator.Instance.EvaluateThermalCompatibility(
                zone,
                stock.Item.StorageTempClass,
                stock.Item.Sku,
                stock.Location.LocationCode,
                allowsAmbientDynamicOverflow: true);
            if (!thermal.IsSafe)
            {
                return CandidateEligibilityResult.Ineligible(
                    ShortageReason.TempClassMismatch,
                    thermal.FailureReason ?? $"Thermal floor violation at '{stock.Location.LocationCode}'.");
            }

            var hazmat = OperationalSafetyFloorValidator.Instance.EvaluateHazmatCompatibility(
                zone,
                stock.Location.StorageProfile,
                stock.Item,
                stock.Location.LocationCode);
            if (!hazmat.IsSafe)
            {
                return CandidateEligibilityResult.Ineligible(
                    ShortageReason.LocationLocked,
                    hazmat.FailureReason ?? $"Hazmat floor violation at '{stock.Location.LocationCode}'.");
            }
        }

        return CandidateEligibilityResult.Success();
    }
}

