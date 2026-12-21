import React, { useEffect, useId, useMemo, useRef, useState } from 'react';
import { Check, ChevronDown, X } from 'lucide-react';
import { Button } from './Button';

export interface SelectOption {
  value: string;
  label: string;
  sublabel?: string;
  meta?: string;
  disabled?: boolean;
}

export interface ComboboxProps {
  id?: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  options: SelectOption[];
  placeholder?: string;
  searchable?: boolean;
  clearable?: boolean;
  disabled?: boolean;
  loading?: boolean;
  error?: string;
  onRetry?: () => void;
}

export const Combobox: React.FC<ComboboxProps> = ({
  id, label, value, onChange, options, placeholder = 'Select…',
  searchable = true, clearable = false, disabled = false, loading = false, error, onRetry,
}) => {
  const autoId = useId();
  const baseId = id || autoId;
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [activeIdx, setActiveIdx] = useState(0);
  const [openUp, setOpenUp] = useState(false);
  const wrapRef = useRef<HTMLDivElement>(null);
  const btnRef = useRef<HTMLButtonElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);

  const selected = options.find((o) => o.value === value);
  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return q ? options.filter((o) => `${o.value} ${o.label} ${o.sublabel || ''}`.toLowerCase().includes(q)) : options;
  }, [options, query]);

  const closeAndRestore = () => {
    setOpen(false);
    setQuery('');
    btnRef.current?.focus();
  };

  const openList = () => {
    if (disabled) return;
    const rect = btnRef.current?.getBoundingClientRect();
    if (rect) setOpenUp(window.innerHeight - rect.bottom < 250 && rect.top > 250);
    setOpen(true);
    setQuery('');
    const selIdx = options.findIndex((o) => o.value === value && !o.disabled);
    setActiveIdx(selIdx >= 0 ? selIdx : 0);
  };

  useEffect(() => {
    if (open && searchable) searchRef.current?.focus();
  }, [open, searchable]);

  useEffect(() => {
    if (!open) return;
    const onDoc = (e: MouseEvent) => { if (!wrapRef.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, [open]);

  const handleKeyDown = (e: React.KeyboardEvent) => {
    if (!open) {
      if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        e.stopPropagation();
        openList();
      }
      return;
    }
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      closeAndRestore();
    } else if (e.key === 'ArrowDown') {
      e.preventDefault();
      e.stopPropagation();
      setActiveIdx((i) => Math.min(Math.max(0, filtered.length - 1), i + 1));
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      e.stopPropagation();
      setActiveIdx((i) => Math.max(0, i - 1));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      e.stopPropagation();
      const target = filtered[activeIdx];
      if (target && !target.disabled) {
        onChange(target.value);
        closeAndRestore();
      }
    }
  };

  return (
    <div ref={wrapRef} className="ui-cb" onKeyDown={handleKeyDown}>
      <button
        ref={btnRef}
        id={baseId}
        type="button"
        className="ui-cb-btn"
        aria-label={label}
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={`${baseId}-list`}
        disabled={disabled}
        onClick={() => (open ? closeAndRestore() : openList())}
      >
        {selected ? (
          <span style={{ flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
            {selected.label}
          </span>
        ) : (
          <span className="ui-cb-ph" style={{ flex: 1 }}>{placeholder}</span>
        )}
        {clearable && selected && !disabled && (
          <span
            role="button"
            tabIndex={0}
            aria-label={`Clear ${label}`}
            className="ui-cb-chip-x"
            onClick={(e) => { e.stopPropagation(); onChange(''); }}
            onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.stopPropagation(); onChange(''); } }}
          >
            <X size={13} />
          </span>
        )}
        <span className="ui-cb-caret" aria-hidden="true"><ChevronDown size={14} /></span>
      </button>
      {open && (
        <div className={`ui-cb-pop ${openUp ? 'is-up' : ''}`.trim()}>
          {searchable && (
            <div className="ui-cb-search">
              <input
                ref={searchRef}
                type="text"
                className="ui-input"
                value={query}
                placeholder="Search by code or name…"
                aria-label={`Filter ${label}`}
                aria-activedescendant={filtered[activeIdx] ? `${baseId}-opt-${activeIdx}` : undefined}
                onChange={(e) => { setQuery(e.target.value); setActiveIdx(0); }}
              />
            </div>
          )}
          <div id={`${baseId}-list`} role="listbox" aria-label={label} className="ui-cb-opts">
            {loading ? (
              <div className="ui-cb-empty">Loading options…</div>
            ) : error ? (
              <div className="ui-cb-empty">
                <div style={{ color: 'var(--ds-status-danger-text)', marginBottom: 6 }}>{error}</div>
                {onRetry && <Button size="sm" variant="secondary" onClick={onRetry}>Retry</Button>}
              </div>
            ) : filtered.length === 0 ? (
              <div className="ui-cb-empty">No matching options</div>
            ) : (
              filtered.map((opt, idx) => {
                const isSel = opt.value === value;
                const isAct = idx === activeIdx;
                return (
                  <div
                    key={opt.value}
                    id={`${baseId}-opt-${idx}`}
                    role="option"
                    aria-selected={isSel}
                    aria-disabled={opt.disabled || undefined}
                    className={`ui-cb-opt ${isSel ? 'is-selected' : ''} ${isAct ? 'is-active' : ''} ${opt.disabled ? 'is-disabled' : ''}`.trim()}
                    onMouseEnter={() => setActiveIdx(idx)}
                    onClick={() => { if (!opt.disabled) { onChange(opt.value); closeAndRestore(); } }}
                  >
                    <div>
                      <span>{opt.label}</span>
                      {opt.sublabel && <span className="ui-cb-opt-sub">{opt.sublabel}</span>}
                    </div>
                    {isSel && <Check size={14} aria-hidden="true" />}
                  </div>
                );
              })
            )}
          </div>
        </div>
      )}
    </div>
  );
};

export const Select: React.FC<Omit<ComboboxProps, 'searchable'>> = (props) => (
  <Combobox {...props} searchable={false} />
);

export interface MultiSelectProps {
  id?: string;
  label: string;
  values: string[];
  onChange: (values: string[]) => void;
  options: SelectOption[];
  placeholder?: string;
  disabled?: boolean;
}

export const MultiSelect: React.FC<MultiSelectProps> = ({
  id, label, values, onChange, options, placeholder = 'Select one or more…', disabled = false,
}) => {
  const autoId = useId();
  const baseId = id || autoId;
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const wrapRef = useRef<HTMLDivElement>(null);
  const selected = options.filter((o) => values.includes(o.value));
  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return q ? options.filter((o) => `${o.value} ${o.label}`.toLowerCase().includes(q)) : options;
  }, [options, query]);

  useEffect(() => {
    if (!open) return;
    const onDoc = (e: MouseEvent) => { if (!wrapRef.current?.contains(e.target as Node)) setOpen(false); };
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', onDoc);
    document.addEventListener('keydown', onKey);
    return () => { document.removeEventListener('mousedown', onDoc); document.removeEventListener('keydown', onKey); };
  }, [open]);

  const toggle = (val: string) => onChange(values.includes(val) ? values.filter((x) => x !== val) : [...values, val]);

  return (
    <div ref={wrapRef} className="ui-cb">
      <button
        id={baseId}
        type="button"
        className="ui-cb-btn"
        aria-label={label}
        aria-haspopup="listbox"
        aria-expanded={open}
        disabled={disabled}
        onClick={() => setOpen((o) => !o)}
      >
        {selected.length === 0 ? (
          <span className="ui-cb-ph">{placeholder}</span>
        ) : (
          selected.map((o) => (
            <span key={o.value} className="ui-cb-chip">
              {o.label}
              <span
                role="button"
                tabIndex={0}
                aria-label={`Remove ${o.label}`}
                className="ui-cb-chip-x"
                onClick={(e) => { e.stopPropagation(); toggle(o.value); }}
                onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.stopPropagation(); toggle(o.value); } }}
              >
                ×
              </span>
            </span>
          ))
        )}
        <span className="ui-cb-caret" aria-hidden="true"><ChevronDown size={14} /></span>
      </button>
      {open && (
        <div className="ui-cb-pop">
          <div className="ui-cb-search">
            <input type="text" className="ui-input" value={query} placeholder="Filter options…" aria-label={`Filter ${label}`} onChange={(e) => setQuery(e.target.value)} />
          </div>
          <div role="listbox" aria-multiselectable="true" aria-label={label} className="ui-cb-opts">
            {filtered.map((o) => {
              const isSel = values.includes(o.value);
              return (
                <div
                  key={o.value}
                  role="option"
                  aria-selected={isSel}
                  className={`ui-cb-opt ${isSel ? 'is-selected' : ''} ${o.disabled ? 'is-disabled' : ''}`.trim()}
                  onClick={() => { if (!o.disabled) toggle(o.value); }}
                >
                  <span>{o.label}</span>
                  {isSel && <Check size={14} aria-hidden="true" />}
                </div>
              );
            })}
          </div>
        </div>
      )}
    </div>
  );
};

/* === Async Combobox with AbortController & Stale-Response Protection === */
export const AsyncCombobox: React.FC<{
  id?: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  loader: (query: string, signal: AbortSignal) => Promise<SelectOption[]>;
  placeholder?: string;
}> = ({ id, label, value, onChange, loader, placeholder = 'Type to search…' }) => {
  const [options, setOptions] = useState<SelectOption[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | undefined>();
  const seqRef = useRef(0);
  const abortRef = useRef<AbortController | null>(null);

  const runLoad = async (q: string) => {
    abortRef.current?.abort();
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    const mySeq = ++seqRef.current;
    setLoading(true);
    setError(undefined);
    try {
      const next = await loader(q, ctrl.signal);
      if (mySeq !== seqRef.current) return; // stale response discarded
      setOptions(next);
    } catch (err) {
      if ((err as Error).name === 'AbortError' || mySeq !== seqRef.current) return;
      setError((err as Error).message || 'Lookup failed');
    } finally {
      if (mySeq === seqRef.current) setLoading(false);
    }
  };

  useEffect(() => {
    void runLoad('');
    return () => abortRef.current?.abort();
  }, []);

  return (
    <Combobox
      id={id}
      label={label}
      value={value}
      onChange={onChange}
      options={options}
      placeholder={placeholder}
      loading={loading}
      error={error}
      onRetry={() => void runLoad('')}
    />
  );
};

export interface LocationNode { value: string; path: string; zone: string; }
export const HierarchicalLocationSelect: React.FC<{
  label?: string;
  value: string;
  onChange: (val: string) => void;
  locations: LocationNode[];
}> = ({ label = 'Warehouse location', value, onChange, locations }) => (
  <Combobox
    label={label}
    value={value}
    onChange={onChange}
    placeholder="Warehouse → Zone → Bin"
    options={locations.map((l) => ({ value: l.value, label: l.path, sublabel: l.zone }))}
  />
);

export const FacilitySelector: React.FC<Omit<ComboboxProps, 'label'> & { label?: string }> = (props) => (
  <Combobox {...props} label={props.label || 'Facility'} placeholder="Select facility…" />
);
export const ClientSelector: React.FC<Omit<ComboboxProps, 'label'> & { label?: string }> = (props) => (
  <Combobox {...props} label={props.label || 'Client'} placeholder="Select client…" />
);
export const CountryCurrencySelector: React.FC<Omit<ComboboxProps, 'label'> & { label?: string }> = (props) => (
  <Combobox {...props} label={props.label || 'Country / Currency'} placeholder="Select country or currency…" />
);
