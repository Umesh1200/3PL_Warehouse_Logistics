import React from 'react';
import { render, screen, fireEvent, act, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  buildNavigationSections,
  findActiveNavPath,
  flattenAuthorizedNavItems,
  isNavItemVisible,
} from '../components/layout/navigation';
import { Sidebar } from '../components/layout/Sidebar';
import { CommandPalette } from '../components/layout/CommandPalette';
import { AuthContext } from '../context/AuthContext';
import { FacilityContext } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { schemaService } from '../services/schemaService';
import { UserType } from '../types/auth';
import { ADMIN_SCHEMA_ROUTES } from '../config/adminRoutes';
import { SchemaRegistryEntry } from '../types/schema';

const POPULATED_REGISTRY: SchemaRegistryEntry[] = [
  {
    entityName: 'CountryProfile',
    title: 'Country Profile',
    pluralTitle: 'Countries & Jurisdictions',
    module: 'Global & Platform',
    moduleOrder: 1,
    displayOrder: 1,
    version: '1.0.0',
    route: '/app/admin/countries',
    icon: 'Compass',
    readOnlyCatalog: false,
    capabilities: { canView: true, canCreate: false, canEdit: false, canDelete: false, hasEffectiveInspector: false, authorizedActions: [] },
  },
  {
    entityName: 'UnknownServerEntity',
    title: 'Unknown Rogue Route',
    pluralTitle: 'Unknown Rogue Routes',
    module: 'Global & Platform',
    moduleOrder: 1,
    displayOrder: 2,
    version: '1.0.0',
    route: '/app/admin/rogue-unknown',
    icon: 'Boxes',
    readOnlyCatalog: false,
    capabilities: { canView: true, canCreate: false, canEdit: false, canDelete: false, hasEffectiveInspector: false, authorizedActions: [] },
  },
];

describe('Phase 7.7.7 / P777-F02 — Authoritative Navigation Permissions & Populated Registry Reconciliation', () => {
  it('preserves every ADMIN_SCHEMA_ROUTES path in the static fallback registry', () => {
    const sections = buildNavigationSections(null);
    const allPaths = new Set(sections.flatMap((s) => s.items.map((i) => i.path)));
    for (const r of ADMIN_SCHEMA_ROUTES) {
      expect(allPaths.has(r.path)).toBe(true);
    }
  });

  it('reconciles populated schema registry against authoritative permissions and fails closed on unknown routes', () => {
    const sections = buildNavigationSections(POPULATED_REGISTRY);
    const allPaths = sections.flatMap((s) => s.items.map((i) => i.path));

    // Unknown route accidentally supplied by server is dropped
    expect(allPaths.includes('/app/admin/rogue-unknown')).toBe(false);
    // Remote omission of other admin routes is honored (not re-added from fallback)
    expect(allPaths.includes('/app/admin/currencies')).toBe(false);

    // 1. Restricted Client CANNOT see Countries even when server supplies it
    const clientNoPerms = {
      user: { userType: UserType.Client },
      isSuperAdmin: false,
      hasPermission: () => false,
      hasAnyPermission: () => false,
    };
    expect(flattenAuthorizedNavItems(sections, clientNoPerms).some((i) => i.path === '/app/admin/countries')).toBe(false);

    // 2. ClientAdmin CANNOT see Staff-only Countries even with broad permissions
    const clientAdmin = {
      user: { userType: UserType.Client },
      isSuperAdmin: false,
      hasPermission: () => true,
      hasAnyPermission: () => true,
    };
    expect(flattenAuthorizedNavItems(sections, clientAdmin).some((i) => i.path === '/app/admin/countries')).toBe(false);

    // 3. Driver CANNOT see Countries
    const driver = {
      user: { userType: UserType.Driver },
      isSuperAdmin: false,
      hasPermission: () => true,
      hasAnyPermission: () => true,
    };
    expect(flattenAuthorizedNavItems(sections, driver).some((i) => i.path === '/app/admin/countries')).toBe(false);

    // 4. Unauthorized Staff CANNOT see Countries
    const unauthStaff = {
      user: { userType: UserType.Staff },
      isSuperAdmin: false,
      hasPermission: (p: string) => p === 'inventory:view',
      hasAnyPermission: (ps: string[]) => ps.includes('inventory:view'),
    };
    expect(flattenAuthorizedNavItems(sections, unauthStaff).some((i) => i.path === '/app/admin/countries')).toBe(false);

    // 5. Authorized Staff CAN see Countries
    const authStaff = {
      user: { userType: UserType.Staff },
      isSuperAdmin: false,
      hasPermission: (p: string) => p === 'global:reference:view',
      hasAnyPermission: (ps: string[]) => ps.includes('global:reference:view'),
    };
    expect(flattenAuthorizedNavItems(sections, authStaff).some((i) => i.path === '/app/admin/countries')).toBe(true);

    // 6. SuperAdmin CAN see Countries
    const superAdmin = {
      user: { userType: UserType.Staff },
      isSuperAdmin: true,
      hasPermission: () => true,
      hasAnyPermission: () => true,
    };
    expect(flattenAuthorizedNavItems(sections, superAdmin).some((i) => i.path === '/app/admin/countries')).toBe(true);
    expect(isNavItemVisible({ label: 'DriverOnly', path: '/d', icon: 'Boxes', allowedUserTypes: [UserType.Driver] }, superAdmin)).toBe(false);
  });

  it('activates exactly ONE navigation item for nested routes (P777-F04)', () => {
    const items = buildNavigationSections(null).flatMap((s) => s.items);
    expect(findActiveNavPath('/app/inbound/putaway', items)).toBe('/app/inbound/putaway');
    expect(findActiveNavPath('/app/inbound', items)).toBe('/app/inbound');
    expect(findActiveNavPath('/app/outbound', items)).toBe('/app/outbound/orders');
    expect(findActiveNavPath('/app/dashboard', items)).toBe('/app/dashboard');
  });
});

describe('Phase 7.7.7 — CommandPalette Filtering, Keyboard Nav & Empty State', () => {
  const sampleItems = [
    { label: 'Control Tower', path: '/app/dashboard', icon: 'LayoutDashboard' as const, sectionId: 'overview', sectionTitle: 'Overview' },
    { label: 'Inventory Balances', path: '/app/inventory', icon: 'Boxes' as const, sectionId: 'inventory', sectionTitle: 'Inventory' },
    { label: 'Billing & Invoicing', path: '/app/billing', icon: 'Receipt' as const, sectionId: 'billing', sectionTitle: 'Billing & finance' },
  ];
  const onNavigate = vi.fn();
  const onClose = vi.fn();

  beforeEach(() => {
    onNavigate.mockReset();
    onClose.mockReset();
  });

  it('filters routes, handles arrow + Home/End + Enter navigation, announces active option, and renders empty state', () => {
    render(<CommandPalette open onClose={onClose} items={sampleItems} onNavigate={onNavigate} />);
    const input = screen.getByTestId('command-palette-input');
    expect(input.getAttribute('aria-activedescendant')).toBe('cmd-opt-0');

    fireEvent.change(input, { target: { value: 'nonexistent-xyz' } });
    expect(screen.getByText(/No authorized routes match/i)).toBeTruthy();

    fireEvent.change(input, { target: { value: '' } });
    fireEvent.keyDown(input, { key: 'End' });
    expect(input.getAttribute('aria-activedescendant')).toBe('cmd-opt-2');
    fireEvent.keyDown(input, { key: 'Home' });
    expect(input.getAttribute('aria-activedescendant')).toBe('cmd-opt-0');
    fireEvent.keyDown(input, { key: 'ArrowDown' });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(onNavigate).toHaveBeenCalledWith('/app/inventory');
  });
});

describe('Phase 7.7.7 / P777-F02 — Sidebar Scope Isolation (Facility Switch, Downgrade, User Change, Stale Rejection)', () => {
  const makeAuthValue = (overrides: {
    userId: string;
    userType?: UserType;
    permissions: string[];
    isSuperAdmin?: boolean;
  }): any => ({
    user: {
      userId: overrides.userId,
      email: `${overrides.userId}@example.invalid`,
      firstName: 'Test',
      lastName: 'User',
      userType: overrides.userType ?? UserType.Staff,
      tenantId: null,
      roles: [overrides.isSuperAdmin ? 'SuperAdmin' : 'Staff'],
      permissions: overrides.permissions,
    },
    isAuthenticated: true,
    isLoading: false,
    isStaff: (overrides.userType ?? UserType.Staff) === UserType.Staff,
    isClient: overrides.userType === UserType.Client,
    isDriver: overrides.userType === UserType.Driver,
    isSuperAdmin: Boolean(overrides.isSuperAdmin),
    login: vi.fn(),
    logout: vi.fn(),
    hasPermission: (p: string) => Boolean(overrides.isSuperAdmin) || overrides.permissions.includes(p),
    hasAnyPermission: (ps: string[]) => Boolean(overrides.isSuperAdmin) || ps.some((p) => overrides.permissions.includes(p)),
    hasRole: () => false,
  });

  const makeFacilityValue = (id: string, code: string, countryCode: string): any => ({
    facilities: [{ id, facilityCode: code, name: code, countryCode, timezone: 'UTC' }],
    activeFacility: { id, facilityCode: code, name: code, countryCode, timezone: 'UTC' },
    isLoadingFacilities: false,
    setActiveFacility: vi.fn(),
    refreshFacilities: vi.fn(),
  });

  const entryCountries: SchemaRegistryEntry = {
    entityName: 'CountryProfile',
    title: 'Countries',
    pluralTitle: 'Countries FacA Unique',
    module: 'Global & Platform',
    moduleOrder: 1,
    displayOrder: 1,
    version: '1.0.0',
    route: '/app/admin/countries',
    icon: 'Compass',
    readOnlyCatalog: false,
    capabilities: { canView: true, canCreate: false, canEdit: false, canDelete: false, hasEffectiveInspector: false, authorizedActions: [] },
  };

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('drops old-scope entries on facility switch and ignores stale success and stale error responses', async () => {
    type Deferred = { res: (v: SchemaRegistryEntry[]) => void; rej: (e: Error) => void };
    const calls: Deferred[] = [];
    vi.spyOn(schemaService, 'getRegistry').mockImplementation(
      () => new Promise<SchemaRegistryEntry[]>((res, rej) => { calls.push({ res, rej }); }),
    );

    const auth = makeAuthValue({ userId: 'u1', permissions: ['global:reference:view'] });
    const { rerender } = render(
      <RouterProvider initialPath="/app/admin/countries">
        <AuthContext.Provider value={auth}>
          <FacilityContext.Provider value={makeFacilityValue('fac-a', 'FAC-A', 'NP')}>
            <Sidebar />
          </FacilityContext.Provider>
        </AuthContext.Provider>
      </RouterProvider>,
    );

    // Resolve facility A
    await act(async () => {
      calls[0].res([entryCountries]);
    });
    expect(await screen.findByText('Countries FacA Unique')).toBeDefined();

    // Switch to facility B while a fresh request is pending -> old label disappears immediately
    rerender(
      <RouterProvider initialPath="/app/admin/countries">
        <AuthContext.Provider value={auth}>
          <FacilityContext.Provider value={makeFacilityValue('fac-b', 'FAC-B', 'US')}>
            <Sidebar />
          </FacilityContext.Provider>
        </AuthContext.Provider>
      </RouterProvider>,
    );
    expect(screen.queryByText('Countries FacA Unique')).toBeNull();

    // Switch to facility C while facility B request is still pending (separate stale success & error!)
    rerender(
      <RouterProvider initialPath="/app/admin/countries">
        <AuthContext.Provider value={auth}>
          <FacilityContext.Provider value={makeFacilityValue('fac-c', 'FAC-C', 'US')}>
            <Sidebar />
          </FacilityContext.Provider>
        </AuthContext.Provider>
      </RouterProvider>,
    );

    const entryC: SchemaRegistryEntry = { ...entryCountries, pluralTitle: 'Countries FacC Live' };
    await act(async () => {
      calls[2].res([entryC]);
    });
    expect(await screen.findByText('Countries FacC Live')).toBeDefined();

    // Late stale success from facility B MUST NOT replace facility C
    await act(async () => {
      calls[1].res([{ ...entryCountries, pluralTitle: 'Stale FacB Leak' }]);
    });
    expect(screen.queryByText('Stale FacB Leak')).toBeNull();
    expect(screen.getByText('Countries FacC Live')).toBeDefined();

    // Independent stale error from facility A/D scenario: separate scope failure must not leak prior entries
    rerender(
      <RouterProvider initialPath="/app/admin/countries">
        <AuthContext.Provider value={auth}>
          <FacilityContext.Provider value={makeFacilityValue('fac-d', 'FAC-D', 'NP')}>
            <Sidebar />
          </FacilityContext.Provider>
        </AuthContext.Provider>
      </RouterProvider>,
    );
    await act(async () => {
      calls[3].rej(new Error('Network failure on facility D'));
    });
    expect(screen.queryByText('Countries FacC Live')).toBeNull();
    expect(screen.queryByText('Stale FacB Leak')).toBeNull();
  });

  it('removes revoked routes on permission downgrade and clears search query on user change', async () => {
    vi.spyOn(schemaService, 'getRegistry').mockResolvedValue([entryCountries]);
    const fac = makeFacilityValue('fac-1', 'FAC-1', 'NP');

    const { rerender } = render(
      <RouterProvider initialPath="/app/dashboard">
        <AuthContext.Provider value={makeAuthValue({ userId: 'u-admin', permissions: ['global:reference:view', 'inventory:view'] })}>
          <FacilityContext.Provider value={fac}>
            <Sidebar />
          </FacilityContext.Provider>
        </AuthContext.Provider>
      </RouterProvider>,
    );

    await waitFor(() => {
      expect(screen.getByText('Countries FacA Unique')).toBeDefined();
    });

    const searchInput = screen.getByTestId('sidebar-nav-search') as HTMLInputElement;
    fireEvent.change(searchInput, { target: { value: 'Countries' } });
    expect(searchInput.value).toBe('Countries');

    // Permission downgrade + different user login
    rerender(
      <RouterProvider initialPath="/app/dashboard">
        <AuthContext.Provider value={makeAuthValue({ userId: 'u-restricted', userType: UserType.Client, permissions: ['inventory:view'] })}>
          <FacilityContext.Provider value={fac}>
            <Sidebar />
          </FacilityContext.Provider>
        </AuthContext.Provider>
      </RouterProvider>,
    );

    await waitFor(() => {
      expect(searchInput.value).toBe('');
      expect(screen.queryByText('Countries FacA Unique')).toBeNull();
    });
  });
});
