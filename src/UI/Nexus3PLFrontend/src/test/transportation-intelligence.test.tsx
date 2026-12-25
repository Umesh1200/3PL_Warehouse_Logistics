import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { TransportationIntelligencePage } from '../pages/analytics/Transportation/TransportationIntelligencePage';
import { PercentileRangeChartSvg } from '../components/analytics/PercentileRangeChartSvg';
import * as transportApi from '../services/transportationIntelligenceApi';
import * as authCtx from '../context/AuthContext';
import * as facCtx from '../context/FacilityContext';
import { UserType } from '../types/auth';

vi.mock('../services/transportationIntelligenceApi');
vi.mock('../context/AuthContext');
vi.mock('../context/FacilityContext');
vi.mock('../context/RouterContext', () => ({
  useRouter: () => ({ path: '/app/analytics/transportation', navigate: vi.fn() }),
}));

const sampleOverview: transportApi.TransportationOverviewDto = {
  facilityId: 'fac-np-1',
  clientId: null,
  facilityTimezone: 'Asia/Kathmandu',
  facilityLocalDate: '2026-06-15',
  countryCode: 'NP',
  reportingCurrencyCode: 'NPR',
  startDateUtc: '2026-05-16T00:00:00Z',
  endDateUtc: '2026-06-15T00:00:00Z',
  calculatedAtUtc: '2026-06-15T10:00:00Z',
  dataFreshnessStatus: 'Fresh',
  totalShipments: 5,
  pendingCount: 1,
  inTransitCount: 1,
  dispatchedCount: 4,
  deliveredCount: 3,
  onTimeCount: 2,
  lateCount: 1,
  unknownSlaOutcomeCount: 0,
  deliveryExceptionCount: 1,
  firstAttemptEligibleCount: 3,
  firstAttemptSuccessCount: 3,
  excludedInvalidTransitCount: 0,
  onTimeDeliveryRatePercent: 66.67,
  firstAttemptDeliveryRatePercent: 100.0,
  deliveryExceptionRatePercent: 25.0,
  averageTransitDays: 2.1,
  medianTransitDays: 2.0,
  transitSampleSize: 3,
  minimumSampleSize: 30,
  isStatisticallyReliable: false,
  dailyTrends: [
    { dateUtc: '2026-06-14T00:00:00Z', dispatchedCount: 4, deliveredCount: 3, onTimeCount: 2, lateCount: 1, exceptionCount: 1 },
  ],
  carrierScorecards: [
    {
      carrierCode: 'NPL-EXP',
      carrierName: 'Nepal Express Logistics',
      serviceLevels: ['StandardGround'],
      eligibleShipmentCount: 4,
      deliveredCount: 3,
      onTimeCount: 2,
      lateCount: 1,
      unknownSlaCount: 0,
      exceptionCount: 1,
      onTimeDeliveryRatePercent: 66.67,
      firstAttemptDeliveryRatePercent: 100.0,
      averageTransitDays: 2.1,
      medianTransitDays: 2.0,
      sampleSize: 3,
      isStatisticallyReliable: false,
      hasConfiguredSlaPolicy: true,
    },
  ],
  serviceLevelBreakdowns: [
    { serviceLevel: 'StandardGround', shipmentCount: 4, deliveredCount: 3, onTimeDeliveryRatePercent: 66.67, averageTransitDays: 2.1, exceptionCount: 1 },
  ],
  kpiDefinitions: { OTDR: 'OnTime / (OnTime + Late)', FADR: 'FirstAttemptSuccess / Eligible' },
};

describe('Phase 7.5.4: Transportation & Carrier Intelligence Frontend', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(transportApi.getTransportationClients).mockResolvedValue([]);
    vi.mocked(facCtx.useFacility).mockReturnValue({
      activeFacility: { id: 'fac-np-1', facilityCode: 'KTM-01', name: 'Kathmandu Hub', timezone: 'Asia/Kathmandu', countryCode: 'NP' },
      facilities: [],
      setActiveFacility: vi.fn(),
      loading: false,
    } as never);
  });

  it('renders populated overview KPIs, carrier snapshot, and insufficient-sample disclosure', async () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'u1', userType: UserType.Staff, assignedFacilityId: 'fac-np-1' },
      hasPermission: () => true,
      hasAnyPermission: () => true,
    } as never);
    vi.mocked(transportApi.getTransportationOverview).mockResolvedValue(sampleOverview);

    render(<TransportationIntelligencePage />);

    await waitFor(() => expect(screen.getByTestId('transport-overview-kpis')).toBeTruthy());
    expect(screen.getByTestId('kpi-transport-otdr').textContent).toContain('66.7%');
    expect(screen.getByTestId('kpi-transport-fadr').textContent).toContain('100.0%');
    expect(screen.getByTestId('overview-carrier-row-NPL-EXP').textContent).toContain('Nepal Express Logistics');
  });

  it('blocks Driver users with 403 and fires zero API calls', () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'drv-1', userType: UserType.Driver },
      hasPermission: () => false,
      hasAnyPermission: () => false,
    } as never);

    render(<TransportationIntelligencePage />);
    expect(screen.getByTestId('transport-driver-denied')).toBeTruthy();
    expect(transportApi.getTransportationOverview).not.toHaveBeenCalled();
  });

  it('restricts Client users from buy-side Freight Costs tab with zero financial API calls', async () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'cli-1', userType: UserType.Client, tenantId: 'client-a' },
      hasPermission: (p: string) => p === 'analytics:transportation:view',
      hasAnyPermission: () => true,
    } as never);
    vi.mocked(transportApi.getTransportationOverview).mockResolvedValue(sampleOverview);

    render(<TransportationIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('transport-overview-tab')).toBeTruthy());

    fireEvent.click(screen.getByTestId('transport-tab-freight'));
    expect(screen.getByTestId('transport-financial-restricted-notice')).toBeTruthy();
    expect(transportApi.getTransportationFreightSummary).not.toHaveBeenCalled();
  });

  it('renders native-currency freight partitions and FxUnavailable status accurately', async () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'u1', userType: UserType.Staff, assignedFacilityId: 'fac-np-1' },
      hasPermission: () => true,
      hasAnyPermission: () => true,
    } as never);
    vi.mocked(transportApi.getTransportationOverview).mockResolvedValue(sampleOverview);
    vi.mocked(transportApi.getTransportationFreightSummary).mockResolvedValue({
      facilityId: 'fac-np-1',
      clientId: null,
      facilityTimezone: 'Asia/Kathmandu',
      countryCode: 'NP',
      reportingCurrencyCode: 'NPR',
      requestedReportingCurrency: 'NPR',
      valuationStatus: 'MixedCurrencyPartitioned',
      isMonetaryDataAvailable: true,
      isMixedCurrency: true,
      startDateUtc: '2026-05-16T00:00:00Z',
      endDateUtc: '2026-06-15T00:00:00Z',
      asOfUtc: '2026-06-15T23:59:59Z',
      calculatedAtUtc: '2026-06-15T10:00:00Z',
      totalShipmentsEvaluated: 2,
      shipmentsWithExpectedCost: 2,
      shipmentsWithActualCost: 2,
      shipmentsWithReconciledCost: 1,
      shipmentsWithMissingCost: 0,
      shipmentsWithExplicitZeroCost: 0,
      unreconciledShipmentCount: 1,
      discrepancyCount: 1,
      currencyMismatchCount: 0,
      costCoveragePercent: 100,
      currencyPartitions: [
        {
          currencyCode: 'NPR',
          shipmentCount: 1,
          costedRecordCount: 1,
          expectedFreightCost: 1200,
          estimatedFreightCost: 0,
          actualRecordedFreightCost: 1250,
          reconciledFreightCost: 1250,
          accessorialCost: 50,
          freightVariance: 50,
          costPerShipment: 1250,
          costPerKg: null,
          unreconciledCount: 0,
          discrepancyCount: 1,
          fxStatus: 'SameCurrency',
          convertedReportingCurrencyCode: 'NPR',
          convertedActualFreightCost: 1250,
          convertedExpectedFreightCost: 1200,
          appliedFxRate: 1,
          fxRateEffectiveDateUtc: '2026-06-15T00:00:00Z',
          fxRateSource: 'SameCurrencyIdentity',
          fxRateProvenance: 'SameCurrencyIdentity',
        },
        {
          currencyCode: 'EUR',
          shipmentCount: 1,
          costedRecordCount: 1,
          expectedFreightCost: 40,
          estimatedFreightCost: 0,
          actualRecordedFreightCost: 40,
          reconciledFreightCost: 0,
          accessorialCost: 0,
          freightVariance: 0,
          costPerShipment: 40,
          costPerKg: null,
          unreconciledCount: 1,
          discrepancyCount: 0,
          fxStatus: 'FxUnavailable',
          convertedReportingCurrencyCode: 'NPR',
          convertedActualFreightCost: null,
          convertedExpectedFreightCost: null,
          appliedFxRate: null,
          fxRateEffectiveDateUtc: null,
          fxRateSource: null,
          fxRateProvenance: 'UnavailableApprovedFxRate:EUR->NPR',
        },
      ],
      carrierBreakdowns: [],
      reconciliationRecords: [],
    });

    render(<TransportationIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('transport-overview-tab')).toBeTruthy());

    fireEvent.click(screen.getByTestId('transport-tab-freight'));
    await waitFor(() => expect(screen.getByTestId('freight-currency-partitions-panel')).toBeTruthy());
    expect(screen.getByTestId('freight-partition-NPR').textContent).toContain('NPR 1250.00');
    expect(screen.getByTestId('freight-partition-EUR').textContent).toContain('FxUnavailable');
  });

  it('recovers from transient overview API error via Retry button and toggles PercentileRangeChartSvg table view', async () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'u1', userType: UserType.Staff, assignedFacilityId: 'fac-np-1' },
      hasPermission: () => true,
      hasAnyPermission: () => true,
    } as never);
    vi.mocked(transportApi.getTransportationOverview)
      .mockRejectedValueOnce(new Error('Transient 500'))
      .mockResolvedValueOnce(sampleOverview);

    render(<TransportationIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('transport-overview-error')).toBeTruthy());
    fireEvent.click(screen.getByRole('button', { name: /Retry/i }));
    await waitFor(() => expect(screen.getByTestId('transport-overview-kpis')).toBeTruthy());

    render(
      <PercentileRangeChartSvg
        title="Transit Percentiles"
        p50={1.5}
        p75={2.2}
        p90={3.1}
        p95={4.0}
        sampleSize={5}
        isStatisticallyReliable={false}
        testId="unit-percentile"
      />,
    );
    expect(screen.getByTestId('unit-percentile-insufficient-sample').textContent).toContain('n = 5 / 30 required');
    fireEvent.click(screen.getByRole('button', { name: /Toggle percentile chart and table view/i }));
    expect(screen.getByText('P50 (Median)')).toBeTruthy();
  });

  it('hides Recalculate button for read-only TransportationView Staff and displays Not available for missing currency-partition components', async () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'u-ro', userType: UserType.Staff, assignedFacilityId: 'fac-np-1' },
      hasPermission: (p: string) => p === 'analytics:transportation:view' || p === 'analytics:transportation:financial:view',
      hasAnyPermission: () => true,
    } as never);
    vi.mocked(transportApi.getTransportationOverview).mockResolvedValue(sampleOverview);
    vi.mocked(transportApi.getTransportationFreightSummary).mockResolvedValue({
      facilityId: 'fac-np-1',
      clientId: null,
      facilityTimezone: 'Asia/Kathmandu',
      countryCode: 'NP',
      reportingCurrencyCode: 'NPR',
      requestedReportingCurrency: 'NPR',
      valuationStatus: 'MixedCurrencyPartitioned',
      isMonetaryDataAvailable: true,
      isMixedCurrency: true,
      startDateUtc: '2026-05-16T00:00:00Z',
      endDateUtc: '2026-06-15T00:00:00Z',
      asOfUtc: '2026-06-15T23:59:59Z',
      calculatedAtUtc: '2026-06-15T10:00:00Z',
      totalShipmentsEvaluated: 1,
      shipmentsWithExpectedCost: 1,
      shipmentsWithActualCost: 1,
      shipmentsWithReconciledCost: 0,
      shipmentsWithMissingCost: 0,
      shipmentsWithExplicitZeroCost: 0,
      unreconciledShipmentCount: 1,
      discrepancyCount: 1,
      currencyMismatchCount: 1,
      costCoveragePercent: 100,
      currencyPartitions: [
        {
          currencyCode: 'USD',
          shipmentCount: 1,
          monetaryComponentCount: 1,
          costedRecordCount: 1,
          expectedFreightCost: 100,
          estimatedFreightCost: 100,
          actualRecordedFreightCost: null,
          reconciledFreightCost: null,
          accessorialCost: null,
          freightVariance: null,
          costPerShipment: null,
          costPerKg: null,
          unreconciledCount: 0,
          discrepancyCount: 0,
          fxStatus: 'NotRequested',
          convertedReportingCurrencyCode: null,
          convertedActualFreightCost: null,
          convertedExpectedFreightCost: null,
          appliedFxRate: null,
          fxRateEffectiveDateUtc: null,
          fxRateSource: null,
          fxRateProvenance: null,
        },
        {
          currencyCode: 'NPR',
          shipmentCount: 1,
          monetaryComponentCount: 1,
          costedRecordCount: 1,
          expectedFreightCost: null,
          estimatedFreightCost: null,
          actualRecordedFreightCost: 13500,
          reconciledFreightCost: null,
          accessorialCost: 0,
          freightVariance: null,
          costPerShipment: 13500,
          costPerKg: null,
          unreconciledCount: 1,
          discrepancyCount: 1,
          fxStatus: 'SameCurrency',
          convertedReportingCurrencyCode: 'NPR',
          convertedActualFreightCost: 13500,
          convertedExpectedFreightCost: null,
          appliedFxRate: 1,
          fxRateEffectiveDateUtc: '2026-06-15T00:00:00Z',
          fxRateSource: 'SameCurrencyIdentity',
          fxRateProvenance: 'SameCurrencyIdentity',
        },
      ],
      carrierBreakdowns: [],
      reconciliationRecords: [],
    });

    render(<TransportationIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('transport-overview-kpis')).toBeTruthy());
    expect(screen.queryByTestId('transport-recalculate-btn')).toBeNull();

    fireEvent.click(screen.getByTestId('transport-tab-freight'));
    await waitFor(() => expect(screen.getByTestId('freight-partition-USD')).toBeTruthy());
    expect(screen.getByTestId('freight-partition-USD').textContent).toContain('USD 100.00');
    expect(screen.getByTestId('freight-partition-USD').textContent).toContain('Not available');
    expect(screen.getByTestId('freight-partition-NPR').textContent).toContain('NPR 13500.00');
  });

  it('distinguishes AuthoritativeQuote, EstimatedReevaluation, and Unavailable expected charges in reconciliation ledger', async () => {
    vi.mocked(authCtx.useAuth).mockReturnValue({
      user: { id: 'u-fin', userType: UserType.Staff, assignedFacilityId: 'fac-np-1' },
      hasPermission: () => true,
      hasAnyPermission: () => true,
    } as never);
    vi.mocked(transportApi.getTransportationOverview).mockResolvedValue(sampleOverview);
    vi.mocked(transportApi.getTransportationFreightSummary).mockResolvedValue({
      facilityId: 'fac-np-1',
      clientId: null,
      facilityTimezone: 'Asia/Kathmandu',
      countryCode: 'NP',
      reportingCurrencyCode: 'USD',
      requestedReportingCurrency: 'USD',
      valuationStatus: 'Available',
      isMonetaryDataAvailable: true,
      isMixedCurrency: false,
      startDateUtc: '2026-06-01T00:00:00Z',
      endDateUtc: '2026-06-15T00:00:00Z',
      asOfUtc: '2026-06-15T23:59:59Z',
      calculatedAtUtc: '2026-06-15T10:00:00Z',
      totalShipmentsEvaluated: 2,
      shipmentsWithExpectedCost: 1,
      shipmentsWithEstimatedReevaluation: 1,
      shipmentsWithActualCost: 2,
      shipmentsWithReconciledCost: 1,
      shipmentsWithMissingCost: 0,
      shipmentsWithExplicitZeroCost: 0,
      unreconciledShipmentCount: 1,
      discrepancyCount: 1,
      currencyMismatchCount: 0,
      costCoveragePercent: 100,
      currencyPartitions: [
        {
          currencyCode: 'USD',
          shipmentCount: 2,
          monetaryComponentCount: 4,
          costedRecordCount: 2,
          expectedFreightCost: 40,
          reconstructedEstimatedFreightCost: 60,
          estimatedFreightCost: 40,
          actualRecordedFreightCost: 120,
          reconciledFreightCost: 45,
          accessorialCost: 0,
          freightVariance: 5,
          estimatedFreightVariance: 15,
          costPerShipment: 60,
          costPerKg: null,
          unreconciledCount: 1,
          discrepancyCount: 1,
          fxStatus: 'SameCurrency',
          convertedReportingCurrencyCode: 'USD',
          convertedActualFreightCost: 120,
          convertedExpectedFreightCost: 40,
          appliedFxRate: 1,
          fxRateEffectiveDateUtc: '2026-06-15T00:00:00Z',
          fxRateSource: 'SameCurrencyIdentity',
          fxRateProvenance: 'SameCurrencyIdentity',
        },
      ],
      carrierBreakdowns: [],
      reconciliationRecords: [
        {
          shipmentId: 's-auth',
          carrierCostRecordId: 'c-auth',
          trackingNumber: 'TRK-AUTH-1',
          carrierCode: 'UPS',
          serviceLevel: 'StandardGround',
          costStatus: 'Reconciled',
          carrierInvoiceNumber: 'INV-1',
          expectedCharge: 40,
          expectedCurrency: 'USD',
          expectedChargeBasis: 'AuthoritativeQuote',
          expectedChargeProvenance: 'CarrierQuoteEstimate',
          actualCharge: 45,
          actualCurrency: 'USD',
          actualChargeProvenance: 'ReconciledCarrierInvoice',
          accessorialCharge: 0,
          varianceAmount: 5,
          varianceCurrency: 'USD',
          hasCurrencyMismatch: false,
          reconciliationStatus: 'ReconciledWithVariance',
          exceptionReason: null,
          assessedAtUtc: '2026-06-10T00:00:00Z',
          reconciledAtUtc: '2026-06-11T00:00:00Z',
        },
        {
          shipmentId: 's-est',
          carrierCostRecordId: 'c-est',
          trackingNumber: 'TRK-EST-2',
          carrierCode: 'UPS',
          serviceLevel: 'StandardGround',
          costStatus: 'Invoiced',
          carrierInvoiceNumber: 'INV-2',
          expectedCharge: null,
          expectedCurrency: null,
          expectedChargeBasis: 'EstimatedReevaluation',
          expectedChargeProvenance: 'EstimatedReevaluation:CarrierRateAgreement:AGR1:v1:SubsequentInvoiceWeight',
          estimatedReevaluatedCharge: 60,
          estimatedReevaluatedCurrency: 'USD',
          actualCharge: 75,
          actualCurrency: 'USD',
          actualChargeProvenance: 'CarrierInvoice',
          accessorialCharge: 0,
          varianceAmount: null,
          varianceCurrency: null,
          estimatedVarianceAmount: 15,
          estimatedVarianceCurrency: 'USD',
          hasCurrencyMismatch: false,
          reconciliationStatus: 'Unreconciled',
          exceptionReason: null,
          assessedAtUtc: '2026-06-10T00:00:00Z',
          reconciledAtUtc: null,
        },
      ],
    });

    render(<TransportationIntelligencePage />);
    await waitFor(() => expect(screen.getByTestId('transport-overview-kpis')).toBeTruthy());
    fireEvent.click(screen.getByTestId('transport-tab-freight'));
    await waitFor(() => expect(screen.getByTestId('freight-partition-USD')).toBeTruthy());

    expect(screen.getByTestId('freight-partition-USD').textContent).toContain('Reconstructed (Estimated): USD 60.00');
    expect(screen.getByTestId('freight-partition-USD').textContent).toContain('Est. Variance (Reevaluated): USD +15.00');
    expect(screen.getByTestId('recon-row-TRK-AUTH-1').textContent).toContain('AuthoritativeQuote');
    expect(screen.getByTestId('recon-row-TRK-EST-2').textContent).toContain('EstimatedReevaluation');
    expect(screen.getByTestId('recon-row-TRK-EST-2').textContent).toContain('Est. USD 60.00 (Reevaluated)');
  });
});
