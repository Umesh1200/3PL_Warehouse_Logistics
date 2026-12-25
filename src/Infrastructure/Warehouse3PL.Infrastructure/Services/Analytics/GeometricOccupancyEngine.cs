using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Industrial 2D geometric occupancy and rectangle-packing engine for storage locations.
/// Enforces non-overlapping physical coordinate placement on the warehouse location floor,
/// orientation permutations (0 and 90 degrees), vertical stacking clearances, and boundary limits.
/// </summary>
public static class GeometricOccupancyEngine
{
    /// <summary>
    /// Attempts to place required floor stacks for an item into unoccupied 2D space of a location,
    /// avoiding collisions with existing physical placements and prior virtual proposals.
    /// Returns true if a valid, non-overlapping placement is found; otherwise false.
    /// </summary>
    public static bool TryPackItem(
        decimal locL,
        decimal locW,
        decimal locH,
        IReadOnlyList<VirtualPlacement> existingPlacements,
        Item item,
        decimal quantity,
        out List<VirtualPlacement> resultingPlacements)
    {
        resultingPlacements = [];

        if (quantity <= 0) return true;

        // P752-F04: Fail closed on missing or invalid location/item geometry — NEVER substitute 30x20x20 cm defaults.
        if (locL <= 0m || locW <= 0m || locH <= 0m)
        {
            return false;
        }

        if (item == null || item.LengthCm <= 0m || item.WidthCm <= 0m || item.HeightCm <= 0m)
        {
            return false;
        }

        decimal itemL = item.LengthCm;
        decimal itemW = item.WidthCm;
        decimal itemH = item.HeightCm;

        // Strict physical vertical clearance check: item height cannot exceed location vertical clearance
        if (itemH > locH)
        {
            return false;
        }

        // Strict planar boundary check: item must fit inside location in at least one permitted orientation
        bool fitsNormal = itemL <= locL && itemW <= locW;
        bool fitsRotated = item.AllowPlanarRotation && itemW <= locL && itemL <= locW;
        if (!fitsNormal && !fitsRotated)
        {
            return false;
        }

        // Vertical tiers: must be strictly > 0 without fallback to 1 when zero
        int stackFactor = Math.Max(1, item.StackabilityFactor);
        int verticalClearanceTiers = (int)(locH / itemH);
        if (verticalClearanceTiers <= 0)
        {
            return false;
        }
        int maxVerticalTiers = stackFactor <= 1 ? 1 : Math.Min(stackFactor, verticalClearanceTiers);
        if (maxVerticalTiers <= 0)
        {
            return false;
        }

        int nStacks = (int)Math.Ceiling(quantity / (decimal)maxVerticalTiers);
        if (nStacks <= 0) return true;

        // 1. Try Normal orientation first (if it fits location bounds)
        if (fitsNormal)
        {
            if (TryPackWithOrientation(locL, locW, existingPlacements, item, quantity, nStacks, maxVerticalTiers, PlanarOrientation.Normal, itemL, itemW, itemH, out var placementsNormal))
            {
                resultingPlacements = placementsNormal;
                return true;
            }
        }

        // 2. Try Rotated orientation (if rotation allowed and fits location bounds)
        if (fitsRotated)
        {
            if (TryPackWithOrientation(locL, locW, existingPlacements, item, quantity, nStacks, maxVerticalTiers, PlanarOrientation.Rotated, itemW, itemL, itemH, out var placementsRotated))
            {
                resultingPlacements = placementsRotated;
                return true;
            }
        }

        // Neither orientation could physically pack all stacks without overlapping
        return false;
    }

    private static bool TryPackWithOrientation(
        decimal locL,
        decimal locW,
        IReadOnlyList<VirtualPlacement> existingPlacements,
        Item item,
        decimal totalQty,
        int nStacks,
        int maxVerticalTiers,
        PlanarOrientation orientation,
        decimal footL,
        decimal footW,
        decimal itemH,
        out List<VirtualPlacement> placements)
    {
        placements = [];
        var allPlacements = new List<VirtualPlacement>(existingPlacements);
        decimal remainingQty = totalQty;

        for (int stackIdx = 0; stackIdx < nStacks; stackIdx++)
        {
            // Generate candidate placement coordinates from existing boundaries
            var candidateXs = new SortedSet<decimal> { 0m };
            var candidateYs = new SortedSet<decimal> { 0m };

            foreach (var p in allPlacements)
            {
                if (p.XCoordCm >= 0m && p.XCoordCm + footL <= locL + 0.0001m) candidateXs.Add(p.XCoordCm);
                if (p.YCoordCm >= 0m && p.YCoordCm + footW <= locW + 0.0001m) candidateYs.Add(p.YCoordCm);

                decimal right = p.XCoordCm + p.FootprintLengthCm;
                decimal top = p.YCoordCm + p.FootprintWidthCm;

                if (right >= 0m && right + footL <= locL + 0.0001m) candidateXs.Add(right);
                if (top >= 0m && top + footW <= locW + 0.0001m) candidateYs.Add(top);
            }

            // Order candidate points: Bottom-Left rule (Y ascending, then X ascending)
            bool stackPlaced = false;
            foreach (var y in candidateYs)
            {
                if (y + footW > locW + 0.0001m) continue;

                foreach (var x in candidateXs)
                {
                    if (x + footL > locL + 0.0001m) continue;

                    // AABB collision test against all already placed stacks
                    bool collision = false;
                    foreach (var p in allPlacements)
                    {
                        if (p.Overlaps(x, y, footL, footW))
                        {
                            collision = true;
                            break;
                        }
                    }

                    if (!collision)
                    {
                        // Found valid collision-free coordinate
                        decimal stackUnits = Math.Min(remainingQty, maxVerticalTiers);
                        var newPlacement = new VirtualPlacement
                        {
                            ItemId = item.Id,
                            Sku = item.Sku,
                            Quantity = stackUnits,
                            LengthCm = orientation == PlanarOrientation.Rotated ? footW : footL,
                            WidthCm = orientation == PlanarOrientation.Rotated ? footL : footW,
                            HeightCm = itemH,
                            XCoordCm = x,
                            YCoordCm = y,
                            Orientation = orientation,
                            VerticalTierCount = (int)Math.Ceiling(stackUnits),
                            StackabilityFactor = item.StackabilityFactor,
                            IsExistingPhysicalStock = false
                        };

                        allPlacements.Add(newPlacement);
                        placements.Add(newPlacement);
                        remainingQty -= stackUnits;
                        stackPlaced = true;
                        break;
                    }
                }

                if (stackPlaced) break;
            }

            if (!stackPlaced)
            {
                // Could not place this stack in the specified orientation
                placements.Clear();
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Phase 7.5.2: Detailed 2D geometric packing evaluation that NEVER fabricates missing dimensions.
    /// Returns explicit IsGeometryAvailable = false when location or item dimensions are missing.
    /// </summary>
    public static Warehouse3PL.Application.Common.Models.GeometricPackingEvaluationDto EvaluatePackingDetailed(
        Warehouse3PL.Domain.Entities.Facilities.Location location,
        IReadOnlyList<VirtualPlacement> existingPlacements,
        Item item,
        decimal quantity,
        bool hasUnmeasuredExistingStock = false,
        string? unmeasuredExistingStockReason = null)
    {
        decimal qty = quantity > 0m ? quantity : 1m;
        var missingReasons = new List<string>();
        if (!location.LengthCm.HasValue || location.LengthCm.Value <= 0m) missingReasons.Add("Location LengthCm");
        if (!location.WidthCm.HasValue || location.WidthCm.Value <= 0m) missingReasons.Add("Location WidthCm");
        if (!location.HeightCm.HasValue || location.HeightCm.Value <= 0m) missingReasons.Add("Location HeightCm");
        if (item.LengthCm <= 0m) missingReasons.Add("Item LengthCm");
        if (item.WidthCm <= 0m) missingReasons.Add("Item WidthCm");
        if (item.HeightCm <= 0m) missingReasons.Add("Item HeightCm");
        if (hasUnmeasuredExistingStock)
        {
            missingReasons.Add(string.IsNullOrWhiteSpace(unmeasuredExistingStockReason)
                ? "Existing physical stock dimensions in location"
                : unmeasuredExistingStockReason);
        }

        if (missingReasons.Count > 0)
        {
            return new Warehouse3PL.Application.Common.Models.GeometricPackingEvaluationDto
            {
                SkuId = item.Id,
                Sku = item.Sku,
                LocationId = location.Id,
                LocationCode = location.LocationCode,
                Quantity = qty,
                IsGeometryAvailable = false,
                UnavailableReason = $"Missing authoritative physical dimensions: {string.Join(", ", missingReasons)}. Configure dimensions in Location and Item masters before evaluating 2D geometric placement.",
                LocationLengthCm = location.LengthCm > 0m ? location.LengthCm : null,
                LocationWidthCm = location.WidthCm > 0m ? location.WidthCm : null,
                LocationHeightCm = location.HeightCm > 0m ? location.HeightCm : null,
                ItemLengthCm = item.LengthCm > 0m ? item.LengthCm : null,
                ItemWidthCm = item.WidthCm > 0m ? item.WidthCm : null,
                ItemHeightCm = item.HeightCm > 0m ? item.HeightCm : null,
                AllowPlanarRotation = item.AllowPlanarRotation,
                StackabilityFactor = Math.Max(1, item.StackabilityFactor),
                CanFit = false,
                SelectedOrientation = "None",
                RejectionReason = "Geometric packing unavailable due to missing physical dimensions.",
                ScopeDisclaimer = "Modeled 2D planar surface occupancy only (not actual physical placement coordinates) — does not by itself prove complete 3D, weight, stacking, thermal, or hazmat compatibility."
            };
        }

        decimal locL = location.LengthCm!.Value;
        decimal locW = location.WidthCm!.Value;
        decimal locH = location.HeightCm!.Value;
        decimal totalArea = Math.Round(locL * locW, 2);
        decimal occupiedArea = Math.Round(existingPlacements.Sum(p => p.FootprintLengthCm * p.FootprintWidthCm), 2);

        static Warehouse3PL.Application.Common.Models.GeometricPlacementRectDto MapRect(VirtualPlacement p) => new()
        {
            ItemId = p.ItemId,
            Sku = p.Sku,
            Quantity = p.Quantity,
            XCoordCm = Math.Round(p.XCoordCm, 2),
            YCoordCm = Math.Round(p.YCoordCm, 2),
            LengthCm = Math.Round(p.LengthCm, 2),
            WidthCm = Math.Round(p.WidthCm, 2),
            HeightCm = Math.Round(p.HeightCm, 2),
            FootprintLengthCm = Math.Round(p.FootprintLengthCm, 2),
            FootprintWidthCm = Math.Round(p.FootprintWidthCm, 2),
            Orientation = p.Orientation.ToString(),
            VerticalTierCount = p.VerticalTierCount,
            IsExistingPhysicalStock = p.IsExistingPhysicalStock
        };

        var existingDtos = existingPlacements.Select(MapRect).ToList();

        if (item.HeightCm > locH)
        {
            return new Warehouse3PL.Application.Common.Models.GeometricPackingEvaluationDto
            {
                SkuId = item.Id,
                Sku = item.Sku,
                LocationId = location.Id,
                LocationCode = location.LocationCode,
                Quantity = qty,
                IsGeometryAvailable = true,
                LocationLengthCm = locL,
                LocationWidthCm = locW,
                LocationHeightCm = locH,
                ItemLengthCm = item.LengthCm,
                ItemWidthCm = item.WidthCm,
                ItemHeightCm = item.HeightCm,
                AllowPlanarRotation = item.AllowPlanarRotation,
                StackabilityFactor = Math.Max(1, item.StackabilityFactor),
                CanFit = false,
                SelectedOrientation = "None",
                RejectionReason = $"Vertical clearance exceeded: item height ({item.HeightCm:F1} cm) exceeds location height ({locH:F1} cm).",
                ExistingPlacements = existingDtos,
                TotalSurfaceAreaCm2 = totalArea,
                OccupiedAreaCm2 = occupiedArea,
                CandidateAreaCm2 = 0m,
                UnusedAreaCm2 = Math.Max(0m, totalArea - occupiedArea),
                SurfaceUtilizationPercent = totalArea > 0m ? Math.Round(Math.Min(100m, (occupiedArea / totalArea) * 100m), 2) : 0m
            };
        }

        bool fitsNormal = item.LengthCm <= locL && item.WidthCm <= locW;
        bool fitsRotated = item.AllowPlanarRotation && item.WidthCm <= locL && item.LengthCm <= locW;
        if (!fitsNormal && !fitsRotated)
        {
            string rotNote = item.AllowPlanarRotation ? "in either Normal (0°) or Rotated (90°) orientation" : "in Normal (0°) orientation (planar rotation disabled)";
            return new Warehouse3PL.Application.Common.Models.GeometricPackingEvaluationDto
            {
                SkuId = item.Id,
                Sku = item.Sku,
                LocationId = location.Id,
                LocationCode = location.LocationCode,
                Quantity = qty,
                IsGeometryAvailable = true,
                LocationLengthCm = locL,
                LocationWidthCm = locW,
                LocationHeightCm = locH,
                ItemLengthCm = item.LengthCm,
                ItemWidthCm = item.WidthCm,
                ItemHeightCm = item.HeightCm,
                AllowPlanarRotation = item.AllowPlanarRotation,
                StackabilityFactor = Math.Max(1, item.StackabilityFactor),
                CanFit = false,
                SelectedOrientation = "None",
                RejectionReason = $"Planar boundary exceeded: item footprint ({item.LengthCm:F1}×{item.WidthCm:F1} cm) does not fit inside location ({locL:F1}×{locW:F1} cm) {rotNote}.",
                ExistingPlacements = existingDtos,
                TotalSurfaceAreaCm2 = totalArea,
                OccupiedAreaCm2 = occupiedArea,
                CandidateAreaCm2 = 0m,
                UnusedAreaCm2 = Math.Max(0m, totalArea - occupiedArea),
                SurfaceUtilizationPercent = totalArea > 0m ? Math.Round(Math.Min(100m, (occupiedArea / totalArea) * 100m), 2) : 0m
            };
        }

        bool packed = TryPackItem(locL, locW, locH, existingPlacements, item, qty, out var candidatePlacements);
        decimal candidateArea = packed ? Math.Round(candidatePlacements.Sum(p => p.FootprintLengthCm * p.FootprintWidthCm), 2) : 0m;
        decimal combinedArea = occupiedArea + candidateArea;

        return new Warehouse3PL.Application.Common.Models.GeometricPackingEvaluationDto
        {
            SkuId = item.Id,
            Sku = item.Sku,
            LocationId = location.Id,
            LocationCode = location.LocationCode,
            Quantity = qty,
            IsGeometryAvailable = true,
            LocationLengthCm = locL,
            LocationWidthCm = locW,
            LocationHeightCm = locH,
            ItemLengthCm = item.LengthCm,
            ItemWidthCm = item.WidthCm,
            ItemHeightCm = item.HeightCm,
            AllowPlanarRotation = item.AllowPlanarRotation,
            StackabilityFactor = Math.Max(1, item.StackabilityFactor),
            CanFit = packed,
            SelectedOrientation = packed && candidatePlacements.Count > 0 ? candidatePlacements[0].Orientation.ToString() : "None",
            RejectionReason = packed
                ? null
                : $"2D floor-space collision: cannot pack {qty:G29} unit(s) without overlapping existing placements or exceeding {locL:F1}×{locW:F1} cm location boundary.",
            ExistingPlacements = existingDtos,
            CandidatePlacements = packed ? candidatePlacements.Select(MapRect).ToList() : [],
            TotalSurfaceAreaCm2 = totalArea,
            OccupiedAreaCm2 = occupiedArea,
            CandidateAreaCm2 = candidateArea,
            UnusedAreaCm2 = Math.Max(0m, Math.Round(totalArea - combinedArea, 2)),
            SurfaceUtilizationPercent = totalArea > 0m ? Math.Round(Math.Min(100m, (combinedArea / totalArea) * 100m), 2) : 0m
        };
    }
}
