import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { invoicesApi } from '../../services/billingApi';
import { CreditNoteDto, InvoiceDisputeDto, InvoiceDto } from '../../types/billing';
import { formatBillingApiError, formatNullableMoney, formatUtcDate, isAbortError, normalizeEnumLabel } from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge, ConfirmActionModal, useScopeGuard, useSingleFlight } from './BillingShared';
import { Modal } from '../common/Modal';

interface InvoicesAndDisputesPanelProps {
  clientId: string | null;
  facilityId: string | null;
  scopeGeneration: number;
  onInspectCbmsInvoice?: (invoiceId: string) => void;
}

const DISPUTE_REASONS = [
  { value: 1, label: 'PricingError' },
  { value: 2, label: 'QuantityDiscrepancy' },
  { value: 3, label: 'DamagedGoods' },
  { value: 4, label: 'LateDelivery' },
  { value: 5, label: 'DuplicateCharge' },
  { value: 6, label: 'UnauthorizedAccessorial' },
  { value: 7, label: 'ServiceDispute' },
  { value: 99, label: 'Other' },
];

export const InvoicesAndDisputesPanel: React.FC<InvoicesAndDisputesPanelProps> = ({
  clientId,
  facilityId,
  scopeGeneration,
  onInspectCbmsInvoice,
}) => {
  const { isStaff, hasPermission } = useAuth();
  const canMutate = isStaff && hasPermission('billing:generate-invoices');
  const { isBusy, ambiguousLock, run, clearAmbiguousOnAuthoritativeRefresh } = useSingleFlight(scopeGeneration, clientId, facilityId, 'invoices-disputes');
  const { capture, isCurrent } = useScopeGuard(scopeGeneration, clientId, facilityId);

  const PAGE_SIZE = 25;
  const [invoices, setInvoices] = useState<InvoiceDto[]>([]);
  const [creditNotes, setCreditNotes] = useState<CreditNoteDto[]>([]);
  const [invoicePage, setInvoicePage] = useState(1);
  const [cnPage, setCnPage] = useState(1);
  const [selectedInvoice, setSelectedInvoice] = useState<InvoiceDto | null>(null);
  const [disputes, setDisputes] = useState<InvoiceDisputeDto[]>([]);
  const [statusFilter, setStatusFilter] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  // Confirmations (Void Invoice / Void CreditNote)
  const [voidInvoiceTarget, setVoidInvoiceTarget] = useState<InvoiceDto | null>(null);
  const [voidCnTarget, setVoidCnTarget] = useState<CreditNoteDto | null>(null);

  // Create CreditNote modal
  const [cnModalOpen, setCnModalOpen] = useState(false);
  const [cnForm, setCnForm] = useState({ reason: '', description: '', quantity: '1', unitPrice: '' });

  // Apply CreditNote modal
  const [applyCnTarget, setApplyCnTarget] = useState<CreditNoteDto | null>(null);
  const [applyAmount, setApplyAmount] = useState('');

  // Submit Dispute modal
  const [disputeModalOpen, setDisputeModalOpen] = useState(false);
  const [disputeForm, setDisputeForm] = useState({ reasonCode: 1, disputedAmount: '', reasonDescription: '' });

  // Resolve Dispute modal
  const [resolveTarget, setResolveTarget] = useState<InvoiceDisputeDto | null>(null);
  const [resolveForm, setResolveForm] = useState({ accept: true, approvedCreditAmount: '', resolutionNotes: '' });

  useEffect(() => {
    setInvoices([]);
    setCreditNotes([]);
    setInvoicePage(1);
    setCnPage(1);
    setSelectedInvoice(null);
    setDisputes([]);
    setVoidInvoiceTarget(null);
    setVoidCnTarget(null);
    setCnModalOpen(false);
    setApplyCnTarget(null);
    setDisputeModalOpen(false);
    setResolveTarget(null);
    setError(null);
    setSuccess(null);
  }, [scopeGeneration, clientId, facilityId]);

  const loadList = useCallback(
    async (signal?: AbortSignal): Promise<boolean> => {
      if (!clientId) return false;
      const snap = capture();
      setLoading(true);
      setError(null);
      try {
        const [invList, cnList] = await Promise.all([
          invoicesApi.list({ clientId, facilityId, status: statusFilter || undefined, page: invoicePage, pageSize: PAGE_SIZE }, signal),
          invoicesApi.listCreditNotes({ clientId, facilityId, page: cnPage, pageSize: PAGE_SIZE }, signal),
        ]);
        if (!isCurrent(snap)) return false;
        setInvoices(invList.filter((i) => i.clientId === clientId));
        setCreditNotes(cnList.filter((c) => c.clientId === clientId));
        return true;
      } catch (err) {
        if (isCurrent(snap) && !isAbortError(err)) setError(formatBillingApiError(err));
        return false;
      } finally {
        if (isCurrent(snap)) setLoading(false);
      }
    },
    [clientId, facilityId, statusFilter, invoicePage, cnPage, capture, isCurrent],
  );

  useEffect(() => {
    const ac = new AbortController();
    void loadList(ac.signal);
    return () => ac.abort();
  }, [loadList]);

  const handleAuthoritativeRefresh = async () => {
    const ok = await loadList();
    if (ok) {
      clearAmbiguousOnAuthoritativeRefresh();
    }
  };

  const loadInvoiceDetail = async (invoiceId: string) => {
    const snap = capture();
    const [inv, disp] = await Promise.all([
      invoicesApi.getById(invoiceId),
      invoicesApi.listDisputes(invoiceId),
    ]);
    if (!isCurrent(snap) || inv.clientId !== clientId) return;
    setSelectedInvoice(inv);
    setDisputes(disp);
  };

  if (!clientId) {
    return (
      <div className="billing-card">
        <div className="billing-empty">Select a Client above to view Invoices, Credit Notes, and Disputes.</div>
      </div>
    );
  }

  const selStatus = selectedInvoice ? normalizeEnumLabel(selectedInvoice.status) : '';
  const canVoidSelectedInvoice =
    canMutate &&
    selectedInvoice &&
    selStatus !== 'Voided' &&
    selStatus !== 'Paid' &&
    selectedInvoice.paidAmount === 0 &&
    selectedInvoice.creditedAmount === 0;
  const canIssueCreditNoteOnSelected =
    canMutate && selectedInvoice && selStatus !== 'Draft' && selStatus !== 'Voided';

  return (
    <div className="billing-panel">
      <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
      <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />
      {ambiguousLock && (
        <div className="billing-alert billing-alert-warning" role="alert">
          <span>An ambiguous financial mutation outcome occurred. Refresh authoritative state before retrying.</span>
          <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void handleAuthoritativeRefresh()}>
            Refresh Authoritative State
          </button>
        </div>
      )}

      {/* Invoices List */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h2 className="billing-card-title">Invoices &amp; Immutable Financial Snapshots</h2>
            <p className="billing-card-subtitle">All totals and tax amounts reflect authoritative locked backend snapshots.</p>
          </div>
          <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadList()} disabled={loading}>
            Refresh
          </button>
        </div>

        <div className="billing-toolbar">
          <div className="form-field-group" style={{ minWidth: 180 }}>
            <label className="field-label" htmlFor="inv-status-filter">Invoice Status</label>
            <select id="inv-status-filter" className="form-select" value={statusFilter} onChange={(e) => { setStatusFilter(e.target.value); setInvoicePage(1); }}>
              <option value="">All Statuses</option>
              <option value="Draft">Draft</option>
              <option value="Approved">Approved</option>
              <option value="Issued">Issued</option>
              <option value="PartiallyPaid">PartiallyPaid</option>
              <option value="Paid">Paid</option>
              <option value="Disputed">Disputed</option>
              <option value="Voided">Voided</option>
            </select>
          </div>
        </div>

        {invoices.length === 0 ? (
          <div className="billing-empty">{loading ? 'Loading invoices...' : 'No invoices found in current scope.'}</div>
        ) : (
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Invoices table">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Invoice #</th>
                  <th>Date</th>
                  <th>Due</th>
                  <th>Subtotal</th>
                  <th>Tax</th>
                  <th>Total</th>
                  <th>Outstanding</th>
                  <th>Status</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {invoices.map((inv) => (
                  <tr key={inv.id} className={selectedInvoice?.id === inv.id ? 'billing-row-selected' : undefined}>
                    <td><code>{inv.invoiceNumber}</code></td>
                    <td>{formatUtcDate(inv.invoiceDate)}</td>
                    <td>{formatUtcDate(inv.dueDate)}</td>
                    <td className="billing-num">{formatNullableMoney(inv.subtotalAmount, inv.currency)}</td>
                    <td className="billing-num">{formatNullableMoney(inv.taxAmount, inv.currency)}</td>
                    <td className="billing-num"><strong>{formatNullableMoney(inv.totalAmount, inv.currency)}</strong></td>
                    <td className="billing-num">{formatNullableMoney(inv.outstandingBalance, inv.currency)}</td>
                    <td><BillingStatusBadge status={inv.status} /></td>
                    <td>
                      <button
                        type="button"
                        className="btn btn-outline billing-btn-sm"
                        onClick={() =>
                          void run(
                            () => loadInvoiceDetail(inv.id),
                            undefined,
                            (err) => setError(formatBillingApiError(err)),
                          )
                        }
                      >
                        Detail
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        <div className="billing-actions-row" style={{ marginTop: 10, justifyContent: 'space-between' }}>
          <span style={{ fontSize: '0.8rem', color: 'var(--text-muted)' }}>Page {invoicePage}</span>
          <div className="billing-actions-row">
            <button type="button" className="btn btn-secondary billing-btn-sm" disabled={invoicePage <= 1 || loading} onClick={() => setInvoicePage((p) => Math.max(1, p - 1))}>
              Previous
            </button>
            <button type="button" className="btn btn-secondary billing-btn-sm" disabled={invoices.length < PAGE_SIZE || loading} onClick={() => setInvoicePage((p) => p + 1)}>
              Next
            </button>
          </div>
        </div>
      </div>

      {/* Selected Invoice Detail */}
      {selectedInvoice && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h3 className="billing-card-title">
                Invoice <code>{selectedInvoice.invoiceNumber}</code>
              </h3>
              <p className="billing-card-subtitle">
                Issued: {formatUtcDate(selectedInvoice.issuedAtUtc)} &bull; Approved: {formatUtcDate(selectedInvoice.approvedAtUtc)} &bull; Terms: {selectedInvoice.paymentTermsDays} days
              </p>
            </div>
            <div className="billing-actions-row">
              <BillingStatusBadge status={selectedInvoice.status} />
              {onInspectCbmsInvoice && (
                <button
                  type="button"
                  className="btn btn-outline billing-btn-sm"
                  onClick={() => onInspectCbmsInvoice(selectedInvoice.id)}
                >
                  Evaluate CBMS Readiness
                </button>
              )}
              {canMutate && selStatus === 'Draft' && (
                <button
                  type="button"
                  className="btn btn-primary billing-btn-sm"
                  disabled={isBusy || ambiguousLock}
                  onClick={() =>
                    void run(
                      () => invoicesApi.approve(selectedInvoice.id),
                      async (updated) => {
                        setSelectedInvoice(updated);
                        setSuccess(`Invoice ${updated.invoiceNumber} approved and financial snapshot locked.`);
                        await loadList();
                      },
                      (err) => setError(formatBillingApiError(err)),
                      { blockIfAmbiguous: true, trackAmbiguity: true },
                    )
                  }
                >
                  Approve
                </button>
              )}
              {canMutate && selStatus === 'Approved' && (
                <button
                  type="button"
                  className="btn btn-primary billing-btn-sm"
                  disabled={isBusy || ambiguousLock}
                  onClick={() =>
                    void run(
                      () => invoicesApi.issue(selectedInvoice.id),
                      async (updated) => {
                        setSelectedInvoice(updated);
                        setSuccess(`Invoice ${updated.invoiceNumber} issued.`);
                        await loadList();
                      },
                      (err) => setError(formatBillingApiError(err)),
                      { blockIfAmbiguous: true, trackAmbiguity: true },
                    )
                  }
                >
                  Issue
                </button>
              )}
              {canIssueCreditNoteOnSelected && (
                <>
                  <button
                    type="button"
                    className="btn btn-secondary billing-btn-sm"
                    onClick={() => {
                      setCnForm({ reason: '', description: `Adjustment for ${selectedInvoice.invoiceNumber}`, quantity: '1', unitPrice: String(selectedInvoice.outstandingBalance) });
                      setCnModalOpen(true);
                    }}
                  >
                    Create Credit Note
                  </button>
                  <button
                    type="button"
                    className="btn btn-secondary billing-btn-sm"
                    onClick={() => {
                      setDisputeForm({ reasonCode: 1, disputedAmount: String(selectedInvoice.outstandingBalance || selectedInvoice.totalAmount), reasonDescription: '' });
                      setDisputeModalOpen(true);
                    }}
                  >
                    Submit Dispute
                  </button>
                </>
              )}
              {canVoidSelectedInvoice && (
                <button
                  type="button"
                  className="btn btn-danger billing-btn-sm"
                  disabled={isBusy}
                  onClick={() => setVoidInvoiceTarget(selectedInvoice)}
                >
                  Void Invoice
                </button>
              )}
            </div>
          </div>

          <div className="billing-kpi-row" style={{ marginBottom: 12 }}>
            <div className="billing-kpi-box">
              <div className="billing-kpi-label">Subtotal</div>
              <div className="billing-kpi-value">{formatNullableMoney(selectedInvoice.subtotalAmount, selectedInvoice.currency)}</div>
            </div>
            <div className="billing-kpi-box">
              <div className="billing-kpi-label">Tax ({(selectedInvoice.taxRate * 100).toFixed(2)}%)</div>
              <div className="billing-kpi-value">{formatNullableMoney(selectedInvoice.taxAmount, selectedInvoice.currency)}</div>
            </div>
            <div className="billing-kpi-box">
              <div className="billing-kpi-label">Total</div>
              <div className="billing-kpi-value">{formatNullableMoney(selectedInvoice.totalAmount, selectedInvoice.currency)}</div>
            </div>
            <div className="billing-kpi-box">
              <div className="billing-kpi-label">Paid / Credited</div>
              <div className="billing-kpi-value">
                {formatNullableMoney(selectedInvoice.paidAmount, selectedInvoice.currency)} / {formatNullableMoney(selectedInvoice.creditedAmount, selectedInvoice.currency)}
              </div>
            </div>
            <div className="billing-kpi-box">
              <div className="billing-kpi-label">Outstanding</div>
              <div className="billing-kpi-value">{formatNullableMoney(selectedInvoice.outstandingBalance, selectedInvoice.currency)}</div>
            </div>
          </div>

          {selectedInvoice.voidReason && (
            <BillingAlert tone="warning" message={`Voided: ${selectedInvoice.voidReason}`} />
          )}

          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Invoice line items table" style={{ marginTop: 10 }}>
            <table className="billing-table">
              <thead>
                <tr>
                  <th>#</th>
                  <th>Category</th>
                  <th>Description</th>
                  <th>Qty</th>
                  <th>Unit Price</th>
                  <th>Total</th>
                </tr>
              </thead>
              <tbody>
                {selectedInvoice.lines.map((l) => (
                  <tr key={l.id}>
                    <td>{l.lineNumber}</td>
                    <td>{String(l.chargeCategory)}</td>
                    <td>{l.description}</td>
                    <td className="billing-num">{l.quantity} {l.unitOfMeasure}</td>
                    <td className="billing-num">{formatNullableMoney(l.unitPrice, selectedInvoice.currency)}</td>
                    <td className="billing-num">{formatNullableMoney(l.totalAmount, selectedInvoice.currency)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          {/* Disputes for selected invoice */}
          <div style={{ marginTop: 16 }}>
            <h4 className="billing-card-title" style={{ marginBottom: 8 }}>Invoice Disputes ({disputes.length})</h4>
            {disputes.length === 0 ? (
              <div className="billing-empty" style={{ padding: 12 }}>No disputes recorded for this invoice.</div>
            ) : (
              <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Invoice disputes table">
                <table className="billing-table">
                  <thead>
                    <tr>
                      <th>Reference</th>
                      <th>Reason</th>
                      <th>Disputed Amount</th>
                      <th>Status</th>
                      {canMutate && <th>Actions</th>}
                    </tr>
                  </thead>
                  <tbody>
                    {disputes.map((d) => {
                      const dSt = normalizeEnumLabel(d.status);
                      return (
                        <tr key={d.id}>
                          <td><code>{d.disputeReference}</code></td>
                          <td>{String(d.reasonCode)}: {d.reasonDescription}</td>
                          <td className="billing-num">{formatNullableMoney(d.disputedAmount, selectedInvoice.currency)}</td>
                          <td><BillingStatusBadge status={d.status} /></td>
                          {canMutate && (
                            <td>
                              <div className="billing-actions-row">
                                {(dSt === 'Submitted' || dSt === 'UnderReview') && (
                                  <>
                                    <button
                                      type="button"
                                      className="btn btn-secondary billing-btn-sm"
                                      disabled={isBusy}
                                      onClick={() =>
                                        void run(
                                          () => invoicesApi.reviewDispute(d.id, 'Under review'),
                                          async () => {
                                            setSuccess(`Dispute ${d.disputeReference} marked UnderReview.`);
                                            await loadInvoiceDetail(selectedInvoice.id);
                                          },
                                          (err) => setError(formatBillingApiError(err)),
                                        )
                                      }
                                    >
                                      Review
                                    </button>
                                    <button
                                      type="button"
                                      className="btn btn-primary billing-btn-sm"
                                      disabled={isBusy}
                                      onClick={() => {
                                        setResolveTarget(d);
                                        setResolveForm({ accept: true, approvedCreditAmount: String(d.disputedAmount), resolutionNotes: '' });
                                      }}
                                    >
                                      Resolve
                                    </button>
                                  </>
                                )}
                              </div>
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
        </div>
      )}

      {/* Credit Notes Table */}
      <div className="billing-card">
        <div className="billing-card-header">
          <h3 className="billing-card-title">Credit Notes ({creditNotes.length})</h3>
        </div>
        {creditNotes.length === 0 ? (
          <div className="billing-empty">No credit notes found for current scope.</div>
        ) : (
          <div className="billing-table-wrap" tabIndex={0} role="region" aria-label="Credit notes table">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Credit Note #</th>
                  <th>Issue Date</th>
                  <th>Total</th>
                  <th>Allocated</th>
                  <th>Unallocated</th>
                  <th>Status</th>
                  {canMutate && <th>Actions</th>}
                </tr>
              </thead>
              <tbody>
                {creditNotes.map((cn) => {
                  const st = normalizeEnumLabel(cn.status);
                  return (
                    <tr key={cn.id}>
                      <td><code>{cn.creditNoteNumber}</code></td>
                      <td>{formatUtcDate(cn.issueDate)}</td>
                      <td className="billing-num">{formatNullableMoney(cn.totalAmount, cn.currency)}</td>
                      <td className="billing-num">{formatNullableMoney(cn.allocatedAmount, cn.currency)}</td>
                      <td className="billing-num">{formatNullableMoney(cn.unallocatedAmount, cn.currency)}</td>
                      <td><BillingStatusBadge status={cn.status} /></td>
                      {canMutate && (
                        <td>
                          <div className="billing-actions-row">
                            {st === 'Draft' && (
                              <button
                                type="button"
                                className="btn btn-primary billing-btn-sm"
                                disabled={isBusy}
                                onClick={() =>
                                  void run(
                                    () => invoicesApi.issueCreditNote(cn.id),
                                    async () => {
                                      setSuccess(`Credit note ${cn.creditNoteNumber} issued.`);
                                      await loadList();
                                    },
                                    (err) => setError(formatBillingApiError(err)),
                                  )
                                }
                              >
                                Issue
                              </button>
                            )}
                            {(st === 'Issued' || st === 'Applied') && cn.unallocatedAmount > 0 && (
                              <button
                                type="button"
                                className="btn btn-outline billing-btn-sm"
                                disabled={isBusy}
                                onClick={() => {
                                  setApplyCnTarget(cn);
                                  setApplyAmount(String(cn.unallocatedAmount));
                                }}
                              >
                                Apply
                              </button>
                            )}
                            {st !== 'Voided' && cn.allocatedAmount === 0 && (
                              <button
                                type="button"
                                className="btn btn-danger billing-btn-sm"
                                disabled={isBusy}
                                onClick={() => setVoidCnTarget(cn)}
                              >
                                Void
                              </button>
                            )}
                          </div>
                        </td>
                      )}
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}

        <div className="billing-actions-row" style={{ marginTop: 10, justifyContent: 'space-between' }}>
          <span style={{ fontSize: '0.8rem', color: 'var(--text-muted)' }}>Page {cnPage}</span>
          <div className="billing-actions-row">
            <button type="button" className="btn btn-secondary billing-btn-sm" disabled={cnPage <= 1 || loading} onClick={() => setCnPage((p) => Math.max(1, p - 1))}>
              Previous
            </button>
            <button type="button" className="btn btn-secondary billing-btn-sm" disabled={creditNotes.length < PAGE_SIZE || loading} onClick={() => setCnPage((p) => p + 1)}>
              Next
            </button>
          </div>
        </div>
      </div>

      {/* Confirm Void Invoice */}
      <ConfirmActionModal
        isOpen={Boolean(voidInvoiceTarget)}
        title="Void Invoice"
        subtitle={voidInvoiceTarget?.invoiceNumber}
        description="Voiding releases billable activities back to Rated status. Issued CBMS-mandated invoices cannot be voided."
        confirmLabel="Void Invoice"
        confirmTone="danger"
        requireReason
        reasonLabel="Void Reason"
        isBusy={isBusy}
        boundContextKey={voidInvoiceTarget ? `${scopeGeneration}:${voidInvoiceTarget.id}` : undefined}
        onCancel={() => setVoidInvoiceTarget(null)}
        onConfirm={(reason) => {
          if (!voidInvoiceTarget || !reason) return;
          void run(
            () => invoicesApi.void(voidInvoiceTarget.id, { reason }),
            async (updated) => {
              setVoidInvoiceTarget(null);
              setSelectedInvoice(updated);
              setSuccess(`Invoice ${updated.invoiceNumber} voided.`);
              await loadList();
            },
            (err) => {
              setVoidInvoiceTarget(null);
              setError(formatBillingApiError(err));
            },
            { blockIfAmbiguous: true, trackAmbiguity: true },
          );
        }}
      />

      {/* Confirm Void Credit Note */}
      <ConfirmActionModal
        isOpen={Boolean(voidCnTarget)}
        title="Void Credit Note"
        subtitle={voidCnTarget?.creditNoteNumber}
        description="Voiding an unallocated credit note cancels any non-ReadyForDispatch CBMS queue entry atomically."
        confirmLabel="Void Credit Note"
        confirmTone="danger"
        requireReason
        reasonLabel="Void Reason"
        isBusy={isBusy}
        boundContextKey={voidCnTarget ? `${scopeGeneration}:${voidCnTarget.id}` : undefined}
        onCancel={() => setVoidCnTarget(null)}
        onConfirm={(reason) => {
          if (!voidCnTarget || !reason) return;
          void run(
            () => invoicesApi.voidCreditNote(voidCnTarget.id, reason),
            async (updated) => {
              setVoidCnTarget(null);
              setSuccess(`Credit note ${updated.creditNoteNumber} voided.`);
              await loadList();
            },
            (err) => {
              setVoidCnTarget(null);
              setError(formatBillingApiError(err));
            },
            { blockIfAmbiguous: true, trackAmbiguity: true },
          );
        }}
      />

      {/* Create Credit Note Modal */}
      <Modal isOpen={cnModalOpen} onClose={() => setCnModalOpen(false)} title="Create Draft Credit Note">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!selectedInvoice) return;
            const qty = Number(cnForm.quantity) || 1;
            const price = Number(cnForm.unitPrice) || 0;
            void run(
              () =>
                invoicesApi.createCreditNote(selectedInvoice.id, {
                  reason: cnForm.reason.trim(),
                  lines: [{ description: cnForm.description.trim(), quantity: qty, unitPrice: price, totalAmount: qty * price }],
                }),
              async (created) => {
                setCnModalOpen(false);
                setSuccess(`Credit note ${created.creditNoteNumber} created in Draft.`);
                await loadList();
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="form-field-group">
            <label className="field-label" htmlFor="cn-reason">Reason *</label>
            <input id="cn-reason" className="form-input" value={cnForm.reason} onChange={(e) => setCnForm({ ...cnForm, reason: e.target.value })} required />
          </div>
          <div className="form-field-group">
            <label className="field-label" htmlFor="cn-desc">Line Description *</label>
            <input id="cn-desc" className="form-input" value={cnForm.description} onChange={(e) => setCnForm({ ...cnForm, description: e.target.value })} required />
          </div>
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="cn-qty">Quantity *</label>
              <input id="cn-qty" type="number" step="0.01" min="0.01" className="form-input" value={cnForm.quantity} onChange={(e) => setCnForm({ ...cnForm, quantity: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="cn-price">Unit Price ({selectedInvoice?.currency}) *</label>
              <input id="cn-price" type="number" step="0.01" min="0.01" className="form-input" value={cnForm.unitPrice} onChange={(e) => setCnForm({ ...cnForm, unitPrice: e.target.value })} required />
            </div>
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setCnModalOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Create Draft</button>
          </div>
        </form>
      </Modal>

      {/* Apply Credit Note Modal */}
      <Modal isOpen={Boolean(applyCnTarget)} onClose={() => setApplyCnTarget(null)} title={`Apply Credit Note ${applyCnTarget?.creditNoteNumber ?? ''}`}>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!applyCnTarget) return;
            void run(
              () => invoicesApi.applyCreditNote(applyCnTarget.id, { invoiceId: applyCnTarget.originalInvoiceId, amount: Number(applyAmount) }),
              async () => {
                setApplyCnTarget(null);
                setSuccess('Credit note applied to invoice.');
                await loadList();
                if (selectedInvoice?.id === applyCnTarget.originalInvoiceId) {
                  await loadInvoiceDetail(selectedInvoice.id);
                }
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="form-field-group">
            <label className="field-label" htmlFor="apply-cn-amt">Amount to Apply ({applyCnTarget?.currency}) *</label>
            <input id="apply-cn-amt" type="number" step="0.01" min="0.01" className="form-input" value={applyAmount} onChange={(e) => setApplyAmount(e.target.value)} required />
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setApplyCnTarget(null)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Apply Credit</button>
          </div>
        </form>
      </Modal>

      {/* Submit Dispute Modal */}
      <Modal isOpen={disputeModalOpen} onClose={() => setDisputeModalOpen(false)} title="Submit Invoice Dispute">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!selectedInvoice) return;
            void run(
              () =>
                invoicesApi.submitDispute(selectedInvoice.id, {
                  reasonCode: Number(disputeForm.reasonCode),
                  disputedAmount: Number(disputeForm.disputedAmount),
                  reasonDescription: disputeForm.reasonDescription.trim(),
                }),
              async () => {
                setDisputeModalOpen(false);
                setSuccess('Dispute submitted.');
                await loadInvoiceDetail(selectedInvoice.id);
                await loadList();
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="disp-code">Reason Code</label>
              <select id="disp-code" className="form-select" value={disputeForm.reasonCode} onChange={(e) => setDisputeForm({ ...disputeForm, reasonCode: Number(e.target.value) })}>
                {DISPUTE_REASONS.map((r) => <option key={r.value} value={r.value}>{r.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="disp-amt">Disputed Amount *</label>
              <input id="disp-amt" type="number" step="0.01" min="0.01" className="form-input" value={disputeForm.disputedAmount} onChange={(e) => setDisputeForm({ ...disputeForm, disputedAmount: e.target.value })} required />
            </div>
          </div>
          <div className="form-field-group">
            <label className="field-label" htmlFor="disp-desc">Description *</label>
            <textarea id="disp-desc" className="form-textarea" rows={3} value={disputeForm.reasonDescription} onChange={(e) => setDisputeForm({ ...disputeForm, reasonDescription: e.target.value })} required />
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setDisputeModalOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Submit Dispute</button>
          </div>
        </form>
      </Modal>

      {/* Resolve Dispute Modal */}
      <Modal isOpen={Boolean(resolveTarget)} onClose={() => setResolveTarget(null)} title={`Resolve Dispute ${resolveTarget?.disputeReference ?? ''}`}>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (!resolveTarget) return;
            void run(
              () =>
                invoicesApi.resolveDispute(resolveTarget.id, {
                  accept: resolveForm.accept,
                  approvedCreditAmount: resolveForm.accept ? Number(resolveForm.approvedCreditAmount) : null,
                  resolutionNotes: resolveForm.resolutionNotes.trim() || undefined,
                }),
              async () => {
                setResolveTarget(null);
                setSuccess('Dispute resolved.');
                if (selectedInvoice) await loadInvoiceDetail(selectedInvoice.id);
                await loadList();
              },
              (err) => setError(formatBillingApiError(err)),
            );
          }}
          className="outbound-form-stack"
        >
          <label className="checkbox-label">
            <input type="checkbox" className="form-checkbox" checked={resolveForm.accept} onChange={(e) => setResolveForm({ ...resolveForm, accept: e.target.checked })} />
            Accept dispute &amp; issue credit note automatically
          </label>
          {resolveForm.accept && (
            <div className="form-field-group">
              <label className="field-label" htmlFor="res-amt">Approved Credit Amount *</label>
              <input id="res-amt" type="number" step="0.01" min="0.01" className="form-input" value={resolveForm.approvedCreditAmount} onChange={(e) => setResolveForm({ ...resolveForm, approvedCreditAmount: e.target.value })} required />
            </div>
          )}
          <div className="form-field-group">
            <label className="field-label" htmlFor="res-notes">Resolution Notes {!resolveForm.accept && '*'}</label>
            <textarea id="res-notes" className="form-textarea" rows={3} value={resolveForm.resolutionNotes} onChange={(e) => setResolveForm({ ...resolveForm, resolutionNotes: e.target.value })} required={!resolveForm.accept} />
          </div>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setResolveTarget(null)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy}>Resolve</button>
          </div>
        </form>
      </Modal>
    </div>
  );
};
