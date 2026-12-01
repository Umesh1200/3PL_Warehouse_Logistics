import { AppIconName } from '../components/common/AppIcon';

export type FieldType =
  | 'string'
  | 'text'
  | 'integer'
  | 'decimal'
  | 'boolean'
  | 'date'
  | 'datetime'
  | 'time'
  | 'select'
  | 'enum'
  | 'badge'
  | 'link'
  | 'code'
  | 'currency'
  | 'uom'
  | 'email'
  | 'phone'
  | 'lookup'
  | 'treeselect'
  | 'repeater'
  | 'custom';

export interface SelectOption {
  value: string | number;
  label: string;
  variant?: 'primary' | 'success' | 'warning' | 'danger' | 'info' | 'secondary';
  icon?: AppIconName | string;
}

export interface FieldValidation {
  min?: number;
  max?: number;
  pattern?: string;
  message?: string;
}

export type ConditionOperator =
  | 'eq'
  | 'neq'
  | 'in'
  | 'notIn'
  | 'isNull'
  | 'isNotNull'
  | 'gt'
  | 'gte'
  | 'lt'
  | 'lte'
  | 'truthy'
  | 'falsy';

export interface SchemaConditionClause {
  field: string;
  operator: ConditionOperator | string;
  value?: any;
  values?: any[];
}

export interface SchemaCondition {
  field?: string;
  operator?: ConditionOperator | string;
  value?: any;
  values?: any[];
  all?: SchemaConditionClause[];
  any?: SchemaConditionClause[];
}

export interface LookupDefinition {
  endpoint: string;
  valueField: string;
  labelField: string;
  secondaryLabelField?: string;
  searchParam?: string;
  dependsOnField?: string;
  dependsOnQueryParam?: string;
  displayMode?: 'select' | 'combobox' | 'treeselect';
  responseMode?: 'array' | 'paged';
  staticQueryParams?: Record<string, string>;
}

export interface TreeSelectDefinition {
  endpoint: string;
  valueField: string;
  labelField: string;
  codeField?: string;
  childrenField?: string;
  parentIdField?: string;
  typeField?: string;
  dependsOnField?: string;
  dependsOnQueryParam?: string;
  excludeSelfAndDescendants?: boolean;
}

export interface RepeaterDefinition {
  fields: FieldDefinition[];
  minItems?: number;
  maxItems?: number;
  addLabel?: string;
  itemTitle?: string;
}

export interface FieldDefinition {
  name: string;
  label: string;
  type: FieldType;
  required?: boolean;
  readOnly?: boolean;
  hidden?: boolean;
  immutableOnEdit?: boolean;
  createOnly?: boolean;
  defaultValue?: any;
  placeholder?: string;
  options?: SelectOption[];
  validation?: FieldValidation;
  icon?: AppIconName | string;
  span?: number; // 1 to 12
  readPermission?: string;
  writePermission?: string;
  helperText?: string;
  precision?: number;
  scale?: number;
  step?: number;
  unitSuffix?: string;
  lookup?: LookupDefinition;
  treeSelect?: TreeSelectDefinition;
  repeater?: RepeaterDefinition;
  visibleWhen?: SchemaCondition;
  readOnlyWhen?: SchemaCondition;
  customWidget?: string;
  allowedUserTypes?: string[];
  superAdminOnlyWrite?: boolean;
  staffOnlyWrite?: boolean;
}

export interface ListColumnDefinition {
  field: string;
  label?: string;
  width?: string;
  align?: 'left' | 'center' | 'right';
  sortable?: boolean;
  format?: 'code' | 'badge' | 'currency' | 'uom' | 'date' | 'datetime' | 'boolean' | 'text';
  priority?: 'high' | 'medium' | 'low';
}

export interface ListViewDefinition {
  columns: ListColumnDefinition[];
  defaultSort?: {
    field: string;
    direction: 'asc' | 'desc';
  };
  searchFields?: string[];
  emptyState?: {
    icon: AppIconName | string;
    title: string;
    description: string;
    actionLabel?: string;
  };
}

export interface FormSectionDefinition {
  id: string;
  title: string;
  description?: string;
  icon?: AppIconName | string;
  fields: string[];
  columns?: number; // 1, 2, or 3 columns
  customWidget?: string;
  editOnlyCustomWidget?: string;
}

export interface FormViewDefinition {
  sections: FormSectionDefinition[];
  customWidgets?: string[];
}

export interface ActionDefinition {
  id: string;
  label: string;
  icon?: AppIconName | string;
  variant?: 'primary' | 'secondary' | 'danger' | 'outline';
  target: 'header' | 'row' | 'form';
  permission?: string;
  alternatePermissions?: string[];
  confirmPrompt?: string;
  endpoint?: string;
  httpMethod?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE' | string;
  workflowCondition?: SchemaCondition;
  disabledWhen?: SchemaCondition;
  requiresReason?: boolean;
  reasonField?: string;
  reasonLabel?: string;
  staticPayload?: Record<string, any>;
  includeConcurrencyToken?: boolean;
  superAdminOnly?: boolean;
  allowedUserTypes?: string[];
}

export interface EntityEndpoints {
  list: string;
  get?: string;
  create?: string;
  update?: string;
  delete?: string;
}

export interface EntityPermissions {
  view: string;
  alternateViewPermissions?: string[];
  create?: string;
  alternateCreatePermissions?: string[];
  edit?: string;
  alternateEditPermissions?: string[];
  delete?: string;
  alternateDeletePermissions?: string[];
}

export interface SchemaConcurrency {
  responseField: string;
  requestField?: string;
  requiredOnUpdate?: boolean;
  mode?: 'configRevision' | 'version' | 'advisory' | string;
}

export interface EffectivePolicyEndpoint {
  endpoint: string;
  requiresClient?: boolean;
  requiresItem?: boolean;
  supportsZone?: boolean;
  supportsCountType?: boolean;
}

export interface SchemaScopeRequirement {
  allowedUserTypes?: string[];
  requiresFacility?: boolean;
  requiresClient?: boolean;
  requiresParentItem?: boolean;
  createSuperAdminOnly?: boolean;
  editSuperAdminOnly?: boolean;
  deleteSuperAdminOnly?: boolean;
  facilityDefaultStaffOnly?: boolean;
}

export interface SchemaFilterDefinition {
  name: string;
  label: string;
  queryParam: string;
  type: 'select' | 'boolean' | 'lookup' | 'string';
  options?: SelectOption[];
  lookup?: LookupDefinition;
  fieldRef?: string;
}

export interface EntitySchema {
  name: string;
  version: string;
  title: string;
  pluralTitle: string;
  description?: string;
  icon: AppIconName | string;
  primaryKey: string;
  module?: string;
  moduleOrder?: number;
  displayOrder?: number;
  route?: string;
  readOnlyCatalog?: boolean;
  listResponseMode?: 'paged' | 'array';
  searchParamName?: string;
  defaultPageSize?: number;
  allowedPageSizes?: number[];
  concurrencyField?: string;
  concurrency?: SchemaConcurrency;
  effectiveEndpoint?: EffectivePolicyEndpoint;
  scopeRequirement?: SchemaScopeRequirement;
  filters?: SchemaFilterDefinition[];
  editWritableFields?: string[];
  overlayRevision?: string;
  endpoints: EntityEndpoints;
  permissions: EntityPermissions;
  fields: FieldDefinition[];
  views: {
    list: ListViewDefinition;
    form?: FormViewDefinition;
  };
  actions: ActionDefinition[];
}

export interface SchemaCapabilities {
  canView: boolean;
  canCreate: boolean;
  canEdit: boolean;
  canDelete: boolean;
  hasEffectiveInspector: boolean;
  authorizedActions: string[];
}

export interface SchemaRegistryEntry {
  entityName: string;
  title: string;
  pluralTitle: string;
  description?: string;
  module: string;
  moduleOrder: number;
  displayOrder: number;
  version: string;
  icon: AppIconName | string;
  route: string;
  readOnlyCatalog: boolean;
  capabilities: SchemaCapabilities;
}
