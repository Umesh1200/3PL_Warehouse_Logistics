import React, { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { Check, ChevronDown, ChevronRight, X } from 'lucide-react';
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
  onSearchChange?: (query: string) => void;
  emptyText?: string;
  required?: boolean;
  'aria-invalid'?: boolean | 'true' | 'false';
  'aria-required'?: boolean | 'true' | 'false';
  'aria-describedby'?: string;
}

function findNextEnabled(list: SelectOption[], start: number, dir: 1 | -1): number {
  if (!list.length) return -1;
  let idx = start;
  for (let steps = 0; steps < list.length; steps += 1) {
    idx = (idx + dir + list.length) % list.length;
    if (!list[idx].disabled) return idx;
  }
  return -1;
}

function findEdgeEnabled(list: SelectOption[], fromStart: boolean): number {
  if (!list.length) return -1;
  if (fromStart) return list.findIndex((o) => !o.disabled);
  for (let i = list.length - 1; i >= 0; i -= 1) {
    if (!list[i].disabled) return i;
  }
  return -1;
}

export const Combobox: React.FC<ComboboxProps> = ({
  id, label, value, onChange, options, placeholder = 'Select…',
  searchable = true, clearable = false, disabled = false, loading = false, error, onRetry,
  onSearchChange, emptyText = 'No matching options', required,
  'aria-invalid': ariaInvalid, 'aria-required': ariaRequired, 'aria-describedby': ariaDescribedBy,
}) => {
  const autoId = useId();
  const baseId = id || autoId;
  const listId = `${baseId}-list`;
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [activeIdx, setActiveIdx] = useState(0);
  const [openUp, setOpenUp] = useState(false);
  const [announcement, setAnnouncement] = useState('');
  const wrapRef = useRef<HTMLDivElement>(null);
  const btnRef = useRef<HTMLButtonElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const optRefs = useRef<Array<HTMLDivElement | null>>([]);
  const typeaheadRef = useRef<{ buf: string; timer: ReturnType<typeof setTimeout> | null }>({ buf: '', timer: null });

  const selected = options.find((o) => o.value === value);
  const filtered = useMemo(() => {
    if (onSearchChange) return options; // server-filtered
    const q = query.trim().toLowerCase();
    return q ? options.filter((o) => `${o.value} ${o.label} ${o.sublabel || ''}`.toLowerCase().includes(q)) : options;
  }, [options, query, onSearchChange]);

  const closeAndRestore = useCallback((restoreFocus = true) => {
    setOpen(false);
    setQuery('');
    if (onSearchChange) onSearchChange('');
    if (restoreFocus) btnRef.current?.focus();
  }, [onSearchChange]);

  const openList = () => {
    if (disabled) return;
    const rect = btnRef.current?.getBoundingClientRect();
    if (rect) setOpenUp(window.innerHeight - rect.bottom < 260 && rect.top > 260);
    setOpen(true);
    setQuery('');
    const selIdx = options.findIndex((o) => o.value === value && !o.disabled);
    setActiveIdx(selIdx >= 0 ? selIdx : Math.max(0, findEdgeEnabled(options, true)));
  };

  useEffect(() => {
    if (open && searchable) searchRef.current?.focus();
  }, [open, searchable]);

  useEffect(() => {
    if (!open) return;
    setAnnouncement(loading ? 'Loading options' : error ? error : `${filtered.length} options available`);
  }, [open, loading, error, filtered.length]);

  useEffect(() => {
    if (open && activeIdx >= 0) {
      optRefs.current[activeIdx]?.scrollIntoView?.({ block: 'nearest' });
    }
  }, [open, activeIdx]);

  useEffect(() => {
    if (!open) return;
    const onDoc = (e: MouseEvent) => { if (!wrapRef.current?.contains(e.target as Node)) closeAndRestore(false); };
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, [open, closeAndRestore]);

  useEffect(() => () => { if (typeaheadRef.current.timer) clearTimeout(typeaheadRef.current.timer); }, []);

  const commit = (opt: SelectOption | undefined) => {
    if (!opt || opt.disabled || loading || error) return;
    onChange(opt.value);
    setAnnouncement(`Selected ${opt.label}`);
    closeAndRestore(true);
  };

  const handleKeyDown = (e: React.KeyboardEvent) => {
    if (!open) {
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        e.stopPropagation();
        openList();
      }
      return;
    }
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      e.nativeEvent.stopImmediatePropagation();
      closeAndRestore(true);
    } else if (e.key === 'Tab') {
      // Allow focus to move naturally while dismissing popup
      closeAndRestore(false);
    } else if (e.key === 'ArrowDown') {
      e.preventDefault();
      e.stopPropagation();
      setActiveIdx((i) => {
        const next = findNextEnabled(filtered, i, 1);
        return next >= 0 ? next : i;
      });
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      e.stopPropagation();
      setActiveIdx((i) => {
        const next = findNextEnabled(filtered, i, -1);
        return next >= 0 ? next : i;
      });
    } else if (e.key === 'Home') {
      e.preventDefault();
      e.stopPropagation();
      const first = findEdgeEnabled(filtered, true);
      if (first >= 0) setActiveIdx(first);
    } else if (e.key === 'End') {
      e.preventDefault();
      e.stopPropagation();
      const last = findEdgeEnabled(filtered, false);
      if (last >= 0) setActiveIdx(last);
    } else if (e.key === 'Enter') {
      e.preventDefault();
      e.stopPropagation();
      commit(filtered[activeIdx]);
    } else if (!searchable && e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
      // Typeahead jump for non-searchable Select
      const ta = typeaheadRef.current;
      ta.buf += e.key.toLowerCase();
      if (ta.timer) clearTimeout(ta.timer);
      ta.timer = setTimeout(() => { ta.buf = ''; }, 500);
      const hit = filtered.findIndex((o) => !o.disabled && o.label.toLowerCase().startsWith(ta.buf));
      if (hit >= 0) setActiveIdx(hit);
    }
  };

  const activeOptId = open && filtered[activeIdx] ? `${baseId}-opt-${activeIdx}` : undefined;

  return (
    <div ref={wrapRef} className="ui-cb" onKeyDown={handleKeyDown}>
      <span className="ds-sr-only" aria-live="polite">{announcement}</span>
      <div className="ui-cb-control">
        <button
          ref={btnRef}
          id={baseId}
          type="button"
          role="combobox"
          className={`ui-cb-btn ${clearable && selected && !disabled ? 'has-clear' : ''}`.trim()}
          aria-label={label}
          aria-haspopup="listbox"
          aria-expanded={open}
          aria-controls={open ? listId : undefined}
          aria-activedescendant={open && !searchable ? activeOptId : undefined}
          aria-required={ariaRequired ?? (required || undefined)}
          aria-invalid={ariaInvalid}
          aria-describedby={ariaDescribedBy}
          disabled={disabled}
          onClick={() => (open ? closeAndRestore(true) : openList())}
        >
          {selected ? (
            <span className="ui-cb-val-txt">{selected.label}</span>
          ) : (
            <span className="ui-cb-ph">{placeholder}</span>
          )}
        </button>
        {clearable && selected && !disabled && (
          <button
            type="button"
            className="ui-cb-clear-btn"
            aria-label={`Clear ${label}`}
            onClick={() => { onChange(''); setAnnouncement(`Cleared ${label}`); btnRef.current?.focus(); }}
          >
            <X size={13} aria-hidden="true" />
          </button>
        )}
        <span className="ui-cb-caret" aria-hidden="true"><ChevronDown size={14} /></span>
      </div>

      {open && (
        <div className={`ui-cb-pop ${openUp ? 'is-up' : ''}`.trim()}>
          {searchable && (
            <div className="ui-cb-search">
              <input
                ref={searchRef}
                type="text"
                role="combobox"
                className="ui-input"
                value={query}
                placeholder="Search by code or name…"
                aria-label={`Filter ${label}`}
                aria-expanded="true"
                aria-controls={listId}
                aria-autocomplete="list"
                aria-activedescendant={activeOptId}
                onChange={(e) => {
                  const next = e.target.value;
                  setQuery(next);
                  setActiveIdx(0);
                  onSearchChange?.(next);
                }}
              />
            </div>
          )}
          <div id={listId} role="listbox" aria-label={label} className="ui-cb-opts">
            {loading ? (
              <div className="ui-cb-empty" role="status">Loading options…</div>
            ) : error ? (
              <div className="ui-cb-empty" role="alert">
                <div style={{ color: 'var(--ds-status-danger-text)', marginBottom: 6 }}>{error}</div>
                {onRetry && <Button size="sm" variant="secondary" onClick={onRetry}>Retry</Button>}
              </div>
            ) : filtered.length === 0 ? (
              <div className="ui-cb-empty">{emptyText}</div>
            ) : (
              filtered.map((opt, idx) => {
                const isSel = opt.value === value;
                const isAct = idx === activeIdx;
                return (
                  <div
                    key={opt.value}
                    ref={(node) => { optRefs.current[idx] = node; }}
                    id={`${baseId}-opt-${idx}`}
                    role="option"
                    aria-selected={isSel}
                    aria-disabled={opt.disabled || undefined}
                    className={`ui-cb-opt ${isSel ? 'is-selected' : ''} ${isAct ? 'is-active' : ''} ${opt.disabled ? 'is-disabled' : ''}`.trim()}
                    onMouseEnter={() => { if (!opt.disabled) setActiveIdx(idx); }}
                    onClick={() => commit(opt)}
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

/* === MultiSelect (ZERO nested interactive elements!) === */
export interface MultiSelectProps {
  id?: string;
  label: string;
  values: string[];
  onChange: (values: string[]) => void;
  options: SelectOption[];
  placeholder?: string;
  disabled?: boolean;
  'aria-describedby'?: string;
}

export const MultiSelect: React.FC<MultiSelectProps> = ({
  id, label, values, onChange, options, placeholder = 'Select one or more…', disabled = false,
  'aria-describedby': ariaDescribedBy,
}) => {
  const autoId = useId();
  const baseId = id || autoId;
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [activeIdx, setActiveIdx] = useState(0);
  const [announcement, setAnnouncement] = useState('');
  const wrapRef = useRef<HTMLDivElement>(null);
  const btnRef = useRef<HTMLButtonElement>(null);
  const selected = options.filter((o) => values.includes(o.value));
  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return q ? options.filter((o) => `${o.value} ${o.label} ${o.sublabel || ''}`.toLowerCase().includes(q)) : options;
  }, [options, query]);

  useEffect(() => {
    if (!open) return;
    const onDoc = (e: MouseEvent) => { if (!wrapRef.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, [open]);

  const toggle = (val: string, optLabel?: string) => {
    const removing = values.includes(val);
    onChange(removing ? values.filter((x) => x !== val) : [...values, val]);
    setAnnouncement(`${removing ? 'Removed' : 'Selected'} ${optLabel || val}`);
  };

  const onKeyDown = (e: React.KeyboardEvent) => {
    if (!open) return;
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); e.nativeEvent.stopImmediatePropagation(); setOpen(false); btnRef.current?.focus(); }
    else if (e.key === 'ArrowDown') { e.preventDefault(); setActiveIdx((i) => Math.max(i, findNextEnabled(filtered, i, 1))); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActiveIdx((i) => { const n = findNextEnabled(filtered, i, -1); return n >= 0 ? n : i; }); }
    else if (e.key === 'Home') { e.preventDefault(); setActiveIdx(Math.max(0, findEdgeEnabled(filtered, true))); }
    else if (e.key === 'End') { e.preventDefault(); setActiveIdx(Math.max(0, findEdgeEnabled(filtered, false))); }
    else if (e.key === 'Enter' && filtered[activeIdx] && !filtered[activeIdx].disabled) {
      e.preventDefault();
      toggle(filtered[activeIdx].value, filtered[activeIdx].label);
    }
  };

  return (
    <div ref={wrapRef} className="ui-cb" onKeyDown={onKeyDown}>
      <span className="ds-sr-only" aria-live="polite">{announcement}</span>
      <div className="ui-ms-shell">
        {selected.length > 0 && (
          <div className="ui-ms-chips" aria-label={`Selected ${label}`}>
            {selected.map((o) => (
              <span key={o.value} className="ui-cb-chip">
                <span>{o.label}</span>
                {!disabled && (
                  <button
                    type="button"
                    aria-label={`Remove ${o.label}`}
                    className="ui-cb-chip-x"
                    onClick={() => toggle(o.value, o.label)}
                  >
                    ×
                  </button>
                )}
              </span>
            ))}
          </div>
        )}
        <div className="ui-cb-control">
          <button
            ref={btnRef}
            id={baseId}
            type="button"
            className="ui-cb-btn"
            aria-label={label}
            aria-haspopup="listbox"
            aria-expanded={open}
            aria-describedby={ariaDescribedBy}
            disabled={disabled}
            onClick={() => setOpen((o) => !o)}
          >
            <span className="ui-cb-ph">{selected.length ? `${selected.length} selected — add or change` : placeholder}</span>
          </button>
          <span className="ui-cb-caret" aria-hidden="true"><ChevronDown size={14} /></span>
        </div>
      </div>
      {open && (
        <div className="ui-cb-pop">
          <div className="ui-cb-search">
            <input type="text" className="ui-input" value={query} placeholder="Filter options…" aria-label={`Filter ${label}`} onChange={(e) => { setQuery(e.target.value); setActiveIdx(0); }} />
          </div>
          <div role="listbox" aria-multiselectable="true" aria-label={label} className="ui-cb-opts">
            {filtered.length === 0 ? (
              <div className="ui-cb-empty">No matching options</div>
            ) : (
              filtered.map((o, idx) => {
                const isSel = values.includes(o.value);
                return (
                  <div
                    key={o.value}
                    role="option"
                    aria-selected={isSel}
                    aria-disabled={o.disabled || undefined}
                    className={`ui-cb-opt ${isSel ? 'is-selected' : ''} ${idx === activeIdx ? 'is-active' : ''} ${o.disabled ? 'is-disabled' : ''}`.trim()}
                    onMouseEnter={() => { if (!o.disabled) setActiveIdx(idx); }}
                    onClick={() => { if (!o.disabled) toggle(o.value, o.label); }}
                  >
                    <span>{o.label}</span>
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

/* === AsyncCombobox: Real Debounced Query, AbortController, Scope Invalidation, Stale Rejection === */
export interface AsyncComboboxProps {
  id?: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  loader: (query: string, signal: AbortSignal) => Promise<SelectOption[]>;
  scopeKey?: string;
  debounceMs?: number;
  placeholder?: string;
  clearable?: boolean;
  disabled?: boolean;
  'aria-describedby'?: string;
}

export const AsyncCombobox: React.FC<AsyncComboboxProps> = ({
  id, label, value, onChange, loader, scopeKey = 'default', debounceMs = 150,
  placeholder = 'Type to search…', clearable = false, disabled = false,
  'aria-describedby': ariaDescribedBy,
}) => {
  const [options, setOptions] = useState<SelectOption[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | undefined>();
  const lastQueryRef = useRef('');
  const seqRef = useRef(0);
  const abortRef = useRef<AbortController | null>(null);
  const debounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const prevScopeRef = useRef(scopeKey);
  const onChangeRef = useRef(onChange);
  onChangeRef.current = onChange;

  const executeQuery = useCallback(async (q: string) => {
    abortRef.current?.abort();
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    const mySeq = ++seqRef.current;
    lastQueryRef.current = q;
    setLoading(true);
    setError(undefined);
    try {
      const next = await loader(q, ctrl.signal);
      if (mySeq !== seqRef.current) return; // stale success discarded
      setOptions(next);
    } catch (err) {
      if ((err as Error).name === 'AbortError' || mySeq !== seqRef.current) return; // stale error discarded
      setOptions([]);
      setError((err as Error).message || 'Lookup failed');
    } finally {
      if (mySeq === seqRef.current) setLoading(false);
    }
  }, [loader]);

  // Invalidate obsolete options & clear stale selection when scopeKey changes
  useEffect(() => {
    const scopeChanged = prevScopeRef.current !== scopeKey;
    prevScopeRef.current = scopeKey;
    if (scopeChanged) {
      abortRef.current?.abort();
      seqRef.current += 1;
      setOptions([]);
      setError(undefined);
      lastQueryRef.current = '';
      if (value) onChangeRef.current('');
    }
    void executeQuery('');
    return () => {
      if (debounceRef.current) clearTimeout(debounceRef.current);
      abortRef.current?.abort();
    };
  }, [scopeKey, executeQuery]);

  const handleSearchChange = useCallback((q: string) => {
    lastQueryRef.current = q;
    if (debounceRef.current) clearTimeout(debounceRef.current);
    if (debounceMs <= 0) {
      void executeQuery(q);
      return;
    }
    debounceRef.current = setTimeout(() => { void executeQuery(q); }, debounceMs);
  }, [debounceMs, executeQuery]);

  return (
    <Combobox
      id={id}
      label={label}
      value={value}
      onChange={onChange}
      options={options}
      placeholder={placeholder}
      clearable={clearable}
      disabled={disabled}
      loading={loading}
      error={error}
      onSearchChange={handleSearchChange}
      onRetry={() => void executeQuery(lastQueryRef.current)}
      aria-describedby={ariaDescribedBy}
    />
  );
};

/* === Hierarchical Warehouse Location Selector (arbitrary depth + searchable paths) === */
export interface LocationNode { value: string; path: string; zone: string; segments?: string[]; }
export const HierarchicalLocationSelect: React.FC<{
  id?: string;
  label?: string;
  value: string;
  onChange: (val: string) => void;
  locations: LocationNode[];
  'aria-describedby'?: string;
  'aria-invalid'?: boolean | 'true' | 'false';
  'aria-required'?: boolean | 'true' | 'false';
}> = ({
  id, label = 'Warehouse location', value, onChange, locations,
  'aria-describedby': ariaDescribedBy, 'aria-invalid': ariaInvalid, 'aria-required': ariaRequired,
}) => {
  const [zoneFilter, setZoneFilter] = useState<string>('ALL');
  const zones = useMemo(() => Array.from(new Set(locations.map((l) => l.zone))), [locations]);
  const scopedLocations = useMemo(
    () => (zoneFilter === 'ALL' ? locations : locations.filter((l) => l.zone === zoneFilter)),
    [locations, zoneFilter],
  );
  const selected = locations.find((l) => l.value === value);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
      {zones.length > 1 && (
        <div className="ui-hier-zones" role="group" aria-label="Filter by zone">
          <button type="button" className={`ui-seg-btn ${zoneFilter === 'ALL' ? 'is-on' : ''}`} aria-pressed={zoneFilter === 'ALL'} onClick={() => setZoneFilter('ALL')}>All zones</button>
          {zones.map((z) => (
            <button key={z} type="button" className={`ui-seg-btn ${zoneFilter === z ? 'is-on' : ''}`} aria-pressed={zoneFilter === z} onClick={() => setZoneFilter(z)}>{z}</button>
          ))}
        </div>
      )}
      <Combobox
        id={id}
        label={label}
        value={value}
        onChange={onChange}
        clearable
        placeholder="Warehouse → Zone → Aisle → Rack → Level → Bin"
        aria-describedby={ariaDescribedBy}
        aria-invalid={ariaInvalid}
        aria-required={ariaRequired}
        options={scopedLocations.map((l) => ({
          value: l.value,
          label: l.path,
          sublabel: l.zone,
        }))}
      />
      {selected?.segments && (
        <div className="ui-breadcrumb" aria-label="Selected location hierarchy">
          {selected.segments.map((seg, i) => (
            <React.Fragment key={`${seg}-${i}`}>
              {i > 0 && <ChevronRight size={11} aria-hidden="true" />}
              <span>{seg}</span>
            </React.Fragment>
          ))}
        </div>
      )}
    </div>
  );
};

export const FacilitySelector: React.FC<Omit<ComboboxProps, 'label'> & { label?: string }> = (props) => (
  <Combobox {...props} label={props.label || 'Facility'} placeholder="Select facility…" />
);
export const ClientSelector: React.FC<Omit<ComboboxProps, 'label'> & { label?: string }> = (props) => (
  <Combobox {...props} label={props.label || 'Client'} placeholder="Select client…" />
);
export const CountryCurrencySelector: React.FC<Omit<ComboboxProps, 'label'> & { label?: string }> = (props) => (
  <Combobox {...props} label={props.label || 'Country / Currency'} placeholder="Select country or currency…" />
);
