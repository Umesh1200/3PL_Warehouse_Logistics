using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record SafetyFloorEvaluationResult(
    bool IsSafe,
    string? FailureReason,
    bool TempCompatible = true,
    bool HazmatCompatible = true)
{
    public static SafetyFloorEvaluationResult Safe() => new(true, null, true, true);
}

public interface IOperationalSafetyFloorValidator
{
    SafetyFloorEvaluationResult EvaluateThermalCompatibility(
        WarehouseZone? zone,
        StorageTempClass storageTempClass,
        string itemSku,
        string locationCode,
        bool allowsAmbientDynamicOverflow = false);

    SafetyFloorEvaluationResult EvaluateHazmatCompatibility(
        WarehouseZone? zone,
        LocationStorageProfile? storageProfile,
        Item item,
        string locationCode);

    SafetyFloorEvaluationResult EvaluateDestinationFloor(
        WarehouseZone? zone,
        LocationStorageProfile? storageProfile,
        Location destination,
        Item item,
        bool allowsAmbientDynamicOverflow = false);
}
