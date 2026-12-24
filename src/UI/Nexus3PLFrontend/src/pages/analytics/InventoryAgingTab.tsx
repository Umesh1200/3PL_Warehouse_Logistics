import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsEmptyState,
  AnalyticsErrorState,
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsMethodologyNotice,
  CurrencyPartitionCard,
  FreshnessBadge,
  HorizontalBarChart,
} from '../../components/analytics';
import {
  inventoryIntelligenceApi,
  type DailyInventoryAgingRecordDto,
  type DeadStockAnalysisDto,
  type InventoryAgingPolicyDto,
  type InventoryHealthSummaryDto,
  type LotAgingRecordDto,
} from '../../services/inventoryIntelligenceApi';
import { formatCurrency, formatNumber } from '../../utils/formatters';

interface Props {
  facilityId: string;
  countryCode?: string | null;
  facilityDefaultCurrency?: string | null;
  selectedClientCurrency?: string | null;
  clientId: string | null;
  asOfDate: string;
  canManageAging: boolean;
  refreshTick: number;
}

export const InventoryAgingTab: React.FC<Props> = ({
  facilityId,
  countryCode,
  facilityDefaultCurrency,
  selectedClientCurrency,
  clientId,
  asOfDate,
  canManageAging,
  refreshTick,
}) => {
  const [summary, setSummary] = useState<InventoryHealthSummaryDto | null>(null);
  const [deadStock, setDeadStock] = useState<DeadStockAnalysisDto | null>(null);
  const [records, setRecords] = useState<DailyInventoryAgingRecordDto[]>([]);
  const [policy, setPolicy] = useState<InventoryAgingPolicyDto | null>(null);
  const [selectedLots, setSelectedLots] = useState<{ sku: string; lots: LotAgingRecordDto[] } | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [actionBusy, setActionBusy] = useState(false);
  const [actionBanner, setActionBanner] = useState<string | null>(null);
  const [showPolicyForm, setShowPolicyForm] = useState(false);
  const [polName, setPolName] = useState('Facility Aging Policy');
  const [slowDays, setSlowDays] = useState(90);
  const [dormantDays, setDormantDays] = useState(180);
  const [deadDays, setDeadDays] = useState(365);
  const [nearExpDays, setNearExpDays] = useState(60);
  const [polCurrency, setPolCurrency] = useState<string>(
    selectedClientCurrency || facilityDefaultCurrency || '',
  );
  const [localRefresh, setLocalRefresh] = useState(0);
  const reqSeq = useRef(0);
  const lotSeq = useRef(0);
  const activeScopeRef = useRef(`${facilityId}::${clientId ?? 'all'}::${asOfDate}`);
  activeScopeRef.current = `${facilityId}::${clientId ?? 'all'}::${asOfDate}`;

  useEffect(() => {
    const seq = ++reqSeq.current;
    const controller = new AbortController();
    setSummary(null);
    setDeadStock(null);
    setRecords([]);
    setLoading(true);
    setError(null);
    setSelectedLots(null);

    const asOfIso = asOfDate ? `${asOfDate}T00:00:00Z` : undefined;

    const load = async () => {
      try {
        const [sumRes, deadRes, recRes, polRes] = await Promise.all([
          inventoryIntelligenceApi.getAgingSummary(facilityId, clientId, asOfIso, controller.signal),
          inventoryIntelligenceApi.getDeadStockAnalysis(facilityId, clientId, asOfIso, controller.signal),
          inventoryIntelligenceApi.getAgingRecords(facilityId, {
            clientId,
            asOfDateUtc: asOfIso,
            signal: controller.signal,
          }),
          inventoryIntelligenceApi.getAgingPolicy(facilityId, clientId, controller.signal).catch(() => null),
        ]);
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setSummary(sumRes);
        setDeadStock(deadRes);
        setRecords(recRes);
        setPolicy(polRes);
        if (polRes) {
          setPolName(polRes.name);
          setSlowDays(polRes.slowMovingThresholdDays);
          setDormantDays(polRes.dormantThresholdDays);
          setDeadDays(polRes.deadStockThresholdDays);
          setNearExpDays(polRes.nearExpiryThresholdDays);
          setPolCurrency(polRes.currency || sumRes.effectiveCurrency || selectedClientCurrency || facilityDefaultCurrency || '');
        } else {
          setPolCurrency(sumRes.effectiveCurrency || selectedClientCurrency || facilityDefaultCurrency || '');
        }
      } catch (err: unknown) {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setError(err instanceof Error ? err.message : 'Failed to load Inventory Aging & Dead Stock analytics.');
      } finally {
        if (!controller.signal.aborted && seq === reqSeq.current) setLoading(false);
      }
    };

    void load();
    return () => controller.abort();
  }, [facilityId, clientId, asOfDate, facilityDefaultCurrency, selectedClientCurrency, refreshTick, localRefresh]);

  const handleRefreshSnapshot = async () => {
    const scopeAtStart = activeScopeRef.current;
    setActionBusy(true);
    setActionBanner(null);
    try {
      const asOfIso = asOfDate ? `${asOfDate}T00:00:00Z` : undefined;
      const res = await inventoryIntelligenceApi.refreshAgingSnapshot(facilityId, {
        clientId,
        asOfDateUtc: asOfIso,
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(
        `Aging snapshot refreshed for ${res.facilityLocalDate} (${res.facilityTimezone}): ${res.snapshotsCreated} snapshot row(s) created` +
          (res.unpricedSkuCount > 0 ? `, ${res.unpricedSkuCount} unpriced SKU(s) marked CostUnavailable.` : '.'),
      );
      setLocalRefresh((n) => n + 1);
    } catch (err: unknown) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(err instanceof Error ? `Snapshot refresh failed: ${err.message}` : 'Snapshot refresh failed.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setActionBusy(false);
    }
  };

  const handleSavePolicy = async (e: React.FormEvent) => {
    e.preventDefault();
    const scopeAtStart = activeScopeRef.current;
    const normalizedCurrency = polCurrency.trim().toUpperCase();
    if (!/^[A-Z]{3}$/.test(normalizedCurrency)) {
      setActionBanner('Currency configuration required: enter a valid 3-letter ISO 4217 currency code (e.g. NPR, USD, EUR).');
      return;
    }

    setActionBusy(true);
    setActionBanner(null);
    try {
      const saved = await inventoryIntelligenceApi.upsertAgingPolicy({
        id: policy?.facilityId === facilityId && (policy?.clientId ?? null) === (clientId ?? null) ? policy.id : null,
        facilityId,
        clientId,
        name: polName.trim() || 'Facility Aging Policy',
        slowMovingThresholdDays: Number(slowDays),
        dormantThresholdDays: Number(dormantDays),
        deadStockThresholdDays: Number(deadDays),
        nearExpiryThresholdDays: Number(nearExpDays),
        criticalExpiryThresholdDays: Math.min(30, Number(nearExpDays)),
        currency: normalizedCurrency,
        isActive: true,
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setPolicy(saved);
      setShowPolicyForm(false);
      setActionBanner(`Saved aging policy "${saved.name}" (${saved.currency}, Slow: ${saved.slowMovingThresholdDays}d, Dead: ${saved.deadStockThresholdDays}d).`);
    } catch (err: unknown) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(err instanceof Error ? `Policy save failed: ${err.message}` : 'Failed to save aging policy.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setActionBusy(false);
    }
  };

  const handleInspectLots = async (itemId: string, sku: string) => {
    const scopeAtStart = activeScopeRef.current;
    const seq = ++lotSeq.current;
    const asOfIso = asOfDate ? `${asOfDate}T00:00:00Z` : undefined;
    try {
      const lots = await inventoryIntelligenceApi.getLotAgingBreakdown(facilityId, itemId, clientId, asOfIso);
      if (activeScopeRef.current !== scopeAtStart || seq !== lotSeq.current) return;
      setSelectedLots({ sku, lots });
    } catch {
      if (activeScopeRef.current !== scopeAtStart || seq !== lotSeq.current) return;
      setSelectedLots({ sku, lots: [] });
    }
  };

  if (loading && !summary) return <AnalyticsLoadingState label="Loading Inventory Aging & Dead Stock…" />;
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRefresh((n) => n + 1)} />;

  const bucketBars = (summary?.agingBuckets ?? []).map((b) => ({
    id: b.bucket,
    label: b.bucketName,
    value: b.totalUnits,
    displayValue: `${formatNumber(b.totalUnits)} units (${b.skuCount} SKUs)`,
    percent: summary && summary.totalUnitsOnHand > 0 ? (b.totalUnits / summary.totalUnitsOnHand) * 100 : 0,
    color: b.bucket.includes('Dead') ? '#dc2626' : b.bucket.includes('Dormant') || b.bucket.includes('Slow') ? '#d97706' : '#0284c7',
  }));

  const holdingBars = (summary?.holdingStatusBreakdown ?? [])
    .filter((h) => h.totalUnits > 0)
    .map((h) => ({
      id: h.holdingStatus,
      label: h.holdingStatus,
      value: h.totalUnits,
      displayValue: `${formatNumber(h.totalUnits)} units (${h.percentageOfTotalUnits.toFixed(1)}%)`,
      percent: h.percentageOfTotalUnits,
      color: h.holdingStatus === 'Available' ? '#16a34a' : h.holdingStatus === 'Quarantined' || h.holdingStatus === 'Damaged' ? '#dc2626' : '#155eef',
    }));

  return (
    <div className="analytics-page" data-testid="tab-panel-aging">
      <div className="analytics-header-row">
        <FreshnessBadge
          calculatedAtUtc={summary?.lastCalculatedAtUtc}
          isStale={summary?.isStale}
          facilityTimezone={summary?.facilityTimezone}
          facilityLocalDate={summary?.facilityLocalDate}
          countryCode={countryCode}
        />

        {canManageAging && (
          <div className="analytics-filter-actions">
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setShowPolicyForm((v) => !v)}
              data-testid="aging-toggle-policy-btn"
            >
              {showPolicyForm ? 'Close Policy Form' : 'Configure Aging Policy'}
            </button>
            <button
              type="button"
              className="btn btn-primary"
              onClick={handleRefreshSnapshot}
              disabled={actionBusy}
              data-testid="aging-refresh-snapshot-btn"
            >
              {actionBusy ? 'Recalculating…' : 'Recalculate Aging Snapshot'}
            </button>
          </div>
        )}
      </div>

      {actionBanner && (
        <div className="analytics-notice info" role="status" data-testid="aging-action-banner">
          <span>{actionBanner}</span>
        </div>
      )}

      {showPolicyForm && canManageAging && (
        <form className="analytics-panel" onSubmit={handleSavePolicy} data-testid="aging-policy-form">
          <h3>Configure Effective Inventory Aging Policy</h3>
          <div className="analytics-form-grid">
            <div className="analytics-form-field">
              <label htmlFor="ag-pol-name">Policy Name</label>
              <input id="ag-pol-name" value={polName} onChange={(e) => setPolName(e.target.value)} required />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="ag-pol-currency">Reporting Currency (ISO 4217)</label>
              <input
                id="ag-pol-currency"
                data-testid="ag-pol-currency"
                value={polCurrency}
                onChange={(e) => setPolCurrency(e.target.value.toUpperCase())}
                placeholder="e.g. NPR, USD, EUR"
                maxLength={3}
                required
              />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="ag-pol-slow">Slow-Moving (Days)</label>
              <input id="ag-pol-slow" type="number" min={15} value={slowDays} onChange={(e) => setSlowDays(Number(e.target.value))} required />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="ag-pol-dormant">Dormant (Days)</label>
              <input id="ag-pol-dormant" type="number" min={30} value={dormantDays} onChange={(e) => setDormantDays(Number(e.target.value))} required />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="ag-pol-dead">Dead Stock (Days)</label>
              <input id="ag-pol-dead" type="number" min={60} value={deadDays} onChange={(e) => setDeadDays(Number(e.target.value))} required />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="ag-pol-exp">Near-Expiry (Days)</label>
              <input id="ag-pol-exp" type="number" min={7} value={nearExpDays} onChange={(e) => setNearExpDays(Number(e.target.value))} required />
            </div>
          </div>
          {!polCurrency.trim() && (
            <div className="analytics-notice warning" data-testid="aging-currency-required-notice">
              <span>No default currency is configured on the facility or client; specify an authoritative ISO currency code before saving.</span>
            </div>
          )}
          <div className="analytics-filter-actions">
            <button type="submit" className="btn btn-primary" disabled={actionBusy}>
              Save Aging Policy
            </button>
          </div>
        </form>
      )}

      {!summary || summary.totalActiveSkus === 0 ? (
        <AnalyticsEmptyState
          title="No Aging Snapshot Found for Selected Date"
          description="No daily inventory aging snapshot exists for this facility, client, and date."
          action={
            canManageAging ? (
              <button type="button" className="btn btn-primary" onClick={handleRefreshSnapshot} disabled={actionBusy}>
                Recalculate Aging Snapshot
              </button>
            ) : undefined
          }
        />
      ) : (
        <>
          <div className="analytics-kpi-grid">
            <AnalyticsKpiCard
              title="Snapshot Units / SKUs"
              value={formatNumber(summary.totalUnitsOnHand)}
              unit="units"
              subtitle={`${formatNumber(summary.totalActiveSkus)} active SKUs • ${summary.totalOccupiedCbm.toFixed(2)} CBM`}
              tone="info"
              testId="kpi-aging-units"
            />
            <AnalyticsKpiCard
              title="Dead Stock"
              value={formatNumber(summary.deadStockSkuCount)}
              unit="SKUs"
              subtitle={`${formatNumber(summary.deadStockUnitsCount)} units • Ratio: ${summary.isMixedCurrency ? 'See partitions' : `${summary.deadStockRatioPercent.toFixed(1)}%`}`}
              tone={summary.deadStockSkuCount > 0 ? 'danger' : 'success'}
              testId="kpi-aging-dead"
            />
            <AnalyticsKpiCard
              title="Slow-Moving Stock"
              value={formatNumber(summary.slowMovingSkuCount)}
              unit="SKUs"
              subtitle={policy ? `Policy threshold: ≥ ${policy.slowMovingThresholdDays}d` : 'Effective policy threshold'}
              tone={summary.slowMovingSkuCount > 0 ? 'warning' : 'default'}
              testId="kpi-aging-slow"
            />
            <AnalyticsKpiCard
              title="Expiry Exposure"
              value={`${summary.expiredLotCount} Expired / ${summary.nearExpiryLotCount} Near`}
              subtitle={policy ? `Near-expiry window: ≤ ${policy.nearExpiryThresholdDays}d` : 'Lot-level expiry monitoring'}
              tone={summary.expiredLotCount > 0 ? 'danger' : summary.nearExpiryLotCount > 0 ? 'warning' : 'success'}
              testId="kpi-aging-expiry"
            />
          </div>

          <CurrencyPartitionCard
            title="Inventory Aging Valuation by Currency"
            partitions={summary.currencyPartitions ?? []}
            isMixedCurrency={summary.isMixedCurrency}
            valuationStatus={summary.valuationStatus}
            costUnavailableSkuCount={summary.costUnavailableSkuCount}
            countryCode={countryCode}
          />

          <div className="analytics-grid-2">
            <HorizontalBarChart title="Policy-Based Aging Buckets" items={bucketBars} />
            <HorizontalBarChart title="Stock Holding Status Breakdown" items={holdingBars} emptyMessage="No holding status records." />
          </div>

          {deadStock && deadStock.items.length > 0 && (
            <div className="analytics-panel" data-testid="dead-stock-table-panel">
              <div className="analytics-panel-header">
                <h3>Dead Stock Analysis ({deadStock.totalDeadStockSkus} SKUs)</h3>
              </div>
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Inventory Aging data table">
                <table className="analytics-table">
                  <thead>
                    <tr>
                      <th>SKU</th>
                      <th>Primary Location</th>
                      <th>Qty</th>
                      <th>Receipt Age</th>
                      <th>Value</th>
                      <th>Lots</th>
                    </tr>
                  </thead>
                  <tbody>
                    {deadStock.items.slice(0, 25).map((item) => (
                      <tr key={`${item.itemId}-${item.primaryLocationCode}`} className="clickable" onClick={() => void handleInspectLots(item.itemId, item.sku)}>
                        <td><strong>{item.sku}</strong></td>
                        <td>{item.primaryLocationCode}</td>
                        <td>{formatNumber(item.quantityOnHand)}</td>
                        <td>{item.receiptAgeDays}d</td>
                        <td>
                          {item.totalValue > 0 && item.currency
                            ? formatCurrency(item.totalValue, item.currency, { countryCode: countryCode ?? undefined })
                            : 'Cost Unavailable'}
                        </td>
                        <td>{item.lotCount}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {records.length > 0 && (
            <div className="analytics-panel" data-testid="aging-records-table-panel">
              <div className="analytics-panel-header">
                <h3>Aging Snapshot Records (Click any SKU for Lot Drill-Down)</h3>
              </div>
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Inventory Aging data table 2">
                <table className="analytics-table">
                  <thead>
                    <tr>
                      <th>SKU</th>
                      <th>Location</th>
                      <th>Bucket</th>
                      <th>Status</th>
                      <th>Qty</th>
                      <th>Receipt Age</th>
                      <th>Valuation</th>
                    </tr>
                  </thead>
                  <tbody>
                    {records.slice(0, 30).map((r) => (
                      <tr key={r.id} className="clickable" onClick={() => void handleInspectLots(r.itemId, r.sku)}>
                        <td><strong>{r.sku}</strong></td>
                        <td>{r.locationCode}</td>
                        <td>{r.agingBucket}</td>
                        <td>{r.holdingStatus}</td>
                        <td>{formatNumber(r.quantityOnHand)}</td>
                        <td>{r.receiptAgeDays}d</td>
                        <td>
                          {r.unitCost > 0 && r.currency
                            ? formatCurrency(r.totalInventoryValue, r.currency, { countryCode: countryCode ?? undefined })
                            : 'Cost Unavailable'}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {selectedLots && (
            <div className="analytics-panel" data-testid="lot-aging-drilldown">
              <div className="analytics-panel-header">
                <h3>Lot-Level Aging Breakdown: {selectedLots.sku}</h3>
                <button type="button" className="spatial-chip" onClick={() => setSelectedLots(null)}>
                  Close
                </button>
              </div>
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Inventory Aging data table 3">
                <table className="analytics-table">
                  <thead>
                    <tr>
                      <th>Lot #</th>
                      <th>Location</th>
                      <th>Status</th>
                      <th>Avail / Alloc / Quar</th>
                      <th>Receipt Age</th>
                      <th>Days to Expiry</th>
                    </tr>
                  </thead>
                  <tbody>
                    {selectedLots.lots.map((l, idx) => (
                      <tr key={`${l.lotId ?? 'nolot'}-${idx}`}>
                        <td>{l.lotNumber || 'Unlotted'}</td>
                        <td>{l.locationCode}</td>
                        <td>{l.holdingStatus}</td>
                        <td>{l.qtyAvailable} / {l.qtyAllocated} / {l.qtyQuarantined}</td>
                        <td>{l.receiptAgeDays}d</td>
                        <td>{l.daysUntilExpiry !== null ? `${l.daysUntilExpiry}d` : 'Non-expiring'}</td>
                      </tr>
                    ))}
                    {selectedLots.lots.length === 0 && (
                      <tr>
                        <td colSpan={6} style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
                          No lot-level records found for this SKU on {asOfDate}.
                        </td>
                      </tr>
                    )}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </>
      )}

      <AnalyticsMethodologyNotice
        methodology="Aging buckets and dead-stock classifications are governed strictly by the active configured InventoryAgingPolicy per client and authoritative StockOnHand/InventoryLot records without fabricated unit costs. Daily snapshots are keyed canonically by UTC date (SnapshotDateUtc), while facility-local reporting dates are shown separately; snapshot refreshes apply strictly to the current UTC snapshot date to preserve historical snapshots."
        provenance={
          policy
            ? `Active Policy: ${policy.name} (${policy.currency}, Slow ≥ ${policy.slowMovingThresholdDays}d, Dormant ≥ ${policy.dormantThresholdDays}d, Dead ≥ ${policy.deadStockThresholdDays}d, Near-Expiry ≤ ${policy.nearExpiryThresholdDays}d)`
            : 'Default Facility Aging Policy'
        }
      />
    </div>
  );
};
