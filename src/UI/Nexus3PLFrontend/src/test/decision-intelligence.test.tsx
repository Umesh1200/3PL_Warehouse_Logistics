import { describe, it, expect, vi, beforeEach } from 'vitest';
import React from 'react';
import { render, screen, fireEvent, cleanup, waitFor } from '@testing-library/react';
import { AuthProvider } from '../context/AuthContext';
import { FacilityProvider } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { DecisionIntelligencePage } from '../pages/analytics/Decisions/DecisionIntelligencePage';
import { tokenManager } from '../services/apiClient';

describe('Phase 7.5.7 Decision Intelligence Hub Tests', () => {
  const npFacility = {
    id: 'fac-np-01',
    facilityCode: 'NP-KTM-01',
    name: 'Kathmandu Central Hub',
    addressLine1: 'Ring Road 12',
    city: 'Kathmandu',
    state: 'Bagmati',
    postalCode: '44600',
    country: 'Nepal',
    countryCode: 'NP',
    timezone: 'Asia/Kathmandu',
    isActive: true,
  };

  const staffUser = {
    userId: 'usr-dec-staff',
    email: 'decisions.staff@nexus3pl.com',
    firstName: 'Aarav',
    lastName: 'Sharma',
    userType: 1,
    tenantId: null,
    companyName: 'Nexus3PL Global Network',
    roles: ['WarehouseDirector'],
    permissions: [
      'analytics:decisions:labor:view',
      'analytics:decisions:transportation:view',
      'analytics:inventory-health:view',
      'analytics:workforce:view',
      'analytics:profitability:view',
      'analytics:monitoring:view',
      'clients:view',
    ],
  };

  const clientUser = {
    userId: 'usr-dec-client',
    email: 'portal@everest.np',
    firstName: 'Sita',
    lastName: 'Rai',
    userType: 2,
    tenantId: 'cli-np-01',
    companyName: 'Everest Consumer Goods',
    roles: ['ClientDecisions'],
    permissions: ['analytics:decisions:transportation:view'],
  };

  const driverUser = {
    userId: 'usr-drv-01',
    email: 'driver@nexus3pl.com',
    firstName: 'Ram',
    lastName: 'Thapa',
    userType: 3,
    tenantId: null,
    companyName: 'Carrier Fleet',
    roles: ['Driver'],
    permissions: ['analytics:decisions:transportation:view'],
  };

  const staffOverview = {
    facilityId: 'fac-np-01',
    facilityCode: 'NP-KTM-01',
    facilityTimezone: 'Asia/Kathmandu',
    facilityLocalDate: '2026-12-17',
    clientId: null,
    startDateUtc: '2026-11-17T00:00:00Z',
    endDateUtc: '2026-12-17T00:00:00Z',
    evaluatedAtUtc: '2026-12-17T06:00:00Z',
    freshnessStatus: 'Live',
    overallReadinessStatus: 'Authoritative',
    isAdvisoryOnly: true,
    advisoryDisclaimer:
      'Advisory decision-support only. Insights never mutate stock balances, wave plans, or ledgers.',
    summary: {
      totalRecommendations: 2,
      criticalCount: 1,
      highCount: 1,
      mediumCount: 0,
      lowCount: 0,
      authorizedDomainsCount: 6,
      restrictedDomainsCount: 0,
      insufficientEvidenceDomainsCount: 1,
    },
    domainStatuses: [
      { domain: 'Inventory', accessStatus: 'Authorized', evidenceStatus: 'Authoritative', lastObservedAtUtc: '2026-12-17T05:00:00Z', recommendationCount: 1, limitationNote: null },
      { domain: 'SpaceAndSlotting', accessStatus: 'Authorized', evidenceStatus: 'NoExceptions', lastObservedAtUtc: null, recommendationCount: 0, limitationNote: null },
      { domain: 'Workforce', accessStatus: 'Authorized', evidenceStatus: 'Authoritative', lastObservedAtUtc: '2026-12-17T05:00:00Z', recommendationCount: 0, limitationNote: null },
      { domain: 'Transportation', accessStatus: 'Authorized', evidenceStatus: 'Partial', lastObservedAtUtc: '2026-12-17T05:00:00Z', recommendationCount: 1, limitationNote: null },
      { domain: 'Profitability', accessStatus: 'Authorized', evidenceStatus: 'Partial', lastObservedAtUtc: '2026-12-17T05:00:00Z', recommendationCount: 0, limitationNote: 'PartialContribution only.' },
      { domain: 'Monitoring', accessStatus: 'Authorized', evidenceStatus: 'NoExceptions', lastObservedAtUtc: '2026-12-17T05:00:00Z', recommendationCount: 0, limitationNote: null },
    ],
    recommendations: [
      {
        recommendationId: 'TRANS-SLA-1',
        domain: 'Transportation',
        priority: 'Critical',
        evidenceStatus: 'Authoritative',
        title: 'Urgent SLA intervention at NP-KTM-01: 2 breached order(s)',
        summary: '2 active outbound orders have passed cutoff.',
        recommendedAction: 'Advisory: Expedite carrier manifest release.',
        calculationBasis: 'Live OutboundOrders cutoff comparison.',
        evidenceReference: 'OutboundOrders (2 urgent)',
        facilityId: 'fac-np-01',
        facilityCode: 'NP-KTM-01',
        facilityTimezone: 'Asia/Kathmandu',
        facilityLocalDate: '2026-12-17',
        clientId: null,
        currencyCode: null,
        observedAtUtc: '2026-12-17T06:00:00Z',
        drilldownRoute: '/app/analytics/transportation',
      },
      {
        recommendationId: 'INV-EXP-1',
        domain: 'Inventory',
        priority: 'High',
        evidenceStatus: 'Authoritative',
        title: 'Near-expiry inventory alert for SKU NP-TEA-01',
        summary: '40 available units expire in 5 days.',
        recommendedAction: 'Advisory: Review FEFO allocation.',
        calculationBasis: 'DailyInventoryAgingSnapshot expiry countdown.',
        evidenceReference: 'AgingSnapshot 2026-12-17',
        facilityId: 'fac-np-01',
        facilityCode: 'NP-KTM-01',
        facilityTimezone: 'Asia/Kathmandu',
        facilityLocalDate: '2026-12-17',
        clientId: 'cli-np-01',
        currencyCode: null,
        observedAtUtc: '2026-12-17T05:00:00Z',
        drilldownRoute: '/app/analytics/inventory',
      },
    ],
  };

  beforeEach(() => {
    tokenManager.clearSession();
    tokenManager.setTokens('mock-access-token', 'mock-refresh-token');
    tokenManager.setActiveFacilityId(npFacility.id);
    vi.restoreAllMocks();
  });

  const renderPage = () =>
    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <DecisionIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

  it('renders consolidated priorities, Labor tab, and Unranked (<30) Carrier Benchmarks for authorized Staff', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any) => {
        const url = String(input);
        if (url.includes('/api/v1/auth/me')) return { ok: true, status: 200, json: async () => staffUser };
        if (url.includes('/api/v1/facilities')) return { ok: true, status: 200, json: async () => [npFacility] };
        if (url.includes('/api/v1/clients')) return { ok: true, status: 200, json: async () => [] };
        if (url.includes('/api/v1/analytics/decisions/overview')) return { ok: true, status: 200, json: async () => staffOverview };
        if (url.includes('/api/v1/analytics/decisions/facilities/')) {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              facilityId: npFacility.id,
              observedAtUtc: '2026-12-17T06:00:00Z',
              historyStartUtc: '2026-11-17T00:00:00Z',
              historyEndUtc: '2026-12-17T00:00:00Z',
              openTasks: 12,
              unassignedTasks: 4,
              remainingUnits: 200,
              historicalExecutions: 10,
              observedUnits: 400,
              observedLaborHours: 8,
              unitsPerLaborHour: 50,
              estimatedLaborHoursToClear: 4,
              recommendations: ['Review assignment of 4 unassigned open picking tasks.'],
              basis: 'Labor hours only; not wall-clock duration.',
            }),
          };
        }
        if (url.includes('/api/v1/analytics/decisions/carriers')) {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              startDateUtc: '2026-11-17T00:00:00Z',
              endDateUtc: '2026-12-17T00:00:00Z',
              clientId: null,
              facilityId: npFacility.id,
              serviceLevel: null,
              candidates: [
                {
                  carrierCode: 'FEDEX',
                  sampleSize: 45,
                  isStatisticallyReliable: true,
                  onTimeDeliveryRatePercent: 94.5,
                  averageTransitDays: 1.8,
                  rank: 1,
                  explanation: 'Eligible for historical performance comparison.',
                },
                {
                  carrierCode: 'DHL',
                  sampleSize: 8,
                  isStatisticallyReliable: false,
                  onTimeDeliveryRatePercent: 100,
                  averageTransitDays: 1.0,
                  rank: null,
                  explanation: 'Insufficient reliable historical evidence; unranked.',
                },
              ],
              basis: 'Historical performance ranking; not a quotation.',
            }),
          };
        }
        return { ok: false, status: 404, json: async () => ({ message: 'Not mocked' }) };
      }),
    );

    renderPage();

    expect(await screen.findByTestId('decision-intelligence-page')).toBeTruthy();
    await waitFor(() => {
      expect(screen.getByTestId('analytics-active-facility').textContent).toContain('NP-KTM-01');
    });
    expect(await screen.findByTestId('decision-rec-TRANS-SLA-1')).toBeTruthy();
    expect(screen.getByTestId('decision-rec-INV-EXP-1')).toBeTruthy();

    // Filter by Priority = Critical hides INV-EXP-1
    fireEvent.change(screen.getByTestId('decisions-priority-filter'), { target: { value: 'Critical' } });
    expect(screen.getByTestId('decision-rec-TRANS-SLA-1')).toBeTruthy();
    expect(screen.queryByTestId('decision-rec-INV-EXP-1')).toBeNull();

    // Switch to Labor tab (Staff-only)
    fireEvent.click(screen.getByTestId('decisions-tab-labor'));
    expect(await screen.findByText('4.00 hrs')).toBeTruthy();
    expect(screen.getByText('50.00 UPH')).toBeTruthy();

    // Switch to Carrier Benchmarks tab
    fireEvent.click(screen.getByTestId('decisions-tab-carriers'));
    expect(await screen.findByTestId('carrier-row-FEDEX')).toBeTruthy();
    expect(screen.getByTestId('carrier-row-DHL').textContent).toContain('Unranked');
  });

  it('excludes Labor tab for Client callers and blocks Driver callers with zero overview calls', async () => {
    const fetchMock = vi.fn().mockImplementation(async (input: any) => {
      const url = String(input);
      if (url.includes('/api/v1/auth/me')) return { ok: true, status: 200, json: async () => clientUser };
      if (url.includes('/api/v1/facilities')) return { ok: true, status: 200, json: async () => [npFacility] };
      if (url.includes('/api/v1/analytics/decisions/overview')) {
        return {
          ok: true,
          status: 200,
          json: async () => ({
            ...staffOverview,
            domainStatuses: staffOverview.domainStatuses.map((d) =>
              d.domain === 'Workforce' || d.domain === 'Profitability' || d.domain === 'SpaceAndSlotting'
                ? { ...d, accessStatus: 'StaffOnlyRestricted', evidenceStatus: 'Unavailable', recommendationCount: 0 }
                : d,
            ),
            recommendations: [staffOverview.recommendations[0]],
          }),
        };
      }
      return { ok: false, status: 403, json: async () => ({ message: 'Forbidden' }) };
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    expect(await screen.findByTestId('decision-intelligence-page')).toBeTruthy();
    expect(screen.queryByTestId('decisions-tab-labor')).toBeNull();
    expect((await screen.findByTestId('domain-status-Workforce')).textContent).toContain('StaffOnlyRestricted');

    cleanup();

    // Verify Driver exclusion
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any) => {
        const url = String(input);
        if (url.includes('/api/v1/auth/me')) return { ok: true, status: 200, json: async () => driverUser };
        if (url.includes('/api/v1/facilities')) return { ok: true, status: 200, json: async () => [] };
        throw new Error(`Unexpected API call for Driver: ${url}`);
      }),
    );

    renderPage();
    expect(await screen.findByTestId('decisions-driver-denied')).toBeTruthy();
  });

  it('shows Retry UI when overview fails and succeeds upon retry', async () => {
    let failNext = true;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any) => {
        const url = String(input);
        if (url.includes('/api/v1/auth/me')) return { ok: true, status: 200, json: async () => staffUser };
        if (url.includes('/api/v1/facilities')) return { ok: true, status: 200, json: async () => [npFacility] };
        if (url.includes('/api/v1/clients')) return { ok: true, status: 200, json: async () => [] };
        if (url.includes('/api/v1/analytics/decisions/overview')) {
          if (failNext) {
            return { ok: false, status: 500, json: async () => ({ message: 'Transient backend failure' }) };
          }
          return { ok: true, status: 200, json: async () => staffOverview };
        }
        return { ok: false, status: 404, json: async () => ({ message: 'Not mocked' }) };
      }),
    );

    renderPage();
    const errorBox = await screen.findByTestId('analytics-error-state');
    expect(errorBox.textContent).toContain('Transient backend failure');

    failNext = false;
    fireEvent.click(screen.getByRole('button', { name: /Retry/i }));
    expect(await screen.findByTestId('decision-rec-TRANS-SLA-1')).toBeTruthy();
  });

  it('does not fetch /api/v1/clients when Staff lacks clients:view permission (P757-F05)', async () => {
    const staffWithoutClients = {
      ...staffUser,
      permissions: staffUser.permissions.filter((p) => p !== 'clients:view'),
    };
    const recordedUrls: string[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: any) => {
        const url = String(input);
        recordedUrls.push(url);
        if (url.includes('/api/v1/auth/me')) return { ok: true, status: 200, json: async () => staffWithoutClients };
        if (url.includes('/api/v1/facilities')) return { ok: true, status: 200, json: async () => [npFacility] };
        if (url.includes('/api/v1/analytics/decisions/overview')) return { ok: true, status: 200, json: async () => staffOverview };
        return { ok: false, status: 403, json: async () => ({ message: 'Forbidden' }) };
      }),
    );

    renderPage();
    expect(await screen.findByTestId('decision-rec-TRANS-SLA-1')).toBeTruthy();
    expect(recordedUrls.some((u) => u.includes('/api/v1/clients'))).toBe(false);
  });
});
