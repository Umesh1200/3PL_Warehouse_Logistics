import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { billingApi, taxMastersApi } from '../../services/billingApi';
import {
  BillableActivityDto,
  BillingPeriodDto,
  BillingRunResult,
  LegalEntityDto,
  PeriodSpendReconciliationResult,
  RatingBatchResultDto,
  StorageBillingRunResultDto,
  TaxJurisdictionDto,
} from '../../types/billing';
import { formatBillingApiError, formatNullableMoney, formatUtcDate, isAbortError, normalizeEnumLabel } from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge, ConfirmActionModal, useScopeGuard, useSingleFlight } from './BillingShared';
import { Modal } from '../common/Modal';

interface BillingPeriodsAndRunsPanelProps {
  clientId: string | null;
  facilityId: string | null;
  scopeGeneration: number;
  onBillingCommitted?: () => void;
}

export const BillingPeriodsAndRunsPanel: React.FC<BillingPeriodsAndRunsPanelProps> = ({
  clientId,
  facilityId,
  scopeGeneration,
  onBillingCommitted,
}) => {
  const { isStaff, isSuperAdmin, hasPermission } = useAuth();
  const canExecuteBilling = isStaff && hasPermission('billing:generate-invoices');
  const { isBusy, ambiguousLock, run, clearAmbiguousOnAuthoritativeRefresh } = useSingleFlight(scopeGeneration, clientId, facilityId, 'periods-runs');
  const { capture, isCurrent } = useScopeGuard(scopeGeneration, clientId, facilityId);

  const resolvePaymentTerms = (): number => {
    const raw = runParams.paymentTermsDays.trim();
    if (raw === '') return 30;
    const parsed = Number(raw);
    return Number.isFinite(parsed) && parsed >= 0 ? parsed : 30;
  };

  const [periods, setPeriods] = useState<BillingPeriodDto[]>([]);
  const [selectedPeriodId, setSelectedPeriodId] = useState<string>('');
  const [activities, setActivities] = useState<BillableActivityDto[]>([]);
  const [showUnratedOnly, setShowUnratedOnly] = useState(false);

  const [legalEntities, setLegalEntities] = useState<LegalEntityDto[]>([]);
  const [jurisdictions, setJurisdictions] = useState<TaxJurisdictionDto[]>([]);

  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Create Period Modal
  const [createPeriodOpen, setCreatePeriodOpen] = useState(false);
  const [periodForm, setPeriodForm] = useState({
    periodCode: '',
    name: '',
    startDateUtc: new Date().toISOString().slice(0, 10),
    endDateUtc: new Date(Date.now() + 29 * 86400000).toISOString().slice(0, 10),
    frequency: 3,
    notes: '',
  });

  // Storage snapshot rating
  const [snapshotIdInput, setSnapshotIdInput] = useState('');
  const [storageResult, setStorageResult] = useState<StorageBillingRunResultDto | null>(null);
  const [batchResult, setBatchResult] = useState<RatingBatchResultDto | null>(null);
  const [reconcileResult, setReconcileResult] = useState<PeriodSpendReconciliationResult | null>(null);

  // Billing Run Preview vs Committed
  const [runParams, setRunParams] = useState({
    consolidateByFacility: false,
    paymentTermsDays: '30',
    legalEntityId: '',
    taxJurisdictionId: '',
  });
  const [previewResult, setPreviewResult] = useState<BillingRunResult | null>(null);
  const [previewParamsFingerprint, setPreviewParamsFingerprint] = useState<string>('');
  const [committedResult, setCommittedResult] = useState<BillingRunResult | null>(null);
  const [confirmCommitOpen, setConfirmCommitOpen] = useState(false);

  const currentFingerprint = JSON.stringify({
    clientId,
    facilityId,
    selectedPeriodId,
    ...runParams,
  });
  const isPreviewStale = Boolean(previewResult && previewParamsFingerprint !== currentFingerprint);

  // Clear stale scope state on scope change
  useEffect(() => {
    setPeriods([]);
    setSelectedPeriodId('');
    setActivities([]);
    setPreviewResult(null);
    setPreviewParamsFingerprint('');
    setCommittedResult(null);
    setBatchResult(null);
    setStorageResult(null);
    setReconcileResult(null);
    setConfirmCommitOpen(false);
    setError(null);
    setSuccess(null);
  }, [scopeGeneration, clientId, facilityId]);

  // Invalidate preview whenever run parameters or period change
  useEffect(() => {
    if (previewResult && previewParamsFingerprint !== currentFingerprint) {
      setPreviewResult(null);
    }
  }, [currentFingerprint, previewResult, previewParamsFingerprint]);

  const loadPeriodsAndMasters = useCallback(
    async (signal?: AbortSignal) => {
      if (!clientId) return false;
      const snap = capture();
      setLoading(true);
      setError(null);
      try {
        const [pList, leList, jList] = await Promise.all([
          billingApi.listPeriods({ clientId }, signal),
          isStaff ? taxMastersApi.listLegalEntities({ isActive: true }, signal).catch(() => []) : Promise.resolve([]),
          isStaff ? taxMastersApi.listTaxJurisdictions({ isActive: true }, signal).catch(() => []) : Promise.resolve([]),
        ]);
        if (!isCurrent(snap)) return false;
        const scopedPeriods = pList.filter((p) => p.clientId === clientId);
        setPeriods(scopedPeriods);
        setLegalEntities(leList);
        setJurisdictions(jList);
        if (scopedPeriods.length > 0 && !scopedPeriods.some((p) => p.id === selectedPeriodId)) {
          setSelectedPeriodId(scopedPeriods[0].id);
        }
        return true;
      } catch (err) {
        if (isCurrent(snap) && !isAbortError(err)) setError(formatBillingApiError(err));
        return false;
      } finally {
        if (isCurrent(snap)) setLoading(false);
      }
    },
    [clientId, isStaff, selectedPeriodId, capture, isCurrent],
  );

  const loadActivities = useCallback(
    async (signal?: AbortSignal) => {
      if (!clientId) return false;
      const snap = capture();
      try {
        const list = showUnratedOnly
          ? await billingApi.listUnratedActivities({ clientId, periodId: selectedPeriodId || null }, signal)
          : await billingApi.listActivities({ clientId, facilityId, periodId: selectedPeriodId || null }, signal);
        if (!isCurrent(snap)) return false;
        setActivities(list.filter((a) => a.clientId === clientId));
        return true;
      } catch (err) {
        if (isCurrent(snap) && !isAbortError(err)) setError(formatBillingApiError(err));
        return false;
      }
    },
    [clientId, facilityId, selectedPeriodId, showUnratedOnly, capture, isCurrent],
  );

  const handleAuthoritativeRefresh = async () => {
    const [pOk, aOk] = await Promise.all([loadPeriodsAndMasters(), loadActivities()]);
    if (pOk && aOk) {
      clearAmbiguousOnAuthoritativeRefresh();
    }
  };

  useEffect(() => {
    const ac = new AbortController();
    void loadPeriodsAndMasters(ac.signal);
    return () => ac.abort();
  }, [clientId, facilityId]);

  useEffect(() => {
    const ac = new AbortController();
    void loadActivities(ac.signal);
    return () => ac.abort();
  }, [loadActivities]);

  if (!clientId) {
    return (
      <div className="billing-card">
        <div className="billing-empty">Select a Client above to view Billing Periods, Activities, and Billing Runs.</div>
      </div>
    );
  }

  const selectedPeriod = periods.find((p) => p.id === selectedPeriodId) ?? null;
  const selectedPeriodStatus = selectedPeriod ? normalizeEnumLabel(selectedPeriod.status) : '';
  const isClientWidePeriodForScopedStaff = Boolean(
    selectedPeriod && !selectedPeriod.facilityId && isStaff && !isSuperAdmin,
  );

  return (
    <div className="billing-panel">
      <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
      <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />
      {ambiguousLock && (
        <div className="billing-alert billing-alert-warning" role="alert">
          <span>
            An ambiguous billing run outcome occurred. Refresh authoritative period and activity state before retrying committed execution.
          </span>
          <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void handleAuthoritativeRefresh()}>
            Refresh Authoritative State
          </button>
        </div>
      )}

      {/* Billing Periods */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h2 className="billing-card-title">Billing Periods</h2>
            <p className="billing-card-subtitle">Manage Open, Locked, Closed, and Invoiced commercial periods.</p>
          </div>
          <div className="billing-actions-row">
            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadPeriodsAndMasters()} disabled={loading}>
              Refresh
            </button>
            {canExecuteBilling && (
              <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => setCreatePeriodOpen(true)}>
                New Billing Period
              </button>
            )}
          </div>
        </div>

        {periods.length === 0 ? (
          <div className="billing-empty">{loading ? 'Loading billing periods...' : 'No billing periods found.'}</div>
        ) : (
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Billing periods table">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Code</th>
                  <th>Name</th>
                  <th>Window (UTC)</th>
                  <th>Activities</th>
                  <th>Status</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {periods.map((p) => {
                  const st = normalizeEnumLabel(p.status);
                  const isSelected = p.id === selectedPeriodId;
                  return (
                    <tr key={p.id} className={isSelected ? 'billing-row-selected' : undefined}>
                      <td><code>{p.periodCode}</code></td>
                      <td>{p.name}</td>
                      <td>{formatUtcDate(p.startDateUtc)} &rarr; {formatUtcDate(p.endDateUtc)}</td>
                      <td className="billing-num">{p.activityCount}</td>
                      <td><BillingStatusBadge status={p.status} /></td>
                      <td>
                        <div className="billing-actions-row">
                          <button type="button" className="btn btn-outline billing-btn-sm" onClick={() => setSelectedPeriodId(p.id)}>
                            {isSelected ? 'Selected' : 'Select'}
                          </button>
                          {canExecuteBilling && st === 'Open' && (
                            <button
                              type="button"
                              className="btn btn-secondary billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => billingApi.lockPeriod(p.id),
                                  () => {
                                    setSuccess(`Period ${p.periodCode} locked.`);
                                    void loadPeriodsAndMasters();
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              Lock
                            </button>
                          )}
                          {canExecuteBilling && st === 'Locked' && (
                            <>
                              <button
                                type="button"
                                className="btn btn-secondary billing-btn-sm"
                                disabled={isBusy}
                                onClick={() =>
                                  void run(
                                    () => billingApi.reopenPeriod(p.id),
                                    () => {
                                      setSuccess(`Period ${p.periodCode} reopened.`);
                                      void loadPeriodsAndMasters();
                                    },
                                    (err) => setError(formatBillingApiError(err)),
                                  )
                                }
                              >
                                Reopen
                              </button>
                              <button
                                type="button"
                                className="btn btn-secondary billing-btn-sm"
                                disabled={isBusy}
                                onClick={() =>
                                  void run(
                                    () => billingApi.closePeriod(p.id),
                                    () => {
                                      setSuccess(`Period ${p.periodCode} closed.`);
                                      void loadPeriodsAndMasters();
                                    },
                                    (err) => setError(formatBillingApiError(err)),
                                  )
                                }
                              >
                                Close
                              </button>
                            </>
                          )}
                          {canExecuteBilling && (st === 'Open' || st === 'Locked') && (
                            <button
                              type="button"
                              className="btn btn-outline billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => billingApi.reconcileSpend(p.id, { clientId, facilityId }),
                                  (res) => {
                                    setReconcileResult(res);
                                    setSuccess(res.summaryMessage);
                                    void loadActivities();
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              Reconcile Min Spend
                            </button>
                          )}
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}

        {reconcileResult && (
          <div className="billing-alert billing-alert-info" style={{ marginTop: 12 }}>
            <span>
              <strong>Minimum Spend Reconciliation:</strong> {reconcileResult.summaryMessage} (Actual: {formatNullableMoney(reconcileResult.actualPeriodSpend, reconcileResult.currency)}, Contractual Min: {formatNullableMoney(reconcileResult.contractualMinimumSpend, reconcileResult.currency)}, Shortfall: {formatNullableMoney(reconcileResult.shortfallAmount, reconcileResult.currency)})
            </span>
          </div>
        )}
      </div>

      {/* Billable Activities & Rating */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h3 className="billing-card-title">Billable Activities &amp; Rating</h3>
            <p className="billing-card-subtitle">
              {selectedPeriod ? `Period: ${selectedPeriod.periodCode}` : 'All periods in scope'}
            </p>
          </div>
          <div className="billing-actions-row">
            <label className="checkbox-label">
              <input type="checkbox" className="form-checkbox" checked={showUnratedOnly} onChange={(e) => setShowUnratedOnly(e.target.checked)} />
              Unrated only
            </label>
            {canExecuteBilling && (
              <button
                type="button"
                className="btn btn-primary billing-btn-sm"
                disabled={isBusy}
                onClick={() =>
                  void run(
                    () => billingApi.rateBatch({ clientId, facilityId, billingPeriodId: selectedPeriodId || null }),
                    (res) => {
                      setBatchResult(res);
                      setSuccess(`Batch rating finished: ${res.successfullyRatedCount} rated, ${res.missingRateCount} missing rate.`);
                      void loadActivities();
                    },
                    (err) => setError(formatBillingApiError(err)),
                  )
                }
              >
                Rate Batch
              </button>
            )}
          </div>
        </div>

        {canExecuteBilling && (
          <div className="billing-toolbar">
            <div className="form-field-group" style={{ minWidth: 260 }}>
              <label className="field-label" htmlFor="storage-snap-id">Storage Snapshot ID (Optional)</label>
              <input id="storage-snap-id" className="form-input" placeholder="UUID of finalized storage snapshot" value={snapshotIdInput} onChange={(e) => setSnapshotIdInput(e.target.value)} />
            </div>
            <button
              type="button"
              className="btn btn-secondary billing-btn-sm"
              disabled={isBusy || !snapshotIdInput.trim()}
              onClick={() =>
                void run(
                  () => billingApi.rateStorageSnapshot(snapshotIdInput.trim()),
                  (res) => {
                    setStorageResult(res);
                    setSuccess(`Storage snapshot rated: ${formatNullableMoney(res.totalStorageAmount, res.currency)}.`);
                    void loadActivities();
                  },
                  (err) => setError(formatBillingApiError(err)),
                )
              }
            >
              Rate Storage Snapshot
            </button>
          </div>
        )}

        {batchResult && (
          <div className="billing-alert billing-alert-info" style={{ marginBottom: 12 }}>
            <span>
              Batch Rating: Found {batchResult.totalActivitiesFound}, Rated {batchResult.successfullyRatedCount}, Skipped {batchResult.skippedCount}, Missing Rate {batchResult.missingRateCount}.
            </span>
          </div>
        )}
        {storageResult && (
          <div className="billing-alert billing-alert-info" style={{ marginBottom: 12 }}>
            <span>
              Storage Rated: {storageResult.totalBillablePalletDays} pallet-days, {storageResult.totalBillableCartonDays} carton-days, Total {formatNullableMoney(storageResult.totalStorageAmount, storageResult.currency)}.
            </span>
          </div>
        )}

        {activities.length === 0 ? (
          <div className="billing-empty">No billable activities found for current filters.</div>
        ) : (
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Billable activities table">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Occurred</th>
                  <th>Activity</th>
                  <th>Reference</th>
                  <th>Qty</th>
                  <th>Rate</th>
                  <th>Total</th>
                  <th>Status</th>
                  {canExecuteBilling && <th>Actions</th>}
                </tr>
              </thead>
              <tbody>
                {activities.map((a) => {
                  const st = normalizeEnumLabel(a.status);
                  return (
                    <tr key={a.id}>
                      <td>{formatUtcDate(a.occurredAtUtc)}</td>
                      <td>{String(a.activityType)}</td>
                      <td><code>{a.sourceReference}</code></td>
                      <td className="billing-num">{a.quantity} {a.unitOfMeasure}</td>
                      <td className="billing-num">{a.unitPrice != null ? formatNullableMoney(a.unitPrice, a.currency) : '—'}</td>
                      <td className="billing-num">{a.totalAmount != null ? formatNullableMoney(a.totalAmount, a.currency) : '—'}</td>
                      <td><BillingStatusBadge status={a.status} /></td>
                      {canExecuteBilling && (
                        <td>
                          {st === 'PendingRating' && (
                            <button
                              type="button"
                              className="btn btn-primary billing-btn-sm"
                              disabled={isBusy}
                              onClick={() =>
                                void run(
                                  () => billingApi.rateActivity(a.id),
                                  () => {
                                    setSuccess(`Activity ${a.sourceReference} rated.`);
                                    void loadActivities();
                                  },
                                  (err) => setError(formatBillingApiError(err)),
                                )
                              }
                            >
                              Rate
                            </button>
                          )}
                        </td>
                      )}
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* Billing Run Preview vs Committed Execution */}
      {canExecuteBilling && selectedPeriod && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h3 className="billing-card-title">Billing Run Execution — {selectedPeriod.periodCode}</h3>
              <p className="billing-card-subtitle">
                Preview performs a dry-run calculation without allocating fiscal sequences or sealing the period. Committed execution is irreversible.
              </p>
            </div>
          </div>

          {isClientWidePeriodForScopedStaff && (
            <div className="billing-alert billing-alert-warning" style={{ marginBottom: 12 }}>
              <span>
                This period is client-wide (no facility scope). Facility-scoped Staff cannot execute committed billing runs on client-wide periods; platform-wide administration is required.
              </span>
            </div>
          )}

          <div className="billing-grid-3" style={{ marginBottom: 12 }}>
            <div className="form-field-group">
              <label className="field-label" htmlFor="run-le">Issuing Legal Entity</label>
              <select id="run-le" className="form-select" value={runParams.legalEntityId} onChange={(e) => setRunParams({ ...runParams, legalEntityId: e.target.value })}>
                <option value="">Default from Facility / System</option>
                {legalEntities.map((le) => <option key={le.id} value={le.id}>{le.legalCode} — {le.legalName} ({le.countryCode})</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="run-jur">Tax Jurisdiction</label>
              <select id="run-jur" className="form-select" value={runParams.taxJurisdictionId} onChange={(e) => setRunParams({ ...runParams, taxJurisdictionId: e.target.value })}>
                <option value="">Auto-resolve</option>
                {jurisdictions.map((j) => <option key={j.id} value={j.id}>{j.jurisdictionCode} — {j.name}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="run-terms">Payment Terms (Days)</label>
              <input id="run-terms" type="number" min={0} className="form-input" value={runParams.paymentTermsDays} onChange={(e) => setRunParams({ ...runParams, paymentTermsDays: e.target.value })} />
            </div>
          </div>

          <div className="billing-actions-row" style={{ marginBottom: 12 }}>
            <label className="checkbox-label">
              <input type="checkbox" className="form-checkbox" checked={runParams.consolidateByFacility} onChange={(e) => setRunParams({ ...runParams, consolidateByFacility: e.target.checked })} />
              Consolidate by Facility
            </label>
            <button
              type="button"
              className="btn btn-secondary"
              disabled={isBusy || selectedPeriodStatus === 'Closed' || selectedPeriodStatus === 'Invoiced'}
              onClick={() =>
                void run(
                  () =>
                    billingApi.previewRun({
                      clientId,
                      billingPeriodId: selectedPeriod.id,
                      facilityId,
                      consolidateByFacility: runParams.consolidateByFacility,
                      paymentTermsDays: resolvePaymentTerms(),
                      legalEntityId: runParams.legalEntityId || null,
                      taxJurisdictionId: runParams.taxJurisdictionId || null,
                    }),
                  (res) => {
                    setPreviewResult(res);
                    setPreviewParamsFingerprint(currentFingerprint);
                    setCommittedResult(null);
                  },
                  (err) => setError(formatBillingApiError(err)),
                )
              }
            >
              Preview Billing Run (Dry-Run)
            </button>
            <button
              type="button"
              className="btn btn-primary"
              disabled={isBusy || ambiguousLock || isClientWidePeriodForScopedStaff || selectedPeriodStatus === 'Closed' || selectedPeriodStatus === 'Invoiced'}
              onClick={() => setConfirmCommitOpen(true)}
            >
              Execute Committed Billing Run
            </button>
          </div>

          {isPreviewStale && (
            <BillingAlert tone="warning" message="Preview invalidated because scope or billing run parameters changed. Run Preview again." />
          )}

          {previewResult && !isPreviewStale && (
            <div className="billing-card billing-subcard-info">
              <div className="billing-card-header">
                <h4 className="billing-card-title">DRY-RUN PREVIEW (Not Committed)</h4>
                <BillingStatusBadge status="PendingRating" />
              </div>
              <p style={{ margin: '0 0 8px', fontSize: '0.875rem' }}>
                Draft Invoices: <strong>{previewResult.invoicesCreatedCount}</strong> &bull; Activities: <strong>{previewResult.totalActivitiesInvoicedCount}</strong>
              </p>
              {previewResult.invoiceSummaries.map((s) => (
                <div key={s.invoiceId} style={{ fontSize: '0.85rem', padding: '4px 0' }}>
                  <code>{s.invoiceNumber}</code> — Subtotal {formatNullableMoney(s.subtotalAmount, s.currency)}, Tax {formatNullableMoney(s.taxAmount, s.currency)}, Total <strong>{formatNullableMoney(s.totalAmount, s.currency)}</strong> ({s.linesCount} lines)
                </div>
              ))}
            </div>
          )}

          {committedResult && (
            <div className="billing-card billing-subcard-success">
              <div className="billing-card-header">
                <h4 className="billing-card-title">COMMITTED BILLING RUN COMPLETED</h4>
                <BillingStatusBadge status="Invoiced" />
              </div>
              <p style={{ margin: '0 0 8px', fontSize: '0.875rem' }}>
                Created Invoices: <strong>{committedResult.invoicesCreatedCount}</strong> &bull; Invoiced Activities: <strong>{committedResult.totalActivitiesInvoicedCount}</strong>
              </p>
              {committedResult.invoiceSummaries.map((s) => (
                <div key={s.invoiceId} style={{ fontSize: '0.85rem', padding: '4px 0' }}>
                  <code>{s.invoiceNumber}</code> — Total <strong>{formatNullableMoney(s.totalAmount, s.currency)}</strong>
                </div>
              ))}
            </div>
          )}
        </div>
      )}

      {/* Create Period Modal */}
      <Modal isOpen={createPeriodOpen} onClose={() => setCreatePeriodOpen(false)} title="Create Billing Period">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            void run(
              () =>
                billingApi.createPeriod({
                  clientId,
                  facilityId,
                  periodCode: periodForm.periodCode.trim(),
                  name: periodForm.name.trim(),
                  startDateUtc: `${periodForm.startDateUtc}T00:00:00Z`,
                  endDateUtc: `${periodForm.endDateUtc}T23:59:59Z`,
                  frequency: Number(periodForm.frequency),
                  notes: periodForm.notes.trim() || null,
                }),
              (created) => {
                setCreatePeriodOpen(false);
                setSelectedPeriodId(created.id);
                setSuccess(`Billing period ${created.periodCode} created.`);
                void loadPeriodsAndMasters();
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="bp-code">Period Code *</label>
              <input id="bp-code" className="form-input" value={periodForm.periodCode} onChange={(e) => setPeriodForm({ ...periodForm, periodCode: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="bp-name">Name *</label>
              <input id="bp-name" className="form-input" value={periodForm.name} onChange={(e) => setPeriodForm({ ...periodForm, name: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="bp-start">Start Date (UTC) *</label>
              <input id="bp-start" type="date" className="form-input" value={periodForm.startDateUtc} onChange={(e) => setPeriodForm({ ...periodForm, startDateUtc: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="bp-end">End Date (UTC) *</label>
              <input id="bp-end" type="date" className="form-input" value={periodForm.endDateUtc} onChange={(e) => setPeriodForm({ ...periodForm, endDateUtc: e.target.value })} required />
            </div>
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setCreatePeriodOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Create Period</button>
          </div>
        </form>
      </Modal>

      <ConfirmActionModal
        isOpen={confirmCommitOpen}
        title="Confirm Committed Billing Run"
        subtitle={selectedPeriod ? `Period: ${selectedPeriod.periodCode}` : undefined}
        description="Executing a committed billing run allocates fiscal invoice sequences, creates draft/invoiced records with locked financial snapshots, marks activities Invoiced, and seals the billing period. Proceed?"
        confirmLabel="Execute Committed Run"
        isBusy={isBusy}
        boundContextKey={currentFingerprint}
        onCancel={() => setConfirmCommitOpen(false)}
        onConfirm={(_reason, capturedKey) => {
          if (!selectedPeriod || capturedKey !== currentFingerprint) {
            setConfirmCommitOpen(false);
            setError('Scope or billing run parameters changed; confirmation rejected.');
            return;
          }
          void run(
            () =>
              billingApi.executeRun({
                clientId,
                billingPeriodId: selectedPeriod.id,
                facilityId,
                consolidateByFacility: runParams.consolidateByFacility,
                paymentTermsDays: resolvePaymentTerms(),
                legalEntityId: runParams.legalEntityId || null,
                taxJurisdictionId: runParams.taxJurisdictionId || null,
              }),
            (res) => {
              setConfirmCommitOpen(false);
              setCommittedResult(res);
              setPreviewResult(null);
              setSuccess(`Committed billing run created ${res.invoicesCreatedCount} invoice(s).`);
              void loadPeriodsAndMasters();
              void loadActivities();
              onBillingCommitted?.();
            },
            (err) => {
              setConfirmCommitOpen(false);
              setError(formatBillingApiError(err));
            },
            { blockIfAmbiguous: true, trackAmbiguity: true },
          );
        }}
      />
    </div>
  );
};
