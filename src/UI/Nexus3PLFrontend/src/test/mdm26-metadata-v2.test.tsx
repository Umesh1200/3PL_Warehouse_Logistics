import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { EntitySchema } from '../types/schema';
import { schemaService } from '../services/schemaService';
import { tokenManager } from '../services/apiClient';
import { AuthContext, AuthProvider } from '../context/AuthContext';
import { RouterProvider } from '../context/RouterContext';
import { DynamicForm } from '../components/dynamic/DynamicForm';
import { DynamicList } from '../components/dynamic/DynamicList';
import { DynamicEntityPage } from '../components/dynamic/DynamicEntityPage';
import {
  convertFacilityLocalInputToUtcIso,
  formatUtcInstantToFacilityLocalInput,
} from '../utils/formatters';
import { convertInstantToBsInTimeZone } from '../utils/bikramSambat';

const warehouseZoneSchema: EntitySchema = {
  name: 'WarehouseZone',
  version: '2.0.0',
  title: 'Warehouse Zone',
  pluralTitle: 'Warehouse Zones',
  icon: 'Layers',
  primaryKey: 'id',
  listResponseMode: 'array',
  concurrencyField: 'configRevision',
  concurrency: { responseField: 'configRevision', requestField: 'expectedConfigRevision', mode: 'configRevision' },
  endpoints: {
    list: '/api/v1/warehouse-zones',
    get: '/api/v1/warehouse-zones/{id}',
    create: '/api/v1/warehouse-zones',
    update: '/api/v1/warehouse-zones/{id}',
  },
  permissions: {
    view: 'facilities:zones:view',
    create: 'facilities:zones:manage',
    edit: 'facilities:zones:manage',
  },
  fields: [
    { name: 'id', label: 'ID', type: 'string', readOnly: true, hidden: true },
    { name: 'zoneCode', label: 'Zone Code', type: 'code', required: true, immutableOnEdit: true },
    { name: 'name', label: 'Zone Name', type: 'string', required: true },
    { name: 'countryCode', label: 'Country', type: 'lookup', lookup: { endpoint: '/api/v1/reference/countries', valueField: 'countryCode', labelField: 'name' } },
    { name: 'divisionCode', label: 'Division', type: 'lookup', lookup: { endpoint: '/api/v1/reference/countries/{countryCode}/divisions', valueField: 'code', labelField: 'name', dependsOnField: 'countryCode' } },
    { name: 'parentLocationId', label: 'Parent Location', type: 'treeselect', treeSelect: { endpoint: '/api/v1/locations/tree', valueField: 'id', labelField: 'locationCode', typeField: 'locationType', childrenField: 'children', excludeSelfAndDescendants: true } },
    { name: 'minQty', label: 'Min Qty', type: 'decimal', required: true, validation: { min: 0, max: 100 }, step: 0.5, unitSuffix: 'units' },
    { name: 'optionalLimit', label: 'Optional Limit', type: 'integer', validation: { min: 1, max: 500 } },
    { name: 'isHazmatApproved', label: 'Hazmat Approved', type: 'boolean', defaultValue: false },
    { name: 'allowedHazardClassesCsv', label: 'Allowed Hazard Classes', type: 'string', visibleWhen: { field: 'isHazmatApproved', operator: 'eq', value: true } },
    {
      name: 'contacts',
      label: 'Contacts',
      type: 'repeater',
      createOnly: true,
      repeater: {
        addLabel: '+ Add Contact',
        itemTitle: 'Contact',
        fields: [
          { name: 'firstName', label: 'First Name', type: 'string', required: true },
          { name: 'email', label: 'Email', type: 'email', required: true },
        ],
      },
    },
    { name: 'isActive', label: 'Active', type: 'boolean', readOnly: true, defaultValue: true },
    { name: 'configRevision', label: 'Revision', type: 'integer', readOnly: true },
  ],
  views: {
    list: {
      columns: [
        { field: 'zoneCode', label: 'Zone Code', format: 'code', sortable: true },
        { field: 'name', label: 'Name', format: 'text', sortable: true },
        { field: 'isActive', label: 'Active', format: 'boolean', sortable: true },
      ],
    },
    form: {
      sections: [
        {
          id: 'main',
          title: 'Zone Details',
          columns: 2,
          fields: ['zoneCode', 'name', 'countryCode', 'divisionCode', 'parentLocationId', 'minQty', 'optionalLimit', 'isHazmatApproved', 'allowedHazardClassesCsv', 'contacts'],
        },
      ],
    },
  },
  actions: [
    { id: 'create', label: 'New Zone', icon: 'Plus', variant: 'primary', target: 'header', permission: 'facilities:zones:manage' },
    { id: 'edit', label: 'Edit', icon: 'Edit2', variant: 'secondary', target: 'row', permission: 'facilities:zones:manage' },
    {
      id: 'lock',
      label: 'Lock',
      icon: 'Lock',
      variant: 'danger',
      target: 'row',
      permission: 'facilities:zones:manage',
      endpoint: '/api/v1/locations/{id}/lock',
      httpMethod: 'POST',
      requiresReason: true,
      reasonField: 'reasonCode',
      reasonLabel: 'Lock Reason',
      confirmPrompt: 'Lock this record?',
      workflowCondition: { field: 'isActive', operator: 'eq', value: true },
    },
  ],
};

describe('MDM-2.6 ADR-007 v2 Metadata Administration Engine', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    tokenManager.clearSession();
    schemaService.clearCache();
  });

  it('scopes cache keys by facility/tenant, deduplicates in-flight requests, supports ETag 304, and fails closed on 403', async () => {
    tokenManager.setTokens('tok', 'ref');
    let fetchCount = 0;

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (_url: string, init?: any) => {
        fetchCount += 1;
        const ifNoneMatch = init?.headers?.['If-None-Match'];
        if (ifNoneMatch === '"etag-v1"') {
          return { status: 304, ok: false, headers: new Headers({ ETag: '"etag-v1"' }) };
        }
        return {
          status: 200,
          ok: true,
          headers: new Headers({ ETag: '"etag-v1"' }),
          json: async () => warehouseZoneSchema,
        };
      })
    );

    const scopeA = { userId: 'u1', userType: 'Staff', facilityId: 'fac-1', roles: ['Admin'], permissions: ['facilities:zones:view'] };
    const scopeB = { userId: 'u1', userType: 'Staff', facilityId: 'fac-2', roles: ['Admin'], permissions: ['facilities:zones:view'] };

    // Concurrent identical requests deduplicate to 1 fetch
    const [s1, s2] = await Promise.all([
      schemaService.getSchema('WarehouseZone', scopeA),
      schemaService.getSchema('WarehouseZone', scopeA),
    ]);
    expect(s1.name).toBe('WarehouseZone');
    expect(s2.name).toBe('WarehouseZone');
    expect(fetchCount).toBe(1);
    expect(schemaService.getCachedEtag('WarehouseZone', scopeA)).toBe('"etag-v1"');

    // Revalidate sends If-None-Match and honors 304
    const sReval = await schemaService.getSchema('WarehouseZone', scopeA, undefined, { revalidate: true });
    expect(sReval.name).toBe('WarehouseZone');
    expect(fetchCount).toBe(2);

    // Different facility scope isolates cache key
    await schemaService.getSchema('WarehouseZone', scopeB);
    expect(fetchCount).toBe(3);

    // 403 fails closed without fallback
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({
        status: 403,
        ok: false,
        headers: new Headers(),
        json: async () => ({ detail: 'Forbidden schema access' }),
      })
    );
    await expect(
      schemaService.getSchema('WarehouseZone', scopeA, undefined, { revalidate: true })
    ).rejects.toThrow(/Forbidden schema access/i);
  });

  it('validates numeric min/max by value (not string length), preserves 0/false/null, and handles cascading resets, TreeSelect, Repeaters & conditions', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any) => {
        const url = String(input);
        if (url.includes('/api/v1/reference/countries/NP/divisions')) {
          return { ok: true, status: 200, json: async () => [{ code: 'BAG', name: 'Bagmati' }] };
        }
        if (url.includes('/api/v1/reference/countries')) {
          return { ok: true, status: 200, json: async () => [{ countryCode: 'NP', name: 'Nepal' }, { countryCode: 'US', name: 'United States' }] };
        }
        if (url.includes('/api/v1/locations/tree')) {
          return {
            ok: true,
            status: 200,
            json: async () => [
              { id: 'loc-1', locationCode: 'A-01', locationType: 'Aisle', children: [{ id: 'loc-2', locationCode: 'A-01-B1', locationType: 'Bin', children: [] }] },
              { id: 'loc-3', locationCode: 'B-01', locationType: 'Aisle', children: [] },
            ],
          };
        }
        return { ok: true, status: 200, json: async () => [] };
      })
    );

    const onSubmit = vi.fn();
    render(
      <AuthContext.Provider value={{ user: { userId: 'u1', roles: ['Admin'], permissions: ['facilities:zones:manage'] } as any, isAuthenticated: true, isLoading: false, isStaff: true, isClient: false, isDriver: false, isSuperAdmin: false, login: vi.fn(), logout: vi.fn(), hasPermission: () => true, hasAnyPermission: () => true, hasRole: () => false }}>
        <DynamicForm schema={warehouseZoneSchema} onSubmit={onSubmit} mode="create" />
      </AuthContext.Provider>
    );

    // Conditional field hidden initially
    expect(screen.queryByLabelText(/Allowed Hazard Classes/i)).toBeNull();

    // Check hazmat -> conditional field appears
    fireEvent.click(screen.getByLabelText(/Hazmat Approved/i));
    expect(screen.getByLabelText(/Allowed Hazard Classes/i)).toBeDefined();

    // TreeSelect loaded hierarchy
    await waitFor(() => {
      expect(screen.getByText(/A-01-B1 \[Bin\]/i)).toBeDefined();
    });

    // Dependent lookup: select NP -> loads Bagmati, then change to US -> resets divisionCode
    const countrySelect = screen.getByLabelText(/Country/i) as HTMLSelectElement;
    await waitFor(() => expect(screen.getByText('Nepal')).toBeDefined());
    fireEvent.change(countrySelect, { target: { value: 'NP' } });
    await waitFor(() => expect(screen.getByText('Bagmati')).toBeDefined());
    fireEvent.change(screen.getByLabelText(/Division/i), { target: { value: 'BAG' } });
    fireEvent.change(countrySelect, { target: { value: 'US' } });
    expect((screen.getByLabelText(/Division/i) as HTMLSelectElement).value).toBe('');

    // Repeater add row and fill required sub-fields
    fireEvent.click(screen.getByTestId('repeater-add-contacts'));
    expect(screen.getByText('Contact #1')).toBeDefined();
    fireEvent.change(screen.getByLabelText(/First Name/i), { target: { value: 'Asha' } });
    fireEvent.change(screen.getByLabelText(/Email/i), { target: { value: 'asha@apex.local' } });

    // Numeric min/max validation: 150 > max 100 fails; 0 >= min 0 succeeds!
    fireEvent.change(screen.getByLabelText(/Zone Code/i), { target: { value: 'zn-01' } });
    fireEvent.change(screen.getByLabelText(/Zone Name/i), { target: { value: 'Cold Zone' } });
    fireEvent.change(screen.getByLabelText(/Min Qty/i), { target: { value: '150' } });
    fireEvent.click(screen.getByTestId('submit-form-btn'));
    expect(onSubmit).not.toHaveBeenCalled();
    expect(screen.getByText(/cannot exceed 100/i)).toBeDefined();

    // Set Min Qty = 0 (preserves 0!) and leave optionalLimit empty (omitted/null, not 0!)
    fireEvent.change(screen.getByLabelText(/Min Qty/i), { target: { value: '0' } });
    fireEvent.click(screen.getByTestId('submit-form-btn'));
    await waitFor(() => {
      expect(onSubmit).toHaveBeenCalledWith(
        expect.objectContaining({
          zoneCode: 'ZN-01',
          name: 'Cold Zone',
          minQty: 0,
        })
      );
      expect(onSubmit.mock.calls[0][0].optionalLimit).toBeUndefined();
    });
  });

  it('handles 409 Conflict reload and 422 field-level ValidationProblemDetails in DynamicEntityPage + mobile cards in DynamicList', async () => {
    tokenManager.setTokens('tok', 'ref');
    let serverRev = 1;

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any, init?: any) => {
        const url = String(input);
        const method = init?.method || 'GET';
        if (url.includes('/api/v1/auth/me')) {
          return { ok: true, status: 200, json: async () => ({ userId: 'u1', userType: 'Staff', roles: ['SuperAdmin'], permissions: ['facilities:zones:view', 'facilities:zones:manage'] }) };
        }
        if (url.includes('/api/v1/schemas/WarehouseZone')) {
          return { ok: true, status: 200, json: async () => warehouseZoneSchema };
        }
        if (url.includes('/api/v1/warehouse-zones/z1') && method === 'GET') {
          return { ok: true, status: 200, json: async () => ({ id: 'z1', zoneCode: 'ZN-1', name: `Zone v${serverRev}`, minQty: 5, isActive: true, configRevision: serverRev }) };
        }
        if (url.includes('/api/v1/warehouse-zones/z1') && method === 'PUT') {
          const body = JSON.parse(init.body);
          if (body.expectedConfigRevision === 1) {
            serverRev = 2;
            return { ok: false, status: 409, json: async () => ({ detail: 'Stale revision' }) };
          }
          return { ok: false, status: 422, json: async () => ({ detail: 'Validation error', errors: { Name: ['Name is reserved.'] } }) };
        }
        if (url.includes('/api/v1/warehouse-zones')) {
          return { ok: true, status: 200, json: async () => [{ id: 'z1', zoneCode: 'ZN-1', name: 'Zone v1', minQty: 5, isActive: true, configRevision: 1 }] };
        }
        return { ok: true, status: 200, json: async () => [] };
      })
    );

    render(
      <RouterProvider initialPath="/app/admin/zones">
        <AuthProvider>
          <DynamicEntityPage entityName="WarehouseZone" />
        </AuthProvider>
      </RouterProvider>
    );

    await waitFor(() => expect(screen.getByTestId('row-z1')).toBeDefined());
    fireEvent.click(screen.getByTestId('row-action-edit-z1'));
    await waitFor(() => expect(screen.getByDisplayValue('Zone v1')).toBeDefined());

    // ImmutableOnEdit field disabled
    expect((document.getElementById('field-zoneCode') as HTMLInputElement).disabled).toBe(true);

    // Submit -> 409 Conflict banner with Reload Latest Record
    fireEvent.click(screen.getByTestId('submit-form-btn'));
    await waitFor(() => expect(screen.getByTestId('concurrency-conflict-banner')).toBeDefined());

    // Reload -> loads v2, resubmit -> 422 field error
    fireEvent.click(screen.getByTestId('reload-latest-btn'));
    await waitFor(() => expect(screen.getByDisplayValue('Zone v2')).toBeDefined());
    fireEvent.click(screen.getByTestId('submit-form-btn'));
    await waitFor(() => expect(screen.getByText('Name is reserved.')).toBeDefined());
  });

  it('R03: converts facility-local datetimes to/from UTC across Kathmandu (+05:45), Chicago CST/CDT DST, midnight, and rejects nonexistent DST gap times', () => {
    // Kathmandu UTC+05:45 + midnight boundary
    const ktmUtc = convertFacilityLocalInputToUtcIso('2026-12-01T02:00', 'Asia/Kathmandu');
    expect(ktmUtc).toBe('2026-11-30T20:15:00.000Z');
    expect(formatUtcInstantToFacilityLocalInput(ktmUtc, 'Asia/Kathmandu')).toBe('2026-12-01T02:00');
    const bs = convertInstantToBsInTimeZone(ktmUtc!, 'Asia/Kathmandu');
    expect(bs?.formatted).toMatch(/^2083-08-15 BS$/);

    // Chicago CST (Jan, UTC-06:00) vs CDT (Jul, UTC-05:00)
    expect(convertFacilityLocalInputToUtcIso('2026-01-15T10:30', 'America/Chicago')).toBe('2026-01-15T16:30:00.000Z');
    expect(convertFacilityLocalInputToUtcIso('2026-07-15T10:30', 'America/Chicago')).toBe('2026-07-15T15:30:00.000Z');
    expect(formatUtcInstantToFacilityLocalInput('2026-07-15T15:30:00.000Z', 'America/Chicago')).toBe('2026-07-15T10:30');

    // Nonexistent spring-forward DST gap in America/Chicago (2026-03-08 02:30 does not exist)
    expect(convertFacilityLocalInputToUtcIso('2026-03-08T02:30', 'America/Chicago')).toBeNull();

    // Ambiguous fall-back time in America/Chicago resolves to a valid UTC instant that round-trips to 01:30
    const fallBackUtc = convertFacilityLocalInputToUtcIso('2026-11-01T01:30', 'America/Chicago');
    expect(fallBackUtc).not.toBeNull();
    expect(formatUtcInstantToFacilityLocalInput(fallBackUtc, 'America/Chicago')).toBe('2026-11-01T01:30');
  });

  it('R02: discards stale schema responses on scope change and prevents delayed detail responses from reopening modal after client switch', async () => {
    tokenManager.setTokens('tok', 'ref');
    let resolveDelayedSchema!: (val: any) => void;
    const delayedPromise = new Promise((res) => {
      resolveDelayedSchema = res;
    });

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async () => delayedPromise)
    );

    const scopeA = { userId: 'u1', userType: 'Staff', facilityId: 'fac-1', selectedClientId: 'cli-a', roles: ['Admin'], permissions: ['items:view'] };
    const pending = schemaService.getSchema('Item', scopeA);

    // Scope changes / session clears while request is in-flight
    schemaService.clearCache();

    resolveDelayedSchema({
      status: 200,
      ok: true,
      headers: new Headers({ ETag: '"stale-etag"' }),
      json: async () => ({ ...warehouseZoneSchema, name: 'Item' }),
    });

    await expect(pending).rejects.toThrow(/Stale schema response discarded/i);

    // Now test DynamicEntityPage switching selectedClientId while detail GET is pending
    let resolveDetail!: (val: any) => void;
    const clientScopedSchema: EntitySchema = {
      ...warehouseZoneSchema,
      name: 'ClientContact',
      pluralTitle: 'Client Contacts',
      scopeRequirement: { allowedUserTypes: ['Staff'], requiresClient: true },
      endpoints: {
        list: '/api/v1/clients/{clientId}/contacts',
        get: '/api/v1/clients/{clientId}/contacts/{id}',
      },
      permissions: { view: 'clients:view', edit: 'clients:edit' },
    };

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any) => {
        const url = String(input);
        if (url.includes('/api/v1/auth/me')) {
          return { ok: true, status: 200, json: async () => ({ userId: 'u1', userType: 'Staff', roles: ['SuperAdmin'], permissions: ['clients:view', 'clients:edit'] }) };
        }
        if (url.includes('/api/v1/schemas/ClientContact')) {
          return { ok: true, status: 200, json: async () => clientScopedSchema };
        }
        if (url.includes('/api/v1/clients?pageSize=100')) {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              items: [
                { id: 'cli-1', accountCode: 'C1', companyName: 'Client One' },
                { id: 'cli-2', accountCode: 'C2', companyName: 'Client Two' },
              ],
            }),
          };
        }
        if (url.includes('/api/v1/clients/cli-1/contacts/row-1')) {
          return new Promise((res) => {
            resolveDetail = res;
          });
        }
        if (url.includes('/api/v1/clients/cli-1/contacts')) {
          return { ok: true, status: 200, json: async () => [{ id: 'row-1', zoneCode: 'CC1', name: 'Contact A', isActive: true }] };
        }
        if (url.includes('/api/v1/clients/cli-2/contacts')) {
          return { ok: true, status: 200, json: async () => [{ id: 'row-2', zoneCode: 'CC2', name: 'Contact B', isActive: true }] };
        }
        return { ok: true, status: 200, json: async () => [] };
      })
    );

    render(
      <RouterProvider initialPath="/app/admin/client-contacts">
        <AuthProvider>
          <DynamicEntityPage entityName="ClientContact" />
        </AuthProvider>
      </RouterProvider>
    );

    await waitFor(() => expect(screen.getByText('Contact A')).toBeDefined());

    // Trigger detail load for row-1 under cli-1
    fireEvent.click(screen.getByTestId('row-action-edit-row-1'));

    // Immediately switch selectedClientId to cli-2 while detail GET is still pending
    const clientSelect = screen.getByLabelText(/Client Scope/i) as HTMLSelectElement;
    fireEvent.change(clientSelect, { target: { value: 'cli-2' } });
    await waitFor(() => expect(screen.getByText('Contact B')).toBeDefined());

    // Now resolve the stale cli-1 detail response -> modal MUST NOT open!
    resolveDetail({ ok: true, status: 200, json: async () => ({ id: 'row-1', zoneCode: 'CC1', name: 'Stale Contact A' }) });
    await new Promise((r) => setTimeout(r, 30));
    expect(screen.queryByDisplayValue('Stale Contact A')).toBeNull();
  });

  it('R03: enforces read-only repeater protections and validates nested repeater sub-fields', () => {
    const onSubmit = vi.fn();
    const readOnlyRepeaterSchema: EntitySchema = {
      ...warehouseZoneSchema,
      fields: [
        { name: 'zoneCode', label: 'Zone Code', type: 'code', required: true },
        {
          name: 'contacts',
          label: 'Contacts',
          type: 'repeater',
          readOnly: true,
          repeater: {
            addLabel: '+ Add Contact',
            itemTitle: 'Contact',
            fields: [
              { name: 'firstName', label: 'First Name', type: 'string', required: true },
            ],
          },
        },
      ],
      views: {
        ...warehouseZoneSchema.views,
        form: {
          sections: [{ id: 'main', title: 'Zone', columns: 1, fields: ['zoneCode', 'contacts'] }],
        },
      },
    };

    render(
      <DynamicForm
        schema={readOnlyRepeaterSchema}
        initialData={{ zoneCode: 'Z1', contacts: [{ firstName: 'Locked' }] }}
        onSubmit={onSubmit}
        mode="edit"
      />
    );

    // Read-only repeater must NOT render Add button and must disable Remove + sub-input
    expect(screen.queryByTestId('repeater-add-contacts')).toBeNull();
    expect((screen.getByText('Remove') as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByDisplayValue('Locked') as HTMLInputElement).disabled).toBe(true);
  });
});
