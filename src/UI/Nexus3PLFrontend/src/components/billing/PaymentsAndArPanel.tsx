import React, { useCallback, useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { invoicesApi, paymentsApi } from '../../services/billingApi';
import { CustomerPaymentDto, CustomerStatementDto, InvoiceDto } from '../../types/billing';
import {
  formatBillingApiError,
  formatNullableMoney,
  formatUtcDate,
  generateIdempotencyKey,
  isAbortError,
  normalizeEnumLabel,
} from '../../utils/billingFormatters';
import { BillingAlert, BillingStatusBadge, ConfirmActionModal, useSingleFlight } from './BillingShared';
import { Modal } from '../common/Modal';

interface PaymentsAndArPanelProps {
  clientId: string | null;
  scopeGeneration: number;
}

const PAYMENT_METHODS = [
  { value: 1, label: 'WireTransfer' },
  { value: 2, label: 'Ach' },
  { value: 3, label: 'CreditCard' },
  { value: 4, label: 'Check' },
  { value: 5, label: 'ElectronicFundsTransfer' },
  { value: 99, label: 'Other' },
];

export const PaymentsAndArPanel: React.FC<PaymentsAndArPanelProps> = ({
  clientId,
  scopeGeneration,
}) => {
  const { isStaff, hasPermission } = useAuth();
  const canMutate = isStaff && hasPermission('billing:generate-invoices');
  const { isBusy, run } = useSingleFlight(scopeGeneration);

  const [payments, setPayments] = useState<CustomerPaymentDto[]>([]);
  const [selectedPayment, setSelectedPayment] = useState<CustomerPaymentDto | null>(null);
  const [eligibleInvoices, setEligibleInvoices] = useState<InvoiceDto[]>([]);
  const [statement, setStatement] = useState<CustomerStatementDto | null>(null);

  const [currencyFilter, setCurrencyFilter] = useState('');
  const [statementCurrency, setStatementCurrency] = useState('USD');
  const [statementDate, setStatementDate] = useState(new Date().toISOString().slice(0, 10));

  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [needsRefreshBeforeRetry, setNeedsRefreshBeforeRetry] = useState(false);

  // Record Payment modal
  const [recordOpen, setRecordOpen] = useState(false);
  const [payForm, setPayForm] = useState({
    paymentReference: '',
    totalAmount: '',
    paymentMethod: 1,
    paymentDate: new Date().toISOString().slice(0, 10),
    currency: 'USD',
    notes: '',
    autoAllocate: false,
    idempotencyKey: generateIdempotencyKey('PAY'),
  });

  // Allocate modal
  const [allocTarget, setAllocTarget] = useState<CustomerPaymentDto | null>(null);
  const [allocForm, setAllocForm] = useState({ invoiceId: '', amount: '', notes: '' });

  // Reverse modal
  const [reverseTarget, setReverseTarget] = useState<CustomerPaymentDto | null>(null);

  useEffect(() => {
    setPayments([]);
    setSelectedPayment(null);
    setEligibleInvoices([]);
    setStatement(null);
    setRecordOpen(false);
    setAllocTarget(null);
    setReverseTarget(null);
    setNeedsRefreshBeforeRetry(false);
    setError(null);
    setSuccess(null);
  }, [scopeGeneration, clientId]);

  const loadPayments = useCallback(
    async (signal?: AbortSignal) => {
      if (!clientId) return;
      setLoading(true);
      setError(null);
      setNeedsRefreshBeforeRetry(false);
      try {
        const list = await paymentsApi.list(
          { clientId, currency: currencyFilter.trim() || undefined, pageSize: 100 },
          signal,
        );
        setPayments(list);
      } catch (err) {
        if (!isAbortError(err)) setError(formatBillingApiError(err));
      } finally {
        setLoading(false);
      }
    },
    [clientId, currencyFilter],
  );

  useEffect(() => {
    const ac = new AbortController();
    void loadPayments(ac.signal);
    return () => ac.abort();
  }, [loadPayments]);

  const openAllocateModal = async (p: CustomerPaymentDto) => {
    if (!clientId) return;
    setError(null);
    try {
      const invs = await invoicesApi.list({ clientId, pageSize: 100 });
      const matching = invs.filter((i) => {
        const st = normalizeEnumLabel(i.status);
        return (
          i.currency.toUpperCase() === p.currency.toUpperCase() &&
          i.outstandingBalance > 0 &&
          (st === 'Issued' || st === 'PartiallyPaid' || st === 'Disputed')
        );
      });
      setEligibleInvoices(matching);
      setAllocTarget(p);
      setAllocForm({
        invoiceId: matching[0]?.id ?? '',
        amount: matching[0] ? String(Math.min(p.unallocatedAmount, matching[0].outstandingBalance)) : String(p.unallocatedAmount),
        notes: '',
      });
    } catch (err) {
      setError(formatBillingApiError(err));
    }
  };

  if (!clientId) {
    return (
      <div className="billing-card">
        <div className="billing-empty">Select a Client above to view Payments, Allocations, and Customer Statements.</div>
      </div>
    );
  }

  return (
    <div className="billing-panel">
      <BillingAlert tone="error" message={error} onDismiss={() => setError(null)} />
      <BillingAlert tone="success" message={success} onDismiss={() => setSuccess(null)} />
      {needsRefreshBeforeRetry && (
        <BillingAlert
          tone="warning"
          message="An ambiguous error occurred during payment submission. Refresh authoritative payment state before retrying to prevent duplicate entries."
        />
      )}

      {/* Payments List */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h3 className="billing-card-title">Customer Payments &amp; Allocations</h3>
            <p className="billing-card-subtitle">Supports recording, FIFO or manual invoice allocation, and full reversal (payment void is unsupported).</p>
          </div>
          <div className="billing-actions-row">
            <button type="button" className="btn btn-secondary billing-btn-sm" onClick={() => void loadPayments()} disabled={loading}>
              Refresh
            </button>
            {canMutate && (
              <button
                type="button"
                className="btn btn-primary billing-btn-sm"
                onClick={() => {
                  setPayForm({
                    paymentReference: '',
                    totalAmount: '',
                    paymentMethod: 1,
                    paymentDate: new Date().toISOString().slice(0, 10),
                    currency: currencyFilter || 'USD',
                    notes: '',
                    autoAllocate: false,
                    idempotencyKey: generateIdempotencyKey('PAY'),
                  });
                  setNeedsRefreshBeforeRetry(false);
                  setRecordOpen(true);
                }}
              >
                Record Payment
              </button>
            )}
          </div>
        </div>

        <div className="billing-toolbar">
          <div className="form-field-group" style={{ maxWidth: 120 }}>
            <label className="field-label" htmlFor="pay-curr-filter">Currency</label>
            <input id="pay-curr-filter" className="form-input" maxLength={3} placeholder="USD / NPR" value={currencyFilter} onChange={(e) => setCurrencyFilter(e.target.value.toUpperCase())} />
          </div>
        </div>

        {payments.length === 0 ? (
          <div className="billing-empty">{loading ? 'Loading payments...' : 'No customer payments found.'}</div>
        ) : (
          <div className="billing-table-wrap">
            <table className="billing-table">
              <thead>
                <tr>
                  <th>Reference</th>
                  <th>Date</th>
                  <th>Method</th>
                  <th>Total</th>
                  <th>Allocated</th>
                  <th>Unallocated</th>
                  <th>Status</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {payments.map((p) => (
                  <tr key={p.id}>
                    <td><code>{p.paymentReference}</code></td>
                    <td>{formatUtcDate(p.paymentDate)}</td>
                    <td>{String(p.paymentMethod)}</td>
                    <td className="billing-num">{formatNullableMoney(p.totalAmount, p.currency)}</td>
                    <td className="billing-num">{formatNullableMoney(p.allocatedAmount, p.currency)}</td>
                    <td className="billing-num">{formatNullableMoney(p.unallocatedAmount, p.currency)}</td>
                    <td><BillingStatusBadge status={p.isReversed ? 'Voided' : 'Active'} /></td>
                    <td>
                      <div className="billing-actions-row">
                        <button
                          type="button"
                          className="btn btn-outline billing-btn-sm"
                          onClick={() =>
                            void run(
                              () => paymentsApi.getById(p.id),
                              (full) => setSelectedPayment(full),
                              (err) => setError(formatBillingApiError(err)),
                            )
                          }
                        >
                          Detail
                        </button>
                        {canMutate && !p.isReversed && p.unallocatedAmount > 0 && (
                          <button type="button" className="btn btn-primary billing-btn-sm" onClick={() => void openAllocateModal(p)}>
                            Allocate
                          </button>
                        )}
                        {canMutate && !p.isReversed && (
                          <button type="button" className="btn btn-danger billing-btn-sm" onClick={() => setReverseTarget(p)}>
                            Reverse
                          </button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* Selected Payment Detail */}
      {selectedPayment && (
        <div className="billing-card">
          <div className="billing-card-header">
            <div>
              <h4 className="billing-card-title">Payment <code>{selectedPayment.paymentReference}</code></h4>
              <p className="billing-card-subtitle">
                {selectedPayment.isReversed ? `Reversed: ${selectedPayment.reversalReason}` : `Method: ${String(selectedPayment.paymentMethod)}`}
              </p>
            </div>
            <BillingStatusBadge status={selectedPayment.isReversed ? 'Voided' : 'Active'} />
          </div>
          {selectedPayment.allocations.length === 0 ? (
            <div className="billing-empty" style={{ padding: 12 }}>No allocations recorded on this payment.</div>
          ) : (
            <div className="billing-table-wrap">
              <table className="billing-table">
                <thead>
                  <tr>
                    <th>Invoice ID</th>
                    <th>Allocated Amount</th>
                    <th>Allocated At</th>
                    <th>Status</th>
                  </tr>
                </thead>
                <tbody>
                  {selectedPayment.allocations.map((a) => (
                    <tr key={a.id}>
                      <td><code>{a.invoiceId}</code></td>
                      <td className="billing-num">{formatNullableMoney(a.allocatedAmount, selectedPayment.currency)}</td>
                      <td>{formatUtcDate(a.allocatedAtUtc)}</td>
                      <td><BillingStatusBadge status={a.isReversed ? 'Voided' : 'Applied'} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {/* Customer Statement & Aging */}
      <div className="billing-card">
        <div className="billing-card-header">
          <div>
            <h4 className="billing-card-title">Customer AR Statement &amp; Aging</h4>
            <p className="billing-card-subtitle">Single-currency statement generated server-side (never aggregates distinct currencies).</p>
          </div>
        </div>
        <div className="billing-toolbar">
          <div className="form-field-group" style={{ maxWidth: 120 }}>
            <label className="field-label" htmlFor="stmt-curr">Currency *</label>
            <input id="stmt-curr" className="form-input" maxLength={3} value={statementCurrency} onChange={(e) => setStatementCurrency(e.target.value.toUpperCase())} />
          </div>
          <div className="form-field-group" style={{ maxWidth: 170 }}>
            <label className="field-label" htmlFor="stmt-date">As Of Date (UTC)</label>
            <input id="stmt-date" type="date" className="form-input" value={statementDate} onChange={(e) => setStatementDate(e.target.value)} />
          </div>
          <button
            type="button"
            className="btn btn-primary billing-btn-sm"
            disabled={isBusy}
            onClick={() =>
              void run(
                () => paymentsApi.getStatement({ clientId, currency: statementCurrency, asOfDate: `${statementDate}T23:59:59Z` }),
                (res) => setStatement(res),
                (err) => setError(formatBillingApiError(err)),
              )
            }
          >
            Load Statement
          </button>
        </div>

        {statement && (
          <div className="outbound-form-stack">
            <div className="billing-kpi-row">
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Total Invoiced</div>
                <div className="billing-kpi-value">{formatNullableMoney(statement.totalInvoiced, statement.currency)}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Total Paid</div>
                <div className="billing-kpi-value">{formatNullableMoney(statement.totalPaid, statement.currency)}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Total Credited</div>
                <div className="billing-kpi-value">{formatNullableMoney(statement.totalCredited, statement.currency)}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Outstanding Balance</div>
                <div className="billing-kpi-value">{formatNullableMoney(statement.totalOutstandingBalance, statement.currency)}</div>
              </div>
              <div className="billing-kpi-box">
                <div className="billing-kpi-label">Net Customer Balance</div>
                <div className="billing-kpi-value">{formatNullableMoney(statement.netCustomerBalance, statement.currency)}</div>
              </div>
            </div>

            <div className="billing-kpi-row">
              <div className="billing-kpi-box"><div className="billing-kpi-label">Current</div><div className="billing-kpi-value">{formatNullableMoney(statement.aging.current, statement.currency)}</div></div>
              <div className="billing-kpi-box"><div className="billing-kpi-label">1–30 Days</div><div className="billing-kpi-value">{formatNullableMoney(statement.aging.days1To30, statement.currency)}</div></div>
              <div className="billing-kpi-box"><div className="billing-kpi-label">31–60 Days</div><div className="billing-kpi-value">{formatNullableMoney(statement.aging.days31To60, statement.currency)}</div></div>
              <div className="billing-kpi-box"><div className="billing-kpi-label">61–90 Days</div><div className="billing-kpi-value">{formatNullableMoney(statement.aging.days61To90, statement.currency)}</div></div>
              <div className="billing-kpi-box"><div className="billing-kpi-label">&gt;90 Days</div><div className="billing-kpi-value">{formatNullableMoney(statement.aging.daysOver90, statement.currency)}</div></div>
            </div>
          </div>
        )}
      </div>

      {/* Record Payment Modal */}
      <Modal isOpen={recordOpen} onClose={() => setRecordOpen(false)} title="Record Customer Payment">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (needsRefreshBeforeRetry) return;
            void run(
              () =>
                paymentsApi.record({
                  clientId,
                  paymentReference: payForm.paymentReference.trim(),
                  totalAmount: Number(payForm.totalAmount),
                  paymentMethod: Number(payForm.paymentMethod),
                  paymentDate: `${payForm.paymentDate}T00:00:00Z`,
                  currency: payForm.currency.trim().toUpperCase(),
                  notes: payForm.notes.trim() || null,
                  autoAllocate: payForm.autoAllocate,
                  idempotencyKey: payForm.idempotencyKey,
                }),
              async (created) => {
                setRecordOpen(false);
                setSuccess(`Payment ${created.paymentReference} recorded.`);
                await loadPayments();
              },
              (err) => {
                setError(formatBillingApiError(err));
                if (!(err instanceof Error && 'status' in err)) {
                  setNeedsRefreshBeforeRetry(true);
                }
              },
            );
          }}
          className="outbound-form-stack"
        >
          <div className="billing-grid-2">
            <div className="form-field-group">
              <label className="field-label" htmlFor="pay-ref">Payment Reference *</label>
              <input id="pay-ref" className="form-input" value={payForm.paymentReference} onChange={(e) => setPayForm({ ...payForm, paymentReference: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="pay-amt">Total Amount *</label>
              <input id="pay-amt" type="number" step="0.01" min="0.01" className="form-input" value={payForm.totalAmount} onChange={(e) => setPayForm({ ...payForm, totalAmount: e.target.value })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="pay-method">Method</label>
              <select id="pay-method" className="form-select" value={payForm.paymentMethod} onChange={(e) => setPayForm({ ...payForm, paymentMethod: Number(e.target.value) })}>
                {PAYMENT_METHODS.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="pay-curr">Currency *</label>
              <input id="pay-curr" className="form-input" maxLength={3} value={payForm.currency} onChange={(e) => setPayForm({ ...payForm, currency: e.target.value.toUpperCase() })} required />
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="pay-dt">Payment Date (UTC)</label>
              <input id="pay-dt" type="date" className="form-input" value={payForm.paymentDate} onChange={(e) => setPayForm({ ...payForm, paymentDate: e.target.value })} />
            </div>
          </div>
          <label className="checkbox-label">
            <input type="checkbox" className="form-checkbox" checked={payForm.autoAllocate} onChange={(e) => setPayForm({ ...payForm, autoAllocate: e.target.checked })} />
            Auto-allocate FIFO to open invoices in matching currency
          </label>
          <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
            <button type="button" className="btn btn-secondary" onClick={() => setRecordOpen(false)}>Cancel</button>
            <button type="submit" className="btn btn-primary" disabled={isBusy || needsRefreshBeforeRetry}>
              {isBusy ? 'Recording...' : 'Record Payment'}
            </button>
          </div>
        </form>
      </Modal>

      {/* Allocate Payment Modal */}
      <Modal isOpen={Boolean(allocTarget)} onClose={() => setAllocTarget(null)} title={`Allocate Payment ${allocTarget?.paymentReference ?? ''}`}>
        {eligibleInvoices.length === 0 ? (
          <div className="billing-empty">No eligible open invoices in {allocTarget?.currency} found for allocation.</div>
        ) : (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              if (!allocTarget) return;
              void run(
                () =>
                  paymentsApi.allocate(allocTarget.id, {
                    invoiceId: allocForm.invoiceId,
                    amount: Number(allocForm.amount),
                    notes: allocForm.notes.trim() || null,
                  }),
                async () => {
                  setAllocTarget(null);
                  setSuccess('Payment allocated.');
                  await loadPayments();
                },
                (err) => setError(formatBillingApiError(err)),
              );
            }}
            className="outbound-form-stack"
          >
            <div className="form-field-group">
              <label className="field-label" htmlFor="alloc-inv">Target Invoice *</label>
              <select id="alloc-inv" className="form-select" value={allocForm.invoiceId} onChange={(e) => setAllocForm({ ...allocForm, invoiceId: e.target.value })} required>
                {eligibleInvoices.map((inv) => (
                  <option key={inv.id} value={inv.id}>
                    {inv.invoiceNumber} — Outstanding {formatNullableMoney(inv.outstandingBalance, inv.currency)}
                  </option>
                ))}
              </select>
            </div>
            <div className="form-field-group">
              <label className="field-label" htmlFor="alloc-amt">Amount ({allocTarget?.currency}) *</label>
              <input id="alloc-amt" type="number" step="0.01" min="0.01" className="form-input" value={allocForm.amount} onChange={(e) => setAllocForm({ ...allocForm, amount: e.target.value })} required />
            </div>
            <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setAllocTarget(null)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={isBusy}>Allocate</button>
            </div>
          </form>
        )}
      </Modal>

      {/* Reverse Payment Modal */}
      <ConfirmActionModal
        isOpen={Boolean(reverseTarget)}
        title="Reverse Customer Payment"
        subtitle={reverseTarget?.paymentReference}
        description="Reversing this payment reverses all active invoice allocations and restores invoice outstanding balances. This cannot be undone."
        confirmLabel="Reverse Payment"
        confirmTone="danger"
        requireReason
        reasonLabel="Reversal Reason"
        isBusy={isBusy}
        onCancel={() => setReverseTarget(null)}
        onConfirm={(reason) => {
          if (!reverseTarget || !reason) return;
          void run(
            () => paymentsApi.reverse(reverseTarget.id, reason),
            async () => {
              setReverseTarget(null);
              setSuccess('Payment reversed.');
              await loadPayments();
            },
            (err) => {
              setReverseTarget(null);
              setError(formatBillingApiError(err));
            },
          );
        }}
      />
    </div>
  );
};
