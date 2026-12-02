import React, { useState, useContext, useEffect, useMemo, useRef } from 'react';
import {
  EntitySchema,
  FieldDefinition,
  LookupDefinition,
  TreeSelectDefinition,
} from '../../types/schema';
import { AppIcon } from '../common/AppIcon';
import { AuthContext } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import { apiClient } from '../../services/apiClient';
import { evaluateSchemaCondition } from '../../utils/schemaConditions';
import { convertGregorianYmdToBs, convertInstantToBsInTimeZone } from '../../utils/bikramSambat';
import {
  convertFacilityLocalInputToUtcIso,
  formatUtcInstantToFacilityLocalInput,
  resolveEffectiveTimeZone,
} from '../../utils/formatters';
import { CustomWidgetRenderer } from './CustomWidgetRegistry';

export interface DynamicFormProps {
  schema: EntitySchema;
  initialData?: Record<string, any>;
  onSubmit: (formData: Record<string, any>) => Promise<void> | void;
  onCancel?: () => void;
  onRefreshParent?: () => void;
  isSubmitting?: boolean;
  errorMessage?: string | null;
  fieldErrors?: Record<string, string>;
  mode?: 'create' | 'edit';
  scopeDefaults?: Record<string, any>;
}

interface LookupOption {
  value: string;
  label: string;
}

interface LookupState {
  loading: boolean;
  error: string | null;
  options: LookupOption[];
}

interface FlatTreeNode {
  id: string;
  label: string;
  depth: number;
  disabled: boolean;
}

function toIsoDateInputValue(raw: any): string {
  if (!raw) return '';
  const s = String(raw);
  if (/^\d{4}-\d{2}-\d{2}$/.test(s)) return s;
  const d = new Date(s);
  if (Number.isNaN(d.getTime())) return '';
  return d.toISOString().slice(0, 10);
}

function toTimeInputValue(raw: any): string {
  if (!raw) return '';
  const s = String(raw);
  return s.length >= 5 ? s.slice(0, 8) : s;
}

function flattenTreeNodes(
  rawList: any[],
  treeDef: TreeSelectDefinition,
  excludeId?: string | null
): FlatTreeNode[] {
  const valueField = treeDef.valueField || 'id';
  const labelField = treeDef.labelField || 'name';
  const codeField = treeDef.codeField;
  const childrenField = treeDef.childrenField || 'children';
  const parentIdField = treeDef.parentIdField;

  const result: FlatTreeNode[] = [];

  const formatNodeLabel = (node: any) => {
    const code = codeField && node[codeField] ? `${node[codeField]} — ` : '';
    const typ = treeDef.typeField && node[treeDef.typeField] ? ` [${node[treeDef.typeField]}]` : '';
    return `${code}${node[labelField] ?? node[valueField]}${typ}`;
  };

  if (parentIdField) {
    // Flat list with parentIdField
    const byParent = new Map<string, any[]>();
    for (const item of rawList) {
      const pKey = item[parentIdField] != null ? String(item[parentIdField]) : '__root__';
      const arr = byParent.get(pKey) || [];
      arr.push(item);
      byParent.set(pKey, arr);
    }

    const walkFlat = (parentKey: string, depth: number, ancestorExcluded: boolean) => {
      const children = byParent.get(parentKey) || [];
      for (const child of children) {
        const idStr = String(child[valueField]);
        const isSelfOrDesc = ancestorExcluded || (!!excludeId && idStr === String(excludeId));
        if (!(treeDef.excludeSelfAndDescendants !== false && isSelfOrDesc)) {
          result.push({
            id: idStr,
            label: `${'— '.repeat(depth)}${formatNodeLabel(child)}`,
            depth,
            disabled: false,
          });
        }
        walkFlat(idStr, depth + 1, isSelfOrDesc);
      }
    };
    walkFlat('__root__', 0, false);
    return result;
  }

  // Nested tree with children[]
  const walkNested = (nodes: any[], depth: number, ancestorExcluded: boolean) => {
    for (const node of nodes) {
      const idStr = String(node[valueField]);
      const isDecommissioned = String(node.status || '').toLowerCase() === 'decommissioned';
      const isSelfOrDesc = ancestorExcluded || (!!excludeId && idStr === String(excludeId));
      if (!(treeDef.excludeSelfAndDescendants !== false && isSelfOrDesc) && !isDecommissioned) {
        result.push({
          id: idStr,
          label: `${'— '.repeat(depth)}${formatNodeLabel(node)}`,
          depth,
          disabled: false,
        });
      }
      const kids = Array.isArray(node[childrenField]) ? node[childrenField] : [];
      if (kids.length > 0) {
        walkNested(kids, depth + 1, isSelfOrDesc);
      }
    }
  };
  walkNested(rawList, 0, false);
  return result;
}

export const DynamicForm: React.FC<DynamicFormProps> = ({
  schema,
  initialData = {},
  onSubmit,
  onCancel,
  onRefreshParent,
  isSubmitting = false,
  errorMessage,
  fieldErrors,
  mode = 'create',
  scopeDefaults = {},
}) => {
  const auth = useContext(AuthContext);
  const formRef = useRef<HTMLFormElement>(null);

  let activeFacility: { id?: string; timezone?: string | null; countryCode?: string | null } | null = null;
  try {
    // eslint-disable-next-line react-hooks/rules-of-hooks
    activeFacility = useFacility()?.activeFacility ?? null;
  } catch {
    activeFacility = null;
  }
  const facilityTimeZone = resolveEffectiveTimeZone({
    timeZone: activeFacility?.timezone,
    countryCode: activeFacility?.countryCode,
  });

  const [formData, setFormData] = useState<Record<string, any>>(() => {
    const initial: Record<string, any> = {};
    for (const field of schema.fields) {
      if (initialData[field.name] !== undefined && initialData[field.name] !== null) {
        if (field.type === 'date') {
          initial[field.name] = toIsoDateInputValue(initialData[field.name]);
        } else if (field.type === 'datetime') {
          initial[field.name] = formatUtcInstantToFacilityLocalInput(initialData[field.name], facilityTimeZone);
        } else if (field.type === 'time') {
          initial[field.name] = toTimeInputValue(initialData[field.name]);
        } else {
          initial[field.name] = initialData[field.name];
        }
      } else if (scopeDefaults[field.name] !== undefined && scopeDefaults[field.name] !== null) {
        initial[field.name] = scopeDefaults[field.name];
      } else if (field.defaultValue !== undefined && field.defaultValue !== null) {
        initial[field.name] = field.defaultValue;
      } else if (field.type === 'boolean') {
        initial[field.name] = false;
      } else if (field.type === 'repeater') {
        initial[field.name] = [];
      } else {
        initial[field.name] = '';
      }
    }
    if (schema.concurrency?.responseField && initialData[schema.concurrency.responseField] !== undefined) {
      initial[schema.concurrency.responseField] = initialData[schema.concurrency.responseField];
    }
    return initial;
  });

  const [validationErrors, setValidationErrors] = useState<Record<string, string>>({});
  const [lookupStates, setLookupStates] = useState<Record<string, LookupState>>({});
  const [treeStates, setTreeStates] = useState<Record<string, { loading: boolean; error: string | null; nodes: FlatTreeNode[] }>>({});
  const lookupSeqRef = useRef<Record<string, number>>({});

  // Merge server field-level ValidationProblemDetails errors when provided
  useEffect(() => {
    if (fieldErrors && Object.keys(fieldErrors).length > 0) {
      setValidationErrors((prev) => ({ ...prev, ...fieldErrors }));
      const firstKey = Object.keys(fieldErrors)[0];
      const el = formRef.current?.querySelector<HTMLElement>(`[name="${firstKey}"]`);
      el?.focus();
    }
  }, [fieldErrors]);

  const checkPermission = (perm?: string): boolean => {
    if (!perm) return true;
    if (!auth || !auth.user) return false;
    return auth.hasPermission(perm);
  };

  const isFieldReadable = (field: FieldDefinition): boolean => {
    if (field.hidden) return false;
    if (mode === 'edit' && field.createOnly) return false;
    if (field.allowedUserTypes && field.allowedUserTypes.length > 0) {
      const uType = String(auth?.user?.userType ?? '');
      if (!field.allowedUserTypes.some((ut) => ut.toLowerCase() === uType.toLowerCase())) {
        return false;
      }
    }
    if (field.readPermission && !checkPermission(field.readPermission)) return false;
    if (field.visibleWhen && !evaluateSchemaCondition(field.visibleWhen, formData)) return false;
    return true;
  };

  const isFieldReadOnly = (field: FieldDefinition): boolean => {
    if (field.readOnly) return true;
    if (mode === 'edit' && (field.name === schema.primaryKey || field.immutableOnEdit || field.name === 'accountCode')) {
      return true;
    }
    if (field.superAdminOnlyWrite && !auth?.isSuperAdmin) return true;
    if (field.staffOnlyWrite && !auth?.isStaff) return true;
    if (field.writePermission && !checkPermission(field.writePermission)) return true;
    if (field.readOnlyWhen && evaluateSchemaCondition(field.readOnlyWhen, formData)) return true;
    return false;
  };

  const fieldMap = useMemo(() => new Map(schema.fields.map((f) => [f.name, f])), [schema.fields]);

  // Fetch Lookup & TreeSelect data with AbortController and dependency tracking
  const dependencySignature = useMemo(() => {
    const depFields = new Set<string>();
    for (const f of schema.fields) {
      if (f.lookup?.dependsOnField) depFields.add(f.lookup.dependsOnField);
      if (f.treeSelect?.dependsOnField) depFields.add(f.treeSelect.dependsOnField);
    }
    return Array.from(depFields)
      .sort()
      .map((k) => `${k}=${formData[k] ?? ''}`)
      .join('|');
  }, [schema.fields, formData]);

  useEffect(() => {
    const ctrl = new AbortController();

    const loadLookups = async () => {
      for (const field of schema.fields) {
        if (!field.lookup && !field.treeSelect) continue;
        if (field.readPermission && !checkPermission(field.readPermission)) continue;

        if (field.lookup) {
          const lk: LookupDefinition = field.lookup;
          const parentVal = lk.dependsOnField ? formData[lk.dependsOnField] : undefined;
          if (lk.dependsOnField && (parentVal === undefined || parentVal === null || parentVal === '')) {
            setLookupStates((prev) => ({
              ...prev,
              [field.name]: { loading: false, error: null, options: [] },
            }));
            continue;
          }

          let endpoint = lk.endpoint;
          if (lk.dependsOnField && endpoint.includes(`{${lk.dependsOnField}}`)) {
            endpoint = endpoint.replace(`{${lk.dependsOnField}}`, encodeURIComponent(String(parentVal)));
          } else if (lk.dependsOnQueryParam && parentVal) {
            const sep = endpoint.includes('?') ? '&' : '?';
            endpoint = `${endpoint}${sep}${lk.dependsOnQueryParam}=${encodeURIComponent(String(parentVal))}`;
          }

          const seq = (lookupSeqRef.current[field.name] || 0) + 1;
          lookupSeqRef.current[field.name] = seq;

          setLookupStates((prev) => ({
            ...prev,
            [field.name]: { loading: true, error: null, options: prev[field.name]?.options || [] },
          }));

          apiClient<any>(endpoint, { method: 'GET', signal: ctrl.signal })
            .then((res) => {
              if (lookupSeqRef.current[field.name] !== seq) return; // Reject stale async response
              const rows: any[] = Array.isArray(res) ? res : Array.isArray(res?.items) ? res.items : [];
              const options: LookupOption[] = rows.map((row) => {
                const val = String(row[lk.valueField] ?? '');
                const primaryLbl = String(row[lk.labelField] ?? val);
                const secLbl = lk.secondaryLabelField && row[lk.secondaryLabelField]
                  ? `${row[lk.secondaryLabelField]} — ${primaryLbl}`
                  : primaryLbl;
                return { value: val, label: secLbl };
              });
              setLookupStates((prev) => ({
                ...prev,
                [field.name]: { loading: false, error: null, options },
              }));
            })
            .catch((err) => {
              if (err?.name === 'AbortError' || lookupSeqRef.current[field.name] !== seq) return;
              const errText = err?.status === 403 ? 'Permission denied for lookup.' : err?.message || 'Failed to load options.';
              setLookupStates((prev) => ({
                ...prev,
                [field.name]: { loading: false, error: errText, options: [] },
              }));
            });
        }

        if (field.treeSelect) {
          const ts: TreeSelectDefinition = field.treeSelect;
          const parentVal = ts.dependsOnField ? formData[ts.dependsOnField] : undefined;
          if (ts.dependsOnField && (parentVal === undefined || parentVal === null || parentVal === '')) {
            setTreeStates((prev) => ({
              ...prev,
              [field.name]: { loading: false, error: null, nodes: [] },
            }));
            continue;
          }

          let endpoint = ts.endpoint;
          if (ts.dependsOnQueryParam && parentVal) {
            const sep = endpoint.includes('?') ? '&' : '?';
            endpoint = `${endpoint}${sep}${ts.dependsOnQueryParam}=${encodeURIComponent(String(parentVal))}`;
          }

          const seq = (lookupSeqRef.current[`tree:${field.name}`] || 0) + 1;
          lookupSeqRef.current[`tree:${field.name}`] = seq;

          setTreeStates((prev) => ({
            ...prev,
            [field.name]: { loading: true, error: null, nodes: [] },
          }));

          apiClient<any>(endpoint, { method: 'GET', signal: ctrl.signal })
            .then((res) => {
              if (lookupSeqRef.current[`tree:${field.name}`] !== seq) return;
              const rawList: any[] = Array.isArray(res) ? res : Array.isArray(res?.items) ? res.items : [];
              const excludeId = mode === 'edit' ? initialData?.[schema.primaryKey] : null;
              const nodes = flattenTreeNodes(rawList, ts, excludeId);
              setTreeStates((prev) => ({
                ...prev,
                [field.name]: { loading: false, error: null, nodes },
              }));
            })
            .catch((err) => {
              if (err?.name === 'AbortError' || lookupSeqRef.current[`tree:${field.name}`] !== seq) return;
              setTreeStates((prev) => ({
                ...prev,
                [field.name]: { loading: false, error: err?.message || 'Failed to load hierarchy.', nodes: [] },
              }));
            });
        }
      }
    };

    loadLookups();
    return () => ctrl.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schema.name, dependencySignature]);

  const validateField = (field: FieldDefinition, value: any): string | null => {
    if (!isFieldReadable(field)) return null;
    if (isFieldReadOnly(field)) return null;

    if (field.required) {
      if (value === undefined || value === null || (typeof value === 'string' && value.trim() === '')) {
        return `${field.label} is required.`;
      }
    }

    if (value !== undefined && value !== null && value !== '') {
      const isNumeric = field.type === 'integer' || field.type === 'decimal';
      if (isNumeric) {
        const num = Number(value);
        if (Number.isNaN(num)) {
          return `${field.label} must be a valid number.`;
        }
        if (field.type === 'integer' && !Number.isInteger(num)) {
          return `${field.label} must be a whole integer.`;
        }
        if (field.validation?.min !== undefined && num < field.validation.min) {
          return field.validation.message || `${field.label} must be at least ${field.validation.min}.`;
        }
        if (field.validation?.max !== undefined && num > field.validation.max) {
          return field.validation.message || `${field.label} cannot exceed ${field.validation.max}.`;
        }
      } else {
        const valStr = String(value);
        if (field.validation?.min !== undefined && valStr.length < field.validation.min) {
          return field.validation.message || `${field.label} must be at least ${field.validation.min} characters.`;
        }
        if (field.validation?.max !== undefined && valStr.length > field.validation.max) {
          return field.validation.message || `${field.label} cannot exceed ${field.validation.max} characters.`;
        }
        if (field.validation?.pattern) {
          const regex = new RegExp(field.validation.pattern);
          if (!regex.test(valStr)) {
            return field.validation.message || `${field.label} format is invalid.`;
          }
        }
        if (field.type === 'email') {
          const emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
          if (!emailRegex.test(valStr)) {
            return 'Please enter a valid email address.';
          }
        }
        if (field.type === 'datetime') {
          if (!convertFacilityLocalInputToUtcIso(valStr, facilityTimeZone)) {
            return `${field.label} is not a valid local time in ${facilityTimeZone}.`;
          }
        }
      }
    }

    return null;
  };

  const handleFieldChange = (field: FieldDefinition, rawValue: any) => {
    let value = rawValue;
    if ((field.type === 'code' || field.type === 'currency' || field.type === 'uom') && typeof value === 'string') {
      value = value.toUpperCase();
    }

    setFormData((prev) => {
      const next: Record<string, any> = { ...prev, [field.name]: value };
      // Cascade reset any dependent lookup or treeselect fields when parent value changes
      for (const candidate of schema.fields) {
        if (
          candidate.lookup?.dependsOnField === field.name ||
          candidate.treeSelect?.dependsOnField === field.name
        ) {
          next[candidate.name] = '';
        }
      }
      return next;
    });

    const error = validateField(field, value);
    setValidationErrors((prev) => {
      const updated = { ...prev };
      if (error) {
        updated[field.name] = error;
      } else {
        delete updated[field.name];
      }
      return updated;
    });
  };

  const rawSections = schema.views.form?.sections || [
    {
      id: 'default',
      title: `${schema.title} Details`,
      fields: schema.fields.filter((f) => !f.hidden).map((f) => f.name),
      columns: 2,
    },
  ];

  const visibleSections = rawSections
    .map((sec) => ({
      ...sec,
      fields: sec.fields.filter((fName) => {
        const field = fieldMap.get(fName);
        return !!field && isFieldReadable(field);
      }),
    }))
    .filter((sec) => {
      if (sec.fields.length > 0) return true;
      if (sec.customWidget) return true;
      if (mode === 'edit' && sec.editOnlyCustomWidget) return true;
      return false;
    });

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (isSubmitting) return;

    const errors: Record<string, string> = {};
    const sanitizedData: Record<string, any> = {};

    for (const sec of visibleSections) {
      for (const fName of sec.fields) {
        const field = fieldMap.get(fName);
        if (!field) continue;

        if (isFieldReadOnly(field)) {
          continue;
        }

        if (
          mode === 'edit' &&
          schema.editWritableFields &&
          schema.editWritableFields.length > 0 &&
          !schema.editWritableFields.includes(fName)
        ) {
          continue;
        }

        let val = formData[fName];

        if (field.type === 'repeater') {
          const rawRows: any[] = Array.isArray(val) ? val : [];
          const subFields = field.repeater?.fields || [];
          const sanitizedRows: Record<string, any>[] = [];

          rawRows.forEach((rawRow, idx) => {
            const cleanRow: Record<string, any> = {};
            const rowCtx = { ...formData, ...(rawRow || {}) };
            for (const sf of subFields) {
              if (sf.hidden) continue;
              if (sf.visibleWhen && !evaluateSchemaCondition(sf.visibleWhen, rowCtx)) continue;

              const subWriteUnauthorized =
                (sf.superAdminOnlyWrite && !auth?.isSuperAdmin) ||
                (sf.staffOnlyWrite && !auth?.isStaff) ||
                (sf.writePermission ? !checkPermission(sf.writePermission) : false);

              const subReadOnly =
                sf.readOnly ||
                (mode === 'edit' && sf.immutableOnEdit && rawRow?.id != null) ||
                subWriteUnauthorized ||
                (sf.readOnlyWhen ? evaluateSchemaCondition(sf.readOnlyWhen, rowCtx) : false);

              const rawSubVal = rawRow?.[sf.name];
              if (!subReadOnly) {
                const subErr = validateField(sf, rawSubVal);
                if (subErr) {
                  errors[`${fName}.${idx}.${sf.name}`] = subErr;
                }
              }

              // Include read-only repeater properties only when explicitly required by an authorized request contract
              if (subReadOnly && (!sf.required || subWriteUnauthorized)) {
                continue;
              }

              let coerced = rawSubVal;
              if (coerced === '' || coerced === undefined) {
                coerced = sf.type === 'boolean' ? false : null;
              } else if (sf.type === 'integer' || sf.type === 'decimal') {
                coerced = Number(coerced);
              } else if (sf.type === 'datetime' && typeof coerced === 'string') {
                const initSubRaw = initialData?.[fName]?.[idx]?.[sf.name];
                const initSubLocal =
                  mode === 'edit' && initSubRaw != null && initSubRaw !== ''
                    ? formatUtcInstantToFacilityLocalInput(initSubRaw, facilityTimeZone)
                    : '';
                coerced =
                  initSubLocal && coerced === initSubLocal && typeof initSubRaw === 'string'
                    ? initSubRaw
                    : convertFacilityLocalInputToUtcIso(coerced, facilityTimeZone);
              } else if (sf.type === 'time' && typeof coerced === 'string' && coerced.length === 5) {
                coerced = `${coerced}:00`;
              }
              if (coerced !== null || sf.required || mode === 'edit') {
                cleanRow[sf.name] = coerced;
              }
            }
            sanitizedRows.push(cleanRow);
          });

          sanitizedData[fName] = sanitizedRows;
          if (field.required && sanitizedRows.length === 0) {
            errors[fName] = `${field.label} requires at least one item.`;
          }
          continue;
        }

        // Preserve empty optional values as null rather than coercing to 0 or empty string
        if (val === '' || val === undefined) {
          val = field.type === 'boolean' ? false : null;
        } else if (field.type === 'integer' || field.type === 'decimal') {
          val = Number(val);
        } else if (field.type === 'datetime' && typeof val === 'string') {
          const initialRaw = initialData?.[fName];
          const initialLocal =
            mode === 'edit' && initialRaw != null && initialRaw !== ''
              ? formatUtcInstantToFacilityLocalInput(initialRaw, facilityTimeZone)
              : '';
          val =
            initialLocal && val === initialLocal && typeof initialRaw === 'string'
              ? initialRaw
              : convertFacilityLocalInputToUtcIso(val, facilityTimeZone);
        } else if (field.type === 'time' && typeof val === 'string' && val.length === 5) {
          val = `${val}:00`;
        }

        if (val !== null || field.required || mode === 'edit') {
          sanitizedData[fName] = val;
        }

        const err = validateField(field, formData[fName]);
        if (err) {
          errors[fName] = err;
        }
      }
    }

    if (Object.keys(errors).length > 0) {
      setValidationErrors(errors);
      const firstInvalidKey = Object.keys(errors)[0];
      const firstEl = formRef.current?.querySelector<HTMLElement>(`[name="${firstInvalidKey}"]`);
      firstEl?.focus();
      return;
    }

    // Attach declared concurrency token on edit when contract supports it
    if (mode === 'edit' && schema.concurrency?.requestField) {
      const rev = initialData?.[schema.concurrency.responseField];
      if (rev !== undefined && rev !== null) {
        sanitizedData[schema.concurrency.requestField] = rev;
      }
    }

    onSubmit(sanitizedData);
  };

  const renderInput = (field: FieldDefinition) => {
    const value = formData[field.name] ?? '';
    const error = validationErrors[field.name];
    const readOnly = isFieldReadOnly(field);
    const commonProps = {
      id: `field-${field.name}`,
      name: field.name,
      disabled: readOnly || isSubmitting,
      'aria-required': field.required ? true : undefined,
      'aria-invalid': !!error,
      'aria-describedby': error ? `error-${field.name}` : undefined,
    };

    switch (field.type) {
      case 'select':
      case 'enum':
        return (
          <select
            {...commonProps}
            className={`form-select ${error ? 'input-error' : ''}`}
            value={value === null ? '' : String(value)}
            onChange={(e) => {
              const raw = e.target.value;
              if (raw === '') {
                handleFieldChange(field, '');
                return;
              }
              const matchedOpt = field.options?.find((o) => String(o.value) === raw);
              handleFieldChange(field, matchedOpt ? matchedOpt.value : raw);
            }}
          >
            {!field.required && <option value="">— Select {field.label} —</option>}
            {field.options?.map((opt) => (
              <option key={String(opt.value)} value={String(opt.value)}>
                {opt.label}
              </option>
            ))}
          </select>
        );

      case 'lookup': {
        const lkState = lookupStates[field.name] || { loading: false, error: null, options: [] };
        return (
          <div className="lookup-wrap">
            <select
              {...commonProps}
              className={`form-select ${error ? 'input-error' : ''}`}
              value={value === null ? '' : String(value)}
              onChange={(e) => {
                const raw = e.target.value;
                // Preserve numeric integer IDs (e.g. ItemCategory.id) vs GUID/string IDs
                const isIntId = raw !== '' && /^\d+$/.test(raw) && field.name.toLowerCase().includes('categoryid');
                handleFieldChange(field, raw === '' ? '' : isIntId ? Number(raw) : raw);
              }}
            >
              <option value="">
                {lkState.loading
                  ? `Loading ${field.label}...`
                  : field.lookup?.dependsOnField && !formData[field.lookup.dependsOnField]
                    ? `Select ${field.lookup.dependsOnField} first`
                    : `— Select ${field.label} —`}
              </option>
              {lkState.options.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
            {lkState.error && <span className="field-helper" style={{ color: 'var(--status-danger-text)' }}>{lkState.error}</span>}
          </div>
        );
      }

      case 'treeselect': {
        const tsState = treeStates[field.name] || { loading: false, error: null, nodes: [] };
        return (
          <div className="lookup-wrap">
            <select
              {...commonProps}
              className={`form-select ${error ? 'input-error' : ''}`}
              value={value === null ? '' : String(value)}
              onChange={(e) => {
                const raw = e.target.value;
                const isIntId = raw !== '' && /^\d+$/.test(raw);
                handleFieldChange(field, raw === '' ? '' : isIntId ? Number(raw) : raw);
              }}
            >
              <option value="">
                {tsState.loading ? 'Loading hierarchy...' : '— Root (None) —'}
              </option>
              {tsState.nodes.map((node) => (
                <option key={node.id} value={node.id} disabled={node.disabled}>
                  {node.label}
                </option>
              ))}
            </select>
            {tsState.error && <span className="field-helper" style={{ color: 'var(--status-danger-text)' }}>{tsState.error}</span>}
          </div>
        );
      }

      case 'repeater': {
        const rows: any[] = Array.isArray(formData[field.name]) ? formData[field.name] : [];
        const subFields = field.repeater?.fields || [];
        const maxItems = field.repeater?.maxItems ?? 20;

        const addRow = () => {
          if (readOnly || isSubmitting || rows.length >= maxItems) return;
          const blank: Record<string, any> = {};
          for (const sf of subFields) {
            blank[sf.name] = sf.defaultValue !== undefined ? sf.defaultValue : sf.type === 'boolean' ? false : '';
          }
          handleFieldChange(field, [...rows, blank]);
        };

        const updateRow = (idx: number, subField: FieldDefinition, val: any) => {
          if (readOnly || isSubmitting) return;
          const next = rows.map((r, i) => (i === idx ? { ...r, [subField.name]: val } : r));
          handleFieldChange(field, next);
        };

        const removeRow = (idx: number) => {
          if (readOnly || isSubmitting) return;
          handleFieldChange(field, rows.filter((_, i) => i !== idx));
        };

        return (
          <div className="repeater-box" data-testid={`repeater-${field.name}`}>
            {rows.map((row, idx) => {
              const rowCtx = { ...formData, ...(row || {}) };
              return (
              <div key={idx} className="repeater-item-card">
                <div className="repeater-item-header">
                  <strong>{field.repeater?.itemTitle || 'Item'} #{idx + 1}</strong>
                  <button
                    type="button"
                    className="btn-row-action btn-row-danger"
                    onClick={() => removeRow(idx)}
                    disabled={readOnly || isSubmitting}
                  >
                    Remove
                  </button>
                </div>
                <div className="repeater-subgrid">
                  {subFields.map((sf) => {
                    if (sf.hidden) return null;
                    if (sf.visibleWhen && !evaluateSchemaCondition(sf.visibleWhen, rowCtx)) return null;
                    const subReadOnly =
                      readOnly ||
                      sf.readOnly ||
                      (mode === 'edit' && sf.immutableOnEdit && row?.id != null) ||
                      (sf.superAdminOnlyWrite && !auth?.isSuperAdmin) ||
                      (sf.staffOnlyWrite && !auth?.isStaff) ||
                      (sf.writePermission ? !checkPermission(sf.writePermission) : false) ||
                      (sf.readOnlyWhen ? evaluateSchemaCondition(sf.readOnlyWhen, rowCtx) : false);
                    const subErr =
                      validationErrors[`${field.name}.${idx}.${sf.name}`] ||
                      validationErrors[`${field.name}[${idx}].${sf.name}`];
                    return (
                    <div key={sf.name} className="form-field-group">
                      <label className="field-label" htmlFor={`rep-${field.name}-${idx}-${sf.name}`}>
                        {sf.label}{sf.required && <span className="required-star">*</span>}
                      </label>
                      {sf.type === 'boolean' ? (
                        <input
                          id={`rep-${field.name}-${idx}-${sf.name}`}
                          type="checkbox"
                          className="form-checkbox"
                          disabled={subReadOnly || isSubmitting}
                          checked={Boolean(row[sf.name])}
                          onChange={(e) => updateRow(idx, sf, e.target.checked)}
                        />
                      ) : sf.type === 'select' ? (
                        <select
                          id={`rep-${field.name}-${idx}-${sf.name}`}
                          className={`form-select ${subErr ? 'input-error' : ''}`}
                          disabled={subReadOnly || isSubmitting}
                          value={row[sf.name] ?? ''}
                          onChange={(e) => updateRow(idx, sf, e.target.value)}
                        >
                          {!sf.required && <option value="">— Select —</option>}
                          {sf.options?.map((o) => (
                            <option key={String(o.value)} value={String(o.value)}>{o.label}</option>
                          ))}
                        </select>
                      ) : (
                        <input
                          id={`rep-${field.name}-${idx}-${sf.name}`}
                          type={sf.type === 'email' ? 'email' : sf.type === 'phone' ? 'tel' : sf.type === 'integer' || sf.type === 'decimal' ? 'number' : 'text'}
                          className={`form-input ${subErr ? 'input-error' : ''}`}
                          disabled={subReadOnly || isSubmitting}
                          value={row[sf.name] ?? ''}
                          onChange={(e) => updateRow(idx, sf, e.target.value)}
                        />
                      )}
                      {subErr && <span className="field-error-text">{subErr}</span>}
                    </div>
                    );
                  })}
                </div>
              </div>
              );
            })}
            {!readOnly && (
              <button
                type="button"
                className="btn btn-outline"
                onClick={addRow}
                disabled={rows.length >= maxItems || isSubmitting}
                data-testid={`repeater-add-${field.name}`}
              >
                <AppIcon name="Plus" size="xs" />
                <span>{field.repeater?.addLabel || `+ Add ${field.label}`}</span>
              </button>
            )}
          </div>
        );
      }

      case 'text':
        return (
          <textarea
            {...commonProps}
            className={`form-textarea ${error ? 'input-error' : ''}`}
            rows={3}
            placeholder={field.placeholder}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );

      case 'boolean':
        return (
          <label className="checkbox-label">
            <input
              {...commonProps}
              type="checkbox"
              className="form-checkbox"
              checked={Boolean(value)}
              onChange={(e) => handleFieldChange(field, e.target.checked)}
            />
            <span>{field.placeholder || 'Enable'}</span>
          </label>
        );

      case 'code':
      case 'uom':
        return (
          <input
            {...commonProps}
            type="text"
            className={`form-input code-font ${error ? 'input-error' : ''}`}
            placeholder={field.placeholder}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );

      case 'currency':
        return (
          <input
            {...commonProps}
            type="text"
            maxLength={3}
            className={`form-input code-font currency-input ${error ? 'input-error' : ''}`}
            placeholder={field.placeholder || 'ISO 4217 (e.g. USD, NPR)'}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );

      case 'integer':
      case 'decimal': {
        const stepAttr = field.step !== undefined
          ? String(field.step)
          : field.type === 'decimal'
            ? '0.01'
            : '1';
        return (
          <div className="input-with-suffix">
            <input
              {...commonProps}
              type="number"
              step={stepAttr}
              className={`form-input tabular-nums ${error ? 'input-error' : ''}`}
              placeholder={field.placeholder}
              value={value === null || value === undefined ? '' : value}
              onChange={(e) => {
                const raw = e.target.value;
                if (raw === '') {
                  handleFieldChange(field, '');
                  return;
                }
                const parsed = Number(raw);
                handleFieldChange(field, Number.isNaN(parsed) ? '' : parsed);
              }}
            />
            {field.unitSuffix && <span className="unit-suffix">{field.unitSuffix}</span>}
          </div>
        );
      }

      case 'date': {
        const showBs = activeFacility?.countryCode?.toUpperCase() === 'NP' || activeFacility?.timezone === 'Asia/Kathmandu';
        let bsPreview: string | null = null;
        if (showBs && typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
          const [y, m, d] = value.split('-').map(Number);
          bsPreview = convertGregorianYmdToBs(y, m, d)?.formatted ?? null;
        }
        return (
          <div>
            <input
              {...commonProps}
              type="date"
              className={`form-input ${error ? 'input-error' : ''}`}
              value={value}
              onChange={(e) => handleFieldChange(field, e.target.value)}
            />
            {bsPreview && <span className="field-helper">BS Dual Date: {bsPreview}</span>}
          </div>
        );
      }

      case 'datetime': {
        const showBs = activeFacility?.countryCode?.toUpperCase() === 'NP' || facilityTimeZone === 'Asia/Kathmandu';
        const utcIso = value ? convertFacilityLocalInputToUtcIso(String(value), facilityTimeZone) : null;
        const bsPreview = showBs && utcIso ? convertInstantToBsInTimeZone(utcIso, 'Asia/Kathmandu')?.formatted : null;
        return (
          <div>
            <input
              {...commonProps}
              type="datetime-local"
              className={`form-input ${error ? 'input-error' : ''}`}
              value={value}
              onChange={(e) => handleFieldChange(field, e.target.value)}
            />
            {bsPreview && (
              <span className="field-helper">
                {facilityTimeZone} ({bsPreview})
              </span>
            )}
          </div>
        );
      }

      case 'time':
        return (
          <input
            {...commonProps}
            type="time"
            step="1"
            className={`form-input ${error ? 'input-error' : ''}`}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );

      case 'email':
        return (
          <input
            {...commonProps}
            type="email"
            className={`form-input ${error ? 'input-error' : ''}`}
            placeholder={field.placeholder}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );

      case 'phone':
        return (
          <input
            {...commonProps}
            type="tel"
            className={`form-input ${error ? 'input-error' : ''}`}
            placeholder={field.placeholder}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );

      default:
        return (
          <input
            {...commonProps}
            type="text"
            className={`form-input ${error ? 'input-error' : ''}`}
            placeholder={field.placeholder}
            value={value}
            onChange={(e) => handleFieldChange(field, e.target.value)}
          />
        );
    }
  };

  return (
    <form ref={formRef} className="dynamic-form" onSubmit={handleSubmit} noValidate>
      {errorMessage && (
        <div className="form-alert-error" role="alert" data-testid="form-error-alert">
          <AppIcon name="AlertCircle" size="sm" color="danger" />
          <span>{errorMessage}</span>
        </div>
      )}

      {visibleSections.map((section) => {
        const sectionFields = section.fields
          .map((fname) => fieldMap.get(fname))
          .filter((f): f is FieldDefinition => !!f && isFieldReadable(f));

        const activeWidget =
          section.customWidget || (mode === 'edit' ? section.editOnlyCustomWidget : undefined);

        if (sectionFields.length === 0 && !activeWidget) return null;

        const gridClass =
          section.columns === 1
            ? 'grid-1-col'
            : section.columns === 3
              ? 'grid-3-col'
              : 'grid-2-col';

        return (
          <fieldset key={section.id} className="form-section">
            <legend className="section-legend">
              {section.icon && <AppIcon name={section.icon} size="sm" color="primary" />}
              <span>{section.title}</span>
            </legend>
            {section.description && <p className="section-desc">{section.description}</p>}

            {sectionFields.length > 0 && (
              <div className={`section-fields ${gridClass}`}>
                {sectionFields.map((field) => {
                  const error = validationErrors[field.name];
                  return (
                    <div
                      key={field.name}
                      className={`form-field-group ${field.span === 12 || field.type === 'repeater' ? 'col-span-full' : ''}`}
                    >
                      <label htmlFor={`field-${field.name}`} className="field-label">
                        {field.icon && <AppIcon name={field.icon} size="xs" color="muted" />}
                        <span>{field.label}</span>
                        {field.required && <span className="required-star">*</span>}
                      </label>

                      {renderInput(field)}

                      {field.helperText && !error && (
                        <span className="field-helper">{field.helperText}</span>
                      )}

                      {error && (
                        <span id={`error-${field.name}`} className="field-error-msg" role="alert">
                          {error}
                        </span>
                      )}
                    </div>
                  );
                })}
              </div>
            )}

            {activeWidget && mode === 'edit' && (
              <CustomWidgetRenderer
                widgetName={activeWidget}
                entityData={initialData}
                onRefreshParent={onRefreshParent}
              />
            )}
          </fieldset>
        );
      })}

      <div className="form-sticky-footer">
        {onCancel && (
          <button
            type="button"
            className="btn btn-secondary"
            onClick={onCancel}
            disabled={isSubmitting}
          >
            <AppIcon name="X" size="sm" />
            <span>Cancel</span>
          </button>
        )}
        {!schema.readOnlyCatalog && (
          <button
            type="submit"
            className="btn btn-primary"
            disabled={isSubmitting}
            data-testid="submit-form-btn"
          >
            <AppIcon name={isSubmitting ? 'RefreshCw' : 'Check'} size="sm" />
            <span>
              {isSubmitting
                ? 'Saving...'
                : mode === 'create'
                  ? `Create ${schema.title}`
                  : 'Save Changes'}
            </span>
          </button>
        )}
      </div>

      <style>{`
        .dynamic-form { display: flex; flex-direction: column; gap: 18px; }
        .form-alert-error {
          display: flex;
          align-items: center;
          gap: 10px;
          padding: 12px 16px;
          background: var(--status-danger-bg);
          border: 1px solid var(--status-danger-border);
          color: var(--status-danger-text);
          border-radius: var(--radius-sm);
          font-size: 13.5px;
        }
        .form-section {
          border: 1px solid var(--border-subtle);
          border-radius: var(--radius-sm);
          padding: 16px 18px;
          margin: 0;
          background: #ffffff;
        }
        .section-legend {
          display: flex;
          align-items: center;
          gap: 8px;
          font-size: 14px;
          font-weight: 700;
          color: var(--text-main);
          padding: 0 6px;
        }
        .section-desc { font-size: 12.5px; color: var(--text-muted); margin: 4px 0 14px; }
        .section-fields { display: grid; gap: 14px; }
        .grid-1-col { grid-template-columns: 1fr; }
        .grid-2-col { grid-template-columns: 1fr 1fr; }
        .grid-3-col { grid-template-columns: repeat(3, 1fr); }
        @media (max-width: 768px) {
          .grid-3-col { grid-template-columns: 1fr 1fr; }
        }
        @media (max-width: 640px) {
          .grid-2-col, .grid-3-col { grid-template-columns: 1fr; }
        }
        .form-field-group { display: flex; flex-direction: column; gap: 6px; min-width: 0; }
        .col-span-full { grid-column: 1 / -1; }
        .field-label { display: flex; align-items: center; gap: 6px; font-size: 13px; font-weight: 650; color: var(--text-main); }
        .required-star { color: var(--status-danger-text); font-weight: 700; }
        .form-input, .form-select, .form-textarea {
          width: 100%;
          padding: 9px 12px;
          border-radius: var(--radius-sm);
          border: 1px solid var(--border-actionable);
          font-family: inherit;
          font-size: 13.5px;
          color: var(--text-main);
          background: #ffffff;
        }
        .form-input:disabled, .form-select:disabled, .form-textarea:disabled {
          background: #f1f5f9;
          color: var(--text-muted);
          cursor: not-allowed;
          border-color: #cbd5e1;
        }
        .input-error { border-color: var(--status-danger-border) !important; background: #fffafa !important; }
        .input-with-suffix { display: flex; align-items: center; gap: 8px; }
        .unit-suffix { font-size: 12px; font-weight: 600; color: var(--text-muted); white-space: nowrap; }
        .tabular-nums { font-variant-numeric: tabular-nums; }
        .code-font { font-family: 'JetBrains Mono', 'SF Mono', Consolas, monospace; font-weight: 600; }
        .currency-input { text-transform: uppercase; }
        .field-helper { font-size: 11.5px; color: var(--text-muted); display: block; margin-top: 2px; }
        .field-error-msg { font-size: 12px; font-weight: 600; color: var(--status-danger-text); }
        .checkbox-label { display: flex; align-items: center; gap: 8px; font-size: 13.5px; cursor: pointer; margin-top: 6px; }
        .form-checkbox { width: 18px; height: 18px; cursor: pointer; }
        .repeater-box { display: flex; flex-direction: column; gap: 10px; }
        .repeater-item-card { border: 1px solid var(--border-subtle); border-radius: var(--radius-xs); padding: 12px; background: #fafbfc; }
        .repeater-item-header { display: flex; justify-content: space-between; align-items: center; margin-bottom: 10px; }
        .repeater-subgrid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
        @media (max-width: 640px) { .repeater-subgrid { grid-template-columns: 1fr; } }
        .widget-box { display: flex; flex-direction: column; gap: 10px; }
        .widget-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; }
        .widget-subtext { font-size: 12.5px; color: var(--text-muted); margin-top: 2px; }
        .widget-subgrid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
        @media (max-width: 640px) { .widget-subgrid { grid-template-columns: 1fr; } }
        .widget-check { display: flex; align-items: center; gap: 8px; font-size: 13px; }
        .widget-actions-end { display: flex; justify-content: flex-end; }
        .widget-divider { border-top: 1px dashed var(--border-subtle); margin: 4px 0; }
        .widget-list { list-style: none; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 6px; }
        .widget-list-item { display: flex; justify-content: space-between; align-items: center; padding: 8px 10px; background: #f8fafc; border: 1px solid #e2e8f0; border-radius: var(--radius-xs); font-size: 12.5px; }
        .widget-chips { display: flex; flex-wrap: wrap; gap: 8px; }
        .widget-alert { padding: 8px 12px; border-radius: var(--radius-xs); font-size: 12.5px; }
        .widget-alert-ok { background: var(--status-success-bg); color: var(--status-success-text); }
        .widget-alert-err { background: var(--status-danger-bg); color: var(--status-danger-text); }
        .form-sticky-footer {
          position: sticky;
          bottom: 0;
          background: #ffffff;
          display: flex;
          align-items: center;
          justify-content: flex-end;
          gap: 12px;
          padding: 14px 0 4px;
          border-top: 1px solid var(--border-subtle);
          z-index: 5;
        }
      `}</style>
    </form>
  );
};
