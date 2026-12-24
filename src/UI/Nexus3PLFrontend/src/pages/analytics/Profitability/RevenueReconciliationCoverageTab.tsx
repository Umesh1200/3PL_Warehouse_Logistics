import React, { useEffect, useState } from 'react';
import { AnalyticsMethodologyNotice } from '../../../components/analytics';
import {
  formatMoney,
  getProfitabilityReconciliation,
  type ProfitabilityReconciliationDto,
} from '../../../services/profitabilityAnalyticsApi';

interface RevenueReconciliationCoverageTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  refreshTick: number;
}

export const RevenueReconciliationCoverageTab: React.FC<RevenueReconciliationCoverageTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  refreshTick,
}) => {
  const [data, setData] = useState<ProfitabilityReconciliationDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [retryCount, setRetryCount] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);

    getProfitabilityReconciliation(
      {
        startDateUtc: startDate,
        endDateUtc: endDate,
        facilityId: facilityId || null,
        clientId,
      },
      controller.signal,
    )
      .then((res) => {
        if (!controller.signal.aborted) {
          setData(res);
          setLoading(false);
        }
      })
      .catch((err) => {
        if (!controller.signal.aborted) {
          setError(err instanceof Error ? err.message : 'Failed to load revenue reconciliation.');
          setLoading(false);
        }
      });

    return () => controller.abort();
  }, [facilityId, clientId, startDate, endDate, refreshTick, retryCount]);

  if (loading) {
    return (
      <div className="analytics-loading" data-testid="prof-recon-loading">
        Loading Revenue Reconciliation, AR &amp; Valuation Coverage...
      </div>
    );
  }

  if (error) {
    return (
      <div className="analytics-notice error" data-testid="prof-recon-error">
        <strong>Error loading reconciliation:</strong> {error}
        <button
          type="button"
          className="btn btn-secondary"
          style={{ marginLeft: '1rem' }}
          onClick={() => setRetryCount((c) => c + 1)}
          data-testid="prof-recon-retry"
        >
          Retry
        </button>
      </div>
    );
  }

  if (!data) return null;

  return (
    <div className="analytics-tab-content" data-testid="prof-recon-tab">
      <div className="analytics-card" style={{ marginBottom: '1.25rem' }}>
        <h2 className="analytics-card-title">Revenue, Tax, Credit Notes &amp; AR Reconciliation (Per Currency)</h2>
        {data.currencyReconciliations.length === 0 ? (
          <div className="analytics-empty" data-testid="prof-recon-empty">
            No billing invoices, credit notes, or billable activities found in this period.
          </div>
        ) : (
          <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Revenue Reconciliation Coverage data table">
            <table className="analytics-table" data-testid="prof-reconciliation-table">
              <thead>
                <tr>
                  <th>Currency</th>
                  <th>Posted Subtotal</th>
                  <th>Credit Notes</th>
                  <th>Net Operating Revenue</th>
                  <th>Tax Excluded</th>
                  <th>Unbilled Rated (Excluded)</th>
                  <th>Draft / Voided Excluded</th>
                  <th>Payments Received (AR)</th>
                  <th>Outstanding AR</th>
                </tr>
              </thead>
              <tbody>
                {data.currencyReconciliations.map((r) => (
                  <tr key={r.currencyCode} data-testid={`prof-recon-row-${r.currencyCode}`}>
                    <td><strong>{r.currencyCode}</strong></td>
                    <td>
                      {formatMoney(r.postedInvoiceSubtotalRevenue, r.currencyCode)}
                      <div style={{ fontSize: '0.78rem', opacity: 0.75 }}>{r.issuedInvoiceCount} issued</div>
                    </td>
                    <td>
                      {formatMoney(r.creditNotesDeducted, r.currencyCode)}
                      <div style={{ fontSize: '0.78rem', opacity: 0.75 }}>
                        {r.creditNoteCount} resolved
                        {(r.creditNotesTaxReversed ?? 0) > 0 ? ` • Tax rev: ${formatMoney(r.creditNotesTaxReversed, r.currencyCode)}` : ''}
                        {(r.unresolvedTaxCreditNotesCount ?? 0) > 0 ? ` • Unresolved tax: ${formatMoney(r.unresolvedTaxCreditNotesAmount, r.currencyCode)} (${r.unresolvedTaxCreditNotesCount})` : ''}
                      </div>
                    </td>
                    <td><strong>{formatMoney(r.netOperatingRevenue, r.currencyCode)}</strong></td>
                    <td>{formatMoney(r.taxCollectedExcluded, r.currencyCode)}</td>
                    <td>
                      {formatMoney(r.unbilledRatedActivityRevenue, r.currencyCode)}
                      <div style={{ fontSize: '0.78rem', opacity: 0.75 }}>
                        {r.unbilledRatedActivityCount} unbilled • {r.invoicedActivityExcludedFromUnbilledCount} invoiced excluded
                      </div>
                    </td>
                    <td>
                      Draft: {formatMoney(r.draftInvoiceSubtotalExcluded, r.currencyCode)} ({r.draftInvoiceCount})
                      <div style={{ fontSize: '0.78rem', opacity: 0.75 }}>
                        Voided: {formatMoney(r.voidedInvoiceSubtotalExcluded, r.currencyCode)} ({r.voidedInvoiceCount})
                      </div>
                    </td>
                    <td>{formatMoney(r.paymentsReceivedNotNewRevenue, r.currencyCode)}</td>
                    <td>{formatMoney(r.outstandingReceivablesBalance, r.currencyCode)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      <div className="analytics-card" style={{ marginBottom: '1.25rem' }}>
        <h2 className="analytics-card-title">Valuation Evidence &amp; Coverage Matrix</h2>
        <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Revenue Reconciliation Coverage data table 2">
          <table className="analytics-table" data-testid="prof-coverage-matrix-table">
            <thead>
              <tr>
                <th>Financial Evidence Category</th>
                <th>Coverage Status</th>
                <th>Authoritative Records</th>
                <th>Estimated Records</th>
                <th>Invalid/Missing Currency</th>
                <th>Accounting Notes</th>
              </tr>
            </thead>
            <tbody>
              {data.coverageMatrix.map((row) => (
                <tr key={row.category}>
                  <td><strong>{row.category}</strong></td>
                  <td>
                    <span className={`analytics-badge ${row.status === 'Authoritative' ? 'success' : 'warning'}`}>
                      {row.status}
                    </span>
                  </td>
                  <td>{row.authoritativeRecordCount}</td>
                  <td>{row.estimatedRecordCount}</td>
                  <td>{row.missingOrInvalidCurrencyCount}</td>
                  <td>{row.notes}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      <AnalyticsMethodologyNotice
        title="Anti-Double-Counting & Revenue Recognition Policy"
        methodology={data.antiDoubleCountingNote}
        provenance={`Recognition Basis: ${data.revenueRecognitionBasis}`}
      />
    </div>
  );
};
