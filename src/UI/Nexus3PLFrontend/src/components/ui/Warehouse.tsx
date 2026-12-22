import React, { forwardRef } from 'react';
import { ScanBarcode } from 'lucide-react';
import { Badge, type Tone } from './Display';
import { TextInput, type TextInputProps } from './Inputs';

export interface BarcodeInputProps extends Omit<TextInputProps, 'type'> {
  onScanSubmit?: (code: string) => void;
  onEmptySubmit?: () => void;
}

/**
 * Scanner-friendly input: prevents accidental parent form submission on Enter,
 * rejects empty/whitespace scans, and keeps focus ready for repeated scanning.
 */
export const BarcodeInput = forwardRef<HTMLInputElement, BarcodeInputProps>(
  ({ onScanSubmit, onEmptySubmit, onKeyDown, className = '', ...rest }, ref) => (
    <div className={`ui-input-wrap ${className}`.trim()}>
      <span className="ui-input-ico" aria-hidden="true"><ScanBarcode size={15} /></span>
      <TextInput
        ref={ref}
        type="text"
        autoComplete="off"
        inputMode="text"
        className="ds-mono"
        onKeyDown={(e) => {
          if (e.key === 'Enter') {
            e.preventDefault();
            e.stopPropagation();
            const code = (e.currentTarget as HTMLInputElement).value.trim();
            if (!code) {
              onEmptySubmit?.();
            } else {
              onScanSubmit?.(code);
            }
          }
          onKeyDown?.(e);
        }}
        {...rest}
      />
    </div>
  ),
);
BarcodeInput.displayName = 'BarcodeInput';

export const QuantityUom: React.FC<{ value: number | null | undefined; uom: string; unavailableLabel?: string }> = ({
  value, uom, unavailableLabel = 'Unavailable',
}) => {
  const valid = typeof value === 'number' && Number.isFinite(value);
  return (
    <span className="ds-tabular">
      {valid ? `${value.toLocaleString()} ${uom}` : `${unavailableLabel} (${uom})`}
    </span>
  );
};

export const CurrencyAmount: React.FC<{ amount: number | null | undefined; currency: string; decimals?: number }> = ({
  amount, currency, decimals = 2,
}) => {
  if (typeof amount !== 'number' || !Number.isFinite(amount)) {
    return <span className="ui-hint">Unavailable ({currency})</span>;
  }
  const neg = amount < 0;
  const formatted = `${currency} ${neg ? '-' : ''}${Math.abs(amount).toLocaleString(undefined, {
    minimumFractionDigits: decimals,
    maximumFractionDigits: decimals,
  })}`;
  return (
    <span className="ds-tabular" style={{ color: neg ? 'var(--ds-status-danger-text)' : undefined }}>
      {formatted}
    </span>
  );
};

/**
 * Distinguishes date-only calendar values ("YYYY-MM-DD") from UTC instants ("...T...Z").
 * Preserves date-only semantics without timezone shift, formats instants in facility timezone,
 * and displays supplied verified Bikram Sambat values without fabricating conversions.
 */
export const LocalizedDate: React.FC<{ iso: string; timezone?: string; bikramSambat?: string }> = ({
  iso, timezone, bikramSambat,
}) => {
  const isDateOnly = /^\d{4}-\d{2}-\d{2}$/.test(iso.trim());
  let formatted = iso;
  if (!isDateOnly) {
    const dt = new Date(iso);
    if (!Number.isNaN(dt.getTime())) {
      try {
        formatted = new Intl.DateTimeFormat('en-CA', {
          year: 'numeric',
          month: '2-digit',
          day: '2-digit',
          hour: '2-digit',
          minute: '2-digit',
          hour12: false,
          ...(timezone ? { timeZone: timezone } : {}),
        }).format(dt);
      } catch {
        formatted = iso;
      }
    }
  }
  return (
    <span className="ds-tabular" title={timezone}>
      {formatted}{bikramSambat ? ` · ${bikramSambat}` : ''}{timezone ? ` (${timezone})` : ''}
    </span>
  );
};

export type EvidenceKind = 'live' | 'zero' | 'unavailable' | 'restricted' | 'stale' | 'partial' | 'estimated' | 'unverified';
const EVIDENCE_MAP: Record<EvidenceKind, { label: string; tone: Tone }> = {
  live: { label: 'Live', tone: 'success' },
  zero: { label: 'Verified Zero', tone: 'info' },
  unavailable: { label: 'Unavailable', tone: 'neutral' },
  restricted: { label: 'Restricted', tone: 'neutral' },
  stale: { label: 'Stale', tone: 'warning' },
  partial: { label: 'Partial', tone: 'warning' },
  estimated: { label: 'Estimated', tone: 'info' },
  unverified: { label: 'Unverified', tone: 'warning' },
};

export const EvidenceBadge: React.FC<{ kind: EvidenceKind; label?: string }> = ({ kind, label }) => {
  const cfg = EVIDENCE_MAP[kind];
  return <Badge tone={cfg.tone} dot>{label || cfg.label}</Badge>;
};

export const KpiValue: React.FC<{
  label: string;
  value: string | number | null | undefined;
  sublabel?: string;
  evidence?: EvidenceKind;
}> = ({ label, value, sublabel, evidence }) => {
  let display: string;
  if (evidence === 'restricted') {
    display = 'Restricted'; // Never expose restricted amount even if passed!
  } else if (evidence === 'unavailable' || value === null || value === undefined || (typeof value === 'number' && !Number.isFinite(value))) {
    display = '—';
  } else if (typeof value === 'number') {
    display = value.toLocaleString();
  } else {
    display = value;
  }

  return (
    <div className="ui-kpi">
      <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 6 }}>
        <span className="ui-kpi-lbl">{label}</span>
        {evidence && <EvidenceBadge kind={evidence} />}
      </div>
      <span className="ui-kpi-val">{display}</span>
      {sublabel && <span className="ui-kpi-sub">{evidence === 'restricted' ? 'Insufficient permission' : sublabel}</span>}
    </div>
  );
};
