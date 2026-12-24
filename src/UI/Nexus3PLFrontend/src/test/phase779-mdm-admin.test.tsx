import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { DynamicList } from '../components/dynamic/DynamicList';
import { DynamicForm } from '../components/dynamic/DynamicForm';
import { RolesPage } from '../pages/admin/RolesPage';
import { UsersPage } from '../pages/admin/UsersPage';
import { NormalizationQuarantinePage } from '../pages/admin/NormalizationQuarantinePage';
import { CarrierMasterAdminPage } from '../pages/admin/CarrierMasterAdminPage';
import { FleetAndDispatchPolicyAdminPage } from '../pages/admin/FleetAndDispatchPolicyAdminPage';
import { AuthProvider } from '../context/AuthContext';
import { FacilityProvider } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';
import { EntitySchema } from '../types/schema';
import { stripLeadingPlus, sanitizeDisplayCopy, formatHierarchyPath } from '../utils/mdmFormatters';

function okJson(data: unknown, status = 200): Response {
  return { ok: true, status, json: async () => data } as Response;
}

const superAdminProfile = {
  userId: 'sa-1',
  email: 'superadmin@nexus3pl.local',
  firstName: 'System',
  lastName: 'Admin',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: null,
  roles: ['SuperAdmin'],
  permissions: [
    'roles:view',
    'roles:manage-permissions',
    'users:view',
    'facilities:view',
    'global:normalization:view',
    'dispatch:view',
    'dispatch:manage-runs',
    'billing:view',
    'billing:manage-rates',
  ],
};

const locationSchema: EntitySchema = {
  name: 'Location',
  version: '2.0.0',
  title: 'Storage Location',
  pluralTitle: 'Storage Locations',
  description: 'Arbitrary-depth warehouse storage hierarchy.',
  icon: 'MapPin',
  primaryKey: 'id',
  endpoints: {
    list: '/api/v1/locations',
    get: '/api/v1/locations/{id}',
    create: '/api/v1/locations',
    update: '/api/v1/locations/{id}',
  },
  permissions: { view: 'facilities:view' },
  fields: [
    { name: 'id', label: 'ID', type: 'string', hidden: true },
    { name: 'locationCode', label: 'Location Code', type: 'code', required: true },
    { name: 'hierarchyPath', label: 'Hierarchy Path', type: 'code', readOnly: true },
  ],
  views: {
    list: {
      columns: [
        { field: 'locationCode', label: 'Location Code', format: 'code' },
        { field: 'hierarchyPath', label: 'Hierarchy Path', format: 'code' },
      ],
      emptyState: {
        icon: 'MapPin',
        title: 'No Storage Locations',
        description: 'Create locations for this facility.',
        actionLabel: '+ New Location',
      },
    },
    form: {
      sections: [
        { id: 'main', title: 'Identity', columns: 1, fields: ['locationCode'] },
      ],
    },
  },
  actions: [
    { id: 'create', label: '+ New Location', icon: 'Plus', variant: 'primary', target: 'header' },
  ],
};

function renderWithProviders(ui: React.ReactElement) {
  return render(
    <RouterProvider>
      <AuthProvider>
        <FacilityProvider>{ui}</FacilityProvider>
      </AuthProvider>
    </RouterProvider>
  );
}

describe('Phase 7.7.9 — Master Data & Administration Concept D Regressions', () => {
  beforeEach(() => {
    tokenManager.clearSession();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    tokenManager.clearSession();
    vi.restoreAllMocks();
  });

  it('VQA-015: stripLeadingPlus removes duplicate "+" prefixes in header & empty-state CTAs', () => {
    expect(stripLeadingPlus('+ New Location')).toBe('New Location');
    expect(stripLeadingPlus('++  Add Contact')).toBe('Add Contact');
    expect(stripLeadingPlus('New Country')).toBe('New Country');

    render(
      <DynamicList
        schema={locationSchema}
        items={[]}
        totalCount={0}
        page={1}
        pageSize={20}
        loading={false}
        onSearchChange={vi.fn()}
        onSortChange={vi.fn()}
        onPageChange={vi.fn()}
        onRefresh={vi.fn()}
        onAction={vi.fn()}
      />
    );

    const emptyState = screen.getByTestId('empty-state');
    const buttons = emptyState.querySelectorAll('button');
    expect(buttons.length).toBe(1);
    expect(buttons[0].textContent?.trim()).toBe('New Location');
    expect(buttons[0].textContent).not.toContain('+ +');

    const headerCreateBtn = screen.getByTestId('action-create');
    expect(headerCreateBtn.textContent?.trim()).toBe('New Location');
  });

  it('VQA-011: formatHierarchyPath replaces raw UUID segments with human-readable codes', () => {
    const aisleId = '72c0588b-1111-4444-8888-000000000001';
    const rackId = '83d1699c-2222-4444-8888-000000000002';
    const binId = '94e2700d-3333-4444-8888-000000000003';
    const rawPath = `/${aisleId}/${rackId}/${binId}/`;

    const items = [
      { id: aisleId, locationCode: 'AISLE-A1', hierarchyPath: `/${aisleId}/` },
      { id: rackId, locationCode: 'RACK-01', hierarchyPath: `/${aisleId}/${rackId}/` },
      { id: binId, locationCode: 'BIN-01', hierarchyPath: rawPath },
    ];

    const formatted = formatHierarchyPath(rawPath, items[2], items);
    expect(formatted.wasUuidNormalized).toBe(true);
    expect(formatted.segments).toEqual(['AISLE-A1', 'RACK-01', 'BIN-01']);

    render(
      <DynamicList
        schema={locationSchema}
        items={items}
        totalCount={items.length}
        page={1}
        pageSize={20}
        loading={false}
        onSearchChange={vi.fn()}
        onSortChange={vi.fn()}
        onPageChange={vi.fn()}
        onRefresh={vi.fn()}
        onAction={vi.fn()}
      />
    );

    const trails = screen.getAllByTestId('hierarchy-path-hierarchyPath');
    expect(trails[2].textContent).toContain('AISLE-A1');
    expect(trails[2].textContent).toContain('RACK-01');
    expect(trails[2].textContent).toContain('BIN-01');
    expect(trails[2].textContent).not.toContain('72c0588b');
    expect(trails[2].getAttribute('title')).toBe(rawPath);

    // VQA-013: DynamicList table wrapper is focusable
    const tableRegion = screen.getByRole('region', { name: /Storage Locations table/i });
    expect(tableRegion.getAttribute('tabindex')).toBe('0');
  });

  it('VQA-018: sanitizeDisplayCopy cleans typos and DynamicForm uses Close on read-only inspect mode', () => {
    expect(sanitizeDisplayCopy('Draft-to-VerifiedApproved workflow')).toBe('Draft to Verified & Approved workflow');
    expect(sanitizeDisplayCopy('Kathmandu Fullfillment Hub')).toBe('Kathmandu Fulfillment Hub');

    const { rerender } = render(
      <DynamicForm
        schema={locationSchema}
        initialData={{ locationCode: 'BIN-01' }}
        onSubmit={vi.fn()}
        onCancel={vi.fn()}
        mode="edit"
        readOnlyMode={true}
      />
    );

    expect(screen.getByTestId('form-cancel-btn').textContent?.trim()).toBe('Close');
    expect(screen.queryByTestId('submit-form-btn')).toBeNull();

    rerender(
      <DynamicForm
        schema={locationSchema}
        initialData={{ locationCode: 'BIN-01' }}
        onSubmit={vi.fn()}
        onCancel={vi.fn()}
        mode="edit"
        readOnlyMode={false}
      />
    );

    expect(screen.getByTestId('form-cancel-btn').textContent?.trim()).toBe('Cancel');
    expect(screen.getByTestId('submit-form-btn')).toBeTruthy();
  });

  it('VQA-020 & VQA-013: RolesPage collapses >6 permission chips with toggle & modal search filter', async () => {
    tokenManager.setTokens('sa-jwt', 'sa-ref');
    const manyPerms = Array.from({ length: 10 }, (_, i) => ({
      id: i + 1,
      permissionKey: `module:perm-${i + 1}`,
      accessLevel: 1,
    }));

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(superAdminProfile);
      if (url.endsWith('/api/v1/roles')) {
        return okJson([{ id: 42, roleName: 'SuperAdmin', description: 'Full access', permissions: manyPerms }]);
      }
      if (url.endsWith('/api/v1/roles/permissions')) {
        return okJson(manyPerms.map((p) => p.permissionKey));
      }
      return okJson([]);
    });

    renderWithProviders(<RolesPage />);
    expect(await screen.findByText('SuperAdmin')).toBeTruthy();

    const tableRegion = screen.getByRole('region', { name: /Roles and access control table/i });
    expect(tableRegion.getAttribute('tabindex')).toBe('0');

    const expandBtn = screen.getByTestId('toggle-perms-42');
    expect(expandBtn.textContent?.trim()).toBe('+4 more');
    expect(expandBtn.getAttribute('aria-expanded')).toBe('false');
    expect(screen.queryByText(/module:perm-10/)).toBeNull();

    fireEvent.click(expandBtn);
    expect(expandBtn.textContent?.trim()).toBe('Show less');
    expect(expandBtn.getAttribute('aria-expanded')).toBe('true');
    expect(screen.getByText(/module:perm-10/)).toBeTruthy();

    // Open modal and filter permissions
    fireEvent.click(screen.getByRole('button', { name: /Configure permissions for SuperAdmin/i }));
    const searchInput = await screen.findByTestId('role-perm-search');
    fireEvent.change(searchInput, { target: { value: 'perm-10' } });
    expect(screen.getAllByText('module:perm-10').length).toBeGreaterThan(0);
    expect(screen.queryByLabelText('module:perm-2')).toBeNull();
  });

  it('VQA-013: UsersPage and NormalizationQuarantinePage expose focusable table regions', async () => {
    tokenManager.setTokens('sa-jwt', 'sa-ref');
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(superAdminProfile);
      if (url.includes('/api/v1/users')) {
        return okJson({
          items: [{
            id: 'u-1', email: 'ops@nexus3pl.local', firstName: 'Asha', lastName: 'Thapa',
            userType: UserType.Staff, status: UserStatus.Active, roles: ['Operator'],
          }],
          totalCount: 1,
        });
      }
      if (url.endsWith('/api/v1/roles')) return okJson([]);
      if (url.endsWith('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/reference/normalization-quarantine')) {
        return okJson({
          pendingCount: 0, normalizedCount: 1, totalCount: 0, pageNumber: 1, totalPages: 1, items: [],
        });
      }
      return okJson([]);
    });

    const { unmount } = renderWithProviders(<UsersPage />);
    const usersTable = await screen.findByRole('region', { name: /Enterprise users directory table/i });
    expect(usersTable.getAttribute('tabindex')).toBe('0');
    unmount();

    renderWithProviders(<NormalizationQuarantinePage />);
    const quarantineTable = await screen.findByRole('region', { name: /Country normalization diagnostics table/i });
    expect(quarantineTable.getAttribute('tabindex')).toBe('0');
  });

  it('VQA-002 & VQA-014 & VQA-013: CarrierMasterAdminPage and FleetAndDispatchPolicyAdminPage use .billing-tab-btn and focusable tables', async () => {
    tokenManager.setTokens('sa-jwt', 'sa-ref');
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(superAdminProfile);
      if (url.endsWith('/api/v1/facilities')) return okJson([]);
      if (url.includes('/api/v1/carriers')) {
        return okJson([{
          id: 'c-1', carrierCode: 'DHL', name: 'DHL Express', mode: 'Air', integrationMode: 'Manual',
          countryCode: 'NP', defaultCurrencyCode: 'NPR', status: 'Active', isActive: true, services: [],
        }]);
      }
      if (url.includes('/api/v1/fleet/drivers')) {
        return okJson([{
          id: 'd-1', driverCode: 'DRV-01', fullName: 'Ramesh Rai', licenseNumber: 'DL-123',
          licenseCountryCode: 'NP', licenseExpiryUtc: '2028-01-01T00:00:00Z', status: 'Active', isActive: true,
        }]);
      }
      return okJson([]);
    });

    const { unmount } = renderWithProviders(<CarrierMasterAdminPage />);
    await waitFor(() => expect(screen.getByTestId('carrier-master-admin')).toBeTruthy());
    const carrierTabs = screen.getAllByRole('tab');
    expect(carrierTabs.length).toBe(4);
    for (const t of carrierTabs) {
      expect(t.className).toContain('billing-tab-btn');
    }
    const carrierTable = await screen.findByRole('region', { name: /Carriers table/i });
    expect(carrierTable.getAttribute('tabindex')).toBe('0');
    unmount();

    renderWithProviders(<FleetAndDispatchPolicyAdminPage />);
    await waitFor(() => expect(screen.getByTestId('fleet-policy-admin')).toBeTruthy());
    const fleetTabs = screen.getAllByRole('tab');
    expect(fleetTabs.length).toBe(3);
    for (const t of fleetTabs) {
      expect(t.className).toContain('billing-tab-btn');
    }
    const driversTable = await screen.findByRole('region', { name: /Driver profiles table/i });
    expect(driversTable.getAttribute('tabindex')).toBe('0');
  });
});
