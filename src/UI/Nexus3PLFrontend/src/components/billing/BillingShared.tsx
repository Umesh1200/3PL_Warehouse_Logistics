import React, { useCallback, useEffect, useRef, useState } from 'react';
import { StatusBadge } from '../common/StatusBadge';
import { Modal } from '../common/Modal';
import { ApiError } from '../../services/apiClient';
import { normalizeEnumLabel } from '../../utils/billingFormatters';

/**
 * Tracks the active (scopeGeneration, clientId, facilityId) tuple across async boundaries.
 * Request abortion alone is insufficient; every state mutation after an await must verify
 * isCurrentScope(...) before updating component state.
 */
export function useScopeGuard(
  scopeGeneration: number,
  clientId: string | null,
  facilityId?: string | null,
) {
  const ref = useRef({ scopeGeneration, clientId, facilityId: facilityId ?? null });
  ref.current = { scopeGeneration, clientId, facilityId: facilityId ?? null };

  const capture = useCallback(
    () => ({
      scopeGeneration: ref.current.scopeGeneration,
      clientId: ref.current.clientId,
      facilityId: ref.current.facilityId,
    }),
    [],
  );

  const isCurrent = useCallback(
    (snap: { scopeGeneration: number; clientId: string | null; facilityId: string | null }) =>
      ref.current.scopeGeneration === snap.scopeGeneration &&
      ref.current.clientId === snap.clientId &&
      ref.current.facilityId === snap.facilityId,
    [],
  );

  return { capture, isCurrent };
}

export function isAmbiguousMutationError(err: unknown): boolean {
  if (err instanceof DOMException && err.name === 'AbortError') return false;
  if (err instanceof ApiError) {
    // 4xx responses have deterministic server rejection; 5xx/network errors are ambiguous
    return err.status >= 500;
  }
  return true;
}

const memoryBillingStore = new Map<string, string>();

export function readPersistedBillingState(key: string): string | null {
  try {
    if (typeof window !== 'undefined' && window.sessionStorage) {
      return window.sessionStorage.getItem(key);
    }
  } catch {
    // Fallback to in-memory store when sessionStorage is restricted
  }
  return memoryBillingStore.get(key) ?? null;
}

export function writePersistedBillingState(key: string, value: string | null): void {
  try {
    if (typeof window !== 'undefined' && window.sessionStorage) {
      if (value === null) {
        window.sessionStorage.removeItem(key);
      } else {
        window.sessionStorage.setItem(key, value);
      }
      return;
    }
  } catch {
    // Fallback to in-memory store when sessionStorage is restricted
  }
  if (value === null) {
    memoryBillingStore.delete(key);
  } else {
    memoryBillingStore.set(key, value);
  }
}

/**
 * Synchronous single-flight mutation guard + scope-generation check + ambiguous-outcome retry lock.
 * When an ambiguous (5xx/network) failure occurs on a material financial mutation, retry remains
 * locked (persisted per scope in sessionStorage across tab unmounts, scope switches, and route navigation)
 * until an authoritative refresh succeeds (never cleared at refresh start or on failed refresh).
 */
export function useSingleFlight(
  scopeGeneration?: number,
  clientId?: string | null,
  facilityId?: string | null,
  lockNamespace = 'default',
) {
  const lockRef = useRef(false);
  const storageKey = `nexus:billing:ambiguous:${lockNamespace}:${clientId ?? 'none'}:${facilityId ?? 'all'}`;
  const [ambiguousLock, setAmbiguousLock] = useState<boolean>(
    () => readPersistedBillingState(storageKey) === '1',
  );
  const [isBusy, setIsBusy] = useState(false);

  const scopeRef = useRef({
    scopeGeneration: scopeGeneration ?? 0,
    clientId: clientId ?? null,
    facilityId: facilityId ?? null,
    storageKey,
  });
  scopeRef.current = {
    scopeGeneration: scopeGeneration ?? 0,
    clientId: clientId ?? null,
    facilityId: facilityId ?? null,
    storageKey,
  };

  useEffect(() => {
    setAmbiguousLock(readPersistedBillingState(storageKey) === '1');
  }, [storageKey]);

  const run = useCallback(
    async <T,>(
      fn: () => Promise<T>,
      onSuccess?: (result: T) => void | Promise<void>,
      onError?: (err: unknown) => void,
      options?: { blockIfAmbiguous?: boolean; trackAmbiguity?: boolean },
    ): Promise<T | undefined> => {
      if (lockRef.current) return undefined;
      if (options?.blockIfAmbiguous && ambiguousLock) return undefined;

      lockRef.current = true;
      setIsBusy(true);
      const captured = { ...scopeRef.current };
      const stillCurrent = () =>
        scopeRef.current.scopeGeneration === captured.scopeGeneration &&
        scopeRef.current.clientId === captured.clientId &&
        scopeRef.current.facilityId === captured.facilityId;

      try {
        const result = await fn();
        if (stillCurrent()) {
          if (options?.trackAmbiguity) {
            writePersistedBillingState(captured.storageKey, null);
            setAmbiguousLock(false);
          }
          if (onSuccess) await onSuccess(result);
        } else if (options?.trackAmbiguity) {
          writePersistedBillingState(captured.storageKey, null);
        }
        return result;
      } catch (err) {
        if (options?.trackAmbiguity && isAmbiguousMutationError(err)) {
          writePersistedBillingState(captured.storageKey, '1');
          if (stillCurrent()) {
            setAmbiguousLock(true);
          }
        }
        if (stillCurrent() && onError) {
          onError(err);
        }
        return undefined;
      } finally {
        lockRef.current = false;
        setIsBusy(false);
      }
    },
    [ambiguousLock],
  );

  const clearAmbiguousOnAuthoritativeRefresh = useCallback(() => {
    writePersistedBillingState(scopeRef.current.storageKey, null);
    setAmbiguousLock(false);
  }, []);

  return { isBusy, ambiguousLock, run, clearAmbiguousOnAuthoritativeRefresh };
}

const STATUS_TONE_MAP: Record<string, 'success' | 'warning' | 'danger' | 'info' | 'primary' | 'secondary'> = {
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
  TaxResolved: 'success',
  ReadyForDispatch: 'info',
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
  TaxUnresolved: 'warning',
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
  labelOverride?: string;
}> = ({ status, numericMap, labelOverride }) => {
  const label = normalizeEnumLabel(status, numericMap);
  const tone = STATUS_TONE_MAP[label] ?? 'secondary';
  return <StatusBadge label={labelOverride ?? label} variant={tone} />;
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
  boundContextKey?: string;
  onCancel: () => void;
  onConfirm: (reason?: string, capturedContextKey?: string) => void;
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
  boundContextKey,
  onCancel,
  onConfirm,
}) => {
  const [reason, setReason] = useState('');
  const [err, setErr] = useState('');
  const descriptor = `${title}\u0000${subtitle ?? ''}\u0000${confirmLabel}`;
  const openedKeyRef = useRef<string | undefined>(boundContextKey);
  const openedDescriptorRef = useRef<string>(descriptor);
  const latestBoundKeyRef = useRef<string | undefined>(boundContextKey);
  const latestDescriptorRef = useRef<string>(descriptor);
  latestBoundKeyRef.current = boundContextKey;
  latestDescriptorRef.current = descriptor;
  const wasOpenRef = useRef(false);

  // R03 / MDM-3.7: Capture immutable opening context strictly on false -> true open transition.
  // Never recapture when title, subtitle, parameters, or target change while already open.
  useEffect(() => {
    if (isOpen && !wasOpenRef.current) {
      setReason('');
      setErr('');
      openedKeyRef.current = latestBoundKeyRef.current;
      openedDescriptorRef.current = latestDescriptorRef.current;
    }
    wasOpenRef.current = isOpen;
  }, [isOpen]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const currentKey = latestBoundKeyRef.current;
    if (
      (currentKey !== undefined && openedKeyRef.current !== currentKey) ||
      openedDescriptorRef.current !== latestDescriptorRef.current
    ) {
      setErr('Scope or target parameters changed while confirmation was open. Please reopen to confirm.');
      return;
    }
    if (requireReason && !reason.trim()) {
      setErr(`${reasonLabel} is required.`);
      return;
    }
    setErr('');
    onConfirm(reason.trim() || undefined, openedKeyRef.current);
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
        <p style={{ margin: 0, fontSize: '0.9rem', color: 'var(--ds-text-primary, #0f172a)' }}>{description}</p>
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
        {!requireReason && err && <span className="field-error-msg">{err}</span>}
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
