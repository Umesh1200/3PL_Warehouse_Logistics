import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { cbmsApi } from '../../services/billingApi';
import { CbmsQueueEntryDto, CbmsReadinessEvaluationDto } from '../../types/billing';
import {
  formatBillingApiError,
  formatNullableMoney,
  formatUtcDateTime,
  isAbortError,
  normalizeEnumLabel,
} from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge, ConfirmActionModal, useScopeGuard, useSingleFlight } from './BillingShared';

interface CbmsQueuePanelProps {
  clientId: string | null;
  facilityId: string | null;
  scopeGeneration: number;
  initialInvoiceIdForReadiness?: string | null;
}

export const CbmsQueuePanel: React.FC<CbmsQueuePanelProps> = ({
  clientId,
  facilityId,
  scopeGeneration,
  initialInvoiceIdForReadiness,
}) => {
  const { isStaff, hasPermission } = useAuth();
  const canMutate = isStaff && hasPermission('billing:generate-invoices');
  const { isBusy, ambiguousLock, run, clearAmbiguousOnAuthoritativeRefresh } = useSingleFlight(scopeGeneration, clientId, facilityId, 'cbms-queue');
  const { capture, isCurrent } = useScopeGuard(scopeGeneration, clientId, facilityId);

  const PAGE_SIZE = 25;
  const [queue, setQueue] = useState<CbmsQueueEntryDto[]>([]);
  const [queuePage, setQueuePage] = useState(1);
  const [selectedEntry, setSelectedEntry] = useState<CbmsQueueEntryDto | null>(null);
  const [docTypeFilter, setDocTypeFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');

  // On-demand readiness evaluator
  const [evalDocType, setEvalDocType] = useState<'Invoice' | 'CreditNote'>('Invoice');
  const [evalDocId, setEvalDocId] = useState(initialInvoiceIdForReadiness ?? '');
  const [readiness, setReadiness] = useState<CbmsReadinessEvaluationDto | null>(null);

  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Lifecycle modal
  const [actionTarget, setActionTarget] = useState<{
    entry: CbmsQueueEntryDto;
    kind: 'ready' | 'hold' | 'cancel' | 'recover';
  } | null>(null);

  useEffect(() => {
    if (initialInvoiceIdForReadiness) {
      setEvalDocType('Invoice');
      setEvalDocId(initialInvoiceIdForReadiness);
    }
  }, [initialInvoiceIdForReadiness]);

  useEffect(() => {
    setQueue([]);
    setQueuePage(1);
    setSelectedEntry(null);
    setReadiness(null);
    setActionTarget(null);
    if (!initialInvoiceIdForReadiness) {
      setEvalDocId('');
    }
    setError(null);
    setSuccess(null);
  }, [scopeGeneration, clientId, facilityId, initialInvoiceIdForReadiness]);

  const loadQueue = useCallback(
    async (signal?: AbortSignal): Promise<boolean> => {
      if (!clientId) return false;
      const snap = capture();
      setLoading(true);
      setError(null);
      try {
        const list = await cbmsApi.listQueue(
          {
            clientId,
            facilityId,
            documentType: docTypeFilter || undefined,
            status: statusFilter || undefined,
            page: queuePage,
            pageSize: PAGE_SIZE,
          },
          signal,
        );
        if (!isCurrent(snap)) return false;
        setQueue(list.filter((e) => e.clientId === clientId));
        return true;
      } catch (err) {
        if (isCurrent(snap) && !isAbortError(err)) setError(formatBillingApiError(err));
        return false;
      } finally {
        if (isCurrent(snap)) setLoading(false);
      }
    },
    [clientId, facilityId, docTypeFilter, statusFilter, queuePage, capture, isCurrent],
  );

  useEffect(() => {
    const ac = new AbortController();
    void loadQueue(ac.signal);
    return () => ac.abort();
  }, [loadQueue]);

  const handleAuthoritativeRefresh = async () => {
    const ok = await loadQueue();
    if (ok) {
      clearAmbiguousOnAuthoritativeRefresh();
    }
  };

  const evaluateReadiness = (docId: string, type: 'Invoice' | 'CreditNote') => {
    if (!docId.trim()) return;
    setError(null);
    void run(
      () =>
        type === 'Invoice'
          ? cbmsApi.evaluateInvoiceReadiness(docId.trim())
          : cbmsApi.evaluateCreditNoteReadiness(docId.trim()),
      (res) => setReadiness(res),
      (err) => setError(formatBillingApiError(err)),
    );
  };

  if (!clientId) {
    return (
      <div className="billing-card">
        <div className="billing-empty">Select a Client above to view CBMS Readiness &amp; Statutory Queue entries.</div>
      </div>
    );
  }

  return (
    <div className="billing-panel">
      <BillingAlert
        tone="info"
        message="MDM-3.5 / MDM-3.6 Pre-Connector Boundary: ReadyForDispatch indicates internal statutory readiness awaiting the future MDM-5.2 external CBMS connector. No external IRD transmission or government acknowledgement occurs here."
      />
      <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
      <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />
      {ambiguousLock && (
        <div className="billing-alert billing-alert-warning" role="alert">
          <span>An ambiguous CBMS queue transition occurred. Refresh authoritative queue state before retrying.</span>
          <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void handleAuthoritativeRefresh()}>
            Refresh Authoritative State
          </button>
        </div>
      )}

      {/* Readiness Evaluator & Historical Reconciliation */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h2 className="billing-card-title">CBMS Statutory Readiness Evaluation &amp; Reconciliation</h2>
            <p className="billing-card-subtitle">Distinguishes historical financial snapshot requirements from current LegalEntity connector prerequisites.</p>
          </div>
        </div>
        <div className="billing-toolbar">
          <div className="form-field-group" style={{ maxWidth: 160 }}>
            <label className="field-label" htmlFor="cbms-eval-type">Document Type</label>
            <select id="cbms-eval-type" className="form-select" value={evalDocType} onChange={(e) => setEvalDocType(e.target.value as 'Invoice' | 'CreditNote')}>
              <option value="Invoice">Invoice</option>
              <option value="CreditNote">CreditNote</option>
            </select>
          </div>
          <div className="form-field-group" style={{ minWidth: 280 }}>
            <label className="field-label" htmlFor="cbms-eval-id">Document ID (UUID)</label>
            <input id="cbms-eval-id" className="form-input" placeholder="Paste Invoice or CreditNote UUID" value={evalDocId} onChange={(e) => setEvalDocId(e.target.value)} />
          </div>
          <button
            type="button"
            className="btn btn-primary billing-btn-sm"
            disabled={isBusy || !evalDocId.trim()}
            onClick={() => evaluateReadiness(evalDocId, evalDocType)}
          >
            Evaluate Readiness
          </button>
          {canMutate && (
            <button
              type="button"
              className="btn btn-outline billing-btn-sm"
              disabled={isBusy || ambiguousLock || !evalDocId.trim()}
              onClick={() =>
                void run(
                  () =>
                    evalDocType === 'Invoice'
                      ? cbmsApi.reconcileInvoice(evalDocId.trim())
                      : cbmsApi.reconcileCreditNote(evalDocId.trim()),
                  (res) => {
                    if (res && res.clientId !== clientId) {
                      setError('Reconciled document belongs to a different client scope.');
                      return;
                    }
                    setSuccess(
                      res
                        ? `Reconciled ${res.documentNumber} into queue status ${normalizeEnumLabel(res.status)}.`
                        : 'Document is non-mandated or legacy pre-MDM-3.2 (not queued).',
                    );
                    void loadQueue();
                  },
                  (err) => setError(formatBillingApiError(err)),
                  { blockIfAmbiguous: true, trackAmbiguity: true },
                )
              }
            >
              Reconcile Historical Document
            </button>
          )}
        </div>

        {readiness && (
          <div className="billing-card billing-subcard" style={{ marginTop: 8 }}>
            <div className="billing-card-header">
              <div>
                <strong>{String(readiness.documentType)}: <code>{readiness.documentNumber}</code></strong> &bull; CBMS Mandated: <strong>{readiness.isCbmsMandated ? 'Yes' : 'No'}</strong>
              </div>
              <BillingStatusBadge status={readiness.readinessStatus} />
            </div>
            <div className="billing-kpi-row" style={{ marginBottom: 10 }}>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Seller Country / PAN</div>
                <div className="billing-kpi-value" style={{ fontSize: '0.95rem' }}>{readiness.sellerCountryCode ?? '—'} / {readiness.sellerPan ?? '—'}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">IRO Software Permit</div>
                <div className="billing-kpi-value" style={{ fontSize: '0.95rem' }}>{readiness.iroSoftwarePermitRef ?? '—'}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Fiscal Year Label</div>
                <div className="billing-kpi-value" style={{ fontSize: '0.95rem' }}>{readiness.fiscalYearLabel ?? '—'}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Tax Breakdown</div>
                <div className="billing-kpi-value" style={{ fontSize: '0.95rem' }}>
                  {readiness.taxBreakdownStatus ?? (readiness.isTaxBreakdownResolved ? 'RESOLVED' : 'UNRESOLVED')}
                </div>
              </div>
            </div>

            {readiness.snapshotRequirementsMissing && readiness.snapshotRequirementsMissing.length > 0 && (
              <BillingAlert
                tone="error"
                message={`Financial Snapshot Requirements Missing: ${readiness.snapshotRequirementsMissing.join('; ')}`}
              />
            )}
            {readiness.connectorPrerequisitesMissing && readiness.connectorPrerequisitesMissing.length > 0 && (
              <div style={{ marginTop: 8 }}>
                <BillingAlert
                  tone="warning"
                  message={`Current Connector Prerequisites Missing: ${readiness.connectorPrerequisitesMissing.join('; ')}`}
                />
              </div>
            )}
          </div>
        )}
      </div>

      {/* Statutory Queue Table */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h3 className="billing-card-title">CBMS Statutory Queue</h3>
            <p className="billing-card-subtitle">Unresolved tax breakdowns are explicitly shown as Unresolved (never substituted with 0.00).</p>
          </div>
          <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadQueue()} disabled={loading}>
            Refresh
          </button>
        </div>

        <div className="billing-toolbar">
          <div className="form-field-group" style={{ maxWidth: 160 }}>
            <label className="field-label" htmlFor="cbms-doc-filter">Doc Type</label>
            <select id="cbms-doc-filter" className="form-select" value={docTypeFilter} onChange={(e) => { setDocTypeFilter(e.target.value); setQueuePage(1); }}>
              <option value="">All Types</option>
              <option value="Invoice">Invoice</option>
              <option value="CreditNote">CreditNote</option>
            </select>
          </div>
          <div className="form-field-group" style={{ maxWidth: 220 }}>
            <label className="field-label" htmlFor="cbms-st-filter">Queue Status</label>
            <select id="cbms-st-filter" className="form-select" value={statusFilter} onChange={(e) => { setStatusFilter(e.target.value); setQueuePage(1); }}>
              <option value="">All Statuses</option>
              <option value="QueuedPendingConnector">QueuedPendingConnector</option>
              <option value="ReadyForDispatch">ReadyForDispatch</option>
              <option value="OnHold">OnHold</option>
              <option value="Cancelled">Cancelled</option>
            </select>
          </div>
        </div>

        {queue.length === 0 ? (
          <div className="billing-empty">{loading ? 'Loading CBMS queue...' : 'No CBMS statutory queue entries found.'}</div>
        ) : (
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="CBMS statutory queue table">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Type</th>
                  <th>Document #</th>
                  <th>FY</th>
                  <th>Subtotal</th>
                  <th>Tax</th>
                  <th>Total</th>
                  <th>Tax Breakdown</th>
                  <th>Status</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {queue.map((e) => {
                  const st = normalizeEnumLabel(e.status);
                  return (
                    <tr key={e.id}>
                      <td>{String(e.documentType)}</td>
                      <td><code>{e.documentNumber}</code></td>
                      <td>{e.fiscalYearLabel}</td>
                      <td className="billing-num">{formatNullableMoney(e.subtotalAmount, e.currency, 'Unresolved')}</td>
                      <td className="billing-num">{formatNullableMoney(e.taxAmount, e.currency, 'Unresolved')}</td>
                      <td className="billing-num"><strong>{formatNullableMoney(e.totalAmount, e.currency)}</strong></td>
                      <td>
                        <BillingStatusBadge
                          status={e.isTaxBreakdownResolved ? 'TaxResolved' : 'TaxUnresolved'}
                          labelOverride={e.isTaxBreakdownResolved ? 'Tax Resolved' : 'Tax Unresolved'}
                        />{' '}
                        <span style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>{e.taxBreakdownStatus}</span>
                        {!e.isTaxBreakdownResolved && (
                          <div style={{ fontSize: '0.72rem', color: 'var(--status-warning-text)' }}>
                            Mark Ready blocked until tax breakdown is resolved
                          </div>
                        )}
                      </td>
                      <td><BillingStatusBadge status={e.status} /></td>
                      <td>
                        <div className="billing-actions-row">
                          <button
                            type="button"
                            className="btn btn-outline billing-btn-sm"
                            onClick={() =>
                              void run(
                                () => cbmsApi.getQueueEntryById(e.id),
                                (full) => {
                                  if (full.clientId === clientId) setSelectedEntry(full);
                                },
                                (err) => setError(formatBillingApiError(err)),
                              )
                            }
                          >
                            Detail
                          </button>
                          {canMutate && (st === 'QueuedPendingConnector' || st === 'OnHold') && (
                            <button
                              type="button"
                              className="btn btn-primary billing-btn-sm"
                              disabled={isBusy || ambiguousLock || e.isTaxBreakdownResolved !== true}
                              title={e.isTaxBreakdownResolved !== true ? 'Mark Ready blocked: tax breakdown is unresolved.' : undefined}
                              onClick={() => setActionTarget({ entry: e, kind: 'ready' })}
                            >
                              Mark Ready
                            </button>
                          )}
                          {canMutate && (st === 'QueuedPendingConnector' || st === 'ReadyForDispatch') && (
                            <button
                              type="button"
                              className="btn btn-secondary billing-btn-sm"
                              disabled={isBusy || ambiguousLock}
                              onClick={() => setActionTarget({ entry: e, kind: 'hold' })}
                            >
                              Hold
                            </button>
                          )}
                          {canMutate && (st === 'Cancelled' || st === 'OnHold') && (
                            <button
                              type="button"
                              className="btn btn-outline billing-btn-sm"
                              disabled={isBusy || ambiguousLock}
                              onClick={() => setActionTarget({ entry: e, kind: 'recover' })}
                            >
                              Recover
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

        <div className="billing-actions-row" style={{ marginTop: 10, justifyContent: 'space-between' }}>
          <span style={{ fontSize: '0.8rem', color: 'var(--text-muted)' }}>Page {queuePage}</span>
          <div className="billing-actions-row">
            <button type="button" className="btn btn-secondary billing-btn-sm" disabled={queuePage <= 1 || loading} onClick={() => setQueuePage((p) => Math.max(1, p - 1))}>
              Previous
            </button>
            <button type="button" className="btn btn-secondary billing-btn-sm" disabled={queue.length < PAGE_SIZE || loading} onClick={() => setQueuePage((p) => p + 1)}>
              Next
            </button>
          </div>
        </div>
      </div>

      {/* Selected Queue Entry Detail (Canonical Payload & Audit History) */}
      {selectedEntry && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h3 className="billing-card-title">
                Queue Entry: <code>{selectedEntry.documentNumber}</code> ({selectedEntry.fiscalYearLabel})
              </h3>
              <p className="billing-card-subtitle">
                Seller PAN: <code>{selectedEntry.sellerPanSnapshot}</code> &bull; Permit: <code>{selectedEntry.iroSoftwarePermitRefSnapshot}</code> &bull; SHA-256: <code>{selectedEntry.payloadHashSha256.slice(0, 16)}&hellip;</code>
              </p>
            </div>
            <BillingStatusBadge status={selectedEntry.status} />
          </div>

          {normalizeEnumLabel(selectedEntry.status) === 'ReadyForDispatch' && (
            <div style={{ marginBottom: 12 }}>
              <BillingAlert tone="info" message="Internal readiness verified — awaiting future MDM-5.2 external connector dispatch." />
            </div>
          )}

          {selectedEntry.statusReason && (
            <p style={{ margin: '0 0 12px', fontSize: '0.875rem' }}>
              <strong>Status Reason:</strong> {selectedEntry.statusReason}
            </p>
          )}

          {selectedEntry.canonicalPayloadJson && (
            <div style={{ marginBottom: 14 }}>
              <h4 className="billing-card-title" style={{ marginBottom: 6 }}>Immutable Canonical Payload JSON</h4>
              <pre className="billing-json-pre">{selectedEntry.canonicalPayloadJson}</pre>
            </div>
          )}

          {selectedEntry.auditLogs && selectedEntry.auditLogs.length > 0 && (
            <div>
              <h4 className="billing-card-title" style={{ marginBottom: 6 }}>Audit Provenance ({selectedEntry.auditLogs.length})</h4>
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="CBMS audit provenance table">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Occurred (UTC)</th>
                      <th>Action</th>
                      <th>Transition</th>
                      <th>Actor User ID</th>
                      <th>Reason</th>
                    </tr>
                  </thead>
                  <tbody>
                    {selectedEntry.auditLogs.map((l) => (
                      <tr key={l.id}>
                        <td>{formatUtcDateTime(l.occurredAtUtc)}</td>
                        <td><strong>{l.action}</strong></td>
                        <td>{l.fromStatus ? String(l.fromStatus) : '—'} &rarr; {String(l.toStatus)}</td>
                        <td><code>{l.actorUserId}</code></td>
                        <td>{l.reason ?? '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </div>
      )}

      {/* Lifecycle Transition Confirmation Modal */}
      <ConfirmActionModal
        isOpen={Boolean(actionTarget)}
        title={
          actionTarget?.kind === 'ready'
            ? 'Mark Ready for Dispatch (Internal)'
            : actionTarget?.kind === 'hold'
            ? 'Place Queue Entry On Hold'
            : actionTarget?.kind === 'recover'
            ? 'Recover / Re-evaluate Queue Entry'
            : 'Cancel CBMS Queue Entry'
        }
        subtitle={actionTarget?.entry.documentNumber}
        description={
          actionTarget?.kind === 'ready'
            ? 'Marks this entry internally ReadyForDispatch, awaiting the future MDM-5.2 external connector. Re-evaluates all snapshot and tax-breakdown rules.'
            : actionTarget?.kind === 'hold'
            ? 'Places this statutory queue entry OnHold for investigation.'
            : actionTarget?.kind === 'recover'
            ? 'Re-evaluates readiness and recovers to QueuedPendingConnector (or retains OnHold if unresolved).'
            : 'Cancelling an active mandatory obligation is blocked by the backend; only voided or non-mandated entries may be cancelled.'
        }
        confirmLabel={
          actionTarget?.kind === 'ready'
            ? 'Mark ReadyForDispatch'
            : actionTarget?.kind === 'hold'
            ? 'Place On Hold'
            : actionTarget?.kind === 'recover'
            ? 'Recover'
            : 'Cancel Entry'
        }
        confirmTone={actionTarget?.kind === 'cancel' ? 'danger' : 'primary'}
        requireReason={actionTarget?.kind !== 'ready'}
        reasonLabel="Reason"
        isBusy={isBusy}
        boundContextKey={actionTarget ? `${scopeGeneration}:${actionTarget.entry.id}:${actionTarget.kind}` : undefined}
        onCancel={() => setActionTarget(null)}
        onConfirm={(reason) => {
          if (!actionTarget) return;
          const { entry, kind } = actionTarget;
          void run(
            () => {
              if (kind === 'ready') return cbmsApi.markReady(entry.id, reason);
              if (kind === 'hold') return cbmsApi.placeOnHold(entry.id, reason!);
              if (kind === 'recover') return cbmsApi.recover(entry.id, reason!);
              return cbmsApi.cancel(entry.id, reason!);
            },
            async (updated) => {
              setActionTarget(null);
              setSelectedEntry(updated);
              setSuccess(`Queue entry ${updated.documentNumber} transitioned to ${normalizeEnumLabel(updated.status)}.`);
              await loadQueue();
            },
            (err) => {
              setActionTarget(null);
              setError(formatBillingApiError(err));
            },
            { blockIfAmbiguous: true, trackAmbiguity: true },
          );
        }}
      />
    </div>
  );
};
