namespace Warehouse3PL.Application.Features.Schemas;

public record EntitySchemaDto
{
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = "1.0.0";
    public string Title { get; init; } = string.Empty;
    public string PluralTitle { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string Icon { get; init; } = "Boxes";
    public string PrimaryKey { get; init; } = "id";

    // ADR-007 v2 Navigation & Module Metadata
    public string Module { get; init; } = "Client & Partner Master";
    public int ModuleOrder { get; init; } = 3;
    public int DisplayOrder { get; init; } = 100;
    public string Route { get; init; } = string.Empty;
    public bool ReadOnlyCatalog { get; init; }

    // ADR-007 v2 API & List Pagination Contract Metadata
    public string ListResponseMode { get; init; } = "paged"; // "paged" | "array"
    public string SearchParamName { get; init; } = "searchTerm"; // "searchTerm" | "search" | ""
    public int DefaultPageSize { get; init; } = 20;
    public IReadOnlyList<int> AllowedPageSizes { get; init; } = [10, 20, 50];

    // ADR-007 v2 Concurrency & Scope Metadata
    public string? ConcurrencyField { get; init; }
    public SchemaConcurrencyDto? Concurrency { get; init; }
    public EffectivePolicyEndpointDto? EffectiveEndpoint { get; init; }
    public SchemaScopeRequirementDto? ScopeRequirement { get; init; }
    public IReadOnlyList<SchemaFilterDefinitionDto>? Filters { get; init; }
    public IReadOnlyList<string>? EditWritableFields { get; init; }
    public string? OverlayRevision { get; init; }

    public EntityEndpointsDto Endpoints { get; init; } = new();
    public EntityPermissionsDto Permissions { get; init; } = new();
    public IReadOnlyList<FieldDefinitionDto> Fields { get; init; } = [];
    public SchemaViewsDto Views { get; init; } = new();
    public IReadOnlyList<ActionDefinitionDto> Actions { get; init; } = [];
}

public record EntityEndpointsDto
{
    public string List { get; init; } = string.Empty;
    public string? Get { get; init; }
    public string? Create { get; init; }
    public string? Update { get; init; }
    public string? Delete { get; init; }
}

public record EntityPermissionsDto
{
    public string View { get; init; } = string.Empty;
    public IReadOnlyList<string>? AlternateViewPermissions { get; init; }
    public string? Create { get; init; }
    public IReadOnlyList<string>? AlternateCreatePermissions { get; init; }
    public string? Edit { get; init; }
    public IReadOnlyList<string>? AlternateEditPermissions { get; init; }
    public string? Delete { get; init; }
    public IReadOnlyList<string>? AlternateDeletePermissions { get; init; }
}

public record SchemaConcurrencyDto
{
    public string ResponseField { get; init; } = "configRevision";
    public string? RequestField { get; init; }
    public bool RequiredOnUpdate { get; init; }
    public string Mode { get; init; } = "advisory"; // "configRevision" | "version" | "advisory"
}

public record EffectivePolicyEndpointDto
{
    public string Endpoint { get; init; } = string.Empty;
    public bool RequiresClient { get; init; }
    public bool RequiresItem { get; init; }
    public bool SupportsZone { get; init; }
    public bool SupportsCountType { get; init; }
}

public record SchemaScopeRequirementDto
{
    public IReadOnlyList<string> AllowedUserTypes { get; init; } = ["Staff", "Client"];
    public bool RequiresFacility { get; init; }
    public bool RequiresClient { get; init; }
    public bool RequiresParentItem { get; init; }
    public bool CreateSuperAdminOnly { get; init; }
    public bool EditSuperAdminOnly { get; init; }
    public bool DeleteSuperAdminOnly { get; init; }
    public bool FacilityDefaultStaffOnly { get; init; }
}

public record SchemaFilterDefinitionDto
{
    public string Name { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string QueryParam { get; init; } = string.Empty;
    public string Type { get; init; } = "select"; // "select" | "boolean" | "lookup" | "string"
    public IReadOnlyList<SelectOptionDto>? Options { get; init; }
    public LookupDefinitionDto? Lookup { get; init; }
    public string? FieldRef { get; init; }
}

public record FieldDefinitionDto
{
    public string Name { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Type { get; init; } = "string";
    public bool Required { get; init; }
    public bool ReadOnly { get; init; }
    public bool Hidden { get; init; }
    public bool ImmutableOnEdit { get; init; }
    public bool CreateOnly { get; init; }
    public object? DefaultValue { get; init; }
    public string? Placeholder { get; init; }
    public IReadOnlyList<SelectOptionDto>? Options { get; init; }
    public FieldValidationDto? Validation { get; init; }
    public string? Icon { get; init; }
    public int? Span { get; init; }
    public string? ReadPermission { get; init; }
    public string? WritePermission { get; init; }
    public string? HelperText { get; init; }

    // ADR-007 v2 Extended Field Metadata
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public decimal? Step { get; init; }
    public string? UnitSuffix { get; init; }
    public LookupDefinitionDto? Lookup { get; init; }
    public TreeSelectDefinitionDto? TreeSelect { get; init; }
    public RepeaterDefinitionDto? Repeater { get; init; }
    public SchemaConditionDto? VisibleWhen { get; init; }
    public SchemaConditionDto? ReadOnlyWhen { get; init; }
    public string? CustomWidget { get; init; }
    public IReadOnlyList<string>? AllowedUserTypes { get; init; }
    public bool SuperAdminOnlyWrite { get; init; }
    public bool StaffOnlyWrite { get; init; }
}

public record LookupDefinitionDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string ValueField { get; init; } = "id";
    public string LabelField { get; init; } = "name";
    public string? SecondaryLabelField { get; init; }
    public string? SearchParam { get; init; }
    public string? DependsOnField { get; init; }
    public string? DependsOnQueryParam { get; init; }
    public string DisplayMode { get; init; } = "select"; // "select" | "combobox" | "treeselect"
    public string ResponseMode { get; init; } = "array"; // "array" | "paged"
    public IReadOnlyDictionary<string, string>? StaticQueryParams { get; init; }
}

public record TreeSelectDefinitionDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string ValueField { get; init; } = "id";
    public string LabelField { get; init; } = "name";
    public string? CodeField { get; init; }
    public string ChildrenField { get; init; } = "children";
    public string? ParentIdField { get; init; }
    public string? TypeField { get; init; }
    public string? DependsOnField { get; init; }
    public string? DependsOnQueryParam { get; init; }
    public bool ExcludeSelfAndDescendants { get; init; } = true;
}

public record RepeaterDefinitionDto
{
    public IReadOnlyList<FieldDefinitionDto> Fields { get; init; } = [];
    public int? MinItems { get; init; }
    public int? MaxItems { get; init; }
    public string? AddLabel { get; init; }
    public string? ItemTitle { get; init; }
}

public record SchemaConditionClauseDto
{
    public string Field { get; init; } = string.Empty;
    public string Operator { get; init; } = "eq";
    public object? Value { get; init; }
    public IReadOnlyList<object?>? Values { get; init; }
}

public record SchemaConditionDto
{
    public string? Field { get; init; }
    public string? Operator { get; init; }
    public object? Value { get; init; }
    public IReadOnlyList<object?>? Values { get; init; }
    public IReadOnlyList<SchemaConditionClauseDto>? All { get; init; }
    public IReadOnlyList<SchemaConditionClauseDto>? Any { get; init; }
}

public record SelectOptionDto
{
    public object Value { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? Variant { get; init; }
    public string? Icon { get; init; }
}

public record FieldValidationDto
{
    public double? Min { get; init; }
    public double? Max { get; init; }
    public string? Pattern { get; init; }
    public string? Message { get; init; }
}

public record SchemaViewsDto
{
    public ListViewDefinitionDto List { get; init; } = new();
    public FormViewDefinitionDto? Form { get; init; }
}

public record ListViewDefinitionDto
{
    public IReadOnlyList<ListColumnDefinitionDto> Columns { get; init; } = [];
    public DefaultSortDto? DefaultSort { get; init; }
    public IReadOnlyList<string>? SearchFields { get; init; }
    public EmptyStateDto? EmptyState { get; init; }
}

public record ListColumnDefinitionDto
{
    public string Field { get; init; } = string.Empty;
    public string? Label { get; init; }
    public string? Width { get; init; }
    public string? Align { get; init; }
    public bool? Sortable { get; init; }
    public string? Format { get; init; }
    public string? Priority { get; init; } // "high" | "medium" | "low"
}

public record DefaultSortDto
{
    public string Field { get; init; } = string.Empty;
    public string Direction { get; init; } = "asc";
}

public record EmptyStateDto
{
    public string Icon { get; init; } = "Boxes";
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string? ActionLabel { get; init; }
}

public record FormViewDefinitionDto
{
    public IReadOnlyList<FormSectionDefinitionDto> Sections { get; init; } = [];
    public IReadOnlyList<string>? CustomWidgets { get; init; }
}

public record FormSectionDefinitionDto
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? Icon { get; init; }
    public int? Columns { get; init; }
    public IReadOnlyList<string> Fields { get; init; } = [];
    public string? CustomWidget { get; init; }
    public string? EditOnlyCustomWidget { get; init; }
}

public record ActionDefinitionDto
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? Icon { get; init; }
    public string? Variant { get; init; }
    public string Target { get; init; } = "header";
    public string? Permission { get; init; }
    public IReadOnlyList<string>? AlternatePermissions { get; init; }
    public string? ConfirmPrompt { get; init; }

    // ADR-007 v2 Declarative Lifecycle Execution Metadata
    public string? Endpoint { get; init; }
    public string? HttpMethod { get; init; }
    public SchemaConditionDto? WorkflowCondition { get; init; }
    public SchemaConditionDto? DisabledWhen { get; init; }
    public bool RequiresReason { get; init; }
    public string? ReasonField { get; init; }
    public string? ReasonLabel { get; init; }
    public IReadOnlyDictionary<string, object?>? StaticPayload { get; init; }
    public bool IncludeConcurrencyToken { get; init; }
    public bool SuperAdminOnly { get; init; }
    public IReadOnlyList<string>? AllowedUserTypes { get; init; }
}

public record SchemaCapabilitiesDto
{
    public bool CanView { get; init; }
    public bool CanCreate { get; init; }
    public bool CanEdit { get; init; }
    public bool CanDelete { get; init; }
    public bool HasEffectiveInspector { get; init; }
    public IReadOnlyList<string> AuthorizedActions { get; init; } = [];
}

public record SchemaRegistryEntryDto
{
    public string EntityName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string PluralTitle { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string Module { get; init; } = string.Empty;
    public int ModuleOrder { get; init; }
    public int DisplayOrder { get; init; }
    public string Version { get; init; } = "1.0.0";
    public string Icon { get; init; } = "Boxes";
    public string Route { get; init; } = string.Empty;
    public bool ReadOnlyCatalog { get; init; }
    public SchemaCapabilitiesDto Capabilities { get; init; } = new();
}

public sealed record ResolvedSchemaEnvelope(
    EntitySchemaDto Schema,
    string ETag);

public sealed record ResolvedRegistryEnvelope(
    IReadOnlyList<SchemaRegistryEntryDto> Entries,
    string ETag);
