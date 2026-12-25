import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import React from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { App } from '../App';
import { tokenManager } from '../services/apiClient';
import { UserType, UserStatus } from '../types/auth';

const staffAnalyticsProfile = {
  userId: 'staff-an-7713',
  email: 'analyst@nexus3pl.local',
  firstName: 'Analytics',
  lastName: 'Lead',
  userType: UserType.Staff,
  status: UserStatus.Active,
  tenantId: null,
  companyName: null,
  roles: ['OperationsDirector'],
  permissions: [
    'facilities:view',
    'clients:view',
    'analytics:warehouse-heatmap:view',
    'analytics:slotting:view',
    'analytics:workforce:view',
    'analytics:workforce:cost-view',
    'analytics:transportation:view',
    'analytics:transportation:financial:view',
    'analytics:transportation:claims:view',
    'analytics:transportation:manage',
    'analytics:profitability:view',
    'analytics:profitability:manage',
  ],
};

const mockFacilities = [
  {
    id: 'fac-ktm1',
    facilityCode: 'FAC-KTM1',
    name: 'Kathmandu Fulfillment Hub',
    countryCode: 'NP',
    timezone: 'Asia/Kathmandu',
    isActive: true,
  },
];

function okJson(data: unknown, status = 200): Response {
  return {
    ok: true,
    status,
    json: async () => data,
  } as Response;
}

function setupFetchMock() {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input: RequestInfo | URL) => {
    const url = input.toString();
    if (url.endsWith('/api/v1/auth/me')) return okJson(staffAnalyticsProfile);
    if (url.includes('/api/v1/facilities')) return okJson(mockFacilities);
    if (url.includes('/api/v1/schemas')) return okJson([]);
    if (url.includes('/api/v1/clients')) return okJson({ items: [], totalCount: 0 });
    if (url.includes('/analytics/transportation/overview')) {
      return okJson({
        facilityId: 'fac-ktm1',
        startDate: '2026-11-24',
        endDate: '2026-12-24',
        totalShipments: 0,
        deliveredShipments: 0,
        onTimeDeliveries: 0,
        firstAttemptDeliveries: 0,
        onTimeDeliveryRatePercent: null,
        firstAttemptDeliveryRatePercent: null,
        averageTransitHours: null,
        carrierScorecards: [],
        currencyPartitions: [],
        notices: [],
      });
    }
    if (url.includes('/analytics/profitability/overview')) {
      return okJson({
        facilityId: 'fac-ktm1',
        startDate: '2026-11-24',
        endDate: '2026-12-24',
        currencyPartitions: [],
        costComponents: [],
        notices: [],
        coveragePercent: null,
        hasData: false,
      });
    }
    if (url.includes('/analytics/workforce/overview')) {
      return okJson({
        facilityId: 'fac-ktm1',
        startDate: '2026-12-10',
        endDate: '2026-12-24',
        totalWorkers: 0,
        totalTasksCompleted: 0,
        totalUnitsProcessed: 0,
        averageUph: null,
        utilizationPercent: null,
        currencyPartitions: [],
        dailyTrends: [],
        notices: [],
      });
    }
    return okJson({});
  });
}

describe('Phase 7.7.13: Analytics & Decision Intelligence Modernization', () => {
  beforeEach(() => {
    tokenManager.clearSession();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    tokenManager.clearSession();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  it('VQA-002 & VQA-010: eliminates duplicate Refresh Data buttons, uses .analytics-tab-btn, preserves testids, and keeps single h1 on Transportation & Profitability', async () => {
    tokenManager.setTokens('an-jwt', 'an-ref');
    setupFetchMock();

    // Transportation Intelligence
    window.history.pushState({}, '', '/app/analytics/transportation');
    const tView = render(<App />);

    await waitFor(
      () => {
        expect(screen.getByTestId('transportation-intelligence-page')).toBeTruthy();
      },
      { timeout: 5000 },
    );

    expect(tView.container.querySelectorAll('h1').length).toBe(1);
    expect(screen.queryByRole('button', { name: 'Refresh Data' })).toBeNull();
    expect(screen.getByTestId('transport-refresh-btn').textContent).toContain('Refresh View');
    tView.container.querySelectorAll('[role="tab"]').forEach((tab) => {
      expect(tab.className).toContain('analytics-tab-btn');
    });
    tView.unmount();

    // Profitability Intelligence
    window.history.pushState({}, '', '/app/analytics/profitability');
    const pView = render(<App />);

    await waitFor(
      () => {
        expect(screen.getByTestId('profitability-intelligence-page')).toBeTruthy();
      },
      { timeout: 5000 },
    );

    expect(pView.container.querySelectorAll('h1').length).toBe(1);
    expect(screen.queryByRole('button', { name: 'Refresh Data' })).toBeNull();
    expect(screen.getByTestId('prof-refresh-btn').textContent).toContain('Refresh View');
    pView.container.querySelectorAll('[role="tab"]').forEach((tab) => {
      expect(tab.className).toContain('analytics-tab-btn');
    });
    const recalcBtn = screen.queryByTestId('prof-recalculate-btn');
    if (recalcBtn) {
      expect(recalcBtn.className).toContain('btn btn-primary');
    }
    pView.unmount();
  });

  it('VQA-010 & VQA-013: keeps single h1 on Slotting & Workforce, single refresh button, and ensures rendered table wrappers are keyboard-focusable', async () => {
    tokenManager.setTokens('an-jwt', 'an-ref');
    setupFetchMock();

    window.history.pushState({}, '', '/app/analytics/slotting');
    const sView = render(<App />);
    await waitFor(
      () => {
        expect(screen.getByTestId('slotting-intelligence-page')).toBeTruthy();
      },
      { timeout: 5000 },
    );
    expect(sView.container.querySelectorAll('h1').length).toBe(1);
    await waitFor(() => {
      expect(screen.getByTestId('slotting-global-refresh-btn')).toBeTruthy();
    });
    sView.container.querySelectorAll('.analytics-table-wrap, .analytics-table-wrapper').forEach((el) => {
      expect(el.getAttribute('tabindex')).toBe('0');
      expect(el.getAttribute('role')).toBe('region');
      expect((el.getAttribute('aria-label') ?? '').trim().length).toBeGreaterThan(0);
    });
    sView.unmount();

    window.history.pushState({}, '', '/app/analytics/workforce');
    const wView = render(<App />);
    await waitFor(
      () => {
        expect(screen.getByTestId('workforce-intelligence-page')).toBeTruthy();
      },
      { timeout: 5000 },
    );
    expect(wView.container.querySelectorAll('h1').length).toBe(1);
    expect(screen.queryByRole('button', { name: 'Refresh Data' })).toBeNull();
    expect(screen.getByTestId('workforce-refresh-btn').textContent).toContain('Refresh View');
    wView.container.querySelectorAll('.analytics-table-wrap, .analytics-table-wrapper').forEach((el) => {
      expect(el.getAttribute('tabindex')).toBe('0');
      expect(el.getAttribute('role')).toBe('region');
      expect((el.getAttribute('aria-label') ?? '').trim().length).toBeGreaterThan(0);
    });
    wView.unmount();
  });
});
