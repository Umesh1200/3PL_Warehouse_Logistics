using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Schemas;

public interface ISchemaEngineService
{
    Task<ResolvedRegistryEnvelope> ResolveAuthorizedRegistryAsync(
        Guid? requestedFacilityId,
        Guid? requestedClientId,
        CancellationToken cancellationToken);

    Task<ResolvedSchemaEnvelope> ResolveEffectiveSchemaAsync(
        string entityName,
        Guid? requestedFacilityId,
        Guid? requestedClientId,
        CancellationToken cancellationToken);

    IReadOnlyList<EntitySchemaDto> ValidateAllShippedSchemasAndOverlays();
}

/// <summary>
/// ADR-007 v2 Authoritative Schema Engine (MDM26-S01, MDM26-S02, MDM26-S03).
/// Enforces DB-authoritative identity/scope/RBAC, caches immutable base schemas separately
/// from scoped effective schemas, applies deterministic Country -> Facility -> Tenant overlays,
/// prunes all 10 metadata surfaces, and computes MDM-1.5 epoch-backed SHA-256 ETags.
/// </summary>
public sealed class SchemaEngineService : ISchemaEngineService
{
    private const string BaseCacheKeyPrefix = "mdm26:base-schema:v2:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ICurrentUserContext _currentUser;
    private readonly IApplicationDbContext? _db;
    private readonly IMemoryCache? _memoryCache;
    private readonly IConfigurationConsistencyService? _consistencyService;

    public SchemaEngineService(
        ICurrentUserContext currentUser,
        IApplicationDbContext? db = null,
        IMemoryCache? memoryCache = null,
        IConfigurationConsistencyService? consistencyService = null)
    {
        _currentUser = currentUser;
        _db = db;
        _memoryCache = memoryCache;
        _consistencyService = consistencyService;
    }

    private sealed record ResolvedCallerContext(
        Guid UserId,
        UserType UserType,
        bool IsEffectiveSuperAdmin,
        bool HasSuperAdminRoleForCapabilityGate,
        Guid? EffectiveFacilityId,
        string? FacilityCode,
        string? CountryCode,
        Guid? EffectiveClientId,
        string? ClientAccountCode,
        IReadOnlyList<string> SortedRoles,
        HashSet<string> EffectivePermissions);

    public async Task<ResolvedRegistryEnvelope> ResolveAuthorizedRegistryAsync(
        Guid? requestedFacilityId,
        Guid? requestedClientId,
        CancellationToken cancellationToken)
    {
        var caller = await ResolveAndAuthorizeCallerScopeAsync(requestedFacilityId, requestedClientId, cancellationToken);
        var entries = new List<SchemaRegistryEntryDto>();

        foreach (var stem in SchemaSecurityCatalog.CanonicalSchemaKeys)
        {
            var baseSchema = LoadValidatedBaseSchema(stem);
            if (!CanCallerViewSchema(baseSchema, caller))
            {
                continue;
            }

            var pruned = ApplyOverlaysAndAuthorizationPruning(baseSchema, stem, caller).Schema;
            var actionIds = pruned.Actions.Select(a => a.Id).ToList();

            entries.Add(new SchemaRegistryEntryDto
            {
                EntityName = pruned.Name,
                Title = pruned.Title,
                PluralTitle = pruned.PluralTitle,
                Description = pruned.Description,
                Module = pruned.Module,
                ModuleOrder = pruned.ModuleOrder,
                DisplayOrder = pruned.DisplayOrder,
                Version = pruned.Version,
                Icon = pruned.Icon,
                Route = pruned.Route,
                ReadOnlyCatalog = pruned.ReadOnlyCatalog,
                Capabilities = new SchemaCapabilitiesDto
                {
                    CanView = true,
                    CanCreate = !pruned.ReadOnlyCatalog && !string.IsNullOrWhiteSpace(pruned.Endpoints.Create) && actionIds.Contains("create", StringComparer.OrdinalIgnoreCase),
                    CanEdit = !pruned.ReadOnlyCatalog && !string.IsNullOrWhiteSpace(pruned.Endpoints.Update) && actionIds.Contains("edit", StringComparer.OrdinalIgnoreCase),
                    CanDelete = !pruned.ReadOnlyCatalog && (!string.IsNullOrWhiteSpace(pruned.Endpoints.Delete) || actionIds.Any(id => id is "delete" or "deactivate" or "retire")),
                    HasEffectiveInspector = pruned.EffectiveEndpoint != null,
                    AuthorizedActions = actionIds
                }
            });
        }

        var ordered = entries
            .OrderBy(e => e.ModuleOrder)
            .ThenBy(e => e.DisplayOrder)
            .ThenBy(e => e.Title, StringComparer.Ordinal)
            .ToList();

        var epochsSig = await BuildEpochSignatureAsync(caller, cancellationToken);
        var registryVersionSig = string.Join(",", ordered.Select(e => $"{e.EntityName}:{e.Version}:{string.Join("+", e.Capabilities.AuthorizedActions)}"));
        var etag = ComputeSha256Hex(
            $"registry|v2|{EntitySchemaOverlayCatalog.CatalogRevision}|{BuildCallerSignature(caller)}|{epochsSig}|{registryVersionSig}");

        return new ResolvedRegistryEnvelope(ordered, etag);
    }

    public async Task<ResolvedSchemaEnvelope> ResolveEffectiveSchemaAsync(
        string entityName,
        Guid? requestedFacilityId,
        Guid? requestedClientId,
        CancellationToken cancellationToken)
    {
        var canonicalStem = SchemaSecurityCatalog.ResolveCanonicalResourceStem(entityName);
        var caller = await ResolveAndAuthorizeCallerScopeAsync(requestedFacilityId, requestedClientId, cancellationToken);
        var baseSchema = LoadValidatedBaseSchema(canonicalStem);

        if (!CanCallerViewSchema(baseSchema, caller))
        {
            throw new ForbiddenException(
                $"Caller does not have required permission '{baseSchema.Permissions.View}' or user-type eligibility to view schema for '{baseSchema.Name}'.");
        }

        var (effectiveSchema, overlayChain) = ApplyOverlaysAndAuthorizationPruning(baseSchema, canonicalStem, caller);
        var epochsSig = await BuildEpochSignatureAsync(caller, cancellationToken);
        var etag = ComputeSha256Hex(
            $"schema|v2|{canonicalStem}|{effectiveSchema.Version}|{overlayChain}|{BuildCallerSignature(caller)}|{epochsSig}");

        return new ResolvedSchemaEnvelope(effectiveSchema, etag);
    }

    public IReadOnlyList<EntitySchemaDto> ValidateAllShippedSchemasAndOverlays()
    {
        var validated = new List<EntitySchemaDto>();
        foreach (var stem in SchemaSecurityCatalog.CanonicalSchemaKeys)
        {
            var baseSchema = LoadValidatedBaseSchema(stem);
            // Validate every built-in country, facility, and tenant overlay against this base schema
            _ = EntitySchemaOverlayCatalog.ApplyOverlays(baseSchema, stem, "NP", "FAC-KTM1", "APEX-001");
            _ = EntitySchemaOverlayCatalog.ApplyOverlays(baseSchema, stem, "US", "FAC-ORD1", "APEX-001");
            validated.Add(baseSchema);
        }
        return validated;
    }

    private (EntitySchemaDto Schema, string OverlayChain) ApplyOverlaysAndAuthorizationPruning(
        EntitySchemaDto immutableBaseSchema,
        string canonicalStem,
        ResolvedCallerContext caller)
    {
        // Step 1: Apply deterministic Country -> Facility -> Tenant presentation overlays
        var (overlaid, overlayChain) = EntitySchemaOverlayCatalog.ApplyOverlays(
            immutableBaseSchema,
            canonicalStem,
            caller.CountryCode,
            caller.FacilityCode,
            caller.ClientAccountCode);

        // Step 2: Role & UserType pruning (presentation overlays NEVER run after pruning and can NEVER restore pruned capabilities)
        var callerTypeStr = caller.UserType.ToString();
        var readableFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prunedFields = new List<FieldDefinitionDto>(overlaid.Fields.Count);

        foreach (var field in overlaid.Fields)
        {
            // Surface 1: Field-level read eligibility (UserType + ReadPermission)
            if (field.AllowedUserTypes is { Count: > 0 } &&
                !field.AllowedUserTypes.Any(ut => string.Equals(ut, callerTypeStr, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(field.ReadPermission) && !HasEffectivePermission(caller, field.ReadPermission))
            {
                continue;
            }

            bool isReadOnly = field.ReadOnly || overlaid.ReadOnlyCatalog;

            if (field.SuperAdminOnlyWrite && !caller.IsEffectiveSuperAdmin)
            {
                isReadOnly = true;
            }

            if (field.StaffOnlyWrite && caller.UserType != UserType.Staff)
            {
                isReadOnly = true;
            }

            if (!string.IsNullOrWhiteSpace(field.WritePermission) && !HasEffectivePermission(caller, field.WritePermission))
            {
                isReadOnly = true;
            }

            var nextField = field with { ReadOnly = isReadOnly };

            // Client tenant isolation & FacilityDefault Staff-only policy rule
            if (caller.UserType == UserType.Client)
            {
                if (string.Equals(nextField.Name, "clientId", StringComparison.OrdinalIgnoreCase) && caller.EffectiveClientId.HasValue)
                {
                    nextField = nextField with
                    {
                        DefaultValue = caller.EffectiveClientId.Value.ToString(),
                        Required = true,
                        ReadOnly = true
                    };
                }
                else if (overlaid.ScopeRequirement?.FacilityDefaultStaffOnly == true &&
                         string.Equals(nextField.Name, "policyScope", StringComparison.OrdinalIgnoreCase))
                {
                    nextField = nextField with
                    {
                        DefaultValue = "ClientOverride",
                        ReadOnly = true,
                        Options = nextField.Options?.Where(o => string.Equals(o.Value?.ToString(), "ClientOverride", StringComparison.OrdinalIgnoreCase)).ToList()
                    };
                }
            }

            // Surface 7: Nested Repeater field pruning
            if (nextField.Repeater != null)
            {
                var prunedSubFields = new List<FieldDefinitionDto>();
                foreach (var sub in nextField.Repeater.Fields)
                {
                    if (sub.AllowedUserTypes is { Count: > 0 } &&
                        !sub.AllowedUserTypes.Any(ut => string.Equals(ut, callerTypeStr, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(sub.ReadPermission) && !HasEffectivePermission(caller, sub.ReadPermission))
                    {
                        continue;
                    }

                    var subReadOnly = sub.ReadOnly || isReadOnly ||
                                      (sub.SuperAdminOnlyWrite && !caller.IsEffectiveSuperAdmin) ||
                                      (sub.StaffOnlyWrite && caller.UserType != UserType.Staff) ||
                                      (!string.IsNullOrWhiteSpace(sub.WritePermission) && !HasEffectivePermission(caller, sub.WritePermission));
                    prunedSubFields.Add(sub with { ReadOnly = subReadOnly });
                }

                if (prunedSubFields.Count == 0)
                {
                    continue;
                }

                nextField = nextField with
                {
                    Repeater = nextField.Repeater with { Fields = prunedSubFields }
                };
            }

            readableFieldNames.Add(nextField.Name);
            prunedFields.Add(nextField);
        }

        // Second pass on fields: sanitize Lookup/TreeSelect/VisibleWhen/ReadOnlyWhen references to any pruned field
        for (int i = 0; i < prunedFields.Count; i++)
        {
            var f = prunedFields[i];
            var nextLookup = f.Lookup;
            if (nextLookup?.DependsOnField != null && !readableFieldNames.Contains(nextLookup.DependsOnField))
            {
                nextLookup = nextLookup with { DependsOnField = null, DependsOnQueryParam = null };
            }

            var nextTree = f.TreeSelect;
            if (nextTree?.DependsOnField != null && !readableFieldNames.Contains(nextTree.DependsOnField))
            {
                nextTree = nextTree with { DependsOnField = null, DependsOnQueryParam = null };
            }

            var nextVisibleWhen = f.VisibleWhen != null && ConditionReferencesOnlyReadableFields(f.VisibleWhen, readableFieldNames)
                ? f.VisibleWhen
                : null;

            var nextReadOnlyWhen = f.ReadOnlyWhen != null && ConditionReferencesOnlyReadableFields(f.ReadOnlyWhen, readableFieldNames)
                ? f.ReadOnlyWhen
                : null;

            prunedFields[i] = f with
            {
                Lookup = nextLookup,
                TreeSelect = nextTree,
                VisibleWhen = nextVisibleWhen,
                ReadOnlyWhen = nextReadOnlyWhen
            };
        }

        // Surface 2: List columns pruning
        var prunedColumns = overlaid.Views.List.Columns
            .Where(c => readableFieldNames.Contains(c.Field))
            .ToList();

        // Surface 4: Search fields pruning
        var prunedSearchFields = overlaid.Views.List.SearchFields?
            .Where(sf => readableFieldNames.Contains(sf))
            .ToList();

        // Surface 6: Sort definition pruning
        var prunedDefaultSort = overlaid.Views.List.DefaultSort;
        if (prunedDefaultSort != null && !readableFieldNames.Contains(prunedDefaultSort.Field))
        {
            var fallbackCol = prunedColumns.FirstOrDefault(c => c.Sortable == true)?.Field ?? overlaid.PrimaryKey;
            prunedDefaultSort = new DefaultSortDto { Field = fallbackCol, Direction = "asc" };
        }

        // Surface 3: Form sections pruning (plus customWidget section pruning when unwritable/unauthorized)
        FormViewDefinitionDto? prunedFormView = null;
        if (overlaid.Views.Form != null)
        {
            var sections = new List<FormSectionDefinitionDto>();
            foreach (var sec in overlaid.Views.Form.Sections)
            {
                var secFields = sec.Fields.Where(readableFieldNames.Contains).ToList();
                var hasWidget = !string.IsNullOrWhiteSpace(sec.CustomWidget) || !string.IsNullOrWhiteSpace(sec.EditOnlyCustomWidget);
                if (secFields.Count > 0 || hasWidget)
                {
                    sections.Add(sec with { Fields = secFields });
                }
            }
            prunedFormView = overlaid.Views.Form with { Sections = sections };
        }

        // Surface 5: Structured filter definitions pruning
        var prunedFilters = overlaid.Filters?
            .Where(fl => string.IsNullOrWhiteSpace(fl.FieldRef) || readableFieldNames.Contains(fl.FieldRef))
            .Where(fl => !(caller.UserType == UserType.Client && string.Equals(fl.QueryParam, "clientId", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        // Surface 9: Actions & workflow condition pruning
        var canCreate = CanCallerPerformCapability(
            overlaid,
            caller,
            overlaid.Permissions.Create,
            overlaid.Permissions.AlternateCreatePermissions,
            overlaid.ScopeRequirement?.CreateSuperAdminOnly == true);

        var canEdit = CanCallerPerformCapability(
            overlaid,
            caller,
            overlaid.Permissions.Edit,
            overlaid.Permissions.AlternateEditPermissions,
            overlaid.ScopeRequirement?.EditSuperAdminOnly == true);

        var canDelete = CanCallerPerformCapability(
            overlaid,
            caller,
            overlaid.Permissions.Delete,
            overlaid.Permissions.AlternateDeletePermissions,
            overlaid.ScopeRequirement?.DeleteSuperAdminOnly == true);

        var prunedActions = new List<ActionDefinitionDto>();
        foreach (var action in overlaid.Actions)
        {
            if (action.SuperAdminOnly && !caller.HasSuperAdminRoleForCapabilityGate)
            {
                continue;
            }

            if (action.AllowedUserTypes is { Count: > 0 } &&
                !action.AllowedUserTypes.Any(ut => string.Equals(ut, callerTypeStr, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (string.Equals(action.Id, "create", StringComparison.OrdinalIgnoreCase) && !canCreate)
            {
                continue;
            }

            if (string.Equals(action.Id, "edit", StringComparison.OrdinalIgnoreCase) && !canEdit)
            {
                continue;
            }

            if (!HasActionPermission(caller, action.Permission, action.AlternatePermissions))
            {
                continue;
            }

            // Fail closed if an action's WorkflowCondition or DisabledWhen references an unauthorized/pruned field
            if (action.WorkflowCondition != null && !ConditionReferencesOnlyReadableFields(action.WorkflowCondition, readableFieldNames))
            {
                continue;
            }

            if (action.DisabledWhen != null && !ConditionReferencesOnlyReadableFields(action.DisabledWhen, readableFieldNames))
            {
                continue;
            }

            prunedActions.Add(action);
        }

        // Prune EmptyState CTA label if create is unauthorized
        var emptyState = overlaid.Views.List.EmptyState;
        if (emptyState != null && !prunedActions.Any(a => string.Equals(a.Id, "create", StringComparison.OrdinalIgnoreCase)))
        {
            emptyState = emptyState with { ActionLabel = null };
        }

        // Clear mutation endpoints that caller is unauthorized to invoke
        var prunedEndpoints = overlaid.Endpoints with
        {
            Create = canCreate ? overlaid.Endpoints.Create : null,
            Update = canEdit ? overlaid.Endpoints.Update : null,
            Delete = canDelete ? overlaid.Endpoints.Delete : null
        };

        var prunedSchema = overlaid with
        {
            Endpoints = prunedEndpoints,
            Fields = prunedFields,
            Filters = prunedFilters,
            Views = new SchemaViewsDto
            {
                List = overlaid.Views.List with
                {
                    Columns = prunedColumns,
                    SearchFields = prunedSearchFields,
                    DefaultSort = prunedDefaultSort,
                    EmptyState = emptyState
                },
                Form = prunedFormView
            },
            Actions = prunedActions
        };

        return (prunedSchema, overlayChain);
    }

    private async Task<ResolvedCallerContext> ResolveAndAuthorizeCallerScopeAsync(
        Guid? requestedFacilityId,
        Guid? requestedClientId,
        CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(requestedFacilityId, nameof(requestedFacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(requestedClientId, nameof(requestedClientId));

        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
        {
            throw new UnauthorizedException("Authentication is required to access administration schemas.");
        }

        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are prohibited from accessing administration schemas.");
        }

        // Pure in-memory unit test fallback ONLY when DbContext was not supplied
        if (_db == null)
        {
            if (_currentUser.RequestedFacilityId.HasValue && requestedFacilityId.HasValue &&
                _currentUser.RequestedFacilityId.Value != requestedFacilityId.Value)
            {
                throw new ValidationException("facilityId", "Requested facility query parameter conflicts with X-Facility-Id header.");
            }

            if (_currentUser.RequestedTenantId.HasValue && requestedClientId.HasValue &&
                _currentUser.RequestedTenantId.Value != requestedClientId.Value)
            {
                throw new ValidationException("clientId", "Requested client query parameter conflicts with X-Tenant-Id header.");
            }

            var userType = _currentUser.UserType ?? UserType.Staff;
            var roles = _currentUser.Roles.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
            var isSuper = userType == UserType.Staff && _currentUser.IsSuperAdmin;
            var hasSuperRole = userType == UserType.Staff && (_currentUser.IsSuperAdmin || _currentUser.IsInRole(SystemRoles.SuperAdmin));
            var perms = new HashSet<string>(_currentUser.Permissions, StringComparer.OrdinalIgnoreCase);

            return new ResolvedCallerContext(
                _currentUser.UserId.Value,
                userType,
                isSuper,
                hasSuperRole,
                requestedFacilityId ?? _currentUser.RequestedFacilityId ?? _currentUser.FacilityId,
                null,
                null,
                requestedClientId ?? _currentUser.RequestedTenantId ?? _currentUser.TenantId,
                null,
                roles,
                perms);
        }

        // Authoritative PostgreSQL verification via PartnerMasterAuthorization
        var partnerAuth = new PartnerMasterAuthorization(_db, _currentUser);
        var verified = await partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);

        if (verified.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are prohibited from accessing administration schemas.");
        }

        // Enforce header consistency
        partnerAuth.EnsureNoConflictingFacilityHeader(requestedFacilityId);
        partnerAuth.EnsureNoConflictingTenantHeader(requestedClientId);

        bool isEffectiveSuperAdmin = verified.IsSuperAdmin && _currentUser.IsInRole(SystemRoles.SuperAdmin);

        // Intersect DB permissions with current token permissions for non-SuperAdmin callers (consistent with PartnerMasterAuthorization)
        var effectivePermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (isEffectiveSuperAdmin)
        {
            foreach (var p in Permissions.GetAllPermissions())
            {
                effectivePermissions.Add(p);
            }
        }
        else
        {
            foreach (var dbPerm in verified.Permissions)
            {
                if (_currentUser.HasPermission(dbPerm))
                {
                    effectivePermissions.Add(dbPerm);
                }
            }
        }

        var dbRoleNames = await _db.UserRoles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(ur => ur.UserId == verified.UserId)
            .Select(ur => ur.Role.RoleName)
            .OrderBy(r => r)
            .ToListAsync(cancellationToken);

        Guid? effectiveFacilityId = requestedFacilityId ?? _currentUser.RequestedFacilityId ?? verified.AssignedFacilityId ?? _currentUser.FacilityId;
        Guid? effectiveClientId = requestedClientId ?? _currentUser.RequestedTenantId;

        if (verified.UserType == UserType.Staff)
        {
            if (!isEffectiveSuperAdmin && verified.AssignedFacilityId.HasValue)
            {
                if (effectiveFacilityId.HasValue && effectiveFacilityId.Value != verified.AssignedFacilityId.Value)
                {
                    throw new ForbiddenException(
                        $"Staff user is confined to assigned facility '{verified.AssignedFacilityId.Value}' and cannot request schema scope for facility '{effectiveFacilityId.Value}'.");
                }
                effectiveFacilityId = verified.AssignedFacilityId.Value;
            }

            if (effectiveClientId.HasValue)
            {
                var clientExists = await _db.Clients
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == effectiveClientId.Value && !c.IsDeleted, cancellationToken);

                if (!clientExists)
                {
                    throw new EntityNotFoundException("Client", effectiveClientId.Value);
                }

                if (!isEffectiveSuperAdmin)
                {
                    if (!verified.AssignedFacilityId.HasValue)
                    {
                        throw new ForbiddenException("Non-SuperAdmin staff user requires an assigned facility to access client-scoped schemas.");
                    }

                    var hasFacilityLink = await _db.ClientFacilityAccesses
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(cfa => cfa.ClientId == effectiveClientId.Value &&
                                         cfa.FacilityId == verified.AssignedFacilityId.Value &&
                                         cfa.Status == FacilityAccessStatus.Active,
                            cancellationToken);

                    if (!hasFacilityLink)
                    {
                        throw new ForbiddenException(
                            $"Client '{effectiveClientId.Value}' does not have active facility access in staff facility '{verified.AssignedFacilityId.Value}'.");
                    }
                }
            }
        }
        else if (verified.UserType == UserType.Client)
        {
            if (!verified.AssignedClientId.HasValue || verified.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client user has no assigned tenant in database.");
            }

            if (_currentUser.TenantId.HasValue && _currentUser.TenantId.Value != verified.AssignedClientId.Value)
            {
                throw new ForbiddenException("Token tenant claim does not match authoritative database client assignment.");
            }

            if (effectiveClientId.HasValue && effectiveClientId.Value != verified.AssignedClientId.Value)
            {
                throw new ForbiddenException("Client users cannot access metadata schemas for another tenant.");
            }

            effectiveClientId = verified.AssignedClientId.Value;

            if (effectiveFacilityId.HasValue)
            {
                var hasActiveFacilityAccess = await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(cfa => cfa.ClientId == effectiveClientId.Value &&
                                     cfa.FacilityId == effectiveFacilityId.Value &&
                                     cfa.Status == FacilityAccessStatus.Active,
                        cancellationToken);

                if (!hasActiveFacilityAccess)
                {
                    throw new ForbiddenException(
                        $"Client '{effectiveClientId.Value}' does not have active access to facility '{effectiveFacilityId.Value}'.");
                }
            }
        }

        string? facilityCode = null;
        string? countryCode = null;
        if (effectiveFacilityId.HasValue)
        {
            var facMeta = await _db.Facilities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(f => f.Id == effectiveFacilityId.Value && !f.IsDeleted)
                .Select(f => new { f.FacilityCode, f.CountryCode })
                .FirstOrDefaultAsync(cancellationToken);

            if (facMeta == null && requestedFacilityId.HasValue)
            {
                throw new EntityNotFoundException("Facility", effectiveFacilityId.Value);
            }

            facilityCode = facMeta?.FacilityCode;
            countryCode = facMeta?.CountryCode;
        }

        string? clientAccountCode = null;
        if (effectiveClientId.HasValue)
        {
            var clientMeta = await _db.Clients
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.Id == effectiveClientId.Value && !c.IsDeleted)
                .Select(c => new { c.AccountCode, c.BillingCountryCode })
                .FirstOrDefaultAsync(cancellationToken);

            clientAccountCode = clientMeta?.AccountCode;
            countryCode ??= clientMeta?.BillingCountryCode;
        }

        return new ResolvedCallerContext(
            verified.UserId,
            verified.UserType,
            isEffectiveSuperAdmin,
            isEffectiveSuperAdmin,
            effectiveFacilityId,
            facilityCode,
            countryCode,
            effectiveClientId,
            clientAccountCode,
            dbRoleNames,
            effectivePermissions);
    }

    private EntitySchemaDto LoadValidatedBaseSchema(string canonicalStem)
    {
        var cacheKey = $"{BaseCacheKeyPrefix}{canonicalStem}";
        if (_memoryCache != null && _memoryCache.TryGetValue<EntitySchemaDto>(cacheKey, out var cached) && cached != null)
        {
            return cached;
        }

        var jsonContent = LoadSchemaJsonFromAllowlistedStem(canonicalStem);
        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            throw new EntityNotFoundException("EntitySchema", canonicalStem);
        }

        var parsed = JsonSerializer.Deserialize<EntitySchemaDto>(jsonContent, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize schema '{canonicalStem}'.");

        SchemaSecurityCatalog.ValidateSchemaDefinition(parsed);

        if (_memoryCache != null)
        {
            _memoryCache.Set(cacheKey, parsed, new MemoryCacheEntryOptions
            {
                Size = 1,
                SlidingExpiration = TimeSpan.FromHours(6)
            });
        }

        return parsed;
    }

    private static string? LoadSchemaJsonFromAllowlistedStem(string allowlistedStem)
    {
        if (!SchemaSecurityCatalog.CanonicalSchemaKeys.Contains(allowlistedStem, StringComparer.Ordinal))
        {
            throw new EntityNotFoundException("EntitySchema", allowlistedStem);
        }

        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(r => r.EndsWith($"Schemas.{allowlistedStem}.json", StringComparison.OrdinalIgnoreCase));

        if (resourceName != null)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }

        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Schemas", $"{allowlistedStem}.json"),
            Path.Combine(baseDir, "..", "..", "..", "..", "Core", "Warehouse3PL.Application", "Schemas", $"{allowlistedStem}.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "Core", "Warehouse3PL.Application", "Schemas", $"{allowlistedStem}.json"),
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }

        return null;
    }

    private async Task<string> BuildEpochSignatureAsync(ResolvedCallerContext caller, CancellationToken ct)
    {
        if (_consistencyService == null && _db == null)
        {
            return "epochs=0:0:0:0";
        }

        long globalEpoch = await ReadEpochAsync(ConfigurationScopeType.Global, "GLOBAL", ct);
        long countryEpoch = !string.IsNullOrWhiteSpace(caller.CountryCode)
            ? await ReadEpochAsync(ConfigurationScopeType.Country, caller.CountryCode.Trim().ToUpperInvariant(), ct)
            : 0L;
        long facilityEpoch = caller.EffectiveFacilityId.HasValue
            ? await ReadEpochAsync(ConfigurationScopeType.Facility, caller.EffectiveFacilityId.Value.ToString("D").ToUpperInvariant(), ct)
            : 0L;
        long clientEpoch = caller.EffectiveClientId.HasValue
            ? await ReadEpochAsync(ConfigurationScopeType.Client, caller.EffectiveClientId.Value.ToString("D").ToUpperInvariant(), ct)
            : 0L;

        return $"epochs={globalEpoch}:{countryEpoch}:{facilityEpoch}:{clientEpoch}";
    }

    private async Task<long> ReadEpochAsync(ConfigurationScopeType scopeType, string scopeKey, CancellationToken ct)
    {
        if (_consistencyService != null)
        {
            return await _consistencyService.GetAuthoritativeEpochAsync(scopeType, scopeKey, ct);
        }

        if (_db == null)
        {
            return 0L;
        }

        var normalized = scopeKey.Trim().ToUpperInvariant();
        var row = await _db.ConfigurationScopeEpochs
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.ScopeType == scopeType && e.ScopeKey == normalized, ct);
        return row?.CurrentEpoch ?? 0L;
    }

    private static bool CanCallerViewSchema(EntitySchemaDto schema, ResolvedCallerContext caller)
    {
        if (caller.UserType == UserType.Driver)
        {
            return false;
        }

        if (schema.ScopeRequirement?.AllowedUserTypes is { Count: > 0 } &&
            !schema.ScopeRequirement.AllowedUserTypes.Any(ut =>
                string.Equals(ut, caller.UserType.ToString(), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return HasActionPermission(caller, schema.Permissions.View, schema.Permissions.AlternateViewPermissions);
    }

    private static bool CanCallerPerformCapability(
        EntitySchemaDto schema,
        ResolvedCallerContext caller,
        string? primaryPermission,
        IReadOnlyList<string>? alternatePermissions,
        bool superAdminOnly)
    {
        if (schema.ReadOnlyCatalog)
        {
            return false;
        }

        if (superAdminOnly && !caller.HasSuperAdminRoleForCapabilityGate)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(primaryPermission) && (alternatePermissions == null || alternatePermissions.Count == 0))
        {
            return false;
        }

        return HasActionPermission(caller, primaryPermission, alternatePermissions);
    }

    private static bool HasActionPermission(
        ResolvedCallerContext caller,
        string? primaryPermission,
        IReadOnlyList<string>? alternatePermissions)
    {
        if (caller.IsEffectiveSuperAdmin)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(primaryPermission) && (alternatePermissions == null || alternatePermissions.Count == 0))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(primaryPermission) && HasEffectivePermission(caller, primaryPermission))
        {
            return true;
        }

        if (alternatePermissions != null)
        {
            foreach (var alt in alternatePermissions)
            {
                if (HasEffectivePermission(caller, alt))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasEffectivePermission(ResolvedCallerContext caller, string permission) =>
        caller.IsEffectiveSuperAdmin || caller.EffectivePermissions.Contains(permission);

    private static bool ConditionReferencesOnlyReadableFields(
        SchemaConditionDto condition,
        HashSet<string> readableFields)
    {
        if (!string.IsNullOrWhiteSpace(condition.Field) && !readableFields.Contains(condition.Field))
        {
            return false;
        }

        if (condition.All != null && condition.All.Any(c => !readableFields.Contains(c.Field)))
        {
            return false;
        }

        if (condition.Any != null && condition.Any.Any(c => !readableFields.Contains(c.Field)))
        {
            return false;
        }

        return true;
    }

    private static string BuildCallerSignature(ResolvedCallerContext caller)
    {
        var sortedPerms = caller.EffectivePermissions.OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
        return $"{caller.UserId:D}|{caller.UserType}|{caller.IsEffectiveSuperAdmin}|{string.Join(",", caller.SortedRoles)}|{string.Join(",", sortedPerms)}|fac={caller.EffectiveFacilityId?.ToString("D") ?? "none"}|ctry={caller.CountryCode ?? "none"}|cli={caller.EffectiveClientId?.ToString("D") ?? "none"}";
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }
}
