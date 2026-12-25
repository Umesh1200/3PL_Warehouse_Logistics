using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Warehouse3PL.Domain.Entities.Dock;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Persistence;

internal sealed record PendingConfigurationScopeMutation(
    ConfigurationScopeType ScopeType,
    string ScopeKey,
    string EntityType,
    string EntityId);

/// <summary>
/// Maps modified, inserted, or deleted MDM configuration entities in an EF Core ChangeTracker
/// to deterministic, lock-ordered <see cref="ConfigurationScopeEpoch"/> partitions.
/// For <see cref="EntityState.Modified"/> entities whose scope keys changed, both original and destination
/// scopes are invalidated atomically.
/// </summary>
internal static class ConfigurationScopeMapper
{
    public const string GlobalScopeKey = "GLOBAL";

    public static IReadOnlyList<PendingConfigurationScopeMutation> ExtractImpactedScopes(ChangeTracker changeTracker)
    {
        var map = new Dictionary<(ConfigurationScopeType ScopeType, string ScopeKey), PendingConfigurationScopeMutation>();

        void Register(ConfigurationScopeType scopeType, string scopeKey, string entityType, string entityId)
        {
            if (string.IsNullOrWhiteSpace(scopeKey)) return;
            var normKey = scopeKey.Trim().ToUpperInvariant();
            if (normKey.Length > 120) normKey = normKey[..120];
            var key = (scopeType, normKey);
            map.TryAdd(key, new PendingConfigurationScopeMutation(scopeType, normKey, entityType, entityId));
        }

        void RegisterGuidBothStates(
            EntityEntry entry,
            ConfigurationScopeType scopeType,
            string propName,
            Guid? currentVal,
            string entityType,
            string entityId)
        {
            if (currentVal.HasValue && currentVal.Value != Guid.Empty)
            {
                Register(scopeType, currentVal.Value.ToString("D"), entityType, entityId);
            }

            if (entry.State == EntityState.Modified)
            {
                var origVal = entry.OriginalValues[propName] as Guid?;
                if (origVal.HasValue && origVal.Value != Guid.Empty && origVal != currentVal)
                {
                    Register(scopeType, origVal.Value.ToString("D"), entityType, entityId);
                }
            }
        }

        void RegisterCountryBothStates(
            EntityEntry entry,
            string propName,
            string? currentVal,
            string entityType,
            string entityId)
        {
            if (!string.IsNullOrWhiteSpace(currentVal))
            {
                Register(ConfigurationScopeType.Country, NormalizeCountry(currentVal), entityType, entityId);
            }

            if (entry.State == EntityState.Modified)
            {
                var origVal = entry.OriginalValues[propName] as string;
                if (!string.IsNullOrWhiteSpace(origVal))
                {
                    var normOrig = NormalizeCountry(origVal);
                    if (string.IsNullOrWhiteSpace(currentVal) || !string.Equals(normOrig, NormalizeCountry(currentVal), StringComparison.Ordinal))
                    {
                        Register(ConfigurationScopeType.Country, normOrig, entityType, entityId);
                    }
                }
            }
        }

        void RegisterPolicyScopes(
            EntityEntry entry,
            Guid? clientId,
            Guid? facilityId,
            string entityType,
            string entityId)
        {
            RegisterGuidBothStates(entry, ConfigurationScopeType.Client, "ClientId", clientId, entityType, entityId);
            RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, "FacilityId", facilityId, entityType, entityId);
            if (!clientId.HasValue || (entry.State == EntityState.Modified && entry.OriginalValues["ClientId"] == null))
            {
                Register(ConfigurationScopeType.Global, GlobalScopeKey, entityType, entityId);
            }
        }

        foreach (var entry in changeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            switch (entry.Entity)
            {
                case ConfigurationScopeEpoch:
                case ConfigurationInvalidationEvent:
                    continue;

                case CountryCompliancePolicy policy:
                    RegisterCountryBothStates(entry, nameof(CountryCompliancePolicy.CountryCode), policy.CountryCode, nameof(CountryCompliancePolicy), policy.Id.ToString("D"));
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(CountryCompliancePolicy), policy.Id.ToString("D"));
                    break;

                case LegalEntity legalEntity:
                    Register(ConfigurationScopeType.LegalEntity, legalEntity.Id.ToString("D"), nameof(LegalEntity), legalEntity.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(LegalEntity.CountryCode), legalEntity.CountryCode, nameof(LegalEntity), legalEntity.Id.ToString("D"));
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(LegalEntity), legalEntity.Id.ToString("D"));
                    break;

                case Domain.Entities.Billing.TaxJurisdiction taxJurisdiction:
                    RegisterCountryBothStates(entry, nameof(Domain.Entities.Billing.TaxJurisdiction.CountryCode), taxJurisdiction.CountryCode, nameof(Domain.Entities.Billing.TaxJurisdiction), taxJurisdiction.Id.ToString("D"));
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(Domain.Entities.Billing.TaxJurisdiction), taxJurisdiction.Id.ToString("D"));
                    break;

                case Domain.Entities.Billing.TaxRateRule taxRateRule:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.LegalEntity, nameof(Domain.Entities.Billing.TaxRateRule.LegalEntityId), taxRateRule.LegalEntityId, nameof(Domain.Entities.Billing.TaxRateRule), taxRateRule.Id.ToString("D"));
                    var ruleCountry = taxRateRule.TaxJurisdiction?.CountryCode ?? entry.Context.Set<Domain.Entities.Billing.TaxJurisdiction>()
                        .IgnoreQueryFilters().AsNoTracking()
                        .Where(j => j.Id == taxRateRule.TaxJurisdictionId)
                        .Select(j => j.CountryCode)
                        .FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(ruleCountry))
                    {
                        Register(ConfigurationScopeType.Country, NormalizeCountry(ruleCountry), nameof(Domain.Entities.Billing.TaxRateRule), taxRateRule.Id.ToString("D"));
                    }
                    if (entry.State == EntityState.Modified &&
                        entry.OriginalValues[nameof(Domain.Entities.Billing.TaxRateRule.TaxJurisdictionId)] is Guid origJurId &&
                        origJurId != Guid.Empty &&
                        origJurId != taxRateRule.TaxJurisdictionId)
                    {
                        var origRuleCountry = entry.Context.Set<Domain.Entities.Billing.TaxJurisdiction>()
                            .IgnoreQueryFilters().AsNoTracking()
                            .Where(j => j.Id == origJurId)
                            .Select(j => j.CountryCode)
                            .FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(origRuleCountry))
                        {
                            Register(ConfigurationScopeType.Country, NormalizeCountry(origRuleCountry), nameof(Domain.Entities.Billing.TaxRateRule), taxRateRule.Id.ToString("D"));
                        }
                    }
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(Domain.Entities.Billing.TaxRateRule), taxRateRule.Id.ToString("D"));
                    break;

                case Domain.Entities.Billing.ClientTaxProfile clientTaxProfile:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(Domain.Entities.Billing.ClientTaxProfile.ClientId), clientTaxProfile.ClientId, nameof(Domain.Entities.Billing.ClientTaxProfile), clientTaxProfile.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(Domain.Entities.Billing.ClientTaxProfile.CountryCode), clientTaxProfile.CountryCode, nameof(Domain.Entities.Billing.ClientTaxProfile), clientTaxProfile.Id.ToString("D"));
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(Domain.Entities.Billing.ClientTaxProfile), clientTaxProfile.Id.ToString("D"));
                    break;

                case FxRateRecord fxRate:
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(FxRateRecord), fxRate.Id.ToString("D"));
                    break;

                case CurrencyMaster currency:
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(CurrencyMaster), currency.CurrencyCode);
                    break;

                case UomDefinition uomDef:
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(UomDefinition), uomDef.UomCode);
                    break;

                case UomConversion uomConv:
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(UomConversion), $"{uomConv.FromUomCode}->{uomConv.ToUomCode}");
                    break;

                case Domain.Entities.Catalog.Item item:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(Domain.Entities.Catalog.Item.ClientId), item.ClientId, nameof(Domain.Entities.Catalog.Item), item.Id.ToString("D"));
                    break;

                case Domain.Entities.Catalog.ItemBarcode itemBarcode:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(Domain.Entities.Catalog.ItemBarcode.ClientId), itemBarcode.ClientId, nameof(Domain.Entities.Catalog.ItemBarcode), itemBarcode.Id.ToString("D"));
                    break;

                case Domain.Entities.Catalog.PackagingUnit pkgUnit:
                    if (pkgUnit.Item != null)
                    {
                        Register(ConfigurationScopeType.Client, pkgUnit.Item.ClientId.ToString("D"), nameof(Domain.Entities.Catalog.PackagingUnit), pkgUnit.Id.ToString("D"));
                    }
                    else
                    {
                        var itemClientId = entry.Context.Set<Domain.Entities.Catalog.Item>().IgnoreQueryFilters().AsNoTracking()
                            .Where(i => i.Id == pkgUnit.ItemId).Select(i => (Guid?)i.ClientId).FirstOrDefault();
                        if (itemClientId.HasValue)
                        {
                            Register(ConfigurationScopeType.Client, itemClientId.Value.ToString("D"), nameof(Domain.Entities.Catalog.PackagingUnit), pkgUnit.Id.ToString("D"));
                        }
                    }
                    break;

                case Domain.Entities.Catalog.ItemCategoryMapping catMap:
                    if (catMap.Item != null)
                    {
                        Register(ConfigurationScopeType.Client, catMap.Item.ClientId.ToString("D"), nameof(Domain.Entities.Catalog.ItemCategoryMapping), catMap.Id.ToString());
                    }
                    else
                    {
                        var mapClientId = entry.Context.Set<Domain.Entities.Catalog.Item>().IgnoreQueryFilters().AsNoTracking()
                            .Where(i => i.Id == catMap.ItemId).Select(i => (Guid?)i.ClientId).FirstOrDefault();
                        if (mapClientId.HasValue)
                        {
                            Register(ConfigurationScopeType.Client, mapClientId.Value.ToString("D"), nameof(Domain.Entities.Catalog.ItemCategoryMapping), catMap.Id.ToString());
                        }
                    }
                    break;

                case Domain.Entities.Catalog.ItemCategory itemCat:
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(Domain.Entities.Catalog.ItemCategory), itemCat.Id.ToString());
                    break;

                case CountryProfile countryProfile:
                    RegisterCountryBothStates(entry, nameof(CountryProfile.CountryCode), countryProfile.CountryCode, nameof(CountryProfile), countryProfile.CountryCode);
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(CountryProfile), countryProfile.CountryCode);
                    break;

                case CountryNormalizationAlias alias:
                    RegisterCountryBothStates(entry, nameof(CountryNormalizationAlias.CountryCode), alias.CountryCode, nameof(CountryNormalizationAlias), alias.AliasKey);
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(CountryNormalizationAlias), alias.AliasKey);
                    break;

                case FacilityCalendar facCal:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(FacilityCalendar.FacilityId), facCal.FacilityId, nameof(FacilityCalendar), facCal.Id.ToString("D"));
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(FacilityCalendar), facCal.Id.ToString("D"));
                    break;

                case HolidayCalendar holiday:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(HolidayCalendar.FacilityId), holiday.FacilityId, nameof(HolidayCalendar), holiday.Id.ToString("D"));
                    // When HolidayScope or CountryCode changes (or is National/Regional), ensure both original and destination Country scopes invalidate
                    var origHolidayFac = entry.State == EntityState.Modified
                        ? entry.OriginalValues[nameof(HolidayCalendar.FacilityId)] as Guid?
                        : null;
                    bool wasCountryScoped = entry.State == EntityState.Modified && (!origHolidayFac.HasValue || origHolidayFac.Value == Guid.Empty);
                    if (!holiday.FacilityId.HasValue || holiday.FacilityId.Value == Guid.Empty || wasCountryScoped)
                    {
                        RegisterCountryBothStates(entry, nameof(HolidayCalendar.CountryCode), holiday.CountryCode, nameof(HolidayCalendar), holiday.Id.ToString("D"));
                    }
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(HolidayCalendar), holiday.Id.ToString("D"));
                    break;

                case Facility facility:
                    Register(ConfigurationScopeType.Facility, facility.Id.ToString("D"), nameof(Facility), facility.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(Facility.CountryCode), facility.CountryCode, nameof(Facility), facility.Id.ToString("D"));
                    Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(Facility), facility.Id.ToString("D"));
                    break;

                case ClientFacilityAccess access:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(ClientFacilityAccess.ClientId), access.ClientId, nameof(ClientFacilityAccess), access.Id.ToString("D"));
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(ClientFacilityAccess.FacilityId), access.FacilityId, nameof(ClientFacilityAccess), access.Id.ToString("D"));
                    break;

                case Client client:
                    // Handle Added, Modified, and Deleted/Soft-Deleted Client configuration lifecycle uniformly
                    Register(ConfigurationScopeType.Client, client.Id.ToString("D"), nameof(Client), client.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(Client.BillingCountryCode), client.BillingCountryCode, nameof(Client), client.Id.ToString("D"));
                    break;

                case ClientContact contact:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(ClientContact.ClientId), contact.ClientId, nameof(ClientContact), contact.Id.ToString("D"));
                    break;

                case ClientOperationalPreference pref:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(ClientOperationalPreference.ClientId), pref.ClientId, nameof(ClientOperationalPreference), pref.Id.ToString("D"));
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(ClientOperationalPreference.FacilityId), pref.FacilityId, nameof(ClientOperationalPreference), pref.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Outbound.AllocationPolicy allocationPolicy:
                    RegisterPolicyScopes(entry, allocationPolicy.ClientId, allocationPolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Outbound.AllocationPolicy), allocationPolicy.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Inventory.PutawayStrategyRule putawayRule:
                    RegisterPolicyScopes(entry, putawayRule.ClientId, putawayRule.FacilityId, nameof(Warehouse3PL.Domain.Entities.Inventory.PutawayStrategyRule), putawayRule.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Outbound.PickingPolicy pickingPolicy:
                    RegisterPolicyScopes(entry, pickingPolicy.ClientId, pickingPolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Outbound.PickingPolicy), pickingPolicy.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Analytics.SlottingPolicy slottingPolicy:
                    RegisterPolicyScopes(entry, slottingPolicy.ClientId, slottingPolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Analytics.SlottingPolicy), slottingPolicy.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Analytics.ProductAffinityPolicy affinityPolicy:
                    RegisterPolicyScopes(entry, affinityPolicy.ClientId, affinityPolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Analytics.ProductAffinityPolicy), affinityPolicy.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Outbound.WavePolicy wavePolicy:
                    RegisterPolicyScopes(entry, wavePolicy.ClientId, wavePolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Outbound.WavePolicy), wavePolicy.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Inventory.ReplenishmentPolicy replenishmentPolicy:
                    RegisterPolicyScopes(entry, replenishmentPolicy.ClientId, replenishmentPolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Inventory.ReplenishmentPolicy), replenishmentPolicy.Id.ToString("D"));
                    break;
                case Warehouse3PL.Domain.Entities.Inventory.CycleCountPolicy cycleCountPolicy:
                    RegisterPolicyScopes(entry, cycleCountPolicy.ClientId, cycleCountPolicy.FacilityId, nameof(Warehouse3PL.Domain.Entities.Inventory.CycleCountPolicy), cycleCountPolicy.Id.ToString("D"));
                    break;

                case Customer customer:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(Customer.ClientId), customer.ClientId, nameof(Customer), customer.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(Customer.DefaultCountryCode), customer.DefaultCountryCode, nameof(Customer), customer.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(Customer.BillingCountryCode), customer.BillingCountryCode, nameof(Customer), customer.Id.ToString("D"));
                    break;

                case CustomerAddress customerAddress:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(CustomerAddress.ClientId), customerAddress.ClientId, nameof(CustomerAddress), customerAddress.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(CustomerAddress.CountryCode), customerAddress.CountryCode, nameof(CustomerAddress), customerAddress.Id.ToString("D"));
                    break;

                case Supplier supplier:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(Supplier.ClientId), supplier.ClientId, nameof(Supplier), supplier.Id.ToString("D"));
                    RegisterCountryBothStates(entry, nameof(Supplier.Country), supplier.Country, nameof(Supplier), supplier.Id.ToString("D"));
                    break;

                case SupplierContact supplierContact:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(SupplierContact.ClientId), supplierContact.ClientId, nameof(SupplierContact), supplierContact.Id.ToString("D"));
                    break;

                case WarehouseZone zone:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(WarehouseZone.FacilityId), zone.FacilityId, nameof(WarehouseZone), zone.Id.ToString("D"));
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(WarehouseZone.DedicatedClientId), zone.DedicatedClientId, nameof(WarehouseZone), zone.Id.ToString("D"));
                    break;

                case Location location:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(Location.FacilityId), location.FacilityId, nameof(Location), location.Id.ToString("D"));
                    break;

                case LocationHierarchyRule rule:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(LocationHierarchyRule.FacilityId), rule.FacilityId, nameof(LocationHierarchyRule), rule.Id.ToString("D"));
                    if (!rule.FacilityId.HasValue || (entry.State == EntityState.Modified && entry.OriginalValues[nameof(LocationHierarchyRule.FacilityId)] == null))
                    {
                        Register(ConfigurationScopeType.Global, GlobalScopeKey, nameof(LocationHierarchyRule), rule.Id.ToString("D"));
                    }
                    break;

                case LocationStorageProfile storageProfile:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(LocationStorageProfile.FacilityId), storageProfile.FacilityId, nameof(LocationStorageProfile), storageProfile.LocationId.ToString("D"));
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(LocationStorageProfile.DedicatedClientId), storageProfile.DedicatedClientId, nameof(LocationStorageProfile), storageProfile.LocationId.ToString("D"));
                    break;

                case LocationOperationalProfile opProfile:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(LocationOperationalProfile.FacilityId), opProfile.FacilityId, nameof(LocationOperationalProfile), opProfile.LocationId.ToString("D"));
                    break;

                case DockDoor dockDoor:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(DockDoor.FacilityId), dockDoor.FacilityId, nameof(DockDoor), dockDoor.Id.ToString("D"));
                    break;

                case WarehouseEquipment equipment:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(WarehouseEquipment.FacilityId), equipment.FacilityId, nameof(WarehouseEquipment), equipment.Id.ToString("D"));
                    break;

                case LocationEquipmentRequirement equipReq:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(LocationEquipmentRequirement.FacilityId), equipReq.FacilityId, nameof(LocationEquipmentRequirement), equipReq.Id.ToString("D"));
                    break;

                case PackagingMaterial packaging:
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Facility, nameof(PackagingMaterial.FacilityId), packaging.FacilityId, nameof(PackagingMaterial), packaging.Id.ToString("D"));
                    RegisterGuidBothStates(entry, ConfigurationScopeType.Client, nameof(PackagingMaterial.ClientId), packaging.ClientId, nameof(PackagingMaterial), packaging.Id.ToString("D"));
                    break;
            }
        }

        // Strict deterministic sort order avoids multi-scope lock inversion deadlocks on concurrent writes.
        return map.Values
            .OrderBy(v => (int)v.ScopeType)
            .ThenBy(v => v.ScopeKey, StringComparer.Ordinal)
            .ToList();
    }

    private static string NormalizeCountry(string raw)
    {
        var c = raw.Trim().ToUpperInvariant();
        return c switch
        {
            "USA" => "US",
            "NPL" => "NP",
            _ => c.Length >= 2 ? c : GlobalScopeKey
        };
    }
}
