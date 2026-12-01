using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Schemas;

public sealed record FieldOverlayPatch(
    string FieldName,
    string? Label = null,
    string? Placeholder = null,
    string? HelperText = null,
    object? DefaultValue = null,
    bool HasDefaultValue = false,
    string? UnitSuffix = null,
    int? Span = null,
    bool? Required = null,
    double? Min = null,
    double? Max = null);

public sealed record EntitySchemaOverlay(
    string OverlayId,
    string Revision,
    string TargetEntity, // Canonical stem, e.g. "facility", "customer", "client", "supplier", "legalentity", "*"
    string? CountryCode,
    string? FacilityCode,
    string? TenantAccountCode,
    string? DescriptionOverride,
    int? DefaultPageSize,
    IReadOnlyList<FieldOverlayPatch> FieldPatches);

/// <summary>
/// MDM26-D01: Code-embedded, version-controlled Country, Facility, and Tenant metadata overlays.
/// Strictly presentation-only; enforces non-weakening rules against base schema invariants.
/// </summary>
public static class EntitySchemaOverlayCatalog
{
    public const string CatalogRevision = "2.6.0";

    public static readonly IReadOnlyList<EntitySchemaOverlay> BuiltInOverlays =
    [
        // --- Country Overlays: Nepal (NP) ---
        new(
            OverlayId: "country-np-facility",
            Revision: "np-1",
            TargetEntity: "facility",
            CountryCode: "NP",
            FacilityCode: null,
            TenantAccountCode: null,
            DescriptionOverride: null,
            DefaultPageSize: null,
            FieldPatches:
            [
                new("stateOrProvince", Label: "Province / District", Placeholder: "e.g. Bagmati Province"),
                new("postalCode", Label: "Postal / Ward Code", Placeholder: "e.g. 44600"),
                new("timezone", DefaultValue: "Asia/Kathmandu", HasDefaultValue: true, HelperText: "Nepal facilities operate in Asia/Kathmandu (UTC+05:45) with Bikram Sambat dual-date support."),
                new("defaultCurrencyCode", DefaultValue: "NPR", HasDefaultValue: true)
            ]),
        new(
            OverlayId: "country-np-legalentity",
            Revision: "np-1",
            TargetEntity: "legalentity",
            CountryCode: "NP",
            FacilityCode: null,
            TenantAccountCode: null,
            DescriptionOverride: null,
            DefaultPageSize: null,
            FieldPatches:
            [
                new("taxRegistrationNumber", Label: "IRD PAN / VAT Number", Placeholder: "9-digit IRD PAN/VAT"),
                new("registeredStateOrProvince", Label: "Province / Palika"),
                new("defaultCurrencyCode", DefaultValue: "NPR", HasDefaultValue: true)
            ]),
        new(
            OverlayId: "country-np-customer",
            Revision: "np-1",
            TargetEntity: "customer",
            CountryCode: "NP",
            FacilityCode: null,
            TenantAccountCode: null,
            DescriptionOverride: null,
            DefaultPageSize: null,
            FieldPatches:
            [
                new("taxRegistrationNumber", Label: "Customer PAN / VAT Number", Placeholder: "9-digit PAN/VAT (for VCTS/CBMS)"),
                new("defaultStateOrProvince", Label: "Delivery Province / District"),
                new("defaultPostalCode", Label: "Delivery Postal Code", Placeholder: "e.g. 44600")
            ]),
        new(
            OverlayId: "country-np-supplier",
            Revision: "np-1",
            TargetEntity: "supplier",
            CountryCode: "NP",
            FacilityCode: null,
            TenantAccountCode: null,
            DescriptionOverride: null,
            DefaultPageSize: null,
            FieldPatches:
            [
                new("taxRegistrationNumber", Label: "Supplier PAN / VAT Number", Placeholder: "9-digit IRD PAN/VAT"),
                new("state", Label: "Province / District")
            ]),

        // --- Country Overlays: United States (US) ---
        new(
            OverlayId: "country-us-facility",
            Revision: "us-1",
            TargetEntity: "facility",
            CountryCode: "US",
            FacilityCode: null,
            TenantAccountCode: null,
            DescriptionOverride: null,
            DefaultPageSize: null,
            FieldPatches:
            [
                new("stateOrProvince", Label: "State (USPS)", Placeholder: "e.g. IL"),
                new("postalCode", Label: "ZIP Code", Placeholder: "e.g. 60601"),
                new("defaultCurrencyCode", DefaultValue: "USD", HasDefaultValue: true)
            ]),
        new(
            OverlayId: "country-us-customer",
            Revision: "us-1",
            TargetEntity: "customer",
            CountryCode: "US",
            FacilityCode: null,
            TenantAccountCode: null,
            DescriptionOverride: null,
            DefaultPageSize: null,
            FieldPatches:
            [
                new("taxRegistrationNumber", Label: "EIN / Tax ID", Placeholder: "XX-XXXXXXX"),
                new("defaultStateOrProvince", Label: "Delivery State"),
                new("defaultPostalCode", Label: "Delivery ZIP Code", Placeholder: "e.g. 60601")
            ]),

        // --- Facility Overlays ---
        new(
            OverlayId: "facility-ktm1-location",
            Revision: "ktm1-1",
            TargetEntity: "location",
            CountryCode: null,
            FacilityCode: "FAC-KTM1",
            TenantAccountCode: null,
            DescriptionOverride: "Kathmandu Hub multi-tier seismic storage and forward-pick bin hierarchy.",
            DefaultPageSize: 25,
            FieldPatches:
            [
                new("locationCode", HelperText: "Kathmandu Hub convention: ZONE-AISLE-BAY-LEVEL (immutable once created).")
            ]),
        new(
            OverlayId: "facility-ord1-location",
            Revision: "ord1-1",
            TargetEntity: "location",
            CountryCode: null,
            FacilityCode: "FAC-ORD1",
            TenantAccountCode: null,
            DescriptionOverride: "Chicago Central Hub high-bay pallet rack and pick-tunnel location hierarchy.",
            DefaultPageSize: 20,
            FieldPatches:
            [
                new("locationCode", HelperText: "Chicago Hub convention: Z-AA-RR-SS-BB (immutable once created).")
            ]),

        // --- Tenant Overlays ---
        new(
            OverlayId: "tenant-apex001-item",
            Revision: "apex-1",
            TargetEntity: "item",
            CountryCode: null,
            FacilityCode: null,
            TenantAccountCode: "APEX-001",
            DescriptionOverride: null,
            DefaultPageSize: 25,
            FieldPatches:
            [
                new("sku", HelperText: "Apex Retail SKU master code (uppercase alphanumeric, immutable on edit).")
            ])
    ];

    /// <summary>
    /// Applies matching overlays in strict deterministic precedence:
    /// Base Schema -> Country Overlay -> Facility Overlay -> Tenant Overlay.
    /// Rejects any overlay patch that attempts to weaken base validation or reference unknown fields.
    /// </summary>
    public static (EntitySchemaDto Schema, string AppliedOverlayChain) ApplyOverlays(
        EntitySchemaDto baseSchema,
        string canonicalStem,
        string? countryCode,
        string? facilityCode,
        string? tenantAccountCode,
        IEnumerable<EntitySchemaOverlay>? customOverlays = null)
    {
        var sourceOverlays = customOverlays ?? BuiltInOverlays;
        var appliedIds = new List<string>();
        var current = baseSchema;

        // 1. Country Overlays
        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            foreach (var ov in sourceOverlays.Where(o =>
                         MatchesTarget(o.TargetEntity, canonicalStem) &&
                         string.Equals(o.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase) &&
                         string.IsNullOrWhiteSpace(o.FacilityCode) &&
                         string.IsNullOrWhiteSpace(o.TenantAccountCode)))
            {
                current = ApplySingleOverlay(baseSchema, current, ov);
                appliedIds.Add($"{ov.OverlayId}@{ov.Revision}");
            }
        }

        // 2. Facility Overlays
        if (!string.IsNullOrWhiteSpace(facilityCode))
        {
            foreach (var ov in sourceOverlays.Where(o =>
                         MatchesTarget(o.TargetEntity, canonicalStem) &&
                         string.Equals(o.FacilityCode, facilityCode, StringComparison.OrdinalIgnoreCase) &&
                         string.IsNullOrWhiteSpace(o.TenantAccountCode)))
            {
                current = ApplySingleOverlay(baseSchema, current, ov);
                appliedIds.Add($"{ov.OverlayId}@{ov.Revision}");
            }
        }

        // 3. Tenant Overlays
        if (!string.IsNullOrWhiteSpace(tenantAccountCode))
        {
            foreach (var ov in sourceOverlays.Where(o =>
                         MatchesTarget(o.TargetEntity, canonicalStem) &&
                         string.Equals(o.TenantAccountCode, tenantAccountCode, StringComparison.OrdinalIgnoreCase)))
            {
                current = ApplySingleOverlay(baseSchema, current, ov);
                appliedIds.Add($"{ov.OverlayId}@{ov.Revision}");
            }
        }

        var chainRevision = appliedIds.Count == 0
            ? $"{CatalogRevision}:base"
            : $"{CatalogRevision}:{string.Join(">", appliedIds)}";

        return (current with { OverlayRevision = chainRevision }, chainRevision);
    }

    public static EntitySchemaDto ApplySingleOverlay(
        EntitySchemaDto immutableBaseSchema,
        EntitySchemaDto currentSchema,
        EntitySchemaOverlay overlay)
    {
        var baseFieldMap = immutableBaseSchema.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var currentFields = currentSchema.Fields.ToList();

        foreach (var patch in overlay.FieldPatches)
        {
            if (!baseFieldMap.TryGetValue(patch.FieldName, out var baseField))
            {
                throw new ValidationException("Overlay.FieldPatches",
                    $"Overlay '{overlay.OverlayId}' references unknown field '{patch.FieldName}' on schema '{immutableBaseSchema.Name}'.");
            }

            // Non-weakening invariant 1: Cannot relax Required = true to false
            if (baseField.Required && patch.Required == false)
            {
                throw new ValidationException("Overlay.Required",
                    $"Overlay '{overlay.OverlayId}' cannot weaken required field '{patch.FieldName}' on '{immutableBaseSchema.Name}'.");
            }

            // Non-weakening invariant 2: Cannot widen numeric/length Min or Max bounds
            if (patch.Min.HasValue && baseField.Validation?.Min != null && patch.Min.Value < baseField.Validation.Min.Value)
            {
                throw new ValidationException("Overlay.Validation.Min",
                    $"Overlay '{overlay.OverlayId}' cannot lower minimum validation bound on '{patch.FieldName}'.");
            }

            if (patch.Max.HasValue && baseField.Validation?.Max != null && patch.Max.Value > baseField.Validation.Max.Value)
            {
                throw new ValidationException("Overlay.Validation.Max",
                    $"Overlay '{overlay.OverlayId}' cannot raise maximum validation bound on '{patch.FieldName}'.");
            }

            var idx = currentFields.FindIndex(f => string.Equals(f.Name, patch.FieldName, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                continue;
            }

            var target = currentFields[idx];
            var nextValidation = target.Validation;
            if (patch.Min.HasValue || patch.Max.HasValue)
            {
                nextValidation = (target.Validation ?? new FieldValidationDto()) with
                {
                    Min = patch.Min ?? target.Validation?.Min,
                    Max = patch.Max ?? target.Validation?.Max
                };
            }

            currentFields[idx] = target with
            {
                Label = patch.Label ?? target.Label,
                Placeholder = patch.Placeholder ?? target.Placeholder,
                HelperText = patch.HelperText ?? target.HelperText,
                DefaultValue = patch.HasDefaultValue ? patch.DefaultValue : target.DefaultValue,
                UnitSuffix = patch.UnitSuffix ?? target.UnitSuffix,
                Span = patch.Span ?? target.Span,
                Required = patch.Required ?? target.Required,
                Validation = nextValidation
            };
        }

        var nextPageSize = overlay.DefaultPageSize ?? currentSchema.DefaultPageSize;
        var nextAllowedSizes = currentSchema.AllowedPageSizes;
        if (overlay.DefaultPageSize.HasValue && !nextAllowedSizes.Contains(overlay.DefaultPageSize.Value))
        {
            nextAllowedSizes = nextAllowedSizes.Append(overlay.DefaultPageSize.Value).OrderBy(x => x).ToList();
        }

        var updated = currentSchema with
        {
            Description = overlay.DescriptionOverride ?? currentSchema.Description,
            DefaultPageSize = nextPageSize,
            AllowedPageSizes = nextAllowedSizes,
            Fields = currentFields
        };

        SchemaSecurityCatalog.ValidateSchemaDefinition(updated);
        return updated;
    }

    private static bool MatchesTarget(string overlayTarget, string canonicalStem) =>
        overlayTarget == "*" || string.Equals(overlayTarget, canonicalStem, StringComparison.OrdinalIgnoreCase);
}
