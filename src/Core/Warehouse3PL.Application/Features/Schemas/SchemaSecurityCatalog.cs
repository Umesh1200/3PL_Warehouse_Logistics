using System.Text.RegularExpressions;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Schemas;

/// <summary>
/// Central allowlists and static validator for ADR-007 v2 EntitySchema definitions and overlays.
/// Prohibits path traversal, unknown operators, untrusted endpoints, script/HTML injection,
/// and non-allowlisted icons or custom widgets.
/// </summary>
public static partial class SchemaSecurityCatalog
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeSchemaIdentifierRegex();

    [GeneratedRegex("(?i)(<script|javascript:|onerror\\s*=|onload\\s*=|eval\\s*\\(|Function\\s*\\()", RegexOptions.CultureInvariant)]
    private static partial Regex ProhibitedExecutableContentRegex();

    /// <summary>
    /// Explicit canonical schema registry mapping normalized lookup key -> embedded JSON filename stem.
    /// Zero dynamic filesystem traversal is permitted outside this allowlist.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> AllowlistedSchemaResources =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // 1. Global & Platform
            ["countryprofile"] = "countryprofile",
            ["country"] = "countryprofile",
            ["currencymaster"] = "currencymaster",
            ["currency"] = "currencymaster",
            ["timezoneprofile"] = "timezoneprofile",
            ["timezone"] = "timezoneprofile",
            ["uomdefinition"] = "uomdefinition",
            ["uom"] = "uomdefinition",
            ["legalentity"] = "legalentity",
            ["countrycompliancepolicy"] = "countrycompliancepolicy",
            ["compliancepolicy"] = "countrycompliancepolicy",
            ["fxrate"] = "fxrate",
            ["holidaycalendar"] = "holidaycalendar",
            ["facilitycalendar"] = "facilitycalendar",

            // 2. Warehouse Master
            ["facility"] = "facility",
            ["warehousezone"] = "warehousezone",
            ["zone"] = "warehousezone",
            ["location"] = "location",
            ["locationhierarchyrule"] = "locationhierarchyrule",
            ["dockdoor"] = "dockdoor",
            ["warehouseequipment"] = "warehouseequipment",
            ["equipment"] = "warehouseequipment",
            ["packagingmaterial"] = "packagingmaterial",

            // 3. Client & Partner Master
            ["client"] = "client",
            ["clientcontact"] = "clientcontact",
            ["clientfacilityaccess"] = "clientfacilityaccess",
            ["clientoperationalpreference"] = "clientoperationalpreference",
            ["clientpreference"] = "clientoperationalpreference",
            ["customer"] = "customer",
            ["supplier"] = "supplier",

            // 4. Item & Catalog Master
            ["item"] = "item",
            ["itemcategory"] = "itemcategory",
            ["itembarcode"] = "itembarcode",
            ["packagingunit"] = "packagingunit",

            // 5. Operations Policies
            ["allocationpolicy"] = "allocationpolicy",
            ["putawaystrategyrule"] = "putawaystrategyrule",
            ["putawaypolicy"] = "putawaystrategyrule",
            ["pickingpolicy"] = "pickingpolicy",
            ["slottingpolicy"] = "slottingpolicy",
            ["productaffinitypolicy"] = "productaffinitypolicy",
            ["affinitypolicy"] = "productaffinitypolicy",
            ["wavepolicy"] = "wavepolicy",
            ["replenishmentpolicy"] = "replenishmentpolicy",
            ["cyclecountpolicy"] = "cyclecountpolicy"
        };

    /// <summary>
    /// Canonical primary keys in AllowlistedSchemaResources (excluding aliases) for registry enumeration.
    /// </summary>
    public static readonly IReadOnlyList<string> CanonicalSchemaKeys =
    [
        "countryprofile",
        "currencymaster",
        "timezoneprofile",
        "uomdefinition",
        "legalentity",
        "countrycompliancepolicy",
        "fxrate",
        "holidaycalendar",
        "facilitycalendar",
        "facility",
        "warehousezone",
        "location",
        "locationhierarchyrule",
        "dockdoor",
        "warehouseequipment",
        "packagingmaterial",
        "client",
        "clientcontact",
        "clientfacilityaccess",
        "clientoperationalpreference",
        "customer",
        "supplier",
        "item",
        "itemcategory",
        "itembarcode",
        "packagingunit",
        "allocationpolicy",
        "putawaystrategyrule",
        "pickingpolicy",
        "slottingpolicy",
        "productaffinitypolicy",
        "wavepolicy",
        "replenishmentpolicy",
        "cyclecountpolicy"
    ];

    public static readonly HashSet<string> AllowedModules = new(StringComparer.Ordinal)
    {
        "Global & Platform",
        "Warehouse Master",
        "Client & Partner Master",
        "Item & Catalog Master",
        "Operations Policies"
    };

    public static readonly HashSet<string> AllowedFieldTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "string",
        "text",
        "code",
        "integer",
        "decimal",
        "boolean",
        "select",
        "enum",
        "badge",
        "currency",
        "uom",
        "email",
        "phone",
        "date",
        "datetime",
        "time",
        "lookup",
        "treeselect",
        "repeater",
        "link",
        "custom"
    };

    public static readonly HashSet<string> AllowedConditionOperators = new(StringComparer.OrdinalIgnoreCase)
    {
        "eq",
        "neq",
        "in",
        "notIn",
        "isNull",
        "isNotNull",
        "gt",
        "gte",
        "lt",
        "lte",
        "truthy",
        "falsy"
    };

    public static readonly HashSet<string> AllowedHttpMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET",
        "POST",
        "PUT",
        "PATCH",
        "DELETE"
    };

    public static readonly HashSet<string> AllowedCustomWidgets = new(StringComparer.Ordinal)
    {
        "FacilityActiveSwitcher",
        "LocationProfilesEditor",
        "CustomerAddressesEditor",
        "SupplierContactsEditor",
        "ItemSubResourcesEditor",
        "EffectivePolicyInspector"
    };

    public static readonly HashSet<string> AllowedIcons = new(StringComparer.Ordinal)
    {
        "LayoutDashboard", "Activity", "Compass", "ArrowDownToLine", "PackageOpen", "Inbox",
        "PackageCheck", "ArrowDownRight", "Boxes", "Warehouse", "Building2", "Building",
        "Users", "ShieldCheck", "Lock", "KeyRound", "Truck", "Navigation", "BarChart3",
        "TrendingUp", "Settings", "Sliders", "Send", "Package", "Receipt", "CreditCard",
        "Search", "Plus", "RefreshCw", "Edit2", "Trash2", "Check", "X", "ChevronRight",
        "ChevronDown", "ChevronLeft", "ChevronUp", "Filter", "ArrowUpDown", "ExternalLink",
        "Eye", "Download", "Upload", "AlertTriangle", "AlertCircle", "CheckCircle2", "Info",
        "Menu", "LogOut", "Barcode", "QrCode", "Sparkles", "Clock", "Calendar", "DollarSign",
        "MapPin", "Phone", "Mail", "Layers", "HelpCircle"
    };

    public static string ResolveCanonicalResourceStem(string rawEntityName)
    {
        if (string.IsNullOrWhiteSpace(rawEntityName))
        {
            throw new ValidationException("entityName", "Schema entity name is required.");
        }

        var trimmed = rawEntityName.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..") ||
            trimmed.Contains(':') || trimmed.Contains('%') || trimmed.Contains('\0') ||
            trimmed.Contains('.') || !SafeSchemaIdentifierRegex().IsMatch(trimmed))
        {
            throw new ValidationException("entityName", $"Invalid or disallowed schema identifier '{rawEntityName}'.");
        }

        if (!AllowlistedSchemaResources.TryGetValue(trimmed, out var canonicalStem))
        {
            throw new EntityNotFoundException("EntitySchema", rawEntityName);
        }

        return canonicalStem;
    }

    public static void ValidateSchemaDefinition(EntitySchemaDto schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (string.IsNullOrWhiteSpace(schema.Name) || !SafeSchemaIdentifierRegex().IsMatch(schema.Name))
        {
            throw new ValidationException(nameof(schema.Name), $"Schema name '{schema.Name}' is invalid.");
        }

        EnsureSafeText(schema.Title, nameof(schema.Title));
        EnsureSafeText(schema.PluralTitle, nameof(schema.PluralTitle));
        EnsureSafeText(schema.Description, nameof(schema.Description));

        if (!AllowedModules.Contains(schema.Module))
        {
            throw new ValidationException(nameof(schema.Module), $"Schema '{schema.Name}' declares unsupported module '{schema.Module}'.");
        }

        if (!AllowedIcons.Contains(schema.Icon))
        {
            throw new ValidationException(nameof(schema.Icon), $"Schema '{schema.Name}' declares non-allowlisted icon '{schema.Icon}'.");
        }

        if (!string.IsNullOrWhiteSpace(schema.Route) && !schema.Route.StartsWith("/app/admin/", StringComparison.Ordinal))
        {
            throw new ValidationException(nameof(schema.Route), $"Schema '{schema.Name}' route '{schema.Route}' must be under '/app/admin/'.");
        }

        ValidateSafeApiEndpoint(schema.Endpoints.List, $"{schema.Name}.Endpoints.List", required: true);
        ValidateSafeApiEndpoint(schema.Endpoints.Get, $"{schema.Name}.Endpoints.Get", required: false);
        ValidateSafeApiEndpoint(schema.Endpoints.Create, $"{schema.Name}.Endpoints.Create", required: false);
        ValidateSafeApiEndpoint(schema.Endpoints.Update, $"{schema.Name}.Endpoints.Update", required: false);
        ValidateSafeApiEndpoint(schema.Endpoints.Delete, $"{schema.Name}.Endpoints.Delete", required: false);

        if (schema.EffectiveEndpoint != null)
        {
            ValidateSafeApiEndpoint(schema.EffectiveEndpoint.Endpoint, $"{schema.Name}.EffectiveEndpoint", required: true);
        }

        if (schema.Fields.Count == 0)
        {
            throw new ValidationException(nameof(schema.Fields), $"Schema '{schema.Name}' must define at least one field.");
        }

        var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in schema.Fields)
        {
            if (!fieldNames.Add(field.Name))
            {
                throw new ValidationException(nameof(schema.Fields), $"Schema '{schema.Name}' contains duplicate field '{field.Name}'.");
            }
        }

        if (!fieldNames.Contains(schema.PrimaryKey))
        {
            throw new ValidationException(nameof(schema.PrimaryKey), $"Schema '{schema.Name}' PrimaryKey '{schema.PrimaryKey}' is missing from Fields.");
        }

        foreach (var field in schema.Fields)
        {
            ValidateFieldDefinition(schema.Name, field, fieldNames);
        }

        foreach (var col in schema.Views.List.Columns)
        {
            if (!fieldNames.Contains(col.Field))
            {
                throw new ValidationException("Views.List.Columns", $"Schema '{schema.Name}' list column references unknown field '{col.Field}'.");
            }
            EnsureSafeText(col.Label, $"Views.List.Columns[{col.Field}]");
        }

        if (schema.Views.Form != null)
        {
            foreach (var sec in schema.Views.Form.Sections)
            {
                EnsureSafeText(sec.Title, $"Views.Form.Sections[{sec.Id}].Title");
                EnsureSafeText(sec.Description, $"Views.Form.Sections[{sec.Id}].Description");
                if (!string.IsNullOrWhiteSpace(sec.Icon) && !AllowedIcons.Contains(sec.Icon))
                {
                    throw new ValidationException("Views.Form.Sections.Icon", $"Schema '{schema.Name}' section '{sec.Id}' uses non-allowlisted icon '{sec.Icon}'.");
                }
                if (!string.IsNullOrWhiteSpace(sec.CustomWidget) && !AllowedCustomWidgets.Contains(sec.CustomWidget))
                {
                    throw new ValidationException("Views.Form.Sections.CustomWidget", $"Schema '{schema.Name}' section '{sec.Id}' uses non-allowlisted custom widget '{sec.CustomWidget}'.");
                }
                if (!string.IsNullOrWhiteSpace(sec.EditOnlyCustomWidget) && !AllowedCustomWidgets.Contains(sec.EditOnlyCustomWidget))
                {
                    throw new ValidationException("Views.Form.Sections.EditOnlyCustomWidget", $"Schema '{schema.Name}' section '{sec.Id}' uses non-allowlisted custom widget '{sec.EditOnlyCustomWidget}'.");
                }
                foreach (var fName in sec.Fields)
                {
                    if (!fieldNames.Contains(fName))
                    {
                        throw new ValidationException("Views.Form.Sections.Fields", $"Schema '{schema.Name}' section '{sec.Id}' references unknown field '{fName}'.");
                    }
                }
            }
        }

        if (schema.Filters != null)
        {
            foreach (var filter in schema.Filters)
            {
                EnsureSafeText(filter.Label, $"Filters[{filter.Name}]");
                if (filter.Lookup != null)
                {
                    ValidateSafeApiEndpoint(filter.Lookup.Endpoint, $"{schema.Name}.Filters[{filter.Name}].Lookup", required: true);
                }
                if (!string.IsNullOrWhiteSpace(filter.FieldRef) && !fieldNames.Contains(filter.FieldRef))
                {
                    throw new ValidationException("Filters.FieldRef", $"Schema '{schema.Name}' filter '{filter.Name}' references unknown field '{filter.FieldRef}'.");
                }
            }
        }

        var actionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in schema.Actions)
        {
            if (string.IsNullOrWhiteSpace(action.Id) || !actionIds.Add(action.Id))
            {
                throw new ValidationException(nameof(schema.Actions), $"Schema '{schema.Name}' has empty or duplicate action ID '{action.Id}'.");
            }

            EnsureSafeText(action.Label, $"Actions[{action.Id}].Label");
            EnsureSafeText(action.ConfirmPrompt, $"Actions[{action.Id}].ConfirmPrompt");

            if (!string.IsNullOrWhiteSpace(action.Icon) && !AllowedIcons.Contains(action.Icon))
            {
                throw new ValidationException("Actions.Icon", $"Schema '{schema.Name}' action '{action.Id}' uses non-allowlisted icon '{action.Icon}'.");
            }

            if (!string.IsNullOrWhiteSpace(action.Endpoint))
            {
                ValidateSafeApiEndpoint(action.Endpoint, $"{schema.Name}.Actions[{action.Id}].Endpoint", required: true);
            }

            if (!string.IsNullOrWhiteSpace(action.HttpMethod) && !AllowedHttpMethods.Contains(action.HttpMethod))
            {
                throw new ValidationException("Actions.HttpMethod", $"Schema '{schema.Name}' action '{action.Id}' uses unsupported HTTP method '{action.HttpMethod}'.");
            }

            if (action.WorkflowCondition != null)
            {
                ValidateCondition($"{schema.Name}.Actions[{action.Id}].WorkflowCondition", action.WorkflowCondition, fieldNames);
            }

            if (action.DisabledWhen != null)
            {
                ValidateCondition($"{schema.Name}.Actions[{action.Id}].DisabledWhen", action.DisabledWhen, fieldNames);
            }
        }
    }

    private static void ValidateFieldDefinition(string schemaName, FieldDefinitionDto field, HashSet<string> knownFields)
    {
        if (string.IsNullOrWhiteSpace(field.Name) || !SafeSchemaIdentifierRegex().IsMatch(field.Name))
        {
            throw new ValidationException("Fields.Name", $"Schema '{schemaName}' contains invalid field name '{field.Name}'.");
        }

        if (!AllowedFieldTypes.Contains(field.Type))
        {
            throw new ValidationException("Fields.Type", $"Schema '{schemaName}' field '{field.Name}' uses unknown field type '{field.Type}'.");
        }

        EnsureSafeText(field.Label, $"{schemaName}.Fields[{field.Name}].Label");
        EnsureSafeText(field.HelperText, $"{schemaName}.Fields[{field.Name}].HelperText");
        EnsureSafeText(field.Placeholder, $"{schemaName}.Fields[{field.Name}].Placeholder");
        EnsureSafeText(field.UnitSuffix, $"{schemaName}.Fields[{field.Name}].UnitSuffix");

        if (!string.IsNullOrWhiteSpace(field.Icon) && !AllowedIcons.Contains(field.Icon))
        {
            throw new ValidationException("Fields.Icon", $"Schema '{schemaName}' field '{field.Name}' uses non-allowlisted icon '{field.Icon}'.");
        }

        if (!string.IsNullOrWhiteSpace(field.CustomWidget) && !AllowedCustomWidgets.Contains(field.CustomWidget))
        {
            throw new ValidationException("Fields.CustomWidget", $"Schema '{schemaName}' field '{field.Name}' uses non-allowlisted CustomWidget '{field.CustomWidget}'.");
        }

        if (field.Lookup != null)
        {
            ValidateSafeApiEndpoint(field.Lookup.Endpoint, $"{schemaName}.Fields[{field.Name}].Lookup", required: true);
            if (!string.IsNullOrWhiteSpace(field.Lookup.DependsOnField) && !knownFields.Contains(field.Lookup.DependsOnField))
            {
                throw new ValidationException("Fields.Lookup.DependsOnField",
                    $"Schema '{schemaName}' field '{field.Name}' lookup DependsOnField '{field.Lookup.DependsOnField}' does not exist.");
            }
        }

        if (field.TreeSelect != null)
        {
            ValidateSafeApiEndpoint(field.TreeSelect.Endpoint, $"{schemaName}.Fields[{field.Name}].TreeSelect", required: true);
            if (!string.IsNullOrWhiteSpace(field.TreeSelect.DependsOnField) && !knownFields.Contains(field.TreeSelect.DependsOnField))
            {
                throw new ValidationException("Fields.TreeSelect.DependsOnField",
                    $"Schema '{schemaName}' field '{field.Name}' TreeSelect DependsOnField '{field.TreeSelect.DependsOnField}' does not exist.");
            }
        }

        if (field.Repeater != null)
        {
            if (field.Repeater.Fields.Count == 0)
            {
                throw new ValidationException("Fields.Repeater", $"Schema '{schemaName}' repeater '{field.Name}' must define child fields.");
            }
            var subNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sub in field.Repeater.Fields)
            {
                if (!subNames.Add(sub.Name))
                {
                    throw new ValidationException("Fields.Repeater", $"Schema '{schemaName}' repeater '{field.Name}' has duplicate child field '{sub.Name}'.");
                }
            }
            foreach (var sub in field.Repeater.Fields)
            {
                ValidateFieldDefinition($"{schemaName}.{field.Name}", sub, subNames);
            }
        }

        if (field.VisibleWhen != null)
        {
            ValidateCondition($"{schemaName}.Fields[{field.Name}].VisibleWhen", field.VisibleWhen, knownFields);
        }

        if (field.ReadOnlyWhen != null)
        {
            ValidateCondition($"{schemaName}.Fields[{field.Name}].ReadOnlyWhen", field.ReadOnlyWhen, knownFields);
        }
    }

    public static void ValidateCondition(string context, SchemaConditionDto condition, HashSet<string> knownFields)
    {
        var hasDirect = !string.IsNullOrWhiteSpace(condition.Field) || !string.IsNullOrWhiteSpace(condition.Operator);
        var hasAll = condition.All is { Count: > 0 };
        var hasAny = condition.Any is { Count: > 0 };

        if (!hasDirect && !hasAll && !hasAny)
        {
            throw new ValidationException(context, $"Malformed empty condition at '{context}'.");
        }

        if (hasDirect)
        {
            ValidateClause(context, condition.Field, condition.Operator, knownFields);
        }

        if (condition.All != null)
        {
            foreach (var c in condition.All)
            {
                ValidateClause(context, c.Field, c.Operator, knownFields);
            }
        }

        if (condition.Any != null)
        {
            foreach (var c in condition.Any)
            {
                ValidateClause(context, c.Field, c.Operator, knownFields);
            }
        }
    }

    private static void ValidateClause(string context, string? field, string? op, HashSet<string> knownFields)
    {
        if (string.IsNullOrWhiteSpace(field) || !knownFields.Contains(field))
        {
            throw new ValidationException(context, $"Condition at '{context}' references unknown field '{field}'.");
        }

        if (string.IsNullOrWhiteSpace(op) || !AllowedConditionOperators.Contains(op))
        {
            throw new ValidationException(context, $"Condition at '{context}' uses unsupported operator '{op}'.");
        }
    }

    private static void ValidateSafeApiEndpoint(string? endpoint, string context, bool required)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            if (required)
            {
                throw new ValidationException(context, $"Required endpoint '{context}' is missing.");
            }
            return;
        }

        if (!endpoint.StartsWith("/api/v1/", StringComparison.Ordinal) ||
            endpoint.Contains("..", StringComparison.Ordinal) ||
            endpoint.Contains("//", StringComparison.Ordinal) ||
            endpoint.Contains('\\') ||
            ProhibitedExecutableContentRegex().IsMatch(endpoint))
        {
            throw new ValidationException(context, $"Untrusted or malformed endpoint '{endpoint}' at '{context}'.");
        }
    }

    private static void EnsureSafeText(string? value, string context)
    {
        if (!string.IsNullOrEmpty(value) && ProhibitedExecutableContentRegex().IsMatch(value))
        {
            throw new ValidationException(context, $"Prohibited executable or script content detected in '{context}'.");
        }
    }
}
