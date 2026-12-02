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

    private static readonly HashSet<string> GlobalReferenceSchemaKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "countryprofile",
        "currencymaster",
        "timezoneprofile",
        "uomdefinition",
        "countrycompliancepolicy",
        "fxrate",
        "holidaycalendar",
        "legalentity"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ICurrentUserContext _currentUser;
    private readonly IApplicationDbContext _db;
    private readonly IMemoryCache? _memoryCache;
    private readonly IConfigurationConsistencyService? _consistencyService;

    public SchemaEngineService(
        ICurrentUserContext currentUser,
        IApplicationDbContext db,
        IMemoryCache? memoryCache = null,
        IConfigurationConsistencyService? consistencyService = null)
    {
        _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _memoryCache = memoryCache;
        _consistencyService = consistencyService;
    }

    private sealed record ResolvedCallerContext(
        Guid UserId,
        UserType UserType,
        bool IsEffectiveSuperAdmin,
        bool HasSuperAdminRoleForCapabilityGate,
        bool HasAuthoritativeFacilityScope,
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
            if (!CanCallerAccessSchemaScope(stem, caller) || !CanCallerViewSchema(baseSchema, caller))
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

        if (!CanCallerAccessSchemaScope(canonicalStem, caller))
        {
            throw new ForbiddenException(
                $"Non-SuperAdmin staff user requires an assigned active facility to access facility-scoped schema '{baseSchema.Name}'.");
        }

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

                // Second pass on repeater sub-fields: fail closed when governing fields were pruned
                var subReadableNames = prunedSubFields.Select(sf => sf.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var combinedReadable = new HashSet<string>(readableFieldNames, StringComparer.OrdinalIgnoreCase);
                combinedReadable.UnionWith(subReadableNames);
                var sanitizedSubFields = new List<FieldDefinitionDto>(prunedSubFields.Count);
                foreach (var sub in prunedSubFields)
                {
                    if (sub.VisibleWhen != null && !ConditionReferencesOnlyReadableFields(sub.VisibleWhen, combinedReadable))
                    {
                        continue;
                    }
                    if (sub.Lookup?.DependsOnField != null && !combinedReadable.Contains(sub.Lookup.DependsOnField))
                    {
                        continue;
                    }
                    if (sub.TreeSelect?.DependsOnField != null && !combinedReadable.Contains(sub.TreeSelect.DependsOnField))
                    {
                        continue;
                    }
                    var nextSubReadOnly = sub.ReadOnly;
                    var nextSubReadOnlyWhen = sub.ReadOnlyWhen;
                    if (nextSubReadOnlyWhen != null && !ConditionReferencesOnlyReadableFields(nextSubReadOnlyWhen, combinedReadable))
                    {
                        nextSubReadOnly = true;
                        nextSubReadOnlyWhen = null;
                    }
                    sanitizedSubFields.Add(sub with { ReadOnly = nextSubReadOnly, ReadOnlyWhen = nextSubReadOnlyWhen });
                }

                if (sanitizedSubFields.Count == 0)
                {
                    continue;
                }

                nextField = nextField with
                {
                    Repeater = nextField.Repeater with { Fields = sanitizedSubFields }
                };
            }

            readableFieldNames.Add(nextField.Name);
            prunedFields.Add(nextField);
        }

        // Fixed-point second pass on top-level fields: fail closed when governing fields are pruned
        bool changed;
        do
        {
            changed = false;
            var nextList = new List<FieldDefinitionDto>(prunedFields.Count);
            foreach (var f in prunedFields)
            {
                if (f.VisibleWhen != null && !ConditionReferencesOnlyReadableFields(f.VisibleWhen, readableFieldNames))
                {
                    readableFieldNames.Remove(f.Name);
                    changed = true;
                    continue;
                }
                if (f.Lookup?.DependsOnField != null && !readableFieldNames.Contains(f.Lookup.DependsOnField))
                {
                    readableFieldNames.Remove(f.Name);
                    changed = true;
                    continue;
                }
                if (f.TreeSelect?.DependsOnField != null && !readableFieldNames.Contains(f.TreeSelect.DependsOnField))
                {
                    readableFieldNames.Remove(f.Name);
                    changed = true;
                    continue;
                }

                var nextReadOnly = f.ReadOnly;
                var nextReadOnlyWhen = f.ReadOnlyWhen;
                if (nextReadOnlyWhen != null && !ConditionReferencesOnlyReadableFields(nextReadOnlyWhen, readableFieldNames))
                {
                    nextReadOnly = true;
                    nextReadOnlyWhen = null;
                }

                nextList.Add(f with
                {
                    ReadOnly = nextReadOnly,
                    ReadOnlyWhen = nextReadOnlyWhen
                });
            }
            prunedFields = nextList;
        } while (changed);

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

        // Surface 3: Form sections pruning (plus customWidget section pruning when unwritable/unauthorized)
        FormViewDefinitionDto? prunedFormView = null;
        if (overlaid.Views.Form != null)
        {
            var sections = new List<FormSectionDefinitionDto>();
            foreach (var sec in overlaid.Views.Form.Sections)
            {
                var secFields = sec.Fields.Where(readableFieldNames.Contains).ToList();
                var customWidgetAllowed = !string.IsNullOrWhiteSpace(sec.CustomWidget) &&
                                          CanRenderCustomWidget(sec.CustomWidget, caller, overlaid, canEdit, isEditOnly: false);
                var editOnlyWidgetAllowed = !string.IsNullOrWhiteSpace(sec.EditOnlyCustomWidget) &&
                                            CanRenderCustomWidget(sec.EditOnlyCustomWidget, caller, overlaid, canEdit, isEditOnly: true);

                var nextSec = sec with
                {
                    Fields = secFields,
                    CustomWidget = customWidgetAllowed ? sec.CustomWidget : null,
                    EditOnlyCustomWidget = editOnlyWidgetAllowed ? sec.EditOnlyCustomWidget : null
                };

                if (secFields.Count > 0 || customWidgetAllowed || editOnlyWidgetAllowed)
                {
                    sections.Add(nextSec);
                }
            }
            prunedFormView = overlaid.Views.Form with { Sections = sections };
        }

        // Surface 5: Structured filter definitions pruning (fail closed when FieldRef missing or pruned)
        var prunedFilters = overlaid.Filters?
            .Where(fl => !string.IsNullOrWhiteSpace(fl.FieldRef) && readableFieldNames.Contains(fl.FieldRef))
            .Where(fl => !(caller.UserType == UserType.Client && string.Equals(fl.QueryParam, "clientId", StringComparison.OrdinalIgnoreCase)))
            .ToList();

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

            if ((string.Equals(action.Id, "delete", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action.Id, "deactivate", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action.Id, "retire", StringComparison.OrdinalIgnoreCase)) && !canDelete)
            {
                continue;
            }

            if ((string.Equals(action.Id, "lock", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action.Id, "unlock", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action.Id, "activate", StringComparison.OrdinalIgnoreCase)) && !canEdit)
            {
                continue;
            }

            var isViewAction = string.Equals(action.Id, "view", StringComparison.OrdinalIgnoreCase);
            if (!isViewAction && !HasActionPermission(caller, action.Permission, action.AlternatePermissions, failClosedWhenUnset: true))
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
        PolicyMasterAuthorization.RejectEmptyScopeGuid(_currentUser.RequestedFacilityId, "X-Facility-Id");
        PolicyMasterAuthorization.RejectEmptyScopeGuid(_currentUser.RequestedTenantId, "X-Tenant-Id");
        PolicyMasterAuthorization.RejectEmptyScopeGuid(_currentUser.FacilityId, "facility_id");
        PolicyMasterAuthorization.RejectEmptyScopeGuid(_currentUser.TenantId, "client_id");

        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
        {
            throw new UnauthorizedException("Authentication is required to access administration schemas.");
        }

        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are prohibited from accessing administration schemas.");
        }

        // Authoritative PostgreSQL verification via PartnerMasterAuthorization (never falls back to claims-only)
        var partnerAuth = new PartnerMasterAuthorization(_db, _currentUser);
        var verified = await partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);

        if (verified.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are prohibited from accessing administration schemas.");
        }

        // Enforce header vs query/route consistency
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

        Guid? effectiveFacilityId = null;
        Guid? effectiveClientId = requestedClientId ?? _currentUser.RequestedTenantId;
        bool hasAuthoritativeFacilityScope = false;

        if (verified.UserType == UserType.Staff)
        {
            if (isEffectiveSuperAdmin)
            {
                effectiveFacilityId = requestedFacilityId ?? _currentUser.RequestedFacilityId ?? verified.AssignedFacilityId ?? _currentUser.FacilityId;
                hasAuthoritativeFacilityScope = true;
            }
            else if (verified.AssignedFacilityId.HasValue && verified.AssignedFacilityId.Value != Guid.Empty)
            {
                partnerAuth.EnsureNoConflictingFacilityHeader(verified.AssignedFacilityId.Value);

                if (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != verified.AssignedFacilityId.Value)
                {
                    throw new ForbiddenException(
                        $"Token facility claim '{_currentUser.FacilityId.Value}' does not match authoritative database facility assignment '{verified.AssignedFacilityId.Value}'.");
                }

                if (requestedFacilityId.HasValue && requestedFacilityId.Value != verified.AssignedFacilityId.Value)
                {
                    throw new ForbiddenException(
                        $"Staff user is confined to assigned facility '{verified.AssignedFacilityId.Value}' and cannot request schema scope for facility '{requestedFacilityId.Value}'.");
                }

                effectiveFacilityId = verified.AssignedFacilityId.Value;
                hasAuthoritativeFacilityScope = true;
            }
            else
            {
                // Non-SuperAdmin Staff without DB AssignedFacilityId: never fall back to token facility claims
                if (requestedFacilityId.HasValue || _currentUser.RequestedFacilityId.HasValue || _currentUser.FacilityId.HasValue)
                {
                    throw new ForbiddenException(
                        "Non-SuperAdmin staff user has no assigned facility in database and cannot claim or request facility scope.");
                }

                if (effectiveClientId.HasValue)
                {
                    throw new ForbiddenException(
                        "Non-SuperAdmin staff user requires an assigned facility in database to access client-scoped schemas.");
                }

                effectiveFacilityId = null;
                hasAuthoritativeFacilityScope = false;
            }

            if (effectiveClientId.HasValue)
            {
                var clientActive = await _db.Clients
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == effectiveClientId.Value && !c.IsDeleted && c.Status == ClientStatus.Active, cancellationToken);

                if (!clientActive)
                {
                    throw new ForbiddenException($"Client '{effectiveClientId.Value}' is inactive, deleted, or does not exist.");
                }

                if (!isEffectiveSuperAdmin)
                {
                    var hasFacilityLink = await _db.ClientFacilityAccesses
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(cfa => cfa.ClientId == effectiveClientId.Value &&
                                         cfa.FacilityId == verified.AssignedFacilityId!.Value &&
                                         cfa.Status == FacilityAccessStatus.Active,
                            cancellationToken);

                    if (!hasFacilityLink)
                    {
                        throw new ForbiddenException(
                            $"Client '{effectiveClientId.Value}' does not have active facility access in staff facility '{verified.AssignedFacilityId!.Value}'.");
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

            var clientActive = await _db.Clients
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(c => c.Id == effectiveClientId.Value && !c.IsDeleted && c.Status == ClientStatus.Active, cancellationToken);

            if (!clientActive)
            {
                throw new ForbiddenException($"Assigned client '{effectiveClientId.Value}' is inactive or deleted.");
            }

            effectiveFacilityId = requestedFacilityId ?? _currentUser.RequestedFacilityId ?? _currentUser.FacilityId;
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
                hasAuthoritativeFacilityScope = true;
            }
            else
            {
                hasAuthoritativeFacilityScope = await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Join(
                        _db.Facilities.IgnoreQueryFilters().AsNoTracking().Where(f => !f.IsDeleted && f.IsActive),
                        cfa => cfa.FacilityId,
                        f => f.Id,
                        (cfa, _) => cfa)
                    .AnyAsync(cfa => cfa.ClientId == effectiveClientId.Value && cfa.Status == FacilityAccessStatus.Active, cancellationToken);
            }
        }

        string? facilityCode = null;
        string? countryCode = null;
        if (effectiveFacilityId.HasValue)
        {
            var facMeta = await _db.Facilities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(f => f.Id == effectiveFacilityId.Value && !f.IsDeleted && f.IsActive)
                .Select(f => new { f.FacilityCode, f.CountryCode })
                .FirstOrDefaultAsync(cancellationToken);

            if (facMeta == null)
            {
                if (requestedFacilityId.HasValue)
                {
                    throw new EntityNotFoundException("Facility", effectiveFacilityId.Value);
                }
                throw new ForbiddenException($"Facility '{effectiveFacilityId.Value}' is inactive, deleted, or does not exist.");
            }

            facilityCode = facMeta.FacilityCode;
            countryCode = facMeta.CountryCode;
        }

        string? clientAccountCode = null;
        if (effectiveClientId.HasValue)
        {
            var clientMeta = await _db.Clients
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.Id == effectiveClientId.Value && !c.IsDeleted && c.Status == ClientStatus.Active)
                .Select(c => new { c.AccountCode, c.BillingCountryCode })
                .FirstOrDefaultAsync(cancellationToken);

            if (clientMeta == null)
            {
                throw new ForbiddenException($"Client '{effectiveClientId.Value}' is inactive, deleted, or does not exist.");
            }

            clientAccountCode = clientMeta.AccountCode;
            countryCode ??= clientMeta.BillingCountryCode;
        }

        return new ResolvedCallerContext(
            verified.UserId,
            verified.UserType,
            isEffectiveSuperAdmin,
            verified.IsSuperAdmin,
            hasAuthoritativeFacilityScope,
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

    private static bool CanCallerAccessSchemaScope(string canonicalStem, ResolvedCallerContext caller)
    {
        if (caller.IsEffectiveSuperAdmin)
        {
            return true;
        }

        if (GlobalReferenceSchemaKeys.Contains(canonicalStem))
        {
            return true;
        }

        return caller.HasAuthoritativeFacilityScope;
    }

    private static bool CanRenderCustomWidget(
        string widgetName,
        ResolvedCallerContext caller,
        EntitySchemaDto schema,
        bool canEdit,
        bool isEditOnly)
    {
        if (isEditOnly && (!canEdit || schema.ReadOnlyCatalog))
        {
            return false;
        }

        return widgetName switch
        {
            "FacilityActiveSwitcher" => HasEffectivePermission(caller, Permissions.Facilities.View),
            "LocationProfilesEditor" => caller.UserType == UserType.Staff &&
                                        HasEffectivePermission(caller, Permissions.Facilities.LocationsManage),
            "CustomerAddressesEditor" => HasEffectivePermission(caller, Permissions.Customers.Edit),
            "SupplierContactsEditor" => HasEffectivePermission(caller, Permissions.Inbound.SuppliersEdit),
            "ItemSubResourcesEditor" => HasEffectivePermission(caller, Permissions.Items.Edit),
            _ => false
        };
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
        IReadOnlyList<string>? alternatePermissions,
        bool failClosedWhenUnset = false)
    {
        if (caller.IsEffectiveSuperAdmin)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(primaryPermission) && (alternatePermissions == null || alternatePermissions.Count == 0))
        {
            return !failClosedWhenUnset;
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

        if (condition.All != null && condition.All.Any(c => string.IsNullOrWhiteSpace(c.Field) || !readableFields.Contains(c.Field)))
        {
            return false;
        }

        if (condition.Any != null && condition.Any.Any(c => string.IsNullOrWhiteSpace(c.Field) || !readableFields.Contains(c.Field)))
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
