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
      return ok({ facilityId: 'fac-np-1', facilityCode: 'FAC-KTM1', asOfDateUtc: '2026-12-11T00:00:00Z', activeLayers: 1, totalLocationsEvaluated: 1, mappedLocationsCount: 1, unmappedLocationsCount: 0, overCapacityCount: 0, blockedCount: 0, deadStockLocationCount: 0, locations: [{ locationId: 'loc-1', locationCode: 'A-01-01', zoneId: 'z-1', zoneName: 'Zone A', aisle: 'A', bay: '01', level: '01', position: '01', coordinateX: 5, coordinateY: 5, coordinateZ: 0, lengthCm: 120, widthCm: 100, heightCm: 100, cubeUtilizationPercent: 60, palletOccupancyPercent: 50, weightUtilizationPercent: 40, isOverCapacity: false, isBlocked: false, isQuarantined: false, isDamaged: false, primaryItemId: 'item-1', primarySku: 'NP-TEA-01', totalUnitsOnHand: 100, totalInventoryValue: 50000, maxReceiptAgeDays: 10, isDeadStock: false, isExpired: false, isNearExpiry: false, dominantAgingBucket: 'Current_0_30', dominantVelocityCategory: 'FastMoving', dominantAbcClass: 'ClassA', compositeHeatScore: 50, visualTier: 'Moderate', hexColorCode: '#16a34a', alertBadgeText: null }] });
    }
    if (url.includes('/spatial-projection')) {
      return ok({ facilityId: 'fac-np-1', facilityCode: 'FAC-KTM1', asOfDateUtc: '2026-12-11T00:00:00Z', originX: 0, originY: 0, lengthMeters: 60, widthMeters: 40, gridCellSizeMeters: 2, hasExplicitGeometry: true, mappedLocationsCount: 1, unmappedLocationsCount: 0, locations: [] });
    }
    if (url.includes('/hotspots') || url.includes('/zone-rollups') || url.includes('/zones')) return ok([]);
    if (url.includes('/abc-classification/facility/') && url.includes('/calculate-batch') && method === 'POST') {
      return ok({
        summary: { facilityId: 'fac-np-1', clientId: null, classificationRunId: 'run-1', policyUsedId: 'pol-1', policyName: 'Standard', criteriaUsed: 'AnnualConsumptionValue', costValuationBasis: 'UnitCost', classAThresholdPercent: 80, classBThresholdPercent: 95, observationWindowDays: 90, totalSkus: 1, classACount: 1, classBCount: 0, classCCount: 0, classAPercentOfSkus: 100, classBPercentOfSkus: 0, classCPercentOfSkus: 0, classAValue: 50000, classBValue: 0, classCValue: 0, totalPortfolioValue: 50000, authoritativeTotalPortfolioValue: 50000, periodPortfolioValue: 12000, annualizedPortfolioValue: 50000, classAValuePercent: 100, classBValuePercent: 0, classCValuePercent: 0, hasPositiveConsumptionValue: true, portfolioConsumptionStatus: 'PositiveConsumption', effectiveCurrency: 'NPR', isMixedCurrency: false, costUnavailableSkuCount: 0, hasCompleteValuation: true, valuationStatus: 'Complete', currencyPartitions: [], facilityTimezone: 'Asia/Kathmandu', facilityLocalDate: '2026-12-11', calculatedAtUtc: '2026-12-11T12:00:00Z', version: 2 },
        rankedSkus: [{ itemId: 'item-1', sku: 'NP-TEA-01', description: 'Tea', rank: 1, abcClass: 'ClassA', annualConsumptionValue: 50000, periodDemandValue: 12000, annualizedConsumptionValue: 50000, totalUnitsDemanded: 100, totalPickTasksCount: 10, orderLinesCount: 10, compositeScore: 100, primaryMetricValue: 50000, cumulativeContributionPercent: 100, inventoryTurnoverRatio: 4, daysOfSupply: 30, currentOnHandUnits: 100, unitCost: 500, authoritativeUnitCost: 500, authoritativeAnnualizedValue: 50000, currency: 'NPR', isCostUnavailable: false, valuationStatus: 'Complete' }],
      });
    }
    if (url.includes('/abc-classification/')) return ok([]);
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
});
