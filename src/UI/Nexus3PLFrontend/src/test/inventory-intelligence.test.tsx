import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { AuthProvider } from '../context/AuthContext';
import { FacilityProvider } from '../context/FacilityContext';
import { RouterProvider } from '../context/RouterContext';
import { InventoryIntelligencePage } from '../pages/analytics/InventoryIntelligencePage';
import { tokenManager } from '../services/apiClient';
import { UserType } from '../types/auth';

const mockFacility = {
  id: 'fac-np-1',
  facilityCode: 'FAC-KTM1',
  name: 'Kathmandu Logistics Hub',
  countryCode: 'NP',
  timezone: 'Asia/Kathmandu',
  defaultCurrencyCode: 'NPR',
  isActive: true,
};

const mockDeFacility = {
  id: 'fac-de-1',
  facilityCode: 'FAC-BER1',
  name: 'Berlin Logistics Hub',
  countryCode: 'DE',
  timezone: 'Europe/Berlin',
  defaultCurrencyCode: 'EUR',
  isActive: true,
};

const mockUnifiedDashboard = {
  facilityId: 'fac-np-1',
  facilityCode: 'FAC-KTM1',
  facilityName: 'Kathmandu Logistics Hub',
  clientId: null,
  clientCode: null,
  clientName: null,
  generatedAtUtc: '2026-12-11T12:00:00Z',
  facilityTimezone: 'Asia/Kathmandu',
  facilityLocalDate: '2026-12-11',
  totalInventoryValuation: 0,
  authoritativeTotalInventoryValuation: null,
  effectiveCurrency: null,
  isMixedCurrency: true,
  costUnavailableSkuCount: 1,
  hasCompleteValuation: false,
  valuationStatus: 'MixedCurrencyPartitioned',
  currencyPartitions: [
    { currency: 'NPR', skuCount: 2, totalUnits: 120, totalInventoryValue: 60000, deadStockValue: 0, slowMovingValue: 0, expiredStockValue: 0, nearExpiryStockValue: 0, accruedHoldingCost: 0, classAValue: null, classBValue: null, classCValue: null, costUnavailableSkuCount: 1, isValuationComplete: false },
    { currency: 'USD', skuCount: 1, totalUnits: 50, totalInventoryValue: 1500, deadStockValue: 0, slowMovingValue: 0, expiredStockValue: 0, nearExpiryStockValue: 0, accruedHoldingCost: 0, classAValue: null, classBValue: null, classCValue: null, costUnavailableSkuCount: 0, isValuationComplete: true },
  ],
  totalUnitsOnHand: 170,
  totalActiveSkusCount: 3,
  spaceUtilizationPercent: 64.5,
  palletOccupancyPercent: 72.0,
  deadStockValue: 0,
  deadStockRatioPercent: 0,
  expiredStockValue: 0,
  nearExpiryStockValue: 0,
  fastMovingSkuCount: 1,
  fastMovingSkuRatioPercent: 33.3,
  classASkuCount: 1,
  classAValuePercent: 80,
  overallHealthScore: 88.5,
  healthScoreGrade: 'B (Good)',
  scoreStatus: 'Scored',
  healthScoreBreakdown: { baseScore: 100, deadStockPenalty: 0, expiredStockPenalty: 0, overCapacityPenalty: 0, spaceCongestionPenalty: 11.5, stockoutRiskPenalty: 0, totalDeductions: 11.5, finalScore: 88.5, scoreStatus: 'Scored', explanation: 'Good health' },
  agingAndExpiry: { totalInventoryValue: 0, activeStockValue: 0, agedStockValue: 0, slowMovingStockValue: 0, nonMovingStockValue: 0, deadStockValue: 0, expiredStockValue: 0, nearExpiryStockValue: 0, deadStockRatioPercent: 0, estimatedAnnualHoldingCostExposure: 0, totalAgedUnits: 0, totalDeadStockUnits: 0, deadStockSkuCount: 0, expiredLotCount: 0, nearExpiryLotCount: 0 },
  spaceCapacity: { totalPhysicalCbm: 1000, totalUsableCbm: 900, totalOccupiedCbm: 580, availableCbm: 320, cubeUtilizationPercent: 64.5, totalPalletPositions: 100, occupiedPalletPositions: 72, availablePalletPositions: 28, palletOccupancyPercent: 72, overCapacityLocationsCount: 0, blockedLocationsCount: 0, weightConstrainedLocationsCount: 0, totalLocationsEvaluated: 10 },
  freshness: { agingSnapshotDateUtc: '2026-12-11T00:00:00Z', agingAgeHours: 1, isAgingStale: false, spaceSnapshotDateUtc: '2026-12-11T00:00:00Z', spaceAgeHours: 1, isSpaceStale: false, velocityCalculatedAtUtc: '2026-12-11T00:00:00Z', velocityAgeHours: 1, isVelocityStale: false, abcCalculatedAtUtc: '2026-12-11T00:00:00Z', abcAgeHours: 1, abcVersion: 1, isAbcStale: false, hasClockSkewDetected: false, isStale: false, stalenessReason: null },
};

function makeFetchMock(userObj: Record<string, unknown>) {
  return vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    const ok = (body: unknown) =>
      new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

    if (url.includes('/api/v1/auth/me')) return ok(userObj);
    if (url.includes('/api/v1/facilities')) return ok([mockFacility]);
    if (url.includes('/api/v1/clients')) return ok([{ id: 'cli-np-1', accountCode: 'NP-01', companyName: 'Himalaya Retail', currency: 'NPR' }]);
    if (url.includes('/inventory-health/facility/') && url.includes('/unified-dashboard')) return ok(mockUnifiedDashboard);
    if (url.includes('/inventory-health/facility/') && url.includes('/heatmap')) {
      return ok({ facilityId: 'fac-np-1', facilityCode: 'FAC-KTM1', totalLocationsCount: 1, mappedLocationsCount: 1, missingCoordinatesLocationsCount: 0, overCapacityLocationsCount: 0, blockedLocationsCount: 0, locations: [{ locationId: 'loc-1', locationCode: 'A-01-01', zoneId: 'z-1', zoneCode: 'ZA', aisleCode: 'A', rackCode: '01', shelfLevel: 1, binNumber: 1, coordinate: { x: 5, y: 5, z: 0, lengthCm: 120, widthCm: 100, heightCm: 100 }, cubeUtilizationPercent: 60, usableCbm: 10, occupiedCbm: 6, palletOccupancyPercent: 50, isOverCapacity: false, isBlocked: false, isDeadStock: false, isExpired: false, isNearExpiry: false, velocityCategory: 'FastMoving', agingBucket: 'Current_0_30' }] });
    }
    if (url.includes('/spatial-projection')) {
      return ok({ facilityId: 'fac-np-1', facilityCode: 'FAC-KTM1', facilityEnvelope: { originXMeters: 0, originYMeters: 0, lengthMeters: 60, widthMeters: 40, isAuthoritative: true }, totalLocationsEvaluated: 1, missingCoordinatesLocationsCount: 0 });
    }
    if (url.includes('/hotspots') || url.includes('/zone-rollups') || url.includes('/zones')) return ok([]);
    if (url.includes('/abc-classification/facility/') && url.includes('/calculate-batch') && method === 'POST') {
      return ok({
        summary: { facilityId: 'fac-np-1', clientId: null, classificationRunId: 'run-1', policyUsedId: 'pol-1', policyName: 'Standard', criteriaUsed: 'AnnualConsumptionValue', costValuationBasis: 'UnitCost', classAThresholdPercent: 80, classBThresholdPercent: 95, observationWindowDays: 90, totalSkus: 1, classACount: 1, classBCount: 0, classCCount: 0, classAPercentOfSkus: 100, classBPercentOfSkus: 0, classCPercentOfSkus: 0, classAValue: 50000, classBValue: 0, classCValue: 0, totalPortfolioValue: 50000, authoritativeTotalPortfolioValue: 50000, periodPortfolioValue: 12000, annualizedPortfolioValue: 50000, classAValuePercent: 100, classBValuePercent: 0, classCValuePercent: 0, hasPositiveConsumptionValue: true, portfolioConsumptionStatus: 'PositiveConsumption', effectiveCurrency: 'NPR', isMixedCurrency: false, costUnavailableSkuCount: 0, hasCompleteValuation: true, valuationStatus: 'Complete', currencyPartitions: [], facilityTimezone: 'Asia/Kathmandu', facilityLocalDate: '2026-12-11', calculatedAtUtc: '2026-12-11T12:00:00Z', version: 2 },
        rankedSkus: [{ itemId: 'item-1', sku: 'NP-TEA-01', description: 'Tea', rank: 1, abcClass: 'ClassA', annualConsumptionValue: 50000, periodDemandValue: 12000, annualizedConsumptionValue: 50000, totalUnitsDemanded: 100, totalPickTasksCount: 10, orderLinesCount: 10, compositeScore: 100, primaryMetricValue: 50000, cumulativeContributionPercent: 100, inventoryTurnoverRatio: 4, daysOfSupply: 30, currentOnHandUnits: 100, unitCost: 500, authoritativeUnitCost: 500, authoritativeAnnualizedValue: 50000, currency: 'NPR', isCostUnavailable: false, valuationStatus: 'Complete' }],
      });
    }
    if (url.includes('/abc-classification/facility/') && url.includes('/summary')) {
      return new Response(JSON.stringify({ message: 'Not found' }), { status: 404, headers: { 'Content-Type': 'application/json' } });
    }
    if (url.includes('/abc-classification/')) return ok([]);
    if (url.includes('/sku-velocity/facility/') && url.includes('/calculate') && method === 'POST') {
      return ok({ facilityId: 'fac-np-1', clientId: null, window: 'Days90', skusCalculated: 2, calculatedAtUtc: '2026-12-11T12:05:00Z' });
    }
    if (url.includes('/sku-velocity/facility/') && url.includes('/turnover')) {
      return ok({ facilityId: 'fac-np-1', clientId: null, observationWindow: 'Days90', overallAnnualizedTurnoverRatio: 4.5, averageDaysOfSupply: 81.1, totalCogsConsumed: 10000, totalAverageInventoryValuation: 2222 });
    }
    if (url.includes('/sku-velocity/facility/') && url.includes('/summary')) {
      return ok({ facilityId: 'fac-np-1', clientId: null, observationWindow: 'Days90', totalTrackedSkus: 1, fastMovingCount: 1, mediumMovingCount: 0, slowMovingCount: 0, nonMovingCount: 0, deadStockCount: 0, averageDailyDemandVelocity: 5.5, averageInventoryTurnoverRatio: 4.2, demandSpikeSkusCount: 0, seasonalPatternSkusCount: 0 });
    }
    if (url.includes('/sku-velocity/facility/')) return ok([]);
    if (url.includes('/inventory-aging/facility/') && url.includes('/refresh-snapshot') && method === 'POST') {
      return ok({ facilityId: 'fac-np-1', clientId: null, snapshotDateUtc: '2026-12-11T00:00:00Z', facilityTimezone: 'Asia/Kathmandu', facilityLocalDate: '2026-12-11', snapshotsCreated: 3, unpricedSkuCount: 1, currenciesDetected: ['NPR', 'USD'], policyUsedName: 'Standard', refreshedAtUtc: '2026-12-11T12:05:00Z' });
    }
    if (url.includes('/inventory-aging/facility/') && url.includes('/summary')) {
      return ok({ facilityId: 'fac-np-1', clientId: null, asOfDateUtc: '2026-12-11T00:00:00Z', facilityTimezone: 'Asia/Kathmandu', facilityLocalDate: '2026-12-11', lastCalculatedAtUtc: '2026-12-11T12:00:00Z', isStale: false, totalActiveSkus: 3, totalUnitsOnHand: 170, totalInventoryValue: 0, authoritativeTotalInventoryValue: null, effectiveCurrency: null, isMixedCurrency: true, costUnavailableSkuCount: 1, hasCompleteValuation: false, valuationStatus: 'MixedCurrencyPartitioned', currencyPartitions: mockUnifiedDashboard.currencyPartitions, totalOccupiedCbm: 12, totalPalletFootprint: 4, deadStockValue: 0, deadStockRatioPercent: 0, deadStockSkuCount: 0, deadStockUnitsCount: 0, slowMovingValue: 0, slowMovingSkuCount: 0, expiredStockValue: 0, expiredLotCount: 0, nearExpiryStockValue: 0, nearExpiryLotCount: 0, agingBuckets: [], holdingStatusBreakdown: [] });
    }
    if (url.includes('/inventory-aging/facility/') && url.includes('/dead-stock')) {
      return ok({ facilityId: 'fac-np-1', clientId: null, asOfDateUtc: '2026-12-11T00:00:00Z', facilityTimezone: 'Asia/Kathmandu', facilityLocalDate: '2026-12-11', totalDeadStockSkus: 0, totalDeadStockUnits: 0, totalDeadStockValue: 0, authoritativeTotalDeadStockValue: 0, totalDeadStockCbm: 0, totalAccruedHoldingCost: 0, currency: 'NPR', effectiveCurrency: 'NPR', isMixedCurrency: false, costUnavailableSkuCount: 0, hasCompleteValuation: true, valuationStatus: 'Complete', currencyPartitions: [], deadStockPercentageOfInventoryValue: 0, items: [] });
    }
    if (url.includes('/inventory-aging/')) return ok([]);
    return ok({});
  });
}

describe('Phase 7.5.1B: Shared Analytics UI Kit & Inventory Intelligence', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    tokenManager.setTokens('test-jwt', 'test-ref');
  });

  it('renders all 4 tabs for authorized Staff, calls /unified-dashboard, displays mixed-currency partitions, and runs batch & snapshot actions', async () => {
    const fetchMock = makeFetchMock({
      userId: 'u-staff',
      email: 'staff@3pl.local',
      fullName: 'Staff Analyst',
      userType: UserType.Staff,
      roles: ['WarehouseManager'],
      permissions: ['analytics:inventory-health:view', 'analytics:abc-policy:manage', 'analytics:inventory-aging:manage'],
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    await waitFor(() => expect(screen.getByTestId('tab-panel-health')).toBeTruthy());
    expect(screen.getByTestId('currency-partition-NPR')).toBeTruthy();
    expect(screen.getByTestId('currency-partition-USD')).toBeTruthy();

    const calledUrls = fetchMock.mock.calls.map((c) => String(c[0]));
    expect(calledUrls.some((u) => u.includes('/unified-dashboard'))).toBe(true);
    expect(calledUrls.some((u) => u.endsWith('/dashboard'))).toBe(false);

    // Switch to ABC tab and trigger authorized batch calculation
    fireEvent.click(screen.getByTestId('analytics-tab-abc'));
    await waitFor(() => expect(screen.getByTestId('tab-panel-abc')).toBeTruthy());
    fireEvent.click(screen.getByTestId('abc-run-batch-btn'));
    await waitFor(() => expect(screen.getByTestId('abc-action-banner').textContent).toContain('ABC batch v2 completed'));

    // Switch to Velocity tab
    fireEvent.click(screen.getByTestId('analytics-tab-velocity'));
    await waitFor(() => expect(screen.getByTestId('tab-panel-velocity')).toBeTruthy());

    // Switch to Aging tab and trigger authorized snapshot refresh
    fireEvent.click(screen.getByTestId('analytics-tab-aging'));
    await waitFor(() => expect(screen.getByTestId('tab-panel-aging')).toBeTruthy());
    fireEvent.click(screen.getByTestId('aging-refresh-snapshot-btn'));
    await waitFor(() => expect(screen.getByTestId('aging-action-banner').textContent).toContain('3 snapshot row(s) created'));
  });

  it('explicitly excludes Driver accounts and fires zero analytics API calls', async () => {
    const fetchMock = makeFetchMock({
      userId: 'u-driver',
      email: 'driver@3pl.local',
      fullName: 'Fleet Driver',
      userType: UserType.Driver,
      roles: ['Driver'],
      permissions: ['analytics:inventory-health:view'],
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    await waitFor(() => expect(screen.getByTestId('inventory-intelligence-driver-denied')).toBeTruthy());
    const analyticsCalls = fetchMock.mock.calls.filter((c) => String(c[0]).includes('/api/v1/analytics/'));
    expect(analyticsCalls).toHaveLength(0);
  });

  it('scopes Client portal users to tenant and hides Staff-only endpoints and recalculation actions', async () => {
    const fetchMock = makeFetchMock({
      userId: 'u-client',
      email: 'client@apex.local',
      fullName: 'Apex Client',
      userType: UserType.Client,
      tenantId: 'cli-np-1',
      companyName: 'Himalaya Retail',
      roles: ['ClientAdmin'],
      permissions: ['analytics:inventory-health:view'],
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    await waitFor(() => expect(screen.getByTestId('analytics-client-scope-badge')).toBeTruthy());
    await waitFor(() => expect(screen.getByTestId('tab-panel-health')).toBeTruthy());

    // Zero Staff-only hotspot or zone-rollup calls
    const calledUrls = fetchMock.mock.calls.map((c) => String(c[0]));
    expect(calledUrls.some((u) => u.includes('/hotspots') || u.includes('/zone-rollups'))).toBe(false);

    // Staff-only ABC batch button hidden
    fireEvent.click(screen.getByTestId('analytics-tab-abc'));
    await waitFor(() => expect(screen.getByTestId('tab-panel-abc')).toBeTruthy());
    expect(screen.queryByTestId('abc-run-batch-btn')).toBeNull();
  });

  it('P751B-F03 & F07: surfaces ABC HTTP 500 error (not empty state), recovers via Retry, propagates observationWindow, and supports Health Retry + Velocity recalculation', async () => {
    let healthAttempts = 0;
    let abcSummaryAttempts = 0;
    const staffUser = {
      userId: 'u-staff',
      email: 'staff@3pl.local',
      fullName: 'Staff Analyst',
      userType: UserType.Staff,
      roles: ['WarehouseManager'],
      permissions: ['analytics:inventory-health:view', 'analytics:abc-policy:manage', 'analytics:inventory-aging:manage'],
    };
    const baseMock = makeFetchMock(staffUser);
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/inventory-health/facility/') && url.includes('/unified-dashboard')) {
        healthAttempts++;
        if (healthAttempts === 1) {
          return new Response(JSON.stringify({ message: 'Backend temporarily unavailable' }), {
            status: 500,
            headers: { 'Content-Type': 'application/json' },
          });
        }
      }
      if (url.includes('/abc-classification/facility/') && url.includes('/summary')) {
        abcSummaryAttempts++;
        if (abcSummaryAttempts === 1) {
          return new Response(JSON.stringify({ message: 'ABC database failure' }), {
            status: 500,
            headers: { 'Content-Type': 'application/json' },
          });
        }
        return new Response(
          JSON.stringify({
            facilityId: 'fac-np-1',
            clientId: null,
            classificationRunId: 'run-1',
            policyUsedId: 'pol-1',
            policyName: 'Standard',
            criteriaUsed: 'AnnualConsumptionValue',
            costValuationBasis: 'UnitCost',
            classAThresholdPercent: 80,
            classBThresholdPercent: 95,
            observationWindowDays: 90,
            totalSkus: 1,
            classACount: 1,
            classBCount: 0,
            classCCount: 0,
            classAPercentOfSkus: 100,
            classBPercentOfSkus: 0,
            classCPercentOfSkus: 0,
            classAValue: 50000,
            classBValue: 0,
            classCValue: 0,
            totalPortfolioValue: 50000,
            authoritativeTotalPortfolioValue: 50000,
            periodPortfolioValue: 12000,
            annualizedPortfolioValue: 50000,
            classAValuePercent: 100,
            classBValuePercent: 0,
            classCValuePercent: 0,
            hasPositiveConsumptionValue: true,
            portfolioConsumptionStatus: 'PositiveConsumption',
            effectiveCurrency: 'NPR',
            isMixedCurrency: false,
            costUnavailableSkuCount: 0,
            hasCompleteValuation: true,
            valuationStatus: 'Complete',
            currencyPartitions: [],
            facilityTimezone: 'Asia/Kathmandu',
            facilityLocalDate: '2026-12-11',
            calculatedAtUtc: '2026-12-11T12:00:00Z',
            version: 1,
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        );
      }
      return baseMock(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    // Health error state -> Retry actually reloads and succeeds
    await waitFor(() => expect(screen.getByTestId('analytics-error-state')).toBeTruthy());
    fireEvent.click(screen.getByRole('button', { name: /retry/i }));
    await waitFor(() => expect(screen.getByTestId('tab-panel-health')).toBeTruthy());
    expect(healthAttempts).toBe(2);

    // ABC tab: HTTP 500 must render error state (NOT empty state), then Retry recovers
    fireEvent.click(screen.getByTestId('analytics-tab-abc'));
    await waitFor(() => expect(screen.getByTestId('analytics-error-state')).toBeTruthy());
    fireEvent.click(screen.getByRole('button', { name: /retry/i }));
    await waitFor(() => expect(screen.getByTestId('kpi-abc-class-a')).toBeTruthy());

    // Observation window must be propagated to ABC summary endpoint
    const abcUrls = fetchMock.mock.calls.map((c) => String(c[0])).filter((u) => u.includes('/abc-classification/facility/') && u.includes('/summary'));
    expect(abcUrls.some((u) => u.includes('window=Days90'))).toBe(true);

    // Velocity tab: authorized Staff can trigger dedicated Recalculate SKU Velocity endpoint
    fireEvent.click(screen.getByTestId('analytics-tab-velocity'));
    await waitFor(() => expect(screen.getByTestId('velocity-recalculate-btn')).toBeTruthy());
    fireEvent.click(screen.getByTestId('velocity-recalculate-btn'));
    await waitFor(() => expect(screen.getByTestId('velocity-action-banner').textContent).toContain('2 SKU(s)'));
  });

  it('P751B-F04: resolves EUR currency from third-country facility without hardcoded NP/USD country branches', async () => {
    const staffUser = {
      userId: 'u-staff-de',
      email: 'de@3pl.local',
      fullName: 'Berlin Analyst',
      userType: UserType.Staff,
      roles: ['WarehouseManager'],
      permissions: ['analytics:inventory-health:view', 'analytics:inventory-aging:manage'],
    };
    const baseMock = makeFetchMock(staffUser);
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/api/v1/facilities')) {
        return new Response(JSON.stringify([mockDeFacility]), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      if (url.includes('/inventory-aging/policy')) {
        return new Response(JSON.stringify({ message: 'Not found' }), { status: 404, headers: { 'Content-Type': 'application/json' } });
      }
      if (url.includes('/inventory-aging/facility/') && url.includes('/summary')) {
        return new Response(
          JSON.stringify({
            facilityId: 'fac-de-1',
            clientId: null,
            asOfDateUtc: '2026-12-11T00:00:00Z',
            facilityTimezone: 'Europe/Berlin',
            facilityLocalDate: '2026-12-11',
            lastCalculatedAtUtc: '2026-12-11T12:00:00Z',
            isStale: false,
            totalActiveSkus: 0,
            totalUnitsOnHand: 0,
            totalInventoryValue: 0,
            authoritativeTotalInventoryValue: null,
            effectiveCurrency: null,
            isMixedCurrency: false,
            costUnavailableSkuCount: 0,
            hasCompleteValuation: true,
            valuationStatus: 'NoInventory',
            currencyPartitions: [],
            totalOccupiedCbm: 0,
            totalPalletFootprint: 0,
            deadStockValue: 0,
            deadStockRatioPercent: 0,
            deadStockSkuCount: 0,
            deadStockUnitsCount: 0,
            slowMovingValue: 0,
            slowMovingSkuCount: 0,
            expiredStockValue: 0,
            expiredLotCount: 0,
            nearExpiryStockValue: 0,
            nearExpiryLotCount: 0,
            agingBuckets: [],
            holdingStatusBreakdown: [],
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        );
      }
      return baseMock(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    await waitFor(() => expect(screen.getByTestId('analytics-tab-aging')).toBeTruthy());
    fireEvent.click(screen.getByTestId('analytics-tab-aging'));
    await waitFor(() => expect(screen.getByTestId('aging-toggle-policy-btn')).toBeTruthy());
    fireEvent.click(screen.getByTestId('aging-toggle-policy-btn'));
    const currencyInput = screen.getByTestId('ag-pol-currency') as HTMLInputElement;
    expect(currencyInput.value).toBe('EUR');
  });

  it('P751B-F02: discards delayed previous-scope responses after client scope switch', async () => {
    const delayedHolder: { resolve?: (resp: Response) => void } = {};
    const staffUser = {
      userId: 'u-staff-race',
      email: 'race@3pl.local',
      fullName: 'Race Analyst',
      userType: UserType.Staff,
      roles: ['WarehouseManager'],
      permissions: ['analytics:inventory-health:view'],
    };
    const baseMock = makeFetchMock(staffUser);
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/inventory-health/facility/') && url.includes('/unified-dashboard')) {
        if (!url.includes('clientId=cli-np-1')) {
          return new Promise<Response>((resolve) => {
            delayedHolder.resolve = resolve;
          });
        }
        return new Response(
          JSON.stringify({
            ...mockUnifiedDashboard,
            clientId: 'cli-np-1',
            overallHealthScore: 95.5,
            isMixedCurrency: false,
            effectiveCurrency: 'NPR',
            authoritativeTotalInventoryValuation: 60000,
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        );
      }
      return baseMock(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    // Wait for client dropdown to populate, then immediately switch to cli-np-1 while All-Clients request is still in-flight
    await waitFor(() => expect(screen.getByTestId('analytics-client-filter')).toBeTruthy());
    await waitFor(() => expect((screen.getByTestId('analytics-client-filter') as HTMLSelectElement).options.length).toBeGreaterThan(1));
    fireEvent.change(screen.getByTestId('analytics-client-filter'), { target: { value: 'cli-np-1' } });

    await waitFor(() => expect(screen.getByTestId('kpi-health-score').textContent).toContain('95.5'));

    // Now resolve the delayed All-Clients response (88.5) — it MUST be discarded and never overwrite 95.5!
    delayedHolder.resolve?.(
      new Response(JSON.stringify(mockUnifiedDashboard), { status: 200, headers: { 'Content-Type': 'application/json' } }),
    );
    await new Promise((r) => setTimeout(r, 30));
    expect(screen.getByTestId('kpi-health-score').textContent).toContain('95.5');
  });

  it('P751B-F04-R01: labels snapshot date canonically as UTC while displaying facility-local date separately', async () => {
    const staffUser = {
      userId: 'u-staff-tz',
      email: 'tz@3pl.local',
      fullName: 'TZ Analyst',
      userType: UserType.Staff,
      roles: ['WarehouseManager'],
      permissions: ['analytics:inventory-health:view'],
    };
    vi.stubGlobal('fetch', makeFetchMock(staffUser));

    render(
      <RouterProvider>
        <AuthProvider>
          <FacilityProvider>
            <InventoryIntelligencePage />
          </FacilityProvider>
        </AuthProvider>
      </RouterProvider>,
    );

    await waitFor(() => expect(screen.getByTestId('analytics-asof-date')).toBeTruthy());
    expect(screen.getByLabelText('Snapshot Date (UTC)')).toBeTruthy();
    expect(screen.getByTestId('analytics-active-facility').textContent).toContain('Asia/Kathmandu');
    expect(screen.getByTestId('analytics-active-facility').textContent).toContain('Local:');
    const dateInput = screen.getByTestId('analytics-asof-date') as HTMLInputElement;
    expect(dateInput.value).toBe(new Date().toISOString().slice(0, 10));
  });
});
