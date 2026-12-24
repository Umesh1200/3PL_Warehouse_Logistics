import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { AuthProvider } from '../context/AuthContext';
import { FacilityProvider } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { OutboundOrdersPage } from '../pages/outbound/OutboundOrdersPage';
import { PickWavesPage } from '../pages/outbound/PickWavesPage';
import { PickingWorkstationPage } from '../pages/outbound/PickingWorkstationPage';
import { PackingWorkstationPage } from '../pages/outbound/PackingWorkstationPage';
import { ShipmentConsolidationPage } from '../pages/outbound/ShipmentConsolidationPage';
import { DispatchAndCourierPage } from '../pages/transportation/DispatchAndCourierPage';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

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
  userId: 'ops-7711',
  email: 'ops@nexus3pl.local',
  firstName: 'Outbound',
  lastName: 'Lead',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: 'Nexus3PL',
  roles: ['OperationsSupervisor'],
  permissions: [
    'facilities:view',
    'outbound:orders:view',
    'outbound:orders:create',
    'outbound:orders:manage',
    'outbound:waves:view',
    'outbound:waves:manage',
    'outbound:tasks:view',
    'outbound:tasks:manage',
    'outbound:pick',
    'outbound:pack',
    'outbound:ship',
    'outbound:packing:view',
    'outbound:packing:execute',
    'outbound:shipping:view',
    'outbound:shipping:manage',
    'dispatch:view',
    'dispatch:manage-runs',
    'dispatch:execute-delivery',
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

function setupMockFetch() {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
    const url = input.toString();
    if (url.endsWith('/api/v1/auth/me')) return okJson(opsProfile);
    if (url.includes('/api/v1/facilities')) return okJson([mockFacility]);
    if (url.includes('/api/v1/outbound/orders')) {
      return okJson({
        items: [{
          id: 'ord-1',
          facilityId: mockFacility.id,
          facilityCode: mockFacility.facilityCode,
          orderNumber: 'SO-2026-0001',
          externalReference: 'EXT-100',
          clientId: 'cli-1',
          clientName: 'Himalayan Mart',
          customerName: 'Sita Sharma',
          orderType: 'B2BSalesOrder',
          status: 'Released',
          serviceLevel: 'StandardGround',
          priority: 2,
          lines: [{ id: 'ln-1', outboundOrderId: 'ord-1', itemId: 'it-1', sku: 'SKU-1', lineNumber: 1, quantityOrdered: 10, quantityAllocated: 10, quantityShipped: 0, remainingDemand: 10, status: 'Allocated' }],
          statusHistories: [],
          orderDateUtc: '2026-12-24T04:00:00Z',
          requiredShipDateUtc: '2026-12-25T12:00:00Z',
          version: 1,
          createdAt: '2026-12-24T04:00:00Z',
        }],
        totalCount: 1,
        pageNumber: 1,
        pageSize: 15,
      });
    }
    if (url.includes('/api/v1/outbound/waves')) {
      return okJson({ items: [], totalCount: 0, pageNumber: 1, pageSize: 15 });
    }
    if (url.includes('/api/v1/outbound/picking/tasks')) {
      return okJson({ items: [], totalCount: 0, pageNumber: 1, pageSize: 20 });
    }
    if (url.includes('/api/v1/outbound/packing/awaiting-labels')) {
      return okJson([
        {
          packageId: 'pkg-1',
          packageNumber: 'PKG-001',
          orderId: 'ord-1',
          orderNumber: 'SO-2026-0001',
          status: 'Closed',
          weightKg: 4.5,
          dimensionsSummary: '30x20x15 cm',
        },
      ]);
    }
    if (url.includes('/api/v1/outbound/packing/sessions')) {
      return okJson({ items: [], totalCount: 0, pageNumber: 1, pageSize: 20 });
    }
    if (url.includes('/api/v1/outbound/shipments')) {
      return okJson({ items: [], totalCount: 0, pageNumber: 1, pageSize: 20 });
    }
    if (url.includes('/api/v1/dispatch/board')) {
      return okJson({ items: [], totalCount: 0, pageNumber: 1, pageSize: 25 });
    }
    if (url.includes('/staging-locations') || url.includes('/locations')) {
      return okJson([]);
    }
    return okJson({ items: [], totalCount: 0 });
  });
}

describe('Phase 7.7.11 — Outbound & Transportation Concept D Regressions', () => {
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

  it('VQA-019 & VQA-010: OutboundOrdersPage toggles secondary filters, tracks active filter count, resets cleanly, and omits competing h1', async () => {
    setupMockFetch();
    const { container } = renderWithProviders(<OutboundOrdersPage />);
    expect(await screen.findByText('SO-2026-0001')).toBeTruthy();

    expect(container.querySelectorAll('h1').length).toBe(0);

    const toggleBtn = screen.getByTestId('toggle-order-filters-btn');
    expect(toggleBtn.getAttribute('aria-expanded')).toBe('true');
    expect(screen.getByTestId('orders-secondary-filters')).toBeTruthy();

    // Set a secondary filter and confirm count pill appears
    fireEvent.change(screen.getByLabelText(/Priority/i), { target: { value: '2' } });
    expect(screen.getByTestId('active-secondary-filter-count').textContent?.trim()).toBe('1');

    // Collapse secondary filters (tablet/mobile UX)
    fireEvent.click(toggleBtn);
    expect(toggleBtn.getAttribute('aria-expanded')).toBe('false');
    expect(screen.queryByTestId('orders-secondary-filters')).toBeNull();
    // Active pill remains visible while collapsed!
    expect(screen.getByTestId('active-secondary-filter-count').textContent?.trim()).toBe('1');

    // Reset clears count pill
    fireEvent.click(screen.getByRole('button', { name: /Reset Filters/i }));
    expect(screen.queryByTestId('active-secondary-filter-count')).toBeNull();
  });

  it('VQA-013 & VQA-010: PackingWorkstationPage, PickWavesPage, PickingWorkstationPage, ShipmentConsolidationPage & DispatchAndCourierPage expose focusable regions and omit duplicate h1', async () => {
    setupMockFetch();

    const p1 = renderWithProviders(<PickWavesPage />);
    await waitFor(() => expect(screen.getByTestId('waves-total-count')).toBeTruthy());
    expect(p1.container.querySelectorAll('h1').length).toBe(0);
    p1.unmount();

    const p2 = renderWithProviders(<PickingWorkstationPage />);
    await waitFor(() => expect(screen.getByRole('tablist', { name: /Picking Views/i })).toBeTruthy());
    expect(p2.container.querySelectorAll('h1').length).toBe(0);
    p2.unmount();

    const p3 = renderWithProviders(<PackingWorkstationPage />);
    await waitFor(() => expect(screen.getByTestId('packing-workbench-home')).toBeTruthy());
    expect(p3.container.querySelectorAll('h1').length).toBe(0);
    p3.unmount();

    const p4 = renderWithProviders(<ShipmentConsolidationPage />);
    await waitFor(() => expect(screen.getByRole('region', { name: /Shipments Queue/i })).toBeTruthy());
    expect(p4.container.querySelectorAll('h1').length).toBe(0);
    p4.unmount();

    const p5 = renderWithProviders(<DispatchAndCourierPage />);
    await waitFor(() => expect(screen.getByTestId('dispatch-courier-page')).toBeTruthy());
    expect(p5.container.querySelectorAll('h1').length).toBe(0);
    p5.unmount();
  });
});
