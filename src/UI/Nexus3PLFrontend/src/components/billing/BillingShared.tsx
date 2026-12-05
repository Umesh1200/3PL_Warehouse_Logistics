import React, { useCallback, useRef, useState } from 'react';
import { StatusBadge } from '../common/StatusBadge';
import { Modal } from '../common/Modal';
import { normalizeEnumLabel } from '../../utils/billingFormatters';

/**
 * Synchronous single-flight mutation guard + scope-generation check.
 * Prevents double-submit on rapid clicks and drops stale callbacks after scope changes.
 */
export function useSingleFlight(scopeGeneration?: number) {
  const lockRef = useRef(false);
  const [isBusy, setIsBusy] = useState(false);
  const genRef = useRef(scopeGeneration ?? 0);
  genRef.current = scopeGeneration ?? 0;

  const run = useCallback(
    async <T,>(
      fn: () => Promise<T>,
      onSuccess?: (result: T) => void | Promise<void>,
      onError?: (err: unknown) => void,
    ): Promise<T | undefined> => {
      if (lockRef.current) return undefined;
      lockRef.current = true;
      setIsBusy(true);
      const capturedGen = genRef.current;
      try {
        const result = await fn();
        if (genRef.current === capturedGen && onSuccess) {
          await onSuccess(result);
        }
        return result;
      } catch (err) {
        if (genRef.current === capturedGen && onError) {
          onError(err);
        }
        return undefined;
      } finally {
        lockRef.current = false;
        setIsBusy(false);
      }
    },
    [],
  );

  return { isBusy, run };
}

const STATUS_TONE_MAP: Record<string, 'success' | 'warning' | 'danger' | 'info' | 'primary' | 'secondary'> = {
  // Active / Positive
  Active: 'success',
  Open: 'info',
  Rated: 'info',
  Approved: 'info',
  Issued: 'primary',
  Paid: 'success',
  Applied: 'success',
  Accepted: 'success',
  Resolved: 'success',
  Ready: 'success',
  ReadyForDispatch: 'info',
  VerifiedApproved: 'success',
  // Pending / Hold / Warning
  Draft: 'secondary',
  PendingRating: 'warning',
  PartiallyPaid: 'warning',
  Locked: 'warning',
  Disputed: 'warning',
  Submitted: 'warning',
  UnderReview: 'info',
  QueuedPendingConnector: 'info',
  OnHold: 'warning',
  Incomplete: 'warning',
  // Terminal / Negative
  Voided: 'danger',
  Cancelled: 'danger',
  Rejected: 'danger',
  Archived: 'secondary',
  Closed: 'secondary',
  Superceded: 'secondary',
  Superseded: 'secondary',
  NotApplicable: 'secondary',
  Invoiced: 'success',
  Waived: 'secondary',
};

export const BillingStatusBadge: React.FC<{
  status: string | number | null | undefined;
  numericMap?: Record<number, string>;
}> = ({ status, numericMap }) => {
  const label = normalizeEnumLabel(status, numericMap);
  const tone = STATUS_TONE_MAP[label] ?? 'secondary';
  return <StatusBadge label={label} variant={tone} />;
};

export const BillingAlert: React.FC<{
  tone: 'error' | 'warning' | 'success' | 'info';
  message: string | null | undefined;
  onDismiss?: () => void;
}> = ({ tone, message, onDismiss }) => {
  if (!message) return null;
  return (
    <div className={`billing-alert billing-alert-${tone}`} role={tone === 'error' ? 'alert' : 'status'}>
      <span>{message}</span>
      {onDismiss && (
        <button type="button" className="btn btn-secondary billing-btn-sm" onClick={onDismiss} aria-label="Dismiss message">
          Dismiss
        </button>
      )}
    </div>
  );
};

export interface ConfirmActionModalProps {
  isOpen: boolean;
  title: string;
  subtitle?: string;
  description: string;
  confirmLabel: string;
  confirmTone?: 'primary' | 'danger';
  requireReason?: boolean;
  reasonLabel?: string;
  isBusy?: boolean;
  onCancel: () => void;
  onConfirm: (reason?: string) => void;
}

export const ConfirmActionModal: React.FC<ConfirmActionModalProps> = ({
  isOpen,
  title,
  subtitle,
  description,
  confirmLabel,
  confirmTone = 'primary',
  requireReason = false,
  reasonLabel = 'Reason',
  isBusy = false,
  onCancel,
  onConfirm,
}) => {
  const [reason, setReason] = useState('');
  const [err, setErr] = useState('');

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (requireReason && !reason.trim()) {
      setErr(`${reasonLabel} is required.`);
      return;
    }
    setErr('');
    onConfirm(reason.trim() || undefined);
  };

  return (
    <Modal
      isOpen={isOpen}
      onClose={onCancel}
      title={title}
      subtitle={subtitle}
      maxWidth="500px"
    >
      <form onSubmit={handleSubmit} className="outbound-form-stack">
        <p style={{ margin: 0, fontSize: '0.9rem', color: 'var(--text-main)' }}>{description}</p>
        {requireReason && (
          <div className="form-field-group">
            <label className="field-label" htmlFor="confirm-action-reason">
              {reasonLabel} <span className="required-star">*</span>
            </label>
            <textarea
              id="confirm-action-reason"
              className={`form-textarea ${err ? 'input-error' : ''}`}
              rows={3}
              value={reason}
              onChange={(e) => {
                setReason(e.target.value);
                if (err) setErr('');
              }}
              placeholder={`Enter ${reasonLabel.toLowerCase()}...`}
            />
            {err && <span className="field-error-msg">{err}</span>}
          </div>
        )}
        <div className="modal-footer" style={{ padding: 0, borderTop: 'none' }}>
          <button type="button" className="btn btn-secondary" onClick={onCancel} disabled={isBusy}>
            Cancel
          </button>
          <button
            type="submit"
            className={`btn ${confirmTone === 'danger' ? 'btn-danger' : 'btn-primary'}`}
            disabled={isBusy}
          >
            {isBusy ? 'Processing...' : confirmLabel}
          </button>
        </div>
      </form>
    </Modal>
  );
};
