using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.CrossDock;
using Warehouse3PL.Domain.Entities.Dock;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;

namespace Warehouse3PL.Infrastructure.Persistence;

public class ApplicationDbContext : DbContext, IApplicationDbContext
{
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly AuditableEntityInterceptor _auditableEntityInterceptor;
    private IDbContextTransaction? _currentTransaction;
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryShipmentLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryPackageLocks = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryPackIdempotencyLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryBillingLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryComplianceLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryLegalEntityLocks = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryFxRateLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryFacilityCalendarLocks = new();
    private static readonly SemaphoreSlim InMemoryGlobalHierarchyLock = new(1, 1);
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryFacilityHierarchyLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryZoneLifecycleLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryLocationLifecycleLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryClientLifecycleLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryDriverProfileLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryVehicleFleetLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryIntegrationConnectionLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryOutboxEventLocks = new();
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryItemLifecycleLocks = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryTenantIdentifierLocks = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryClientFacilityAccessLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemoryScopeEpochLocks = new(StringComparer.Ordinal);
    private bool _isInsideConfigurationOutboxSave;
    private bool? _hasMdm15Schema;

    /// <summary>
    /// Optional deterministic test synchronization hook invoked after observing a location's
    /// zone membership and before acquiring its ZONE_LIFECYCLE lock (MDM21-F03-R01 testing only).
    /// </summary>
    public static Func<Guid, Task>? OnZoneMembershipObservedForTesting { get; set; }

    private sealed class ZoneMembershipChangedException(Guid locationId, Guid? expectedZoneId, Guid? actualZoneId)
        : ConcurrencyException(
            "LOCATION_ZONE_MEMBERSHIP_CHANGED",
            $"Location '{locationId}' zone membership changed concurrently from '{expectedZoneId?.ToString() ?? "NULL"}' to '{actualZoneId?.ToString() ?? "NULL"}'; retrying transaction with refreshed lock scope.");

    public ApplicationDbContext(
        DbContextOptions<ApplicationDbContext> options,
        ITenantProvider tenantProvider,
        ICurrentUserContext currentUser,
        AuditableEntityInterceptor auditableEntityInterceptor)
        : base(options)
    {
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _auditableEntityInterceptor = auditableEntityInterceptor;
    }

    public Guid? CurrentTenantId => _tenantProvider.TenantId;
    public bool BypassTenantFilter => _tenantProvider.BypassTenantFilter || _currentUser.IsStaff;
    public bool IsRelationalDatabase => Database.IsRelational();
    public bool HasActiveTransaction => Database.CurrentTransaction != null || _currentTransaction != null;
    public bool AllowExplicitAuditTimestamps { get; set; } = false;
    internal bool IsInsideNormalizationBackfill { get; set; } = false;
    private bool _isInsideCountryLifecycleReconciliation = false;
    internal bool IsPrivilegedAnalyticsMaintenance => _currentUser.IsAuthenticated && _currentUser.IsSuperAdmin;
    private void EnforceJournalImmutability()
    {
        ChangeTracker.DetectChanges();
        if(ChangeTracker.Entries<AnalyticsIngestionJournal>().Any(x=>x.State==EntityState.Modified||x.State==EntityState.Deleted))
            throw new InvalidOperationException("Analytics ingestion journal entries are immutable.");
        if (ChangeTracker.Entries<SecretAccessAuditLog>().Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Secret access audit log entries are append-only and immutable.");
        if (ChangeTracker.Entries<IntegrationOutboxAuditLog>().Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Integration outbox audit log entries are append-only and immutable.");
        if (ChangeTracker.Entries<IntegrationOutboxReplayLedger>().Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Integration outbox replay ledger entries are append-only and immutable.");
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceJournalImmutability();
        NormalizeWarehouseMasterEntities();
        NormalizeCatalogAndInventoryEntities();
        NormalizePolicyEntities();
        if (_isInsideConfigurationOutboxSave || _isInsideCountryLifecycleReconciliation)
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        _isInsideCountryLifecycleReconciliation = true;
        try
        {
            ReconcileCountryNormalizationLifecycleSync();
        }
        finally
        {
            _isInsideCountryLifecycleReconciliation = false;
        }

        var pendingScopes = ConfigurationScopeMapper.ExtractImpactedScopes(ChangeTracker);
        if (pendingScopes.Count == 0)
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        if (!Database.IsRelational())
        {
            return SaveWithInMemoryScopeEpochsSync(pendingScopes, acceptAllChangesOnSuccess);
        }

        return SaveWithRelationalScopeEpochsSync(pendingScopes, acceptAllChangesOnSuccess);
    }

    private void NormalizeCatalogAndInventoryEntities()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Added && entry.State != EntityState.Modified)
            {
                continue;
            }

            switch (entry.Entity)
            {
                case Domain.Entities.Catalog.Item item:
                    if (!string.IsNullOrWhiteSpace(item.Sku))
                        item.NormalizedSku = Domain.Entities.Catalog.Item.NormalizeCode(item.Sku);
                    break;
                case Domain.Entities.Catalog.ItemBarcode barcode:
                    if (!string.IsNullOrWhiteSpace(barcode.BarcodeValue))
                        barcode.NormalizedBarcodeValue = Domain.Entities.Catalog.ItemBarcode.NormalizeValue(barcode.BarcodeValue);
                    if (barcode.ClientId == Guid.Empty)
                    {
                        var clientId = barcode.Item?.ClientId
                            ?? Items.Local.FirstOrDefault(i => i.Id == barcode.ItemId)?.ClientId
                            ?? Items.IgnoreQueryFilters().AsNoTracking().Where(i => i.Id == barcode.ItemId).Select(i => i.ClientId).FirstOrDefault();
                        if (clientId != Guid.Empty)
                            barcode.ClientId = clientId;
                    }
                    break;
                case Domain.Entities.Catalog.PackagingUnit pkg:
                    pkg.NormalizedBarcode = Domain.Entities.Catalog.PackagingUnit.NormalizeBarcodeValue(pkg.Barcode);
                    if (pkg.ClientId == Guid.Empty)
                    {
                        var clientId = pkg.Item?.ClientId
                            ?? Items.Local.FirstOrDefault(i => i.Id == pkg.ItemId)?.ClientId
                            ?? Items.IgnoreQueryFilters().AsNoTracking().Where(i => i.Id == pkg.ItemId).Select(i => i.ClientId).FirstOrDefault();
                        if (clientId != Guid.Empty)
                            pkg.ClientId = clientId;
                    }
                    break;
                case Domain.Entities.Catalog.ItemCategory cat:
                    if (string.IsNullOrWhiteSpace(cat.CategoryCode))
                        cat.CategoryCode = $"CAT-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
                    cat.NormalizedCategoryCode = Domain.Entities.Catalog.ItemCategory.NormalizeCode(cat.CategoryCode);
                    if (!string.IsNullOrWhiteSpace(cat.CategoryName))
                        cat.NormalizedCategoryName = Domain.Entities.Catalog.ItemCategory.NormalizeCode(cat.CategoryName);
                    break;
                case Domain.Entities.Inventory.InventoryLot lot:
                    if (!string.IsNullOrWhiteSpace(lot.LotNumber))
                        lot.NormalizedLotNumber = Domain.Entities.Inventory.InventoryLot.NormalizeCode(lot.LotNumber);
                    break;
                case Domain.Entities.Inventory.InventorySerial serial:
                    if (!string.IsNullOrWhiteSpace(serial.SerialNumber))
                        serial.NormalizedSerialNumber = Domain.Entities.Inventory.InventorySerial.NormalizeCode(serial.SerialNumber);
                    break;
            }
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceJournalImmutability();
        NormalizeWarehouseMasterEntities();
        NormalizeCatalogAndInventoryEntities();
        NormalizePolicyEntities();
        if (_isInsideConfigurationOutboxSave || _isInsideCountryLifecycleReconciliation)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        _isInsideCountryLifecycleReconciliation = true;
        try
        {
            await ReconcileCountryNormalizationLifecycleAsync(cancellationToken);
        }
        finally
        {
            _isInsideCountryLifecycleReconciliation = false;
        }

        var pendingScopes = ConfigurationScopeMapper.ExtractImpactedScopes(ChangeTracker);
        if (pendingScopes.Count == 0)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        if (!Database.IsRelational())
        {
            return await SaveWithInMemoryScopeEpochsAsync(pendingScopes, acceptAllChangesOnSuccess, cancellationToken);
        }

        return await SaveWithRelationalScopeEpochsAsync(pendingScopes, acceptAllChangesOnSuccess, cancellationToken);
    }

    private static bool IsCountryLifecycleTarget(object entity) =>
        entity is Facility or Customer or Supplier or ShippingAddress or ReturnShipment
            or CarrierContractualSlaPolicy or CarrierSlaComplianceRecord;

    private sealed record RuntimeCatalogContext(
        Dictionary<string, CountryProfile> ProfilesByCode,
        HashSet<string> VerifiedCatalogKeys,
        Dictionary<string, HashSet<string>> DivisionCountriesByToken,
        Dictionary<string, string> TimeZoneCountries);

    private void ReconcileCountryNormalizationLifecycleSync()
    {
        var targets = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && IsCountryLifecycleTarget(e.Entity))
            .ToList();
        if (targets.Count == 0) return;

        var dbProfiles = CountryProfiles.AsNoTracking().Where(c => c.IsActive).ToList();
        var dbAliases = CountryNormalizationAliases.AsNoTracking().Where(a => a.IsActive).ToList();
        var dbDivisions = AdministrativeDivisions.AsNoTracking().Where(d => d.IsActive).ToList();
        var dbTimeZones = TimeZoneProfiles.AsNoTracking().Where(t => t.IsActive && t.CountryCode != null).ToList();

        var ctx = BuildRuntimeCatalogContext(dbProfiles, dbAliases, dbDivisions, dbTimeZones);

        var targetIds = targets.Select(t => ((BaseEntity<Guid>)t.Entity).Id).Distinct().ToList();
        var existingAudits = CountryNormalizationAudits
            .Where(a => targetIds.Contains(a.EntityId))
            .ToList();

        var orderIds = targets
            .Select(t => t.Entity)
            .OfType<ShippingAddress>()
            .Select(sa => sa.OutboundOrderId)
            .Distinct()
            .ToList();
        var orderScopes = new Dictionary<Guid, (Guid FacilityId, Guid ClientId)>();
        foreach (var localOrd in OutboundOrders.Local)
        {
            orderScopes[localOrd.Id] = (localOrd.FacilityId, localOrd.ClientId);
        }
        var missingOrderIds = orderIds.Where(id => !orderScopes.ContainsKey(id)).ToList();
        if (missingOrderIds.Count > 0)
        {
            foreach (var o in OutboundOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => missingOrderIds.Contains(o.Id))
                .Select(o => new { o.Id, o.FacilityId, o.ClientId })
                .ToList())
            {
                orderScopes[o.Id] = (o.FacilityId, o.ClientId);
            }
        }

        ReconcileCountryEntries(targets, ctx, existingAudits, orderScopes);
    }

    private async Task ReconcileCountryNormalizationLifecycleAsync(CancellationToken cancellationToken)
    {
        var targets = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && IsCountryLifecycleTarget(e.Entity))
            .ToList();
        if (targets.Count == 0) return;

        var dbProfiles = await CountryProfiles.AsNoTracking().Where(c => c.IsActive).ToListAsync(cancellationToken);
        var dbAliases = await CountryNormalizationAliases.AsNoTracking().Where(a => a.IsActive).ToListAsync(cancellationToken);
        var dbDivisions = await AdministrativeDivisions.AsNoTracking().Where(d => d.IsActive).ToListAsync(cancellationToken);
        var dbTimeZones = await TimeZoneProfiles.AsNoTracking().Where(t => t.IsActive && t.CountryCode != null).ToListAsync(cancellationToken);

        var ctx = BuildRuntimeCatalogContext(dbProfiles, dbAliases, dbDivisions, dbTimeZones);

        var targetIds = targets.Select(t => ((BaseEntity<Guid>)t.Entity).Id).Distinct().ToList();
        var existingAudits = await CountryNormalizationAudits
            .Where(a => targetIds.Contains(a.EntityId))
            .ToListAsync(cancellationToken);

        var orderIds = targets
            .Select(t => t.Entity)
            .OfType<ShippingAddress>()
            .Select(sa => sa.OutboundOrderId)
            .Distinct()
            .ToList();
        var orderScopes = new Dictionary<Guid, (Guid FacilityId, Guid ClientId)>();
        foreach (var localOrd in OutboundOrders.Local)
        {
            orderScopes[localOrd.Id] = (localOrd.FacilityId, localOrd.ClientId);
        }
        var missingOrderIds = orderIds.Where(id => !orderScopes.ContainsKey(id)).ToList();
        if (missingOrderIds.Count > 0)
        {
            var dbOrders = await OutboundOrders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => missingOrderIds.Contains(o.Id))
                .Select(o => new { o.Id, o.FacilityId, o.ClientId })
                .ToListAsync(cancellationToken);
            foreach (var o in dbOrders)
            {
                orderScopes[o.Id] = (o.FacilityId, o.ClientId);
            }
        }

        ReconcileCountryEntries(targets, ctx, existingAudits, orderScopes);
    }

    private RuntimeCatalogContext BuildRuntimeCatalogContext(
        List<CountryProfile> dbProfiles,
        List<CountryNormalizationAlias> dbAliases,
        List<AdministrativeDivision> dbDivisions,
        List<TimeZoneProfile> dbTimeZones)
    {
        var profilesByCode = new Dictionary<string, CountryProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in dbProfiles)
        {
            if (p.IsActive && !string.IsNullOrWhiteSpace(p.CountryCode))
            {
                profilesByCode[p.CountryCode.Trim().ToUpperInvariant()] = p;
            }
        }
        foreach (var localCp in ChangeTracker.Entries<CountryProfile>().Where(e => e.State != EntityState.Deleted))
        {
            var code = localCp.Entity.CountryCode.Trim().ToUpperInvariant();
            if (localCp.Entity.IsActive) profilesByCode[code] = localCp.Entity;
            else profilesByCode.Remove(code);
        }

        var mergedAliases = dbAliases.ToList();
        foreach (var localAl in ChangeTracker.Entries<CountryNormalizationAlias>().Where(e => e.State != EntityState.Deleted))
        {
            if (localAl.Entity.IsActive) mergedAliases.Add(localAl.Entity);
        }

        var verifiedKeys = CountryDiagnosticSanitizer.BuildVerifiedCatalogKeySet(profilesByCode.Values, mergedAliases);

        var divMap = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        void AddDivToken(string? token, string cc)
        {
            var norm = CountryNormalizationAlias.NormalizeLookupKey(token);
            if (string.IsNullOrWhiteSpace(norm)) return;
            if (!divMap.TryGetValue(norm, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                divMap[norm] = set;
            }
            set.Add(cc);
        }
        foreach (var div in dbDivisions)
        {
            var cc = div.CountryCode.Trim().ToUpperInvariant();
            if (!profilesByCode.ContainsKey(cc)) continue;
            AddDivToken(div.Code, cc);
            AddDivToken(div.IsoCode, cc);
            AddDivToken(div.Name, cc);
        }

        var tzMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tz in dbTimeZones)
        {
            if (!string.IsNullOrWhiteSpace(tz.CountryCode))
            {
                var cc = tz.CountryCode.Trim().ToUpperInvariant();
                if (profilesByCode.ContainsKey(cc))
                {
                    tzMap[tz.TimeZoneId.Trim()] = cc;
                }
            }
        }

        return new RuntimeCatalogContext(profilesByCode, verifiedKeys, divMap, tzMap);
    }

    private static bool TryCanonicalizeStrictIso2(string? raw, Dictionary<string, CountryProfile> profilesByCode, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw) || profilesByCode.Count == 0)
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length != 2 || !trimmed.All(char.IsAsciiLetter))
        {
            return false;
        }

        var upper = trimmed.ToUpperInvariant();
        if (!profilesByCode.ContainsKey(upper))
        {
            return false;
        }

        canonical = upper;
        return true;
    }

    private static bool IsExactCanonicalIso2(string? raw, Dictionary<string, CountryProfile> profilesByCode)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length != 2 || profilesByCode.Count == 0)
        {
            return false;
        }

        return raw.All(char.IsAsciiLetterUpper) && profilesByCode.ContainsKey(raw);
    }

    private static string? CheckGeographicContradiction(
        string canonicalCode,
        string? state,
        string? postalCode,
        string? timeZoneId,
        bool checkTimeZone,
        RuntimeCatalogContext ctx)
    {
        if (checkTimeZone && !string.IsNullOrWhiteSpace(timeZoneId) &&
            ctx.TimeZoneCountries.TryGetValue(timeZoneId.Trim(), out var tzCountry) &&
            !string.Equals(tzCountry, canonicalCode, StringComparison.OrdinalIgnoreCase))
        {
            return $"Conflicting timezone evidence: configured timezone maps to '{tzCountry}' while country indicates '{canonicalCode}'.";
        }

        var divKey = CountryNormalizationAlias.NormalizeLookupKey(state);
        if (!string.IsNullOrWhiteSpace(divKey) &&
            ctx.DivisionCountriesByToken.TryGetValue(divKey, out var divCountries) &&
            divCountries.Count == 1)
        {
            var divCountry = divCountries.First();
            if (!string.Equals(divCountry, canonicalCode, StringComparison.OrdinalIgnoreCase))
            {
                var claimedPostalValid = ctx.ProfilesByCode.TryGetValue(canonicalCode, out var claimedProf) &&
                                         MatchesProfilePostal(claimedProf, postalCode);
                var divPostalValid = ctx.ProfilesByCode.TryGetValue(divCountry, out var divProf) &&
                                     MatchesProfilePostal(divProf, postalCode);
                if (!claimedPostalValid || divPostalValid)
                {
                    return $"Conflicting geographic evidence: subdivision matches '{divCountry}' while country indicates '{canonicalCode}'.";
                }
            }
        }

        return null;
    }

    private static bool MatchesProfilePostal(CountryProfile profile, string? postalCode)
    {
        if (string.IsNullOrWhiteSpace(postalCode)) return false;
        var p = postalCode.Trim();
        try
        {
            if (!string.IsNullOrWhiteSpace(profile.PostalCodeRegex) &&
                System.Text.RegularExpressions.Regex.IsMatch(p, profile.PostalCodeRegex, System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(profile.LegacyPostalCodeRegex) &&
                System.Text.RegularExpressions.Regex.IsMatch(p, profile.LegacyPostalCodeRegex, System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            {
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private void ReconcileCountryEntries(
        IReadOnlyList<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry> targets,
        RuntimeCatalogContext ctx,
        List<CountryNormalizationAudit> existingAudits,
        Dictionary<Guid, (Guid FacilityId, Guid ClientId)> orderScopes)
    {
        var auditByKey = new Dictionary<(string EntityType, Guid EntityId, string FieldName), CountryNormalizationAudit>();
        foreach (var a in existingAudits)
        {
            auditByKey[(a.EntityType, a.EntityId, a.FieldName)] = a;
        }
        foreach (var localAudit in CountryNormalizationAudits.Local)
        {
            var localEntry = Entry(localAudit);
            if (localEntry.State != EntityState.Deleted)
            {
                auditByKey[(localAudit.EntityType, localAudit.EntityId, localAudit.FieldName)] = localAudit;
            }
        }

        var utcNow = DateTime.UtcNow;
        const string RuntimeBatchId = "RUNTIME-WRITE";

        foreach (var entry in targets)
        {
            var entityId = ((BaseEntity<Guid>)entry.Entity).Id;
            string entityName = entry.Entity.GetType().Name;
            bool isDeleted = entry.State == EntityState.Deleted ||
                             (entry.Entity is ISoftDeletable sd && sd.IsDeleted);

            if (isDeleted)
            {
                if (!IsInsideNormalizationBackfill)
                {
                    var staleKeys = auditByKey.Keys
                        .Where(k => k.EntityType == entityName && k.EntityId == entityId)
                        .ToList();
                    foreach (var sk in staleKeys)
                    {
                        var stale = auditByKey[sk];
                        CountryNormalizationAudits.Remove(stale);
                        auditByKey.Remove(sk);
                    }
                }
                continue;
            }

            var statusProp = entry.Property(nameof(Facility.CountryNormalizationStatus));
            var currentStatus = (CountryNormalizationStatus)(statusProp.CurrentValue ?? CountryNormalizationStatus.PendingNormalization);
            bool statusExplicitlyClaimedNormalized = currentStatus == CountryNormalizationStatus.Normalized
                && (entry.State == EntityState.Added || statusProp.IsModified);

            bool allValid = true;
            bool allHistoricalPreserved = true;
            bool anyCountryFieldModified = entry.State == EntityState.Added;
            string? firstFailureMessage = null;

            void ProcessField(
                string fieldName,
                string? rawVal,
                Action<string> setCanonicalVal,
                bool isFieldModified,
                string? stateVal,
                string? postalVal,
                string? tzVal,
                bool checkTimeZone,
                Guid? facilityId,
                Guid? clientId)
            {
                if (isFieldModified) anyCountryFieldModified = true;

                var key = (entityName, entityId, fieldName);
                auditByKey.TryGetValue(key, out var existingAudit);

                bool isPreservedHistoricalMatch = existingAudit != null &&
                    existingAudit.PreservedHistoricalValue &&
                    existingAudit.NormalizationStatus == CountryNormalizationStatus.Normalized &&
                    string.Equals((existingAudit.OriginalCountryValue ?? string.Empty).Trim(), (rawVal ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

                bool isExactCanonical = IsExactCanonicalIso2(rawVal, ctx.ProfilesByCode);
                string? canonicalCode = null;
                if (isExactCanonical)
                {
                    canonicalCode = rawVal!;
                }
                else if (!isPreservedHistoricalMatch && TryCanonicalizeStrictIso2(rawVal, ctx.ProfilesByCode, out var trimmedUpper))
                {
                    // F01: Persist exact 2-char uppercase ASCII code with no surrounding whitespace
                    setCanonicalVal(trimmedUpper);
                    canonicalCode = trimmedUpper;
                    isExactCanonical = true;
                    anyCountryFieldModified = true;
                }

                string? contradictionReason = null;
                if (isExactCanonical && canonicalCode != null)
                {
                    contradictionReason = CheckGeographicContradiction(canonicalCode, stateVal, postalVal, tzVal, checkTimeZone, ctx);
                }

                bool fieldValid = isExactCanonical && contradictionReason == null;
                if (fieldValid)
                {
                    // F01: Reconcile any existing diagnostic row atomically on runtime correction
                    if (!IsInsideNormalizationBackfill && ctx.ProfilesByCode.Count > 0 && existingAudit != null)
                    {
                        bool needsReconcile =
                            existingAudit.NormalizationStatus != CountryNormalizationStatus.Normalized ||
                            !string.Equals(existingAudit.NormalizedCountryCode, canonicalCode, StringComparison.Ordinal) ||
                            existingAudit.PreservedHistoricalValue ||
                            existingAudit.FacilityId != facilityId ||
                            existingAudit.ClientId != clientId;
                        if (needsReconcile)
                        {
                            existingAudit.NormalizedCountryCode = canonicalCode;
                            existingAudit.NormalizationStatus = CountryNormalizationStatus.Normalized;
                            existingAudit.PreservedHistoricalValue = false;
                            existingAudit.WasInferredFromParent = false;
                            existingAudit.InferenceSource = "RuntimeWriteCanonical";
                            existingAudit.Reason = CountryDiagnosticSanitizer.SanitizeReason($"Runtime write reconciled to canonical '{canonicalCode}'.");
                            existingAudit.FacilityId = facilityId;
                            existingAudit.ClientId = clientId;
                            existingAudit.CorrelationBatchId = RuntimeBatchId;
                            existingAudit.RecordedAtUtc = utcNow;
                        }
                    }
                    return;
                }

                allValid = false;
                if (!isPreservedHistoricalMatch)
                {
                    allHistoricalPreserved = false;
                }

                string diagnosticReason = contradictionReason ??
                    (string.IsNullOrWhiteSpace(rawVal)
                        ? "Blank/null country value quarantined pending normalization."
                        : "Unrecognized country token not found in active CountryProfile or CountryNormalizationAlias catalog.");

                firstFailureMessage ??= contradictionReason ??
                    $"{entityName} cannot declare CountryNormalizationStatus='Normalized' for unnormalized, blank, or unverified country value '{CountryDiagnosticSanitizer.SanitizeForDiagnostic(rawVal, ctx.VerifiedCatalogKeys) ?? "<blank>"}'.";

                // F01: Atomically create or update PendingNormalization diagnostic when active catalog exists
                if (!IsInsideNormalizationBackfill && ctx.ProfilesByCode.Count > 0 && !isPreservedHistoricalMatch)
                {
                    var sanitizedReason = CountryDiagnosticSanitizer.SanitizeReason(diagnosticReason);
                    if (existingAudit != null)
                    {
                        bool needsUpdate =
                            existingAudit.NormalizationStatus != CountryNormalizationStatus.PendingNormalization ||
                            existingAudit.NormalizedCountryCode != null ||
                            existingAudit.PreservedHistoricalValue ||
                            !string.Equals(existingAudit.Reason, sanitizedReason, StringComparison.Ordinal) ||
                            existingAudit.FacilityId != facilityId ||
                            existingAudit.ClientId != clientId;
                        if (needsUpdate)
                        {
                            // Preserve immutable initial provenance (OriginalCountryValue, InitialCorrelationBatchId, InitialRecordedAtUtc)
                            existingAudit.NormalizedCountryCode = null;
                            existingAudit.NormalizationStatus = CountryNormalizationStatus.PendingNormalization;
                            existingAudit.PreservedHistoricalValue = false;
                            existingAudit.WasInferredFromParent = false;
                            existingAudit.InferenceSource = null;
                            existingAudit.Reason = sanitizedReason;
                            existingAudit.FacilityId = facilityId;
                            existingAudit.ClientId = clientId;
                            existingAudit.CorrelationBatchId = RuntimeBatchId;
                            existingAudit.RecordedAtUtc = utcNow;
                        }
                    }
                    else
                    {
                        var newAudit = new CountryNormalizationAudit
                        {
                            Id = Guid.NewGuid(),
                            EntityType = entityName,
                            EntityId = entityId,
                            FieldName = fieldName,
                            OriginalCountryValue = CountryDiagnosticSanitizer.SanitizeForDiagnostic(rawVal, ctx.VerifiedCatalogKeys),
                            NormalizedCountryCode = null,
                            NormalizationStatus = CountryNormalizationStatus.PendingNormalization,
                            PreservedHistoricalValue = false,
                            WasInferredFromParent = false,
                            InferenceSource = null,
                            Reason = sanitizedReason,
                            FacilityId = facilityId,
                            ClientId = clientId,
                            CorrelationBatchId = RuntimeBatchId,
                            RecordedAtUtc = utcNow,
                            InitialCorrelationBatchId = RuntimeBatchId,
                            InitialRecordedAtUtc = utcNow
                        };
                        auditByKey[key] = newAudit;
                        CountryNormalizationAudits.Add(newAudit);
                    }
                }
            }

            switch (entry.Entity)
            {
                case Facility f:
                    ProcessField(nameof(Facility.CountryCode), f.CountryCode, v => f.CountryCode = v,
                        entry.Property(nameof(Facility.CountryCode)).IsModified || entry.Property(nameof(Facility.Timezone)).IsModified || entry.Property(nameof(Facility.StateOrProvince)).IsModified || entry.Property(nameof(Facility.PostalCode)).IsModified,
                        f.StateOrProvince, f.PostalCode, f.Timezone, checkTimeZone: true, facilityId: f.Id, clientId: null);
                    break;
                case Customer c:
                    ProcessField(nameof(Customer.DefaultCountryCode), c.DefaultCountryCode, v => c.DefaultCountryCode = v,
                        entry.Property(nameof(Customer.DefaultCountryCode)).IsModified || entry.Property(nameof(Customer.DefaultStateOrProvince)).IsModified || entry.Property(nameof(Customer.DefaultPostalCode)).IsModified,
                        c.DefaultStateOrProvince, c.DefaultPostalCode, null, checkTimeZone: false, facilityId: null, clientId: c.ClientId);
                    break;
                case Supplier s:
                    ProcessField(nameof(Supplier.Country), s.Country, v => s.Country = v,
                        entry.Property(nameof(Supplier.Country)).IsModified || entry.Property(nameof(Supplier.State)).IsModified || entry.Property(nameof(Supplier.PostalCode)).IsModified,
                        s.State, s.PostalCode, null, checkTimeZone: false, facilityId: null, clientId: s.ClientId);
                    break;
                case ShippingAddress sa:
                    orderScopes.TryGetValue(sa.OutboundOrderId, out var ordScope);
                    Guid? saFacId = ordScope.FacilityId != Guid.Empty ? ordScope.FacilityId : null;
                    Guid? saCliId = ordScope.ClientId != Guid.Empty ? ordScope.ClientId : null;
                    ProcessField(nameof(ShippingAddress.CountryCode), sa.CountryCode, v => sa.CountryCode = v,
                        entry.Property(nameof(ShippingAddress.CountryCode)).IsModified || entry.Property(nameof(ShippingAddress.StateOrProvince)).IsModified || entry.Property(nameof(ShippingAddress.PostalCode)).IsModified,
                        sa.StateOrProvince, sa.PostalCode, null, checkTimeZone: false, facilityId: saFacId, clientId: saCliId);
                    break;
                case ReturnShipment rs:
                    ProcessField(nameof(ReturnShipment.OriginCountry), rs.OriginCountry, v => rs.OriginCountry = v,
                        entry.Property(nameof(ReturnShipment.OriginCountry)).IsModified || entry.Property(nameof(ReturnShipment.OriginState)).IsModified || entry.Property(nameof(ReturnShipment.OriginPostalCode)).IsModified,
                        rs.OriginState, rs.OriginPostalCode, null, checkTimeZone: false, facilityId: rs.OriginFacilityId, clientId: rs.ClientId);
                    ProcessField(nameof(ReturnShipment.DestinationCountry), rs.DestinationCountry, v => rs.DestinationCountry = v,
                        entry.Property(nameof(ReturnShipment.DestinationCountry)).IsModified || entry.Property(nameof(ReturnShipment.DestinationState)).IsModified || entry.Property(nameof(ReturnShipment.DestinationPostalCode)).IsModified,
                        rs.DestinationState, rs.DestinationPostalCode, null, checkTimeZone: false, facilityId: rs.DestinationFacilityId, clientId: rs.ClientId);
                    break;
                case CarrierContractualSlaPolicy p:
                    ProcessField(nameof(CarrierContractualSlaPolicy.DestinationCountry), p.DestinationCountry, v => p.DestinationCountry = v,
                        entry.Property(nameof(CarrierContractualSlaPolicy.DestinationCountry)).IsModified || entry.Property(nameof(CarrierContractualSlaPolicy.DestinationStateOrRegion)).IsModified || entry.Property(nameof(CarrierContractualSlaPolicy.DestinationPostalCodePrefix)).IsModified,
                        p.DestinationStateOrRegion, p.DestinationPostalCodePrefix, null, checkTimeZone: false, facilityId: p.OriginFacilityId, clientId: p.ClientId);
                    break;
                case CarrierSlaComplianceRecord r:
                    ProcessField(nameof(CarrierSlaComplianceRecord.DestinationCountry), r.DestinationCountry, v => r.DestinationCountry = v,
                        entry.Property(nameof(CarrierSlaComplianceRecord.DestinationCountry)).IsModified || entry.Property(nameof(CarrierSlaComplianceRecord.DestinationStateOrRegion)).IsModified || entry.Property(nameof(CarrierSlaComplianceRecord.DestinationPostalCodePrefix)).IsModified,
                        r.DestinationStateOrRegion, r.DestinationPostalCodePrefix, null, checkTimeZone: false, facilityId: r.FacilityId, clientId: r.ClientId);
                    break;
            }

            if (allValid)
            {
                if (currentStatus != CountryNormalizationStatus.Normalized && anyCountryFieldModified)
                {
                    statusProp.CurrentValue = CountryNormalizationStatus.Normalized;
                }
                continue;
            }

            if (allHistoricalPreserved && entry.State == EntityState.Modified && !anyCountryFieldModified)
            {
                continue;
            }

            if (statusExplicitlyClaimedNormalized)
            {
                throw new ValidationException(
                    nameof(Facility.CountryNormalizationStatus),
                    firstFailureMessage ?? $"{entityName} cannot declare CountryNormalizationStatus='Normalized' for unnormalized, blank, or conflicting country evidence.");
            }

            if (currentStatus != CountryNormalizationStatus.PendingNormalization)
            {
                statusProp.CurrentValue = CountryNormalizationStatus.PendingNormalization;
            }
        }
    }

    private int SaveWithInMemoryScopeEpochsSync(
        IReadOnlyList<PendingConfigurationScopeMutation> pendingScopes,
        bool acceptAllChangesOnSuccess)
    {
        var locks = AcquireInMemoryScopeLocksSync(pendingScopes);
        try
        {
            _isInsideConfigurationOutboxSave = true;
            var utcNow = DateTime.UtcNow;

            foreach (var scope in pendingScopes)
            {
                var epoch = ConfigurationScopeEpochs.FirstOrDefault(e => e.ScopeType == scope.ScopeType && e.ScopeKey == scope.ScopeKey);
                long newEpoch;
                if (epoch == null)
                {
                    epoch = ConfigurationScopeEpoch.Create(scope.ScopeType, scope.ScopeKey, utcNow, 1);
                    ConfigurationScopeEpochs.Add(epoch);
                    newEpoch = 1;
                }
                else
                {
                    newEpoch = epoch.Increment(utcNow);
                }

                ConfigurationInvalidationEvents.Add(ConfigurationInvalidationEvent.Create(
                    scope.ScopeType, scope.ScopeKey, newEpoch, scope.EntityType, scope.EntityId, utcNow));
            }

            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        finally
        {
            _isInsideConfigurationOutboxSave = false;
            for (int i = locks.Count - 1; i >= 0; i--) locks[i].Release();
        }
    }

    private async Task<int> SaveWithInMemoryScopeEpochsAsync(
        IReadOnlyList<PendingConfigurationScopeMutation> pendingScopes,
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken)
    {
        var locks = await AcquireInMemoryScopeLocksAsync(pendingScopes, cancellationToken);
        try
        {
            _isInsideConfigurationOutboxSave = true;
            var utcNow = DateTime.UtcNow;

            foreach (var scope in pendingScopes)
            {
                var epoch = await ConfigurationScopeEpochs
                    .FirstOrDefaultAsync(e => e.ScopeType == scope.ScopeType && e.ScopeKey == scope.ScopeKey, cancellationToken);
                long newEpoch;
                if (epoch == null)
                {
                    epoch = ConfigurationScopeEpoch.Create(scope.ScopeType, scope.ScopeKey, utcNow, 1);
                    await ConfigurationScopeEpochs.AddAsync(epoch, cancellationToken);
                    newEpoch = 1;
                }
                else
                {
                    newEpoch = epoch.Increment(utcNow);
                }

                await ConfigurationInvalidationEvents.AddAsync(ConfigurationInvalidationEvent.Create(
                    scope.ScopeType, scope.ScopeKey, newEpoch, scope.EntityType, scope.EntityId, utcNow), cancellationToken);
            }

            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        finally
        {
            _isInsideConfigurationOutboxSave = false;
            for (int i = locks.Count - 1; i >= 0; i--) locks[i].Release();
        }
    }

    private int SaveWithRelationalScopeEpochsSync(
        IReadOnlyList<PendingConfigurationScopeMutation> pendingScopes,
        bool acceptAllChangesOnSuccess)
    {
        if (!CheckHasMdm15SchemaSync())
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            var saved = base.SaveChanges(false);
            ApplyRelationalScopeEpochsSync(pendingScopes);
            if (acceptAllChangesOnSuccess) ChangeTracker.AcceptAllChanges();
            return saved;
        }

        return Database.CreateExecutionStrategy().Execute(() =>
        {
            using var tx = Database.BeginTransaction();
            try
            {
                var saved = base.SaveChanges(false);
                ApplyRelationalScopeEpochsSync(pendingScopes);
                tx.Commit();
                if (acceptAllChangesOnSuccess) ChangeTracker.AcceptAllChanges();
                return saved;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        });
    }

    private async Task<int> SaveWithRelationalScopeEpochsAsync(
        IReadOnlyList<PendingConfigurationScopeMutation> pendingScopes,
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken)
    {
        if (!await CheckHasMdm15SchemaAsync(cancellationToken))
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            var saved = await base.SaveChangesAsync(false, cancellationToken);
            await ApplyRelationalScopeEpochsAsync(pendingScopes, cancellationToken);
            if (acceptAllChangesOnSuccess) ChangeTracker.AcceptAllChanges();
            return saved;
        }

        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var saved = await base.SaveChangesAsync(false, cancellationToken);
                await ApplyRelationalScopeEpochsAsync(pendingScopes, cancellationToken);
                await tx.CommitAsync(cancellationToken);
                if (acceptAllChangesOnSuccess) ChangeTracker.AcceptAllChanges();
                return saved;
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private bool CheckHasMdm15SchemaSync()
    {
        if (_hasMdm15Schema == true) return true;
        var conn = Database.GetDbConnection();
        bool shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) conn.Open();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = """
                SELECT
                    CASE WHEN to_regclass('configuration_scope_epochs') IS NOT NULL THEN 1 ELSE 0 END AS has_epochs,
                    CASE WHEN to_regclass('configuration_invalidation_events') IS NOT NULL THEN 1 ELSE 0 END AS has_outbox,
                    CASE WHEN to_regclass('"__EFMigrationsHistory"') IS NOT NULL
                              AND EXISTS (SELECT 1 FROM "__EFMigrationsHistory")
                         THEN 1 ELSE 0 END AS has_history,
                    CASE WHEN to_regclass('"__EFMigrationsHistory"') IS NOT NULL
                              AND EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE migration_id >= '20261126083415')
                         THEN 1 ELSE 0 END AS has_mdm15_migration;
                """;
            using var reader = cmd.ExecuteReader();
            reader.Read();
            bool hasEpochs = reader.GetInt32(0) == 1;
            bool hasOutbox = reader.GetInt32(1) == 1;
            bool hasHistory = reader.GetInt32(2) == 1;
            bool hasMdm15Migration = reader.GetInt32(3) == 1;

            if (hasEpochs && hasOutbox)
            {
                _hasMdm15Schema = true;
                return true;
            }

            if (hasEpochs != hasOutbox || !hasHistory || hasMdm15Migration)
            {
                throw new InvalidOperationException(
                    "MDM-1.5 configuration_scope_epochs / configuration_invalidation_events schema is incomplete or missing outside a controlled pre-MDM-1.5 migration state; failing closed rather than bypassing epoch tracking.");
            }

            return false;
        }
        finally
        {
            if (shouldClose && conn.State == ConnectionState.Open) conn.Close();
        }
    }

    private async Task<bool> CheckHasMdm15SchemaAsync(CancellationToken cancellationToken)
    {
        if (_hasMdm15Schema == true) return true;
        var conn = Database.GetDbConnection();
        bool shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(cancellationToken);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = """
                SELECT
                    CASE WHEN to_regclass('configuration_scope_epochs') IS NOT NULL THEN 1 ELSE 0 END AS has_epochs,
                    CASE WHEN to_regclass('configuration_invalidation_events') IS NOT NULL THEN 1 ELSE 0 END AS has_outbox,
                    CASE WHEN to_regclass('"__EFMigrationsHistory"') IS NOT NULL
                              AND EXISTS (SELECT 1 FROM "__EFMigrationsHistory")
                         THEN 1 ELSE 0 END AS has_history,
                    CASE WHEN to_regclass('"__EFMigrationsHistory"') IS NOT NULL
                              AND EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE migration_id >= '20261126083415')
                         THEN 1 ELSE 0 END AS has_mdm15_migration;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            bool hasEpochs = reader.GetInt32(0) == 1;
            bool hasOutbox = reader.GetInt32(1) == 1;
            bool hasHistory = reader.GetInt32(2) == 1;
            bool hasMdm15Migration = reader.GetInt32(3) == 1;

            if (hasEpochs && hasOutbox)
            {
                _hasMdm15Schema = true;
                return true;
            }

            if (hasEpochs != hasOutbox || !hasHistory || hasMdm15Migration)
            {
                throw new InvalidOperationException(
                    "MDM-1.5 configuration_scope_epochs / configuration_invalidation_events schema is incomplete or missing outside a controlled pre-MDM-1.5 migration state; failing closed rather than bypassing epoch tracking.");
            }

            return false;
        }
        finally
        {
            if (shouldClose && conn.State == ConnectionState.Open) await conn.CloseAsync();
        }
    }

    private void ApplyRelationalScopeEpochsSync(IReadOnlyList<PendingConfigurationScopeMutation> pendingScopes)
    {
        var conn = Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) conn.Open();
        var dbTx = Database.CurrentTransaction?.GetDbTransaction();
        var utcNow = DateTime.UtcNow;

        foreach (var scope in pendingScopes)
        {
            long newEpoch;
            using (var epochCmd = conn.CreateCommand())
            {
                epochCmd.Transaction = dbTx;
                epochCmd.CommandText = """
                    INSERT INTO configuration_scope_epochs (epoch_id, scope_type, scope_key, current_epoch, updated_at_utc)
                    VALUES (@epochId, @scopeType, @scopeKey, 1, @updatedAtUtc)
                    ON CONFLICT (scope_type, scope_key) DO UPDATE
                    SET current_epoch = configuration_scope_epochs.current_epoch + 1,
                        updated_at_utc = EXCLUDED.updated_at_utc
                    RETURNING current_epoch;
                    """;
                AddDbParam(epochCmd, "@epochId", Guid.NewGuid());
                AddDbParam(epochCmd, "@scopeType", scope.ScopeType.ToString());
                AddDbParam(epochCmd, "@scopeKey", scope.ScopeKey);
                AddDbParam(epochCmd, "@updatedAtUtc", utcNow);
                newEpoch = Convert.ToInt64(epochCmd.ExecuteScalar());
            }

            using var evtCmd = conn.CreateCommand();
            evtCmd.Transaction = dbTx;
            evtCmd.CommandText = """
                INSERT INTO configuration_invalidation_events
                    (scope_type, scope_key, new_epoch, entity_type, entity_id, created_at_utc, dispatched_to_redis_at_utc, dispatch_attempts, last_dispatch_error)
                VALUES
                    (@scopeType, @scopeKey, @newEpoch, @entityType, @entityId, @createdAtUtc, NULL, 0, NULL);
                """;
            AddDbParam(evtCmd, "@scopeType", scope.ScopeType.ToString());
            AddDbParam(evtCmd, "@scopeKey", scope.ScopeKey);
            AddDbParam(evtCmd, "@newEpoch", newEpoch);
            AddDbParam(evtCmd, "@entityType", scope.EntityType);
            AddDbParam(evtCmd, "@entityId", scope.EntityId);
            AddDbParam(evtCmd, "@createdAtUtc", utcNow);
            evtCmd.ExecuteNonQuery();
        }
    }

    private async Task ApplyRelationalScopeEpochsAsync(
        IReadOnlyList<PendingConfigurationScopeMutation> pendingScopes,
        CancellationToken cancellationToken)
    {
        var conn = Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(cancellationToken);
        var dbTx = Database.CurrentTransaction?.GetDbTransaction();
        var utcNow = DateTime.UtcNow;

        foreach (var scope in pendingScopes)
        {
            long newEpoch;
            await using (var epochCmd = conn.CreateCommand())
            {
                epochCmd.Transaction = dbTx;
                epochCmd.CommandText = """
                    INSERT INTO configuration_scope_epochs (epoch_id, scope_type, scope_key, current_epoch, updated_at_utc)
                    VALUES (@epochId, @scopeType, @scopeKey, 1, @updatedAtUtc)
                    ON CONFLICT (scope_type, scope_key) DO UPDATE
                    SET current_epoch = configuration_scope_epochs.current_epoch + 1,
                        updated_at_utc = EXCLUDED.updated_at_utc
                    RETURNING current_epoch;
                    """;
                AddDbParam(epochCmd, "@epochId", Guid.NewGuid());
                AddDbParam(epochCmd, "@scopeType", scope.ScopeType.ToString());
                AddDbParam(epochCmd, "@scopeKey", scope.ScopeKey);
                AddDbParam(epochCmd, "@updatedAtUtc", utcNow);
                newEpoch = Convert.ToInt64(await epochCmd.ExecuteScalarAsync(cancellationToken));
            }

            await using var evtCmd = conn.CreateCommand();
            evtCmd.Transaction = dbTx;
            evtCmd.CommandText = """
                INSERT INTO configuration_invalidation_events
                    (scope_type, scope_key, new_epoch, entity_type, entity_id, created_at_utc, dispatched_to_redis_at_utc, dispatch_attempts, last_dispatch_error)
                VALUES
                    (@scopeType, @scopeKey, @newEpoch, @entityType, @entityId, @createdAtUtc, NULL, 0, NULL);
                """;
            AddDbParam(evtCmd, "@scopeType", scope.ScopeType.ToString());
            AddDbParam(evtCmd, "@scopeKey", scope.ScopeKey);
            AddDbParam(evtCmd, "@newEpoch", newEpoch);
            AddDbParam(evtCmd, "@entityType", scope.EntityType);
            AddDbParam(evtCmd, "@entityId", scope.EntityId);
            AddDbParam(evtCmd, "@createdAtUtc", utcNow);
            await evtCmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static List<SemaphoreSlim> AcquireInMemoryScopeLocksSync(IReadOnlyList<PendingConfigurationScopeMutation> scopes)
    {
        var acquired = new List<SemaphoreSlim>(scopes.Count);
        foreach (var scope in scopes)
        {
            var gate = InMemoryScopeEpochLocks.GetOrAdd($"{scope.ScopeType}:{scope.ScopeKey}", _ => new SemaphoreSlim(1, 1));
            gate.Wait();
            acquired.Add(gate);
        }
        return acquired;
    }

    private static async Task<List<SemaphoreSlim>> AcquireInMemoryScopeLocksAsync(
        IReadOnlyList<PendingConfigurationScopeMutation> scopes,
        CancellationToken cancellationToken)
    {
        var acquired = new List<SemaphoreSlim>(scopes.Count);
        try
        {
            foreach (var scope in scopes)
            {
                var gate = InMemoryScopeEpochLocks.GetOrAdd($"{scope.ScopeType}:{scope.ScopeKey}", _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(cancellationToken);
                acquired.Add(gate);
            }
            return acquired;
        }
        catch
        {
            for (int i = acquired.Count - 1; i >= 0; i--) acquired[i].Release();
            throw;
        }
    }

    private static void AddDbParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    public DbSet<Client> Clients => Set<Client>();
    public DbSet<ClientContact> ClientContacts => Set<ClientContact>();
    public DbSet<ClientOperationalPreference> ClientOperationalPreferences => Set<ClientOperationalPreference>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RoleReconciliationAuditLog> RoleReconciliationAuditLogs => Set<RoleReconciliationAuditLog>();
    public DbSet<ClientFacilityAccess> ClientFacilityAccesses => Set<ClientFacilityAccess>();
    public DbSet<Facility> Facilities => Set<Facility>();
    public DbSet<LegalEntity> LegalEntities => Set<LegalEntity>();
    public DbSet<TaxJurisdiction> TaxJurisdictions => Set<TaxJurisdiction>();
    public DbSet<TaxRateRule> TaxRateRules => Set<TaxRateRule>();
    public DbSet<ClientTaxProfile> ClientTaxProfiles => Set<ClientTaxProfile>();
    public DbSet<WarehouseZone> WarehouseZones => Set<WarehouseZone>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<LocationLock> LocationLocks => Set<LocationLock>();
    public DbSet<LocationHierarchyRule> LocationHierarchyRules => Set<LocationHierarchyRule>();
    public DbSet<LocationStorageProfile> LocationStorageProfiles => Set<LocationStorageProfile>();
    public DbSet<LocationOperationalProfile> LocationOperationalProfiles => Set<LocationOperationalProfile>();
    public DbSet<WarehouseEquipment> WarehouseEquipment => Set<WarehouseEquipment>();
    public DbSet<LocationEquipmentRequirement> LocationEquipmentRequirements => Set<LocationEquipmentRequirement>();

    public DbSet<Item> Items => Set<Item>();
    public DbSet<ItemBarcode> ItemBarcodes => Set<ItemBarcode>();
    public DbSet<PackagingUnit> PackagingUnits => Set<PackagingUnit>();
    public DbSet<ItemCategory> ItemCategories => Set<ItemCategory>();
    public DbSet<ItemCategoryMapping> ItemCategoryMappings => Set<ItemCategoryMapping>();

    public DbSet<StockOnHand> StockOnHand => Set<StockOnHand>();
    public DbSet<InventoryLot> InventoryLots => Set<InventoryLot>();
    public DbSet<InventorySerial> InventorySerials => Set<InventorySerial>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();

    public DbSet<PutawayTask> PutawayTasks => Set<PutawayTask>();
    public DbSet<PutawayStrategyRule> PutawayStrategyRules => Set<PutawayStrategyRule>();
    public DbSet<CycleCount> CycleCounts => Set<CycleCount>();
    public DbSet<CycleCountItem> CycleCountItems => Set<CycleCountItem>();
    public DbSet<InventoryAdjustment> InventoryAdjustments => Set<InventoryAdjustment>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierContact> SupplierContacts => Set<SupplierContact>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<AdvanceShippingNotice> AdvanceShippingNotices => Set<AdvanceShippingNotice>();
    public DbSet<AsnLineItem> AsnLineItems => Set<AsnLineItem>();

    public DbSet<DockDoor> DockDoors => Set<DockDoor>();
    public DbSet<DockAppointment> DockAppointments => Set<DockAppointment>();
    public DbSet<YardVisit> YardVisits => Set<YardVisit>();
    public DbSet<DockAssignment> DockAssignments => Set<DockAssignment>();

    public DbSet<ReceivingSession> ReceivingSessions => Set<ReceivingSession>();
    public DbSet<ReceiptLine> ReceiptLines => Set<ReceiptLine>();
    public DbSet<ReceivingDiscrepancy> ReceivingDiscrepancies => Set<ReceivingDiscrepancy>();

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerAddress> CustomerAddresses => Set<CustomerAddress>();
    public DbSet<OutboundOrder> OutboundOrders => Set<OutboundOrder>();
    public DbSet<OutboundOrderLine> OutboundOrderLines => Set<OutboundOrderLine>();
    public DbSet<ShippingAddress> ShippingAddresses => Set<ShippingAddress>();
    public DbSet<OrderStatusHistory> OrderStatusHistories => Set<OrderStatusHistory>();
    public DbSet<OrderImportBatch> OrderImportBatches => Set<OrderImportBatch>();
    public DbSet<OrderImportBatchRow> OrderImportBatchRows => Set<OrderImportBatchRow>();

    public DbSet<InventoryAllocation> InventoryAllocations => Set<InventoryAllocation>();
    public DbSet<AllocationShortage> AllocationShortages => Set<AllocationShortage>();
    public DbSet<AllocationPolicy> AllocationPolicies => Set<AllocationPolicy>();
    public DbSet<PickingPolicy> PickingPolicies => Set<PickingPolicy>();
    public DbSet<WavePolicy> WavePolicies => Set<WavePolicy>();
    public DbSet<ReplenishmentPolicy> ReplenishmentPolicies => Set<ReplenishmentPolicy>();
    public DbSet<ReplenishmentTask> ReplenishmentTasks => Set<ReplenishmentTask>();
    public DbSet<CycleCountPolicy> CycleCountPolicies => Set<CycleCountPolicy>();

    public DbSet<HandlingUnit> HandlingUnits => Set<HandlingUnit>();
    public DbSet<PickWave> PickWaves => Set<PickWave>();
    public DbSet<PickWaveOrder> PickWaveOrders => Set<PickWaveOrder>();
    public DbSet<PickTask> PickTasks => Set<PickTask>();
    public DbSet<PickTaskStatusHistory> PickTaskStatusHistories => Set<PickTaskStatusHistory>();
    public DbSet<PickException> PickExceptions => Set<PickException>();

    public DbSet<PackagingMaterial> PackagingMaterials => Set<PackagingMaterial>();
    public DbSet<PackingSession> PackingSessions => Set<PackingSession>();
    public DbSet<Package> Packages => Set<Package>();
    public DbSet<PackageLine> PackageLines => Set<PackageLine>();
    public DbSet<ShippingLabel> ShippingLabels => Set<ShippingLabel>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<BillOfLading> BillsOfLading => Set<BillOfLading>();
    public DbSet<ShipmentCustodyTransfer> ShipmentCustodyTransfers => Set<ShipmentCustodyTransfer>();
    public DbSet<ShipmentAuditLog> ShipmentAuditLogs => Set<ShipmentAuditLog>();
    public DbSet<CarrierOperationLog> CarrierOperationLogs => Set<CarrierOperationLog>();
    public DbSet<CarrierWebhookNonce> CarrierWebhookNonces => Set<CarrierWebhookNonce>();
    public DbSet<CarrierWebhookAuditLog> CarrierWebhookAuditLogs => Set<CarrierWebhookAuditLog>();

    // Outbound Tracking & Delivery Confirmation (Phase 4.5)
    public DbSet<ShipmentTrackingEvent> ShipmentTrackingEvents => Set<ShipmentTrackingEvent>();
    public DbSet<ProofOfDelivery> ProofOfDeliveries => Set<ProofOfDelivery>();
    public DbSet<ShipmentDeliveryException> ShipmentDeliveryExceptions => Set<ShipmentDeliveryException>();
    public DbSet<DeliveryExceptionContactLog> DeliveryExceptionContactLogs => Set<DeliveryExceptionContactLog>();
    public DbSet<ReturnAuthorization> ReturnAuthorizations => Set<ReturnAuthorization>();
    public DbSet<ReturnShipment> ReturnShipments => Set<ReturnShipment>();
    public DbSet<ReturnTrackingEvent> ReturnTrackingEvents => Set<ReturnTrackingEvent>();
    public DbSet<ReturnInboundHandoff> ReturnInboundHandoffs => Set<ReturnInboundHandoff>();
    public DbSet<ReturnReceivingSession> ReturnReceivingSessions => Set<ReturnReceivingSession>();
    public DbSet<ReturnReceivingLine> ReturnReceivingLines => Set<ReturnReceivingLine>();
    public DbSet<ReturnReceivingDiscrepancy> ReturnReceivingDiscrepancies => Set<ReturnReceivingDiscrepancy>();
    public DbSet<PublicTrackingShare> PublicTrackingShares => Set<PublicTrackingShare>();

    // Commercial Domain & Billing (Phase 5)
    public DbSet<BillingPeriod> BillingPeriods => Set<BillingPeriod>();
    public DbSet<BillableActivity> BillableActivities => Set<BillableActivity>();
    public DbSet<RateCard> RateCards => Set<RateCard>();
    public DbSet<RateCardSchedule> RateCardSchedules => Set<RateCardSchedule>();
    public DbSet<RateCardLine> RateCardLines => Set<RateCardLine>();
    public DbSet<RateCardTier> RateCardTiers => Set<RateCardTier>();
    public DbSet<DailyInventorySnapshot> DailyInventorySnapshots => Set<DailyInventorySnapshot>();
    public DbSet<DailyInventorySnapshotRecord> DailyInventorySnapshotRecords => Set<DailyInventorySnapshotRecord>();
    public DbSet<StorageBillingPolicy> StorageBillingPolicies => Set<StorageBillingPolicy>();
    public DbSet<CarrierCostRecord> CarrierCostRecords => Set<CarrierCostRecord>();
    public DbSet<CarrierAccessorialCharge> CarrierAccessorialCharges => Set<CarrierAccessorialCharge>();
    public DbSet<ClientFreightAgreement> ClientFreightAgreements => Set<ClientFreightAgreement>();
    public DbSet<CarrierRateAgreement> CarrierRateAgreements => Set<CarrierRateAgreement>();
    public DbSet<CarrierRateTier> CarrierRateTiers => Set<CarrierRateTier>();
    public DbSet<ClientAccessorialRule> ClientAccessorialRules => Set<ClientAccessorialRule>();
    public DbSet<ShipmentFreightMarginRecord> ShipmentFreightMarginRecords => Set<ShipmentFreightMarginRecord>();
    public DbSet<CarrierCostAdjustment> CarrierCostAdjustments => Set<CarrierCostAdjustment>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<InvoiceSequence> InvoiceSequences => Set<InvoiceSequence>();
    public DbSet<CreditNote> CreditNotes => Set<CreditNote>();
    public DbSet<CreditNoteLine> CreditNoteLines => Set<CreditNoteLine>();
    public DbSet<CustomerPayment> CustomerPayments => Set<CustomerPayment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<InvoiceDispute> InvoiceDisputes => Set<InvoiceDispute>();
    public DbSet<CbmsStatutoryQueueEntry> CbmsStatutoryQueueEntries => Set<CbmsStatutoryQueueEntry>();
    public DbSet<CbmsStatutoryQueueAuditLog> CbmsStatutoryQueueAuditLogs => Set<CbmsStatutoryQueueAuditLog>();

    // MDM-4.1 Carrier, Service & Zone Masters
    public DbSet<CarrierMaster> CarrierMasters => Set<CarrierMaster>();
    public DbSet<CarrierService> CarrierServices => Set<CarrierService>();
    public DbSet<ShippingZone> ShippingZones => Set<ShippingZone>();
    public DbSet<ShippingZoneRule> ShippingZoneRules => Set<ShippingZoneRule>();

    // MDM-4.2 Fleet, Driver & Dispatch Policy Masters
    public DbSet<DriverProfile> DriverProfiles => Set<DriverProfile>();
    public DbSet<VehicleFleet> VehicleFleets => Set<VehicleFleet>();
    public DbSet<DispatchPolicy> DispatchPolicies => Set<DispatchPolicy>();

    // Phase 6 Analytics Projections & Read Models
    public DbSet<ProjectionCheckpoint> ProjectionCheckpoints => Set<ProjectionCheckpoint>();
    public DbSet<AnalyticsEventDeduplicationRecord> AnalyticsEventDeduplicationRecords => Set<AnalyticsEventDeduplicationRecord>();
    public DbSet<DailyFacilityProductivitySummary> DailyFacilityProductivitySummaries => Set<DailyFacilityProductivitySummary>();
    public DbSet<DailyClientProfitabilitySummary> DailyClientProfitabilitySummaries => Set<DailyClientProfitabilitySummary>();
    public DbSet<DailyClientProfitabilityPartition> DailyClientProfitabilityPartitions => Set<DailyClientProfitabilityPartition>();
    public DbSet<DailyInventoryUtilizationSnapshot> DailyInventoryUtilizationSnapshots => Set<DailyInventoryUtilizationSnapshot>();
    public DbSet<DailyCarrierPerformanceRecord> DailyCarrierPerformanceRecords => Set<DailyCarrierPerformanceRecord>();
    public DbSet<HourlyFacilityThroughputSnapshot> HourlyFacilityThroughputSnapshots => Set<HourlyFacilityThroughputSnapshot>();
    public DbSet<FacilityDockYardSnapshot> FacilityDockYardSnapshots => Set<FacilityDockYardSnapshot>();
    public DbSet<LaborStandardProfile> LaborStandardProfiles => Set<LaborStandardProfile>();
    public DbSet<WorkerTaskExecutionLog> WorkerTaskExecutionLogs => Set<WorkerTaskExecutionLog>();
    public DbSet<WorkerIdleIntervalRecord> WorkerIdleIntervalRecords => Set<WorkerIdleIntervalRecord>();
    public DbSet<DailyWorkerProductivitySummary> DailyWorkerProductivitySummaries => Set<DailyWorkerProductivitySummary>();

    // Phase 6.3 Inventory Health & Space Utilization Read Models
    public DbSet<InventoryAgingPolicy> InventoryAgingPolicies => Set<InventoryAgingPolicy>();
    public DbSet<AbcClassificationPolicy> AbcClassificationPolicies => Set<AbcClassificationPolicy>();
    public DbSet<AbcClassificationScopeVersion> AbcClassificationScopeVersions => Set<AbcClassificationScopeVersion>();
    public DbSet<DailyInventoryAgingSnapshot> DailyInventoryAgingSnapshots => Set<DailyInventoryAgingSnapshot>();
    public DbSet<DailyLocationSpaceUtilizationRecord> DailyLocationSpaceUtilizationRecords => Set<DailyLocationSpaceUtilizationRecord>();
    public DbSet<SkuVelocityClassificationRecord> SkuVelocityClassificationRecords => Set<SkuVelocityClassificationRecord>();
    public DbSet<InventoryMovementEventLog> InventoryMovementEventLogs => Set<InventoryMovementEventLog>();

    // Phase 6.3.7 ABC-Based Intelligent Warehouse Slotting Optimization
    public DbSet<SlottingPolicy> SlottingPolicies => Set<SlottingPolicy>();
    public DbSet<SlottingRecommendationBatch> SlottingRecommendationBatches => Set<SlottingRecommendationBatch>();
    public DbSet<SlottingRecommendation> SlottingRecommendations => Set<SlottingRecommendation>();

    // Phase 6.3.7.3 Product Affinity & Co-Locational Slotting Rules
    public DbSet<ProductAffinityPolicy> ProductAffinityPolicies => Set<ProductAffinityPolicy>();
    public DbSet<ProductAffinityPair> ProductAffinityPairs => Set<ProductAffinityPair>();
    public DbSet<ProductAffinityCluster> ProductAffinityClusters => Set<ProductAffinityCluster>();
    public DbSet<ProductAffinityClusterMember> ProductAffinityClusterMembers => Set<ProductAffinityClusterMember>();
    public DbSet<ProductAffinityMiningRun> ProductAffinityMiningRuns => Set<ProductAffinityMiningRun>();

    public DbSet<MonitoringRule> MonitoringRules => Set<MonitoringRule>();
    public DbSet<MonitoringAlert> MonitoringAlerts => Set<MonitoringAlert>();
    public DbSet<MonitoringAlertTransition> MonitoringAlertTransitions => Set<MonitoringAlertTransition>();
    public DbSet<MonitoringEvaluationRun> MonitoringEvaluationRuns => Set<MonitoringEvaluationRun>();
    public DbSet<AnalyticsIngestionJournal> AnalyticsIngestionJournals => Set<AnalyticsIngestionJournal>();
    // Phase 6.4 Transportation & Carrier SLA Analytics
    public DbSet<CarrierContractualSlaPolicy> CarrierContractualSlaPolicies => Set<CarrierContractualSlaPolicy>();
    public DbSet<CarrierSlaComplianceRecord> CarrierSlaComplianceRecords => Set<CarrierSlaComplianceRecord>();
    public DbSet<LaneTransitSummary> LaneTransitSummaries => Set<LaneTransitSummary>();
    public DbSet<CarrierExceptionSummary> CarrierExceptionSummaries => Set<CarrierExceptionSummary>();
    public DbSet<CarrierFreightCostSummary> CarrierFreightCostSummaries => Set<CarrierFreightCostSummary>();
    public DbSet<CarrierLostShipmentAlert> CarrierLostShipmentAlerts => Set<CarrierLostShipmentAlert>();

    public DbSet<CrossDockPlan> CrossDockPlans => Set<CrossDockPlan>();
    public DbSet<CrossDockPlanLine> CrossDockPlanLines => Set<CrossDockPlanLine>();
    public DbSet<CrossDockAllocation> CrossDockAllocations => Set<CrossDockAllocation>();
    public DbSet<CrossDockTask> CrossDockTasks => Set<CrossDockTask>();
    public DbSet<CrossDockException> CrossDockExceptions => Set<CrossDockException>();

    // Global Localization Reference & Statutory Compliance Policies (MDM-1.1 / MDM-1.3)
    public DbSet<CountryProfile> CountryProfiles => Set<CountryProfile>();
    public DbSet<AdministrativeDivision> AdministrativeDivisions => Set<AdministrativeDivision>();
    public DbSet<TimeZoneProfile> TimeZoneProfiles => Set<TimeZoneProfile>();
    public DbSet<CountryCompliancePolicy> CountryCompliancePolicies => Set<CountryCompliancePolicy>();
    public DbSet<CurrencyMaster> Currencies => Set<CurrencyMaster>();
    public DbSet<FxRateRecord> FxRateRecords => Set<FxRateRecord>();

    // MDM-5.1 Integration Hub, Credential Vault (D4) & Outbox/DLQ
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<VaultedCredential> VaultedCredentials => Set<VaultedCredential>();
    public DbSet<SecretAccessAuditLog> SecretAccessAuditLogs => Set<SecretAccessAuditLog>();
    public DbSet<ExternalCodeMapping> ExternalCodeMappings => Set<ExternalCodeMapping>();
    public DbSet<IntegrationOutboxEvent> IntegrationOutboxEvents => Set<IntegrationOutboxEvent>();
    public DbSet<IntegrationOutboxAuditLog> IntegrationOutboxAuditLogs => Set<IntegrationOutboxAuditLog>();
    public DbSet<IntegrationOutboxReplayLedger> IntegrationOutboxReplayLedgers => Set<IntegrationOutboxReplayLedger>();
    public DbSet<VaultSecretCleanupObligation> VaultSecretCleanupObligations => Set<VaultSecretCleanupObligation>();
    public DbSet<UomDefinition> UomDefinitions => Set<UomDefinition>();
    public DbSet<UomConversion> UomConversions => Set<UomConversion>();
    public DbSet<BikramSambatCalendarMonth> BikramSambatCalendarMonths => Set<BikramSambatCalendarMonth>();
    public DbSet<HolidayCalendar> HolidayCalendars => Set<HolidayCalendar>();
    public DbSet<FacilityCalendar> FacilityCalendars => Set<FacilityCalendar>();
    public DbSet<ConfigurationScopeEpoch> ConfigurationScopeEpochs => Set<ConfigurationScopeEpoch>();
    public DbSet<ConfigurationInvalidationEvent> ConfigurationInvalidationEvents => Set<ConfigurationInvalidationEvent>();
    public DbSet<CountryNormalizationAlias> CountryNormalizationAliases => Set<CountryNormalizationAlias>();
    public DbSet<CountryNormalizationAudit> CountryNormalizationAudits => Set<CountryNormalizationAudit>();

    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (_currentTransaction != null)
        {
            return;
        }

        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
        {
            return;
        }

        _currentTransaction = await Database.BeginTransactionAsync(cancellationToken);
    }

    public async Task CommitTransactionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
            if (_currentTransaction != null)
            {
                await _currentTransaction.CommitAsync(cancellationToken);
            }
        }
        catch
        {
            await RollbackTransactionAsync(cancellationToken);
            throw;
        }
        finally
        {
            if (_currentTransaction != null)
            {
                await _currentTransaction.DisposeAsync();
                _currentTransaction = null;
            }
        }
    }

    public async Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_currentTransaction != null)
            {
                await _currentTransaction.RollbackAsync(cancellationToken);
            }
        }
        finally
        {
            if (_currentTransaction != null)
            {
                await _currentTransaction.DisposeAsync();
                _currentTransaction = null;
            }
        }
    }

    public async Task<TResult> ExecuteInTransactionAsync<TResult>(Func<Task<TResult>> action, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            return await action();
        }

        if (!Database.IsRelational())
        {
            return await action();
        }

        const int maxZoneRetries = 5;
        for (int zoneAttempt = 0; ; zoneAttempt++)
        {
            try
            {
                bool firstAttempt = true;
                return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    if (!firstAttempt)
                    {
                        ClearChangeTracker();
                    }
                    firstAttempt = false;

                    await BeginTransactionAsync(cancellationToken);
                    try
                    {
                        var result = await action();
                        await CommitTransactionAsync(cancellationToken);
                        return result;
                    }
                    catch
                    {
                        await RollbackTransactionAsync(cancellationToken);
                        throw;
                    }
                });
            }
            catch (ZoneMembershipChangedException) when (zoneAttempt < maxZoneRetries)
            {
                ClearChangeTracker();
            }
        }
    }

    public Task<IAsyncDisposable> AcquirePackIdempotencyLockAsync(
        Guid facilityId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
        => AcquireScopedIdempotencyLockAsync("PACK", facilityId, idempotencyKey, cancellationToken);

    public async Task<IAsyncDisposable> AcquireScopedIdempotencyLockAsync(
        string lockScope,
        Guid facilityId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var lockKey = $"{lockScope}:{facilityId:N}:{idempotencyKey}";

        if (!Database.IsRelational())
        {
            var gate = InMemoryPackIdempotencyLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            return new SemaphoreReleaser(gate);
        }

        if (Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException($"{lockScope} idempotency lock requires an active database transaction.");
        }

        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                cancellationToken);
        }

        return NoOpAsyncDisposable.Instance;
    }

    public async Task<IAsyncDisposable> AcquireStockAllocationLocksAsync(
        IReadOnlyCollection<Guid> stockOnHandIds,
        CancellationToken cancellationToken = default)
    {
        var sortedIds = stockOnHandIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (sortedIds.Count == 0)
        {
            return NoOpAsyncDisposable.Instance;
        }

        if (!Database.IsRelational())
        {
            var gates = new List<SemaphoreSlim>(sortedIds.Count);
            try
            {
                foreach (var stockId in sortedIds)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"STOCKALLOC:{stockId:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    gates.Add(gate);
                }
                return new MultiSemaphoreReleaser(gates);
            }
            catch
            {
                for (int i = gates.Count - 1; i >= 0; i--) gates[i].Release();
                throw;
            }
        }

        if (Database.CurrentTransaction != null)
        {
            foreach (var stockId in sortedIds)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM stock_on_hand WHERE stock_id = {stockId} FOR UPDATE",
                    cancellationToken);
            }
        }

        return NoOpAsyncDisposable.Instance;
    }

    public async Task<IAsyncDisposable> AcquirePutawayExecutionLocksAsync(
        Guid? sourceStockId,
        Guid destinationLocationId,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gates = new List<SemaphoreSlim>(2);
            try
            {
                if (destinationLocationId != Guid.Empty)
                {
                    var locGate = InMemoryBillingLocks.GetOrAdd($"PUTAWAYLOC:{destinationLocationId:N}", _ => new SemaphoreSlim(1, 1));
                    await locGate.WaitAsync(cancellationToken);
                    gates.Add(locGate);
                }

                if (sourceStockId.HasValue && sourceStockId.Value != Guid.Empty)
                {
                    var stockGate = InMemoryBillingLocks.GetOrAdd($"PUTAWAYSOURCESTK:{sourceStockId.Value:N}", _ => new SemaphoreSlim(1, 1));
                    await stockGate.WaitAsync(cancellationToken);
                    gates.Add(stockGate);
                }

                return new MultiSemaphoreReleaser(gates);
            }
            catch
            {
                for (int i = gates.Count - 1; i >= 0; i--) gates[i].Release();
                throw;
            }
        }

        if (Database.CurrentTransaction != null)
        {
            if (destinationLocationId != Guid.Empty)
            {
                Guid? observedZoneId = null;
                bool verifyZoneMembership = false;
                if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var locScope = await Locations
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .Where(l => l.Id == destinationLocationId)
                        .Select(l => new { l.FacilityId, l.ZoneId })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (locScope != null)
                    {
                        observedZoneId = locScope.ZoneId;
                        verifyZoneMembership = true;

                        var testHook = OnZoneMembershipObservedForTesting;
                        if (testHook != null)
                        {
                            await testHook(destinationLocationId);
                        }

                        var facLockKey = $"FACILITY_LIFECYCLE:{locScope.FacilityId:N}";
                        await Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                            cancellationToken);

                        if (observedZoneId.HasValue)
                        {
                            var zoneLockKey = $"ZONE_LIFECYCLE:{observedZoneId.Value:N}";
                            await Database.ExecuteSqlInterpolatedAsync(
                                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({zoneLockKey}, 0::bigint))",
                                cancellationToken);
                        }
                    }

                    var locLockKey = $"LOCATION_LIFECYCLE:{destinationLocationId:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(hashtextextended({locLockKey}, 0::bigint))",
                        cancellationToken);
                }

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM locations WHERE location_id = {destinationLocationId} FOR UPDATE",
                    cancellationToken);

                // MDM21-F03-R01-A: Verify zone membership did not change between pre-lock observation and row lock;
                // if stale, abort & retry the full transaction cleanly (never acquire out-of-order locks).
                if (verifyZoneMembership)
                {
                    var actualZoneId = await Locations
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .Where(l => l.Id == destinationLocationId)
                        .Select(l => l.ZoneId)
                        .FirstOrDefaultAsync(cancellationToken);
                    if (actualZoneId != observedZoneId)
                    {
                        throw new ZoneMembershipChangedException(destinationLocationId, observedZoneId, actualZoneId);
                    }
                }
            }

            if (sourceStockId.HasValue && sourceStockId.Value != Guid.Empty)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM stock_on_hand WHERE stock_id = {sourceStockId.Value} FOR UPDATE",
                    cancellationToken);
            }
        }

        return NoOpAsyncDisposable.Instance;
    }

    public async Task<IAsyncDisposable> AcquireMultiLocationExecutionLocksAsync(
        Guid facilityId,
        IReadOnlyCollection<Guid> destinationLocationIds,
        CancellationToken cancellationToken = default)
    {
        var sortedLocIds = destinationLocationIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (!Database.IsRelational())
        {
            var gates = new List<SemaphoreSlim>(sortedLocIds.Count);
            try
            {
                foreach (var locId in sortedLocIds)
                {
                    var locGate = InMemoryBillingLocks.GetOrAdd($"PUTAWAYLOC:{locId:N}", _ => new SemaphoreSlim(1, 1));
                    await locGate.WaitAsync(cancellationToken);
                    gates.Add(locGate);
                }
                return new MultiSemaphoreReleaser(gates);
            }
            catch
            {
                for (int i = gates.Count - 1; i >= 0; i--) gates[i].Release();
                throw;
            }
        }

        if (Database.CurrentTransaction != null &&
            Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            var facLockKey = $"FACILITY_LIFECYCLE:{facilityId:N}";
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                cancellationToken);

            if (sortedLocIds.Count == 0)
            {
                return NoOpAsyncDisposable.Instance;
            }

            var observedZones = await Locations
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(l => sortedLocIds.Contains(l.Id))
                .Select(l => new { l.Id, l.ZoneId })
                .ToDictionaryAsync(l => l.Id, l => l.ZoneId, cancellationToken);

            var sortedZoneIds = observedZones.Values
                .Where(z => z.HasValue)
                .Select(z => z!.Value)
                .Distinct()
                .OrderBy(z => z)
                .ToList();

            foreach (var zoneId in sortedZoneIds)
            {
                var zoneLockKey = $"ZONE_LIFECYCLE:{zoneId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({zoneLockKey}, 0::bigint))",
                    cancellationToken);
            }

            foreach (var locId in sortedLocIds)
            {
                var locLockKey = $"LOCATION_LIFECYCLE:{locId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({locLockKey}, 0::bigint))",
                    cancellationToken);

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM locations WHERE location_id = {locId} FOR UPDATE",
                    cancellationToken);
            }

            var actualZones = await Locations
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(l => sortedLocIds.Contains(l.Id))
                .Select(l => new { l.Id, l.ZoneId })
                .ToDictionaryAsync(l => l.Id, l => l.ZoneId, cancellationToken);

            foreach (var locId in sortedLocIds)
            {
                observedZones.TryGetValue(locId, out var expectedZone);
                actualZones.TryGetValue(locId, out var actualZone);
                if (expectedZone != actualZone)
                {
                    throw new ZoneMembershipChangedException(locId, expectedZone, actualZone);
                }
            }
        }

        return NoOpAsyncDisposable.Instance;
    }

    private sealed class MultiSemaphoreReleaser(List<SemaphoreSlim> semaphores) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                for (int i = semaphores.Count - 1; i >= 0; i--)
                {
                    semaphores[i].Release();
                }
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class SemaphoreReleaser(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoOpAsyncDisposable : IAsyncDisposable
    {
        public static readonly NoOpAsyncDisposable Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public async Task<TResult> ExecuteWithShipmentLockAsync<TResult>(
        Guid? shipmentId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
        => await ExecuteWithPackageLockAsync(packageId: null, shipmentId: shipmentId, action, cancellationToken);

    public async Task<TResult> ExecuteWithPackageLockAsync<TResult>(
        Guid? packageId,
        Guid? shipmentId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            SemaphoreSlim? shipmentGate = null;
            SemaphoreSlim? packageGate = null;

            try
            {
                // Acquire in canonical Shipment -> Package order to prevent deadlocks across callers.
                if (shipmentId.HasValue && shipmentId.Value != Guid.Empty)
                {
                    shipmentGate = InMemoryShipmentLocks.GetOrAdd(shipmentId.Value, _ => new SemaphoreSlim(1, 1));
                    await shipmentGate.WaitAsync(cancellationToken);
                }

                if (packageId.HasValue && packageId.Value != Guid.Empty)
                {
                    packageGate = InMemoryPackageLocks.GetOrAdd(packageId.Value, _ => new SemaphoreSlim(1, 1));
                    await packageGate.WaitAsync(cancellationToken);
                }

                return await action();
            }
            finally
            {
                packageGate?.Release();
                shipmentGate?.Release();
            }
        }

        async Task AcquireRelationalRowLocksAsync()
        {
            // Canonical Shipment -> Package FOR UPDATE ordering prevents deadlocks across dispatch/POD/delivery paths.
            if (shipmentId.HasValue && shipmentId.Value != Guid.Empty)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM shipments WHERE shipment_id = {shipmentId.Value} FOR UPDATE",
                    cancellationToken);
            }

            if (packageId.HasValue && packageId.Value != Guid.Empty)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM packages WHERE package_id = {packageId.Value} FOR UPDATE",
                    cancellationToken);
            }
        }

        // Reuse an active caller-owned transaction without invoking nested execution strategy retries.
        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireRelationalRowLocksAsync();
            return await action();
        }

        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireRelationalRowLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithFleetLifecycleLockAsync<TResult>(
        Guid? driverProfileId,
        Guid? vehicleFleetId,
        bool exclusive,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var acquired = new List<SemaphoreSlim>(2);
            try
            {
                if (driverProfileId.HasValue && driverProfileId.Value != Guid.Empty)
                {
                    var drvGate = InMemoryDriverProfileLocks.GetOrAdd(driverProfileId.Value, _ => new SemaphoreSlim(1, 1));
                    await drvGate.WaitAsync(cancellationToken);
                    acquired.Add(drvGate);
                }

                if (vehicleFleetId.HasValue && vehicleFleetId.Value != Guid.Empty)
                {
                    var vehGate = InMemoryVehicleFleetLocks.GetOrAdd(vehicleFleetId.Value, _ => new SemaphoreSlim(1, 1));
                    await vehGate.WaitAsync(cancellationToken);
                    acquired.Add(vehGate);
                }

                return await action();
            }
            finally
            {
                for (int i = acquired.Count - 1; i >= 0; i--)
                {
                    acquired[i].Release();
                }
            }
        }

        async Task AcquireRelationalFleetLocksAsync()
        {
            var isNpgsql = Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

            if (driverProfileId.HasValue && driverProfileId.Value != Guid.Empty)
            {
                if (isNpgsql)
                {
                    var drvLockKey = $"DRIVER_LIFECYCLE:{driverProfileId.Value:N}";
                    if (exclusive)
                    {
                        await Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock(hashtextextended({drvLockKey}, 0::bigint))",
                            cancellationToken);
                    }
                    else
                    {
                        await Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({drvLockKey}, 0::bigint))",
                            cancellationToken);
                    }
                }

                if (exclusive)
                {
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT 1 FROM driver_profiles WHERE id = {driverProfileId.Value} FOR UPDATE",
                        cancellationToken);
                }
            }

            if (vehicleFleetId.HasValue && vehicleFleetId.Value != Guid.Empty)
            {
                if (isNpgsql)
                {
                    var vehLockKey = $"VEHICLE_LIFECYCLE:{vehicleFleetId.Value:N}";
                    if (exclusive)
                    {
                        await Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock(hashtextextended({vehLockKey}, 0::bigint))",
                            cancellationToken);
                    }
                    else
                    {
                        await Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({vehLockKey}, 0::bigint))",
                            cancellationToken);
                    }
                }

                if (exclusive)
                {
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT 1 FROM vehicle_fleets WHERE id = {vehicleFleetId.Value} FOR UPDATE",
                        cancellationToken);
                }
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireRelationalFleetLocksAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireRelationalFleetLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IAsyncDisposable> AcquireFleetUsageLocksAsync(
        Guid? driverProfileId,
        Guid? vehicleFleetId,
        CancellationToken cancellationToken = default)
    {
        if ((!driverProfileId.HasValue || driverProfileId.Value == Guid.Empty) &&
            (!vehicleFleetId.HasValue || vehicleFleetId.Value == Guid.Empty))
        {
            return NoOpAsyncDisposable.Instance;
        }

        if (!Database.IsRelational())
        {
            var acquired = new List<SemaphoreSlim>(2);
            try
            {
                if (driverProfileId.HasValue && driverProfileId.Value != Guid.Empty)
                {
                    var drvGate = InMemoryDriverProfileLocks.GetOrAdd(driverProfileId.Value, _ => new SemaphoreSlim(1, 1));
                    await drvGate.WaitAsync(cancellationToken);
                    acquired.Add(drvGate);
                }

                if (vehicleFleetId.HasValue && vehicleFleetId.Value != Guid.Empty)
                {
                    var vehGate = InMemoryVehicleFleetLocks.GetOrAdd(vehicleFleetId.Value, _ => new SemaphoreSlim(1, 1));
                    await vehGate.WaitAsync(cancellationToken);
                    acquired.Add(vehGate);
                }

                return new MultiSemaphoreReleaser(acquired);
            }
            catch
            {
                for (int i = acquired.Count - 1; i >= 0; i--)
                {
                    acquired[i].Release();
                }
                throw;
            }
        }

        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            if (driverProfileId.HasValue && driverProfileId.Value != Guid.Empty)
            {
                var drvLockKey = $"DRIVER_LIFECYCLE:{driverProfileId.Value:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({drvLockKey}, 0::bigint))",
                    cancellationToken);
            }

            if (vehicleFleetId.HasValue && vehicleFleetId.Value != Guid.Empty)
            {
                var vehLockKey = $"VEHICLE_LIFECYCLE:{vehicleFleetId.Value:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({vehLockKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        return NoOpAsyncDisposable.Instance;
    }

    public async Task<TResult> ExecuteWithIntegrationConnectionLockAsync<TResult>(
        Guid connectionId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryIntegrationConnectionLocks.GetOrAdd(connectionId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try { return await action(); }
            finally { gate.Release(); }
        }

        async Task AcquireAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var lockKey = $"INTEGRATION_CONNECTION:{connectionId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
            }
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM integration_connections WHERE id = {connectionId} FOR UPDATE",
                cancellationToken);
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt) ClearChangeTracker();
            firstAttempt = false;
            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireAsync();
                var res = await action();
                await CommitTransactionAsync(cancellationToken);
                return res;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithOutboxEventLockAsync<TResult>(
        Guid outboxEventId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryOutboxEventLocks.GetOrAdd(outboxEventId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try { return await action(); }
            finally { gate.Release(); }
        }

        async Task AcquireAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var lockKey = $"INTEGRATION_OUTBOX_EVENT:{outboxEventId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
            }
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM integration_outbox_events WHERE id = {outboxEventId} FOR UPDATE",
                cancellationToken);
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt) ClearChangeTracker();
            firstAttempt = false;
            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireAsync();
                var res = await action();
                await CommitTransactionAsync(cancellationToken);
                return res;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> InMemoryNamedAdvisoryLocks = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<HashSet<string>?> HeldInMemoryNamedLocks = new();

    public async Task<TResult> ExecuteWithNamedAdvisoryLockAsync<TResult>(
        string lockKey,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(lockKey))
            throw new ArgumentException("Named advisory lock key is required.", nameof(lockKey));

        var normalizedKey = lockKey.Trim();
        if (!Database.IsRelational())
        {
            var held = HeldInMemoryNamedLocks.Value;
            if (held != null && held.Contains(normalizedKey))
            {
                // Reentrant within the same async flow (mirrors PostgreSQL pg_advisory_xact_lock session reentrancy)
                return await action();
            }

            var gate = InMemoryNamedAdvisoryLocks.GetOrAdd(normalizedKey, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            var nextHeld = held != null ? new HashSet<string>(held, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            nextHeld.Add(normalizedKey);
            var prevHeld = HeldInMemoryNamedLocks.Value;
            HeldInMemoryNamedLocks.Value = nextHeld;
            try { return await action(); }
            finally
            {
                HeldInMemoryNamedLocks.Value = prevHeld;
                gate.Release();
            }
        }

        async Task AcquireAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt) ClearChangeTracker();
            firstAttempt = false;
            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireAsync();
                var res = await action();
                await CommitTransactionAsync(cancellationToken);
                return res;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public Task<TResult> ExecuteWithInvoiceSequenceLockAsync<TResult>(
        Guid clientId,
        int fiscalYear,
        string prefix,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default,
        Guid? billingPeriodId = null,
        Guid? invoiceId = null,
        Guid? disputeId = null)
    {
        return ExecuteWithFinancialLocksAsync(
            action: action,
            cancellationToken: cancellationToken,
            billingPeriodId: billingPeriodId,
            disputeIds: disputeId.HasValue && disputeId.Value != Guid.Empty ? new[] { disputeId.Value } : null,
            invoiceIds: invoiceId.HasValue && invoiceId.Value != Guid.Empty ? new[] { invoiceId.Value } : null,
            sequenceScopes: new[] { new SequenceLockScope(clientId, null, null, fiscalYear, prefix) });
    }

    private static string BuildSequenceLockKey(SequenceLockScope scope)
    {
        var normalizedPrefix = string.IsNullOrWhiteSpace(scope.Prefix) ? "INV" : scope.Prefix.Trim().ToUpperInvariant();
        var lePart = scope.LegalEntityId.HasValue && scope.LegalEntityId.Value != Guid.Empty
            ? scope.LegalEntityId.Value.ToString("N")
            : "NONE";
        var countryPart = string.IsNullOrWhiteSpace(scope.CountryCode)
            ? "NONE"
            : scope.CountryCode.Trim().ToUpperInvariant();
        return $"INVSEQ:{scope.ClientId:N}:{lePart}:{countryPart}:{scope.FiscalYear}:{normalizedPrefix}";
    }

    public async Task<IAsyncDisposable> AcquireInvoiceSequenceLocksAsync(
        IReadOnlyCollection<SequenceLockScope> sequenceScopes,
        CancellationToken cancellationToken = default)
    {
        var keys = (sequenceScopes ?? Array.Empty<SequenceLockScope>())
            .Select(BuildSequenceLockKey)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        if (keys.Count == 0)
        {
            return NoOpAsyncDisposable.Instance;
        }

        if (!Database.IsRelational())
        {
            var gates = new List<SemaphoreSlim>(keys.Count);
            try
            {
                foreach (var key in keys)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    gates.Add(gate);
                }
                return new MultiSemaphoreReleaser(gates);
            }
            catch
            {
                for (int i = gates.Count - 1; i >= 0; i--) gates[i].Release();
                throw;
            }
        }

        if (Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("Relational invoice sequence lock requires an active database transaction.");
        }

        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var key in keys)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0::bigint))",
                    cancellationToken);
            }
        }

        return NoOpAsyncDisposable.Instance;
    }

    public async Task<TResult> ExecuteWithFinancialLocksAsync<TResult>(
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default,
        Guid? billingPeriodId = null,
        IReadOnlyCollection<Guid>? disputeIds = null,
        IReadOnlyCollection<Guid>? invoiceIds = null,
        IReadOnlyCollection<Guid>? creditNoteIds = null,
        IReadOnlyCollection<Guid>? paymentIds = null,
        IReadOnlyCollection<SequenceLockScope>? sequenceScopes = null,
        IReadOnlyCollection<Guid>? cbmsQueueEntryIds = null)
    {
        var sortedDisputes = (disputeIds ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToList();
        var sortedInvoices = (invoiceIds ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToList();
        var sortedCreditNotes = (creditNoteIds ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToList();
        var sortedPayments = (paymentIds ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToList();
        var sortedCbmsQueueEntries = (cbmsQueueEntryIds ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToList();
        var sortedSeqKeys = (sequenceScopes ?? Array.Empty<SequenceLockScope>())
            .Select(BuildSequenceLockKey)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        if (!Database.IsRelational())
        {
            var acquired = new List<SemaphoreSlim>();
            try
            {
                // Canonical order: BillingPeriod -> Dispute -> Invoice -> CreditNote -> CustomerPayment -> Sequence
                if (billingPeriodId.HasValue && billingPeriodId.Value != Guid.Empty)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"PERIOD:{billingPeriodId.Value:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                foreach (var id in sortedDisputes)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"DISPUTE:{id:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                foreach (var id in sortedInvoices)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"INVOICE:{id:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                foreach (var id in sortedCreditNotes)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"CREDITNOTE:{id:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                foreach (var id in sortedPayments)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"PAYMENT:{id:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                foreach (var id in sortedCbmsQueueEntries)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd($"CBMSQ:{id:N}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                foreach (var seqKey in sortedSeqKeys)
                {
                    var gate = InMemoryBillingLocks.GetOrAdd(seqKey, _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }

                return await action();
            }
            finally
            {
                for (int i = acquired.Count - 1; i >= 0; i--)
                {
                    acquired[i].Release();
                }
            }
        }

        async Task AcquireCanonicalLocksAsync()
        {
            // Canonical order: BillingPeriod -> Dispute -> Invoice -> CreditNote -> CustomerPayment -> Sequence
            if (billingPeriodId.HasValue && billingPeriodId.Value != Guid.Empty)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM billing_periods WHERE period_id = {billingPeriodId.Value} FOR UPDATE",
                    cancellationToken);
            }

            foreach (var id in sortedDisputes)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM invoice_disputes WHERE dispute_id = {id} FOR UPDATE",
                    cancellationToken);
            }

            foreach (var id in sortedInvoices)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM invoices WHERE invoice_id = {id} FOR UPDATE",
                    cancellationToken);
            }

            foreach (var id in sortedCreditNotes)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM credit_notes WHERE credit_note_id = {id} FOR UPDATE",
                    cancellationToken);
            }

            foreach (var id in sortedPayments)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM customer_payments WHERE payment_id = {id} FOR UPDATE",
                    cancellationToken);
            }

            foreach (var id in sortedCbmsQueueEntries)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM cbms_statutory_queue_entries WHERE queue_entry_id = {id} FOR UPDATE",
                    cancellationToken);
            }

            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                foreach (var seqKey in sortedSeqKeys)
                {
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(hashtextextended({seqKey}, 0::bigint))",
                        cancellationToken);
                }
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireCanonicalLocksAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireCanonicalLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithCompliancePolicyLockAsync<TResult>(
        string countryCode,
        string policyCode,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        var normalizedCountry = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        var normalizedPolicy = (policyCode ?? string.Empty).Trim().ToUpperInvariant();
        var lockKey = $"COMPLIANCE:{normalizedCountry}:{normalizedPolicy}";

        if (!Database.IsRelational())
        {
            var gate = InMemoryComplianceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireComplianceLocksAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM country_compliance_policies WHERE country_code = {normalizedCountry} AND policy_code = {normalizedPolicy} AND approval_status = 'VerifiedApproved' AND is_active = true FOR UPDATE",
                    cancellationToken);
            }
        }

        async Task<TResult> RunLockedActionAsync()
        {
            try
            {
                await AcquireComplianceLocksAsync();
                return await action();
            }
            catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx &&
                                                 (pgEx.SqlState == "23P01" || pgEx.SqlState == "23505"))
            {
                throw new Domain.Exceptions.ConcurrencyException(
                    "COMPLIANCE_POLICY_CONFLICT",
                    $"Concurrent modification or active window overlap prevented for '{normalizedCountry}/{normalizedPolicy}' ({pgEx.SqlState}).");
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            return await RunLockedActionAsync();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await RunLockedActionAsync();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithLegalEntityLocksAsync<TResult>(
        IReadOnlyCollection<Guid> legalEntityIds,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default,
        Guid? lockFacilityId = null)
    {
        var sortedIds = legalEntityIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (!Database.IsRelational())
        {
            var gates = new List<SemaphoreSlim>(sortedIds.Count);
            try
            {
                foreach (var legalEntityId in sortedIds)
                {
                    var gate = InMemoryLegalEntityLocks.GetOrAdd(legalEntityId, _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    gates.Add(gate);
                }

                return await action();
            }
            finally
            {
                for (int i = gates.Count - 1; i >= 0; i--)
                {
                    gates[i].Release();
                }
            }
        }

        async Task AcquireLegalEntityLocksAsync()
        {
            foreach (var legalEntityId in sortedIds)
            {
                if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var lockKey = $"LEGALENTITY:{legalEntityId:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                        cancellationToken);
                }

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM legal_entities WHERE legal_entity_id = {legalEntityId} FOR UPDATE",
                    cancellationToken);
            }

            if (lockFacilityId.HasValue && lockFacilityId.Value != Guid.Empty)
            {
                if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var facLockKey = $"FACILITY_LIFECYCLE:{lockFacilityId.Value:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(hashtextextended({facLockKey}, 0::bigint))",
                        cancellationToken);
                }

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM facilities WHERE facility_id = {lockFacilityId.Value} FOR UPDATE",
                    cancellationToken);
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireLegalEntityLocksAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireLegalEntityLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithFxRateLockAsync<TResult>(
        string baseCurrencyCode,
        string quoteCurrencyCode,
        Domain.Enums.FxRateSourceAuthority sourceAuthority,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        var normalizedBase = (baseCurrencyCode ?? string.Empty).Trim().ToUpperInvariant();
        var normalizedQuote = (quoteCurrencyCode ?? string.Empty).Trim().ToUpperInvariant();
        var lockKey = $"FXRATE:{normalizedBase}:{normalizedQuote}:{sourceAuthority}";

        if (!Database.IsRelational())
        {
            var gate = InMemoryFxRateLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireFxLocksAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);

                var authorityName = sourceAuthority.ToString();
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM fx_rates WHERE base_currency_code = {normalizedBase} AND quote_currency_code = {normalizedQuote} AND source_authority = {authorityName} AND approval_status = 'VerifiedApproved' AND is_active = true FOR UPDATE",
                    cancellationToken);
            }
        }

        async Task<TResult> RunLockedActionAsync()
        {
            try
            {
                await AcquireFxLocksAsync();
                return await action();
            }
            catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx &&
                                                 (pgEx.SqlState == "23P01" || pgEx.SqlState == "23505"))
            {
                throw new Domain.Exceptions.ConcurrencyException(
                    "FX_RATE_CONFLICT",
                    $"Concurrent modification or active window overlap prevented for '{normalizedBase}/{normalizedQuote}' ({sourceAuthority}, {pgEx.SqlState}).");
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            return await RunLockedActionAsync();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await RunLockedActionAsync();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithFacilityCalendarLockAsync<TResult>(
        Guid facilityId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryFacilityCalendarLocks.GetOrAdd(facilityId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireCalendarLocksAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var lockKey = $"FACILITYCALENDAR:{facilityId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM facility_calendars WHERE facility_id = {facilityId} AND is_active = true FOR UPDATE",
                    cancellationToken);
            }
        }

        async Task<TResult> RunLockedActionAsync()
        {
            try
            {
                await AcquireCalendarLocksAsync();
                return await action();
            }
            catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx &&
                                                 (pgEx.SqlState == "23P01" || pgEx.SqlState == "23505"))
            {
                throw new Domain.Exceptions.ConcurrencyException(
                    "FACILITY_CALENDAR_CONFLICT",
                    $"Concurrent modification or active window overlap prevented for facility calendar '{facilityId}' ({pgEx.SqlState}).");
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            return await RunLockedActionAsync();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await RunLockedActionAsync();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public void ClearChangeTracker()
    {
        ChangeTracker.Clear();
    }

    private void NormalizeWarehouseMasterEntities()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            switch (entry.Entity)
            {
                case Location loc:
                    if (loc.Id == Guid.Empty) loc.Id = Guid.NewGuid();
                    if (!string.IsNullOrWhiteSpace(loc.LocationCode))
                    {
                        loc.LocationCode = loc.LocationCode.Trim();
                        loc.NormalizedLocationCode = Location.NormalizeCode(loc.LocationCode);
                    }
                    if (!string.IsNullOrWhiteSpace(loc.Barcode))
                    {
                        loc.Barcode = loc.Barcode.Trim();
                        loc.NormalizedBarcode = Location.NormalizeCode(loc.Barcode);
                    }
                    if (string.IsNullOrWhiteSpace(loc.LocationName))
                    {
                        loc.LocationName = loc.LocationCode;
                    }
                    if (loc.HierarchyLevel < 1)
                    {
                        loc.HierarchyLevel = 1;
                    }
                    if (string.IsNullOrWhiteSpace(loc.HierarchyPath))
                    {
                        loc.HierarchyPath = Location.BuildHierarchyPath(null, loc.Id);
                    }
                    if (entry.State == EntityState.Added)
                    {
                        if (!loc.IsActive && loc.Status == LocationStatus.Active)
                        {
                            loc.Status = LocationStatus.Inactive;
                        }
                        else
                        {
                            loc.IsActive = loc.Status == LocationStatus.Active;
                        }
                    }
                    else
                    {
                        var statusProp = entry.Property(nameof(Location.Status));
                        var activeProp = entry.Property(nameof(Location.IsActive));
                        if (statusProp.IsModified)
                        {
                            loc.IsActive = loc.Status == LocationStatus.Active;
                        }
                        else if (activeProp.IsModified)
                        {
                            loc.Status = loc.IsActive ? LocationStatus.Active : LocationStatus.Inactive;
                        }
                    }
                    break;

                case WarehouseZone zone:
                    if (!string.IsNullOrWhiteSpace(zone.ZoneCode))
                    {
                        zone.ZoneCode = zone.ZoneCode.Trim();
                        zone.NormalizedZoneCode = WarehouseZone.NormalizeCode(zone.ZoneCode);
                    }
                    break;

                case DockDoor dock:
                    if (!string.IsNullOrWhiteSpace(dock.DoorNumber))
                    {
                        dock.DoorNumber = dock.DoorNumber.Trim();
                        dock.NormalizedDoorNumber = DockDoor.NormalizeDoorNo(dock.DoorNumber);
                    }
                    if (!dock.MaxTrailerLengthCm.HasValue && dock.MaxTrailerLengthFeet.HasValue && dock.MaxTrailerLengthFeet.Value > 0)
                    {
                        dock.MaxTrailerLengthCm = Math.Round(dock.MaxTrailerLengthFeet.Value * DockDoor.CmPerFoot, 2, MidpointRounding.AwayFromZero);
                    }
                    break;

                case PackagingMaterial pm:
                    if (!string.IsNullOrWhiteSpace(pm.Code))
                    {
                        pm.Code = pm.Code.Trim();
                        pm.NormalizedCode = PackagingMaterial.NormalizeMaterialCode(pm.Code);
                    }
                    if (!string.IsNullOrWhiteSpace(pm.CurrencyCode))
                    {
                        pm.CurrencyCode = pm.CurrencyCode.Trim().ToUpperInvariant();
                    }
                    break;

                case Domain.Entities.Facilities.WarehouseEquipment eq:
                    if (!string.IsNullOrWhiteSpace(eq.EquipmentCode))
                    {
                        eq.EquipmentCode = eq.EquipmentCode.Trim();
                        eq.NormalizedEquipmentCode = Domain.Entities.Facilities.WarehouseEquipment.NormalizeCode(eq.EquipmentCode);
                    }
                    break;

                case Client cl:
                    if (cl.Id == Guid.Empty) cl.Id = Guid.NewGuid();
                    if (!string.IsNullOrWhiteSpace(cl.AccountCode))
                    {
                        cl.AccountCode = cl.AccountCode.Trim();
                        cl.NormalizedAccountCode = Client.NormalizeCode(cl.AccountCode);
                    }
                    if (!string.IsNullOrWhiteSpace(cl.Currency))
                    {
                        cl.Currency = cl.Currency.Trim().ToUpperInvariant();
                    }
                    break;

                case Customer cust:
                    if (cust.Id == Guid.Empty) cust.Id = Guid.NewGuid();
                    if (!string.IsNullOrWhiteSpace(cust.CustomerCode))
                    {
                        cust.CustomerCode = cust.CustomerCode.Trim();
                        cust.NormalizedCustomerCode = Customer.NormalizeCode(cust.CustomerCode);
                    }
                    break;

                case Supplier sup:
                    if (sup.Id == Guid.Empty) sup.Id = Guid.NewGuid();
                    if (!string.IsNullOrWhiteSpace(sup.SupplierCode))
                    {
                        sup.SupplierCode = sup.SupplierCode.Trim();
                        sup.NormalizedSupplierCode = Supplier.NormalizeCode(sup.SupplierCode);
                    }
                    break;
            }
        }
    }

    public async Task<TResult> ExecuteWithGlobalHierarchyLockAsync<TResult>(
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            await InMemoryGlobalHierarchyLock.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                InMemoryGlobalHierarchyLock.Release();
            }
        }

        async Task AcquireGlobalLockAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                const string globalKey = "GLOBAL_HIERARCHY_RULES";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({globalKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireGlobalLockAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt) ClearChangeTracker();
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireGlobalLockAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithFacilityHierarchyLockAsync<TResult>(
        Guid facilityId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryFacilityHierarchyLocks.GetOrAdd(facilityId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireHierarchyLockAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var facLockKey = $"FACILITY_LIFECYCLE:{facilityId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                    cancellationToken);

                const string globalKey = "GLOBAL_HIERARCHY_RULES";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({globalKey}, 0::bigint))",
                    cancellationToken);

                var lockKey = $"FACILITY_HIERARCHY:{facilityId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireHierarchyLockAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireHierarchyLockAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithZoneLifecycleLockAsync<TResult>(
        Guid facilityId,
        Guid zoneId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryZoneLifecycleLocks.GetOrAdd(zoneId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireZoneLifecycleLockAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var facLockKey = $"FACILITY_LIFECYCLE:{facilityId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                    cancellationToken);

                var zoneLockKey = $"ZONE_LIFECYCLE:{zoneId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({zoneLockKey}, 0::bigint))",
                    cancellationToken);

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM warehouse_zones WHERE zone_id = {zoneId} AND facility_id = {facilityId} FOR UPDATE",
                    cancellationToken);
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireZoneLifecycleLockAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireZoneLifecycleLockAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithLocationLifecycleLockAsync<TResult>(
        Guid facilityId,
        Guid locationId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryLocationLifecycleLocks.GetOrAdd(locationId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireLocationLifecycleLockAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var observedZoneId = await Locations
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(l => l.Id == locationId && l.FacilityId == facilityId)
                    .Select(l => l.ZoneId)
                    .FirstOrDefaultAsync(cancellationToken);

                var testHook = OnZoneMembershipObservedForTesting;
                if (testHook != null)
                {
                    await testHook(locationId);
                }

                var facLockKey = $"FACILITY_LIFECYCLE:{facilityId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                    cancellationToken);

                if (observedZoneId.HasValue)
                {
                    var zoneLockKey = $"ZONE_LIFECYCLE:{observedZoneId.Value:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock_shared(hashtextextended({zoneLockKey}, 0::bigint))",
                        cancellationToken);
                }

                var lockKey = $"LOCATION_LIFECYCLE:{locationId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);

                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM locations WHERE location_id = {locationId} AND facility_id = {facilityId} FOR UPDATE",
                    cancellationToken);

                // MDM21-F03-R01-A: Detect concurrent zone reassignment & abort/retry cleanly without out-of-order locks
                var actualZoneId = await Locations
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(l => l.Id == locationId && l.FacilityId == facilityId)
                    .Select(l => l.ZoneId)
                    .FirstOrDefaultAsync(cancellationToken);

                if (actualZoneId != observedZoneId)
                {
                    throw new ZoneMembershipChangedException(locationId, observedZoneId, actualZoneId);
                }
            }
        }

        if (Database.CurrentTransaction != null || _currentTransaction != null)
        {
            await AcquireLocationLifecycleLockAsync();
            return await action();
        }

        const int maxZoneRetries = 5;
        for (int zoneAttempt = 0; ; zoneAttempt++)
        {
            try
            {
                bool firstAttempt = true;
                return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    if (!firstAttempt)
                    {
                        ClearChangeTracker();
                    }
                    firstAttempt = false;

                    await BeginTransactionAsync(cancellationToken);
                    try
                    {
                        await AcquireLocationLifecycleLockAsync();
                        var result = await action();
                        await CommitTransactionAsync(cancellationToken);
                        return result;
                    }
                    catch
                    {
                        await RollbackTransactionAsync(cancellationToken);
                        throw;
                    }
                });
            }
            catch (ZoneMembershipChangedException) when (zoneAttempt < maxZoneRetries)
            {
                ClearChangeTracker();
            }
        }
    }

    public async Task<TResult> ExecuteWithClientLifecycleLockAsync<TResult>(
        Guid clientId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var gate = InMemoryClientLifecycleLocks.GetOrAdd(clientId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
            }
        }

        async Task AcquireClientLockAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var lockKey = $"CLIENT_LIFECYCLE:{clientId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        if (HasActiveTransaction)
        {
            await AcquireClientLockAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireClientLockAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<TResult> ExecuteWithClientFacilityAccessLockAsync<TResult>(
        Guid clientId,
        Guid facilityId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var clientGate = InMemoryClientLifecycleLocks.GetOrAdd(clientId, _ => new SemaphoreSlim(1, 1));
            var accessKey = $"{clientId:N}:{facilityId:N}";
            var accessGate = InMemoryClientFacilityAccessLocks.GetOrAdd(accessKey, _ => new SemaphoreSlim(1, 1));
            await clientGate.WaitAsync(cancellationToken);
            try
            {
                await accessGate.WaitAsync(cancellationToken);
                try
                {
                    return await action();
                }
                finally
                {
                    accessGate.Release();
                }
            }
            finally
            {
                clientGate.Release();
            }
        }

        async Task AcquireLocksAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                // Consistent lock order: CLIENT_LIFECYCLE -> FACILITY_LIFECYCLE (shared) -> CLIENT_FACILITY_ACCESS
                var clientLockKey = $"CLIENT_LIFECYCLE:{clientId:N}";
                var facLockKey = $"FACILITY_LIFECYCLE:{facilityId:N}";
                var accessLockKey = $"CLIENT_FACILITY_ACCESS:{clientId:N}:{facilityId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({clientLockKey}, 0::bigint))",
                    cancellationToken);
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                    cancellationToken);
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({accessLockKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        if (HasActiveTransaction)
        {
            await AcquireLocksAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public Task<TResult> ExecuteWithOperationalCommitmentLockAsync<TResult>(
        Guid clientId,
        IReadOnlyCollection<Guid> facilityIds,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
        => ExecuteWithOperationalCommitmentLockAsync(clientId, facilityIds, Array.Empty<Guid>(), action, cancellationToken);

    public async Task<TResult> ExecuteWithOperationalCommitmentLockAsync<TResult>(
        Guid clientId,
        IReadOnlyCollection<Guid> facilityIds,
        IReadOnlyCollection<Guid> itemIds,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        var orderedFacilityIds = facilityIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        var orderedItemIds = itemIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (!Database.IsRelational())
        {
            return await action();
        }

        async Task AcquireSharedLocksAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var clientLockKey = $"CLIENT_LIFECYCLE:{clientId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({clientLockKey}, 0::bigint))",
                    cancellationToken);

                foreach (var facId in orderedFacilityIds)
                {
                    var facLockKey = $"FACILITY_LIFECYCLE:{facId:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))",
                        cancellationToken);
                }

                foreach (var facId in orderedFacilityIds)
                {
                    var accessLockKey = $"CLIENT_FACILITY_ACCESS:{clientId:N}:{facId:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock_shared(hashtextextended({accessLockKey}, 0::bigint))",
                        cancellationToken);
                }

                foreach (var itemId in orderedItemIds)
                {
                    var itemLockKey = $"ITEM_LIFECYCLE:{itemId:N}";
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock_shared(hashtextextended({itemLockKey}, 0::bigint))",
                        cancellationToken);
                }
            }
        }

        if (HasActiveTransaction)
        {
            await AcquireSharedLocksAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireSharedLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task AcquireSharedItemLifecycleLocksAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational() ||
            Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true)
        {
            return;
        }

        foreach (var itemId in itemIds.Where(id => id != Guid.Empty).Distinct().OrderBy(id => id))
        {
            var itemLockKey = $"ITEM_LIFECYCLE:{itemId:N}";
            await Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({itemLockKey}, 0::bigint))",
                cancellationToken);
        }
    }

    public async Task<IAsyncDisposable> AcquireTenantIdentifierLocksAsync(
        Guid clientId,
        IReadOnlyCollection<string> normalizedIdentifiers,
        CancellationToken cancellationToken = default)
    {
        var ordered = normalizedIdentifiers
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count == 0)
        {
            return NoOpAsyncDisposable.Instance;
        }

        if (!Database.IsRelational())
        {
            var acquired = new List<SemaphoreSlim>(ordered.Count);
            try
            {
                foreach (var id in ordered)
                {
                    var gate = InMemoryTenantIdentifierLocks.GetOrAdd($"{clientId:N}:{id}", _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(cancellationToken);
                    acquired.Add(gate);
                }
                return new MultiSemaphoreReleaser(acquired);
            }
            catch
            {
                for (int i = acquired.Count - 1; i >= 0; i--)
                    acquired[i].Release();
                throw;
            }
        }

        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var id in ordered)
            {
                var lockKey = $"CLIENT_IDENTIFIER:{clientId:N}:{id}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        return NoOpAsyncDisposable.Instance;
    }

    public async Task<TResult> ExecuteWithItemLifecycleLockAsync<TResult>(
        Guid clientId,
        Guid itemId,
        Func<Task<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var clientGate = InMemoryClientLifecycleLocks.GetOrAdd(clientId, _ => new SemaphoreSlim(1, 1));
            var itemGate = InMemoryItemLifecycleLocks.GetOrAdd(itemId, _ => new SemaphoreSlim(1, 1));
            await clientGate.WaitAsync(cancellationToken);
            try
            {
                await itemGate.WaitAsync(cancellationToken);
                try
                {
                    return await action();
                }
                finally
                {
                    itemGate.Release();
                }
            }
            finally
            {
                clientGate.Release();
            }
        }

        async Task AcquireItemLocksAsync()
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                var clientLockKey = $"CLIENT_LIFECYCLE:{clientId:N}";
                var itemLockKey = $"ITEM_LIFECYCLE:{itemId:N}";
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({clientLockKey}, 0::bigint))",
                    cancellationToken);
                await Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({itemLockKey}, 0::bigint))",
                    cancellationToken);
            }
        }

        if (HasActiveTransaction)
        {
            await AcquireItemLocksAsync();
            return await action();
        }

        bool firstAttempt = true;
        return await Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                ClearChangeTracker();
            }
            firstAttempt = false;

            await BeginTransactionAsync(cancellationToken);
            try
            {
                await AcquireItemLocksAsync();
                var result = await action();
                await CommitTransactionAsync(cancellationToken);
                return result;
            }
            catch
            {
                await RollbackTransactionAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task ReloadTrackedEntityIfUnchangedAsync<TEntity>(
        TEntity entity,
        CancellationToken cancellationToken = default) where TEntity : class
    {
        var entry = Entry(entity);
        if (entry.State == EntityState.Unchanged)
        {
            await entry.ReloadAsync(cancellationToken);
        }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        optionsBuilder.AddInterceptors(_auditableEntityInterceptor);

        if (optionsBuilder.Options.Extensions.Any(e =>
                e.GetType().FullName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true))
        {
            optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Migrations.IMigrator, Mdm16GuardedMigrator>();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Ignore domain events from EF model mapping
        modelBuilder.Ignore<DomainEvent>();

        // Apply entity configurations from current assembly
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        // Apply global query filters for soft deletion and multi-tenancy
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var clrType = entityType.ClrType;

            var isSoftDeletable = typeof(ISoftDeletable).IsAssignableFrom(clrType);
            var isTenantEntity = typeof(ITenantEntity).IsAssignableFrom(clrType);
            var isOptionalTenantEntity = typeof(IOptionalTenantEntity).IsAssignableFrom(clrType);

            if (isSoftDeletable || isTenantEntity || isOptionalTenantEntity)
            {
                var parameter = Expression.Parameter(clrType, "e");
                Expression? combinedFilter = null;

                if (isSoftDeletable)
                {
                    var isDeletedProperty = Expression.Property(parameter, nameof(ISoftDeletable.IsDeleted));
                    var softDeleteFilter = Expression.Equal(isDeletedProperty, Expression.Constant(false));
                    combinedFilter = softDeleteFilter;
                }

                if (isTenantEntity)
                {
                    // Dynamic instance-aware Filter: BypassTenantFilter || e.ClientId == CurrentTenantId
                    var tenantIdProperty = Expression.Property(parameter, nameof(ITenantEntity.ClientId));
                    
                    var contextExpr = Expression.Constant(this);

                    var bypassProp = Expression.Property(contextExpr, nameof(BypassTenantFilter));
                    var currentTenantIdProp = Expression.Property(contextExpr, nameof(CurrentTenantId));

                    var nullableTenantProperty = Expression.Convert(tenantIdProperty, typeof(Guid?));
                    var tenantMatch = Expression.Equal(nullableTenantProperty, currentTenantIdProp);

                    var tenantFilter = Expression.OrElse(bypassProp, tenantMatch);

                    combinedFilter = combinedFilter == null
                        ? tenantFilter
                        : Expression.AndAlso(combinedFilter, tenantFilter);
                }
                else if (isOptionalTenantEntity)
                {
                    // Dynamic instance-aware Filter: BypassTenantFilter || e.ClientId == null || e.ClientId == CurrentTenantId
                    var tenantIdProperty = Expression.Property(parameter, nameof(IOptionalTenantEntity.ClientId));
                    var contextExpr = Expression.Constant(this);

                    var bypassProp = Expression.Property(contextExpr, nameof(BypassTenantFilter));
                    var currentTenantIdProp = Expression.Property(contextExpr, nameof(CurrentTenantId));

                    var isFacilityDefault = Expression.Equal(tenantIdProperty, Expression.Constant(null, typeof(Guid?)));
                    var tenantMatch = Expression.Equal(tenantIdProperty, currentTenantIdProp);
                    var tenantFilter = Expression.OrElse(bypassProp, Expression.OrElse(isFacilityDefault, tenantMatch));

                    combinedFilter = combinedFilter == null
                        ? tenantFilter
                        : Expression.AndAlso(combinedFilter, tenantFilter);
                }

                if (combinedFilter != null)
                {
                    var lambda = Expression.Lambda(combinedFilter, parameter);
                    modelBuilder.Entity(clrType).HasQueryFilter(lambda);
                }
            }
        }
    }

    private void NormalizePolicyEntities()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            switch (entry.Entity)
            {
                case AllocationPolicy allocationPolicy:
                    allocationPolicy.PolicyScope = allocationPolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case PutawayStrategyRule putawayRule:
                    putawayRule.PolicyScope = putawayRule.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case PickingPolicy pickingPolicy:
                    pickingPolicy.PolicyScope = pickingPolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case SlottingPolicy slottingPolicy:
                    slottingPolicy.PolicyScope = slottingPolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case ProductAffinityPolicy affinityPolicy:
                    affinityPolicy.PolicyScope = affinityPolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case WavePolicy wavePolicy:
                    wavePolicy.PolicyScope = wavePolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case ReplenishmentPolicy replenishmentPolicy:
                    replenishmentPolicy.PolicyScope = replenishmentPolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
                case CycleCountPolicy cycleCountPolicy:
                    cycleCountPolicy.PolicyScope = cycleCountPolicy.ClientId.HasValue
                        ? Warehouse3PL.Domain.Enums.PolicyScope.ClientOverride
                        : Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault;
                    break;
            }
        }
    }
}
