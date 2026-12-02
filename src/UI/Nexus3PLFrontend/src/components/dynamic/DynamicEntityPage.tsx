import React, { useState, useEffect, useCallback, useContext, useMemo, useRef } from 'react';
import { ActionDefinition, EntitySchema } from '../../types/schema';
import { schemaService } from '../../services/schemaService';
import { DynamicList } from './DynamicList';
import { DynamicForm } from './DynamicForm';
import { EffectivePolicyInspector } from './EffectivePolicyInspector';
import { Modal } from '../common/Modal';
import { AppIcon } from '../common/AppIcon';
import { apiClient, ApiError } from '../../services/apiClient';
import { AuthContext } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';

export interface DynamicEntityPageProps {
  entityName: string;
  initialSchema?: EntitySchema;
  customFetchList?: (
    params: { pageNumber: number; pageSize: number; searchTerm?: string; sortBy?: string; sortDescending?: boolean },
    signal?: AbortSignal
  ) => Promise<{ items: any[]; totalCount: number }>;
  customCreate?: (data: any) => Promise<any>;
  customUpdate?: (id: string, data: any) => Promise<any>;
  customDelete?: (id: string) => Promise<any>;
}

function interpolateTemplate(
  template: string,
  context: { id?: any; facilityId?: string | null; clientId?: string | null; itemId?: string | null; row?: any }
): string {
  let result = template;
  const replacements: Record<string, string> = {
    id: context.id != null ? encodeURIComponent(String(context.id)) : '',
    facilityId: context.facilityId ? encodeURIComponent(String(context.facilityId)) : '',
    clientId: context.clientId ? encodeURIComponent(String(context.clientId)) : '',
    itemId: context.itemId ? encodeURIComponent(String(context.itemId)) : '',
  };

  result = result.replace(/\{([A-Za-z0-9_]+)\}/g, (_, key) => {
    if (replacements[key] !== undefined && replacements[key] !== '') {
      return replacements[key];
    }
    if (context.row && context.row[key] !== undefined && context.row[key] !== null) {
      return encodeURIComponent(String(context.row[key]));
    }
    return '';
  });

  return result;
}

function mapProblemDetailsFieldErrors(
  err: any,
  schema: EntitySchema
): { message: string; fieldErrors: Record<string, string> } {
  const fieldErrors: Record<string, string> = {};
  const knownFields = new Map(schema.fields.map((f) => [f.name.toLowerCase(), f.name]));

  const rawErrors = err?.data?.errors;
  if (rawErrors && typeof rawErrors === 'object') {
    for (const [rawKey, msgs] of Object.entries(rawErrors)) {
      const stripped = rawKey.replace(/^request\./i, '');
      // Preserve nested repeater paths like Contacts[0].Email -> contacts.0.email
      const nestedMatch = /^([A-Za-z0-9_]+)\[(\d+)\]\.([A-Za-z0-9_]+)$/.exec(stripped);
      let targetName: string;
      if (nestedMatch) {
        const parentName = knownFields.get(nestedMatch[1].toLowerCase()) || nestedMatch[1].charAt(0).toLowerCase() + nestedMatch[1].slice(1);
        const childName = nestedMatch[3].charAt(0).toLowerCase() + nestedMatch[3].slice(1);
        targetName = `${parentName}.${nestedMatch[2]}.${childName}`;
      } else {
        targetName = knownFields.get(stripped.toLowerCase()) || stripped.charAt(0).toLowerCase() + stripped.slice(1);
      }
      const firstMsg = Array.isArray(msgs) ? String(msgs[0]) : String(msgs);
      if (firstMsg) {
        fieldErrors[targetName] = firstMsg;
      }
    }
  }

  const message =
    err?.data?.detail ||
    err?.data?.title ||
    err?.message ||
    `Operation failed for ${schema.title}.`;

  return { message, fieldErrors };
}

function sortRecords(items: any[], sortBy?: string, direction: 'asc' | 'desc' = 'asc'): any[] {
  if (!sortBy) return items;
  const factor = direction === 'desc' ? -1 : 1;
  return [...items].sort((a, b) => {
    const va = a?.[sortBy];
    const vb = b?.[sortBy];
    if (va == null && vb == null) return 0;
    if (va == null) return -1 * factor;
    if (vb == null) return 1 * factor;
    if (typeof va === 'number' && typeof vb === 'number') {
      return (va - vb) * factor;
    }
    return String(va).localeCompare(String(vb), undefined, { numeric: true, sensitivity: 'base' }) * factor;
  });
}

export const DynamicEntityPage: React.FC<DynamicEntityPageProps> = ({
  entityName,
  initialSchema,
  customFetchList,
  customCreate,
  customUpdate,
  customDelete,
}) => {
  const auth = useContext(AuthContext);
  const user = auth?.user;
  let activeFacility: { id: string; facilityCode?: string; countryCode?: string | null } | null = null;
  try {
    // eslint-disable-next-line react-hooks/rules-of-hooks
    activeFacility = useFacility()?.activeFacility ?? null;
  } catch {
    activeFacility = null;
  }

  const [schema, setSchema] = useState<EntitySchema | null>(initialSchema || null);
  const [loadingSchema, setLoadingSchema] = useState(!initialSchema);
  const [schemaError, setSchemaError] = useState<string | null>(null);

  // Scoped parent selectors (for client-scoped or item-scoped entities)
  const [clientsLookup, setClientsLookup] = useState<any[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>(user?.tenantId || '');
  const [itemsLookup, setItemsLookup] = useState<any[]>([]);
  const [selectedItemId, setSelectedItemId] = useState<string>('');
  const [filterLookups, setFilterLookups] = useState<Record<string, Array<{ value: string; label: string }>>>({});

  // List data state
  const [items, setItems] = useState<any[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(initialSchema?.defaultPageSize || 15);
  const [loadingData, setLoadingData] = useState(true);
  const [dataError, setDataError] = useState<string | null>(null);

  // Filters & sorting
  const [searchTerm, setSearchTerm] = useState('');
  const [filterValues, setFilterValues] = useState<Record<string, string>>({});
  const [sortBy, setSortBy] = useState<string | undefined>();
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>('asc');

  // Form modal state
  const [isFormModalOpen, setIsFormModalOpen] = useState(false);
  const [editingItem, setEditingItem] = useState<any | null>(null);
  const [loadingDetail, setLoadingDetail] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [formFieldErrors, setFormFieldErrors] = useState<Record<string, string>>({});
  const [conflictRecordId, setConflictRecordId] = useState<string | null>(null);

  // Lifecycle action confirmation modal (replaces hardcoded Client deactivate modal)
  const [pendingAction, setPendingAction] = useState<{ action: ActionDefinition; item: any } | null>(null);
  const [actionReason, setActionReason] = useState('');
  const [isExecutingAction, setIsExecutingAction] = useState(false);

  // Effective policy inspector modal
  const [isEffectiveModalOpen, setIsEffectiveModalOpen] = useState(false);

  // Feedback banner
  const [feedback, setFeedback] = useState<{ type: 'success' | 'error'; message: string } | null>(null);
  const scopeGenRef = useRef(0);
  const detailAbortRef = useRef<AbortController | null>(null);
  const permsFingerprint = useMemo(() => (user?.permissions || []).slice().sort().join(','), [user?.permissions]);
  const rolesFingerprint = useMemo(() => (user?.roles || []).slice().sort().join(','), [user?.roles]);

  // Reset parent selectors & lookup caches when entity, facility, or authenticated user changes
  useEffect(() => {
    setSelectedClientId(user?.tenantId || '');
    setSelectedItemId('');
    setClientsLookup([]);
    setItemsLookup([]);
    setFilterLookups({});
    setFeedback(null);
  }, [entityName, activeFacility?.id, user?.userId, user?.tenantId]);

  // Reset selected item when selected client changes
  useEffect(() => {
    setSelectedItemId('');
    setItemsLookup([]);
  }, [selectedClientId]);

  // Reset transient modal/form/list/error state & bump scope generation whenever any scope dimension changes
  useEffect(() => {
    scopeGenRef.current += 1;
    detailAbortRef.current?.abort();
    detailAbortRef.current = null;
    setIsFormModalOpen(false);
    setEditingItem(null);
    setLoadingDetail(false);
    setIsSubmitting(false);
    setIsExecutingAction(false);
    setPendingAction(null);
    setIsEffectiveModalOpen(false);
    setFormError(null);
    setFormFieldErrors({});
    setConflictRecordId(null);
    setItems([]);
    setTotalCount(0);
    setDataError(null);
    setSearchTerm('');
    setFilterValues({});
    setFilterLookups({});
    setFeedback(null);
    setPage(1);
    setSortBy(undefined);
  }, [entityName, activeFacility?.id, selectedClientId, selectedItemId, user?.userId, user?.tenantId, rolesFingerprint, permsFingerprint]);

  // 1. Fetch Authoritative Schema from Server (always revalidate via ETag on navigation/scope change)
  const loadAuthoritativeSchema = useCallback(
    async (signal?: AbortSignal) => {
      if (initialSchema) {
        setSchema(initialSchema);
        setLoadingSchema(false);
        setPageSize(initialSchema.defaultPageSize || 15);
        if (initialSchema.views?.list?.defaultSort) {
          setSortBy(initialSchema.views.list.defaultSort.field);
          setSortDirection(initialSchema.views.list.defaultSort.direction);
        }
        return;
      }

      const myGen = scopeGenRef.current;
      try {
        setLoadingSchema(true);
        setSchemaError(null);
        const res = await schemaService.getSchema(
          entityName,
          {
            userId: user?.userId,
            userType: user?.userType,
            tenantId: user?.tenantId,
            selectedClientId: selectedClientId || null,
            selectedItemId: selectedItemId || null,
            facilityId: activeFacility?.id ?? null,
            countryCode: activeFacility?.countryCode ?? null,
            roles: user?.roles,
            permissions: user?.permissions,
          },
          signal,
          { revalidate: true }
        );
        if (myGen === scopeGenRef.current && !signal?.aborted) {
          setSchema(res);
          setPageSize(res.defaultPageSize || 20);
          if (res.views?.list?.defaultSort) {
            setSortBy(res.views.list.defaultSort.field);
            setSortDirection(res.views.list.defaultSort.direction);
          }
        }
      } catch (err: any) {
        if (myGen === scopeGenRef.current && !signal?.aborted && err.name !== 'AbortError') {
          setSchema(null);
          setSchemaError(err.message || `Failed to load authoritative schema for ${entityName}.`);
        }
      } finally {
        if (myGen === scopeGenRef.current && !signal?.aborted) {
          setLoadingSchema(false);
        }
      }
    },
    [
      entityName,
      initialSchema,
      user?.userId,
      user?.userType,
      user?.tenantId,
      user?.roles,
      user?.permissions,
      selectedClientId,
      selectedItemId,
      activeFacility?.id,
      activeFacility?.countryCode,
    ]
  );

  useEffect(() => {
    const ctrl = new AbortController();
    loadAuthoritativeSchema(ctrl.signal);
    return () => {
      ctrl.abort();
    };
  }, [loadAuthoritativeSchema]);

  // 2. Load parent client / item selectors when required by schema (with AbortController + generation guard)
  useEffect(() => {
    if (!schema) return;
    if (user?.tenantId) {
      setSelectedClientId(user.tenantId);
      return;
    }
    if (schema.scopeRequirement?.requiresClient && auth?.hasPermission('clients:view')) {
      const ctrl = new AbortController();
      const myGen = scopeGenRef.current;
      apiClient<any>('/api/v1/clients?pageSize=100', { signal: ctrl.signal })
        .then((res) => {
          if (myGen !== scopeGenRef.current || ctrl.signal.aborted) return;
          const rows = Array.isArray(res) ? res : res?.items || [];
          setClientsLookup(rows);
          if (rows.length > 0 && !selectedClientId) {
            setSelectedClientId(rows[0].id);
          }
        })
        .catch(() => {
          if (myGen === scopeGenRef.current && !ctrl.signal.aborted) setClientsLookup([]);
        });
      return () => ctrl.abort();
    }
    return undefined;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schema?.name, user?.tenantId, activeFacility?.id]);

  useEffect(() => {
    if (!schema?.scopeRequirement?.requiresParentItem) return;
    const effClient = user?.tenantId || selectedClientId;
    if (!effClient) {
      setItemsLookup([]);
      return;
    }
    const ctrl = new AbortController();
    const myGen = scopeGenRef.current;
    apiClient<any>(`/api/v1/items?clientId=${encodeURIComponent(effClient)}&pageSize=100`, { signal: ctrl.signal })
      .then((res) => {
        if (myGen !== scopeGenRef.current || ctrl.signal.aborted) return;
        const rows = Array.isArray(res) ? res : res?.items || [];
        setItemsLookup(rows);
        if (rows.length > 0 && !selectedItemId) {
          setSelectedItemId(rows[0].id);
        }
      })
      .catch(() => {
        if (myGen === scopeGenRef.current && !ctrl.signal.aborted) setItemsLookup([]);
      });
    return () => ctrl.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schema?.name, schema?.scopeRequirement?.requiresParentItem, selectedClientId, user?.tenantId]);

  // Load lookup filter dropdown options
  useEffect(() => {
    if (!schema?.filters) return;
    const ctrl = new AbortController();
    const myGen = scopeGenRef.current;
    for (const fl of schema.filters) {
      if (fl.type !== 'lookup' || !fl.lookup) continue;
      apiClient<any>(fl.lookup.endpoint, { signal: ctrl.signal })
        .then((res) => {
          if (myGen !== scopeGenRef.current || ctrl.signal.aborted) return;
          const rows = Array.isArray(res) ? res : res?.items || [];
          setFilterLookups((prev) => ({
            ...prev,
            [fl.queryParam]: rows.map((r: any) => ({
              value: String(r[fl.lookup!.valueField]),
              label: fl.lookup!.secondaryLabelField
                ? `${r[fl.lookup!.secondaryLabelField]} — ${r[fl.lookup!.labelField]}`
                : String(r[fl.lookup!.labelField]),
            })),
          }));
        })
        .catch(() => { });
    }
    return () => ctrl.abort();
  }, [schema?.name, schema?.filters]);

  const effectiveClientId = useMemo(
    () => user?.tenantId || selectedClientId || null,
    [user?.tenantId, selectedClientId]
  );

  // 3. Fetch Entity Data generically using schema.endpoints.list & schema.listResponseMode
  const loadData = useCallback(
    async (signal?: AbortSignal) => {
      if (!schema) return;
      const myGen = scopeGenRef.current;

      try {
        setLoadingData(true);
        setDataError(null);

        if (customFetchList) {
          const customRes = await customFetchList(
            {
              pageNumber: page,
              pageSize,
              searchTerm: searchTerm.trim() || undefined,
              sortBy,
              sortDescending: sortDirection === 'desc',
            },
            signal
          );
          if (myGen !== scopeGenRef.current) return;
          setItems(customRes.items);
          setTotalCount(customRes.totalCount);
          return;
        }

        if (schema.scopeRequirement?.requiresFacility && !activeFacility?.id) {
          setItems([]);
          setTotalCount(0);
          return;
        }

        if (schema.scopeRequirement?.requiresClient && !effectiveClientId) {
          setItems([]);
          setTotalCount(0);
          return;
        }

        if (schema.scopeRequirement?.requiresParentItem && !selectedItemId) {
          setItems([]);
          setTotalCount(0);
          return;
        }

        let endpoint = interpolateTemplate(schema.endpoints.list, {
          facilityId: activeFacility?.id,
          clientId: effectiveClientId,
          itemId: selectedItemId,
        });

        const isPaged = schema.listResponseMode !== 'array';
        const urlObj = new URL(endpoint, 'http://localhost');

        if (isPaged) {
          urlObj.searchParams.set('pageNumber', String(page));
          urlObj.searchParams.set('pageSize', String(pageSize));
          const searchParam = schema.searchParamName === undefined ? 'searchTerm' : schema.searchParamName;
          if (searchTerm.trim() && searchParam) {
            urlObj.searchParams.set(searchParam, searchTerm.trim());
          }
          if (sortBy) {
            urlObj.searchParams.set('sortBy', sortBy);
            urlObj.searchParams.set('sortDescending', String(sortDirection === 'desc'));
          }
          if (activeFacility?.id && schema.scopeRequirement?.requiresFacility && !urlObj.searchParams.has('facilityId')) {
            urlObj.searchParams.set('facilityId', activeFacility.id);
          }
          if (effectiveClientId && schema.scopeRequirement?.requiresClient && !urlObj.searchParams.has('clientId')) {
            urlObj.searchParams.set('clientId', effectiveClientId);
          }
        }

        for (const [k, v] of Object.entries(filterValues)) {
          if (v !== '' && v != null) {
            urlObj.searchParams.set(k, v);
          }
        }

        const finalUrl = `${urlObj.pathname}${urlObj.search}`;
        const raw = await apiClient<any>(finalUrl, { method: 'GET', signal });
        if (myGen !== scopeGenRef.current) return;

        if (isPaged && raw && !Array.isArray(raw)) {
          setItems(raw.items || []);
          setTotalCount(raw.totalCount ?? (raw.items?.length || 0));
        } else {
          // Array response: apply client-side search, filter, sort, and single pagination cleanly
          let rows: any[] = Array.isArray(raw) ? raw : raw?.items || [];
          const term = searchTerm.trim().toLowerCase();
          if (term) {
            const searchFields = schema.views.list.searchFields || schema.fields.map((f) => f.name);
            rows = rows.filter((r) =>
              searchFields.some((sf) => String(r?.[sf] ?? '').toLowerCase().includes(term))
            );
          }
          for (const [k, v] of Object.entries(filterValues)) {
            if (v !== '' && v != null) {
              rows = rows.filter((r) => {
                if (r?.[k] === undefined) return true;
                return String(r[k]).toLowerCase() === v.toLowerCase();
              });
            }
          }
          rows = sortRecords(rows, sortBy, sortDirection);
          const total = rows.length;
          const startIdx = (page - 1) * pageSize;
          setItems(rows.slice(startIdx, startIdx + pageSize));
          setTotalCount(total);
        }
      } catch (err: any) {
        if (err.name !== 'AbortError' && myGen === scopeGenRef.current) {
          setDataError(err.message || `Failed to load ${schema.pluralTitle.toLowerCase()}.`);
        }
      } finally {
        if (myGen === scopeGenRef.current) {
          setLoadingData(false);
        }
      }
    },
    [schema, page, pageSize, searchTerm, filterValues, sortBy, sortDirection, customFetchList, activeFacility?.id, effectiveClientId, selectedItemId]
  );

  useEffect(() => {
    if (!schema) return;
    const ctrl = new AbortController();
    loadData(ctrl.signal);
    return () => ctrl.abort();
  }, [schema, loadData]);

  const handleSearchChange = (term: string) => {
    setSearchTerm(term);
    setPage(1);
  };

  const handleFilterChange = (queryParam: string, value: string) => {
    setFilterValues((prev) => ({ ...prev, [queryParam]: value }));
    setPage(1);
  };

  const handleSortChange = (field: string) => {
    if (sortBy === field) {
      setSortDirection((prev) => (prev === 'asc' ? 'desc' : 'asc'));
    } else {
      setSortBy(field);
      setSortDirection('asc');
    }
    setPage(1);
  };

  const loadAuthoritativeDetail = async (item: any, signal?: AbortSignal) => {
    if (!schema) return item;
    const pk = item[schema.primaryKey];
    if (!schema.endpoints.get) return item;

    let getUrl = interpolateTemplate(schema.endpoints.get, {
      id: pk,
      facilityId: activeFacility?.id,
      clientId: item.clientId || effectiveClientId,
      itemId: item.itemId || selectedItemId,
      row: item,
    });
    if (schema.scopeRequirement?.requiresClient && effectiveClientId && !getUrl.includes('clientId=')) {
      getUrl += `${getUrl.includes('?') ? '&' : '?'}clientId=${encodeURIComponent(effectiveClientId)}`;
    }
    return await apiClient<any>(getUrl, { method: 'GET', signal });
  };

  const handleAction = async (actionId: string, item?: any) => {
    if (!schema) return;

    if (actionId === 'inspect-effective') {
      setIsEffectiveModalOpen(true);
      return;
    }

    if (actionId === 'create') {
      setEditingItem(null);
      setFormError(null);
      setFormFieldErrors({});
      setConflictRecordId(null);
      setIsFormModalOpen(true);
      return;
    }

    if ((actionId === 'edit' || actionId === 'view') && item) {
      setFormError(null);
      setFormFieldErrors({});
      setConflictRecordId(null);
      const pk = item[schema.primaryKey];
      const myGen = scopeGenRef.current;
      detailAbortRef.current?.abort();
      const ctrl = new AbortController();
      detailAbortRef.current = ctrl;
      try {
        setLoadingDetail(true);
        const detailData = await loadAuthoritativeDetail(item, ctrl.signal);
        if (myGen !== scopeGenRef.current || ctrl.signal.aborted) return;
        setEditingItem(detailData);
        setIsFormModalOpen(true);
      } catch (err: any) {
        if (myGen !== scopeGenRef.current || ctrl.signal.aborted || err.name === 'AbortError') return;
        setFeedback({
          type: 'error',
          message: err.message || `Failed to load authoritative details for ${schema.title} '${pk}'.`,
        });
      } finally {
        if (myGen === scopeGenRef.current) {
          setLoadingDetail(false);
        }
      }
      return;
    }

    const actionDef = schema.actions.find((a) => a.id === actionId);
    if (!actionDef || !item) return;

    if (actionDef.confirmPrompt || actionDef.requiresReason) {
      setActionReason('');
      setPendingAction({ action: actionDef, item });
      return;
    }

    await executeRowLifecycleAction(actionDef, item, '');
  };

  const executeRowLifecycleAction = async (actionDef: ActionDefinition, item: any, reasonText: string) => {
    if (!schema) return;
    const pk = item[schema.primaryKey];
    const myGen = scopeGenRef.current;

    try {
      setIsExecutingAction(true);

      if (actionDef.id === 'deactivate' && customDelete) {
        await customDelete(pk);
      } else {
        const targetTemplate = actionDef.endpoint || schema.endpoints.delete;
        if (!targetTemplate) {
          throw new Error(`${actionDef.label} operation is not supported for entity '${entityName}'.`);
        }

        const method = (actionDef.httpMethod || (actionDef.id === 'delete' || actionDef.id === 'deactivate' ? 'DELETE' : 'POST')).toUpperCase();
        const url = interpolateTemplate(targetTemplate, {
          id: pk,
          facilityId: activeFacility?.id,
          clientId: item.clientId || effectiveClientId,
          itemId: item.itemId || selectedItemId,
          row: item,
        });

        const payload: Record<string, any> = { ...(actionDef.staticPayload || {}) };
        if (actionDef.requiresReason && actionDef.reasonField) {
          payload[actionDef.reasonField] = reasonText.trim();
        }
        if (actionDef.includeConcurrencyToken && schema.concurrency?.requestField) {
          const rev = item[schema.concurrency.responseField];
          if (rev !== undefined && rev !== null) {
            payload[schema.concurrency.requestField] = rev;
          }
        }

        const hasBody = method !== 'DELETE' && (Object.keys(payload).length > 0 || method === 'PATCH' || method === 'POST' || method === 'PUT');
        await apiClient(url, {
          method,
          body: hasBody ? JSON.stringify(payload) : undefined,
        });
      }

      if (myGen !== scopeGenRef.current) return;
      setFeedback({
        type: 'success',
        message: `${schema.title} '${pk}' ${actionDef.label.toLowerCase()} completed.`,
      });
      setPendingAction(null);
      loadData();
    } catch (err: any) {
      if (myGen !== scopeGenRef.current) return;
      setFeedback({
        type: 'error',
        message: err?.data?.detail || err?.message || `Failed to execute ${actionDef.label} on ${schema.title}.`,
      });
    } finally {
      if (myGen === scopeGenRef.current) {
        setIsExecutingAction(false);
      }
    }
  };

  const handleFormSubmit = async (formData: Record<string, any>) => {
    if (!schema) return;
    const myGen = scopeGenRef.current;

    try {
      setIsSubmitting(true);
      setFormError(null);
      setFormFieldErrors({});
      setConflictRecordId(null);

      if (editingItem) {
        const pk = editingItem[schema.primaryKey];
        if (customUpdate) {
          await customUpdate(pk, formData);
        } else {
          if (!schema.endpoints.update) {
            throw new Error(`Update operation is not supported for entity '${entityName}'.`);
          }
          const updateAction = schema.actions.find((a) => a.id === 'edit');
          const method = (updateAction?.httpMethod || 'PUT').toUpperCase();
          let url = interpolateTemplate(updateAction?.endpoint || schema.endpoints.update, {
            id: pk,
            facilityId: activeFacility?.id,
            clientId: editingItem.clientId || effectiveClientId,
            itemId: editingItem.itemId || selectedItemId,
            row: editingItem,
          });
          if (schema.scopeRequirement?.requiresClient && effectiveClientId && !url.includes('clientId=')) {
            url += `${url.includes('?') ? '&' : '?'}clientId=${encodeURIComponent(effectiveClientId)}`;
          }

          const payload = { ...formData };
          if (schema.scopeRequirement?.requiresClient && payload.clientId == null) {
            const scopedClientId = editingItem?.clientId || effectiveClientId;
            if (scopedClientId) {
              payload.clientId = scopedClientId;
            }
          }

          await apiClient(url, {
            method,
            body: JSON.stringify(payload),
          });
        }

        if (myGen !== scopeGenRef.current) return;
        setFeedback({
          type: 'success',
          message: `${schema.title} '${pk}' updated successfully.`,
        });
      } else {
        if (customCreate) {
          await customCreate(formData);
        } else {
          if (!schema.endpoints.create) {
            throw new Error(`Create operation is not supported for entity '${entityName}'.`);
          }
          const createAction = schema.actions.find((a) => a.id === 'create');
          const method = (createAction?.httpMethod || 'POST').toUpperCase();
          let url = interpolateTemplate(createAction?.endpoint || schema.endpoints.create, {
            facilityId: activeFacility?.id,
            clientId: formData.clientId || effectiveClientId,
            itemId: formData.itemId || selectedItemId,
          });
          if (schema.scopeRequirement?.requiresClient && (formData.clientId || effectiveClientId) && !url.includes('clientId=')) {
            url += `${url.includes('?') ? '&' : '?'}clientId=${encodeURIComponent(String(formData.clientId || effectiveClientId))}`;
          }

          const payload = { ...formData };
          if (schema.scopeRequirement?.requiresClient && payload.clientId == null) {
            const scopedClientId = editingItem?.clientId || effectiveClientId;
            if (scopedClientId) {
              payload.clientId = scopedClientId;
            }
          }

          await apiClient(url, {
            method,
            body: JSON.stringify(payload),
          });
        }

        if (myGen !== scopeGenRef.current) return;
        setFeedback({
          type: 'success',
          message: `New ${schema.title} created successfully.`,
        });
      }

      setIsFormModalOpen(false);
      loadData();
    } catch (err: any) {
      if (myGen !== scopeGenRef.current) return;
      if (err instanceof ApiError && err.status === 409 && editingItem) {
        setConflictRecordId(String(editingItem[schema.primaryKey]));
        setFormError(
          err?.data?.detail ||
          'Concurrency conflict: this record was modified by another user. Reload the latest version before saving.'
        );
      } else {
        const mapped = mapProblemDetailsFieldErrors(err, schema);
        setFormError(mapped.message);
        setFormFieldErrors(mapped.fieldErrors);
      }
    } finally {
      if (myGen === scopeGenRef.current) {
        setIsSubmitting(false);
      }
    }
  };

  const handleReloadAfterConflict = async () => {
    if (!editingItem || !schema) return;
    const myGen = scopeGenRef.current;
    detailAbortRef.current?.abort();
    const ctrl = new AbortController();
    detailAbortRef.current = ctrl;
    try {
      setLoadingDetail(true);
      const fresh = await loadAuthoritativeDetail(editingItem, ctrl.signal);
      if (myGen !== scopeGenRef.current || ctrl.signal.aborted) return;
      setEditingItem(fresh);
      setConflictRecordId(null);
      setFormError(null);
      setFormFieldErrors({});
    } catch (err: any) {
      if (myGen !== scopeGenRef.current || ctrl.signal.aborted || err.name === 'AbortError') return;
      setFormError(err?.message || 'Failed to reload latest record.');
    } finally {
      if (myGen === scopeGenRef.current) {
        setLoadingDetail(false);
      }
    }
  };

  if (loadingSchema) {
    return (
      <div className="card loading-schema-card" role="status">
        <AppIcon name="RefreshCw" size="md" color="primary" className="spin-icon" />
        <span>Initializing metadata schema for {entityName}...</span>
      </div>
    );
  }

  if (schemaError || !schema) {
    return (
      <div className="card error-schema-card" role="alert" data-testid="schema-error-card">
        <AppIcon name="AlertTriangle" size="lg" color="danger" />
        <h3>Schema Access Error</h3>
        <p>{schemaError || `Unable to load schema definition for '${entityName}'.`}</p>
        <button type="button" className="btn btn-secondary" onClick={() => window.location.reload()}>
          Retry
        </button>
      </div>
    );
  }

  const scopeDefaults: Record<string, any> = {};
  if (activeFacility?.id) scopeDefaults.facilityId = activeFacility.id;
  if (effectiveClientId) scopeDefaults.clientId = effectiveClientId;
  if (selectedItemId) scopeDefaults.itemId = selectedItemId;

  const isReadOnlyForm = schema.readOnlyCatalog || (!!editingItem && !schema.endpoints.update && !customUpdate);

  return (
    <div className="dynamic-entity-page">
      {/* PAGE HEADER */}
      <div className="card entity-header-card">
        <div className="card-header-flex">
          <div className="header-title-wrap">
            {schema.icon && (
              <div className="entity-icon-pill">
                <AppIcon name={schema.icon} size="md" color="primary" />
              </div>
            )}
            <div>
              <h2 className="card-title">{schema.pluralTitle}</h2>
              {schema.description && <p className="card-subtitle">{schema.description}</p>}
            </div>
          </div>

          <div className="scope-selector-group">
            {schema.scopeRequirement?.requiresClient && !user?.tenantId && clientsLookup.length > 0 && (
              <label className="scope-select-label">
                <span>Client Scope</span>
                <select
                  className="filter-select"
                  value={selectedClientId}
                  onChange={(e) => {
                    setSelectedClientId(e.target.value);
                    setSelectedItemId('');
                    setPage(1);
                  }}
                  data-testid="scope-client-select"
                >
                  {clientsLookup.map((c) => (
                    <option key={c.id} value={c.id}>{c.accountCode} — {c.companyName}</option>
                  ))}
                </select>
              </label>
            )}
            {schema.scopeRequirement?.requiresParentItem && itemsLookup.length > 0 && (
              <label className="scope-select-label">
                <span>Item (SKU)</span>
                <select
                  className="filter-select"
                  value={selectedItemId}
                  onChange={(e) => {
                    setSelectedItemId(e.target.value);
                    setPage(1);
                  }}
                  data-testid="scope-item-select"
                >
                  {itemsLookup.map((it) => (
                    <option key={it.id} value={it.id}>{it.sku} — {it.description}</option>
                  ))}
                </select>
              </label>
            )}
          </div>
        </div>
      </div>

      {feedback && (
        <div
          className={`alert-notice ${feedback.type === 'success' ? 'alert-success' : 'alert-danger'}`}
          role="alert"
          data-testid="feedback-banner"
        >
          <AppIcon
            name={feedback.type === 'success' ? 'CheckCircle2' : 'AlertCircle'}
            size="sm"
            color={feedback.type === 'success' ? 'success' : 'danger'}
          />
          <span style={{ flex: 1 }}>{feedback.message}</span>
          <button
            type="button"
            className="alert-dismiss-btn"
            onClick={() => setFeedback(null)}
            aria-label="Dismiss feedback alert"
          >
            <AppIcon name="X" size="xs" />
          </button>
        </div>
      )}

      {/* DYNAMIC LIST */}
      <DynamicList
        schema={schema}
        items={items}
        totalCount={totalCount}
        page={page}
        pageSize={pageSize}
        loading={loadingData || loadingDetail}
        error={dataError}
        searchTerm={searchTerm}
        filterValues={filterValues}
        sortBy={sortBy}
        sortDirection={sortDirection}
        onSearchChange={handleSearchChange}
        onFilterChange={handleFilterChange}
        onSortChange={handleSortChange}
        onPageChange={setPage}
        onPageSizeChange={(sz) => {
          setPageSize(sz);
          setPage(1);
        }}
        onRefresh={() => {
          loadAuthoritativeSchema();
          loadData();
        }}
        onAction={handleAction}
        lookupOptionsByFilter={filterLookups}
      />

      {/* GENERIC CREATE / EDIT / INSPECT MODAL */}
      <Modal
        isOpen={isFormModalOpen}
        onClose={() => setIsFormModalOpen(false)}
        title={
          isReadOnlyForm && editingItem
            ? `Inspect ${schema.title}`
            : editingItem
              ? `Edit ${schema.title}`
              : `New ${schema.title}`
        }
        subtitle={schema.description}
        icon={schema.icon}
        maxWidth="760px"
      >
        {conflictRecordId && (
          <div className="conflict-banner" role="alert" data-testid="concurrency-conflict-banner">
            <span>Record was modified concurrently on the server.</span>
            <button
              type="button"
              className="btn btn-outline"
              onClick={handleReloadAfterConflict}
              data-testid="reload-latest-btn"
            >
              Reload Latest Record
            </button>
          </div>
        )}
        <DynamicForm
          key={`${schema.name}:${editingItem?.[schema.primaryKey] ?? 'create'}:${editingItem?.configRevision ?? editingItem?.version ?? '0'}:${scopeGenRef.current}`}
          schema={schema}
          initialData={editingItem || undefined}
          onSubmit={handleFormSubmit}
          onCancel={() => setIsFormModalOpen(false)}
          onRefreshParent={(() => {
            const boundScopeGen = scopeGenRef.current;
            const boundEditingItem = editingItem;
            return async () => {
              if (boundScopeGen !== scopeGenRef.current) return;
              try {
                if (boundEditingItem) {
                  const fresh = await loadAuthoritativeDetail(boundEditingItem);
                  if (boundScopeGen !== scopeGenRef.current) return;
                  setEditingItem(fresh);
                }
              } catch (err: any) {
                if (err?.name === 'AbortError' || boundScopeGen !== scopeGenRef.current) return;
              }
              if (boundScopeGen !== scopeGenRef.current) return;
              loadData();
            };
          })()}
          isSubmitting={isSubmitting}
          errorMessage={formError}
          fieldErrors={formFieldErrors}
          mode={editingItem ? 'edit' : 'create'}
          scopeDefaults={scopeDefaults}
        />
      </Modal>

      {/* GENERIC LIFECYCLE CONFIRMATION & REASON MODAL */}
      <Modal
        isOpen={!!pendingAction}
        onClose={() => setPendingAction(null)}
        title={`${pendingAction?.action.label || 'Confirm'} ${schema.title}`}
        icon={pendingAction?.action.icon || 'AlertTriangle'}
        maxWidth="500px"
        footer={
          <>
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setPendingAction(null)}
              disabled={isExecutingAction}
            >
              Cancel
            </button>
            <button
              type="button"
              className={`btn btn-${pendingAction?.action.variant === 'danger' ? 'danger' : 'primary'}`}
              onClick={() => {
                if (pendingAction) {
                  executeRowLifecycleAction(pendingAction.action, pendingAction.item, actionReason);
                }
              }}
              disabled={isExecutingAction || (!!pendingAction?.action.requiresReason && !actionReason.trim())}
              data-testid="confirm-deactivate-btn"
            >
              <span>{isExecutingAction ? 'Processing...' : `Confirm ${pendingAction?.action.label || ''}`}</span>
            </button>
          </>
        }
      >
        <div className="deactivate-confirm-body">
          <p>{pendingAction?.action.confirmPrompt || `Proceed with ${pendingAction?.action.label} on this ${schema.title}?`}</p>
          {pendingAction?.action.requiresReason && (
            <div className="form-field-group" style={{ marginTop: '12px' }}>
              <label htmlFor="action-reason-input" className="field-label">
                {pendingAction.action.reasonLabel || 'Reason'} <span className="required-star">*</span>
              </label>
              <textarea
                id="action-reason-input"
                className="form-textarea"
                rows={3}
                value={actionReason}
                onChange={(e) => setActionReason(e.target.value)}
                placeholder="Enter required audit reason..."
                data-testid="action-reason-input"
              />
            </div>
          )}
        </div>
      </Modal>

      {/* EFFECTIVE POLICY INSPECTOR MODAL */}
      <Modal
        isOpen={isEffectiveModalOpen}
        onClose={() => setIsEffectiveModalOpen(false)}
        title={`Effective ${schema.title} Inspector`}
        subtitle="Resolves the authoritative active policy across Facility Default and Client Override precedence."
        icon="Eye"
        maxWidth="680px"
      >
        <EffectivePolicyInspector schema={schema} onClose={() => setIsEffectiveModalOpen(false)} />
      </Modal>

      <style>{`
        .dynamic-entity-page { display: flex; flex-direction: column; gap: 16px; min-width: 0; }
        .entity-header-card { margin-bottom: 4px; }
        .card-header-flex { display: flex; align-items: center; justify-content: space-between; gap: 16px; flex-wrap: wrap; }
        .header-title-wrap { display: flex; align-items: center; gap: 12px; }
        .entity-icon-pill {
          display: flex; align-items: center; justify-content: center;
          width: 40px; height: 40px; border-radius: var(--radius-sm);
          background: var(--brand-primary-light); border: 1px solid #dbeafe; flex-shrink: 0;
        }
        .scope-selector-group { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
        .scope-select-label { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 600; color: var(--text-muted); }
        .loading-schema-card, .error-schema-card {
          display: flex; flex-direction: column; align-items: center; justify-content: center;
          gap: 12px; padding: 48px; text-align: center;
        }
        .alert-notice {
          display: flex; align-items: center; gap: 12px; padding: 12px 18px;
          border-radius: var(--radius-sm); font-size: 13.5px; font-weight: 500;
        }
        .alert-success { background: var(--status-success-bg); border: 1px solid var(--status-success-border); color: var(--status-success-text); }
        .alert-danger { background: var(--status-danger-bg); border: 1px solid var(--status-danger-border); color: var(--status-danger-text); }
        .alert-dismiss-btn { color: inherit; opacity: 0.7; }
        .conflict-banner {
          display: flex; align-items: center; justify-content: space-between; gap: 12px;
          padding: 12px 14px; margin-bottom: 14px;
          background: var(--status-warning-bg); border: 1px solid var(--status-warning-border);
          color: var(--status-warning-text); border-radius: var(--radius-sm); font-size: 13px; flex-wrap: wrap;
        }
        .deactivate-confirm-body { font-size: 14px; line-height: 1.5; color: var(--text-main); }
      `}</style>
    </div>
  );
};
