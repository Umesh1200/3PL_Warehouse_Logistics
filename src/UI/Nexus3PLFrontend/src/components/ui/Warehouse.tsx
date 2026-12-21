import React, { forwardRef } from 'react';
import { ScanBarcode } from 'lucide-react';
import { Badge, type Tone } from './Display';
import { TextInput, type TextInputProps } from './Inputs';

export interface BarcodeInputProps extends Omit<TextInputProps, 'type'> {
  onScanSubmit?: (code: string) => void;
}

export const BarcodeInput = forwardRef<HTMLInputElement, BarcodeInputProps>(
  ({ onScanSubmit, onKeyDown, className = '', ...rest }, ref) => (
    <div className={`ui-input-wrap ${className}`.trim()}>
      <span className="ui-input-ico" aria-hidden="true"><ScanBarcode size={15} /></span>
      <TextInput
        ref={ref}
        type="text"
        autoComplete="off"
        inputMode="text"
        className="ds-mono"
        onKeyDown={(e) => {
          if (e.key === 'Enter' && onScanSubmit) {
            e.preventDefault();
            onScanSubmit((e.currentTarget as HTMLInputElement).value.trim());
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
}) => (
  <span className="ds-tabular">
    {value === null || value === undefined ? unavailableLabel : `${value.toLocaleString()} ${uom}`}
  </span>
);

export const CurrencyAmount: React.FC<{ amount: number | null | undefined; currency: string; decimals?: number }> = ({
  amount, currency, decimals = 2,
}) => {
  if (amount === null || amount === undefined) {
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

export const LocalizedDate: React.FC<{ iso: string; timezone?: string; bikramSambat?: string }> = ({
  iso, timezone, bikramSambat,
}) => (
  <span className="ds-tabular" title={timezone}>
    {iso}{bikramSambat ? ` · ${bikramSambat}` : ''}{timezone ? ` (${timezone})` : ''}
  </span>
);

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
}> = ({ label, value, sublabel, evidence }) => (
  <div className="ui-kpi">
    <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 6 }}>
      <span className="ui-kpi-lbl">{label}</span>
      {evidence && <EvidenceBadge kind={evidence} />}
    </div>
    <span className="ui-kpi-val">
      {value === null || value === undefined ? '—' : typeof value === 'number' ? value.toLocaleString() : value}
    </span>
    {sublabel && <span className="ui-kpi-sub">{sublabel}</span>}
  </div>
);
