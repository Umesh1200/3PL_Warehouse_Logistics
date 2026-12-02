import { EntitySchema, SchemaRegistryEntry } from '../types/schema';
import { ApiError, AuthExpiredError, executeSingleFlightRefresh, requestManager, tokenManager } from './apiClient';

/**
 * Isolated test fixture schema for Client entity.
 * Intended ONLY for isolated component unit testing and mock fixtures.
 * In production runtime, schema resolution always resolves authoritatively from the backend.
 */
export const TEST_CLIENT_SCHEMA_FIXTURE: EntitySchema = {
  name: 'Client',
  version: '1.0.0',
  title: 'Client Tenant',
  pluralTitle: 'Client Tenants',
  description: 'Multi-tenant accounts, billing currencies, and service level agreements.',
  icon: 'Building',
  primaryKey: 'id',
  endpoints: {
    list: '/api/v1/clients',
    get: '/api/v1/clients/{id}',
    create: '/api/v1/clients',
    update: '/api/v1/clients/{id}',
    delete: '/api/v1/clients/{id}',
  },
  permissions: {
    view: 'clients:view',
    create: 'clients:create',
    edit: 'clients:edit',
    delete: 'clients:delete',
  },
  fields: [
    {
      name: 'id',
      label: 'Client ID',
      type: 'string',
      readOnly: true,
      hidden: true,
    },
    {
      name: 'accountCode',
      label: 'Client Code',
      type: 'code',
      required: true,
      immutableOnEdit: true,
      placeholder: 'e.g. APEX_LOGISTICS',
      icon: 'Barcode',
      helperText: 'Uppercase alphanumeric partition code (min 3 chars).',
      validation: {
        min: 3,
        max: 50,
        pattern: '^[A-Z0-9_\\-]+$',
        message: 'Account code must contain uppercase letters, numbers, hyphens or underscores.',
      },
    },
    {
      name: 'companyName',
      label: 'Company Name',
      type: 'string',
      required: true,
      placeholder: 'Legal corporate name',
      icon: 'Building',
      validation: {
        min: 2,
        max: 200,
        message: 'Company name is required (max 200 characters).',
      },
    },
    {
      name: 'slaTier',
      label: 'SLA Tier',
      type: 'select',
      required: true,
      defaultValue: 1,
      icon: 'Sparkles',
      options: [
        { value: 1, label: 'Standard', variant: 'info' },
        { value: 2, label: 'Silver', variant: 'info' },
        { value: 3, label: 'Gold', variant: 'warning' },
        { value: 4, label: 'Platinum', variant: 'success' },
        { value: 'Standard', label: 'Standard', variant: 'info' },
        { value: 'Silver', label: 'Silver', variant: 'info' },
        { value: 'Gold', label: 'Gold', variant: 'warning' },
        { value: 'Platinum', label: 'Platinum', variant: 'success' },
      ],
    },
    {
      name: 'currency',
      label: 'Billing Currency',
      type: 'currency',
      required: true,
      defaultValue: '',
      placeholder: 'ISO 4217 (e.g. USD, NPR)',
      icon: 'DollarSign',
      validation: {
        min: 3,
        max: 3,
        message: 'Currency must be a 3-character ISO code.',
      },
    },
    {
      name: 'status',
      label: 'Status',
      type: 'select',
      required: true,
      defaultValue: 2,
      icon: 'CheckCircle2',
      options: [
        { value: 1, label: 'Onboarding', variant: 'info' },
        { value: 2, label: 'Active', variant: 'success' },
        { value: 3, label: 'Suspended', variant: 'warning' },
        { value: 4, label: 'Terminated', variant: 'danger' },
        { value: 'Onboarding', label: 'Onboarding', variant: 'info' },
        { value: 'Active', label: 'Active', variant: 'success' },
        { value: 'Suspended', label: 'Suspended', variant: 'warning' },
        { value: 'Terminated', label: 'Terminated', variant: 'danger' },
      ],
    },
    {
      name: 'createdAt',
      label: 'Created At',
      type: 'date',
      readOnly: true,
      icon: 'Calendar',
    },
    {
      name: 'activeUsersCount',
      label: 'Active Users',
      type: 'integer',
      readOnly: true,
      icon: 'Users',
    },
  ],
  views: {
    list: {
      columns: [
        { field: 'accountCode', label: 'Client Code', width: '150px', sortable: true, format: 'code' },
        { field: 'companyName', label: 'Company Name', sortable: true, format: 'text' },
        { field: 'slaTier', label: 'SLA Tier', width: '130px', sortable: true, format: 'badge' },
        { field: 'currency', label: 'Currency', width: '110px', align: 'center', sortable: true, format: 'currency' },
        { field: 'status', label: 'Status', width: '120px', align: 'center', sortable: true, format: 'badge' },
        { field: 'createdAt', label: 'Created', width: '130px', align: 'right', sortable: true, format: 'date' },
      ],
      defaultSort: {
        field: 'createdAt',
        direction: 'desc',
      },
      searchFields: ['companyName', 'accountCode'],
      emptyState: {
        icon: 'Building',
        title: 'No Client Tenants Found',
        description: 'No client records match the query criteria. Create a new client to get started.',
        actionLabel: '+ New Client',
      },
    },
    form: {
      sections: [
        {
          id: 'core',
          title: 'Tenant Identity & SLA Configuration',
          description: 'Primary organization details, account partition identifier, and billing settings.',
          icon: 'Building',
          columns: 2,
          fields: ['companyName', 'accountCode', 'slaTier', 'currency', 'status'],
        },
      ],
    },
  },
  actions: [
    {
      id: 'create',
      label: 'New Client',
      icon: 'Plus',
      variant: 'primary',
      target: 'header',
      permission: 'clients:create',
    },
    {
      id: 'edit',
      label: 'Edit Details',
      icon: 'Edit2',
      variant: 'secondary',
      target: 'row',
      permission: 'clients:edit',
    },
    {
      id: 'deactivate',
      label: 'Deactivate',
      icon: 'Trash2',
      variant: 'danger',
      target: 'row',
      permission: 'clients:delete',
      confirmPrompt: 'Are you sure you want to deactivate this client tenant? Operational intake will be paused.',
    },
  ],
};

/** @deprecated Alias preserved for isolated test backwards compatibility */
export const DEFAULT_CLIENT_SCHEMA = TEST_CLIENT_SCHEMA_FIXTURE;

export interface AuthSchemaScope {
  userId?: string | null;
  userType?: string | number | null;
  tenantId?: string | null;
  selectedClientId?: string | null;
  selectedItemId?: string | null;
  facilityId?: string | null;
  countryCode?: string | null;
  roles?: string[];
  permissions?: string[];
}

export interface GetSchemaOptions {
  revalidate?: boolean;
}

const DEFAULT_SCHEMA_TTL_MS = 60_000;

interface CachedSchemaEntry {
  schema: EntitySchema;
  etag: string | null;
  cachedAt: number;
}

interface CachedRegistryEntry {
  entries: SchemaRegistryEntry[];
  etag: string | null;
  cachedAt: number;
}

// Strictly in-memory cache — NEVER stored in localStorage or sessionStorage
const schemaCache = new Map<string, CachedSchemaEntry>();
const registryCache = new Map<string, CachedRegistryEntry>();
const inFlightSchemaRequests = new Map<string, Promise<EntitySchema>>();
const inFlightRegistryRequests = new Map<string, Promise<SchemaRegistryEntry[]>>();
let cacheGeneration = 0;

// Automatically wipe schema cache on passive 401 session expiry
tokenManager.subscribeAuth((isAuthenticated) => {
  if (!isAuthenticated) {
    cacheGeneration += 1;
    schemaCache.clear();
    registryCache.clear();
    inFlightSchemaRequests.clear();
    inFlightRegistryRequests.clear();
  }
});

export function buildSchemaScopeKey(authScope?: AuthSchemaScope): string {
  if (!authScope?.userId) {
    return 'anonymous';
  }
  const userTypePart = authScope.userType != null ? String(authScope.userType) : 'unknown';
  const tenantPart = authScope.tenantId || 'none';
  const clientPart = authScope.selectedClientId || tenantPart;
  const itemPart = authScope.selectedItemId || 'none';
  const facilityPart = authScope.facilityId ?? tokenManager.getActiveFacilityId() ?? 'none';
  const countryPart = (authScope.countryCode || 'none').toUpperCase();
  const rolesKey = (authScope.roles || []).slice().sort().join(',');
  const permsKey = (authScope.permissions || []).slice().sort().join(',');
  return `${authScope.userId}:${userTypePart}:${tenantPart}:${clientPart}:${itemPart}:${facilityPart}:${countryPart}:${rolesKey}:${permsKey}`;
}

async function fetchWithConditionalETag<T>(
  url: string,
  previousEtag: string | null,
  signal?: AbortSignal
): Promise<{ status: number; data: T | null; etag: string | null }> {
  const internalCtrl = new AbortController();
  const unregister = requestManager.register('facility', internalCtrl);

  let onExternalAbort: (() => void) | null = null;
  if (signal) {
    if (signal.aborted) {
      unregister();
      throw new DOMException('Aborted', 'AbortError');
    }
    onExternalAbort = () => internalCtrl.abort();
    signal.addEventListener('abort', onExternalAbort, { once: true });
  }

  const startFacilityId = tokenManager.getActiveFacilityId();
  const startSessionGen = tokenManager.getSessionGeneration();

  const buildHeaders = (token: string | null): Record<string, string> => {
    const h: Record<string, string> = { Accept: 'application/json' };
    if (token) h['Authorization'] = `Bearer ${token}`;
    if (startFacilityId) h['X-Facility-Id'] = startFacilityId;
    if (previousEtag) h['If-None-Match'] = previousEtag;
    return h;
  };

  try {
    const initialToken = tokenManager.getAccessToken();
    let response = await fetch(url, {
      method: 'GET',
      headers: buildHeaders(initialToken),
      signal: internalCtrl.signal,
    });

    if (response.status === 401) {
      if (tokenManager.getSessionGeneration() !== startSessionGen) {
        throw new AuthExpiredError();
      }
      const newToken = await executeSingleFlightRefresh(initialToken);
      response = await fetch(url, {
        method: 'GET',
        headers: buildHeaders(newToken),
        signal: internalCtrl.signal,
      });
      if (response.status === 401) {
        tokenManager.clearSession();
        throw new AuthExpiredError();
      }
    }

    if ((tokenManager.getActiveFacilityId() || null) !== (startFacilityId || null)) {
      throw new DOMException('Facility context changed during schema request', 'AbortError');
    }

    const etag = response.headers?.get ? response.headers.get('ETag') : null;

    if (response.status === 304) {
      return { status: 304, data: null, etag: etag || previousEtag };
    }

    if (!response.ok) {
      let errBody: any = null;
      try {
        errBody = await response.json();
      } catch {
        errBody = null;
      }
      throw new ApiError(
        response.status,
        errBody?.detail || errBody?.message || errBody?.title || `HTTP ${response.status}: Schema request failed`,
        errBody
      );
    }

    const payload = (await response.json()) as T;
    return { status: 200, data: payload, etag };
  } finally {
    if (signal && onExternalAbort) {
      signal.removeEventListener('abort', onExternalAbort);
    }
    unregister();
  }
}

export const schemaService = {
  /**
   * Retrieve authoritative, permission-resolved schema for an entity from backend.
   * Supports scope-aware caching, in-flight deduplication, ETag/If-None-Match 304 handling,
   * and fail-closed eviction on authorization errors.
   */
  getSchema: async (
    entityName: string,
    authScope?: AuthSchemaScope,
    signal?: AbortSignal,
    options?: GetSchemaOptions
  ): Promise<EntitySchema> => {
    const scopeKey = buildSchemaScopeKey(authScope);
    const normalizedEntity = entityName.trim().toLowerCase();
    const cacheKey = `${scopeKey}::${normalizedEntity}`;
    const existing = schemaCache.get(cacheKey);
    const isFresh = Boolean(existing && Date.now() - existing.cachedAt < DEFAULT_SCHEMA_TTL_MS);

    if (existing && isFresh && !options?.revalidate) {
      return existing.schema;
    }

    const requestGen = cacheGeneration;
    const dedupeKey = `${cacheKey}::gen=${requestGen}::reval=${Boolean(options?.revalidate)}`;
    if (!signal && inFlightSchemaRequests.has(dedupeKey)) {
      return inFlightSchemaRequests.get(dedupeKey)!;
    }

    const queryParams = new URLSearchParams();
    const effectiveFacilityId = authScope?.facilityId ?? tokenManager.getActiveFacilityId();
    const effectiveClientId = authScope?.selectedClientId || authScope?.tenantId;
    if (effectiveFacilityId) queryParams.set('facilityId', effectiveFacilityId);
    if (effectiveClientId) queryParams.set('clientId', effectiveClientId);
    const qs = queryParams.toString();
    const url = `/api/v1/schemas/${encodeURIComponent(entityName)}${qs ? `?${qs}` : ''}`;

    const promise = (async () => {
      try {
        const res = await fetchWithConditionalETag<EntitySchema>(
          url,
          existing?.etag ?? null,
          signal
        );

        if (requestGen !== cacheGeneration) {
          throw new DOMException('Stale schema response discarded due to scope or session change', 'AbortError');
        }

        if (res.status === 304 && existing) {
          schemaCache.set(cacheKey, { schema: existing.schema, etag: res.etag, cachedAt: Date.now() });
          return existing.schema;
        }

        const remote = res.data;
        if (!remote || !remote.name || !Array.isArray(remote.fields)) {
          throw new Error(`Malformed schema payload received for entity '${entityName}'.`);
        }

        schemaCache.set(cacheKey, { schema: remote, etag: res.etag, cachedAt: Date.now() });
        return remote;
      } catch (err: any) {
        if (err instanceof ApiError && (err.status === 401 || err.status === 403 || err.status === 404)) {
          schemaCache.delete(cacheKey);
        }
        throw err;
      } finally {
        inFlightSchemaRequests.delete(dedupeKey);
      }
    })();

    if (!signal) {
      inFlightSchemaRequests.set(dedupeKey, promise);
    }

    return promise;
  },

  /**
   * Retrieve the caller's authorized administration schema registry (`GET /api/v1/schemas`).
   */
  getRegistry: async (
    authScope?: AuthSchemaScope,
    signal?: AbortSignal,
    options?: GetSchemaOptions
  ): Promise<SchemaRegistryEntry[]> => {
    const scopeKey = buildSchemaScopeKey(authScope);
    const cacheKey = `${scopeKey}::__registry__`;
    const existing = registryCache.get(cacheKey);
    const isFresh = Boolean(existing && Date.now() - existing.cachedAt < DEFAULT_SCHEMA_TTL_MS);

    if (existing && isFresh && !options?.revalidate) {
      return existing.entries;
    }

    const requestGen = cacheGeneration;
    const dedupeKey = `${cacheKey}::gen=${requestGen}::reval=${Boolean(options?.revalidate)}`;
    if (!signal && inFlightRegistryRequests.has(dedupeKey)) {
      return inFlightRegistryRequests.get(dedupeKey)!;
    }

    const queryParams = new URLSearchParams();
    const effectiveFacilityId = authScope?.facilityId ?? tokenManager.getActiveFacilityId();
    const effectiveClientId = authScope?.selectedClientId || authScope?.tenantId;
    if (effectiveFacilityId) queryParams.set('facilityId', effectiveFacilityId);
    if (effectiveClientId) queryParams.set('clientId', effectiveClientId);
    const qs = queryParams.toString();
    const url = `/api/v1/schemas${qs ? `?${qs}` : ''}`;

    const promise = (async () => {
      try {
        const res = await fetchWithConditionalETag<SchemaRegistryEntry[]>(
          url,
          existing?.etag ?? null,
          signal
        );

        if (requestGen !== cacheGeneration) {
          throw new DOMException('Stale registry response discarded due to scope or session change', 'AbortError');
        }

        if (res.status === 304 && existing) {
          registryCache.set(cacheKey, { entries: existing.entries, etag: res.etag, cachedAt: Date.now() });
          return existing.entries;
        }

        if (!Array.isArray(res.data)) {
          throw new Error('Malformed schema registry payload received from server.');
        }

        registryCache.set(cacheKey, { entries: res.data, etag: res.etag, cachedAt: Date.now() });
        return res.data;
      } catch (err: any) {
        if (err instanceof ApiError && (err.status === 401 || err.status === 403)) {
          registryCache.delete(cacheKey);
        }
        throw err;
      } finally {
        inFlightRegistryRequests.delete(dedupeKey);
      }
    })();

    if (!signal) {
      inFlightRegistryRequests.set(dedupeKey, promise);
    }

    return promise;
  },

  getCachedEtag: (entityName: string, authScope?: AuthSchemaScope): string | null => {
    const key = `${buildSchemaScopeKey(authScope)}::${entityName.trim().toLowerCase()}`;
    return schemaCache.get(key)?.etag ?? null;
  },

  /**
   * Clear schema and registry caches upon login, logout, facility/tenant switch, or role change.
   */
  clearCache: () => {
    cacheGeneration += 1;
    schemaCache.clear();
    registryCache.clear();
    inFlightSchemaRequests.clear();
    inFlightRegistryRequests.clear();
  },
};
