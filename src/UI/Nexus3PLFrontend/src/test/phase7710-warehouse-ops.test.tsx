import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { AuthProvider } from '../context/AuthContext';
import { FacilityProvider } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { ReceivingPage } from '../pages/inbound/ReceivingPage';
import { PutawayPage } from '../pages/inbound/PutawayPage';
import { StockOnHandPage } from '../pages/inventory/StockOnHandPage';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';
import { ReceivingStatus, PutawayTaskStatus, PutawayPriority } from '../types/inbound';

function okJson(data: unknown, status = 200): Response {
  return { ok: true, status, json: async () => data } as Response;
}

const mockFacility = {
  id: 'fac-ktm1',
  facilityCode: 'FAC-KTM1',
  name: 'Kathmandu Fulfillment Hub',
  countryCode: 'NP',
  timezone: 'Asia/Kathmandu',
  isActive: true,
};

const opsProfile = {
  userId: 'ops-1',
  email: 'ops@nexus3pl.local',
  firstName: 'Warehouse',
  lastName: 'Lead',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: 'Nexus3PL',
  roles: ['OperationsSupervisor'],
  permissions: [
    'facilities:view',
    'inbound:view',
    'inbound:receive',
    'inbound:receive:approve',
    'inbound:discrepancy:resolve',
    'inbound:putaway:manage',
    'inbound:putaway:execute',
    'inventory:view',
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

describe('Phase 7.7.10 — Warehouse & Inventory Operations Concept D Regressions', () => {
  beforeEach(() => {
    tokenManager.clearSession();
    tokenManager.setTokens('ops-jwt', 'ops-ref');
    tokenManager.setActiveFacilityId(mockFacility.id);
    vi.restoreAllMocks();
  });

  afterEach(() => {
    tokenManager.clearSession();
    vi.restoreAllMocks();
  });

  it('VQA-001 (P1), VQA-010, VQA-013: ReceivingPage has labeled filter/search controls, no duplicate h1, and focusable table region', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(opsProfile);
      if (url.includes('/api/v1/facilities')) return okJson([mockFacility]);
      if (url.includes('/api/v1/receiving/sessions')) {
        return okJson({
          items: [{
            id: 'rcv-1',
            facilityId: mockFacility.id,
            facilityCode: 'FAC-KTM1',
            doorNumber: 'D-01',
            sessionNumber: 'RCV-2026-001',
            status: ReceivingStatus.Started,
            startedAtUtc: '2026-12-24T04:00:00Z',
            lines: [],
            discrepancies: [],
          }],
          totalCount: 1,
          pageNumber: 1,
          pageSize: 10,
        });
      }
      return okJson([]);
    });

    const { container } = renderWithProviders(<ReceivingPage />);
    expect(await screen.findByText('RCV-2026-001')).toBeTruthy();

    // VQA-001: Accessible names for status select & search input
    expect(screen.getByLabelText(/Filter receiving sessions by status/i)).toBeTruthy();
    expect(screen.getByLabelText(/Search receiving sessions/i)).toBeTruthy();

    // VQA-010: No competing h1 inside page body
    expect(container.querySelectorAll('h1').length).toBe(0);
    expect(container.querySelector('h2.ops-page-title')?.textContent).toContain('Inbound Goods Receiving');

    // VQA-013: Focusable scroll region
    const tableRegion = screen.getByRole('region', { name: /Receiving sessions table/i });
    expect(tableRegion.getAttribute('tabindex')).toBe('0');
  });

  it('VQA-001 (P1), VQA-010, VQA-013: PutawayPage has labeled controls, proper tablist/tab semantics, no duplicate h1, and focusable table region', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(opsProfile);
      if (url.includes('/api/v1/facilities')) return okJson([mockFacility]);
      if (url.includes('/api/v1/putaway/tasks')) {
        return okJson({
          items: [{
            id: 'ptw-1',
            facilityId: mockFacility.id,
            lpnCode: 'LPN-100',
            sku: 'SKU-A',
            quantity: 12,
            sourceLocationCode: 'STAGE-01',
            suggestedLocationCode: 'BIN-A1',
            status: PutawayTaskStatus.Pending,
            priority: PutawayPriority.Normal,
            createdAtUtc: '2026-12-24T04:15:00Z',
          }],
          totalCount: 1,
          pageNumber: 1,
          pageSize: 10,
        });
      }
      return okJson([]);
    });

    const { container } = renderWithProviders(<PutawayPage />);
    expect(await screen.findByText('SKU-A')).toBeTruthy();

    // VQA-001: Accessible names
    expect(screen.getByLabelText(/Filter putaway tasks by status/i)).toBeTruthy();
    expect(screen.getByLabelText(/Search putaway tasks/i)).toBeTruthy();

    // Tablist / tab semantics
    expect(screen.getByRole('tablist', { name: /Putaway workspace views/i })).toBeTruthy();
    const tabs = screen.getAllByRole('tab');
    expect(tabs.length).toBe(2);
    expect(tabs[0].getAttribute('aria-selected')).toBe('true');

    // VQA-010: Single h2 page heading
    expect(container.querySelectorAll('h1').length).toBe(0);
    expect(container.querySelector('h2.ops-page-title')?.textContent).toContain('Directed Putaway');

    // VQA-013: Focusable scroll region
    const tableRegion = screen.getByRole('region', { name: /Putaway tasks table/i });
    expect(tableRegion.getAttribute('tabindex')).toBe('0');
  });

  it('VQA-003, VQA-010, VQA-013: StockOnHandPage separates numeric headers with .num-col, labels search input, and exposes focusable table region', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
      const url = input.toString();
      if (url.endsWith('/api/v1/auth/me')) return okJson(opsProfile);
      if (url.includes('/api/v1/facilities')) return okJson([mockFacility]);
      if (url.includes('/api/v1/inventory/stock')) {
        return okJson({
          items: [{
            id: 'stk-1',
            sku: 'SKU-RICE-25',
            itemDescription: 'Basmati Rice 25kg',
            locationCode: 'A-01-01',
            locationBarcode: 'LOC-A0101',
            lotNumber: 'LOT-NP-1',
            qtyAvailable: 120,
            qtyAllocated: 15,
            qtyReserved: 5,
            qtyQuarantined: 2,
            qtyDamaged: 1,
            totalQuantity: 143,
          }],
          totalCount: 1,
          pageNumber: 1,
          pageSize: 15,
        });
      }
      return okJson([]);
    });

    const { container } = renderWithProviders(<StockOnHandPage />);
    await waitFor(() => expect(screen.getByText('SKU-RICE-25')).toBeTruthy());

    // Accessible search control
    expect(screen.getByLabelText(/Search inventory by SKU/i)).toBeTruthy();

    // VQA-003: Distinct right-aligned numeric column headers
    for (const colName of ['Available', 'Allocated', 'Quarantine', 'Damaged', 'Total']) {
      const th = screen.getByRole('columnheader', { name: colName });
      expect(th.className).toContain('num-col');
    }

    // VQA-010: No duplicate h1
    expect(container.querySelectorAll('h1').length).toBe(0);

    // VQA-013: Focusable scroll region
    const tableRegion = screen.getByRole('region', { name: /Stock on hand ledger table/i });
    expect(tableRegion.getAttribute('tabindex')).toBe('0');
  });
});
