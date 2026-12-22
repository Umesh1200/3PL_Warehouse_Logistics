import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import {
  buildNavigationSections,
  findActiveNavPath,
  flattenAuthorizedNavItems,
  isNavItemVisible,
} from '../components/layout/navigation';
import { CommandPalette } from '../components/layout/CommandPalette';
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
