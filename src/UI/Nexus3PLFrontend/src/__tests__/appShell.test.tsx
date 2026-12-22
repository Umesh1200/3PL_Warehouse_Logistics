import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import {
  buildNavigationSections,
  flattenAuthorizedNavItems,
  isNavItemVisible,
} from '../components/layout/navigation';
import { CommandPalette } from '../components/layout/CommandPalette';
import { UserType } from '../types/auth';
import { ADMIN_SCHEMA_ROUTES } from '../config/adminRoutes';

describe('Phase 7.7.7 — Enterprise Navigation Registry & Role Isolation', () => {
  it('preserves every ADMIN_SCHEMA_ROUTES path in the authoritative registry', () => {
    const sections = buildNavigationSections(null);
    const allPaths = new Set(sections.flatMap((s) => s.items.map((i) => i.path)));
    for (const r of ADMIN_SCHEMA_ROUTES) {
      expect(allPaths.has(r.path)).toBe(true);
    }
  });

  it('prevents unauthorized roles from seeing restricted routes in sidebar or command palette', () => {
    const sections = buildNavigationSections(null);
    const driverAuth = {
      user: { userType: UserType.Driver },
      isSuperAdmin: false,
      hasPermission: (p: string) => p === 'dispatch:execute-delivery',
      hasAnyPermission: (ps: string[]) => ps.includes('dispatch:execute-delivery'),
    };
    const driverItems = flattenAuthorizedNavItems(sections, driverAuth);
    expect(driverItems.some((i) => i.path === '/app/transportation')).toBe(true);
    expect(driverItems.some((i) => i.path === '/app/admin/roles')).toBe(false);
    expect(driverItems.some((i) => i.path === '/app/billing')).toBe(false);
    expect(driverItems.some((i) => i.path === '/app/analytics/profitability')).toBe(false);

    const clientAuth = {
      user: { userType: UserType.Client },
      isSuperAdmin: false,
      hasPermission: (p: string) => p === 'billing:view' || p === 'outbound:orders:view',
      hasAnyPermission: (ps: string[]) => ps.includes('billing:view') || ps.includes('outbound:orders:view'),
    };
    const clientItems = flattenAuthorizedNavItems(sections, clientAuth);
    expect(clientItems.some((i) => i.path === '/app/billing')).toBe(true);
    expect(clientItems.some((i) => i.path === '/app/outbound/orders')).toBe(true);
    expect(clientItems.some((i) => i.path === '/app/admin/roles')).toBe(false);
    expect(clientItems.some((i) => i.path === '/app/outbound/picking')).toBe(false);
  });

  it('grants SuperAdmin full visibility for Staff routes', () => {
    const sections = buildNavigationSections(null);
    const superAuth = {
      user: { userType: UserType.Staff },
      isSuperAdmin: true,
      hasPermission: () => true,
      hasAnyPermission: () => true,
    };
    const items = flattenAuthorizedNavItems(sections, superAuth);
    expect(items.some((i) => i.path === '/app/dashboard')).toBe(true);
    expect(items.some((i) => i.path === '/app/admin/roles')).toBe(true);
    expect(items.some((i) => i.path === '/app/admin/countries')).toBe(true);
    expect(items.some((i) => i.path === '/app/billing')).toBe(true);
    expect(isNavItemVisible({ label: 'Test', path: '/t', icon: 'Boxes', allowedUserTypes: [UserType.Driver] }, superAuth)).toBe(false);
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

  it('filters routes, handles arrow + Enter navigation, and renders empty state', () => {
    render(<CommandPalette open onClose={onClose} items={sampleItems} onNavigate={onNavigate} />);
    const input = screen.getByTestId('command-palette-input');

    fireEvent.change(input, { target: { value: 'nonexistent-xyz' } });
    expect(screen.getByText(/No authorized routes match/i)).toBeTruthy();

    fireEvent.change(input, { target: { value: '' } });
    fireEvent.keyDown(input, { key: 'ArrowDown' });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(onNavigate).toHaveBeenCalledWith('/app/inventory');
  });
});
