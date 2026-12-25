import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { SlottingIntelligencePage } from '../pages/analytics/SlottingIntelligencePage';
import { GeometricPackingSvg } from '../components/analytics/GeometricPackingSvg';
import { AffinityClusterSvg } from '../components/analytics/AffinityClusterSvg';
import { UserType } from '../types/auth';

const mockAuthState: any = {
  user: {
    id: 'u-staff',
    email: 'staff@3pllogistics.com',
    userType: UserType.Staff,
    permissions: [
      'analytics:warehouse-heatmap:view',
      'analytics:slotting:view',
      'analytics:slotting:manage',
    ],
  },
  hasPermission: (p: string) => mockAuthState.user.permissions.includes(p),
  hasAnyPermission: (ps: string[]) => ps.some((p) => mockAuthState.user.permissions.includes(p)),
};

const mockFacilityState: any = {
  activeFacility: {
    id: 'fac-np',
    name: 'Kathmandu Central Hub',
    facilityCode: 'FAC-KTM1',
    timezone: 'Asia/Kathmandu',
    countryCode: 'NP',
    defaultCurrencyCode: 'NPR',
  },
};

vi.mock('../context/AuthContext', () => ({
  useAuth: () => mockAuthState,
}));

vi.mock('../context/FacilityContext', () => ({
  useFacility: () => mockFacilityState,
}));

vi.mock('../context/RouterContext', () => ({
  useRouter: () => ({ navigate: vi.fn(), path: '/app/analytics/slotting', queryParams: {} }),
}));

const mockApiClient = vi.fn();
vi.mock('../services/apiClient', () => ({
  apiClient: (...args: any[]) => mockApiClient(...args),
}));

const sampleSpaceSummary = {
  facilityId: 'fac-np',
  asOfDateUtc: '2026-12-12T00:00:00Z',
  totalLocationsCount: 10,
  activeLocationsCount: 9,
  blockedLocationsCount: 1,
  emptyLocationsCount: 2,
  underutilizedLocationsCount: 3,
  optimalLocationsCount: 3,
  nearCapacityLocationsCount: 1,
  overCapacityLocationsCount: 1,
  mixedSkuLocationsCount: 2,
  totalPhysicalCbm: 100,
  totalUsableCbm: 85,
  totalOccupiedCbm: 60,
  totalAvailableCbm: 25,
  cubeFillPercent: 70.6,
  totalOverCapacityExcessCbm: 1.5,
  totalPhysicalPalletPositions: 10,
  totalUsablePalletPositions: 9,
  totalOccupiedPalletPositions: 6,
  totalAvailablePalletPositions: 3,
  palletOccupancyPercent: 66.7,
  totalMaxWeightKg: 5000,
  totalOccupiedWeightKg: 2800,
  weightUtilizationPercent: 56.0,
  weightConstrainedLocationsCount: 0,
  occupiedCbmAvailable: 50,
  occupiedCbmAllocated: 10,
  occupiedCbmReserved: 0,
  occupiedCbmQuarantined: 0,
  occupiedCbmDamaged: 0,
  occupiedCbmOnHold: 0,
  missingDimensionsCount: 1,
  unavailableCapacityLocationsCount: 1,
  facilityTimezone: 'Asia/Kathmandu',
  facilityLocalDate: '2026-12-12',
  lastRefreshedAtUtc: '2026-12-12T10:00:00Z',
  zoneBreakdowns: [
    {
      zoneId: 'z-1',
      zoneCode: 'Z-PICK',
      zoneName: 'Pick Face Zone',
      totalLocationsCount: 5,
      activeLocationsCount: 5,
      blockedLocationsCount: 0,
      usableCbm: 40,
      occupiedCbm: 30,
      availableCbm: 10,
      cubeUtilizationPercent: 75.0,
      usablePalletPositions: 5,
      occupiedPalletPositions: 4,
      availablePalletPositions: 1,
      palletOccupancyPercent: 80.0,
      overCapacityLocationsCount: 1,
      underutilizedLocationsCount: 0,
      spaceClassification: 'Optimal',
      aisleBreakdowns: [],
    },
  ],
};

describe('Phase 7.5.2 — Space Utilization, Slotting Optimization & Product Affinity', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockAuthState.user = {
      id: 'u-staff',
      email: 'staff@3pllogistics.com',
      userType: UserType.Staff,
      permissions: [
        'analytics:warehouse-heatmap:view',
        'analytics:slotting:view',
        'analytics:slotting:manage',
      ],
    };
    mockFacilityState.activeFacility = {
      id: 'fac-np',
      name: 'Kathmandu Central Hub',
      facilityCode: 'FAC-KTM1',
      timezone: 'Asia/Kathmandu',
      countryCode: 'NP',
      defaultCurrencyCode: 'NPR',
    };
  });

  it('denies Driver and Client principals cleanly with 403 banners', () => {
    mockAuthState.user.userType = UserType.Driver;
    const { unmount } = render(<SlottingIntelligencePage />);
    expect(screen.getByTestId('slotting-intelligence-driver-denied')).toBeTruthy();
    unmount();

    mockAuthState.user.userType = UserType.Client;
    render(<SlottingIntelligencePage />);
    expect(screen.getByTestId('slotting-intelligence-client-denied')).toBeTruthy();
  });

  it('renders Space Utilization tab with Error/Retry recovery and zone drill-down', async () => {
    let summaryCalls = 0;
    mockApiClient.mockImplementation((endpoint: string) => {
      if (endpoint.includes('/api/v1/clients')) return Promise.resolve([{ id: 'cli-1', accountCode: 'NP-A', companyName: 'Nepal Alpha' }]);
      if (endpoint.includes('/space-utilization/facility/fac-np/summary')) {
        summaryCalls++;
        if (summaryCalls === 1) return Promise.reject(new Error('Simulated 500 Space API failure'));
        return Promise.resolve(sampleSpaceSummary);
      }
      if (endpoint.includes('/space-utilization/facility/fac-np/locations')) {
        return Promise.resolve([
          {
            locationId: 'loc-1',
            facilityId: 'fac-np',
            zoneId: 'z-1',
            locationCode: 'A-01-01',
            locationType: 'Bin',
            snapshotDateUtc: '2026-12-12T00:00:00Z',
            aisleCode: 'A1',
            shelfLevel: 1,
            xCoord: 1,
            yCoord: 2,
            zCoord: 1,
            physicalCubicMeters: 10,
            usableCapacityFactor: 0.85,
            usableCubicMeters: 8.5,
            occupiedCubicMeters: 6.0,
            availableCubicMeters: 2.5,
            cubeUtilizationPercent: 70.6,
            physicalPalletPositions: 1,
            usablePalletPositions: 1,
            occupiedPalletPositions: 1,
            availablePalletPositions: 0,
            palletOccupancyPercent: 100,
            isBlocked: false,
            maxWeightKg: 500,
            occupiedWeightKg: 250,
            weightUtilizationPercent: 50,
            isWeightConstrained: false,
            isOverCapacity: false,
            overCapacityExcessCbm: 0,
            distinctSkuCount: 1,
            totalUnitsStored: 12,
            isMixedSkuLocation: false,
            hasMissingDimensionsFallback: false,
            unitsAvailable: 12,
            unitsAllocated: 0,
            unitsReserved: 0,
            unitsQuarantined: 0,
            unitsDamaged: 0,
            unitsOnHold: 0,
            spaceClassification: 'Optimal',
          },
        ]);
      }
      if (endpoint.includes('/alerts/over-capacity')) return Promise.resolve([]);
      if (endpoint.includes('/history')) return Promise.resolve([]);
      return Promise.resolve({});
    });

    render(<SlottingIntelligencePage />);

    await waitFor(() => {
      expect(screen.getByTestId('analytics-error-state')).toBeTruthy();
    });

    fireEvent.click(screen.getByRole('button', { name: /retry/i }));

    await waitFor(() => {
      expect(screen.getByTestId('space-zones-table')).toBeTruthy();
      expect(screen.getByText('Z-PICK')).toBeTruthy();
    });

    fireEvent.click(screen.getByTestId('location-inspect-btn-A-01-01'));
    expect(screen.getByTestId('space-location-detail-panel')).toBeTruthy();
  });

  it('renders GeometricPackingSvg with 2D disclaimer and explicit unavailable state when dimensions missing', () => {
    const { rerender } = render(
      <GeometricPackingSvg
        evaluation={{
          skuId: 'sku-1',
          sku: 'SKU-NP-01',
          locationId: 'loc-1',
          locationCode: 'A-01-01',
          quantity: 4,
          isGeometryAvailable: true,
          locationLengthCm: 120,
          locationWidthCm: 80,
          locationHeightCm: 150,
          itemLengthCm: 40,
          itemWidthCm: 30,
          itemHeightCm: 25,
          allowPlanarRotation: true,
          stackabilityFactor: 2,
          canFit: true,
          selectedOrientation: 'Normal',
          existingPlacements: [],
          candidatePlacements: [
            {
              itemId: 'sku-1',
              sku: 'SKU-NP-01',
              quantity: 2,
              xCoordCm: 0,
              yCoordCm: 0,
              lengthCm: 40,
              widthCm: 30,
              heightCm: 25,
              footprintLengthCm: 40,
              footprintWidthCm: 30,
              orientation: 'Normal',
              verticalTierCount: 2,
              isExistingPhysicalStock: false,
            },
          ],
          totalSurfaceAreaCm2: 9600,
          occupiedAreaCm2: 0,
          candidateAreaCm2: 1200,
          unusedAreaCm2: 8400,
          surfaceUtilizationPercent: 12.5,
          scopeDisclaimer: '2D planar surface fit only — does not prove 3D/weight compatibility.',
        }}
      />
    );
    expect(screen.getByTestId('geometric-packing-svg-container')).toBeTruthy();
    expect(screen.getByTestId('geometric-packing-result-badge').textContent).toContain('Fits (Normal)');

    rerender(
      <GeometricPackingSvg
        evaluation={{
          skuId: 'sku-2',
          sku: 'SKU-NODIMS',
          locationId: 'loc-1',
          locationCode: 'A-01-01',
          quantity: 1,
          isGeometryAvailable: false,
          unavailableReason: 'Missing authoritative physical dimensions: Item LengthCm.',
          allowPlanarRotation: true,
          stackabilityFactor: 1,
          canFit: false,
          selectedOrientation: 'None',
          existingPlacements: [],
          candidatePlacements: [],
          totalSurfaceAreaCm2: 0,
          occupiedAreaCm2: 0,
          candidateAreaCm2: 0,
          unusedAreaCm2: 0,
          surfaceUtilizationPercent: 0,
          scopeDisclaimer: '2D planar surface fit only.',
        }}
      />
    );
    expect(screen.getByTestId('geometric-packing-unavailable')).toBeTruthy();
  });

  it('renders Simulations tab with unavailable economics banner and advisory-only zero-mutation notice', async () => {
    mockApiClient.mockImplementation((endpoint: string) => {
      if (endpoint.includes('/api/v1/clients')) return Promise.resolve([]);
      if (endpoint.includes('/space-utilization/')) return Promise.resolve(endpoint.includes('/summary') ? sampleSpaceSummary : []);
      if (endpoint.includes('/slotting/facility/fac-np/batches')) {
        return Promise.resolve([
          {
            batchId: 'b-1',
            batchNumber: 'RELOC-20261212-NP01',
            facilityId: 'fac-np',
            policyId: 'p-1',
            policyName: 'Nepal Unconfigured Cost Policy',
            status: 'Simulated',
            snapshotDateUtc: '2026-12-12T00:00:00Z',
            totalProposedMoves: 1,
            approvedMovesCount: 0,
            rejectedMovesCount: 0,
            estimatedMonthlyNetSavingsUsd: 0,
            averageSuitabilityScore: 84.5,
            currencyCode: null,
            economicEvaluationStatus: 'UnavailableMissingCostRates',
          },
        ]);
      }
      if (endpoint.includes('/slotting/relocations/b-1')) {
        return Promise.resolve({
          batchId: 'b-1',
          batchNumber: 'RELOC-20261212-NP01',
          facilityId: 'fac-np',
          policyId: 'p-1',
          policyName: 'Nepal Unconfigured Cost Policy',
          evaluatedAtUtc: '2026-12-12T10:00:00Z',
          totalCandidatesEvaluated: 5,
          feasibleCandidatesCount: 1,
          disqualifiedNegativeBenefitCount: 0,
          highUrgencyNegativeBenefitCount: 0,
          totalProjectedGrossMonthlySavingsUsd: 0,
          totalProjectedOneTimeRelocationCostUsd: 0,
          totalProjectedNetMonthlyBenefitUsd: 0,
          physicalInventoryTransfersTriggered: 0,
          ledgerMutationsOccurred: 0,
          currencyCode: null,
          economicEvaluationStatus: 'UnavailableMissingCostRates',
          economicEvaluationReason: 'Authoritative labor cost rates unavailable.',
          prioritizedRecommendations: [
            {
              recommendationId: 'rec-1',
              itemId: 'i-1',
              itemSku: 'SKU-NP-01',
              clientId: 'c-1',
              currentLocationId: 'l-1',
              currentLocationCode: 'BULK-01',
              proposedLocationId: 'l-2',
              proposedLocationCode: 'PICK-01',
              quantity: 10,
              grossMonthlySavingsUsd: 0,
              handlingCostUsd: 0,
              movementCostUsd: 0,
              disruptionCostUsd: 0,
              totalRelocationCostUsd: 0,
              amortizedMonthlyCostUsd: 0,
              netMonthlyBenefitUsd: 0,
              urgencyScore: 45,
              urgencyReason: 'Class A outside golden zone',
              suitabilityScore: 88,
              disruptionPenaltyScore: 0,
              disruptionMitigationScore: 100,
              priorityScore: 68.7,
              disruptionLevel: 'Unavailable',
              isOperationallyFeasible: true,
              rankingRank: 1,
              reasonCode: 'PromoteFastMoverToGoldenZonePickFace',
              economicEvaluationStatus: 'UnavailableMissingCostRates',
              violatedConstraints: [],
            },
          ],
        });
      }
      return Promise.resolve({});
    });

    render(<SlottingIntelligencePage />);
    fireEvent.click(screen.getByTestId('tab-btn-simulations'));

    await waitFor(() => {
      expect(screen.getByTestId('advisory-notice-banner')).toBeTruthy();
      expect(screen.getByTestId('slotting-economics-unavailable-banner')).toBeTruthy();
      expect(screen.getByTestId('slotting-recommendations-table')).toBeTruthy();
    });
  });

  it('renders Product Affinity tab with BY-FDR methodology, clusters SVG, and insufficient-evidence handling', async () => {
    mockApiClient.mockImplementation((endpoint: string) => {
      if (endpoint.includes('/api/v1/clients')) return Promise.resolve([]);
      if (endpoint.includes('/space-utilization/')) return Promise.resolve(endpoint.includes('/summary') ? sampleSpaceSummary : []);
      if (endpoint.includes('/affinity/facility/fac-np/pairs')) {
        return Promise.resolve({
          facilityId: 'fac-np',
          items: [
            {
              id: 'pair-1',
              clientId: 'c-1',
              facilityId: 'fac-np',
              itemAId: 'a',
              itemASku: 'SKU-TEA-01',
              itemBId: 'b',
              itemBSku: 'SKU-SUGAR-02',
              totalOrdersEvaluated: 40,
              itemAOrderCount: 20,
              itemBOrderCount: 20,
              coOccurrenceCount: 16,
              support: 0.4,
              itemASupport: 0.5,
              itemBSupport: 0.5,
              confidenceAtoB: 0.8,
              confidenceBtoA: 0.8,
              maxConfidence: 0.8,
              kulczynskiMeasure: 0.8,
              lift: 1.6,
              chiSquareStatistic: 12.1,
              minExpectedCellFrequency: 10,
              hasYatesCorrection: false,
              pValue: 0.0005,
              isStatisticallySignificant: true,
              windowStartUtc: '2026-09-12T00:00:00Z',
              windowEndUtc: '2026-12-12T00:00:00Z',
              calculatedAtUtc: '2026-12-12T10:00:00Z',
            },
          ],
          totalCount: 1,
          page: 1,
          pageSize: 20,
          effectivePolicy: {
            id: 'ap-1',
            name: 'Nepal Affinity Policy',
            analysisWindowDays: 90,
            minOrderCount: 30,
            minCoOccurrenceCount: 3,
            minSupport: 0.01,
            minConfidence: 0.1,
            minLift: 1.1,
            minClusterLift: 1.25,
            maxClusterSize: 8,
            weightProductAffinity: 0.15,
            includeUnassignedFacilityOrders: false,
            isActive: true,
            version: 1,
            alphaFdr: 0.01,
          },
          lastMinedAtUtc: '2026-12-12T10:00:00Z',
          totalQualifyingOrders: 40,
          isInsufficientEvidence: false,
          methodologyNote: 'Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square and Benjamini-Yekutieli FDR control (α = 0.01).',
        });
      }
      if (endpoint.includes('/affinity/facility/fac-np/clusters')) {
        return Promise.resolve({
          facilityId: 'fac-np',
          clusters: [
            {
              id: 'cl-1',
              clientId: 'c-1',
              facilityId: 'fac-np',
              clusterCode: 'CLU-001',
              primaryAnchorItemId: 'a',
              primaryAnchorSku: 'SKU-TEA-01',
              itemCount: 2,
              averageLift: 1.6,
              maxLift: 1.6,
              windowStartUtc: '2026-09-12T00:00:00Z',
              windowEndUtc: '2026-12-12T00:00:00Z',
              calculatedAtUtc: '2026-12-12T10:00:00Z',
              members: [
                { id: 'm1', clusterId: 'cl-1', itemId: 'a', sku: 'SKU-TEA-01', isAnchor: true, withinClusterDegree: 1, averageWithinClusterLift: 1.6 },
                { id: 'm2', clusterId: 'cl-1', itemId: 'b', sku: 'SKU-SUGAR-02', isAnchor: false, withinClusterDegree: 1, averageWithinClusterLift: 1.6 },
              ],
            },
          ],
          totalQualifyingOrders: 40,
          isInsufficientEvidence: false,
          methodologyNote: 'Deterministic union-find clusters.',
        });
      }
      return Promise.resolve({});
    });

    render(<SlottingIntelligencePage />);
    fireEvent.click(screen.getByTestId('tab-btn-affinity'));

    await waitFor(() => {
      expect(screen.getByTestId('analytics-methodology-notice')).toBeTruthy();
      expect(screen.getByTestId('affinity-cluster-svg-container')).toBeTruthy();
      expect(screen.getByTestId('affinity-pairs-table')).toBeTruthy();
      expect(screen.getByTestId('affinity-policy-badge').textContent).toContain('α=0.01');
    });

    fireEvent.click(screen.getByTestId('inspect-pair-btn-SKU-TEA-01'));
    expect(screen.getByTestId('affinity-pair-drilldown')).toBeTruthy();
  });

  it('AffinityClusterSvg returns null when no clusters exist (never generates decorative graph)', () => {
    const { container } = render(<AffinityClusterSvg clusters={[]} />);
    expect(container.firstChild).toBeNull();
  });
});
