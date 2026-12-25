import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { WorkforceIntelligencePage } from '../pages/analytics/WorkforceIntelligencePage';
import { UserType } from '../types/auth';

const mockUseAuth = vi.fn();
const mockUseFacility = vi.fn();
const mockApiClient = vi.fn();

vi.mock('../context/AuthContext', () => ({
  useAuth: () => mockUseAuth(),
}));

vi.mock('../context/FacilityContext', () => ({
  useFacility: () => mockUseFacility(),
}));

vi.mock('../context/RouterContext', () => ({
  useRouter: () => ({ path: '/app/analytics/workforce', navigate: vi.fn() }),
}));

vi.mock('../services/apiClient', async () => {
  const actual = await vi.importActual<typeof import('../services/apiClient')>('../services/apiClient');
  return {
    ...actual,
    apiClient: (...args: unknown[]) => mockApiClient(...args),
  };
});

const NP_FACILITY = {
  id: 'fac-np-1',
  facilityCode: 'FAC-KTM1',
  name: 'Kathmandu Hub',
  countryCode: 'NP',
  timezone: 'Asia/Kathmandu',
  defaultCurrencyCode: 'NPR',
};

const SUMMARY_MOCK = {
  facilityId: 'fac-np-1',
  dateUtc: '2026-06-07T00:00:00Z',
  facilityTimezone: 'Asia/Kathmandu',
  facilityLocalDate: '2026-06-07',
  countryCode: 'NP',
  isWorkingDay: true,
  calendarStatus: 'WorkingDay',
  shiftMinutesSource: 'LaborStandardProfile',
  hasAuthoritativeSchedule: true,
  isUtilizationAvailable: true,
  lastCalculatedAtUtc: '2026-06-07T06:00:00Z',
  isStale: false,
  activeWorkersCount: 2,
  totalProductiveHours: 3.5,
  totalStandardHours: 3.8,
  totalIdleMinutes: 25,
  totalTasksCompleted: 14,
  totalUnitsProcessed: 420,
  totalLinesProcessed: 60,
  totalCartonsProcessed: 18,
  blendedLaborEfficiencyPercent: 108.57,
  blendedLaborUtilizationPercent: 46.67,
  blendedUnitsPerHour: 120.0,
  blendedLinesPerHour: 17.14,
  blendedCartonsPerHour: 5.14,
  totalLaborCost: 1750.0,
  averageCostPerUnit: 4.1667,
  currencyCode: 'NPR',
  wageProvenanceStatus: 'Available',
  isMixedCurrency: false,
  currencyPartitions: [],
  bottlenecks: [],
  departmentBreakdowns: [
    {
      department: 'Outbound',
      activeWorkersCount: 2,
      productiveHours: 3.5,
      standardHours: 3.8,
      efficiencyPercent: 108.57,
      utilizationPercent: 46.67,
      isUtilizationAvailable: true,
      unitsPerHour: 120.0,
      linesPerHour: 17.14,
      cartonsPerHour: 5.14,
      totalIdleMinutes: 25,
      totalTasksCompleted: 14,
      totalUnitsProcessed: 420,
      totalLaborCost: 1750.0,
      currencyCode: 'NPR',
      wageProvenanceStatus: 'Available',
      isMixedCurrency: false,
    },
  ],
};

describe('Phase 7.5.3 WorkforceIntelligencePage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUseFacility.mockReturnValue({ activeFacility: NP_FACILITY, facilities: [NP_FACILITY] });
  });

  it('denies Driver principal immediately without issuing API calls', () => {
    mockUseAuth.mockReturnValue({
      user: { userId: 'drv-1', userType: UserType.Driver, permissions: [] },
      isDriver: true,
      isClient: false,
      isSuperAdmin: false,
      hasPermission: () => false,
      hasAnyPermission: () => false,
    });

    render(<WorkforceIntelligencePage />);
    expect(screen.getByTestId('workforce-driver-denied')).toBeTruthy();
    expect(mockApiClient).not.toHaveBeenCalled();
  });

  it('denies Client principal immediately without issuing API calls', () => {
    mockUseAuth.mockReturnValue({
      user: { userId: 'cli-1', userType: UserType.Client, permissions: [] },
      isDriver: false,
      isClient: true,
      isSuperAdmin: false,
      hasPermission: () => false,
      hasAnyPermission: () => false,
    });

    render(<WorkforceIntelligencePage />);
    expect(screen.getByTestId('workforce-client-denied')).toBeTruthy();
    expect(mockApiClient).not.toHaveBeenCalled();
  });

  it('renders Self-View-Only Staff experience without worker selector or cost endpoint calls', async () => {
    mockUseAuth.mockReturnValue({
      user: { userId: 'staff-self-1', userType: UserType.Staff, permissions: ['analytics:workforce:self-view'] },
      isDriver: false,
      isClient: false,
      isSuperAdmin: false,
      hasPermission: (p: string) => p === 'analytics:workforce:self-view',
      hasAnyPermission: (ps: string[]) => ps.includes('analytics:workforce:self-view'),
    });

    mockApiClient.mockImplementation((url: string) => {
      if (url.includes('/worker/staff-self-1/task-logs')) return Promise.resolve([]);
      if (url.includes('/worker/staff-self-1')) return Promise.resolve([]);
      return Promise.reject(new Error(`Unexpected URL called for self-view-only user: ${url}`));
    });

    render(<WorkforceIntelligencePage />);

    await waitFor(() => {
      expect(screen.getByTestId('workforce-self-view-banner')).toBeTruthy();
    });

    expect(screen.queryByTestId('workforce-tab-overview')).toBeNull();
    expect(screen.queryByTestId('workforce-tab-costs-standards')).toBeNull();
    expect(screen.queryByTestId('workforce-worker-selector')).toBeNull();
    expect(mockApiClient.mock.calls.some(([u]) => String(u).includes('/cost-analysis'))).toBe(false);
    expect(mockApiClient.mock.calls.some(([u]) => String(u).includes('/workers'))).toBe(false);
  });

  it('renders WorkforceView without WorkforceCostView without calling cost-analysis endpoint', async () => {
    mockUseAuth.mockReturnValue({
      user: { userId: 'mgr-1', userType: UserType.Staff, permissions: ['analytics:workforce:view'] },
      isDriver: false,
      isClient: false,
      isSuperAdmin: false,
      hasPermission: (p: string) => p === 'analytics:workforce:view',
      hasAnyPermission: (ps: string[]) => ps.includes('analytics:workforce:view'),
    });

    mockApiClient.mockImplementation((url: string) => {
      if (url.includes('/trends')) return Promise.resolve([]);
      if (url.includes('/standards')) return Promise.resolve([]);
      if (url.includes('/facility/fac-np-1')) return Promise.resolve(SUMMARY_MOCK);
      return Promise.reject(new Error(`Unexpected URL: ${url}`));
    });

    render(<WorkforceIntelligencePage />);

    await waitFor(() => {
      expect(screen.getByTestId('workforce-overview-tab')).toBeTruthy();
    });
    expect(screen.queryByTestId('kpi-overview-labor-cost')).toBeNull();

    fireEvent.click(screen.getByTestId('workforce-tab-costs-standards'));
    await waitFor(() => {
      expect(screen.getByTestId('workforce-cost-restricted-notice')).toBeTruthy();
    });
    expect(mockApiClient.mock.calls.some(([u]) => String(u).includes('/cost-analysis'))).toBe(false);
  });

  it('recovers from transient API error via Retry button', async () => {
    mockUseAuth.mockReturnValue({
      user: { userId: 'admin-1', userType: UserType.Staff, permissions: ['analytics:workforce:view', 'analytics:workforce:cost-view'] },
      isDriver: false,
      isClient: false,
      isSuperAdmin: true,
      hasPermission: () => true,
      hasAnyPermission: () => true,
    });

    let failFirst = true;
    mockApiClient.mockImplementation((url: string) => {
      if (failFirst) {
        return Promise.reject(new Error('Simulated 500 error'));
      }
      if (url.includes('/trends')) return Promise.resolve([]);
      if (url.includes('/facility/fac-np-1')) return Promise.resolve(SUMMARY_MOCK);
      return Promise.resolve([]);
    });

    render(<WorkforceIntelligencePage />);

    await waitFor(() => {
      expect(screen.getByTestId('workforce-overview-error')).toBeTruthy();
    });

    failFirst = false;
    fireEvent.click(screen.getByRole('button', { name: /retry/i }));

    await waitFor(() => {
      expect(screen.getByTestId('workforce-overview-kpis')).toBeTruthy();
    });
    expect(screen.getByTestId('kpi-overview-labor-cost').textContent).toContain('NPR');
  });
});
