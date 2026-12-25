import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, waitFor, fireEvent } from '@testing-library/react';
import { ProfitabilityIntelligencePage } from '../pages/analytics/Profitability/ProfitabilityIntelligencePage';
import * as profApi from '../services/profitabilityAnalyticsApi';

const mockAuthState = {
  user: {
    userId: 'staff-1',
    email: 'staff@nexus3pl.local',
    firstName: 'Staff',
    lastName: 'Analyst',
    userType: 'Staff',
    tenantId: null as string | null,
    roles: ['WarehouseManager'],
    permissions: ['analytics:profitability:view', 'analytics:profitability:manage'],
  },
  isAuthenticated: true,
  isSuperAdmin: false,
  hasPermission: (p: string) => mockAuthState.user.permissions.includes(p),
  hasAnyPermission: (ps: string[]) => ps.some((p) => mockAuthState.user.permissions.includes(p)),
};

const mockFacilityState = {
  activeFacility: {
    id: 'fac-np-1',
    facilityCode: 'KTM-HUB',
    name: 'Kathmandu Central Hub',
    timezone: 'Asia/Kathmandu',
    countryCode: 'NP',
  },
};

vi.mock('../context/AuthContext', () => ({
  useAuth: () => mockAuthState,
}));

vi.mock('../context/FacilityContext', () => ({
  useFacility: () => mockFacilityState,
}));

vi.mock('../context/RouterContext', () => ({
  useRouter: () => ({ path: '/app/analytics/profitability', navigate: vi.fn() }),
}));

vi.mock('../services/profitabilityAnalyticsApi', async () => {
  const actual = await vi.importActual<typeof profApi>('../services/profitabilityAnalyticsApi');
  return {
    ...actual,
    getProfitabilityClients: vi.fn(),
    getProfitabilityOverview: vi.fn(),
    getClientServiceProfitability: vi.fn(),
    getCostToServeAnalysis: vi.fn(),
    getProfitabilityReconciliation: vi.fn(),
    recalculateProfitability: vi.fn(),
  };
});

describe('Phase 7.5.5 Profitability & Cost-to-Serve Analytics', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockAuthState.user.userType = 'Staff';
    mockAuthState.user.permissions = ['analytics:profitability:view', 'analytics:profitability:manage'];
    vi.mocked(profApi.getProfitabilityClients).mockResolvedValue([
      { id: 'cli-1', companyName: 'Himalaya Retail', accountCode: 'HIM-01' },
    ]);
    vi.mocked(profApi.getProfitabilityOverview).mockResolvedValue({
      facilityId: 'fac-np-1',
      clientId: null,
      facilityTimezone: 'Asia/Kathmandu',
      facilityLocalDate: '2026-06-15',
      countryCode: 'NP',
      reportingCurrencyCode: 'NPR',
      requestedReportingCurrency: null,
      startDateUtc: '2026-05-16T00:00:00Z',
      endDateUtc: '2026-06-15T00:00:00Z',
      asOfUtc: '2026-06-15T23:59:59Z',
      calculatedAtUtc: '2026-06-15T12:00:00Z',
      dataFreshnessStatus: 'Fresh',
      metricLabel: 'Operational Contribution',
      revenueRecognitionBasis: 'NetBilledOperatingRevenue_TaxExcluded',
      valuationCompletenessStatus: 'PartialContribution',
      isMonetaryDataAvailable: true,
      isMixedCurrency: true,
      revenueCoveragePercent: 100,
      costCoveragePercent: 100,
      missingCostCategories: ['Facility Overhead / Lease'],
      excludedNonOperatingItems: ['Collected VAT / Sales Tax'],
      activeClientsEvaluated: 2,
      profitableClientSegmentsCount: 1,
      lossMakingClientSegmentsCount: 1,
      incompleteClientSegmentsCount: 0,
      currencyPartitions: [
        {
          currencyCode: 'NPR',
          clientCount: 1,
          invoiceCount: 2,
          operatingRevenue: 100000,
          unbilledRatedRevenue: 5000,
          creditNotesApplied: 10000,
          taxCollectedExcluded: 13000,
          directAttributableCost: 30000,
          directTransportationCost: 30000,
          directLaborCost: null,
          allocatedSharedCost: 10000,
          unallocatedSharedCost: null,
          totalAuthoritativeCost: 40000,
          separatelyTrackedEstimatedCost: 4500,
          estimatedIdleLaborCost: 4500,
          estimatedUninvoicedFreightCost: null,
          authoritativeContribution: 60000,
          authoritativeContributionMarginPercent: 60,
          estimatedAdjustedContribution: 55500,
          estimatedAdjustedMarginPercent: 55.5,
          costToServeRatioPercent: 40,
          completenessStatus: 'PartialContribution',
          fxStatus: 'NotRequested',
          convertedReportingCurrencyCode: null,
          convertedOperatingRevenue: null,
          convertedAuthoritativeCost: null,
          convertedAuthoritativeContribution: null,
          appliedFxRate: null,
          fxRateEffectiveDateUtc: null,
          fxRateSource: null,
          fxRateProvenance: null,
        },
        {
          currencyCode: 'USD',
          clientCount: 1,
          invoiceCount: 1,
          operatingRevenue: 2000,
          unbilledRatedRevenue: null,
          creditNotesApplied: null,
          taxCollectedExcluded: 0,
          directAttributableCost: 500,
          directTransportationCost: 500,
          directLaborCost: null,
          allocatedSharedCost: null,
          unallocatedSharedCost: null,
          totalAuthoritativeCost: 500,
          separatelyTrackedEstimatedCost: null,
          estimatedIdleLaborCost: null,
          estimatedUninvoicedFreightCost: null,
          authoritativeContribution: 1500,
          authoritativeContributionMarginPercent: 75,
          estimatedAdjustedContribution: null,
          estimatedAdjustedMarginPercent: null,
          costToServeRatioPercent: 25,
          completenessStatus: 'PartialContribution',
          fxStatus: 'NotRequested',
          convertedReportingCurrencyCode: null,
          convertedOperatingRevenue: null,
          convertedAuthoritativeCost: null,
          convertedAuthoritativeContribution: null,
          appliedFxRate: null,
          fxRateEffectiveDateUtc: null,
          fxRateSource: null,
          fxRateProvenance: null,
        },
      ],
      dailyTrends: [],
      metricDefinitions: { OperationalContribution: 'Tax-excluded Net Operating Revenue less Authoritative Operating Costs.' },
    });
  });

  it('denies Client principals immediately with zero API calls (internal 3PL confidentiality boundary)', () => {
    mockAuthState.user.userType = 'Client';
    render(<ProfitabilityIntelligencePage />);
    expect(screen.getByTestId('profitability-role-denied')).toBeTruthy();
    expect(profApi.getProfitabilityOverview).not.toHaveBeenCalled();
  });

  it('denies Driver principals immediately with zero API calls', () => {
    mockAuthState.user.userType = 'Driver';
    render(<ProfitabilityIntelligencePage />);
    expect(screen.getByTestId('profitability-role-denied')).toBeTruthy();
    expect(profApi.getProfitabilityOverview).not.toHaveBeenCalled();
  });

  it('renders native multi-currency partitions, Operational Contribution terminology, and gated Recalculate button', async () => {
    render(<ProfitabilityIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('prof-overview-tab')).toBeTruthy());
    expect(screen.getByTestId('prof-mixed-currency-banner')).toBeTruthy();
    expect(screen.getByTestId('prof-partition-row-NPR')).toBeTruthy();
    expect(screen.getByTestId('prof-partition-row-USD')).toBeTruthy();
    expect(screen.getByTestId('prof-recalculate-btn')).toBeTruthy();
  });

  it('hides Recalculate button for read-only Staff lacking analytics:profitability:manage', async () => {
    mockAuthState.user.permissions = ['analytics:profitability:view'];
    render(<ProfitabilityIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('prof-overview-tab')).toBeTruthy());
    expect(screen.queryByTestId('prof-recalculate-btn')).toBeNull();
  });

  it('supports error state and Retry recovery cleanly', async () => {
    vi.mocked(profApi.getProfitabilityOverview)
      .mockRejectedValueOnce(new Error('Backend temporarily unavailable'))
      .mockResolvedValueOnce({
        facilityId: 'fac-np-1',
        clientId: null,
        facilityTimezone: 'Asia/Kathmandu',
        facilityLocalDate: '2026-06-15',
        countryCode: 'NP',
        reportingCurrencyCode: 'NPR',
        requestedReportingCurrency: null,
        startDateUtc: '2026-05-16T00:00:00Z',
        endDateUtc: '2026-06-15T00:00:00Z',
        asOfUtc: '2026-06-15T23:59:59Z',
        calculatedAtUtc: '2026-06-15T12:00:00Z',
        dataFreshnessStatus: 'Fresh',
        metricLabel: 'Operational Contribution',
        revenueRecognitionBasis: 'NetBilledOperatingRevenue_TaxExcluded',
        valuationCompletenessStatus: 'NoData',
        isMonetaryDataAvailable: false,
        isMixedCurrency: false,
        revenueCoveragePercent: 0,
        costCoveragePercent: 0,
        missingCostCategories: [],
        excludedNonOperatingItems: [],
        activeClientsEvaluated: 0,
        profitableClientSegmentsCount: 0,
        lossMakingClientSegmentsCount: 0,
        incompleteClientSegmentsCount: 0,
        currencyPartitions: [],
        dailyTrends: [],
        metricDefinitions: {},
      });

    render(<ProfitabilityIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('prof-overview-error')).toBeTruthy());
    fireEvent.click(screen.getByTestId('prof-overview-retry'));
    await waitFor(() => expect(screen.getByTestId('prof-overview-empty')).toBeTruthy());
  });
});
