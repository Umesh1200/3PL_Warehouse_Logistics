using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Services;

/// <summary>
/// Unified operational safety floor validator (MDM24-D02) enforcing consistent
/// thermal bands and hazmat compatibility across allocation, putaway, picking,
/// slotting, packing, and inventory transfers.
/// </summary>
public sealed class OperationalSafetyFloorValidator : IOperationalSafetyFloorValidator
{
    public static readonly OperationalSafetyFloorValidator Instance = new();

    public SafetyFloorEvaluationResult EvaluateThermalCompatibility(
        WarehouseZone? zone,
        StorageTempClass storageTempClass,
        string itemSku,
        string locationCode,
        bool allowsAmbientDynamicOverflow = false)
    {
        if (storageTempClass == StorageTempClass.Frozen)
        {
            var isValidFreezer = zone != null &&
                zone.TempMaxC.HasValue &&
                zone.TempMaxC.Value <= -18m &&
                (!zone.TempMinC.HasValue || zone.TempMinC.Value <= zone.TempMaxC.Value);

            if (!isValidFreezer)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Frozen SKU '{itemSku}' (-18°C or below) cannot be placed/allocated in location '{locationCode}' (zone temp max: {zone?.TempMaxC?.ToString() ?? "unspecified"}°C).",
                    TempCompatible: false,
                    HazmatCompatible: true);
            }

            return SafetyFloorEvaluationResult.Safe();
        }

        if (storageTempClass == StorageTempClass.Refrigerated)
        {
            var isValidChilled = zone != null &&
                zone.TempMaxC.HasValue &&
                zone.TempMaxC.Value >= 2m &&
                zone.TempMaxC.Value <= 8m &&
                (!zone.TempMinC.HasValue || (zone.TempMinC.Value >= 2m && zone.TempMinC.Value <= zone.TempMaxC.Value));

            if (!isValidChilled)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Refrigerated SKU '{itemSku}' (2°C to 8°C) cannot be placed/allocated in location '{locationCode}' (zone range: {zone?.TempMinC?.ToString() ?? "unspecified"}°C to {zone?.TempMaxC?.ToString() ?? "unspecified"}°C).",
                    TempCompatible: false,
                    HazmatCompatible: true);
            }

            return SafetyFloorEvaluationResult.Safe();
        }

        if (storageTempClass == StorageTempClass.TemperatureControlled)
        {
            var isValidControlled = zone != null &&
                zone.TempMinC.HasValue &&
                zone.TempMaxC.HasValue &&
                zone.TempMinC.Value >= 15m &&
                zone.TempMaxC.Value <= 25m &&
                zone.TempMinC.Value <= zone.TempMaxC.Value;

            if (!isValidControlled)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Temperature-controlled SKU '{itemSku}' (15°C to 25°C) cannot be placed/allocated in location '{locationCode}' (zone range: {zone?.TempMinC?.ToString() ?? "unspecified"}°C to {zone?.TempMaxC?.ToString() ?? "unspecified"}°C).",
                    TempCompatible: false,
                    HazmatCompatible: true);
            }

            return SafetyFloorEvaluationResult.Safe();
        }

        var isColdOrChilledZone = zone != null &&
            (zone.ZoneType == WarehouseZoneType.ColdStorage || (zone.TempMaxC.HasValue && zone.TempMaxC.Value <= 8m));
        if (isColdOrChilledZone && !allowsAmbientDynamicOverflow)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Ambient SKU '{itemSku}' cannot be placed into cold storage location '{locationCode}' unless dynamic overflow is permitted by the effective putaway strategy.",
                TempCompatible: false,
                HazmatCompatible: true);
        }

        return SafetyFloorEvaluationResult.Safe();
    }

    public SafetyFloorEvaluationResult EvaluateHazmatCompatibility(
        WarehouseZone? zone,
        LocationStorageProfile? storageProfile,
        Item item,
        string locationCode)
    {
        var isHazardous = item.HazardClassification != HazardClassification.None ||
                          !string.IsNullOrWhiteSpace(item.HazardClass);

        if (!isHazardous)
        {
            return SafetyFloorEvaluationResult.Safe();
        }

        if (item.HazardClassification != HazardClassification.None &&
            !Enum.IsDefined(typeof(HazardClassification), item.HazardClassification))
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' has an unknown or unsupported hazard classification '{item.HazardClassification}'.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        var normalizedHazardClass = item.HazardClass?.Trim();
        HazardClassification[]? freeTextCanonicalClasses = null;
        if (!string.IsNullOrWhiteSpace(normalizedHazardClass) &&
            !CanonicalHazardTokenMap.TryGetValue(normalizedHazardClass, out freeTextCanonicalClasses))
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' has an unknown or unsupported hazard class '{item.HazardClass}'.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        if (item.HazardClassification == HazardClassification.None && freeTextCanonicalClasses == null)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' has an unknown or unspecified hazard classification.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        if (item.HazardClassification != HazardClassification.None &&
            freeTextCanonicalClasses != null &&
            !freeTextCanonicalClasses.Contains(item.HazardClassification))
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' has contradictory hazard classifications ('{item.HazardClassification}' vs '{item.HazardClass}').",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        if (zone != null && !zone.IsHazmatApproved)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' cannot be placed/allocated in location '{locationCode}' because zone '{zone.ZoneCode}' is not hazmat-approved.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        if (zone == null && storageProfile?.IsHazmatApproved != true)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' cannot be placed/allocated in location '{locationCode}' because neither zone 'none' nor location storage profile is hazmat-approved.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        // F02: Approved hazardous storage without an explicit compatibility list must fail closed
        if (zone != null && string.IsNullOrWhiteSpace(zone.AllowedHazardClassesCsv))
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' cannot be placed/allocated in location '{locationCode}' because hazmat-approved zone '{zone.ZoneCode}' has no AllowedHazardClassesCsv allowlist.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        if (zone == null && string.IsNullOrWhiteSpace(storageProfile?.AllowedHazardClassesCsv))
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' cannot be placed/allocated in location '{locationCode}' because hazmat-approved storage profile has no AllowedHazardClassesCsv allowlist.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        var itemCanonicalClasses = item.HazardClassification != HazardClassification.None
            ? [item.HazardClassification]
            : freeTextCanonicalClasses!;

        // Resolve canonical allowed classes for zone and optional storage profile.
        // Profile inherits zone allowlist when unset, or intersects with it when set (never weakens it).
        HashSet<HazardClassification>? zoneAllowedClasses = null;
        if (zone != null)
        {
            zoneAllowedClasses = ResolveAllowedCanonicalClasses(zone.AllowedHazardClassesCsv);
            if (zoneAllowedClasses.Count == 0)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Hazardous SKU '{item.Sku}' does not match allowed hazard classes '{zone.AllowedHazardClassesCsv}' on zone '{zone.ZoneCode}'.",
                    TempCompatible: true,
                    HazmatCompatible: false);
            }
        }

        HashSet<HazardClassification>? profileAllowedClasses = null;
        if (!string.IsNullOrWhiteSpace(storageProfile?.AllowedHazardClassesCsv))
        {
            profileAllowedClasses = ResolveAllowedCanonicalClasses(storageProfile.AllowedHazardClassesCsv);
            if (profileAllowedClasses.Count == 0)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Hazardous SKU '{item.Sku}' does not match allowed hazard classes '{storageProfile.AllowedHazardClassesCsv}' on location '{locationCode}'.",
                    TempCompatible: true,
                    HazmatCompatible: false);
            }
        }

        var effectiveAllowedClasses = (zoneAllowedClasses, profileAllowedClasses) switch
        {
            (not null, not null) => new HashSet<HazardClassification>(zoneAllowedClasses.Intersect(profileAllowedClasses)),
            (not null, null) => zoneAllowedClasses,
            (null, not null) => profileAllowedClasses,
            _ => new HashSet<HazardClassification>()
        };

        // Fail closed unless EVERY possible mapped classification of the item is allowed by the combined restriction.
        if (!itemCanonicalClasses.All(c => effectiveAllowedClasses.Contains(c)))
        {
            if (zone != null && !itemCanonicalClasses.All(c => zoneAllowedClasses!.Contains(c)))
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Hazardous SKU '{item.Sku}' does not match allowed hazard classes '{zone.AllowedHazardClassesCsv}' on zone '{zone.ZoneCode}'.",
                    TempCompatible: true,
                    HazmatCompatible: false);
            }

            if (profileAllowedClasses != null && !itemCanonicalClasses.All(c => profileAllowedClasses.Contains(c)))
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Hazardous SKU '{item.Sku}' does not match allowed hazard classes '{storageProfile!.AllowedHazardClassesCsv}' on location '{locationCode}'.",
                    TempCompatible: true,
                    HazmatCompatible: false);
            }

            return new SafetyFloorEvaluationResult(
                false,
                $"Hazardous SKU '{item.Sku}' cannot be placed in location '{locationCode}' due to incompatible combined zone '{zone?.ZoneCode}' and storage-profile hazard restrictions.",
                TempCompatible: true,
                HazmatCompatible: false);
        }

        return SafetyFloorEvaluationResult.Safe();
    }

    public SafetyFloorEvaluationResult EvaluateDestinationFloor(
        WarehouseZone? zone,
        LocationStorageProfile? storageProfile,
        Location destination,
        Item item,
        bool allowsAmbientDynamicOverflow = false)
    {
        if (destination.IsDeleted || !destination.IsActive || destination.Status != LocationStatus.Active)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Destination location '{destination.LocationCode}' is not active (status: {destination.Status}).");
        }

        if (!destination.IsStorable)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Destination location '{destination.LocationCode}' is not marked as storable.");
        }

        if (destination.IsLocked || destination.IsDamaged)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Destination location '{destination.LocationCode}' is locked or damaged and cannot accept inventory.");
        }

        if (zone?.DedicatedClientId is Guid zoneClientId && zoneClientId != item.ClientId)
        {
            return new SafetyFloorEvaluationResult(
                false,
                $"Destination zone '{zone.ZoneCode}' is dedicated to another client and cannot accept inventory for client '{item.ClientId}'.");
        }

        if (storageProfile != null)
        {
            if (!storageProfile.IsPutawayAllowed)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Putaway is disallowed by storage profile on location '{destination.LocationCode}'.");
            }

            if (storageProfile.DedicatedClientId.HasValue && storageProfile.DedicatedClientId.Value != item.ClientId)
            {
                return new SafetyFloorEvaluationResult(
                    false,
                    $"Destination location '{destination.LocationCode}' is dedicated to another client.");
            }
        }

        var thermal = EvaluateThermalCompatibility(
            zone,
            item.StorageTempClass,
            item.Sku,
            destination.LocationCode,
            allowsAmbientDynamicOverflow);
        if (!thermal.IsSafe)
        {
            return thermal;
        }

        var hazmat = EvaluateHazmatCompatibility(
            zone,
            storageProfile,
            item,
            destination.LocationCode);
        if (!hazmat.IsSafe)
        {
            return hazmat;
        }

        return SafetyFloorEvaluationResult.Safe();
    }

    private static readonly Dictionary<string, HazardClassification[]> CanonicalHazardTokenMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(HazardClassification.Explosive)] = [HazardClassification.Explosive],
        ["Class1"] = [HazardClassification.Explosive],
        ["Class 1"] = [HazardClassification.Explosive],
        ["Class-1"] = [HazardClassification.Explosive],

        [nameof(HazardClassification.CompressedGas)] = [HazardClassification.CompressedGas],
        ["Compressed Gas"] = [HazardClassification.CompressedGas],
        ["Class2"] = [HazardClassification.CompressedGas],
        ["Class 2"] = [HazardClassification.CompressedGas],
        ["Class-2"] = [HazardClassification.CompressedGas],

        [nameof(HazardClassification.Flammable)] = [HazardClassification.Flammable],
        ["Flammable Liquid"] = [HazardClassification.Flammable],
        ["Class3"] = [HazardClassification.Flammable],
        ["Class 3"] = [HazardClassification.Flammable],
        ["Class-3"] = [HazardClassification.Flammable],
        ["Class-3-Flammable"] = [HazardClassification.Flammable],
        ["Class 3 Flammable Liquid"] = [HazardClassification.Flammable],
        ["Class 3 - Flammable Liquid"] = [HazardClassification.Flammable],
        ["Class4"] = [HazardClassification.Flammable],
        ["Class 4"] = [HazardClassification.Flammable],
        ["Class-4"] = [HazardClassification.Flammable],

        [nameof(HazardClassification.Oxidizer)] = [HazardClassification.Oxidizer],
        ["Class5"] = [HazardClassification.Oxidizer],
        ["Class 5"] = [HazardClassification.Oxidizer],
        ["Class-5"] = [HazardClassification.Oxidizer],

        [nameof(HazardClassification.Toxic)] = [HazardClassification.Toxic],
        ["Class6"] = [HazardClassification.Toxic],
        ["Class 6"] = [HazardClassification.Toxic],
        ["Class-6"] = [HazardClassification.Toxic],

        [nameof(HazardClassification.Radioactive)] = [HazardClassification.Radioactive],
        ["Class7"] = [HazardClassification.Radioactive],
        ["Class 7"] = [HazardClassification.Radioactive],
        ["Class-7"] = [HazardClassification.Radioactive],

        [nameof(HazardClassification.Corrosive)] = [HazardClassification.Corrosive],
        ["Class8"] = [HazardClassification.Corrosive],
        ["Class 8"] = [HazardClassification.Corrosive],
        ["Class-8"] = [HazardClassification.Corrosive],

        [nameof(HazardClassification.Biohazard)] = [HazardClassification.Biohazard],

        [nameof(HazardClassification.LithiumBattery)] = [HazardClassification.LithiumBattery],
        ["Lithium"] = [HazardClassification.LithiumBattery],

        [nameof(HazardClassification.EnvironmentalHazard)] = [HazardClassification.EnvironmentalHazard],
        ["Environmental"] = [HazardClassification.EnvironmentalHazard],

        ["Class9"] = [HazardClassification.LithiumBattery, HazardClassification.EnvironmentalHazard],
        ["Class 9"] = [HazardClassification.LithiumBattery, HazardClassification.EnvironmentalHazard],
        ["Class-9"] = [HazardClassification.LithiumBattery, HazardClassification.EnvironmentalHazard]
    };

    public static bool IsRecognizedHazardToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return CanonicalHazardTokenMap.ContainsKey(token.Trim());
    }

    public static string? ValidateAllowedHazardClassesCsv(bool isHazmatApproved, string? allowedCsv, string paramName)
    {
        var trimmed = string.IsNullOrWhiteSpace(allowedCsv) ? null : allowedCsv.Trim();
        if (isHazmatApproved && string.IsNullOrWhiteSpace(trimmed))
        {
            throw new Domain.Exceptions.ValidationException(
                paramName,
                "Hazmat-approved zone or storage profile must specify at least one valid hazard class in AllowedHazardClassesCsv.");
        }

        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            var tokens = trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                throw new Domain.Exceptions.ValidationException(paramName, "AllowedHazardClassesCsv cannot be empty.");
            }

            foreach (var token in tokens)
            {
                if (!IsRecognizedHazardToken(token))
                {
                    throw new Domain.Exceptions.ValidationException(
                        paramName,
                        $"Unsupported or unknown hazard classification '{token}' in AllowedHazardClassesCsv.");
                }
            }
        }

        return trimmed;
    }

    private static HashSet<HazardClassification> ResolveAllowedCanonicalClasses(string? allowedCsv)
    {
        var result = new HashSet<HazardClassification>();
        if (string.IsNullOrWhiteSpace(allowedCsv))
        {
            return result;
        }

        var allowed = allowedCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var token in allowed)
        {
            if (CanonicalHazardTokenMap.TryGetValue(token, out var classes))
            {
                foreach (var c in classes)
                {
                    result.Add(c);
                }
            }
        }

        return result;
    }
}
